using System;
using System.Drawing;
using System.Drawing.Drawing2D;

// Shared by both Windows presentations. All dimensions below use a 40-unit face.
internal static class Drift {
    static readonly int[] colors={0x5ca1ff,0xb689ff,0x2bd8ee,0x3fe0a3,0xff9855,0xff78bb,0xffd25c,0xff6c72};
    internal static Color Swatch(int index){
        index&=Int32.MaxValue;
        var c=Color.FromArgb(unchecked((int)0xff000000)|colors[index%8]);
        int shade=index/8;
        if(shade==0)return c;
        // Distinguish sessions in the same Chrome hue, including identical custom choices.
        // Each base color occupies its own 13 by 13 lattice. Keep variants
        // bright enough for the navy label even with 100 identical choices.
        int x=(shade*5)%13,y=shade/13%13;
        return Color.FromArgb(c.R+(c.R>210?-1:1)*x*3,c.G+(c.G>210?-1:1)*y*3,c.B);
    }
    static Color Blend(Color a,Color b,int n){
        return Color.FromArgb((a.R*(100-n)+b.R*n)/100,(a.G*(100-n)+b.G*n)/100,(a.B*(100-n)+b.B*n)/100);
    }
    internal static void Face(Graphics g,float cx,float cy,float diameter,Color ink,string expression,string badge,int seed,long ms,bool reduced){
        var save=g.Save();
        try{
            g.TranslateTransform(cx,cy);g.ScaleTransform(diameter/40,diameter/40);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            bool held=expression=="paused"||expression=="stopped";
            if(held)ink=Blend(ink,Color.FromArgb(79,89,121),52);
            for(int i=4;i>0;i--)using(var halo=new SolidBrush(Color.FromArgb(held?5:11,ink)))
                g.FillEllipse(halo,-20-i,-20-i,40+i*2,40+i*2);
            using(var path=new GraphicsPath()){
                path.AddEllipse(-20,-20,40,40);
                using(var b=new PathGradientBrush(path)){
                    b.CenterPoint=new PointF(-6,-14);
                    b.InterpolationColors=new ColorBlend{
                        Positions=new[]{0f,.13f,.53f,.88f,1f},
                        Colors=new[]{Blend(ink,Color.Black,20),ink,Blend(ink,Color.White,7),
                            Blend(ink,Color.White,42),Blend(ink,Color.White,85)}
                    };
                    g.FillPath(b,path);
                }
                using(var edge=new Pen(Color.FromArgb(120,Color.White),.85f))g.DrawPath(edge,path);
                using(var shine=new Pen(Color.FromArgb(212,Color.White),1.8f){StartCap=LineCap.Round,EndCap=LineCap.Round})
                    g.DrawBezier(shine,-14,-9,-12,-14,-6,-17,0,-16);
                using(var spark=new SolidBrush(Color.FromArgb(215,Color.White)))g.FillEllipse(spark,-5,-16,5,2.4f);
            }
            long t=(reduced?0:ms)+Math.Abs((long)seed%997)*37;
            float gaze=0;
            float y=0,eye=6,thick=5;
            switch(expression){
                case "reading":gaze=reduced?0:(float)Math.Sin(t/270d)*1.2f;break;
                case "thinking":eye=5;break;
                case "typing":eye=4;break;
                case "waiting":eye=3;break;
                case "approval":eye=8;y=-1;break;
                case "reconnecting":eye=1;thick=6;break;
                case "paused":case "stopped":eye=0;break;
            }
            if(!held&&!reduced&&t%(3150+Math.Abs(seed%1600))<105)eye=0;
            using(var p=new Pen(Color.FromArgb(15,23,49),thick){StartCap=LineCap.Round,EndCap=LineCap.Round}){
                foreach(int side in new[]{-1,1}){
                    float x=side*5.8f+gaze;
                    if(expression=="done"){p.Width=2.7f;g.DrawArc(p,x-3,-2,6,6,195,150);}
                    else if(eye==0){p.Width=2;g.DrawLine(p,x-2,y,x+2,y);}
                    else {
                        float dy=expression=="typing"&&!reduced?(float)Math.Sin(t/86d)*side:0;
                        g.DrawLine(p,x,y+dy-eye/2,x,y+dy+eye/2);
                    }
                }
            }
        }finally{g.Restore(save);}
        Badge(g,cx,cy,diameter,badge);
    }
    // Draw after adjacent faces so they cannot cover the status glyph.
    internal static void Badge(Graphics g,float cx,float cy,float diameter,string badge){
        if(String.IsNullOrEmpty(badge))return;
        var save=g.Save();
        try{
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float offset=diameter/2-7;
            g.TranslateTransform(cx+offset,cy+offset);
            g.ScaleTransform(.8f,.8f);
            bool warm=badge=="pointer"||badge=="approval"||badge=="recovery";
            var navy=Color.FromArgb(15,22,40);
            var fill=warm?Color.FromArgb(255,199,104):badge=="done"?Color.Aquamarine:Color.FromArgb(44,58,83);
            using(var edge=new SolidBrush(navy))g.FillEllipse(edge,-10,-10,20,20);
            using(var b=new SolidBrush(fill))g.FillEllipse(b,-8,-8,16,16);
            using(var p=new Pen(warm||badge=="done"?navy:Color.FromArgb(222,234,255),1.3f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}){
                switch(badge){
                    case "approval":p.Width=2;g.DrawLine(p,0,-4,0,1);g.DrawLine(p,0,4,0,4.1f);break;
                    case "pointer":g.FillPolygon(p.Brush,new[]{new Point(-4,-5),new Point(6,1),new Point(1,2),new Point(-1,6)});break;
                    case "desktop":g.DrawRectangle(p,-5,-4.5f,10,7);g.DrawLine(p,0,2.5f,0,4.5f);g.DrawLine(p,-2,4.5f,2,4.5f);break;
                    case "paused":p.Width=2;g.DrawLine(p,-2,-3,-2,3);g.DrawLine(p,2,-3,2,3);break;
                    case "done":g.DrawLines(p,new[]{new Point(-4,0),new Point(-1,3),new Point(4,-3)});break;
                    case "recovery":g.DrawArc(p,-4,-4,8,8,35,275);g.DrawLine(p,3,-5,3,-2);break;
                    default:g.DrawEllipse(p,-5,-5,10,10);g.DrawEllipse(p,-2,-5,4,10);g.DrawLine(p,-5,0,5,0);break;
                }
            }
        }finally{g.Restore(save);}
    }
}
