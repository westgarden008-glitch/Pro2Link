using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows.Forms;

sealed class LinkSample {
    public readonly Stopwatch Clock=Stopwatch.StartNew();
    public long First=-1,Count,Slow;
    public int Breaks,Recoveries,Signal;
    public double Worst;
    int firstBar=-1,lastBar=-1;
    long firstTime,lastTime,lastDrop;
    PacketStats seen;
    public static string Key(ulong addr){return Path.GetFileNameWithoutExtension(Calibration.FileFor("",addr)).Substring(4);}
    public static bool Accept(ulong strict,string prior,ulong addr,long ms){
        if(strict!=0)return strict==addr;
        return String.IsNullOrEmpty(prior)||ms>=3500||prior==Key(addr);
    }
    public static bool Active(Physical input,Calibration c){
        foreach(int k in Tuning.Sources)if((input.Bits&(1<<k))!=0)return true;
        for(int i=0;i<4;i++)if(Math.Abs(RoundTest.Normal(i,input,c))>.16)return true;
        return false;
    }
    public void Observe(PacketStats a,Battery b,long ms){
        if(a!=null&&seen!=a){
            seen=a;Count+=a.Gaps.Length;Slow+=a.Slow;Worst=Math.Max(Worst,a.Peak);
        }
        if(b==null)return;
        if(b.Charging||b.External){firstBar=lastBar=-1;return;}
        if(lastBar<0||b.Bars>lastBar||ms-lastTime>450000){
            firstBar=-1;
        }else if(b.Bars<lastBar){
            if(firstBar<0){firstBar=b.Bars;firstTime=ms;}
            else if(lastBar-b.Bars>1)firstBar=-1;
            lastDrop=ms;
        }
        lastTime=ms;lastBar=b.Bars;
    }
    public double Remaining(){
        int drop=firstBar-lastBar;
        if(firstBar<0||drop<2||lastDrop-firstTime<1200000||lastBar<=0)return -1;
        return (lastDrop-firstTime)/3600000.0/drop*lastBar;
    }
    public string BatteryText(){
        double h=Remaining();
        return h<0?Lang.T("续航样本不足"):Lang.T("预计剩余约 ")+h.ToString("0.0")+" h";
    }
    public string Summary(){
        return String.Format("{0:0.0}s   {1}   {2}/{3}    ",First/1000.0,Signal==0?"—":Signal+" dBm",Recoveries,Breaks)
            +(Count==0?"—":String.Format("{0:0.0}%    {1:0} ms",100.0*Slow/Count,Worst));
    }
}
sealed partial class Bridge {
    public readonly LinkSample linkStats=new LinkSample();
    public string prior;
    public volatile int lastAction;
}
partial class Window {
    readonly List<string> history=new List<string>();
    string HistoryPath {get{return Path.Combine(Root,"links-v1.txt");}}
    bool stored,idleStop;
    int warning;
    void LoadHistory(){
        try{if(File.Exists(HistoryPath)&&new FileInfo(HistoryPath).Length<8192)
            foreach(var line in File.ReadAllLines(HistoryPath))if(history.Count<12&&line.Length<128)history.Add(line);}
        catch{}
    }
    void WriteHistory(){
        try{Preferences.Atomic(HistoryPath,history.ToArray());}
        catch{if(hub!=null)hub.WarnWrite();}
    }
    void FinishLink(Bridge run){
        if(run.linkStats.First<0)return;
        history.Insert(0,DateTime.Now.ToString("MM-dd HH:mm")+"    "+run.linkStats.Summary());
        if(history.Count>12)history.RemoveAt(12);
        WriteHistory();
    }
    void TrackLink(){
        if(!Live)return;
        var b=session;
        if(!stored){
            stored=true;
            if(config.Remember){
                var key=LinkSample.Key(b.target);
                if(key!=config.Last){config.Last=key;SaveOptions();}
            }
        }
        b.linkStats.Observe(b.recent,b.battery,b.linkStats.Clock.ElapsedMilliseconds);
        if(config.Idle>0&&!b.Frozen&&b.Phase==-1&&stop!=null&&!stop.IsCancellationRequested&&
           unchecked((uint)(Environment.TickCount-b.lastAction))>=config.Idle*60000u){
            idleStop=true;stop.Cancel();
        }
    }
}
partial class Window {
    sealed partial class Hub {
        public void WarnWrite(){Say(Lang.T("保存失败"));}
        Form Sheet(string title,int height){
            var f=new Form{Text=title,BackColor=w.card,ForeColor=w.ink,AutoScaleMode=AutoScaleMode.None,
                FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
                MaximizeBox=false,MinimizeBox=false};
            f.ClientSize=new System.Drawing.Size(D(684),D(height));return f;
        }
        void History(){
            using(var f=Sheet(Lang.T("连接记录"),486)){
                L(f,Lang.T("连接记录"),22,12,540,40,head,w.ink);
                var summary=L(f,"",22,53,645,34,em,w.mint);
                L(f,Lang.T("结束时间    /    首次输入    /    扫描信号    /    恢复与中断次数    /    慢包占比    /    最大间隔"),22,93,646,32,tiny,w.faint);
                var lines=new ListBox{BackColor=dim,ForeColor=w.ink,Font=normal,BorderStyle=BorderStyle.None,IntegralHeight=false};
                Put(f,lines,22,129,640,271);
                string last=null;
                Action refresh=()=>{
                    summary.Text=w.Live?w.session.linkStats.Summary()+"   ·   "+w.session.linkStats.BatteryText():Lang.T("未连接");
                    string now=String.Join("\n",w.history);
                    if(now!=last){last=now;lines.Items.Clear();lines.Items.AddRange(w.history.ToArray());}
                };
                B(f,Lang.T("清空记录"),22,425,164,()=>{
                    if(MessageBox.Show(f,Lang.T("清空记录")+"?",f.Text,MessageBoxButtons.YesNo)==DialogResult.Yes){w.history.Clear();w.WriteHistory();refresh();}
                });
                B(f,Lang.T("完成"),535,425,127,f.Close);
                using(var tick=new Timer{Interval=1000}){tick.Tick+=(a,b)=>refresh();refresh();tick.Start();f.ShowDialog(this);}
            }
        }
    }
}
