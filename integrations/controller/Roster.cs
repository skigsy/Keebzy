// Direction A drop list that opens from the Keebzy orb or count chip.
// Lists every agent in ranked order (mouse owner first, then needs-you, Acting, Reading,
// Waiting, Paused) while freezing order on pointer hover so clicking Pause never shifts
// another row under the cursor. Each row has its app logo (opens thread/app), Pause -> Play,
// End (only once paused), and inline expanded Show routes.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class RosterHit {
    internal RectangleF area;
    internal string action,key,client,route,tip;
    internal int agent=-1;
    internal string name;
}
internal sealed class RosterView {
    internal List<AgentRow> agents=new List<AgentRow>();
    internal string expandedKey="";
    internal int scroll;
    internal string hover="";
    internal bool reduced,cooling;
}
internal static class Roster {
    internal const int CardWidth=410,Pad=6,RowHeight=44,DetailTitleH=22,DetailRouteH=26,DetailPad=6,MaxHeight=384;
    internal static int Width {get{return CardWidth+DeskStyle.ShadowX*2;}}
    static int DetailHeight(AgentRow a){
        if(a==null)return 0;
        return (String.IsNullOrEmpty(a.title)?0:DetailTitleH)+a.routes.Count*DetailRouteH+DetailPad;
    }
    static int RowTotalHeight(AgentRow a,string expandedKey){
        return RowHeight+(a.Key==expandedKey?DetailHeight(a):0);
    }
    internal static int ContentHeight(RosterView v){
        if(v.agents.Count==0)return Pad*2+RowHeight;
        int total=Pad*2;
        for(int i=0;i<v.agents.Count;i++)total+=RowTotalHeight(v.agents[i],v.expandedKey)+(i>0?2:0);
        return total;
    }
    internal static int Height(RosterView v){
        int inner=Math.Min(MaxHeight,ContentHeight(v));
        return DeskStyle.ShadowTop+inner+DeskStyle.ShadowBottom;
    }
    static string Hover(RosterView v,string action,string key){return v.hover==action+"|"+key?"hot":"";}
    static string ResumeTip(AgentRow a){
        if(a.source.resume=="open")return "Play \u00b7 opens "+a.source.name+" so you can tell it to continue";
        if(a.question)return "Play \u00b7 "+a.label+" is waiting on your answer, so this opens its thread instead";
        if(a.source.resume=="message")return "Play \u00b7 sends a resume message to "+a.label+"'s thread";
        return "Play \u00b7 clears the pause for "+a.label;
    }
    internal static Bitmap Draw(RosterView v,float scale,List<RosterHit> hits,List<TextTip> tips=null){
        hits.Clear();
        if(tips==null)tips=new List<TextTip>();
        tips.Clear();
        int w=Width,totalContent=ContentHeight(v),innerH=Math.Min(MaxHeight,totalContent),h=DeskStyle.ShadowTop+innerH+DeskStyle.ShadowBottom;
        int maxScroll=Math.Max(0,totalContent-innerH);
        v.scroll=Math.Max(0,Math.Min(v.scroll,maxScroll));
        var image=new Bitmap((int)Math.Ceiling(w*scale),(int)Math.Ceiling(h*scale),PixelFormat.Format32bppPArgb);
        float left=DeskStyle.ShadowX,top=DeskStyle.ShadowTop;
        var card=new RectangleF(left,top,CardWidth,innerH);

        using(var g=Graphics.FromImage(image))
        using(var nameFont=DeskStyle.UiFont(12.5f,FontStyle.Bold))
        using(var subFont=DeskStyle.UiFont(11.5f))
        using(var stateFont=DeskStyle.UiFont(11f,FontStyle.Bold))
        using(var detBold=DeskStyle.UiFont(11.5f,FontStyle.Bold)){
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;

            // Dark frosted-glass container matching Direction A.
            DeskStyle.DrawShadow(g,card,18f,7,4f);
            using(var cardPath=DeskStyle.Shape(card,18f)){
                using(var fill=new SolidBrush(Color.FromArgb(242,24,24,27)))g.FillPath(fill,cardPath);
                using(var inner=DeskStyle.Shape(RectangleF.Inflate(card,-1f,-1f),17f))
                using(var hi=new LinearGradientBrush(new PointF(card.X,card.Y+1f),new PointF(card.X,card.Bottom-1f),
                    Color.FromArgb(18,255,255,255),Color.FromArgb(0,255,255,255)))
                using(var hiPen=new Pen(hi,1f))g.DrawPath(hiPen,inner);
                using(var rim=new Pen(Color.FromArgb(30,255,255,255),1f))g.DrawPath(rim,cardPath);

                // Clip rows to the rounded glass interior.
                var clipSave=g.Save();
                g.SetClip(cardPath,CombineMode.Intersect);
                float y=top+Pad-v.scroll;
                float viewTop=top+2f,viewBot=top+innerH-2f;
                for(int i=0;i<v.agents.Count;i++){
                    var a=v.agents[i];
                    bool exp=a.Key==v.expandedKey;
                    int rh=RowTotalHeight(a,v.expandedKey);
                    if(y+rh>=viewTop&&y<=viewBot){
                        var rowRect=new RectangleF(left+Pad,y,CardWidth-Pad*2,rh);
                        var mainRect=new RectangleF(left+Pad,y,CardWidth-Pad*2,RowHeight);
                        if(exp)DeskStyle.Box(g,rowRect,13f,Color.FromArgb(14,255,255,255),Color.FromArgb(16,255,255,255));
                        else if(Hover(v,"pick",a.Key)!="")DeskStyle.Box(g,mainRect,13f,Color.FromArgb(14,255,255,255),Color.Empty);

                        // Row hit (behind buttons, added first so buttons win hit-test).
                        if(mainRect.Bottom>viewTop&&mainRect.Top<viewBot){
                            var visMain=RectangleF.Intersect(mainRect,new RectangleF(left+Pad,viewTop,CardWidth-Pad*2,viewBot-viewTop));
                            hits.Add(new RosterHit{area=visMain,action="pick",key=a.Key,agent=i,name=a.Accessible});
                        }

                        // App logo button (26x26) on the left: opens thread/app/URL.
                        var logoRect=new RectangleF(mainRect.X+7f,y+(RowHeight-26f)/2f,26f,26f);
                        bool logoHot=Hover(v,"open",a.Key)!="";
                        if(logoHot){
                            using(var lp=DeskStyle.Shape(logoRect,7f))
                            using(var lb=new SolidBrush(Color.FromArgb(26,255,255,255)))g.FillPath(lb,lp);
                        }
                        var art=Delivery.Art(a.source);
                        if(art!=null)g.DrawImage(art,RectangleF.Inflate(logoRect,-2f,-2f));
                        if(logoRect.Bottom>viewTop&&logoRect.Top<viewBot){
                            string openTip=a.source.open!=null?a.source.OpenLabel:a.source.accessible;
                            if(a.source.open!=null)hits.Add(new RosterHit{area=logoRect,action="open",key=a.Key,agent=i,tip=openTip,name=openTip});
                            else tips.Add(new TextTip{area=logoRect,x=logoRect.X,text=openTip});
                        }

                        // Right-side controls: Pause (active) OR End + Play (paused).
                        float right=mainRect.Right-7f;
                        bool paused=a.AllStopped;
                        var primaryBtn=new RectangleF(right-24f,y+(RowHeight-24f)/2f,24f,24f);
                        if(paused){
                            bool playHot=Hover(v,"resume",a.Key)!="";
                            DeskStyle.DrawPlayCircle(g,primaryBtn,playHot&&!v.cooling,v.cooling);
                            if(!v.cooling&&primaryBtn.Bottom>viewTop&&primaryBtn.Top<viewBot)
                                hits.Add(new RosterHit{area=primaryBtn,action="resume",key=a.Key,agent=i,tip=ResumeTip(a),name="Play "+a.label});
                            var endBtn=new RectangleF(primaryBtn.X-28f,y+(RowHeight-24f)/2f,24f,24f);
                            bool endHot=Hover(v,"end",a.Key)!="";
                            DeskStyle.DrawEndCircle(g,endBtn,endHot&&!v.cooling,v.cooling);
                            if(!v.cooling&&endBtn.Bottom>viewTop&&endBtn.Top<viewBot)
                                hits.Add(new RosterHit{area=endBtn,action="end",key=a.Key,agent=i,tip="End task \u00b7 tells "+a.label+" it's over and removes it",name="End "+a.label});
                            right=endBtn.X-6f;
                        }else{
                            bool pauseHot=Hover(v,"pause",a.Key)!="";
                            DeskStyle.DrawPauseCircle(g,primaryBtn,false,pauseHot);
                            if(primaryBtn.Bottom>viewTop&&primaryBtn.Top<viewBot)
                                hits.Add(new RosterHit{area=primaryBtn,action="pause",key=a.Key,agent=i,tip="Pause "+a.label,name="Pause "+a.label});
                            right=primaryBtn.X-6f;
                        }

                        // Colored state text.
                        string stateText=a.DisplayState;
                        float stateW=Math.Max(42f,DeskStyle.TextWidth(g,stateText,stateFont));
                        DeskStyle.Write(g,stateText,stateFont,DeskStyle.StateInk(stateText),new RectangleF(right-stateW,y,stateW,RowHeight));
                        right-=stateW+6f;

                        // Gold needs-you dot if live and needs attention.
                        if(!paused&&(a.review||a.question)){
                            DeskStyle.DrawGlowDot(g,right-4f,y+RowHeight/2f,3f,DeskStyle.Gold);
                            tips.Add(new TextTip{area=new RectangleF(right-10f,y+12f,12f,20f),x=right-10f,text="Needs you"});
                            right-=13f;
                        }

                        // Small vector route glyphs (Chrome / Windows).
                        var surfaces=a.routes.Select(r=>r.surface).Distinct().ToList();
                        for(int s=surfaces.Count-1;s>=0;s--){
                            right-=14f;
                            DeskStyle.DrawSurfaceGlyph(g,surfaces[s],right,y+(RowHeight-12f)/2f,12f,Color.FromArgb(145,152,161));
                            tips.Add(new TextTip{area=new RectangleF(right-1f,y+12f,14f,20f),x=right,text=surfaces[s]});
                            right-=3f;
                        }
                        right-=5f;

                        // Text column: line 1 = alias (source accent), line 2 = action (or last activity when paused).
                        float tx=logoRect.Right+9f;
                        float room=Math.Max(24f,right-tx);
                        Color nameInk=paused?Color.FromArgb(148,150,158):Crew.Mix(a.source.accent,Color.White,0.22f);
                        DeskStyle.Write(g,a.label,nameFont,nameInk,new RectangleF(tx,y+5f,room,17f));
                        string sub=paused?a.was:a.detail;
                        Color subInk=paused?Color.FromArgb(108,108,115):Color.FromArgb(200,200,205);
                        DeskStyle.Write(g,sub,subFont,subInk,new RectangleF(tx,y+22f,room,17f));
                        if(mainRect.Bottom>viewTop&&mainRect.Top<viewBot){
                            string tipText=!String.IsNullOrEmpty(a.title)?a.title+" \u2014 "+sub:sub;
                            if(!DeskStyle.Fits(g,sub,subFont,room)||!String.IsNullOrEmpty(a.title))
                                tips.Add(new TextTip{area=new RectangleF(tx,y+4f,room,RowHeight-8f),x=tx,text=tipText});
                        }

                        // Expanded inline detail: task title + clickable Show route lines.
                        if(exp){
                            float dy=y+RowHeight;
                            float dx=mainRect.X+42f,dw=mainRect.Right-dx-8f;
                            if(!String.IsNullOrEmpty(a.title)){
                                DeskStyle.Write(g,a.title,subFont,Color.FromArgb(212,212,216),new RectangleF(dx+6f,dy,dw-12f,DetailTitleH));
                                if(!DeskStyle.Fits(g,a.title,subFont,dw-12f)&&dy+DetailTitleH>viewTop&&dy<viewBot)
                                    tips.Add(new TextTip{area=new RectangleF(dx,dy,dw,DetailTitleH),x=dx+6f,text=a.title});
                                dy+=DetailTitleH;
                            }
                            foreach(var r in a.routes){
                                var rRect=new RectangleF(dx,dy,dw,DetailRouteH-2f);
                                bool rHot=!r.stopped&&Hover(v,"show",r.client)!="";
                                if(rHot)DeskStyle.Box(g,rRect,8f,Color.FromArgb(18,255,255,255),Color.Empty);
                                Color glyphCol=r.stopped?Color.FromArgb(95,98,105):Color.FromArgb(161,161,168);
                                DeskStyle.DrawSurfaceGlyph(g,r.surface,rRect.X+7f,rRect.Y+(rRect.Height-12f)/2f,12f,glyphCol);
                                float sx=rRect.X+25f;
                                float surfW=DeskStyle.TextWidth(g,r.surface,detBold);
                                Color surfInk=r.stopped?Color.FromArgb(108,108,115):Color.FromArgb(230,230,234);
                                DeskStyle.Write(g,r.surface,detBold,surfInk,new RectangleF(sx,rRect.Y,surfW,rRect.Height));
                                string rText=" \u00b7 "+(r.stopped?"Paused":r.activity);
                                float rRoom=Math.Max(12f,rRect.Right-6f-(sx+surfW));
                                Color rInk=r.stopped?Color.FromArgb(108,108,115):Color.FromArgb(185,185,191);
                                DeskStyle.Write(g,rText,subFont,rInk,new RectangleF(sx+surfW,rRect.Y,rRoom,rRect.Height));
                                if(!r.stopped&&rRect.Bottom>viewTop&&rRect.Top<viewBot){
                                    string st=r.surface=="Chrome"?"Show this tab":"Show this window";
                                    hits.Add(new RosterHit{area=rRect,action="show",key=r.client,client=r.client,route=r.route,agent=i,tip=st,name="Show "+a.label+" "+r.surface});
                                }
                                dy+=DetailRouteH;
                            }
                        }
                    }
                    y+=rh+2;
                }
                // Soft bottom fade when more content lies below the scroll fold.
                if(v.scroll<maxScroll-2){
                    var fadeRect=new RectangleF(left+1f,top+innerH-28f,CardWidth-2f,27f);
                    using(var fade=new LinearGradientBrush(new PointF(fadeRect.X,fadeRect.Y),new PointF(fadeRect.X,fadeRect.Bottom),
                        Color.FromArgb(0,24,24,27),Color.FromArgb(245,24,24,27)))
                        g.FillRectangle(fade,fadeRect);
                }
                g.Restore(clipSave);
            }
        }
        return image;
    }
}
// Layered, interactive and never activated. Hit regions come from the last paint only.
internal sealed class RosterWindow : Form {
    const int Layered=0x80000,NoActivate=0x08000000,ToolWindow=0x80;
    internal event Action<RosterHit,bool> Chosen;
    internal event Action<string> Hovered;
    internal event Action<bool> PointerInside;
    internal event Action<int> Wheel;
    internal readonly List<RosterHit> hits=new List<RosterHit>();
    internal float ScaleFactor=1f;
    string hover="";
    bool insideList;
    [StructLayout(LayoutKind.Sequential,Pack=1)] struct Blend {public byte op,flags,alpha,format;}
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr w,IntPtr dst,ref Point loc,ref Size size,IntPtr src,ref Point zero,int key,ref Blend blend,int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int z,uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h,uint affinity);
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {get{var cp=base.CreateParams;cp.ExStyle|=Layered|ToolWindow|NoActivate;return cp;}}
    internal RosterWindow(){
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        Text="Keebzy roster";AccessibleName="Keebzy roster";AccessibleRole=AccessibleRole.List;
    }
    bool hidden;
    internal void Private(bool hide){hidden=hide;if(IsHandleCreated)SetWindowDisplayAffinity(Handle,hide?0x11u:0u);}
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);if(hidden)SetWindowDisplayAffinity(Handle,0x11u);}
    internal RosterHit At(Point client){
        float x=client.X/ScaleFactor,y=client.Y/ScaleFactor;
        for(int i=hits.Count-1;i>=0;i--)if(hits[i].area.Contains(x,y))return hits[i];
        return null;
    }
    internal static string Id(RosterHit h){return h==null?"":h.action+"|"+(h.key??"");}
    protected override void WndProc(ref Message m){
        if(m.Msg==0x10){m.Result=IntPtr.Zero;return;}
        if(m.Msg==0x21){m.Result=(IntPtr)3;return;}
        if(m.Msg==0x84){
            var p=PointToClient(Cursor.Position);
            float x=p.X/ScaleFactor,y=p.Y/ScaleFactor;
            bool inside=x>=DeskStyle.ShadowX&&x<DeskStyle.ShadowX+Roster.CardWidth&&y>=DeskStyle.ShadowTop&&y<Height/ScaleFactor-DeskStyle.ShadowBottom;
            if(!inside){m.Result=(IntPtr)(-1);return;}
        }
        base.WndProc(ref m);
    }
    protected override void OnMouseMove(MouseEventArgs e){
        if(!insideList){insideList=true;if(PointerInside!=null)PointerInside(true);}
        string next=Id(At(e.Location));
        if(next!=hover){hover=next;Cursor=next==""?Cursors.Default:Cursors.Hand;if(Hovered!=null)Hovered(next);}
    }
    protected override void OnMouseLeave(EventArgs e){
        if(insideList){insideList=false;if(PointerInside!=null)PointerInside(false);}
        if(hover!=""){hover="";if(Hovered!=null)Hovered("");}
    }
    protected override void OnMouseUp(MouseEventArgs e){
        if(e.Button!=MouseButtons.Left||Chosen==null)return;
        var hit=At(e.Location);
        if(hit!=null)Chosen(hit,OwnerInput.Owner());
    }
    protected override void OnMouseWheel(MouseEventArgs e){if(Wheel!=null)Wheel(e.Delta>0?-44:44);}
    internal void PaintAt(Bitmap bmp,Point loc){
        IntPtr screen=GetDC(IntPtr.Zero),mem=CreateCompatibleDC(screen);
        IntPtr hb=bmp.GetHbitmap(Color.FromArgb(0)),old=SelectObject(mem,hb);
        var zero=Point.Empty;Size size=bmp.Size;
        var blend=new Blend{alpha=255,format=1};
        try{
            if(!UpdateLayeredWindow(Handle,screen,ref loc,ref size,mem,ref zero,0,ref blend,2)){Hide();return;}
            if(!Visible)Show();
            SetWindowPos(Handle,new IntPtr(-1),loc.X,loc.Y,size.Width,size.Height,0x10);
        }finally{SelectObject(mem,old);DeleteObject(hb);DeleteDC(mem);ReleaseDC(IntPtr.Zero,screen);}
    }
}
// Hover tip over the pill and drop list: layered, click-through, never activated.
internal sealed class TipWindow : Form {
    const int Layered=0x80000,NoActivate=0x08000000,ToolWindow=0x80,Transparent=0x20,OnTop=0x8;
    [StructLayout(LayoutKind.Sequential,Pack=1)] struct Blend {public byte op,flags,alpha,format;}
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr w,IntPtr dst,ref Point loc,ref Size size,IntPtr src,ref Point zero,int key,ref Blend blend,int flags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int z,uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h,uint affinity);
    readonly System.Windows.Forms.Timer fade=new System.Windows.Forms.Timer{Interval=16};
    Bitmap image;
    Point at;
    int alpha;
    internal string Showing="";
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {get{var cp=base.CreateParams;cp.ExStyle|=Layered|ToolWindow|NoActivate|Transparent|OnTop;return cp;}}
    internal TipWindow(){
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        Text="Keebzy tip";AccessibleRole=AccessibleRole.ToolTip;
        fade.Tick+=(o,e)=>{alpha=Math.Min(255,alpha+54);Blit();if(alpha>=255)fade.Stop();};
    }
    bool hidden;
    internal void Private(bool hide){hidden=hide;if(IsHandleCreated)SetWindowDisplayAffinity(Handle,hide?0x11u:0u);}
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);if(hidden)SetWindowDisplayAffinity(Handle,0x11u);}
    protected override void WndProc(ref Message m){
        if(m.Msg==0x10){m.Result=IntPtr.Zero;return;}
        if(m.Msg==0x21){m.Result=(IntPtr)3;return;}
        if(m.Msg==0x84){m.Result=(IntPtr)(-1);return;}
        base.WndProc(ref m);
    }
    internal void Present(string key,string text,Bitmap bmp,Point loc,bool reduced){
        if(image!=null)image.Dispose();
        image=bmp;at=loc;Showing=key;AccessibleName=text;
        alpha=reduced?255:39;
        Blit();
        if(alpha<255)fade.Start();else fade.Stop();
    }
    internal void Dismiss(){
        fade.Stop();Showing="";
        if(Visible)Hide();
        if(image!=null){image.Dispose();image=null;}
    }
    internal void Raise(){if(Visible)SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,0x13);}
    void Blit(){
        if(image==null)return;
        IntPtr screen=GetDC(IntPtr.Zero),mem=CreateCompatibleDC(screen);
        IntPtr hb=image.GetHbitmap(Color.FromArgb(0)),old=SelectObject(mem,hb);
        var zero=Point.Empty;Size size=image.Size;var loc=at;
        var blend=new Blend{alpha=(byte)alpha,format=1};
        try{
            if(!UpdateLayeredWindow(Handle,screen,ref loc,ref size,mem,ref zero,0,ref blend,2)){Dismiss();return;}
            if(!Visible)Show();
            SetWindowPos(Handle,new IntPtr(-1),loc.X,loc.Y,size.Width,size.Height,0x10);
        }finally{SelectObject(mem,old);DeleteObject(hb);DeleteDC(mem);ReleaseDC(IntPtr.Zero,screen);}
    }
    protected override void Dispose(bool disposing){
        if(disposing){fade.Dispose();if(image!=null){image.Dispose();image=null;}}
        base.Dispose(disposing);
    }
}
