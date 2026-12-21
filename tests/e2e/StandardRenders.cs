// Renders the actual built helper off-screen. No owner input or live profile access.
using System;
using System.IO;
using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

static class StandardRenders {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    static Assembly app;
    static string dir;
    static object New(string type,params object[] args){
        return Activator.CreateInstance(app.GetType(type,true),Flags,null,args,null);
    }
    static object Call(object target,string name,params object[] args){
        return target.GetType().GetMethod(name,Flags).Invoke(target,args);
    }
    static object Field(object o,string field){return o.GetType().GetField(field,Flags).GetValue(o);}
    static void Set(object o,string field,object val){o.GetType().GetField(field,Flags).SetValue(o,val);}
    static void Require(bool pass,string reason){if(!pass)throw new Exception(reason);}
    static void Save(Bitmap image,string file){
        using(image)image.Save(Path.Combine(dir,file+".png"),ImageFormat.Png);
    }
    static void Capture(Form c,string file){
        // Draw WinForms children individually. An invisible form deliberately skips
        // child windows in WM_PRINT. Never show, focus or capture a live window.
        c.FormBorderStyle=FormBorderStyle.None;
        var bitmap=new Bitmap(c.Width,c.Height);
        c.DrawToBitmap(bitmap,new Rectangle(0,0,c.Width,c.Height));
        using(var g=Graphics.FromImage(bitmap)){
            foreach(Control child in c.Controls){
                if(!(bool)typeof(Control).GetMethod("GetState",Flags).Invoke(child,new object[]{2}))continue;
                using(var surface=new Bitmap(child.Width,child.Height)){
                    child.DrawToBitmap(surface,child.ClientRectangle);
                    var state=g.Save();
                    g.TranslateTransform(child.Left,child.Top);
                    if(child.Region!=null){
                        using(var back=new SolidBrush(c.BackColor))g.FillRectangle(back,0,0,child.Width,child.Height);
                        g.SetClip(child.Region,System.Drawing.Drawing2D.CombineMode.Replace);
                    }
                    g.DrawImageUnscaled(surface,0,0);
                    g.Restore(state);
                }
            }
        }
        Save(bitmap,file);
    }
    static void Draw(float s){
        string suffix="-"+(int)(s*100);
        using(var overlay=(Form)New("Overlay",false)){
            Set(overlay,"scale",s);
            var crew=(IList)Field(overlay,"shown");
            for(int i=0;i<3;i++){
                var a=New("Overlay+Agent");
                Set(a,"label",new[]{"Claude","Codex","Orca"}[i]);
                Set(a,"route",i==1?"desktop":"browser");
                Set(a,"color",new[]{"orange","blue","green"}[i]);
                Set(a,"action",new[]{"Filling","Editing","Reading"}[i]);
                Set(a,"target",new[]{"New project","Solstice budget.xlsx","Schedule"}[i]);
                Set(a,"busy",true);Set(a,"custom",true);
                Set(a,"key",new string((char)('a'+i),64));crew.Add(a);
            }
            using(var settings=(Form)New("Overlay+Settings",overlay,s))Capture(settings,"settings"+suffix);
            Set(overlay,"expanded",true);
            Set(overlay,"picker",new string('b',64));
            Save((Bitmap)Call(overlay,"Draw"),"roster"+suffix);
            Set(overlay,"expanded",false);Set(overlay,"stopped",true);
            Save((Bitmap)Call(overlay,"Draw"),"stopped"+suffix);
        }
        using(var marker=(Form)New("Marker")){
            Set(marker,"Agent","Codex");Set(marker,"Ink",Color.FromArgb(92,161,255));
            Save((Bitmap)Call(marker,"Draw",s,.55f),"cursor"+suffix);
        }
        using(var approval=(Form)New("Owner",new object[]{null})){
            ((Label)Field(approval,"title")).Text="Allow action?  ·  Codex";
            ((Label)Field(approval,"countdown")).Text="Expires in 45s";
            var detail=(Label)Field(approval,"detail");
            detail.Text="Replace text (21 characters) in Sheet Editor · Edit Quarterly travel estimate\nSolstice budget.xlsx  ·  Operations, research and planning  ·  December forecast";
            Call(approval,"LayoutAtScale",true,new Rectangle(0,0,2560,1440),s,false);
            Require(detail.GetPreferredSize(new Size(detail.Width,0)).Height<=detail.Height,"approval cropped");
            Capture(approval,"review"+suffix);
            detail.Text=String.Join("\n",Enumerable.Repeat("Long description",100));
            try{Call(approval,"LayoutAtScale",true,new Rectangle(0,0,2560,1440),s,false);throw new Exception("hidden destination allowed");}
            catch(TargetInvocationException e){Require(e.InnerException.Message=="approval_details_too_large","unexpected approval error");}
        }
        using(var setup=(Form)New("SetupWizard","invalid","0.5.0",Path.Combine(dir,"Keebzy"),s)){
            var next=(Button)Field(setup,"next");
            Require(!next.Enabled,"implicit mode");
            var modes=(RadioButton[])Field(setup,"modes");
            Require(!modes.Any(r=>r.Checked),"unexpected selection");
            Capture(setup,"choose"+suffix);
            modes[2].Checked=true;
            Require(next.Enabled&&Equals(Field(setup,"mode"),"both"),"mode selection");
            Capture(setup,"setup"+suffix);
            Call(setup,"Pair");
            ((TextBox)Field(setup,"path")).Text=@"C:\Users\Example\AppData\Local\Keebzy\extension";
            Capture(setup,"pair"+suffix);
            var result=new JavaScriptSerializer().Deserialize<Map>(
                "{\"ok\":true,\"status\":{\"paired\":true,\"browser_connected\":false,\"control\":\"running\",\"extension_version\":\"0.5.0\"},\"mcp\":{\"command\":\"keebzy.exe\",\"args\":[\"mcp\"]}}");
            Require(!(bool)Call(setup,"Check",result),"offline reported as paired");
            var status=(Map)result["status"];status["browser_connected"]=true;status["extension_version"]="older";
            Require(!(bool)Call(setup,"Check",result),"stale extension reported as current");
            status["extension_version"]="0.5.0";
            Require((bool)Call(setup,"Check",result),"verification failed");Capture(setup,"verified"+suffix);
        }
    }
    static void ExerciseDesktopSetup(string exe){
        string root=Path.Combine(dir,"Setup fixture");
        Require(!Directory.Exists(root),"Fixture path must be empty");
        foreach(bool upgrade in new[]{false,true}){
            using(var setup=(Form)New("SetupWizard",exe,"0.5.0",root,1f)){
                Require(Equals(Field(setup,"upgrade"),upgrade),"Incorrect setup state");
                if(!upgrade)((RadioButton[])Field(setup,"modes"))[1].Checked=true;
                var task=(Task)Call(setup,"Advance",false);
                var watch=System.Diagnostics.Stopwatch.StartNew();
                while(!task.IsCompleted){
                    if(watch.Elapsed.TotalSeconds>90)throw new TimeoutException("Setup did not finish");
                    Application.DoEvents();System.Threading.Thread.Sleep(5);
                }
                task.GetAwaiter().GetResult();
                Require(Equals(Field(setup,"verified"),true),((Label)Field(setup,"status")).Text);
                Require(!Directory.Exists(Path.Combine(root,"extension")),"Desktop setup widened mode");
            }
        }
        using(var setup=(Form)New("SetupWizard",exe,"0.5.0",root,1f)){
            Call(setup,"Command","remove --root \""+root+"\"");
            Require(!File.Exists(Path.Combine(root,"keebzy.exe")),"Test installation not removed");
        }
        Console.WriteLine("Wizard desktop install, verify, upgrade, re-verify and CLI removal passed.");
    }
    [STAThread] static void Main(string[] args){
        Application.EnableVisualStyles();
        app=Assembly.LoadFile(Path.GetFullPath(args[0]));
        dir=Path.GetFullPath(args[1]);Directory.CreateDirectory(dir);
        // Settings reads the helper's own folder. The render harness runs in a fresh output directory.
        string fixture=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"keebzy.json");
        using(var f=new FileStream(fixture,FileMode.CreateNew))
        using(var writer=new StreamWriter(f))writer.Write("{\"mode\":\"both\",\"yield_to\":\"auto\"}");
        try{foreach(float s in new[]{1f,1.25f,1.5f,2f})Draw(s);}
        finally{File.Delete(fixture);}
        if(args.Length>2)ExerciseDesktopSetup(Path.GetFullPath(args[2]));
        Console.WriteLine("Standard desktop and installer rendered at 100, 125, 150 and 200 percent. Assertions passed.");
    }
}
