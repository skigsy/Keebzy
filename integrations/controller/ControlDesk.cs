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
    readonly OwnerCommands ownerCommands;
    bool syncingSettings;
    Action syncSettings=delegate{};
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
    static Icon FaceIcon(string expression,string badge){
        using(var art=new Bitmap(64,64))
        using(var g=Graphics.FromImage(art)){
            Drift.Face(g,31,30,52,Drift.Swatch(0),expression,badge,23,0,true);
            return TrayIcon(art);
        }
    }
    static Icon WarningIcon(){
        using(var art=SystemIcons.Warning.ToBitmap())return TrayIcon(art);
    }
    readonly Icon robot=FaceIcon("working",""),idleRobot=FaceIcon("thinking",""),pausedIcon=FaceIcon("paused","paused"),reviewIcon=FaceIcon("approval","approval");
    readonly Icon warning=WarningIcon();
    readonly SettingsWindow panel;
    readonly DeskButton resumeEveryone;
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
    readonly Semaphore connections=new Semaphore(128,128);
    readonly KeyCallback callback;
    volatile IntPtr hook;
    static volatile string phase="start";
    bool down,yHeld;
    readonly ReviewQueue queue;
    readonly RosterWindow reviews=new RosterWindow{review=true,Text="Keebzy reviews"};
    readonly Dictionary<string,int> offsets=new Dictionary<string,int>();
    readonly DeskButton scopeBox=new DeskButton(),displayBox=new DeskButton();
    string integration;
    readonly Label modeHint;
    string reviewId;
    bool reviewOpen,details;
    int reviewScroll,cycle;
    long nextRotate;
    Rectangle surface;
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action,int param,out int enabled,int flags);
    bool Reduced {get{int enabled;return state.settings.reducedMotion||(SystemParametersInfo(0x1042,0,out enabled,0)&&enabled==0)||!SystemInformation.IsMenuAnimationEnabled||SystemInformation.HighContrast;}}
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
        fixture=test;pipe=name;state=new ControlState(Root);ownerCommands=new OwnerCommands(state);
        state.ownerQueue=true;
        queue=new ReviewQueue(state.root){Local=()=>state.Reviews,DecideLocal=state.Choose};
        queue.Eligible=state.BrowserReview;
        ownerCommands.reviewOpen=()=>reviewOpen||queue.items.Count!=0||
            (Directory.Exists(Path.Combine(state.root,"reviews"))&&Directory.EnumerateFiles(Path.Combine(state.root,"reviews")).Any());
        queue.Accent=r=>{
            var agent=rosterView.agents.FirstOrDefault(a=>a.Key==r.modeKey);
            return agent==null?DeskStyle.Emerald:agent.Ink;
        };
        queue.Label=r=>{
            var agent=rosterView.agents.FirstOrDefault(a=>a.Key==r.modeKey);
            return agent==null?Sources.Get(r.modeIntegration).name:agent.label;
        };
        callback=Keyboard;
        var h=dispatcher.Handle;
        panel=Window("Keebzy",574,820);
        panel.FormClosing+=(o,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;panel.Hide();StatusWindow();}};
        Header(panel,"Settings");
        summary=TextLabel(panel,"Ready",214,21,336,26,9.5f);
        summary.BringToFront();
        Heading(panel,"Activity",50);
        var workCard=new CardFrame{Left=24,Top=78,Width=526,Height=104};
        work=new SessionList{Left=2,Top=2,Width=522,Height=100};
        work.Stop+=row=>{state.StopSession(row.client,row.route);};
        work.Resume+=row=>OwnerResume(row.key,row.source,row.route,OwnerInput.Owner());
        workCard.Controls.Add(work);
        panel.Controls.Add(workCard);
        ButtonAt(panel,"Show Work",24,194,165,Follow);
        ButtonAt(panel,"Stop all",197,194,165,()=>Hold("Settings Stop all"));
        resumeEveryone=ButtonAt(panel,"Resume everyone",370,194,180,()=>OwnerResumeAll(OwnerInput.Owner()));
        Heading(panel,"Appearance",236);
        Check("Ask for new sites and apps",24,388,()=>state.settings.ask,v=>{state.settings.ask=v;state.PolicyChanged();});
        Check("Review sensitive forms",292,388,()=>state.settings.transfers,v=>{state.settings.transfers=v;state.PolicyChanged();});
        Check("Minimal badges",24,268,()=>state.settings.minimal,v=>state.settings.minimal=v);
        Check("Randomize colors",292,268,()=>state.settings.randomize,v=>{state.settings.randomize=v;Crew.Shuffle();});
        TextLabel(panel,"Edge accent",24,316,84,26,9.5f);
        int left=110;
        foreach(string shade in new[]{"Gold","Blue","Violet","Teal"}){
            var choice=new AccentChoice(shade){Left=left,Top=312,Width=104,Height=30,Checked=shade==state.settings.color};
            choice.CheckedChanged+=(o,e)=>{if(!syncingSettings&&choice.Checked){state.settings.color=choice.Text;state.Save();}};
            syncSettings+=()=>choice.Checked=choice.Text==state.settings.color;
            panel.Controls.Add(choice);left+=112;
        }
        Heading(panel,"Permissions",354);
        permissions=List(panel,434,106);
        ButtonAt(panel,"Allow",24,552,97,()=>Decide("allow"));
        ButtonAt(panel,"Block",128,552,97,()=>Decide("block"));
        ButtonAt(panel,"Forget",232,552,98,()=>Decide(""));
        ButtonAt(panel,"Shuffle Auto colors",339,552,211,()=>{if(OwnerInput.Owner()){Crew.Shuffle();Refresh();}});
        Heading(panel,"Control mode",596);
        modeHint=TextLabel(panel,"",245,635,305,26,9.5f);
        var scopes=new Dictionary<string,string>{{"","Owner default"}};
        foreach(var s in Sources.All.Where(s=>s!=Sources.Unknown&&s!=Sources.LocalTest))scopes[s.id]=s.name;
        ConfigureList(scopeBox,24,628,207,"Mode scope",scopes,"",key=>{integration=key;ModeHint();});
        ModeHint();
        int bx=24;
        foreach(string option in new[]{"passenger","copilot","autopilot","default"}){
            string mode=option;
            ButtonAt(panel,mode=="default"?"Use default":Char.ToUpperInvariant(mode[0])+mode.Substring(1),bx,671,126,()=>{
                if(!OwnerInput.Owner()||String.IsNullOrEmpty(integration)&&mode=="default")return;
                SetMode(String.IsNullOrEmpty(integration)?"default":"integrations",integration,mode);
            });
            bx+=133;
        }
        Heading(panel,"Display",717);
        var displays=new Dictionary<string,string>{{"","Primary display"}};
        foreach(var screen in Screen.AllScreens)displays[screen.DeviceName]=screen.DeviceName;
        ConfigureList(displayBox,24,753,245,"Capsule display",displays,state.settings.monitor,key=>{state.settings.monitor=key;state.Save();});
        ButtonAt(panel,"Copy window reference",278,753,272,Pick);
        syncSettings+=()=>displayBox.Text=(state.settings.monitor==""||state.settings.monitor==null?"Primary display":state.settings.monitor)+"   \u2304";
        icon=new NotifyIcon{Text="Keebzy",Icon=idleRobot,Visible=!fixture};
        var menu=DeskMenuRenderer.Create();
        // Let the shell dismiss the menu before requesting foreground activation.
        DeskMenuRenderer.Item(menu,"Settings","\uE713",()=>dispatcher.BeginInvoke(new Action(Open)));
        DeskMenuRenderer.Item(menu,"Show activity","\uE7B3",Restore);
        menu.Items.Add(new ToolStripSeparator());
        DeskMenuRenderer.Item(menu,"Stop all","\uE769",()=>Hold("Tray Stop all"));
        menu.Items.Add(new ToolStripSeparator());
        DeskMenuRenderer.Item(menu,"Copy Window Reference","\uE8A7",Pick);
        DeskMenuRenderer.Item(menu,"Review requests","\uE8BD",()=>ShowReviews(null));
        menu.Opening+=(sender,args)=>UpdateTray(menu);
        DeskMenuRenderer.Fit(menu);
        icon.ContextMenuStrip=menu;
        icon.MouseClick+=(o,e)=>{if(e.Button==MouseButtons.Left){if(flow.hidden)Restore();else Open();}};
        if(test)return; // Off-screen checks never install hooks, watch peers or listen on pipes.
        state.changed=Refresh;state.notify=ShowStatus;
        PresenceWindow.MarkOwner(barActions.Handle);
        reviews.Private(true);
        reviews.Chosen+=(hit,owner)=>ReviewAction(hit.action,owner);
        reviews.Wheel+=step=>{reviewScroll=Math.Max(0,Math.Min(queue.MaxScroll,reviewScroll+step));PaintRoster();};
        barActions.Browse+=Browse;
        barActions.ContextRequested+=()=>OpenContext(false);
        roster.ContextRequested+=()=>OpenContext(false);
        context.Chosen+=(hit,owner)=>{if(owner)ContextAction(hit);};
        context.Hovered+=key=>{if(contextOpen){menuFocus=key.Split('|')[0];PaintContext();}};
        if(!test){muse.Start();state.peer=()=>ExternalControl.Active()?"Another controller":muse.Status;}
        OwnerInput.Automated=()=>state.seat!=null||state.Peer!="";
        compactStatus.Text="Keebzy status";barActions.Text="Keebzy";barActions.Chosen+=BarAction;
        barActions.Hovered+=act=>{if(barHover!=act){barHover=act;drawn="";StatusWindow();}};
        roster.Chosen+=RosterAction;
        roster.Hovered+=id=>{rosterView.hover=id;PaintRoster();};
        roster.PointerInside+=inside=>{rosterHovered=inside;if(!inside){frozenOrder=null;PaintRoster();}};
        roster.Wheel+=step=>{scrollGoal=-1;rosterView.pulse=0;rosterView.scroll+=step;PaintRoster();};
        anim.Tick+=(o,e)=>Animate();
        hover.Tick+=(o,e)=>Hover(Cursor.Position);
        Refresh();timer.Tick+=(o,e)=>{Interlocked.Exchange(ref pulse,state.Now);phase="expire";state.Expire(state.Now);Lookup();CheckPolicy();if(queue.Refresh()){drawn="";Refresh();}phase="feed";ApplyFeed();UpdateFeed();phase="peer";UpdatePeer();phase="status";StatusWindow();phase="idle";};timer.Start();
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
    sealed class SettingsWindow : Form {
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out int value,int size);
        readonly System.Windows.Forms.Timer lift=new System.Windows.Forms.Timer{Interval=1500};
        internal SettingsWindow(){
            lift.Tick+=(s,e)=>Lower();
            Deactivate+=(s,e)=>Lower();
            VisibleChanged+=(s,e)=>{if(!Visible)Lower();};
            Disposed+=(s,e)=>lift.Dispose();
        }
        void Lower(){lift.Stop();TopMost=false;}
        internal void Reveal(){
            // A window left on another virtual desktop can still report Visible.
            // Recreate only the shell-cloaked handle on the current desktop.
            int cloaked;
            if(IsHandleCreated&&DwmGetWindowAttribute(Handle,14,out cloaked,4)==0&&(cloaked&2)!=0){
                Hide();RecreateHandle();
            }
            StartPosition=FormStartPosition.Manual;
            WindowState=FormWindowState.Normal;
            var area=Screen.FromPoint(Cursor.Position).WorkingArea;
            if(!Visible)Show();
            int w=Math.Min(area.Width,Width),h=Math.Min(area.Height,Height);
            if(!area.Contains(Bounds))Bounds=new Rectangle(area.Left+(area.Width-w)/2,area.Top+(area.Height-h)/2,w,h);
            // Windows may keep keyboard focus in another app. Briefly raise the
            // panel in that case without simulating input or pinning it.
            lift.Stop();TopMost=true;BringToFront();Activate();SetForegroundWindow(Handle);
            if(GetForegroundWindow()==Handle)Lower();else lift.Start();
            AutoScrollPosition=Point.Empty;
        }
    }
    static SettingsWindow Window(string title,int width,int height){
        var f=new SettingsWindow{Text=title,StartPosition=FormStartPosition.CenterScreen,ClientSize=new Size(width,height),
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
        var h=TextLabel(f,title,24,14,f.ClientSize.Width-48,32,15.5f);
        h.ForeColor=DeskStyle.Text;
    }
    void ConfigureList(DeskButton box,int x,int y,int width,string name,Dictionary<string,string> options,string selected,Action<string> onSelect){
        box.AccessibleName=name;
        box.SetBounds(x,y,width,34);
        box.Text=options[options.ContainsKey(selected??"")?selected??"":""]+"   \u2304";
        var menu=DeskMenuRenderer.Create();
        foreach(var pair in options){
            string key=pair.Key;
            DeskMenuRenderer.Item(menu,pair.Value,"\uE76C",()=>{
                if(!OwnerInput.Owner())return;
                box.Text=options[key]+"   \u2304";onSelect(key);
            });
        }
        DeskMenuRenderer.Fit(menu);
        box.Click+=(o,e)=>menu.Show(box,new Point(0,box.Height));
        box.Disposed+=(o,e)=>menu.Dispose();
        panel.Controls.Add(box);
    }
    string modeRevision;
    void CheckPolicy(){
        var mode=ModePolicy.Read(state.ModeFile,null,null);
        string version=mode.valid?mode.revision:"invalid";
        if(version==modeRevision)return;
        modeRevision=version;
        state.CheckModes();ModeHint();drawn="";
    }
    void ModeHint(){
        var mode=ModePolicy.Read(state.ModeFile,null,integration);
        modeHint.Text=mode.valid?mode.mode+"  \u00b7  "+mode.source:"Policy unavailable";
    }
    void SetMode(string group,string key,string mode){
        if(!ModePolicy.Set(state.ModeFile,group,key,mode=="default"?null:mode)){Toast("Could not save the mode");return;}
        CheckPolicy();Refresh();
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
    static DeskButton ButtonAt(Form f,string s,int x,int y,int w,Action action){
        var b=new DeskButton{Text=s,Left=x,Top=y,Width=w,Height=34};
        b.Click+=(o,e)=>action();f.Controls.Add(b);return b;
    }
    void Check(string s,int x,int y,Func<bool> value,Action<bool> save){
        var c=new DeskCheck{Text=s,Left=x,Top=y,Checked=value(),Width=258,Height=36};
        syncSettings+=()=>c.Checked=value();
        bool reverting=false;
        c.CheckedChanged+=(o,e)=>{
            if(syncingSettings||reverting)return;
            if(!OwnerInput.Owner()){reverting=true;c.Checked=!c.Checked;reverting=false;return;}
            save(c.Checked);state.Save();};panel.Controls.Add(c);
    }
    void Open(){panel.Reveal();Refresh();work.AutoScrollPosition=Point.Empty;}
    const int TrayCommands=7;
    void UpdateTray(ContextMenuStrip menu){
        while(menu.Items.Count>TrayCommands){
            var old=menu.Items[menu.Items.Count-1];menu.Items.Remove(old);old.Dispose();
        }
        var rows=DeskProjection.ActivityRows(state);
        menu.Items[0].Text=state.Stopped?"Settings · Review pauses":"Settings";
        menu.Items[1].Text=flow.hidden?"Show overlay":"Show activity";
        queue.Refresh();
        menu.Items[TrayCommands-1].Text="Review requests  ·  "+queue.items.Count;
        if(rows.Count>0||state.Stopped){
            menu.Items.Add(new ToolStripSeparator());
            foreach(var row in rows.Take(4)){
                var selected=row;
                DeskMenuRenderer.Item(menu,row.StatusLine+"  ›",row.stopped?"\uE769":"\uE768",
                    ()=>dispatcher.BeginInvoke(new Action(()=>{Open();work.Reveal(selected.key);})));
            }
            if(rows.Count>4||rows.Count==0)
                DeskMenuRenderer.Item(menu,rows.Count==0?"Paused · Review in Settings":"See all "+rows.Count+" routes","\uE7B3",
                    ()=>dispatcher.BeginInvoke(new Action(Open)));
        }
        DeskMenuRenderer.Fit(menu);
    }
    void ShowStatus(string text){
        if(panel.Visible)summary.Text=text;
    }
    IntPtr Keyboard(int code,IntPtr msg,IntPtr p){
        if(code>=0&&p!=IntPtr.Zero&&Marshal.ReadInt32(p)==27&&(Marshal.ReadInt32(p,8)&18)==0){
            bool next=(msg.ToInt32()==256||msg.ToInt32()==260);
            if(next&&!down)dispatcher.BeginInvoke(new Action(()=>Hold("Escape")));
            down=next;
        }
        if(code>=0&&p!=IntPtr.Zero&&msg.ToInt32()==256&&(Marshal.ReadInt32(p,8)&18)==0&&barActions.Visible){
            int key=Marshal.ReadInt32(p);
            Point cursor=Cursor.Position;
            bool over=barActions.Bounds.Contains(cursor)||roster.Visible&&roster.Bounds.Contains(cursor)||context.Visible&&context.Bounds.Contains(cursor);
            bool gesture=key==93||key==121&&GetAsyncKeyState(16)<0;
            if(gesture&&over||contextOpen&&menuTarget==GetForegroundWindow()&&(over||keyboardMenu)&&(key==38||key==40||key==13||key==32||key==9)){
                dispatcher.BeginInvoke(new Action(()=>{if(gesture)OpenContext(true);else if(contextOpen)MenuKey(key);}));
                return new IntPtr(1);
            }
        }
        // Only an explicitly selected card under the hardware pointer accepts Y.
        // Never accept a background typing event or broaden Y into a batch.
        if(code>=0&&p!=IntPtr.Zero&&Marshal.ReadInt32(p)==89&&(Marshal.ReadInt32(p,8)&18)==0){
            bool pressed=msg.ToInt32()==256;
            if(pressed&&!yHeld&&reviewOpen&&reviews.Visible&&reviewId!=null&&reviews.Bounds.Contains(Cursor.Position)&&
                GetAsyncKeyState(17)>=0&&GetAsyncKeyState(18)>=0&&GetAsyncKeyState(16)>=0){
                string selected=reviewId;
                dispatcher.BeginInvoke(new Action(()=>{
                    if(reviewOpen&&selected==reviewId&&queue.items.Any(r=>r.id==selected&&!r.granted&&r.kind!="vault"))
                        ReviewAction("once:"+selected,true);
                }));
                yHeld=true;return new IntPtr(1);
            }
            yHeld=pressed;
        }
        return CallNextHookEx(hook,code,msg,p);
    }
    void Hold(string control){
        contextOpen=false;state.Hold("stopped",control);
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
            if(res!="ok"){Toast(res=="approval_pending"?"Finish the open approval first":"Couldn’t resume. Check Activity.");return;}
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
        var parked=state.scoped.parked.Where(p=>!p.ended).Select(p=>new{source=Sources.Get(p.source),p.thread,p.route}).ToList();
        foreach(var j in state.jobs.Values)if(state.IsStopped(j.client,j.route)&&!parked.Any(p=>p.source==j.source&&p.route==j.route&&p.thread==state.ThreadOf(j.client)))parked.Add(new{source=j.source??Sources.Unknown,thread=state.ThreadOf(j.client),route=j.route});
        try{state.Resume("Resumed by owner");}
        catch{state.valid=false;state.Hold("stopped","Resume storage failure");}
        if(!state.valid||state.Stopped){Toast("Resume failed. Control is still stopped.");return;}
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
        bool ended=state.scoped.parked.Any(p=>p.key==key&&p.ended);
        string result=state.ResumeUnit(key,(source??Sources.Unknown).name+" resumed by owner");
        if(result!="ok"){Toast(result=="approval_pending"?"Finish the open approval first":"Couldn’t resume. Check Activity.");return;}
        if(ended){Toast("Pause cleared · Session remains ended");Refresh();return;}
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
    readonly OverlayFlow flow=new OverlayFlow();
    readonly RosterWindow context=new RosterWindow{review=true,Text="Keebzy activity menu",AccessibleRole=AccessibleRole.MenuPopup};
    bool contextOpen,keyboardMenu,stopError;
    IntPtr menuTarget;
    long menuAt;
    string menuFocus="";
    void Restore(){
        flow.Restore();contextOpen=false;expanded=true;closeAt=0;drawn="";Refresh();
    }
    void OpenContext(bool keyboard){
        if(!barActions.Visible||flow.endAt>=0)return;
        menuTarget=GetForegroundWindow();keyboardMenu=keyboard;menuFocus=keyboard?"activity":"";
        menuAt=Reduced?0:state.Now;contextOpen=true;expanded=reviewOpen=false;closeAt=0;
        tip.Dismiss();drawn="";StatusWindow();
    }
    void MenuKey(int key){
        var rows=context.hits;
        if(rows.Count==0)return;
        int i=rows.FindIndex(h=>h.action==menuFocus);
        if(key==13||key==32){if(i>=0)ContextAction(rows[i]);return;}
        int next=key==38||key==9&&GetAsyncKeyState(16)<0?-1:1;
        menuFocus=rows[(i+next+rows.Count)%rows.Count].action;PaintContext();
    }
    void ContextAction(RosterHit hit){
        if(!contextOpen||!context.hits.Any(h=>h.action==hit.action&&h.choice==hit.choice))return;
        contextOpen=false;context.Hide();menuAt=0;drawn="";
        if(hit.action=="activity")expanded=true;
        else if(hit.action=="move"){
            bool old=state.settings.bottom;
            try{state.settings.bottom=!old;state.Save();}catch{state.settings.bottom=old;Toast("Could not save position");}
        }else if(hit.action=="settings")Open();
        else if(hit.action=="stop")Hold("Overlay menu Stop");
        else if(hit.action=="dismiss"){Dismiss();return;}
        StatusWindow();
    }
    void Dismiss(){
        bool held=state.Stopped||state.jobs.Count>0||state.waiting.Count>0||state.contenders.Count>0||queue.items.Count>0;
        if(held&&!state.StopAndClose()){
            stopError=true;drawn="";StatusWindow();return;
        }
        stopError=false;flow.Close(held);HideBar();Refresh();
    }
    void PaintContext(){
        if(!contextOpen||barBase==null||!barActions.Visible){if(context.Visible)context.Hide();return;}
        bool running=state.Running;
        using(var image=DeskStyle.Context(barScale,!barBelow,barAgents.Count,running,menuFocus,context.hits)){
            int y=barBelow?barAt.Y+barBase.Height-(int)(8*barScale):barAt.Y-image.Height+(int)(8*barScale);
            context.ScaleFactor=barScale;
            context.AccessibleName="Activity menu. "+String.Join(". ",context.hits.Select(h=>h.name));
            if(state.Now-menuAt>=140||Reduced)menuAt=0;
            byte alpha=menuAt==0?(byte)255:(byte)(115+state.Now-menuAt);
            context.PaintAt(image,new Point(surface.Left+(surface.Width-image.Width)/2,Math.Max(surface.Top,Math.Min(surface.Bottom-image.Height,y))),alpha);
            if(menuAt!=0)anim.Start();
        }
    }
    string barHover="";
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
    void HideBar(){
        contextOpen=false;expanded=false;reviewOpen=false;closeAt=menuAt=0;
        if(context.Visible)context.Hide();
        context.hits.Clear();roster.hits.Clear();reviews.hits.Clear();barActions.Hits.Clear();
        if(compactStatus.Visible)compactStatus.Hide();
        if(barActions.Visible)barActions.Hide();
        if(roster.Visible)roster.Hide();
        if(reviews.Visible)reviews.Hide();
        anim.Stop();
        barTips.Clear();rosterTips.Clear();barHits.Clear();ArmHover();
        if(barBase!=null){barBase.Dispose();barBase=null;}
        drawn="";
    }
    void Browse(int step){
        if(barAgents.Count<=capacity)return;
        cycle+=step;nextRotate=state.Now+7000;drawn="";StatusWindow();
    }
    void ClosePanels(){
        if(!Reduced&&roster.Visible&&closeAt==0){closeAt=state.Now;anim.Interval=16;anim.Start();return;}
        closeAt=0;expanded=false;reviewOpen=false;drawn="";frozenOrder=null;rosterView.expandedKey="";scrollGoal=-1;
        StatusWindow();
    }
    void ShowReviews(string id){
        contextOpen=false;flow.Restore();
        queue.Refresh();
        if(!reviewOpen){queue.Open();offsets.Clear();reviewScroll=0;}else if(id!=null)queue.Include(id);
        expanded=reviewOpen=true;
        if(id==null&&queue.items.Count(r=>!r.granted)==1)id=queue.items.First(r=>!r.granted).id;
        else if(id==null&&queue.items.Count==1)id=queue.items[0].id;
        SelectReview(id);drawn="";StatusWindow();
    }
    void SelectReview(string id){
        offsets[reviewId??""]=reviewScroll;
        reviewId=id;details=false;
        offsets.TryGetValue(id??"",out reviewScroll);
    }
    void ReviewAction(string action,bool owner){
        if(closeAt!=0)return;
        if(action=="close"){reviewOpen=false;PaintRoster();return;}
        if(action=="back")SelectReview(null);
        else if(action=="details")details=!details;
        else if(action=="refresh"){queue.Refresh();queue.Open();}
        else if(action.StartsWith("open:",StringComparison.Ordinal))SelectReview(action.Substring(5));
        else{
            if(!owner||state.Peer!=""||state.hold!=""||!Presence.DefaultDesktop())return;
            if(!queue.Decide(action)){Toast("Request changed. Review it again.");return;}
            if(queue.items.Count==0)reviewOpen=false;
            else SelectReview(null);
        }
        drawn="";StatusWindow();
    }
    void BarAction(string action){
        contextOpen=false;closeAt=0;
        if(action=="dismiss"){if(barActions.LastOwner)Dismiss();return;}
        if(action=="expand"){
            if(expanded){ClosePanels();return;}
            expanded=true;drawn="";StatusWindow();
        }else if(action.StartsWith("agent:",StringComparison.Ordinal)){
            bool animateScroll=expanded&&!Reduced;
            expanded=true;
            rosterView.picker="";rosterView.expandedKey=action.Substring(6);
            rosterView.pulse=Reduced?0:1;
            int start=rosterView.scroll;
            Roster.Reveal(rosterView,rosterView.expandedKey);
            if(animateScroll&&start!=rosterView.scroll){scrollGoal=rosterView.scroll;rosterView.scroll=start;}
            drawn="";StatusWindow();
        }else if(action=="reviews")ShowReviews(null);
        else if(action.StartsWith("review:",StringComparison.Ordinal))ShowReviews(action.Substring(7));
        else if(action=="stop")Hold("Overlay Stop");
        else if(action=="resume"&&DeskStyle.CanResume(DeskProjection.Agents(state),state.Stopped))OwnerResumeAll(barActions.LastOwner);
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
        if(hit.action=="close"){ClosePanels();return;}
        var agents=OrderedForList(DeskProjection.Agents(state,queue.items));
        var a=agents.FirstOrDefault(x=>x.Key==hit.key);
        if(a==null)return;
        switch(hit.action){
            case "mode":
                if(hardware&&rosterView.expandedKey==a.Key&&a.source!=Sources.Unknown)SetMode("sessions",a.Key,hit.choice);
                return;
            case "review":ShowReviews(hit.choice);return;
            case "palette":
                rosterView.expandedKey="";
                rosterView.picker=rosterView.picker==a.Key?"":a.Key;
                Roster.Reveal(rosterView,a.Key);
                PaintRoster();return;
            case "color":
                if(!hardware||rosterView.picker!=a.Key||a.ColorPreference.path!=hit.record)return;
                if(agents.Any(other=>other.Key!=a.Key&&other.ColorPreference.path==a.ColorPreference.path)||a.sessionColor!=null){
                    if(hit.choice==null)state.settings.sessionColors.Remove(a.Key);
                    else if(Crew.Palette.Contains(hit.choice))state.settings.sessionColors[a.Key]=hit.choice;
                    state.Save();
                }else if(!Crew.Choose(a.ColorPreference,hit.choice)){Toast("Color could not be saved");return;}
                drawn="";StatusWindow();return;
            case "pick":
                rosterView.picker="";
                rosterView.expandedKey=rosterView.expandedKey==a.Key?"":a.Key;
                Roster.Reveal(rosterView,a.Key);
                PaintRoster();return;
            case "pause":
                if(a==null)return;
                state.PauseAgent(a);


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
    readonly Dictionary<string,long> nextLookup=new Dictionary<string,long>();
    readonly HashSet<string> querying=new HashSet<string>();
    void Lookup(){
        if(Sources.T3==Sources.Unknown||querying.Count>=3)return;
        foreach(var job in state.jobs.Values.Concat(state.waiting.Values)){
            if(job.source!=Sources.T3||job.lost||job.client==null||job.caller<=0||state.IsStopped(job.client,job.route))continue;
            string id=state.ThreadOf(job.client);long after;
            long now=state.Now;
            if(id==null||querying.Contains(id)||nextLookup.TryGetValue(id,out after)&&now<after)continue;
            var prior=state.Meta(id);
            if(prior!=null&&now-prior.at<6500)continue;
            nextLookup[id]=now+8000;querying.Add(id);
            ThreadPool.QueueUserWorkItem(delegate{
                ThreadMeta result=null;
                try{result=Delivery.ReadTask(id);}catch{}
                try{dispatcher.BeginInvoke(new Action(()=>{
                    querying.Remove(id);
                    if(result!=null)state.ReconcileThread(id,result,now);
                }));}catch(InvalidOperationException){}
            });
            if(querying.Count>=3)break;
        }
    }
    void StatusWindow(){
        if(fixture)return;
        UpdateRunnerFrame();
        if(!state.Stopped)stopError=false;
        bool work=state.jobs.Count>0||state.waiting.Count>0||state.contenders.Count>0||queue.items.Any(q=>!q.granted)||state.pending!="";
        flow.Step(state.Now,work,state.Stopped,expanded,Reduced,state.outcome);
        if(flow.hidden){if(barActions.Visible||barBase!=null)HideBar();return;}
        if(flow.endAt>=0){
            contextOpen=false;if(context.Visible)context.Hide();
            if(flow.fold&&barBase!=null){
                if(closeAt==0)closeAt=flow.endAt-140;
                roster.hits.Clear();reviews.hits.Clear();anim.Interval=16;anim.Start();PaintRoster();return;
            }
            closeAt=0;expanded=false;reviewOpen=false;
        }
        if(!Presence.DefaultDesktop()){HideBar();return;}
        var screen=Screen.AllScreens.FirstOrDefault(s=>s.DeviceName==state.settings.monitor)??Screen.PrimaryScreen;
        surface=screen.WorkingArea;
        float dpi=Presence.Dpi(new Point(surface.Left+surface.Width/2,surface.Top+5));
        if(toast!=""&&state.Now>toastUntil){toast="";drawn="";}
        UpdateBar(surface,dpi);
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
    int capacity=7,arrow,scrollGoal=-1;
    float fan;
    long closeAt;
    BarView currentView;
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    static void Top(Form f){if(f.Visible)SetWindowPos(f.Handle,new IntPtr(-1),0,0,0,0,0x13);}
    void UpdateBar(Rectangle rect,float dpi){
        if(state.waiting.Count>0||queue.items.Any(r=>r.snapshot==null))queue.Refresh();
        var agents=DeskProjection.Agents(state,queue.items);
        float scale=Math.Min(dpi,Math.Min(rect.Width/(float)(Roster.Width+8),rect.Height/(float)(reviewOpen?456:330)));
        int pending=queue.items.Count(r=>!r.granted);
        if(state.Stopped&&agents.All(a=>a.AllStopped))pending=0;
        capacity=Math.Max(1,Math.Min(7,((int)(rect.Width/scale)-(pending>1?198:150)-(state.Stopped?68:0))/45));
        bool held=DeskStyle.CanResume(agents,state.Stopped);
        bool reduced=Reduced;
        bool hovering=barActions.Visible&&barActions.Bounds.Contains(Cursor.Position);
        if(hovering||expanded||barActions.Focused||roster.Focused||reviews.Focused)nextRotate=state.Now+7000;
        if(nextRotate==0)nextRotate=state.Now+7000;
        if(agents.Count>capacity&&state.Now>=nextRotate){cycle++;nextRotate=state.Now+7000;}
        if(reduced)fan=hovering?1:0;
        var ordered=OrderedForList(agents);
        string stamp=String.Join(":",rect,scale,state.settings.bottom,stopError,flow.caption,contextOpen,expanded,barHover,cycle,pending,held,state.Peer,reduced,state.settings.minimal,reviewOpen,reviewId,
            String.Join("|",ordered.Select(a=>a.Key+"/"+a.state+"/"+a.detail+"/"+a.pointer+"/"+a.reviewId+"/"+a.mode+"/"+a.modeSource+"/"+a.Ink.ToArgb()+"/"+a.title)));
        if(stamp==drawn&&barActions.Visible){
            Top(barActions);Top(roster);Top(reviews);Top(context);return;
        }
        bool privacy=ordered.Any(a=>a.source==Sources.Muse);
        Private(privacy);roster.Private(privacy);tip.Private(privacy);
        Roster.Replace(rosterView,ordered);barAgents=ordered;
        rosterView.reduced=reduced;rosterView.minimal=state.settings.minimal;
        barScale=scale;barBelow=!state.settings.bottom;
        barActions.AccessibleName="Keebzy. "+String.Join(". ",ordered.Select(a=>a.Accessible))+". "+(held?"Resume all":"Stop all, Escape");
        currentView=new BarView{expanded=expanded,allHeld=held,cooling=Cooling,hover=barHover,pending=pending,capacity=capacity,
            terminal=flow.endAt>=0?flow.caption:null,message=stopError?"Stop not verified":state.Peer!=""&&!held?"Waiting":null,offset=cycle,minimal=state.settings.minimal,reduced=reduced};
        PaintCapsule();
        drawn=stamp;
        anim.Interval=flow.endAt>=0||menuAt!=0||closeAt!=0?16:50;
        if(flow.endAt>=0||!reduced&&(ordered.Count>0||closeAt!=0||menuAt!=0))anim.Start();else anim.Stop();
        PaintRoster();PaintContext();
    }
    internal static Point CapsuleAt(Rectangle area,Size size,float scale,bool below,int lift){
        int inset=(int)Math.Round(6*scale);
        int y=below?area.Top+inset:area.Bottom-inset-size.Height;
        return new Point(area.Left+(area.Width-size.Width)/2,y-(int)Math.Round(lift*scale));
    }
    void PaintCapsule(){
        currentView.ms=state.Now;currentView.fan=fan;
        var image=DeskStyle.Bar(barAgents,barScale,currentView);
        if(barBase!=null)barBase.Dispose();
        barBase=image;barHits=currentView.hits;barTips=currentView.tips;
        barAt=CapsuleAt(surface,image.Size,barScale,barBelow,flow.lift);
        barActions.PaintBarA(compactStatus,image,barAt,barScale,barHits,flow.opacity);
        tip.Raise();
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
    void Animate(){
        if(barBase==null||!barActions.Visible||currentView==null){anim.Stop();return;}
        if(flow.endAt>=0){
            if(!flow.fold&&state.Now<flow.endAt+940)return;
            byte before=flow.opacity;
            StatusWindow();
            if(!flow.hidden&&barBase!=null&&before!=flow.opacity)PaintCapsule();
            return;
        }
        if(menuAt!=0)PaintContext();
        if(currentView.reduced){anim.Stop();return;}
        if(!Presence.DefaultDesktop()){HideBar();return;}
        fan=Math.Max(0f,Math.Min(1f,fan+(barActions.Bounds.Contains(Cursor.Position)?.4f:-.4f)));
        PaintCapsule();
        if(closeAt!=0&&state.Now-closeAt>=140){ClosePanels();return;}
        if(closeAt!=0||rosterOpened!=0||rosterView.pulse>0||scrollGoal>=0){
            if(scrollGoal>=0){
                int delta=scrollGoal-rosterView.scroll;
                if(Math.Abs(delta)<8){rosterView.scroll=scrollGoal;scrollGoal=-1;}
                else rosterView.scroll+=(int)(delta*.65);
            }
            rosterView.pulse=Math.Max(0,rosterView.pulse-.1f);PaintRoster();
        }
        if(menuAt==0&&rosterOpened==0&&closeAt==0&&barAgents.Count==0)anim.Stop();
    }
    long rosterOpened;
    void PaintRoster(){
        if(!expanded||barBase==null||!barActions.Visible){
            if(roster.Visible)roster.Hide();
            if(reviews.Visible)reviews.Hide();
            rosterTips.Clear();ArmHover();return;
        }
        bool side=surface.Width>=(Roster.Width+388)*barScale;
        int available=(int)((surface.Height-barBase.Height)/barScale)-28;
        var selected=queue.items.FirstOrDefault(r=>r.id==reviewId);
        int ideal=selected!=null&&!details&&(selected.destination??"").Length<72?360:444;
        int cardH=Math.Min(ideal,Math.Max(188,reviewOpen&&!side?available/2:available));
        rosterView.maxHeight=Math.Max(110,Math.Min(Roster.MaxHeight,available-(reviewOpen&&!side?cardH+16:0)));
        rosterView.cooling=Cooling;
        using(var image=Roster.Draw(rosterView,barScale,roster.hits,rosterTips)){
            roster.ScaleFactor=barScale;
            int both=reviewOpen&&side?image.Width+(int)Math.Ceiling(386*barScale):image.Width;
            int rx=surface.Left+(surface.Width-both)/2;
            int total=reviewOpen?(side?Math.Max(image.Height,(int)((cardH+8)*barScale)):image.Height+(int)((cardH+10)*barScale)):image.Height;
            int top=barBelow?barAt.Y+barBase.Height-(int)(8*barScale):barAt.Y-total+(int)(8*barScale);
            var at=new Point(rx,top+(reviewOpen&&!side?(int)((cardH+10)*barScale):0));
            roster.AccessibleName="Activity. "+String.Join(". ",roster.hits.Where(h=>h.name!=null).Select(h=>h.name));
            if(!roster.Visible&&!rosterView.reduced)rosterOpened=state.Now;
            if(rosterView.reduced||state.Now-rosterOpened>=120)rosterOpened=0;
            byte alpha=rosterOpened==0?(byte)255:(byte)Math.Min(255,140+state.Now-rosterOpened);
            if(closeAt!=0){
                roster.hits.Clear();reviews.hits.Clear();
                alpha=(byte)Math.Max(1,255-(state.Now-closeAt)*255/140);
            }
            roster.PaintAt(image,at,alpha);rosterAt=at;
            if(rosterOpened!=0)anim.Start();
            if(reviewOpen){
                using(var card=new Bitmap((int)Math.Ceiling(376*barScale),(int)Math.Ceiling(cardH*barScale)))
                using(var g=Graphics.FromImage(card)){
                    g.ScaleTransform(barScale,barScale);
                    g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    queue.Draw(g,reviewId,cardH,reviewScroll,details);
                    if(reviewScroll>queue.MaxScroll){
                        reviewScroll=queue.MaxScroll;g.Clear(Color.Transparent);
                        queue.Draw(g,reviewId,cardH,reviewScroll,details);
                    }
                    reviews.ScaleFactor=barScale;reviews.hits.Clear();
                    if(closeAt==0)foreach(var pair in queue.Hits)reviews.hits.Add(new RosterHit{action=pair.Value,area=pair.Key,key=reviewId});
                    reviews.AccessibleName="Review requests. "+String.Join(". ",queue.Hits.Select(p=>p.Value.Split(':')[0]));
                    reviews.PaintAt(card,new Point(side?rx+image.Width:rx+(image.Width-card.Width)/2,top+(int)(6*barScale)),alpha);
                }
            }else if(reviews.Visible)reviews.Hide();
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
    bool mouseHeld;
    void Hover(Point p){
        bool pressed=GetAsyncKeyState(1)<0||GetAsyncKeyState(2)<0;
        bool inside=barActions.Bounds.Contains(p)||roster.Visible&&roster.Bounds.Contains(p)||reviews.Visible&&reviews.Bounds.Contains(p);
        inside|=context.Visible&&context.Bounds.Contains(p);
        if(contextOpen&&(menuTarget!=GetForegroundWindow()||pressed&&!mouseHeld&&!inside)){contextOpen=false;drawn="";StatusWindow();}
        if(expanded&&pressed&&!mouseHeld&&!inside)ClosePanels();
        mouseHeld=pressed;
        int browseKey=inside?(GetAsyncKeyState(37)<0?-1:GetAsyncKeyState(39)<0?1:0):0;
        if(browseKey!=0&&browseKey!=arrow)Browse(browseKey);
        arrow=browseKey;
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
        tip.Present(key,found.text,image,new Point(x,y),Reduced);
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
        if(flow.closedHold&&state.Running)flow.Restore();
        bool armed=!fixture&&!flow.closedHold&&(state.jobs.Count>0||state.contenders.Count>0||queue.items.Count>0||state.waiting.Count>0||state.Stopped||flow.manual);
        if(armed&&hook==IntPtr.Zero){
            down=GetAsyncKeyState(27)<0;
            hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
            if(hook==IntPtr.Zero&&state.hold==""){state.Hold("stopped","Escape hook unavailable");return;}
        }else if(!armed&&hook!=IntPtr.Zero){UnhookWindowsHookEx(hook);hook=IntPtr.Zero;}
        var rows=DeskProjection.ActivityRows(state);
        string peer=state.Peer;
        string line=state.hold!=""?state.note:peer!=""?"Waiting · "+peer:rows.Count>0?DeskProjection.Summary(rows):feedParts.Length>0?feedParts[0]:state.note;
        if(state.Stopped)line=DeskProjection.PauseSummary(state,rows);
        panel.Text="Keebzy";
        string tip="Keebzy · "+(rows.Count==1&&peer==""?rows[0].StatusLine:line);
        string was=phase;phase="tray";
        icon.Text=tip.Substring(0,Math.Min(62,tip.Length));
        bool needsReview=queue.items.Any(r=>!r.granted)||DeskProjection.Agents(state).Any(a=>!a.AllStopped&&(a.review||a.question));
        bool anyPaused=state.Stopped;
        icon.Icon=needsReview?reviewIcon:anyPaused?pausedIcon:armed||feedParts.Length>0?robot:idleRobot;
        phase=was;
        StatusWindow();
        if(!panel.Visible)return;
        summary.Text=line;
        DisplayActivity(rows);
        int prior=permissions.SelectedIndex;permissions.Items.Clear();
        foreach(var p in state.settings.permissions)permissions.Items.Add(PermissionLine(p.Value,p.Key));
        FitRows(permissions);
        if(permissions.Items.Count>0&&prior>=0)permissions.SelectedIndex=Math.Min(prior,permissions.Items.Count-1);
    }
    void DisplayActivity(List<SessionRow> rows){
        resumeEveryone.Visible=state.hold!=""||state.scoped.all||(state.Stopped&&!rows.Any(r=>r.stopped));
        resumeEveryone.Enabled=state.valid&&state.pending=="";
        foreach(var row in rows){
            var a=barAgents.FirstOrDefault(x=>x.routes.Any(r=>r.client==row.client));
            if(a!=null)row.ink=a.Ink;
        }
        work.Display(rows,feedParts,state.hold=="");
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
    // An active peer fences dispatch without destroying the owner surface.
    void UpdatePeer(){
        string peer=state.Peer;
        if(peer==peerShown)return;
        state.RevokeForPeer();
        peerShown=peer;drawn="";
        if(peer!=""){
            tip.Dismiss();


        }
        Refresh();
    }
    void Decide(string action){
        if(!OwnerInput.Owner())return;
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
    void Listen(){
        var user=WindowsIdentity.GetCurrent().User;
        var acl=new PipeSecurity();acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(user,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        while(true){
            connections.WaitOne();
            try{
                var stream=new NamedPipeServerStream(pipe,PipeDirection.InOut,130,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,8192,8192,acl);
                stream.WaitForConnection();
                ThreadPool.QueueUserWorkItem(_=>Serve(stream));
            }catch{connections.Release();Thread.Sleep(250);}
        }
    }
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool PeekNamedPipe(IntPtr pipe,IntPtr buffer,uint bytes,IntPtr read,IntPtr available,IntPtr left);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool PeekNamedPipe(IntPtr pipe,IntPtr buffer,uint bytes,IntPtr read,out uint available,IntPtr left);
    void Serve(NamedPipeServerStream stream){
        ControlRequest request=null;
        try{using(stream)using(var timer=new System.Threading.Timer(_=>stream.Dispose(),null,30000,Timeout.Infinite)){
            var bytes=new byte[4096];int n=0;
            // One request per pipe. Buffer fragmented reads while preserving the byte limit and LF delimiter.
            var input=new BufferedStream(stream,bytes.Length);
            for(;n<bytes.Length;n++){int b=input.ReadByte();if(b<0)return;if(b==10)break;bytes[n]=(byte)b;}
            if(n==bytes.Length)return;
            var json=new JavaScriptSerializer{MaxJsonLength=4096,RecursionLimit=4};
            request=json.Deserialize<ControlRequest>(Encoding.UTF8.GetString(bytes,0,n));
            // Attribute by the connected process, never by request fields alone.
            int clientPid;string image;
            var source=Sources.Client(stream.SafePipeHandle.DangerousGetHandle(),out clientPid,out image)?
                Sources.Identify(request,clientPid,image,fixture):Sources.Unknown;
            if(request!=null){
                request.caller=clientPid;
                request.ownerForm=request.ownerForm&&!fixture&&request.op=="enter"&&request.route=="Cua"&&
                    ModePolicy.ThreadKey(request.thread)!=null&&source==Sources.T3&&source!=Sources.Unknown;
                if((request.op=="enter"||request.op=="thinking")&&clientPid>0){
                    string path;
                    Sources.Describe((uint)clientPid,out path,out request.callerStarted);
                }
            }
            if(request!=null&&(request.op=="owner_request"||request.op=="owner_check")){
                if(fixture)return;
                timer.Change(95000,Timeout.Infinite);
                using(var cancel=new System.Threading.CancellationTokenSource(90000)){
                    Func<bool> connected=()=>stream.IsConnected&&PeekNamedPipe(stream.SafePipeHandle.DangerousGetHandle(),IntPtr.Zero,0,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                    var task=(System.Threading.Tasks.Task<object>)dispatcher.Invoke(new Func<System.Threading.Tasks.Task<object>>(
                        ()=>ownerCommands.Request(request.command,request.op=="owner_check",connected,cancel.Token)));
                    while(!task.Wait(150)){
                        if(!connected()){cancel.Cancel();return;}
                    }
                    var response=Encoding.UTF8.GetBytes(json.Serialize(task.Result)+"\n");
                    stream.Write(response,0,response.Length);stream.Flush();
                    return;
                }
            }
            // A contender waits here, visibly, for the single physical seat. It never
            // receives a queued action: on release it gets permission to proceed now.
            var deadline=state.clock.ElapsedMilliseconds+8000;
            string reply;
            long beat=state.Now;
            string formId=null,approvalTurn=null;
            bool offered=false;
            while(true){
                string result=null;
                reply=(string)dispatcher.Invoke(new Func<string>(()=>{
                    if(request!=null&&(request.op=="owner_show"||request.op=="owner_plan"||request.op=="owner_apply"||request.op=="owner_set")){
                        var response=ownerCommands.Dispatch(request);
                        if((request.op=="owner_apply"||request.op=="owner_set")&&ownerCommands.applied){
                            syncingSettings=true;
                            try{syncSettings();}finally{syncingSettings=false;}
                            CheckPolicy();ModeHint();Refresh();
                        }
                        return new JavaScriptSerializer().Serialize(response);
                    }
                    if(request!=null&&(request.op=="probe"||request.op=="publish"))
                        return json.Serialize(state.SampleTurn(request,source,state.Now));
                    if(request!=null&&request.review!=null&&request.decision==null&&state.waiting.ContainsKey(request)){
                        if(request.vaultStarted!=0&&state.Now>=request.reviewUntil){
                            state.CancelReviews(request.client,request.id);
                            return json.Serialize(new {result="approval_timeout"});
                        }
                        result="owner_pending";return null;
                    }
                    bool gated=request!=null&&(request.op=="enter"||request.op=="target"||request.op=="witness"||request.op=="poll");
                    if(gated&&!Presence.DefaultDesktop())result="control_offline";
                    else result=state.Handle(request,source);
                    // Handle grants on the UI thread and synchronously refreshes
                    // the owner controls. Never release an input lease to the
                    // caller until its interactive Stop and Esc hook are live.
                    if(gated&&(result=="ok"||result=="show")&&
                        (request.route!="Desktop"||request.op!="enter"||state.HasDesktopLease(request))&&
                        (hook==IntPtr.Zero||!barActions.Healthy||!Presence.DefaultDesktop())){
                        state.Hold("stopped","Owner controls offline");result="control_offline";
                    }
                    if(result=="input_busy"||result=="owner_pending")return null;
                    var policy=request==null||request.policy==null?new ModePolicy():request.policy;
                    return json.Serialize(new {result,generation=state.generation,overlayVisible=barActions.Visible,
                        idleHidden=flow.hidden&&!state.Stopped,heldHidden=flow.closedHold&&state.Stopped,
                        taskTitle=request==null||source==Sources.Unknown||request.op=="witness"?"":state.Title(request.client,source),
                        authorizationEpoch=request==null||request.modeKey==null?null:state.AuthorizationEpoch(request.client,request.route),
                        inventory=request==null?null:request.inventory,
                        scopedPause=state.Stopped,busy=ownerCommands.Prompting||state.jobs.Values.Any(v=>v.active)||state.waiting.Count>0||state.Peer!="",
                        mode=policy.mode,modeSource=policy.source,modeRevision=policy.revision,
                        modeKey=request==null?null:request.modeKey,modeIntegration=request==null?null:request.modeIntegration,
                        colorHex=request==null?null:Crew.Hex(request.modeKey),edgeColor=state.settings.color,
                        quiet=true,reduced=Reduced,compact=true,source=source.id,workstationBar=false,
                        desktopLease=result=="ok"&&state.HasDesktopLease(request)});
                }));
                if(reply!=null)break;
                if(!stream.IsConnected||!PeekNamedPipe(stream.SafePipeHandle.DangerousGetHandle(),IntPtr.Zero,0,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero))return;
                if(result=="owner_pending"){
                    timer.Change(Timeout.Infinite,Timeout.Infinite);
                    // Only the still-open review pipe accepts its own response.
                    // Button and chat resolve the same request on the UI thread.
                    if(request.ownerForm&&request.vaultStarted!=0&&!offered){
                        offered=true;
                        // No process inspection or CLI wait on the UI thread. A
                        // missing proof leaves the normal controller review open.
                        approvalTurn=Delivery.ApprovalTurn(source,clientPid,request.thread);
                        if(approvalTurn==null||!(bool)dispatcher.Invoke(new Func<bool>(()=>
                            request.review!=null&&request.decision==null&&state.waiting.ContainsKey(request)&&state.Now<request.reviewUntil)))continue;
                        formId=request.review.id;
                        var form=Encoding.UTF8.GetBytes(json.Serialize(new {reviewPending=true,formId,
                            ownerForm=request.review.action+" · Approve once in this window? No other access."})+"\n");
                        stream.Write(form,0,form.Length);stream.Flush();
                    }
                    if(formId!=null){
                        uint available;
                        if(!PeekNamedPipe(stream.SafePipeHandle.DangerousGetHandle(),IntPtr.Zero,0,IntPtr.Zero,out available,IntPtr.Zero))return;
                        if(available>=33){
                            var answer=new byte[33];
                            if(available!=33||stream.Read(answer,0,33)!=33||Encoding.ASCII.GetString(answer,0,32)!=formId)return;
                            formId=null;
                            bool approve=answer[32]=='Y'&&approvalTurn!=null&&
                                Delivery.ApprovalTurn(source,clientPid,request.thread)==approvalTurn;
                            dispatcher.Invoke(new Action(()=>state.DecideForm(request,approve)));
                        }
                    }
                    if((request.route=="Cua"||request.route=="Chrome")&&state.Now-beat>=3000){
                        var pulse=Encoding.UTF8.GetBytes("{\"reviewPending\":true}\n");
                        stream.Write(pulse,0,pulse.Length);stream.Flush();beat=state.Now;
                    }
                    deadline=state.clock.ElapsedMilliseconds+8000;Thread.Sleep(125);continue;
                }
                if(state.clock.ElapsedMilliseconds>deadline){
                    reply=json.Serialize(new {result="input_busy",busy=true,edgeColor=state.settings.color,quiet=true,source=source.id});break;
                }
                Thread.Sleep(60);
            }
            var output=Encoding.UTF8.GetBytes(reply+"\n");
            stream.Write(output,0,output.Length);stream.Flush();
        }}catch{}finally{
            if(request!=null&&request.review!=null)try{dispatcher.BeginInvoke(new Action(()=>state.Disconnect(request)));}catch{}
            connections.Release();
        }
    }    protected override void Dispose(bool disposing){
        if(disposing){if(hook!=IntPtr.Zero)UnhookWindowsHookEx(hook);icon.Visible=false;icon.ContextMenuStrip.Dispose();icon.Dispose();robot.Dispose();idleRobot.Dispose();pausedIcon.Dispose();reviewIcon.Dispose();warning.Dispose();barActions.Dispose();compactStatus.Dispose();roster.Dispose();reviews.Dispose();context.Dispose();anim.Dispose();tip.Dispose();hover.Dispose();if(barBase!=null)barBase.Dispose();if(runnerFrame!=null)runnerFrame.Dispose();panel.Dispose();dispatcher.Dispose();timer.Dispose();}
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
