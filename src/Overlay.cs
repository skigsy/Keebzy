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
        public string label,color,route,action,title,key,session,integration,outcome;
        public int pid;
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
    const float W=376, RowH=58, PillH=56, Pad=10;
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
    bool hidden=true,closedHold,context,bottom,reduced,stopFailed;
    string confirmation="";
    long confirmAt=-1;
    int focusIndex=-1;
    bool oldMenuKey,oldUp,oldDown,oldEnter;
    readonly string installation="Settings unavailable";
    readonly Dictionary<string,Slide> slides=new Dictionary<string,Slide>();
    sealed class Slide { internal float initial,goal; internal long at; }
    // Keep interpolation relative to the monitor centre, not the changing bitmap edge.
    float Position(string key,float goal){
        if(!live||!Animate)return goal;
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
    bool Animate {get{return !reduced&&Motion;}}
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
    bool StopAll(){
        try{
            long epoch=Now();
            Write(control,json.Serialize(new{state="stopped",by="overlay",changed_ms=epoch}));
            var result=json.Deserialize<Map>(Read(control));
            if(Str(result,"state")!="stopped"||Convert.ToInt64(result["changed_ms"])!=epoch)throw new IOException();
            stopped=true;stopFailed=false;alert="";Collapse();Poll();Render();nextReport=0;
            return true;
        }catch{
            stopFailed=true;alert="Stop failed. Close agent connections.";
            try{File.Delete(status);}catch{}
            Restore();OpenMenu();return false;
        }
    }
    public static void Run(string seatName){
        bool mine;
        using(var seat=new Mutex(true,seatName,out mine)){
            if(!mine)return;
            try{
                using(var overlay=new Overlay())
                using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,seatName+".Wake"))
                using(var icon=TrayFace())
                using(var menu=new ContextMenuStrip())
                using(var tray=new NotifyIcon{Text="Keebzy",Icon=icon,ContextMenuStrip=menu}){
                    menu.Renderer=new TrayRenderer();menu.ShowImageMargin=false;
                    menu.BackColor=Navy;menu.ForeColor=Ink;menu.Font=AgentName;
                    var summary=menu.Items.Add("Activity",null,(s,e)=>overlay.ShowRoster());
                    var approvals=menu.Items.Add("Review",null,(s,e)=>overlay.OpenReviews(""));
                    menu.Items.Add("Settings",null,(s,e)=>overlay.ShowSettings());
                    var stop=menu.Items.Add("Stop all",null,(s,e)=>{
                        try{if(overlay.stopped)overlay.ShowRoster();else overlay.StopAll();}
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
                    // All clients publish before signaling. Queue at most one refresh,
                    // otherwise bursts of BeginInvoke callbacks can starve the UI timer.
                    int queued=0;
                    var wakeListener=ThreadPool.RegisterWaitForSingleObject(wake,(s,e)=>{
                        if(Interlocked.Increment(ref queued)!=1)return;
                        try{overlay.BeginInvoke((Action)(()=>{
                            try{overlay.nextPoll=0;overlay.UpdateDesk();}
                            finally{
                                // Catch publications arriving during the poll on the next UI tick.
                                if(Interlocked.Exchange(ref queued,0)>1)overlay.nextPoll=0;
                            }
                        }));}
                        catch(InvalidOperationException){Interlocked.Exchange(ref queued,0);}
                    },null,Timeout.Infinite,false);
                    try{Application.Run();}finally{wakeListener.Unregister(null);tray.Visible=false;}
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
        bottom=File.Exists(Path.Combine(state,"bottom"));
        reduced=File.Exists(Path.Combine(state,"reduce-motion"));
        queue.Eligible=r=>shown.Any(a=>a.session==r.modeKey)&&
            (r.helperPid==0||Running(r.helperPid,"KeebzyDesktop"));
        tick.Tick+=(s,e)=>UpdateDesk();
        rotateAt=7000;tick.Interval=35;tick.Start();
        UpdateDesk();
    }
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr process);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr process,uint ms);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr process,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(IntPtr process,int flags,System.Text.StringBuilder path,ref int size);
    // Avoid .NET Framework process enumeration on the UI thread. Check identity,
    // lifetime and PID reuse on the same handle, even during a burst of new clients.
    [ThreadStatic] static System.Text.StringBuilder imagePath;
    static bool Running(int pid,string name,long published=long.MaxValue){
        const uint QueryLimitedInformation=0x1000, Synchronize=0x100000, WaitTimeout=258;
        var process=OpenProcess(QueryLimitedInformation|Synchronize,false,pid);
        if(process==IntPtr.Zero)return false;
        try{
            long created,exited,kernel,user;
            if(!GetProcessTimes(process,out created,out exited,out kernel,out user)||
               DateTimeOffset.FromFileTime(created).ToUnixTimeMilliseconds()>published)return false;
            var path=imagePath??(imagePath=new System.Text.StringBuilder(32768));
            int size=path.Capacity;
            return QueryFullProcessImageName(process,0,path,ref size)&&
                String.Equals(Path.GetFileName(path.ToString()),name+".exe",StringComparison.OrdinalIgnoreCase)&&
                WaitForSingleObject(process,0)==WaitTimeout;
        }finally{CloseHandle(process);}
    }
    void UpdateDesk(){
        long ms=clock.ElapsedMilliseconds;
        if(!Directory.Exists(state)||File.Exists(Path.Combine(state,"overlay.shutdown"))){Application.ExitThread();return;}
        try{
            if(closing>=0&&ms-closing>=140)Collapse();
            if(GetAsyncKeyState(27)<0&&!stopped&&shown.Count>0)StopAll();
            if(!hidden)MenuKeys();
            bool mouse=GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0;
            if(expanded&&mouse&&!priorDown){
                var p=PointToClient(Cursor.Position);
                if(!panel.Contains(p.X/scale,p.Y/scale)&&(!reviewing||!aside.Contains(p.X/scale,p.Y/scale))&&Hit(p)=="")Dismiss();
            }
            priorDown=mouse;
            bool left=GetAsyncKeyState(37)<0,right=GetAsyncKeyState(39)<0;
            if(over&&!context&&((left&&!oldLeft)||(right&&!oldRight)))Browse(left?-1:1);
            oldLeft=left;oldRight=right;
            if(ms>=nextPoll){
                Poll();nextPoll=ms+(shown.Count==0&&!expanded?350:200);
                if(ms>=rotateAt){rotateAt=ms+7000;if(!expanded&&!over&&shown.Count>slots)turn++;}
                Render();
            }else if(confirmAt>=0||Animate&&(shown.Count>0||ms-opened<180||closing>=0||slides.Values.Any(x=>ms-x.at<190)))Render();
            if(ms>=nextReport){
                nextReport=ms+1000;
                Write(status,json.Serialize(new{pid=Process.GetCurrentProcess().Id,visible=Visible&&!hidden&&!stopFailed&&DefaultDesktop(),
                    hidden=hidden,phase=hidden?"hidden":confirmAt>=0?confirmation:stopped?"stopped":shown.Count>0?"active":"idle",
                    hwnd=Handle.ToInt64(),agents=shown.Count,stopped=stopped,heartbeat_ms=Now(),colors=colors,
                    hexColors=colors.ToDictionary(kv=>kv.Key,kv=>"#"+(Drift.Swatch(kv.Value).ToArgb()&0xffffff).ToString("x6"))}));
            }
            tick.Interval=Animate&&(ms-opened<190||closing>=0||confirmAt>=0||slides.Values.Any(x=>ms-x.at<190))?24:context?32:shown.Count>0&&Animate?65:expanded?60:125;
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
        var previous=shown;
        var ended=new Dictionary<string,string>();
        var active=new List<Agent>();
        if(Directory.Exists(activity))foreach(var file in Directory.EnumerateFiles(activity,"*.json")){
            int pid;
            if(!int.TryParse(Path.GetFileNameWithoutExtension(file),out pid))continue;
            try{
                var doc=json.Deserialize<Map>(Read(file));
                if(Convert.ToInt32(doc["pid"])!=pid)continue;
                // A stale file left after a crash does not belong to a reused PID.
                if(!Running(pid,"keebzy",checked(Convert.ToInt64(doc["started_ms"])+100)))continue;
                object values;
                if(doc.TryGetValue("retired",out values)&&values is Map)
                    foreach(var pair in (Map)values)ended[pair.Key]=pair.Value as string;
                foreach(Map m in (System.Collections.ArrayList)doc["agents"]){
                    string session=Str(m,"modeKey");
                    Guid id;
                    if(!Guid.TryParseExact(session,"D",out id))continue;
                    if(File.Exists(Path.Combine(state,"ended",session))){ended[session]="ended";continue;}
                    var a=new Agent{label=Str(m,"label"),color=Str(m,"color"),route=Str(m,"route"),action=Str(m,"action"),
                        pid=pid,title=Str(m,"title"),outcome=Str(m,"outcome"),key=Str(m,"agentKey"),busy=Equals(m["busy"],true),changed=Convert.ToInt64(m["changed_ms"]),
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
            }catch{
                // A concurrent atomic replacement is not a task boundary.
                if(Running(pid,"keebzy"))
                    active.AddRange(previous.Where(a=>a.pid==pid&&active.All(b=>b.session!=a.session)));
            }
        }
        bool wasStopped=stopped;
        try{stopped=File.Exists(control)&&Str(json.Deserialize<Map>(Read(control)),"state")!="running";}catch{stopped=true;}
        // Publish external Stop and Resume on the same refresh as the redraw.
        if(stopped!=wasStopped)nextReport=0;
        minimal=File.Exists(Path.Combine(state,"minimal-badges"));
        hideCursors=File.Exists(Path.Combine(state,"hide-cursors"));
        shuffle=!File.Exists(Path.Combine(state,"ordered-colors"));
        bottom=File.Exists(Path.Combine(state,"bottom"));
        reduced=File.Exists(Path.Combine(state,"reduce-motion"));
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
        shown=shown.OrderBy(a=>a.Priority).ThenByDescending(a=>a.changed).ThenBy(a=>a.session,StringComparer.Ordinal).ToList();
        if(!stopped)closedHold=false;
        if(stopFailed||stopped&&!closedHold||shown.Count>0&&!stopped){
            Restore();
        }else if(!stopped&&!hidden&&(previous.Count>0||wasStopped)){
            var reasons=previous.Select(a=>ended.ContainsKey(a.session)?ended[a.session]:"disconnected").ToList();
            string status=reasons.Contains("uncertain")?"Check result":reasons.Contains("cancelled")?"Cancelled":
                reasons.Contains("failed")?"Task failed":reasons.Contains("disconnected")?"Disconnected":
                reasons.Count>0&&reasons.All(r=>r=="complete")?"All done":"Task ended";
            Finish(status);
        }
        if(!shown.Any(a=>a.session==selected))selected="";
        if(expanded&&anchor!=null&&shown.Any(x=>x.session==anchor))start=shown.FindIndex(a=>a.session==anchor);
        start=Math.Max(0,Math.Min(start,shown.Count-1));
        Assign();
    }
    void Restore(){
        if(hidden||confirmAt>=0){nextReport=0;slides.Clear();closing=-1;}
        hidden=closedHold=false;confirmAt=-1;confirmation="";
    }
    void Finish(string result){
        if(confirmAt>=0)return;
        confirmation=result;
        long now=clock.ElapsedMilliseconds;
        if(expanded&&Animate){closing=now;confirmAt=now+140;}
        else{Collapse();confirmAt=now;}
        nextReport=0;
    }
    void HideDesk(){
        Collapse();hidden=true;closedHold=stopped;confirmAt=-1;confirmation="";
        hits.Clear();slides.Clear();down=hot="";over=trustedDown=false;if(live)tip.Hide(this);
        if(Visible)Hide();
        nextReport=0;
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
    void Fit(Rectangle area,uint dpi){
        // Use the monitor's DPI unless the work area cannot fit the native controls.
        // Give the bitmap and every hit target the same scale.
        float requested=dpi>=96&&dpi<=768?dpi/96f:1;
        float minimumHeight=expanded?(context?342:560):78;
        float next=Math.Min(requested,Math.Min(area.Width/398f,area.Height/minimumHeight));
        if(scale!=next||availableWidth!=area.Width/next)slides.Clear();
        scale=next;availableWidth=area.Width/scale;availableHeight=area.Height/scale;
    }
    Point Anchor(Rectangle area,Size size,double fade){
        int top=bottom?area.Bottom-size.Height:area.Top;
        return new Point(area.Left+(area.Width-size.Width)/2,top-(int)Math.Round(6*scale*fade));
    }
    void Render(){
        if(hidden)return;
        long now=clock.ElapsedMilliseconds;
        double fade=0;
        if(confirmAt>=0){
            long elapsed=now-confirmAt;
            if(elapsed>=940+(Animate?140:0)){
                // Check the latest publication before hiding. A task arriving
                // at the end of the fade must cancel it on this same HWND.
                if(live)Poll();
                if(confirmAt>=0){HideDesk();return;}
            }else if(elapsed>=940)fade=(elapsed-940)/140d;
        }
        if(!live)return;
        var area=(Visible?Screen.FromHandle(Handle):Screen.FromPoint(Cursor.Position)).WorkingArea;
        Fit(area,GetDpiForWindow(Handle));
        using(var bmp=Draw()){
            PaintAt(bmp,Anchor(area,bmp.Size,fade),(byte)Math.Round(255*(1-fade)));
        }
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
    static string ModeName(string mode){return mode=="autopilot"?"Autopilot":mode=="passenger"?"Passenger":"Copilot";}
    static string TitleOf(Agent a){
        return !String.IsNullOrWhiteSpace(a.title)?a.title:!String.IsNullOrWhiteSpace(a.action)?a.action:a.label;
    }
    string Expression(Agent a){
        if(stopped)return "stopped";
        if(a.paused)return "paused";
        if(a.Waiting)return "approval";
        if(!a.busy)return a.outcome=="uncertain"?"reconnecting":"thinking";
        string x=(a.action??"").ToLowerInvariant();
        if(x.Contains("reconnect"))return "reconnecting";
        if(x.Contains("wait"))return "waiting";
        if(x.Contains("read")||x.Contains("finding"))return "reading";
        if(x.Contains("typ")||x.Contains("fill"))return "typing";
        return "working";
    }
    string Badge(Agent a){
        return a.Waiting?"approval":!stopped&&!a.paused&&a.pointer?"pointer":a.outcome=="uncertain"?"recovery":
            minimal?"":a.route=="desktop"?"desktop":"browser";
    }
    void Face(Graphics g,Agent a,float x,float y,float size,bool hit){
        Drift.Face(g,x,y,size,a.ink,Expression(a),hit?"":Badge(a),a.session.GetHashCode(),clock.ElapsedMilliseconds,!Animate);
        if(hit){
            if(a.Waiting)HitBox(new RectangleF(x+1,y+1,22,22),"review:"+a.review.id);
            HitBox(new RectangleF(x-size/2,y-size/2,size,size),"face:"+a.session);
        }
    }
    static void Play(Graphics g,float x,float y,float n,Color c){
        using(var b=new SolidBrush(c))g.FillPolygon(b,new[]{new PointF(x-n*.65f,y-n),new PointF(x+n*1.1f,y),new PointF(x-n*.65f,y+n)});
    }
    void Circle(Graphics g,float x,float y,Color top,Color bottom,string type){
        var r=new RectangleF(x+3,y+3,34,34);
        using(var b=new LinearGradientBrush(r,top,bottom,85))g.FillEllipse(b,r);
        using(var edge=new Pen(Color.FromArgb(105,Color.White)))g.DrawEllipse(edge,r);
        using(var p=new Pen(Navy,2.4f){StartCap=LineCap.Round,EndCap=LineCap.Round}){
            if(type=="stop")Box(g,new RectangleF(x+14,y+14,12,12),3,Color.FromArgb(101,16,30));
            else if(type=="resume")Play(g,x+20,y+20,7,Navy);
            else if(type=="reviews"){
                for(int i=0;i<=6;i+=6)g.DrawLines(p,new[]{new PointF(x+9+i,y+20),new PointF(x+14+i,y+25),new PointF(x+24+i,y+15)});
                int pending=queue.items.Count(q=>!q.granted);
                if(pending>0){
                    var count=new RectangleF(x+21,y+21,23,19);
                    Box(g,count,10,Gold);count.Inflate(-1,-1);Box(g,count,10,Navy);
                    Label(g,pending.ToString(),Small,Gold,count,true);
                }
            }else Label(g,"+"+(shown.Count-slots),Small,Ink,r,true);
        }
        HitBox(new RectangleF(x,y,40,40),type);
    }
    void Copy(Graphics g,Agent a,float x,float y,float w){
        Label(g,TitleOf(a),AgentName,Ink,new RectangleF(x,y,w,21));
        string stateText=stopped?"Stopped":a.paused?"Paused":a.Waiting?"Review":a.busy?"Working":
            a.outcome=="uncertain"?"Check result":a.outcome=="failed"?"Failed":a.outcome=="cancelled"?"Cancelled":"Thinking";
        string origin=a.label+"  ·  "+(a.route=="desktop"?"Windows":"Chrome");
        float stateW=g.MeasureString(stateText,Small).Width+2;
        float originW=Math.Min(g.MeasureString(origin,Small).Width+2,w-stateW-10);
        if(originW>0)Label(g,origin,Small,Muted,new RectangleF(x,y+20,originW,18));
        Color status=stopped||a.outcome=="failed"?Coral:a.paused||a.Waiting||a.outcome=="uncertain"?Gold:
            a.busy?Color.FromArgb(109,231,191):Muted;
        Label(g,stateText,Small,status,new RectangleF(x+Math.Max(0,originW)+8,y+20,stateW,18));
    }
    Bitmap Draw(){
        hits.Clear();
        bool done=confirmAt>=0&&clock.ElapsedMilliseconds>=confirmAt;
        bool bulk=queue.items.Count(x=>!x.granted)>1;
        float reserved=88+(stopped?79:0)+(bulk?45:0)+44;
        slots=Math.Max(1,Math.Min(7,(int)((availableWidth-reserved)/42)));
        var faces=Faces();
        bool overflow=shown.Count>slots;
        float gap=over?42:32,facesW=faces.Count==0?0:36+(faces.Count-1)*gap;
        float copyW=!stopped&&shown.Count==1?Math.Max(0,Math.Min(226,availableWidth-151)):0;
        float finalW=19+facesW+(copyW>0?copyW+11:0)+(stopped?79:faces.Count==0?54:0)+(overflow?44:0)+(bulk?45:0)+49;
        float pillW=done?(confirmation=="All done"?136:184):Position("width",finalW);
        bool wide=reviewing&&availableWidth>2*W+52;
        float width=Math.Max(pillW,expanded?context?256:wide?2*W+12:W:0)+2*Pad;
        var detail=shown.FirstOrDefault(a=>a.session==selected);
        float detailHeight=0;
        if(detail!=null){
            using(var measure=new Bitmap(1,1))using(var g=Graphics.FromImage(measure))
                detailHeight=175+(float)Math.Ceiling(g.MeasureString(TitleOf(detail),Body,333).Height);
        }
        float panelHeight=expanded?Math.Min(availableHeight-106,context?MenuHeight():settings?436:reviewing?(review==""?438:392):
            Math.Max(116,71+shown.Count*RowH+detailHeight)):0;
        float offset=live&&Animate&&expanded?(float)(6*Math.Pow(Math.Max(0,1-(clock.ElapsedMilliseconds-opened)/140d),2)):0;
        bool stacked=reviewing&&!wide&&availableHeight>=570;
        float cardHeight=stacked?Math.Min(395,availableHeight-274):panelHeight;
        if(stacked)panelHeight=Math.Min(availableHeight-122-cardHeight,Math.Max(120,74+shown.Count*RowH));
        float panelWidth=context?256:W;
        float panelTop=bottom?Pad+offset:Pad+PillH+9+offset;
        panel=new RectangleF((width-(wide?2*W+12:panelWidth))/2,panelTop+(stacked?cardHeight+12:0),panelWidth,panelHeight);
        aside=new RectangleF(wide?panel.Right+12:panel.X,panelTop,W,cardHeight);
        float height=expanded?panel.Bottom+Pad+(bottom?PillH+9:0):PillH+Pad*2;
        var bmp=new Bitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale),PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(bmp)){
            g.ScaleTransform(scale,scale);g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            var pill=new RectangleF((width-pillW)/2,bottom?height-Pad-PillH:Pad,pillW,PillH);
            Panel(g,pill,28);
            float x=pill.X+11,y=pill.Y+8;
            if(done){
                if(confirmation=="All done"){
                    using(var pen=new Pen(Color.FromArgb(109,231,191),2.5f){StartCap=LineCap.Round,EndCap=LineCap.Round})
                        g.DrawLines(pen,new[]{new PointF(x+10,y+20),new PointF(x+16,y+26),new PointF(x+27,y+14)});
                    Label(g,confirmation,AgentName,Ink,new RectangleF(x+38,y,80,40));
                }else Label(g,confirmation,AgentName,Muted,pill,true);
                return bmp;
            }
            var displayed=new List<KeyValuePair<Agent,float>>();
            foreach(var a in faces){
                float goal=x+18-pill.Left-finalW/2;
                float centre=width/2+Position(a.session,goal);
                if(centre+18<=pill.Right-48&&centre-18>=pill.Left){
                    Face(g,a,centre,y+20,36,true);
                    displayed.Add(new KeyValuePair<Agent,float>(a,centre));
                }
                x+=gap;
            }
            foreach(var pair in displayed)Drift.Badge(g,pair.Value,y+20,36,Badge(pair.Key));
            if(faces.Count>0)x+=36-gap;
            if(copyW>0){
                x+=11;
                float space=Math.Min(copyW,pill.Right-x-52);
                if(space>105)Copy(g,faces[0],x,y+1,space);
                x+=copyW;
            }
            if(stopped||faces.Count==0){
                float w=stopped?79:54;
                Label(g,stopped?"Stopped":"Idle",AgentName,stopped?Coral:Muted,new RectangleF(x,y,w,40),true);
                x+=w;
            }
            x+=8+pillW-finalW;
            if(overflow){Circle(g,x,y,Color.FromArgb(66,81,115),Navy,"more");x+=44;}
            if(bulk){Circle(g,x,y,Color.FromArgb(255,240,193),Color.FromArgb(250,191,87),"reviews");x+=45;}
            if(stopped)Circle(g,x,y,Color.FromArgb(255,238,186),Color.FromArgb(245,184,77),"resume");
            else if(faces.Count==0){
                CloseIcon(g,x+20,y+20,Muted);HitBox(new RectangleF(x,y,40,40),"dismiss");
            }else Circle(g,x,y,Color.FromArgb(255,168,158),Color.FromArgb(255,101,103),"stop");
            HitBox(pill,"pill");
            if(expanded){
                if(closing>=0){
                    float h=(panel.Bottom-aside.Y)*Math.Max(0,1-(clock.ElapsedMilliseconds-closing)/140f);
                    g.SetClip(new RectangleF(0,bottom?panel.Bottom-h:aside.Y,width,h));
                }
                if(context)DrawMenu(g);
                else if(settings)DrawSettings(g);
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
    bool CanStop {get{return stopFailed||!stopped&&shown.Count>0;}}
    int MenuCount {get{return CanStop?5:4;}}
    float MenuHeight(){return 23+MenuCount*38+(stopFailed?36:0);}
    static void CloseIcon(Graphics g,float x,float y,Color c){
        using(var pen=new Pen(c,1.8f)){g.DrawLine(pen,x-5,y-5,x+5,y+5);g.DrawLine(pen,x-5,y+5,x+5,y-5);}
    }
    void DrawMenu(Graphics g){
        Panel(g,panel,16);
        string[] ids={"activity","move","settings",CanStop?"stop":"dismiss","dismiss"};
        string[] titles={"Activity",bottom?"Move to top":"Move to bottom","Overlay settings",CanStop?"Stop all":"Close overlay","Stop all & close"};
        float y=panel.Top+6;
        for(int i=0;i<MenuCount;i++){
            if(i==3){
                using(var edge=new Pen(Color.FromArgb(51,Color.White)))g.DrawLine(edge,panel.X+16,y+5,panel.Right-16,y+5);
                y+=11;
            }
            var rect=new RectangleF(panel.X+6,y,244,38);
            Color c=i>=3&&CanStop?Coral:Ink;
            if(hot==ids[i]||focusIndex==i)Box(g,rect,10,Color.FromArgb(26,c));
            if(focusIndex==i)using(var path=Shape(rect,10))using(var pen=new Pen(Gold))g.DrawPath(pen,path);
            float x=rect.Left+20,cy=rect.Top+19;
            using(var p=new Pen(c,1.5f){StartCap=LineCap.Round,EndCap=LineCap.Round}){
                if(i==0){g.DrawRectangle(p,x-7,cy-6,14,12);g.DrawLine(p,x-7,cy-2,x+7,cy-2);}
                else if(i==1){
                    float d=bottom?-1:1;
                    g.DrawLine(p,x,cy-6*d,x,cy+5*d);
                    g.DrawLines(p,new[]{new PointF(x-5,cy),new PointF(x,cy+5*d),new PointF(x+5,cy)});
                    g.DrawLine(p,x-6,cy+8*d,x+6,cy+8*d);
                }else if(i==2){
                    for(int k=-1;k<=1;k++){
                        float stop=x+(k==0?-3:3);
                        g.DrawLine(p,x-7,cy+k*5,x+7,cy+k*5);
                        g.DrawLine(p,stop,cy+k*5-2,stop,cy+k*5+2);
                    }
                }else if(ids[i]=="stop")Box(g,new RectangleF(x-5,cy-5,10,10),2,c);
                else CloseIcon(g,x,cy,c);
            }
            Label(g,titles[i],Body,c,new RectangleF(x+19,y,165,38));
            string aux=i==0&&shown.Count>0?shown.Count.ToString():ids[i]=="stop"?"Esc":"";
            Label(g,aux,Small,Muted,new RectangleF(rect.Right-44,y,40,38),true);
            HitBox(rect,ids[i]);y+=38;
        }
        if(stopFailed)Label(g,alert,Small,Coral,new RectangleF(panel.X+12,y,235,32));
    }
    void OpenMenu(){
        Restore();Collapse();expanded=context=true;opened=clock.ElapsedMilliseconds;
        focusIndex=-1;Render();
    }
    void MenuKeys(){
        bool menu=GetAsyncKeyState(93)<0||GetAsyncKeyState(16)<0&&GetAsyncKeyState(121)<0;
        bool up=GetAsyncKeyState(38)<0,downKey=GetAsyncKeyState(40)<0,enter=GetAsyncKeyState(13)<0;
        if(menu&&!oldMenuKey&&over&&confirmAt<0){OpenMenu();focusIndex=0;Render();}
        else if(context&&closing<0&&over){
            if(up&&!oldUp||downKey&&!oldDown){
                focusIndex=(focusIndex+(up?-1:1)+MenuCount)%MenuCount;Render();
            }
            if(enter&&!oldEnter&&focusIndex>=0&&focusIndex<MenuCount){
                string id=new[]{"activity","move","settings",CanStop?"stop":"dismiss","dismiss"}[focusIndex];
                MenuAction(id);
            }
        }
        oldMenuKey=menu;oldUp=up;oldDown=downKey;oldEnter=enter;
    }
    void MenuAction(string id){
        if(id=="activity")ShowRoster();
        else if(id=="settings")ShowSettings();
        else if(id=="move"){Toggle("bottom",!bottom);bottom=!bottom;Collapse();Render();}
        else if(id=="stop")StopAll();
        else if(id=="dismiss"){
            if(CanStop&&!StopAll())return;
            if(stopped){
                try{
                    if(Str(json.Deserialize<Map>(Read(control)),"state")!="stopped")throw new IOException();
                }catch{
                    stopFailed=true;alert="Stop failed. Close agent connections.";OpenMenu();return;
                }
            }
            HideDesk();
        }
    }
    void DrawSettings(Graphics g){
        Panel(g,panel,20);
        float x=panel.X+16,y=panel.Y+12;
        Label(g,"Settings",Title,Ink,new RectangleF(x,y,200,32));
        Chip(g,"Close","close",new RectangleF(x+284,y,60,31));
        var d=ModePolicy.Read(modes,"","");
        Label(g,"Default mode",Button,Muted,new RectangleF(x,y+42,345,23));
        for(int i=0;i<3;i++)Chip(g,ModeName(Modes[i]),"default:"+Modes[i],new RectangleF(x+i*116,y+69,110,45),Modes[i]==d.mode);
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
        Chip(g,bottom?"Move to top":"Move to bottom","move",new RectangleF(x,y+317,152,31));
        Chip(g,Animate?"Motion · System":"Motion · Reduced","motion",new RectangleF(x+165,y+317,178,31),reduced);
        Label(g,installation,Small,Muted,new RectangleF(x,y+358,344,22));
        Label(g,alert!=""?alert:"Manage website access in the Chrome popup.",Small,alert!=""?Coral:Muted,new RectangleF(x,y+380,344,22));
    }
    void DrawRoster(Graphics g){
        Panel(g,panel,20);
        float x=panel.X+14,y=panel.Y+12;
        Label(g,"Activity",Title,Ink,new RectangleF(x,y,88,30));
        Box(g,new RectangleF(x+86,y+5,36,20),8,Slate);
        Label(g,shown.Count.ToString(),Small,Muted,new RectangleF(x+86,y+5,36,20),true);
        Chip(g,"Settings","settings",new RectangleF(x+201,y,83,30));
        Chip(g,"Close","close",new RectangleF(x+290,y,57,30));
        y+=45;
        if(live&&Animate&&selected!="")y+=(float)(12*Math.Pow(Math.Max(0,1-(clock.ElapsedMilliseconds-flashAt)/180d),2));
        if(shown.Count==0)Label(g,"No active tasks",Body,Muted,new RectangleF(x,y,320,30));
        for(int i=start;i<shown.Count&&y+RowH<=panel.Bottom-4;i++){
            var a=shown[i];
            bool open=selected==a.session;
            if(open){
                var tint=Color.FromArgb(Animate?30+(int)(65*Math.Max(0,1-(clock.ElapsedMilliseconds-flashAt)/530d)):30,a.ink);
                Box(g,new RectangleF(x-3,y,348,RowH-2),11,tint);
            }
            if(i>start)using(var edge=new Pen(Color.FromArgb(25,Color.White)))g.DrawLine(edge,x+49,y,x+344,y);
            Face(g,a,x+20,y+28,32,false);
            Copy(g,a,x+49,y+9,a.review==null?246:215);
            if(a.review!=null)Chip(g,a.review.granted?"Progress":"Review","review:"+a.review.id,new RectangleF(x+270,y+10,72,32),a.Waiting);
            else if(!stopped){
                float cx=x+325,cy=y+28;
                using(var b=new SolidBrush(Slate))g.FillEllipse(b,cx-13,cy-13,26,26);
                using(var p=new Pen(Color.FromArgb(74,91,115)))g.DrawEllipse(p,cx-13,cy-13,26,26);
                if(a.paused)Play(g,cx,cy,5,Gold);
                else for(int j=-1;j<=1;j+=2)Box(g,new RectangleF(cx+j*3-1.5f,cy-5,3,10),1,Gold);
                HitBox(new RectangleF(cx-20,cy-20,40,40),"pause:"+a.session);
            }
            HitBox(new RectangleF(x,y,a.review==null?302:265,RowH),"row:"+a.session);
            y+=RowH;
            if(open&&y+146<=panel.Bottom){
                string full=TitleOf(a);
                float height=(float)Math.Ceiling(g.MeasureString(full,Body,333).Height)+4;
                using(var b=new SolidBrush(Ink))g.DrawString(full,Body,b,new RectangleF(x+5,y,336,height));
                y+=height;
                Label(g,a.label+"  ·  "+(a.route=="desktop"?"Windows":"Chrome")+"  ·  "+a.action,Small,Muted,new RectangleF(x+5,y,336,21));
                y+=25;
                var policy=ModePolicy.Read(modes,integrationScope?"":a.session,a.integration);
                Label(g,ModeName(policy.mode)+"  ·  "+policy.source+"  ·  "+a.integration,Small,Gold,new RectangleF(x+5,y,227,23));
                if(a.integration!="")Chip(g,integrationScope?"Integration":"Session","switch",new RectangleF(x+236,y-1,104,24),integrationScope);
                string[] opts={"inherit","autopilot","copilot","passenger"};
                for(int j=0;j<4;j++)Chip(g,j==0?"Default":ModeName(opts[j]),"mode:"+opts[j],new RectangleF(x+5+j*85,y+27,80,30),j==0?policy.source!=(integrationScope?"integration":"session"):policy.source==(integrationScope?"integration":"session")&&policy.mode==opts[j]);
                for(int j=0;j<8;j++){
                    float sx=x+16+j*33,cy=y+80;
                    using(var brush=new SolidBrush(Drift.Swatch(j)))g.FillEllipse(brush,sx-9,cy-9,18,18);
                    if(a.custom&&a.color==Palette[j])using(var pen=new Pen(Ink,1.5f))g.DrawEllipse(pen,sx-12,cy-12,24,24);
                    HitBox(new RectangleF(sx-14,cy-14,28,28),"color:"+Palette[j]);
                }
                Chip(g,"Auto","color:auto",new RectangleF(x+272,y+66,68,28),!a.custom);
                Chip(g,a.paused?"Resume":"Pause","pause:"+a.session,new RectangleF(x+5,y+103,85,29));
                Chip(g,"End task","end:"+a.session,new RectangleF(x+232,y+103,108,29));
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
            if(h.StartsWith("face:")||h.StartsWith("pause:")){
                var a=shown.FirstOrDefault(x=>x.session==h.Substring(h.IndexOf(':')+1));
                if(a!=null)name=(h.StartsWith("pause:")?(a.paused?"Resume ":"Pause "):"")+TitleOf(a);
            }
            AccessibleName=name==""?"Keebzy agents":name;
            tip.SetToolTip(this,name);
            if(context)Render();
        }
        if(changed&&!expanded)Render();
    }
    protected override void OnMouseLeave(EventArgs e){
        base.OnMouseLeave(e);over=false;hot="";if(!expanded)Render();
    }
    void Dismiss(){
        if(Animate){closing=clock.ElapsedMilliseconds;tick.Interval=28;}
        else Collapse();
    }
    void Collapse(){closing=-1;context=expanded=reviewing=settings=details=false;review="";selected="";reviewScroll=listScroll=0;focusIndex=-1;}
    void ShowRoster(){
        Restore();context=false;closing=-1;if(!expanded)opened=clock.ElapsedMilliseconds;
        settings=false;expanded=true;if(availableWidth<=2*W+52)reviewing=false;Render();
    }
    void ShowSettings(){Restore();Collapse();expanded=settings=true;if(!stopFailed)alert="";Render();}
    void OpenReviews(string id){
        Restore();context=false;closing=-1;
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
        if(e.Button==MouseButtons.Right&&trustedDown&&Hardware()&&confirmAt<0){
            trustedDown=false;OpenMenu();return;
        }
        if(e.Button!=MouseButtons.Left)return;
        string h=Hit(e.Location);
        if(h=="stop"&&down=="stop"){
            StopAll();
            return;
        }
        if(Math.Abs(grab.X-e.X)>30*scale){Browse(grab.X>e.X?1:-1);return;}
        if(closing>=0||h!=down||!trustedDown||!Hardware())return;
        trustedDown=false;
        try{
            if(h=="activity"||h=="move"||h=="dismiss"){MenuAction(h);return;}
            if(h=="motion"){reduced=!reduced;Toggle("reduce-motion",reduced);}
            if(h=="resume"&&stopped&&!stopFailed)Write(control,json.Serialize(new{state="running",by="overlay",changed_ms=Now()}));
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
