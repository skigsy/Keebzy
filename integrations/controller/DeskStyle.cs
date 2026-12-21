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
    // Direction A warm obsidian dark glass. Gold stays the primary action color and Muse keeps its blue.
    internal static readonly Color Ink=Color.FromArgb(24,18,8), Surface=Color.FromArgb(20,20,24),
        SurfaceTop=Color.FromArgb(28,28,33), SurfaceBottom=Color.FromArgb(18,18,22),
        BarTop=Color.FromArgb(30,30,35), BarBottom=Color.FromArgb(19,19,23),
        Line=Color.FromArgb(38,38,45), LineBright=Color.FromArgb(54,54,64),
        Gold=Color.FromArgb(227,201,143), GoldTop=Color.FromArgb(246,230,190), GoldBottom=Color.FromArgb(196,154,76),
        Text=Color.FromArgb(240,240,244), Muted=Color.FromArgb(161,161,170), Faint=Color.FromArgb(108,108,117),
        Coral=Color.FromArgb(240,136,126), Emerald=Color.FromArgb(130,226,193),
        Raised=Color.FromArgb(34,34,40), RaisedEdge=Color.FromArgb(62,62,72), Selected=Color.FromArgb(27,27,32), Footer=Color.FromArgb(14,14,17);
    static readonly Color WarmRimTop=Color.FromArgb(56,56,66), WarmRimBottom=Color.FromArgb(36,36,44);

    static readonly PrivateFontCollection Fonts=LoadFonts();
    static FontFamily fraunces,inter;
    static PrivateFontCollection LoadFonts(){
        var col=new PrivateFontCollection();
        try{
            string root=AppDomain.CurrentDomain.BaseDirectory;
            foreach(string sub in new[]{"extension","assets",""}){
                string f=Path.Combine(root,sub,"fraunces-regular.ttf");
                string i=Path.Combine(root,sub,"inter-regular.ttf");
                if(File.Exists(f)&&fraunces==null){col.AddFontFile(f);fraunces=col.Families.FirstOrDefault(x=>x.Name.IndexOf("Fraunces",StringComparison.OrdinalIgnoreCase)>=0);}
                if(File.Exists(i)&&inter==null){col.AddFontFile(i);inter=col.Families.FirstOrDefault(x=>x.Name.IndexOf("Inter",StringComparison.OrdinalIgnoreCase)>=0);}
            }
        }catch{}
        return col;
    }
    internal static Font BrandFont(float size,GraphicsUnit unit=GraphicsUnit.Pixel){
        return UiFont(size,FontStyle.Bold,unit);
    }
    internal static Font UiFont(float size,FontStyle style=FontStyle.Regular,GraphicsUnit unit=GraphicsUnit.Pixel){
        if(inter!=null){
            try{return new Font(inter,size,style,unit);}catch{}
        }
        return style==FontStyle.Bold?new Font("Segoe UI",size,FontStyle.Bold,unit):
            new Font(style==FontStyle.Regular?"Segoe UI":"Segoe UI Semibold",size,FontStyle.Regular,unit);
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
    internal static float DrawSourcePill(Graphics g,string label,Color accent,float x,float y,float height,Font font){
        float tw=(float)Math.Ceiling(MeasureText(g,label,font));
        float w=tw+24f;
        var rect=new RectangleF(x,y,w,height);
        using(var path=Shape(rect,height/2f)){
            using(var fill=new SolidBrush(Color.FromArgb(30,accent)))g.FillPath(fill,path);
            using(var pen=new Pen(Color.FromArgb(92,accent),1f))g.DrawPath(pen,path);
        }
        DrawGlowDot(g,x+10f,y+height/2f,2.6f,accent);
        Color ink=Color.FromArgb(255,Math.Min(255,(int)accent.R+48),Math.Min(255,(int)accent.G+44),Math.Min(255,(int)accent.B+38));
        Write(g,label,font,ink,new RectangleF(x+16f,y-0.5f,tw+6f,height+1f));
        return w;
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
    // Direction A: floating gold orb above a single calm dark-glass pill.
    internal const int OrbCenterY=ShadowTop+36,OrbHitRadius=34;
    internal const int PillTop=ShadowTop+74,PillHeight=38;
    internal const int PillWidth=440,AskPillWidth=610;
    internal const int CapsuleWidth=PillWidth,BarWidth=AskPillWidth+ShadowX*2;
    internal const int ActionsLeft=ShadowX+370,ExpandLeft=ShadowX+374,ExpandWidth=54;
    internal const int StopLeft=ShadowX+436,StopWidth=92,HideLeft=ShadowX+532,HideRight=ShadowX+556;
    internal const int RowsLeft=ShadowX+102;
    internal const int PassiveWidth=320+ShadowX*2;
    internal static int CapsuleHeight(int rows){return PillHeight;}
    internal static int BarHeight(int rows){return PillTop+PillHeight+ShadowBottom;}
    internal static int ButtonTop(int totalHeight){return PillTop+(PillHeight-28)/2;}
    internal static float BarScale(float dpi,int width){return Math.Min(dpi,width/(float)(BarWidth+20));}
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
    // Round End (X) button, only shown on paused rows to the left of Play.
    internal static void DrawEndCircle(Graphics g,RectangleF r,bool hot,bool disabled=false){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int alpha=disabled?95:255;
        Color bg=hot?Color.FromArgb(40,240,120,110):Color.FromArgb(16,255,255,255);
        Color ink=hot?Color.FromArgb(alpha,244,176,168):Color.FromArgb(alpha,161,161,168);
        using(var fill=new SolidBrush(bg))g.FillEllipse(fill,r);
        float cx=r.X+r.Width/2f,cy=r.Y+r.Height/2f,d=3.8f;
        using(var pen=new Pen(ink,1.5f){StartCap=LineCap.Round,EndCap=LineCap.Round}){
            g.DrawLine(pen,cx-d,cy-d,cx+d,cy+d);
            g.DrawLine(pen,cx+d,cy-d,cx-d,cy+d);
        }
    }
    // Direction A pill + orb surface. Returns the layered bitmap and populates view.hits and view.tips.
    internal static Bitmap Bar(List<AgentRow> agents,float scale,BarView view){
        int totalW=BarWidth,totalH=BarHeight(1);
        var image=new Bitmap((int)Math.Ceiling(totalW*scale),(int)Math.Ceiling(totalH*scale),PixelFormat.Format32bppPArgb);
        view.hits.Clear();view.tips.Clear();
        bool allPaused=agents.Count>0&&agents.TrueForAll(x=>x.AllStopped);
        bool showPlayAll=allPaused||view.allHeld;
        var front=agents.FirstOrDefault(a=>a.pointer&&!a.AllStopped)??agents.FirstOrDefault(a=>!a.AllStopped);
        var subject=view.askAgent??front;
        var needOthers=agents.Where(a=>a!=subject&&!a.AllStopped&&(a.review||a.question)).ToList();
        bool asking=!String.IsNullOrEmpty(view.askSubject);
        float pw=asking?AskPillWidth:PillWidth;
        float px=(totalW-pw)/2f,py=PillTop;
        var pill=new RectangleF(px,py,pw,PillHeight);
        view.pillRect=pill;
        float orbCx=totalW/2f,orbCy=OrbCenterY;
        view.hits.Add(new BarHit{area=new RectangleF(orbCx-OrbHitRadius,orbCy-OrbHitRadius,OrbHitRadius*2f,OrbHitRadius*2f),action="expand",tip="Show all agents"});

        using(var g=Graphics.FromImage(image))
        using(var nameFont=UiFont(13f,FontStyle.Bold))
        using(var bodyFont=UiFont(13f))
        using(var countFont=UiFont(11.5f,FontStyle.Bold))
        using(var btnFont=UiFont(12f,FontStyle.Bold)){
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;

            // Dark glass pill with optional gold approval aura.
            DrawShadow(g,pill,PillHeight/2f,7,4f);
            if(asking){
                using(var aura=Shape(RectangleF.Inflate(pill,3f,3f),PillHeight/2f+3f))
                using(var b=new SolidBrush(Color.FromArgb(34,227,201,143)))g.FillPath(b,aura);
            }
            using(var path=Shape(pill,PillHeight/2f)){
                using(var fill=new LinearGradientBrush(new PointF(pill.X,pill.Y),new PointF(pill.X,pill.Bottom),
                    Color.FromArgb(236,27,27,31),Color.FromArgb(238,18,18,22)))
                    g.FillPath(fill,path);
                using(var inner=Shape(RectangleF.Inflate(pill,-1f,-1f),PillHeight/2f-1f))
                using(var hi=new LinearGradientBrush(new PointF(pill.X,pill.Y+1f),new PointF(pill.X,pill.Bottom-1f),
                    Color.FromArgb(24,255,255,255),Color.FromArgb(0,255,255,255)))
                using(var hiPen=new Pen(hi,1f))g.DrawPath(hiPen,inner);
                Color edge=asking?Color.FromArgb(155,227,201,143):Color.FromArgb(34,255,255,255);
                using(var pen=new Pen(edge,1f))g.DrawPath(pen,path);
            }

            // Right-aligned controls inside the pill: Pause/Play everyone circle + Count chip.
            float right=pill.Right-5f;
            var mainBtn=new RectangleF(right-28f,py+5f,28f,28f);
            if(agents.Count>0||asking){
                bool hot=view.hover=="stop";
                if(showPlayAll&&!asking){
                    DrawPlayCircle(g,mainBtn,hot,view.cooling);
                    view.hits.Add(new BarHit{area=mainBtn,action="stop",tip="Resume everyone still paused"});
                }else{
                    DrawPauseCircle(g,mainBtn,true,hot);
                    view.hits.Add(new BarHit{area=mainBtn,action="stop",tip="Pause everyone \u00b7 Esc"});
                }
                right=mainBtn.X-6f;
            }

            // Count chip: count number + optional gold needs-you dot + smaller padded chevron.
            string countText=agents.Count.ToString();
            float cntTextW=(float)Math.Ceiling(MeasureText(g,countText,countFont));
            float cntW=cntTextW+(needOthers.Count>0?16f:0f)+30f;
            var cntRect=new RectangleF(right-cntW,py+5f,cntW,28f);
            if(view.hover=="expand"){
                using(var cp=Shape(cntRect,14f))using(var cb=new SolidBrush(Color.FromArgb(22,255,255,255)))g.FillPath(cb,cp);
            }
            float cx=cntRect.X+6f;
            Write(g,countText,countFont,Color.FromArgb(161,161,168),new RectangleF(cx,py,cntTextW+5f,PillHeight));
            cx+=cntTextW+11f;
            if(needOthers.Count>0){
                DrawGlowDot(g,cx+2f,py+PillHeight/2f,3f,Gold);
                cx+=11f;
            }
            Chevron(g,cntRect.Right-8.5f,py+PillHeight/2f+0.3f,view.below==view.expanded,Color.FromArgb(161,161,168),3.2f,1.35f);
            string cntTip=agents.Count+(agents.Count==1?" agent":" agents")+(needOthers.Count>0?" \u00b7 "+String.Join(", ",needOthers.Select(a=>a.label))+(needOthers.Count==1?" needs you":" need you"):"");
            view.hits.Add(new BarHit{area=cntRect,action="expand",tip=cntTip});
            right=cntRect.X-6f;

            // Approval buttons sit left of the count chip when an approval is active.
            if(asking){
                float allowW=82f,denyW=68f,remW=view.askRisk=="Access"?82f:0f;
                var allowR=new RectangleF(right-allowW,py+6f,allowW,26f);
                DrawDarkButton(g,allowR,13f,view.hover=="allow",false,Gold);
                Write(g,"Allow once",btnFont,GoldTop,new RectangleF(allowR.X,allowR.Y-0.5f,allowR.Width,allowR.Height+1f),true);
                view.hits.Add(new BarHit{area=allowR,action="allow",tip="Allow this action once"});
                right=allowR.X-6f;
                if(remW>0){
                    var remR=new RectangleF(right-remW,py+6f,remW,26f);
                    DrawDarkButton(g,remR,13f,view.hover=="remember");
                    Write(g,"Remember",btnFont,Text,new RectangleF(remR.X,remR.Y-0.5f,remR.Width,remR.Height+1f),true);
                    view.hits.Add(new BarHit{area=remR,action="remember",tip="Always allow "+view.askSubject});
                    right=remR.X-6f;
                }
                var denyR=new RectangleF(right-denyW,py+6f,denyW,26f);
                DrawDarkButton(g,denyR,13f,view.hover=="deny");
                Write(g,"Decline",btnFont,Color.FromArgb(230,230,234),new RectangleF(denyR.X,denyR.Y-0.5f,denyR.Width,denyR.Height+1f),true);
                view.hits.Add(new BarHit{area=denyR,action="deny",tip="Decline this request"});
                right=denyR.X-8f;
            }

            // Left text content inside the pill.
            float tx=pill.X+15f;
            float room=Math.Max(20f,right-tx);
            if(asking){
                string who=view.askAgent!=null?view.askAgent.label:"Approval";
                Color whoInk=view.askAgent!=null?Crew.Mix(view.askAgent.source.accent,Color.White,0.22f):GoldTop;
                float ww=TextWidth(g,who,nameFont);
                Write(g,who,nameFont,whoInk,new RectangleF(tx,py-0.5f,Math.Min(ww,room),PillHeight+1f));
                tx+=Math.Min(ww,room)+5f;
                room=Math.Max(10f,right-tx);
                string askText=(view.askRisk=="Access"?"Access":"Approve")+" \u00b7 "+view.askAction+(String.IsNullOrEmpty(view.askSubject)?"":" ("+view.askSubject+")");
                Write(g,askText,bodyFont,Text,new RectangleF(tx,py-0.5f,room,PillHeight+1f));
                if(!Fits(g,askText,bodyFont,room))
                    view.tips.Add(new TextTip{area=new RectangleF(pill.X+10f,py,right-pill.X-10f,PillHeight),x=tx,text=askText,avoid=pill});
            }else if(!String.IsNullOrEmpty(view.toast)){
                Write(g,view.toast,bodyFont,GoldTop,new RectangleF(tx,py-0.5f,room,PillHeight+1f));
                if(!Fits(g,view.toast,bodyFont,room))
                    view.tips.Add(new TextTip{area=new RectangleF(pill.X+10f,py,right-pill.X-10f,PillHeight),x=tx,text=view.toast,avoid=pill});
            }else if(front!=null){
                Color whoInk=Crew.Mix(front.source.accent,Color.White,0.22f);
                float ww=TextWidth(g,front.label,nameFont);
                Write(g,front.label,nameFont,whoInk,new RectangleF(tx,py-0.5f,Math.Min(ww,room),PillHeight+1f));
                tx+=Math.Min(ww,room)+6f;
                room=Math.Max(10f,right-tx);
                string doing=front.detail;
                Write(g,doing,bodyFont,Color.FromArgb(227,227,230),new RectangleF(tx,py-0.5f,room,PillHeight+1f));
                if(!String.IsNullOrEmpty(doing)&&!Fits(g,doing,bodyFont,room))
                    view.tips.Add(new TextTip{area=new RectangleF(pill.X+10f,py,right-pill.X-10f,PillHeight),x=tx,text=doing,avoid=pill});
            }else{
                string idleText=agents.Count>0?"Everyone paused":"No agents";
                Write(g,idleText,bodyFont,Color.FromArgb(161,161,168),new RectangleF(tx,py-0.5f,room,PillHeight+1f));
            }
        }
        return image;
    }
    // Paint the Keebzy gold orb and orbiting dots into the top region of the bar image.
    internal static RectangleF CrewBox(int rows){
        return new RectangleF(BarWidth/2f-42f,ShadowTop-4f,84f,80f);
    }
    internal static void CrewInto(Bitmap image,float scale,IList<AgentRow> agents,float phase,bool reduced){
        using(var g=Graphics.FromImage(image)){
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var front=agents!=null?(agents.FirstOrDefault(a=>a.pointer&&!a.AllStopped)??agents.FirstOrDefault(a=>!a.AllStopped)):null;
            Crew.DrawOrb(g,BarWidth/2f,OrbCenterY,phase,agents,front,reduced);
        }
    }
    internal static void Chevron(Graphics g,float cx,float cy,bool up,Color color,float size=5f,float stroke=1.7f){
        using(var pen=new Pen(color,stroke){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
            float d=up?-1f:1f,h=size*0.52f;
            g.DrawLines(pen,new[]{new PointF(cx-size,cy-h*d),new PointF(cx,cy+h*d),new PointF(cx+size,cy-h*d)});
        }
    }
    internal static void Play(Graphics g,float x,float cy,Color color){
        using(var b=new SolidBrush(color))g.FillPolygon(b,new[]{new PointF(x,cy-4.5f),new PointF(x+7.5f,cy),new PointF(x,cy+4.5f)});
    }
    // The physical owner's marker: the Split nib outline at row-text size.
    static void PointerGlyph(Graphics g,float x,float y,Color accent){
        var nib=new[]{new PointF(x,y),new PointF(x+11,y+6),new PointF(x+6.5f,y+7),new PointF(x+4,y+12)};
        using(var pen=new Pen(accent,1.4f){LineJoin=LineJoin.Round})g.DrawPolygon(pen,nib);
        using(var fill=new SolidBrush(accent))g.FillPolygon(fill,new[]{nib[0],nib[2],nib[3]});
    }
    // Sleek compact pill tag next to the Direction A agent arrow.
    internal static void Badge(Graphics g,Source source,float x,float y,bool flip){
        using(var font=UiFont(11f,FontStyle.Bold)){
            var old=g.TextRenderingHint;g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            float w=(float)Math.Ceiling(MeasureText(g,source.name,font))+15f;
            var r=new RectangleF(flip?x-w:x,y,w,19f);
            float rad=r.Height/2f;
            DrawShadow(g,r,rad,layers:3,yOffset:1.5f);
            using(var path=Shape(r,rad)){
                using(var fill=new SolidBrush(Color.FromArgb(242,16,17,22)))
                    g.FillPath(fill,path);
                using(var pen=new Pen(Color.FromArgb(205,source.accent),1.15f))
                    g.DrawPath(pen,path);
            }
            var ink=source==Sources.T3?Color.FromArgb(245,232,194):Crew.Mix(source.accent,Color.White,0.72f);
            Write(g,source.name,font,ink,new RectangleF(r.X,r.Y+0.9f,r.Width,r.Height),true);
            g.TextRenderingHint=old;
        }
    }
    internal static Bitmap Background(bool click,float scale){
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
                DrawGlowDot(g,dotX,ShadowTop+capH/2f,3f,click?Coral:Gold);
                if(click){
                    var pill=new RectangleF(dotX+12f,ShadowTop+8f,58f,20f);
                    using(var path=Shape(pill,10f))using(var fill=new SolidBrush(Color.FromArgb(34,Gold)))using(var pen=new Pen(Color.FromArgb(100,Gold),1f)){
                        g.FillPath(fill,path);g.DrawPath(pen,path);
                    }
                    Write(g,"Clicking",strong,GoldTop,new RectangleF(pill.X,pill.Y-0.5f,pill.Width,pill.Height+1f),true);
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
        TextRenderer.DrawText(g,Text,Font,Rectangle.Inflate(ClientRectangle,-14,-8),DeskStyle.Text,
            TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis);
    }
}

// Uppercase Direction A section heading with crisp hairline rule.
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
            if(Text=="Play")DeskStyle.DrawPlayCircle(g,cr,hot);
            else DeskStyle.DrawPauseCircle(g,cr,false,hot);
            return;
        }
        bool accent=Text=="Stop All"||Text=="Pause All"||Text=="Copy Reference"||Text=="Allow Once";
        bool danger=Text=="Block";
        var rect=new RectangleF(1f,1f,Width-3f,Height-3f);
        float rad=rect.Height/2f;
        if(accent)DeskStyle.DrawGoldButton(g,rect,rad,hot,down);
        else DeskStyle.DrawDarkButton(g,rect,rad,hot,down,danger?(Color?)DeskStyle.Coral:null);
        var ink=accent?DeskStyle.Ink:danger?DeskStyle.Coral:hot?DeskStyle.GoldTop:DeskStyle.Text;
        TextRenderer.DrawText(g,Text,Font,ClientRectangle,ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-8,-5),ink,accent?DeskStyle.Gold:DeskStyle.Surface);
    }
}

// Direction A rounded tile with modern pill toggle switch on the right.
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
        float swW=32f,swH=18f,swX=Width-swW-11f,swY=(Height-swH)/2f;
        var track=new RectangleF(swX,swY,swW,swH);
        if(Checked)DeskStyle.DrawGoldButton(g,track,swH/2f,hot,false);
        else DeskStyle.Box(g,track,swH/2f,Color.FromArgb(38,255,255,255),Color.FromArgb(28,255,255,255));
        float knob=12f,kx=Checked?swX+swW-knob-3f:swX+3f,ky=swY+(swH-knob)/2f;
        using(var kb=new SolidBrush(Checked?DeskStyle.Ink:Color.FromArgb(212,212,220)))
            g.FillEllipse(kb,kx,ky,knob,knob);
        var rect=new Rectangle(11,0,(int)(swX-16f),Height);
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
        foreach(ToolStripItem item in menu.Items){
            height+=item.Height+item.Margin.Vertical;
            if(item is ToolStripMenuItem)
                width=Math.Max(width,TextRenderer.MeasureText(item.Text,menu.Font).Width+84);
        }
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
        bool accent=e.Item.Text=="Stop All"||e.Item.Text=="Pause All"||e.Item.Text=="Resume All";
        Color tint=accent?DeskStyle.Gold:Color.White;
        DeskStyle.Box(e.Graphics,new RectangleF(2,1,e.Item.Width-5,e.Item.Height-2),9f,
            Color.FromArgb(accent?32:18,tint),Color.FromArgb(accent?85:0,tint));
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){
        var i=e.Item;
        bool pauseOrPlay=i.Text=="Stop All"||i.Text=="Pause All"||i.Text=="Resume All";
        Color ink=pauseOrPlay?DeskStyle.GoldTop:i.Selected?DeskStyle.Text:Color.FromArgb(228,228,234);
        var center=TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter;
        using(var icons=new Font("Segoe MDL2 Assets",10.5f)){
            TextRenderer.DrawText(e.Graphics,(string)i.Tag,icons,new Rectangle(7,0,28,i.Height),
                pauseOrPlay?DeskStyle.Gold:DeskStyle.Muted,center);
        }
        TextRenderer.DrawText(e.Graphics,i.Text,i.Font,new Rectangle(39,0,i.Width-45,i.Height),ink,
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
        DeskStyle.DrawGlowDot(g,16f,Height/2f,3.6f,color);
        TextRenderer.DrawText(g,Text,Font,new Rectangle(26,0,Width-30,Height),Checked?DeskStyle.Text:DeskStyle.Muted,TextFormatFlags.VerticalCenter);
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
        string next=enabled+"#"+string.Join("|",rows.ConvertAll(r=>r.client+"/"+r.label+"/"+r.surface+"/"+r.activity+"/"+r.pointer+"/"+r.stopped).ToArray())+"#"+string.Join("|",feed);
        if(next==signature)return;
        signature=next;SuspendLayout();
        foreach(Control old in Controls.Cast<Control>().ToList()){Controls.Remove(old);old.Dispose();}
        int y=0;
        if(rows.Count==0&&feed.Length==0){
            Controls.Add(new SessionRowView(null,"No active sessions","","",false,false){Left=0,Top=0,Width=Width,Height=48});
        }
        foreach(var row in rows){
            var view=new SessionRowView(row.source,row.label,row.surface,row.activity,row.pointer,row.stopped){Left=0,Top=y,Width=Width,Height=48,
                AccessibleName=row.Accessible,Selected=row.client==Selected};
            string client=row.client;var bound=row;
            view.Click+=(o,e)=>{Selected=client;foreach(var v in Controls.OfType<SessionRowView>())v.Selected=v==o;};
            Controls.Add(view);
            if(row.stopped){
                var resume=new DeskButton{Text="Play",Tag="circle",Left=Width-38,Top=y+11,Width=26,Height=26,AccessibleName="Play "+row.label+" "+row.surface};
                resume.Click+=(o,e)=>{if(Resume!=null)Resume(bound);};
                Controls.Add(resume);resume.BringToFront();
            }else if(enabled){
                var stop=new DeskButton{Text="Pause",Tag="circle",Left=Width-38,Top=y+11,Width=26,Height=26,AccessibleName="Pause "+row.label+" "+row.surface};
                stop.Click+=(o,e)=>{if(Stop!=null)Stop(bound);};
                Controls.Add(stop);stop.BringToFront();
            }
            y+=48;
        }
        foreach(var part in feed){
            string title,detail;DeskStyle.SplitFeed(part,out title,out detail);
            Controls.Add(new SessionRowView(null,title,"External",detail,false,false){Left=0,Top=y,Width=Width,Height=48});
            y+=48;
        }
        ResumeLayout();
    }
}
internal sealed class SessionRowView : Control {
    readonly Source source;readonly string label,surface,activity;readonly bool pointer,stopped;bool selected;
    internal bool Selected {get{return selected;}set{if(selected!=value){selected=value;Invalidate();}}}
    internal SessionRowView(Source source,string label,string surface,string activity,bool pointer,bool stopped){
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
        if(selected){
            Color accent=source!=null?source.accent:DeskStyle.Gold;
            DeskStyle.Box(g,new RectangleF(5,3,Width-10,Height-6),10f,Color.FromArgb(24,accent),Color.FromArgb(95,accent));
        }
        if(Top>0)using(var line=new Pen(Color.FromArgb(18,255,255,255)))g.DrawLine(line,12,0,Width-12,0);
        if(source==null&&surface==""){
            using(var body=DeskStyle.UiFont(12.5f))
                DeskStyle.Write(g,label,body,DeskStyle.Muted,new RectangleF(16,0,Width-32,Height));
            return;
        }
        // Real AI app logo inside a clean Direction A icon well.
        var well=new RectangleF(12,(Height-28)/2f,28,28);
        DeskStyle.Box(g,well,8f,Color.FromArgb(14,255,255,255),Color.Empty);
        var art=source!=null?Delivery.Art(source):Presence.orbIdle;
        if(art!=null)g.DrawImage(art,RectangleF.Inflate(well,-3f,-3f));
        float tx=well.Right+10f;
        float right=Width-48f;
        using(var nameFont=DeskStyle.UiFont(12.5f,FontStyle.Bold))
        using(var subFont=DeskStyle.UiFont(11.5f))
        using(var stateFont=DeskStyle.UiFont(11f,FontStyle.Bold)){
            string stateText=stopped?"Paused":pointer?"Acting":"Reading";
            float stateW=Math.Max(46f,DeskStyle.TextWidth(g,stateText,stateFont));
            DeskStyle.Write(g,stateText,stateFont,DeskStyle.StateInk(stateText),new RectangleF(right-stateW,0,stateW,Height));
            right-=stateW+8f;
            if(!String.IsNullOrEmpty(surface)){
                right-=14f;
                DeskStyle.DrawSurfaceGlyph(g,surface,right,(Height-12f)/2f,12f,Color.FromArgb(145,152,161));
                right-=8f;
            }
            float room=Math.Max(28f,right-tx);
            Color accent=source!=null?source.accent:label=="MeshCentral"?DeskStyle.Coral:DeskStyle.Gold;
            Color nameInk=stopped?Color.FromArgb(148,150,158):Crew.Mix(accent,Color.White,0.22f);
            DeskStyle.Write(g,label,nameFont,nameInk,new RectangleF(tx,6f,room,18f));
            DeskStyle.Write(g,activity,subFont,stopped?DeskStyle.Faint:DeskStyle.Muted,new RectangleF(tx,24f,room,17f));
        }
    }
}
internal sealed class BarHit {
    internal RectangleF area;
    internal string action,tip;
}
// What the Direction A pill shows. below: the pill sits at the top, so the drop list opens downward.
internal sealed class BarView {
    internal bool expanded,below,allHeld,cooling;
    internal string hover="",toast="",askSubject="",askRisk="",askAction="";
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
