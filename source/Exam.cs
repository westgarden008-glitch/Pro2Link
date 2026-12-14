using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Collections.Generic;

partial class Window {
    sealed partial class Hub {
        void Examine(){
            if(!w.Live){Say(Lang.T("请先连接手柄。"));return;}
            var b=w.session;
            if(b.Frozen||b.corrections==null){Say(Lang.T("请先结束其他校准。"));return;}
            if(MessageBox.Show(this,Lang.T("请先暂停游戏。体检期间将暂停虚拟手柄输出并关闭键鼠授权。只有确认应用后才保存调校。"),Lang.T("体检与智能调校"),MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
            if(!w.Live||w.session!=b)return;
            StopCircle();w.Disarm();b.StopTest();
            var capture=b.BeginExam();if(capture==null)return;
            try{new Exam(this,b,capture).Run();}
            finally{b.StopTest();b.EndExam(capture);if(w.Live)w.session.lastAction=Environment.TickCount;}
        }
        sealed class Exam {
            readonly Hub ui;
            readonly Window owner;
            readonly Bridge bridge;
            readonly Capture capture;
            readonly Reading[] batch=new Reading[2048];
            readonly Form form;
            readonly Button[] tabs=new Button[5];
            readonly Panel[] pages=new Panel[5];
            readonly Label[] keys=new Label[21],stats=new Label[2],travel=new Label[2],releases=new Label[2],preview=new Label[2];
            readonly Button[] buzz=new Button[2];
            readonly ComboBox[] felt=new ComboBox[2];
            readonly CheckBox[] choices=new CheckBox[3];
            readonly string[] sides={Lang.T("左摇杆"),Lang.T("右摇杆")};
            readonly string[] dirs={"←","→","↓","↑"};
            readonly string[] names={Lang.T("静置"),Lang.T("行程"),Lang.T("回弹"),Lang.T("按键与震动"),Lang.T("调校预览")};
            readonly string[] guides={
                Lang.T("松开两根摇杆。静置三轮，每轮 10 秒。轮间轻拨后松手，检查回中一致性。"),
                Lang.T("沿外缘慢转，每根摇杆正反方向各 3 圈。两根可分开测，集齐 36 个方向。"),
                Lang.T("分别推到底再松手，避免反推。每方向 5 次。记录 150 ms 内反向超过 5% 的次数。"),
                Lang.T("逐键轻按 5 次，再按住 5 秒。每格显示次数和最长按住秒数。橙色表示短间隔重复，请复测。"),
                Lang.T("蓝点为原始位置，白圈为当前输出，绿点为建议输出。仅预览，保存前不会改变设置。")
            };
            Label guide,note,progress,review,quietStatus,snapStatus;
            Button action,undo,apply;
            Canvas plot;
            int page;
            long start;
            bool measuring,verified,applied,savedSweep;
            QuietTest quiet;
            SweepTest sweep;
            ReleaseTest snap=new ReleaseTest();
            ButtonTest buttons=new ButtonTest();
            Calibration current,proposed,prior;
            Physical raw;
            string outcome="";
            string before="";
            bool CanUse {get{return owner.Live&&owner.session==bridge&&!capture.Lost&&bridge.InExam;}}
            long Millis(long t){return (long)((t-start)*1000.0/Stopwatch.Frequency);}
            public Exam(Hub h,Bridge b,Capture sample){
                ui=h;owner=h.w;bridge=b;capture=sample;current=proposed=b.calibration;raw=b.Raw;
                form=h.Sheet(Lang.T("体检与智能调校"),606);
            }
            Label Text(Control p,string s,int x,int y,int width,int height,Font font,Color color){
                return ui.L(p,s,x,y,width,height,font,color);
            }
            public void Run(){
                using(form)using(var tick=new Timer{Interval=60}){
                    Build();Go(0);
                    tick.Tick+=(s,e)=>Refresh();
                    form.Shown+=(s,e)=>{StartQuiet();tick.Start();};
                    form.FormClosing+=(s,e)=>tick.Stop();
                    form.ShowDialog(ui);
                }
            }
            void Build(){
                Text(form,Lang.T("手柄体检"),20,8,290,42,ui.head,owner.ink);
                progress=Text(form,"",298,10,364,39,ui.em,owner.mint);
                progress.TextAlign=ContentAlignment.MiddleRight;
                for(int n=0;n<5;n++){
                    int k=n;
                    tabs[n]=ui.B(form,names[n],20+n*130,58,122,()=>Go(k));
                    pages[n]=new Panel{BackColor=ui.dim};
                    ui.Put(form,pages[n],20,166,642,303);
                }
                guide=Text(form,"",22,99,642,64,ui.normal,owner.ink);
                for(int i=0;i<2;i++){
                    int x=14+i*316;
                    foreach(int k in new[]{0,1,2})
                        Text(pages[k],sides[i],x,10,285,36,ui.em,i==0?ui.blue:owner.mint);
                    stats[i]=Text(pages[0],"",x,47,293,178,ui.normal,owner.ink);
                    travel[i]=Text(pages[1],"",x,48,296,192,ui.normal,owner.ink);
                    releases[i]=Text(pages[2],"",x,47,301,184,ui.normal,owner.ink);
                }
                quietStatus=Text(pages[0],"",14,226,610,65,ui.em,ui.warn);
                Text(pages[1],Lang.T("仅补偿轻度行程不足。行程过短、采样异常或方向不全时保留原值。"),14,237,612,58,ui.tiny,owner.faint);
                snapStatus=Text(pages[2],Lang.T("短促的主动反推也可能被计入。仅供复测参考，不自动过滤操作。"),14,230,612,60,ui.tiny,owner.faint);
                for(int n=0;n<21;n++){
                    var l=keys[n]=Text(pages[3],"",10+(n%3)*209,5+n/3*29,203,27,ui.tiny,owner.ink);
                    l.BackColor=ui.slate;l.TextAlign=ContentAlignment.MiddleCenter;
                }
                for(int n=0;n<2;n++){
                    int i=n;
                    buzz[i]=ui.B(pages[3],i==0?Lang.T("左侧试震"):Lang.T("右侧试震"),10+i*313,219,129,()=>{
                        if(CanUse)bridge.TestSide(i+1);
                    });
                    felt[i]=ui.List(pages[3],146+i*313,224,164,new[]{Lang.T("未确认"),Lang.T("正常"),Lang.T("需复测")});
                }
                Text(pages[3],Lang.T("试震倒计时 2 秒。请按实际感受选择结果。"),11,261,617,35,ui.tiny,owner.faint);
                var p=pages[4];
                plot=ui.View(p,0,0,642,130,Draw);
                for(int i=0;i<2;i++)preview[i]=Text(p,"",13+315*i,132,303,72,ui.tiny,owner.ink);
                string[] options={Lang.T("校正中心"),Lang.T("保护死区"),Lang.T("补偿行程")};
                for(int i=0;i<3;i++)choices[i]=ui.Check(p,options[i],13+i*208,208,206,i!=1,v=>Recalculate());
                review=Text(p,"",13,246,616,53,ui.tiny,owner.faint);
                note=Text(form,"",21,472,642,55,ui.tiny,ui.warn);
                undo=ui.B(form,Lang.T("恢复上次"),20,541,128,Undo);
                ui.B(form,Lang.T("导出报告"),157,541,127,Export);
                action=ui.B(form,"",293,541,182,Next);
                apply=ui.B(form,Lang.T("应用并复测"),293,541,182,Save);
                action.ForeColor=apply.ForeColor=owner.mint;
                ui.B(form,Lang.T("完成"),484,541,178,form.Close);
            }
            void Go(int k){
                if(page==k&&measuring)return;
                if(page==3&&k!=page)bridge.StopTest();
                if(page==0&&measuring&&k!=0){measuring=false;quiet=null;}
                if(page==2&&page!=k){
                    snap.Break();
                    if(diagnostic)for(int i=0;i<2;i++)owner.Record("Checkup "+sides[i]+" "+ReleaseLine(i).Replace("\n"," "));
                }
                if(page==3&&page!=k)buttons.Break();
                if(page==1&&page!=k&&sweep!=null){
                    sweep.Break();
                    if(diagnostic)for(int i=0;i<2;i++)owner.Record("Checkup "+sides[i]+" "+TravelLine(i).Replace("\n"," "));
                }
                page=k;
                owner.Record("Checkup / "+names[k]);
                for(int j=0;j<5;j++){
                    pages[j].Visible=j==k;tabs[j].BackColor=j==k?owner.mint:ui.slate;
                    tabs[j].ForeColor=j==k?ui.dim:owner.ink;
                }
                guide.Text=guides[k];start=Stopwatch.GetTimestamp();
                if(k==1&&sweep==null)sweep=new SweepTest(current);
                if(k==4){
                    Recalculate();
                    if(diagnostic)owner.Record("Checkup preview enabled="+apply.Enabled);
                }
                action.Visible=k!=4;apply.Visible=k==4;
                action.Text=k==0?Lang.T("重新静置"):k==1?Lang.T("重新转圈"):k==2?Lang.T("重新测回弹"):Lang.T("清空计数");
                UpdatePage();
            }
            void Next(){
                if(page==0)StartQuiet();
                if(page==1)sweep=new SweepTest(current);
                if(page==2)snap=new ReleaseTest();
                if(page==3)buttons=new ButtonTest();
                start=Stopwatch.GetTimestamp();outcome="";
            }
            void StartQuiet(){
                quiet=new QuietTest(current);start=Stopwatch.GetTimestamp();measuring=true;
            }
            void Refresh(){
                int n=bridge.Fetch(capture,batch);
                if(!CanUse||n<0){
                    form.Close();ui.Say(Lang.T("连接变化，请重新检测。"));return;
                }
                for(int i=0;i<n;i++){
                    var r=batch[i];raw=r.Raw;
                    if(r.Time<start)continue;
                    long ms=Millis(r.Time);
                    if(page==0&&measuring)quiet.Add(raw,ms);
                    if(page==1)sweep.Add(raw);
                    if(page==2)snap.Add(raw,current,ms);
                    if(page==3)buttons.Add(raw.Bits,ms);

                }
                if(measuring&&Millis(Stopwatch.GetTimestamp())>=QuietTest.Length){
                    measuring=false;
                    if(diagnostic){
                        owner.Record("Checkup rest n="+quiet.Total+" enough="+quiet.Enough+" gap="+quiet.Gap);
                        if(quiet.Enough)for(int i=0;i<2;i++)owner.Record("Checkup "+sides[i]+" "+QuietLine(i).Replace("\n"," "));
                    }
                    if(applied){
                        verified=quiet.Stable(0)&&quiet.Stable(1);
                        outcome=verified?Lang.T("复测完成。请查看两侧静置输出。"):Lang.T("复测数据不足，请重新静置或恢复上次。");
                        if(savedSweep)outcome+=" "+Lang.T("请进入行程页重新转圈复核。");
                        if(verified&&prior!=null)outcome=Lang.T("复测峰值")+"   L "+Pct(IdleOutput(0,prior))+" → "+Pct(IdleOutput(0,current))+"    R "+Pct(IdleOutput(1,prior))+" → "+Pct(IdleOutput(1,current))+(savedSweep?"  "+Lang.T("请复测行程。"):"");
                    }else outcome=Lang.T("静置结束。可继续测行程或查看调校预览。");
                }
                UpdatePage();
            }
            string Side(int i){return i==0?Lang.T("左"):Lang.T("右");}
            int Dead(int i,Calibration c){return Math.Max(c.Floor[i],bridge.tune.Values[6+i]);}
            static string Pct(double v){return v.ToString("0.0")+"%";}
            double IdleOutput(int side,Calibration c){
                double top=0;
                for(int i=2*side;i<2*side+2;i++)
                    foreach(int v in new[]{quiet.Min(i),quiet.Max(i)})top=Math.Max(top,Math.Abs(bridge.tune.Stick(i,c.Scale(i,v,Dead(side,c)),0))*100.0/32767);
                return top;
            }
            string QuietLine(int side){
                if(quiet==null||!quiet.Enough)return Lang.T("数据不足");
                return Lang.T("中心偏移")+"    "+Pct(quiet.Offset(side))+"\n\n"+
                    Lang.T("静置峰值")+"    "+Pct(quiet.Peak(side,current))+"\n\n"+
                    Lang.T("抖动峰峰值")+"    "+quiet.Spread(side)+" / 4095\n\n"+
                    Lang.T("输出峰值")+"    "+Pct(IdleOutput(side,current))+"    ·    "+
                    (!quiet.Stable(side)?Lang.T("需复测"):IdleOutput(side,current)>0?Lang.T("可优化"):Lang.T("正常"));
            }
            string TravelLine(int side){
                if(sweep==null)return Lang.T("数据不足");
                int n;double error=sweep.Ring.Error(side,out n);
                return Lang.T("方向覆盖")+"    "+n+" / 36\n\n"+
                    "↻  "+sweep.Turns(side,false)+" / 3       ↺  "+sweep.Turns(side,true)+" / 3\n\n"+
                    Lang.T("圆度误差")+"    "+(n==36?Pct(error):"—")+"\n\n"+
                    Lang.T("最短轴向行程")+"    "+(n==36?Pct(sweep.Reach(side)):"—")+"\n\n"+
                    (!sweep.Full(side)?Lang.T("数据不足"):!sweep.Safe(side)?Lang.T("需复测"):sweep.Reach(side)<99?Lang.T("可优化"):Lang.T("正常"));
            }
            string ReleaseLine(int side){
                string result="";
                for(int j=0;j<4;j++){
                    int k=side*4+j;
                    result+=dirs[j]+"   "+snap.Trials[k]+" / 5     "+Lang.T("反向")+" × "+snap.Hits[k]+"    "+Pct(snap.Peak[k])+"\n\n";
                }
                return result.TrimEnd();
            }
            void UpdatePage(){
                undo.Enabled=bridge.corrections.CanUndo;
                note.Text=outcome!=""?outcome:Lang.T("游戏输出已暂停。未测项目可跳过，完成后恢复手柄输出。");
                progress.Text=Lang.T("原始采样")+"  "+bridge.reports;
                if(page==0){
                    long ms=Millis(Stopwatch.GetTimestamp());
                    progress.Text=(quiet==null?0:quiet.Total)+"  "+Lang.T("样本");
                    if(measuring){
                        int r=QuietTest.Round(ms);
                        long remain=r<0?(ms<2000?2000:ms<15000?15000:28000):12000+13000*r;
                        quietStatus.Text=(r<0?(ms<2000?Lang.T("请松开摇杆"):Lang.T("轻拨两杆后立即松手")):Lang.T("保持静止")+"   "+(r+1)+" / 3")+"     "+Math.Max(0,(remain-ms)/1000.0).ToString("0.0")+" s";
                    }else quietStatus.Text=quiet==null||!quiet.Enough?Lang.T("数据不足，请重新静置。"):Lang.T("偏移和峰值按当前校准、死区处理前的单轴最大值计算。");
                    for(int i=0;i<2;i++){
                        int k=2*i;
                        stats[i].Text=measuring?Lang.T("原始坐标")+"\n\nX    "+raw.Axis(k)+"\n\nY    "+raw.Axis(k+1)+"\n\n"+Lang.T("当前死区")+"    "+Dead(i,current)+"%":QuietLine(i);
                    }
                }
                if(page==1){
                    progress.Text=sweep.Count+"  "+Lang.T("样本");
                    for(int i=0;i<2;i++)travel[i].Text=TravelLine(i);
                }
                if(page==2)for(int i=0;i<2;i++)releases[i].Text=ReleaseLine(i);
                if(page==3){
                    int count=0;
                    for(int i=0;i<21;i++){
                        bool pressed=(raw.Bits&(1<<Tuning.Sources[i]))!=0;
                        if(buttons.Press[i]>0)count++;
                        keys[i].Text=Tuning.Labels[i]+"   ×"+buttons.Press[i]+"    "+(buttons.Hold[i]/1000.0).ToString("0.0")+"s";
                        keys[i].ForeColor=pressed?ui.dim:buttons.Rapid[i]>0?ui.warn:buttons.Press[i]>=5?owner.mint:owner.ink;
                        keys[i].BackColor=pressed?owner.mint:ui.slate;
                    }
                    progress.Text=count+" / 21";
                    for(int i=0;i<2;i++){
                        buzz[i].Enabled=bridge.ready&&bridge.gain>0;
                        buzz[i].Text=bridge.Caption(i==0?Lang.T("左侧试震"):Lang.T("右侧试震"),i+1);
                    }
                }
                if(page==4){
                    progress.Text=Lang.T("仅本机生效");
                    for(int i=0;i<2;i++){
                        int k=i*2;
                        preview[i].Text=Side(i)+"    "+Lang.T("中心")+"   "+current.Center[k]+","+current.Center[k+1]+" → "+proposed.Center[k]+","+proposed.Center[k+1]+
                            "\n"+Lang.T("下限")+" "+current.Floor[i]+"→"+proposed.Floor[i]+"%   "+Lang.T("死区")+" "+Dead(i,current)+"→"+Dead(i,proposed)+"%"+
                            (quiet!=null&&quiet.Enough?"   "+Lang.T("峰值")+" "+Pct(IdleOutput(i,proposed)):"")+
                            "\nX ± "+proposed.Positive[k]+"/"+proposed.Negative[k]+"    Y ± "+proposed.Positive[k+1]+"/"+proposed.Negative[k+1];
                    }
                    plot.Invalidate();
                }
            }
            void Recalculate(){
                bool q=quiet!=null&&quiet.Enough&&(quiet.Stable(0)||quiet.Stable(1));
                choices[0].Enabled=choices[1].Enabled=q;
                choices[2].Enabled=sweep!=null&&(sweep.Safe(0)||sweep.Safe(1));
                proposed=q?quiet.Suggest(choices[0].Checked,false):current.Copy();
                if(choices[2].Enabled&&choices[2].Checked)
                    for(int i=0;i<2;i++)sweep.Adjust(proposed,i);
                for(int i=0;i<2;i++)if(q&&choices[1].Checked&&quiet.Stable(i))
                    proposed.Floor[i]=Math.Min(15,(int)Math.Ceiling(quiet.Peak(i,proposed))+1);
                bool diff=HealthProfile.Pack(current)!=HealthProfile.Pack(proposed);
                apply.Enabled=diff&&proposed.Valid()&&!bridge.corrections.Invalid;
                review.Text=bridge.corrections.Invalid?Lang.T("调校文件不匹配，已停用。请先检查本地校准。"):
                    !q&&!choices[2].Enabled?Lang.T("数据不足，请完成静置或行程检测。"):
                    !diff?Lang.T("所选项目无需调整，或尚未取得有效样本。"):
                    Lang.T("保护死区是这只手柄的下限，与游戏死区取较大值。未通过检测的一侧保留原值。");
                UpdatePage();
            }
            void Draw(Graphics g){
                var actual=Pad.Convert(raw,false,bridge.tune,current);
                var next=Pad.Convert(raw,false,bridge.tune,proposed);
                using(var pen=new Pen(ui.slate,1.5f))
                using(var ink=new Pen(owner.ink,2))
                using(var dot=new SolidBrush(ui.blue))
                using(var green=new SolidBrush(owner.mint)){
                    for(int s=0;s<2;s++){
                        int x=161+s*315,y=66;
                        g.DrawEllipse(pen,x-55,y-55,110,110);g.DrawLine(pen,x-59,y,x+59,y);g.DrawLine(pen,x,y-59,x,y+59);
                        float a=(float)Math.Max(-1.4,Math.Min(1.4,RoundTest.Normal(s*2,raw,current)));
                        float b=(float)Math.Max(-1.08,Math.Min(1.08,RoundTest.Normal(s*2+1,raw,current)));
                        g.FillEllipse(dot,x+55*a-6,y-55*b-6,12,12);
                        g.DrawEllipse(ink,x+55*(s==0?actual.lx:actual.rx)/32767f-8,y-55*(s==0?actual.ly:actual.ry)/32767f-8,16,16);
                        g.FillEllipse(green,x+55*(s==0?next.lx:next.rx)/32767f-3,y-55*(s==0?next.ly:next.ry)/32767f-3,6,6);
                    }
                }
            }
            bool Confirm(string msg){return MessageBox.Show(form,msg,form.Text,MessageBoxButtons.OKCancel)==DialogResult.OK;}
            void Save(){
                if(!CanUse||!apply.Enabled||!Confirm(Lang.T("保存到这只手柄并开始静置复测？会先保留上次调校，原校准和游戏配置不变。")))return;
                if(!CanUse||bridge.calibration!=current)return;
                try{
                    before=Report();
                    savedSweep=choices[2].Enabled&&choices[2].Checked;
                    bridge.corrections.Save(proposed);owner.Record("Checkup applied");prior=current;current=bridge.calibration=bridge.corrections.Active;
                    applied=true;verified=false;
                    outcome=Lang.T("已保存。请松开摇杆，正在静置复测。");
                    ResetMeasures();Go(0);StartQuiet();
                }catch{note.Text=Lang.T("保存失败");}
            }
            void ResetMeasures(){quiet=null;measuring=false;sweep=null;snap=new ReleaseTest();proposed=current;bridge.StopTest();}
            void Undo(){
                if(!CanUse||!Confirm(Lang.T("恢复这只手柄上次的调校？当前采样会清空。"))||!CanUse)return;
                try{
                    bridge.corrections.Restore();owner.Record("Checkup restored");current=bridge.calibration=bridge.corrections.Active;
                    applied=verified=false;prior=null;before="";outcome=Lang.T("已恢复上次调校。");ResetMeasures();Go(0);
                }catch{note.Text=Lang.T("保存失败");}
            }
            string Report(){
                var text=new StringBuilder();
                text.AppendLine("Pro2Link 2.4.0   /   "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                text.AppendLine(Lang.T("静置")+"    n="+(quiet==null?0:quiet.Total)+"     "+Lang.T("行程")+"    n="+(sweep==null?0:sweep.Count));
                for(int i=0;i<2;i++){
                    text.AppendLine(sides[i]+"   /   "+Lang.T("当前死区")+" "+Dead(i,current)+"%");
                    text.AppendLine(QuietLine(i));text.AppendLine(TravelLine(i));text.AppendLine(ReleaseLine(i));
                    text.AppendLine(Lang.T("震动")+"   "+felt[i].Text);
                }
                text.AppendLine(Lang.T("次数 / 最长保持 / 短间隔重复"));
                for(int i=0;i<21;i++)text.AppendLine(Tuning.Labels[i]+"    "+buttons.Press[i]+" / "+buttons.Hold[i]+" ms / "+buttons.Rapid[i]);
                text.AppendLine(Lang.T("当前设置")+"   "+HealthProfile.Pack(current));
                if(page==4)text.AppendLine(Lang.T("调校预览")+"   "+HealthProfile.Pack(proposed));
                text.AppendLine(outcome);
                return text.ToString();
            }
            void Export(){
                using(var d=new SaveFileDialog{Filter="Text|*.txt",FileName="Pro2Link-health.txt",DefaultExt="txt",RestoreDirectory=true}){
                    if(d.ShowDialog(form)!=DialogResult.OK)return;
                    try{
                        if(!d.FileName.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))throw new IOException();
                        File.WriteAllText(d.FileName,(before==""?"":before+"\r\n----------\r\n")+Report(),Encoding.UTF8);
                        outcome=Lang.T("已保存报告");
                    }catch{outcome=Lang.T("保存失败");}
                }
            }
        }
    }
}
