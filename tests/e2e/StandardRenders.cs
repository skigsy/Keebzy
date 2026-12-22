// Renders the actual built helper off-screen. No owner input or live profile access.
using System;
using System.IO;
using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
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
            Require((bool)Field(overlay,"hidden"),"never-started controller should be tray-only");
            Call(overlay,"Restore");
            Save((Bitmap)Call(overlay,"Draw"),"idle"+suffix);
            for(int i=0;i<100;i++){
                var a=New("Overlay+Agent");
                Set(a,"label",new[]{"Claude","Codex","Orca","Gemini"}[i%4]+(i>3?" "+(i+1):""));
                Set(a,"route",i%4==1?"desktop":"browser");
                Set(a,"color",new[]{"orange","blue","green","purple","red","yellow","cyan","pink"}[i%8]);
                Set(a,"action",new[]{"Filling","Editing","Reading"}[i%3]);
                Set(a,"title",new[]{"Review the quarterly forecast","Reconcile the Solstice budget","Schedule a team meeting","Compare the latest supplier estimates"}[i%4]);
                Set(a,"busy",true);Set(a,"custom",true);Set(a,"paused",i==2);
                Set(a,"key",i.ToString("x64"));Set(a,"session",Guid.NewGuid().ToString());Set(a,"integration","T3 Code");
                crew.Add(a);
                if(!new[]{1,4,7,10,50,100}.Contains(crew.Count))continue;
                Call(overlay,"Assign");
                Require(crew.Cast<object>().Select(item=>((Color)Field(item,"ink")).ToArgb()).Distinct().Count()==crew.Count,"duplicate colors");
                Save((Bitmap)Call(overlay,"Draw"),"faces-"+crew.Count+suffix);
                if(crew.Count==1){
                    string title=(string)Field(a,"title");Set(a,"title","");
                    var titleOf=overlay.GetType().GetMethod("TitleOf",BindingFlags.Static|BindingFlags.NonPublic);
                    Require(Equals(titleOf.Invoke(null,new[]{a}),Field(a,"action")),"missing title failed to use safe activity");
                    Set(a,"title",title);
                    Set(overlay,"reduced",true);Call(overlay,"Finish","All done");
                    Save((Bitmap)Call(overlay,"Draw"),"complete"+suffix);
                    Require(((IList)Field(overlay,"hits")).Count==0,"completion retained hit regions");
                    Call(overlay,"Restore");Require((long)Field(overlay,"confirmAt")==-1,"new work failed to cancel dismissal");
                    Set(overlay,"reduced",false);
                }
                if(crew.Count==4){
                    Set(overlay,"selected",Field(crew[0],"session"));Set(overlay,"expanded",true);
                    Save((Bitmap)Call(overlay,"Draw"),"roster"+suffix);
                    string firstTitle=(string)Field(crew[0],"title");
                    Set(crew[0],"title","Check the revised quarterly forecast for all account owners and compare the three alternatives before the next scheduled operations meeting");
                    Set(overlay,"bottom",true);
                    Save((Bitmap)Call(overlay,"Draw"),"bottom"+suffix);
                    Set(overlay,"bottom",false);Set(crew[0],"title",firstTitle);
                    Call(overlay,"OpenMenu");Set(overlay,"focusIndex",1);
                    Save((Bitmap)Call(overlay,"Draw"),"menu"+suffix);
                    Set(overlay,"stopped",true);
                    Save((Bitmap)Call(overlay,"Draw"),"menu-stopped"+suffix);
                    Set(overlay,"stopped",false);Set(overlay,"context",false);
                    Set(overlay,"settings",true);Save((Bitmap)Call(overlay,"Draw"),"settings"+suffix);
                    foreach(var area in new[]{new Rectangle(-720,-180,720,510),new Rectangle(1920,110,1440,900)}){
                        foreach(bool bottom in new[]{true,false}){
                            Set(overlay,"bottom",bottom);Call(overlay,"Fit",area,(uint)(96*s));
                            using(var settings=(Bitmap)Call(overlay,"Draw")){
                                var anchor=(Point)Call(overlay,"Anchor",area,settings.Size,0d);
                                Require(area.Contains(new Rectangle(anchor,settings.Size)),"clipped display edge");
                                Require((bottom?anchor.Y+settings.Height==area.Bottom:anchor.Y==area.Top),"misaligned controller");
                            }
                        }
                    }
                    Set(overlay,"scale",s);Set(overlay,"availableWidth",1200f);Set(overlay,"availableHeight",760f);
                    Set(overlay,"settings",false);Set(overlay,"expanded",false);Set(overlay,"selected","");
                }
                var seen=new System.Collections.Generic.HashSet<object>();
                for(int turn=0;turn<crew.Count;turn++){
                    Set(overlay,"turn",turn);
                    var faces=(IList)Call(overlay,"Faces");
                    Require(faces.Count<=7,"overflow");
                    foreach(var face in faces)seen.Add(face);
                }
                Require(seen.Count==crew.Count,"unreachable face");
            }
            Set(crew[78],"pointer",true);
            var queue=Field(overlay,"queue");var items=(IList)Field(queue,"items");
            for(int i=0;i<10;i++){
                var r=New("Review");Set(r,"id",Guid.NewGuid().ToString("N"));Set(r,"snapshot","fixture");
                Set(r,"modeKey",Field(crew[i],"session"));Set(r,"modeIntegration","T3 Code");
                Set(r,"client",Field(crew[i],"label"));Set(r,"action","Delete skill");Set(r,"operation","delete");
                Set(r,"origin","example.test");Set(r,"destination","Demo profile");
                Set(r,"kind","delete");Set(r,"collection","Skills");
                Set(r,"items",Enumerable.Range(1,38).Select(n=>"Sample skill "+n).ToArray());
                Set(r,"remaining",38);items.Add(r);Set(crew[i],"review",r);
                if(i==0)Save((Bitmap)Call(overlay,"Draw"),"pending"+suffix);
            }
            Require(((IList)Call(overlay,"Faces")).Contains(crew[78]),"lost pointer");
            Save((Bitmap)Call(overlay,"Draw"),"pending-many"+suffix);
            Call(queue,"Open");Set(overlay,"reviewing",true);Set(overlay,"expanded",true);
            Save((Bitmap)Call(overlay,"Draw"),"queue"+suffix);
            Set(overlay,"review",Field(items[0],"id"));
            Save((Bitmap)Call(overlay,"Draw"),"review"+suffix);
            var heading=queue.GetType().GetMethod("Heading",BindingFlags.Static|BindingFlags.NonPublic);
            var choices=(IList)Field(queue,"hits");
            Func<string,bool> hasChoice=action=>choices.Cast<object>().Any(h=>
                Equals(h.GetType().GetProperty("Value").GetValue(h,null),action+":"+Field(items[0],"id")));
            Require(Equals(heading.Invoke(null,new[]{items[0]}),"Delete 38 skills?")&&hasChoice("all"),"missing named delete count");
            var message=items[1];
            Set(message,"action","Send");Set(message,"operation","send");Set(message,"collection","");
            Set(message,"items",new[]{"Budget.pdf","Overview.pdf"});Set(message,"remaining",1);
            Set(message,"task",true);Set(message,"destination","owner@example.test");
            Set(overlay,"review",Field(message,"id"));
            Save((Bitmap)Call(overlay,"Draw"),"review-message"+suffix);
            var actions=choices.Cast<object>().Select(h=>(string)h.GetType().GetProperty("Value").GetValue(h,null)).ToArray();
            Require(Equals(heading.Invoke(null,new[]{message}),"Send one message with 2 attachments?")&&
                actions.Contains("once:"+Field(message,"id"))&&!actions.Any(x=>x.StartsWith("all:")),"one message became a batch");
            Set(overlay,"review",Field(items[0],"id"));
            Set(overlay,"details",true);
            using(var bmp=(Bitmap)Call(overlay,"Draw"))Require((int)Field(queue,"MaxScroll")>0,"long list lost scroll");
            Set(overlay,"reviewScroll",Field(queue,"MaxScroll"));
            Save((Bitmap)Call(overlay,"Draw"),"review-scroll"+suffix);
            Set(overlay,"details",false);Set(overlay,"reviewScroll",0);Set(overlay,"availableWidth",430f);
            Save((Bitmap)Call(overlay,"Draw"),"review-narrow"+suffix);
            Require(((RectangleF)Field(overlay,"panel")).Top>((RectangleF)Field(overlay,"aside")).Bottom,"stacked review overlaps roster");
            Set(overlay,"availableWidth",1200f);
            Set(overlay,"reviewing",false);Set(overlay,"expanded",false);Set(overlay,"stopped",true);
            Save((Bitmap)Call(overlay,"Draw"),"stopped"+suffix);
            var hits=(System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<RectangleF,string>>)Field(overlay,"hits");
            Require(hits.Any(h=>h.Value=="resume"),"missing Resume");
            var pending=hits.First(h=>h.Value.StartsWith("review:"));
            Require(Equals(Call(overlay,"Hit",new Point((int)((pending.Key.X+11)*s),(int)((pending.Key.Y+11)*s))),pending.Value),"badge navigation");
            foreach(var a in crew)Set(a,"color","blue");
            Call(overlay,"Assign");
            Require(crew.Cast<object>().Select(item=>((Color)Field(item,"ink")).ToArgb()).Distinct().Count()==100,"duplicate custom hue");
            var colors=crew.Cast<object>().ToDictionary(item=>item,item=>Field(item,"ink"));
            var first=crew[0];crew.RemoveAt(0);crew.Add(first);
            Call(overlay,"Assign");
            Require(crew.Cast<object>().All(item=>Equals(colors[item],Field(item,"ink"))),"unstable color through reorder");
            Set(overlay,"availableWidth",430f);
            using(var narrow=(Bitmap)Call(overlay,"Draw"))Require(narrow.Width<=430*s,"narrow display clipped");
        }
        using(var marker=(Form)New("Marker")){
            Set(marker,"Agent","Review the quarterly forecast");Set(marker,"Ink",Color.FromArgb(92,161,255));
            Save((Bitmap)Call(marker,"Draw",s,.55f),"cursor"+suffix);
        }
        using(var setup=(Form)New("SetupWizard","invalid","0.5.2",Path.Combine(dir,"Keebzy"),s)){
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
                "{\"ok\":true,\"status\":{\"paired\":true,\"browser_connected\":false,\"control\":\"running\",\"extension_version\":\"0.5.2\"},\"mcp\":{\"command\":\"keebzy.exe\",\"args\":[\"mcp\"]}}");
            Require(!(bool)Call(setup,"Check",result),"offline reported as paired");
            var status=(Map)result["status"];status["browser_connected"]=true;status["extension_version"]="older";
            Require(!(bool)Call(setup,"Check",result),"stale extension reported as current");
            status["extension_version"]="0.5.2";
            Require((bool)Call(setup,"Check",result),"verification failed");Capture(setup,"verified"+suffix);
        }
    }
    static void Lifecycle(){
        // All state files are beneath the render harness. Never touch the install.
        string state=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"state");
        string control=Path.Combine(state,"control.json");
        Require(!Directory.Exists(control)&&!File.Exists(control),"Expected fresh fixture control state");
        using(var overlay=(Form)New("Overlay",false)){
            Call(overlay,"Restore");
            var crew=(IList)Field(overlay,"shown");
            var a=New("Overlay+Agent");Set(a,"session",Guid.NewGuid().ToString());crew.Add(a);
            Directory.CreateDirectory(control); // Force an atomic Stop write to fail.
            try{
                Call(overlay,"MenuAction","dismiss");
                Require(!(bool)Field(overlay,"hidden")&&(bool)Field(overlay,"stopFailed")&&(bool)Field(overlay,"context"),"failed Stop hid controls");
            }finally{Directory.Delete(control);}
            Call(overlay,"MenuAction","dismiss");
            Require((bool)Field(overlay,"hidden")&&(bool)Field(overlay,"stopped"),"close before verified Stop");
            string hold=File.ReadAllText(control);
            Require(hold.Contains("stopped"),"Stop missing from fixture");
            Call(overlay,"Poll");
            Require((bool)Field(overlay,"hidden"),"hidden Stop woke spontaneously");
            Call(overlay,"ShowRoster");
            Require(!(bool)Field(overlay,"hidden")&&(bool)Field(overlay,"stopped")&&File.ReadAllText(control)==hold,"tray restored without hold");
            Call(overlay,"MenuAction","dismiss");
            Require((bool)Field(overlay,"hidden")&&File.ReadAllText(control)==hold,"close released Stop");
            File.Delete(control);
        }
        Console.WriteLine("Verified failure and success of Stop & close, persistent hold, tray restore and close.");
    }
    sealed class Surface:Form {
        public Surface(Rectangle bounds){
            StartPosition=FormStartPosition.Manual;FormBorderStyle=FormBorderStyle.None;
            ShowInTaskbar=false;TopMost=true;BackColor=Color.FromArgb(19,27,49);Bounds=bounds;
        }
        protected override bool ShowWithoutActivation {get{return true;}}
        protected override CreateParams CreateParams {get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x80;return p;}}
    }
    [DllImport("user32.dll")]static extern IntPtr GetWindow(IntPtr handle,uint command);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern IntPtr WindowFromPoint(Point point);
    static bool Above(IntPtr higher,IntPtr lower){
        for(int i=0;i<1024&&lower!=IntPtr.Zero;i++){
            lower=GetWindow(lower,3);
            if(higher==lower)return true;
        }
        return false;
    }
    static void Layers(){
        var area=Screen.PrimaryScreen.WorkingArea;
        var frame=new Rectangle(area.Left+30,area.Bottom-195,290,160);
        var point=new Point(frame.X+65,frame.Y+62);
        IntPtr foreground=GetForegroundWindow();
        using(var surface=new Surface(frame))
        using(var dialog=new Surface(new Rectangle(point.X-30,point.Y-20,180,100)))
        using(var menu=new Surface(new Rectangle(point.X-20,point.Y-10,110,56)))
        using(var marker=(Form)New("Marker"))
        using(var overlay=(Form)New("Overlay",false)){
            surface.Show();
            using(var pill=(Bitmap)Call(overlay,"Draw"))Call(overlay,"PaintAt",pill,new Point(frame.Left+120,frame.Top),(byte)255);
            Set(marker,"Controller",overlay.Handle);
            Type rect=marker.GetType().GetMethod("PointAt",Flags).GetParameters()[0].ParameterType;
            object box=Activator.CreateInstance(rect,new object[]{point.X-5d,point.Y-5d,10d,10d});
            Call(marker,"PointAt",box,surface.Handle,false);
            Require(marker.Visible&&Above(overlay.Handle,marker.Handle)&&Above(marker.Handle,surface.Handle),"base layers");
            Require(WindowFromPoint(point)==surface.Handle,"marker intercepted input");
            dialog.Show(surface);Call(marker,"RefreshMarker");
            Require(marker.Visible&&Above(overlay.Handle,marker.Handle)&&Above(marker.Handle,dialog.Handle),
                "owned dialog layering (marker visible "+marker.Visible+", capsule above "+Above(overlay.Handle,marker.Handle)+", marker above "+Above(marker.Handle,dialog.Handle)+", dialog hit "+(WindowFromPoint(point)==dialog.Handle)+")");
            menu.Show(dialog);Call(marker,"RefreshMarker");
            Require(marker.Visible&&Above(overlay.Handle,marker.Handle)&&Above(marker.Handle,menu.Handle),"nested popup layering");
            Require(WindowFromPoint(point)==menu.Handle,"popup hit testing");
            Call(marker,"PointAt",box,surface.Handle,true);
            Require(!marker.Visible,"click attributed to covering popup");
            menu.Hide();dialog.Hide();Call(marker,"PointAt",box,surface.Handle,false);
            int before=marker.Left;surface.Left+=14;Call(marker,"RefreshMarker");
            Require(marker.Visible&&marker.Left==before+14,"window motion left marker behind");
            Require(GetForegroundWindow()==foreground,"fixture stole focus");
        }
        Console.WriteLine("Native layers passed over a non-activating window, owned dialog and nested popup. Click-through, covered click suppression, movement and foreground preserved.");
    }
    static void ExerciseDesktopSetup(string exe){
        string root=Path.Combine(dir,"Setup fixture");
        Require(!Directory.Exists(root),"Fixture path must be empty");
        foreach(bool upgrade in new[]{false,true}){
            using(var setup=(Form)New("SetupWizard",exe,"0.5.2",root,1f)){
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
        using(var setup=(Form)New("SetupWizard",exe,"0.5.2",root,1f)){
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
        Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"state"));
        string fixture=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"keebzy.json");
        using(var f=new FileStream(fixture,FileMode.CreateNew))
        using(var writer=new StreamWriter(f))writer.Write("{\"mode\":\"both\",\"yield_to\":\"auto\"}");
        try{Lifecycle();foreach(float s in new[]{1f,1.25f,1.5f,2f})Draw(s);}
        finally{File.Delete(fixture);}
        if(args.Contains("--layers"))Layers();
        if(args.Length>2&&args[2]!="--layers")ExerciseDesktopSetup(Path.GetFullPath(args[2]));
        Console.WriteLine("Standard desktop and installer rendered at 100, 125, 150 and 200 percent. Assertions passed.");
    }
}
