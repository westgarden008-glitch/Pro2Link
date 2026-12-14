using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
using Windows.Foundation;

// Avoid linking Windows 11-only types even in fields or method signatures.
sealed class LinkPreference : IDisposable {
    readonly BluetoothLEDevice device;
    object request;
    public static bool Available {
        get { try{return typeof(BluetoothLEDevice).GetMethod("RequestPreferredConnectionParameters")!=null;}catch{return false;} }
    }
    public LinkPreference(BluetoothLEDevice dev){device=dev;}
    public bool Start(){
        Dispose();
        try{
            MethodInfo method=typeof(BluetoothLEDevice).GetMethod("RequestPreferredConnectionParameters");
            if(method==null)return false;
            Type t=method.GetParameters()[0].ParameterType;
            object value=t.GetProperty("ThroughputOptimized").GetValue(null,null);
            request=method.Invoke(device,new object[]{value});
            return request!=null;
        }catch{Dispose();return false;}
    }
    public string Status(){
        if(request==null)return "default";
        try{return request.GetType().GetProperty("Status").GetValue(request,null).ToString();}catch{return "unknown";}
    }
    public double Interval(){
        try{
            var method=typeof(BluetoothLEDevice).GetMethod("GetConnectionParameters");
            if(method==null)return 0;
            object p=method.Invoke(device,null);
            return Convert.ToDouble(p.GetType().GetProperty("ConnectionInterval").GetValue(p,null))*1.25;
        }catch{return 0;}
    }
    public void Dispose(){
        var old=request as IDisposable;
        request=null;
        if(old!=null)try{old.Dispose();}catch{}
    }
}

sealed class Battery {
    public readonly int Bars;
    public readonly bool External,Charging;
    Battery(int raw){Bars=(raw>>2)&15;External=(raw&1)!=0;Charging=(raw&2)!=0;}
    public bool Low { get{return Bars<=2&&!External&&!Charging;} }
    public string Label {get{return (Low?Lang.T("低电量 "):Lang.T("电量 "))+Bars+"/9"+(Charging?Lang.T(" · 充电中"):External?Lang.T(" · 已插电"):"");}}
    public static Battery Parse(int length,byte status){
        var b=new Battery(status);
        return length>=11 && b.Bars<=9?b:null;
    }
}

enum Policy { Default, NativeOnly, Baseline, Trial, Keep, Revert }
sealed class Trial {
    public Policy State;
    public PacketStats Original;
    public string Label {
        get{
            switch(State){
                case Policy.NativeOnly:return Lang.T("兼容模式");
                case Policy.Baseline:return Lang.T("智能 · 测默认");
                case Policy.Trial:return Lang.T("智能 · 测优化");
                case Policy.Keep:return Lang.T("智能 · 已优化");
                case Policy.Revert:return Lang.T("智能 · 用默认");
                default:return Lang.T("系统默认");
            }
        }
    }
    public static bool Enough(PacketStats p){return p!=null && p.Gaps.Length>=60 && p.Mean*p.Gaps.Length>=3800;}
    // Prefer tighter tails and fewer long gaps over bursts of notifications.
    public static bool Improved(PacketStats a,PacketStats b){
        if(!Enough(a)||!Enough(b))return false;
        if(b.Mean>a.Mean*1.05||b.P95>a.P95*1.04||b.Peak>Math.Max(40,a.Peak+10))return false;
        if(b.Slow>a.Slow)return false;
        return b.P95<a.P95*0.92 || b.Mean<a.Mean*0.90 || b.Slow+1<a.Slow;
    }
    public void Reset(bool enabled,bool supported){
        State=!enabled?Policy.Default:!supported?Policy.NativeOnly:Policy.Baseline;
        Original=null;
    }
    public bool Measuring {get{return State==Policy.Baseline||State==Policy.Trial;}}
    public void Observe(PacketStats sample,Func<bool> start,Action release){
        if(State==Policy.Baseline){
            Original=sample;
            State=Enough(sample)&&start()?Policy.Trial:Policy.Revert;
        }else if(State==Policy.Trial){
            State=Improved(Original,sample)?Policy.Keep:Policy.Revert;
            if(State==Policy.Revert)release();
        }
    }
}

sealed partial class Bridge {
    public volatile bool fast=true;
    public bool compare;
    public volatile string timing="",metrics="",health="";
    public volatile Battery battery;
    public volatile bool recovering;
    readonly InputStats stats=new InputStats();
    readonly Trial trial=new Trial();
    long phaseStart,windowStart,ignoreUntil,refresh,lastRateTime;
    int period,rateBase;
    bool? requested;
    string summary="",rate="";
    void ResetSession(){
        lock(gate){
            recent=null;trace=new GapTrace();round=null;wave=0;commands=chord=0;active=false;current=new Pad();reports=failures=lastSend=0;
            stats.Clear();live=false;
        }
        requested=null;rateBase=0;lastRateTime=0;phaseStart=0;refresh=0;period=0;
        summary=timing=metrics=health=rate="";
        battery=null;ready=false;motorState=Lang.T("等待手柄连接");
        sent=gamePackets=0;stopped=false;
        Interlocked.Exchange(ref pulse,0);
    }
    static string Ms(double n){return n.ToString("0.#");}
    public static string Quality(PacketStats p){
        if(p==null||p.Gaps.Length<60)return Lang.T("样本不足");
        if(p.Peak>=100 || p.Slow>=3)return Lang.T("波动较大");
        if(p.Slow>0 || p.P95>=25)return Lang.T("偶有波动");
        return Lang.T("平稳");
    }
    void MonitorLink(LinkPreference link,long ms){
        if(!live)return;
        if(!requested.HasValue)phaseStart=ms;
        if(requested!=fast){
            requested=fast;link.Dispose();
            trial.Reset(requested.Value,LinkPreference.Available);
            windowStart=ms;ignoreUntil=ms+1800;refresh=0;
            summary=health="";recent=null;
            lock(gate){stats.Clear();}
        }
        if(ms<refresh)return;
        refresh=ms+250;
        if(ms-lastRateTime>=1000){
            int observed=reports;
            rate=((observed-rateBase)*1000.0/(ms-lastRateTime)).ToString("0")+" Hz";
            rateBase=observed;lastRateTime=ms;
        }
        if(ms<ignoreUntil){
            lock(gate){stats.Clear();}
        }else if(ms-windowStart>=(trial.State==Policy.Baseline&&compare?13500:trial.Measuring?7000:5000)){
            PacketStats batch;
            lock(gate){batch=stats.Take();}
            if(batch!=null){
                batch.Compute();recent=batch;
                summary=Lang.T("均值 ")+Ms(batch.Mean)+"   P95 "+Ms(batch.P95)+Lang.T("   最长 ")+Ms(batch.Peak)+" ms";
                health=Quality(batch);
                metrics=String.Format("#{0} {1} interval={2} status={3} {4}",++period,trial.Label,link.Interval(),link.Status(),batch.Line());
            }
            var old=trial.State;
            trial.Observe(batch,link.Start,link.Dispose);
            if(old!=trial.State && trial.State!=Policy.Keep){
                summary=health="";ignoreUntil=ms+1800;
                lock(gate){stats.Clear();}
            }
            windowStart=ms;
        }
        double interval=link.Interval();
        timing=trial.Label+"    ·    "+(rate==""?Lang.T("采样中"):rate)+(interval>0?Lang.T("    ·    连接间隔 ")+Ms(interval)+" ms":"")+
            (health==""?"":"    ·    "+health)+"\n"+(summary==""?Lang.T("正在统计输入通知间隔…"):summary);
    }

    // Only inspect the power byte of the auxiliary status report. Never retain payloads.
    async Task WatchBattery(GattCharacteristic c,CancellationToken ct){
        if(c==null||(c.CharacteristicProperties&GattCharacteristicProperties.Notify)==0)return;
        try{
            while(!ct.IsCancellationRequested){
                var next=new TaskCompletionSource<Battery>(TaskCreationOptions.RunContinuationsAsynchronously);
                Windows.Foundation.TypedEventHandler<GattCharacteristic,GattValueChangedEventArgs> onStatus=(s,e)=>{
                    try{
                        int len=(int)e.CharacteristicValue.Length;
                        if(len<11||next.Task.IsCompleted)return;
                        using(var reader=DataReader.FromBuffer(e.CharacteristicValue)){
                            reader.ReadByte();
                            var value=Battery.Parse(len,reader.ReadByte());
                            if(value!=null)next.TrySetResult(value);
                        }
                    }catch{}
                };
                c.ValueChanged+=onStatus;
                bool off=false;
                try{
                    if(await Wait(c.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify),ct,1400)!=GattCommunicationStatus.Success)return;
                    if(await Task.WhenAny(next.Task,Task.Delay(1200,ct))==next.Task)
                        battery=await next.Task;
                    else battery=null;
                }finally{
                    c.ValueChanged-=onStatus;
                    try{off=Wait(c.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.None),CancellationToken.None,800).GetAwaiter().GetResult()==GattCommunicationStatus.Success;}catch{}
                }
                if(!off)return;
                await Task.Delay(180000,ct);
                while(!ct.IsCancellationRequested && (!live || xbox.motors!=0))await Task.Delay(2000,ct);
            }
        }catch(OperationCanceledException){}catch{battery=null;}
    }

    [DllImport("ntdll.dll",CharSet=CharSet.Unicode)]
    static extern int RtlGetVersion(IntPtr info);
    public static int Build(){
        var mem=Marshal.AllocHGlobal(284);
        try{
            Marshal.Copy(new byte[284],0,mem,284);Marshal.WriteInt32(mem,284);
            return RtlGetVersion(mem)==0?Marshal.ReadInt32(mem,12):0;
        }catch{return 0;}finally{Marshal.FreeHGlobal(mem);}
    }
    public static async Task<string> Inspect(CancellationToken ct){
        int build=Build();
        if(build>0&&build<19041)return Lang.T("请使用 Windows 10 2004 或更新的 x64 系统。");
        string os=build>=22000?"Windows 11":build>=19041?"Windows 10":"Windows";
        string driver=Xbox.DriverPath()==null?Lang.T("未检测到 ViGEmBus，请按使用说明安装或检查驱动。"):Lang.T("ViGEmBus 已检测到");
        string ble;
        try{
            var adapter=await Wait(BluetoothAdapter.GetDefaultAsync(),ct,3000);
            if(adapter==null||!adapter.IsLowEnergySupported)ble=Lang.T("未找到 BLE 适配器");
            else{
                var radio=await Wait(adapter.GetRadioAsync(),ct,3000);
                ble=radio!=null&&radio.State==Windows.Devices.Radios.RadioState.Off?Lang.T("蓝牙已关闭"):radio==null?Lang.T("蓝牙状态未知"):Lang.T("BLE 可用");
            }
        }catch{ble=Lang.T("无法确认蓝牙状态");}
        return os+"  ·  "+ble+"  ·  "+driver+"\n"+(LinkPreference.Available?Lang.T("智能模式将实测默认和优化效果。"):Lang.T("使用系统默认蓝牙参数。"))+Lang.T("拔线后点「开始连接」，长按 USB-C 旁的 SYNC。");
    }
}
