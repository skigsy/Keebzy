// One always-on-top summary of every Keebzy agent on this desktop. It reads
// only the names, actions and titles each `keebzy mcp` process publishes, and
// it saves only control and appearance choices. It never takes focus and
// exits a few seconds after the last conversation closes.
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
using Map = System.Collections.Generic.Dictionary<string,object>;

sealed class Overlay : PresenceWindow {
    sealed class Agent { public string label,color,route,action,target,key; public bool busy,custom; public long changed; }
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool GetCurrentInputMessageSource(out InputSource source);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int z,uint flags);
    [StructLayout(LayoutKind.Sequential)] struct InputSource {public int device,origin;}
    const float W=344, PillH=48, RowH=50, BrandH=38, PaletteH=38, Pad=12;
    const int MaxRows=8;
    const long RecentMs=60000;
    static readonly string state=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"state");
    static readonly string activity=Path.Combine(state,"activity"), colorsDir=Path.Combine(state,"colors"), control=Path.Combine(state,"control.json"), status=Path.Combine(state,"overlay.json");
    static readonly string[] Palette={"blue","purple","cyan","green","orange","pink","yellow","red"};
    static readonly Color Ink=Color.FromArgb(240,240,244), Muted=Color.FromArgb(179,192,216), Faint=Color.FromArgb(158,174,201),
        GoldTop=Color.FromArgb(246,230,190), GoldBottom=Color.FromArgb(196,154,76), Coral=Color.FromArgb(255,135,130);
    static readonly Dictionary<string,Color> Dots=new Dictionary<string,Color>{
        {"blue",Color.FromArgb(92,161,255)},{"purple",Color.FromArgb(182,137,255)},{"cyan",Color.FromArgb(43,216,238)},
        {"green",Color.FromArgb(63,224,163)},{"orange",Color.FromArgb(255,152,85)},{"pink",Color.FromArgb(255,120,187)},
        {"yellow",Color.FromArgb(255,210,92)},{"red",Color.FromArgb(255,108,114)}};
    static readonly Font Title=Fonts.Ui(13f,true), Body=Fonts.Ui(12f,false), AgentName=Fonts.Ui(12.5f,true), Small=Fonts.Ui(11.5f,false), Button=Fonts.Ui(12f,true);
    readonly System.Windows.Forms.Timer tick=new System.Windows.Forms.Timer{Interval=400};
    readonly System.Windows.Forms.Timer reveal=new System.Windows.Forms.Timer{Interval=16};
    long opening;
    Settings settings;
    readonly Stopwatch clock=Stopwatch.StartNew();
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    readonly List<KeyValuePair<RectangleF,string>> hits=new List<KeyValuePair<RectangleF,string>>();
    readonly Dictionary<int,KeyValuePair<bool,long>> alive=new Dictionary<int,KeyValuePair<bool,long>>();
    List<Agent> shown=new List<Agent>();
    bool stopped,expanded,visible;
    long lastLive,raised;
    string hot="",drawn="",reported="",picker="";
    float scale=1f;

    protected override bool PassThrough {get{return false;}}
    // Unowned and topmost from creation. Windows keeps an owned tool window
    // below other topmost windows, whatever SetWindowPos asks.
    protected override CreateParams CreateParams {get{var cp=base.CreateParams;cp.Parent=IntPtr.Zero;cp.ExStyle|=0x8;return cp;}}

    internal static Color AgentInk(string name){
        Color ink;
        return name!=null&&Dots.TryGetValue(name,out ink)?ink:GoldTop;
    }
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    static Icon TrayOrb(){
        using(var stream=typeof(Overlay).Assembly.GetManifestResourceStream("KeebzyOrb.png"))
        using(var bitmap=new Bitmap(stream)){
            IntPtr icon=bitmap.GetHicon();
            try{return (Icon)Icon.FromHandle(icon).Clone();}finally{DestroyIcon(icon);}
        }
    }
    void StopAll(){
        long ms=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Write(control,"{\"state\":\"stopped\",\"by\":\"overlay\",\"changed_ms\":"+ms+"}");
        Poll();
    }
    public static void Run(string seatName){
        bool mine;
        using(var seat=new Mutex(true,seatName,out mine)){
            if(!mine)return;
            try{
                using(var overlay=new Overlay())
                using(var icon=TrayOrb())
                using(var menu=new ContextMenuStrip())
                using(var tray=new NotifyIcon{Text="Keebzy",Icon=icon,ContextMenuStrip=menu}){
                    menu.Renderer=new TrayRenderer();menu.ShowImageMargin=false;menu.BackColor=Color.FromArgb(16,24,40);menu.ForeColor=Ink;menu.Font=AgentName;
                    var summary=menu.Items.Add("Keebzy",null,(s,e)=>{overlay.expanded=true;overlay.Render();});
                    var toggle=menu.Items.Add("Stop all",null,(s,e)=>{
                        if(overlay.stopped){
                            // Only the capsule verifies the hardware mouse event needed to resume.
                            overlay.expanded=true;overlay.Render();return;
                        }
                        try{overlay.StopAll();}catch{tray.ShowBalloonTip(5000,"Keebzy","Stop could not be saved. Use Esc.",ToolTipIcon.Error);}
                    });
                    menu.Items.Add("Settings…",null,(s,e)=>{
                        if(overlay.settings==null||overlay.settings.IsDisposed)
                            overlay.settings=new Settings(overlay,overlay.scale);
                        overlay.settings.Show();overlay.settings.Activate();
                    });
                    menu.Opening+=(s,e)=>{
                        summary.Text=overlay.Summary();
                        toggle.Text=overlay.stopped?"Show Resume button":"Stop all";
                        toggle.ForeColor=overlay.stopped?GoldTop:Coral;
                    };
                    tray.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left){overlay.expanded=true;overlay.Render();}};
                    tray.Visible=true;
                    try{Application.Run();}finally{tray.Visible=false;}
                }
            }
            finally{try{File.Delete(status);}catch{}seat.ReleaseMutex();}
        }
    }
    internal Overlay(bool observe=true){
        Text="Keebzy agents";
        if(!observe)return;
        var created=Handle;
        // Give the process that started this a moment to publish.
        lastLive=clock.ElapsedMilliseconds+3000;
        reveal.Tick+=(s,e)=>{
            if(clock.ElapsedMilliseconds-opening>=125||!visible||!expanded||stopped)reveal.Stop();
            drawn="";Render();
        };
        tick.Tick+=(s,e)=>Poll();
        tick.Start();
        Poll();
    }
    static readonly string reduced=Path.Combine(state,"reduce-motion");
    internal static bool Motion {get{return SystemInformation.IsMenuAnimationEnabled&&!File.Exists(reduced);}}
    string Summary(){
        return shown.Count+(shown.Count==1?" agent  ·  ":" agents  ·  ")+(stopped?"Stopped":shown.Count(a=>a.busy)+" working");
    }
    sealed class TrayRenderer : ToolStripProfessionalRenderer {
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
            using(var b=new SolidBrush(e.Item.Selected?Color.FromArgb(40,51,76):e.ToolStrip.BackColor))
                e.Graphics.FillRectangle(b,new Rectangle(Point.Empty,e.Item.Size));
        }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){
            e.Graphics.Clear(e.ToolStrip.BackColor);
        }
    }
    sealed class Settings : Form {
        readonly Label activity=new UiLabel();
        readonly float scale;
        int Px(int n){return (int)Math.Round(scale*n);}
        void Place(Control c,string text,int y,int h,bool heading){
            c.SetBounds(Px(26),Px(y),Px(392),Px(h));c.Text=text;
            c.ForeColor=heading?GoldTop:Ink;
            c.Font=Fonts.Ui((heading?14:13)*scale,heading);Controls.Add(c);
        }
        internal Settings(Overlay overlay,float dpi){
            scale=dpi;Text="Keebzy settings";Icon=TrayOrb();
            AutoScaleMode=AutoScaleMode.None;FormBorderStyle=FormBorderStyle.FixedDialog;
            BackColor=Color.FromArgb(13,20,34);StartPosition=FormStartPosition.CenterScreen;
            ClientSize=new Size(Px(444),Px(380));MinimizeBox=MaximizeBox=false;
            Place(new UiLabel(),"Activity",72,23,true);
            Place(activity,overlay.Summary(),97,24,false);
            Place(new UiLabel(),"Appearance",132,23,true);
            var motion=new CheckBox{Checked=File.Exists(reduced),UseCompatibleTextRendering=true};
            Place(motion,"Reduce motion",152,27,false);
            motion.CheckedChanged+=(s,e)=>{
                try{
                    if(motion.Checked)Write(reduced,"1");else File.Delete(reduced);
                    if(motion.Checked)overlay.reveal.Stop();
                    overlay.drawn="";overlay.Render();
                }catch{motion.Enabled=false;motion.Text="Unable to save the motion preference.";}
            };
            Place(new UiLabel(),"Select an agent in the roster to change its color.",185,34,false);
            Place(new UiLabel(),"Permissions",227,23,true);
            Place(new UiLabel(),"Review input on the approval card. Manage website access in the Chrome popup.",251,43,false);
            Place(new UiLabel(),"Advanced",302,23,true);
            Map config=null;
            try{config=overlay.json.Deserialize<Map>(Read(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"keebzy.json")));}catch{}
            Place(new UiLabel(),config==null?"Settings unavailable":("Mode   "+Str(config,"mode")+"     ·     Controller detection   "+Str(config,"yield_to")),328,36,false);
        }
        internal void UpdateActivity(string value){if(activity.Text!=value)activity.Text=value;}
        protected override void OnPaint(PaintEventArgs e){
            base.OnPaint(e);e.Graphics.ScaleTransform(scale,scale);
            Brand.DrawOrb(e.Graphics,26,20,30);Brand.Draw(e.Graphics,64,21,29);
        }
    }
    static string Read(string path){
        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(stream))return reader.ReadToEnd();
    }
    static void Write(string path,string body){
        string tmp=path+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp,body);
        if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
    }
    bool Alive(int pid){
        KeyValuePair<bool,long> seen;long now=clock.ElapsedMilliseconds;
        if(alive.TryGetValue(pid,out seen)&&now-seen.Value<2000)return seen.Key;
        bool ok=false;
        try{using(var p=Process.GetProcessById(pid))ok=!p.HasExited&&String.Equals(p.ProcessName,"keebzy",StringComparison.OrdinalIgnoreCase);}catch{}
        alive[pid]=new KeyValuePair<bool,long>(ok,now);
        return ok;
    }
    static string Str(Map m,string key){object v;return m.TryGetValue(key,out v)&&v is string?(string)v:"";}
    static bool Usable(string color){return Array.IndexOf(Palette,color)>=0;}
    static bool ValidKey(string key){return key!=null&&key.Length==64&&key.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f');}
    void ApplyColor(Agent a){
        if(!ValidKey(a.key))return;
        try{
            string path=Path.Combine(colorsDir,a.key+".json");
            if(!File.Exists(path))return;
            var rec=json.Deserialize<Map>(Read(path));
            object v;
            string chosen=rec.TryGetValue("chosen",out v)&&v is string?(string)v:"";
            if(Usable(chosen)){a.color=chosen;a.custom=true;return;}
            string auto=rec.TryGetValue("auto",out v)&&v is string?(string)v:"";
            if(Usable(auto))a.color=auto;
            a.custom=false;
        }catch{}
    }
    void WriteColor(Agent a,string chosen){
        if(!ValidKey(a.key))return;
        try{
            Directory.CreateDirectory(colorsDir);
            string path=Path.Combine(colorsDir,a.key+".json");
            Map rec=null;
            try{if(File.Exists(path))rec=json.Deserialize<Map>(Read(path));}catch{rec=null;}
            if(rec==null)rec=new Map();
            object v;
            string auto=rec.TryGetValue("auto",out v)&&v is string?(string)v:"";
            if(!Usable(auto))auto=Usable(a.color)?a.color:"blue";
            rec["auto"]=auto;
            rec["label"]=a.label;
            if(chosen==null)rec["chosen"]=null;else rec["chosen"]=chosen;
            rec["updated_ms"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Write(path,json.Serialize(rec));
            if(chosen==null){a.color=auto;a.custom=false;}else{a.color=chosen;a.custom=true;}
        }catch{}
    }
    void Poll(){
        long now=clock.ElapsedMilliseconds;
        if(!Directory.Exists(state)){Application.ExitThread();return;}
        long wall=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var agents=new List<Agent>();
        bool live=false;
        string[] files;
        try{files=Directory.GetFiles(activity,"*.json");}catch{files=new string[0];}
        foreach(var file in files){
            int pid;
            if(!int.TryParse(Path.GetFileNameWithoutExtension(file),out pid))continue;
            if(!Alive(pid)){try{File.Delete(file);}catch{}continue;}
            live=true;
            try{
                var doc=json.Deserialize<Map>(Read(file));
                foreach(var item in (System.Collections.ArrayList)doc["agents"]){
                    var m=(Map)item;
                    var a=new Agent{label=Str(m,"label"),color=Str(m,"color"),route=Str(m,"route"),action=Str(m,"action"),
                        target=Str(m,"target"),key=Str(m,"agentKey"),busy=m.ContainsKey("busy")&&m["busy"] is bool&&(bool)m["busy"],changed=Convert.ToInt64(m["changed_ms"])};
                    ApplyColor(a);
                    if(a.busy||wall-a.changed<RecentMs)agents.Add(a);
                }
            }catch{}
        }
        if(live)lastLive=Math.Max(lastLive,now);
        if(now-lastLive>2500){Application.ExitThread();return;}
        try{
            if(!File.Exists(control))stopped=false;
            else stopped=Str(json.Deserialize<Map>(Read(control)),"state")!="running";
        }catch{stopped=true;}
        shown=agents.OrderByDescending(a=>a.busy).ThenByDescending(a=>a.changed).ToList();
        visible=shown.Count>0||(stopped&&live);
        if(settings!=null&&!settings.IsDisposed)settings.UpdateActivity(Summary());
        if(!visible)expanded=false;
        if(!expanded)picker="";
        if(picker!=""&&!shown.Take(MaxRows).Any(a=>a.key==picker))picker="";
        tick.Interval=visible?400:1000;
        Render();
        Report();
    }
    void Report(){
        string body="{\"pid\":"+Process.GetCurrentProcess().Id+",\"visible\":"+(visible?"true":"false")+",\"agents\":"+shown.Count+",\"stopped\":"+(stopped?"true":"false")+"}";
        if(body==reported)return;
        try{Write(status,body);reported=body;}catch{}
    }
    void Render(){
        if(!visible){reveal.Stop();if(Visible)Hide();drawn="";return;}
        uint dpi=0;try{dpi=GetDpiForWindow(Handle);}catch{}
        scale=dpi>=96&&dpi<=768?dpi/96f:1f;
        string key=scale+"|"+stopped+"|"+expanded+"|"+picker+"|"+hot+"|"+String.Join("|",shown.Select(a=>a.label+"/"+a.color+"/"+a.custom+"/"+a.route+"/"+a.action+"/"+a.target+"/"+a.busy));
        if(key==drawn&&Visible){
            // Another topmost window may have come up since the last frame.
            if(clock.ElapsedMilliseconds-raised>2000){raised=clock.ElapsedMilliseconds;SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,0x13);}
            return;
        }
        drawn=key;
        using(var bmp=Draw()){
            var area=Screen.PrimaryScreen.WorkingArea;
            // Top center, like the owner bar, clear of title-bar buttons.
            var at=new Point(area.Left+(area.Width-bmp.Width)/2,area.Top+(int)Math.Round((10-Pad)*scale));
            if(reveal.Enabled&&expanded&&!stopped){
                // Reveal only the roster. The Stop all target never moves or fades.
                int top=(int)((Pad+PillH+4)*scale);
                double progress=Math.Min(1,(clock.ElapsedMilliseconds-opening)/125d);
                int height=Math.Max(top,(int)(bmp.Height-(bmp.Height-top)*Math.Pow(1-progress,3)));
                using(var frame=bmp.Clone(new Rectangle(0,0,bmp.Width,height),bmp.PixelFormat))PaintAt(frame,at);
            }else PaintAt(bmp,at);
        }
        raised=clock.ElapsedMilliseconds;
    }
    internal static GraphicsPath Shape(RectangleF r,float radius){
        var p=new GraphicsPath();float d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        p.AddArc(r.X,r.Y,d,d,180,90);p.AddArc(r.Right-d,r.Y,d,d,270,90);
        p.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);p.AddArc(r.X,r.Bottom-d,d,d,90,90);p.CloseFigure();return p;
    }
    static void Panel(Graphics g,RectangleF r,float radius){
        for(int i=3;i>=1;i--){
            var s=new RectangleF(r.X-i*1.5f,r.Y-i*1.5f+2,r.Width+i*3,r.Height+i*3);
            using(var path=Shape(s,radius+i*1.5f))using(var b=new SolidBrush(Color.FromArgb(16,0,0,0)))g.FillPath(b,path);
        }
        using(var path=Shape(r,radius)){
            using(var b=new LinearGradientBrush(r,Color.FromArgb(251,27,36,55),Color.FromArgb(251,11,17,30),90f))g.FillPath(b,path);
            using(var pen=new Pen(Color.FromArgb(30,255,255,255),1f))g.DrawPath(pen,path);
        }
    }
    static void Label(Graphics g,string text,Font font,Color color,RectangleF r,StringAlignment align=StringAlignment.Near){
        using(var f=new StringFormat(StringFormatFlags.NoWrap){Trimming=StringTrimming.EllipsisCharacter,LineAlignment=StringAlignment.Center,Alignment=align})
        using(var b=new SolidBrush(color))g.DrawString(text,font,b,r,f);
    }
    static Color Dot(string color){Color c;return Dots.TryGetValue(color??"",out c)?c:Color.FromArgb(218,220,224);}
    void DrawPalette(Graphics g,RectangleF card,float y,Agent a){
        float cy=y+PaletteH/2, x=card.X+25;
        for(int i=0;i<Palette.Length;i++){
            string name=Palette[i];
            bool selected=a.custom&&a.color==name;
            if(selected)using(var ring=new Pen(Ink,1.6f))g.DrawEllipse(ring,x-11,cy-11,22,22);
            else if(hot=="set:"+a.key+":"+name)using(var ring=new Pen(Color.FromArgb(170,255,255,255),1.2f))g.DrawEllipse(ring,x-11,cy-11,22,22);
            using(var b=new SolidBrush(Dot(name)))g.FillEllipse(b,x-8.5f,cy-8.5f,17,17);
            if(selected)using(var check=new Pen(Color.FromArgb(9,14,26),1.8f))g.DrawLines(check,new[]{new PointF(x-4,cy),new PointF(x-1,cy+3),new PointF(x+4,cy-3)});
            hits.Add(new KeyValuePair<RectangleF,string>(new RectangleF(x-14,cy-14,28,28),"set:"+a.key+":"+name));
            x+=30;
        }
        var autoRect=new RectangleF(x+2,cy-13,58,26);
        string autoHot="auto:"+a.key;
        using(var path=Shape(autoRect,11)){
            using(var b=new SolidBrush(!a.custom?Color.FromArgb(52,54,64):(hot==autoHot?Color.FromArgb(52,56,66):Color.FromArgb(30,33,41))))g.FillPath(b,path);
            if(!a.custom)using(var pen=new Pen(GoldTop,1.3f))g.DrawPath(pen,path);
            else if(hot==autoHot)using(var pen=new Pen(Color.FromArgb(120,255,255,255),1f))g.DrawPath(pen,path);
        }
        Label(g,"Auto",Small,!a.custom?Ink:Muted,autoRect,StringAlignment.Center);
        hits.Add(new KeyValuePair<RectangleF,string>(autoRect,autoHot));
    }
    Bitmap Draw(){
        hits.Clear();
        int visible=Math.Min(shown.Count,MaxRows);
        bool hasPicker=expanded&&picker!=""&&shown.Take(MaxRows).Any(a=>a.key==picker);
        int rows=expanded?visible+(shown.Count>MaxRows?1:0):0;
        bool header=expanded&&rows>0;
        float cardH=rows>0?(header?BrandH:0)+rows*RowH+(hasPicker?PaletteH:0)+8:0, h=Pad+PillH+(rows>0?8+cardH:0)+Pad;
        var bmp=new Bitmap((int)Math.Ceiling((W+2*Pad)*scale),(int)Math.Ceiling(h*scale),PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(bmp)){
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            var pill=new RectangleF(Pad,Pad,W,PillH);
            Panel(g,pill,PillH/2);
            float cy=pill.Y+PillH/2;
            if(!stopped&&shown.Any(a=>a.busy))using(var ring=new Pen(Color.FromArgb(100,227,201,143),1.4f))g.DrawEllipse(ring,pill.X+8,cy-16,32,32);
            Brand.DrawOrb(g,pill.X+10,cy-14,28);
            var button=new RectangleF(pill.Right-9-76,pill.Y+9,76,30);
            hits.Add(new KeyValuePair<RectangleF,string>(button,"button"));
            bool hotButton=hot=="button";
            using(var path=Shape(button,14)){
                if(stopped){
                    using(var b=new LinearGradientBrush(button,hotButton?Color.FromArgb(250,238,205):GoldTop,hotButton?Color.FromArgb(214,174,98):GoldBottom,90f))g.FillPath(b,path);
                    Label(g,"Resume",Button,Color.FromArgb(31,23,10),button,StringAlignment.Center);
                }else{
                    using(var b=new SolidBrush(hotButton?Color.FromArgb(92,40,44):Color.FromArgb(62,30,34)))g.FillPath(b,path);
                    using(var pen=new Pen(Color.FromArgb(hotButton?170:110,Coral),1f))g.DrawPath(pen,path);
                    Label(g,"Stop all",Button,Coral,button,StringAlignment.Center);
                }
            }
            float right=button.X-8;
            if(shown.Count>0){
                // Expand or collapse the list.
                float chx=right-8;
                using(var pen=new Pen(hot=="pill"?Ink:Muted,1.6f){StartCap=LineCap.Round,EndCap=LineCap.Round}){
                    float dy=expanded?-2:2;
                    g.DrawLines(pen,new[]{new PointF(chx-4,cy-dy),new PointF(chx,cy+dy),new PointF(chx+4,cy-dy)});
                }
                right=chx-10;
                int n=Math.Min(4,shown.Count);
                for(int i=n-1;i>=0;i--){
                    float x=right-11-i*8;
                    using(var edge=new SolidBrush(Color.FromArgb(255,22,22,26)))g.FillEllipse(edge,x-1.5f,cy-7,14,14);
                    using(var b=new SolidBrush(Color.FromArgb(shown[i].busy?255:140,Dot(shown[i].color))))g.FillEllipse(b,x,cy-5.5f,11,11);
                }
                right-=11+(n-1)*8+6;
            }
            hits.Add(new KeyValuePair<RectangleF,string>(pill,"pill"));
            string head,tail;
            int busy=shown.Count(a=>a.busy);
            if(stopped){head="Stopped";tail=shown.Count>0?shown.Count+" held":"";}
            else if(shown.Count==1){head=shown[0].label;tail=shown[0].busy?shown[0].action:"Idle";}
            else{head=shown.Count+" agents";tail=busy>0?busy+" working":"idle";}
            float x0=pill.X+48,width=right-x0;
            float headW=g.MeasureString(head,Title).Width+1;
            string summary="·  "+tail;
            float tailW=g.MeasureString(summary,Body).Width+2;
            if(tail!=""&&headW+tailW+4>width){
                // Keep both counts legible at every scale, including long names and large crews.
                Label(g,head,Title,stopped?Coral:Ink,new RectangleF(x0,pill.Y+4,width,20));
                Label(g,tail,Body,Muted,new RectangleF(x0,pill.Y+23,width,19));
            }else{
                Label(g,head,Title,stopped?Coral:Ink,new RectangleF(x0,pill.Y,Math.Min(width,headW),PillH));
                if(tail!="")Label(g,summary,Body,Muted,new RectangleF(x0+headW+4,pill.Y,width-headW-4,PillH));
            }
            if(rows>0){
                var card=new RectangleF(Pad,pill.Bottom+8,W,cardH);
                Panel(g,card,16);
                float y=card.Y+4;
                if(header){
                    Brand.Draw(g,card.X+16,y+3,26);
                    y+=BrandH;
                    using(var pen=new Pen(Color.FromArgb(16,255,255,255),1f))g.DrawLine(pen,card.X+14,y,card.Right-14,y);
                }
                for(int i=0;i<rows;i++){
                    if(i==MaxRows){Label(g,"+"+(shown.Count-MaxRows)+" more",Small,Faint,new RectangleF(card.X+34,y,W-48,RowH));break;}
                    if(i>0)using(var pen=new Pen(Color.FromArgb(16,255,255,255),1f))g.DrawLine(pen,card.X+14,y,card.Right-14,y);
                    var a=shown[i];var c=Dot(a.color);
                    string rowHit="pick:"+a.key;
                    if(a.key!="")hits.Add(new KeyValuePair<RectangleF,string>(new RectangleF(card.X+8,y,W-16,RowH),rowHit));
                    if(a.key!=""&&(hot==rowHit||picker==a.key)){
                        using(var path=Shape(new RectangleF(card.X+8,y+1,W-16,RowH-2),10))using(var bg=new SolidBrush(Color.FromArgb(hot==rowHit?16:10,255,255,255)))g.FillPath(bg,path);
                    }
                    if(!stopped&&a.busy)using(var halo=new SolidBrush(Color.FromArgb(60,c)))g.FillEllipse(halo,card.X+13,y+7,16,16);
                    using(var b=new SolidBrush(Color.FromArgb(a.busy?255:140,c)))g.FillEllipse(b,card.X+16,y+10,10,10);
                    if(picker==a.key)using(var ring=new Pen(Ink,1.4f))g.DrawEllipse(ring,card.X+14,y+8,14,14);
                    Label(g,a.label,AgentName,Ink,new RectangleF(card.X+34,y+4,W-34-84,20));
                    Label(g,a.route=="desktop"?"Desktop":"Chrome",Small,Faint,new RectangleF(card.Right-84,y+4,70,20),StringAlignment.Far);
                    string detail=(stopped?"Paused":a.busy?a.action:"Idle")+(a.target!=""?"  ·  "+a.target:"");
                    Label(g,detail,Small,Muted,new RectangleF(card.X+34,y+23,W-34-14,18));
                    y+=RowH;
                    if(picker==a.key&&a.key!=""&&shown.FindIndex(x=>x.key==a.key)==i){
                        DrawPalette(g,card,y,a);
                        y+=PaletteH;
                    }
                }
            }
        }
        return bmp;
    }
    string Hit(Point p){
        var at=new PointF(p.X/scale,p.Y/scale);
        foreach(var h in hits)if(h.Key.Contains(at))return h.Value;
        return "";
    }
    protected override void OnMouseMove(MouseEventArgs e){
        base.OnMouseMove(e);
        string h=Hit(e.Location);
        if(h==hot)return;
        hot=h;Cursor=h!=""?Cursors.Hand:Cursors.Default;Render();
    }
    protected override void OnMouseLeave(EventArgs e){
        base.OnMouseLeave(e);
        if(hot!=""){hot="";Render();}
    }
    protected override void OnMouseUp(MouseEventArgs e){
        base.OnMouseUp(e);
        if(e.Button!=MouseButtons.Left)return;
        string h=Hit(e.Location);
        long ms=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try{
            if(h=="button"&&!stopped)StopAll();
            else if(h=="button"){
                // Only the owner's own mouse resumes: never injected input.
                InputSource src;
                if(GetCurrentInputMessageSource(out src)&&src.origin==1)
                    Write(control,"{\"state\":\"running\",\"by\":\"overlay\",\"changed_ms\":"+ms+"}");
            }else if(h=="pill"&&shown.Count>0){
                expanded=!expanded;
                if(!expanded){picker="";reveal.Stop();}
                else if(!stopped&&Motion){opening=clock.ElapsedMilliseconds;reveal.Start();}
            }
            else if(h.StartsWith("pick:")){
                string k=h.Substring(5);
                if(k!="")picker=picker==k?"":k;
            }else if(h.StartsWith("set:")){
                string[] parts=h.Split(':');
                if(parts.Length==3&&Usable(parts[2])){
                    Agent a=shown.FirstOrDefault(x=>x.key==parts[1]);
                    if(a!=null)WriteColor(a,parts[2]);
                }
            }else if(h.StartsWith("auto:")){
                string k=h.Substring(5);
                Agent a=shown.FirstOrDefault(x=>x.key==k);
                if(a!=null)WriteColor(a,null);
            }
        }catch{}
        Poll();
    }
}
