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
    internal const int ShadowX=10,ShadowTop=6,ShadowBottom=12;
    internal const int PillTop=ShadowTop,PillHeight=56;
    internal const int PillWidth=412,AskPillWidth=546;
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
    static void Circle(Graphics g,RectangleF r,Color top,Color bottom){
        using(var brush=new LinearGradientBrush(r,top,bottom,90f))
        using(var rim=new Pen(Color.FromArgb(64,Color.White),1)){
            g.FillEllipse(brush,r);g.DrawEllipse(rim,r);
        }
    }
    internal static void TaskCopy(Graphics g,AgentRow a,RectangleF r,Font title,Font sub){
        string state=a.Status;
        string prefix=a.label+" · "+Surfaces(a);
        Color accent=a.AllStopped||a.review?Gold:a.expression=="reconnecting"?Coral:state=="Thinking"?Muted:Emerald;
        Write(g,a.Heading,title,Text,new RectangleF(r.X,r.Y,r.Width,19));
        float suffix=Math.Min(r.Width,TextWidth(g,state,sub)+3);
        float w=Math.Min(r.Width-suffix-7,TextWidth(g,prefix,sub)-2);
        Write(g,prefix,sub,Muted,new RectangleF(r.X,r.Y+19,w+4,18));
        Write(g,"·",sub,Muted,new RectangleF(r.X+w,r.Y+19,7,18),true);
        Write(g,state,sub,accent,new RectangleF(r.X+w+7,r.Y+19,suffix,18));
    }
    internal static Bitmap Bar(List<AgentRow> agents,float scale,BarView view){
        var visible=DeskProjection.Visible(agents,Math.Max(1,view.capacity),view.offset);
        int hidden=agents.Count-visible.Count;
        int stride=31+(int)Math.Round(7*view.fan);
        bool idle=visible.Count==0,confirmation=view.terminal!=null;
        string text=view.message??(view.allHeld?"Stopped":"Idle");
        bool single=agents.Count==1&&!view.allHeld;
        int faces=idle?(text=="Idle"?52:text=="Stopped"?76:168):36+stride*(visible.Count-1);
        int copy=single?206:0;
        int width=22+faces+copy+44+(view.allHeld&&!idle?(view.message!=null?172:70):0)+(hidden>0?48:0)+(view.pending>1?48:0);
        if(confirmation)width=view.terminal=="All done"?116:164;
        var image=new Bitmap((int)Math.Ceiling((width+2*ShadowX)*scale),(int)Math.Ceiling(BarHeight(1)*scale),PixelFormat.Format32bppPArgb);
        view.hits.Clear();view.tips.Clear();
        using(var g=Graphics.FromImage(image))
        using(var font=Fonts.Ui(13,true))
        using(var small=Fonts.Ui(11,false))
        using(var glyph=new Pen(Ink,2){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round}){
            g.ScaleTransform(scale,scale);
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;g.SmoothingMode=SmoothingMode.AntiAlias;
            view.pillRect=new RectangleF(ShadowX,ShadowTop,width,PillHeight);
            DrawCapsule(g,view.pillRect,PillHeight/2f,false);
            float x=ShadowX+11,y=ShadowTop+10;
            if(confirmation){
                bool ok=view.terminal=="All done";
                Color tint=ok?Emerald:view.terminal=="Check result"||view.terminal=="Interrupted"||view.terminal=="Failed"?Coral:Muted;
                if(ok){
                    Circle(g,new RectangleF(x+2,y+6,24,24),Emerald,Color.FromArgb(99,213,180));
                    g.DrawLines(glyph,new[]{new PointF(x+9,y+18),new PointF(x+13,y+22),new PointF(x+20,y+14)});
                }
                Write(g,view.terminal,font,ok?Text:tint,new RectangleF(x+(ok?32:0),y,width-(ok?54:22),36),true);
                return image;
            }
            var hits=view.hits;
            hits.Add(new BarHit{area=RectangleF.Inflate(view.pillRect,-4,-4),action="expand",tip=view.expanded?"Collapse activity":"Show activity"});
            if(idle){
                Write(g,text,font,view.allHeld?Coral:Muted,new RectangleF(x,y,faces,36),true);x+=faces;
            }
            float origin=x;
            foreach(var a in visible){
                Drift.Face(g,x+18,y+18,36,a.Ink,view.allHeld?"stopped":a.Expression,null,a.Key.GetHashCode(),view.ms,view.reduced);
                hits.Add(new BarHit{area=new RectangleF(x,y,36,36),action="agent:"+a.Key,tip=a.Heading+" · "+a.label+" · "+a.detail});
                x+=stride;
            }
            x=origin;
            foreach(var a in visible){
                Drift.Badge(g,x+18,y+18,36,a.Badge(view.minimal));
                if(a.reviewId!=null)hits.Add(new BarHit{area=new RectangleF(x+19,y+19,20,20),action="review:"+a.reviewId,tip="Review "+a.label});
                x+=stride;
            }
            if(!idle)x+=36-stride;
            if(single){
                var r=new RectangleF(x+10,y,copy-10,36);
                TaskCopy(g,agents[0],r,font,small);
                view.tips.Add(new TextTip{area=r,x=r.X,text=agents[0].Accessible});
                x+=copy;
            }
            if(hidden>0){
                x+=10;
                var more=new RectangleF(x,y,36,36);
                Circle(g,more,Color.FromArgb(67,81,114),Color.FromArgb(22,31,55));
                Write(g,"+"+hidden,font,Text,more,true);
                hits.Add(new BarHit{area=more,action="expand",tip="Show all agents. Wheel or swipe to browse"});
                x+=38;
            }
            if(view.pending>1){
                x+=8;
                var bulk=new RectangleF(x,y,36,36);
                Circle(g,bulk,GoldTop,GoldBottom);
                for(int n=0;n<=6;n+=6)g.DrawLines(glyph,new[]{new PointF(x+7+n,y+18),new PointF(x+12+n,y+23),new PointF(x+22+n,y+13)});
                var count=new RectangleF(x+20,y+21,view.pending>=100?25:19,19);
                Box(g,count,10,Surface,Gold);
                using(var tiny=Fonts.Ui(9,true))Write(g,view.pending.ToString(),tiny,Gold,count,true);
                hits.Add(new BarHit{area=bulk,action="reviews",tip="Review pending requests"});
                x+=40;
            }
            x+=10;
            if(view.allHeld&&!idle){
                int span=view.message!=null?172:70;
                Write(g,text,font,Coral,new RectangleF(x,y,span-6,36),true);x+=span;
            }
            var control=new RectangleF(x,y+1,34,34);
            string action=view.allHeld?"resume":idle?"dismiss":"stop";
            if(view.allHeld){
                Circle(g,control,GoldTop,GoldBottom);
                using(var brush=new SolidBrush(Ink))g.FillPolygon(brush,new[]{new PointF(x+13,y+11),new PointF(x+24,y+18),new PointF(x+13,y+25)});
            }else if(idle){
                using(var p=new Pen(Muted,1.6f)){g.DrawLine(p,x+12,y+13,x+22,y+23);g.DrawLine(p,x+12,y+23,x+22,y+13);}
            }else{
                Circle(g,control,Color.FromArgb(255,165,156),Color.FromArgb(255,102,110));
                Box(g,new RectangleF(x+12,y+13,10,10),2,Color.FromArgb(93,12,25),Color.Empty);
            }
            hits.Add(new BarHit{area=RectangleF.Inflate(control,5,5),action=action,tip=view.allHeld?"Resume all":idle?"Close overlay":"Stop all · Esc"});
        }
        return image;
    }
    internal static Bitmap Context(float scale,bool bottom,int count,bool running,string focus,List<RosterHit> hits){
        hits.Clear();
        var labels=new[]{"Activity",bottom?"Move to top":"Move to bottom","Overlay settings","Stop all",running?"Stop all & close":"Close overlay"};
        var actions=new[]{"activity","move","settings","stop","dismiss"};
        const int w=256;
        int h=running?210:173;
        var image=new Bitmap((int)Math.Ceiling((w+ShadowX*2)*scale),(int)Math.Ceiling((h+ShadowTop+ShadowBottom)*scale),PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(image))
        using(var font=Fonts.Ui(13,false))
        using(var small=Fonts.Ui(11,false)){
            g.ScaleTransform(scale,scale);g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;g.SmoothingMode=SmoothingMode.AntiAlias;
            var card=new RectangleF(ShadowX,ShadowTop,w,h);
            DrawShadow(g,card,16,7,4);DrawCard(g,card,16);
            float y=card.Y+6;
            for(int i=0;i<5;i++){
                if(i==3){
                    using(var line=new Pen(Line))g.DrawLine(line,card.Left+14,y+6,card.Right-14,y+6);
                    y+=12;if(!running)continue;
                }
                var row=new RectangleF(card.Left+6,y,w-12,37);
                bool danger=running&&i>=3;
                var tint=danger?Coral:Muted;
                if(focus==actions[i])Box(g,row,10,Color.FromArgb(26,tint),Color.FromArgb(90,tint));
                float x=row.X+20,cy=row.Y+18.5f;
                using(var pen=new Pen(tint,1.35f){StartCap=LineCap.Round,EndCap=LineCap.Round}){
                    if(i==0){
                        using(var rect=Shape(new RectangleF(x-6,cy-5.5f,12,11),2))g.DrawPath(pen,rect);
                        g.DrawLine(pen,x-3,cy-2,x+3,cy-2);g.DrawLine(pen,x-3,cy+1,x,cy+1);
                    }else if(i==1){
                        g.DrawLine(pen,x-5,cy-5.5f,x+5,cy-5.5f);g.DrawLine(pen,x-5,cy+5.5f,x+5,cy+5.5f);
                        Chevron(g,x,cy-2,true,tint,2,1.2f);Chevron(g,x,cy+2,false,tint,2,1.2f);
                    }else if(i==2){
                        for(int j=-1;j<=1;j++){
                            g.DrawLine(pen,x-6,cy+4*j,x+6,cy+4*j);
                            Box(g,new RectangleF(x+(j==0?-4:1),cy+4*j-1.4f,3,3),1,Surface,tint);
                        }
                    }else if(i==3)Box(g,new RectangleF(x-5,cy-5,10,10),2,tint,Color.Empty);
                    else{g.DrawLine(pen,x-4,cy-4,x+4,cy+4);g.DrawLine(pen,x+4,cy-4,x-4,cy+4);}
                }
                Write(g,labels[i],font,danger?Coral:Text,new RectangleF(x+19,y,169,37));
                Write(g,i==0&&count>0?count.ToString():i==3?"Esc":"",small,Muted,new RectangleF(row.Right-38,y,28,37),true);
                hits.Add(new RosterHit{area=row,action=actions[i],choice=labels[i],name=labels[i]});
                y+=37;
            }
        }
        return image;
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
            string name=String.IsNullOrEmpty(Presence.cursorTask)?source.name:Presence.cursorTask;
            float w=Math.Min(190,TextWidth(g,name,font)+15);
            var r=new RectangleF(flip?x-w:x,y,w,21f);
            DrawShadow(g,r,10.5f,layers:3,yOffset:1.5f);
            Box(g,r,10.5f,Presence.cursorColor.IsEmpty?Crew.Get(source).Color:Presence.cursorColor,Color.FromArgb(96,255,255,255));
            Write(g,name,font,Crew.Ink,RectangleF.Inflate(r,-4,0),true);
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
                Drift.Face(g,ShadowX+20,ShadowTop+capH/2f,22,tint,"working","",0,0,true);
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
        string next=Height+"#"+width+"#"+enabled+"#"+string.Join("|",rows.ConvertAll(r=>r.client+"/"+r.ink.ToArgb()+"/"+r.label+"/"+r.surface+"/"+r.activity+"/"+r.pointer+"/"+r.stopped).ToArray())+"#"+string.Join("|",feed);
        if(next==signature)return;
        signature=next;SuspendLayout();
        foreach(Control old in Controls.Cast<Control>().ToList()){Controls.Remove(old);old.Dispose();}
        int y=0;
        if(rows.Count==0&&feed.Length==0){
            Controls.Add(new SessionRowView(null,"No active sessions","","",false,false){Left=0,Top=0,Width=width,Height=rowHeight});
        }
        foreach(var row in rows){
            var view=new SessionRowView(row.source,String.IsNullOrEmpty(row.title)?row.activity:row.title,row.surface,row.label+" · "+row.activity,row.pointer,row.stopped,row.colorKey,row.ink){Left=0,Top=y,Width=width,Height=rowHeight,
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
    readonly Color tint;
    internal SessionRowView(Source source,string label,string surface,string activity,bool pointer,bool stopped,string colorKey=null,Color ink=default(Color)){
        tint=ink.IsEmpty?(source!=null?Crew.Get(source,colorKey).Color:DeskStyle.Gold):ink;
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
            Color accent=tint;
            DeskStyle.Box(g,new RectangleF(5,3,w-10,42),10f,Color.FromArgb(24,accent),Color.FromArgb(95,accent));
        }
        if(Top>0)using(var line=new Pen(Color.FromArgb(18,255,255,255)))g.DrawLine(line,12,0,w-12,0);
        if(source==null&&surface==""){
            using(var body=DeskStyle.UiFont(12.5f))
                DeskStyle.Write(g,label,body,DeskStyle.Muted,new RectangleF(16,0,w-32,48));
            return;
        }
        Drift.Face(g,24,24,26,tint,stopped?"paused":"working",pointer?"pointer":"",0,0,true);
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
    internal bool expanded,below,allHeld,cooling,minimal,reduced;
    internal int capacity=7,offset,pending,collapse;
    internal long ms;
    internal float fan;
    internal string message,terminal;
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
