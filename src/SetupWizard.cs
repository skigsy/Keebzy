// Graphical front end only. The CLI remains responsible for every change,
// rollback, registration and check. No browser or client permissions are granted.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed class SetupWizard : Form {
    static readonly Color Ink=Color.FromArgb(245,247,255),Muted=Color.FromArgb(181,194,220),
        Gold=Color.FromArgb(246,211,147),Surface=Color.FromArgb(27,36,55),Dark=Color.FromArgb(11,17,30);
    readonly string cli,version,root;
    readonly float scale;
    readonly Label heading=new UiLabel(),body=new UiLabel(),status=new UiLabel(),phase=new UiLabel();
    readonly Button next=new UiButton(),secondary=new UiButton();
    readonly RadioButton[] modes={new UiChoice(),new UiChoice(),new UiChoice()};
    readonly string[] names={"Chrome only","Windows only","Chrome + Windows"};
    readonly string[] values={"browser","desktop","both"};
    readonly TextBox path=new TextBox();
    string mode="",profile="";
    bool busy,installed,verified,upgrade;
    int Px(float x){return (int)Math.Round(x*scale);}
    void Place(Control control,int x,int y,int w,int h,float size,bool bold,Color ink){
        control.SetBounds(Px(x),Px(y),Px(w),Px(h));
        control.Font=Fonts.Ui(size*scale,bold);
        control.ForeColor=ink;
        control.BackColor=Dark;
        var label=control as Label;
        if(label!=null){label.UseMnemonic=false;label.TextAlign=ContentAlignment.MiddleLeft;}
        Controls.Add(control);
    }
    void ActionButton(Button button,int x,int w,bool primary){
        Place(button,x,378,w,40,13,true,primary?Dark:Ink);
        button.FlatStyle=FlatStyle.Flat;button.FlatAppearance.BorderSize=0;
        button.BackColor=primary?Gold:Surface;
        global::Owner.Round(button,Px(18));
    }
    internal SetupWizard(string exe,string release,string destination,float dpi){
        cli=exe;version=release;root=destination;scale=dpi;
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        ShowInTaskbar=true;MinimizeBox=true;MaximizeBox=false;StartPosition=FormStartPosition.CenterScreen;
        Text="Keebzy Setup";Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor=Dark;DoubleBuffered=true;
        ClientSize=new Size(Px(604),Px(444));
        Place(phase,340,24,232,28,12,true,Gold);phase.TextAlign=ContentAlignment.MiddleRight;
        Place(heading,30,79,545,37,23,true,Ink);
        Place(body,31,119,542,64,14,false,Muted);
        for(int i=0;i<modes.Length;i++){
            var radio=modes[i];
            Place(radio,32+183*i,199,174,54,13,true,Ink);
            radio.Text=names[i];radio.Appearance=Appearance.Button;radio.TextAlign=ContentAlignment.MiddleCenter;
            radio.FlatStyle=FlatStyle.Flat;
            radio.FlatAppearance.BorderSize=0;radio.BackColor=Surface;
            radio.FlatAppearance.CheckedBackColor=Gold;
            global::Owner.Round(radio,Px(12));
            int index=i;
            radio.CheckedChanged+=(sender,args)=>{
                radio.ForeColor=radio.Checked?Dark:Ink;
                if(!radio.Checked)return;
                mode=values[index];profile=index==0?"standard":index==1?"custom":"advanced";
                status.Text=(index==1?"": "Chrome requires debugger access for explicit trusted actions. You choose sites after pairing. ")+
                    (index==0?"":"Windows allows app observation and reviewed input. ")+"Use Stop all or Esc to interrupt work.";
                next.Enabled=true;
            };
        }
        path.Multiline=true;path.ReadOnly=true;path.BorderStyle=BorderStyle.None;
        path.ScrollBars=ScrollBars.None;
        Place(path,45,203,514,55,13,false,Ink);path.BackColor=Surface;
        path.VisibleChanged+=(sender,args)=>Invalidate();path.TextChanged+=(sender,args)=>Invalidate();
        Place(status,32,274,540,86,13,false,Muted);
        ActionButton(secondary,32,172,false);ActionButton(next,390,182,true);
        next.Click+=async (sender,args)=>await Advance();
        secondary.Click+=async (sender,args)=>{
            if(!installed&&!upgrade){Close();return;}
            if(!installed){await Advance(true);return;}
            try{Clipboard.SetText(path.Text);status.Text=verified?"MCP entry copied. Add it to your client, then reconnect.":"Folder path copied. Paste it into Chrome’s Load unpacked dialog.";}
            catch{status.Text="Clipboard unavailable. Select the text above and copy it manually.";}
        };
        FormClosing+=(sender,args)=>{if(busy)args.Cancel=true;};
        upgrade=File.Exists(Path.Combine(root,"keebzy.json"));
        phase.Text="Setup   /   "+version;
        // Landing on a radio button can select it via keyboard focus on Windows.
        ActiveControl=secondary;
        heading.Text=upgrade?"Keebzy is already installed":"Where should agents work?";
        body.Text=upgrade?"Update your existing installation, or check its connection. Your mode, pairing, permissions and Stop state are preserved.":"Choose which tools to install for this Windows account. You’ll connect your agent after setup.";
        path.Visible=upgrade;path.Text=upgrade?root:"";
        foreach(var m in modes)m.Visible=!upgrade;
        next.Text=upgrade?"Upgrade":"Install Keebzy";next.Enabled=upgrade;
        secondary.Text=upgrade?"Check installation":"Cancel";
        status.Text=upgrade?"Close active MCP connections before upgrading. For a managed installation, use your deployment workflow.":"Choose a mode to see what it permits.";
    }
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);
        var g=e.Graphics;
        g.ScaleTransform(scale,scale);
        Brand.DrawOrb(g,31,21,34);
        Brand.Draw(g,74,22,32);
        if(path.Text.Length>0){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var block=Overlay.Shape(new RectangleF(32,191,540,79),12))
            using(var bg=new SolidBrush(Surface))g.FillPath(bg,block);
        }
        using(var line=new Pen(Color.FromArgb(40,53,76)))g.DrawLine(line,32,68,572,68);
    }
    Map Command(string command){
        var start=new ProcessStartInfo(cli,command+" --json"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        using(var child=Process.Start(start)){
            var error=child.StandardError.ReadToEndAsync();
            string output=child.StandardOutput.ReadToEnd();child.WaitForExit();
            if(child.ExitCode!=0&&(output.Length==0||!command.StartsWith("verify ",StringComparison.Ordinal)))
                throw new InvalidOperationException(error.Result.Trim());
            return new JavaScriptSerializer().Deserialize<Map>(output);
        }
    }
    string RootArg {get{return " --root \""+root+"\"";}}
    internal void Pair(){
        foreach(var m in modes)m.Visible=false;
        phase.Text="Connect   /   "+version;
        heading.Text=mode=="desktop"?"Check the Windows tools":"Pair your Chrome profile";
        body.Text=mode=="desktop"?"Verify the desktop helper, permissions and MCP tools before adding Keebzy to a client.":
            "In your chosen Chrome profile, open chrome://extensions. Enable Developer mode and select Load unpacked. Choose the folder below.";
        path.Visible=mode!="desktop";path.Text=mode=="desktop"?"":Path.Combine(root,"extension");
        secondary.Visible=mode!="desktop";secondary.Text="Copy folder path";
        next.Text="Verify installation";next.Enabled=true;
        status.Text=mode=="desktop"?"Windows checks run locally.":"Already loaded? Reload Keebzy. Open its toolbar popup, confirm the paired profile and choose Site access. Then verify the connection here.";
    }
    internal bool Check(Map report){
        var info=(Map)report["status"];
        if(!Equals(report["ok"],true)){
            var failed=((System.Collections.ArrayList)report["checks"]).Cast<Map>().First(c=>!Equals(c["ok"],true));
            status.Text="Check failed · "+failed["detail"];return false;
        }
        if(mode!="desktop"&&(!Equals(info["paired"],true)||!Equals(info["browser_connected"],true)||!Equals(info["extension_version"],version))){
            status.Text="Chrome hasn’t confirmed this version. Check the profile, reload Keebzy and verify again.";return false;
        }
        phase.Text="Verified   /   "+version;
        heading.Text="Connect your agent";
        body.Text="Add this MCP entry to your client, then reconnect. Only enable tools you want the agent to use.";
        path.Visible=true;path.Text=new JavaScriptSerializer().Serialize(report["mcp"]);
        secondary.Visible=true;secondary.Text="Copy MCP entry";next.Text="Finish";
        status.Text="Checks passed   ·   "+(mode=="desktop"?"Windows":mode=="both"?"Chrome paired + Windows":"Chrome paired")+"   ·   Control "+info["control"]+
            "\nStop all or Esc interrupts work. Resume only when you’re ready.";
        return true;
    }
    async Task Advance(bool checkOnly=false){
        if(busy||(!upgrade&&!installed&&mode==""))return;
        if(verified){Close();return;}
        busy=true;next.Enabled=secondary.Enabled=false;
        foreach(var m in modes)m.Enabled=false;
        try{
            if(!installed){
                status.Text="Checking this PC…";
                if(upgrade){
                    var current=await Task.Run(()=>Command("config"+RootArg));
                    if(!checkOnly&&(Equals(current["controller"],true)||Equals(current["profile"],"managed")))
                        throw new InvalidOperationException("This PC is managed. Upgrade through your controller deployment workflow.");
                    mode=(string)current["mode"];
                    if(!checkOnly){
                        status.Text="Updating Keebzy…";
                        await Task.Run(()=>Command("upgrade"+RootArg));
                    }
                }else{
                    var plan=await Task.Run(()=>Command("plan "+mode+" --profile "+profile));
                    if(!Equals(plan["installable"],true))throw new InvalidOperationException("Missing prerequisites. Check your Windows desktop and .NET Framework installation.");
                    status.Text="Installing Keebzy…";
                    await Task.Run(()=>Command("install "+mode+" --profile "+profile+RootArg));
                }
                if(!checkOnly){installed=true;Pair();}
                if(!checkOnly&&mode!="desktop")return;
            }
            status.Text="Checking your installation…";
            verified=Check(await Task.Run(()=>Command("verify"+RootArg)));
            if(verified)installed=true;
        }catch(Exception ex){status.Text=ex.GetBaseException().Message;}
        finally{
            busy=false;next.Enabled=secondary.Enabled=true;
            foreach(var m in modes)m.Enabled=true;
        }
    }
    internal static void Run(string cli,string version,float scale){
        string root=Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"),"Keebzy");
        var area=Screen.PrimaryScreen.WorkingArea;
        float fit=Math.Min((area.Width-24)/604f,(area.Height-55)/444f);
        using(var setup=new SetupWizard(cli,version,root,Math.Min(scale,fit))){
            Application.Run(setup);
            if(!setup.verified)Environment.ExitCode=2;
        }
    }
}
