using System;
using System.Drawing;
using System.Windows.Forms;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;

partial class Window {
    sealed class Studio:Form {
        readonly Window host;
        readonly Panel[] pages=new Panel[4];
        readonly Button[] tabs=new Button[4];
        readonly TrackBar[] scales=new TrackBar[9];
        readonly Label[] values=new Label[9];
        readonly ComboBox[] maps=new ComboBox[Tuning.Sources.Length];
        readonly Label[] physicalLabels=new Label[Tuning.Sources.Length];
        readonly Button[] demos=new Button[4];
        readonly string[] demoNames={Lang.T("左侧试震"),Lang.T("右侧试震"),Lang.T("双侧试震"),Lang.T("停止试震")};
        readonly Label[] readings=new Label[2];
        readonly Label[] details=new Label[2];
        Label notice,connected,summary,guide,pattern;
        ComboBox profiles;
        TextBox name;
        readonly Timer watch=new Timer();
        readonly Font normal,em,small,head;
        readonly Color slate=Color.FromArgb(48,65,86),dark=Color.FromArgb(19,31,46);
        int page;
        bool syncing;
        Bridge studying;
        Calibration pending;
        Bridge captured;
        long started;
        int duration;
        string Dir {get{return Path.Combine(Path.GetDirectoryName(host.prefFile),"profiles");}}
        int D(int v){return host.S(v);}
        void Place(Control root,Control c,int x,int y,int w,int h){
            c.Bounds=new Rectangle(D(x),D(y),D(w),D(h));
            root.Controls.Add(c);
        }
        Label L(Control root,string text,int x,int y,int w,int h,Font f,Color color){
            var label=new Label{Text=text,Font=f,ForeColor=color,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false};
            Place(root,label,x,y,w,h);return label;
        }
        Button B(Control root,string text,int x,int y,int w,int h,Action click){
            var b=new Button{FlatStyle=FlatStyle.Flat,BackColor=slate,ForeColor=host.ink,Font=em,Text=text,Cursor=Cursors.Hand};
            b.FlatAppearance.BorderSize=0;b.Click+=(s,e)=>click();
            Place(root,b,x,y,w,h);return b;
        }
        ComboBox List(Control root,int x,int y,int width){
            var c=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Font=normal,BackColor=slate,ForeColor=host.ink,FlatStyle=FlatStyle.Flat};
            c.DrawMode=DrawMode.OwnerDrawFixed;
            c.ItemHeight=D(21);
            c.DrawItem+=(s,e)=>{
                bool highlight=(e.State&DrawItemState.Selected)!=0&&(e.State&DrawItemState.ComboBoxEdit)==0;
                using(var brush=new SolidBrush(highlight?host.mint:slate))e.Graphics.FillRectangle(brush,e.Bounds);
                if(e.Index>=0&&e.Index<c.Items.Count)
                    TextRenderer.DrawText(e.Graphics,c.Items[e.Index].ToString(),c.Font,e.Bounds,highlight?dark:host.ink,TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
            };
            Place(root,c,x,y,width,32);return c;
        }
        void Tell(string s,bool warning=false){
            notice.ForeColor=warning?Color.FromArgb(255,185,115):host.mint;notice.Text=s;
        }
        public Studio(Window w){
            host=w;Text=Lang.T("Pro2Link  ·  手柄调校");BackColor=w.BackColor;ForeColor=w.ink;
            AutoScaleMode=AutoScaleMode.None;StartPosition=FormStartPosition.CenterParent;
            FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=MinimizeBox=false;
            ClientSize=new Size(D(634),D(644));DoubleBuffered=true;
            normal=w.F(14,false);em=w.F(14,true);small=w.F(13,false);head=w.F(22,true);
            L(this,Lang.T("手柄调校"),24,12,168,47,head,w.ink);
            connected=L(this,"",188,17,416,34,normal,w.mint);connected.TextAlign=ContentAlignment.MiddleRight;
            string[] names={Lang.T("震动"),Lang.T("摇杆"),Lang.T("按键"),Lang.T("配置")};
            for(int i=0;i<4;i++){
                int k=i;
                tabs[i]=B(this,names[i],24+i*149,66,139,39,()=>SelectPage(k));
                pages[i]=new Panel{BackColor=w.card};Place(this,pages[i],24,117,586,437);
            }
            notice=L(this,Lang.T("调整即时生效 · 设为默认后下次启动沿用"),25,562,350,63,normal,w.faint);
            var save=B(this,Lang.T("设为默认"),380,572,115,42,()=>{
                host.SaveDefaults();Tell(host.prefText,host.prefError);
            });
            save.BackColor=w.mint;save.ForeColor=w.BackColor;
            B(this,Lang.T("完成"),506,572,104,42,Close);
            RumblePage();StickPage();MapPage();ProfilePage();
            SelectPage(0);Sync();Tick();
            watch.Interval=60;watch.Tick+=(s,e)=>Tick();watch.Start();
            FormClosed+=(s,e)=>{
                watch.Stop();watch.Dispose();CancelStudy();
                if(host.session!=null)host.session.StopTest();
                host.studio=null;
                normal.Dispose();em.Dispose();small.Dispose();head.Dispose();
            };
        }
        void SelectPage(int index){
            if(page==1&&page!=index)CancelStudy();
            if(page==0&&index!=0&&host.session!=null)host.session.StopTest();
            page=index;
            for(int i=0;i<4;i++){
                pages[i].Visible=i==index;
                tabs[i].BackColor=i==index?host.mint:host.card;
                tabs[i].ForeColor=i==index?dark:host.faint;
            }
        }
        void Mutate(Action<Tuning> fn){
            var updated=host.tuning.Copy();fn(updated);
            host.tuning=updated;host.UpdatePrefs();Tell(Lang.T("当前调整已应用 · 点「设为默认」可保留"));
        }
        public void Sync(){
            if(syncing)return;
            syncing=true;
            try{
                for(int i=0;i<scales.Length;i++){
                    int v=i==8?host.power.Value:host.tuning.Values[i];
                    values[i].Text=v+"%";scales[i].Value=v;
                }
                for(int i=0;i<maps.Length;i++){
                    int src=Tuning.Sources[i];
                    maps[i].Items[0]=Lang.T("默认 · ")+Tuning.Targets[host.tuning.DestinationDefault(src,host.byLetter.Checked)];
                    maps[i].SelectedIndex=host.tuning.Mapping[src];
                }
                string mode=Preferences.Names[host.selected];
                pattern.Text=host.enabled.Checked?Lang.T("当前风格 · ")+mode:Lang.T("震动已关闭 · 请在首页启用");
                summary.Text=mode+"  /  "+(host.enabled.Checked?host.power.Value+"%":Lang.T("已关闭"))+Lang.T("     左右死区 ")+host.tuning.Values[6]+"% / "+host.tuning.Values[7]+Lang.T("%     已改键 ")+Array.FindAll(host.tuning.Mapping,x=>x!=0).Length+Lang.T(" 个");
            }finally{syncing=false;}
        }
        void Slider(Control root,int id,int x,int y,int width){
            string title=id==8?Lang.T("整体强度"):Tuning.Titles[id];
            int label=id==6||id==7?112:76;
            L(root,title,x,y,label,32,normal,host.ink);
            var b=scales[id]=new TrackBar{Minimum=0,Maximum=id==8?100:Tuning.Limits[id],SmallChange=1,LargeChange=5,AutoSize=false,
                AccessibleName=title,TickStyle=TickStyle.None,BackColor=root.BackColor};
            Place(root,b,x+label,y+4,width-label-53,30);
            values[id]=L(root,"",x+width-52,y,51,32,em,host.mint);
            values[id].TextAlign=ContentAlignment.MiddleRight;
            b.ValueChanged+=(s,e)=>{
                if(syncing)return;
                if(id==8){host.power.Value=b.Value;Tell(Lang.T("整体强度与首页同步"));}
                else Mutate(t=>t.Values[id]=b.Value);
            };
        }
        void RumblePage(){
            var p=pages[0];
            L(p,Lang.T("游戏手感"),18,9,150,31,em,host.ink);
            pattern=L(p,"",204,9,360,31,normal,host.faint);
            pattern.TextAlign=ContentAlignment.MiddleRight;
            for(int i=0;i<5;i++){
                int k=i;B(p,Tuning.Genres[k],20+i*111,47,102,35,()=>{
                    var prefs=host.Current();prefs.Tune=prefs.Tune.Copy();prefs.Tune.Genre(k,prefs);
                    host.Apply(prefs);Tell(Lang.T("已应用「")+Tuning.Genres[k]+Lang.T("」震动预设，按键和摇杆不变"));
                });
            }
            Slider(p,8,20,97,546);
            for(int i=0;i<6;i++)Slider(p,i,20+(i%2)*284,144+i/2*45,262);
            L(p,Lang.T("弱震补偿突出细节，强震柔化减轻冲击。输出受总强度限制。"),19,277,548,34,small,host.faint);
            var names=demoNames;
            for(int i=0;i<4;i++){
                int k=i;demos[i]=B(p,names[i],20+i*139,323,129,37,()=>{
                    if(host.session==null)return;
                    if(k==3)host.session.StopTest();
                    else host.session.TestSide(k==2?0:k+1);
                    Tell(host.session.Phase==-1?Lang.T("试震已停止"):Lang.T("依次体验轻震、低频与高频"));
                });
            }
            B(p,Lang.T("重置六项"),20,381,129,36,()=>Mutate(t=>Array.Copy(Tuning.Base.Values,t.Values,6)));
            L(p,Lang.T("点击后 2 秒开始试震，再点一次可取消。"),163,380,404,39,small,host.faint);
        }
        Button center,travel,accept,restore;
        void StickPage(){
            var p=pages[1];
            Slider(p,6,18,14,546);Slider(p,7,18,54,546);
            for(int i=0;i<2;i++){
                var tile=new Panel{BackColor=dark};Place(p,tile,18+280*i,104,270,106);
                L(tile,i==0?Lang.T("左摇杆"):Lang.T("右摇杆"),13,6,212,24,em,host.faint);
                readings[i]=L(tile,"—",13,35,250,32,em,host.mint);
                details[i]=L(tile,"",13,70,250,26,small,host.faint);
            }
            center=B(p,Lang.T("静置检测 · 2 秒"),18,231,172,40,()=>BeginStudy(false));
            travel=B(p,Lang.T("行程校准 · 8 秒"),202,231,172,40,()=>BeginStudy(true));
            accept=B(p,Lang.T("保存本次校准"),386,231,180,40,()=>Persist(false));
            guide=L(p,Lang.T("先松开摇杆做静置检测，确认偏移后保存。再校准行程，两个摇杆各向边缘缓慢画圈。采样时请先暂停游戏。"),18,281,548,72,normal,host.ink);
            restore=B(p,Lang.T("恢复标准校准"),18,378,151,39,()=>Persist(true));
            L(p,Lang.T("手动保存校准将停用体检调校。"),182,370,392,56,small,host.faint);
        }
        void CancelStudy(){
            if(studying==null)return;
            studying.EndStudy();studying=null;guide.Text=Lang.T("已停止采样，原校准保持不变。");
        }
        void BeginStudy(bool sweep){
            if(host.session==null||!host.session.live||host.session.InExam)return;
            pending=null;studying=host.session;duration=sweep?8000:2000;
            started=Stopwatch.GetTimestamp();studying.StartStudy(new StickStudy(sweep,studying.calibration));
            Tick();
        }
        void Persist(bool reset){
            var b=host.session;
            if(b==null||!b.live||(!reset&&(b!=captured||pending==null)))return;
            if(reset&&MessageBox.Show(this,Lang.T("用标准中心和行程替换这只手柄的本地校准？"),Lang.T("恢复校准"),MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
            try{b.SaveCalibration(reset?Calibration.Base:pending);pending=null;guide.Text=reset?Lang.T("已恢复标准校准。"):Lang.T("已保存到本机，下次连接同一手柄自动使用。");Tell(Lang.T("校准已生效，游戏配置未变化"));}
            catch{Tell(Lang.T("未能保存校准，请检查连接和目录权限。"),true);}
        }
        void Tick(){
            var b=host.session;
            bool on=b!=null&&b.live;
            connected.Text=on?Lang.T("已连接  ·  ")+(b.battery==null?Lang.T("电量未知"):b.battery.Label):Lang.T("离线编辑  ·  连接后可试震和校准");
            for(int i=0;i<3;i++)demos[i].Text=on?b.Caption(demoNames[i],i==2?0:i+1):demoNames[i];
            foreach(var demo in demos){
                demo.Enabled=on&&b.ready&&host.Strength()>0;
                demo.BackColor=demo.Enabled?slate:host.faint;
            }
            if(!on||b!=studying)CancelStudy();
            if(b!=null&&b.InExam){pending=null;return;}
            if(pending!=null&&(!on||captured!=b)){pending=null;guide.Text=Lang.T("连接变化，请重新检测。");}
            if(page==2){
                int bits=on?b.Raw.Bits:0;
                for(int i=0;i<maps.Length;i++)physicalLabels[i].ForeColor=(bits&(1<<Tuning.Sources[i]))!=0?host.mint:host.ink;
                var seen=on?b.Detected:0;
                keyStatus.Text=on?Lang.T("本次检测到   ")+((seen&(1<<25))!=0?"GL   ":"")+((seen&(1<<24))!=0?"GR   ":"")+((seen&(1<<14))!=0?"C":""):Lang.T("未连接");
            }
            if(page!=1)return;
            Physical raw=on?b.Raw:new Physical();
            for(int i=0;i<2;i++){
                int x=raw.Axis(2*i)-2048,y=raw.Axis(2*i+1)-2048;
                readings[i].Text=on?"X  "+x+"     Y  "+y:Lang.T("等待手柄");
                var c=on?b.calibration:Calibration.Base;
                details[i].Text=on?Lang.T("当前中心  ")+(c.Center[i*2]-2048)+"  /  "+(c.Center[i*2+1]-2048):Lang.T("显示原始中心偏移量");
            }
            if(studying!=null){
                long ms=(Stopwatch.GetTimestamp()-started)*1000/Stopwatch.Frequency;
                if(ms<duration)guide.Text=(duration==2000?Lang.T("请松开双摇杆，保持静止"):Lang.T("请将两个摇杆推到边缘，各慢慢转满一圈"))+"   ·   "+((duration-ms)/1000.0).ToString("0.0")+Lang.T(" 秒");
                else{
                    var s=studying.EndStudy();captured=studying;studying=null;
                    pending=s==null?null:s.Result();
                    if(pending==null)guide.Text=Lang.T("采样不充分、移动过大或信号中断。请重新检测，原校准未修改。");
                    else if(s.Sweep)guide.Text=Lang.T("已获取双摇杆四向行程，点击「保存本次校准」生效。");
                    else guide.Text=Drift(pending,0)+"      "+Drift(pending,1)+Lang.T("\n点击「保存本次校准」更新中心。");
                }
            }
            center.Enabled=travel.Enabled=restore.Enabled=on&&studying==null;accept.Enabled=on&&pending!=null;
        }
        string Drift(Calibration c,int side){
            int a=side*2;double pct=100.0*Math.Max(Math.Abs(c.Center[a]-2048),Math.Abs(c.Center[a+1]-2048))/1500;
            return (a==0?Lang.T("左"):Lang.T("右"))+Lang.T("中心偏移 ")+pct.ToString("0.0")+"%"+(pct>host.tuning.Values[6+side]?Lang.T(" · 超出死区"):"");
        }
        Label keyStatus;
        void MapPage(){
            var p=pages[2];
            L(p,Lang.T("实体键 → Xbox 输出   ·   按住实体键可点亮名称"),15,7,352,32,small,host.faint);
            keyStatus=L(p,"",370,7,199,32,small,host.mint);keyStatus.TextAlign=ContentAlignment.MiddleRight;
            for(int i=0;i<maps.Length;i++){
                int k=i,x=14+(i%3)*190,y=48+i/3*43;
                physicalLabels[i]=L(p,Tuning.Labels[i],x,y,69,29,small,host.ink);
                var c=maps[i]=List(p,x+70,y+2,108);
                c.Font=small;c.DropDownWidth=D(140);c.Items.AddRange(Tuning.Targets);c.AccessibleName=Tuning.Labels[i];
                c.SelectedIndexChanged+=(s,e)=>{if(!syncing&&c.SelectedIndex>=0)Mutate(t=>t.Mapping[Tuning.Sources[k]]=c.SelectedIndex);};
            }
            B(p,Lang.T("背键 · 双摇杆"),16,354,172,36,()=>Mutate(t=>{t.Mapping[25]=10;t.Mapping[24]=11;}));
            B(p,Lang.T("背键 · A / B"),204,354,172,36,()=>Mutate(t=>{t.Mapping[25]=2;t.Mapping[24]=3;}));
            B(p,Lang.T("恢复全部映射"),392,354,177,36,()=>Mutate(t=>Array.Clear(t.Mapping,0,t.Mapping.Length)));
            L(p,Lang.T("一键方案只改 GL / GR。默认跟随首页 ABXY 布局，手动指定优先。"),15,395,558,33,small,host.faint);
        }
        void ProfilePage(){
            var p=pages[3];
            L(p,Lang.T("当前设置"),22,14,531,31,em,host.ink);
            summary=L(p,"",22,49,540,36,normal,host.mint);
            L(p,Lang.T("已保存的游戏配置"),22,104,536,28,em,host.ink);
            profiles=List(p,23,142,300);
            B(p,Lang.T("应用"),334,136,109,38,()=>Manage("apply"));
            B(p,Lang.T("删除"),454,136,108,38,()=>Manage("delete"));
            L(p,Lang.T("配置名称"),22,195,530,30,em,host.ink);
            name=new TextBox{MaxLength=24,Font=normal,BackColor=dark,ForeColor=host.ink,BorderStyle=BorderStyle.FixedSingle};
            Place(p,name,23,234,300,32);
            profiles.SelectedIndexChanged+=(s,e)=>name.Text=profiles.Text;
            B(p,Lang.T("另存 / 更新"),334,228,109,38,()=>Manage("save"));
            B(p,Lang.T("重命名"),454,228,108,38,()=>Manage("rename"));
            L(p,Lang.T("例如「赛车」或「夜间」。输入一个新名字可另存当前设置，同名保存前会询问是否覆盖。"),22,281,533,60,normal,host.faint);
            L(p,Lang.T("在首页「工具箱」中绑定游戏、导入或分享配置。手柄校准单独保存。"),22,348,530,74,normal,host.faint);
            try{RefreshProfiles("");}catch{Tell(Lang.T("无法读取配置目录。"),true);}
        }
        public void Reload(){RefreshProfiles(profiles.Text);}
        void RefreshProfiles(string pick){
            profiles.Items.Clear();
            if(Directory.Exists(Dir))foreach(string path in Directory.GetFiles(Dir,"profile-*.ini")){
                string s=Path.GetFileNameWithoutExtension(path);
                if(s.Length>8)profiles.Items.Add(s.Substring(8));
            }
            profiles.SelectedIndex=profiles.FindStringExact(pick);
            if(profiles.SelectedIndex<0&&profiles.Items.Count>0)profiles.SelectedIndex=0;
            if(profiles.Items.Count==0)name.Text="";
        }
        void Manage(string action){
            try{
                string label=name.Text.Trim(),selected=profiles.Text;
                if(action=="save"){
                    string path=Tuning.ProfilePath(Dir,label);
                    if(File.Exists(path)&&!Confirm(Lang.T("覆盖已有配置「")+label+"」？"))return;
                    host.Current().Save(path);host.profile=label;host.ChangedProfile(null,label);RefreshProfiles(label);Tell(Lang.T("已保存「")+label+"」");return;
                }
                if(profiles.SelectedIndex<0){Tell(Lang.T("请先保存或选择一套配置。"),true);return;}
                string file=Tuning.ProfilePath(Dir,selected);
                if(!File.Exists(file)){RefreshProfiles("");Tell(Lang.T("配置文件已不存在。"),true);return;}
                if(action=="apply"){
                    bool bad;var value=Preferences.Load(file,out bad);
                    if(bad){Tell(Lang.T("配置损坏，保留当前设置。"),true);return;}
                    host.profile=selected;host.Apply(value);Tell(Lang.T("正在使用「")+selected+"」");return;
                }
                if(action=="delete"){
                    if(!Confirm(Lang.T("删除本地配置「")+selected+Lang.T("」？当前设置保持不变。")))return;
                    File.Delete(file);host.ChangedProfile(selected,null);RefreshProfiles("");Tell(Lang.T("配置已删除"));return;
                }
                string renamed=Tuning.ProfilePath(Dir,label);
                if(File.Exists(renamed)){Tell(Lang.T("名称已存在，请换一个。"),true);return;}
                File.Move(file,renamed);host.ChangedProfile(selected,label);RefreshProfiles(label);Tell(Lang.T("名称已更新"));
            }catch(ArgumentException ex){Tell(ex.Message,true);}catch{Tell(Lang.T("操作失败，请检查文件权限和名称。"),true);}
        }
        bool Confirm(string text){return MessageBox.Show(this,text,"Pro2Link",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;}
    }
}
