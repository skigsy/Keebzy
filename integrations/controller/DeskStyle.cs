// Presentation only. ControlDesk owns all actions and permission decisions.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

internal static class DeskStyle {
    internal static readonly Color Ink=Color.FromArgb(24,18,8), Surface=Color.FromArgb(16,20,32),
        SurfaceTop=Color.FromArgb(31,36,52), SurfaceBottom=Color.FromArgb(11,15,25),
        BarTop=Color.FromArgb(31,35,50), BarBottom=Color.FromArgb(12,15,25),
        Line=Color.FromArgb(42,48,63), LineBright=Color.FromArgb(68,77,95),
        Gold=Color.FromArgb(255,210,133), GoldTop=Color.FromArgb(255,225,166), GoldBottom=Color.FromArgb(243,188,94),
        Text=Color.FromArgb(245,247,253), Muted=Color.FromArgb(184,194,214), Faint=Color.FromArgb(151,164,185),
        Coral=Color.FromArgb(255,146,139), Emerald=Color.FromArgb(130,226,193),
        Raised=Color.FromArgb(38,44,59), RaisedEdge=Color.FromArgb(66,74,93), Selected=Color.FromArgb(31,36,51), Footer=Color.FromArgb(12,15,25);
    static readonly Color WarmRimTop=LineBright,WarmRimBottom=Line;
    internal static Font BrandFont(float size,GraphicsUnit unit=GraphicsUnit.Pixel){
        return UiFont(size,FontStyle.Bold,unit);
    }
    internal static Font UiFont(float size,FontStyle style=FontStyle.Regular,GraphicsUnit unit=GraphicsUnit.Pixel){
        return Fonts.Make(size,style==FontStyle.Bold,unit);
    }
    internal static Color Tint(string mode){
        return mode=="Muse"?Sources.Muse.accent:mode=="Blue"?Color.FromArgb(77,150,255):mode=="Teal"?Color.FromArgb(28,196,176):
            mode=="Violet"?Color.FromArgb(148,108,246):Gold;
    }
    internal static GraphicsPath Shape(RectangleF r,float radius){
        float d=Math.Max(1f,Math.Min(radius*2f,Math.Min(r.Width,r.Height)));
        var path=new GraphicsPath();
        path.AddArc(r.X,r.Y,d,d,180,90);path.AddArc(r.Right-d,r.Y,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);path.AddArc(r.X,r.Bottom-d,d,d,90,90);
        path.CloseFigure();return path;
    }
    internal static void Box(Graphics g,RectangleF rect,float radius,Color color,Color border){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=Shape(rect,radius))using(var b=new SolidBrush(color))using(var p=new Pen(border,1f)){
            g.FillPath(b,path);if(border.A!=0)g.DrawPath(p,path);
        }
    }
    internal static void DrawShadow(Graphics g,RectangleF rect,float radius,int layers=6,float yOffset=3f){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        for(int i=layers;i>=1;i--){
            float spread=i*1.25f;
            float t=(float)i/layers;
            int alpha=(int)Math.Round(18f*(1f-t*0.65f)+5f);
            var sr=new RectangleF(rect.X-spread,rect.Y-spread*0.45f+yOffset*(0.45f+0.55f*t),rect.Width+spread*2f,rect.Height+spread*1.45f);
            using(var path=Shape(sr,radius+spread*0.6f))using(var b=new SolidBrush(Color.FromArgb(alpha,3,4,9)))
                g.FillPath(b,path);
        }
    }
    internal static void DrawCapsule(Graphics g,RectangleF rect,float radius,bool warm=true,bool shadow=true){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(shadow)DrawShadow(g,rect,radius);
        using(var path=Shape(rect,radius)){
            using(var fill=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Bottom),BarTop,BarBottom))
                g.FillPath(fill,path);
            // Subtle top inner specular sheen to catch light along the chamfered upper rim.
            var oldClip=g.Clip;
            g.SetClip(path,CombineMode.Intersect);
            using(var sheen=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Y+14f),
                Color.FromArgb(warm?18:14,240,246,252),Color.FromArgb(0,240,246,252)))
                g.FillRectangle(sheen,rect.X,rect.Y,rect.Width,14f);
            using(var inner=Shape(RectangleF.Inflate(rect,-1f,-1f),Math.Max(1f,radius-1f)))
            using(var hi=new LinearGradientBrush(new PointF(rect.X,rect.Y+1f),new PointF(rect.X,rect.Bottom-1f),
                Color.FromArgb(warm?30:24,240,246,252),Color.FromArgb(0,240,246,252)))
            using(var hiPen=new Pen(hi,1f))
                g.DrawPath(hiPen,inner);
            g.Clip=oldClip;
            using(var rim=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Bottom),
                warm?WarmRimTop:LineBright,warm?WarmRimBottom:Line))
            using(var pen=new Pen(rim,1f))
                g.DrawPath(pen,path);
        }
    }
    internal static void DrawCard(Graphics g,RectangleF rect,float radius=9f){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var path=Shape(rect,radius)){
            using(var fill=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Bottom),SurfaceTop,SurfaceBottom))
                g.FillPath(fill,path);
            using(var inner=Shape(RectangleF.Inflate(rect,-1f,-1f),Math.Max(1f,radius-1f)))
            using(var hi=new LinearGradientBrush(new PointF(rect.X,rect.Y+1f),new PointF(rect.X,rect.Y+18f),
                Color.FromArgb(24,255,255,255),Color.FromArgb(0,255,255,255)))
            using(var hiPen=new Pen(hi,1f))
                g.DrawPath(hiPen,inner);
            using(var rim=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Bottom),LineBright,Line))
            using(var pen=new Pen(rim,1f))
                g.DrawPath(pen,path);
        }
    }
    internal static void DrawGoldButton(Graphics g,RectangleF rect,float radius,bool hot=false,bool pressed=false){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Color top=pressed?Color.FromArgb(196,162,92):hot?Color.FromArgb(248,231,184):GoldTop;
        Color bot=pressed?Color.FromArgb(174,140,74):hot?Color.FromArgb(222,190,122):GoldBottom;
        using(var path=Shape(rect,radius)){
            using(var fill=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Bottom),top,bot))
                g.FillPath(fill,path);
            using(var inner=Shape(RectangleF.Inflate(rect,-1f,-1f),Math.Max(1f,radius-1f)))
            using(var hi=new LinearGradientBrush(new PointF(rect.X,rect.Y+1f),new PointF(rect.X,rect.Bottom-1f),
                Color.FromArgb(pressed?35:95,255,252,240),Color.FromArgb(0,255,252,240)))
            using(var p=new Pen(hi,1f))
                g.DrawPath(p,inner);
            using(var rim=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Bottom),
                Color.FromArgb(245,228,185),Color.FromArgb(166,134,70)))
            using(var p=new Pen(rim,1f))
                g.DrawPath(p,path);
        }
    }
    internal static void DrawDarkButton(Graphics g,RectangleF rect,float radius,bool hot=false,bool pressed=false,Color? accentBorder=null){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Color top=pressed?Color.FromArgb(22,27,34):hot?Color.FromArgb(41,48,58):Raised;
        Color bot=pressed?Color.FromArgb(17,21,27):hot?Color.FromArgb(33,40,48):Selected;
        using(var path=Shape(rect,radius)){
            using(var fill=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Bottom),top,bot))
                g.FillPath(fill,path);
            using(var inner=Shape(RectangleF.Inflate(rect,-1f,-1f),Math.Max(1f,radius-1f)))
            using(var hi=new LinearGradientBrush(new PointF(rect.X,rect.Y+1f),new PointF(rect.X,rect.Bottom-1f),
                Color.FromArgb(hot?36:22,255,255,255),Color.FromArgb(0,255,255,255)))
            using(var p=new Pen(hi,1f))
                g.DrawPath(p,inner);
            Color edgeTop=accentBorder.HasValue?Color.FromArgb(195,accentBorder.Value):hot?Gold:RaisedEdge;
            Color edgeBot=accentBorder.HasValue?Color.FromArgb(115,accentBorder.Value):hot?Color.FromArgb(120,Gold):LineBright;
            using(var rim=new LinearGradientBrush(new PointF(rect.X,rect.Y),new PointF(rect.X,rect.Bottom),edgeTop,edgeBot))
            using(var p=new Pen(rim,1f))
                g.DrawPath(p,path);
        }
    }
    internal static void DrawDivider(Graphics g,float x,float top,float bottom){
        using(var brush=new LinearGradientBrush(new PointF(x,top),new PointF(x,bottom),Color.FromArgb(0,255,255,255),Color.FromArgb(0,255,255,255))){
            var cb=new ColorBlend{
                Colors=new[]{Color.FromArgb(0,255,255,255),Color.FromArgb(36,255,255,255),Color.FromArgb(0,255,255,255)},
                Positions=new[]{0f,0.5f,1f}
            };
            brush.InterpolationColors=cb;
            using(var p=new Pen(brush,1f))g.DrawLine(p,x,top,x,bottom);
        }
    }
    internal static void DrawGlowDot(Graphics g,float cx,float cy,float r,Color accent){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var halo=new SolidBrush(Color.FromArgb(56,accent)))
            g.FillEllipse(halo,cx-r*1.85f,cy-r*1.85f,r*3.7f,r*3.7f);
        using(var core=new SolidBrush(accent))
            g.FillEllipse(core,cx-r,cy-r,r*2f,r*2f);
    }
    // Width Write needs to show text without an ellipsis: DrawString pads each side.
    internal static float TextWidth(Graphics g,string text,Font font){
        return String.IsNullOrEmpty(text)?0f:(float)Math.Ceiling(MeasureText(g,text,font)+font.Size*0.42f+3f);
    }
    internal static float MeasureText(Graphics g,string text,Font font){
        if(String.IsNullOrEmpty(text))return 0f;
        using(var fmt=new StringFormat(StringFormat.GenericTypographic){FormatFlags=StringFormatFlags.NoWrap|StringFormatFlags.MeasureTrailingSpaces})
            return g.MeasureString(text,font,PointF.Empty,fmt).Width;
    }
    internal static float DrawSurfaceChip(Graphics g,string surface,float x,float y,float height,Font font){
        if(String.IsNullOrEmpty(surface))return 0f;
        float tw=(float)Math.Ceiling(MeasureText(g,surface,font));
        float w=tw+14f;
        var rect=new RectangleF(x,y,w,height);
        using(var path=Shape(rect,5.5f)){
            using(var fill=new SolidBrush(Raised))g.FillPath(fill,path);
            using(var pen=new Pen(RaisedEdge,1f))g.DrawPath(pen,path);
        }
        Write(g,surface,font,Color.FromArgb(209,215,224),new RectangleF(x,y-0.5f,w,height+1f),true);
        return w;
    }
    // Whether Write shows text in this width without an ellipsis.
    internal static bool Fits(Graphics g,string text,Font font,float room){return TextWidth(g,text,font)-4f<=room;}
    // Margin around a hover tip's card, for its shadow. The card's text starts TipInset past its edge.
    internal const float TipPad=8f,TipInset=9f,TipTop=6f;
    internal static readonly Color TipInk=Color.FromArgb(230,237,243);
    // The full text of something drawn short: a small dark card that wraps past 340 pixels.
    internal static Bitmap Tip(string text,float scale,out RectangleF card){
        if(text.Length>280)text=text.Substring(0,279).TrimEnd()+"\u2026";
        using(var font=UiFont(12f))
        using(var fmt=new StringFormat(StringFormat.GenericTypographic)){
            fmt.Trimming=StringTrimming.Word;
            SizeF fit;
            using(var probe=new Bitmap(1,1))using(var m=Graphics.FromImage(probe)){
                m.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                fit=m.MeasureString(text,font,340,fmt);
            }
            float w=(float)Math.Ceiling(fit.Width)+TipInset*2f+1f,h=(float)Math.Ceiling(fit.Height)+TipTop*2f;
            card=new RectangleF(TipPad,TipPad-2f,w,h);
            var image=new Bitmap((int)Math.Ceiling((w+TipPad*2f)*scale),(int)Math.Ceiling((h+TipPad*2f)*scale),PixelFormat.Format32bppPArgb);
            using(var g=Graphics.FromImage(image)){
                g.ScaleTransform(scale,scale);
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                DrawShadow(g,card,7f,4,2f);
                Box(g,card,7f,SurfaceTop,LineBright);
                using(var ink=new SolidBrush(TipInk))
                    g.DrawString(text,font,ink,new RectangleF(card.X+TipInset,card.Y+TipTop,w-TipInset*2f+1f,h-TipTop*2f+2f),fmt);
            }
            return image;
        }
    }
    internal static void Write(Graphics g,string label,Font font,Color color,RectangleF area,bool center=false){
        using(var fmt=new StringFormat{Alignment=center?StringAlignment.Center:StringAlignment.Near,
            LineAlignment=StringAlignment.Center,FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter})
        using(var b=new SolidBrush(color))g.DrawString(label,font,b,area,fmt);
    }
    static void Logo(Graphics g,float x,float y,float size){
        if(Presence.robot!=null)g.DrawImage(Presence.robot,x,y,size,size);
    }

    internal const int ShadowX=10,ShadowTop=6,ShadowBottom=12;
    internal const int PillTop=ShadowTop,PillHeight=48;
    internal const int PillWidth=344,AskPillWidth=546;
    internal const int BarWidth=PillWidth+ShadowX*2;
    internal const int PassiveWidth=320+ShadowX*2;
    internal static int CapsuleHeight(int rows){return PillHeight;}
    internal static int BarHeight(int rows){return PillTop+PillHeight+ShadowBottom;}
    internal static int ButtonTop(int totalHeight){return ShadowTop+5;}
    internal static float BarScale(float dpi,int width,bool asking=false){return Math.Min(dpi,width/(float)((asking?AskPillWidth+ShadowX*2:BarWidth)+20));}
    internal static Size BarSize(float scale,bool passive=false,int rows=1){
        int w=passive?PassiveWidth:BarWidth;
        int h=passive?48+ShadowTop+ShadowBottom:BarHeight(1);
        return new Size((int)Math.Ceiling(w*scale),(int)Math.Ceiling(h*scale));
    }
    internal static Point BarPosition(Point cursor,Rectangle area,Size size,Point? anchor){
        // Keep a visible overlay anchored at top-center unless explicitly placed low.
        bool low=anchor.HasValue&&area.Contains(anchor.Value)&&anchor.Value.Y>area.Top+area.Height/2;
        return new Point(area.Left+(area.Width-size.Width)/2,low?area.Bottom-size.Height-10+ShadowBottom:area.Top+10-ShadowTop);
    }

    internal static void SplitFeed(string action,out string title,out string detail){
        int split=action==null?-1:action.IndexOf("   /   ",StringComparison.Ordinal);
        title=split<0?"Activity":action.Substring(0,split).Trim();
        detail=split<0?(action??"").Trim():action.Substring(split+7).Trim();
        if(detail.Length>0){
            detail=detail.Replace('_',' ');
            detail=char.ToUpperInvariant(detail[0])+detail.Substring(1);
        }
    }
    internal static int MeasurePassiveLogicalWidth(string action,out int hideLeft,out int hideRight){
        string title,detail;SplitFeed(action,out title,out detail);
        using(var probe=new Bitmap(1,1))using(var g=Graphics.FromImage(probe))
        using(var brand=UiFont(12.5f,FontStyle.Bold))using(var body=UiFont(12.5f)){
            float titleW=(float)Math.Ceiling(MeasureText(g,title,brand));
            float detailW=(float)Math.Ceiling(MeasureText(g,detail,body));
            // Orb(10..30) + gap(10) + dot(8) + gap(8) + title + gap(8) + detail + gap(12) + close(26)
            int cap=(int)Math.Ceiling(38+16+titleW+10+detailW+38);
            cap=Math.Max(220,Math.Min(420,cap));
            hideLeft=ShadowX+cap-30;
            hideRight=ShadowX+cap-6;
            return cap+ShadowX*2;
        }
    }
    // Display-only renderers without a desk still describe a single Muse session.
    internal static Bitmap Bar(string action,float scale,string mode,bool passive,bool workstation=false){
        var source=workstation?Sources.Muse:Sources.Get("agent");
        if(!passive)return Bar(new List<SessionRow>{new SessionRow{source=source,label=source.name,
            surface="Windows",activity=action,active=action!="Waiting"}},0,scale);
        int hideL,hideR;
        int totalW=MeasurePassiveLogicalWidth(action,out hideL,out hideR);
        int capW=totalW-ShadowX*2,capH=38;
        int totalH=capH+ShadowTop+ShadowBottom;
        var image=new Bitmap((int)Math.Ceiling(totalW*scale),(int)Math.Ceiling(totalH*scale),PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(image))
        using(var brand=UiFont(12.5f,FontStyle.Bold))
        using(var body=UiFont(12.5f)){
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            DrawCapsule(g,new RectangleF(ShadowX,ShadowTop,capW,capH),capH/2f,warm:true,shadow:true);
            var orb=Presence.orbIdle??Presence.robot;
            if(orb!=null)g.DrawImage(orb,ShadowX+10,ShadowTop+(capH-20)/2f,20,20);
            string title,detail;SplitFeed(action,out title,out detail);
            Color accent=title=="MeshCentral"?Coral:Tint(mode);
            DrawGlowDot(g,ShadowX+40,ShadowTop+capH/2f,3.1f,accent);
            float titleW=(float)Math.Ceiling(MeasureText(g,title,brand))+4f;
            Write(g,title,brand,accent,new RectangleF(ShadowX+49,ShadowTop-0.5f,titleW+4,capH));
            float detailX=ShadowX+49+titleW+4;
            Write(g,detail,body,Color.FromArgb(222,222,228),new RectangleF(detailX,ShadowTop-0.5f,Math.Max(20,hideL-detailX-4),capH));
            float cx=(hideL+hideR)/2f,cy=ShadowTop+capH/2f;
            using(var pen=new Pen(Muted,1.45f){StartCap=LineCap.Round,EndCap=LineCap.Round}){
                g.DrawLine(pen,cx-4f,cy-4f,cx+4f,cy+4f);
                g.DrawLine(pen,cx+4f,cy-4f,cx-4f,cy+4f);
            }
        }
        return image;
    }
    // Display-only renderers without a desk still describe sessions through the same bar.
    internal static Bitmap Bar(List<SessionRow> rows,int more,float scale){
        var agents=new List<AgentRow>();
        foreach(var r in rows){
            var a=new AgentRow{source=r.source,label=r.label,title="",state=r.stopped?"Stopped":r.active?"Acting":"Waiting",detail=r.activity,pointer=r.pointer};
            a.routes.Add(new RouteRow{client=r.client,route=r.route,surface=r.surface,activity=r.activity,active=r.active,stopped=r.stopped,pointer=r.pointer});
            agents.Add(a);
        }
        var bar=Bar(agents,scale,new BarView());
        CrewInto(bar,scale,agents,0f,true);
        return bar;
    }
    internal static Color StateInk(string state){
        switch(state){
            case "Acting":return Color.FromArgb(130,226,193);
            case "Reading":return Color.FromArgb(201,205,212);
            case "Review":return Color.FromArgb(243,223,174);
            case "Waiting":return Color.FromArgb(161,161,168);
            case "Paused":case "Stopped":return Color.FromArgb(108,108,115);
            default:return Muted;
        }
    }
    internal static string Surfaces(AgentRow a){
        var names=new List<string>();
        foreach(var r in a.routes)if(!names.Contains(r.surface))names.Add(r.surface);
        return String.Join(" + ",names.ToArray());
    }
    // Small crisp vector glyphs for Chrome (globe) and Windows (app window).
    internal static void DrawSurfaceGlyph(Graphics g,string surface,float x,float y,float size,Color color){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var pen=new Pen(color,1.15f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
            if(surface=="Chrome"||surface=="Browser"){
                float r=size*0.42f,cx=x+size/2f,cy=y+size/2f;
                g.DrawEllipse(pen,cx-r,cy-r,r*2f,r*2f);
                g.DrawLine(pen,cx-r,cy,cx+r,cy);
                g.DrawEllipse(pen,cx-r*0.48f,cy-r,r*0.96f,r*2f);
            }else{
                var rect=new RectangleF(x+size*0.08f,y+size*0.14f,size*0.84f,size*0.72f);
                using(var p=Shape(rect,1.8f))g.DrawPath(pen,p);
                g.DrawLine(pen,rect.X,rect.Y+rect.Height*0.32f,rect.Right,rect.Y+rect.Height*0.32f);
            }
        }
    }
    // Round Pause button (gold solid in pill, quiet dark ring in rows).
    internal static void DrawPauseCircle(Graphics g,RectangleF r,bool solid,bool hot,bool disabled=false){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int alpha=disabled?105:255;
        if(solid){
            Color top=hot?Color.FromArgb(alpha,250,235,190):Color.FromArgb(alpha,243,223,174);
            Color bot=hot?Color.FromArgb(alpha,224,192,126):Color.FromArgb(alpha,211,176,106);
            using(var fill=new LinearGradientBrush(new PointF(r.X,r.Y),new PointF(r.X,r.Bottom),top,bot))
                g.FillEllipse(fill,r);
            using(var hi=new Pen(Color.FromArgb(disabled?40:120,255,252,240),1f))
                g.DrawEllipse(hi,RectangleF.Inflate(r,-0.8f,-0.8f));
        }else{
            using(var fill=new SolidBrush(Color.FromArgb(hot?36:18,255,255,255)))g.FillEllipse(fill,r);
            using(var pen=new Pen(Color.FromArgb(disabled?55:hot?180:115,227,201,143),1.1f))g.DrawEllipse(pen,r);
        }
        Color bar=solid?Color.FromArgb(alpha,31,23,10):Color.FromArgb(alpha,243,223,174);
        float bw=r.Width>=26?2.8f:2.4f,bh=r.Height>=26?10f:8.6f,gap=r.Width>=26?2.4f:2.1f;
        float cx=r.X+r.Width/2f,cy=r.Y+r.Height/2f;
        using(var b=new SolidBrush(bar)){
            using(var p1=Shape(new RectangleF(cx-gap/2f-bw,cy-bh/2f,bw,bh),1f))g.FillPath(b,p1);
            using(var p2=Shape(new RectangleF(cx+gap/2f,cy-bh/2f,bw,bh),1f))g.FillPath(b,p2);
        }
    }
    // Round Play button (gold outline + triangle).
    internal static void DrawPlayCircle(Graphics g,RectangleF r,bool hot,bool disabled=false){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int alpha=disabled?100:255;
        using(var fill=new SolidBrush(Color.FromArgb(disabled?15:hot?48:28,227,201,143)))g.FillEllipse(fill,r);
        using(var pen=new Pen(Color.FromArgb(disabled?65:hot?200:140,227,201,143),1.15f))g.DrawEllipse(pen,r);
        float cx=r.X+r.Width/2f,cy=r.Y+r.Height/2f;
        float w=r.Width>=26?7.5f:6.5f,h=r.Height>=26?4.8f:4.2f;
        using(var b=new SolidBrush(Color.FromArgb(alpha,243,223,174)))
            g.FillPolygon(b,new[]{new PointF(cx-w*0.35f,cy-h),new PointF(cx+w*0.65f,cy),new PointF(cx-w*0.35f,cy+h)});
    }
    // Keep the name and count distinct, including when the global gate is on
    // but the owner has explicitly resumed one agent.
    internal static string Summary(List<AgentRow> agents,bool stopped,out string title){
        int paused=agents.Count(a=>a.AllStopped);
        int working=agents.Count(a=>a.routes.Any(r=>r.active&&!r.stopped));
        if(stopped){title="Stopped";return paused==0?"New work held":"All "+paused+" held";}
        if(agents.Count==1){
            title=agents[0].label;
            return agents[0].detail??"Waiting";
        }
        title=paused==0?DeskProjection.Header(agents):working>0?working+" working":(agents.Count-paused)+" waiting";
        return paused>0?paused+" paused":working>0?working+" working":"Waiting";
    }
    internal static bool CanResume(List<AgentRow> agents,bool held){
        return agents.Count>0?agents.All(a=>a.AllStopped):held;
    }
    static void Decision(Graphics g,BarView view,RectangleF area,Font font,string text,string action,string tip){
        if(action=="allow")DrawGoldButton(g,area,15,view.hover==action,false);
        else DrawDarkButton(g,area,15,view.hover==action,false);
        Write(g,text,font,action=="allow"?Ink:Text,area,true);
        view.hits.Add(new BarHit{area=area,action=action,tip=tip,request=view.request});
    }
    internal static int TargetHeight(string subject,float width,float scale){
        using(var probe=new Bitmap(1,1))
        using(var g=Graphics.FromImage(probe))
        using(var font=UiFont(13f*scale)){
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            return (int)Math.Ceiling(g.MeasureString(subject,font,(int)((width-8)*scale)).Height/scale)+10;
        }
    }
    internal static void DrawTarget(Graphics g,string subject,Font font,RectangleF area){
        using(var ink=new SolidBrush(Text))
        using(var format=new StringFormat{Trimming=StringTrimming.None,LineAlignment=StringAlignment.Center})
            g.DrawString(subject,font,ink,area,format);
    }
    internal static Bitmap Bar(List<AgentRow> agents,float scale,BarView view){
        view.hits.Clear();view.tips.Clear();
        bool asking=!String.IsNullOrEmpty(view.askSubject);
        bool resume=!asking&&CanResume(agents,view.allHeld);
        int w=asking?AskPillWidth:PillWidth;
        int h=asking?94+TargetHeight(view.askSubject,w-36,scale):PillHeight;
        var image=new Bitmap((int)Math.Ceiling((w+ShadowX*2)*scale),(int)Math.Ceiling((h+ShadowTop+ShadowBottom)*scale),PixelFormat.Format32bppPArgb);
        var pill=new RectangleF(ShadowX,ShadowTop,w,h);
        view.pillRect=pill;
        using(var g=Graphics.FromImage(image))
        using(var name=UiFont(13.5f,FontStyle.Bold))
        using(var body=UiFont(13f))
        using(var button=UiFont(12f,FontStyle.Bold)){
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            DrawCapsule(g,pill,asking?18f:24f);
            var main=new RectangleF(pill.Right-85,pill.Y+9,76,30);
            string action=resume?"resume":"stop";
            bool hot=view.hover==action;
            if(resume)DrawGoldButton(g,main,15,hot,false);
            else Box(g,main,15,Color.FromArgb(hot?102:53,245,84,80),Color.FromArgb(hot?208:134,255,115,110));
            Write(g,resume?"Resume":"Stop all",button,resume?Ink:Color.FromArgb(255,176,171),main,true);
            view.hits.Add(new BarHit{area=main,action=action,tip=resume?"Resume everyone still paused":"Stop all · Esc"});
            float x=pill.Left+46,cy=PillTop+24;
            if(asking){
                string who=view.askAgent==null?"Keebzy":view.askAgent.label;
                Write(g,who+"  ·  "+view.askAction+"  ·  "+view.askRisk,name,GoldTop,new RectangleF(x,PillTop,main.X-x-8,48));
                var target=new RectangleF(pill.Left+18,PillTop+42,w-36,h-94);
                int fitted,lines;
                using(var format=new StringFormat{Trimming=StringTrimming.None})
                    g.MeasureString(view.askSubject,body,target.Size,format,out fitted,out lines);
                bool visible=fitted==view.askSubject.Length;
                DrawTarget(g,visible?view.askSubject:"Destination does not fit. Decline this request.",body,target);
                float bottom=pill.Bottom-42;
                Write(g,"Expires after 25 seconds",button,Muted,new RectangleF(pill.Left+16,bottom,169,30));
                if(visible)Decision(g,view,new RectangleF(pill.Right-116,bottom,102,30),button,"Allow once","allow","Allow this action once");
                if(visible&&view.askRisk=="Access")
                    Decision(g,view,new RectangleF(pill.Right-222,bottom,98,30),button,"Remember","remember","Always allow this destination");
                Decision(g,view,new RectangleF(pill.Right-(view.askRisk=="Access"?312:206),bottom,82,30),button,"Decline","deny","Decline this request");
                return image;
            }
            float cx=main.X-16;
            if(agents.Count>0)Chevron(g,cx,cy,view.below==view.expanded,view.hover=="expand"?Text:Muted,4.5f,1.65f);
            float end=cx-10;
            int count=Math.Min(3,agents.Count);
            for(int i=count-1;i>=0;i--){
                float center=cx-18-8*(count-i-1);
                Color tint=agents[i].AllStopped?Faint:agents[i].ColorPreference.Color;
                using(var fill=new SolidBrush(tint))
                using(var edge=new Pen(Surface,1.45f)){
                    g.FillEllipse(fill,center-5.5f,cy-5.5f,11,11);
                    g.DrawEllipse(edge,center-5.5f,cy-5.5f,11,11);
                }
                end=center-10;
            }
            string head;
            string tail=Summary(agents,resume,out head);
            string caption=head+" · "+tail;
            var area=new RectangleF(x,PillTop,end-x,48);
            if(!resume&&agents.Count==1&&!String.IsNullOrEmpty(view.toast)){
                caption=view.toast;Write(g,caption,body,GoldTop,area);
            }else{
                // Keep double-digit aggregate counts intact. For a single agent,
                // long names and activity remain available in the hover tip.
                bool dense=agents.Count!=1&&TextWidth(g,head,name)+TextWidth(g,"·  "+tail,body)>area.Width;
                using(var compactName=UiFont(12f,FontStyle.Bold))
                using(var compactText=UiFont(11.5f)){
                    var titleFont=dense?compactName:name;
                    float first=Math.Min(TextWidth(g,head,titleFont),area.Width-55);
                    Write(g,head,titleFont,resume?Coral:Text,new RectangleF(x,PillTop,first,48));
                    Write(g,"·  "+tail,dense?compactText:body,Muted,new RectangleF(x+first,PillTop,area.Width-first,48));
                }
            }
            if(agents.Count>0)view.hits.Add(new BarHit{area=new RectangleF(pill.X,pill.Y,main.X-pill.X-1,48),action="expand",tip=caption+" · "+(view.expanded?"Hide":"Show")+" all agents"});
        }
        return image;
    }
    internal static void CrewInto(Bitmap image,float scale,IList<AgentRow> agents,float phase,bool reduced){
        using(var g=Graphics.FromImage(image)){
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            float cx=ShadowX+24,cy=PillTop+24;
            bool held=image.Width<(AskPillWidth*scale)&&agents.All(a=>a.AllStopped);
            float radius=14f+(reduced?0f:0.5f*(float)Math.Sin(phase*2.8));
            using(var rim=new Pen(Color.FromArgb(165,held?Coral:Gold),1.2f))
                g.DrawEllipse(rim,cx-radius,cy-radius,radius*2,radius*2);
            if(held){
                // The live asset has a green activity indicator. Mirror its clear half
                // for the resting gold orb, so a held session cannot appear live.
                var orb=Presence.robot;
                if(orb!=null){
                    var save=g.Save();
                    g.SetClip(new RectangleF(cx-12,cy-12,12,24));
                    Logo(g,cx-12,cy-12,24);g.Restore(save);
                    save=g.Save();g.TranslateTransform(2*cx,0);g.ScaleTransform(-1,1);
                    g.SetClip(new RectangleF(cx-12,cy-12,12,24));
                    Logo(g,cx-12,cy-12,24);g.Restore(save);
                }
            }else Logo(g,cx-12,cy-12,24);
        }
    }
    internal static void Chevron(Graphics g,float cx,float cy,bool up,Color color,float size=5f,float stroke=1.7f){
        using(var pen=new Pen(color,stroke){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
            float d=up?-1f:1f,h=size*0.52f;
            g.DrawLines(pen,new[]{new PointF(cx-size,cy-h*d),new PointF(cx,cy+h*d),new PointF(cx+size,cy-h*d)});
        }
    }
    internal static void Badge(Graphics g,Source source,float x,float y,bool flip){
        using(var font=UiFont(11.5f,FontStyle.Bold)){
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            float w=TextWidth(g,source.name,font)+12;
            var r=new RectangleF(flip?x-w:x,y,w,21f);
            DrawShadow(g,r,10.5f,layers:3,yOffset:1.5f);
            Box(g,r,10.5f,Crew.Get(source).Color,Color.FromArgb(96,255,255,255));
            Write(g,source.name,font,Crew.Ink,r,true);
        }
    }
    internal static Bitmap Background(bool click,float scale,Color tint){
        using(var probe=new Bitmap(1,1))using(var pg=Graphics.FromImage(probe))
        using(var body=UiFont(12.5f))using(var strong=UiFont(11f,FontStyle.Bold)){
            float textW=(float)Math.Ceiling(MeasureText(pg,"Background",body))+6f;
            float dotX=ShadowX+38f+textW+8f;
            int capW=(int)Math.Ceiling((click?dotX+14f+58f+12f:dotX+16f)-ShadowX);
            int capH=36,totalW=capW+ShadowX*2,totalH=capH+ShadowTop+ShadowBottom;
            var image=new Bitmap((int)Math.Ceiling(totalW*scale),(int)Math.Ceiling(totalH*scale),PixelFormat.Format32bppPArgb);
            using(var g=Graphics.FromImage(image)){
                g.ScaleTransform(scale,scale);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                DrawCapsule(g,new RectangleF(ShadowX,ShadowTop,capW,capH),capH/2f,warm:true,shadow:true);
                Logo(g,ShadowX+10,ShadowTop+(capH-20)/2f,20);
                Write(g,"Background",body,Color.FromArgb(226,226,232),new RectangleF(ShadowX+36,ShadowTop-0.5f,textW+4,capH));
                DrawGlowDot(g,dotX,ShadowTop+capH/2f,3f,tint);
                if(click){
                    var pill=new RectangleF(dotX+12f,ShadowTop+8f,58f,20f);
                    using(var path=Shape(pill,10f))using(var fill=new SolidBrush(Color.FromArgb(34,tint)))using(var pen=new Pen(Color.FromArgb(100,tint),1f)){
                        g.FillPath(fill,path);g.DrawPath(pen,path);
                    }
                    Write(g,"Clicking",strong,tint,new RectangleF(pill.X,pill.Y-0.5f,pill.Width,pill.Height+1f),true);
                }
            }
            return image;
        }
    }
}

// Rounded obsidian card container that frames lists and panels with subtle elevation.
internal sealed class CardFrame : Panel {
    internal CardFrame(){
        BackColor=DeskStyle.Surface;DoubleBuffered=true;Padding=new Padding(2);
    }
    protected override void OnPaintBackground(PaintEventArgs e){
        e.Graphics.Clear(Parent!=null?Parent.BackColor:DeskStyle.Surface);
        DeskStyle.DrawCard(e.Graphics,new RectangleF(0.5f,0.5f,Width-1.5f,Height-1.5f),13f);
    }
}

// Framed target card used in Approval dialogs.
internal sealed class TargetCard : Control {
    internal TargetCard(string text){
        Text=text;DoubleBuffered=true;TabStop=false;
        Font=DeskStyle.UiFont(9.5f,FontStyle.Regular,GraphicsUnit.Point);
        AccessibleRole=AccessibleRole.StaticText;AccessibleName=text;
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.Clear(Parent!=null?Parent.BackColor:DeskStyle.Surface);
        DeskStyle.DrawCard(g,new RectangleF(0.5f,0.5f,Width-1.5f,Height-1.5f),11f);
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        DeskStyle.DrawTarget(g,Text,Font,Rectangle.Inflate(ClientRectangle,-14,-8));
    }
}

// Uppercase section heading with crisp hairline rule.
internal sealed class SectionHeading : Control {
    internal SectionHeading(string title){
        Text=title.ToUpperInvariant();DoubleBuffered=true;TabStop=false;
        Font=DeskStyle.UiFont(8.5f,FontStyle.Bold,GraphicsUnit.Point);
        AccessibleRole=AccessibleRole.Grouping;AccessibleName=title;
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.Clear(Parent!=null?Parent.BackColor:DeskStyle.Surface);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var sz=TextRenderer.MeasureText(Text,Font);
        TextRenderer.DrawText(g,Text,Font,new Rectangle(0,0,sz.Width+4,Height),DeskStyle.Gold,
            TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
        int lx=sz.Width+10,ly=Height/2;
        if(lx<Width-4){
            using(var p=new Pen(Color.FromArgb(24,255,255,255),1f))
                g.DrawLine(p,lx,ly,Width,ly);
        }
    }
}

// Real WinForms controls retain keyboard activation, tab order and accessibility.
internal sealed class DeskButton : Button {
    bool hot,down;
    internal DeskButton(){
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;
        DoubleBuffered=true;UseMnemonic=false;
        Font=DeskStyle.UiFont(9f,FontStyle.Bold,GraphicsUnit.Point);
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;down=false;Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);if(e.Button==MouseButtons.Left){down=true;Invalidate();}}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Invalidate();}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.Clear(Parent!=null?Parent.BackColor:DeskStyle.Surface);
        if(Tag as string=="circle"){
            var cr=new RectangleF(1f,1f,Width-2f,Height-2f);
            if(Text=="Resume")DeskStyle.DrawPlayCircle(g,cr,hot);
            else DeskStyle.DrawPauseCircle(g,cr,false,hot);
            return;
        }
        bool accent=Text=="Resume all"||Text=="Copy Reference"||Text=="Allow Once";
        bool danger=Text=="Block"||Text=="Stop all";
        var rect=new RectangleF(1f,1f,Width-3f,Height-3f);
        float rad=rect.Height/2f;
        if(accent)DeskStyle.DrawGoldButton(g,rect,rad,hot,down);
        else DeskStyle.DrawDarkButton(g,rect,rad,hot,down,danger?(Color?)DeskStyle.Coral:null);
        var ink=accent?DeskStyle.Ink:danger?DeskStyle.Coral:hot?DeskStyle.GoldTop:DeskStyle.Text;
        TextRenderer.DrawText(g,Text,Font,ClientRectangle,ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-8,-5),ink,accent?DeskStyle.Gold:DeskStyle.Surface);
    }
}

// rounded tile with modern pill toggle switch on the right.
internal sealed class DeskCheck : CheckBox {
    bool hot;
    internal DeskCheck(){DoubleBuffered=true;Cursor=Cursors.Hand;Font=DeskStyle.UiFont(9f,FontStyle.Regular,GraphicsUnit.Point);}
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.Clear(Parent!=null?Parent.BackColor:DeskStyle.Surface);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var tile=new RectangleF(0.5f,0.5f,Width-1.5f,Height-1.5f);
        DeskStyle.Box(g,tile,11f,hot?Color.FromArgb(34,34,40):Color.FromArgb(26,26,31),
            hot?Color.FromArgb(48,255,255,255):Color.FromArgb(20,255,255,255));
        float scale=Height/36f,swW=32f*scale,swH=18f*scale,swX=Width-swW-11f*scale,swY=(Height-swH)/2f;
        var track=new RectangleF(swX,swY,swW,swH);
        if(Checked)DeskStyle.DrawGoldButton(g,track,swH/2f,hot,false);
        else DeskStyle.Box(g,track,swH/2f,Color.FromArgb(38,255,255,255),Color.FromArgb(28,255,255,255));
        float knob=12f*scale,kx=Checked?swX+swW-knob-3f*scale:swX+3f*scale,ky=swY+(swH-knob)/2f;
        using(var kb=new SolidBrush(Checked?DeskStyle.Ink:Color.FromArgb(212,212,220)))
            g.FillEllipse(kb,kx,ky,knob,knob);
        var rect=new Rectangle((int)(11*scale),0,(int)(swX-16f*scale),Height);
        TextRenderer.DrawText(g,Text,Font,rect,hot?DeskStyle.Text:Color.FromArgb(224,224,230),
            TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-4,-4));
    }
}

// Native shortcuts, focus handling and menu dismissal stay with ContextMenuStrip.
internal sealed class DeskMenuRenderer : ToolStripRenderer {
    internal static ContextMenuStrip Create(){
        var menu=new ContextMenuStrip{ShowImageMargin=false,ShowCheckMargin=false,
            BackColor=DeskStyle.Surface,ForeColor=DeskStyle.Text,Font=DeskStyle.UiFont(9.25f,FontStyle.Regular,GraphicsUnit.Point),
            Padding=new Padding(6),Renderer=new DeskMenuRenderer()};
        menu.SizeChanged+=(s,e)=>{
            if(menu.Width<30||menu.Height<30)return;
            var old=menu.Region;
            using(var shape=DeskStyle.Shape(menu.ClientRectangle,13))menu.Region=new Region(shape);
            if(old!=null)old.Dispose();
        };
        return menu;
    }
    internal static void Item(ContextMenuStrip menu,string name,string glyph,Action action){
        var item=new ToolStripMenuItem(name,null,(s,e)=>action()){Tag=glyph,AutoSize=false};
        var size=TextRenderer.MeasureText("Copy Window Reference",menu.Font);
        item.Size=new Size(size.Width+94,size.Height+16);
        menu.Items.Add(item);
    }
    internal static void Fit(ContextMenuStrip menu){
        // The default menu measures unadorned text and leaves no room for our glyphs.
        int height=menu.Padding.Vertical+4,width=0;
        float scale=menu.Font.Height/16f;
        foreach(ToolStripItem item in menu.Items){
            height+=item.Height+item.Margin.Vertical;
            if(item is ToolStripMenuItem)
                width=Math.Max(width,TextRenderer.MeasureText(item.Text,menu.Font).Width+(int)(84*scale));
        }
        foreach(ToolStripItem item in menu.Items)if(item is ToolStripMenuItem)item.Width=width;
        menu.AutoSize=false;
        menu.Size=new Size(width+menu.Padding.Horizontal,height);
    }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){
        var r=new RectangleF(0,0,e.ToolStrip.Width,e.ToolStrip.Height);
        using(var fill=new LinearGradientBrush(new PointF(0,0),new PointF(0,Math.Max(1,r.Height)),DeskStyle.BarTop,DeskStyle.BarBottom))
            e.Graphics.FillRectangle(fill,r);
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
        var r=new RectangleF(0.5f,0.5f,e.ToolStrip.Width-1.5f,e.ToolStrip.Height-1.5f);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var pen=new Pen(Color.FromArgb(38,255,255,255),1f))
        using(var path=DeskStyle.Shape(r,13f))
            e.Graphics.DrawPath(pen,path);
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e){
        using(var p=new Pen(Color.FromArgb(24,255,255,255)))e.Graphics.DrawLine(p,10,3,e.Item.Width-11,3);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
        if(!e.Item.Selected)return;
        bool accent=e.Item.Text=="Stop all"||e.Item.Text=="Resume all";
        Color tint=e.Item.Text=="Stop all"?DeskStyle.Coral:accent?DeskStyle.Gold:Color.White;
        DeskStyle.Box(e.Graphics,new RectangleF(2,1,e.Item.Width-5,e.Item.Height-2),9f,
            Color.FromArgb(accent?32:18,tint),Color.FromArgb(accent?85:0,tint));
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){
        var i=e.Item;
        bool pauseOrPlay=i.Text=="Stop all"||i.Text=="Resume all";
        Color ink=i.Text=="Stop all"?DeskStyle.Coral:pauseOrPlay?DeskStyle.GoldTop:i.Selected?DeskStyle.Text:Color.FromArgb(228,228,234);
        var center=TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter;
        float scale=i.Font.Height/16f;
        using(var icons=new Font("Segoe MDL2 Assets",i.Font.Size*1.12f)){
            TextRenderer.DrawText(e.Graphics,(string)i.Tag,icons,new Rectangle((int)(7*scale),0,(int)(28*scale),i.Height),
                pauseOrPlay?ink:DeskStyle.Muted,center);
        }
        TextRenderer.DrawText(e.Graphics,i.Text,i.Font,new Rectangle((int)(39*scale),0,i.Width-(int)(45*scale),i.Height),ink,
            TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter);
    }
}

internal sealed class AccentChoice : RadioButton {
    bool hot;
    internal AccentChoice(string name){
        Text=name;AccessibleName=name;Appearance=Appearance.Button;FlatStyle=FlatStyle.Flat;
        FlatAppearance.BorderSize=0;DoubleBuffered=true;Cursor=Cursors.Hand;
        Font=DeskStyle.UiFont(9f,FontStyle.Bold,GraphicsUnit.Point);
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot=false;Invalidate();}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.Clear(Parent!=null?Parent.BackColor:DeskStyle.Surface);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var color=DeskStyle.Tint(Text);
        var rect=new RectangleF(1f,1f,Width-3f,Height-3f);
        float rad=rect.Height/2f;
        DeskStyle.Box(g,rect,rad,
            Checked?Color.FromArgb(28,DeskStyle.Gold):hot?Color.FromArgb(38,38,45):Color.FromArgb(26,26,31),
            Checked?Color.FromArgb(140,DeskStyle.Gold):hot?Color.FromArgb(55,255,255,255):Color.FromArgb(24,255,255,255));
        float scale=Height/30f;
        DeskStyle.DrawGlowDot(g,16f*scale,Height/2f,3.6f*scale,color);
        TextRenderer.DrawText(g,Text,Font,new Rectangle((int)(26*scale),0,Width-(int)(30*scale),Height),Checked?DeskStyle.Text:DeskStyle.Muted,TextFormatFlags.VerticalCenter);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-6,-4));
    }
}

// Panel session rows. Each Pause/Play is bound to one client connection, not a list index.
internal sealed class SessionList : Panel {
    internal event Action<SessionRow> Stop,Resume;
    internal string Selected;
    string signature="";
    internal SessionList(){BackColor=DeskStyle.SurfaceBottom;AutoScroll=true;DoubleBuffered=true;AccessibleName="Sessions";}
    internal void Display(List<SessionRow> rows,string[] feed,bool enabled){
        int rowHeight=(int)Math.Round(48*Height/100f),button=(int)Math.Round(26*Height/100f);
        int width=Width-((rows.Count+feed.Length)>2?SystemInformation.VerticalScrollBarWidth:0);
        string next=Height+"#"+width+"#"+enabled+"#"+string.Join("|",rows.ConvertAll(r=>r.client+"/"+Crew.Get(r.source,r.colorKey).Color.ToArgb()+"/"+r.label+"/"+r.surface+"/"+r.activity+"/"+r.pointer+"/"+r.stopped).ToArray())+"#"+string.Join("|",feed);
        if(next==signature)return;
        signature=next;SuspendLayout();
        foreach(Control old in Controls.Cast<Control>().ToList()){Controls.Remove(old);old.Dispose();}
        int y=0;
        if(rows.Count==0&&feed.Length==0){
            Controls.Add(new SessionRowView(null,"No active sessions","","",false,false){Left=0,Top=0,Width=width,Height=rowHeight});
        }
        foreach(var row in rows){
            var view=new SessionRowView(row.source,row.label,row.surface,row.activity,row.pointer,row.stopped,row.colorKey){Left=0,Top=y,Width=width,Height=rowHeight,
                AccessibleName=row.Accessible,Selected=Selected!=null&&row.client==Selected};
            string client=row.client;var bound=row;
            view.Click+=(o,e)=>{Selected=client;foreach(var v in Controls.OfType<SessionRowView>())v.Selected=v==o;};
            Controls.Add(view);
            if(row.stopped){
                var resume=new DeskButton{Text="Resume",Tag="circle",Left=width-button-rowHeight/4,Top=y+(rowHeight-button)/2,Width=button,Height=button,AccessibleName="Resume "+row.label+" "+row.surface};
                resume.Click+=(o,e)=>{if(Resume!=null)Resume(bound);};
                Controls.Add(resume);resume.BringToFront();
            }else if(enabled){
                var stop=new DeskButton{Text="Pause",Tag="circle",Left=width-button-rowHeight/4,Top=y+(rowHeight-button)/2,Width=button,Height=button,AccessibleName="Pause "+row.label+" "+row.surface};
                stop.Click+=(o,e)=>{if(Stop!=null)Stop(bound);};
                Controls.Add(stop);stop.BringToFront();
            }
            y+=rowHeight;
        }
        foreach(var part in feed){
            string title,detail;DeskStyle.SplitFeed(part,out title,out detail);
            Controls.Add(new SessionRowView(null,title,"External",detail,false,false){Left=0,Top=y,Width=width,Height=rowHeight});
            y+=rowHeight;
        }
        ResumeLayout();
    }
}
internal sealed class SessionRowView : Control {
    readonly Source source;readonly string label,surface,activity,colorKey;readonly bool pointer,stopped;bool selected;
    internal bool Selected {get{return selected;}set{if(selected!=value){selected=value;Invalidate();}}}
    internal SessionRowView(Source source,string label,string surface,string activity,bool pointer,bool stopped,string colorKey=null){
        this.colorKey=colorKey;
        this.source=source;this.label=label;this.surface=surface;this.activity=activity;this.pointer=pointer;this.stopped=stopped;
        DoubleBuffered=true;Font=DeskStyle.UiFont(9.5f,FontStyle.Regular,GraphicsUnit.Point);TabStop=false;AccessibleRole=AccessibleRole.ListItem;
        AccessibleName=label+(surface==""?"":", "+surface)+(activity==""?"":", "+activity);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        using(var bg=new SolidBrush(DeskStyle.SurfaceBottom))g.FillRectangle(bg,ClientRectangle);
        float scale=Height/48f;
        g.ScaleTransform(scale,scale);
        float w=Width/scale;
        if(selected){
            Color accent=source!=null?Crew.Get(source,colorKey).Color:DeskStyle.Gold;
            DeskStyle.Box(g,new RectangleF(5,3,w-10,42),10f,Color.FromArgb(24,accent),Color.FromArgb(95,accent));
        }
        if(Top>0)using(var line=new Pen(Color.FromArgb(18,255,255,255)))g.DrawLine(line,12,0,w-12,0);
        if(source==null&&surface==""){
            using(var body=DeskStyle.UiFont(12.5f))
                DeskStyle.Write(g,label,body,DeskStyle.Muted,new RectangleF(16,0,w-32,48));
            return;
        }
        DeskStyle.DrawGlowDot(g,24f,24f,5f,source!=null?Crew.Get(source,colorKey).Color:DeskStyle.Gold);
        float tx=42f;
        float right=w-48f;
        using(var nameFont=DeskStyle.UiFont(12.5f,FontStyle.Bold))
        using(var subFont=DeskStyle.UiFont(11.5f))
        using(var stateFont=DeskStyle.UiFont(11f,FontStyle.Bold)){
            string stateText=stopped?"Paused":pointer?"Mouse":activity=="Waiting"?"Waiting":surface=="Windows"?"Desktop":surface;
            float stateW=Math.Max(46f,DeskStyle.TextWidth(g,stateText,stateFont));
            DeskStyle.Write(g,stateText,stateFont,DeskStyle.StateInk(stateText),new RectangleF(right-stateW,0,stateW,48));
            right-=stateW+8f;
            if(!String.IsNullOrEmpty(surface)){
                right-=14f;
                DeskStyle.DrawSurfaceGlyph(g,surface,right,18f,12f,Color.FromArgb(145,152,161));
                right-=8f;
            }
            float room=Math.Max(28f,right-tx);
            Color nameInk=stopped?DeskStyle.Muted:DeskStyle.Text;
            DeskStyle.Write(g,label,nameFont,nameInk,new RectangleF(tx,6f,room,18f));
            DeskStyle.Write(g,activity,subFont,stopped?DeskStyle.Faint:DeskStyle.Muted,new RectangleF(tx,24f,room,17f));
        }
    }
}
internal sealed class BarHit {
    internal RectangleF area;
    internal string action,tip,request;
}
// What the pill shows. below: the pill sits at the top, so the drop list opens downward.
internal sealed class BarView {
    internal bool expanded,below,allHeld,cooling;
    internal string request="",hover="",toast="",askSubject="",askRisk="",askAction="";
    internal AgentRow askAgent;
    internal RectangleF pillRect;
    internal List<BarHit> hits=new List<BarHit>();
    internal List<TextTip> tips=new List<TextTip>();
}
// Text drawn short of its full length. area: where hovering shows it; x: where the cut text starts;
// avoid: what the tip must not cover, the area itself when empty.
internal sealed class TextTip {
    internal RectangleF area,avoid;
    internal RectangleF Avoid {get{return avoid.IsEmpty?area:avoid;}}
    internal float x;
    internal string text;
    internal string Key(Point origin){return origin.X+","+origin.Y+":"+area+":"+text;}
}
