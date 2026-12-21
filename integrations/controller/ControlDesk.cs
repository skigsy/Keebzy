using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;

internal sealed partial class ControlDesk : ApplicationContext {
    readonly ControlState state;
    readonly NotifyIcon icon;
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    internal static Icon Robot(string fileName, Bitmap embedded=null){
        if(embedded!=null)return TrayIcon(embedded);
        var file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"extension",fileName);
        using(var art=File.Exists(file)?new Bitmap(file):SystemIcons.Information.ToBitmap())return TrayIcon(art);
    }
    static Icon TrayIcon(Bitmap art){
        // Home Tray's tile is 28 pixels high on a 32-pixel canvas.
        using(var canvas=new Bitmap(32,32))
        using(var graphics=Graphics.FromImage(canvas)){
            graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(art,new Rectangle(2,2,28,28),0,0,art.Width,art.Height,GraphicsUnit.Pixel);
            var h=canvas.GetHicon();
            try{return (Icon)Icon.FromHandle(h).Clone();}finally{DestroyIcon(h);}
        }
    }
    static Icon WarningIcon(){
        using(var art=SystemIcons.Warning.ToBitmap())return TrayIcon(art);
    }
    readonly Icon robot=Robot("solid.png",Presence.robot),idleRobot=Robot("idle.png",Presence.orbIdle),pausedIcon=Robot("paused.png",Presence.orbPaused),reviewIcon=Robot("review.png",Presence.orbReview);
    readonly Icon warning=WarningIcon();
    readonly Form panel;
    readonly PresenceWindow compactStatus=new PresenceWindow(true,recordable:true);
    DesktopFrame runnerFrame;
    bool runnerActive;
    long pulse;
    string drawn="";
    readonly Label summary;
    readonly SessionList work;
    readonly ListBox permissions;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=250};
    readonly string pipe;
    readonly bool fixture;
    readonly Control dispatcher=new Control();
    readonly Semaphore connections=new Semaphore(8,8);
    readonly KeyCallback callback;
    volatile IntPtr hook;
    static volatile string phase="start";
    bool down;
    Form prompt;
    string[] feedParts=new string[0];
    long feedAt=-10000;
    readonly object feedLock=new object();
    string[] feedPendingParts=null;
    bool feedPendingRunner, feedHasResult;
    volatile bool feedReading;
    readonly MuseWatch muse=new MuseWatch();
    string peerShown="";
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    delegate IntPtr KeyCallback(int code,IntPtr msg,IntPtr p);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int kind,KeyCallback proc,IntPtr module,uint thread);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h,int code,IntPtr msg,IntPtr p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int n);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowText(IntPtr h,StringBuilder text,int max);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumCallback cb,IntPtr p);
    delegate bool EnumCallback(IntPtr h,IntPtr p);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h,uint affinity);
    static string Root {get{return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"desk");}}
    internal static int Run(string mode){
        if(mode=="desk"&&File.Exists(Path.Combine(Root,"recovery.blocked")))return 5;
        if(mode!="desk")return 3;
        const bool test=false;
        string name=File.ReadAllText(Path.Combine(Root,"pipe")).Trim();
        if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"^T3Presence-[a-f0-9]{32}$"))return 3;
        bool fresh;
        using(var m=new Mutex(true,"Local\\"+name,out fresh)){
            if(!fresh)return 0;
            using(var app=new ControlDesk(name,test)){
                Application.Run(app);
            }
        }
        return 0;
    }
    ControlDesk(string name,bool test){
        // The recovery supervisor runs below normal and its children inherit that class.
        // Under a full-core build a below-normal UI thread can wait seconds for a slice,
        // which delays Esc, so the desk runs at normal with an above-normal UI thread.
        try{using(var self=Process.GetCurrentProcess())if(self.PriorityClass==ProcessPriorityClass.BelowNormal||self.PriorityClass==ProcessPriorityClass.Idle)self.PriorityClass=ProcessPriorityClass.Normal;}catch{}
        Thread.CurrentThread.Priority=ThreadPriority.AboveNormal;
        fixture=test;pipe=name;state=new ControlState(Root);
        callback=Keyboard;
        var h=dispatcher.Handle;
        panel=Window("Keebzy",574,718);
        panel.FormClosing+=(o,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;panel.Hide();StatusWindow();}};
        Header(panel,"Keebzy");
        summary=TextLabel(panel,"Ready",214,21,336,26,9.5f);
        Heading(panel,"Activity",50);
        var workCard=new CardFrame{Left=24,Top=78,Width=526,Height=104};
        work=new SessionList{Left=2,Top=2,Width=522,Height=100};
        work.Stop+=row=>{state.StopSession(row.client,row.route);if(prompt!=null)prompt.Close();};
        work.Resume+=row=>OwnerResume(row.key,row.source,row.route,OwnerInput.Owner());
        workCard.Controls.Add(work);
        panel.Controls.Add(workCard);
        ButtonAt(panel,"Show Work",24,194,165,Follow);
        ButtonAt(panel,"Stop all",197,194,165,()=>Hold("stopped"));
        ButtonAt(panel,"Resume all",370,194,180,()=>OwnerResumeAll(OwnerInput.Owner()));
        Heading(panel,"Appearance",236);
        Check("Ask for new sites and apps",24,388,state.settings.ask,v=>{state.settings.ask=v;state.PolicyChanged();});
        Check("Review sensitive forms",292,388,state.settings.transfers,v=>{state.settings.transfers=v;state.PolicyChanged();});
        Check("Reduced motion",24,268,state.settings.reducedMotion,v=>state.settings.reducedMotion=v);
        Check("Hide floating notices",292,268,state.settings.compact,v=>state.settings.compact=v);
        TextLabel(panel,"Edge accent",24,316,84,26,9.5f);
        int left=110;
        foreach(string shade in new[]{"Gold","Blue","Violet","Teal"}){
            var choice=new AccentChoice(shade){Left=left,Top=312,Width=104,Height=30,Checked=shade==state.settings.color};
            choice.CheckedChanged+=(o,e)=>{if(choice.Checked){state.settings.color=choice.Text;state.Save();}};
            panel.Controls.Add(choice);left+=112;
        }
        Heading(panel,"Permissions",354);
        permissions=List(panel,434,106);
        ButtonAt(panel,"Allow",24,552,97,()=>Decide("allow"));
        ButtonAt(panel,"Block",128,552,97,()=>Decide("block"));
        ButtonAt(panel,"Forget",232,552,98,()=>Decide(""));
        Heading(panel,"Advanced",598);
        ButtonAt(panel,"Copy window reference",24,637,213,Pick);
        TextLabel(panel,"Esc stops all agents on this PC, even with floating notices hidden.",255,630,292,48,9);
        icon=new NotifyIcon{Text="Keebzy",Icon=idleRobot,Visible=!fixture};
        var menu=DeskMenuRenderer.Create();
        DeskMenuRenderer.Item(menu,"Keebzy","\uE713",Open);
        DeskMenuRenderer.Item(menu,"Show Work","\uE7B3",Follow);
        menu.Items.Add(new ToolStripSeparator());
        DeskMenuRenderer.Item(menu,"Stop all","\uE769",()=>Hold("stopped"));
        DeskMenuRenderer.Item(menu,"Resume all","\uE768",()=>OwnerResumeAll(OwnerInput.Owner()));
        menu.Items.Add(new ToolStripSeparator());
        DeskMenuRenderer.Item(menu,"Copy Window Reference","\uE8A7",Pick);
        menu.Opening+=(sender,args)=>{
            var agents=DeskProjection.Agents(state);
            menu.Items[1].Text="Show activity · "+DeskProjection.Header(agents);
            DeskMenuRenderer.Fit(menu);
        };
        DeskMenuRenderer.Fit(menu);
        icon.ContextMenuStrip=menu;
        icon.MouseClick+=(o,e)=>{if(e.Button==MouseButtons.Left)Open();};
        if(test)return; // Off-screen checks never install hooks, watch peers or listen on pipes.
        state.changed=Refresh;state.notify=ShowStatus;
        if(!test)state.askOwner=Ask;
        if(!test){muse.Start();state.peer=()=>ExternalControl.Active()?"Another controller":muse.Status;}
        OwnerInput.Automated=()=>state.seat!=null||state.Peer!="";
        compactStatus.Text="Keebzy status";barActions.Text="Keebzy";barActions.Chosen+=BarAction;
        barActions.Hovered+=act=>{if(barHover!=act){barHover=act;drawn="";StatusWindow();}};
        roster.Chosen+=RosterAction;
        roster.Hovered+=id=>{rosterView.hover=id;PaintRoster();};
        roster.PointerInside+=inside=>{rosterHovered=inside;if(!inside){frozenOrder=null;PaintRoster();}};
        roster.Wheel+=step=>{rosterView.scroll+=step;PaintRoster();};
        anim.Tick+=(o,e)=>Animate();
        hover.Tick+=(o,e)=>Hover(Cursor.Position);
        Refresh();timer.Tick+=(o,e)=>{Interlocked.Exchange(ref pulse,state.Now);phase="expire";state.Expire(state.Now);phase="feed";ApplyFeed();UpdateFeed();phase="peer";UpdatePeer();phase="status";StatusWindow();phase="idle";};timer.Start();
        Interlocked.Exchange(ref pulse,state.Now);
        new Thread(delegate(){
            long stalled=-1,worst=0;int gc=0;bool armed=false;string where="",front="";
            while(true){
                Thread.Sleep(250);
                long beat=Interlocked.Read(ref pulse),stall=state.Now-beat;
                if(stalled>=0&&beat!=stalled){Stalled(worst,armed,where+" gc2="+(GC.CollectionCount(2)-gc),front);stalled=-1;}
                if(stall<=1000)continue;
                if(stalled!=beat){stalled=beat;where=phase;front=Front();armed=false;gc=GC.CollectionCount(2);}
                worst=stall;armed|=hook!=IntPtr.Zero;
                // Windows silently removes a low-level hook that stops answering, so an armed
                // desk exits for a clean restart. An idle stall is only recorded: the recovery
                // supervisor owns restarts of a desk that stays unresponsive.
                if(armed&&stall>2500){Stalled(stall,true,where,front);Environment.Exit(5);}
            }
        }){IsBackground=true}.Start();
        new Thread(Listen){IsBackground=true}.Start();
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int value,int size);
    static Form Window(string title,int width,int height){
        var f=new Form{Text=title,StartPosition=FormStartPosition.CenterScreen,ClientSize=new Size(width,height),
            Font=DeskStyle.UiFont(10f,FontStyle.Regular,GraphicsUnit.Point),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,
            BackColor=DeskStyle.Surface,ForeColor=DeskStyle.Text,AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi,
            AutoScroll=true};
        f.HandleCreated+=(o,e)=>{
            SetWindowDisplayAffinity(f.Handle,0x11);
            int dark=1;DwmSetWindowAttribute(f.Handle,20,ref dark,4);
        };
        f.Load+=(o,e)=>{
            var space=Screen.FromControl(f).WorkingArea;
            if(f.Height>space.Height||f.Width>space.Width){
                f.Size=new Size(Math.Min(space.Width,f.Width+SystemInformation.VerticalScrollBarWidth),Math.Min(space.Height,f.Height));
                f.Location=new Point(space.Left+(space.Width-f.Width)/2,space.Top+(space.Height-f.Height)/2);
            }
        };
        return f;
    }
    static void Header(Form f,string title,Bitmap orb=null){
        var art=orb??Presence.robot;
        if(art!=null)f.Controls.Add(new PictureBox{Image=art,SizeMode=PictureBoxSizeMode.Zoom,
            Left=24,Top=18,Width=32,Height=32,TabStop=false,BackColor=DeskStyle.Surface});
        if(title=="Keebzy"&&Presence.wordmark!=null){
            f.Controls.Add(new PictureBox{Image=Presence.wordmark,SizeMode=PictureBoxSizeMode.Zoom,
                Left=66,Top=11,Width=124,Height=44,TabStop=false,AccessibleName=title,BackColor=DeskStyle.Surface});
            return;
        }
        var h=TextLabel(f,title,66,14,f.ClientSize.Width-90,30,15.5f);
        h.Font=DeskStyle.BrandFont(15.5f,GraphicsUnit.Point);h.ForeColor=DeskStyle.Text;
    }
    static void Heading(Form f,string title,int y){
        f.Controls.Add(new SectionHeading(title){Left=24,Top=y,Width=526,Height=26});
    }
    static Label TextLabel(Form f,string text,int x,int y,int w,int h,float size){
        var l=new Label{Text=text,UseMnemonic=false,Left=x,Top=y,Width=w,Height=h,ForeColor=DeskStyle.Muted,BackColor=DeskStyle.Surface,
            Font=DeskStyle.UiFont(size,size>11?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Point),AutoEllipsis=true};
        f.Controls.Add(l);return l;
    }
    static ListBox List(Form f,int y,int height){
        var frame=new CardFrame{Left=24,Top=y,Width=f.ClientSize.Width-48,Height=height};
        var list=new ListBox{Left=2,Top=2,Width=frame.Width-4,Height=frame.Height-4,IntegralHeight=false,
            BackColor=DeskStyle.SurfaceBottom,ForeColor=DeskStyle.Text,BorderStyle=BorderStyle.None,HorizontalScrollbar=true,
            Font=DeskStyle.UiFont(9.5f,FontStyle.Regular,GraphicsUnit.Point),
            DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=32};
        list.HandleCreated+=(o,e)=>list.ItemHeight=Math.Max(32,list.Font.Height+13);
        list.DrawItem+=(o,e)=>{
            if(e.Index<0||e.Index>=list.Items.Count)return;
            var g=e.Graphics;g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var r=e.Bounds;
            using(var fill=new SolidBrush(DeskStyle.SurfaceBottom))g.FillRectangle(fill,r);
            if(e.Index>0)using(var sep=new Pen(Color.FromArgb(26,255,255,255)))g.DrawLine(sep,10,r.Top,r.Right-10,r.Top);
            if((e.State&DrawItemState.Selected)!=0)
                DeskStyle.Box(g,new RectangleF(r.X+4,r.Y+2,r.Width-8,r.Height-4),7f,Color.FromArgb(30,DeskStyle.Gold),Color.FromArgb(100,DeskStyle.Gold));
            string raw=list.Items[e.Index].ToString();
            int permSplit=raw.IndexOf("     \u00b7     ",StringComparison.Ordinal);
            if(permSplit>0){
                string decision=raw.Substring(0,permSplit);
                string site=raw.Substring(permSplit+11);
                bool allow=decision=="Allow";
                Color accent=allow?DeskStyle.Emerald:DeskStyle.Coral;
                var pill=new RectangleF(r.X+12,r.Y+(r.Height-20)/2f,52,20);
                DeskStyle.Box(g,pill,10f,Color.FromArgb(28,accent),Color.FromArgb(95,accent));
                using(var pf=DeskStyle.UiFont(11f,FontStyle.Bold))
                    DeskStyle.Write(g,decision,pf,accent,new RectangleF(pill.X,pill.Y-0.5f,pill.Width,pill.Height+1f),true);
                TextRenderer.DrawText(g,site,e.Font,new Rectangle(r.X+74,r.Y,r.Width-84,r.Height),DeskStyle.Text,
                    TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
            }else{
                int dot=raw.IndexOf(" \u00b7 ",StringComparison.Ordinal);
                if(dot>0){
                    string app=raw.Substring(0,dot),title=raw.Substring(dot+3);
                    using(var cf=DeskStyle.UiFont(11.5f)){
                        float cw=DeskStyle.DrawSurfaceChip(g,app,r.X+12,r.Y+(r.Height-20)/2f,20f,cf);
                        TextRenderer.DrawText(g,title,e.Font,new Rectangle(r.X+20+(int)Math.Ceiling(cw),r.Y,r.Width-28-(int)Math.Ceiling(cw),r.Height),DeskStyle.Text,
                            TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
                    }
                }else{
                    TextRenderer.DrawText(g,raw,e.Font,Rectangle.Inflate(r,-12,0),DeskStyle.Text,
                        TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
                }
            }
            if((e.State&DrawItemState.Focus)!=0)e.DrawFocusRectangle();
        };
        frame.Controls.Add(list);
        f.Controls.Add(frame);return list;
    }
    static void ButtonAt(Form f,string s,int x,int y,int w,Action action){
        var b=new DeskButton{Text=s,Left=x,Top=y,Width=w,Height=34};
        b.Click+=(o,e)=>action();f.Controls.Add(b);
    }
    void Check(string s,int x,int y,bool value,Action<bool> save){
        var c=new DeskCheck{Text=s,Left=x,Top=y,Checked=value,Width=258,Height=36};
        c.CheckedChanged+=(o,e)=>{save(c.Checked);state.Save();};panel.Controls.Add(c);
    }
    void Open(){panel.Show();panel.Activate();Refresh();}
    void ShowStatus(string text){
        if(panel.Visible)summary.Text=text;
    }
    IntPtr Keyboard(int code,IntPtr msg,IntPtr p){
        if(code>=0&&p!=IntPtr.Zero&&Marshal.ReadInt32(p)==27&&(Marshal.ReadInt32(p,8)&18)==0){
            bool next=(msg.ToInt32()==256||msg.ToInt32()==260);
            if(next&&!down)dispatcher.BeginInvoke(new Action(()=>Hold("stopped")));
            down=next;
        }
        return CallNextHookEx(hook,code,msg,p);
    }
    void Hold(string why){
        state.Hold(why);
        if(prompt!=null)prompt.Close();
        if(pillAskChoice==null&&state.pending!="")pillAskChoice="interrupted";
    }
    bool Cooling {get{return state.stoppedAt>0&&state.Now-state.stoppedAt<900;}}
    // Resume is the owner's alone: real input, and never inside 0.9 s of a pause.
    bool OwnerGate(bool hardware){
        if(!hardware){Toast("Needs your own mouse or keyboard");return false;}
        if(Cooling)return false;
        return true;
    }
    void OwnerResumeAgent(AgentRow a,bool hardware){
        if(a==null||!a.AllStopped||!OwnerGate(hardware))return;
        if(a.source.resume=="message"&&a.question&&!String.IsNullOrEmpty(a.thread)){
            Toast("Question pending \u00b7 opening thread");
            Delivery.Background(dispatcher,()=>Delivery.Open(a.source,a.thread,a.environment),Toast);
            return;
        }
        var routes=a.routes.Where(r=>r.stopped).ToList();
        foreach(var r in routes){
            string res=state.ResumeUnit(r.key,a.source.name+" resumed by owner");
            if(res!="ok"){Toast(res=="approval_pending"?"Finish the open approval first":"Couldn't resume. Try Resume all.");return;}
        }
        if(a.source.resume=="message"&&!String.IsNullOrEmpty(a.thread)){
            string fam=routes.Select(r=>ControlState.Family(r.route)).Distinct().Count()>1?"all":routes[0].route;
            Toast("Resume sent to "+a.label);
            Delivery.Background(dispatcher,()=>Delivered(a.source,Delivery.Message(a.source,a.thread,fam)),Toast);
        }else if(a.source.resume=="open"){
            Toast("Opened "+a.source.name);
            Delivery.Background(dispatcher,()=>Delivery.Open(a.source,a.thread,a.environment),Toast);
        }else Toast(a.label+" resumed");
        Refresh();
    }
    // End can send an owner-authored message. Require genuine owner input.
    void OwnerEndAgent(AgentRow a,bool hardware){
        if(!hardware||a==null||!a.AllStopped||Cooling)return;
        if(!state.EndAgent(a))return;
        if(rosterView.expandedKey==a.Key)rosterView.expandedKey="";
        if(DeskProjection.Agents(state).Count==0){
            expanded=false;toast="";toastUntil=0;
            if(a.source.endKind=="message"&&!String.IsNullOrEmpty(a.thread))
                Delivery.Background(dispatcher,()=>Delivery.EndMessage(a.source,a.thread),_=>{});
            Refresh();
            return;
        }
        if(a.source.endKind=="message"&&!String.IsNullOrEmpty(a.thread)){
            Toast("Ended "+a.label+" \u00b7 notifying thread");
            Delivery.Background(dispatcher,()=>{
                string outcome=Delivery.EndMessage(a.source,a.thread);
                return outcome=="started"||outcome=="queued"?a.label+" ended":a.label+" ended (notify thread in chat)";
            },Toast);
        }else Toast(a.label+" ended");
        Refresh();
    }
    void OwnerResumeAll(bool hardware){
        if(!state.Stopped||!OwnerGate(hardware))return;
        var parked=state.scoped.parked.Select(p=>new{source=Sources.Get(p.source),p.thread,p.route}).ToList();
        foreach(var j in state.jobs.Values)if(!parked.Any(p=>p.source==j.source&&p.route==j.route&&p.thread==state.ThreadOf(j.client)))parked.Add(new{source=j.source??Sources.Unknown,thread=state.ThreadOf(j.client),route=j.route});
        state.Resume("Resumed by owner");
        // One delivery per thread: the general text when more than one route resumed.
        var sends=parked.Where(p=>p.source.resume=="message"&&p.thread!=null).GroupBy(p=>p.thread)
            .Select(g=>new{g.First().source,thread=g.Key,route=g.Select(x=>ControlState.Family(x.route)).Distinct().Count()>1?"all":g.First().route}).ToList();
        var opens=parked.Where(p=>p.source.resume=="open").Select(p=>p.source).Distinct().ToList();
        Toast(sends.Count>0?"Resumed all \u00b7 telling "+sends.Count+(sends.Count==1?" thread":" threads"):"Resumed all");
        Delivery.Background(dispatcher,()=>{
            var notes=new List<string>();
            foreach(var x in sends)notes.Add(Delivered(x.source,Delivery.Message(x.source,x.thread,x.route)));
            foreach(var src in opens)notes.Add(Delivery.Open(src,null,null));
            return notes.Count==1?notes[0]:notes.Any(n=>n.StartsWith("Not sent",StringComparison.Ordinal))?notes.First(n=>n.StartsWith("Not sent",StringComparison.Ordinal)):"Resumed all";
        },Toast);
        Refresh();
    }
    static string Delivered(Source source,string outcome){
        switch(outcome){
            case "started":return source.name+" resumed \u00b7 message delivered";
            case "queued":return source.name+" resumed \u00b7 message queued for its next turn";
            case "question":return "Resumed \u00b7 not sent: "+source.name+" is waiting on your answer";
            case "no_thread":case "unsupported":return source.name+" resumed";
            default:return "Resumed \u00b7 couldn't reach "+source.name+". Tell it in chat.";
        }
    }
    void OwnerResume(string key,Source source,string route,bool hardware){
        if(String.IsNullOrEmpty(key)||!OwnerGate(hardware))return;
        string thread=ControlState.Unit(key)?key.Split('|')[0]:null;
        var meta=state.Meta(thread);
        string result=state.ResumeUnit(key,(source??Sources.Unknown).name+" resumed by owner");
        if(result!="ok"){Toast(result=="approval_pending"?"Finish the open approval first":"Couldn't resume. Try Resume all.");return;}
        source=source??Sources.Unknown;
        if(source.resume=="message"&&thread!=null){
            Toast(source.name+" resumed \u00b7 telling the thread");
            Delivery.Background(dispatcher,()=>Delivered(source,Delivery.Message(source,thread,route)),Toast);
        }else if(source.resume=="open"){
            Toast(source.name+" resumed");
            Delivery.Background(dispatcher,()=>Delivery.Open(source,thread,meta==null?null:meta.environment),Toast);
        }else Toast(source.name+" resumed");
        Refresh();
    }
    void Toast(string text){
        toast=text??"";toastUntil=state.Now+2800;state.note=toast==""?state.note:toast;
        if(panel.Visible)summary.Text=toast;
        drawn="";StatusWindow();
    }
    bool dismissed;
    string dismissedFeed="",activePassiveLabel="",barHover="";
    string pillAskChoice;
    long reviewSerial;
    readonly PresenceWindow barActions=new PresenceWindow(false,recordable:true);
    readonly RosterWindow roster=new RosterWindow();
    readonly RosterView rosterView=new RosterView();
    readonly System.Windows.Forms.Timer anim=new System.Windows.Forms.Timer{Interval=50};
    bool expanded,barBelow,rosterHovered;
    List<string> frozenOrder;
    Bitmap barBase;
    Point barAt;
    float barScale=1f;
    List<AgentRow> barAgents=new List<AgentRow>();
    List<BarHit> barHits=new List<BarHit>();
    // Hover tips: the whole text of anything cut short, plus icon/button explanations.
    readonly TipWindow tip=new TipWindow();
    readonly System.Windows.Forms.Timer hover=new System.Windows.Forms.Timer{Interval=90};
    List<TextTip> barTips=new List<TextTip>();
    readonly List<TextTip> rosterTips=new List<TextTip>();
    Point rosterAt;
    string tipKey="";
    long tipSince;
    string toast="";
    long toastUntil;
    int seenAgents;
    void HideBar(){
        if(compactStatus.Visible)compactStatus.Hide();
        if(barActions.Visible)barActions.Hide();
        if(roster.Visible)roster.Hide();
        anim.Stop();
        barTips.Clear();rosterTips.Clear();barHits.Clear();ArmHover();
        if(barBase!=null){barBase.Dispose();barBase=null;}
        drawn="";
    }
    void BarAction(string action){
        if(action=="hide"){
            if(barActions.PassiveMode)dismissedFeed=activePassiveLabel;
            else dismissed=true;
            HideBar();
        }else if(action=="expand"){
            expanded=!expanded;drawn="";
            if(expanded){rosterHovered=false;frozenOrder=null;rosterView.expandedKey="";rosterView.picker="";rosterView.scroll=0;}
            StatusWindow();
        }else if(action=="allow"||action=="deny"||action=="remember"){
            if(state.pending!=""){
                if(!OwnerInput.Owner()&&!barActions.LastOwner){Toast("Needs your own mouse or keyboard");return;}
                if(pillAskChoice!=null)return;
                pillAskChoice=action=="allow"?"once":action=="remember"?"allow":"deny";
            }
        }else if(action=="stop"){
            Hold("stopped");
        }else if(action=="resume"&&state.pending==""&&DeskStyle.CanResume(DeskProjection.Agents(state),state.Stopped)){
            OwnerResumeAll(barActions.LastOwner);
        }
    }
    List<AgentRow> OrderedForList(List<AgentRow> agents){
        var ranked=DeskProjection.BarOrder(agents);
        if(!rosterHovered||frozenOrder==null){
            frozenOrder=ranked.Select(a=>a.Key).ToList();
            return ranked;
        }
        var map=agents.ToDictionary(a=>a.Key,a=>a,StringComparer.Ordinal);
        var kept=new List<AgentRow>();
        foreach(var k in frozenOrder){AgentRow a;if(map.TryGetValue(k,out a)){kept.Add(a);map.Remove(k);}}
        foreach(var a in ranked)if(map.ContainsKey(a.Key))kept.Add(a);
        return kept;
    }
    void RosterAction(RosterHit hit,bool hardware){
        var agents=OrderedForList(DeskProjection.Agents(state));
        var a=agents.FirstOrDefault(x=>x.Key==hit.key);
        if(a==null)return;
        switch(hit.action){
            case "palette":
                rosterView.expandedKey="";
                rosterView.picker=rosterView.picker==a.Key?"":a.Key;
                Roster.Reveal(rosterView,a.Key);
                PaintRoster();return;
            case "color":
                if(!hardware||rosterView.picker!=a.Key||a.ColorPreference.path!=hit.record)return;
                if(!Crew.Choose(a.ColorPreference,hit.choice)){Toast("Color could not be saved");return;}
                drawn="";StatusWindow();return;
            case "pick":
                rosterView.picker="";
                rosterView.expandedKey=rosterView.expandedKey==a.Key?"":a.Key;
                Roster.Reveal(rosterView,a.Key);
                PaintRoster();return;
            case "pause":
                if(a==null)return;
                state.PauseAgent(a);
                if(prompt!=null)prompt.Close();
                if(state.pending!=""&&a.routes.Any(r=>state.deciding.StartsWith(r.client+".",StringComparison.Ordinal)))pillAskChoice="interrupted";
                Toast(a.label+" paused");return;
            case "resume":
                OwnerResumeAgent(a,hardware);return;
            case "end":
                OwnerEndAgent(a,hardware);return;
            case "show":
                if(a.routes.Any(r=>r.client==hit.client&&r.route==hit.route&&!r.stopped))Follow(hit.client);return;
            case "open":
                if(a==null)return;
                Toast("Opening "+a.source.name);
                Delivery.Background(dispatcher,()=>Delivery.Open(a.source,a.thread,a.environment),Toast);
                return;
        }
    }
    void StatusWindow(){
        if(fixture)return;
        UpdateRunnerFrame();
        if(state.jobs.Count==0&&state.contenders.Count==0&&!state.Stopped&&feedParts.Length==0&&state.pending==""){dismissed=false;expanded=false;HideBar();return;}
        if(toast!=""&&state.Now>toastUntil){toast="";drawn="";}
        var p=Cursor.Position;
        UpdateBar(p,Screen.FromPoint(p).WorkingArea,Presence.Dpi(p));
    }
    void UpdateRunnerFrame(){
        bool visible=state.jobs.Values.Any(DeskProjection.IsWorkstation)&&state.hold==""&&state.pending==""&&Presence.DefaultDesktop()&&
            !state.jobs.Values.Any(job=>job.route=="Cua");
        if(!visible){
            if(runnerFrame!=null){runnerFrame.Dispose();runnerFrame=null;}
            return;
        }
        if(runnerFrame!=null&&runnerFrame.Current())return;
        if(runnerFrame!=null)runnerFrame.Dispose();
        runnerFrame=new DesktopFrame("Muse",recordable:false,title:"Keebzy edge");
        runnerFrame.Show(255);
    }
    void UpdateBar(Point p,Rectangle surface,float dpi){
        var agents=DeskProjection.Agents(state);
        if(agents.Count==0||agents.Count>seenAgents||agents.Any(a=>a.state=="Review")||state.pending!="")dismissed=false;
        seenAgents=agents.Count;
        bool passive=agents.Count==0&&state.pending==""&&!state.Stopped;
        string label=passive?(feedParts.FirstOrDefault(s=>s!="Runner   /   computer_use")??""):"rows";
        if(passive&&label!=dismissedFeed&&label=="")dismissedFeed="";
        if(label==""||(passive?label==dismissedFeed:dismissed)||state.settings.compact||prompt!=null||
            (panel.Visible&&state.pending=="")||!Presence.DefaultDesktop()||(state.Peer!=""&&state.pending=="")){
            expanded=false;HideBar();return;
        }
        if(passive){if(roster.Visible)roster.Hide();expanded=false;anim.Stop();PaintPassive(label,p,surface,dpi);}
        else PaintBar(agents,p,surface,dpi);
    }
    bool privateBar;
    void Private(bool hide){
        if(privateBar==hide)return;
        // Keep the independent Workstation surfaces out of screen captures.
        uint affinity=hide?0x11u:0u;
        SetWindowDisplayAffinity(compactStatus.Handle,affinity);
        SetWindowDisplayAffinity(barActions.Handle,affinity);
        privateBar=hide;
    }
    void PaintPassive(string label,Point cursor,Rectangle rect,float dpi){
        float scale=DeskStyle.BarScale(dpi,rect.Width);
        int hideL,hideR;
        int logicalW=DeskStyle.MeasurePassiveLogicalWidth(label,out hideL,out hideR);
        var size=new Size((int)Math.Ceiling(logicalW*scale),(int)Math.Ceiling(DeskStyle.BarHeight(1)*scale));
        var location=DeskStyle.BarPosition(cursor,rect,size,compactStatus.Visible?(Point?)compactStatus.Location:null);
        string stamp="passive:"+label+":"+location.X+":"+location.Y+":"+size.Width+":"+state.settings.color;
        if(drawn==stamp&&compactStatus.Visible&&barActions.Visible)return;
        Private(false);
        activePassiveLabel=label;
        compactStatus.Text="Keebzy status";barActions.Text="Keebzy actions";
        string t,d;DeskStyle.SplitFeed(label,out t,out d);
        compactStatus.AccessibleName=t+(d==""?"":". "+d);
        barActions.AccessibleName="Hide notice";
        using(var b=DeskStyle.Bar(label,scale,state.settings.color,true))
            barActions.PaintPassiveActions(compactStatus,b,location,scale,hideL,hideR);
        drawn=stamp;
    }
    internal static AgentRow Requester(ControlState state,List<AgentRow> agents){
        var known=agents.FirstOrDefault(a=>a.source==state.pendingSource&&a.routes.Any(r=>state.deciding.StartsWith(r.client+".",StringComparison.Ordinal)));
        return known??(state.pendingSource==null?null:new AgentRow{source=state.pendingSource,label=state.pendingSource.name});
    }
    void PaintBar(List<AgentRow> agents,Point cursor,Rectangle rect,float dpi){
        bool asking=state.pending!="";
        float scale=DeskStyle.BarScale(dpi,rect.Width,asking);
        var order=DeskProjection.BarOrder(agents);
        var size=DeskStyle.BarSize(scale,false,1);
        if(asking){
            int height=94+DeskStyle.TargetHeight(state.pending,DeskStyle.AskPillWidth-36,scale);
            if((height+30)*scale>rect.Height){pillAskChoice="interrupted";HideBar();return;}
            size=new Size((int)Math.Ceiling((DeskStyle.AskPillWidth+DeskStyle.ShadowX*2)*scale),
                (int)Math.Ceiling((height+DeskStyle.ShadowTop+DeskStyle.ShadowBottom)*scale));
        }
        Point? anchor=barActions.Visible?(Point?)barActions.Location:null;
        var location=DeskStyle.BarPosition(cursor,rect,size,anchor);
        barBelow=location.Y<rect.Top+rect.Height/2;
        bool cooling=Cooling;
        bool allHeld=DeskStyle.CanResume(agents,state.Stopped);
        string activeToast=state.Now<toastUntil?toast:"";
        AgentRow askAgent=asking?Requester(state,order):null;
        string stamp=state.deciding+":"+state.pendingRisk+":"+(askAgent==null?"":askAgent.label)+":"+state.settings.reducedMotion+":"+location.X+":"+location.Y+":"+size.Width+":"+size.Height+":"+expanded+":"+barBelow+":"+barHover+":"+cooling+":"+allHeld+":"+activeToast+":"+state.pending+":"+state.pendingAction+":"+
            string.Join("|",order.Select(a=>a.Key+"/"+a.ColorPreference.Color.ToArgb()+"/"+a.ColorPreference.chosen+"/"+a.label+"/"+DeskStyle.Surfaces(a)+"/"+a.state+"/"+a.title+"/"+a.detail+"/"+a.pointer+"/"+a.question+"/"+a.review+"/"+String.Join(",",a.routes.Select(r=>r.client+":"+r.activity+":"+r.active+":"+r.stopped))));
        rosterView.agents=OrderedForList(agents);rosterView.reduced=state.settings.reducedMotion;rosterView.cooling=cooling;
        if(drawn==stamp&&barActions.Visible)return;
        bool muse=agents.Any(a=>a.source==Sources.Muse)||(asking&&state.pendingSource==Sources.Muse);
        Private(muse);roster.Private(muse);tip.Private(muse);
        barActions.Text="Keebzy";
        barActions.AccessibleName="Keebzy. "+(asking?state.pendingAction+" · "+state.pending+". ":"")+string.Join(". ",order.Select(a=>a.Accessible))+". "+(allHeld&&!asking?"Resume everyone":"Stop all, Escape");
        if(barBase!=null)barBase.Dispose();
        var view=new BarView{expanded=expanded,below=barBelow,allHeld=allHeld,cooling=cooling,hover=barHover,toast=activeToast,
            request=state.deciding+":"+reviewSerial,askSubject=state.pending,askRisk=state.pendingRisk,askAction=state.pendingAction,askAgent=askAgent};
        barBase=DeskStyle.Bar(order,scale,view);
        barAt=location;barScale=scale;barAgents=order;barTips=view.tips;barHits=view.hits;
        using(var b=(Bitmap)barBase.Clone()){
            DeskStyle.CrewInto(b,scale,order,Phase(),state.settings.reducedMotion);
            barActions.PaintBarA(compactStatus,b,location,scale,barHits);
        }
        tip.Raise();
        drawn=stamp;
        if(!asking&&Crew.Animated(order,state.settings.reducedMotion))anim.Start();else anim.Stop();
        PaintRoster();
    }
    float Phase(){return state.Now/1000f;}
    // Animate the gold rim over the cached capsule.
    void Animate(){
        if(barBase==null||!barActions.Visible||state.settings.reducedMotion){anim.Stop();return;}
        if(rosterOpened!=0&&roster.Visible)PaintRoster();
        if(!Crew.Animated(barAgents,false)){if(rosterOpened==0||!roster.Visible)anim.Stop();return;}
        using(var frame=(Bitmap)barBase.Clone()){
            DeskStyle.CrewInto(frame,barScale,barAgents,Phase(),false);
            barActions.PaintAt(frame,barAt);
        }
        tip.Raise();
    }
    long rosterOpened;
    void PaintRoster(){
        if(!expanded||state.pending!=""||barBase==null||!barActions.Visible||rosterView.agents.Count==0){
            if(roster.Visible)roster.Hide();
            rosterTips.Clear();ArmHover();return;
        }
        rosterView.cooling=Cooling;
        using(var image=Roster.Draw(rosterView,barScale,roster.hits,rosterTips)){
            roster.ScaleFactor=barScale;
            int rx=barAt.X+(barBase.Width-image.Width)/2;
            int gap=(int)Math.Round((DeskStyle.ShadowBottom+DeskStyle.ShadowTop-6)*barScale);
            var at=barBelow?new Point(rx,barAt.Y+barBase.Height-gap):new Point(rx,barAt.Y-image.Height+gap);
            roster.AccessibleName="Keebzy roster. "+DeskProjection.Header(rosterView.agents)+". "+string.Join(". ",roster.hits.Where(h=>h.name!=null).Select(h=>h.name));
            // Fade the roster only. The Stop button never moves or waits for animation.
            if(!roster.Visible&&!rosterView.reduced)rosterOpened=state.Now;
            if(rosterView.reduced||state.Now-rosterOpened>=100)rosterOpened=0;
            byte alpha=rosterOpened==0?(byte)255:(byte)Math.Min(255,150+state.Now-rosterOpened);
            roster.PaintAt(image,at,alpha);
            if(rosterOpened!=0)anim.Start();
            rosterAt=at;
        }
        tip.Raise();ArmHover();
    }
    void ArmHover(){
        if((barActions.Visible&&(barTips.Count>0||barHits.Count>0))||(roster.Visible&&(rosterTips.Count>0||roster.hits.Count>0))){if(!hover.Enabled)hover.Start();return;}
        hover.Stop();tipKey="";tip.Dismiss();
    }
    static TextTip TipAt(List<TextTip> tips,Point origin,float scale,Point p){
        foreach(var t in tips){
            var r=t.area;
            if(p.X>=origin.X+r.Left*scale&&p.X<origin.X+r.Right*scale&&p.Y>=origin.Y+r.Top*scale&&p.Y<origin.Y+r.Bottom*scale)return t;
        }
        return null;
    }
    void Hover(Point p){
        Point origin=rosterAt;
        TextTip found=null;
        if(roster.Visible){
            found=TipAt(rosterTips,rosterAt,barScale,p);
            if(found==null){
                var rh=roster.At(new Point(p.X-rosterAt.X,p.Y-rosterAt.Y));
                if(rh!=null&&!String.IsNullOrEmpty(rh.tip))found=new TextTip{area=rh.area,x=rh.area.X,text=rh.tip};
            }
        }
        if(found==null&&barActions.Visible){
            origin=barAt;
            found=TipAt(barTips,barAt,barScale,p);
            if(found==null){
                float lx=(p.X-barAt.X)/barScale,ly=(p.Y-barAt.Y)/barScale;
                for(int i=barHits.Count-1;i>=0;i--){
                    if(barHits[i].area.Contains(lx,ly)&&!String.IsNullOrEmpty(barHits[i].tip)){
                        found=new TextTip{area=barHits[i].area,x=barHits[i].area.X,text=barHits[i].tip};break;
                    }
                }
            }
        }
        string key=found==null?"":found.Key(origin);
        if(key!=tipKey){tipKey=key;tipSince=state.Now;if(tip.Showing!="")tip.Dismiss();return;}
        if(found==null||tip.Showing==key||state.Now-tipSince<360)return;
        RectangleF card;
        var image=DeskStyle.Tip(found.text,barScale,out card);
        var display=Screen.FromPoint(p);
        var screen=display.Bounds.Contains(p)?display.WorkingArea:new Rectangle(-100000,-100000,200000,200000);
        float s=barScale;
        int x=(int)Math.Round(origin.X+(found.x-card.X-DeskStyle.TipInset)*s);
        int above=(int)Math.Round(origin.Y+(found.Avoid.Top-4f-card.Bottom)*s);
        int below=(int)Math.Round(origin.Y+(found.Avoid.Bottom+4f-card.Top)*s);
        int y=barBelow?below:above;
        if(y+card.Top*s<screen.Top)y=below;
        if(y+card.Bottom*s>screen.Bottom)y=above;
        x=Math.Max(screen.Left-(int)(card.X*s),Math.Min(x,screen.Right-(int)Math.Ceiling(card.Right*s)));
        tip.Present(key,found.text,image,new Point(x,y),state.settings.reducedMotion);
    }
    static string Front(){
        try{int pid;ControlState.GetWindowThreadProcessId(GetForegroundWindow(),out pid);using(var p=Process.GetProcessById(pid))return p.ProcessName;}
        catch{return "";}
    }
    // One bounded line per UI stall over a second: where the UI thread was and which app was in front.
    static void Stalled(long ms,bool armed,string where,string front){
        try{
            var file=Path.Combine(Root,"stalls.log");
            var info=new FileInfo(file);
            if(info.Exists&&info.Length>65536){File.Copy(file,file+".1",true);File.Delete(file);}
            File.AppendAllText(file,String.Format(CultureInfo.InvariantCulture,"{0:o} stall={1}ms armed={2} phase={3} front={4}\r\n",DateTime.UtcNow,ms,armed,where,front));
        }catch{}
    }
    void Refresh(){
        bool armed=!fixture&&state.hold==""&&(state.jobs.Count>0||state.contenders.Count>0||state.pending!="");
        if(armed&&hook==IntPtr.Zero){
            down=GetAsyncKeyState(27)<0;
            hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
            if(hook==IntPtr.Zero){state.Hold("stopped");return;}
        }else if(!armed&&hook!=IntPtr.Zero){UnhookWindowsHookEx(hook);hook=IntPtr.Zero;}
        var rows=DeskProjection.Rows(state);
        string peer=state.Peer;
        string line=state.hold!=""?state.note:peer!=""?"Waiting · "+peer:rows.Count>0?DeskProjection.Summary(rows):feedParts.Length>0?feedParts[0]:state.note;
        panel.Text="Keebzy";
        string tip=rows.Count==1&&state.hold==""&&peer==""?"Keebzy · "+rows[0].label+" · "+rows[0].activity:"Keebzy · "+line;
        string was=phase;phase="tray";
        icon.Text=tip.Substring(0,Math.Min(62,tip.Length));
        bool needsReview=state.pending!=""||DeskProjection.Agents(state).Any(a=>!a.AllStopped&&(a.review||a.question));
        bool anyPaused=state.Stopped&&rows.All(r=>r.stopped);
        icon.Icon=needsReview?reviewIcon:anyPaused?pausedIcon:armed||feedParts.Length>0?robot:idleRobot;
        phase=was;
        StatusWindow();
        if(!panel.Visible)return;
        summary.Text=line;
        work.Display(rows,feedParts,state.hold=="");
        int prior=permissions.SelectedIndex;permissions.Items.Clear();
        foreach(var p in state.settings.permissions)permissions.Items.Add(PermissionLine(p.Value,p.Key));
        FitRows(permissions);
        if(permissions.Items.Count>0&&prior>=0)permissions.SelectedIndex=Math.Min(prior,permissions.Items.Count-1);
    }

    static void FitRows(ListBox list){
        int width=0;
        foreach(var item in list.Items)
            width=Math.Max(width,TextRenderer.MeasureText(item.ToString(),list.Font).Width+20);
        list.HorizontalExtent=width;
    }    static string PermissionLine(string decision,string site){
        return (decision=="allow"?"Allow":"Block")+"     ·     "+site;
    }
    // Feed files are written outside this process (SYSTEM mesh reader and the
    // Workstation runner). Read them off the UI thread so a slow filesystem or
    // filter driver can never stall the desk, Esc hook or approvals. Only the
    // latest completed snapshot is applied, on the UI thread, when it changes.
    void ApplyFeed(){
        string[] parts=null;bool runner=false,has=false;
        lock(feedLock){
            if(feedHasResult){parts=feedPendingParts??new string[0];runner=feedPendingRunner;feedHasResult=false;has=true;}
        }
        if(!has)return;
        bool same=parts.Length==feedParts.Length;
        if(same)for(int i=0;i<parts.Length;i++)if(parts[i]!=feedParts[i]){same=false;break;}
        if(same)return;
        feedParts=parts;runnerActive=runner;Refresh();
    }
    void UpdateFeed(){
        if(fixture)return;
        if(state.Now-feedAt<1000)return;
        feedAt=state.Now;
        if(feedReading)return;
        feedReading=true;
        try{
            ThreadPool.QueueUserWorkItem(delegate{
                string[] parts;bool runner=false;
                try{parts=AgentFeed.Observe(out runner);}catch{parts=new string[0];runner=false;}
                lock(feedLock){feedPendingParts=parts;feedPendingRunner=runner;feedHasResult=true;}
                feedReading=false;
            });
        }catch{feedReading=false;}
    }
    // A peer session hides the floating bar so the peer can never click into it, and
    // brings it back when the session ends. The tray says why.
    void UpdatePeer(){
        string peer=state.Peer;
        if(peer==peerShown)return;
        state.RevokeForPeer();
        peerShown=peer;drawn="";
        if(peer!=""){
            tip.Dismiss();
            if(state.pending!="")pillAskChoice="peer_control";
            if(prompt!=null)prompt.Close();
        }
        Refresh();
    }
    void Decide(string action){
        string key=permissions.SelectedIndex>=0?state.settings.permissions.Keys.ElementAt(permissions.SelectedIndex):"";
        if(permissions.SelectedIndex<0&&work.Selected!=null){var fj=Latest(work.Selected);key=fj==null?"":fj.subject;}
        if(String.IsNullOrEmpty(key))return;
        if(action=="")state.settings.permissions.Remove(key);else state.settings.permissions[key]=action;
        state.PolicyChanged();state.Save();
    }
    Work Latest(string client){
        return state.jobs.Values.Where(j=>j.client==client).OrderByDescending(j=>j.active).FirstOrDefault();
    }
    void Follow(){
        var rows=DeskProjection.Rows(state);
        var top=rows.FirstOrDefault(r=>r.pointer)??rows.FirstOrDefault();
        Follow(work.Selected??(top==null?null:top.client));
    }
    void Follow(string chosen){
        var job=chosen==null?null:Latest(chosen);
        if(job==null){Open();return;}
        if(job.hwnd==0){state.show=job.client;ShowStatus("Requested current browser tab");return;}
        if(ControlState.App(job.hwnd,job.pid)!=job.subject){ShowStatus("Window changed. Observe again.");return;}
        IntPtr h=(IntPtr)job.hwnd;
        if(IsIconic(h))ShowWindowAsync(h,9);
        SetForegroundWindow(h);
    }
    static ListBox PickerLayout(Form f){
        Header(f,"Copy Window Reference",Presence.orbIdle);
        TextLabel(f,"Select a window to copy its reference.",66,42,484,22,9.5f);
        return List(f,80,244);
    }
    void Pick(){
        using(var f=Window(panel.Text,574,400)){
            var list=PickerLayout(f);var rows=new List<Tuple<long,int,string>>();
            EnumWindows(delegate(IntPtr h,IntPtr ignored){
                int pid;ControlState.GetWindowThreadProcessId(h,out pid);
                if(pid<=0||pid==Process.GetCurrentProcess().Id||!IsWindowVisible(h))return true;
                var text=new StringBuilder(180);if(GetWindowText(h,text,180)==0)return true;
                var app=ControlState.App((long)h,pid);if(app=="")return true;
                list.Items.Add(Path.GetFileName(app)+" · "+text);rows.Add(Tuple.Create((long)h,pid,app));return true;
            },IntPtr.Zero);
            FitRows(list);
            var hint=TextLabel(f,"",24,320,526,19,9);
            ButtonAt(f,"Copy Reference",23,341,176,()=>{
                if(list.SelectedIndex<0)return;
                var w=rows[list.SelectedIndex];
                if(ControlState.App(w.Item1,w.Item2)!=w.Item3)return;
                try{Clipboard.SetText("Use the "+Path.GetFileName(w.Item3)+" window with HWND "+w.Item1+" and PID "+w.Item2+". Recheck both before acting. Do not substitute another window.");f.Close();}catch{hint.Text="Clipboard busy. Try again.";}
            });
            ButtonAt(f,"Cancel",208,341,108,()=>f.Close());f.ShowDialog();
        }
    }
    internal static void DecisionLayout(Form f,string subject,string risk,string action,Action<string> choose,string agent=""){
        Header(f,risk=="Access"?"Access request":"Action approval",Presence.orbReview);
        var reason=CultureInfo.InvariantCulture.TextInfo.ToTitleCase(risk.Replace('_',' '));
        var label=TextLabel(f,(agent==""?"":agent+" · ")+(risk=="Access"?action:reason+" · "+action),66,42,484,26,9.5f);
        label.ForeColor=DeskStyle.Muted;
        int height=Math.Max(54,DeskStyle.TargetHeight(subject,490,1f)+28);
        f.ClientSize=new Size(574,height+204);
        f.Controls.Add(new TargetCard(subject){Left=24,Top=82,Width=526,Height=height});
        TextLabel(f,"This request expires after 25 seconds.",24,height+94,526,22,9);
        int y=height+138;
        ButtonAt(f,"Allow Once",24,y,125,()=>choose("once"));
        if(risk=="Access")ButtonAt(f,"Remember",157,y,125,()=>choose("allow"));
        ButtonAt(f,"Block",290,y,125,()=>choose("block"));
        ButtonAt(f,"Decline",424,y,126,()=>choose("deny"));
    }
    string Ask(string subject,string risk,string action){
        // Oversize targets use the scrollable approval dialog.
        var point=Cursor.Position;
        var available=Screen.FromPoint(point).WorkingArea;
        float scale=DeskStyle.BarScale(Presence.Dpi(point),available.Width,true);
        bool fits=subject.Length<=512&&(125+DeskStyle.TargetHeight(subject,DeskStyle.AskPillWidth-36,scale))*scale<available.Height;
        if(fits&&!state.settings.compact&&!panel.Visible&&Presence.DefaultDesktop()){
            var foreground=GetForegroundWindow();
            ++reviewSerial;
            pillAskChoice=null;
            drawn="";
            Refresh();
            long deadline=state.Now+25000;
            while(pillAskChoice==null&&state.Now<deadline&&state.hold==""){
                Application.DoEvents();
                if(state.Peer!="")pillAskChoice="peer_control";
                else if(GetForegroundWindow()!=foreground)pillAskChoice="interrupted";
                Thread.Sleep(15);
            }
            string res=pillAskChoice??(state.hold!=""?"interrupted":"timeout");
            pillAskChoice=null;
            drawn="";
            return res;
        }
        string answer="dismissed";
        using(var f=Window("Keebzy",574,264))
        using(var timeout=new System.Windows.Forms.Timer{Interval=25000}){
            prompt=f;f.TopMost=true;
            f.Deactivate+=(o,e)=>{if(f.Visible&&answer=="dismissed"){answer="interrupted";f.Close();}};
            var agent=Requester(state,DeskProjection.Agents(state));
            DecisionLayout(f,subject,risk,action,result=>{answer=result;f.Close();},agent==null?"":agent.label);
            timeout.Tick+=(o,e)=>{answer="timeout";f.Close();};timeout.Start();
            try{Refresh();f.ShowDialog();}finally{prompt=null;}
        }
        return answer;
    }
    void Listen(){
        var user=WindowsIdentity.GetCurrent().User;
        var acl=new PipeSecurity();acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(user,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        while(true){
            connections.WaitOne();
            try{
                var stream=new NamedPipeServerStream(pipe,PipeDirection.InOut,10,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,8192,8192,acl);
                stream.WaitForConnection();
                ThreadPool.QueueUserWorkItem(_=>Serve(stream));
            }catch{connections.Release();Thread.Sleep(250);}
        }
    }
    void Serve(NamedPipeServerStream stream){
        try{using(stream)using(var timer=new System.Threading.Timer(_=>stream.Dispose(),null,30000,Timeout.Infinite)){
            var bytes=new byte[4096];int n=0;
            // One request per pipe. Buffer fragmented reads while preserving the byte limit and LF delimiter.
            var input=new BufferedStream(stream,bytes.Length);
            for(;n<bytes.Length;n++){int b=input.ReadByte();if(b<0)return;if(b==10)break;bytes[n]=(byte)b;}
            if(n==bytes.Length)return;
            var json=new JavaScriptSerializer{MaxJsonLength=4096,RecursionLimit=4};
            var request=json.Deserialize<ControlRequest>(Encoding.UTF8.GetString(bytes,0,n));
            // Attribute by the connected process, never by request fields alone.
            int clientPid;string image;
            var source=Sources.Client(stream.SafePipeHandle.DangerousGetHandle(),out clientPid,out image)?
                Sources.Identify(request,clientPid,image,fixture):Sources.Unknown;
            if(request!=null)request.caller=clientPid;
            // A contender waits here, visibly, for the single physical seat. It never
            // receives a queued action: on release it gets permission to proceed now.
            var deadline=state.clock.ElapsedMilliseconds+8000;
            string reply;
            while(true){
                string result=null;
                reply=(string)dispatcher.Invoke(new Func<string>(()=>{
                    if(request!=null&&(request.op=="probe"||request.op=="publish"))
                        return json.Serialize(state.SampleTurn(request,source,state.Now));
                    result=state.Handle(request,source);
                    if(result=="withdrawn"&&state.pending!=""){
                        pillAskChoice="interrupted";if(prompt!=null)prompt.Close();
                    }
                    if(result=="stopped"){if(prompt!=null)prompt.Close();}
                    if(result=="input_busy")return null;
                    return json.Serialize(new {result,generation=state.generation,inventory=request==null?null:request.inventory,scopedPause=state.Stopped,busy=state.jobs.Values.Any(v=>v.active)||state.pending!=""||state.Peer!="",mode=state.settings.color,quiet=true,reduced=state.settings.reducedMotion,compact=true,source=source.id,workstationBar=request!=null&&request.client=="workstation"&&request.route=="Desktop",desktopLease=result=="ok"&&state.HasDesktopLease(request)});
                }));
                if(reply!=null)break;
                if(state.clock.ElapsedMilliseconds>deadline||!stream.IsConnected){
                    reply=json.Serialize(new {result="input_busy",busy=true,mode=state.settings.color,quiet=true,source=source.id});break;
                }
                Thread.Sleep(60);
            }
            var output=Encoding.UTF8.GetBytes(reply+"\n");
            stream.Write(output,0,output.Length);stream.Flush();
        }}catch{}finally{connections.Release();}
    }    protected override void Dispose(bool disposing){
        if(disposing){if(hook!=IntPtr.Zero)UnhookWindowsHookEx(hook);icon.Visible=false;icon.ContextMenuStrip.Dispose();icon.Dispose();robot.Dispose();idleRobot.Dispose();pausedIcon.Dispose();reviewIcon.Dispose();warning.Dispose();barActions.Dispose();compactStatus.Dispose();roster.Dispose();anim.Dispose();tip.Dispose();hover.Dispose();if(barBase!=null)barBase.Dispose();if(runnerFrame!=null)runnerFrame.Dispose();panel.Dispose();dispatcher.Dispose();timer.Dispose();}
        base.Dispose(disposing);
    }
}

// Display-only feed: the same positive-proof sources the Remote PC tray activity light uses.
// Runner: the workstation agent's activity.json (a fresh heartbeat means a claimed job is running).
// MeshCentral: mesh-sessions.json (only sessions whose role is "agent"; owner sessions never count).
// A stale or unreadable source shows nothing. This feed never gates, holds or approves anything;
// it only mirrors external agent activity into the desk's tray text, work list and status strip.
internal static class AgentFeed {
    // Feed paths and schemas belong to the local supervisor, never the package.
    static readonly string RunnerPath=Environment.GetEnvironmentVariable("KEEBZY_ACTIVITY_FILE")??Sources.ActivityPath;
    static readonly string MeshPath=Environment.GetEnvironmentVariable("KEEBZY_SESSIONS_FILE")??Sources.SessionsPath;
    static bool Feed(Dictionary<string,object> doc,string variable){
        string schema=Environment.GetEnvironmentVariable(variable)??(variable=="KEEBZY_ACTIVITY_SCHEMA"?Sources.ActivitySchema:Sources.SessionsSchema);
        return doc!=null&&!String.IsNullOrEmpty(schema)&&Get(doc,"schema")==schema;
    }
    static string ReadText(string path){
        if(String.IsNullOrEmpty(path)||!Path.IsPathRooted(path))return null;
        try{
            using(var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                if(s.Length>16384)return "";
                using(var r=new StreamReader(s,Encoding.UTF8))return r.ReadToEnd();
            }
        }catch{return null;}
    }
    static Dictionary<string,object> Parse(string text){
        try{return new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string,object>;}catch{return null;}
    }
    static string Get(Dictionary<string,object> m,string k){object v;return m!=null&&m.TryGetValue(k,out v)?v as string:null;}
    static bool Fresh(string text,DateTime now){
        DateTime p;if(text==null||!DateTime.TryParse(text,CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal|DateTimeStyles.AssumeUniversal,out p))return false;
        var s=(now-p).TotalSeconds;return s>=-60&&s<=30;
    }
    static string Clean(string s){
        if(String.IsNullOrEmpty(s))return "";
        var t=new string(s.Where(c=>Char.IsLetterOrDigit(c)||c=='_'||c=='-'||c==' ').ToArray());
        return t.Length>28?t.Substring(0,28):t;
    }
    public static string[] Read(){bool ignored;return Observe(out ignored);}
    internal static string[] Observe(out bool computerUse){
        computerUse=false;
        var parts=new List<string>();var now=DateTime.UtcNow;
        var doc=Parse(ReadText(RunnerPath));
        if(Feed(doc,"KEEBZY_ACTIVITY_SCHEMA")&&Fresh(Get(doc,"heartbeat_at"),now)){
            computerUse=Get(doc,"operation")=="computer_use";
            var op=Clean(Get(doc,"operation"));parts.Add("Runner   /   "+(op==""?"job":op));
        }
        var mesh=Parse(ReadText(MeshPath));
        if(Feed(mesh,"KEEBZY_SESSIONS_SCHEMA")&&Fresh(Get(mesh,"generated_at"),now)){
            object raw;var sessions=mesh.TryGetValue("sessions",out raw)?raw as System.Collections.IEnumerable:null;
            if(sessions!=null)foreach(var item in sessions){
                var s=item as Dictionary<string,object>;if(s==null)continue;
                if(Get(s,"role")!="agent")continue;
                object idleVal;if(s.TryGetValue("idle",out idleVal)&&idleVal is bool&&(bool)idleVal)continue;
                var label=Clean((Get(s,"user")??"agent")+" "+(Get(s,"kind")??"session"));
                parts.Add("MeshCentral   /   "+(label==""?"agent session":label));
            }
        }
        return parts.ToArray();
    }
}

// Any controller in this Windows session can advertise an active control
// session by keeping this named event open. We never set it or retain a handle.
internal static class ExternalControl {
    internal const string Name=@"Local\Keebzy.ExternalControl.v1";
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr OpenEvent(uint access,bool inherit,string name);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    internal static bool Active(string name=Name){
        var handle=OpenEvent(0x100000,false,name); // SYNCHRONIZE only
        if(handle==IntPtr.Zero)return Marshal.GetLastWin32Error()!=2; // only ERROR_FILE_NOT_FOUND is idle
        CloseHandle(handle);return true;
    }
}

// Only a matching session end or loss of the originating process releases a
// confirmed Muse session. A quiet interval, approval or log rotation cannot.
internal sealed class PeerSession {
    internal string id="";
    internal int pid;
}
internal static class MusePeer {
    internal const string Name="Muse for Windows";
    internal static void Apply(PeerSession s,string line){
        if(String.IsNullOrEmpty(line)||(!line.Contains("computer_session_")&&!line.Contains("[Instance] pid=")))return;
        var parser=new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=8};
        try{
            var doc=parser.DeserializeObject(line) as Dictionary<string,object>;
            object raw;
            if(doc==null||!doc.TryGetValue("pid",out raw)||!(raw is int)||(int)raw<=0)return;
            int pid=(int)raw;
            var msg=doc.TryGetValue("message",out raw)?raw as string:null;
            if(msg==null)return;
            const string start="[Event] node/computer_session_started ",end="[hatch_node_operations] ";
            if(msg.StartsWith("[Instance] pid=",StringComparison.Ordinal)){
                if(pid!=s.pid){s.id="";s.pid=pid;}
            }else if(msg.StartsWith(start,StringComparison.Ordinal)){
                var field=msg.Substring(start.Length).Split(' ').FirstOrDefault(x=>x.StartsWith("session_id=",StringComparison.Ordinal));
                s.id=field==null||field.Length<=11?"?":field.Substring(11);
                s.pid=pid;
            }else if(s.pid==pid&&s.id!=""&&s.id!="?"&&msg.StartsWith(end,StringComparison.Ordinal)){
                var evt=parser.DeserializeObject(msg.Substring(end.Length)) as Dictionary<string,object>;
                if(evt!=null&&evt.TryGetValue("event_type",out raw)&&raw as string=="computer_session_ended"&&
                   evt.TryGetValue("session_id",out raw)&&raw as string==s.id)s.id="";
            }
        }catch(ArgumentException){}catch(InvalidOperationException){}
    }
    internal static bool Live(PeerSession s,bool running){return s.id!=""&&running;}
}

internal sealed class MuseWatch {
    readonly PeerSession session=new PeerSession();
    readonly string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Packages","Facebook.Muse_8xx8rvfyw5nnt","LocalState","logs","debug.jsonl");
    const string Unavailable="Muse status unavailable";
    long offset,created;
    bool seen;
    volatile string status=Unavailable;
    internal string Status {get{return status;}}
    internal void Start(){
        new Thread(()=>{
            while(true){
                try{Poll();}
                catch(FileNotFoundException){Missing();}
                catch(DirectoryNotFoundException){Missing();}
                catch{status=Unavailable;}
                Thread.Sleep(300);
            }
        }){IsBackground=true,Priority=ThreadPriority.BelowNormal}.Start();
    }
    void Missing(){
        // No app or log on this PC is normal. During rotation preserve a
        // known live session. Never let an observation error exit the desk.
        try{status=seen&&Running(session.pid)?Unavailable:"";}
        catch{status=Unavailable;}
    }
    static bool Running(int pid){
        if(pid<=0)return false;
        try{using(var p=Process.GetProcessById(pid))return !p.HasExited&&p.ProcessName.Equals("Muse.Root",StringComparison.OrdinalIgnoreCase);}
        catch(ArgumentException){return false;}
        catch(InvalidOperationException){return false;}
    }
    void Poll(){
        if(!seen&&!Directory.Exists(Path.GetDirectoryName(path))){status="";return;}
        using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
            seen=true;
            long born=File.GetCreationTimeUtc(path).Ticks,length=fs.Length;
            if(created!=born||length<offset){created=born;offset=0;}
            if(length>offset){
                fs.Seek(offset,SeekOrigin.Begin);
                var bytes=new byte[Math.Min(length-offset,1024*1024)];
                int n=0;while(n<bytes.Length){int r=fs.Read(bytes,n,bytes.Length-n);if(r<=0)break;n+=r;}
                int end=Array.LastIndexOf(bytes,(byte)'\n',n-1,n);
                if(end<0){status=Unavailable;return;}
                foreach(var line in Encoding.UTF8.GetString(bytes,0,end).Split('\n'))MusePeer.Apply(session,line.TrimEnd('\r'));
                offset+=end+1;
                if(offset<length){status=Unavailable;return;}
            }
        }
        status=MusePeer.Live(session,session.id!=""&&Running(session.pid))?MusePeer.Name:"";
    }
}
