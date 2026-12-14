using System;
using System.Windows.Forms;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;

partial class Window {
    sealed class Canvas:Panel {public Canvas(){DoubleBuffered=true;ResizeRedraw=true;}}
    sealed partial class Hub:Form {
        readonly Window w;
        readonly Font normal,em,tiny,head;
        readonly Panel[] pages=new Panel[6];
        readonly Button[] tabs=new Button[6];
        readonly Color dim=Color.FromArgb(18,31,46),blue=Color.FromArgb(126,192,255),slate=Color.FromArgb(48,65,86),warn=Color.FromArgb(255,190,110);
        readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
        int page;
        bool busy;
        Label tip,status;
        int D(int v){return w.S(v);}
        void Put(Control parent,Control c,int x,int y,int a,int b){
            c.SetBounds(D(x),D(y),D(a),D(b));parent.Controls.Add(c);
        }
        Label L(Control p,string s,int x,int y,int a,int b,Font f,Color color){
            var box=new Label{Text=s,Font=f,ForeColor=color,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true};
            Put(p,box,x,y,a,b);return box;
        }
        Button B(Control p,string s,int x,int y,int a,Action act){
            var b=new Button{Text=s,BackColor=slate,FlatStyle=FlatStyle.Flat,ForeColor=w.ink,Font=em,Cursor=Cursors.Hand,UseMnemonic=false};
            b.FlatAppearance.BorderSize=0;b.Click+=(o,e)=>act();Put(p,b,x,y,a,36);return b;
        }
        CheckBox Check(Control p,string s,int x,int y,int width,bool value,Action<bool> action){
            var c=new CheckBox{Text=s,Checked=value,ForeColor=w.ink,Font=normal,Cursor=Cursors.Hand};
            Put(p,c,x,y,width,34);c.CheckedChanged+=(a,b)=>{if(!busy)action(c.Checked);};return c;
        }
        ComboBox List(Control p,int x,int y,int width,string[] choices){
            var c=new ComboBox{Font=normal,DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,BackColor=slate,ForeColor=w.ink,DropDownWidth=D(Math.Max(width,160))};
            Put(p,c,x,y,width,31);c.DrawMode=DrawMode.OwnerDrawFixed;c.ItemHeight=D(20);
            c.DrawItem+=(s,e)=>{
                if(e.Index<0)return;
                bool active=(e.State&DrawItemState.Selected)!=0&&(e.State&DrawItemState.ComboBoxEdit)==0;
                using(var br=new SolidBrush(active?w.mint:slate))e.Graphics.FillRectangle(br,e.Bounds);
                TextRenderer.DrawText(e.Graphics,(string)c.Items[e.Index],normal,e.Bounds,active?w.BackColor:w.ink,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
            };
            c.Items.AddRange(choices);if(choices.Length>0)c.SelectedIndex=0;return c;
        }
        Canvas View(Control p,int x,int y,int a,int b,Action<Graphics> paint){
            var c=new Canvas{BackColor=dim};Put(p,c,x,y,a,b);
            c.Paint+=(s,e)=>{var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(w.scale,w.scale);paint(g);};
            return c;
        }
        void Say(string s){tip.Text=s;}
        public Hub(Window owner){
            w=owner;BackColor=w.BackColor;ForeColor=w.ink;AutoScaleMode=AutoScaleMode.None;
            Text=Lang.T("Pro2Link  ·  工具箱");MaximizeBox=false;FormBorderStyle=FormBorderStyle.FixedSingle;
            StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(D(728),D(634));
            normal=w.F(14,false);em=w.F(14,true);tiny=w.F(13,false);head=w.F(22,true);
            L(this,Lang.T("工具箱"),22,9,210,46,head,w.ink);
            status=L(this,"",220,14,484,36,normal,w.mint);status.TextAlign=ContentAlignment.MiddleRight;
            var titles=new[]{Lang.T("游戏配置"),Lang.T("连接诊断"),Lang.T("手柄测试"),Lang.T("响应曲线"),Lang.T("快捷操作"),Lang.T("系统设置")};
            for(int i=0;i<6;i++){
                int k=i;tabs[i]=B(this,titles[i],22+115*i,65,108,()=>Go(k));
                pages[i]=new Panel{BackColor=w.card};Put(this,pages[i],22,114,683,440);
            }
            tip=L(this,"",23,564,430,61,tiny,w.faint);
            B(this,Lang.T("设为默认"),465,577,116,()=>{w.SaveDefaults();Say(w.prefText);});
            B(this,Lang.T("完成"),591,577,114,Close).ForeColor=w.mint;
            Games();Network();Device();Curves();Shortcuts();SystemPage();Lists();Sync();Go(0);
            timer.Interval=50;timer.Tick+=(s,e)=>RefreshData();timer.Start();
            FormClosed+=(s,e)=>{
                StopCircle();timer.Dispose();if(w.session!=null)w.session.StopTest();
                w.hub=null;normal.Dispose();em.Dispose();tiny.Dispose();head.Dispose();
            };
        }
        void Go(int i){
            if(page==2&&i!=2)StopCircle();
            if(page==3&&i!=3&&w.session!=null)w.session.StopTest();
            if(i==3){Array.Clear(left,0,left.Length);Array.Clear(right,0,right.Length);}
            page=i;
            for(int j=0;j<pages.Length;j++){
                pages[j].Visible=j==i;tabs[j].BackColor=j==i?w.mint:slate;tabs[j].ForeColor=j==i?w.BackColor:w.ink;
            }
            Say(new[]{Lang.T("游戏路径仅保存在本机，分享配置不会带上路径。"),Lang.T("图表显示输入通知间隔，不含渲染和显示延迟。"),Lang.T("如需校准，请到「手柄调校」的摇杆页。"),Lang.T("曲线即时生效。点「设为默认」可在重启后沿用。"),Lang.T("键鼠输出每次启动都需手动开启。"),Lang.T("系统选项自动保存。语言在下次启动时生效。")}[i]);
            if(i==1)Inspect();RefreshData();
        }
        ComboBox profiles;
        ListBox games;
        readonly List<string> paths=new List<string>();
        void Games(){
            var p=pages[0];
            L(p,Lang.T("已保存的配置"),22,12,310,32,em,w.ink);
            profiles=List(p,22,54,271,new string[0]);
            B(p,Lang.T("应用"),309,48,102,()=>Say(w.SelectProfile(profiles.Text)?Lang.T("已应用"):Lang.T("请先选择有效配置。")));
            B(p,Lang.T("导入"),421,48,112,Import);
            B(p,Lang.T("导出当前"),543,48,119,Export);
            L(p,Lang.T("在手柄调校中保存命名配置。"),22,90,320,34,tiny,w.faint);
            B(p,Lang.T("备份全部"),349,90,150,()=>Backup(false));
            B(p,Lang.T("恢复配置"),511,90,150,()=>Backup(true));
            Check(p,Lang.T("自动切换游戏配置"),22,134,334,w.config.Auto,v=>{
                w.config.Auto=v;w.SaveOptions();if(!v)w.SwitchGame("");w.ScanGames();
            });
            B(p,Lang.T("绑定游戏 EXE"),369,132,158,Bind);
            B(p,Lang.T("解除绑定"),538,132,124,()=>{
                if(games.SelectedIndex<0)return;
                string key=paths[games.SelectedIndex];
                w.config.Games.Remove(key);if(key==w.activeGame)w.SwitchGame("");w.SaveOptions();Lists();
            });
            games=new ListBox{Font=normal,BackColor=dim,ForeColor=w.ink,IntegralHeight=false,HorizontalScrollbar=true,BorderStyle=BorderStyle.None};
            Put(p,games,22,183,639,121);
            B(p,Lang.T("游戏配置中心")+"  ·  Steam",22,314,277,Center).ForeColor=w.mint;
            B(p,Lang.T("复制配置"),311,314,166,Duplicate);
            B(p,Lang.T("配置对比"),489,314,171,CompareProfiles);
            L(p,Lang.T("选择游戏本体程序。游戏运行时自动加载绑定配置，退出后恢复原设置。多个游戏同时运行时优先使用前台游戏，切回桌面时保留当前配置。"),22,356,642,73,normal,w.faint);
        }
        public void Lists(){
            string prev=profiles.Text;
            profiles.Items.Clear();profiles.Items.AddRange(w.Profiles());
            profiles.SelectedIndex=profiles.FindStringExact(prev);
            if(profiles.SelectedIndex<0&&profiles.Items.Count>0)profiles.SelectedIndex=0;
            paths.Clear();games.Items.Clear();
            foreach(var a in w.config.Games){paths.Add(a.Key);games.Items.Add("   "+a.Value+"     /     "+a.Key);}
        }
        void Bind(){
            if(profiles.SelectedIndex<0){Say(Lang.T("请先选择有效配置。"));return;}
            using(var d=new OpenFileDialog{Filter="Game|*.exe",CheckFileExists=true}){
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                if(!Settings.LocalGame(d.FileName)||d.FileName==Application.ExecutablePath){Say(Lang.T("请选择本地游戏程序。"));return;}
                w.Disarm();if(d.FileName.Equals(w.activeGame,StringComparison.OrdinalIgnoreCase))w.SwitchGame("");
                w.config.Games[d.FileName]=profiles.Text;w.SaveOptions();Lists();w.ScanGames();Say(Lang.T("已绑定"));
            }
        }
        void Import(){
            using(var d=new OpenFileDialog{Filter="Pro2Link|*.pro2;*.ini",CheckFileExists=true}){
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                try{
                    bool bad;var prefs=Preferences.Load(d.FileName,out bad);
                    if(bad||!File.Exists(d.FileName))throw new InvalidDataException();
                    string n=Path.GetFileNameWithoutExtension(d.FileName);
                    if(n.Length>20)n=n.Substring(0,20);
                    string label=n;int j=1;
                    while(File.Exists(Tuning.ProfilePath(w.Folder,label)))label=n+"-"+(j++);
                    prefs.Save(Tuning.ProfilePath(w.Folder,label));w.RefreshLists();profiles.SelectedIndex=profiles.FindStringExact(label);
                    Say(Lang.T("已导入，尚未应用。键鼠绑定数 ")+Array.FindAll(prefs.Tune.desktop,k=>k!=0).Length);
                }catch{Say(Lang.T("导入失败，请检查文件格式和名称。"));}
            }
        }
        void Export(){
            using(var d=new SaveFileDialog{Filter="Pro2Link|*.pro2",DefaultExt="pro2",FileName="Pro2Link.pro2"}){
                if(d.ShowDialog(this)!=DialogResult.OK)return;
                try{if(!d.FileName.EndsWith(".pro2",StringComparison.OrdinalIgnoreCase))throw new IOException();
                    w.Current().Save(d.FileName);Say(Lang.T("已导出当前配置。"));}catch{Say(Lang.T("保存失败"));}
            }
        }
        Canvas graph;
        Label env,report,numbers,lampLine;
        string preflight="";
        bool testing;
        async void Inspect(){
            if(testing)return;testing=true;
            try{
                preflight=await Task.Run(()=>Bridge.Inspect(CancellationToken.None));
                if(!IsDisposed)env.Text=preflight.Split('\n')[0];
            }catch{preflight=Lang.T("检测失败");if(!IsDisposed)env.Text=preflight;}finally{testing=false;}
        }
        void Network(){
            var p=pages[1];
            env=L(p,Lang.T("检测中"),20,9,638,36,em,w.ink);
            report=L(p,"",20,46,640,56,normal,w.faint);
            numbers=L(p,"",20,103,640,35,em,w.mint);
            graph=View(p,21,147,641,156,g=>{
                double[] v=w.Live?w.session.Trace():new double[150];Plot(g,v,641,156,w.mint,100);
                using(var pen=new Pen(warn,1)){pen.DashStyle=DashStyle.Dash;g.DrawLine(pen,0,93,640,93);}
            });
            L(p,Lang.T("最近 15 秒   ·   每 100 ms 显示最大间隔   ·   虚线 40 ms   ·   顶部 100 ms"),21,306,642,31,tiny,w.faint);
            B(p,Lang.T("重新检测"),21,351,136,Inspect);
            B(p,Lang.T("导出诊断报告"),169,351,178,()=>{
                using(var d=new SaveFileDialog{Filter="Text|*.txt",DefaultExt="txt",FileName="Pro2Link-report.txt"}){
                    if(d.ShowDialog(this)!=DialogResult.OK)return;
                    try{if(testing||String.IsNullOrEmpty(preflight)){Say(Lang.T("检测中"));return;}if(!d.FileName.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))throw new IOException();
                        File.WriteAllText(d.FileName,w.Report(preflight),System.Text.Encoding.UTF8);Say(Lang.T("已保存报告"));}catch{Say(Lang.T("保存失败"));}
                }
            });
            B(p,Lang.T("Windows 手柄测试"),359,351,170,()=>w.test.PerformClick());
            B(p,Lang.T("连接记录"),540,351,122,History);
            B(p,Lang.T("重设 1P 灯"),21,395,155,()=>{
                if(!w.Live){Say(Lang.T("请先连接手柄。"));return;}
                w.session.RequestLamp();
            });
            lampLine=L(p,"",188,395,473,36,tiny,w.faint);
        }
        void Plot(Graphics g,double[] a,int width,int height,Color color,int max){
            using(var pen=new Pen(color,1.9f)){
                var points=new PointF[a.Length];
                for(int i=0;i<a.Length;i++)points[i]=new PointF(i*(width-1f)/(a.Length-1),height-2-(float)(Math.Min(max,a[i])*(height-4)/max));
                g.DrawLines(pen,points);
            }
        }
        Canvas pad;
        Bridge measuring;
        RoundTest sample;
        Label results;
        Button measure;
        void StopCircle(){if(measuring!=null)measuring.Circle(false);measuring=null;}
        void Device(){
            var p=pages[2];pad=View(p,20,17,643,276,DrawPad);
            results=L(p,"",21,297,642,46,em,w.mint);
            measure=B(p,Lang.T("开始圆度测试"),21,347,173,()=>{
                if(measuring!=null){StopCircle();return;}
                if(!w.Live){Say(Lang.T("请先连接手柄。"));return;}
                sample=null;measuring=w.session;measuring.Circle(true);
            });
            B(p,Lang.T("清除轨迹"),207,347,124,()=>{StopCircle();sample=null;});
            B(p,Lang.T("体检与智能调校"),361,347,302,Examine).ForeColor=w.mint;
            L(p,Lang.T("暂停游戏后沿外缘慢转两根摇杆。集齐 36 个方向后显示平均径向误差，越小越接近圆形。"),21,388,641,45,tiny,w.faint);
        }
        // Keep the pad in its own coordinate system. Put full-size inspection
        // circles outside the grips, so even extreme inputs cannot cover a key.
        static GraphicsPath RoundRect(float x,float y,float a,float b,float radius){
            var path=new GraphicsPath();float d=2*radius;
            path.AddArc(x,y,d,d,180,90);path.AddArc(x+a-d,y,d,d,270,90);
            path.AddArc(x+a-d,y+b-d,d,d,0,90);path.AddArc(x,y+b-d,d,d,90,90);path.CloseFigure();return path;
        }
        static Color Rgb(int rgb){return Color.FromArgb(255,(rgb>>16)&255,(rgb>>8)&255,rgb&255);}
        static void Surface(Graphics g,GraphicsPath p,Color top,Color low,Color rim){
            using(var fill=new LinearGradientBrush(p.GetBounds(),top,low,90f))
            using(var pen=new Pen(rim,1f)){g.FillPath(fill,p);g.DrawPath(pen,p);}
        }
        static void Legend(Graphics g,Font f,string text,Color color,float x,float y){
            using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
            using(var brush=new SolidBrush(color))g.DrawString(text,f,brush,x,y,format);
        }
        void Key(Graphics g,int x,int y,int a,int h,int radius,bool down,string label,Font f){
            using(var shadow=RoundRect(x-a/2-1,y-h/2,a+2,h+3,radius))
            using(var face=RoundRect(x-a/2,y-h/2,a,h,radius)){
                using(var bg=new SolidBrush(Rgb(0x091321)))g.FillPath(bg,shadow);
                Surface(g,face,down?Rgb(0xb9ffe7):Rgb(0x465468),down?w.mint:Rgb(0x202c40),down?w.mint:Rgb(0x58677c));
                Legend(g,f,label,down?dim:w.ink,x,y);
            }
        }
        void Scope(Graphics g,int side,Color accent,double dx,double dy,bool pushed,Font label,Font tinyFont){
            int cx=side==0?74:569,cy=132;
            Legend(g,label,side==0?Lang.T("左摇杆"):Lang.T("右摇杆"),accent,cx,42);
            using(var grid=new Pen(Rgb(0x3a5066),1))
            using(var line=new Pen(accent,1.6f))
            using(var dot=new SolidBrush(accent)){
                g.DrawEllipse(grid,cx-50,cy-50,100,100);
                g.DrawEllipse(grid,cx-25,cy-25,50,50);
                g.DrawLine(grid,cx-56,cy,cx+56,cy);g.DrawLine(grid,cx,cy-56,cx,cy+56);
                for(int i=0;i<36;i++){
                    double a=i*Math.PI/18;
                    float u=(float)Math.Cos(a),v=-(float)Math.Sin(a);
                    g.DrawLine(grid,cx+52*u,cy+52*v,cx+55*u,cy+55*v);
                    double r=sample==null?0:sample.radius[side][i];
                    if(r>0){
                        float dist=(float)Math.Min(62,50*r);
                        g.FillEllipse(dot,cx+dist*u-2,cy+dist*v-2,4,4);
                    }
                }
                PointF current=new PointF(cx+50*(float)dx,cy-50*(float)dy);
                g.DrawLine(line,cx,cy,current.X,current.Y);
                g.FillEllipse(dot,current.X-4,current.Y-4,8,8);
                if(pushed)g.DrawEllipse(line,current.X-8,current.Y-8,16,16);
            }
            Legend(g,tinyFont,"X  "+Math.Round(dx*100)+"%",w.ink,cx,218);
            Legend(g,tinyFont,"Y  "+Math.Round(dy*100)+"%",w.faint,cx,238);
        }
        void Thumb(Graphics g,int x,int y,double dx,double dy,bool down,Color accent){
            using(var outer=new GraphicsPath()){
                outer.AddEllipse(x-29,y-29,58,58);Surface(g,outer,Rgb(0x101822),Rgb(0x273243),Rgb(0x536076));
            }
            float a=x+8*(float)dx,b=y-8*(float)dy;
            using(var shadow=new SolidBrush(Rgb(0x0b121e)))g.FillEllipse(shadow,a-20,b-17,40,40);
            using(var cap=new GraphicsPath()){
                cap.AddEllipse(a-20,b-20,40,40);
                Surface(g,cap,down?Color.White:ControlPaint.Light(accent,.35f),down?w.mint:ControlPaint.Dark(accent,.20f),down?w.mint:accent);
            }
            using(var rim=new Pen(Color.FromArgb(95,Color.White),1.2f))
            using(var groove=new Pen(Color.FromArgb(48,Color.Black),1.4f)){
                g.DrawEllipse(groove,a-15,b-15,30,30);g.DrawEllipse(rim,a-14,b-14,28,28);
                if(down){rim.Width=3;rim.Color=w.mint;g.DrawEllipse(rim,x-28,y-28,56,56);}
            }
        }
        void DrawPad(Graphics g){
            var b=w.session;bool on=w.Live;var r=on?b.Raw:new Physical();
            var cal=on?b.calibration:Calibration.Base;
            Func<int,double> axis=k=>on?Math.Max(-1,Math.Min(1,RoundTest.Normal(k,r,cal))):0;
            Func<int,bool> held=bit=>(r.Bits&(1<<bit))!=0;
            Color ice=Rgb(0x50d7ee),coral=Rgb(0xff956d);
            using(var f=new Font("Segoe UI",12,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var text=new Font("Microsoft YaHei UI",13,FontStyle.Bold,GraphicsUnit.Pixel))
            using(var tinyFont=new Font("Segoe UI",11,FontStyle.Bold,GraphicsUnit.Pixel)){
                Scope(g,0,ice,axis(0),axis(1),held(11),text,tinyFont);
                Scope(g,1,coral,axis(2),axis(3),held(10),text,tinyFont);
                g.TranslateTransform(151,12);
                
                using(var shell=new GraphicsPath()){
                    shell.AddBezier(170,11,102,11,57,10,33,46);
                    shell.AddBezier(33,46,10,79,3,139,4,190);
                    shell.AddBezier(4,190,4,233,18,250,39,250);
                    shell.AddBezier(39,250,68,250,68,193,86,181);
                    shell.AddBezier(86,181,100,176,240,176,254,181);
                    shell.AddBezier(254,181,272,193,272,250,301,250);
                    shell.AddBezier(301,250,322,250,336,233,336,190);
                    shell.AddBezier(336,190,337,139,330,79,307,46);
                    shell.AddBezier(307,46,283,10,238,11,170,11);shell.CloseFigure();
                    Surface(g,shell,Rgb(0x506075),Rgb(0x202d41),Rgb(0x64748a));
                }
                using(var face=new GraphicsPath()){
                    face.AddBezier(170,12,87,12,28,11,23,78);
                    face.AddBezier(23,78,23,118,47,165,83,166);
                    face.AddLine(83,166,257,166);
                    face.AddBezier(257,166,293,165,317,118,317,78);
                    face.AddBezier(317,78,312,11,253,12,170,12);
                    Surface(g,face,Rgb(0x37455a),Rgb(0x29374b),Rgb(0x142034));
                }
                Key(g,57,23,34,17,8,held(23),"ZL",tinyFont);Key(g,283,23,34,17,8,held(7),"ZR",tinyFont);
                Key(g,95,15,34,17,8,held(22),"L",tinyFont);Key(g,245,15,34,17,8,held(6),"R",tinyFont);
                Key(g,44,204,35,21,7,held(25),"GL",tinyFont);Key(g,296,204,35,21,7,held(24),"GR",tinyFont);
                Key(g,125,43,18,18,9,held(8),"−",f);Key(g,215,43,18,18,9,held(9),"+",f);
                Key(g,148,69,18,18,4,held(13),"",f);Key(g,192,69,20,20,10,held(12),"",f);
                using(var pen=new Pen(held(13)?dim:w.ink,1.4f)){
                    g.DrawEllipse(pen,144,65,8,8);pen.Color=held(12)?dim:w.ink;
                    g.DrawLines(pen,new[]{new Point(186,69),new Point(192,64),new Point(198,69)});
                    g.DrawLines(pen,new[]{new Point(188,68),new Point(188,73),new Point(196,73),new Point(196,68)});
                }
                Key(g,170,145,20,20,5,held(14),"C",f);
                Thumb(g,65,74,axis(0),axis(1),held(11),ice);
                Thumb(g,223,119,axis(2),axis(3),held(10),coral);
                Key(g,295,74,24,24,12,held(3),"A",f);Key(g,267,101,24,24,12,held(2),"B",f);
                Key(g,267,48,24,24,12,held(1),"X",f);Key(g,239,74,24,24,12,held(0),"Y",f);
                var state=g.Save();g.TranslateTransform(113,118);
                using(var cross=new GraphicsPath()){
                    cross.AddPolygon(new[]{new Point(-10,-31),new Point(10,-31),new Point(10,-10),new Point(31,-10),new Point(31,10),new Point(10,10),new Point(10,31),new Point(-10,31),new Point(-10,10),new Point(-31,10),new Point(-31,-10),new Point(-10,-10)});
                    using(var outline=new Pen(Rgb(0x111b2a),5){LineJoin=LineJoin.Round})g.DrawPath(outline,cross);
                    Surface(g,cross,Rgb(0x414e60),Rgb(0x202c3b),Rgb(0x506075));
                }
                int[] directions={17,18,16,19};
                for(int i=0;i<4;i++){
                    bool down=held(directions[i]);
                    using(var mark=new SolidBrush(down?w.mint:w.faint)){
                        if(down)g.FillRectangle(mark,-9,-30,18,21);
                        mark.Color=down?dim:w.faint;
                        g.FillPolygon(mark,new[]{new Point(0,-24),new Point(-4,-18),new Point(4,-18)});
                    }
                    g.RotateTransform(90);
                }
                g.Restore(state);
            }
        }

        readonly TrackBar[] sliders=new TrackBar[4];
        readonly Label[] levels=new Label[4];
        readonly ComboBox[] destinations=new ComboBox[21];
        readonly double[] left=new double[120],right=new double[120];
        Canvas shape,wave;
        Button preview;
        ComboBox channel;
        CheckBox arm;
        Label armState;
        void Edit(Action<Tuning> change){
            var t=w.tuning.Copy();change(t);w.tuning=t;w.UpdatePrefs();
        }
        public void Sync(){
            if(busy)return;
            busy=true;
            int ch=channel.SelectedIndex;
            for(int i=0;i<4;i++){
                int v=i==3?w.tuning.adaptive:w.tuning.knots[ch*3+i];
                sliders[i].Value=v;levels[i].Text=v+"%";
            }
            for(int i=0;i<destinations.Length;i++)destinations[i].SelectedIndex=w.tuning.desktop[Tuning.Sources[i]];
            busy=false;shape.Invalidate();
        }
        void Curves(){
            var p=pages[3];
            channel=List(p,22,23,180,new[]{Lang.T("左摇杆"),Lang.T("右摇杆"),Lang.T("震动")});
            channel.SelectedIndexChanged+=(s,e)=>Sync();
            var names=new[]{Lang.T("线性"),Lang.T("精准"),Lang.T("快速")};
            for(int i=0;i<3;i++){int j=i;B(p,names[i],216+i*104,17,94,()=>Edit(t=>t.Shape(channel.SelectedIndex,j)));}
            preview=B(p,Lang.T("试震"),528,12,132,()=>{
                if(!w.Live||!w.session.ready||w.Strength()==0){Say(Lang.T("请先连接手柄并开启震动。"));return;}
                if(w.session.Phase!=-1)w.session.StopTest();else w.session.Pulse();
            });
            L(p,Lang.T("点击后 2 秒开始试震"),514,48,161,22,tiny,w.faint).TextAlign=ContentAlignment.MiddleCenter;
            shape=View(p,22,71,230,178,g=>{
                int k=channel.SelectedIndex;
                using(var grid=new Pen(slate,1))
                using(var line=new Pen(w.mint,2.5f)){
                    g.DrawLine(grid,8,170,222,8);
                    var pts=new PointF[5];
                    for(int i=0;i<5;i++){
                        float x=8+i*53.5f;g.DrawLine(grid,x,8,x,170);
                        pts[i]=new PointF(x,170-(float)(w.tuning.Curve(k,i*.25)*162));
                    }
                    g.DrawLines(line,pts);foreach(var point in pts)g.FillEllipse(Brushes.White,point.X-3,point.Y-3,6,6);
                }
            });
            for(int j=0;j<4;j++){
                int i=j,y=69+j*44;
                L(p,i==3?Lang.T("动态调节"):(i+1)*25+"% →",270,y,90,35,normal,w.ink);
                var s=sliders[i]=new TrackBar{Minimum=0,Maximum=100,AutoSize=false,TickStyle=TickStyle.None,BackColor=w.card};
                Put(p,s,359,y+5,242,30);levels[i]=L(p,"",610,y,58,33,em,w.mint);
                s.ValueChanged+=(o,e)=>{
                    if(busy)return;
                    Edit(t=>{
                        if(i==3){t.adaptive=s.Value;return;}
                        int k=channel.SelectedIndex*3;t.knots[k+i]=s.Value;
                        for(int m=0;m<i;m++)t.knots[k+m]=Math.Min(t.knots[k+m],s.Value);
                        for(int m=i+1;m<3;m++)t.knots[k+m]=Math.Max(t.knots[k+m],s.Value);
                    });
                };
            }
            B(p,Tr("摇杆高级调节","Stick settings","スティック詳細"),22,252,212,Advanced).ForeColor=w.mint;
            B(p,Lang.T("震动增强"),501,252,159,Effects).ForeColor=w.mint;
            L(p,Lang.T("左握把"),23,295,99,28,em,w.mint);L(p,Lang.T("右握把"),128,295,99,28,em,blue);
            L(p,Lang.T("最近 6 秒   ·   震动指令强度"),318,295,339,28,tiny,w.faint);
            wave=View(p,22,330,639,90,g=>{Plot(g,left,639,90,w.mint,100);g.TranslateTransform(0,-2);Plot(g,right,639,90,blue,100);});
        }
        void Shortcuts(){
            var p=pages[4];
            Check(p,Lang.T("启用 C 键组合"),21,9,262,w.config.Chords,b=>{
                w.config.Chords=b;w.ServiceRate();w.SaveOptions();if(w.session!=null)w.session.shortcuts=b;
            });
            B(p,Tr("超级按键","C shortcuts","C キー設定"),275,10,176,SuperKeys);
            B(p,Lang.T("预览状态浮窗"),466,10,193,w.ShowInfo);
            L(p,Tr("默认长按 C 查看菜单，按住 C 搭配方向键操作。启用后 C 专用于快捷操作。","Hold C for the default menu. Use C + D-pad for actions. C is reserved when enabled.","長押しで標準メニュー、C＋方向キーで操作。有効時は C を専用にします。"),21,47,645,44,tiny,w.faint);
            arm=Check(p,Lang.T("本次允许键鼠输出"),21,96,259,w.armed,b=>{
                if(!b)w.Disarm();else{w.armed=true;w.ServiceRate();}
            });
            armState=L(p,"",288,92,373,41,normal,w.mint);
            L(p,Lang.T("仅在绑定的游戏处于前台且配置匹配时替代 Xbox 输出。请先保存配置并启用自动切换。"),21,133,648,44,tiny,w.faint);
            for(int j=0;j<21;j++){
                int i=j,x=18+(i%3)*218,y=183+i/3*35;
                L(p,Tuning.Labels[i],x,y,83,28,tiny,w.ink);
                var c=destinations[i]=List(p,x+85,y+2,119,DesktopKeys.Names);
                c.SelectedIndexChanged+=(s,e)=>{if(!busy&&c.SelectedIndex>=0)Edit(t=>t.desktop[Tuning.Sources[i]]=c.SelectedIndex);};
            }
        }
        void SystemPage(){
            var p=pages[5];
            L(p,Lang.T("启动与恢复"),23,12,303,36,em,w.mint);
            B(p,Tr("个性化与更新","Preferences & updates","個人設定・更新"),343,12,314,Personal).ForeColor=w.mint;
            CheckBox startup=null;
            startup=Check(p,Lang.T("登录 Windows 后启动 Pro2Link"),24,57,610,Settings.Startup(),b=>{
                try{Settings.Startup(b);if(Settings.Startup()!=b)throw new IOException();}
                catch{busy=true;startup.Checked=Settings.Startup();busy=false;Say(Lang.T("设置失败，请检查权限。"));}
            });
            Check(p,Lang.T("启动后隐藏到托盘"),24,100,610,w.config.Tray,b=>{w.config.Tray=b;w.SaveOptions();});
            Check(p,Lang.T("启动后自动搜索手柄"),24,143,610,w.config.Connect,b=>{w.config.Connect=b;w.SaveOptions();});
            Check(p,Lang.T("电脑唤醒后尝试恢复睡眠前的连接"),24,186,610,w.config.Wake,b=>{w.config.Wake=b;w.SaveOptions();});
            L(p,Lang.T("手动断开后不会自动恢复。需要时长按 USB-C 旁的 SYNC。移动程序后请重新设置开机启动。"),24,227,631,62,normal,w.faint);
            L(p,Lang.T("语言  /  Language"),23,303,290,40,em,w.mint);
            var languages=List(p,340,308,311,new[]{"简体中文","繁體中文","English","日本語"});
            languages.SelectedIndex=w.config.Language;
            languages.SelectedIndexChanged+=(s,e)=>{w.config.Language=languages.SelectedIndex;w.SaveOptions();};
            Check(p,Lang.T("优先连接上次的手柄"),24,374,270,w.config.Remember,v=>{
                w.config.Remember=v;if(!v)w.config.Last="";w.SaveOptions();
            });
            L(p,Lang.T("闲置断开"),310,373,167,36,normal,w.faint);
            var idle=List(p,481,375,170,new[]{Lang.T("已关闭"),"15 min","30 min","60 min"});
            int[] mins={0,15,30,60};idle.SelectedIndex=Array.IndexOf(mins,w.config.Idle);
            idle.SelectedIndexChanged+=(s,e)=>{w.config.Idle=mins[idle.SelectedIndex];if(w.Live)w.session.lastAction=Environment.TickCount;w.SaveOptions();};
        }
        int frame;
        void RefreshData(){
            if(IsDisposed)return;
            var b=w.session;
            bool on=w.Live;
            if(frame++%5==0)status.Text=(on?Lang.T("已连接"):Lang.T("未连接"))+"    /    "+w.Heading();
            if(page==1){
                report.Text=(on?"Xbox 360  ·  XInput   ✓":b==null?Lang.T("XInput   ·   未连接"):"XInput   ·   "+b.FaultStage)+"\n"+
                    (on?b.timing.Split('\n')[0]:b==null?(w.failed?w.idle.Split('\n')[0]:Lang.T("拔线后点「开始连接」，长按 USB-C 旁的 SYNC。")):b.message.Split('\n')[0]);
                var a=on?b.recent:null;
                numbers.Text=w.Grade()+(a==null?"":String.Format("     AVG {0:0.0}     P95 {1:0.0}     MAX {2:0.0} ms      >40 ms  × {3}",a.Mean,a.P95,a.Peak,a.Slow));
                lampLine.Text=on?b.lampStatus:Lang.T("请先连接手柄。");
                graph.Invalidate();
            }
            if(page==2){
                if(measuring!=null){
                    if(!on||measuring!=b||(sample=b.ReadCircle())==null)StopCircle();
                }
                measure.Text=measuring==null?Lang.T("开始圆度测试"):Lang.T("停止采样");
                results.Text=sample==null?(on?Lang.T("按键或移动摇杆查看输入"):Lang.T("请先连接手柄。")):Round(0)+"       "+Round(1);
                pad.Invalidate();
            }
            if(page==3){
                preview.Text=on?b.Caption(Lang.T("试震"),-1):Lang.T("试震");
                int value=on?b.wave:0;
                Array.Copy(left,1,left,0,119);Array.Copy(right,1,right,0,119);
                left[119]=value&255;right[119]=value>>8;wave.Invalidate();
            }
            if(page==4){
                busy=true;arm.Checked=w.armed;busy=false;
                armState.Text=!w.armed?Lang.T("已关闭"):w.allowed==0||!on||b.keyboardMask==0?Lang.T("等待匹配的游戏与配置"):Lang.T("键鼠输出中");
            }
        }
        string Round(int i){
            int count;double value=sample.Error(i,out count);
            return (i==0?"L   ":"R   ")+count+" / 36"+(value<0?"":"     "+value.ToString("0.0")+"%");
        }
    }
}
