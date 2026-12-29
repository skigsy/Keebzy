// Disposable unprivileged UI Automation target. Never activates the owner's window.
using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
class WindowFixture : Form {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string text);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    static int SampleEdges(string helper, bool visible){
        var previous=new IntPtr[4*Screen.AllScreens.Length];
        for(int sample=0;sample<25;sample++){
            for(int i=0;i<previous.Length;i++){
                // Another installation can show an identically titled edge.
                // Count only the isolated helper under test.
                IntPtr h=IntPtr.Zero,match=IntPtr.Zero;
                while((h=FindWindowEx(IntPtr.Zero,h,null,"Keebzy edge "+(i/4)+" "+(i%4)))!=IntPtr.Zero){
                    if(!IsWindowVisible(h))continue;
                    int pid;GetWindowThreadProcessId(h,out pid);
                    try{
                        using(var p=Process.GetProcessById(pid))
                            if(!String.Equals(p.MainModule.FileName,helper,StringComparison.OrdinalIgnoreCase))continue;
                    }catch(ArgumentException){continue;}
                    if(match!=IntPtr.Zero)return 2;
                    match=h;
                }
                if(visible!=(match!=IntPtr.Zero))return 4;
                if(sample>0&&previous[i]!=match)return 3;
                previous[i]=match;
            }
            System.Threading.Thread.Sleep(25);
        }
        return 0;
    }
    protected override bool ShowWithoutActivation {get{return true;}}
    [STAThread] static void Main(string[] args){
        if(args.Length==2){Environment.ExitCode=SampleEdges(args[0],args[1]=="visible");return;}
        var f=new WindowFixture { Text="Keebzy test target", Width=295, Height=175,
            StartPosition=FormStartPosition.Manual,Left=30,Top=80, ShowInTaskbar=false };
        var b=new Button { Text="Test only", Left=10,Top=8,Width=100 };
        b.Click+=(s,e)=>File.WriteAllText("acted","unexpected");
        var increment=new Button { Text="Increment", Left=115,Top=8,Width=90 };
        var count=new Label { Text="Count: 0", Left=130,Top=80,Width=140 };
        int value=0;
        var pub=new TextBox{AccessibleName="Public",Left=10,Top=45};
        var notes=new TextBox{AccessibleName="Notes",Left=10,Top=78};
        increment.Click+=(s,e)=>{value++;count.Text="Count: "+value;File.WriteAllText("count",value.ToString());File.WriteAllText("fields",pub.Text+"|"+notes.Text);};
        notes.TextChanged+=(s,e)=>File.WriteAllText("note",notes.Text);
        var flow=new Button{Text="Start",Left=10,Top=105,Width=95};
        int transitions=0;
        flow.Click+=(s,e)=>{
            ++transitions;
            if(transitions==1){
                // Exercise a slow, asynchronous first step. The next click
                // must use the new state, without repeating this one.
                flow.Text="Working";flow.Enabled=false;
                var validation=new Timer{Interval=2800};
                validation.Tick+=(sender,ev)=>{validation.Dispose();flow.Text="Ready";flow.Enabled=true;};
                validation.Start();
            }else flow.Text=flow.Text=="Start"?"Ready":"Start";
            File.WriteAllText("transitions",transitions.ToString());
        };
        f.Controls.Add(flow);
        f.Controls.Add(b);
        f.Controls.Add(increment);
        f.Controls.Add(count);
        f.Controls.Add(pub);
        f.Controls.Add(notes);
        f.Controls.Add(new TextBox{AccessibleName="Private",Left=130,Top=45,UseSystemPasswordChar=true});
        f.Shown+=(s,e)=>File.WriteAllText("ready","ok");
        var timer=new Timer{Interval=60000};
        timer.Tick+=(s,e)=>f.Close();
        timer.Start();
        Application.Run(f);
    }
}
