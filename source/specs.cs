using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

class Specs{
 static int passes;
 static void Assert(bool ok){if(!ok)throw new Exception("failure at "+passes);passes++;}
 static PacketStats MakeBatch(int dt,int count,int peak){
    var b=new PacketStats{Gaps=new double[count],Costs=new double[count]};
    for(int i=0;i<count;i++)b.Gaps[i]=dt;
    b.Gaps[0]=peak;
    b.Compute();return b;
 }
 static void Upgrade(){
    string key=LinkSample.Key(123);
    Assert(key.Length==24&&key!=LinkSample.Key(124));
    Assert(LinkSample.Accept(0,key,123,0)&&!LinkSample.Accept(0,key,124,3499));
    Assert(LinkSample.Accept(0,key,124,3500)&&!LinkSample.Accept(123,key,124,99000));
    Assert(LinkSample.Accept(124,key,124,0)&&LinkSample.Accept(0,"",123,0));
    var neutral=new Physical{X=2048,Y=2048,U=2048,V=2048};
    Assert(!LinkSample.Active(neutral,Calibration.Base));
    neutral.X=2520;Assert(LinkSample.Active(neutral,Calibration.Base));
    neutral.X=2048;neutral.Bits=1<<25;Assert(LinkSample.Active(neutral,Calibration.Base));
    var sessionStats=new LinkSample();var batch=MakeBatch(15,128,65);
    for(int i=0;i<=15;i++)sessionStats.Observe(batch,Battery.Parse(11,(byte)((9-i/5)*4)),i*180000L);
    Assert(sessionStats.Count==128&&sessionStats.Slow==1&&sessionStats.Worst==65);
    Assert(Math.Abs(sessionStats.Remaining()-1.5)<.001);
    sessionStats.Observe(null,Battery.Parse(11,25),2800000);Assert(sessionStats.Remaining()<0);
    var accent=new Accent();
    for(int k=0;k<=255;k++){
        int both=k*257;
        Assert(accent.Process(both,Tuning.Base.fx,k*10)==both);
    }
    var fx=new[]{-16,16,60,60};
    accent.Process(0,fx,0);Assert(accent.Process(120,fx,10)>120);
    for(int i=1;i<=15;i++)Assert(accent.Process(120,fx,10+i*100)<=255);
    Assert(accent.Process(120,fx,1511)<120&&accent.Process(0,fx,1520)==0);
    Assert(accent.Process(255,fx,1530)==255);
    var style=Tuning.Base.Copy();style.fx=fx;
    var bytes=Bridge.Stereo(255,255,100,0,style,0);
    long packed=0;
    for(int i=0;i<5;i++)packed|=(long)bytes[2+i]<<(8*i);
    Assert((packed&1023)==407&&((packed>>20)&1023)==258);
    Assert(((packed>>10)&1023)==453&&((packed>>30)&1023)==453);
    Assert(Bridge.Wave(Bridge.Stereo(0,0,100,0,style,0))==0);
    Assert(Tuning.Unpack(style.Pack()).Same(style));
    var legacy=Tuning.Base.Pack().Split('|');
    Assert(Tuning.Unpack(String.Join("|",legacy,0,5)).Same(Tuning.Base));
    foreach(string s in new[]{"-17,1,2,3","0,17,2,3","0,0,-1,3","0,1,2,61","0,0,1"}){
        try{Tuning.ReadFx(s);Assert(false);}catch(InvalidDataException){Assert(true);}
    }
    string tmp=Path.Combine(Path.GetTempPath(),"Pro2Link-210-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tmp);
    try{
        string opts=Path.Combine(tmp,"options.ini");
        File.WriteAllText(opts,"False,False,True,True,False,2");
        var old=Settings.Load(opts);Assert(old.Language==2&&old.Wake&&old.Auto&&old.Idle==0&&old.Remember&&!old.TrackTime);
        old.Last=key;old.Idle=30;old.TrackTime=true;old.Save(opts);var next=Settings.Load(opts);
        Assert(next.Idle==30&&next.Last==key&&next.TrackTime);
        var user=new Preferences{Tune=Tuning.Base.Copy(),Vibration=false};user.Tune.desktop[25]=3;user.Tune.Values[7]=11;
        for(int j=0;j<5;j++){
            var tuned=Tuning.Recipe(j,user);Assert(tuned.Tune.desktop[25]==3&&tuned.Tune.Values[7]==11&&!tuned.Vibration);
            Assert(user.Tune.fx[0]==0&&user.Level==85);
            tuned.Save(opts);bool bad;Assert(Preferences.Load(opts,out bad).Same(tuned)&&!bad);
        }
        var record=new PlayTime(opts);
        record.Tick("game.exe",100);record.Tick("game.exe",2100);record.Tick("",4300);
        record.Tick("game.exe",5300);record.Tick("game.exe",25300);record.Flush();
        Assert(new PlayTime(opts).Total("GAME.EXE")==2000&&!File.ReadAllText(opts).Contains("game.exe"));
        string apps=Path.Combine(tmp,"steamapps"),extra=Path.Combine(tmp,"extra"),second=Path.Combine(extra,"steamapps");
        Directory.CreateDirectory(apps);Directory.CreateDirectory(Path.Combine(second,"common","Test"));
        File.WriteAllText(Path.Combine(apps,"libraryfolders.vdf"),"\"path\" \""+extra.Replace("\\","\\\\")+"\"");
        File.WriteAllText(Path.Combine(second,"appmanifest_1426210.acf"),"\"appid\" \"1426210\" \"name\" \"It Takes Two\" \"installdir\" \"Test\"");
        File.WriteAllText(Path.Combine(second,"appmanifest_123.acf"),"\"appid\" \"123\" \"name\" \"Invalid\" \"installdir\" \"..\"");
        var entries=LibraryEntry.Steam(tmp);
        Assert(entries.Count==1&&entries[0].Name=="It Takes Two"&&entries[0].Scene==2);
        var rec=entries[0].Suggest(user);Assert(rec.Tune.KeyMask==0&&rec.Tune.Values[7]==5&&!rec.Vibration);
        string n=LibraryEntry.NewName(tmp,"Test:Game");rec.Save(Tuning.ProfilePath(tmp,n));
        Assert(LibraryEntry.NewName(tmp,"Test:Game")!=n);
    }finally{Directory.Delete(tmp,true);}
 }
 static void Performance(){
    long sec=Stopwatch.Frequency;
    var wake=new RumbleWake();
    Assert(RumbleWake.IdleDelay(0,sec)==Timeout.Infinite);
    Assert(RumbleWake.IdleDelay(3*sec,sec)==2000);
    Assert(RumbleWake.IdleDelay(sec,2*sec)==15);
    var token=CancellationToken.None;
    var waiting=wake.Wait(-1,token);Assert(!waiting.IsCompleted);
    wake.Feedback(0,0);Assert(!waiting.IsCompleted);
    wake.Feedback(0x8040,sec);Assert(waiting.Wait(2000)&&waiting.Result);
    wake.Feedback(0,sec+sec/100);
    Assert(wake.Read(sec+sec/50)==0x8040&&wake.Read(sec+sec/20)==0);
    for(int i=1;i<200;i++)wake.Feedback(i,2*sec);
    Assert(wake.Read(3*sec)==199&&wake.Read(15*sec)==0);
    Assert(wake.Wait(0,token).Result&&!wake.Wait(0,token).Result);
    using(var ct=new CancellationTokenSource())
    using(var active=new ManualResetEventSlim())
    using(var silent=new ManualResetEventSlim()){
        var b=new Bridge{live=true};
        int lastSide=-1,calls=0;var watch=Stopwatch.StartNew();
        var job=b.RumbleCore((v,level,c,side)=>{
            Interlocked.Increment(ref calls);
            lastSide=side;
            if(v!=0)active.Set();else silent.Set();
            return Task.FromResult(0);
        },ct.Token);
        Assert(b.ready&&!job.IsCompleted&&calls==0);
        Assert(b.TestSide(2));b.StopTest();Assert(!active.Wait(60));
        watch.Restart();Assert(b.TestSide(1));
        Assert(active.Wait(4500)&&watch.ElapsedMilliseconds>=1990&&lastSide==1);
        b.StopTest();Assert(silent.Wait(1500));
        active.Reset();silent.Reset();
        b.wake.Feedback(0x4080,Stopwatch.GetTimestamp());
        Assert(active.Wait(1500)&&lastSide==0);
        b.gain=0;Assert(silent.Wait(1500));active.Reset();silent.Reset();
        b.gain=85;Assert(active.Wait(1500));
        ct.Cancel();Assert(job.Wait(1500)&&silent.IsSet&&!b.ready);
    }
    using(var ct=new CancellationTokenSource()){
        var idle=new Bridge{live=true};
        var job=idle.RumbleCore((v,l,c,s)=>{throw new Exception("unexpected write");},ct.Token);
        ct.Cancel();Assert(job.Wait(1500)&&!idle.ready);
    }
    for(int i=0;i<8;i++)Assert(Window.ServiceDelay((i&1)>0,(i&2)>0,(i&4)>0)==(i==0?200:20));
    bool release=false;
    var keys=new DesktopKeys((k,down)=>down||release);
    Assert(keys.Update(2)&&keys.Held);Assert(!keys.Update(0)&&keys.Held);
    release=true;Assert(keys.Update(0)&&!keys.Held);
    var packet=new byte[33];var tune=Tuning.Recipe(0,new Preferences()).Tune;
    for(int i=0;i<128;i++){
        int k=i%3;
        Bridge.WriteStereo(packet,i*2,255-i,i%101,i,tune,k);
        var fresh=Bridge.Stereo(i*2,255-i,i%101,i,tune,k);
        Assert(Convert.ToBase64String(packet)==Convert.ToBase64String(fresh));
    }
    var self=Process.GetCurrentProcess().MainModule.FileName;
    var wrong=Path.Combine(Path.GetTempPath(),"OtherGame",Path.GetFileName(self));
    Assert(Settings.Detect(new string[0],"")=="");
    Assert(Settings.Detect(new[]{wrong},"")=="");
    Assert(Settings.Detect(new[]{wrong,self},wrong)==self);
    Assert(Settings.Detect(new[]{@"C:\missing\pro2-dummy.exe",wrong,self},wrong)==self);
    Assert(Settings.Detect(new[]{self.ToUpperInvariant()},"")==self.ToUpperInvariant());
 }
 static Physical Stick(int x,int y,int u,int v){return new Physical{X=x,Y=y,U=u,V=v};}
 static void HealthTests(){
    var cal=Calibration.Base;
    var quiet=new QuietTest(cal);
    var jitter=new QuietTest(cal);
    var gap=new QuietTest(cal);
    Assert(!quiet.Enough&&!quiet.Stable(0));
    for(int ms=0;ms<38000;ms+=10){
        var raw=Stick(2108+(ms/10)%3-1,2048,2048,2048);
        quiet.Add(raw,ms);
        jitter.Add(Stick(ms==4010?2450:2048,2048,2048,2048),ms);
        if(ms<5000||ms>5500)gap.Add(raw,ms);
    }
    Assert(quiet.Enough&&quiet.Total==3000&&quiet.Center(0)==2108);
    Assert(quiet.Stable(0)&&quiet.Spread(0)==2&&quiet.Offset(0)==4);
    Assert(!jitter.Stable(0)&&jitter.Stable(1)&&!gap.Enough);
    Assert(quiet.Suggest(false,true).Floor[0]==6);
    var fixedCal=quiet.Suggest(true,true);
    Assert(fixedCal.Valid()&&fixedCal.Center[0]==2108&&fixedCal.Negative[0]==1560&&fixedCal.Positive[0]==1440);
    Assert(fixedCal.Floor[0]==2&&fixedCal.Scale(0,2109,0)==0);
    Assert(fixedCal.Scale(0,2190,10)==0&&fixedCal.Scale(0,2190,0)>0);
    Assert(cal.Floor[0]==0&&cal.Center[0]==2048);
    Assert(jitter.Suggest(true,true).Floor[0]==0);
    var sweep=new SweepTest(cal);
    for(int rev=0;rev<2;rev++){
        for(int j=0;j<=3*360;j++){
            double a=j*Math.PI/180*(rev==0?1:-1);
            int x=(int)Math.Round(1380*Math.Cos(a)),y=(int)Math.Round(1380*Math.Sin(a));
            sweep.Add(Stick(2048+x,2048+y,2048+x/2,2048));
        }
        Assert(sweep.Full(0)==(rev==1));
    }
    Assert(sweep.Safe(0)&&sweep.Reach(0)==92&&!sweep.Safe(1));
    var travel=cal.Copy();sweep.Adjust(travel,0);sweep.Adjust(travel,1);
    Assert(travel.Scale(0,2048+1380,0)==32767&&travel.Negative[2]==1500);
    sweep.Add(Stick(3920,2048,2048,2048));Assert(!sweep.Safe(0));
    var snap=new ReleaseTest();
    for(int j=0;j<5;j++){
        long t=j*500;
        snap.Add(Stick(3490,2048,2048,2048),cal,t);
        snap.Add(Stick(1928,2048,2048,2048),cal,t+40);
        snap.Add(Stick(2048,2048,2048,2048),cal,t+100);
        snap.Add(Stick(2048,2048,2048,2048),cal,t+200);
    }
    Assert(snap.Trials[1]==5&&snap.Hits[1]==5&&snap.Peak[1]==8&&snap.Trials[0]==0);
    var buttons=new ButtonTest();buttons.Add(0,0);
    for(int i=0;i<21;i++){
        long t=i*6000;int bit=1<<Tuning.Sources[i];
        buttons.Add(bit,t+10);buttons.Add(bit,t+5010);buttons.Add(0,t+5030);buttons.Add(bit,t+5050);buttons.Add(0,t+5100);
        Assert(buttons.Press[i]==2&&buttons.Hold[i]==5000&&buttons.Rapid[i]==1);
    }
    var b=new Bridge{live=true};
    var capture=b.BeginExam();
    Assert(capture!=null&&b.Frozen&&b.BeginExam()==null);
    var report=Stick(2108,2048,2048,2048);
    var buffer=new Reading[64];
    for(int i=0;i<100;i++){
        for(int j=0;j<50;j++)capture.Push(report,i*50+j);
        Assert(b.Fetch(capture,buffer)==50&&buffer[49].Time==i*50+49);
    }
    for(int i=0;i<2100;i++)capture.Push(report,i);
    Assert(b.Fetch(capture,buffer)<0);b.EndExam(capture);Assert(!b.Frozen);
    string dir=Path.Combine(Path.GetTempPath(),"Pro2Link-health-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try{
        string file=Calibration.FileFor(dir,98);
        cal.Save(file);string original=File.ReadAllText(file);
        var h=new HealthProfile(file,cal);Assert(!h.CanUndo);
        h.Save(fixedCal);Assert(File.ReadAllText(file)==original&&h.CanUndo);
        h=new HealthProfile(file,cal);
        Assert(h.Active.Floor[0]==2&&h.Active.Center[0]==2108&&h.CanUndo);
        Assert(new HealthProfile(Calibration.FileFor(dir,99),cal).Active==cal);
        h.Save(travel);h=new HealthProfile(file,cal);h.Restore();
        Assert(HealthProfile.Pack(h.Active)==HealthProfile.Pack(fixedCal));
        h.Restore();Assert(!h.CanUndo&&HealthProfile.Pack(h.Active)==HealthProfile.Pack(cal));
        File.WriteAllText(file+".health","bad");
        h=new HealthProfile(file,cal);Assert(h.Invalid&&h.Active==cal);
        try{h.Save(fixedCal);Assert(false);}catch(InvalidDataException){Assert(true);}
    }finally{Directory.Delete(dir,true);}
 }
 static void PlusTests(){
    var t=Tuning.Base.Copy();
    for(int k=0;k<4;k++)for(int x=-32767;x<=32767;x+=113)
        Assert(t.Stick(k,(short)x,0)==t.Axis(k/2,(short)x));
    Assert(Tuning.Unpack(String.Join("|",t.Pack().Split('|'),0,6)).Same(t));
    t.plus[0]=20;t.plus[2]=10;t.plus[4]=1;t.plus[8]=1;t.plus[19+3]=5;
    Assert(!Tuning.Base.Same(t)&&Tuning.Base.plus[0]==0&&t.Same(Tuning.Unpack(t.Pack())));
    Assert(t.Stick(0,0,0)==0&&t.Stick(0,1,0)<-3276&&t.Stick(0,27000,0)==-32767);
    Assert(t.Stick(1,32767,1<<25)==16384&&t.Stick(1,32767,1<<24)==32767);
    Assert(t.Stick(2,12345,1<<25)==12345&&t.Translate(8,false,true)==32768&&t.Translate(8,false)==8192);
    var bridge=new Bridge{tune=t,shortcuts=true,keyboardMask=8};
    Assert(bridge.Route(new Physical{Bits=8},1).Bits==0);
    Assert(bridge.Route(new Physical{Bits=8+16384},2).Bits==8);
    Assert(bridge.Route(new Physical{Bits=8},3).Bits==0&&bridge.Commands()==0);
    for(int i=0;i<t.plus.Length;i++){
        var wrong=t.Copy();wrong.plus[i]=101;
        try{Tuning.Unpack(wrong.Pack());Assert(false);}catch(InvalidDataException){Assert(true);}
    }
    const int c=16384;
    var g=new Gesture();
    Assert(g.Step(c,0,false)==0&&g.Step(0,80,false)==16);
    Assert(g.Step(c,100,true)==0&&g.Step(0,150,true)==0&&g.Step(c,225,true)==0&&g.Step(0,260,true)==32);
    Assert(g.Step(c,300,true)==0&&g.Step(0,370,true)==0&&g.Step(0,530,true)==0&&g.Step(0,651,true)==16);
    for(int ms=700;ms<=1500;ms+=50)Assert(g.Step(c,ms,true)==(ms==1250?64:0));
    Assert(g.Step(0,1540,true)==0&&g.Step(c+8,1600,true)==0&&g.Step(0,1660,true)==0);
    Assert(g.Step(c,1770,true)==0&&g.Step(0,1800,true)==0&&g.Step(0,2130,true)==0);
    Assert(NewRelease.Parse("{\"tag_name\" : \"v2.4.1\"}")>new Version(2,4,0));
    try{NewRelease.Parse("{\"tag_name\":\"v9.0.0-beta\"}");Assert(false);}catch(InvalidDataException){Assert(true);}
    var events=new System.Collections.Generic.List<int>();
    bool drop=true;
    var keys=new DesktopKeys((code,down)=>{if(!down&&drop&&code==45){drop=false;return false;}events.Add(down?code:-code);return true;});
    Assert(keys.Update((1UL<<45)|2)&&keys.Held);
    Assert(!keys.Update(0)&&keys.Held&&keys.Update(0)&&!keys.Held);
    Assert(String.Join(",",events)=="1,45,-1,-45");
    string root=Path.Combine(Path.GetTempPath(),"Pro2Link-"+Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try{
        string path=Path.Combine(root,"shelf-v1.txt"),time=Path.Combine(root,"time-v1.txt");
        var play=new PlayTime(time);var shelf=new GameShelf(path);
        var entry=new LibraryEntry{Name="Test",Id="7",Exe=@"D:\Test.exe"};
        shelf.Toggle(entry);shelf.Track(entry.Exe,play);
        play.Tick(entry.Exe,0);play.Tick(entry.Exe,1800);play.Tick("",3600);play.Tick(entry.Exe,5400);play.Tick(entry.Exe,7200);
        shelf.Track("",play);play.Flush();shelf=new GameShelf(path);
        Assert(shelf.Has(entry)&&shelf.Last(entry)==3600&&shelf.Recent(entry)>0);
        Assert(!File.ReadAllText(path).Contains("Test"));
        shelf.Toggle(entry);Assert(!new GameShelf(path).Has(entry));
        string profile=Tuning.ProfilePath(Path.Combine(root,"profiles"),"设置");
        var pref=new Preferences{Tune=t};pref.Save(profile);bool error;
        Assert(Preferences.Load(profile,out error).Same(pref)&&!error);
        var seed=Calibration.Base;string file=Calibration.FileFor(root,11);seed.Save(file);
        var q=new QuietTest(seed);var data=Stick(2182,2048,1881,2048);
        for(int ms=0;ms<38000;ms+=10)q.Add(data,ms);
        var h=new HealthProfile(file,seed);h.Save(q.Suggest(true,false));
        var active=new HealthProfile(file,seed);var again=new QuietTest(active.Active);
        for(int ms=0;ms<38000;ms+=10)again.Add(data,ms);
        Assert(again.Enough&&again.Peak(0,active.Active)==0&&again.Peak(1,active.Active)==0);
        Assert(Pad.Convert(data,false,t,seed).rx!=0&&Pad.Convert(data,false,t,active.Active).rx==0);
        active.Restore();Assert(HealthProfile.Pack(new HealthProfile(file,seed).Active)==HealthProfile.Pack(seed));
        Assert(Preferences.Load(profile,out error).Same(pref)&&!error);
        File.WriteAllText(Path.Combine(root,"private.log"),"excluded");
        string backup=Path.Combine(root,"data.p2backup");Snapshot.Save(root,backup);
        Assert(!File.ReadAllText(backup).Contains("private.log"));
        string dest=Path.Combine(root,"restored");
        Assert(Snapshot.Restore(dest,backup)==5&&File.Exists(Calibration.FileFor(dest,11)+".health"));
        var fresh=Tuning.ProfilePath(Path.Combine(dest,"profiles"),"设置");
        Assert(Preferences.Load(fresh,out error).Same(pref)&&!error);
        File.AppendAllText(backup,"broken");
        try{Snapshot.Restore(dest,backup);Assert(false);}catch(InvalidDataException){Assert(true);}
        Assert(Preferences.Load(fresh,out error).Same(pref)&&!error);
        Preferences.Portable=true;
        Assert(Preferences.Location.EndsWith(@"Pro2Link-data\preferences.ini")&&Preferences.LegacyLocation==null);
        Preferences.Portable=false;
    }finally{Directory.Delete(root,true);}
 }
 static void Main(){
    PlusTests();
    HealthTests();
    foreach(bool full in new[]{false,true}){
        var led=Bridge.PlayerOne(full);
        Assert(led.Length==(full?16:12)&&led[5]==led.Length-8);
        Assert(led[0]==9&&led[1]==145&&led[2]==1&&led[3]==7&&led[8]==1);
        for(int i=9;i<led.Length;i++)Assert(led[i]==0);
    }
    Performance();
    Upgrade();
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
        for(int intensity=1;intensity<=65535;intensity++){
            int v=shape.Shape(intensity,m,intensity*24L);
            if(v<0||v>65535||(m==0&&intensity!=v))valid=false;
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
    Assert(Battery.Parse(10,12)==null&&Battery.Parse(11,40)==null);
    for(int bars=0;bars<=9;bars++)for(int flags=0;flags<4;flags++){
        var battery=Battery.Parse(18,(byte)(bars*4+flags));
        Assert(battery.Bars==bars&&battery.External==((flags&1)!=0)&&battery.Charging==((flags&2)!=0));
        Assert(battery.Low==(bars<=2&&flags==0));
    }
    Assert(!Bridge.SamePad(7,12)&&Bridge.SamePad(7,7)&&Bridge.SamePad(0,1));
    Assert(Bridge.Retry(true,false,2)&&!Bridge.Retry(true,true,1)&&!Bridge.Retry(false,false,1)&&!Bridge.Retry(true,false,3));
    Assert(Bridge.Quality(null)=="样本不足");
    var choice=new Trial();
    var normal=MakeBatch(15,340,15);
    var tighter=MakeBatch(8,630,10);
    var bad=MakeBatch(8,610,180);
    Assert(Bridge.Quality(normal)=="平稳"&&Bridge.Quality(bad)=="波动较大");
    Assert(Trial.Improved(normal,tighter)&&!Trial.Improved(normal,bad)&&!Trial.Improved(normal,normal));
    Assert(!Trial.Improved(normal,MakeBatch(8,110,8)));
    int requests=0,releases=0;
    Func<bool> start=()=>{requests++;return true;};Action release=()=>releases++;
    choice.Reset(false,true);
    choice.Observe(normal,start,release);Assert(choice.State==Policy.Default&&requests==0);
    choice.Reset(true,false);
    choice.Observe(normal,start,release);Assert(choice.State==Policy.NativeOnly&&requests==0);
    choice.Reset(true,true);
    choice.Observe(null,start,release);Assert(choice.State==Policy.Revert&&requests==0);
    choice.Reset(true,true);
    choice.Observe(normal,()=>false,release);Assert(choice.State==Policy.Revert);
    choice.Reset(true,true);
    choice.Observe(normal,start,release);Assert(choice.State==Policy.Trial&&requests==1);
    choice.Observe(tighter,start,release);Assert(choice.State==Policy.Keep&&releases==0);
    choice.Observe(bad,start,release);Assert(requests==1);
    choice.Reset(true,true);
    choice.Observe(normal,start,release);choice.Observe(bad,start,release);
    Assert(choice.State==Policy.Revert&&releases==1);


    var custom=Tuning.Base.Copy();
    var raw=new Physical{Bits=(1<<25)|(1<<24)|(1<<14),X=2048,Y=2048,U=2048,V=2048};
    Assert(Pad.Convert(raw,false,custom,Calibration.Base).Same(new Pad()));
    foreach(int i in Tuning.Sources){
        for(int j=1;j<Tuning.Targets.Length;j++){
            custom.Mapping[i]=j;
            int[] masks={0,0,4096,8192,16384,32768,256,512,65536,131072,64,128,16,32,1024,1,2,4,8};
            Assert(custom.Translate(1<<i,true)==masks[j]);
            Assert(custom.Translate(1<<i,false)==masks[j]);
        }
        custom.Mapping[i]=0;
    }
    custom.Mapping[25]=8;custom.Mapping[24]=9;custom.Mapping[14]=3;
    var combo=Pad.Convert(raw,false,custom,Calibration.Base);
    Assert(combo.lt==255&&combo.rt==255&&combo.buttons==8192);
    custom.Mapping[14]=8;Assert(custom.Translate(raw.Bits,true)==196608);
    custom.Values[6]=0;custom.Values[7]=25;
    raw.X=raw.U=2248;
    combo=Pad.Convert(raw,false,custom,Calibration.Base);
    Assert(combo.lx!=0&&combo.rx==0);
    var quiet=new StickStudy(false,Calibration.Base);
    for(int k=0;k<111;k++)quiet.Add(raw);
    var centered=quiet.Result();
    Assert(centered!=null&&centered.Center[0]==2248);
    Assert(Pad.Convert(raw,false,custom,centered).lx==0);
    raw.X=400;quiet.Add(raw);Assert(quiet.Result()==null);
    var circle=new StickStudy(true,centered);
    for(int k=0;k<45;k++){raw.X=raw.Y=raw.U=raw.V=k%2==0?405:3850;circle.Add(raw);}
    var cal=circle.Result();
    Assert(cal!=null&&cal.Scale(0,3850,10)==32767&&cal.Scale(0,405,10)==-32767);
    Assert(new StickStudy(false,cal).Result()==null);
    var partial=new StickStudy(true,cal);
    for(int k=0;k<50;k++)partial.Add(raw);
    Assert(partial.Result()==null);
    Assert(custom.Same(Tuning.Unpack(custom.Pack())));
    string cp=Calibration.FileFor(dir,12345),pf=Tuning.ProfilePath(dir,"赛车");
    try{
        cal.Save(cp);Assert(Calibration.Load(cp).Center[2]==2248&&Calibration.Load(cp).Positive[0]==1602);
        Assert(Calibration.FileFor(dir,12346)!=cp);
        var saved=new Preferences{Tune=custom,Level=45,Fast=false,Letters=true};
        saved.Save(pf);Assert(Preferences.Load(pf,out error).Same(saved)&&!error);
        File.AppendAllText(pf,"\nTune=bad\n");Preferences.Load(pf,out error);Assert(error);
        try{Tuning.ProfilePath(dir,"../x");Assert(false);}catch(ArgumentException){Assert(true);}
        for(int k=0;k<5;k++){
            custom.Genre(k,saved);
            Assert(saved.Mode>=0&&saved.Mode<5&&custom.Mapping[25]==8&&custom.Values[7]==25);
        }
    }finally{File.Delete(cp);File.Delete(pf);Directory.Delete(dir);}
    var mono=Bridge.Encode(123,51,100,12);
    var leftOnly=Bridge.Stereo(123,51,100,12,Tuning.Base,1);
    var rightOnly=Bridge.Stereo(123,51,100,12,Tuning.Base,2);
    var silence=Bridge.Encode(0,0,100,12);
    for(int k=1;k<=16;k++){
        Assert(leftOnly[k]==mono[k]&&rightOnly[k]==silence[k]);
        Assert(leftOnly[k+16]==silence[k+16]&&rightOnly[k+16]==mono[k+16]);
    }
    var boosted=Tuning.Base.Copy();
    boosted.Values[4]=100;
    Assert(boosted.Band(30,1,0)>30&&boosted.Band(0,0,0)==0);
    boosted.Values[5]=100;Assert(boosted.Band(255,0,0)<255);
    boosted.Values[0]=0;Assert(boosted.Band(255,0,0)==0&&boosted.Band(255,0,1)>0);
    boosted.Values[2]=0;Assert(boosted.Band(255,0,1)==0&&boosted.Band(255,1,1)>0);



    var linear=Tuning.Base.Copy();
    var oldParts=linear.Pack().Split('|');
    Assert(Tuning.Unpack(oldParts[0]+"|"+oldParts[1]).Same(linear));
    for(int i=-32767;i<=32767;i+=97)Assert(linear.Axis(0,(short)i)==i);
    Assert(linear.Axis(0,32767)==32767&&linear.Axis(0,-32767)==-32767);
    linear.Shape(0,1);linear.Shape(1,2);linear.Shape(2,1);
    Assert(linear.Axis(0,15000)<15000&&linear.Axis(1,15000)>15000);
    Assert(linear.Curve(2,0)==0&&linear.Curve(2,1)==1&&linear.Curve(2,.50)==.31);
    for(int ch=0;ch<3;ch++)for(int u=1;u<=100;u++)Assert(linear.Curve(ch,u*.01)>=linear.Curve(ch,(u-1)*.01));
    var invalid=linear.Copy();invalid.knots[1]=-1;
    try{Tuning.Unpack(invalid.Pack());Assert(false);}catch(InvalidDataException){Assert(true);}
    invalid=linear.Copy();invalid.desktop[1]=DesktopKeys.Names.Length;
    try{Tuning.Unpack(invalid.Pack());Assert(false);}catch(InvalidDataException){Assert(true);}
    var env=new Envelope();Assert(env.Adjust(0,100,0)==0&&env.Adjust(71,100,10)>71);
    for(int i=1;i<=35;i++)env.Adjust(65535,100,100*i);
    Assert(env.Adjust(65535,100,3550)<65535&&env.Adjust(0,100,3551)==0&&env.Adjust(65535,100,3560)==65535);
    Assert(env.Adjust(42,0,6000)==42);
    Assert(Bridge.Wave(silence)==0&&Bridge.Wave(leftOnly)>0&&Bridge.Wave(leftOnly)<256&&Bridge.Wave(rightOnly)==Bridge.Wave(leftOnly)*256);
    var roundTest=new RoundTest();int sectors;
    Assert(roundTest.Error(0,out sectors)<0&&sectors==0);
    for(int i=0;i<36;i++){
        double ang=i*Math.PI/18;
        roundTest.Add(new Physical{X=2048+(int)Math.Round(1500*Math.Cos(ang)),Y=2048+(int)Math.Round(1500*Math.Sin(ang)),U=2048,V=2048},Calibration.Base);
    }
    Assert(roundTest.Error(0,out sectors)<.1&&sectors==36&&roundTest.Copy().Error(1,out sectors)<0);
    var gap=new GapTrace();gap.Add(1);gap.Add(1+Stopwatch.Frequency/20);Assert(gap.Read()[149]==50);
    Assert(GapTrace.Rating(null)==0&&GapTrace.Rating(MakeBatch(10,90,12))==1);
    Assert(GapTrace.Rating(MakeBatch(22,90,22))==2&&GapTrace.Rating(MakeBatch(30,90,100))==3&&GapTrace.Rating(MakeBatch(60,90,180))==4);
    var routing=new Bridge{shortcuts=true};
    var chordInput=new Physical{Bits=16384|(1<<17)|8};
    Assert(routing.Route(chordInput,1).Bits==8&&routing.Commands()==2);
    routing.Route(chordInput,2);Assert(routing.Commands()==0);
    routing.Route(new Physical(),3);routing.Route(chordInput,4);Assert(routing.Commands()==2);
    routing.shortcuts=false;Assert(routing.Route(chordInput,5).Bits==chordInput.Bits);
    linear.desktop[25]=45;linear.desktop[24]=45;linear.adaptive=32;
    Assert(linear.Same(Tuning.Unpack(linear.Pack()))&&linear.KeyMask==0x3000000);
    var events=new System.Collections.Generic.List<int>();
    var keyboard=new DesktopKeys((k,d)=>{events.Add(d?k:-k);return true;});
    keyboard.Update(DesktopKeys.Desired(linear,1<<25));keyboard.Update(DesktopKeys.Desired(linear,linear.KeyMask));
    keyboard.Update(DesktopKeys.Desired(linear,1<<24));keyboard.Update(0);
    Assert(events.Count==2&&events[0]==45&&events[1]==-45);
    Assert(DesktopKeys.Names.Length==48);
    Assert(!new DesktopKeys((k,d)=>false).Update(2));
    var running=new System.Collections.Generic.List<string>{"A","B"};
    Assert(Settings.Choose("B","A",running)=="B"&&Settings.Choose("","B",running)=="B");
    running.Clear();Assert(Settings.Choose("","A",running)=="");
    var game=Process.GetCurrentProcess().MainModule.FileName;
    Assert(Settings.Detect(new[]{game},"")==game);
    Assert(!Settings.LocalGame(@"\\host\file.exe")&&!Settings.LocalGame(@"C:\sample.txt"));
    string cfg=Path.Combine(dir,"settings.ini");
    try{
        var opts=new Settings{Language=2,Auto=true,Wake=true};opts.Games[game]="My Game";opts.Save(cfg);
        var rt=Settings.Load(cfg);Assert(rt.Auto&&rt.Wake&&rt.Language==2&&rt.Games[game]=="My Game");
        rt.Rename("My Game","Sample");Assert(rt.Games[game]=="Sample");rt.Rename("Sample",null);Assert(rt.Games.Count==0);
        var preset=new Preferences{Tune=linear,Mode=4,Level=85};preset.Save(cfg);
        Assert(Preferences.Load(cfg,out error).Same(preset)&&!error);
        Assert(!File.ReadAllText(cfg).Contains(game));
        var v1=Array.FindAll(File.ReadAllLines(cfg),line=>!line.StartsWith("Extra="));File.WriteAllLines(cfg,v1);
        var legacyProfile=Preferences.Load(cfg,out error);
        Assert(!error&&legacyProfile.Level==85&&legacyProfile.Mode==4&&legacyProfile.Tune.KeyMask==0);
    }finally{File.Delete(cfg);Directory.Delete(dir);}
    Lang.Code=1;Assert(Lang.T("连接")=="連接");
    Lang.Code=2;Assert(Lang.T("工具箱")=="Toolbox");
    Lang.Code=3;Assert(Lang.T("工具箱")=="ツール");
    Lang.Code=0;

    long second=Stopwatch.Frequency;
    Assert(Bridge.TestAge(0,second)==-1);
    Assert(Bridge.TestAge(3*second,second)==-3);
    Assert(Bridge.TestAge(3*second,2*second)==-2);
    Assert(Bridge.TestAge(3*second,3*second-1)==-2);
    Assert(Bridge.TestAge(3*second,3*second)==0);
    Assert(Bridge.TestAge(3*second,4*second)==1000);
    Assert(Bridge.TestAge(3*second,4*second+second/20)==-1);
    var demo=new Bridge{live=true,ready=true,gain=85};
    Assert(demo.TestSide(1)&&demo.Phase==-3&&demo.sideTest==1);
    Assert(!demo.TestSide(1)&&demo.Phase==-1);
    demo.Pulse();Assert(demo.Phase==-3&&demo.sideTest==0);
    Assert(demo.TestSide(2)&&demo.sideTest==2&&demo.Phase==-3);
    demo.StopTest();Assert(demo.Phase==-1);
    demo.gain=0;Assert(!demo.TestSide(1)&&demo.Phase==-1);
    demo.gain=85;demo.live=false;Assert(!demo.TestSide(0));
    Console.WriteLine("Passed "+passes);
 }
}



