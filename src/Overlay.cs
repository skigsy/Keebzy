// One process per installation and Windows session. Agent lifetimes and review
// cards are data in this window, never separate owner bars or modal prompts.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

sealed class Overlay : PresenceWindow {
    sealed class Agent {
        public string label,color,route,action,target,key,session,integration;
        public bool busy,custom,paused,pointer;
        public long changed;
        public Color ink;
        public Review review;
        public bool Waiting {get{return review!=null&&!review.granted;}}
        public int Priority {get{return Waiting?0:pointer?1:route=="desktop"?2:3;}}
    }
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool GetCurrentInputMessageSource(out InputSource source);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int z,uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(int flags,bool inherit,int access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr handle,int index,System.Text.StringBuilder text,int bytes,out int needed);
    static bool IsDefault(IntPtr desktop){
        var name=new System.Text.StringBuilder(64);int needed;
        return desktop!=IntPtr.Zero&&GetUserObjectInformation(desktop,2,name,name.Capacity*2,out needed)&&
            String.Equals(name.ToString(),"Default",StringComparison.OrdinalIgnoreCase);
    }
    internal static bool DefaultDesktop(){
        // A visible HWND can also live on a locked or disconnected desktop.
        var input=OpenInputDesktop(0,false,1);
        if(input==IntPtr.Zero)return false;
        try{return IsDefault(input)&&IsDefault(GetThreadDesktop(GetCurrentThreadId()));}
        finally{CloseDesktop(input);}
    }
    [StructLayout(LayoutKind.Sequential)] struct InputSource {public int device,origin;}
    static bool Hardware(){InputSource src;return GetCurrentInputMessageSource(out src)&&src.origin==1;}
    const float W=376, RowH=57, PillH=62, Pad=10;
    static readonly string state=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"state");
    static readonly string activity=Path.Combine(state,"activity"), colorsDir=Path.Combine(state,"colors"),
        control=Path.Combine(state,"control.json"), status=Path.Combine(state,"overlay.json"), modes=Path.Combine(state,"modes.json");
    static readonly string[] Palette={"blue","purple","cyan","green","orange","pink","yellow","red"};
    static readonly string[] Modes={"autopilot","copilot","passenger"};
    static readonly Color Ink=Color.FromArgb(242,246,255), Muted=Color.FromArgb(176,192,216),
        Gold=Color.FromArgb(255,213,142), Coral=Color.FromArgb(255,128,127),
        Navy=Color.FromArgb(13,20,36), Slate=Color.FromArgb(36,47,70);
    static readonly Font Title=Fonts.Ui(16,true), Body=Fonts.Ui(13,false), AgentName=Fonts.Ui(13,true), Small=Fonts.Ui(12,false), Button=Fonts.Ui(12,true);
    readonly System.Windows.Forms.Timer tick=new System.Windows.Forms.Timer();
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    readonly List<KeyValuePair<RectangleF,string>> hits=new List<KeyValuePair<RectangleF,string>>();
    readonly ReviewQueue queue=new ReviewQueue(state);
    readonly Dictionary<string,string> originals=new Dictionary<string,string>();
    readonly Dictionary<string,int> colors=new Dictionary<string,int>();
    readonly Random random=new Random();
    readonly ToolTip tip=new ToolTip{ShowAlways=true};
    List<Agent> shown=new List<Agent>();
    bool stopped,expanded,settings,reviewing,details,over,minimal,hideCursors,shuffle=true,priorDown,oldLeft,oldRight,integrationScope,trustedDown;
    long nextPoll,nextReport,rotateAt,opened=-500,flashAt=-500,closing=-1;
    readonly bool live;
    bool lastIdle,lastStopped;
    float lastScale;
    Rectangle lastArea;
    readonly string installation="Settings unavailable";
    readonly Dictionary<string,Slide> slides=new Dictionary<string,Slide>();
    sealed class Slide { internal float initial,goal; internal long at; }
    // Keep interpolation relative to the monitor centre, not the changing bitmap edge.
    float Position(string key,float goal){
        if(!live||!Motion)return goal;
        long ms=clock.ElapsedMilliseconds;
        Slide slide;
        if(!slides.TryGetValue(key,out slide)){
            slides[key]=new Slide{initial=goal,goal=goal,at=ms};return goal;
        }
        float amount=(float)Math.Pow(Math.Max(0,1-(ms-slide.at)/180d),3);
        float previous=slide.goal+(slide.initial-slide.goal)*amount;
        if(slide.goal!=goal){
            slide.initial=previous;slide.goal=goal;slide.at=ms;
        }
        return previous;
    }
    string selected="",review="",hot="",down="",alert="";
    int start,turn,reviewScroll,listScroll,slots=7;
    float scale=1f,availableWidth=1200,availableHeight=760;
    RectangleF panel,aside;
    Point grab;
    internal static bool Motion {get{return SystemInformation.IsMenuAnimationEnabled;}}
    protected override bool PassThrough {get{return false;}}
    protected override CreateParams CreateParams {get{var cp=base.CreateParams;cp.Parent=IntPtr.Zero;cp.ExStyle|=8;return cp;}}
    internal static Color AgentInk(string name){int i=Array.IndexOf(Palette,name);return Drift.Swatch(i<0?0:i);}
    static Icon TrayFace(){
        using(var bmp=new Bitmap(48,48)){
            using(var g=Graphics.FromImage(bmp))Drift.Face(g,24,24,42,Drift.Swatch(0),"working","",0,0,true);
            IntPtr icon=bmp.GetHicon();
            try{return (Icon)Icon.FromHandle(icon).Clone();}finally{DestroyIcon(icon);}
        }
    }
    void StopAll(){
        Write(control,json.Serialize(new{state="stopped",by="overlay",changed_ms=Now()}));
        stopped=true;Collapse();Poll();Render();
    }
    public static void Run(string seatName){
        bool mine;
        using(var seat=new Mutex(true,seatName,out mine)){
            if(!mine)return;
            try{
                using(var overlay=new Overlay())
                using(var icon=TrayFace())
                using(var menu=new ContextMenuStrip())
                using(var tray=new NotifyIcon{Text="Keebzy",Icon=icon,ContextMenuStrip=menu}){
                    menu.Renderer=new TrayRenderer();menu.ShowImageMargin=false;
                    menu.BackColor=Navy;menu.ForeColor=Ink;menu.Font=AgentName;
                    var summary=menu.Items.Add("Activity",null,(s,e)=>overlay.ShowRoster());
                    var approvals=menu.Items.Add("Review",null,(s,e)=>overlay.OpenReviews(""));
                    menu.Items.Add("Settings",null,(s,e)=>overlay.ShowSettings());
                    var stop=menu.Items.Add("Stop all",null,(s,e)=>{
                        try{if(overlay.stopped)overlay.Render();else overlay.StopAll();}
                        catch{tray.ShowBalloonTip(5000,"Keebzy","Unable to save Stop. Close agent connections.",ToolTipIcon.Error);}
                    });
                    menu.Opening+=(s,e)=>{
                        summary.Text=overlay.stopped?"Stopped":overlay.shown.Count==0?"Idle":"Open roster";
                        approvals.Text="Review requests   "+overlay.queue.items.Count;
                        approvals.Enabled=overlay.queue.items.Count>0;
                        stop.Text=overlay.stopped?"Show Resume":"Stop all";
                        stop.ForeColor=overlay.stopped?Gold:Coral;
                    };
                    tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)overlay.ShowRoster();};
                    tray.Visible=true;
                    try{Application.Run();}finally{tray.Visible=false;}
                }
            }finally{try{File.Delete(status);}catch{}seat.ReleaseMutex();}
        }
    }
    sealed class TrayRenderer : ToolStripProfessionalRenderer {
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
            using(var b=new SolidBrush(e.Item.Selected?Slate:Navy))e.Graphics.FillRectangle(b,new Rectangle(Point.Empty,e.Item.Size));
        }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){e.Graphics.Clear(Navy);}
    }
    static long Now(){return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();}
    internal Overlay(bool observe=true){
        Text="Keebzy agents";
        live=observe;
        try{
            var cfg=json.Deserialize<Map>(Read(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"keebzy.json")));
            string scope=Str(cfg,"mode");
            installation=(scope=="both"?"Chrome + Windows":scope=="desktop"?"Windows":"Chrome")+"  ·  Controller detection  "+Str(cfg,"yield_to");
        }catch{}
        queue.Label=r=>{var a=shown.FirstOrDefault(x=>x.session==r.modeKey);return a==null?r.client:a.label;};
        queue.Accent=r=>{var a=shown.FirstOrDefault(x=>x.session==r.modeKey);return a==null?Gold:a.ink;};
        if(!observe)return;
        var created=Handle;
        minimal=File.Exists(Path.Combine(state,"minimal-badges"));
        hideCursors=File.Exists(Path.Combine(state,"hide-cursors"));
        shuffle=!File.Exists(Path.Combine(state,"ordered-colors"));
        queue.Eligible=r=>shown.Any(a=>a.session==r.modeKey)&&
            (r.helperPid==0||Running(r.helperPid,"KeebzyDesktop"));
        tick.Tick+=(s,e)=>UpdateDesk();
        rotateAt=7000;tick.Interval=35;tick.Start();
        UpdateDesk();
    }
    static bool Running(int pid,string name){
        try{using(var p=Process.GetProcessById(pid))return !p.HasExited&&String.Equals(p.ProcessName,name,StringComparison.OrdinalIgnoreCase);}
        catch{return false;}
    }
    void UpdateDesk(){
        long ms=clock.ElapsedMilliseconds;
        if(!Directory.Exists(state)||File.Exists(Path.Combine(state,"overlay.shutdown"))){Application.ExitThread();return;}
        try{
            if(closing>=0&&ms-closing>=140)Collapse();
            if(GetAsyncKeyState(27)<0&&!stopped&&shown.Any(a=>a.busy))StopAll();
            bool mouse=GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0;
            if(expanded&&mouse&&!priorDown){
                var p=PointToClient(Cursor.Position);
                if(!panel.Contains(p.X/scale,p.Y/scale)&&(!reviewing||!aside.Contains(p.X/scale,p.Y/scale))&&Hit(p)=="")Dismiss();
            }
            priorDown=mouse;
            bool left=GetAsyncKeyState(37)<0,right=GetAsyncKeyState(39)<0;
            if(over&&((left&&!oldLeft)||(right&&!oldRight)))Browse(left?-1:1);
            oldLeft=left;oldRight=right;
            if(ms>=nextPoll){
                Poll();nextPoll=ms+(shown.Count==0&&!expanded?350:200);
                if(ms>=rotateAt){rotateAt=ms+7000;if(!expanded&&!over&&shown.Count>slots)turn++;}
                Render();
            }else if(Motion&&(shown.Count>0||ms-opened<180||closing>=0||slides.Values.Any(x=>ms-x.at<190)))Render();
            if(ms>=nextReport){
                nextReport=ms+1000;
                Write(status,json.Serialize(new{pid=Process.GetCurrentProcess().Id,visible=Visible&&DefaultDesktop(),
                    hwnd=Handle.ToInt64(),agents=shown.Count,stopped=stopped,heartbeat_ms=Now(),colors=colors,
                    hexColors=colors.ToDictionary(kv=>kv.Key,kv=>"#"+(Drift.Swatch(kv.Value).ToArgb()&0xffffff).ToString("x6"))}));
            }
            tick.Interval=Motion&&(ms-opened<190||closing>=0||slides.Values.Any(x=>ms-x.at<190))?28:shown.Count>0&&Motion?65:expanded?60:125;
        }catch{
            // Do not erase a still-valid heartbeat merely because an activity file
            // changed during enumeration. A hidden or unresponsive HWND still fails closed.
            nextReport=nextPoll=0;
            if(!Visible)try{File.Delete(status);}catch{}
        }
    }
    internal static string Read(string path){
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(stream))return reader.ReadToEnd();
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool MoveFileEx(string from,string to,int flags);
    internal static void Write(string path,string body){
        string tmp=path+"."+Guid.NewGuid().ToString("N");
        try{
            File.WriteAllText(tmp,body);
            // A single same-directory rename keeps the heartbeat readable even
            // while concurrent hosts check it before dispatch.
            if(path==status){
                if(!MoveFileEx(tmp,path,1))throw new IOException("Controller heartbeat unavailable");
            }else if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }
        finally{try{File.Delete(tmp);}catch{}}
    }
    static string Str(Map m,string key){object v;return m.TryGetValue(key,out v)&&v is string?(string)v:"";}
    static bool Usable(string color){return Array.IndexOf(Palette,color)>=0;}
    static bool ValidKey(string key){return key!=null&&key.Length==64&&key.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');}
    void SetColor(Agent a,string chosen){
        if(!ValidKey(a.key))return;
        string path=Path.Combine(colorsDir,a.key+".json");
        var rec=json.Deserialize<Map>(Read(path));
        if(chosen!=null)rec["chosen"]=chosen;
        else{rec["chosen"]=null;rec["auto"]=Palette[random.Next(8)];}
        rec["updated_ms"]=Now();
        Write(path,json.Serialize(rec));colors.Remove(a.session);
    }
    void Assign(){
        var live=new HashSet<string>(shown.Select(x=>x.session));
        foreach(var k in colors.Keys.Where(k=>!live.Contains(k)).ToArray()){colors.Remove(k);originals.Remove(k);}
        foreach(var key in slides.Keys.Where(k=>k!="width"&&!live.Contains(k)).ToArray())slides.Remove(key);
        if(colors.Count!=shown.Count)nextReport=0;
        var occupied=new HashSet<int>();
        foreach(var a in shown.OrderByDescending(x=>x.custom).ThenByDescending(x=>colors.ContainsKey(x.session)).ThenBy(x=>x.session)){
            int i;
            bool stable=colors.TryGetValue(a.session,out i)&&originals[a.session]==a.color&&(!a.custom||Palette[i%8]==a.color);
            if(!stable)i=Math.Max(0,Array.IndexOf(Palette,a.color));
            originals[a.session]=a.color;
            if(!stable&&!a.custom&&occupied.Count<8&&occupied.Contains(i)){
                int n=shuffle?random.Next(8):0;
                while(occupied.Contains(n))n=(n+3)%8;
                i=n;
            }
            while(!occupied.Add(i))i+=8;
            if(!stable||colors[a.session]!=i)nextReport=0;
            colors[a.session]=i;a.ink=Drift.Swatch(i);
        }
    }
    void Poll(){
        string anchor=shown.Count>start?shown[start].session:null;
        var active=new List<Agent>();
        if(Directory.Exists(activity))foreach(var file in Directory.EnumerateFiles(activity,"*.json")){
            int pid;
            if(!int.TryParse(Path.GetFileNameWithoutExtension(file),out pid)||!Running(pid,"keebzy"))continue;
            try{
                var doc=json.Deserialize<Map>(Read(file));
                foreach(Map m in (System.Collections.ArrayList)doc["agents"]){
                    string session=Str(m,"modeKey");
                    Guid id;
                    if(!Guid.TryParseExact(session,"D",out id)||File.Exists(Path.Combine(state,"ended",session)))continue;
                    var a=new Agent{label=Str(m,"label"),color=Str(m,"color"),route=Str(m,"route"),action=Str(m,"action"),
                        target=Str(m,"target"),key=Str(m,"agentKey"),busy=Equals(m["busy"],true),changed=Convert.ToInt64(m["changed_ms"]),
                        session=session,integration=Str(m,"modeIntegration"),paused=File.Exists(Path.Combine(state,"paused",session))};
                    try{
                        if(ValidKey(a.key)){
                            var rec=json.Deserialize<Map>(Read(Path.Combine(colorsDir,a.key+".json")));
                            var chosen=Str(rec,"chosen");a.custom=Usable(chosen);
                            if(a.custom)a.color=chosen;else if(Usable(Str(rec,"auto")))a.color=Str(rec,"auto");
                        }
                    }catch{}
                    active.Add(a);
                }
            }catch{}
        }
        try{stopped=File.Exists(control)&&Str(json.Deserialize<Map>(Read(control)),"state")!="running";}catch{stopped=true;}
        shown=active;
        // A killed UI Automation helper cannot run its review cleanup. Retire only its
        // known files. Browser reviews have a separate lifecycle and no helper PID.
        var reviews=Path.Combine(state,"reviews");
        if(Directory.Exists(reviews))foreach(var file in Directory.EnumerateFiles(reviews,"*.json")){
            try{
                var r=json.Deserialize<Review>(Read(file));
                if(r.helperPid>0&&r.kind=="desktop"&&r.id==Path.GetFileNameWithoutExtension(file)&&!Running(r.helperPid,"KeebzyDesktop")){
                    File.Delete(file);File.Delete(Path.ChangeExtension(file,".decision"));
                }
            }catch{}
        }
        queue.Refresh();
        string pointer="";
        if(File.Exists(Path.Combine(state,"pointer.json")))try{
            var cur=json.Deserialize<Map>(Read(Path.Combine(state,"pointer.json")));
            if(Now()<Convert.ToInt64(cur["until"]))pointer=Str(cur,"session");
        }catch{}
        foreach(var a in shown){
            a.review=queue.items.Where(r=>r.modeKey==a.session).OrderBy(r=>r.granted).FirstOrDefault();
            a.pointer=!stopped&&!a.paused&&a.session==pointer;
        }
        shown=shown.Where(a=>a.busy||a.paused||a.review!=null||Now()-a.changed<60000)
            .OrderBy(a=>a.Priority).ThenByDescending(a=>a.changed).ThenBy(a=>a.session,StringComparer.Ordinal).ToList();
        if(!shown.Any(a=>a.session==selected))selected="";
        if(expanded&&anchor!=null&&shown.Any(x=>x.session==anchor))start=shown.FindIndex(a=>a.session==anchor);
        start=Math.Max(0,Math.Min(start,shown.Count-1));
        Assign();
    }
    List<Agent> Faces(){
        if(shown.Count<=slots)return shown.ToList();
        var fixedSet=shown.Where(a=>a.Waiting||a.pointer).ToList();
        var ordinary=shown.Except(fixedSet).ToList();
        int limit=Math.Min(fixedSet.Count,slots-(ordinary.Count>0?1:0));
        var faces=fixedSet.Take(limit).ToList();
        var pointer=fixedSet.FirstOrDefault(a=>a.pointer);
        if(pointer!=null&&limit>0&&!faces.Contains(pointer))faces[limit-1]=pointer;
        if(ordinary.Count>0){
            int count=slots-faces.Count;
            for(int i=0;i<count;i++)faces.Add(ordinary[((turn%ordinary.Count+ordinary.Count)*count+i)%ordinary.Count]);
        }
        return faces;
    }
    void Render(){
        var area=Screen.PrimaryScreen.WorkingArea;
        uint dpi=GetDpiForWindow(Handle);
        scale=dpi>=96&&dpi<=768?dpi/96f:1;
        availableWidth=area.Width/scale;availableHeight=area.Height/scale;
        bool idle=!expanded&&shown.Count==0&&queue.items.Count==0&&!slides.Values.Any(x=>clock.ElapsedMilliseconds-x.at<200);
        if(idle&&lastIdle&&lastStopped==stopped&&lastArea==area&&lastScale==scale&&Visible){
            // Retain the last layered bitmap. Idle heartbeats do not need new
            // GDI surfaces or a new z-order on every poll.
            if(clock.ElapsedMilliseconds>=nextReport)SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,0x13);
            return;
        }
        using(var bmp=Draw())PaintAt(bmp,new Point(area.Left+(area.Width-bmp.Width)/2,area.Top));
        lastIdle=idle&&!slides.Values.Any(x=>clock.ElapsedMilliseconds-x.at<200);
        lastStopped=stopped;lastScale=scale;lastArea=area;
    }
    internal static GraphicsPath Shape(RectangleF r,float radius){
        var p=new GraphicsPath();float d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);
        p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;
    }
    static void Box(Graphics g,RectangleF r,float radius,Color c){
        using(var path=Shape(r,radius))using(var b=new SolidBrush(c))g.FillPath(b,path);
    }
    static void Panel(Graphics g,RectangleF r,float radius){
        for(int i=6;i>=2;i-=2){
            var shadow=r;shadow.Inflate(i,i);shadow.Offset(0,2);
            Box(g,shadow,radius+i,Color.FromArgb(16,4,8,21));
        }
        using(var path=Shape(r,radius)){
            using(var b=new LinearGradientBrush(r,Color.FromArgb(32,42,65),Color.FromArgb(10,16,30),85))g.FillPath(b,path);
            using(var pen=new Pen(Color.FromArgb(78,115,141,193),1))g.DrawPath(pen,path);
        }
    }
    static void Label(Graphics g,string text,Font font,Color color,RectangleF r,bool center=false){
        using(var f=new StringFormat(StringFormatFlags.NoWrap){Trimming=StringTrimming.EllipsisCharacter,LineAlignment=StringAlignment.Center,Alignment=center?StringAlignment.Center:StringAlignment.Near})
        using(var b=new SolidBrush(color))g.DrawString(text,font,b,r,f);
    }
    void HitBox(RectangleF r,string id){hits.Add(new KeyValuePair<RectangleF,string>(r,id));}
    void Chip(Graphics g,string name,string id,RectangleF r,bool on=false){
        Box(g,r,10,on?Gold:hot==id?Color.FromArgb(54,70,103):Slate);
        Label(g,name,Button,on?Navy:Ink,r,true);HitBox(r,id);
    }
    static string Name(string mode){return mode=="autopilot"?"Autopilot":mode=="passenger"?"Passenger":"Copilot";}
    string Expression(Agent a){
        if(stopped)return "stopped";
        if(a.paused)return "paused";
        if(a.Waiting)return "approval";
        if(!a.busy)return Now()-a.changed<2500?"done":"thinking";
        string x=a.action.ToLowerInvariant();
        if(x.Contains("reconnect"))return "reconnecting";
        if(x.Contains("wait"))return "waiting";
        if(x.Contains("read")||x.Contains("finding"))return "reading";
        if(x.Contains("typ")||x.Contains("fill"))return "typing";
        return "working";
    }
    void Face(Graphics g,Agent a,float x,float y,float size,bool hit){
        string expression=Expression(a);
        string badge=a.Waiting?"approval":a.paused||stopped?"paused":a.pointer?"pointer":
            expression=="reconnecting"?"recovery":expression=="done"?"done":minimal?"":a.route=="desktop"?"desktop":"browser";
        Drift.Face(g,x,y,size,a.ink,expression,badge,a.session.GetHashCode(),clock.ElapsedMilliseconds,!Motion);
        if(hit){
            if(a.Waiting)HitBox(new RectangleF(x+3,y+3,23,23),"review:"+a.review.id);
            HitBox(new RectangleF(x-size/2,y-size/2,size,size),"face:"+a.session);
        }
    }
    void Circle(Graphics g,float x,float y,Color top,Color bottom,string type){
        var r=new RectangleF(x,y,40,40);
        using(var b=new LinearGradientBrush(r,top,bottom,85))g.FillEllipse(b,r);
        using(var edge=new Pen(Color.FromArgb(105,Color.White)))g.DrawEllipse(edge,r);
        using(var p=new Pen(Navy,2.4f){StartCap=LineCap.Round,EndCap=LineCap.Round}){
            if(type=="stop")Box(g,new RectangleF(x+14,y+14,12,12),3,Color.FromArgb(94,13,26));
            else if(type=="resume"){
                using(var brush=new SolidBrush(Navy))g.FillPolygon(brush,new[]{new PointF(x+15,y+12),new PointF(x+28,y+20),new PointF(x+15,y+28)});
            }else if(type=="reviews"){
                for(int i=0;i<=6;i+=6)g.DrawLines(p,new[]{new PointF(x+9+i,y+20),new PointF(x+14+i,y+25),new PointF(x+24+i,y+15)});
                int pending=queue.items.Count(q=>!q.granted);
                if(pending>0){
                    var count=new RectangleF(x+22,y+23,23,19);
                    Box(g,count,10,Gold);count.Inflate(-1,-1);Box(g,count,10,Navy);
                    Label(g,pending.ToString(),Small,Gold,count,true);
                }
            }else Label(g,"+"+(shown.Count-slots),AgentName,Ink,r,true);
        }
        HitBox(r,type);
    }
    Bitmap Draw(){
        hits.Clear();
        bool bulk=queue.items.Count(x=>!x.granted)>1;
        float reserved=92+(stopped?84:0)+(bulk?48:0)+48;
        slots=Math.Max(1,Math.Min(7,(int)((availableWidth-reserved)/46)));
        var faces=Faces();
        bool overflow=shown.Count>slots;
        float gap=over?46:39,facesW=faces.Count==0?0:40+(faces.Count-1)*gap;
        float pillW=22+facesW+(stopped?84:faces.Count==0?54:0)+(overflow?48:0)+(bulk?48:0)+50;
        float finalW=pillW;
        pillW=Position("width",pillW);
        // Keep Stop and Resume fully visible while the faces move into position.
        bool wide=reviewing&&availableWidth>2*W+52;
        float width=Math.Max(pillW,expanded?wide?2*W+12:W:0)+2*Pad;
        float panelHeight=expanded?Math.Min(availableHeight-110,settings?398:reviewing?(review==""?438:380):
            Math.Max(128,74+shown.Count*RowH+(selected==""?0:152))):0;
        float offset=Motion&&expanded?(float)(6*Math.Pow(Math.Max(0,1-(clock.ElapsedMilliseconds-opened)/140d),2)):0;
        bool stacked=reviewing&&!wide&&availableHeight>=570;
        float cardHeight=stacked?Math.Min(395,availableHeight-274):panelHeight;
        if(stacked)panelHeight=Math.Min(availableHeight-122-cardHeight,Math.Max(120,74+shown.Count*RowH));
        panel=new RectangleF((width-(wide?2*W+12:W))/2,82+offset+(stacked?cardHeight+12:0),W,panelHeight);
        aside=new RectangleF(wide?panel.Right+12:panel.X,82+offset,W,cardHeight);
        var bmp=new Bitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling((expanded?panel.Bottom+Pad:PillH+Pad*2)*scale),PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(bmp)){
            g.ScaleTransform(scale,scale);g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            var pill=new RectangleF((width-pillW)/2,Pad,pillW,PillH);
            Panel(g,pill,31);
            float x=pill.X+11,y=pill.Y+11;
            if(stopped||faces.Count==0){
                float w=stopped?84:54;
                Label(g,stopped?"Stopped":"Idle",AgentName,stopped?Coral:Muted,new RectangleF(x,y,w,40),true);
                x+=w;
            }
            foreach(var a in faces){
                float goal=x+20-pill.Left-finalW/2;
                float centre=width/2+Position(a.session,goal);
                if(centre+20<=pill.Right-50&&centre-20>=pill.Left)Face(g,a,centre,y+20,40,true);
                x+=gap;
            }
            if(faces.Count>0)x+=40-gap;
            x+=9+pillW-finalW;
            if(overflow){Circle(g,x,y,Color.FromArgb(66,81,115),Navy,"more");x+=48;}
            if(bulk){Circle(g,x,y,Color.FromArgb(255,240,193),Color.FromArgb(250,191,87),"reviews");x+=48;}
            if(stopped)Circle(g,x,y,Color.FromArgb(255,238,186),Color.FromArgb(245,184,77),"resume");
            else Circle(g,x,y,Color.FromArgb(255,168,158),Color.FromArgb(255,101,103),"stop");
            HitBox(pill,"pill");
            if(expanded){
                if(closing>=0){
                    float h=(panel.Bottom-aside.Y)*Math.Max(0,1-(clock.ElapsedMilliseconds-closing)/140f);
                    g.SetClip(new RectangleF(0,aside.Y,width,h));
                }
                if(settings)DrawSettings(g);
                else if(wide||stacked||!reviewing)DrawRoster(g);
                if(reviewing){
                    var save=g.Save();g.TranslateTransform(aside.X,aside.Y);
                    queue.Draw(g,review,aside.Height,reviewScroll,details);
                    foreach(var pair in queue.Hits){var r=pair.Key;r.Offset(aside.X,aside.Y);HitBox(r,"q:"+pair.Value);}
                    g.Restore(save);
                }
            }
        }
        return bmp;
    }

    void DrawSettings(Graphics g){
        Panel(g,panel,20);
        float x=panel.X+16,y=panel.Y+12;
        Label(g,"Settings",Title,Ink,new RectangleF(x,y,200,32));
        Chip(g,"Close","close",new RectangleF(x+284,y,60,31));
        var d=ModePolicy.Read(modes,"","");
        Label(g,"Default mode",Button,Muted,new RectangleF(x,y+42,345,23));
        for(int i=0;i<3;i++)Chip(g,Name(Modes[i]),"default:"+Modes[i],new RectangleF(x+i*116,y+69,110,45),Modes[i]==d.mode);
        Label(g,!d.valid?"Invalid owner policy. Read-only until repaired.":d.mode=="copilot"?"Review consequential actions.":d.mode=="passenger"?"Inspect existing tabs and windows only.":"Run authorized tasks without Keebzy prompts.",Body,Muted,new RectangleF(x,y+120,344,24));
        Label(g,"Session and integration choices take priority.",Small,Muted,new RectangleF(x,y+143,344,20));
        string[] names={"Randomize colors","Agent cursors","Persistent badges"};
        string[] ids={"shuffle","cursors","badges"};
        bool[] values={shuffle,!hideCursors,!minimal};
        for(int i=0;i<3;i++){
            float t=y+176+i*49;
            Label(g,names[i],AgentName,Ink,new RectangleF(x,t,200,32));
            if(i==0&&shuffle)Chip(g,"Shuffle","randomize",new RectangleF(x+196,t,74,30));
            Chip(g,values[i]?"On":"Off",ids[i],new RectangleF(x+283,t,60,30),values[i]);
        }
        Label(g,installation,Small,Muted,new RectangleF(x,y+316,344,22));
        Label(g,alert!=""?alert:"Manage website access in the Chrome popup.",Small,alert!=""?Coral:Muted,new RectangleF(x,y+340,344,22));
    }
    void DrawRoster(Graphics g){
        Panel(g,panel,20);
        float x=panel.X+14,y=panel.Y+12;
        Label(g,"Agents",Title,Ink,new RectangleF(x,y,108,30));
        Chip(g,"Settings","settings",new RectangleF(x+201,y,83,30));
        Chip(g,"Close","close",new RectangleF(x+290,y,57,30));
        y+=45;
        if(live&&Motion&&selected!="")y+=(float)(18*Math.Pow(Math.Max(0,1-(clock.ElapsedMilliseconds-flashAt)/180d),2));
        if(shown.Count==0)Label(g,"Idle",Body,Muted,new RectangleF(x,y,320,30));
        for(int i=start;i<shown.Count&&y+RowH<=panel.Bottom-4;i++){
            var a=shown[i];
            bool open=selected==a.session;
            if(open){
                var tint=Color.FromArgb(Motion?30+(int)(65*Math.Max(0,1-(clock.ElapsedMilliseconds-flashAt)/530d)):30,a.ink);
                Box(g,new RectangleF(x-3,y,348,RowH-2),11,tint);
            }
            Face(g,a,x+20,y+26,29,false);
            Label(g,a.label,AgentName,Ink,new RectangleF(x+46,y+5,164,22));
            Label(g,a.route=="desktop"?"Windows":"Chrome",Small,Muted,new RectangleF(x+212,y+5,68,22));
            string detail=stopped?"Stopped":a.paused?"Paused":a.Waiting?"Waiting for approval":a.busy?a.action:"Thinking";
            if(a.target!="")detail+="  ·  "+a.target;
            Label(g,detail,Small,Muted,new RectangleF(x+46,y+27,216,20));
            if(a.review!=null)Chip(g,a.review.granted?"Progress":"Review","review:"+a.review.id,new RectangleF(x+270,y+10,72,32),a.Waiting);
            else if(!open)Chip(g,a.paused?"Resume":"Pause","pause:"+a.session,new RectangleF(x+270,y+10,72,32));
            HitBox(new RectangleF(x,y,265,RowH),"row:"+a.session);
            y+=RowH;
            if(open&&y+146<=panel.Bottom){
                var policy=ModePolicy.Read(modes,integrationScope?"":a.session,a.integration);
                Label(g,Name(policy.mode)+"  ·  "+policy.source+"  ·  "+a.integration,Small,Gold,new RectangleF(x+5,y,227,23));
                if(a.integration!="")Chip(g,integrationScope?"Integration":"Session","switch",new RectangleF(x+236,y-1,104,24),integrationScope);
                string[] opts={"inherit","autopilot","copilot","passenger"};
                for(int j=0;j<4;j++)Chip(g,j==0?"Default":Name(opts[j]),"mode:"+opts[j],new RectangleF(x+5+j*85,y+27,80,30),j==0?policy.source!=(integrationScope?"integration":"session"):policy.source==(integrationScope?"integration":"session")&&policy.mode==opts[j]);
                for(int j=0;j<8;j++){
                    float sx=x+16+j*33,cy=y+80;
                    using(var brush=new SolidBrush(Drift.Swatch(j)))g.FillEllipse(brush,sx-9,cy-9,18,18);
                    if(a.custom&&a.color==Palette[j])using(var pen=new Pen(Ink,1.5f))g.DrawEllipse(pen,sx-12,cy-12,24,24);
                    HitBox(new RectangleF(sx-14,cy-14,28,28),"color:"+Palette[j]);
                }
                Chip(g,"Auto","color:auto",new RectangleF(x+272,y+66,68,28),!a.custom);
                Chip(g,a.paused?"Resume":"Pause","pause:"+a.session,new RectangleF(x+5,y+103,85,29));
                Chip(g,"End session","end:"+a.session,new RectangleF(x+232,y+103,108,29));
                y+=146;
            }
        }
        if(shown.Count>1&&shown.Count*RowH>panel.Height-50){
            float h=Math.Max(16,(panel.Height-66)*(panel.Height-66)/(RowH*shown.Count));
            Box(g,new RectangleF(panel.Right-11,panel.Y+53+start*(panel.Height-66-h)/Math.Max(1,shown.Count-1),3,h),2,Muted);
        }
    }
    string Hit(Point p){
        PointF at=new PointF(p.X/scale,p.Y/scale);
        foreach(var pair in hits)if(pair.Key.Contains(at))return pair.Value;
        return "";
    }
    void Browse(int delta){
        if(!expanded){turn+=delta;rotateAt=clock.ElapsedMilliseconds+7000;}
        else if(reviewing&&aside.Contains(PointToClient(Cursor.Position).X/scale,PointToClient(Cursor.Position).Y/scale))
            reviewScroll=Math.Max(0,Math.Min(queue.MaxScroll,reviewScroll+delta*60));
        else start=Math.Max(0,Math.Min(shown.Count-1,start+delta));
        Render();
    }
    protected override void OnMouseWheel(MouseEventArgs e){Browse(e.Delta>0?-1:1);}
    protected override void OnMouseMove(MouseEventArgs e){
        base.OnMouseMove(e);bool changed=!over;over=true;
        string h=Hit(e.Location);
        if(h!=hot){
            hot=h;Cursor=h!=""?Cursors.Hand:Cursors.Default;
            string name=h=="stop"?"Stop all · Esc":h=="resume"?"Resume":h=="more"?"All agents":h=="reviews"?"Review pending requests":"";
            if(h.StartsWith("face:")){var a=shown.FirstOrDefault(x=>x.session==h.Substring(5));if(a!=null)name=a.label;}
            AccessibleName=name==""?"Keebzy agents":name;
            tip.SetToolTip(this,name);
        }
        if(changed&&!expanded)Render();
    }
    protected override void OnMouseLeave(EventArgs e){
        base.OnMouseLeave(e);over=false;hot="";if(!expanded)Render();
    }
    void Dismiss(){
        if(Motion){closing=clock.ElapsedMilliseconds;tick.Interval=28;}
        else Collapse();
    }
    void Collapse(){closing=-1;expanded=reviewing=settings=details=false;review="";selected="";reviewScroll=listScroll=0;}
    void ShowRoster(){
        closing=-1;if(!expanded)opened=clock.ElapsedMilliseconds;
        settings=false;expanded=true;if(availableWidth<=2*W+52)reviewing=false;Render();
    }
    void ShowSettings(){expanded=settings=true;reviewing=false;alert="";Render();}
    void OpenReviews(string id){
        if(!reviewing||id=="")queue.Open();else queue.Include(id);
        reviewing=expanded=true;settings=false;details=false;reviewScroll=listScroll=0;
        review=id==""&&queue.items.Count==1?queue.items[0].id:id;Render();
    }
    void Toggle(string key,bool enabled){
        var file=Path.Combine(state,key);
        if(enabled)Write(file,"1");else File.Delete(file);
    }
    void HandleReview(string action){
        if(action=="close"){reviewing=false;return;}
        if(action=="back"){review="";reviewScroll=listScroll;return;}
        if(action=="refresh"){queue.Open();reviewScroll=0;return;}
        if(action=="details"){details=!details;if(!details)reviewScroll=0;return;}
        if(action.StartsWith("open:")){review=action.Substring(5);listScroll=reviewScroll;reviewScroll=0;details=false;return;}
        if(queue.Decide(action)){
            reviewScroll=listScroll;review="";details=false;
            if(queue.items.Count==0)reviewing=false;
        }
    }
    protected override void OnMouseDown(MouseEventArgs e){
        base.OnMouseDown(e);down=Hit(e.Location);grab=e.Location;trustedDown=Hardware();
    }
    protected override void OnMouseUp(MouseEventArgs e){
        base.OnMouseUp(e);
        if(e.Button!=MouseButtons.Left)return;
        string h=Hit(e.Location);
        if(h=="stop"&&down=="stop"){
            try{StopAll();}catch{try{File.Delete(status);}catch{}Application.ExitThread();}
            return;
        }
        if(Math.Abs(grab.X-e.X)>30*scale){Browse(grab.X>e.X?1:-1);return;}
        if(closing>=0||h!=down||!trustedDown||!Hardware())return;
        trustedDown=false;
        try{
            if(h=="resume"&&stopped)Write(control,json.Serialize(new{state="running",by="overlay",changed_ms=Now()}));
            else if(h=="pill"||h=="close"){if(expanded)Dismiss();else ShowRoster();}
            else if(h=="more"){start=0;ShowRoster();}
            else if(h=="settings")ShowSettings();
            else if(h=="reviews")OpenReviews("");
            else if(h.StartsWith("review:"))OpenReviews(h.Substring(7));
            else if(h.StartsWith("q:"))HandleReview(h.Substring(2));
            else if(h.StartsWith("face:")||h.StartsWith("row:")){
                string token=h.Substring(h.IndexOf(':')+1);
                integrationScope=false;
                selected=h.StartsWith("row:")&&selected==token?"":token;flashAt=clock.ElapsedMilliseconds;
                if(selected!="")start=Math.Max(0,shown.FindIndex(a=>a.session==selected));
                ShowRoster();
            }else if(h.StartsWith("pause:")||h.StartsWith("end:")){
                var a=shown.FirstOrDefault(x=>x.session==h.Substring(h.IndexOf(':')+1));
                if(a!=null){
                    string scope=h.StartsWith("pause:")?"paused":"ended";
                    Directory.CreateDirectory(Path.Combine(state,scope));
                    Toggle(Path.Combine(scope,a.session),scope=="ended"||!a.paused);
                }
            }else if(h.StartsWith("color:")){
                var a=shown.FirstOrDefault(x=>x.session==selected);
                if(a!=null)SetColor(a,h=="color:auto"?null:h.Substring(6));
            }else if(h=="switch"){integrationScope=!integrationScope;
            }else if(h.StartsWith("default:")||h.StartsWith("mode:")){
                bool global=h.StartsWith("default:");
                string value=h.Substring(h.IndexOf(':')+1);
                var a=shown.FirstOrDefault(x=>x.session==selected);
                string key=global||a==null?"":integrationScope?a.integration:selected;
                if(!ModePolicy.Set(modes,global?"default":integrationScope?"integrations":"sessions",key,value=="inherit"?null:value)){
                    ShowSettings();alert="Policy unavailable. No mode was changed.";
                }
            }else if(h=="badges"){minimal=!minimal;Toggle("minimal-badges",minimal);}
            else if(h=="cursors"){hideCursors=!hideCursors;Toggle("hide-cursors",hideCursors);}
            else if(h=="shuffle"){shuffle=!shuffle;Toggle("ordered-colors",!shuffle);}
            else if(h=="randomize")foreach(var a in shown.Where(x=>!x.custom))SetColor(a,null);
            Poll();Render();
        }catch{System.Media.SystemSounds.Exclamation.Play();}
    }
}
