using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;

static class Snapshot {
    static bool Allowed(string name){
        return Regex.IsMatch(name,@"\A(preferences\.ini|options-v2\.ini|personal\.ini|(links|time|shelf)-v1\.txt|cal-[0-9A-F]{24}\.ini(\.health)?|profiles/profile-[^\\/:*?""<>|\x00-\x1f]{1,24}\.ini)\z");
    }
    static void Check(string path){
        if((File.Exists(path)||Directory.Exists(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException();
    }
    static string Hash(string content){
        using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(content)));
    }
    public static void Save(string root,string file){
        var rows=new List<string>();long total=0;
        foreach(string prefix in new[]{"","profiles/"}){
            var dir=Path.Combine(root,prefix);Check(dir);
            if(!Directory.Exists(dir))continue;
            foreach(string path in Directory.EnumerateFiles(dir)){
                string name=prefix+Path.GetFileName(path);
                if(!Allowed(name))continue;
                Check(path);long n=new FileInfo(path).Length;total+=n;
                if(n>1048576||total>8388608||rows.Count>=4096)throw new IOException();
                rows.Add(name+"|"+Convert.ToBase64String(File.ReadAllBytes(path)));
            }
        }
        string digest=Hash(String.Join("\n",rows));
        rows.Insert(0,"Pro2Link/1 "+digest);Preferences.Atomic(file,rows.ToArray());
    }
    static void Write(string path,byte[] data){
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllBytes(tmp,data);
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static int Restore(string root,string file){
        if(new FileInfo(file).Length>16777216)throw new InvalidDataException();
        var lines=File.ReadAllLines(file);
        if(lines.Length<2||lines.Length>4097||lines[0]!="Pro2Link/1 "+Hash(String.Join("\n",lines,1,lines.Length-1)))throw new InvalidDataException();
        var data=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        Check(root);Check(Path.Combine(root,"profiles"));
        for(int i=1;i<lines.Length;i++){
            var a=lines[i].Split('|');
            if(a.Length!=2||!Allowed(a[0]))throw new InvalidDataException();
            string dest=Path.Combine(root,a[0]);Check(dest);
            byte[] bytes=Convert.FromBase64String(a[1]);
            if(bytes.Length>1048576||data.ContainsKey(dest))throw new InvalidDataException();
            data.Add(dest,bytes);
        }
        Save(root,Path.Combine(root,"before-restore-"+Guid.NewGuid().ToString("N")+".p2backup"));
        var old=new Dictionary<string,byte[]>();
        try{
            foreach(var p in data){
                byte[] prev=File.Exists(p.Key)?File.ReadAllBytes(p.Key):null;
                Write(p.Key,p.Value);old.Add(p.Key,prev);
            }
        }catch{
            foreach(var p in old)if(p.Value==null)File.Delete(p.Key);else Write(p.Key,p.Value);
            throw;
        }
        return data.Count;
    }
}
static class NewRelease {
    public static Version Parse(string data){
        var match=Regex.Match(data,"\"tag_name\"\\s*:\\s*\"v?([0-9]{1,5}\\.[0-9]{1,5}\\.[0-9]{1,5})\"");
        if(!match.Success)throw new InvalidDataException();
        return Version.Parse(match.Groups[1].Value);
    }
    public static async Task<Version> Check(){
        var req=(HttpWebRequest)WebRequest.Create("https://api.github.com/repos/westgarden008-glitch/Pro2Link/releases/latest");
        req.UserAgent="Pro2Link/2.4.0";req.AllowAutoRedirect=false;
        using(var timer=new System.Threading.Timer(x=>req.Abort(),null,10000,-1))
        using(var response=(HttpWebResponse)await req.GetResponseAsync().ConfigureAwait(false))
        using(var stream=response.GetResponseStream())
        using(var reader=new StreamReader(stream)){
            if(response.StatusCode!=HttpStatusCode.OK)throw new IOException();
            var buffer=new char[65536];
            int n=await reader.ReadBlockAsync(buffer,0,buffer.Length).ConfigureAwait(false);
            return Parse(new string(buffer,0,n));
        }
    }
}
partial class Window {
    Icon batteryIcon;
    int batteryMark=-1;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);
    void PaintBattery(Battery b){
        int mark=b==null?-1:b.Bars+(b.Charging?10:b.External?20:0);
        if(mark==batteryMark)return;
        Icon next=null;
        try{
            if(b!=null){
                using(var bmp=new Bitmap(32,32))
                using(var g=Graphics.FromImage(bmp))
                using(var brush=new SolidBrush(b.Low?Color.FromArgb(255,174,92):mint))
                using(var font=new Font(FontFamily.GenericSansSerif,23,FontStyle.Bold,GraphicsUnit.Pixel)){
                    g.Clear(Color.FromArgb(22,36,53));
                    g.FillRectangle(brush,1,28,Math.Max(1,30*b.Bars/9),3);
                    TextRenderer.DrawText(g,b.Bars.ToString(),font,new Rectangle(0,0,32,27),brush.Color,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
                    IntPtr h=bmp.GetHicon();
                    try{using(var temp=Icon.FromHandle(h))next=(Icon)temp.Clone();}finally{DestroyIcon(h);}
                }
            }
            tray.Icon=next??SystemIcons.Application;
            if(batteryIcon!=null)batteryIcon.Dispose();
            batteryIcon=next;batteryMark=mark;
        }catch{if(next!=null)next.Dispose();}
    }
    int accent;
    string PersonalPath{get{return Path.Combine(Root,"personal.ini");}}
    static void RestoreOnLaunch(){
        using(var d=new OpenFileDialog{Filter="Pro2Link|*.p2backup",RestoreDirectory=true}){
            if(d.ShowDialog()!=DialogResult.OK)return;
            if(MessageBox.Show(Tr("只恢复可信备份。同名设置将被覆盖，现有文件先备份。","Only restore a trusted backup. Matching files will be backed up and replaced.","信頼できるバックアップのみ使用してください。同名の設定は退避後に上書きします。")+"\n"+d.FileName,"Pro2Link",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            try{
                int n=Snapshot.Restore(Path.GetDirectoryName(Preferences.Location),d.FileName);
                MessageBox.Show(Tr("已恢复文件数 ","Files restored ","復元したファイル数 ")+n);
            }catch{MessageBox.Show(Tr("恢复失败，请检查文件和目录权限。","Restore failed. Check the file and permissions.","復元できません。ファイルと権限を確認してください。"));}
        }
    }
    static string GuideText(){return Tr("① 拔掉 USB，打开蓝牙。点「开始连接」，长按顶部 SYNC，接通后松开。\n② 打开工具箱测试按键。试震倒数 2 秒，绿色指示灯应固定一盏。\n③ 在 Steam 查看 Xbox 360 控制器。游戏时保持助手运行。","1   Unplug USB and enable Bluetooth. Start connection and hold SYNC until connected.\n2   Test buttons and rumble in Toolbox. Wait 2 seconds for vibration.\n3   Check Xbox 360 Controller in Steam. Keep Pro2Link running.","① USB を抜き Bluetooth を有効にします。接続開始後、接続まで SYNC を長押し。\n② ツールでボタンと振動を確認します。振動は 2 秒後です。\n③ Steam の Xbox 360 コントローラーを確認し、アプリを起動したままにします。");}
    sealed partial class Hub {
        void Personal(){
            using(var f=Sheet(Tr("个性化与更新","Preferences & updates","個人設定・更新"),539)){
                L(f,Tr("个性化与更新","Preferences & updates","個人設定・更新"),22,13,610,39,head,w.mint);
                L(f,Tr("强调色 · 重启后生效","Accent · restart required","アクセント色・再起動後に反映"),22,67,350,35,normal,w.ink);
                var color=List(f,396,69,262,new[]{Tr("薄荷绿","Mint","ミント"),Tr("晴空蓝","Sky","スカイ"),Tr("淡紫","Lilac","ライラック")});
                color.SelectedIndex=w.accent;
                color.SelectedIndexChanged+=(s,e)=>{
                    try{Preferences.Atomic(w.PersonalPath,new[]{color.SelectedIndex.ToString()});w.accent=color.SelectedIndex;}
                    catch{MessageBox.Show(f,Lang.T("保存失败"));}
                };
                L(f,Tr("首次使用","Quick start","はじめに"),22,118,602,31,em,w.mint);
                L(f,GuideText(),22,154,630,117,tiny,w.ink);
                L(f,(Preferences.Portable?Tr("便携模式","Portable","ポータブル"):Tr("本机设置","Local settings","ローカル設定"))+"   ·   "+w.Root,22,272,635,37,tiny,w.faint);
                L(f,Tr("启动参数 --portable 将设置放在程序旁。用 --restore 选择备份恢复。备份含游戏路径、设备标识摘要和历史，请妥善保管。","Use --portable for settings beside the app. Start with --restore to recover. Backups contain game paths, hashed IDs and history.","--portable でアプリ横に保存。--restore で復元。バックアップはゲームパス、識別子のハッシュ、履歴を含みます。"),22,308,635,67,tiny,w.faint);
                B(f,Tr("备份设置","Back up","バックアップ"),22,383,183,()=>{
                    using(var d=new SaveFileDialog{Filter="Pro2Link|*.p2backup",FileName="Pro2Link-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".p2backup",RestoreDirectory=true}){
                        if(d.ShowDialog(f)!=DialogResult.OK)return;
                        try{
                            if(!d.FileName.EndsWith(".p2backup",StringComparison.OrdinalIgnoreCase))throw new IOException();
                            w.play.Flush();Snapshot.Save(w.Root,d.FileName);
                            MessageBox.Show(f,Tr("备份完成","Backup saved","保存しました"));
                        }catch{MessageBox.Show(f,Lang.T("保存失败"));}
                    }
                });
                var msg=L(f,Tr("仅点击检查时连接 GitHub。不会自动下载或安装。","Checks GitHub only on request. No auto-install.","確認時のみ GitHub に接続。自動インストールはしません。"),22,435,635,74,tiny,w.faint);
                Button update=null;
                update=B(f,Tr("检查更新","Check updates","更新を確認"),221,383,220,async ()=>{
                    update.Enabled=false;msg.Text=Lang.T("检测中");
                    try{
                        Version v=await NewRelease.Check();
                        if(f.IsDisposed)return;
                        msg.Text=v>new Version(2,4,0)?Tr("有新版本，可前往发布页","New version on Releases","新版があります")+"   v"+v:Tr("未发现更新","No update available","更新はありません")+"   ·   GitHub v"+v;
                    }catch{if(!f.IsDisposed)msg.Text=Tr("检查失败，可稍后重试。","Check failed. Try later.","確認できませんでした。");}
                    finally{if(!f.IsDisposed)update.Enabled=true;}
                });
                B(f,Tr("打开发布页","Releases","リリース"),456,383,202,()=>{
                    try{using(System.Diagnostics.Process.Start("https://github.com/westgarden008-glitch/Pro2Link/releases")){}}
                    catch{msg.Text=Lang.T("检测失败");}
                });
                f.ShowDialog(this);
            }
        }
    }
}
