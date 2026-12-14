using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Collections.Generic;

// Editors publish a fresh snapshot. The BLE and rumble loops only read it.
sealed partial class Tuning {
    public static readonly int[] Sources={25,24,14,13,3,2,1,0,22,6,23,7,11,10,9,8,12,17,16,19,18};
    public static readonly string[] Labels={"GL","GR","C",Lang.T("截图"),"A","B","X","Y","L","R","ZL","ZR",Lang.T("左杆按下"),Lang.T("右杆按下"),"＋","－","HOME","↑","↓","←","→"};
    public static readonly string[] Targets={Lang.T("跟随布局"),Lang.T("不输出"),"A","B","X","Y","LB","RB","LT","RT","LS","RS","Start","Back","Guide","↑","↓","←","→"};
    static readonly int[] Codes={0,0,4096,8192,16384,32768,256,512,65536,131072,64,128,16,32,1024,1,2,4,8};
    static readonly int[] Default={4,5,2,3,0,0,7,9,13,12,11,10,14,1,1,0,16,15,18,17,0,0,6,8,1,1};
    public static readonly int[] Limits={100,100,150,150,100,100,30,30};
    public static readonly string[] Titles={Lang.T("左握把"),Lang.T("右握把"),Lang.T("低频力度"),Lang.T("高频力度"),Lang.T("弱震补偿"),Lang.T("强震柔化"),Lang.T("左摇杆死区"),Lang.T("右摇杆死区")};
    public static readonly string[] Genres={Lang.T("动作"),Lang.T("赛车"),Lang.T("沉浸"),Lang.T("竞技"),Lang.T("夜间")};
    static readonly int[][] GenreData={
        new[]{3,80,100,100,95,110,10,10},new[]{2,90,100,100,115,80,10,20},
        new[]{4,70,100,100,100,100,18,15},new[]{1,35,100,100,80,70,0,25},new[]{1,28,85,85,70,65,0,50}
    };
    public static readonly Tuning Base=new Tuning();
    public int[] Values={100,100,100,100,0,0,10,10};
    public int[] Mapping=new int[26];
    public Tuning Copy(){return new Tuning{plus=(int[])plus.Clone(),fx=(int[])fx.Clone(),Values=(int[])Values.Clone(),Mapping=(int[])Mapping.Clone(),desktop=(int[])desktop.Clone(),knots=(int[])knots.Clone(),adaptive=adaptive};}
    public void Genre(int k,Preferences prefs){
        var vals=GenreData[k];prefs.Mode=vals[0];prefs.Level=vals[1];
        Array.Copy(vals,2,Values,0,6);
    }
    public int DestinationDefault(int src,bool letters){return Default[letters&&src<4?src^1:src];}
    public int Destination(int src,bool letters){
        if(Mapping[src]!=0)return Mapping[src];
        return Default[letters&&src<4?src^1:src];
    }
    public int Translate(int bits,bool letters,bool layer=false){
        int result=0;
        for(int i=0;i<Sources.Length;i++){
            int s=Sources[i];
            if((bits&(1<<s))!=0)result|=Codes[layer&&plus[LayerStart+s]!=0?plus[LayerStart+s]:Destination(s,letters)];
        }
        return result;
    }
    public bool Same(Tuning t){
        for(int i=0;i<4;i++)if(fx[i]!=t.fx[i])return false;
        for(int i=0;i<plus.Length;i++)if(plus[i]!=t.plus[i])return false;
        if(adaptive!=t.adaptive)return false;
        for(int i=0;i<9;i++)if(knots[i]!=t.knots[i])return false;
        for(int i=0;i<26;i++)if(desktop[i]!=t.desktop[i])return false;
        for(int i=0;i<Values.Length;i++)if(Values[i]!=t.Values[i])return false;
        for(int i=0;i<Mapping.Length;i++)if(Mapping[i]!=t.Mapping[i])return false;
        return true;
    }
    public string Pack(){return String.Join(",",Values)+"|"+String.Join(",",Mapping)+"|"+String.Join(",",knots)+"|"+String.Join(",",desktop)+"|"+adaptive+"|"+String.Join(",",fx)+"|"+String.Join(",",plus);}
    public static int[] Parse(string s,int length){
        var parts=s.Split(',');
        if(parts.Length!=length)throw new InvalidDataException();
        return Array.ConvertAll(parts,Int32.Parse);
    }
    public static Tuning Unpack(string s){
        var pair=s.Split('|');if(pair.Length<2)throw new InvalidDataException();
        var v=Parse(pair[0],8);var m=Parse(pair[1],26);
        for(int i=0;i<8;i++)if(v[i]<0||v[i]>Limits[i])throw new InvalidDataException();
        foreach(int n in m)if(n<0||n>=Targets.Length)throw new InvalidDataException();
        return Extended(new Tuning{Values=v,Mapping=m},pair);
    }
    public int Band(int input,int band,int side){
        if(input<=0)return 0;
        double v=Math.Min(255,input)/255.0;
        v+=Values[4]*0.01*v*(1-v);
        v-=Values[5]*0.005*v*v;
        return (int)Math.Round(255*Math.Min(1,v*Values[2+band]*0.01)*Values[side]*0.01);
    }
    public static string ProfilePath(string dir,string label){
        string name=label.Trim();
        if(name.Length<1||name.Length>24||name.EndsWith(".")||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw new ArgumentException(Lang.T("请输入 1–24 个字符，避开文件名特殊符号。"));
        return Path.Combine(dir,"profile-"+name+".ini");
    }
}
struct Physical {
    public int Bits,X,Y,U,V;
    public static Physical Read(byte[] b){
        return new Physical{Bits=BitConverter.ToInt32(b,4),X=b[10]|((b[11]&15)<<8),Y=b[11]>>4|b[12]<<4,
            U=b[13]|((b[14]&15)<<8),V=b[14]>>4|b[15]<<4};
    }
    public int Axis(int k){return k==0?X:k==1?Y:k==2?U:V;}
}
sealed class Calibration {
    public readonly int[] Center={2048,2048,2048,2048},Negative={1500,1500,1500,1500},Positive={1500,1500,1500,1500};
    public readonly int[] Floor=new int[2];
    public static readonly Calibration Base=new Calibration();
    public short Scale(int axis,int raw,int dead){
        int value=raw-Center[axis],span=value<0?Negative[axis]:Positive[axis];
        int cutoff=span*Math.Max(dead,Floor[axis/2])/100;
        return (short)(Math.Sign(value)*Math.Min(32767,Math.Max(0,Math.Abs(value)-cutoff)*32767/(span-cutoff)));
    }
    public Calibration Copy(){
        var c=new Calibration();
        Array.Copy(Floor,c.Floor,2);Array.Copy(Center,c.Center,4);Array.Copy(Negative,c.Negative,4);Array.Copy(Positive,c.Positive,4);
        return c;
    }
    public bool Valid(){
        for(int i=0;i<4;i++)if(Math.Abs(Center[i]-2048)>370||Negative[i]<800||Positive[i]<800||
            Negative[i]>Center[i]||Positive[i]>4095-Center[i])return false;
        return true;
    }
    public static string FileFor(string home,ulong addr){
        using(var hash=SHA256.Create()){
            string key=BitConverter.ToString(hash.ComputeHash(BitConverter.GetBytes(addr)),0,12).Replace("-","");
            return Path.Combine(home,"cal-"+key+".ini");
        }
    }
    public void Save(string path){
        if(!Valid())throw new InvalidDataException();
        Preferences.Atomic(path,new[]{String.Join(",",Center),String.Join(",",Negative),String.Join(",",Positive)});
    }
    public static Calibration Load(string path){
        try{
            if(!File.Exists(path)||new FileInfo(path).Length>256)return Base;
            var c=new Calibration();var lines=File.ReadAllLines(path);
            if(lines.Length!=3)return Base;
            Array.Copy(Tuning.Parse(lines[0],4),c.Center,4);
            Array.Copy(Tuning.Parse(lines[1],4),c.Negative,4);
            Array.Copy(Tuning.Parse(lines[2],4),c.Positive,4);
            return c.Valid()?c:Base;
        }catch{return Base;}
    }
}
sealed class StickStudy {
    public readonly bool Sweep;
    public readonly Calibration Prior;
    public int Count;
    public int[] Min={4096,4096,4096,4096},Max=new int[4];
    readonly long[] totals=new long[4];
    public StickStudy(bool sweep,Calibration prior){Sweep=sweep;Prior=prior;}
    public void Add(Physical r){
        Count++;
        for(int i=0;i<4;i++){
            int v=r.Axis(i);totals[i]+=v;Min[i]=Math.Min(Min[i],v);Max[i]=Math.Max(Max[i],v);
        }
    }
    public int Mean(int i){return Count==0?0:(int)Math.Round(totals[i]/(double)Count);}
    public Calibration Result(){
        if(Count<20)return null;
        Calibration c=Prior.Copy();
        for(int i=0;i<4;i++){
            if(Sweep){
                c.Negative[i]=c.Center[i]-Min[i];c.Positive[i]=Max[i]-c.Center[i];
            }else{
                if(Max[i]-Min[i]>95)return null;
                c.Center[i]=(int)(totals[i]/Count);
            }
        }
        return c.Valid()?c:null;
    }
}

sealed partial class Bridge {
    public volatile Tuning tune=Tuning.Base;
    public volatile Calibration calibration=Calibration.Base;
    public string calibrationFile;
    public HealthProfile corrections;
    Physical physical;
    StickStudy study;
    int detected;
    bool freeze;
    public int Detected {get{lock(gate)return detected;}}
    public Physical Raw {get{lock(gate)return physical;}}
    public void StartStudy(StickStudy s){lock(gate){study=s;freeze=true;commands=0;}}
    public StickStudy EndStudy(){lock(gate){var s=study;study=null;freeze=false;return s;}}
    public void SaveCalibration(Calibration next){
        if(!live||String.IsNullOrEmpty(calibrationFile))throw new IOException();
        if(capture!=null)throw new InvalidOperationException();
        var manual=next.Copy();Array.Clear(manual.Floor,0,2);
        if(File.Exists(calibrationFile+".health")){
            string saved=calibrationFile+".health."+Guid.NewGuid().ToString("N")+".bak";
            File.Move(calibrationFile+".health",saved);
            try{manual.Save(calibrationFile);}catch{File.Move(saved,calibrationFile+".health");throw;}
        }else manual.Save(calibrationFile);
        calibration=manual;corrections=new HealthProfile(calibrationFile,manual);
    }
    public volatile int sideTest;
    public const int DelaySeconds=2;
    // A single monotonic deadline covers every test button. No delayed callbacks
    // survive cancellation or disconnection. Game feedback keeps its own timing.
    public static int TestAge(long deadline,long now){
        if(deadline==0)return -1;
        if(now<deadline)return -(int)Math.Ceiling((deadline-now)/(double)Stopwatch.Frequency)-1;
        long elapsed=now-deadline;
        if(elapsed>=Stopwatch.Frequency*1050/1000)return -1;
        return (int)(elapsed*1000/Stopwatch.Frequency);
    }
    public int Phase {
        get{return TestAge(System.Threading.Interlocked.Read(ref pulse),Stopwatch.GetTimestamp());}
    }
    public string Caption(string normal,int side){
        int phase=Phase;
        if(phase==-1||side>=0&&sideTest!=side)return normal;
        return phase>=0?Lang.T("停止试震"):Lang.T("取消")+" · "+(-phase-1)+" s";
    }
    public bool TestSide(int side){
        if(!live||!ready||gain<=0||side<0||side>2){StopTest();return false;}
        if(Phase!=-1&&sideTest==side){StopTest();return false;}
        StopTest();sideTest=side;
        System.Threading.Interlocked.Exchange(ref pulse,Stopwatch.GetTimestamp()+DelaySeconds*Stopwatch.Frequency);
        wake.Notify();
        return true;
    }
    public void StopTest(){if(System.Threading.Interlocked.Exchange(ref pulse,0)!=0)wake.Notify();}
}


