using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;

// Analysis runs on the UI thread. Only the bounded ring below touches BLE input.
struct Reading {
    public Physical Raw;
    public long Time;
    public Reading(Physical raw,long time){Raw=raw;Time=time;}
}
sealed class Capture {
    readonly Reading[] samples=new Reading[2048];
    int head,tail;
    public volatile bool Lost;
    public void Push(Physical value,long ticks){
        if(Lost)return;
        if(tail-head>=samples.Length){Lost=true;return;}
        samples[tail++%samples.Length]=new Reading(value,ticks);
    }
    public int Drain(Reading[] copy){
        int n=0;
        while(n<copy.Length&&head<tail)copy[n++]=samples[head++%samples.Length];
        return n;
    }
}
sealed partial class Bridge {
    Capture capture;
    public bool InExam {get{lock(gate)return capture!=null;}}
    public Capture BeginExam(){
        lock(gate){
            if(!live||freeze||capture!=null)return null;
            freeze=true;commands=0;chord=0;gesture.Reset();
            return capture=new Capture();
        }
    }
    void AbortExam(){
        if(capture!=null){capture.Lost=true;capture=null;freeze=false;}
    }
    public int Fetch(Capture c,Reading[] dest){
        lock(gate){
            if(c==null||c!=capture||!live||c.Lost)return -1;
            return c.Drain(dest);
        }
    }
    public void EndExam(Capture c){
        lock(gate){if(c!=null&&capture==c)AbortExam();}
    }
}

// The original cal-*.ini stays intact. One atomic file contains the active
// correction, its predecessor, and the calibration it was derived from.
sealed class HealthProfile {
    readonly string name;
    public readonly Calibration Baseline;
    public Calibration Active,Previous;
    public bool Invalid;
    public static string Pack(Calibration c){
        return String.Join(",",c.Center)+","+String.Join(",",c.Negative)+","+String.Join(",",c.Positive)+","+String.Join(",",c.Floor);
    }
    static Calibration Parse(string text){
        var a=Tuning.Parse(text,14);
        var c=new Calibration();
        for(int j=0;j<12;j++)if(a[j]<0||a[j]>4095)throw new InvalidDataException();
        Array.Copy(a,0,c.Center,0,4);Array.Copy(a,4,c.Negative,0,4);Array.Copy(a,8,c.Positive,0,4);
        Array.Copy(a,12,c.Floor,0,2);
        if(!c.Valid()||a[12]<0||a[12]>15||a[13]<0||a[13]>15)throw new InvalidDataException();
        return c;
    }
    public HealthProfile(string file,Calibration baseline){
        name=file+".health";Baseline=Active=baseline;
        if(!File.Exists(name))return;
        try{
            if(new FileInfo(name).Length>2048)throw new InvalidDataException();
            var data=File.ReadAllLines(name);
            if(data.Length!=3||data[0]!=Pack(baseline))throw new InvalidDataException();
            var current=Parse(data[1]);var old=Parse(data[2]);
            Active=current;Previous=old;
        }catch{Invalid=true;}
    }
    public void Save(Calibration next){
        if(Invalid)throw new InvalidDataException();
        var valid=Parse(Pack(next));
        Preferences.Atomic(name,new[]{Pack(Baseline),Pack(valid),Pack(Active)});
        Previous=Active;Active=valid;
    }
    public void Restore(){
        if(Previous==null)throw new InvalidOperationException();
        var c=Previous;
        Preferences.Atomic(name,new[]{Pack(Baseline),Pack(c),Pack(Baseline)});
        Active=c;Previous=Pack(c)==Pack(Baseline)?null:Baseline;
    }
    public bool CanUndo {get{return Previous!=null&&Pack(Active)!=Pack(Previous);}}
}

// Conservative local heuristics. A result describes observations, not hardware life.
sealed class QuietTest {
    public const int Length=38000;
    readonly StickStudy[] rounds;
    readonly long[] first={-1,-1,-1},last=new long[3];
    public bool Gap;
    public readonly Calibration Prior;
    public int Total;
    public QuietTest(Calibration c){
        Prior=c;rounds=new[]{new StickStudy(false,c),new StickStudy(false,c),new StickStudy(false,c)};
    }
    public static int Round(long ms){
        if(ms<2000||ms>=Length)return -1;
        long t=ms-2000;return t%13000<10000?(int)(t/13000):-1;
    }
    public void Add(Physical p,long ms){
        int r=Round(ms);if(r<0)return;
        if(first[r]<0)first[r]=ms;
        else if(ms-last[r]>250)Gap=true;
        last[r]=ms;rounds[r].Add(p);Total++;
    }
    public bool Enough {
        get{
            for(int i=0;i<3;i++)if(rounds[i].Count<100||last[i]-first[i]<9500)return false;
            return !Gap;
        }
    }
    public int Min(int i){return Math.Min(rounds[0].Min[i],Math.Min(rounds[1].Min[i],rounds[2].Min[i]));}
    public int Max(int i){return Math.Max(rounds[0].Max[i],Math.Max(rounds[1].Max[i],rounds[2].Max[i]));}
    public int Center(int i){
        int a=rounds[0].Mean(i),b=rounds[1].Mean(i),c=rounds[2].Mean(i);
        return a+b+c-Math.Max(a,Math.Max(b,c))-Math.Min(a,Math.Min(b,c));
    }
    public double Peak(int side,Calibration c){
        double peak=0;
        for(int i=2*side;i<2*side+2;i++)
            peak=Math.Max(peak,Math.Max((c.Center[i]-Min(i))*100.0/c.Negative[i],(Max(i)-c.Center[i])*100.0/c.Positive[i]));
        return peak;
    }
    public double Offset(int side){
        double v=0;
        for(int i=2*side;i<2*side+2;i++){
            int d=Center(i)-Prior.Center[i];
            v=Math.Max(v,Math.Abs(d)*100.0/(d<0?Prior.Negative[i]:Prior.Positive[i]));
        }
        return v;
    }
    public int Spread(int side){
        int i=side*2;return Math.Max(Max(i)-Min(i),Max(i+1)-Min(i+1));
    }
    public bool Stable(int side){
        if(!Enough||Spread(side)>95||Peak(side,Prior)>15)return false;
        for(int i=side*2;i<side*2+2;i++)if(Math.Abs(Center(i)-2048)>370)return false;
        return true;
    }
    public Calibration Suggest(bool center,bool dead){
        var c=Prior.Copy();
        for(int side=0;side<2;side++)if(Stable(side)){
            if(center&&Offset(side)>=.5){
                for(int k=side*2;k<side*2+2;k++){
                    int d=Center(k)-Prior.Center[k];
                    // Keep the old physical end stops when re-centering.
                    c.Center[k]+=d;c.Negative[k]+=d;c.Positive[k]-=d;
                }
                if(!c.Valid())for(int k=side*2;k<side*2+2;k++){
                    c.Center[k]=Prior.Center[k];c.Negative[k]=Prior.Negative[k];c.Positive[k]=Prior.Positive[k];
                }
            }
            if(dead)c.Floor[side]=Math.Min(15,(int)Math.Ceiling(Peak(side,c))+1);
        }
        return c;
    }
}

// Require travel in both directions. The third largest sample in each
// direction suppresses isolated extrema. Never stretch a severely short axis.
sealed class SweepTest {
    public readonly RoundTest Ring=new RoundTest();
    readonly int[,] top=new int[8,3];
    readonly double[] last=new double[2],cw=new double[2],ccw=new double[2];
    readonly bool[] on=new bool[2];
    readonly Calibration reference;
    public int Count;
    public void Break(){on[0]=on[1]=false;}
    public SweepTest(Calibration c){reference=c;}
    public int Turns(int side,bool reverse){return (int)((reverse?ccw[side]:cw[side])/(2*Math.PI)+.04);}
    public void Add(Physical p){
        Ring.Add(p,reference);Count++;
        for(int side=0;side<2;side++){
            double x=RoundTest.Normal(2*side,p,reference),y=RoundTest.Normal(2*side+1,p,reference);
            if(x*x+y*y<.49){on[side]=false;continue;}
            double a=Math.Atan2(y,x),delta=a-last[side];
            if(delta>Math.PI)delta-=2*Math.PI;if(delta< -Math.PI)delta+=2*Math.PI;
            if(on[side]&&Math.Abs(delta)<.75){
                if(delta>0)ccw[side]+=delta;else cw[side]-=delta;
            }
            last[side]=a;on[side]=true;
        }
        for(int i=0;i<4;i++){
            int d=p.Axis(i)-reference.Center[i],k=2*i+(d>0?1:0),v=Math.Abs(d);
            for(int j=0;j<3;j++)if(v>top[k,j]){int old=top[k,j];top[k,j]=v;v=old;}
        }
    }
    public int Coverage(int side){int n;Ring.Error(side,out n);return n;}
    public bool Full(int side){return Count>=180&&Coverage(side)==36&&Turns(side,true)>=3&&Turns(side,false)>=3;}
    public double Reach(int side){
        double min=10;
        for(int k=4*side;k<4*side+4;k++)min=Math.Min(min,top[k,2]/(double)((k%2==0?reference.Negative:reference.Positive)[k/2]));
        return min*100;
    }
    public bool Safe(int side){
        if(!Full(side)||Reach(side)<80)return false;
        for(int k=4*side;k<4*side+4;k++){
            int i=k/2,span=(k%2==0?reference.Negative:reference.Positive)[i];
            if(top[k,2]>span*1.25||top[k,2]<800||top[k,0]-top[k,2]>80)return false;
        }
        return true;
    }
    public void Adjust(Calibration c,int side){
        if(!Safe(side))return;
        for(int i=side*2;i<side*2+2;i++){
            int shift=c.Center[i]-reference.Center[i];
            int lo=top[i*2,2]+shift,hi=top[i*2+1,2]-shift;
            if(lo>=800&&lo<c.Negative[i]*.99)c.Negative[i]=lo;
            if(hi>=800&&hi<c.Positive[i]*.99)c.Positive[i]=hi;
        }
    }
}

sealed class ReleaseTest {
    public readonly int[] Trials=new int[8],Hits=new int[8];
    public readonly double[] Peak=new double[8];
    readonly int[] phase=new int[2],axis=new int[2],sign=new int[2];
    readonly long[] time=new long[2],prev=new long[2];
    readonly double[] bounce=new double[2];
    public void Break(){phase[0]=phase[1]=0;}
    public void Add(Physical p,Calibration c,long ms){
        for(int s=0;s<2;s++){
            int a=s*2;
            double x=RoundTest.Normal(a,p,c),y=RoundTest.Normal(a+1,p,c);
            if(ms-prev[s]>120)phase[s]=0;prev[s]=ms;
            double high=Math.Max(Math.Abs(x),Math.Abs(y));
            if(phase[s]==0){
                if(high>.8&&Math.Min(Math.Abs(x),Math.Abs(y))<.25){
                    axis[s]=a+(Math.Abs(x)>Math.Abs(y)?0:1);
                    sign[s]=Math.Sign(axis[s]==a?x:y);phase[s]=1;time[s]=ms;
                }
                continue;
            }
            double v=RoundTest.Normal(axis[s],p,c)*sign[s];
            if(phase[s]==1){
                if(v>.65)time[s]=ms;
                if(ms-time[s]>200){phase[s]=0;continue;}
                if(v>.15)continue;
                phase[s]=2;time[s]=ms;bounce[s]=0;
            }
            if(phase[s]==2){
                bounce[s]=Math.Max(bounce[s],-v);
                if(ms-time[s]<150)continue;
                if(high<.2&&bounce[s]<.5){
                    int k=axis[s]*2+(sign[s]>0?1:0);
                    Trials[k]++;if(bounce[s]>.05)Hits[k]++;Peak[k]=Math.Max(Peak[k],bounce[s]*100);
                }
                phase[s]=0;
            }
        }
    }
}
sealed class ButtonTest {
    public readonly int[] Press=new int[21],Rapid=new int[21];
    public readonly long[] Hold=new long[21];
    readonly long[] down=new long[21],up=new long[21];
    int prior,tracked;bool init;
    public void Break(){init=false;tracked=0;for(int i=0;i<21;i++)up[i]=-1000;}
    public void Add(int bits,long ms){
        if(!init){prior=bits;init=true;return;}
        int diff=prior^bits;
        for(int i=0;i<21;i++){
            int bit=1<<Tuning.Sources[i];
            if((diff&bit)!=0){
                if((bits&bit)!=0){
                    if(Press[i]>0&&ms-up[i]<40)Rapid[i]++;
                    tracked|=bit;down[i]=ms;Press[i]++;
                }else{tracked&=~bit;up[i]=ms;}
            }
            if((tracked&bit)!=0)Hold[i]=Math.Max(Hold[i],ms-down[i]);
        }
        prior=bits;
    }
}
