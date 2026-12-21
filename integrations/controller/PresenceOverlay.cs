// Interactive-user companion to the Rust Workstation executor. Never injects input.
// Only the small controls window can accept clicks. The pointer is a separate HWND.
using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;

internal sealed class PresenceWindow : Form {
    const int Layered=0x80000, Transparent=0x20, NoActivate=0x08000000, ToolWindow=0x80;
    readonly bool pointer;
    public event Action<string> Chosen;
    public event Action<string> Hovered;
    public float ScaleFactor=1;
    public int Origin,ButtonTop=14;
    public bool PassiveMode;
    // Whether the last click came from the owner's own hardware, read while handling it.
    public bool LastOwner;
    public int PassiveHideLeft,PassiveHideRight;
    internal readonly System.Collections.Generic.List<BarHit> Hits=new System.Collections.Generic.List<BarHit>();
    string hover="";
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
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h,int index);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h,uint affinity);
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {
        get {var cp=base.CreateParams;cp.ExStyle|=Layered|ToolWindow|NoActivate|(pointer?Transparent:0);return cp;}
    }
    public PresenceWindow(bool halo,bool recordable=false) {
        pointer=halo;FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        Text=halo?"Keebzy pointer":"Keebzy actions";
        int flags=GetWindowLong(Handle,-20);
        if((flags&(Layered|NoActivate))!=(Layered|NoActivate)||(halo&&(flags&Transparent)==0))
            throw new InvalidOperationException("Window styles unavailable");
        // Only the local T3 activity artwork opts into ordinary screen recording.
        // Keep the independent Workstation and diagnostic surfaces private.
        if(!recordable)SetWindowDisplayAffinity(Handle,0x11);
    }
    BarHit HitAt(Point client){
        float lx=(client.X+Origin)/ScaleFactor,ly=client.Y/ScaleFactor;
        for(int i=Hits.Count-1;i>=0;i--)if(Hits[i].area.Contains(lx,ly))return Hits[i];
        return null;
    }
    protected override void WndProc(ref Message m){
        // Another app (an agent closing windows) must never close desk surfaces. The desk
        // hides and disposes them itself; a closed one would take the desk down with it.
        if(m.Msg==0x10){m.Result=IntPtr.Zero;return;}
        if(m.Msg==0x21){m.Result=(IntPtr)3;return;}
        if(m.Msg==0x84){
            if(pointer){m.Result=(IntPtr)(-1);return;}
            var p=PointToClient(Cursor.Position);
            if(Hits.Count>0){
                if(HitAt(p)==null){m.Result=(IntPtr)(-1);return;}
                base.WndProc(ref m);return;
            }
            float lx=(p.X+Origin)/ScaleFactor,ly=p.Y/ScaleFactor;
            if(PassiveMode){
                if(lx<PassiveHideLeft||lx>PassiveHideRight||ly<ButtonTop-3||ly>ButtonTop+33){m.Result=(IntPtr)(-1);return;}
            }else if(lx<DeskStyle.ActionsLeft||ly<ButtonTop-3||ly>ButtonTop+33){m.Result=(IntPtr)(-1);return;}
        }
        base.WndProc(ref m);
    }
    protected override void OnMouseMove(MouseEventArgs e){
        if(pointer||Hits.Count==0)return;
        var h=HitAt(e.Location);
        string next=h==null?"":h.action;
        if(next!=hover){hover=next;Cursor=next==""?Cursors.Default:Cursors.Hand;if(Hovered!=null)Hovered(next);}
    }
    protected override void OnMouseLeave(EventArgs e){
        if(hover!=""){hover="";Cursor=Cursors.Default;if(Hovered!=null)Hovered("");}
    }
    protected override void OnMouseUp(MouseEventArgs e){
        if(pointer||e.Button!=MouseButtons.Left||Chosen==null)return;
        LastOwner=OwnerInput.Owner();
        if(Hits.Count>0){
            var h=HitAt(e.Location);
            if(h!=null)Chosen(h.action);
            return;
        }
        float x=(e.X+Origin)/ScaleFactor;
        if(PassiveMode){
            if(x>=PassiveHideLeft&&x<PassiveHideRight)Chosen("hide");
            return;
        }
        if(x>=DeskStyle.ExpandLeft&&x<DeskStyle.ExpandLeft+DeskStyle.ExpandWidth)Chosen("expand");
        if(x>=DeskStyle.StopLeft&&x<DeskStyle.StopLeft+DeskStyle.StopWidth)Chosen("stop");
        if(x>=DeskStyle.HideLeft&&x<DeskStyle.HideRight)Chosen("hide");
    }
    // One bit of window state, like Visible. Never store a position or action history.
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetProp(IntPtr h,string name,IntPtr value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr RemoveProp(IntPtr h,string name);
    // Reposition the existing layered surface without allocating or painting a new bitmap.
    public void MoveHalo(Point center) {
        if(!SetWindowPos(Handle,new IntPtr(-1),center.X-Width/2,center.Y-Height/2,0,0,0x11))
            Hide();
    }
    // Direction A unified layered bar: interactive only inside hits, click-through everywhere else.
    public void PaintBarA(PresenceWindow unused,Bitmap image,Point location,float scale,System.Collections.Generic.List<BarHit> hits){
        PassiveMode=false;
        ScaleFactor=scale;
        Origin=0;
        Hits.Clear();
        if(hits!=null)Hits.AddRange(hits);
        if(unused!=null&&unused.Visible)unused.Hide();
        PaintAt(image,location);
    }
    // Keep the title click-through. Only the control region owns pointer input.
    public void PaintActions(PresenceWindow title,Bitmap image,Point location,float scale){
        PassiveMode=false;
        Hits.Clear();
        ScaleFactor=scale;
        Origin=(int)(DeskStyle.ActionsLeft*scale);
        ButtonTop=DeskStyle.ButtonTop((int)Math.Round(image.Height/scale));
        using(var label=image.Clone(new Rectangle(0,0,Origin,image.Height),image.PixelFormat))
            title.PaintAt(label,location);
        using(var buttons=image.Clone(new Rectangle(Origin,0,image.Width-Origin,image.Height),image.PixelFormat))
            PaintAt(buttons,new Point(location.X+Origin,location.Y));
    }
    public void PaintPassiveActions(PresenceWindow title,Bitmap image,Point location,float scale,int hideLeft,int hideRight){
        PassiveMode=true;
        Hits.Clear();
        PassiveHideLeft=hideLeft;PassiveHideRight=hideRight;
        ScaleFactor=scale;
        Origin=(int)(hideLeft*scale);
        ButtonTop=DeskStyle.ButtonTop((int)Math.Round(image.Height/scale));
        using(var label=image.Clone(new Rectangle(0,0,Origin,image.Height),image.PixelFormat))
            title.PaintAt(label,location);
        using(var buttons=image.Clone(new Rectangle(Origin,0,image.Width-Origin,image.Height),image.PixelFormat))
            PaintAt(buttons,new Point(location.X+Origin,location.Y));
    }
    public void PaintAt(Bitmap bmp, Point loc,byte opacity=255,bool ripple=false) {
        IntPtr screen=GetDC(IntPtr.Zero),mem=CreateCompatibleDC(screen);
        IntPtr hb=bmp.GetHbitmap(Color.FromArgb(0)),old=SelectObject(mem,hb);
        var zero=Point.Empty;Size size=bmp.Size;
        var blend=new Blend{alpha=opacity,format=1};
        try {
            if(!UpdateLayeredWindow(Handle,screen,ref loc,ref size,mem,ref zero,0,ref blend,2)){Hide();return;}
            if(ripple)SetProp(Handle,"T3.Pulse",new IntPtr(1));
            else RemoveProp(Handle,"T3.Pulse");
            if(!Visible)Show();
            SetWindowPos(Handle,new IntPtr(-1),loc.X,loc.Y,size.Width,size.Height,0x10);
        } finally {SelectObject(mem,old);DeleteObject(hb);DeleteDC(mem);ReleaseDC(IntPtr.Zero,screen);}
    }
}
internal sealed class Presence : ApplicationContext {
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p,uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr h,int kind,out uint x,out uint y);
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(int flags,bool inherit,int access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetUserObjectInformation(IntPtr h,int index,System.Text.StringBuilder text,int length,out int need);
    [DllImport("kernel32.dll")] static extern long GetTickCount64();
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
    [StructLayout(LayoutKind.Sequential)] struct CursorInfo {public int size,flags; public IntPtr cursor;public Point point;}
    internal static bool DefaultDesktop(){
        var d=OpenInputDesktop(0,false,1);if(d==IntPtr.Zero)return false;
        try{var name=new System.Text.StringBuilder(64);int n;return GetUserObjectInformation(d,2,name,128,out n)&&String.Equals(name.ToString(),"Default",StringComparison.OrdinalIgnoreCase);}
        finally{CloseDesktop(d);}
    }
    internal static float Dpi(Point p){uint x,y;return GetDpiForMonitor(MonitorFromPoint(p,2),0,out x,out y)==0?x/96f:1f;}
    static string activity="Using computer";
    static string mode="Gold";
    // Use the same orb as the browser and standalone desktop.
    internal static Bitmap Asset(string name){
        using(var stream=typeof(Presence).Assembly.GetManifestResourceStream(name)){
            if(stream==null)return null;
            using(var b=new Bitmap(stream))return new Bitmap(b);
        }
    }
    internal static readonly Bitmap wordmark=Asset("wordmark.png");
    internal static readonly Bitmap robot=Asset("orb.png"),nib=Asset("orb.png"),defaultLogo=Asset("orb.png");
    internal static readonly Bitmap orbIdle=Asset("orb-idle.png")??robot,orbPaused=Asset("orb-paused.png")??robot,orbReview=Asset("orb-review.png")??robot;
    internal static Bitmap AgentRing(float scale,float pulse,Source source){
        return Companion(scale,pulse,source,false,false);
    }
    // Luminous sculpted pearlescent-gold arrow matching cua.default's glowing living aesthetic,
    // tinted in source accent (champagne gold for T3, pearl blue for Muse) + gold click ripples + pill tag.
    internal static Bitmap Companion(float scale,float pulse,Source source,bool virtualArrow,bool flip,float idlePhase=0f){
        var color=source.accent;
        int side=(int)Math.Ceiling(144*scale/2)*2;
        int width=Math.Max(side,2*(int)Math.Ceiling((44+source.name.Length*12)*scale));
        var image=new Bitmap(width,side,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(image)){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.TranslateTransform(width/2,side/2);
            g.ScaleTransform(scale,scale);
            if(pulse>=0){
                if(pulse<0.75f){
                    float ft=pulse/0.75f;
                    float fr=9+26*(1-(1-ft)*(1-ft));
                    int fa=(int)(115*(1-ft));
                    using(var fpath=new GraphicsPath()){
                        fpath.AddEllipse(-fr,-fr,fr*2,fr*2);
                        using(var fb=new PathGradientBrush(fpath)){
                            fb.CenterColor=Color.FromArgb(fa,DeskStyle.GoldBottom);
                            fb.SurroundColors=new[]{Color.FromArgb(0,DeskStyle.GoldBottom)};
                            g.FillPath(fb,fpath);
                        }
                    }
                }
                for(int n=0;n<2;n++){
                    float t=(pulse-n*.16f)*1.18f;
                    if(t<0||t>=1)continue;
                    float r=10+35*(1-(1-t)*(1-t));
                    int a=(int)(240*Math.Pow(1-t,1.35));
                    Color ringCol=n==0?Color.FromArgb(207,168,92):color;
                    using(var wave=new Pen(Color.FromArgb(a,ringCol),n==0?2.2f:1.6f))
                        g.DrawEllipse(wave,-r,-r,r*2,r*2);
                }
            }
            if(virtualArrow){
                var st=g.Save();
                if(pulse>=0){
                    float bounce=1-.14f*(float)Math.Sin(Math.PI*Math.Min(1,pulse*3));
                    g.ScaleTransform(bounce,bounce);
                }
                SleekArrow(g,color,idlePhase,pulse>=0);
                g.Restore(st);
                DeskStyle.Badge(g,source,flip?-12:17,16,flip);
            }else{
                // Tracking the real Windows OS mouse pointer: soft luminous halo, no duplicate arrow.
                float breathe=idlePhase>0?0.85f+0.15f*(float)Math.Sin(idlePhase*2.6f):1f;
                using(var gp=new GraphicsPath()){
                    gp.AddEllipse(-18,-18,36,36);
                    using(var gb=new PathGradientBrush(gp)){
                        gb.CenterColor=Color.FromArgb((int)(90*breathe),Crew.Mix(color,Color.White,0.45f));
                        gb.SurroundColors=new[]{Color.FromArgb(0,color)};
                        g.FillPath(gb,gp);
                    }
                }
                using(var rim=new Pen(Color.FromArgb(195,Crew.Mix(color,Color.White,0.35f)),1.6f))
                    g.DrawEllipse(rim,-12,-12,24,24);
                DeskStyle.Badge(g,source,flip?-12:16,15,flip);
            }
        }
        return image;
    }
    // Sculpted pearlescent-gold arrow with soft multi-layer luminous aura and subtle living hover-sway.
    static void SleekArrow(Graphics g,Color accent,float idlePhase,bool clicking){
        var st=g.Save();
        float glowBoost=clicking?1.32f:1f;
        if(idlePhase>0f){
            float dx=(float)Math.Sin(idlePhase*2.1f)*1.35f;
            float dy=(float)Math.Sin(idlePhase*4.2f)*0.85f;
            float tilt=(float)Math.Sin(idlePhase*1.7f)*2.4f;
            glowBoost*=0.86f+0.18f*(float)Math.Sin(idlePhase*2.6f);
            g.TranslateTransform(dx,dy);
            g.RotateTransform(tilt);
        }
        // Soft multi-layer ambient glow radiating behind the arrow body (goldish-tinted luminous aura).
        Color glowCore=Crew.Mix(accent,Color.White,0.58f);
        Color glowMid=Crew.Mix(accent,Color.White,0.22f);
        float gx=7.5f,gy=9.5f;
        float rOuter=25f*glowBoost;
        using(var gp=new GraphicsPath()){
            gp.AddEllipse(gx-rOuter,gy-rOuter,rOuter*2f,rOuter*2f);
            using(var gb=new PathGradientBrush(gp)){
                gb.CenterColor=Color.FromArgb(Math.Min(195,(int)(122*glowBoost)),glowCore);
                gb.SurroundColors=new[]{Color.FromArgb(0,glowMid)};
                g.FillPath(gb,gp);
            }
        }
        float rInner=14f*glowBoost;
        using(var gp2=new GraphicsPath()){
            gp2.AddEllipse(gx-rInner,gy-rInner,rInner*2f,rInner*2f);
            using(var gb2=new PathGradientBrush(gp2)){
                gb2.CenterColor=Color.FromArgb(Math.Min(215,(int)(142*glowBoost)),Color.FromArgb(255,252,238));
                gb2.SurroundColors=new[]{Color.FromArgb(0,glowCore)};
                g.FillPath(gb2,gp2);
            }
        }
        using(var path=ArrowShape()){
            var sh=g.Save();
            g.TranslateTransform(0.9f,2.1f);
            using(var sb=new SolidBrush(Color.FromArgb(72,8,6,4)))g.FillPath(sb,path);
            g.Restore(sh);
            // Luminous pearlescent champagne-gold gradient (bright ivory-gold core -> warm gold edge).
            Color hi=Crew.Mix(accent,Color.White,0.84f);
            Color mid=Crew.Mix(accent,Color.White,0.46f);
            Color lo=Crew.Mix(accent,Color.FromArgb(204,158,72),0.32f);
            using(var fill=new LinearGradientBrush(new PointF(0,0),new PointF(18,21),hi,lo)){
                fill.InterpolationColors=new ColorBlend{
                    Colors=new[]{hi,mid,lo},
                    Positions=new[]{0f,0.52f,1f}
                };
                g.FillPath(fill,path);
            }
            using(var outer=new Pen(Color.FromArgb(165,24,18,8),1.65f){LineJoin=LineJoin.Round})
                g.DrawPath(outer,path);
            using(var inner=new Pen(Color.FromArgb(215,255,252,240),0.9f){LineJoin=LineJoin.Round})
                g.DrawPath(inner,path);
        }
        g.Restore(st);
    }
    // Mathematically symmetric soft rounded-nose pointer (tilted 35 deg, hotspot at top-left).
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
    // Luminous gold follow ring hugging a validated Windows element bounding box.
    internal static Bitmap FollowRing(float scale,int boxW,int boxH,float pulse,Color accent,out int margin){
        int pad=Math.Max(5,(int)Math.Round(7*scale));
        int glow=Math.Max(10,(int)Math.Round(16*scale));
        margin=pad+glow;
        int w=Math.Max(24,boxW+margin*2),h=Math.Max(24,boxH+margin*2);
        var image=new Bitmap(w,h,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(image)){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float squeeze=pulse>=0&&pulse<0.55f?1f-0.055f*(float)Math.Sin(Math.PI*(pulse/0.55f)):1f;
            float rw=boxW+pad*2,rh=boxH+pad*2;
            float cx=w/2f,cy=h/2f;
            var r=new RectangleF(cx-rw*squeeze/2f,cy-rh*squeeze/2f,rw*squeeze,rh*squeeze);
            float rad=boxH>60*scale?14f*scale:Math.Min(r.Width,r.Height)/2f;
            float boost=pulse>=0&&pulse<0.55f?1.45f:1f;
            for(int i=4;i>=1;i--){
                float sp=i*2.6f*scale;
                int a=Math.Min(200,(int)Math.Round((22f+i*4f)*boost/(i*0.65f)));
                using(var p=DeskStyle.Shape(RectangleF.Inflate(r,sp,sp),rad+sp*0.5f))
                using(var pen=new Pen(Color.FromArgb(a,accent),2.4f*scale))
                    g.DrawPath(pen,p);
            }
            using(var p=DeskStyle.Shape(r,rad)){
                using(var dark=new Pen(Color.FromArgb(145,10,12,16),3.4f*scale))g.DrawPath(dark,p);
                using(var rim=new Pen(Color.FromArgb(245,accent),2.0f*scale))g.DrawPath(rim,p);
            }
        }
        return image;
    }
    static void Nib(Graphics g,Color accent){
        var outline=new[]{new PointF(0,0),new PointF(25,14),new PointF(14,16),new PointF(8,27)};
        using(var path=new GraphicsPath()){
            path.AddPolygon(outline);
            using(var dark=new Pen(Color.FromArgb(7,8,12),4){LineJoin=LineJoin.Round})using(var ink=new SolidBrush(Color.FromArgb(7,8,12))){g.FillPath(ink,path);g.DrawPath(dark,path);}
            using(var rim=new Pen(accent,2.5f){LineJoin=LineJoin.Round})using(var body=new SolidBrush(Color.FromArgb(13,17,23))){g.FillPath(body,path);g.DrawPath(rim,path);}
        }
        using(var split=new SolidBrush(accent))g.FillPolygon(split,new[]{new PointF(0,0),new PointF(14,16),new PointF(8,27)});
    }
    static Bitmap Draw(bool pointer,float scale,float pulse,out System.Collections.Generic.List<BarHit> hits){
        hits=null;
        // This renderer role belongs to the Workstation executor, so its source is Muse.
        var source=Sources.Muse==Sources.Unknown?new Source("remote","Remote","Remote agent",DeskStyle.Gold):Sources.Muse;
        if(pointer)return Companion(scale,pulse,source,true,false);
        var agents=new System.Collections.Generic.List<AgentRow>{new AgentRow{source=source,label=source.name,title="",state=activity=="Waiting"?"Waiting":"Acting",detail=activity,pointer=true}};
        agents[0].routes.Add(new RouteRow{client="workstation",route="Desktop",surface="Windows",activity=activity,active=activity!="Waiting",pointer=true});
        var view=new BarView();
        var bar=DeskStyle.Bar(agents,scale,view);
        DeskStyle.CrewInto(bar,scale,agents,0f,true);
        hits=view.hits;
        return bar;
    }
    readonly PresenceWindow bar=new PresenceWindow(false),halo=new PresenceWindow(true),caption=new PresenceWindow(true);
    int pending;
    float paintedScale;
    string paintedMode;
    bool paintedPulse;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=15};
    readonly Process parent;
    long heartbeat=GetTickCount64(),last,click,expires;
    volatile bool on;
    Point? barAnchor;
    bool barDirty,deskManaged;
    bool dismissed,compact,reduced;int job=-1;Point position;
    void Clear(){on=false;expires=0;click=0;halo.Hide();bar.Hide();caption.Hide();}
    void Receive(string line){
        Interlocked.Decrement(ref pending);
        long now=GetTickCount64();Interlocked.Exchange(ref heartbeat,now);
        var f=line.Split(' ');int id;long time;
        if(f.Length<3||!int.TryParse(f[0],out id)||!long.TryParse(f[1],out time)||id<job)return;
        if(id!=job){
            // A warm executor can start another step at the same verified point.
            // Never resurrect a hidden cursor or replay a click across generations.
            if(!(deskManaged&&on&&halo.Visible&&now-last<=350&&AtTaggedPoint()&&
                f.Length==7&&f[2]=="label"&&f[4]=="desk"))Clear();
            click=0;job=id;dismissed=false;barAnchor=null;
        }
        if(f[2]=="label"&&f.Length==7){
            activity=f[3].Replace('_',' ');
            deskManaged=f[4]=="desk";
            compact=deskManaged||f[4]=="1";mode=f[5];reduced=f[6]=="1";
            barDirty=true;
            if(compact){bar.Hide();caption.Hide();}
            return;
        }
        if(f[2]=="off"){Clear();return;}
        if(f[2]=="clear"){expires=0;click=0;halo.Hide();last=now;return;}
        if(now-time>250||time>now)return;
        if(f[2]=="on"||f[2]=="alive"){on=true;last=now;return;}
        int x,y;
        if(!on||f.Length!=5||now-time>75||(f[2]!="move"&&f[2]!="click"&&f[2]!="wheel")
            ||!int.TryParse(f[3],out x)||!int.TryParse(f[4],out y))return;
        last=now;position=new Point(x,y);expires=time+350;
        if(f[2]!="move")click=time;
        if(!DefaultDesktop()){Clear();return;}
        UpdateHalo(now,true);
    }
    void Tick(object sender,EventArgs e){
        long now=GetTickCount64();Interlocked.Exchange(ref heartbeat,now);
        if(!on)return;
        if(now-last>350||!DefaultDesktop()){Clear();return;}
        UpdateHalo(now,false);
        var p=Cursor.Position;
        if(compact||dismissed)return;
        var rect=Screen.FromPoint(p).WorkingArea;
        PaintBar(p,rect,DeskStyle.BarScale(Dpi(p),rect.Width));
    }
    void PaintBar(Point p,Rectangle rect,float scale){
        // A job has multiple actions. Keep its anchor even if "off" temporarily
        // hid both windows. BarPosition reselects the edge on a different monitor.
        var location=DeskStyle.BarPosition(p,rect,DeskStyle.BarSize(scale),barAnchor);
        if(!barDirty&&bar.Visible&&bar.Location==location&&bar.ScaleFactor==scale)return;
        System.Collections.Generic.List<BarHit> hits;
        using(var b=Draw(false,scale,-1,out hits))bar.PaintBarA(caption,b,location,scale,hits);
        barAnchor=location;
        barDirty=false;
    }
    bool AtTaggedPoint(){
        var ci=new CursorInfo{size=Marshal.SizeOf(typeof(CursorInfo))};
        return GetCursorInfo(ref ci)&&ci.flags==1&&ci.point==position;
    }
    void UpdateHalo(long now,bool input){
        // The lease, not the ripple animation, bounds the verified pointer.
        if(expires==0||!AtTaggedPoint()){halo.Hide();expires=0;return;}
        float phase=!reduced&&click!=0&&now-click<120?(now-click)/120f:-1;
        if(!input&&!paintedPulse&&phase<0)return;
        float scale=Dpi(position);
        if(halo.Visible&&!paintedPulse&&phase<0&&scale==paintedScale&&mode==paintedMode){
            halo.MoveHalo(position);
            return;
        }
        System.Collections.Generic.List<BarHit> ignored;
        using(var bmp=Draw(true,scale,phase,out ignored)){
            if(!AtTaggedPoint()){halo.Hide();expires=0;return;}
            halo.PaintAt(bmp,new Point(position.X-bmp.Width/2,position.Y-bmp.Height/2),255,phase>=0);
        }
        paintedScale=scale;paintedMode=mode;paintedPulse=phase>=0;
    }
    Presence(int pid){
        halo.Text="Keebzy pointer";
        bar.Text="Keebzy actions";
        caption.Text="Keebzy status";
        parent=Process.GetProcessById(pid);
        bar.Chosen+=delegate(string action){
            if(action=="hide"){bar.Hide();caption.Hide();dismissed=true;return;}
            Clear();Console.WriteLine(job+" "+action);Console.Out.Flush();
        };
        timer.Tick+=Tick;timer.Start();
        new Thread(delegate(){
            while(true){
                Thread.Sleep(125);
                if(parent.HasExited)Environment.Exit(0);
                // A warm, hidden renderer can be de-prioritized by Windows. Keep
                // the short watchdog while showing anything on the owner's screen.
                if(GetTickCount64()-Interlocked.Read(ref heartbeat)>(on?500:15000))Environment.Exit(3);
            }
        }){IsBackground=true}.Start();
        new Thread(delegate(){
            string line;while((line=Console.ReadLine())!=null){
                if(line.Length>128||Interlocked.Increment(ref pending)>256)Environment.Exit(4);
                // Wake the UI immediately. Only controls, pulse and safety checks need the timer.
                halo.BeginInvoke(new Action<string>(Receive),line);
            }
            Environment.Exit(0);
        }){IsBackground=true}.Start();
    }
    [STAThread] static int Main(string[] args){
        if(args.Length==1&&args[0]=="validate-sources")
            return Sources.LoadNote==""&&Sources.All.Length>=3?0:4;
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        if(args.Length==1&&args[0].StartsWith("desk",StringComparison.Ordinal)){
            try{return ControlDesk.Run(args[0]);}
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
        if(args.Length==2&&args[0]=="preview"){
            System.Collections.Generic.List<BarHit> ignored;
            using(var img=new Bitmap(700,320)){
                using(var g=Graphics.FromImage(img))using(var status=Draw(false,1,-1,out ignored))using(var cursor=Draw(true,1.5f,.48f,out ignored)){
                    g.Clear(Color.FromArgb(231,237,246));
                    g.DrawImageUnscaled(status,(img.Width-status.Width)/2,10);
                    g.DrawImageUnscaled(cursor,(img.Width-cursor.Width)/2,150);
                }
                img.Save(args[1],ImageFormat.Png);
            }
            using(var check=new PresenceWindow(true)){}
            return 0;
        }
        int pid;if(args.Length!=1||!int.TryParse(args[0],out pid))return 2;
        try {Application.Run(new Presence(pid));return 0;}catch{return 1;}
    }
}
