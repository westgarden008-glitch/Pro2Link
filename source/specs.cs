using System;
using System.Diagnostics;
using System.IO;

class Specs{
 static int passes;
 static void Assert(bool ok){if(!ok)throw new Exception("failure at "+passes);passes++;}
 static void Main(){
    var data=new byte[16];data[11]=data[14]=8;data[12]=data[15]=128;
    Assert(Pad.Read(data,false).Equals(new Pad()));
    int[] src={0,1,2,3,6,8,9,10,11,12,16,17,18,19,22};
    int[] dst={14,15,12,13,9,5,4,7,6,10,1,0,3,2,8};
    for(int i=0;i<src.Length;i++){
        data[4+src[i]/8]=(byte)(1<<(src[i]%8));
        Assert(Pad.Read(data,false).buttons==(1<<dst[i]));
        Assert(Pad.Read(data,true).buttons==(1<<(dst[i]^(i<4?1:0))));
        data[4+src[i]/8]=0;
    }
    data[4]=data[6]=128;Pad p=Pad.Read(data,false);Assert(p.rt==255&&p.lt==255);
    data[10]=0;data[11]=240;data[12]=255;data[13]=255;data[14]=15;data[15]=0;
    p=Pad.Read(data,false);Assert(p.lx==-32767&&p.ly==32767&&p.rx==32767&&p.ry==-32767);
    byte[] ad={1,0,3,126,5,105,32,0,0,0,0,0,0,0,0,0};
    Assert(Bridge.Match(ad,-31));ad[10]=12;Assert(Bridge.Match(ad,-31));Assert(!Bridge.Match(ad,-70));ad[5]=102;Assert(!Bridge.Match(ad,-31));
    Assert(!Bridge.Match(new byte[2],-31));Assert(Bridge.Match(new byte[]{1,0,3,126,5,105,32,1,2,3,55,34,22,32,44,11,8,8,8,8,8,8,8,8},-28));
    byte[] frame=Bridge.Encode(128,64,100,0);
    Assert(frame.Length==33 && frame[0]==0 && frame[1]==80);
    Assert(BitConverter.ToString(frame,2,5)=="87-C5-21-91-38");
    for(int j=1;j<17;j++)Assert(frame[j]==frame[j+16]);
    Assert(Bridge.Encode(255,255,100,31)[1]==95);
    Assert(BitConverter.ToString(Bridge.Encode(255,255,0,16))==BitConverter.ToString(Bridge.Encode(0,0,100,0)));
    Assert(BitConverter.ToString(Bridge.Encode(255,255,100,3))==BitConverter.ToString(Bridge.Encode(999,999,190,3)));
    byte[] sync=new byte[24];Assert(!Bridge.OtherHost(sync,777));
    sync[10]=3;Assert(Bridge.OtherHost(sync,777));Assert(!Bridge.OtherHost(sync,3));
    Assert(new Bridge().gain==85);
    for(int percent=0;percent<=100;percent+=5){
        var bytes=Bridge.Encode(255,255,percent,0);
        long v=0;for(int j=6;j>=2;j--)v=(v<<8)+bytes[j];
        Assert(((v>>10)&1023)==453*percent/100 && ((v>>30)&1023)==453*percent/100);
    }
    Assert(Feel.Demo(0)==0x3024 && Feel.Demo(200)==0 && Feel.Demo(330)==0x24cf && Feel.Demo(600)==0 && Feel.Demo(790)==0xcf38 && Feel.Demo(980)==0);
    var shape=new Feel();
    for(int m=0;m<5;m++){
        Assert(shape.Shape(0,m,0)==0);
        bool valid=true;
        for(int raw=1;raw<=65535;raw++){
            int v=shape.Shape(raw,m,raw*24L);
            if(v<0||v>65535||(m==0&&raw!=v))valid=false;
        }
        Assert(valid);
        Assert(shape.Shape(0,m,65536*24L)==0);
    }
    var f=new Feel();
    int soft=f.Shape(65535,1,0);
    Assert(soft<f.Shape(65535,1,24));
    int bass=f.Shape(0x8080,2,60);
    Assert((bass&255)>128 && (bass>>8)<128);
    int attack=f.Shape(0xc080,3,100);
    Assert(attack>f.Shape(0xc080,3,130));
    Assert(f.Shape(0x2020,4,200)>0x2020);
    Assert(f.Shape(65535,4,250)==65535);
    string dir=Path.Combine(Path.GetTempPath(),"Pro2Link-tests-"+Guid.NewGuid().ToString("N"));
    string path=Path.Combine(dir,"test.ini");
    bool error;
    try{
        Assert(Preferences.Load(path,out error).Same(new Preferences())&&!error);
        foreach(int n in new int[]{0,23,85,100})for(int m=0;m<5;m++){
            var prefs=new Preferences{Level=n,Mode=m,Vibration=m%2==0,Letters=n!=85};
            prefs.Save(path);
            Assert(prefs.Same(Preferences.Load(path,out error))&&!error);
        }
        File.WriteAllText(path,"bad data");
        Assert(Preferences.Load(path,out error).Same(new Preferences())&&error);
        File.WriteAllText(path,"Version=1\nMode=99\nLevel=-1\nLetters=True\nVibration=True");
        Assert(Preferences.Load(path,out error).Level==85&&error);
    }finally{
        if(File.Exists(path))File.Delete(path);
        if(Directory.Exists(dir))Directory.Delete(dir);
    }
    var ts=new InputStats();
    long tick=Stopwatch.Frequency;
    for(int i=0;i<=100;i++){
        tick+=Stopwatch.Frequency*(i==99?60:15)/1000;
        ts.Add(tick,tick+Stopwatch.Frequency/10000);
    }
    var batch=ts.Take();batch.Compute();
    Assert(batch.Gaps.Length==100 && batch.Slow==1 && Math.Abs(batch.Mean-15.45)<0.01 && Math.Abs(batch.P95-15)<0.01 && Math.Abs(batch.Peak-60)<0.01);
    Assert(Math.Abs(batch.Forward95-0.1)<0.01);
    Assert(ts.Take()==null);
    ts.Clear();ts.Add(102,105);Assert(ts.Take()==null);
    Assert(new Pad().Same(new Pad()) && !(new Pad{buttons=1}).Same(new Pad()));
    Assert(!(new Pad{rx=1}).Same(new Pad()));
    Assert(!(new Pad{ly=-1}).Same(new Pad()));
    Assert(!(new Pad{lt=1}).Same(new Pad()));
    var before=new Preferences{Level=85,Mode=4,Letters=false,Vibration=true};
    Directory.CreateDirectory(dir);
    try{
        File.WriteAllText(path,"Version=1\nLevel=85\nMode=4\nLetters=False\nVibration=True");
        Assert(Preferences.Load(path,out error).Same(before)&&!error);
        before.Fast=false;before.Save(path);
        Assert(Preferences.Load(path,out error).Same(before)&&!error);
    }finally{if(File.Exists(path))File.Delete(path);if(Directory.Exists(dir))Directory.Delete(dir);}
    string legacy=Path.Combine(dir,"legacy.ini");
    try{
        Assert(Preferences.LoadWithFallback(path,legacy,out error).Same(new Preferences())&&!error);
        var old=new Preferences{Mode=4,Level=63,Letters=true,Fast=false};
        old.Save(legacy);
        Assert(Preferences.LoadWithFallback(path,legacy,out error).Same(old)&&!error);
        Assert(!File.Exists(path));
        new Preferences().Save(path);
        Assert(Preferences.LoadWithFallback(path,legacy,out error).Same(new Preferences())&&!error);
        Assert(Preferences.Load(legacy,out error).Same(old)&&!error);
        File.WriteAllText(path,"broken");
        Assert(Preferences.LoadWithFallback(path,legacy,out error).Same(new Preferences())&&error);
    }finally{
        if(File.Exists(path))File.Delete(path);
        if(File.Exists(legacy))File.Delete(legacy);
        if(Directory.Exists(dir))Directory.Delete(dir);
    }
    Console.WriteLine("Passed "+passes);
 }
}

