using System;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;

sealed partial class Tuning {
    // Per stick: outer margin, minimum output, axis flips, modifier, precision cap.
    // Followed by 7 C actions, then layer overrides indexed by physical bit.
    public const int ActionStart=12,LayerStart=19;
    public int[] plus=Defaults();
    static int[] Defaults(){
        var a=new int[LayerStart+26];a[10]=a[11]=50;
        for(int i=0;i<4;i++)a[ActionStart+i]=i+1;
        a[18]=5;return a;
    }
    public static int[] ReadPlus(string value){
        int[] a=Parse(value,LayerStart+26);
        for(int i=0;i<a.Length;i++){
            int max=i<4?30:i<8?1:i<10?2:i<12?100:i<19?6:Targets.Length-1;
            if(a[i]<0||a[i]>max||((i==10||i==11)&&a[i]<10))throw new InvalidDataException();
        }
        return a;
    }
    public short Stick(int i,short v,int bits){
        int s=i/2;
        if(v==0)return 0;
        double n=Curve(s,Math.Abs((int)v)/(32767.0*(100-plus[s])*.01));
        if(n<=0)return 0;
        n+=(1-n)*plus[2+s]*.01;
        int key=plus[8+s];
        if(key>0&&(bits&(1<<(26-key)))!=0)n*=plus[10+s]*.01;
        return (short)((plus[4+i]==0?1:-1)*Math.Sign(v)*Math.Round(32767*n));
    }
    public int LayerMask(){
        int mask=0;foreach(int i in Sources)if(plus[LayerStart+i]!=0)mask|=1<<i;
        return mask;
    }
}
sealed class Gesture {
    static readonly int OtherButtons=Mask();
    static int Mask(){int mask=0;foreach(int src in Tuning.Sources)if(src!=14)mask|=1<<src;return mask;}
    bool down,used,pending;
    long start,up,last;
    public void Reset(){down=used=pending=false;last=0;}
    // Return flags compatible with the four direction commands. Tap waits for
    // the second press only when a double press has an assigned action.
    public int Step(int bits,long ms,bool twice){
        if(ms-last>200||ms<last)Reset();
        last=ms;
        bool on=(bits&16384)!=0;
        int result=0;
        if(pending&&ms-up>280&&!down){result=16;pending=false;}
        if(on){
            if(!down){start=ms;used=false;}
            if((bits&OtherButtons)!=0){used=true;pending=false;}
            if(!used&&ms-start>=550){used=true;pending=false;result|=64;}
        }else if(down&&!used){
            if(pending){result|=32;pending=false;}
            else if(!twice)result|=16;
            else{up=ms;pending=true;}
        }
        down=on;return result;
    }
}
partial class Window {
    static string Tr(string zh,string en,string ja){return Lang.Code==2?en:Lang.Code==3?ja:Lang.T(zh);}
    static string[] Actions(){return new[]{Tr("关闭","Off","オフ"),"− 5%","+ 5%",Tr("下一配置","Next preset","次の設定"),Tr("查看状态","Status","状態"),Tr("快捷菜单","Quick menu","メニュー"),Tr("震动开关","Vibration","振動切替")};}
    void RunMenu(int mask){
        int flags=0;
        for(int i=0;i<7;i++)if((mask&(1<<i))!=0)flags|=1<<tuning.plus[12+i];
        if((flags&64)!=0)enabled.Checked=!enabled.Checked;
        int cmd=(flags>>1)&15;
        if(cmd!=0||(flags&64)!=0)Quick(cmd);
        if((flags&32)==0||shut||sleeping)return;
        if(pop==null||pop.IsDisposed)pop=new Pop(bold,S(380),S(82));
        var a=Actions();var p=tuning.plus;
        pop.Display("C    ↑ "+a[p[13]]+"     ↓ "+a[p[12]]+"\n       ← "+a[p[15]]+"     → "+a[p[14]]);
        hideAt=unchecked(Environment.TickCount+3500);
    }
    sealed partial class Hub {
        void Percent(Control p,string name,int x,int y,int index,int lo,int hi){
            L(p,name,x,y,190,33,normal,w.ink);
            var box=new NumericUpDown{Minimum=lo,Maximum=hi,Value=w.tuning.plus[index],BackColor=slate,ForeColor=w.ink,Font=normal};
            Put(p,box,x+192,y+4,82,30);
            box.ValueChanged+=(s,e)=>Edit(t=>t.plus[index]=(int)box.Value);
            L(p,"%",x+279,y,28,33,tiny,w.faint);
        }
        void Assign(Control p,int x,int y,int width,string[] items,int index){
            var c=List(p,x,y,width,items);c.SelectedIndex=w.tuning.plus[index];
            c.SelectedIndexChanged+=(s,e)=>{if(c.SelectedIndex>=0)Edit(t=>t.plus[index]=c.SelectedIndex);};
        }
        void Advanced(){
            using(var f=Sheet(Tr("摇杆高级调节","Stick settings","スティック詳細"),441)){
                for(int j=0;j<2;j++){
                    int s=j,x=22+s*323;
                    L(f,s==0?Lang.T("左摇杆"):Lang.T("右摇杆"),x,13,296,40,head,w.mint);
                    Percent(f,Tr("外死区","Outer dead zone","外側デッドゾーン"),x,65,s,0,30);
                    Percent(f,Tr("反死区","Minimum output","最小出力"),x,109,s+2,0,30);
                    for(int m=0;m<2;m++){
                        int k=4+2*s+m;
                        Check(f,Tr("反转 ","Invert ","反転 ")+(m==0?"X":"Y"),x+144*m,153,142,w.tuning.plus[k]!=0,b=>Edit(t=>t.plus[k]=b?1:0));
                    }
                    L(f,Tr("按住精细操作","Hold for precision","精密操作キー"),x,202,189,33,normal,w.ink);
                    Assign(f,x+192,204,105,new[]{Tr("关闭","Off","オフ"),"GL","GR"},8+s);
                    Percent(f,Tr("精细模式上限","Precision cap","精密時の上限"),x,245,10+s,10,100);
                }
                L(f,Tr("外死区让摇杆提前满幅。反死区会放大小幅输入，建议从 0% 开始。精细键仍保留原映射。沿用响应曲线，修改即时生效。","Outer margin reaches full output sooner. Minimum output boosts small motions. GL/GR keep their bindings. Changes apply immediately.","外側の余白で早く最大出力になります。最小出力は微入力を増幅します。GL/GR の割当は維持されます。"),22,291,635,79,tiny,w.faint);
                B(f,Lang.T("完成"),507,383,147,f.Close);f.ShowDialog(this);
            }
        }
        void SuperKeys(){
            using(var f=Sheet(Tr("超级按键","C shortcuts","C ショートカット"),607)){
                L(f,Tr("C 键操作","C actions","C キー操作"),22,10,502,39,head,w.mint);
                var names=new[]{"C + ↓","C + ↑","C + →","C + ←",Tr("单击","Tap","1 回"),Tr("双击","Double","2 回"),Tr("长按","Hold","長押し")};
                for(int j=0;j<7;j++){
                    int x=22+j%4*162,y=49+j/4*69;
                    L(f,names[j],x,y,144,26,tiny,w.faint);Assign(f,x,y+27,145,Actions(),12+j);
                }
                L(f,Tr("按住 C 的第二层","While holding C","C を押している間"),22,197,620,36,em,w.mint);
                var targets=(string[])Tuning.Targets.Clone();targets[0]=Tr("保持原映射","Inherit","元の割当");
                int n=0;
                foreach(int src in Tuning.Sources){
                    if(src==14||(src>=16&&src<=19))continue;
                    int x=22+n%3*216,y=246+n/3*41;
                    L(f,Tuning.Labels[Array.IndexOf(Tuning.Sources,src)],x,y,83,31,tiny,w.ink);
                    Assign(f,x+83,y,124,targets,19+src);n++;
                }
                L(f,Tr("需启用 C 键组合。双击间隔 280 ms，长按 550 ms。第二层指定输出时覆盖同键的键鼠映射。","Enable C shortcuts. Double press within 280 ms or hold for 550 ms. Layer assignments override desktop keys.","C キー操作を有効にしてください。2 回は 280 ms 以内、長押しは 550 ms。第 2 層を優先します。"),22,493,632,51,tiny,w.faint);
                B(f,Lang.T("完成"),507,553,147,f.Close);f.ShowDialog(this);
            }
        }
    }
}
