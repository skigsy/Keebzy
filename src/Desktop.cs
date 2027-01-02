// One shared controller, with a hidden UIA worker per conversation.
// The Rust parent owns each worker. Plain-text clipboard writes never grant permission to paste.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;
using Map = System.Collections.Generic.Dictionary<string,object>;

// Raster of the same Prism artwork used by the extension.
static class Brand {
    static Bitmap orb;
    internal static void DrawOrb(Graphics g,float x,float y,float size){
        if(orb==null){
            using(var stream=typeof(Brand).Assembly.GetManifestResourceStream("KeebzyOrb.png"))
            using(var image=new Bitmap(stream))orb=new Bitmap(image);
        }
        var state=g.Save();
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
        g.DrawImage(orb,x,y,size,size);
        g.Restore(state);
    }
    static Bitmap wordmark;
    internal static Bitmap Wordmark(){
        if(wordmark==null){
            try{
                using(var stream=typeof(Brand).Assembly.GetManifestResourceStream("KeebzyWordmark.png")){
                    if(stream!=null)using(var image=new Bitmap(stream))wordmark=new Bitmap(image);
                }
            }catch{wordmark=null;}
        }
        return wordmark;
    }
    internal static void Draw(Graphics g,float x,float y,float height){
        var mark=Wordmark();
        var oldSmoothing=g.SmoothingMode;var oldInterpolation=g.InterpolationMode;var oldPixel=g.PixelOffsetMode;
        try{
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            if(mark!=null){
                float width=height*mark.Width/mark.Height;
                var destination=new Rectangle((int)Math.Round(x),(int)Math.Round(y),(int)Math.Ceiling(width),(int)Math.Ceiling(height));
                using(var attrs=new ImageAttributes()){
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(mark,destination,0,0,mark.Width,mark.Height,GraphicsUnit.Pixel,attrs);
                }
            }else{
                using(var font=Fonts.Ui(height*.62f,true))
                using(var brush=new SolidBrush(Color.FromArgb(240,209,159)))
                    g.DrawString("keebzy",font,brush,x,y);
            }
        }finally{
            g.SmoothingMode=oldSmoothing;g.InterpolationMode=oldInterpolation;g.PixelOffsetMode=oldPixel;
        }
    }
}

// WinForms normally rasterizes GDI text without antialiasing on off-screen
// surfaces. Preserve native focus, accessibility, mnemonics and hit testing.
sealed class UiLabel : Label {
    public UiLabel(){UseCompatibleTextRendering=true;}
    protected override void OnPaint(PaintEventArgs e){
        e.Graphics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        base.OnPaint(e);
    }
}
sealed class UiButton : Button {
    public UiButton(){UseCompatibleTextRendering=true;}
    // The square default border protrudes past rounded corners. Keep a
    // continuous inset ring when the user navigates with the keyboard.
    public override void NotifyDefault(bool value){base.NotifyDefault(false);}
    protected override bool ShowFocusCues {get{return false;}}
    protected override void OnPaint(PaintEventArgs e){
        e.Graphics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        base.OnPaint(e);
        if(Focused&&base.ShowFocusCues){
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using(var border=Overlay.Shape(new RectangleF(3,3,Width-6,Height-6),Height/2-3))
            using(var pen=new Pen(ForeColor,1.5f))e.Graphics.DrawPath(pen,border);
        }
    }
}
sealed class UiChoice : RadioButton {
    public UiChoice(){UseCompatibleTextRendering=true;}
    protected override void OnPaint(PaintEventArgs e){
        e.Graphics.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        base.OnPaint(e);
    }
}

class Owner : Form {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll", EntryPoint="SetProcessDpiAwarenessContext")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    static readonly string state=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"state");
    static readonly string control=Path.Combine(state,"control.json"),modes=Path.Combine(state,"modes.json");
    readonly System.Windows.Forms.Timer pulse=new System.Windows.Forms.Timer{Interval=100};
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly Marker marker=new Marker();
    readonly Mutex frameSeat=new Mutex(false,@"Local\Keebzy.Glow");
    DesktopFrame frame;
    long hideAt,shownEpoch;
    volatile bool active;
    string session,integration,client,testDecision;
    bool input;
    ModePolicy policy;
    internal string Mode {get{return policy!=null?policy.mode:"passenger";}}
    string grant="",grantId="";
    long grantEpoch;
    void KeepFrame(){
        if(frame!=null&&!frame.Current())DropFrame();
        if(frame!=null)return;
        try{if(!frameSeat.WaitOne(0))return;}catch(AbandonedMutexException){}
        try{frame=new DesktopFrame();frame.Show(255);}
        catch{DropFrame();throw;}
    }
    void DropFrame(){
        if(frame==null)return;
        frame.Dispose();frame=null;frameSeat.ReleaseMutex();
    }
    internal static void Round(Control c,int r){
        using(var path=new GraphicsPath()){
            int d=Math.Max(2,r*2),w=c.Width,h=c.Height;
            path.AddArc(0,0,d,d,180,90);path.AddArc(w-d,0,d,d,270,90);
            path.AddArc(w-d,h-d,d,d,0,90);path.AddArc(0,h-d,d,d,90,90);path.CloseFigure();
            var old=c.Region;c.Region=new Region(path);if(old!=null)old.Dispose();
        }
    }
    // This hidden form marshals rendering only. One persistent overlay owns
    // every visible control, including simultaneous browser and Windows reviews.
    public Owner(string testMode){
        testDecision=testMode;ShowInTaskbar=false;
        pulse.Tick+=(s,e)=>{
            try{
                Guard(shownEpoch);
                if(!active&&clock.ElapsedMilliseconds>=hideAt){DropFrame();pulse.Stop();}
                else KeepFrame();
            }catch{marker.Hide();DropFrame();pulse.Stop();}
        };
    }
    public static void Guard(long epoch){
        if(!File.Exists(control)){if(epoch==0)return;throw new Exception("stopped");}
        Map v;
        using(var stream=new FileStream(control,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
        using(var reader=new StreamReader(stream))
            v=new JavaScriptSerializer().Deserialize<Map>(reader.ReadToEnd());
        if((string)v["state"]!="running"||Convert.ToInt64(v["changed_ms"])!=epoch)throw new Exception("stopped");
    }
    static string Field(Map map,string key){
        object value;return map.TryGetValue(key,out value)?value as string:null;
    }
    string ReviewFile(string id,string suffix){return Path.Combine(state,"reviews",id+suffix);}
    void RemoveReview(string id){
        if(String.IsNullOrEmpty(id))return;
        foreach(var suffix in new[]{".json",".decision"})try{File.Delete(ReviewFile(id,suffix));}catch{}
    }
    void ClearGrant(){RemoveReview(grantId);grantId=grant="";}
    void Begin(Map request,string op,long epoch){
        string next=Field(request,"modeKey");
        Guid id;
        if(!Guid.TryParseExact(next,"D",out id)&&!Guid.TryParseExact(next,"N",out id))throw new Exception("missing_session_identity");
        string source=Field(request,"modeIntegration")??"";
        if(next!=session||epoch!=grantEpoch||integration!=source)ClearGrant();
        session=next;integration=source;client=(string)request["client"];
        var previous=policy;
        policy=ModePolicy.Read(modes,session,integration);
        // A change to another lane also rotates the document revision.
        if(previous!=null&&(previous.mode!=policy.mode||previous.source!=policy.source))ClearGrant();
        input=op!="list_windows"&&op!="get_window_state"&&op!="screenshot";
        if(input&&(Field(request,"mode")!=policy.mode||Field(request,"modeSource")!=policy.source))
            throw new Exception("mode_changed: observe the target again");
        Check(epoch);
    }
    public void Pointer(){
        Overlay.Write(Path.Combine(state,"pointer.json"),new JavaScriptSerializer().Serialize(new{
            session=session,until=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()+350}));
    }
    public void Check(long epoch){
        Guard(epoch);
        if(File.Exists(Path.Combine(state,"ended",session))||File.Exists(Path.Combine(state,"paused",session)))throw new Exception("stopped");
        if(!input)return;
        var current=ModePolicy.Read(modes,session,integration);
        if(!current.valid||current.mode=="passenger")throw new Exception("passenger_read_only: inspect existing windows and controls; no input sent");
        if(current.mode!=policy.mode||current.source!=policy.source)throw new Exception("mode_changed: observe the target again");
        if(grantId!=""&&(File.Exists(ReviewFile(grantId,".decision"))||!File.Exists(ReviewFile(grantId,".json")))){
            ClearGrant();throw new Exception("permission_revoked");
        }
        try{
            string status=Path.Combine(state,"overlay.json"),body;
            try{body=Overlay.Read(status);}
            catch(IOException){Thread.Sleep(10);body=Overlay.Read(status);}
            var report=new JavaScriptSerializer().Deserialize<Map>(body);
            var hwnd=new IntPtr(Convert.ToInt64(report["hwnd"]));int pid;
            long elapsed=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()-Convert.ToInt64(report["heartbeat_ms"]);
            if(!Overlay.DefaultDesktop()||!Equals(report["visible"],true)||!IsWindowVisible(hwnd)||elapsed<0||elapsed>4000||
               GetWindowThreadProcessId(hwnd,out pid)==0||Convert.ToInt32(report["pid"])!=pid)throw new InvalidDataException();
            marker.Controller=hwnd;
            object values,ink;
            if(report.TryGetValue("colors",out values)&&values is Map&&((Map)values).TryGetValue(session,out ink))
                marker.Ink=Drift.Swatch(Convert.ToInt32(ink));
        }catch{throw new Exception("owner_surface_unavailable: restore Keebzy before new input");}
        Guard(epoch);
    }
    public bool Review(string what,long epoch,System.Windows.Rect bounds,IntPtr window,Action checkWindow,bool consequential,string binding=null){
        checkWindow();Check(epoch);
        Invoke((Action)(()=>marker.PointAt(bounds,window)));
        string scope=window.ToInt64().ToString()+"|"+binding+"|"+what;
        bool repeatable=!String.IsNullOrEmpty(binding);
        if(grant!=""&&grant!=scope)ClearGrant();
        if(policy.mode=="autopilot"||!consequential)return true;
        if(repeatable&&grant==scope&&grantEpoch==epoch&&grantId!=""&&File.Exists(ReviewFile(grantId,".json")))return true;
        string id=Guid.NewGuid().ToString("N");
        string path=ReviewFile(id,".json"),answer=ReviewFile(id,".decision");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var json=new JavaScriptSerializer();
        var review=new Review{id=id,modeKey=session,modeIntegration=integration,client=client,
            kind="desktop",action="Windows action",destination=what,task=repeatable,helperPid=Process.GetCurrentProcess().Id};
        long opened=clock.ElapsedMilliseconds,notify=opened+3000;
        bool retained=false;
        try{
            Overlay.Write(path,json.Serialize(review));
            for(;;){
                Check(epoch);checkWindow();
                long now=clock.ElapsedMilliseconds;
                if(now>=notify){Console.WriteLine("{\"reviewPending\":true}");notify=now+3000;}
                string choice=File.Exists(answer)?Overlay.Read(answer):null;
#if KEEBZY_FIXTURE
                if(testDecision!=null&&now-opened>=180)choice=testDecision=="lease"&&repeatable?"all":testDecision=="deny"?"deny":"once";
#endif
                if(choice==null){Thread.Sleep(60);continue;}
                Check(epoch);checkWindow();
                if(choice=="all"&&repeatable){
                    ClearGrant();
                    review.granted=true;
                    File.Delete(answer);
                    Overlay.Write(path,json.Serialize(review));
                    grantId=id;grantEpoch=epoch;grant=scope;retained=true;
                    return true;
                }
                return choice=="once";
            }
        }finally{if(!retained)RemoveReview(id);}
    }
    public void Flash(System.Windows.Rect bounds,IntPtr window){
        try{BeginInvoke((Action)(()=>{
            try{Guard(shownEpoch);marker.PointAt(bounds,window,true);}catch{marker.Hide();}
        }));}catch{}
    }
    readonly BlockingCollection<string> lines=new BlockingCollection<string>(2);
    void Worker(){
        var json=new JavaScriptSerializer();
        var driver=new DesktopDriver(this);
        foreach(var line in lines.GetConsumingEnumerable()){
            object result;
            try{
                var q=json.Deserialize<Map>(line);
                driver.SetProtected(q.ContainsKey("protected")?q["protected"]:null);
                var epoch=Convert.ToInt64(q["epoch"]);Guard(epoch);
                string op=(string)q["op"];
                Begin(q,op,epoch);
                Invoke((Action)(()=>{
                    active=true;shownEpoch=epoch;pulse.Start();KeepFrame();
                    // Keep policy and colors bound to the original client.
                    string title=Field(q,"title");
                    marker.Agent=String.IsNullOrWhiteSpace(title)?client:title;
                    marker.Ink=Overlay.AgentInk(Field(q,"color"));
                }));
                Check(epoch);
                result=driver.Run(op,(Map)q["args"],epoch);
            }catch(Exception ex){
                var err=ex.GetBaseException();
                string message=err.Message;
                if(err is UnauthorizedAccessException)message="access_denied";
                else if(String.IsNullOrEmpty(message))message="window_unavailable";
                result=new {error=message};
            }
            Invoke((Action)(()=>{
                active=false;hideAt=clock.ElapsedMilliseconds+1200;
                marker.EndReview();
            }));
            Console.WriteLine(json.Serialize(result));Console.Out.Flush();
        }
    }
    [STAThread] static void Main(string[] args){
        try{SetProcessDpiAwarenessContext(new IntPtr(-4));}catch{try{SetProcessDPIAware();}catch{}}
        Application.EnableVisualStyles();
        if(args.Length==2&&args[0]=="--overlay"){Overlay.Run(args[1]);return;}
        string testMode=null;
#if KEEBZY_FIXTURE
        foreach(string arg in args){
            if(arg=="--test-auto-approve")testMode="approve";
            else if(arg=="--test-auto-lease")testMode="lease";
            else if(arg=="--test-auto-deny")testMode="deny";
        }
#endif
        // A WinExe has pipes but no console code page.
        var utf8=new UTF8Encoding(false);
        Console.SetIn(new StreamReader(Console.OpenStandardInput(),utf8));
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),utf8){AutoFlush=true});
        var ui=new Owner(testMode);var handle=ui.Handle;
        var worker=new Thread(ui.Worker){IsBackground=true};worker.SetApartmentState(ApartmentState.MTA);worker.Start();
        new Thread(()=>{string line;while((line=Console.ReadLine())!=null)ui.lines.Add(line);Environment.Exit(0);}){IsBackground=true}.Start();
        Application.Run();
    }
}

// Keep the marker out of hit testing. Never point through an overlapping window.
sealed class Marker : PresenceWindow {
    [DllImport("user32.dll")]static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr h,int flags);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out NativeBounds bounds);
    [DllImport("user32.dll")]static extern IntPtr GetWindow(IntPtr h,uint command);
    static bool OwnedBy(IntPtr top,IntPtr target){
        for(int i=0;i<32&&top!=IntPtr.Zero;i++){
            if(top==target)return true;
            top=GetWindow(top,4); // GW_OWNER
        }
        return false;
    }
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [StructLayout(LayoutKind.Sequential)]struct NativeBounds {public int left,top,right,bottom;}
    NativeBounds prior;
    [DllImport("user32.dll")]static extern uint GetDpiForWindow(IntPtr window);
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer pulse=new System.Windows.Forms.Timer{Interval=32};
    IntPtr target;
    Point point;
    float scale=1;
    long start=-1;
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int width,int height,uint flags);
    internal IntPtr Controller;
    internal string Agent="Agent";
    internal void EndReview(){if(start<0)Hide();}
    internal Color Ink=Color.Gold;
    public Marker(){
        Text="Keebzy";
        pulse.Tick+=(s,e)=>RefreshMarker();
    }
    public void PointAt(System.Windows.Rect r,IntPtr window,bool clicked=false){
        pulse.Stop();Hide();
        if(r.IsEmpty||r.Width<2||r.Height<2||File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"state","hide-cursors")))return;
        point=new Point((int)(r.Left+r.Width/2),(int)(r.Top+r.Height/2));
        target=window;
        if(!GetWindowRect(target,out prior))return;
        uint dpi=GetDpiForWindow(window);scale=dpi>=96&&dpi<=768?dpi/96f:1f;
        start=clicked?clock.ElapsedMilliseconds:-1;
        RefreshMarker();
        if(Visible)pulse.Start();
    }
    void RefreshMarker(){
        long age=clock.ElapsedMilliseconds-start;
        NativeBounds bounds;
        if(!GetWindowRect(target,out bounds)||bounds.right-bounds.left!=prior.right-prior.left||
           bounds.bottom-bounds.top!=prior.bottom-prior.top){pulse.Stop();Hide();return;}
        bool moved=bounds.left!=prior.left||bounds.top!=prior.top;
        point.Offset(bounds.left-prior.left,bounds.top-prior.top);prior=bounds;
        IntPtr top=GetAncestor(WindowFromPoint(point),2);
        // Keep a neutral marker above an owned dialog/menu. A click pulse is
        // stricter: never attribute a background action to a covering window.
        int a,b;
        bool owned=OwnedBy(top,target)&&
            GetWindowThreadProcessId(top,out a)!=0&&GetWindowThreadProcessId(target,out b)!=0&&a==b;
        if((start>=0&&(age>320||top!=target||moved))||!owned){pulse.Stop();Hide();return;}
        if(Visible&&start<0&&!moved){
            SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,0x13);
            if(Controller!=IntPtr.Zero)SetWindowPos(Controller,new IntPtr(-1),0,0,0,0,0x13);
            return;
        }
        bool motion=Overlay.Motion;
        using(var bmp=Draw(scale,start<0?-1:motion?age/320f:.5f))
            PaintAt(bmp,new Point(point.X-(int)(23*scale),point.Y-(int)(23*scale)));
        if(Controller!=IntPtr.Zero)SetWindowPos(Controller,new IntPtr(-1),0,0,0,0,0x13);
    }
    internal Bitmap Draw(float s,float click){
        var bmp=new Bitmap((int)(255*s),(int)(88*s),PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(bmp))
        using(var font=Fonts.Ui(12,true))
        using(var fill=new SolidBrush(Ink)){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.ScaleTransform(s,s);
            if(click>=0){
                float radius=6+15*click;
                using(var ring=new Pen(Color.FromArgb((int)(236*(1-click)),Ink),2.5f))
                    g.DrawEllipse(ring,23-radius,23-radius,2*radius,2*radius);
            }
            float width=Math.Min(198,g.MeasureString(Agent,font).Width+18);
            var badge=new RectangleF(47,49,width,25);
            using(var path=Overlay.Shape(badge,12.5f)){
                using(var shadow=new Pen(Color.FromArgb(38,Ink),5))g.DrawPath(shadow,path);
                g.FillPath(fill,path);
            }
            using(var text=new SolidBrush(Color.FromArgb(9,14,26)))
            using(var format=new StringFormat(StringFormatFlags.NoWrap){LineAlignment=StringAlignment.Center,Alignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter})
                g.DrawString(Agent,font,text,badge,format);
            g.TranslateTransform(22,22);g.ScaleTransform(1.32f,1.32f);
            using(var arrow=ArrowShape())
            using(var outline=new Pen(Color.White,1.35f){LineJoin=LineJoin.Round}){
                for(int i=6;i>0;i--)using(var halo=new Pen(Color.FromArgb(22,Ink),i*2)){
                    halo.LineJoin=LineJoin.Round;g.DrawPath(halo,arrow);
                }
                g.FillPath(fill,arrow);g.DrawPath(outline,arrow);
            }
        }
        return bmp;
    }
    protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);if(!Visible&&pulse!=null)pulse.Stop();}
    static GraphicsPath ArrowShape(){
        var p=new GraphicsPath();
        p.AddBezier(new PointF(0.82f,3.58f),new PointF(0.3f,1.28f),new PointF(1.53f,0.42f),new PointF(3.52f,1.69f));
        p.AddBezier(new PointF(3.52f,1.69f),new PointF(8.16f,4.3f),new PointF(12.8f,6.91f),new PointF(17.04f,9.31f));
        p.AddBezier(new PointF(17.04f,9.31f),new PointF(18.87f,10.35f),new PointF(18.75f,12.63f),new PointF(16.71f,13.2f));
        p.AddBezier(new PointF(16.71f,13.2f),new PointF(14.19f,13.87f),new PointF(11.85f,13.68f),new PointF(10.54f,14.59f));
        p.AddBezier(new PointF(10.54f,14.59f),new PointF(9.23f,15.51f),new PointF(8.62f,17.77f),new PointF(7.13f,19.92f));
        p.AddBezier(new PointF(7.13f,19.92f),new PointF(5.89f,21.64f),new PointF(3.71f,20.96f),new PointF(3.36f,18.89f));
        p.AddBezier(new PointF(3.36f,18.89f),new PointF(2.56f,14.08f),new PointF(1.69f,8.83f),new PointF(0.82f,3.58f));
        p.CloseFigure();
        return p;
    }
}

sealed class DesktopDriver {
    readonly Owner owner;
    public DesktopDriver(Owner owner){this.owner=owner;}
    delegate bool Visitor(IntPtr window,IntPtr data);
    [DllImport("user32.dll")]static extern bool EnumWindows(Visitor visit,IntPtr data);
    [DllImport("user32.dll")]static extern bool EnumChildWindows(IntPtr parent,Visitor visit,IntPtr data);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll")]static extern int GetWindowLong(IntPtr window,int index);
    [DllImport("user32.dll")]static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wParam,IntPtr lParam,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wParam,string lParam,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")]static extern bool ShowWindow(IntPtr window,int command);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr window,out RECT rect);
    [DllImport("user32.dll")]static extern int GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr window,StringBuilder title,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr window,StringBuilder name,int count);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr h,int flags);
    [DllImport("kernel32.dll")]static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder path,ref int length);
    [DllImport("kernel32.dll")]static extern bool GetProcessTimes(IntPtr process,out long created,out long exited,out long kernel,out long user);
    [DllImport("user32.dll")]static extern bool PrintWindow(IntPtr window,IntPtr dc,uint flags);
    [DllImport("advapi32.dll")]static extern bool OpenProcessToken(IntPtr h,int access,out IntPtr token);
    [DllImport("advapi32.dll")]static extern bool GetTokenInformation(IntPtr token,int kind,out int data,int size,out int read);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr h);
    [StructLayout(LayoutKind.Sequential)]struct Mouse{public int x,y,data,flags,time;public UIntPtr extra;}
    [StructLayout(LayoutKind.Sequential)]struct Input{public int type;public Mouse mouse;}
    [DllImport("user32.dll")]static extern uint SendInput(uint n,Input[] input,int size);
    [StructLayout(LayoutKind.Sequential)]struct RECT{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Explicit,Size=40)]struct KeyInput{
        [FieldOffset(0)]public int type;[FieldOffset(8)]public ushort wVk;[FieldOffset(10)]public ushort wScan;
        [FieldOffset(12)]public uint dwFlags;[FieldOffset(16)]public uint time;[FieldOffset(24)]public UIntPtr extra;
    }
    [DllImport("user32.dll")]static extern uint SendInput(uint n,KeyInput[] input,int size);
    sealed class Window {
        public IntPtr handle;
        public int pid;
        public long born;
        public string title,fullTitle,app,denied;
        public bool SameTarget(Window current){
            return current!=null&&handle==current.handle&&pid==current.pid&&born==current.born&&
                fullTitle==current.fullTitle&&app==current.app;
        }
    }
    sealed class Target {
        public AutomationElement el;
        public string label,fullLabel,kind;
        public System.Windows.Rect bounds;
        public int[] runtime;
        public bool sensitive;
    }
    sealed class Observation {
        public Dictionary<string,Target> controls=new Dictionary<string,Target>();
        public string generation="";
        public long observed;
        public bool truncated;
        public string context;
    }
    sealed class KeyStep { public ushort vk; public bool extended; public bool modifier; }
    readonly Dictionary<string,Window> windows=new Dictionary<string,Window>();
    readonly Dictionary<string,Observation> observations=new Dictionary<string,Observation>();
    static readonly HashSet<string> shellClasses=new HashSet<string>(new[]{"Progman","WorkerW","Shell_TrayWnd","Shell_SecondaryTrayWnd","TaskListThumbnailWnd","ForegroundStaging","MultitaskingViewFrame","tooltips_class32","IME","MSCTFIME UI","ApplicationFrameInputSinkWindow","Windows.UI.Core.CoreWindow"});
    static HashSet<string> configuredProtected=null;
    public void SetProtected(object value){
        var list=value as System.Collections.IEnumerable;
        if(list==null||value is string){configuredProtected=null;return;}
        var set=new HashSet<string>();
        foreach(var item in list){var name=item as string;if(!String.IsNullOrEmpty(name))set.Add(name.ToLowerInvariant());}
        configuredProtected=set;
    }
    static bool IsProtected(string app){
        if(String.IsNullOrEmpty(app))return true;
        string lower=app.ToLowerInvariant();
        if(Protection.builtinProtected.Contains(lower))return true;
        return Protection.passwordApps.Contains(lower)||(configuredProtected!=null&&configuredProtected.Contains(lower));
    }
    // Per-window invalidation barriers and mutexes allow background UIA on
    // separate windows to run in parallel, while writes to the same window
    // serialize and invalidate stale observations for that window only.
    static readonly string genDir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"state","gen");
    static string WindowMutexName(IntPtr handle){return @"Local\Keebzy.Win."+handle.ToInt64().ToString("x");}
    static string BarrierPath(IntPtr handle){return Path.Combine(genDir,"w-"+handle.ToInt64().ToString("x"));}
    static string Generation(IntPtr handle){
        string path=BarrierPath(handle);
        for(int i=0;i<3;i++){
            try{
                if(!File.Exists(path))return "";
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                using(var reader=new StreamReader(stream))return reader.ReadToEnd();
            }catch(IOException){Thread.Sleep(5);}
        }
        return "";
    }
    static void BumpGeneration(IntPtr handle){
        Directory.CreateDirectory(genDir);
        Overlay.Write(BarrierPath(handle),Token());
        try{
            var files=Directory.GetFiles(genDir,"w-*");
            if(files.Length>64){
                foreach(var old in files.OrderBy(f=>File.GetLastWriteTimeUtc(f)).Take(files.Length-32))
                    try{File.Delete(old);}catch{}
            }
        }catch{}
    }
    long version;
    static string Token(){return Guid.NewGuid().ToString("N");}
    internal const string WindowChanged="window_changed: call list_windows and observe the intended window again. No input sent.";
    static void CheckReviewWindow(Window window){
        int pid;
        var title=new StringBuilder(4096);
        GetWindowText(window.handle,title,title.Capacity);
        if(!IsWindowVisible(window.handle)||GetWindowThreadProcessId(window.handle,out pid)==0||pid!=window.pid||
           title.ToString()!=window.fullTitle)
            throw new Exception(WindowChanged);
    }
    static string Clean(string text,int limit=160){
        var s=new string((text??"").Where(c=>!Char.IsControl(c)&&Char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).Take(limit).ToArray());
        return s.Trim();
    }
    static bool Sensitive(string label){
        if(String.IsNullOrEmpty(label))return false;
        string lower=label.ToLowerInvariant();
        string[] phrases={"password","passcode","pass phrase","passphrase","one-time","one time","verification code","security code","otp","2fa","mfa","api key","api_key","access token","secret","recovery","credit card","card number","cardnumber","ccv","cvv","cvc","iban","routing number","security answer","ssn","social security","seed phrase","private key"};
        foreach(string phrase in phrases)if(lower.Contains(phrase))return true;
        foreach(string token in lower.Split(new[]{' ','_','-','.','/','(',')','[',']',':'},StringSplitOptions.RemoveEmptyEntries))
            if(token=="pin"||token=="pins")return true;
        return false;
    }
    // Never open a target for VM access. Bind name, token and start time to one handle.
    static string Image(IntPtr process){
        int size=32768;
        var path=new StringBuilder(size);
        if(!QueryFullProcessImageName(process,0,path,ref size))return null;
        return Path.GetFileNameWithoutExtension(path.ToString());
    }
    static void CheckCapture(Window win){
        // PrintWindow paints only this HWND and its children. Validate the root
        // separately and refuse any visible embedded protected process.
        bool clear=true;
        EnumChildWindows(win.handle,(h,_)=>{
            if(!IsWindowVisible(h))return true;
            int pid;
            if(GetWindowThreadProcessId(h,out pid)==0)return clear=false;
            if(pid==win.pid)return true;
            var process=OpenProcess(0x1000,false,pid);
            if(process==IntPtr.Zero)return clear=false;
            try{
                int current;
                clear=!IsProtected(Image(process))&&GetWindowThreadProcessId(h,out current)!=0&&current==pid;
                return clear;
            }catch{return clear=false;}finally{CloseHandle(process);}
        },IntPtr.Zero);
        if(!clear)throw new Exception("sensitive_desktop");
    }
    static Window Read(IntPtr h){
        int pid;var name=new StringBuilder(4096);var cls=new StringBuilder(256);
        if(!IsWindowVisible(h)||GetWindowThreadProcessId(h,out pid)==0)return null;
        int length=GetWindowText(h,name,name.Capacity);
        GetClassName(h,cls,256);
        if(shellClasses.Contains(cls.ToString()))return null;
        string title=length>0?name.ToString():"";
        var w=new Window{handle=h,pid=pid,title=Clean(title),fullTitle=title,denied="access_denied"};
        var process=OpenProcess(0x1000,false,pid);
        if(process==IntPtr.Zero)return w;
        try{
            w.app=Image(process);
            if(IsProtected(w.app)){w.denied="protected_window";return w;}
            long exited,kernel,user;
            if(!GetProcessTimes(process,out w.born,out exited,out kernel,out user)||exited!=0)return w;
            IntPtr token;
            if(!OpenProcessToken(process,8,out token))return w;
            try{
                int elevated,size,current;
                if(!GetTokenInformation(token,20,out elevated,4,out size))return w;
                if(GetWindowThreadProcessId(h,out current)==0||current!=pid)return w;
                w.denied=elevated==0?null:"elevated_window";
            }finally{CloseHandle(token);}
        }catch{w.denied="access_denied";}finally{CloseHandle(process);}
        return w;
    }
    Window Validate(string token){
        Window old;
        if(!windows.TryGetValue(token,out old))throw new Exception("observe_windows_first");
        var w=Read(old.handle);
        if(!old.SameTarget(w))throw new Exception(WindowChanged);
        if(w.denied!=null)throw new Exception(w.denied);
        return w;
    }
    Observation CurrentObservation(string key,Window win){
        Observation obs;
        if(!observations.TryGetValue(key,out obs)||obs.generation!=Generation(win.handle)||DateTime.UtcNow.Ticks-obs.observed>TimeSpan.TicksPerMinute)
            throw new Exception("stale_element");
        return obs;
    }
    static string Arg(Map args,string key){return args.ContainsKey(key)?args[key] as string??"":"";}
    static System.Windows.Rect HandleBounds(IntPtr h){
        RECT r;if(!GetWindowRect(h,out r))return System.Windows.Rect.Empty;
        return new System.Windows.Rect(r.Left,r.Top,Math.Max(0,r.Right-r.Left),Math.Max(0,r.Bottom-r.Top));
    }
    static string ValueOf(AutomationElement el){
        try{
            object pattern;
            if(el.TryGetCurrentPattern(ValuePattern.Pattern,out pattern)){
                string v=((ValuePattern)pattern).Current.Value;
                return v??"";
            }
        }catch{}
        return null;
    }
    static string ToggleOf(AutomationElement el){
        try{
            object pattern;
            if(el.TryGetCurrentPattern(TogglePattern.Pattern,out pattern)){
                var state=((TogglePattern)pattern).Current.ToggleState;
                return state==ToggleState.On?"on":state==ToggleState.Off?"off":"indeterminate";
            }
        }catch{}
        return null;
    }
    static object SelectedOf(AutomationElement el){
        try{
            object pattern;
            if(el.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern))
                return ((SelectionItemPattern)pattern).Current.IsSelected;
        }catch{}
        return null;
    }
    // Only controls whose labels describe routine, reversible operations
    // can skip review in Copilot. Ambiguous activation stays owner-reviewed.
    static bool Routine(string label){
        return new[]{"start","next","back","continue","open","close","expand","collapse","show","hide","ready","increment","compute","calculate","preview","refresh","filter","sort","search"}.Contains((label??"").Trim().ToLowerInvariant());
    }
    public object Run(string op,Map args,long epoch){
        if(epoch!=version){windows.Clear();observations.Clear();version=epoch;}
        if(op=="list_windows"){
            // A list refresh is not a new control read. Keep the original
            // tokens and expiry only for the same accessible windows.
            var previous=windows.ToDictionary(pair=>pair.Value.handle);
            windows.Clear();
            var listed=new HashSet<IntPtr>();
            var items=new List<object>();
            EnumWindows((h,_)=>{
                if(!listed.Add(h))return true;
                var w=Read(h);if(w==null||w.app=="KeebzyDesktop")return true;
                KeyValuePair<string,Window> prior;
                string token=w.denied==null&&previous.TryGetValue(h,out prior)&&prior.Value.denied==null&&
                    prior.Value.SameTarget(w)?prior.Key:Token();
                windows[token]=w;
                items.Add(new {window=token,app=w.app,pid=w.pid,title=w.denied==null?w.title:null,denied=w.denied,foreground=GetForegroundWindow()==h});
                return items.Count<200;
            },IntPtr.Zero);
            foreach(var gone in observations.Keys.Where(k=>!windows.ContainsKey(k)).ToArray())observations.Remove(gone);
            return new {windows=items};
        }
        if(op=="clipboard_write"){
            // Never infer a format or fall back to reading the owner's clipboard.
            string text=Arg(args,"text");
            if(args.Count!=1||text.Length==0||text.Length>100000||text.Contains("\0"))
                throw new Exception("invalid_arguments");
            using(var gate=new Mutex(false,@"Local\Keebzy.DesktopInput")){
                try{if(!gate.WaitOne(3000))throw new Exception("input_busy");}catch(AbandonedMutexException){}
                try{
                    bool fresh=observations.Any(pair=>{
                        Window observedWin;
                        return windows.TryGetValue(pair.Key,out observedWin)&&
                            pair.Value.generation==Generation(observedWin.handle)&&
                            DateTime.UtcNow.Ticks-pair.Value.observed<=TimeSpan.TicksPerMinute;
                    });
                    if(!fresh)throw new Exception("observe_windows_first");
                    owner.Check(epoch);
                    observations.Clear();
                    owner.Check(epoch);
#if KEEBZY_FIXTURE
                    // The unattended suite must never touch the system clipboard.
                    return new {written=true,fixture=true};
#else
                    // Windows Forms clipboard operations require STA. Keep the
                    // owner UI responsive and never retry an uncertain write.
                    bool written=false;
                    var writer=new Thread(()=>{
                        try{
                            var data=new DataObject();
                            data.SetData(DataFormats.UnicodeText,false,text);
                            data.SetData("ExcludeClipboardContentFromMonitorProcessing",false,new MemoryStream(new byte[4]));
                            data.SetData("CanIncludeInClipboardHistory",false,new MemoryStream(new byte[4]));
                            data.SetData("CanUploadToCloudClipboard",false,new MemoryStream(new byte[4]));
                            owner.Check(epoch);
                            Clipboard.SetDataObject(data,true,0,0);
                            written=true;
                        }catch{}
                    }){IsBackground=true};
                    writer.SetApartmentState(ApartmentState.STA);
                    writer.Start();
                    if(!writer.Join(3000))Environment.Exit(4);
                    if(!written)throw new Exception("clipboard_uncertain: never repeat the write");
                    return new {written=true};
#endif
                }finally{gate.ReleaseMutex();}
            }
        }
        var key=Arg(args,"window");
        var win=Validate(key);
        if(op=="get_window_state")return Observe(key,win,epoch);
        if(op!="screenshot"&&win.fullTitle.Length>=4095)throw new Exception("approval_details_too_large");
        if(op=="focus_window"){
            using(var gate=new Mutex(false,@"Local\Keebzy.DesktopInput")){
                try{if(!gate.WaitOne(3000))throw new Exception("input_busy");}catch(AbandonedMutexException){}
                try{
                    using(var winGate=new Mutex(false,WindowMutexName(win.handle))){
                        try{if(!winGate.WaitOne(3000))throw new Exception("input_busy");}catch(AbandonedMutexException){}
                        try{
                            Validate(key);owner.Check(epoch);
                            BumpGeneration(win.handle);observations.Remove(key);
                            if(IsIconic(win.handle)){owner.Check(epoch);ShowWindow(win.handle,9);}
                            Validate(key);owner.Check(epoch);
                            SetForegroundWindow(win.handle);
                            System.Threading.Thread.Sleep(40);
                            Validate(key);owner.Check(epoch);
                            return new {window=key,app=win.app,title=win.title,foreground=GetForegroundWindow()==win.handle};
                        }finally{winGate.ReleaseMutex();}
                    }
                }finally{gate.ReleaseMutex();}
            }
        }
        if(op=="screenshot"){
            owner.Check(epoch);
            if(IsIconic(win.handle))throw new Exception("window_unavailable");
            RECT r;if(!GetWindowRect(win.handle,out r))throw new Exception(WindowChanged);
            int width=Math.Max(1,r.Right-r.Left),height=Math.Max(1,r.Bottom-r.Top);
            if(width>8000||height>8000)throw new Exception("window_unavailable");
            using(var bmp=new Bitmap(width,height))
            using(var g=Graphics.FromImage(bmp)){
                var before=Generation(win.handle);
                CheckCapture(win);Validate(key);owner.Check(epoch);
                var dc=g.GetHdc();
                try{
                    if(!PrintWindow(win.handle,dc,2))throw new Exception("window_unavailable");
                }finally{g.ReleaseHdc(dc);}
                using(var ms=new MemoryStream()){
                    // Some GPU windows claim success but return a uniform/empty surface.
                    bool painted=false;
                    int first=bmp.GetPixel(0,0).ToArgb()&0xffffff;
                    for(int y=0;y<height&&!painted;y+=Math.Max(1,height/128))
                        for(int x=0;x<width;x+=Math.Max(1,width/128))
                            if((bmp.GetPixel(x,y).ToArgb()&0xffffff)!=first){painted=true;break;}
                    if(!painted)throw new Exception("window_unavailable");
                    bmp.Save(ms,ImageFormat.Png);
                    if(before!=Generation(win.handle))throw new Exception(WindowChanged);
                    Validate(key);CheckCapture(win);owner.Check(epoch);
                    return new {window=key,app=win.app,title=win.title,width=width,height=height,image=Convert.ToBase64String(ms.ToArray())};
                }
            }
        }
        if(op=="press_key"){
            string keySpec=Arg(args,"key");
            var keys=ParseKeys(keySpec);
            var pressObs=CurrentObservation(key,win);
            if(GetForegroundWindow()!=win.handle)
                throw new Exception("foreground_required: Bring the window to the foreground with focus_window before sending keys. No input sent.");
            Action keyWindow=()=>{
                CheckReviewWindow(win);
                if(GetForegroundWindow()!=win.handle)
                    throw new Exception("foreground_changed: No input sent. Observe the intended window again.");
            };
            if(!owner.Review("Send keys "+keySpec+" in "+win.app+" · "+Clean(win.fullTitle,4096),epoch,HandleBounds(win.handle),win.handle,keyWindow,keys.Any(k=>k.modifier)||!new[]{"UP","DOWN","LEFT","RIGHT","TAB","HOME","END","PAGEUP","PAGEDOWN"}.Contains(keySpec.ToUpperInvariant())))
                throw new Exception("owner_declined");
            using(var gate=new Mutex(false,@"Local\Keebzy.DesktopInput")){
                try{if(!gate.WaitOne(3000))throw new Exception("input_busy");}catch(AbandonedMutexException){}
                try{
                    using(var winGate=new Mutex(false,WindowMutexName(win.handle))){
                        try{if(!winGate.WaitOne(3000))throw new Exception("input_busy");}catch(AbandonedMutexException){}
                        try{
                            if(pressObs.generation!=Generation(win.handle))throw new Exception("stale_element");
                            Validate(key);owner.Check(epoch);keyWindow();
                            BumpGeneration(win.handle);
                            owner.Check(epoch);keyWindow();
                            try{SendKeys(keys);}catch{throw new Exception("dispatch_uncertain: observe again, never replay");}
                            return Sent(key,epoch,null);
                        }finally{winGate.ReleaseMutex();}
                    }
                }finally{gate.ReleaseMutex();}
            }
        }
        if(op=="desktop_fill")return Fill(key,win,args,epoch);
        if(op!="desktop_action")throw new Exception("unknown_tool");
        string action=Arg(args,"action"),value=Arg(args,"value");
        if(action!="invoke"&&action!="set_value"&&action!="click"&&action!="scroll")throw new Exception("unsupported_action");
        var obs=CurrentObservation(key,win);
        bool rootScroll=action=="scroll"&&Arg(args,"element")==key;
        Target target;
        if(rootScroll){
            var rootEl=AutomationElement.FromHandle(win.handle);
            target=new Target{el=rootEl,label=Clean(win.title),fullLabel=win.fullTitle,kind="Window",bounds=HandleBounds(win.handle),runtime=rootEl.GetRuntimeId(),sensitive=Sensitive(win.title)};
        }else if(!obs.controls.TryGetValue(Arg(args,"element"),out target)){
            throw new Exception("stale_element");
        }
        if(args.ContainsKey("deadlineMs")&&DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=Convert.ToInt64(args["deadlineMs"]))throw new Exception("deadline_before_input");
        bool verified=args.ContainsKey("expectedName");
        if(verified){
            string name=Arg(args,"expectedName"),absent=Arg(args,"expectedAbsent");
            if(obs.truncated||target.label!=name||target.sensitive||
               obs.controls.Values.Count(t=>t.label==name)!=1||
               (absent!=""&&obs.controls.Values.Any(t=>t.label==absent))||
               (action=="invoke"&&target.kind!="Button"))throw new Exception("verified_target_changed");
            if(action=="invoke"&&owner.Mode!="autopilot"&&!Routine(name))
                throw new Exception("single_action_required");
        }
        // Only a unique, named export on this exact window and UIA control
        // can repeat. Generic confirmations and ambiguous recipients stay single-use.
        bool named=action=="invoke"&&!target.sensitive&&target.kind=="Button"&&!obs.truncated&&
            target.label.Length>11&&target.label.Length<160&&target.label.StartsWith("Export ",StringComparison.OrdinalIgnoreCase)&&
            target.label.LastIndexOf('.')>7&&target.label.LastIndexOf('.')<target.label.Length-1&&
            obs.controls.Values.Count(t=>t.label==target.label)==1;
        string binding=named?win.born+"|"+String.Join(".",target.runtime)+"|"+obs.context:null;
        if(action=="set_value"){
            if(target.sensitive)throw new Exception("owner_input_required: Ask the owner to enter this private value directly.");
            if(target.kind!="Edit"||!args.ContainsKey("value")||!(args["value"] is string)||value.Length>2000)throw new Exception("unsupported_field");
        }
        if(action=="scroll"&&value!="up"&&value!="down"&&value!="left"&&value!="right")throw new Exception("unsupported_action");
        if(obs.generation!=Generation(win.handle))throw new Exception("stale_element");
        if(!rootScroll)CheckTarget(win,target);
        bool physical=action=="click";
        Action checkFocus=()=>{
            if(physical&&GetForegroundWindow()!=win.handle)
                throw new Exception("foreground_required: Bring the window to the foreground with focus_window before a physical click. No input sent.");
        };
        checkFocus();
        var what=action=="set_value"?"Replace text ("+value.Length+" characters)":action=="click"?"Physical click":action=="scroll"?"Scroll "+value:"Activate";
        if(target.fullLabel.Length>4096)throw new Exception("approval_details_too_large");
        obs.controls.Clear();
        if(!owner.Review(what+" in "+win.app+" · "+target.kind+" "+Clean(target.fullLabel,4096)+"\n"+Clean(win.fullTitle,4096),
            epoch,target.bounds,win.handle,()=>{CheckReviewWindow(win);checkFocus();},target.sensitive||physical||action=="invoke"&&!Routine(target.label),binding))
            throw new Exception("owner_declined");
        // Physical clicks lock the shared foreground seat first, then the window.
        // Background UIA locks only the target window so separate windows run in parallel.
        Mutex seatGate=physical?new Mutex(false,@"Local\Keebzy.DesktopInput"):null;
        bool seatHeld=false;
        try{
            if(seatGate!=null){
                try{if(!seatGate.WaitOne(3000))throw new Exception("input_busy");}catch(AbandonedMutexException){}
                seatHeld=true;
            }
            using(var winGate=new Mutex(false,WindowMutexName(win.handle))){
                try{if(!winGate.WaitOne(3000))throw new Exception("input_busy");}catch(AbandonedMutexException){}
                try{
                    if(obs.generation!=Generation(win.handle))throw new Exception("stale_element");
                    Validate(key);if(!rootScroll)CheckTarget(win,target);owner.Check(epoch);
                    checkFocus();
                    if(verified||named){
                        // The screen may have changed while the owner was reviewing.
                        Observe(key,Validate(key),epoch);
                        var fresh=observations[key];
                        observations.Remove(key);
                        var exact=fresh.controls.Values.Where(t=>t.label==target.label).ToArray();
                        if(fresh.truncated||fresh.generation!=obs.generation||exact.Length!=1||(named&&obs.context!=fresh.context)||
                           exact[0].sensitive||!exact[0].runtime.SequenceEqual(target.runtime)||
                           fresh.controls.Values.Any(t=>t.label==Arg(args,"expectedAbsent")))throw new Exception("verified_target_changed");
                        CheckTarget(win,target);owner.Check(epoch);checkFocus();
                        if(verified&&(!args.ContainsKey("deadlineMs")||DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=Convert.ToInt64(args["deadlineMs"])))
                            throw new Exception("deadline_before_input");
                    }
                    bool synchronous=false;
                    var invoke=action=="invoke"?PrepareInvoke(win,target,out synchronous):null;
                    var edit=action=="set_value"?(ValuePattern)target.el.GetCurrentPattern(ValuePattern.Pattern):null;
                    var setValue=action=="set_value"?PrepareSetValue(win,target,edit,value):null;
                    BumpGeneration(win.handle);
                    Action beforeInput=()=>{
                        owner.Check(epoch);checkFocus();
                        if(args.ContainsKey("deadlineMs")&&DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()>=Convert.ToInt64(args["deadlineMs"]))
                            throw new ExpiredDispatch();
                    };
                    beforeInput();
                    try{
                        if(action=="invoke")invoke();
                        else if(action=="set_value"){
                            setValue();
                            if(args.ContainsKey("expectedName")){
                                Validate(key);owner.Check(epoch);
                                CheckTarget(win,target);
                                if(!String.Equals(edit.Current.Value,value,StringComparison.Ordinal))throw new InvalidOperationException();
                            }else{
                                try{synchronous=!target.el.Current.IsPassword&&edit.Current.Value==value;}catch{}
                            }
                        }
                        else if(action=="scroll"){
                            object pattern;
                            if(!target.el.TryGetCurrentPattern(ScrollPattern.Pattern,out pattern))throw new NotSupportedException();
                            var scroll=(ScrollPattern)pattern;
                            ScrollAmount horizontal=value=="left"?ScrollAmount.LargeIncrement:value=="right"?ScrollAmount.LargeDecrement:ScrollAmount.NoAmount;
                            ScrollAmount vertical=value=="up"?ScrollAmount.LargeDecrement:value=="down"?ScrollAmount.LargeIncrement:ScrollAmount.NoAmount;
                            beforeInput();
                            scroll.Scroll(horizontal,vertical);
                        }
                        else Physical(win,target,epoch,beforeInput);
                    }catch(ExpiredDispatch){throw;}
                    catch(NotSupportedException){throw new Exception("unsupported_scroll: Observe a scrollable control and try again.");}
                    catch(InvalidOperationException){throw new Exception("unsupported_or_uncertain: observe again, never replay");}
                    catch{throw new Exception("dispatch_uncertain: observe again, never replay");}
                    if(action=="click"||action=="invoke")owner.Flash(target.bounds,win.handle);
                    return Sent(key,epoch,null,verified,synchronous);
                }finally{winGate.ReleaseMutex();}
            }
        }finally{
            if(seatHeld)seatGate.ReleaseMutex();
            if(seatGate!=null)seatGate.Dispose();
        }
    }
    object Sent(string key,long epoch,Map extra,bool verified=false,bool synchronous=false){
        var result=extra??new Map();
        result["sent"]=true;
        var after=After(key,epoch,verified,synchronous);
        result["after"]=after;
        if(after==null)result["next"]="Observe the window again to verify the result.";
        return result;
    }
    static string Partial(int done,int total,string error){
        return error+(done==0?". No field was changed.":". "+done+" of "+total+" fields were set before this and the rest were not touched.")+" Observe again and never replay fields that were already set.";
    }
    // Several plain text fields, then optionally one control to activate, under
    // one review. Background UIA runs per-window so separate windows work in parallel.
    object Fill(string key,Window win,Map args,long epoch){
        var raw=args.ContainsKey("fields")?args["fields"] as System.Collections.ArrayList:null;
        if(raw==null||raw.Count==0||raw.Count>30)throw new Exception("unsupported_field");
        var obs=CurrentObservation(key,win);
        var steps=new List<KeyValuePair<Target,string>>();
        foreach(object item in raw){
            var f=item as Map;Target t;
            if(f==null||!(f.ContainsKey("value")&&f["value"] is string)||!obs.controls.TryGetValue(f.ContainsKey("element")?f["element"] as string??"":"",out t))
                throw new Exception("stale_element");
            if(t.sensitive)throw new Exception("owner_input_required: Ask the owner to enter "+t.label+" directly. Nothing was changed.");
            string v=(string)f["value"];
            if(t.kind!="Edit"||v.Length>2000)throw new Exception("unsupported_field: "+t.label+" is not a plain text field. Nothing was changed.");
            steps.Add(new KeyValuePair<Target,string>(t,v));
        }
        Target press=null;
        string pressKey=Arg(args,"invoke");
        if(pressKey.Length>0&&!obs.controls.TryGetValue(pressKey,out press))throw new Exception("stale_element");
        if(press!=null&&press.sensitive)throw new Exception("owner_input_required: Ask the owner to activate "+press.label+" directly. Nothing was changed.");
        foreach(var st in steps)CheckTarget(win,st.Key);
        if(press!=null)CheckTarget(win,press);
        if(press!=null&&press.fullLabel.Length>4096||steps.Any(st=>st.Key.fullLabel.Length>4096))throw new Exception("approval_details_too_large");
        obs.controls.Clear();
        string what="Fill "+steps.Count+(steps.Count==1?" field":" fields")+(press!=null?" and activate "+press.kind+" "+Clean(press.fullLabel,4096):"")+" in "+win.app+"\n"+Clean(win.fullTitle,4096)+"\n"+String.Join(", ",steps.Select(st=>Clean(st.Key.fullLabel,4096)));
        if(!owner.Review(what,epoch,steps[0].Key.bounds,win.handle,()=>CheckReviewWindow(win),press!=null&&!Routine(press.label)))
            throw new Exception("owner_declined");
        int done=0;bool pressed=false,synchronous=press==null;
        using(var winGate=new Mutex(false,WindowMutexName(win.handle))){
            try{if(!winGate.WaitOne(3000))throw new Exception("input_busy");}catch(AbandonedMutexException){}
            try{
                if(obs.generation!=Generation(win.handle))throw new Exception("stale_element");
                Validate(key);owner.Check(epoch);
                BumpGeneration(win.handle);
                foreach(var st in steps){
                    try{
                        Validate(key);CheckTarget(win,st.Key);owner.Check(epoch);
                        var edit=(ValuePattern)st.Key.el.GetCurrentPattern(ValuePattern.Pattern);
                        var setValue=PrepareSetValue(win,st.Key,edit,st.Value);
                        owner.Check(epoch);setValue();
                    }catch(Exception ex){
                        string reason=ex.GetBaseException().Message;
                        if(String.IsNullOrEmpty(reason)||ex is InvalidOperationException||ex is ElementNotAvailableException)reason="dispatch_uncertain";
                        throw new Exception(Partial(done,steps.Count,reason+" at "+st.Key.label));
                    }
                    if(ValueOf(st.Key.el)!=st.Value)throw new Exception(Partial(done+1,steps.Count,"value_mismatch: "+st.Key.label+" did not keep the value"));
                    done++;
                }
                if(press!=null){
                    try{
                        Validate(key);CheckTarget(win,press);owner.Check(epoch);
                        var invoke=PrepareInvoke(win,press,out synchronous);
                        owner.Check(epoch);invoke();
                        pressed=true;owner.Flash(press.bounds,win.handle);
                    }catch(Exception ex){
                        throw new Exception("invoke_uncertain: all "+done+" fields were set, but activating "+press.label+" failed or is uncertain ("+ex.GetBaseException().Message+"). Observe again and never replay.");
                    }
                }
            }finally{winGate.ReleaseMutex();}
        }
        var extra=new Map();extra["filled"]=done;extra["invoked"]=pressed;
        return Sent(key,epoch,extra,synchronous:synchronous);
    }
    // One fresh observation of a window: accessible controls with single-use tokens.
    object Observe(string key,Window win,long epoch){
            string generation=Generation(win.handle);
            var root=AutomationElement.FromHandle(win.handle);
            if(root.Current.ProcessId!=win.pid||root.Current.IsPassword)throw new Exception("protected_window");
            var walker=TreeWalker.ControlViewWalker;
            var pending=new Queue<AutomationElement>();pending.Enqueue(root);
            var list=new List<object>();
            var found=new Dictionary<string,Target>();
            int visited=0;
            while(pending.Count>0&&visited++<350){
                var el=pending.Dequeue();
                try{
                    var props=el.Current;
                    if(props.ProcessId!=win.pid||props.IsPassword)continue;
                    if(el!=root&&!props.IsOffscreen){
                        string fullLabel=props.Name??"",label=Clean(fullLabel),role=props.ControlType.ProgrammaticName.Replace("ControlType.","");
                        bool invoke=props.IsEnabled&&(bool)el.GetCurrentPropertyValue(AutomationElement.IsInvokePatternAvailableProperty);
                        bool edit=props.IsEnabled&&role=="Edit"&&(bool)el.GetCurrentPropertyValue(AutomationElement.IsValuePatternAvailableProperty);
                        bool sensitive=Sensitive(fullLabel)||Sensitive(win.fullTitle);
                        string token=Token();
                        found[token]=new Target{el=el,label=label,fullLabel=fullLabel,kind=role,bounds=props.BoundingRectangle,runtime=el.GetRuntimeId(),sensitive=sensitive};
                        Map item=new Map();
                        item["element"]=token;item["name"]=label;item["role"]=role;item["invoke"]=invoke;item["edit"]=edit;item["enabled"]=props.IsEnabled;
                        string currentValue=ValueOf(el);
                        if(currentValue!=null){
                            if(sensitive)item["value"]=currentValue.Length>0?"(hidden)":"";
                            else item["value"]=Clean(currentValue);
                        }
                        string toggle=ToggleOf(el);
                        if(toggle!=null)item["checked"]=toggle;
                        object selected=SelectedOf(el);
                        if(selected!=null)item["selected"]=selected;
                        if(sensitive)item["sensitive"]=true;
                        list.Add(item);
                    }
                    for(var e=walker.GetFirstChild(el);e!=null&&pending.Count+visited<500;e=walker.GetNextSibling(e))pending.Enqueue(e);
                }catch(ElementNotAvailableException){}
            }
            Validate(key);owner.Check(epoch);
            if(generation!=Generation(win.handle))throw new Exception("stale_element");
            if(observations.Count>=6&&!observations.ContainsKey(key)){
                string oldestKey=null;long oldest=long.MaxValue;
                foreach(var entry in observations)if(entry.Value.observed<oldest){oldest=entry.Value.observed;oldestKey=entry.Key;}
                if(oldestKey!=null)observations.Remove(oldestKey);
            }
            // The optional export grant is tied to this control tree, including
            // visible destination fields. Do not retain or publish any extra values.
            string context=null;
            if(found.Values.Any(t=>t.label.StartsWith("Export ",StringComparison.OrdinalIgnoreCase))){
                var parts=list.Cast<Map>().Select(m=>m.Where(p=>p.Key!="element").Select(p=>p.Value).ToArray()).ToArray();
                using(var hash=System.Security.Cryptography.SHA256.Create())
                    context=Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(parts))));
            }
            observations[key]=new Observation{controls=found,generation=generation,observed=DateTime.UtcNow.Ticks,truncated=visited>=350,context=context};
            return new {window=key,app=win.app,title=win.title,elements=list,truncated=visited>=350};
    }
    // After input, let the app repaint, then observe again so the agent can
    // verify and continue without another round trip. Never fails the action.
    object After(string key,long epoch,bool verified,bool synchronous){
        try{
#if KEEBZY_FIXTURE
            // Simulate one missing post-action view only in the disposable client.
            var skip=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"state","skip-verified-readback");
            if(verified&&File.Exists(skip)){File.Delete(skip);return null;}
#endif
            // Confirmed edits and completed button handlers can be read now.
            // Verified steps already poll for their exact result.
            if(!verified&&!synchronous)System.Threading.Thread.Sleep(120);
            return Observe(key,Validate(key),epoch);
        }catch{return null;}
    }
    static List<KeyStep> ParseKeys(string spec){
        if(String.IsNullOrEmpty(spec))throw new Exception("invalid_key");
        var parts=spec.Split('+');
        var list=new List<KeyStep>();bool hasKey=false;
        foreach(string raw in parts){
            string part=raw.Trim();
            if(part.Length==0)throw new Exception("invalid_key");
            string upper=part.ToUpperInvariant();
            ushort vk;bool extended=false,modifier=false;
            switch(upper){
                case "CTRL":case "CONTROL":vk=0x11;modifier=true;break;
                case "SHIFT":vk=0x10;modifier=true;break;
                case "ALT":vk=0x12;modifier=true;break;
                case "WIN":case "WINDOWS":vk=0x5B;modifier=true;break;
                case "ENTER":case "RETURN":vk=0x0D;break;
                case "TAB":vk=0x09;break;
                case "ESC":case "ESCAPE":vk=0x1B;break;
                case "SPACE":vk=0x20;break;
                case "BACKSPACE":vk=0x08;break;
                case "DELETE":vk=0x2E;extended=true;break;
                case "INSERT":vk=0x2D;extended=true;break;
                case "HOME":vk=0x24;extended=true;break;
                case "END":vk=0x23;extended=true;break;
                case "PAGEUP":vk=0x21;extended=true;break;
                case "PAGEDOWN":vk=0x22;extended=true;break;
                case "UP":case "ARROWUP":vk=0x26;extended=true;break;
                case "DOWN":case "ARROWDOWN":vk=0x28;extended=true;break;
                case "LEFT":case "ARROWLEFT":vk=0x25;extended=true;break;
                case "RIGHT":case "ARROWRIGHT":vk=0x27;extended=true;break;
                default:
                    if(upper.Length>=2&&upper[0]=='F'){
                        int number;
                        if(Int32.TryParse(upper.Substring(1),out number)&&number>=1&&number<=12){vk=(ushort)(0x70+number-1);break;}
                    }
                    if(part.Length==1&&((part[0]>='a'&&part[0]<='z')||(part[0]>='A'&&part[0]<='Z')||(part[0]>='0'&&part[0]<='9'))){vk=(ushort)Char.ToUpperInvariant(part[0]);break;}
                    throw new Exception("invalid_key");
            }
            if(modifier){if(hasKey)throw new Exception("invalid_key");}
            else hasKey=true;
            list.Add(new KeyStep{vk=vk,extended=extended,modifier=modifier});
        }
        if(!hasKey)throw new Exception("invalid_key");
        return list;
    }
    static void SendKeys(List<KeyStep> steps){
        var input=new List<KeyInput>();
        int count=steps.Count;
        for(int i=0;i<count-1;i++)input.Add(new KeyInput{type=1,wVk=steps[i].vk,dwFlags=steps[i].extended?1u:0u});
        var key=steps[count-1];
        input.Add(new KeyInput{type=1,wVk=key.vk,dwFlags=key.extended?1u:0u});
        input.Add(new KeyInput{type=1,wVk=key.vk,dwFlags=(key.extended?1u:0u)|2u});
        for(int i=count-2;i>=0;i--)input.Add(new KeyInput{type=1,wVk=steps[i].vk,dwFlags=(steps[i].extended?1u:0u)|2u});
        if(SendInput((uint)input.Count,input.ToArray(),Marshal.SizeOf(typeof(KeyInput)))!=input.Count)
            throw new InvalidOperationException();
    }
    // The WinForms UIA proxy can wait several seconds before activating an
    // ordinary button. Use its own synchronous button message only when the
    // Avoid Win32 UIA ValuePattern.SetValue stealing foreground focus on native
    // Edit/WinForms TextBox controls. Fall back to ValuePattern for non-Win32 UIA.
    static Action PrepareSetValue(Window win,Target target,ValuePattern pattern,string value){
        if(target.kind!="Edit"||target.sensitive||pattern.Current.IsReadOnly)return ()=>pattern.SetValue(value);
        var hwnd=new IntPtr(target.el.Current.NativeWindowHandle);
        var cls=new StringBuilder(256);
        const int GWL_STYLE=-16,ES_PASSWORD=0x20,ES_READONLY=0x800;
        if(hwnd==IntPtr.Zero||GetClassName(hwnd,cls,cls.Capacity)==0)return ()=>pattern.SetValue(value);
        string name=cls.ToString();
        bool nativeEdit=name.Equals("Edit",StringComparison.OrdinalIgnoreCase)||
            name.StartsWith("WindowsForms10.EDIT.app.",StringComparison.Ordinal);
        int style=nativeEdit?GetWindowLong(hwnd,GWL_STYLE):0;
        if(!nativeEdit||(style&(ES_PASSWORD|ES_READONLY))!=0)return ()=>pattern.SetValue(value);
        if(!Automation.Compare(AutomationElement.FromHandle(hwnd),target.el))throw new Exception("target_changed");
        return ()=>{
            int pid;
            if(GetWindowThreadProcessId(hwnd,out pid)==0||pid!=win.pid||GetAncestor(hwnd,2)!=win.handle||
               !IsWindowVisible(hwnd)||!IsWindowEnabled(hwnd)||
               (GetWindowLong(hwnd,GWL_STYLE)&(ES_PASSWORD|ES_READONLY))!=0)throw new Exception("target_changed");
            const uint WM_SETTEXT=0x000C,SMTO_ABORTIFHUNG=2,SMTO_ERRORONEXIT=32;
            IntPtr result;
            if(SendMessageTimeout(hwnd,WM_SETTEXT,IntPtr.Zero,value,SMTO_ABORTIFHUNG|SMTO_ERRORONEXIT,5000,out result)==IntPtr.Zero||result==IntPtr.Zero)
                throw new Exception("dispatch_uncertain");
        };
    }
    // native control and the already checked UIA element are the same.
    static Action PrepareInvoke(Window win,Target target,out bool synchronous){
        synchronous=false;
        var pattern=(InvokePattern)target.el.GetCurrentPattern(InvokePattern.Pattern);
        if(target.kind!="Button"||target.sensitive)return pattern.Invoke;
        var hwnd=new IntPtr(target.el.Current.NativeWindowHandle);
        var cls=new StringBuilder(256);
        const int GWL_STYLE=-16,BS_OWNERDRAW=11;
        if(hwnd==IntPtr.Zero||GetClassName(hwnd,cls,cls.Capacity)==0||
           !cls.ToString().StartsWith("WindowsForms10.BUTTON.app.",StringComparison.Ordinal)||
           (GetWindowLong(hwnd,GWL_STYLE)&15)!=BS_OWNERDRAW)return pattern.Invoke;
        if(!Automation.Compare(AutomationElement.FromHandle(hwnd),target.el))throw new Exception("target_changed");
        synchronous=true;
        return ()=>{
            int pid;
            if(GetWindowThreadProcessId(hwnd,out pid)==0||pid!=win.pid||GetAncestor(hwnd,2)!=win.handle||
               !IsWindowVisible(hwnd)||!IsWindowEnabled(hwnd))throw new Exception("target_changed");
            // An unacknowledged activation may already have run. Never fall back.
            const uint BM_CLICK=0xF5,SMTO_ABORTIFHUNG=2,SMTO_ERRORONEXIT=32;
            IntPtr result;
            if(SendMessageTimeout(hwnd,BM_CLICK,IntPtr.Zero,IntPtr.Zero,SMTO_ABORTIFHUNG|SMTO_ERRORONEXIT,5000,out result)==IntPtr.Zero)
                throw new Exception("dispatch_uncertain");
        };
    }
    static void CheckTarget(Window w,Target t){
        var p=t.el.Current;
        if(p.ProcessId!=w.pid||!p.IsEnabled||p.IsOffscreen||p.IsPassword||(p.Name??"")!=t.fullLabel||
           p.BoundingRectangle!=t.bounds||!t.el.GetRuntimeId().SequenceEqual(t.runtime)||
           p.ControlType.ProgrammaticName!="ControlType."+t.kind)throw new Exception("target_changed");
        var root=AutomationElement.FromHandle(w.handle);
        var node=t.el;
        for(int i=0;i<64&&node!=null;i++){
            if(Automation.Compare(node,root))return;
            node=TreeWalker.RawViewWalker.GetParent(node);
        }
        throw new Exception("window_changed");
    }
    sealed class ExpiredDispatch : Exception { public ExpiredDispatch():base("deadline_before_input"){} }
    void Physical(Window w,Target t,long epoch,Action beforeInput){
        var r=t.bounds;
        if(r.IsEmpty||r.Width<2||r.Height<2||IsIconic(w.handle))throw new InvalidOperationException();
        var pt=new Point((int)(r.X+r.Width/2),(int)(r.Y+r.Height/2));
        if(GetForegroundWindow()!=w.handle||GetAncestor(WindowFromPoint(pt),2)!=w.handle)throw new InvalidOperationException();
        var hit=AutomationElement.FromPoint(new System.Windows.Point(pt.X,pt.Y));
        if(hit==null||!Automation.Compare(hit,t.el))throw new InvalidOperationException();
        var desktop=SystemInformation.VirtualScreen;
        var move=new Mouse{x=(int)((pt.X-desktop.Left+0.5)*65536/desktop.Width),y=(int)((pt.Y-desktop.Top+0.5)*65536/desktop.Height),flags=0xC001};
        var send=new[]{new Input{mouse=move},new Input{mouse=new Mouse{flags=2}},new Input{mouse=new Mouse{flags=4}}};
        owner.Pointer();beforeInput();
        if(GetForegroundWindow()!=w.handle||GetAncestor(WindowFromPoint(pt),2)!=w.handle||
           SendInput(3,send,Marshal.SizeOf(typeof(Input)))!=3)throw new InvalidOperationException();
    }
}

class PresenceWindow : Form {
    protected virtual bool PassThrough {get{return true;}}
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {get{var cp=base.CreateParams;cp.ExStyle|=0x08000000|0x80|0x80000|(PassThrough?0x20:0);return cp;}}
    public PresenceWindow(){
        FormBorderStyle=FormBorderStyle.None;StartPosition=FormStartPosition.Manual;
        ShowInTaskbar=false;TopMost=true;
    }
    [StructLayout(LayoutKind.Sequential,Pack=1)]
    struct Blend { public byte op,flags,alpha,format; }
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr w,IntPtr dst,ref Point loc,ref Size size,IntPtr src,ref Point zero,int key,ref Blend blend,int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int z,uint flags);

    public void PaintAt(Bitmap bmp, Point loc,byte opacity=255) {
        IntPtr screen=GetDC(IntPtr.Zero),mem=CreateCompatibleDC(screen);
        IntPtr hb=bmp.GetHbitmap(Color.FromArgb(0)),old=SelectObject(mem,hb);
        var zero=Point.Empty;Size size=bmp.Size;
        var blend=new Blend{alpha=opacity,format=1};
        try {
            if(!UpdateLayeredWindow(Handle,screen,ref loc,ref size,mem,ref zero,0,ref blend,2)){Hide();return;}
            if(!Visible)Show();
            SetWindowPos(Handle,new IntPtr(-1),loc.X,loc.Y,size.Width,size.Height,0x10);
        } finally {SelectObject(mem,old);DeleteObject(hb);DeleteDC(mem);ReleaseDC(IntPtr.Zero,screen);}
    }
}

internal sealed class DesktopFrame : IDisposable {
    sealed class Strip : IDisposable {
        internal PresenceWindow window;
        internal Bitmap image;
        internal Point origin;
        public void Dispose(){window.Dispose();image.Dispose();}
    }
    readonly List<Strip> strips=new List<Strip>();
    readonly Rectangle[] geometry;
    int opacity=-1;
    internal static Bitmap Glow(Rectangle local,Size screen,float scale){
        int w=local.Width,h=local.Height;
        var bmp=new Bitmap(w,h,PixelFormat.Format32bppPArgb);
        int[] pixels=new int[w*h];
        // Two solid gold pixels, bronze contrast over light windows and a soft inner falloff.
        // A radial corner term avoids a visible diagonal join between strips.
        int depth=(int)Math.Ceiling(40*scale);
        var fall=new double[depth+1];
        for(int d=0;d<depth;d++){
            double u=d/scale;
            fall[d]=u<2?1:.7*Math.Pow((40-u)/38,2.6)+.17*Math.Exp(-(u-2)/5);
        }
        for(int y=0,i=0;y<h;y++)for(int x=0;x<w;x++,i++){
            int px=local.X+x,py=local.Y+y;
            int dx=Math.Min(depth,Math.Min(px,screen.Width-1-px)),dy=Math.Min(depth,Math.Min(py,screen.Height-1-py));
            double k=1-(1-fall[dx])*(1-fall[dy]);
            int a=(int)Math.Round(249*k);
            double edge=Math.Min(dx,dy)/scale;
            Color warm=edge<2?Color.FromArgb(255,221,157):edge<4?Color.FromArgb(150,103,42):Color.FromArgb(205,158,78);
            pixels[i]=(a<<24)|((warm.R*a/255)<<16)|((warm.G*a/255)<<8)|(warm.B*a/255);
        }
        var data=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,bmp.PixelFormat);
        try{Marshal.Copy(pixels,0,data.Scan0,pixels.Length);}finally{bmp.UnlockBits(data);}
        return bmp;
    }
    internal DesktopFrame(){
        const string title="Keebzy edge";
        var screens=Screen.AllScreens;
        geometry=new Rectangle[screens.Length];
        try{
            for(int n=0;n<screens.Length;n++){
                var b=geometry[n]=screens[n].Bounds;
                float scale;using(var g=Graphics.FromHwnd(IntPtr.Zero))scale=g.DpiX/96f;
                int t=Math.Min((int)Math.Ceiling(40*scale),Math.Min(b.Height,b.Width)/4);
                var areas=new[]{new Rectangle(0,0,b.Width,t),new Rectangle(0,b.Height-t,b.Width,t),
                    new Rectangle(0,t,t,b.Height-2*t),new Rectangle(b.Width-t,t,t,b.Height-2*t)};
                for(int i=0;i<areas.Length;i++){
                    var a=areas[i];
                    var strip=new Strip{origin=new Point(b.Left+a.X,b.Top+a.Y),image=Glow(a,b.Size,scale),
                        window=new PresenceWindow(){Text=title+" "+n+" "+i}};
                    strips.Add(strip);
                }
            }
        }catch{Dispose();throw;}
    }
    internal bool Current(){
        var screens=Screen.AllScreens;
        if(screens.Length!=geometry.Length)return false;
        for(int n=0;n<geometry.Length;n++)if(geometry[n]!=screens[n].Bounds)return false;
        return true;
    }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    internal void Show(int level){
        // A newly shown topmost app can cover visible strips. Reassert their
        // stacking order on a new command, without a hide/repaint cycle.
        if(opacity==level){
            if(level!=0)foreach(var s in strips)
                if(!SetWindowPos(s.window.Handle,new IntPtr(-1),0,0,0,0,0x213))throw new InvalidOperationException();
            return;
        }
        opacity=level;
        foreach(var s in strips){
            if(level==0){s.window.Hide();continue;}
            s.window.PaintAt(s.image,s.origin,(byte)level);
            if(!s.window.Visible)throw new InvalidOperationException();
        }
    }
    public void Dispose(){foreach(var s in strips)s.Dispose();strips.Clear();}
}
