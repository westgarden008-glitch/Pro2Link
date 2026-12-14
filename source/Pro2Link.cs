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
[assembly: System.Reflection.AssemblyVersion("2.4.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("2.4.0.0")]

[StructLayout(LayoutKind.Sequential)]
struct Pad {
    public ushort buttons;
    public byte lt,rt;
    public short lx,ly,rx,ry;
    public static Pad Read(byte[] d,bool letters){return Convert(Physical.Read(d),letters,Tuning.Base,Calibration.Base);}
    public static Pad Convert(Physical raw,bool letters,Tuning tune,Calibration cal,bool layer=false,int physicalBits=-1){
        if(physicalBits==-1)physicalBits=raw.Bits;
        int mask=tune.Translate(raw.Bits,letters,layer);
        return new Pad{buttons=(ushort)mask,lt=(byte)((mask&65536)!=0?255:0),rt=(byte)((mask&131072)!=0?255:0),
            lx=tune.Stick(0,cal.Scale(0,raw.X,tune.Values[6]),physicalBits),ly=tune.Stick(1,cal.Scale(1,raw.Y,tune.Values[6]),physicalBits),
            rx=tune.Stick(2,cal.Scale(2,raw.U,tune.Values[7]),physicalBits),ry=tune.Stick(3,cal.Scale(3,raw.V,tune.Values[7]),physicalBits)};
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
// Single rumble consumer. The values live in Xbox and Bridge, so notifications
// may be merged. A notice sent before the wait must also wake the next read.
sealed class RumbleWake {
    readonly SemaphoreSlim signal=new SemaphoreSlim(0,1);
    readonly object state=new object();
    public volatile int Motors,Error;
    int peak;
    long last;
    public void Feedback(int value,long now){
        lock(state){
            if(value==0&&Motors==0)return;
            if(value!=0){peak=value;last=now;}
            Motors=value;
        }
        Notify();
    }
    public int Read(long now){
        lock(state){
            long ticks=now-last;
            if(ticks>12*Stopwatch.Frequency)return 0;
            if(Motors==0&&ticks*1000<32*Stopwatch.Frequency)return peak;
            return Motors;
        }
    }
    public void Notify(){
        if(signal.CurrentCount!=0)return;
        try{signal.Release();}catch(SemaphoreFullException){} // another producer won
    }
    public Task<bool> Wait(int ms,CancellationToken token){return signal.WaitAsync(ms,token);}
    public static int IdleDelay(long deadline,long now){
        if(deadline==0)return Timeout.Infinite;
        if(now>=deadline)return 15; // the silent gaps inside a manual test
        return Math.Max(1,(int)Math.Ceiling((deadline-now)*1000.0/Stopwatch.Frequency));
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
        readonly WaitHandle[] waits=new WaitHandle[2];
        public Channel(){buf=IntPtr.Add(mem,32);}
        public bool Transfer(SafeFileHandle file,int code,byte[] data,WaitHandle stop){
            done.Reset();
            Marshal.WriteInt64(mem,0,0);Marshal.WriteInt64(mem,8,0);Marshal.WriteInt64(mem,16,0);
            Marshal.WriteIntPtr(mem,24,done.SafeWaitHandle.DangerousGetHandle());
            Marshal.Copy(data,0,buf,data.Length);
            int n;bool read=stop!=null;
            if(!DeviceIoControl(file,code,buf,data.Length,read?buf:IntPtr.Zero,read?data.Length:0,out n,mem)){
                if(Marshal.GetLastWin32Error()!=997)return false;
                if(read){
                    waits[0]=done;waits[1]=stop;
                    if(WaitHandle.WaitAny(waits)==1)CancelIoEx(file,mem);
                }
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
    public int motors {get{return wake.Motors;}}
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
                        if(!quit.WaitOne(0))wake.Error=Math.Max(1,Marshal.GetLastWin32Error());
                        return;
                    }
                    int v=msg[8]|(msg[9]<<8);
                    wake.Feedback(v,Stopwatch.GetTimestamp());
                }
            }
        }catch{wake.Error=-1;}
        finally{wake.Feedback(0,Stopwatch.GetTimestamp());wake.Notify();}
    }
    int slot;
    readonly byte[] data=new byte[20];
    bool Send(int func,byte[] b) {return input.Transfer(file,0x2a8000|(func<<2),b,null);}
    static void Put(byte[] b,int pos,int v) { b[pos]=(byte)v; b[pos+1]=(byte)(v>>8); }
    public static string DriverPath(){
        Guid id=new Guid("96e42b22-f5e9-42f8-b043-ed0f932f014f");
        char[] chars=new char[4096];
        if(CM_Get_Device_Interface_ListW(ref id,null,chars,chars.Length,0)!=0||chars[0]==0) return null;
        return new string(chars,0,Array.IndexOf(chars,'\0'));
    }
    readonly RumbleWake wake;
    public Xbox(RumbleWake wake){
        this.wake=wake;
        string path=DriverPath();
        if(path==null)throw new Exception(Lang.T("未检测到 ViGEmBus。请参考使用说明中的驱动下载和安装提示。"));
        file=CreateFileW(path,0xc0000000,3,IntPtr.Zero,3,0x40000080,IntPtr.Zero);
        if(file.IsInvalid)throw new Win32Exception();
        input=new Channel();
        if(!Send(0x803,new byte[]{8,0,0,0,1,0,0,0})){int err=Marshal.GetLastWin32Error();input.Dispose();file.Dispose();throw new Win32Exception(err,Lang.T("ViGEmBus 版本检查失败 ")+err);}
    }
    public void Attach(){
        for(byte i=1;i<=16;i++) {
            if(Send(0x801,new byte[]{16,0,0,0,i,0,0,0,0,0,0,0,0x5e,4,0x8e,2})){
                slot=i; data[0]=20;data[4]=i;
                for(int k=0;k<50;k++) { Thread.Sleep(40); if(Update(new Pad())) return; }
                throw new Exception(Lang.T("虚拟手柄初始化超时，请断开多余的手柄后重试。"));
            }
        }
        throw new Exception(Lang.T("创建 Xbox 手柄失败，Windows 错误 ")+Marshal.GetLastWin32Error());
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
    public Tuning Tune=Tuning.Base;
    public int Level=85,Mode=0;
    public bool Vibration=true,Letters=false,Fast=true;
    public static readonly string[] Names={Lang.T("标准"),Lang.T("柔和"),Lang.T("厚重"),Lang.T("清脆"),Lang.T("细节")};
    public static readonly string[] Hints={
        Lang.T("保留游戏原本的强弱变化，与 1.4.1 的手感一致。"),
        Lang.T("放缓震动起始，减轻高频麻感，适合长时间游玩。"),
        Lang.T("加强低频的存在感，减轻尖锐的嗡鸣，适合赛车与碰撞。"),
        Lang.T("突出短促的起振，减轻持续震动，适合节奏和动作游戏。"),
        Lang.T("让轻微反馈更明显，保留强震上限，适合探索和路面反馈。")
    };
    public static bool Portable;
    static string SettingsPath(string app){
        if(Portable)return app=="Pro2Link"?Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Pro2Link-data","preferences.ini"):null;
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
        return other!=null && Level==other.Level && Mode==other.Mode && Vibration==other.Vibration && Letters==other.Letters && Fast==other.Fast && Tune.Same(other.Tune);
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
            return new Preferences{Tune=items.ContainsKey("Tune")?Tuning.Unpack(items["Tune"]+(items.ContainsKey("Extra")?"|"+items["Extra"]+(items.ContainsKey("Effects")?"|"+items["Effects"]+(items.ContainsKey("Advanced")?"|"+items["Advanced"]:""):""):"")):Tuning.Base,Level=level,Mode=mode,Vibration=vib,Letters=keys,Fast=quick};
        }catch{error=true;return new Preferences();}
    }
    public void Save(string path){
        var fields=Tune.Pack().Split('|');
        Atomic(path,new[]{"Version=1","Level="+Level,"Mode="+Mode,"Vibration="+Vibration,"Letters="+Letters,"Fast="+Fast,"Tune="+fields[0]+"|"+fields[1],"Extra="+String.Join("|",fields,2,3),"Effects="+fields[5],"Advanced="+fields[6]});
    }
    public static void Atomic(string path,string[] lines){
        if(String.IsNullOrEmpty(path))throw new IOException();
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllLines(temp,lines);
            if(File.Exists(path))File.Replace(temp,path,null);
            else File.Move(temp,path);
        }finally{
            if(File.Exists(temp))File.Delete(temp);
        }
    }
}

// Preserve original codes at zero offset and on silent channels.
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
sealed partial class Bridge {
    GattCharacteristic activeInput;
    readonly object gate=new object();
    public volatile bool letters;
    public volatile string message=Lang.T("正在检查蓝牙和虚拟手柄驱动…");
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
            token.ThrowIfCancellationRequested();throw new TimeoutException(Lang.T("蓝牙请求超时，请重新长按 SYNC。"));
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
    public string Counters{get{return air+" / Nintendo "+nintendo;}}
    BluetoothAddressType addrType;
    public string Stage=Lang.T("蓝牙");
    public async Task<ulong> Scan(int seconds,CancellationToken token,ulong expected=0){
        air=far=nintendo=waking=0;
        var adapter=await Wait(BluetoothAdapter.GetDefaultAsync(),token);
        if(adapter==null||!adapter.IsLowEnergySupported)throw new Exception(Lang.T("缺少低功耗蓝牙支持，请检查蓝牙适配器。"));
        var radio=await Wait(adapter.GetRadioAsync(),token);
        if(radio!=null && radio.State==Windows.Devices.Radios.RadioState.Off)throw new Exception(Lang.T("电脑蓝牙已关闭。请在 Windows 设置中打开蓝牙后再试。"));
        
        ulong host=adapter.BluetoothAddress;
        var found=new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        var w=new BluetoothLEAdvertisementWatcher{ScanningMode=BluetoothLEScanningMode.Active};

        var scanClock=new Stopwatch();
        w.Received+=(s,e)=>{
            try{
                Interlocked.Increment(ref air);
                foreach(var m in e.Advertisement.ManufacturerData){
                    if(m.CompanyId!=0x553)continue;
                    var d=Bytes(m.Data);
                    Interlocked.Increment(ref nintendo);
                    if(d.Length<7||BitConverter.ToUInt16(d,3)!=0x057e||BitConverter.ToUInt16(d,5)!=0x2069)continue;
                    if(!e.IsConnectable||!LinkSample.Accept(expected,prior,e.BluetoothAddress,scanClock.ElapsedMilliseconds))continue;
                    if(!Match(d,e.RawSignalStrengthInDBm)){Interlocked.Increment(ref far);continue;}
                    if(OtherHost(d,host)){Interlocked.Increment(ref waking);continue;}
                    lock(found){
                        if(found.Task.IsCompleted)return;
                        if(linkStats.First<0)linkStats.Signal=e.RawSignalStrengthInDBm;
                        addrType=e.BluetoothAddressType;
                        found.TrySetResult(e.BluetoothAddress);
                    }
                }
            }catch(Exception err){found.TrySetException(err);}
        };
        w.Stopped+=(s,e)=>{if(e.Error!=BluetoothError.Success)found.TrySetException(new Exception(Lang.T("蓝牙扫描停止，请检查蓝牙开关。")+e.Error));};
        DeviceWatcher discovery=null;
        try{
            scanClock.Restart();w.Start();searching=true; discovery=StartDiscovery();
            for(int t=seconds;t>0;--t){
                token.ThrowIfCancellationRequested();
                string tip=waking>0?Lang.T("手柄在回连主机。请只按充电口旁的 SYNC，别按正面小房子。"):far>0?Lang.T("检测到 Pro 2，信号较弱。请把手柄靠近电脑。"):
                    nintendo>0?Lang.T("收到任天堂信号，等待 Switch 2 Pro 进入同步模式。"):
                    air>0?Lang.T("按住 USB-C 旁的 SYNC 小圆键。四灯闪时继续按住，直到连接成功。"):
                    t>seconds-12?Lang.T("长按 USB-C 充电口旁的小圆键，四灯滚动时继续按住，直到连接成功。"):Lang.T("未收到蓝牙广播。请检查手柄四灯是否滚动，并靠近电脑。");
                if(expected==0&&!String.IsNullOrEmpty(prior)&&scanClock.ElapsedMilliseconds<3500)tip=Lang.T("优先搜索上次的手柄，请长按 SYNC。");
                message=(expected==0?tip:Lang.T("正在找回原手柄，可长按它的 SYNC 帮助重连。"))+"\n"+(discovery==null?Lang.T("常规"):Lang.T("增强"))+Lang.T("扫描    广播  ")+air+Lang.T("     ·     任天堂  ")+nintendo+Lang.T("     ·     剩余  ")+t+Lang.T(" 秒");
                if(await Task.WhenAny(found.Task,Task.Delay(1000,token))==found.Task)return await found.Task;
            }
            token.ThrowIfCancellationRequested();
            throw new Exception(waking>0?Lang.T("手柄在找原主机。请只长按 USB-C 旁的 SYNC 键。"):far>0?Lang.T("手柄信号较弱。请靠近电脑，再长按顶部 SYNC。"):air==0?Lang.T("没有收到蓝牙广播。请检查电脑蓝牙，重新打开蓝牙后再试。"):Lang.T("收到蓝牙广播，但未找到 Pro 2。请确认按的是充电口旁的小圆键。"));
        }finally{searching=false;w.Stop();if(discovery!=null)try{discovery.Stop();}catch{}}
    }
    // A report parser consumes only the first 16 bytes. Never share a
    // scratch array across concurrent Windows notification threads.
    [ThreadStatic] static byte[] inputReport;
    void Receive(GattCharacteristic source,GattValueChangedEventArgs args){
        try {
            long arrival=Stopwatch.GetTimestamp();
            var buffer=args.CharacteristicValue;if(buffer.Length<16)return;
            var b=inputReport??(inputReport=new byte[16]);
            using(var reader=DataReader.FromBuffer(buffer))reader.ReadBytes(b);
            lock(gate){
                if(!active||source!=activeInput)return;
                physical=Physical.Read(b);
                if(capture!=null)capture.Push(physical,arrival);
                detected|=physical.Bits;
                if(study!=null)study.Add(physical);
                var routed=Route(physical,arrival);
                Pad next=freeze?new Pad():Pad.Convert(routed,letters,tune,calibration,shortcuts&&(physical.Bits&16384)!=0,physical.Bits);
                last=Environment.TickCount;
                if(LinkSample.Active(physical,calibration))lastAction=last;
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
    int lampRequest;
    public volatile string lampStatus="";
    public void RequestLamp(){if(live)Interlocked.Exchange(ref lampRequest,1);}
    internal static byte[] PlayerOne(bool extended){
        var b=new byte[extended?16:12];b[0]=9;b[1]=0x91;b[2]=1;b[3]=7;
        b[5]=(byte)(b.Length-8);b[8]=1;
        return b;
    }
    async Task SetLamp(GattCharacteristic cmd,bool extended,CancellationToken token){
        lampStatus=Lang.T("正在设置 1P 灯");
        if(cmd!=null){
            for(int i=0;i<2;i++){
                try{
                    token.ThrowIfCancellationRequested();
                    bool full=i==0?extended:!extended;
                    await SendCommand(cmd,PlayerOne(full),token,1200);
                    lampStatus=Lang.T("1P 灯指令已发送")+" ("+(full?8:4)+")";
                    return;
                }catch(OperationCanceledException){return;}
                catch(Exception){if(token.IsCancellationRequested)return;}
            }
        }
        lampStatus=Lang.T("1P 灯指令未发送成功");
    }
    static Task Write(GattCharacteristic cmd,byte id,byte sub,byte flags,CancellationToken token){
        return SendCommand(cmd,new byte[]{id,0x91,1,sub,0,4,0,0,flags,0,0,0},token,12000);
    }
    static async Task SendCommand(GattCharacteristic cmd,byte[] command,CancellationToken token,int timeout){
        using(var wr=new DataWriter()){
            wr.WriteBytes(command);
            var mode=(cmd.CharacteristicProperties&GattCharacteristicProperties.WriteWithoutResponse)!=0?GattWriteOption.WriteWithoutResponse:GattWriteOption.WriteWithResponse;
            var status=await Wait(cmd.WriteValueAsync(wr.DetachBuffer(),mode),token,timeout);
            if(status!=GattCommunicationStatus.Success)throw new Exception(Lang.T("手柄未接受初始化指令。"));
        }
    }
    // BLE rumble: leading zero, followed by two actuator blocks. The
    // high and low frequency fields are interleaved with 10-bit amplitudes.
    public static byte[] Encode(int large,int small,int percent,int sequence){
        return Stereo(large,small,percent,sequence,Tuning.Base,0);
    }
    public static byte[] Stereo(int large,int small,int percent,int sequence,Tuning tune,int only){
        var bytes=new byte[33];
        WriteStereo(bytes,large,small,percent,sequence,tune,only);
        return bytes;
    }
    internal static void WriteStereo(byte[] bytes,int large,int small,int percent,int sequence,Tuning tune,int only){
        int scale=Math.Max(0,Math.Min(100,percent))*453;
        for(int side=0;side<2;side++){
        int start=side==0?1:17;
        int l=(only==0||only==side+1)?tune.Band(large,0,side):0;
        int h=(only==0||only==side+1)?tune.Band(small,1,side):0;
        int low=(l>=255?256:l)*scale/25600;
        int high=(h>=255?256:h)*scale/25600;
        long sample=(0x187L+(high>0?tune.fx[1]:0))|((long)high<<10)|((0x112L+(low>0?tune.fx[0]:0))<<20)|((long)low<<30);

            bytes[start]=(byte)(0x50+(sequence&15));
            for(int i=0;i<15;i++)bytes[start+1+i]=(byte)(sample>>(8*(i%5)));
        }
    }
    internal readonly RumbleWake wake=new RumbleWake();
    // Emit is serialized by Rumble and its shutdown path.
    readonly byte[] packet=new byte[33];
    volatile int volumeLevel=85;
    public int gain {
        get{return volumeLevel;}
        set{if(volumeLevel!=value){volumeLevel=value;wake.Notify();}}
    }
    public volatile int mode;
    public volatile bool ready;
    public volatile string motorState=Lang.T("等待手柄连接");
    public volatile int sent;
    public volatile int gamePackets;
    public volatile bool stopped;
    int seq;
    long pulse;
    public void Pulse(){
        TestSide(0);
    }
    async Task Emit(GattCharacteristic c,int both,int volume,CancellationToken token,int only=0){
        var style=tune;
        int low=(int)Math.Round(style.Curve(2,(both&255)/255.0)*255);
        int high=(int)Math.Round(style.Curve(2,(both>>8)/255.0)*255);
        WriteStereo(packet,low,high,volume,seq++,style,only);
        using(var writer=new DataWriter()){
            writer.WriteBytes(packet);
            var mode=(c.CharacteristicProperties&GattCharacteristicProperties.WriteWithoutResponse)!=0?
                GattWriteOption.WriteWithoutResponse:GattWriteOption.WriteWithResponse;
            var status=await Wait(c.WriteValueAsync(writer.DetachBuffer(),mode),token,600);
            if(status!=GattCommunicationStatus.Success)throw new Exception(Lang.T("蓝牙写入失败 ")+status);
        }
        wave=Wave(packet);
        if(both!=0){sent++;stopped=false;}else stopped=true;
    }
    Task Rumble(GattCharacteristic c,CancellationToken token){
        if(c==null){motorState=Lang.T("手柄未提供震动通道");return Task.FromResult(0);}
        return RumbleCore((both,level,ct,side)=>Emit(c,both,level,ct,side),token);
    }
    internal async Task RumbleCore(Func<int,int,CancellationToken,int,Task> emit,CancellationToken token){
        bool running=false;
        int failures=0;
        var feel=new Feel();var envelope=new Envelope();var accent=new Accent();
        var clock=Stopwatch.StartNew();
        try{
            ready=true;
            while(!token.IsCancellationRequested){
                int volume=gain;
                int effect=wake.Read(Stopwatch.GetTimestamp());
                long stamp=Interlocked.Read(ref pulse);
                int age=TestAge(stamp,Stopwatch.GetTimestamp());
                bool test=age>=0;
                if(stamp!=0&&age==-1)Interlocked.CompareExchange(ref pulse,0,stamp);
                if(test)effect=Feel.Demo(age);
                if(!live||volume<=0){effect=0;Interlocked.Exchange(ref pulse,0);}
                effect=feel.Shape(effect,mode,clock.ElapsedMilliseconds);
                var style=tune;
                effect=envelope.Adjust(effect,style.adaptive,clock.ElapsedMilliseconds);
                effect=accent.Process(effect,style.fx,clock.ElapsedMilliseconds);
                if(effect!=0||running){
                    try{
                        if(effect!=0)running=true;
                        await emit(effect,volume,token,test?sideTest:0);
                        running=effect!=0;failures=0;
                        if(running && !test)gamePackets++;
                    }catch(OperationCanceledException){throw;}
                    catch(Exception e){
                        motorState=Lang.T("震动暂停 · ")+e.Message;
                        if(++failures>=3)return;
                    }
                    if(failures!=0){await Task.Delay(150,token);continue;}
                }
                motorState=volume==0?Lang.T("震动已关闭"):test?Lang.T("正在测试 · 轻震、低频、高频"):wake.Error!=0?
                    Lang.T("游戏反馈不可用 · ")+wake.Error:effect!=0?Lang.T("正在接收游戏震动"):
                    sent>0?Lang.T("已发送震动 · 等待下一次反馈"):Lang.T("震动已就绪");
                // Keep the existing active send cadence even during a feedback burst.
                if(running)await Task.Delay(24,token);
                else{
                    long deadline=Interlocked.Read(ref pulse);
                    await wake.Wait(RumbleWake.IdleDelay(deadline,Stopwatch.GetTimestamp()),token);
                }
            }
        }catch(OperationCanceledException){}
        catch(Exception){motorState=Lang.T("震动不可用，按键仍可使用");}
        finally{
            StopTest();ready=false;wave=0;
            if(running)try{emit(0,0,CancellationToken.None,0).GetAwaiter().GetResult();}catch{}
        }
    }


    public static bool SamePad(ulong expected,ulong incoming){return expected==0||expected==incoming;}
    public static bool Retry(bool lost,bool cancelled,int attempts){return lost&&!cancelled&&attempts<3;}
    sealed class LostInput : Exception {}
    public async Task Run(CancellationToken token){
        int build=Build();
        if(build>0&&build<19041)throw new Exception(Lang.T("请使用 Windows 10 2004 或更新的 x64 系统。"));
        Stage=Lang.T("驱动");
        using(xbox=new Xbox(wake)){
            Stage=Lang.T("蓝牙");
            message=Lang.T("正在搜索手柄，请长按顶部的 SYNC 小圆键，直到连接成功。");
            // Resume only the pre-sleep controller. Try its cached BLE address first.
            bool resume=target!=0;
            ulong addr=resume?target:await Scan(90,token);
            target=addr;
            if(!String.IsNullOrEmpty(Preferences.Location)){
                calibrationFile=Calibration.FileFor(Path.GetDirectoryName(Preferences.Location),addr);
                corrections=new HealthProfile(calibrationFile,Calibration.Load(calibrationFile));
                calibration=corrections.Active;
            }
            int attempts=0;
            while(true){
                token.ThrowIfCancellationRequested();
                ResetSession();
                attempts++;
                message=((recovering||resume)?Lang.T("正在重连原手柄…  "):Lang.T("已找到手柄，继续按住 SYNC，正在建立连接…  "))+attempts+" / 3";
                try{
                    await Open(addr,attempts,token);
                    return;
                }catch(OperationCanceledException){throw;}
                catch(Exception error){
                    token.ThrowIfCancellationRequested();
                    if(error is LostInput){
                        recovering=true;attempts=0;
                    }else if(!Retry(!attached||recovering,token.IsCancellationRequested,attempts))throw;
                }
                if(resume&&!attached){
                    resume=false;Stage=Lang.T("蓝牙");
                    addr=await Scan(90,token,target);attempts=0;continue;
                }
                resume=false;
                if(recovering){
                        message=Lang.T("输入中断，正在重连。需要时请长按原手柄的 SYNC。");
                        await Task.Delay(900,token);
                        if(attempts==1){
                            try{await Scan(20,token,addr);}
                            catch(OperationCanceledException){throw;}
                            catch(Exception){token.ThrowIfCancellationRequested();} // Direct retry even without a new advertisement.
                        }
                    }else{
                        message=Lang.T("请继续按住 SYNC，正在重试。");
                        await Task.Delay(1200,token);
                    }
            }
        }
    }
    bool attached;
    async Task Open(ulong addr,int attempt,CancellationToken token){

            Stage=Lang.T("蓝牙服务");
            var request=attempt!=2||addrType==BluetoothAddressType.Unspecified?BluetoothLEDevice.FromBluetoothAddressAsync(addr):BluetoothLEDevice.FromBluetoothAddressAsync(addr,addrType);
            using(var dev=await Wait(request,token)){
                if(dev==null)throw new Exception(Lang.T("手柄已离线，请再次长按 SYNC。"));
                GattSession link=null;
                var performance=new LinkPreference(dev);
                try{
                if(attempt!=3){
                    link=await Wait(GattSession.FromDeviceIdAsync(dev.BluetoothDeviceId),token);
                    if(link!=null && link.CanMaintainConnection)link.MaintainConnection=true;
                }
                var result=await Wait(dev.GetGattServicesAsync(BluetoothCacheMode.Uncached),token);
                if(result.Status==GattCommunicationStatus.Unreachable && link!=null){
                    message=Lang.T("已找到 Pro 2，等候蓝牙响应。请继续按住 SYNC。");
                    for(int j=0;j<22 && link.SessionStatus!=GattSessionStatus.Active;j++)await Task.Delay(130,token);
                    result=await Wait(dev.GetGattServicesAsync(BluetoothCacheMode.Uncached),token);
                }
                if(result.Status!=GattCommunicationStatus.Success)throw new Exception(Lang.T("蓝牙服务没有响应。")+result.Status);
                GattCharacteristic input=null,cmd=null,motor=null,power=null;
                var motorStop=CancellationTokenSource.CreateLinkedTokenSource(token);
                Task feedback=null,powerTask=null,lampTask=null;
                long lampAt=-1;
                bool manualExtended=false;
                lampStatus="";Interlocked.Exchange(ref lampRequest,0);
                try{
                    foreach(var service in result.Services){
                        var list=await Wait(service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached),token);
                        if(list.Status!=GattCommunicationStatus.Success)continue;
                        foreach(var c in list.Characteristics){
                            if(c.Uuid==new Guid("7492866c-ec3e-4619-8258-32755ffcc0f9"))power=c;
                            if(c.Uuid==new Guid("cc483f51-9258-427d-a939-630c31f72b05"))motor=c;
                            if(c.Uuid==new Guid("ab7de9be-89fe-49ad-828f-118f09df7fd2"))input=c;
                            if(c.Uuid==new Guid("649d4ac9-8eb7-4e6c-af44-1ea54fe5f005"))cmd=c;
                        }
                        if(cmd!=null&&input!=null&&motor!=null&&power!=null)break;
                    }
                    if(input==null)throw new Exception(Lang.T("找不到 Pro 2 输入通道。请断开其他连接，再重新搜索。"));
                    message=Lang.T("蓝牙已接通，请松开 SYNC，保持摇杆居中…");
                    if(cmd!=null)try{
                        await Write(cmd,12,2,47,token);
                        await Task.Delay(500,token);
                        await Write(cmd,12,4,47,token);
                    }catch(OperationCanceledException){throw;}catch(Exception){/* Notification-only firmware. */}
                    token.ThrowIfCancellationRequested();
                    Stage=Lang.T("虚拟手柄");
                    if(!attached){xbox.Attach();attached=true;xbox.Listen();}
                    Stage=Lang.T("按键数据");
                    lock(gate){activeInput=input;active=true;last=Environment.TickCount;}
                    input.ValueChanged+=Receive;
                    var status=await Wait(input.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify),token);
                    if(status!=GattCommunicationStatus.Success)throw new Exception(Lang.T("无法订阅按键数据，请重新连接。")+status);
                    powerTask=WatchBattery(power,motorStop.Token);
                    feedback=Rumble(motor,motorStop.Token);
                    var elapsed=Stopwatch.StartNew();
                    while(true){
                        await Task.Delay(80,token);
                        MonitorLink(performance,elapsed.ElapsedMilliseconds);
                        lock(gate){
                            int gap=unchecked(Environment.TickCount-last);
                            if(failures>=5)throw new Exception(Lang.T("虚拟手柄传输中断，请重新连接。"));
                            if(reports==0){
                                if(gap>6000)throw new Exception(Lang.T("已连接，但未收到按键数据。请关掉其他手柄工具后重试。"));
                                continue;
                            }
                            if(gap>400){
                                AbortExam();gesture.Reset();commands=chord=0;StopTest();if(live){linkStats.Breaks++;xbox.Update(new Pad());}live=false;current=new Pad();
                                message=Lang.T("信号中断，正在等待手柄恢复…");
                                if(gap>3000)throw new LostInput();
                            }else if(!live){
                                if(linkStats.First<0)linkStats.First=linkStats.Clock.ElapsedMilliseconds;else linkStats.Recoveries++;
                                lampAt=elapsed.ElapsedMilliseconds+1200;
                                lastAction=Environment.TickCount;live=true;wake.Notify();recovering=false;message=Lang.T("已收到输入，请松开 SYNC。游戏时保持助手运行。");
                            }
                        }
                        // A new input session can reset the LEDs. Only write after input
                        // settles. Never block forwarding or the signal watchdog on LED I/O.
                        if(live&&(lampTask==null||lampTask.IsCompleted)){
                            bool manual=Interlocked.Exchange(ref lampRequest,0)!=0;
                            if(manual||(lampAt>=0&&elapsed.ElapsedMilliseconds>=lampAt)){
                                lampAt=-1;
                                lampTask=SetLamp(cmd,!manual||manualExtended,motorStop.Token);
                                if(manual)manualExtended=!manualExtended;
                            }
                        }
                    }
                }finally{
                    lock(gate){
                        AbortExam();gesture.Reset();commands=chord=0;StopTest();active=false;activeInput=null;live=false;current=new Pad();study=null;freeze=false;physical=new Physical();
                        if(attached)try{xbox.Update(current);}catch{}
                    }
                    motorStop.Cancel();
                    if(feedback!=null)try{feedback.GetAwaiter().GetResult();}catch{}
                    if(powerTask!=null)try{powerTask.GetAwaiter().GetResult();}catch{}
                    if(lampTask!=null)try{lampTask.GetAwaiter().GetResult();}catch{}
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



partial class Window : Form {
    Tuning tuning=Tuning.Base;
    Studio studio;
    bool applying;
    void OpenStudio(){
        if(studio==null||studio.IsDisposed){studio=new Studio(this);studio.Show(this);}
        else{studio.WindowState=FormWindowState.Normal;studio.Activate();}
    }
    [DllImport("user32.dll")]static extern bool SetProcessDPIAware();
    readonly Color ink=Color.FromArgb(235,242,251), faint=Color.FromArgb(162,180,202), mint=Color.FromArgb(94,235,191), card=Color.FromArgb(29,41,58);
    readonly Button pulseBtn=new Button();
    readonly CheckBox enabled=new CheckBox();
    readonly TrackBar power=new TrackBar();
    int Strength(){return enabled.Checked?power.Value:0;}
    void SyncGain(){
        if(session!=null){session.gain=Strength();if(Strength()==0)session.StopTest();}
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
    string idle=Lang.T("拔掉线，点击「开始连接」。长按 USB-C 插口旁的 SYNC 小圆键，四灯滚动时继续按住，显示已连接后松开。");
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
        return new Preferences{Tune=tuning,Level=power.Value,Mode=selected,Vibration=enabled.Checked,Letters=byLetter.Checked,Fast=quick.Checked};
    }
    void SelectMode(int index){
        selected=index;
        for(int i=0;i<feelButtons.Length;i++){
            var button=feelButtons[i];
            button.BackColor=i==selected?Color.FromArgb(27,77,74):card;
            button.ForeColor=i==selected?mint:ink;
            button.FlatAppearance.BorderSize=i==selected?Math.Max(1,S(1)):0;
            button.FlatAppearance.BorderColor=mint;
            button.AccessibleName=Preferences.Names[i]+(i==selected?Lang.T(" 已选"):"");
        }
        UpdatePrefs();
    }
    void UpdatePrefs(){
        if(applying)return;
        if(session!=null){session.tune=tuning;session.fast=quick.Checked;session.mode=selected;session.letters=byLetter.Checked;}
        SyncGain();
        var options=Current();
        prefText=options.Same(defaults)?Lang.T("当前设置与默认值一致"):Lang.T("仅本次生效，保存后下次沿用");
        prefError=false;
        if(studio!=null&&!studio.IsDisposed)studio.Sync();
        if(hub!=null&&!hub.IsDisposed)hub.Sync();
        Invalidate();
    }
    void Apply(Preferences options){
        applying=true;tuning=options.Tune;
        power.Value=options.Level;
        enabled.Checked=options.Vibration;
        byLetter.Checked=options.Letters;
        quick.Checked=options.Fast;
        applying=false;SelectMode(options.Mode);
    }
    void SaveDefaults(){
        var options=Current();
        try{
            options.Save(prefFile);
            defaults=options;prefError=false;
            prefText=Lang.T("已保存 · ")+Preferences.Names[selected]+" · "+(Strength()>0?Strength()+"%":Lang.T("震动关闭"))+
                (byLetter.Checked?Lang.T(" · 字母"):Lang.T(" · 位置"));
        }catch{
            prefError=true;prefText=Lang.T("无法保存，当前设置仍可用");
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
        MakeButton(resetBtn,292,114,Lang.T("恢复初始"),false);
        resetBtn.SetBounds(S(292),S(540),S(114),S(36));
        resetBtn.BackColor=card;
        resetBtn.Click+=(s,e)=>{profile="";Apply(new Preferences());};
        MakeButton(saveBtn,417,133,Lang.T("设为默认"),false);
        saveBtn.SetBounds(S(417),S(540),S(133),S(36));
        saveBtn.ForeColor=mint;
        saveBtn.Click+=(s,e)=>SaveDefaults();
        enabled.CheckedChanged+=(s,e)=>UpdatePrefs();
        power.ValueChanged+=(s,e)=>UpdatePrefs();
        byLetter.CheckedChanged+=(s,e)=>UpdatePrefs();
        quick.CheckedChanged+=(s,e)=>UpdatePrefs();
        Apply(defaults);
        if(bad){prefError=true;prefText=Lang.T("读取失败，已加载初始值");}
    }

    public Window():this(Preferences.Location){}
    internal Window(string file){
        prefFile=file;config=Settings.Load(OptionsFile);Lang.Code=config.Language;
        try{if(File.Exists(PersonalPath)&&new FileInfo(PersonalPath).Length<32)int.TryParse(File.ReadAllText(PersonalPath),out accent);}catch{}
        if(accent<0||accent>2)accent=0;
        if(accent==1)mint=Color.FromArgb(130,205,255);
        if(accent==2)mint=Color.FromArgb(212,178,255);
        using(Graphics g=CreateGraphics())scale=Math.Min(g.DpiX/96f,Math.Max(.85f,(Screen.FromControl(this).WorkingArea.Height-64)/693f));
        Text=Lang.T("Pro2Link 蓝牙手柄助手  2.4.0"); BackColor=Color.FromArgb(15,24,37);
        AutoScaleMode=AutoScaleMode.None;FormBorderStyle=FormBorderStyle.FixedSingle;
        MaximizeBox=false; StartPosition=FormStartPosition.CenterScreen;
        ClientSize=new Size(S(578),S(687));DoubleBuffered=true;
        body=F(14,false); title=F(25,true); small=F(13,false); bold=F(15,true);
        MakeButton(start,28,324,Lang.T("开始连接"),true);MakeButton(test,364,186,Lang.T("Windows 手柄测试"),false);
        enabled.SetBounds(S(30),S(373),S(109),S(34));enabled.ForeColor=ink;enabled.Font=body;
        enabled.Text=Lang.T("手柄震动");enabled.Checked=true;enabled.Cursor=Cursors.Hand;
        Controls.Add(enabled);
        power.Minimum=0;power.Maximum=100;power.Value=85;power.TickStyle=TickStyle.None;
        power.LargeChange=10;power.SmallChange=5;power.AutoSize=false;
        power.SetBounds(S(132),S(379),S(187),S(29));power.BackColor=BackColor;power.Cursor=Cursors.Hand;
        power.AccessibleName=Lang.T("震动强度");Controls.Add(power);
        MakeButton(pulseBtn,407,143,Lang.T("测试震动"),false);
        pulseBtn.SetBounds(S(407),S(365),S(143),S(33));
        var note=new Label{Text=Lang.T("点击后 2 秒开始试震"),Font=small,ForeColor=faint,TextAlign=ContentAlignment.MiddleCenter};
        note.SetBounds(S(397),S(398),S(163),S(21));Controls.Add(note);
        pulseBtn.Click+=(s,e)=>{if(session!=null){if(session.Phase!=-1)session.StopTest();else session.Pulse();}};

        byLetter.Bounds=new Rectangle(S(29),S(304),S(305),S(30));
        byLetter.ForeColor=ink;byLetter.Font=body;byLetter.Text=Lang.T("按键帽字母映射 ABXY");byLetter.Cursor=Cursors.Hand;
        Controls.Add(byLetter);
        quick.Bounds=new Rectangle(S(361),S(304),S(190),S(30));
        quick.ForeColor=mint;quick.Font=body;quick.Text=LinkPreference.Available?Lang.T("智能低延迟"):Lang.T("系统默认 · 兼容");quick.Enabled=LinkPreference.Available;quick.Cursor=Cursors.Hand;
        Controls.Add(quick);
        var edit=new Button();MakeButton(edit,300,121,Lang.T("手柄调校"),false);
        edit.SetBounds(S(174),S(20),S(123),S(36));edit.ForeColor=mint;
        edit.Click+=(s,e)=>OpenStudio();
        var tools=new Button();MakeButton(tools,309,117,Lang.T("工具箱"),false);
        tools.SetBounds(S(309),S(20),S(117),S(36));tools.Click+=(s,e)=>OpenHub();
        SetupPrefs();SetupTray();Extras();
        start.Click+=async(s,e)=>{restart=false;if(stop!=null){start.Enabled=false;stop.Cancel();}else await Connect();};
        test.Click+=(s,e)=>{try{Process.Start(System.IO.Path.Combine(Environment.SystemDirectory,"control.exe"),"joy.cpl");}catch{MessageBox.Show(Lang.T("按 Win + R，输入 joy.cpl 并回车。"));}};
        VisibleChanged+=(s,e)=>{timer.Interval=Visible?40:250;};
        timer.Interval=40;timer.Tick+=(s,e)=>{
            if(session!=null){
                if(session.live&&!stored)TrackLink();
                bool hidden=!Visible||WindowState==FormWindowState.Minimized;
                TrayStatus();
                if(hidden&&!diagnostic)return;
                pulseBtn.Enabled=session.live&&session.ready&&Strength()>0;
                pulseBtn.Text=session.Caption(Lang.T("测试震动"),-1);
                if(session.sent>0)feedbackLogged=true;
                if(session.gamePackets>0)gameLogged=true;
                if(session.stopped)zeroLogged=true;
                string info=session.message;
                if(diagnostic&&session.live&&session.lampStatus.Length>0)info+=" · "+session.lampStatus;
                if(diagnostic&&(session.Detected&0x03004000)==0x03004000)info+=Lang.T(" · 扩展三键均已检测");
                var powerInfo=session.battery;
                if(powerInfo!=null)info+=" · "+powerInfo.Label;
                if(session.live && session.ready)info+=Lang.T(" · 震动就绪");
                if(feedbackLogged)info+=Lang.T(" · 已写入震动");
                if(gameLogged)info+=Lang.T(" · 收到游戏反馈");
                if(zeroLogged)info+=Lang.T(" · 已写入停止");
                if(session.motorState.Contains(Lang.T("失败"))||session.motorState.Contains(Lang.T("不可用"))||session.motorState.Contains(Lang.T("未提供")))info+=" · "+session.motorState;
                Record(session.searching?Lang.T("正在搜索"):info);
                if(diagnostic && prevMetrics!=session.metrics){
                    prevMetrics=session.metrics;
                    try{File.AppendAllText(Path.Combine(Environment.CurrentDirectory,"Pro2-session.log"),DateTime.Now.ToString("HH:mm:ss")+"  "+prevMetrics+Environment.NewLine);}catch{}
                }
                string caption=session.live?Lang.T("断开连接"):Lang.T("停止连接");
                if(start.Text!=caption)start.Text=caption;
                if(hidden)return;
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
            timer.Stop();restart=false;shut=true;Disarm();
            if(stop!=null){
                closing=true; e.Cancel=true; start.Enabled=false; stop.Cancel();
            }
        };
    }
    readonly NotifyIcon tray=new NotifyIcon();
    readonly CancellationTokenSource inspect=new CancellationTokenSource();
    bool wasRecovering;
    void RestoreWindow(){
        Show();WindowState=FormWindowState.Normal;Activate();
    }
    void TrayStatus(){
        string text=session==null?Lang.T("未连接"):session.recovering?Lang.T("重连中"):session.live?Lang.T("已连接"):Lang.T("连接中");
        var b=session==null||!session.live?null:session.battery;
        string label="Pro2Link · "+text+(b==null?"":" · "+b.Label);
        if(tray.Text!=label)tray.Text=label;
        PaintBattery(b);
        if(b!=null&&!b.Low)warning=0;
        if(b!=null&&b.Low&&warning<(b.Bars<=1?2:1)){
            warning=b.Bars<=1?2:1;
            tray.ShowBalloonTip(5000,warning==2?Lang.T("电量即将耗尽"):Lang.T("Pro2Link · 手柄电量低"),b.Label+Lang.T("，请及时充电。"),ToolTipIcon.Warning);
        }
        if(session!=null&&wasRecovering!=session.recovering){
            wasRecovering=session.recovering;
            if(!Visible&&wasRecovering)tray.ShowBalloonTip(4000,"Pro2Link",Lang.T("正在重连，必要时长按原手柄的 SYNC。"),ToolTipIcon.Info);
        }
    }
    void SetupTray(){
        var menu=new ContextMenuStrip();
        menu.Items.Add(Lang.T("打开 Pro2Link"),null,(s,e)=>RestoreWindow());
        var action=menu.Items.Add(Lang.T("开始连接"),null,(s,e)=>{restart=false;if(stop==null){RestoreWindow();start.PerformClick();}else stop.Cancel();});
        menu.Opening+=(s,e)=>action.Text=stop==null?Lang.T("开始连接"):session!=null&&session.live?Lang.T("断开连接"):Lang.T("停止连接");
        AddTray(menu);
        menu.Items.Add(Lang.T("退出"),null,(s,e)=>Close());
        tray.ContextMenuStrip=menu;tray.Icon=SystemIcons.Application;
        tray.DoubleClick+=(s,e)=>RestoreWindow();TrayStatus();tray.Visible=true;
        Resize+=(s,e)=>{if(WindowState==FormWindowState.Minimized&&tray.Visible)Hide();};
        FormClosed+=(s,e)=>{inspect.Cancel();tray.Visible=false;tray.Dispose();if(batteryIcon!=null)batteryIcon.Dispose();menu.Dispose();timer.Dispose();inspect.Dispose();};
        Shown+=async(s,e)=>{
            if(stop!=null)return;
            var token=inspect.Token;
            try{
                string report=await Task.Run(()=>Bridge.Inspect(token));
                if(!token.IsCancellationRequested&&!IsDisposed&&stop==null){idle=report;Record(report.Replace("\n"," "));Invalidate();}
            }catch{}
        };
    }
    static bool diagnostic;
    string prev="";
    void Record(string msg){
        if(!diagnostic||prev==msg)return;
        prev=msg;
        try{System.IO.File.AppendAllText(System.IO.Path.Combine(Environment.CurrentDirectory,"Pro2-session.log"),DateTime.Now.ToString("HH:mm:ss")+"  "+msg+Environment.NewLine);}catch{}
    }
    async Task Connect(ulong expected=0){
        if(stop!=null||shut)return;restart=false;lastFault="";
        inspect.Cancel();stored=idleStop=wasRecovering=false;warning=0;
        stop=new CancellationTokenSource();prevMetrics="";session=new Bridge{target=expected,prior=config.Remember?config.Last:"",shortcuts=config.Chords,tune=tuning,compare=compare,fast=quick.Checked,letters=byLetter.Checked,gain=Strength(),mode=selected};feedbackLogged=gameLogged=zeroLogged=false;
        var run=session;var token=stop.Token;failed=false;timer.Start();Invalidate();
        try{await Task.Run(()=>run.Run(token));}
        catch(Exception ex){
            if(token.IsCancellationRequested)idle=idleStop?Lang.T("长时间未操作，已自动断开。"):Lang.T("已停止。重新连接时，请再次长按手柄顶部 SYNC 键。");
            else{failed=true;lastFault=run.Stage+"  0x"+ex.HResult.ToString("X8")+"   "+run.Counters;idle="【"+run.Stage+"】"+ex.Message+(ex.GetType()==typeof(Exception)?"":"  (0x"+ex.HResult.ToString("X8")+")");}
        }
        finally{
            Disarm();FinishLink(run);Record(idle);timer.Stop();stop.Dispose();stop=null;session=null;pulseBtn.Enabled=false;pulseBtn.Text=Lang.T("测试震动");TrayStatus();
            if(!Visible&&failed&&!closing&&!sleeping)tray.ShowBalloonTip(5000,Lang.T("Pro2Link · 连接中断"),idle,ToolTipIcon.Warning);
            if(!IsDisposed){start.Text=Lang.T("开始连接");start.Enabled=true;Invalidate();if(closing)Close();}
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
        TextAt(g,Lang.T("Switch 2 Pro   /   XInput    ·    非官方工具"),30,62,345,24,body,faint);
        var charge=online?session.battery:null;
        if(online)TextAt(g,charge==null?Lang.T("电量未知"):charge.Label,392,62,173,24,body,charge==null?faint:charge.Low?Color.FromArgb(255,183,95):mint);
        using(Brush b=new SolidBrush(accent))g.FillEllipse(b,S(459),S(38),S(10),S(10));
        TextAt(g,failed?Lang.T("待重试"):online?Lang.T("已连接"):session==null?Lang.T("未连接"):session.recovering?Lang.T("重连中"):session.searching?Lang.T("搜索中"):Lang.T("连接中"),478,32,97,29,Lang.Code==2?small:bold,accent);
        using(Brush b=new SolidBrush(card)){
            g.FillRectangle(b,S(28),S(101),S(522),S(79));
            g.FillRectangle(b,S(28),S(193),S(522),S(108));
        }
        if(online){
            TextAt(g,session.timing.Length==0?Lang.T("已连接，正在采样…"):session.timing,44,111,491,46,body,ink);
            TextAt(g,Lang.T("输入通知间隔 · 不含游戏渲染和屏幕延迟"),44,155,490,21,small,faint);
        }else TextAt(g,session==null?idle:session.message,45,109,490,69,body,ink);
        var p=online?session.Snapshot():new Pad();
        Stick(g,87,p.lx,p.ly,Lang.T("左摇杆"));Stick(g,179,p.rx,p.ry,Lang.T("右摇杆"));
        TextAt(g,Lang.T("Xbox 按键输出"),244,213,284,22,small,faint);
        TextAt(g,online?p.Keys():Lang.T("连接后按键或移动摇杆"),244,243,288,52,bold,online?mint:ink);
        TextAt(g,Array.Exists(tuning.Mapping,n=>n!=0)?Lang.T("自定义映射已生效  ·  未指定的按键跟随当前布局"):byLetter.Checked?Lang.T("按字母  ·  手柄 A → 游戏 A，B → B，X → X，Y → Y"):Lang.T("按位置  ·  手柄 B → 游戏 A，A → B，Y → X，X → Y"),30,338,522,25,small,faint);
        TextAt(g,Strength()+"%",332,380,70,28,bold,Strength()>0?mint:faint);
        string motor=Strength()==0?Lang.T("震动已关闭"):!online?Lang.T("连接后可依次测试轻震、低频和高频"):session.motorState;
        TextAt(g,Preferences.Hints[selected],30,468,520,28,body,ink);
        TextAt(g,motor,30,496,520,26,small,online&&Strength()>0?mint:faint);
        using(var line=new Pen(card,Math.Max(1,S(1))))g.DrawLine(line,S(28),S(528),S(550),S(528));
        TextAt(g,prefText,30,549,257,40,small,prefError?Color.FromArgb(255,180,122):faint);
        TextAt(g,Lang.T("Steam → 设置 → 控制器    ·    最小化到托盘，双击恢复    ·    关闭将断开"),29,653,530,27,small,faint);
    }
    [STAThread]static void Main(string[] args){
        SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        bool first;
        // Share the existing lock so an older build cannot claim the same controller.
        using(var mutex=new Mutex(true,@"Local\Pro2SteamBle_v1",out first)){
            if(!first){MessageBox.Show(Lang.T("助手已运行，请双击任务栏托盘图标恢复窗口。"));return;}
            Preferences.Portable=Array.IndexOf(args,"--portable")>=0||File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"portable.flag"));
            Lang.Code=Settings.Load(Path.Combine(Path.GetDirectoryName(Preferences.Location)??"","options-v2.ini")).Language;
            if(Array.IndexOf(args,"--restore")>=0){RestoreOnLaunch();return;}
            var main=new Window();
            if(!File.Exists(main.prefFile)&&!File.Exists(main.OptionsFile)&&!File.Exists(main.PersonalPath)&&!File.Exists(Preferences.LegacyLocation)){
                main.Shown+=(s,e)=>{
                    if(!main.Visible)return;
                    main.tray.ShowBalloonTip(8000,"Pro2Link",GuideText(),ToolTipIcon.Info);
                    try{Preferences.Atomic(main.PersonalPath,new[]{"0"});}catch{}
                };
            }
            compare=Array.IndexOf(args,"--compare")>=0;
            diagnostic=Array.IndexOf(args,"--diagnose")>=0;
            main.connectOnLaunch=Array.IndexOf(args,"--connect")>=0;
            Application.Run(main);
        }
    }
}

