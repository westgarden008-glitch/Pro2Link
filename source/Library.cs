using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Threading.Tasks;
using Microsoft.Win32;

sealed class LibraryEntry {
    public string Name,Dir,Id,Art,Exe;
    public string Token {get{return PlayTime.Key(Id!=null?"steam/"+Id:Exe??Name);}}
    public int Scene {
        get {
            switch(Id){
                case "1551360":case "1293830":case "244210":return 0;
                case "367520":case "2358720":case "1245620":return 1;
                case "1426210":case "2001120":return 2;
                case "1687950":case "271590":case "3240220":return 3;
                case "413150":return 4;
            }
            return 2;
        }
    }
    public Preferences Suggest(Preferences current){
        // Do not inherit keyboard bindings, macros or another game's remaps.
        var p=Tuning.Recipe(Scene,new Preferences{Letters=current.Letters,Fast=current.Fast,Vibration=current.Vibration});
        int dz=new[]{4,6,5,8,10}[Scene];
        p.Tune.Values[6]=p.Tune.Values[7]=dz;
        return p;
    }
    static string Value(string s,string key){
        return Regex.Match(s,"\""+key+"\"\\s*\"([^\"\\r\\n]+)\"",RegexOptions.IgnoreCase).Groups[1].Value;
    }
    static bool Local(string s){
        return !String.IsNullOrEmpty(s)&&Regex.IsMatch(s,@"^[a-zA-Z]:[\\/]")&&
            new DriveInfo(s.Substring(0,1)).DriveType==DriveType.Fixed;
    }
    static string Small(string file){
        return File.Exists(file)&&new FileInfo(file).Length<=1048576?File.ReadAllText(file):"";
    }
    static string Cover(string root,string id){
        var cache=Path.Combine(root,"appcache","librarycache");
        string dir=Path.Combine(cache,id);
        var candidates=new List<string>();
        if(Directory.Exists(dir)){
            candidates.AddRange(Directory.GetFiles(dir));
            foreach(string sub in Directory.EnumerateDirectories(dir)){
                if((File.GetAttributes(sub)&FileAttributes.ReparsePoint)!=0)continue;
                candidates.AddRange(Directory.GetFiles(sub));
            }
        }
        foreach(string key in new[]{"header","library_hero","library_capsule","library_600x900"}){
            foreach(var f in candidates){
                if(Regex.IsMatch(Path.GetFileName(f),"^"+key+@"(?!_blur)(_[a-z]+)?\.(jpg|png)$",RegexOptions.IgnoreCase))return f;
            }
            foreach(var ext in new[]{".jpg",".png"}){
                var f=Path.Combine(cache,id+"_"+key+ext);
                if(File.Exists(f))return f;
            }
        }
        return null;
    }
    public static List<LibraryEntry> Steam(string root){
        var result=new List<LibraryEntry>();
        var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>();
        if(!Local(root))return result;
        roots.Add(Path.GetFullPath(root));
        try{
            string config=Small(Path.Combine(root,"steamapps","libraryfolders.vdf"));
            foreach(Match m in Regex.Matches(config,"\"path\"\\s*\"([^\"\\r\\n]+)\"",RegexOptions.IgnoreCase)){
                var path=m.Groups[1].Value.Replace(@"\\",@"\");
                if(Local(path))roots.Add(Path.GetFullPath(path));
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
        foreach(string folder in roots)try{
            var apps=Path.Combine(folder,"steamapps");
            foreach(string file in Directory.EnumerateFiles(apps,"appmanifest_*.acf"))try{
                string s=Small(file),id=Value(s,"appid"),name=Value(s,"name"),dir=Value(s,"installdir");
                if(!Regex.IsMatch(id,"^[0-9]{1,10}$")||id=="228980"||name==""||dir==""||
                    dir.IndexOfAny(Path.GetInvalidFileNameChars())>=0||dir.TrimEnd(' ','.')!=dir)continue;
                var path=Path.Combine(apps,"common",dir);
                if(!Directory.Exists(path)||!seen.Add(id))continue;
                var g=new LibraryEntry{Name=name,Dir=path,Id=id};
                result.Add(g);
                g.Art=Cover(root,id);
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
        }catch(IOException){}catch(UnauthorizedAccessException){}
        result.Sort((a,b)=>String.Compare(a.Name,b.Name,StringComparison.CurrentCultureIgnoreCase));
        return result;
    }
    public static string Install(){
        return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) as string??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam");
    }
    public static string NewName(string folder,string label){
        foreach(char c in Path.GetInvalidFileNameChars())label=label.Replace(c,' ');
        label=label.Trim().TrimEnd('.');
        if(label.Length>17)label=label.Substring(0,17).TrimEnd(' ','.');
        if(label.Length==0)label="Game";
        if(Char.IsHighSurrogate(label[label.Length-1]))label=label.Substring(0,label.Length-1);
        for(int i=0;i<10000;i++){
            string candidate=i==0?label:label+"-"+i;
            if(!File.Exists(Tuning.ProfilePath(folder,candidate)))return candidate;
        }
        throw new IOException();
    }
    public static Image Thumbnail(string file){
        if(file==null)return null;
        try{
            if(new FileInfo(file).Length>6000000)return null;
            using(var img=Image.FromFile(file)){
                if(img.Width>4096||img.Height>4096)return null;
                double k=Math.Min(450.0/img.Width,256.0/img.Height);
                return new Bitmap(img,Math.Max(1,(int)(img.Width*k)),Math.Max(1,(int)(img.Height*k)));
            }
        }catch{return null;}
    }
}

sealed class PlayTime {
    readonly Dictionary<string,long> totals=new Dictionary<string,long>();
    readonly string path;
    string last;
    long prev,saved;
    bool dirty;
    public PlayTime(string file){
        path=file;
        try{
            if(File.Exists(file)&&new FileInfo(file).Length<1048576)
                foreach(string line in File.ReadAllLines(file)){
                    var p=line.Split('|');long n;
                    if(p.Length==2&&Regex.IsMatch(p[0],"^[A-F0-9]{32}$")&&long.TryParse(p[1],out n)&&n>0&&n<1000000000000L)totals[p[0]]=n;
                }
        }catch{}
    }
    public static string Key(string exe){
        using(var hash=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(exe.ToUpperInvariant())),0,16).Replace("-","");
    }
    public long Total(string exe){
        long n;return !String.IsNullOrEmpty(exe)&&totals.TryGetValue(Key(exe),out n)?n:0;
    }
    public void Tick(string exe,long now){
        if(!String.IsNullOrEmpty(exe)&&exe==last&&now>prev&&now-prev<6000){
            totals[Key(exe)]=Total(exe)+now-prev;dirty=true;
        }
        last=exe;prev=now;
        if(now-saved>=60000){Flush();saved=now;}
    }
    public void Flush(){
        if(!dirty)return;
        var s=new List<string>();foreach(var a in totals)s.Add(a.Key+"|"+a.Value);
        try{Preferences.Atomic(path,s.ToArray());dirty=false;}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}
sealed class GameShelf {
    readonly string file;
    readonly HashSet<string> stars=new HashSet<string>();
    readonly Dictionary<string,long> dates=new Dictionary<string,long>(),duration=new Dictionary<string,long>();
    string current="";
    long start;
    public GameShelf(string path){
        file=path;
        try{
            if(!File.Exists(path)||new FileInfo(path).Length>1048576)return;
            foreach(var line in File.ReadAllLines(path)){
                var a=line.Split('|');long d,t;
                if(!Regex.IsMatch(a[0],"^[0-9A-F]{32}$"))continue;
                if(a.Length==1)stars.Add(a[0]);
                else if(a.Length==3&&long.TryParse(a[1],out d)&&d>0&&d<=DateTime.MaxValue.Ticks&&long.TryParse(a[2],out t)&&t>0&&t<1000000000000L){
                    dates[a[0]]=d;duration[a[0]]=t;
                }
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    public bool Has(LibraryEntry g){return stars.Contains(g.Token);}
    public void Toggle(LibraryEntry g){
        string k=g.Token;bool added=stars.Add(k);if(!added)stars.Remove(k);
        try{Save();}catch{if(added)stars.Remove(k);else stars.Add(k);throw;}
    }
    public long Recent(LibraryEntry g){
        long d;return g.Exe!=null&&dates.TryGetValue(PlayTime.Key(g.Exe),out d)?d:0;
    }
    public long Last(LibraryEntry g){
        long t;return g.Exe!=null&&duration.TryGetValue(PlayTime.Key(g.Exe),out t)?t:0;
    }
    public void Track(string path,PlayTime play){
        if(String.Equals(path,current,StringComparison.OrdinalIgnoreCase))return;
        if(current!=""){
            long delta=play.Total(current)-start;
            if(delta>0){
                string k=PlayTime.Key(current);dates[k]=DateTime.UtcNow.Ticks;duration[k]=delta;
                try{Save();}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
        current=path;start=play.Total(path);
    }
    void Save(){
        var lines=new List<string>(stars);
        foreach(var p in dates)lines.Add(p.Key+"|"+p.Value+"|"+duration[p.Key]);
        Preferences.Atomic(file,lines.ToArray());
    }
}
partial class Window {
    GameShelf shelf;
    PlayTime play;
    readonly Stopwatch playClock=Stopwatch.StartNew();
    sealed partial class Hub {
        string CopyProfile(Preferences p,string name){
            string label=LibraryEntry.NewName(w.Folder,name);
            p.Save(Tuning.ProfilePath(w.Folder,label));w.RefreshLists();
            profiles.SelectedIndex=profiles.FindStringExact(label);return label;
        }
        void Backup(bool restore){
            using(var d=new FolderBrowserDialog{ShowNewFolderButton=!restore,Description=restore?Lang.T("恢复配置"):Lang.T("备份全部")}){
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                int done=0,skipped=0;
                try{
                    if(!restore){
                        var folder=Path.Combine(d.SelectedPath,"Pro2Link-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,5));
                        Directory.CreateDirectory(folder);
                        foreach(var name in w.Profiles()){
                            var p=w.Lookup(name);
                            if(p==null){skipped++;continue;}
                            p.Save(Path.Combine(folder,"profile-"+name+".pro2"));done++;
                        }
                    }else{
                        var files=Directory.GetFiles(d.SelectedPath,"profile-*.pro2");
                        if(files.Length>256)throw new IOException();
                        foreach(var file in files){
                            bool bad;var p=Preferences.Load(file,out bad);
                            string name=Path.GetFileNameWithoutExtension(file).Substring(8);
                            if(bad||!File.Exists(file)||name.Length==0){skipped++;continue;}
                            try{
                                if(File.Exists(Tuning.ProfilePath(w.Folder,name)))name=LibraryEntry.NewName(w.Folder,name);
                                p.Save(Tuning.ProfilePath(w.Folder,name));done++;
                            }catch(ArgumentException){skipped++;}
                        }
                    }
                    Say(Lang.T("完成")+"  "+done+"    /    "+Lang.T("跳过")+"  "+skipped);
                }catch{Say(Lang.T("文件操作失败，已完成 ")+done);}
                finally{w.RefreshLists();}
            }
        }
        void Duplicate(){
            try{
                var p=w.Lookup(profiles.Text);
                if(p==null){Say(Lang.T("请先选择有效配置。"));return;}
                Say(Lang.T("已保存 · ")+CopyProfile(p,profiles.Text));
            }catch{WarnWrite();}
        }
        static string Describe(Preferences p){
            var t=p.Tune;
            return Preferences.Names[p.Mode]+" "+(p.Vibration?p.Level:0)+"%   /   "+Lang.T("死区")+" "+t.Values[6]+" · "+t.Values[7]+"%   /   GL "+Tuning.Targets[t.Destination(25,p.Letters)]+"   GR "+Tuning.Targets[t.Destination(24,p.Letters)];
        }
        void CompareProfiles(){
            var p=w.Lookup(profiles.Text);
            if(p==null){Say(Lang.T("请先选择有效配置。"));return;}
            var a=w.Current();
            using(var form=Sheet(Lang.T("配置对比"),355)){
                int i=0;
                foreach(var item in new[]{a,p}){
                    int y=18+i*126;
                    L(form,i==0?Lang.T("当前设置"):profiles.Text,22,y,620,32,em,w.mint);
                    L(form,Describe(item),22,y+37,642,32,normal,w.ink);
                    L(form,Lang.T("震动增强")+"   "+String.Join("  /  ",item.Tune.fx)+"      "+Lang.T("动态调节")+"  "+item.Tune.adaptive+"%     "+Lang.T("键鼠绑定")+"  "+Array.FindAll(item.Tune.desktop,x=>x!=0).Length,22,y+72,640,31,tiny,w.faint);
                    i++;
                }
                B(form,Lang.T("应用"),344,286,149,()=>{w.SelectProfile(profiles.Text);form.Close();});
                B(form,Lang.T("完成"),509,286,148,form.Close);form.ShowDialog(this);
            }
        }
        void Center(){
            using(var f=Sheet(Lang.T("游戏配置中心"),592)){
                var all=new List<LibraryEntry>();
                Preferences original=null;string originalLabel=null;Preferences preview=null;string game="";
                Button undo=null;
                var cards=new Panel[3];var pics=new PictureBox[3];var marks=new Label[3];var titles=new Label[3];var info=new Label[3];
                var current=new LibraryEntry[3];
                int offset=0,pick=0;
                L(f,Lang.T("游戏配置中心"),21,11,290,42,head,w.ink);
                var find=new TextBox{Font=normal,BackColor=dim,ForeColor=w.ink,BorderStyle=BorderStyle.FixedSingle};
                L(f,Lang.T("搜索"),302,16,80,33,normal,w.faint);Put(f,find,384,20,277,30);
                var desc=L(f,"",22,326,643,39,em,w.mint);
                var hint=L(f,"",22,363,640,44,tiny,w.faint);
                var pageNo=L(f,"",260,277,174,32,normal,w.faint);
                pageNo.TextAlign=ContentAlignment.MiddleCenter;
                var filter=List(f,108,279,147,new[]{Tr("全部游戏","All games","全ゲーム"),Tr("收藏","Favorites","お気に入り"),Tr("最近游玩","Recent","最近プレイ")});
                Button favorite=null,launch=null;
                var report=L(f,"",23,532,455,40,tiny,w.faint);
                Action<int> select=i=>{
                    pick=i;
                    for(int j=0;j<3;j++)cards[j].BackColor=i==j?slate:dim;
                    var g=current[i];
                    favorite.Enabled=launch.Enabled=g!=null;
                    favorite.Text=g!=null&&w.shelf.Has(g)?Tr("★ 已收藏","★ Saved","★ 登録済み"):Tr("☆ 收藏","☆ Favorite","☆ 登録");
                    long date=g==null||!w.config.TrackTime?0:w.shelf.Recent(g);
                    report.Text=date>0?Tr("上次前台","Last session","前回のプレイ")+"   "+new DateTime(date,DateTimeKind.Utc).ToLocalTime().ToString("MM-dd HH:mm")+"   ·   "+((long)TimeSpan.FromMilliseconds(w.shelf.Last(g)).TotalHours).ToString("00")+TimeSpan.FromMilliseconds(w.shelf.Last(g)).ToString(@"\:mm\:ss"):Tr("开启自动切换和时长统计后，记录已绑定游戏。","Enable auto-switch and tracking for bound games.","自動切替と計測を有効にすると記録します。");
                    desc.Text=g==null&&filter.SelectedIndex!=0?Tr("暂无结果","No results","該当なし"):g==null?Lang.T("未发现游戏，可手动绑定 EXE。"):Lang.T("推荐")+" · "+Tuning.Scenes[g.Scene]+"     "+Describe(g.Suggest(w.Current()));
                    hint.Text=g==null?Lang.T("选择 Steam 安装目录，或在游戏配置页手动绑定。"):
                        (g.Exe==null?g.Dir:g.Exe);
                };
                Action render=()=>{
                    var list=all.FindAll(g=>g.Name.IndexOf(find.Text.Trim(),StringComparison.CurrentCultureIgnoreCase)>=0);
                    if(filter.SelectedIndex==1)list.RemoveAll(g=>!w.shelf.Has(g));
                    if(filter.SelectedIndex==2){list.RemoveAll(g=>!w.config.TrackTime||w.shelf.Recent(g)==0);list.Sort((a,b)=>w.shelf.Recent(b).CompareTo(w.shelf.Recent(a)));}
                    if(offset>=list.Count)offset=Math.Max(0,(list.Count-1)/3*3);
                    pageNo.Text=(list.Count==0?0:offset/3+1)+"  /  "+((list.Count+2)/3);
                    for(int j=0;j<3;j++){
                        var g=current[j]=offset+j<list.Count?list[offset+j]:null;
                        cards[j].Visible=g!=null;
                        var old=pics[j].Image;pics[j].Image=null;if(old!=null)old.Dispose();
                        if(g==null)continue;
                        var art=LibraryEntry.Thumbnail(g.Art);
                        marks[j].Visible=art==null;pics[j].Visible=art!=null;pics[j].Image=art;
                        titles[j].Text=g.Name;
                        info[j].Text=g.Exe!=null&&w.config.Games.ContainsKey(g.Exe)?w.config.Games[g.Exe]:Tuning.Scenes[g.Scene];
                        if(w.config.TrackTime)info[j].Text+="  ·  "+(w.play.Total(g.Exe)/60000)+" min";
                    }
                    select(current[pick]==null?0:pick);
                };
                for(int j=0;j<3;j++){
                    int k=j;
                    var card=cards[j]=new Panel{Cursor=Cursors.Hand};Put(f,card,22+j*216,69,207,190);
                    var mark=marks[j]=L(card,"PRO  2",5,3,197,99,head,blue);mark.TextAlign=ContentAlignment.MiddleCenter;
                    var img=pics[j]=new PictureBox{BackColor=dim,SizeMode=PictureBoxSizeMode.Zoom};
                    Put(card,img,5,4,197,99);img.BringToFront();
                    titles[j]=L(card,"",10,107,189,46,em,w.ink);
                    info[j]=L(card,"",10,153,189,30,tiny,w.mint);
                    card.Click+=(a,e)=>select(k);
                    foreach(Control c in card.Controls)c.Click+=(a,e)=>select(k);
                }
                favorite=B(f,"",438,276,137,()=>{
                    var g=current[pick];if(g==null)return;
                    try{w.shelf.Toggle(g);render();}catch{hint.Text=Lang.T("保存失败");}
                });
                launch=B(f,Tr("启动游戏","Play","起動"),489,534,172,()=>{
                    var g=current[pick];if(g==null)return;
                    try{
                        if(g.Id!=null&&Regex.IsMatch(g.Id,@"\A[0-9]{1,10}\z")){
                            using(Process.Start("steam://rungameid/"+g.Id)){}
                        }else{
                            if(!Settings.LocalGame(g.Exe)||!w.config.Games.ContainsKey(g.Exe)||!File.Exists(g.Exe))throw new IOException();
                            if(MessageBox.Show(f,Tr("启动此程序？","Start this program?","このプログラムを起動しますか？")+"\n"+g.Exe,g.Name,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                            using(Process.Start(new ProcessStartInfo(g.Exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(g.Exe)})){}
                        }
                    }catch{hint.Text=Tr("启动失败，请检查路径或 Steam。","Check the path or Steam.","パスまたは Steam を確認してください。");}
                });
                filter.SelectedIndexChanged+=(a,e)=>{offset=pick=0;render();};
                find.TextChanged+=(a,e)=>{offset=pick=0;render();};
                B(f,"‹",22,276,75,()=>{offset=Math.Max(0,offset-3);pick=0;render();});
                B(f,"›",584,276,77,()=>{offset+=3;pick=0;render();});
                Check(f,Lang.T("统计前台游戏时长"),22,484,289,w.config.TrackTime,v=>{w.shelf.Track("",w.play);w.play.Tick("",w.playClock.ElapsedMilliseconds);w.config.TrackTime=v;w.shelf.Track(v?w.activeGame:"",w.play);w.SaveOptions();render();});
                B(f,Lang.T("完成"),526,483,135,f.Close);
                undo=B(f,Lang.T("撤销试用"),327,483,187,()=>{
                    if(original!=null&&game==w.activeGame&&w.Current().Same(preview)){
                        w.Disarm();w.profile=originalLabel;w.Apply(original);
                    }
                    original=preview=null;undo.Enabled=false;select(pick);
                });
                undo.Enabled=false;
                B(f,Lang.T("应用推荐"),223,421,180,()=>{
                    var g=current[pick];if(g==null)return;
                    if(original==null||!w.Current().Same(preview)||game!=w.activeGame){
                        original=w.Current();originalLabel=w.profile;game=w.activeGame;
                    }
                    w.Disarm();w.profile="";preview=g.Suggest(w.Current());w.Apply(preview);
                    undo.Enabled=true;
                    hint.Text=Lang.T("已临时应用。绑定后可自动切换。");
                });
                B(f,Lang.T("保存推荐并绑定"),413,421,248,()=>{
                    var g=current[pick];if(g==null)return;
                    using(var d=new OpenFileDialog{InitialDirectory=g.Dir,Filter="Game|*.exe",CheckFileExists=true,RestoreDirectory=true}){
                        if(d.ShowDialog(f)!=DialogResult.OK)return;
                        var exe=d.FileName;
                        if(!Settings.LocalGame(exe)||String.Equals(exe,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase)||
                           !exe.StartsWith(g.Dir.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase)){
                            hint.Text=Lang.T("请选择该游戏目录中的 EXE。");return;
                        }
                        if(w.config.Games.ContainsKey(exe)&&MessageBox.Show(f,Lang.T("替换现有绑定？原配置会保留。"),g.Name,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
                        try{
                            if(original!=null&&game==w.activeGame&&w.Current().Same(preview)){
                                w.profile=originalLabel;w.Apply(original);
                            }
                            undo.Enabled=false;original=preview=null;
                            var label=CopyProfile(g.Suggest(w.Current()),g.Name);
                            w.Disarm();if(exe.Equals(w.activeGame,StringComparison.OrdinalIgnoreCase))w.SwitchGame("");
                            w.config.Games[exe]=label;g.Exe=exe;w.SaveOptions();Lists();w.ScanGames();render();
                            hint.Text=w.config.Auto?Lang.T("已绑定"):Lang.T("已绑定。请在游戏配置页开启自动切换。");
                        }catch{hint.Text=Lang.T("保存失败");}
                    }
                });
                Button choose=null;
                Func<string,Task> scan=async root=>{
                    choose.Enabled=false;hint.Text=Lang.T("检测中");
                    try{
                        var items=await Task.Run(()=>LibraryEntry.Steam(root??LibraryEntry.Install()));
                        if(f.IsDisposed||!f.Visible)return;
                        all=items;
                        foreach(var exe in w.config.Games.Keys){
                            var g=all.Find(x=>x.Exe==null&&exe.StartsWith(x.Dir.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase));
                            if(g==null){g=new LibraryEntry{Name=Path.GetFileNameWithoutExtension(exe),Dir=Path.GetDirectoryName(exe)};all.Add(g);}
                            g.Exe=exe;
                        }
                        offset=pick=0;render();
                    }catch{if(!f.IsDisposed)hint.Text=Lang.T("检测失败");}
                    finally{if(!f.IsDisposed)choose.Enabled=true;}
                };
                choose=B(f,Lang.T("选择 Steam 目录"),22,421,191,async ()=>{
                    using(var d=new FolderBrowserDialog{ShowNewFolderButton=false}){
                        if(d.ShowDialog(f)==DialogResult.OK)await scan(d.SelectedPath);
                    }
                });
                f.Shown+=async(a,e)=>await scan(null);
                render();f.ShowDialog(this);
                foreach(var p in pics)if(p.Image!=null)p.Image.Dispose();
            }
        }
    }
}
