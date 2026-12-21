// Freeze ranked rows on hover. Every action carries its stable agent key.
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
    internal string choice,record;
    internal string name;
}
internal sealed class RosterView {
    internal List<AgentRow> agents=new List<AgentRow>();
    internal string expandedKey="",picker="";
    internal int scroll,maxHeight=Roster.MaxHeight;
    internal float pulse;
    internal bool minimal;
    internal string hover="";
    internal bool reduced,cooling;
}
internal static class Roster {
    internal const int CardWidth=DeskStyle.PillWidth,Pad=6,Header=44,PaletteHeight=42,RowHeight=56,DetailTitleH=22,DetailRouteH=26,DetailPad=6,MaxHeight=384;
    internal static int Width {get{return CardWidth+DeskStyle.ShadowX*2;}}
    static int DetailHeight(AgentRow a){
        if(a==null)return 0;
        return 54+(a.source.open!=null||a.AllStopped?32:0)+(String.IsNullOrEmpty(a.title)?0:DetailTitleH)+a.routes.Count*DetailRouteH+DetailPad;
    }
    static int RowTotalHeight(AgentRow a,RosterView v){
        return RowHeight+(a.Key==v.expandedKey?DetailHeight(a):a.Key==v.picker?PaletteHeight:0);
    }
    internal static int ContentHeight(RosterView v){
        return Header+Pad+v.agents.Sum(a=>RowTotalHeight(a,v)+2);
    }
    internal static void Replace(RosterView v,List<AgentRow> next){
        // Preserve the first visible agent and its within-row offset while
        // arrivals, departures and route transfers change the ranked order.
        if(v.scroll>0){
            int old=0;
            foreach(var a in v.agents){
                int h=RowTotalHeight(a,v)+2;
                if(old+h>v.scroll){
                    int index=next.FindIndex(row=>row.Key==a.Key);
                    if(index>=0)v.scroll+=next.Take(index).Sum(row=>RowTotalHeight(row,v)+2)-old;
                    break;
                }
                old+=h;
            }
        }
        v.agents=next;
    }
    internal static void Reveal(RosterView v,string key){
        int y=0;
        foreach(var a in v.agents){
            int h=RowTotalHeight(a,v)+2;
            if(a.Key==key){
                v.scroll=Math.Min(y,Math.Max(v.scroll,y+h+Header+Pad-v.maxHeight));
                return;
            }
            y+=h;
        }
    }
    static void Palette(Graphics g,AgentRow a,float x,float y,Font font,List<RosterHit> hits){
        var pref=a.ColorPreference;
        for(int i=0;i<=Crew.Palette.Length;i++){
            bool auto=i==Crew.Palette.Length;
            string color=auto?null:Crew.Palette[i];
            var area=new RectangleF(x+32*i,y,auto?56:30,30);
            bool selected=pref.chosen==color;
            if(auto){
                DeskStyle.Box(g,RectangleF.Inflate(area,0,-2),13,DeskStyle.Raised,selected?DeskStyle.Gold:DeskStyle.RaisedEdge);
                DeskStyle.Write(g,"Auto",font,selected?DeskStyle.Gold:DeskStyle.Text,area,true);
            }else{
                using(var fill=new SolidBrush(Crew.Colors[i]))g.FillEllipse(fill,area.X+5,y+5,20,20);
                if(selected)using(var check=new Pen(Crew.Ink,2f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round})
                    g.DrawLines(check,new[]{new PointF(area.X+10,y+15),new PointF(area.X+14,y+19),new PointF(area.X+20,y+11)});
            }
            string label=(color??"Auto")+(selected?" (selected)":"");
            hits.Add(new RosterHit{area=area,action="color",key=a.Key,choice=color,record=pref.path,tip=label,name=label});
        }
    }
    internal static int Height(RosterView v){
        int inner=Math.Min(v.maxHeight,ContentHeight(v));
        return DeskStyle.ShadowTop+inner+DeskStyle.ShadowBottom;
    }
    static string Hover(RosterView v,string action,string key){return v.hover==action+"|"+key?"hot":"";}
    static string ResumeTip(AgentRow a){
        if(a.source.resume=="open")return "Resume \u00b7 opens "+a.source.name+" so you can tell it to continue";
        if(a.question)return "Resume \u00b7 "+a.label+" is waiting on your answer, so this opens its thread instead";
        if(a.source.resume=="message")return "Resume \u00b7 sends a resume message to "+a.label+"'s thread";
        return "Resume \u00b7 clears the pause for "+a.label;
    }
    internal static Bitmap Draw(RosterView v,float scale,List<RosterHit> hits,List<TextTip> tips=null){
        hits.Clear();
        if(tips==null)tips=new List<TextTip>();
        tips.Clear();
        int w=Width,totalContent=ContentHeight(v),innerH=Math.Min(v.maxHeight,totalContent),h=DeskStyle.ShadowTop+innerH+DeskStyle.ShadowBottom;
        int maxScroll=Math.Max(0,totalContent-innerH);
        v.scroll=Math.Max(0,Math.Min(v.scroll,maxScroll));
        var image=new Bitmap((int)Math.Ceiling(w*scale),(int)Math.Ceiling(h*scale),PixelFormat.Format32bppPArgb);
        float left=DeskStyle.ShadowX,top=DeskStyle.ShadowTop;
        var card=new RectangleF(left,top,CardWidth,innerH);

        using(var g=Graphics.FromImage(image))
        using(var nameFont=DeskStyle.UiFont(13.5f,FontStyle.Bold))
        using(var subFont=DeskStyle.UiFont(12.5f))
        using(var stateFont=DeskStyle.UiFont(11f,FontStyle.Bold))
        using(var detBold=DeskStyle.UiFont(11.5f,FontStyle.Bold)){
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;

            DeskStyle.DrawShadow(g,card,18f,7,4f);
            DeskStyle.DrawCard(g,card,18f);
            using(var cardPath=DeskStyle.Shape(card,18f)){
                DeskStyle.Write(g,"Activity",nameFont,DeskStyle.Text,new RectangleF(left+17,top,176,Header));
                var close=new RectangleF(card.Right-68,top+6,54,31);
                DeskStyle.Write(g,"Close",detBold,DeskStyle.Muted,close,true);
                using(var line=new Pen(DeskStyle.Line))g.DrawLine(line,left+12,top+Header-1,card.Right-12,top+Header-1);
                float y=top+Header-v.scroll;
                float viewTop=top+Header,viewBot=top+innerH-4;
                var clipSave=g.Save();
                var viewport=new RectangleF(left,viewTop,CardWidth,viewBot-viewTop);
                g.SetClip(cardPath,CombineMode.Intersect);
                g.SetClip(viewport,CombineMode.Intersect);
                for(int i=0;i<v.agents.Count;i++){
                    var a=v.agents[i];
                    bool exp=a.Key==v.expandedKey;
                    bool picker=a.Key==v.picker;
                    int rh=RowTotalHeight(a,v);
                    if(y+rh>=viewTop&&y<=viewBot){
                        var rowRect=new RectangleF(left+Pad,y,CardWidth-Pad*2,rh);
                        var mainRect=new RectangleF(left+Pad,y,CardWidth-Pad*2,RowHeight);
                        if(exp||picker)DeskStyle.Box(g,rowRect,13f,Color.FromArgb(14+(int)(36*v.pulse),a.Ink),Color.FromArgb(68+(int)(102*v.pulse),a.Ink));
                        else if(Hover(v,"pick",a.Key)!="")DeskStyle.Box(g,mainRect,13f,Color.FromArgb(14,255,255,255),Color.Empty);

                        // Row hit (behind buttons, added first so buttons win hit-test).
                        if(mainRect.Bottom>viewTop&&mainRect.Top<viewBot){
                            var visMain=RectangleF.Intersect(mainRect,new RectangleF(left+Pad,viewTop,CardWidth-Pad*2,viewBot-viewTop));
                            hits.Add(new RosterHit{area=visMain,action="pick",key=a.Key,name=a.Accessible});
                        }

                        var dot=new RectangleF(mainRect.X+6,y+9,38,38);
                        Drift.Face(g,dot.X+19,y+28,34,a.Ink,a.Expression,a.Badge(v.minimal),a.Key.GetHashCode(),0,true);
                        if(a.reviewId!=null)hits.Add(new RosterHit{area=dot,action="review",choice=a.reviewId,key=a.Key,tip="Review request",name="Review "+a.label});
                        var tint=new RectangleF(mainRect.Right-66,y+14,27,27);
                        DeskStyle.DrawGlowDot(g,tint.X+14,tint.Y+14,6f,a.Ink);
                        hits.Add(new RosterHit{area=tint,action="palette",key=a.Key,tip="Change color",name="Color for "+a.label});
                        bool paused=a.AllStopped;
                        float right=mainRect.Right-8;
                        var button=new RectangleF(right-26,y+15,26,26);
                        string action=paused?"resume":"pause";
                        bool hot=Hover(v,action,a.Key)!="";
                        if(paused)DeskStyle.DrawPlayCircle(g,button,hot&&!v.cooling,v.cooling);
                        else DeskStyle.DrawPauseCircle(g,button,false,hot);
                        if(!paused||!v.cooling)
                            hits.Add(new RosterHit{area=button,action=action,key=a.Key,tip=paused?ResumeTip(a):"Pause "+a.label,name=(paused?"Resume ":"Pause ")+a.label});
                        right=tint.Left-5;
                        string surface=DeskStyle.Surfaces(a).Replace("Windows","Desktop");
                        float sw=DeskStyle.TextWidth(g,surface,detBold);
                        DeskStyle.Write(g,surface,detBold,DeskStyle.Muted,new RectangleF(right-sw,y+5,sw,19));
                        float tx=dot.Right+7,room=right-tx;
                        DeskStyle.Write(g,a.label,nameFont,DeskStyle.Text,new RectangleF(tx,y+4,Math.Max(20,room-sw-5),20));
                        string sub=paused?"Paused · "+a.was:a.detail;
                        if(!paused&&a.routes.Any(r=>r.stopped))sub+=" · Route paused";
                        Color subInk=paused?DeskStyle.Coral:a.review||a.question?DeskStyle.Gold:DeskStyle.Muted;
                        DeskStyle.Write(g,sub,subFont,subInk,new RectangleF(tx,y+24,room,20));
                        if(!DeskStyle.Fits(g,sub,subFont,room)||!String.IsNullOrEmpty(a.title))
                            tips.Add(new TextTip{area=new RectangleF(tx,y+4,room,RowHeight-8),x=tx,text=String.IsNullOrEmpty(a.title)?sub:a.title+" · "+sub});
                        if(picker)Palette(g,a,mainRect.X+10,y+RowHeight+5,detBold,hits);
                        if(!exp&&!picker&&i<v.agents.Count-1)
                            using(var line=new Pen(DeskStyle.Line))g.DrawLine(line,tx,y+rh,mainRect.Right-8,y+rh);
                        // Expanded inline detail: task title + clickable Show route lines.
                        if(exp){
                            float dy=y+RowHeight;
                            float dx=mainRect.X+10,dw=mainRect.Right-dx-8f;
                            DeskStyle.Write(g,"Mode  \u00b7  "+a.mode+"  \u00b7  "+a.modeSource,detBold,DeskStyle.Muted,new RectangleF(dx,dy,dw,19));
                            dy+=20;
                            float mx=dx;
                            foreach(var mode in new[]{"passenger","copilot","autopilot","default"}){
                                string title=mode=="default"?"Use default":char.ToUpperInvariant(mode[0])+mode.Substring(1);
                                float mw=mode=="default"?93:80;
                                var cell=new RectangleF(mx,dy,mw,26);
                                bool active=mode==a.mode&&a.modeSource=="session";
                                DeskStyle.DrawDarkButton(g,cell,11,false,false,active?DeskStyle.Gold:(Color?)null);
                                DeskStyle.Write(g,title,detBold,active?DeskStyle.Gold:DeskStyle.Text,cell,true);
                                hits.Add(new RosterHit{area=cell,action="mode",key=a.Key,choice=mode,name=title+" for "+a.label});
                                mx+=mw+4;
                            }
                            dy+=34;
                            if(a.source.open!=null||paused){
                                if(a.source.open!=null){
                                    var open=new RectangleF(dx,dy,145,26);
                                    DeskStyle.DrawDarkButton(g,open,13,Hover(v,"open",a.Key)!="");
                                    DeskStyle.Write(g,a.source.open.kind=="thread"?"Open thread":"Open app",detBold,DeskStyle.GoldTop,open,true);
                                    hits.Add(new RosterHit{area=open,action="open",key=a.Key,tip=a.source.OpenLabel,name=a.source.OpenLabel});
                                }
                                if(paused){
                                    var end=new RectangleF(dx+dw-84,dy,84,26);
                                    DeskStyle.DrawDarkButton(g,end,13,Hover(v,"end",a.Key)!="");
                                    DeskStyle.Write(g,"End task",detBold,DeskStyle.Coral,end,true);
                                    if(!v.cooling)hits.Add(new RosterHit{area=end,action="end",key=a.Key,tip="End task and remove "+a.label,name="End "+a.label});
                                }
                                dy+=32;
                            }
                            if(!String.IsNullOrEmpty(a.title)){
                                DeskStyle.Write(g,a.title,subFont,Color.FromArgb(212,212,216),new RectangleF(dx+6f,dy,dw-12f,DetailTitleH));
                                if(!DeskStyle.Fits(g,a.title,subFont,dw-12f)&&dy+DetailTitleH>viewTop&&dy<viewBot)
                                    tips.Add(new TextTip{area=new RectangleF(dx,dy,dw,DetailTitleH),x=dx+6f,text=a.title});
                                dy+=DetailTitleH;
                            }
                            foreach(var r in a.routes){
                                var rRect=new RectangleF(dx,dy,dw,DetailRouteH-2f);
                                bool rHot=!r.stopped&&Hover(v,"show",a.Key)!="";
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
                                    hits.Add(new RosterHit{area=rRect,action="show",key=a.Key,client=r.client,route=r.route,tip=st,name="Show "+a.label+" "+r.surface});
                                }
                                dy+=DetailRouteH;
                            }
                        }
                    }
                    y+=rh+2;
                }
                // Keep off-screen and partly hidden controls out of hit testing.
                hits.RemoveAll(hit=>hit.action!="pick"&&!viewport.Contains(hit.area));
                tips.RemoveAll(tip=>!viewport.Contains(tip.area));
                if(maxScroll>0){
                    float track=viewport.Height-16;
                    float thumb=Math.Max(12,track*viewport.Height/(viewport.Height+maxScroll));
                    DeskStyle.Box(g,new RectangleF(card.Right-6,viewTop+8+(track-thumb)*v.scroll/maxScroll,3,thumb),1.5f,DeskStyle.Faint,Color.Empty);
                }
                g.Restore(clipSave);
                hits.Add(new RosterHit{area=close,action="close",name="Close activity"});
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
    internal bool review;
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
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);PresenceWindow.MarkOwner(Handle);if(hidden)SetWindowDisplayAffinity(Handle,0x11u);}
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
            bool inside=review||x>=DeskStyle.ShadowX&&x<DeskStyle.ShadowX+Roster.CardWidth&&y>=DeskStyle.ShadowTop&&y<Height/ScaleFactor-DeskStyle.ShadowBottom;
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
    RosterHit pressed;
    protected override void OnMouseDown(MouseEventArgs e){
        pressed=e.Button==MouseButtons.Left?At(e.Location):null;
    }
    protected override void OnMouseUp(MouseEventArgs e){
        if(e.Button!=MouseButtons.Left||Chosen==null)return;
        var hit=At(e.Location);
        var down=pressed;pressed=null;
        if(hit!=null&&down!=null&&hit.action==down.action&&hit.key==down.key&&hit.client==down.client&&
            hit.route==down.route&&hit.choice==down.choice&&hit.record==down.record)Chosen(hit,OwnerInput.Owner());
    }
    protected override void OnMouseWheel(MouseEventArgs e){if(Wheel!=null)Wheel(e.Delta>0?-44:44);}
    internal void PaintAt(Bitmap bmp,Point loc,byte alpha){
        IntPtr screen=GetDC(IntPtr.Zero),mem=CreateCompatibleDC(screen);
        IntPtr hb=bmp.GetHbitmap(Color.FromArgb(0)),old=SelectObject(mem,hb);
        var zero=Point.Empty;Size size=bmp.Size;
        var blend=new Blend{alpha=alpha,format=1};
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
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);PresenceWindow.MarkOwner(Handle);if(hidden)SetWindowDisplayAffinity(Handle,0x11u);}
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
