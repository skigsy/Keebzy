// One renderer per active Cua adapter. Standard input carries only geometry,
// appearance and lifecycle. No synthetic input, hooks, global cursor APIs or text.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Collections.Concurrent;

internal static class CuaPointer {
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref Info i);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action,int param,out int enabled,int flags);
    [StructLayout(LayoutKind.Sequential)] struct Info{public int size;public uint tick;}
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint milliseconds);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint milliseconds);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int z,uint flags);
    // Sleep(1) can consume a substantial fraction of a display interval.
    // Request sub-millisecond wakes only while tracking real input.
    [DllImport("kernel32.dll",EntryPoint="CreateWaitableTimerExW")]
    static extern IntPtr NewTimer(IntPtr attr,IntPtr name,uint flags,uint access);
    [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer,ref long due,int period,IntPtr cb,IntPtr arg,bool resume);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    static IntPtr motionTimer;
    static void WaitForMotion(){
        long due=-2500; // 250 microseconds in relative 100 ns units
        if(motionTimer!=IntPtr.Zero&&SetWaitableTimer(motionTimer,ref due,0,IntPtr.Zero,IntPtr.Zero,false)){
            WaitForSingleObject(motionTimer,3);
        }else Thread.Sleep(1);
    }
    static bool precise;
    static void Precision(bool on){
        if(precise==on)return;
        if(on)precise=timeBeginPeriod(1)==0;
        else{timeEndPeriod(1);precise=false;}
    }
    static uint Last(){
        var info=new Info{size=8};
        if(!GetLastInputInfo(ref info))throw new InvalidOperationException();
        return info.tick;
    }
    static readonly ConcurrentQueue<string> commands=new ConcurrentQueue<string>();
    static readonly AutoResetEvent commandAvailable=new AutoResetEvent(false);
    static bool warmFrame;
    static readonly Stopwatch clock=Stopwatch.StartNew();
    static long beat;
    static void Reply(string value){Console.WriteLine(value);Console.Out.Flush();}
    static void Watch(){
        while(true){
            Thread.Sleep(100);
            if(clock.ElapsedMilliseconds-Interlocked.Read(ref beat)>900)Environment.Exit(1);
        }
    }
    static void Read(){
        string line;
        while((line=Console.ReadLine())!=null){
            if(line.Length>4096||commands.Count>16)break;
            commands.Enqueue(line);
            commandAvailable.Set();
        }
        Environment.Exit(0);
    }
    static bool Near(Point p,Point q){return Math.Abs(p.X-q.X)<=2&&Math.Abs(p.Y-q.Y)<=2;}
    enum Stage {Idle,Preparing,Ready,Active,Settling}
    static Stage state;
    static Point[] points,checks;
    static Point start,shown;
    static IntPtr focus,target;
    static uint stamp;
    static long since,heartbeat,geometryAt;
    static int dwell;
    static bool reduced,ripple,sweeping;
    static DesktopFrame frame;
    static Source source=Sources.Get("agent");
    static PresenceWindow halo,ringWin;
    static int radius,verticalRadius;
    static bool physicalFlip,physicalAbove;
    static float physicalScale;
    static bool background,pinned,quietShown;
    static PresenceWindow quiet;
    static IntPtr pinWindow;
    static int pinPid;
    static Point pin,pinFrom;
    static Rectangle pinBox;
    static int glideMs,transferMs;
    static Point transferFrom;
    // Smooth curved arc glide (gentle perpendicular arc like signature_arc) instead of rigid straight lines.
    static Point Between(Point a,Point b,double t){
        double u=t*t*(3-2*t);
        double dx=b.X-a.X,dy=b.Y-a.Y,dist=Math.Sqrt(dx*dx+dy*dy);
        double lift=dist>18?Math.Min(36.0,dist*0.14)*Math.Sin(Math.PI*u):0.0;
        double nx=dist>1?-dy/dist:0,ny=dist>1?dx/dist:0;
        return new Point((int)Math.Round(a.X+dx*u+nx*lift),(int)Math.Round(a.Y+dy*u+ny*lift));
    }
    static bool parked,ringParked;
    static Rectangle observed;
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,int flags);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int key,out Rectangle rect,int size);
    static void Quiet(bool click){
        if(!Presence.cursorColor.IsEmpty)return; // Managed activity already has the shared owner surface.
        if(quietShown&&!click)return;
        quietShown=true;
        var area=Screen.PrimaryScreen.WorkingArea;
        float scale=Presence.Dpi(area.Location);
        using(var img=DeskStyle.Background(click,scale,(Presence.cursorColor.IsEmpty?Crew.Get(source).Color:Presence.cursorColor))){
            quiet.PaintAt(img,new Point(area.Right-img.Width-18,area.Top+18));
        }
    }
    static bool CurrentPin(){
        int pid;Rectangle r;
        if(!pinned||IsIconic(pinWindow)||!IsWindowVisible(pinWindow)||GetWindowThreadProcessId(pinWindow,out pid)==0||pid!=pinPid||
            DwmGetWindowAttribute(pinWindow,9,out r,16)!=0)return false;
        return r.X==observed.X&&r.Y==observed.Y&&r.Width==observed.Right&&r.Height==observed.Bottom;
    }
    static bool VisiblePin(){return CurrentPin()&&GetAncestor(WindowFromPoint(pin),2)==pinWindow;}
    static bool CoveredByPopup(){
        if(!CurrentPin())return false;
        var top=GetAncestor(WindowFromPoint(pin),2);
        int pid;
        int targetPid;
        int thread=GetWindowThreadProcessId(top,out pid);
        // WinForms menus and tool windows may have their own hidden root owner.
        // Thread affinity is a visual hint only. A cover never receives input or a pulse.
        return top!=IntPtr.Zero&&thread!=0&&pid==pinPid&&
            (GetAncestor(top,3)==GetAncestor(pinWindow,3)||GetForegroundWindow()==top||
             GetWindowThreadProcessId(pinWindow,out targetPid)==thread);
    }
    static void BackgroundHit(string line){
        var a=line.Split(' ');
        if(!clickRequested)return;
        var old=shown;var oldWindow=ringParked?GetAncestor(WindowFromPoint(shown),2):pinWindow;
        bool reuse=halo.Visible&&(ringParked||(parked&&VisiblePin()));
        pinned=parked=ringParked=false;glideMs=0;pinBox=Rectangle.Empty;ringWin.Hide();
        if(a.Length==9||a.Length==13){
            pinPid=int.Parse(a[1]);pinWindow=(IntPtr)long.Parse(a[2]);
            pin=new Point(int.Parse(a[3]),int.Parse(a[4]));
            observed=new Rectangle(int.Parse(a[5]),int.Parse(a[6]),int.Parse(a[7]),int.Parse(a[8]));
            pinned=observed.Contains(pin);
            if(pinned&&a.Length==13){
                var fb=new Rectangle(int.Parse(a[9]),int.Parse(a[10]),int.Parse(a[11]),int.Parse(a[12]));
                if(fb.Width>=6&&fb.Height>=6&&fb.Width<=observed.Width*0.78&&fb.Height<=observed.Height*0.78&&
                   (long)fb.Width*fb.Height<=(long)observed.Width*observed.Height/2&&
                   fb.X>=observed.X-4&&fb.Y>=observed.Y-4&&fb.Right<=observed.Right+4&&fb.Bottom<=observed.Bottom+4&&
                   fb.Contains(pin))
                    pinBox=fb;
            }
        }
        if(!VisiblePin()){
            pinBox=Rectangle.Empty;ringWin.Hide();
            // The target can open a dialog inside its synchronous UIA handler,
            // before the driver's receipt arrives. Never animate a click there.
            if(CoveredByPopup()){
                parked=true;ripple=false;quiet.Hide();quietShown=false;DrawPin(pin,-1);return;
            }
            pinned=false;halo.Hide();Quiet(false);return;
        }
        pinFrom=reuse&&oldWindow==pinWindow?old:new Point(observed.X+observed.Width/2,observed.Y+observed.Height/2);
        double distance=Math.Sqrt(Math.Pow(pin.X-pinFrom.X,2)+Math.Pow(pin.Y-pinFrom.Y,2));
        if(!reduced&&distance>3&&GetAncestor(WindowFromPoint(pinFrom),2)==pinWindow)
            glideMs=(int)Math.Min(370,185+distance*.32);
        parked=true;
        quiet.Hide();quietShown=false;
    }
    static void DisplayPin(long elapsed){
        if(!pinned)return;
        if(!VisiblePin()){
            ringWin.Hide();pinBox=Rectangle.Empty;glideMs=0;
            // An owned dialog can cover the dispatch target. Keep attribution
            // over the popup, with no confirmation pulse or hit outline.
            if(CoveredByPopup()){ripple=false;DrawPin(pin,-1);return;}
            halo.Hide();parked=pinned=false;Quiet(false);return;
        }
        var at=pin;
        if(elapsed<glideMs){
            at=Between(pinFrom,pin,elapsed/(double)glideMs);
            if(GetAncestor(WindowFromPoint(at),2)!=pinWindow){halo.Hide();ringWin.Hide();return;}
        }
        bool pulse=ripple&&elapsed>=glideMs&&elapsed<glideMs+dwell;
        float ph=pulse?(elapsed-glideMs)/(float)dwell:-1;
        if(!reduced&&!pinBox.IsEmpty){
            int margin;
            using(var rb=Presence.FollowRing(Presence.Dpi(pin),pinBox.Width,pinBox.Height,ph,(Presence.cursorColor.IsEmpty?Crew.Get(source).Color:Presence.cursorColor),out margin))
                ringWin.PaintAt(rb,new Point(pinBox.X-margin,pinBox.Y-margin),255,false);
        }else ringWin.Hide();
        DrawPin(at,ph);
    }
    static long lastIdleAt;
    static void DrawPin(Point at,float phase,float idlePhase=0f){
        float scale=Presence.Dpi(at);
        var area=Screen.FromPoint(at).WorkingArea;
        using(var b=Presence.Companion(scale,phase,source,true,at.X+(Presence.cursorTask==""?112:211)*scale>area.Right,idlePhase,at.Y+42*scale>area.Bottom))
            halo.PaintAt(b,new Point(at.X-b.Width/2,at.Y-b.Height/2),255,phase>=0);
        shown=at;
    }
    static bool clickRequested;
    static void Paint(Point p,float phase){
        float scale=Presence.Dpi(p);
        var area=Screen.FromPoint(p).WorkingArea;
        bool flip=p.X+(Presence.cursorTask==""?112:211)*scale>area.Right,above=p.Y+42*scale>area.Bottom;
        if(phase<0&&halo.Visible&&radius>0&&flip==physicalFlip&&above==physicalAbove&&scale==physicalScale){
            if(!SetWindowPos(halo.Handle,PresenceWindow.PointerOrder(),p.X-radius,p.Y-verticalRadius,0,0,0x415))halo.Hide();
            shown=p;return;
        }
        using(var image=Presence.Companion(scale,phase,source,false,flip,0,above)){
            physicalFlip=flip;physicalAbove=above;physicalScale=scale;verticalRadius=image.Height/2;
            if(phase<0)p=Cursor.Position;
            else if(Cursor.Position!=p)return;
            radius=image.Width/2;halo.PaintAt(image,new Point(p.X-image.Width/2,p.Y-image.Height/2),255,phase>=0);
        }
        shown=p;
    }
    // A detached, verified pin does not own the hardware mouse. Foreground
    // activation and unrelated input can change GetLastInputInfo. Do not
    // withdraw a visible pin on that signal. Physical dispatch is checked
    // independently by Valid(), Observation.Current() and the landing check.
    static bool VisualInterruption(){
        if(Last()==stamp||parked&&(VisiblePin()||CoveredByPopup()))return false;
        var p=Cursor.Position;
        if(ringParked&&Control.MouseButtons==MouseButtons.None&&GetForegroundWindow()==focus&&
            Math.Abs(p.X-restAnchor.X)<=6&&Math.Abs(p.Y-restAnchor.Y)<=6){
            if(shown!=p)Paint(p,-1);
            return false;
        }
        return true;
    }
    static Point restAnchor;
    static bool Valid(){
        if(physical&&(observation==null||!observation.Current(checks)))return false;
        return points.Length==0||(Last()==stamp&&Cursor.Position==start&&GetForegroundWindow()==focus&&
            WindowFromPoint(points[0])==target&&target!=IntPtr.Zero&&focus!=IntPtr.Zero);
    }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rectangle r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int n);
    [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")] static extern int Cloaked(IntPtr h,int key,out int value,int size);
    delegate bool Visit(IntPtr h,IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit,IntPtr l);
    struct Surface { public IntPtr hwnd; public int pid; public Rectangle rect; }
    [StructLayout(LayoutKind.Sequential)] struct GuiInfo {
        public int size,flags;
        public IntPtr active,focus,capture,menu,move,caret;
        public Rectangle rect;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint id,ref GuiInfo info);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent,Visit visit,IntPtr l);
    static bool ReadFocus(IntPtr foreground,out IntPtr focused){
        int pid;uint tid=(uint)GetWindowThreadProcessId(foreground,out pid);
        var info=new GuiInfo{size=Marshal.SizeOf(typeof(GuiInfo))};
        focused=IntPtr.Zero;
        if(tid==0||!GetGUIThreadInfo(tid,ref info)||info.active!=foreground)return false;
        focused=info.focus;return true;
    }
    sealed class Observation {
        readonly Point pointer=Cursor.Position;
        readonly uint input=Last();
        readonly IntPtr foreground=GetForegroundWindow();
        readonly Rectangle bounds;
        readonly IntPtr focused;
        readonly bool focusKnown;
        readonly System.Collections.Generic.List<Surface> children=new System.Collections.Generic.List<Surface>();
        static bool Contains(Rectangle rect,Point p){
            // GetWindowRect fills RECT (left,top,right,bottom).
            return p.X>=rect.X&&p.Y>=rect.Y&&p.X<rect.Width&&p.Y<rect.Height;
        }
        bool ChildStillMatches(IntPtr hit,Point p){
            // Only the foreground subtree was observed. Check whether a native
            // child arrived, left, or moved over the landing point.
            foreach(var child in children){
                if(!Contains(child.rect,p))continue;
                Rectangle now;
                if(!IsWindowVisible(child.hwnd)||!GetWindowRect(child.hwnd,out now)||now!=child.rect)return false;
            }
            for(var h=hit;h!=foreground;h=GetAncestor(h,1)){
                if(h==IntPtr.Zero)return false;
                int pid;Rectangle now;
                if(GetWindowThreadProcessId(h,out pid)==0||!GetWindowRect(h,out now))return false;
                bool found=false;
                foreach(var c in children)if(c.hwnd==h&&c.pid==pid&&c.rect==now){found=true;break;}
                if(!found)return false;
            }
            return true;
        }
        readonly long at=clock.ElapsedMilliseconds;
        readonly System.Collections.Generic.List<Surface> windows=new System.Collections.Generic.List<Surface>();
        public Observation(){
            if(foreground==IntPtr.Zero||!GetWindowRect(foreground,out bounds))throw new InvalidOperationException();
            focusKnown=ReadFocus(foreground,out focused);
            EnumChildWindows(foreground,(h,l)=>{
                int pid;Rectangle rect;
                if(IsWindowVisible(h)&&GetWindowThreadProcessId(h,out pid)!=0&&GetWindowRect(h,out rect))
                    children.Add(new Surface{hwnd=h,pid=pid,rect=rect});
                return true;
            },IntPtr.Zero);
            if(!EnumWindows((h,l)=>{
                int pid,hidden;Rectangle r;
                if(IsWindowVisible(h)&&!IsIconic(h)&&(GetWindowLong(h,-20)&0x20)==0&&
                   GetWindowThreadProcessId(h,out pid)!=0&&GetWindowRect(h,out r)&&
                   (Cloaked(h,14,out hidden,4)!=0||hidden==0)){
                    windows.Add(new Surface{hwnd=h,pid=pid,rect=r});
                }
                return true;
            },IntPtr.Zero))throw new InvalidOperationException();
        }
        public bool Current(Point[] test,bool moved=false){
            Rectangle r;
            IntPtr current;
            if(!focusKnown||!ReadFocus(foreground,out current)||current!=focused||
                (!moved&&(Last()!=input||pointer!=Cursor.Position))||GetForegroundWindow()!=foreground||
                !GetWindowRect(foreground,out r)||bounds!=r||clock.ElapsedMilliseconds-at>60000||
                Control.MouseButtons!=MouseButtons.None)return false;
            foreach(var point in test){
                var hit=WindowFromPoint(point);var h=GetAncestor(hit,2);int pid;
                if(h==IntPtr.Zero||!GetWindowRect(h,out r)||GetWindowThreadProcessId(h,out pid)==0)return false;
                bool match=false;
                foreach(var w in windows){
                    var b=w.rect;
                    if(!Contains(b,point))continue;
                    match=w.hwnd==h&&w.pid==pid&&w.rect==r;
                    break;
                }
                if(!match||(h==foreground&&!ChildStillMatches(hit,point)))return false;
            }
            return true;
        }
    }
    static Surface reading;
    static bool SameWindow(){
        int pid;Rectangle rect;
        return reading.hwnd!=IntPtr.Zero&&GetWindowThreadProcessId(reading.hwnd,out pid)!=0&&
            pid==reading.pid&&GetWindowRect(reading.hwnd,out rect)&&rect==reading.rect;
    }
    static Observation observation;
    static bool physical;
    static readonly Mutex desktopLock=new Mutex(false,@"Local\T3ControlPhysicalInput");
    static bool ownsDesktop;
    static void Unlock(){if(ownsDesktop){desktopLock.ReleaseMutex();ownsDesktop=false;}}
    static void Begin(string[] args,string[] targets){
        if(state==Stage.Preparing||state==Stage.Ready||state==Stage.Active)throw new InvalidOperationException();
        if(args.Length<9||args.Length>137||args.Length%2!=1)throw new ArgumentException();
        var bounds=Screen.PrimaryScreen.Bounds;
        // A continuing background operation reuses a visible frame. Initial paint,
        // physical input and capture still get the original settling interval.
        warmFrame=background&&args[1]=="-2"&&frame!=null&&frame.FullyShown;
        background=args[1]=="-2";
        glideMs=0;
        if(parked&&!VisiblePin()&&!CoveredByPopup())parked=pinned=false;
        if(ringParked&&VisualInterruption())ringParked=false;
        if(ringParked&&state==Stage.Settling&&points.Length>0){radius=0;Paint(shown,-1);}
        bool pointer=!background&&args[1]!="-1";
        if(pointer&&(bounds.Width!=int.Parse(args[3])||bounds.Height!=int.Parse(args[4])))throw new ArgumentException();
        points=new Point[pointer?1+(args.Length-9)/2:0];
        for(int n=0;n<points.Length;n++){
            int j=n==0?1:7+n*2;
            points[n]=new Point(int.Parse(args[j]),int.Parse(args[j+1]));
            if(!bounds.Contains(points[n]))throw new ArgumentException();
        }
        physical=args[0]=="physical";
        checks=points;
        reading=new Surface();
        if(args[0]=="window"){
            if(targets==null||targets.Length!=2)throw new ArgumentException();
            reading.pid=int.Parse(targets[0]);reading.hwnd=new IntPtr(long.Parse(targets[1]));
            if(!GetWindowRect(reading.hwnd,out reading.rect)||!SameWindow()){
                Reply("stale");throw new InvalidOperationException();
            }
        }else if(targets!=null){
            if(!physical||targets.Length<2||targets.Length>258||targets.Length%2!=0||
                bounds.Width!=int.Parse(targets[0])||bounds.Height!=int.Parse(targets[1]))throw new ArgumentException();
            checks=new Point[targets.Length/2-1];
            for(int i=0;i<checks.Length;i++){
                checks[i]=new Point(int.Parse(targets[i*2+2]),int.Parse(targets[i*2+3]));
                if(!bounds.Contains(checks[i]))throw new ArgumentException();
            }
        }
        bool readingDesktop=args[0]=="observe";
        if(readingDesktop)observation=new Observation();
        if(physical){
            try{ownsDesktop=desktopLock.WaitOne(0);}catch(AbandonedMutexException){ownsDesktop=true;}
            if(!ownsDesktop||observation==null||!observation.Current(checks)){
                Reply("changed");throw new InvalidOperationException();
            }
        }
        int enabled;
        reduced=args[5]=="0"||(SystemParametersInfo(0x1042,0,out enabled,0)&&enabled==0);
        dwell=Math.Min(600,Math.Max(0,int.Parse(args[6])));
        clickRequested=args[8]=="1";ripple=clickRequested&&!reduced;
        stamp=Last();start=Cursor.Position;focus=GetForegroundWindow();
        target=pointer?WindowFromPoint(points[0]):IntPtr.Zero;
        // Return the detached pin to the actual hotspot while the desktop
        // is still guarded. Do not send input until the transition is over.
        transferMs=0;
        if(pointer){
            if(parked&&halo.Visible&&!reduced&&!Near(shown,start)){
                transferFrom=shown;
                transferMs=(int)Math.Min(320,175+Math.Sqrt(Math.Pow(start.X-shown.X,2)+Math.Pow(start.Y-shown.Y,2))*.28);
            }
            parked=pinned=ringParked=false;pinBox=Rectangle.Empty;ringWin.Hide();radius=0;
        }
        if(!pointer&&!parked&&!ringParked){halo.Hide();ringWin.Hide();}
        // Legacy plans carry only the color. Agent identity is display-only.
        var style=args[7].Split(':');
        source=Sources.Get(style.Length>=2?style[1]:"agent");
        radius=0;Presence.cursorTask="";
        if(style.Length==4&&style[3].Length<=672)try{
            Presence.cursorTask=ControlState.TaskTitle(new System.Text.UTF8Encoding(false,true).GetString(Convert.FromBase64String(style[3])));
        }catch(FormatException){}catch(System.Text.DecoderFallbackException){}
        int rgb;
        Presence.cursorColor=style.Length>2&&style[2].Length==7&&style[2][0]=='#'&&
            Int32.TryParse(style[2].Substring(1),System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture,out rgb)?
            Color.FromArgb(unchecked((int)0xff000000)|rgb):Color.Empty;
        if(frame==null||frame.mode!=style[0]||!frame.Current()){
            warmFrame=false;
            if(frame!=null)frame.Dispose();
            frame=new DesktopFrame(style[0]);
        }
        if(!Valid())throw new InvalidOperationException();
        // Keep the same recordable surfaces across observations and movement.
        // The desktop image is always the driver's original capture.
        frame.Show(255);
        if(!pointer&&!parked&&!ringParked&&(background||quietShown))Quiet(false);
        else if(quietShown){quietShown=false;quiet.Hide();}
        if(pointer&&transferMs==0)Paint(start,-1);
        if(halo.Visible&&!SetWindowPos(halo.Handle,PresenceWindow.PointerOrder(),0,0,0,0,0x213))throw new InvalidOperationException();
        since=clock.ElapsedMilliseconds;state=Stage.Preparing;
    }
    static void Command(string line,long now){
        heartbeat=now;
        if(line=="beat")return;
        if(line=="seen"&&state==Stage.Active&&reading.hwnd!=IntPtr.Zero){
            Reply(SameWindow()?"stable":"stale");return;
        }
        if(line.StartsWith("window ",StringComparison.Ordinal)||line.StartsWith("begin ",StringComparison.Ordinal)||line.StartsWith("physical ",StringComparison.Ordinal)||line.StartsWith("observe ",StringComparison.Ordinal)){
            int split=line.IndexOf(" | ",StringComparison.Ordinal);
            Begin((split<0?line:line.Substring(0,split)).Split(' '),split<0?null:line.Substring(split+3).Split(' '));return;
        }
        if((line=="go"||line.StartsWith("go ",StringComparison.Ordinal))&&state==Stage.Ready&&Valid()){
            if(physical&&line=="go")observation=null;
            sweeping=line!="go";
            if(sweeping){
                string[] pairs=line.Split(' ');
                if(reduced||pairs.Length<3||pairs.Length>129||pairs.Length%2!=1||points.Length==0||
                   Control.MouseButtons!=MouseButtons.None)throw new InvalidOperationException();
                var b=Screen.PrimaryScreen.Bounds;
                var expanded=new Point[pairs.Length/2];
                for(int j=0;j<expanded.Length;j++){
                    expanded[j]=new Point(int.Parse(pairs[1+2*j]),int.Parse(pairs[2+2*j]));
                    if(!b.Contains(expanded[j]))throw new ArgumentException();
                }
                if(expanded[expanded.Length-1]!=points[points.Length-1])throw new InvalidOperationException();
                target=WindowFromPoint(expanded[expanded.Length-1]);
                points=expanded;
            }
            Precision(points.Length>0);state=Stage.Active;since=now;Reply("go");return;
        }
        if(line=="land"&&state==Stage.Active&&sweeping&&physical){
            var destination=points[points.Length-1];
            bool match=Near(Cursor.Position,destination)&&observation!=null&&observation.Current(checks,true)
                &&WindowFromPoint(destination)==target;
            observation=null;
            if(!match){Reply("changed");throw new InvalidOperationException();}
            points=new[]{destination};sweeping=false;
            Paint(Cursor.Position,-1);Reply("landed");return;
        }
        if((line=="hit"||line.StartsWith("hit "))&&state==Stage.Active){
            Unlock();
            if(background)BackgroundHit(line);
            else if(points.Length>0&&Near(Cursor.Position,points[points.Length-1])){
                if(shown!=Cursor.Position)Paint(Cursor.Position,-1);
                ringParked=true;restAnchor=Cursor.Position;
            }
            Precision(false);state=Stage.Settling;since=now;stamp=Last();return;
        }
        throw new InvalidOperationException();
    }
    static void Track(long now){
        if(points.Length==0){Precision(false);return;}
        var real=Cursor.Position;
        // Sample the real Windows hotspot. Never move the overlay to a planned
        // waypoint ahead of Windows, even if the driver pauses or is cancelled.
        if(state==Stage.Settling&&ripple&&Near(real,points[points.Length-1])&&now-since<dwell)
            Paint(real,(now-since)/(float)dwell);
        else if(!halo.Visible||shown!=real)Paint(real,-1);
    }
    static int Run(){
        new Thread(Watch){IsBackground=true}.Start();
        new Thread(Read){IsBackground=true}.Start();
        using(quiet=new PresenceWindow(true,recordable:true))
        using(ringWin=new PresenceWindow(true,recordable:true))
        using(halo=new PresenceWindow(true,recordable:true)){
            motionTimer=NewTimer(IntPtr.Zero,IntPtr.Zero,2,0x100002);
            quiet.Text="Keebzy background";
            ringWin.Text="Keebzy follow ring";
            halo.Text="Keebzy pointer";
            long desktopAt=0;
            for(;;){
                Application.DoEvents();
                long now=clock.ElapsedMilliseconds;Interlocked.Exchange(ref beat,now);
                if(now-heartbeat>4500)return 2;
                if(now>=desktopAt){
                    if(!Presence.DefaultDesktop())return 2;
                    desktopAt=now+65;
                }
                if(now>=geometryAt){
                    if(frame!=null&&!frame.Current())return 2;
                    geometryAt=now+450;
                }
                string line;while(commands.TryDequeue(out line))Command(line,now);
                now=clock.ElapsedMilliseconds;
                switch(state){
                    case Stage.Preparing:
                    case Stage.Ready:
                        if(!Valid()||now-since>1250)return 2;
                        if(state==Stage.Preparing){
                            long age=now-since;

                            if(transferMs>0){
                                if(age<transferMs){
                                    DrawPin(Between(transferFrom,start,age/(double)transferMs),-1);
                                    break;
                                }
                                Paint(start,-1);transferMs=0;
                            }
                            if(age>=(points.Length>0?85:warmFrame?0:40)){state=Stage.Ready;
                                bool sweep=!reduced&&points.Length>0&&Control.MouseButtons==MouseButtons.None;
                                Reply("ready "+start.X+" "+start.Y+" "+(sweep?"1":"0"));}
                        }
                        break;
                    case Stage.Active:
                        Track(now);break;
                    case Stage.Settling:
                        // Owner movement retires the pointer. The frame follows the live session.
                        if(!background&&VisualInterruption()){halo.Hide();ringWin.Hide();quiet.Hide();quietShown=false;parked=pinned=ringParked=false;pinBox=Rectangle.Empty;state=Stage.Idle;break;}
                        if(now-since>=dwell+glideMs){
                            if(clickRequested&&quietShown){quietShown=false;Quiet(false);}
                            if(parked)DisplayPin(now-since);
                            else if(points.Length>0&&Cursor.Position==shown){
                                ringParked=true;restAnchor=Cursor.Position;radius=0;Paint(Cursor.Position,-1);
                            }else if(!ringParked){halo.Hide();ringWin.Hide();}
                            state=Stage.Idle;since=now;
                        }else if(background&&clickRequested)DisplayPin(now-since);else if(!background)Track(now);
                        break;
                    case Stage.Idle:
                        if(parked&&!VisiblePin()){
                            ringWin.Hide();pinBox=Rectangle.Empty;
                            if(!CoveredByPopup()){halo.Hide();pinned=parked=false;}
                            else if(now-lastIdleAt>=100){lastIdleAt=now;DrawPin(pin,-1);}
                        }
                        if(VisualInterruption()){
                            if(quietShown){quiet.Hide();quietShown=false;}
                            halo.Hide();ringWin.Hide();parked=pinned=ringParked=false;pinBox=Rectangle.Empty;
                        }else if(parked&&!reduced&&halo.Visible&&now-lastIdleAt>=33){
                            // Gentle living float & breathing gold glow while parked in place.
                            lastIdleAt=now;
                            DrawPin(pin,-1,now/1000f);
                        }
                        break;
                }
                if(state==Stage.Active&&points.Length>0&&now-since<3000)WaitForMotion();
                else commandAvailable.WaitOne(state==Stage.Idle?24:10);
            }
        }
    }
    [STAThread] static int Main(){
        try{
            if(!SetProcessDpiAwarenessContext(new IntPtr(-4))||!Presence.DefaultDesktop())return 2;
            return Run();
        }catch{return 2;}
        finally{Unlock();Precision(false);if(motionTimer!=IntPtr.Zero)CloseHandle(motionTimer);if(frame!=null)frame.Dispose();}
    }
}
