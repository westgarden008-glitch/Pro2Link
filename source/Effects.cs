using System;
using System.IO;
using System.Windows.Forms;

sealed partial class Tuning {
    // Signed offsets from the two legacy frequency codes. The amplitude ceiling is unchanged.
    public int[] fx=new int[4];
    public static readonly string[] Scenes={Lang.T("赛车"),Lang.T("动作"),Lang.T("冒险"),Lang.T("沉浸"),Lang.T("舒适")};
    static readonly int[][] Recipes={
        new[]{2,90,110,95,14,22,32,-8,6,18,12},
        new[]{3,85,100,110,15,18,18,4,10,44,8},
        new[]{4,85,95,95,18,12,25,0,4,12,20},
        new[]{2,75,110,82,12,22,18,-12,-4,12,4},
        new[]{1,45,85,75,8,32,40,-4,-10,0,48}
    };
    public static Preferences Recipe(int index,Preferences input){
        var r=Recipes[index];
        var t=input.Tune.Copy();
        Array.Copy(r,2,t.Values,2,4);t.adaptive=r[6];t.Shape(2,0);
        Array.Copy(r,7,t.fx,0,4);
        return new Preferences{Tune=t,Mode=r[0],Level=r[1],Letters=input.Letters,Fast=input.Fast,Vibration=input.Vibration};
    }
    public static int[] ReadFx(string data){
        int[] a=Parse(data,4);
        for(int i=0;i<4;i++)if(a[i]<(i<2?-16:0)||a[i]>(i<2?16:60))throw new InvalidDataException();
        return a;
    }
}
sealed class Accent {
    long began=-1,last=-1;
    public int Process(int effect,int[] fx,long now){
        if(effect==0){began=last=-1;return 0;}
        if(last<0||now-last>150)began=now;
        last=now;
        double age=now-began;
        double boost=fx[2]*.01*Math.Max(0,1-age/120);
        double trim=fx[3]*.01*Math.Max(0,Math.Min(1,(age-320)/900));
        return Band(effect&255,boost,trim)|(Band(effect>>8,boost,trim)<<8);
    }
    static int Band(int value,double boost,double trim){
        double v=value/255.0;
        return (int)Math.Round(255*(v+boost*v*(1-v))*(1-trim));
    }
}
partial class Window {
    sealed partial class Hub {
        void Effects(){
            using(var f=Sheet(Lang.T("震动增强"),464)){
                L(f,Lang.T("震动增强"),22,12,258,42,head,w.ink);
                var current=L(f,"",280,15,380,36,em,w.mint);
                current.TextAlign=System.Drawing.ContentAlignment.MiddleRight;
                var bars=new TrackBar[4];var values=new Label[4];bool sync=false;
                Action refresh=()=>{
                    sync=true;
                    for(int j=0;j<4;j++){
                        int n=w.tuning.fx[j];bars[j].Value=n;
                        values[j].Text=j<2?n.ToString("+0;-0;0"):n+"%";
                    }
                    sync=false;current.Text=w.Heading();
                };
                for(int i=0;i<5;i++){
                    int k=i;
                    B(f,Tuning.Scenes[k],22+i*130,67,119,()=>{w.Apply(Tuning.Recipe(k,w.Current()));refresh();});
                }
                var labels=new[]{Lang.T("低频偏移"),Lang.T("高频偏移"),Lang.T("短震增强"),Lang.T("持续衰减")};
                for(int i=0;i<4;i++){
                    int k=i,y=122+i*47;
                    L(f,labels[k],23,y,164,35,normal,w.ink);
                    var b=bars[k]=new TrackBar{Minimum=k<2?-16:0,Maximum=k<2?16:60,TickStyle=TickStyle.None,AutoSize=false,BackColor=w.card};
                    Put(f,b,188,y+5,387,34);values[k]=L(f,"",591,y,78,36,em,w.mint);
                    b.ValueChanged+=(a,e)=>{if(!sync){Edit(t=>t.fx[k]=b.Value);refresh();}};
                }
                var hint=L(f,Lang.T("频率按编码步数微调，0 沿用原值。短震增强作用于前 120 ms。保存到默认值或命名配置后可保留。"),22,311,639,67,tiny,w.faint);
                B(f,Lang.T("偏移与增强归零"),22,404,191,()=>{Edit(t=>Array.Clear(t.fx,0,4));refresh();});
                var test=B(f,Lang.T("试震"),325,404,169,()=>{
                    if(!w.Live||!w.session.ready||w.Strength()==0){hint.Text=Lang.T("请先连接手柄并开启震动。");return;}
                    w.session.TestSide(0);
                });
                B(f,Lang.T("完成"),509,404,151,f.Close).ForeColor=w.mint;
                using(var tick=new Timer{Interval=100}){
                    Tuning old=null;
                    tick.Tick+=(a,e)=>{
                        if(old!=w.tuning){old=w.tuning;refresh();}
                        current.Text=w.Heading();
                        test.Text=w.Live?w.session.Caption(Lang.T("试震"),-1):Lang.T("试震");
                    };
                    refresh();tick.Start();f.ShowDialog(this);
                    if(w.session!=null)w.session.StopTest();
                }
            }
        }
    }
}
