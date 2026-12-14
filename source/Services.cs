using System;
using System.Diagnostics;
using System.Text;
using System.Windows.Forms;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Drawing;
using Microsoft.Win32;

sealed class Settings {
    public bool Tray,Connect,Wake,Auto,Chords;
    public int Language,Idle;
    public bool Remember=true,TrackTime;
    public string Last="";
    public readonly Dictionary<string,string> Games=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    public void Save(string path){
        var lines=new List<string>{String.Join(",",Tray,Connect,Wake,Auto,Chords,Language,Remember,Last,Idle,TrackTime)};
        foreach(var pair in Games)lines.Add(pair.Key+"|"+pair.Value);
        Preferences.Atomic(path,lines.ToArray());
    }
    public static Settings Load(string file){
        try{
            if(!File.Exists(file)||new FileInfo(file).Length>131072)return new Settings();
            var lines=File.ReadAllLines(file);var f=lines[0].Split(',');
            var s=new Settings{Tray=bool.Parse(f[0]),Connect=bool.Parse(f[1]),Wake=bool.Parse(f[2]),Auto=bool.Parse(f[3]),Chords=bool.Parse(f[4]),Language=int.Parse(f[5])};
            if(f.Length>=10){
                bool flag;int idle;
                if(bool.TryParse(f[6],out flag))s.Remember=flag;
                if(s.Remember&&f[7].Length==24&&Array.TrueForAll(f[7].ToCharArray(),Uri.IsHexDigit))s.Last=f[7];
                if(int.TryParse(f[8],out idle)&&(idle==15||idle==30||idle==60))s.Idle=idle;
                s.TrackTime=bool.TryParse(f[9],out flag)&&flag;
            }
            if(s.Language<0||s.Language>3)return new Settings();
            for(int i=1;i<lines.Length;i++){
                var a=lines[i].Split('|');if(a.Length!=2||!LocalGame(a[0]))continue;
                Tuning.ProfilePath(".",a[1]);s.Games[a[0]]=a[1];
            }
            return s;
        }catch{return new Settings();}
    }
    public static bool LocalGame(string path){
        return !String.IsNullOrEmpty(path)&&path.Length>6&&path[1]==':'&&path[2]=='\\'&&Char.IsLetter(path[0])&&path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&path.IndexOfAny(Path.GetInvalidPathChars())<0;
    }
    public void Rename(string from,string to){
        foreach(string path in new List<string>(Games.Keys))if(String.Equals(Games[path],from,StringComparison.OrdinalIgnoreCase)){
            if(to==null)Games.Remove(path);else Games[path]=to;
        }
    }
    public static string Choose(string foreground,string current,List<string> running){
        if(running.Contains(foreground))return foreground;
        if(running.Contains(current))return current;
        return running.Count==0?"":running[0];
    }
    public static string Detect(string[] paths,string current){
        string ignored;return Detect(paths,current,out ignored);
    }
    public static string Detect(string[] paths,string current,out string foreground){
        foreground="";
        if(paths.Length==0)return "";
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byPath=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in paths){
            if(!LocalGame(path))continue;
            names.Add(Path.GetFileNameWithoutExtension(path));
            byPath[path]=path;
        }
        if(names.Count==0)return "";
        uint pid=ActivePid();
        var running=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Process[] processes=names.Count==1?Process.GetProcessesByName(FirstName(names)):Process.GetProcesses();
        foreach(var process in processes)using(process)try{
            if(!names.Contains(process.ProcessName))continue;
            string exact;
            var main=process.MainModule;
            if(main==null||!byPath.TryGetValue(main.FileName,out exact))continue;
            running.Add(exact);
            if(process.Id==pid)foreground=exact;
        }catch(System.ComponentModel.Win32Exception){} // access denied or exited
         catch(InvalidOperationException){}catch(NotSupportedException){}
        var ordered=new List<string>();
        foreach(var path in paths)if(running.Contains(path))ordered.Add(path);
        return Choose(foreground,current,ordered);
    }
    static string FirstName(HashSet<string> names){
        foreach(var name in names)return name;
        return "";
    }
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    public static uint ActivePid(){uint id;GetWindowThreadProcessId(GetForegroundWindow(),out id);return id;}
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    static string RunCommand {get{return "\""+Application.ExecutablePath+"\""+(Preferences.Portable?" --portable":"");}}
    public static bool Startup(){
        try{using(var k=Registry.CurrentUser.OpenSubKey(RunKey))return k!=null&&String.Equals(k.GetValue("Pro2Link") as string,RunCommand,StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
    public static void Startup(bool enable){
        using(var key=Registry.CurrentUser.CreateSubKey(RunKey)){
            if(enable)key.SetValue("Pro2Link",RunCommand);
            else if(Startup())key.DeleteValue("Pro2Link",false);
        }
    }
}
sealed class Pop:Form {
    readonly Label line;
    public Pop(Font font,int w,int h){
        FormBorderStyle=FormBorderStyle.None;TopMost=true;ShowInTaskbar=false;
        StartPosition=FormStartPosition.Manual;ClientSize=new Size(w,h);BackColor=Color.FromArgb(21,38,55);Opacity=.94;
        line=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,ForeColor=Color.FromArgb(119,250,208),Font=font,UseMnemonic=false};
        Controls.Add(line);
    }
    protected override bool ShowWithoutActivation { get{return true;} }
    protected override CreateParams CreateParams{get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x20|0x80000;return p;}}
    public void Display(string value){
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        Location=new Point(area.Right-Width-20,area.Top+25);line.Text=value;if(!Visible)Show();
    }
}
partial class Window {
    Settings config;
    string Root {get{return Path.GetDirectoryName(prefFile)??"";}}
    string Folder {get{return Path.Combine(Root,"profiles");}}
    string OptionsFile {get{return Path.Combine(Root,"options-v2.ini");}}
    Hub hub;Pop pop;
    int hideAt,nextCheck,resumeAt;
    volatile bool sleeping;
    bool checking,restart,shut;
    ulong wakeTarget;
    string profileLink="",activeGame="",profile="",beforeName="",lastFault="";
    Preferences beforeGame,matched;
    readonly DesktopKeys keys=new DesktopKeys(DesktopKeys.Write);
    bool armed;
    uint allowed,ignored;
    readonly System.Windows.Forms.Timer service=new System.Windows.Forms.Timer();
    public bool Live {get{return session!=null&&session.live;}}
    void OpenHub(){
        if(hub==null||hub.IsDisposed){hub=new Hub(this);hub.Show(this);}
        else{hub.WindowState=FormWindowState.Normal;hub.Activate();}
    }
    void SaveOptions(){
        try{config.Save(OptionsFile);}
        catch{MessageBox.Show(Lang.T("无法写入偏好文件。"));}
    }
    void RefreshLists(){
        if(hub!=null&&!hub.IsDisposed)hub.Lists();
        if(studio!=null&&!studio.IsDisposed)studio.Reload();
    }
    void ChangedProfile(string from,string to){
        if(from==null&&activeGame!=""&&profileLink==to){
            matched=Lookup(to);
            if(matched==null)Disarm();
        }
        if(from!=null){
            if(to==null&&activeGame!=""&&profileLink==from)SwitchGame("");
            if(profileLink==from)profileLink=to??"";
            config.Rename(from,to);SaveOptions();
            if(profile==from)profile=to??"";
            if(beforeName==from)beforeName=to??"";
        }
        if(hub!=null&&!hub.IsDisposed)hub.Lists();
    }
    string[] Profiles(){
        var names=new List<string>();
        try{foreach(string f in Directory.GetFiles(Folder,"profile-*.ini")){
            string n=Path.GetFileNameWithoutExtension(f);if(n.Length>8)names.Add(n.Substring(8));
        }}catch{}
        names.Sort();return names.ToArray();
    }
    Preferences Lookup(string name){
        try{string f=Tuning.ProfilePath(Folder,name);if(!File.Exists(f))return null;
            bool bad;var p=Preferences.Load(f,out bad);return bad?null:p;
        }catch{return null;}
    }
    bool SelectProfile(string label){
        var p=Lookup(label);if(p==null)return false;
        profile=label;Apply(p);return true;
    }
    void SwitchGame(string path){
        string next;
        if(path.Length>0&&config.Games.TryGetValue(path,out next)){
            if(activeGame==path&&matched!=null&&profileLink==next)return;
            var prefs=Lookup(next);
            if(prefs!=null){
                if(beforeGame==null){beforeGame=Current();beforeName=profile;}
                shelf.Track(config.TrackTime?path:"",play);ReleaseKeys();allowed=ignored=0;activeGame=path;profileLink=next;profile=next;matched=prefs;Apply(prefs);ShowInfo();return;
            }
        }
        if(beforeGame!=null){
            shelf.Track("",play);var prior=beforeGame;beforeGame=matched=null;profile=beforeName;activeGame="";Disarm();Apply(prior);ShowInfo();
        }
    }
    async void ScanGames(){
        if(checking||shut)return;
        if(!config.Auto||config.Games.Count==0){play.Tick("",playClock.ElapsedMilliseconds);SwitchGame("");return;}
        checking=true;
        var paths=new string[config.Games.Count];config.Games.Keys.CopyTo(paths,0);string current=activeGame;
        try{
            string front="";
            string path=await Task.Run(()=>Settings.Detect(paths,current,out front));
            if(!shut)play.Tick(!sleeping&&config.Auto&&config.TrackTime&&config.Games.ContainsKey(front)?front:"",playClock.ElapsedMilliseconds);
            if(!shut&&!IsDisposed&&!sleeping&&config.Auto&&(path==""||config.Games.ContainsKey(path)))SwitchGame(path);
        }catch{}finally{checking=false;}
    }
    string Heading(){
        return (String.IsNullOrEmpty(profile)?(Current().Same(defaults)?Lang.T("默认"):Lang.T("自定义")):profile)+"   ·   "+Preferences.Names[selected]+" "+Strength()+"%";
    }
    string Grade(){return GapTrace.Grades[GapTrace.Rating(Live?session.recent:null)];}
    void ShowInfo(){
        if(shut||sleeping)return;
        if(pop==null||pop.IsDisposed)pop=new Pop(bold,S(380),S(82));
        pop.Display("Pro2Link    /    "+(Live?(session.battery==null?Lang.T("电量未知"):session.battery.Label)+"    ·    "+Grade():Lang.T("未连接"))+"\n"+Heading());
        hideAt=unchecked(Environment.TickCount+3500);
    }
    void Disarm(){armed=false;allowed=ignored=0;ReleaseKeys();if(!shut)ServiceRate();}
    void ReleaseKeys(){keys.Update(0);if(session!=null)session.keyboardMask=0;}
    static bool SameBindings(Tuning a,Tuning b){
        foreach(int i in Tuning.Sources)if(a.desktop[i]!=b.desktop[i])return false;
        return true;
    }
    void Keyboard(){
        if(!armed||!Live||session.Frozen||profile!=profileLink||sleeping||activeGame==""||matched==null||!SameBindings(tuning,matched.Tune)){
            ReleaseKeys();return;
        }
        uint pid=Settings.ActivePid();
        if(pid!=allowed){
            ReleaseKeys();allowed=0;
            if(pid==0||pid==ignored)return;
            try{using(var p=Process.GetProcessById((int)pid)){
                if(activeGame.Equals(p.MainModule.FileName,StringComparison.OrdinalIgnoreCase)){allowed=pid;ignored=0;}else ignored=pid;
            }}catch{}
        }
        if(allowed==0||Settings.ActivePid()!=allowed){ReleaseKeys();return;}
        session.keyboardMask=tuning.KeyMask;
        int bits=session.Raw.Bits;
        if(config.Chords&&(bits&16384)!=0)bits&=~(16384|0xf0000|tuning.LayerMask());
        if(!keys.Update(DesktopKeys.Desired(tuning,bits)))Disarm();
    }
    void Quick(int cmd){
        if((cmd&1)!=0)power.Value=Math.Max(0,power.Value-5);
        if((cmd&2)!=0)power.Value=Math.Min(100,power.Value+5);
        if((cmd&4)!=0){
            string[] list=Profiles();
            if(list.Length>0)SelectProfile(list[(Array.IndexOf(list,profile)+1)%list.Length]);
        }
        ShowInfo();
    }
    void OnPower(object sender,PowerModeChangedEventArgs e){
        if(shut||IsDisposed||!IsHandleCreated)return;
        try{BeginInvoke((Action)(()=>Power(e.Mode)));}catch{}
    }
    void Power(PowerModes mode){
        if(shut)return;
        if(mode==PowerModes.Suspend){
            if(sleeping)return;sleeping=true;play.Flush();Disarm();if(session!=null)session.StopTest();
            restart=config.Wake&&stop!=null&&!stop.IsCancellationRequested;
            if(restart){wakeTarget=session.target;stop.Cancel();}
        }else if(mode==PowerModes.Resume){
            sleeping=false;resumeAt=unchecked(Environment.TickCount+2300);ServiceRate();
        }
    }
    internal static int ServiceDelay(bool shortcuts,bool keyboard,bool pendingRelease){
        return shortcuts||keyboard||pendingRelease?20:200;
    }
    void ServiceRate(){
        int delay=ServiceDelay(config.Chords,armed,keys.Held||restart);
        if(service.Interval!=delay)service.Interval=delay;
    }
    void Extras(){
        shelf=new GameShelf(Path.Combine(Root,"shelf-v1.txt"));play=new PlayTime(Path.Combine(Root,"time-v1.txt"));LoadHistory();ServiceRate();
        service.Tick+=async(s,e)=>{
            if(shut||sleeping)return;
            int now=Environment.TickCount;
            if(pop!=null&&pop.Visible&&unchecked(now-hideAt)>=0)pop.Hide();
            if(restart&&stop==null&&unchecked(now-resumeAt)>=0){restart=false;await Connect(wakeTarget);return;}
            if(unchecked(now-nextCheck)>=0){nextCheck=unchecked(now+1800);ScanGames();TrackLink();}
            if(Live&&config.Chords){int c=session.Commands();if(c!=0)RunMenu(c);}
            if(armed||keys.Held)Keyboard();
            ServiceRate();
        };
        nextCheck=Environment.TickCount;
        try{SystemEvents.PowerModeChanged+=OnPower;}catch{}
        Shown+=async(s,e)=>{
            service.Start();
            if(config.Tray&&!connectOnLaunch)Hide();
            if((config.Connect||connectOnLaunch)&&stop==null)await Connect();
        };
        FormClosed+=(s,e)=>{
            shut=true;shelf.Track("",play);play.Flush();Disarm();service.Stop();service.Dispose();
            try{SystemEvents.PowerModeChanged-=OnPower;}catch{}
            if(pop!=null)pop.Dispose();
        };
    }
    bool connectOnLaunch;
    void AddTray(ContextMenuStrip menu){
        var info=menu.Items.Add(Lang.T("状态浮窗"),null,(s,e)=>ShowInfo());
        var modes=new ToolStripMenuItem(Lang.T("震动"));
        var list=new ToolStripMenuItem(Lang.T("配置"));
        menu.Items.Add(modes);menu.Items.Add(list);
        for(int i=0;i<5;i++){int k=i;modes.DropDownItems.Add(Preferences.Names[k],null,(s,e)=>SelectMode(k));}
        menu.Opening+=(s,e)=>{
            info.Text=(Live&&session.battery!=null?session.battery.Label:"Pro2Link")+"  ·  "+Lang.T("状态浮窗");
            for(int i=0;i<5;i++)((ToolStripMenuItem)modes.DropDownItems[i]).Checked=i==selected;
            while(list.DropDownItems.Count>0)list.DropDownItems[0].Dispose();
            foreach(string name in Profiles()){
                string n=name;var entry=(ToolStripMenuItem)list.DropDownItems.Add(n.Replace("&","&&"),null,(a,b)=>SelectProfile(n));entry.Checked=n==profile;
            }
            list.Enabled=list.DropDownItems.Count>0;
        };
        menu.Items.Add(Lang.T("工具箱"),null,(s,e)=>{RestoreWindow();OpenHub();});
    }
    string Report(string preflight){
        var b=session;var batch=Live?b.recent:null;
        return "Pro2Link 2.4.0   /   Windows "+Bridge.Build()+" x64\r\n"+preflight.Split('\n')[0]+
            "\r\nXInput   ·   "+(Live&&b.Attached?Lang.T("已连接"):b!=null&&b.Attached?Lang.T("等待输入"):Lang.T("未连接"))+
            "\r\n"+(b==null?lastFault:b.FaultStage+"   BLE "+b.Counters)+
            "\r\n"+(batch==null?"":Grade()+"  "+batch.Line())+
            "\r\n"+(Live&&b.battery!=null?b.battery.Label:"");
    }
}
