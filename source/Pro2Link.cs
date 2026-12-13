using System;
using System.IO;
using Windows.Devices.Enumeration;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.ComponentModel;
using Microsoft.Win32.SafeHandles;
using Windows.Foundation;
using Size = System.Drawing.Size;
using Point = System.Drawing.Point;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

[assembly: System.Reflection.AssemblyTitle("Pro2Link 蓝牙手柄助手")]
[assembly: System.Reflection.AssemblyProduct("Pro2Link")]
[assembly: System.Reflection.AssemblyDescription("非官方 Windows 蓝牙手柄助手")]
[assembly: System.Reflection.AssemblyVersion("1.6.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.6.0.0")]

[StructLayout(LayoutKind.Sequential)]
struct Pad {
    public ushort buttons;
    public byte lt,rt;
    public short lx,ly,rx,ry;
    static short Axis(int n) {
        int a=Math.Abs(n-2048);
        return (short)(Math.Sign(n-2048)*Math.Min(32767, Math.Max(0,a-155)*32767/(1500-155)));
    }
    static void Stick(byte[] d,int i,out short x,out short y) {
        x=Axis(d[i]|((d[i+1]&15)<<8)); y=Axis((d[i+1]>>4)|(d[i+2]<<4));
    }
    static readonly int[] masks={0x4000,0x8000,0x1000,0x2000,0,0,512,0,32,16,128,64,1024,0,0,0,2,1,8,4,0,0,256,0};
    public static Pad Read(byte[] d,bool letters) {
        Pad p=new Pad(); int bits=BitConverter.ToInt32(d,4);
        int result=0;
        for(int i=0;i<24;i++) if((bits&(1<<i))!=0) result|=masks[letters && i<4 ? (i^1):i];
        p.buttons=(ushort)result;
        if((bits&0x800000)!=0)p.lt=255;
        if((bits&128)!=0)p.rt=255;
        Stick(d,10,out p.lx,out p.ly); Stick(d,13,out p.rx,out p.ry);
        return p;
    }
    public bool Same(Pad p){return buttons==p.buttons && lt==p.lt && rt==p.rt && lx==p.lx && ly==p.ly && rx==p.rx && ry==p.ry;}
    public string Keys() {
        string[] names={"↑","↓","←","→","Start","Back","LS","RS","LB","RB","Guide","","A","B","X","Y"};
        List<string> active=new List<string>();
        for(int i=0;i<16;i++) if((buttons&(1<<i))!=0) active.Add(names[i]);
        if(lt!=0)active.Add("LT"); if(rt!=0)active.Add("RT");
        return active.Count==0?"—":String.Join("  ",active);
    }
}
// ViGEmBus public client interface. Only release the slot obtained on our own handle.
sealed class Xbox : IDisposable {
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid g,string id,[Out]char[] buf,int length,int flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint sharing,IntPtr sa,int disposition,int flags,IntPtr tpl);
    // Separate OVERLAPPED records let the driver wait for vibration while inputs flow.
    sealed class Channel : IDisposable {
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool DeviceIoControl(SafeFileHandle f,int code,IntPtr ib,int il,IntPtr ob,int ol,out int n,IntPtr ov);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetOverlappedResult(SafeFileHandle f,IntPtr ov,out int count,bool wait);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool CancelIoEx(SafeFileHandle f,IntPtr ov);
        readonly ManualResetEvent done=new ManualResetEvent(false);
        readonly IntPtr mem=Marshal.AllocHGlobal(64);
        readonly IntPtr buf;
        public Channel(){buf=IntPtr.Add(mem,32);}
        public bool Transfer(SafeFileHandle file,int code,byte[] data,WaitHandle stop){
            done.Reset();
            Marshal.WriteInt64(mem,0,0);Marshal.WriteInt64(mem,8,0);Marshal.WriteInt64(mem,16,0);
            Marshal.WriteIntPtr(mem,24,done.SafeWaitHandle.DangerousGetHandle());
            Marshal.Copy(data,0,buf,data.Length);
            int n;bool read=stop!=null;
            if(!DeviceIoControl(file,code,buf,data.Length,read?buf:IntPtr.Zero,read?data.Length:0,out n,mem)){
                if(Marshal.GetLastWin32Error()!=997)return false;
                if(read && WaitHandle.WaitAny(new WaitHandle[]{done,stop})==1)CancelIoEx(file,mem);
                if(!GetOverlappedResult(file,mem,out n,true))return false;
            }
            if(read){
                if(n<10)return false;
                Marshal.Copy(buf,data,0,data.Length);
            }
            return true;
        }
        public void Dispose(){done.Dispose();Marshal.FreeHGlobal(mem);}
    }
    SafeFileHandle file;
    readonly Channel input;
    readonly ManualResetEvent quit=new ManualResetEvent(false);
    Thread listener;
    public volatile int feedbackError;
    public volatile int motors;
    public volatile int changes;
    public volatile int lastEffect,shortEffect;
    public void Listen(){
        listener=new Thread(Feedback){IsBackground=true,Name="Xbox vibration"};
        listener.Start();
    }
    void Feedback(){
        try{
            using(var output=new Channel()){
                byte[] msg=new byte[12];msg[0]=12;msg[4]=(byte)slot;
                while(!quit.WaitOne(0)){
                    if(!output.Transfer(file,0x2ac000|(0xa01<<2),msg,quit)){
                        if(!quit.WaitOne(0))feedbackError=Math.Max(1,Marshal.GetLastWin32Error());
                        return;
                    }
                    int v=msg[8]|(msg[9]<<8);
                    if(v!=0){shortEffect=v;lastEffect=Environment.TickCount;}
                    motors=v;changes++;
                }
            }
        }catch{feedbackError=-1;}
        finally{motors=0;}
    }
    int slot;
    readonly byte[] data=new byte[20];
    bool Send(int func,byte[] b) {return input.Transfer(file,0x2a8000|(func<<2),b,null);}
    static void Put(byte[] b,int pos,int v) { b[pos]=(byte)v; b[pos+1]=(byte)(v>>8); }
    public Xbox(){
        Guid id=new Guid("96e42b22-f5e9-42f8-b043-ed0f932f014f");
        char[] chars=new char[4096];
        if(CM_Get_Device_Interface_ListW(ref id,null,chars,chars.Length,0)!=0||chars[0]==0) throw new Exception("找不到 ViGEmBus，请检查驱动是否运行。");
        string path=new string(chars,0,Array.IndexOf(chars,'\0'));
        file=CreateFileW(path,0xc0000000,3,IntPtr.Zero,3,0x40000080,IntPtr.Zero);
        if(file.IsInvalid)throw new Win32Exception();
        input=new Channel();
        if(!Send(0x803,new byte[]{8,0,0,0,1,0,0,0})){int err=Marshal.GetLastWin32Error();input.Dispose();file.Dispose();throw new Win32Exception(err,"ViGEmBus 版本检查失败 "+err);}
    }
    public void Attach(){
        for(byte i=1;i<=16;i++) {
            if(Send(0x801,new byte[]{16,0,0,0,i,0,0,0,0,0,0,0,0x5e,4,0x8e,2})){
                slot=i; data[0]=20;data[4]=i;
                for(int k=0;k<50;k++) { Thread.Sleep(40); if(Update(new Pad())) return; }
                throw new Exception("虚拟手柄初始化超时，请断开多余的手柄后重试。");
            }
        }
        throw new Exception("创建 Xbox 手柄失败，Windows 错误 "+Marshal.GetLastWin32Error());
    }
    public bool Update(Pad p){
        Put(data,8,p.buttons);data[10]=p.lt;data[11]=p.rt;
        Put(data,12,p.lx);Put(data,14,p.ly);Put(data,16,p.rx);Put(data,18,p.ry);
        return Send(0xa02,data);
    }
    public void Dispose(){
        quit.Set();if(listener!=null)listener.Join();
        if(slot>0){ Update(new Pad()); Send(0x802,new byte[]{8,0,0,0,(byte)slot,0,0,0}); slot=0; }
        file.Dispose();input.Dispose();quit.Dispose();
    }
}

// User-selected defaults are stored independently of the portable executable.
sealed class Preferences {
    public int Level=85,Mode=0;
    public bool Vibration=true,Letters=false,Fast=true;
    public static readonly string[] Names={"标准","柔和","厚重","清脆","细节"};
    public static readonly string[] Hints={
        "保留游戏原本的强弱变化，与 1.4.1 的手感一致。",
        "放缓震动起始，减轻高频麻感，适合长时间游玩。",
        "加强低频的存在感，减轻尖锐的嗡鸣，适合赛车与碰撞。",
        "突出短促的起振，减轻持续震动，适合节奏和动作游戏。",
        "让轻微反馈更明显，保留强震上限，适合探索和路面反馈。"
    };
    static string SettingsPath(string app){
        string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return String.IsNullOrEmpty(root)?"":Path.Combine(root,app,"preferences.ini");
    }
    public static string Location { get { return SettingsPath("Pro2Link"); } }
    public static string LegacyLocation { get { return SettingsPath("Pro2Steam"); } }
    // Read the old profile until the user explicitly saves a new one.
    public static Preferences LoadWithFallback(string path,string legacy,out bool error){
        return Load(File.Exists(path)||String.IsNullOrEmpty(legacy)?path:legacy,out error);
    }
    public bool Same(Preferences other){
        return other!=null && Level==other.Level && Mode==other.Mode && Vibration==other.Vibration && Letters==other.Letters && Fast==other.Fast;
    }
    public static Preferences Load(string path,out bool error){
        error=false;
        try{
            if(String.IsNullOrEmpty(path))throw new IOException();
            if(!File.Exists(path))return new Preferences();
            if(new FileInfo(path).Length>2048)throw new InvalidDataException();
            var items=new Dictionary<string,string>();
            foreach(string line in File.ReadAllLines(path)){
                int split=line.IndexOf('=');
                if(split>0)items[line.Substring(0,split).Trim()]=line.Substring(split+1).Trim();
            }
            int level,mode;
            bool vib,keys,quick=true;
            if((items.ContainsKey("Fast")&&!Boolean.TryParse(items["Fast"],out quick))||items["Version"]!="1"||!Int32.TryParse(items["Level"],out level)||level<0||level>100||
                !Int32.TryParse(items["Mode"],out mode)||mode<0||mode>=Names.Length||
                !Boolean.TryParse(items["Vibration"],out vib)||!Boolean.TryParse(items["Letters"],out keys))
                throw new InvalidDataException();
            return new Preferences{Level=level,Mode=mode,Vibration=vib,Letters=keys,Fast=quick};
        }catch{error=true;return new Preferences();}
    }
    public void Save(string path){
        if(String.IsNullOrEmpty(path))throw new IOException();
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllLines(temp,new string[]{"Version=1","Level="+Level,"Mode="+Mode,"Vibration="+Vibration,"Letters="+Letters,"Fast="+Fast});
            if(File.Exists(path))File.Replace(temp,path,null);
            else File.Move(temp,path);
        }finally{
            if(File.Exists(temp))File.Delete(temp);
        }
    }
}

// Keep the device's known frequency codes. Shape only the two input amplitudes.
// Cut to silence immediately on zero, regardless of the current profile.
sealed class Feel {
    double prevL,prevH;
    int previous;
    long stamp;
    static int Quantize(double v){
        return Math.Max(0,Math.Min(255,(int)Math.Round(255*v)));
    }
    public int Shape(int raw,int mode,long ms){
        if(raw==0||mode!=previous||ms-stamp>150){prevL=0;prevH=0;stamp=ms-24;}
        previous=mode;
        double step=Math.Max(1,Math.Min(100,ms-stamp));stamp=ms;
        if(raw==0||mode==0)return raw;
        double l=(raw&255)/255.0,h=(raw>>8)/255.0;
        switch(mode){
            case 1:
                double blend=1-Math.Exp(-step/34.0);
                prevL+=blend*(l-prevL);prevH+=blend*(h-prevH);
                l=prevL*0.86;h=prevH*0.53;
                break;
            case 2:
                l=Math.Pow(l,0.78)+(1-l)*0.33*h;
                h*=0.50;
                break;
            case 3:
                double transient=Math.Max(0,Math.Max(l-prevL,h-prevH));
                double follow=1-Math.Exp(-step/52.0);
                prevL+=follow*(l-prevL);prevH+=follow*(h-prevH);
                h=0.8*h+(1-0.8*h)*0.8*transient;
                l*=0.52+0.28*transient;
                break;
            case 4:
                l=Math.Pow(l,0.68);h=Math.Pow(h,0.68);
                break;
        }
        return Quantize(l)|(Quantize(h)<<8);
    }
    public static int Demo(long age){
        if(age<0||age>=1050)return 0;
        if(age<160)return 0x3024;
        if(age<290)return 0;
        if(age<560)return 0x24cf;
        if(age<710)return 0;
        if(age<950)return 0xcf38;
        return 0;
    }
}

// All times below are measured locally. No button contents are recorded.
sealed class InputStats {
    readonly double[] gaps=new double[4096], forwards=new double[4096];
    int count;long previous;
    public void Add(long arrival,long finish){
        if(previous!=0 && arrival>previous && count<gaps.Length){
            gaps[count]=(arrival-previous)*(1000.0/Stopwatch.Frequency);
            forwards[count]=Math.Max(0,finish-arrival)*(1000.0/Stopwatch.Frequency);
            count++;
        }
        if(arrival>previous)previous=arrival;
    }
    public void Clear(){previous=0;count=0;}
    public PacketStats Take(){
        if(count==0)return null;
        var stats=new PacketStats{Gaps=new double[count],Costs=new double[count]};
        Array.Copy(gaps,stats.Gaps,count);Array.Copy(forwards,stats.Costs,count);
        count=0;
        return stats;
    }
}
sealed class PacketStats {
    internal double[] Gaps,Costs;
    public double Mean,P95,Peak,Forward95,ForwardMax;
    public int Slow;
    public void Compute(){
        Array.Sort(Gaps);Array.Sort(Costs);
        int n=Gaps.Length,k=(int)Math.Ceiling(n*0.95)-1;
        Slow=0;Mean=0;
        foreach(var g in Gaps){Mean+=g;if(g>40)Slow++;}
        Mean/=n;P95=Gaps[k];Peak=Gaps[n-1];
        Forward95=Costs[k];ForwardMax=Costs[n-1];
    }
    public string Line(){
        return String.Format(System.Globalization.CultureInfo.InvariantCulture,
            "n={0} mean={1:F2} p95={2:F2} max={3:F2} over40={4} forward95={5:F3} forwardMax={6:F3} ms",
            Gaps.Length,Mean,P95,Peak,Slow,Forward95,ForwardMax);
    }
}
sealed class LinkPreference : IDisposable {
    BluetoothLEPreferredConnectionParametersRequest preference;
    readonly BluetoothLEDevice device;
    public LinkPreference(BluetoothLEDevice d){device=d;}
    public void Change(bool fast){
        Dispose();
        if(fast)try{
            preference=device.RequestPreferredConnectionParameters(BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
        }catch{preference=null;}
    }
    public string Status(){
        try{return preference==null?"default":preference.Status.ToString();}catch{return "unknown";}
    }
    public double Interval(){
        try{return device.GetConnectionParameters().ConnectionInterval*1.25;}catch{return 0;}
    }
    public void Dispose(){
        if(preference!=null)try{preference.Dispose();}catch{}
        preference=null;
    }
}

sealed class Bridge {
    public volatile bool fast=true;
    public bool compare;
    public volatile string timing="",metrics="";
    readonly InputStats stats=new InputStats();
    long phaseStart,windowStart,ignoreUntil,refresh;
    int period;
    bool? requested;
    string summary="";
    void MonitorLink(LinkPreference link,long ms){
        if(!live)return;
        if(!requested.HasValue)phaseStart=ms;
        bool baseline=compare && ms-phaseStart<13500;
        bool want=fast&&!baseline;
        if(requested!=want){
            requested=want;
            link.Change(want);
            windowStart=ignoreUntil=ms+(want?3000:1500);
            refresh=0;summary="";
            lock(gate){stats.Clear();}
        }
        if(ms<refresh)return;
        refresh=ms+500;
        double interval=link.Interval();
        string state=baseline?"对照采样":want?"低延迟请求":"系统默认";
        string seen=interval>0?interval.ToString("0.##")+" ms":"协商中";
        if(ms<ignoreUntil){
            lock(gate){stats.Clear();}
        }else if(ms-windowStart>=10000){
            PacketStats batch;
            lock(gate){batch=stats.Take();}
            if(batch!=null){
                batch.Compute();
                summary=String.Format("均值 {0:F1} · 最长 {1:F1} ms",batch.Mean,batch.Peak);
                metrics=String.Format("#{0} {1} interval={2} status={3} {4}",++period,state,seen,link.Status(),batch.Line());
            }
            windowStart=ms;
        }
        timing=state+" · 连接间隔 "+seen+"  |  "+(summary==""?"正在采样":summary);
    }

    readonly object gate=new object();
    public volatile bool letters;
    public volatile string message="正在检查蓝牙和虚拟手柄驱动…";
    public volatile bool live;
    public volatile int reports;
    int last,failures,lastSend;
    Pad current;
    Xbox xbox;
    bool active;
    public Pad Snapshot(){lock(gate){return current;}}
    static byte[] Bytes(IBuffer b){
        byte[] data=new byte[b.Length];
        using(var r=DataReader.FromBuffer(b))r.ReadBytes(data);
        return data;
    }
    static async Task<T> Wait<T>(IAsyncOperation<T> op,CancellationToken token,int timeout=12000) {
        var t=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        op.Completed=(s,status)=>{
            try{ t.TrySetResult(s.GetResults()); }
            catch(Exception e){t.TrySetException(e);}
        };
        if(await Task.WhenAny(t.Task,Task.Delay(timeout,token))!=t.Task){
            try{op.Cancel();}catch{}
            token.ThrowIfCancellationRequested();throw new TimeoutException("蓝牙请求超时，请重新长按 SYNC。");
        }
        return await t.Task;
    }
    public static bool Match(byte[] m,int signal){
        // Match Nintendo's Switch 2 Pro model, even when the host field is populated.
        return m.Length>=7 && BitConverter.ToUInt16(m,3)==0x057e &&
            BitConverter.ToUInt16(m,5)==0x2069 && signal>=-60 && signal<=0;
    }
    static DeviceWatcher StartDiscovery(){
        try{
            var selector="System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\" AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#False";
            var dw=DeviceInformation.CreateWatcher(selector,new string[]{"System.Devices.Aep.SignalStrength"},DeviceInformationKind.AssociationEndpoint);
            dw.Added+=(s,e)=>{}; dw.Updated+=(s,e)=>{}; dw.Removed+=(s,e)=>{};
            dw.EnumerationCompleted+=(s,e)=>{}; dw.Stopped+=(s,e)=>{};
            dw.Start(); return dw;
        }catch{return null;}
    }
    public static bool OtherHost(byte[] d,ulong host){
        if(d.Length<16)return false;
        ulong target=0;
        for(int i=15;i>=10;i--)target=(target<<8)|d[i];
        return target!=0 && target!=host;
    }
    public volatile bool searching;
    int air, far, nintendo, waking;
    BluetoothAddressType addrType;
    public string Stage="蓝牙";
    public async Task<ulong> Scan(int seconds,CancellationToken token){
        var adapter=await Wait(BluetoothAdapter.GetDefaultAsync(),token);
        if(adapter==null||!adapter.IsLowEnergySupported)throw new Exception("缺少低功耗蓝牙支持，请检查蓝牙适配器。");
        var radio=await Wait(adapter.GetRadioAsync(),token);
        if(radio!=null && radio.State==Windows.Devices.Radios.RadioState.Off)throw new Exception("电脑蓝牙已关闭。请在 Windows 设置中打开蓝牙后再试。");
        
        ulong host=adapter.BluetoothAddress;
        var found=new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        var w=new BluetoothLEAdvertisementWatcher{ScanningMode=BluetoothLEScanningMode.Active};

        w.Received+=(s,e)=>{
            try{
                Interlocked.Increment(ref air);
                foreach(var m in e.Advertisement.ManufacturerData){
                    if(m.CompanyId!=0x553)continue;
                    var d=Bytes(m.Data);
                    Interlocked.Increment(ref nintendo);
                    if(d.Length<7||BitConverter.ToUInt16(d,3)!=0x057e||BitConverter.ToUInt16(d,5)!=0x2069)continue;
                    if(!e.IsConnectable)continue;
                    if(!Match(d,e.RawSignalStrengthInDBm)){Interlocked.Increment(ref far);continue;}
                    if(OtherHost(d,host)){Interlocked.Increment(ref waking);continue;}
                    lock(found){
                        if(found.Task.IsCompleted)return;
                        addrType=e.BluetoothAddressType;
                        found.TrySetResult(e.BluetoothAddress);
                    }
                }
            }catch(Exception err){found.TrySetException(err);}
        };
        w.Stopped+=(s,e)=>{if(e.Error!=BluetoothError.Success)found.TrySetException(new Exception("蓝牙扫描停止，请检查蓝牙开关。"+e.Error));};
        DeviceWatcher discovery=null;
        try{
            w.Start();searching=true; discovery=StartDiscovery();
            for(int t=seconds;t>0;--t){
                token.ThrowIfCancellationRequested();
                string tip=waking>0?"手柄在回连主机。请只按充电口旁的 SYNC，别按正面小房子。":far>0?"检测到 Pro 2，信号较弱。请把手柄靠近电脑。":
                    nintendo>0?"收到任天堂信号，等待 Switch 2 Pro 进入同步模式。":
                    air>0?"按住 USB-C 旁的 SYNC 小圆键。四灯闪时继续按住，直到连接成功。":
                    t>seconds-12?"长按 USB-C 充电口旁的小圆键，四灯滚动时继续按住，直到连接成功。":"未收到蓝牙广播。请检查手柄四灯是否滚动，并靠近电脑。";
                message=tip+"\n"+(discovery==null?"常规":"增强")+"扫描    广播  "+air+"     ·     任天堂  "+nintendo+"     ·     剩余  "+t+" 秒";
                if(await Task.WhenAny(found.Task,Task.Delay(1000,token))==found.Task)return await found.Task;
            }
            token.ThrowIfCancellationRequested();
            throw new Exception(waking>0?"手柄在找原主机。请只长按 USB-C 旁的 SYNC 键。":far>0?"手柄信号较弱。请靠近电脑，再长按顶部 SYNC。":air==0?"没有收到蓝牙广播。请检查电脑蓝牙，重新打开蓝牙后再试。":"收到蓝牙广播，但未找到 Pro 2。请确认按的是充电口旁的小圆键。");
        }finally{searching=false;w.Stop();if(discovery!=null)try{discovery.Stop();}catch{}}
    }
    void Receive(GattCharacteristic source,GattValueChangedEventArgs args){
        try {
            long arrival=Stopwatch.GetTimestamp();
            var b=Bytes(args.CharacteristicValue); if(b.Length<16)return;
            lock(gate){
                if(!active)return;
                Pad next=Pad.Read(b,letters);
                last=Environment.TickCount;
                // Forward changes immediately. Idle reports need only a periodic refresh.
                bool send=reports==0 || failures!=0 || !current.Same(next) || unchecked(last-lastSend)>=100;
                current=next;reports++;
                if(send){
                    failures=xbox.Update(current)?0:failures+1;
                    lastSend=last;
                }
                stats.Add(arrival,Stopwatch.GetTimestamp());
            }
        }catch{lock(gate){failures++;}}
    }
    static async Task Write(GattCharacteristic cmd,byte id,byte sub,byte flags,CancellationToken token){
        using(var wr=new DataWriter()){
            wr.WriteBytes(new byte[]{id,0x91,1,sub,0,4,0,0,flags,0,0,0});
            var mode=(cmd.CharacteristicProperties&GattCharacteristicProperties.WriteWithoutResponse)!=0?GattWriteOption.WriteWithoutResponse:GattWriteOption.WriteWithResponse;
            var status=await Wait(cmd.WriteValueAsync(wr.DetachBuffer(),mode),token);
            if(status!=GattCommunicationStatus.Success)throw new Exception("手柄未接受初始化指令。");
        }
    }
    // BLE rumble: leading zero, followed by two actuator blocks. The
    // high and low frequency fields are interleaved with 10-bit amplitudes.
    public static byte[] Encode(int large,int small,int percent,int sequence){
        int scale=Math.Max(0,Math.Min(100,percent))*453;
        int low=(large>=255?256:Math.Max(0,large))*scale/25600;
        int high=(small>=255?256:Math.Max(0,small))*scale/25600;
        long sample=0x187L|((long)high<<10)|(0x112L<<20)|((long)low<<30);
        var bytes=new byte[33];
        for(int start=1;start<=17;start+=16){
            bytes[start]=(byte)(0x50+(sequence&15));
            for(int i=0;i<15;i++)bytes[start+1+i]=(byte)(sample>>(8*(i%5)));
        }
        return bytes;
    }
    public volatile int gain=85,mode;
    public volatile bool ready;
    public volatile string motorState="等待手柄连接";
    public volatile int sent;
    public volatile int gamePackets;
    public volatile bool stopped;
    int seq;
    long pulse;
    public void Pulse(){
        if(live && ready && gain>0)Interlocked.Exchange(ref pulse,Stopwatch.GetTimestamp());
    }
    async Task Emit(GattCharacteristic c,int both,int volume,CancellationToken token){
        byte[] packet=Encode(both&255,both>>8,volume,seq++);
        using(var writer=new DataWriter()){
            writer.WriteBytes(packet);
            var mode=(c.CharacteristicProperties&GattCharacteristicProperties.WriteWithoutResponse)!=0?
                GattWriteOption.WriteWithoutResponse:GattWriteOption.WriteWithResponse;
            var status=await Wait(c.WriteValueAsync(writer.DetachBuffer(),mode),token,600);
            if(status!=GattCommunicationStatus.Success)throw new Exception("蓝牙写入失败 "+status);
        }
        if(both!=0){sent++;stopped=false;}else stopped=true;
    }
    async Task Rumble(GattCharacteristic c,CancellationToken token){
        bool running=false;
        int failures=0;
        var feel=new Feel();
        var clock=Stopwatch.StartNew();
        try{
            if(c==null){motorState="手柄未提供震动通道";return;}
            ready=true;
            while(!token.IsCancellationRequested){
                int volume=gain;
                int elapsed=unchecked(Environment.TickCount-xbox.lastEffect);
                int effect=xbox.motors;
                if(effect==0 && (uint)elapsed<32)effect=xbox.shortEffect;
                if((uint)elapsed>12000)effect=0;
                long stamp=Interlocked.Read(ref pulse);
                long age=stamp==0?2000:(Stopwatch.GetTimestamp()-stamp)*1000/Stopwatch.Frequency;
                bool test=age>=0&&age<1050;
                if(test)effect=Feel.Demo(age);
                if(!live||volume<=0){effect=0;Interlocked.Exchange(ref pulse,0);}
                effect=feel.Shape(effect,mode,clock.ElapsedMilliseconds);
                if(effect!=0||running){
                    try{
                        if(effect!=0)running=true;
                        await Emit(c,effect,volume,token);
                        running=effect!=0;failures=0;
                        if(running && !test)gamePackets++;
                    }catch(OperationCanceledException){throw;}
                    catch(Exception e){
                        motorState="震动暂停 · "+e.Message;
                        if(++failures>=3)return;
                    }
                    if(failures!=0){await Task.Delay(150,token);continue;}
                }
                motorState=volume==0?"震动已关闭":test?"正在测试 · 轻震、低频、高频":xbox.feedbackError!=0?
                    "游戏反馈不可用 · "+xbox.feedbackError:effect!=0?"正在接收游戏震动":
                    sent>0?"已发送震动 · 等待下一次反馈":"震动已就绪";
                await Task.Delay(running?24:15,token);
            }
        }catch(OperationCanceledException){}
        catch(Exception){motorState="震动不可用，按键仍可使用";}
        finally{
            ready=false;
            if(running)try{Emit(c,0,0,CancellationToken.None).GetAwaiter().GetResult();}catch{}
        }
    }


    public async Task Run(CancellationToken token){
        using(xbox=new Xbox()){
            message="正在搜索手柄，请长按顶部的 SYNC 小圆键，直到连接成功。";
            ulong addr=await Scan(90,token);

            for(int i=1;i<=3;i++){
                token.ThrowIfCancellationRequested();
                message="已找到手柄，继续按住 SYNC，正在建立连接…  "+i+" / 3";
                try{await Open(addr,i,token);return;}
                catch(OperationCanceledException){throw;}
                catch(Exception error){
                    if(i>=3||attached)throw;
                    message="请继续按住 SYNC，正在重试。"+error.Message;
                }
                await Task.Delay(1200,token);
            }
        }
    }
    bool attached;
    async Task Open(ulong addr,int attempt,CancellationToken token){

            Stage="蓝牙服务";
            var request=attempt!=2||addrType==BluetoothAddressType.Unspecified?BluetoothLEDevice.FromBluetoothAddressAsync(addr):BluetoothLEDevice.FromBluetoothAddressAsync(addr,addrType);
            using(var dev=await Wait(request,token)){
                if(dev==null)throw new Exception("手柄已离线，请再次长按 SYNC。");
                GattSession link=null;
                var performance=new LinkPreference(dev);
                try{
                if(attempt!=3){
                    link=await Wait(GattSession.FromDeviceIdAsync(dev.BluetoothDeviceId),token);
                    if(link!=null && link.CanMaintainConnection)link.MaintainConnection=true;
                }
                var result=await Wait(dev.GetGattServicesAsync(BluetoothCacheMode.Uncached),token);
                if(result.Status==GattCommunicationStatus.Unreachable && link!=null){
                    message="已找到 Pro 2，等候蓝牙响应。请继续按住 SYNC。";
                    for(int j=0;j<22 && link.SessionStatus!=GattSessionStatus.Active;j++)await Task.Delay(130,token);
                    result=await Wait(dev.GetGattServicesAsync(BluetoothCacheMode.Uncached),token);
                }
                if(result.Status!=GattCommunicationStatus.Success)throw new Exception("蓝牙服务没有响应。"+result.Status);
                GattCharacteristic input=null,cmd=null,motor=null;
                var motorStop=CancellationTokenSource.CreateLinkedTokenSource(token);
                Task feedback=null;
                try{
                    foreach(var service in result.Services){
                        var list=await Wait(service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached),token);
                        if(list.Status!=GattCommunicationStatus.Success)continue;
                        foreach(var c in list.Characteristics){
                            if(c.Uuid==new Guid("cc483f51-9258-427d-a939-630c31f72b05"))motor=c;
                            if(c.Uuid==new Guid("ab7de9be-89fe-49ad-828f-118f09df7fd2"))input=c;
                            if(c.Uuid==new Guid("649d4ac9-8eb7-4e6c-af44-1ea54fe5f005"))cmd=c;
                        }
                        if(cmd!=null&&input!=null&&motor!=null)break;
                    }
                    if(input==null)throw new Exception("找不到 Pro 2 输入通道。请断开其他连接，再重新搜索。");
                    message="蓝牙已接通，请松开 SYNC，保持摇杆居中…";
                    if(cmd!=null)try{
                        await Write(cmd,9,7,1,token);
                        await Write(cmd,12,2,47,token);
                        await Task.Delay(500,token);
                        await Write(cmd,12,4,47,token);
                    }catch(OperationCanceledException){throw;}catch(Exception){/* Notification-only firmware. */}
                    token.ThrowIfCancellationRequested();
                    Stage="虚拟手柄"; attached=true; xbox.Attach();Stage="按键数据";
                    lock(gate){active=true;last=Environment.TickCount;}
                    input.ValueChanged+=Receive;
                    var status=await Wait(input.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify),token);
                    if(status!=GattCommunicationStatus.Success)throw new Exception("无法订阅按键数据，请重新连接。"+status);
                    xbox.Listen();
                    feedback=Rumble(motor,motorStop.Token);
                    var elapsed=Stopwatch.StartNew();
                    while(true){
                        await Task.Delay(80,token);
                        MonitorLink(performance,elapsed.ElapsedMilliseconds);
                        lock(gate){
                            int gap=unchecked(Environment.TickCount-last);
                            if(failures>=5)throw new Exception("虚拟手柄传输中断，请重新连接。");
                            if(reports==0){
                                if(gap>6000)throw new Exception("已连接，但未收到按键数据。请关掉其他手柄工具后重试。");
                                continue;
                            }
                            if(gap>400){
                                if(live)xbox.Update(new Pad());live=false;current=new Pad();
                                message="信号中断，正在等待手柄恢复…";
                                if(gap>3000)throw new Exception("手柄已断开。点「开始连接」后重新长按 SYNC。");
                            }else if(!live){
                                live=true;message="已收到输入，请松开 SYNC。游戏时保持助手运行。";
                            }
                        }
                    }
                }finally{
                    lock(gate){active=false;live=false;}
                    motorStop.Cancel();
                    if(feedback!=null)try{feedback.GetAwaiter().GetResult();}catch{}
                    motorStop.Dispose();
                    if(input!=null)try{input.ValueChanged-=Receive;}catch{}
                    foreach(var service in result.Services)try{service.Dispose();}catch{}
                }
                }finally{
                    performance.Dispose();
                    if(link!=null){
                        try{link.MaintainConnection=false;}catch{}
                        link.Dispose();
                    }
                }
            }
    }
}



class Window : Form {
    [DllImport("user32.dll")]static extern bool SetProcessDPIAware();
    readonly Color ink=Color.FromArgb(235,242,251), faint=Color.FromArgb(162,180,202), mint=Color.FromArgb(94,235,191), card=Color.FromArgb(29,41,58);
    readonly Button pulseBtn=new Button();
    readonly CheckBox enabled=new CheckBox();
    readonly TrackBar power=new TrackBar();
    int Strength(){return enabled.Checked?power.Value:0;}
    void SyncGain(){
        if(session!=null)session.gain=Strength();
        power.Enabled=enabled.Checked;
        pulseBtn.Enabled=session!=null&&session.live&&session.ready&&Strength()>0;
        Invalidate();
    }
    bool feedbackLogged,gameLogged,zeroLogged;
    readonly Button start=new Button(), test=new Button();
    readonly CheckBox byLetter=new CheckBox(),quick=new CheckBox();
    static bool compare;
    string prevMetrics="",oldInfo="",oldMotor="",oldTiming="";
    Pad displayed;
    bool onlineBefore;
    int nextRefresh;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
    Bridge session; CancellationTokenSource stop;
    string idle="拔掉线，点击「开始连接」。长按 USB-C 插口旁的 SYNC 小圆键，四灯滚动时继续按住，显示已连接后松开。";
    bool failed,closing;
    float scale;
    Font title,body,small,bold;
    int S(int v){return (int)Math.Round(v*scale);}
    Font F(float n,bool b){return new Font("Microsoft YaHei UI",n*scale,b?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);}
    void MakeButton(Button b,int x,int width,string label,bool primary){
        b.Bounds=new Rectangle(S(x),S(596),S(width),S(44));b.FlatStyle=FlatStyle.Flat;
        b.FlatAppearance.BorderSize=0; b.BackColor=primary?mint:Color.FromArgb(48,65,86);
        b.ForeColor=primary?BackColor:ink;b.Font=bold;b.Text=label;b.Cursor=Cursors.Hand;
        b.UseVisualStyleBackColor=false;Controls.Add(b);
    }
     readonly Button saveBtn=new Button(),resetBtn=new Button();
    readonly Button[] feelButtons=new Button[Preferences.Names.Length];
    Preferences defaults;
    int selected;
    string prefText="";
    bool prefError;
    readonly string prefFile;
    Preferences Current(){
        return new Preferences{Level=power.Value,Mode=selected,Vibration=enabled.Checked,Letters=byLetter.Checked,Fast=quick.Checked};
    }
    void SelectMode(int index){
        selected=index;
        for(int i=0;i<feelButtons.Length;i++){
            var button=feelButtons[i];
            button.BackColor=i==selected?Color.FromArgb(27,77,74):card;
            button.ForeColor=i==selected?mint:ink;
            button.FlatAppearance.BorderSize=i==selected?Math.Max(1,S(1)):0;
            button.FlatAppearance.BorderColor=mint;
            button.AccessibleName=Preferences.Names[i]+(i==selected?" 已选":"");
        }
        UpdatePrefs();
    }
    void UpdatePrefs(){
        if(session!=null){session.fast=quick.Checked;session.mode=selected;session.letters=byLetter.Checked;}
        SyncGain();
        var options=Current();
        prefText=options.Same(defaults)?"当前设置与默认值一致":"仅本次生效，保存后下次沿用";
        prefError=false;
        Invalidate();
    }
    void Apply(Preferences options){
        power.Value=options.Level;
        enabled.Checked=options.Vibration;
        byLetter.Checked=options.Letters;
        quick.Checked=options.Fast;
        SelectMode(options.Mode);
    }
    void SaveDefaults(){
        var options=Current();
        try{
            options.Save(prefFile);
            defaults=options;prefError=false;
            prefText="已保存 · "+Preferences.Names[selected]+" · "+(Strength()>0?Strength()+"%":"震动关闭")+
                (byLetter.Checked?" · 字母":" · 位置");
        }catch{
            prefError=true;prefText="无法保存，当前设置仍可用";
        }
        Invalidate();
    }
    void SetupPrefs(){
        bool bad;
        defaults=Preferences.LoadWithFallback(prefFile,prefFile==Preferences.Location?Preferences.LegacyLocation:null,out bad);
        for(int i=0;i<feelButtons.Length;i++){
            int k=i;
            var b=feelButtons[i]=new Button();
            MakeButton(b,28+i*106,98,Preferences.Names[i],false);
            b.SetBounds(S(28+i*106),S(420),S(98),S(36));
            b.Click+=(s,e)=>SelectMode(k);
        }
        MakeButton(resetBtn,292,114,"恢复初始",false);
        resetBtn.SetBounds(S(292),S(540),S(114),S(36));
        resetBtn.BackColor=card;
        resetBtn.Click+=(s,e)=>{Apply(new Preferences());};
        MakeButton(saveBtn,417,133,"设为默认",false);
        saveBtn.SetBounds(S(417),S(540),S(133),S(36));
        saveBtn.ForeColor=mint;
        saveBtn.Click+=(s,e)=>SaveDefaults();
        enabled.CheckedChanged+=(s,e)=>UpdatePrefs();
        power.ValueChanged+=(s,e)=>UpdatePrefs();
        byLetter.CheckedChanged+=(s,e)=>UpdatePrefs();
        quick.CheckedChanged+=(s,e)=>UpdatePrefs();
        Apply(defaults);
        if(bad){prefError=true;prefText="读取失败，已加载初始值";}
    }

    public Window():this(Preferences.Location){}
    internal Window(string file){
        prefFile=file;
        using(Graphics g=CreateGraphics())scale=Math.Min(g.DpiX/96f,Math.Max(.85f,(Screen.FromControl(this).WorkingArea.Height-64)/693f));
        Text="Pro2Link 蓝牙手柄助手  1.6.0"; BackColor=Color.FromArgb(15,24,37);
        AutoScaleMode=AutoScaleMode.None;FormBorderStyle=FormBorderStyle.FixedSingle;
        MaximizeBox=false; StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(S(578),S(687));DoubleBuffered=true;
        body=F(14,false); title=F(25,true); small=F(13,false); bold=F(15,true);
        MakeButton(start,28,324,"开始连接",true);MakeButton(test,364,186,"Windows 手柄测试",false);
        enabled.SetBounds(S(30),S(373),S(109),S(34));enabled.ForeColor=ink;enabled.Font=body;
        enabled.Text="手柄震动";enabled.Checked=true;enabled.Cursor=Cursors.Hand;
        Controls.Add(enabled);
        power.Minimum=0;power.Maximum=100;power.Value=85;power.TickStyle=TickStyle.None;
        power.LargeChange=10;power.SmallChange=5;power.AutoSize=false;
        power.SetBounds(S(132),S(379),S(187),S(29));power.BackColor=BackColor;power.Cursor=Cursors.Hand;
        power.AccessibleName="震动强度";Controls.Add(power);
        MakeButton(pulseBtn,407,143,"测试震动",false);
        pulseBtn.SetBounds(S(407),S(374),S(143),S(37));
        pulseBtn.Click+=(s,e)=>{if(session!=null)session.Pulse();};

        byLetter.Bounds=new Rectangle(S(29),S(304),S(305),S(30));
        byLetter.ForeColor=ink;byLetter.Font=body;byLetter.Text="按键帽字母映射 ABXY";byLetter.Cursor=Cursors.Hand;
        Controls.Add(byLetter);
        quick.Bounds=new Rectangle(S(361),S(304),S(190),S(30));
        quick.ForeColor=mint;quick.Font=body;quick.Text="低延迟模式";quick.Cursor=Cursors.Hand;
        Controls.Add(quick);
        SetupPrefs();
        start.Click+=async(s,e)=>{if(stop!=null){start.Enabled=false;stop.Cancel();}else await Connect();};
        test.Click+=(s,e)=>{try{Process.Start(System.IO.Path.Combine(Environment.SystemDirectory,"control.exe"),"joy.cpl");}catch{MessageBox.Show("按 Win + R，输入 joy.cpl 并回车。");}};
        timer.Interval=40;timer.Tick+=(s,e)=>{
            if(session!=null){
                pulseBtn.Enabled=session.live&&session.ready&&Strength()>0;
                if(session.sent>0)feedbackLogged=true;
                if(session.gamePackets>0)gameLogged=true;
                if(session.stopped)zeroLogged=true;
                string info=session.message;
                if(session.live && session.ready)info+=" · 震动就绪";
                if(feedbackLogged)info+=" · 已写入震动";
                if(gameLogged)info+=" · 收到游戏反馈";
                if(zeroLogged)info+=" · 已写入停止";
                if(session.motorState.Contains("失败")||session.motorState.Contains("不可用")||session.motorState.Contains("未提供"))info+=" · "+session.motorState;
                Record(session.searching?"正在搜索":info);
                if(diagnostic && prevMetrics!=session.metrics){
                    prevMetrics=session.metrics;
                    try{File.AppendAllText(Path.Combine(Environment.CurrentDirectory,"Pro2-session.log"),DateTime.Now.ToString("HH:mm:ss")+"  "+prevMetrics+Environment.NewLine);}catch{}
                }
                string caption=session.live?"断开连接":"停止连接";
                if(start.Text!=caption)start.Text=caption;
                if(WindowState==FormWindowState.Minimized)return;
                var p=session.Snapshot();
                bool changed=onlineBefore!=session.live||oldInfo!=info||oldMotor!=session.motorState||oldTiming!=session.timing;
                if(changed || (session.live && unchecked(Environment.TickCount-nextRefresh)>=0)){
                    oldInfo=info;oldMotor=session.motorState;oldTiming=session.timing;onlineBefore=session.live;
                    nextRefresh=unchecked(Environment.TickCount+1000);Invalidate();
                }else if(session.live&&!p.Same(displayed)){
                    Invalidate(new Rectangle(S(28),S(193),S(522),S(108)));
                }
                displayed=p;
            }
        };
        FormClosing+=(s,e)=>{
            timer.Stop();
            if(stop!=null){
                closing=true; e.Cancel=true; start.Enabled=false; stop.Cancel();
            }
        };
    }
    static bool diagnostic;
    string prev="";
    void Record(string msg){
        if(!diagnostic||prev==msg)return;
        prev=msg;
        try{System.IO.File.AppendAllText(System.IO.Path.Combine(Environment.CurrentDirectory,"Pro2-session.log"),DateTime.Now.ToString("HH:mm:ss")+"  "+msg+Environment.NewLine);}catch{}
    }
    async Task Connect(){
        stop=new CancellationTokenSource();prevMetrics="";session=new Bridge{compare=compare,fast=quick.Checked,letters=byLetter.Checked,gain=Strength(),mode=selected};feedbackLogged=gameLogged=zeroLogged=false;
        var run=session;var token=stop.Token;failed=false;timer.Start();Invalidate();
        try{await Task.Run(()=>run.Run(token));}
        catch(Exception ex){
            if(token.IsCancellationRequested)idle="已停止。重新连接时，请再次长按手柄顶部 SYNC 键。";
            else{failed=true;idle="【"+run.Stage+"】"+ex.Message+(ex.GetType()==typeof(Exception)?"":"  (0x"+ex.HResult.ToString("X8")+")");}
        }
        finally{
            Record(idle);timer.Stop();stop.Dispose();stop=null;session=null;pulseBtn.Enabled=false;
            if(!IsDisposed){start.Text="开始连接";start.Enabled=true;Invalidate();if(closing)Close();}
        }
    }
    void TextAt(Graphics g,string str,int x,int y,int w,int h,Font font,Color color){
        TextRenderer.DrawText(g,str,font,new Rectangle(S(x),S(y),S(w),S(h)),color,TextFormatFlags.NoPadding|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
    }
    void Stick(Graphics g,int x,short a,short b,string label){
        int y=S(242);int r=S(30);x=S(x);
        using(Pen p=new Pen(Color.FromArgb(87,110,136),1.4f*scale)){
            g.DrawEllipse(p,x-r,y-r,r*2,r*2);g.DrawLine(p,x-r,y,x+r,y);g.DrawLine(p,x,y-r,x,y+r);
        }
        int d=S(7); double fac=S(23)/Math.Max(32767.0,Math.Sqrt((double)a*a+(double)b*b));
        using(Brush brush=new SolidBrush(mint))g.FillEllipse(brush,x-d+(int)(a*fac),y-d-(int)(b*fac),2*d,2*d);
        TextRenderer.DrawText(g,label,small,new Point(x-S(21),S(275)),faint,TextFormatFlags.NoPadding);
    }
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);Graphics g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        bool online=session!=null&&session.live;
        Color accent=session==null&&!failed?faint:failed?Color.FromArgb(255,180,122):session!=null&&!online?Color.FromArgb(130,192,255):mint;
        TextAt(g,"Pro2Link",28,21,300,40,title,ink);
        TextAt(g,"适配 Switch 2 Pro 手柄   ·   XInput   ·   非官方工具",30,62,490,24,body,faint);
        using(Brush b=new SolidBrush(accent))g.FillEllipse(b,S(459),S(38),S(10),S(10));
        TextAt(g,failed?"待重试":online?"已连接":session==null?"未连接":session.searching?"搜索中":"连接中",482,32,80,29,bold,accent);
        using(Brush b=new SolidBrush(card)){
            g.FillRectangle(b,S(28),S(101),S(522),S(79));
            g.FillRectangle(b,S(28),S(193),S(522),S(108));
        }
        TextAt(g,session==null?idle:session.message+(online?"\n"+session.timing:""),45,110,490,68,body,ink);
        var p=online?session.Snapshot():new Pad();
        Stick(g,87,p.lx,p.ly,"左摇杆");Stick(g,179,p.rx,p.ry,"右摇杆");
        TextAt(g,"Xbox 按键输出",244,213,284,22,small,faint);
        TextAt(g,online?p.Keys():"连接后按键或移动摇杆",244,243,288,52,bold,online?mint:ink);
        TextAt(g,byLetter.Checked?"按字母  ·  手柄 A → 游戏 A，B → B，X → X，Y → Y":"按位置  ·  手柄 B → 游戏 A，A → B，Y → X，X → Y",30,338,522,25,small,faint);
        TextAt(g,Strength()+"%",332,380,70,28,bold,Strength()>0?mint:faint);
        string motor=Strength()==0?"震动已关闭":!online?"连接后可依次测试轻震、低频和高频":session.motorState;
        TextAt(g,Preferences.Hints[selected],30,468,520,28,body,ink);
        TextAt(g,motor,30,496,520,26,small,online&&Strength()>0?mint:faint);
        using(var line=new Pen(card,Math.Max(1,S(1))))g.DrawLine(line,S(28),S(528),S(550),S(528));
        TextAt(g,prefText,30,549,257,40,small,prefError?Color.FromArgb(255,180,122):faint);
        TextAt(g,"Steam  →  设置  →  控制器  →  测试设备输入       ·       游戏时保持助手运行",29,653,530,27,small,faint);
    }
    [STAThread]static void Main(string[] args){
        SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        // Share the existing lock so an older build cannot claim the same controller.
        using(var mutex=new Mutex(true,@"Local\Pro2SteamBle_v1",out first)){
            if(!first){MessageBox.Show("助手已运行，请从任务栏打开已有窗口。");return;}
            var main=new Window();
            compare=Array.IndexOf(args,"--compare")>=0;
            diagnostic=Array.IndexOf(args,"--diagnose")>=0;
            if(Array.IndexOf(args,"--connect")>=0)main.Shown+=async(s,e)=>await main.Connect();
            Application.Run(main);
        }
    }
}

