using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Collections.Generic;

sealed partial class Tuning {
    // 3 editable knots per curve, with implicit 0 and 100 endpoints.
    public int[] knots={25,50,75,25,50,75,25,50,75};
    public int[] desktop=new int[26];
    public int adaptive;
    public static readonly int[][] Shapes={new[]{25,50,75},new[]{10,31,59},new[]{41,69,90}};
    public void Shape(int channel,int preset){Array.Copy(Shapes[preset],0,knots,channel*3,3);}
    public double Curve(int ch,double input){
        if(input<=0)return 0;if(input>=1)return 1;
        int i=(int)(input*4),offset=ch*3;
        int a=i==0?0:knots[offset+i-1],b=i==3?100:knots[offset+i];
        return (a+(b-a)*(input*4-i))/100;
    }
    public short Axis(int ch,short value){
        return (short)(Math.Sign(value)*Math.Round(32767*Curve(ch,Math.Abs((int)value)/32767.0)));
    }
    public int KeyMask {
        get{int mask=0;foreach(int s in Sources)if(desktop[s]!=0)mask|=1<<s;return mask;}
    }
    public static Tuning Extended(Tuning t,string[] parts){
        if(parts.Length==2)return t;
        if(parts.Length==7)t.plus=ReadPlus(parts[6]);
        if(parts.Length==6||parts.Length==7)t.fx=ReadFx(parts[5]);else if(parts.Length!=5)throw new InvalidDataException();
        t.knots=Parse(parts[2],9);t.desktop=Parse(parts[3],26);t.adaptive=Int32.Parse(parts[4]);
        for(int i=0;i<9;i++)if(t.knots[i]<0||t.knots[i]>100||(i%3!=0&&t.knots[i]<t.knots[i-1]))throw new InvalidDataException();
        foreach(int n in t.desktop)if(n<0||n>=DesktopKeys.Names.Length)throw new InvalidDataException();
        if(t.adaptive<0||t.adaptive>100)throw new InvalidDataException();
        return t;
    }
}
sealed class Envelope {
    long start=-1,previous=-1;
    public int Adjust(int effect,int depth,long now){
        if(effect==0){start=previous=-1;return 0;}
        if(previous<0||now-previous>150)start=now;
        previous=now;
        if(depth==0)return effect;
        double fatigue=Math.Max(0,Math.Min(1,(now-start-800)/2200.0));
        return Scale(effect&255,depth, fatigue)|(Scale(effect>>8,depth,fatigue)<<8);
    }
    static int Scale(int value,int depth,double time){
        double v=value/255.0;
        return Math.Min(255,(int)Math.Round(value*(1+depth*0.006*(1-v))*(1-time*depth*.0045*v)));
    }
}
sealed class RoundTest {
    public readonly double[][] radius={new double[36],new double[36]};
    public void Add(Physical p,Calibration c){
        for(int i=0;i<2;i++){
            int a=i*2;double x=Normal(a,p,c),y=Normal(a+1,p,c);
            double r=Math.Sqrt(x*x+y*y);if(r<.35)continue;
            int j=(int)Math.Round(Math.Atan2(y,x)*18/Math.PI+36)%36;
            radius[i][j]=Math.Max(radius[i][j],r);
        }
    }
    public static double Normal(int axis,Physical p,Calibration c){
        int v=p.Axis(axis)-c.Center[axis];return (double)v/(v<0?c.Negative[axis]:c.Positive[axis]);
    }
    public double Error(int side,out int count){
        double total=0;count=0;
        foreach(double v in radius[side])if(v>0){total+=Math.Abs(v-1);count++;}
        return count==36?total*100/count:-1;
    }
    public RoundTest Copy(){
        var next=new RoundTest();
        for(int i=0;i<2;i++)Array.Copy(radius[i],next.radius[i],36);
        return next;
    }
}
sealed class GapTrace {
    readonly double[] peaks=new double[150];
    int pos;
    long begin,prev;
    public void Add(long t){
        if(prev>0&&t<=prev)return;
        if(begin==0)begin=t;
        long delta=Stopwatch.Frequency/10;
        if(t-begin>delta*150){Array.Clear(peaks,0,150);begin=t;}
        while(t-begin>=delta){begin+=delta;pos=(pos+1)%150;peaks[pos]=0;}
        if(prev>0)peaks[pos]=Math.Max(peaks[pos],(t-prev)*1000.0/Stopwatch.Frequency);
        prev=t;
    }
    public double[] Read(){
        var v=new double[150];for(int i=0;i<150;i++)v[i]=peaks[(pos+i+1)%150];return v;
    }
    public static int Rating(PacketStats b){
        if(b==null||b.Gaps.Length<60)return 0;
        double slow=b.Slow/(double)b.Gaps.Length;
        if(b.Peak>=150||slow>=.05||b.P95>50)return 4;
        if(b.Peak>=90||slow>=.01||b.P95>30)return 3;
        return b.Slow>0||b.P95>20?2:1;
    }
    public static readonly string[] Grades={Lang.T("采样中"),Lang.T("优秀"),Lang.T("良好"),Lang.T("一般"),Lang.T("较差")};
}
sealed partial class Bridge {
    GapTrace trace=new GapTrace();
    RoundTest round;
    public volatile int wave;
    public volatile PacketStats recent;
    public volatile int keyboardMask;
    public volatile bool shortcuts;
    readonly Gesture gesture=new Gesture();
    int chord,commands;
    public int Commands(){lock(gate){int bits=commands;commands=0;return bits;}}
    public double[] Trace(){lock(gate)return trace.Read();}
    public RoundTest ReadCircle(){lock(gate)return round==null?null:round.Copy();}
    public void Circle(bool on){lock(gate)round=on?new RoundTest():null;}
    public Physical Route(Physical input,long t){
        trace.Add(t);
        if(round!=null)round.Add(input,calibration);
        int held=shortcuts&&!freeze&&(input.Bits&16384)!=0?(input.Bits>>16)&15:0;
        bool layer=shortcuts&&!freeze&&(input.Bits&16384)!=0;
        if(!shortcuts||freeze){gesture.Reset();commands=0;}
        else commands|=gesture.Step(input.Bits,(long)(t*(1000.0/Stopwatch.Frequency)),tune.plus[17]!=0);
        commands|=held&~chord;chord=held;
        if(shortcuts)input.Bits&=~(16384|(held<<16));
        if(!freeze&&keyboardMask!=0)input.Bits&=~(keyboardMask&~(layer?tune.LayerMask():0));
        return input;
    }
    public bool Frozen {get{lock(gate)return freeze;}}
    public string FaultStage {get{return Stage;}}
    public bool Attached {get{return attached;}}
    public ulong target;
    public static int Wave(byte[] packet){
        int value=0;
        for(int i=0;i<2;i++){
            long data=0;for(int j=0;j<5;j++)data|=(long)packet[2+i*16+j]<<(8*j);
            int amp=(int)Math.Max((data>>10)&1023,(data>>30)&1023);
            value|=Math.Min(100,amp*100/453)<<(i*8);
        }
        return value;
    }
}
// Discrete keys only. No macros or arbitrary commands are loaded from a profile.
sealed class DesktopKeys {
    public static readonly string[] Names=(Lang.T("—,A,B,C,D,E,F,G,H,I,J,K,L,M,N,O,P,Q,R,S,T,U,V,W,X,Y,Z,0,1,2,3,4,5,6,7,8,9,Space,Enter,Tab,Esc,↑,↓,←,→,鼠标左键,鼠标右键,鼠标中键")).Split(',');
    readonly Func<int,bool,bool> send;
    ulong held;
    public bool Held {get{return held!=0;}}
    public DesktopKeys(Func<int,bool,bool> writer){send=writer;}
    public static ulong Desired(Tuning t,int bits){
        ulong d=0;foreach(int s in Tuning.Sources)if((bits&(1<<s))!=0&&t.desktop[s]>0)d|=1UL<<t.desktop[s];return d;
    }
    public bool Update(ulong wanted){
        if(held==wanted)return true;
        for(int pass=0;pass<2;pass++)for(int i=1;i<Names.Length;i++){
            ulong bit=1UL<<i;bool down=(wanted&bit)!=0;
            if(down!=(pass==1)||((wanted^held)&bit)==0)continue;
            if(send(i,down))held^=bit;
        }
        return held==wanted;
    }
    [StructLayout(LayoutKind.Explicit,Size=40)]
    struct Input {
        [FieldOffset(0)]public uint type;
        [FieldOffset(8)]public ushort vk;
        [FieldOffset(12)]public uint flags;
        [FieldOffset(20)]public uint mouseFlags;
    }
    [DllImport("user32.dll",SetLastError=true)]static extern uint SendInput(uint n,ref Input p,int size);
    static readonly int[] extra={32,13,9,27,38,40,37,39};
    public static bool Write(int i,bool down){
        var x=new Input();
        if(i>=45)x.mouseFlags=(uint)(2<<((i-45)*2+(down?0:1)));
        else{
            x.type=1;x.vk=(ushort)(i<=26?64+i:i<=36?48+i-27:extra[i-37]);
            x.flags=(uint)((down?0:2)|(i>=41?1:0));
        }
        return SendInput(1,ref x,40)==1;
    }
}
