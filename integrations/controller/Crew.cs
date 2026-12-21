// Direction A Keebzy orb, orbiting agent dots, and vector icons.
// The soft gold orb with Keebzy's eyes sits above the pill; each other agent orbits it
// as a colored dot (pulsing gold when it needs the owner).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;

internal static class Crew {
    internal static Color Mix(Color a,Color b,float t){
        return Color.FromArgb((int)Math.Round(a.R+(b.R-a.R)*t),(int)Math.Round(a.G+(b.G-a.G)*t),(int)Math.Round(a.B+(b.B-a.B)*t));
    }
    internal static Color Orb(string state){
        switch(state){
            case "Acting":return Color.FromArgb(0x82,0xe2,0xc1);
            case "Reading":return Color.FromArgb(0xc9,0xcd,0xd4);
            case "Review":return Color.FromArgb(0xf3,0xdf,0xae);
            case "Stopped":case "Paused":return Color.FromArgb(0x5d,0x5f,0x65);
            default:return Color.FromArgb(0xa1,0xa1,0xa8);
        }
    }
    // Whether the orb or its orbiting dots should animate.
    internal static bool Animated(IList<AgentRow> agents,bool reduced){
        if(reduced||agents==null||agents.Count==0)return false;
        foreach(var a in agents)if(!a.AllStopped)return true;
        return false;
    }
    // Draw the soft glowing Keebzy gold orb (46px diameter) and orbiting agent dots centered at (cx, cy).
    internal static void DrawOrb(Graphics g,float cx,float cy,float phase,IList<AgentRow> agents,AgentRow front,bool reduced){
        bool active=front!=null&&!front.AllStopped;
        if(!active&&agents!=null)foreach(var a in agents)if(!a.AllStopped){active=true;break;}
        bool still=reduced||!active;
        var saved=g.Save();
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(cx,cy);

        Color baseGold=active?DeskStyle.Gold:Color.FromArgb(0x7d,0x7f,0x86);
        Color hiGold=active?Color.FromArgb(0xff,0xfa,0xf0):Color.FromArgb(0xc8,0xca,0xd0);
        Color midGold=active?Color.FromArgb(0xf3,0xdf,0xae):Color.FromArgb(0x96,0x98,0xa0);
        Color deepGold=active?Color.FromArgb(0x8a,0x65,0x22):Color.FromArgb(0x3f,0x41,0x47);

        // Soft outer radial glow when active.
        if(active){
            float breathe=still?0f:(float)Math.Sin(phase*1.8)*1.5f;
            float gr=31f+breathe;
            using(var path=new GraphicsPath()){
                path.AddEllipse(-gr,-gr,gr*2f,gr*2f);
                using(var pgb=new PathGradientBrush(path)){
                    pgb.CenterColor=Color.FromArgb(105,DeskStyle.Gold);
                    pgb.SurroundColors=new[]{Color.FromArgb(0,DeskStyle.Gold)};
                    pgb.FocusScales=new PointF(0.28f,0.28f);
                    g.FillPath(pgb,path);
                }
            }
        }

        // Three soft overlapping morphing cloud layers for an organic, fluffy edge.
        DrawCloudLayer(g,still?0f:phase*0.55f,22.5f,20.8f,active?76:48,baseGold,midGold,deepGold);
        DrawCloudLayer(g,still?1.2f:-phase*0.42f+1.2f,21.5f,22.8f,active?108:70,midGold,baseGold,deepGold);

        // Core luminous sphere with warm top-left highlight.
        float coreR=20.2f;
        float wobbleX=still?0f:(float)Math.Sin(phase*1.3)*0.7f;
        float wobbleY=still?0f:(float)Math.Cos(phase*1.1)*0.7f;
        var coreRect=new RectangleF(-coreR+wobbleX,-coreR+wobbleY,coreR*2f,coreR*2f);
        using(var path=new GraphicsPath()){
            path.AddEllipse(coreRect);
            using(var pgb=new PathGradientBrush(path)){
                pgb.CenterPoint=new PointF(-6.5f+wobbleX,-7.5f+wobbleY);
                pgb.CenterColor=hiGold;
                pgb.InterpolationColors=new ColorBlend{
                    Colors=new[]{deepGold,baseGold,midGold,hiGold},
                    Positions=new[]{0f,0.44f,0.78f,1f}
                };
                g.FillPath(pgb,path);
            }
            // Subtle warm rim sheen.
            using(var rim=new Pen(Color.FromArgb(active?85:45,hiGold),1.1f))
                g.DrawEllipse(rim,RectangleF.Inflate(coreRect,-0.5f,-0.5f));
        }

        // Keebzy's eyes: calm rounded capsules that blink gently, or sleepy slits when everyone is paused.
        float eyeH=active?7.6f:2.0f;
        if(!still){
            double cycle=(phase/5.5)%1.0;
            if(cycle>0.945&&cycle<0.975){
                float blinkT=(float)Math.Sin((cycle-0.945)/0.03*Math.PI);
                eyeH=Math.Max(1.4f,7.6f*(1f-0.86f*blinkT));
            }
        }
        float eyeY=active?1.5f-eyeH/2f:2.0f;
        using(var eyeBrush=new SolidBrush(Color.FromArgb(0x1a,0x14,0x08))){
            foreach(float ex in new[]{-5.8f,1.2f}){
                var er=new RectangleF(ex,eyeY,4.6f,eyeH);
                using(var ep=DeskStyle.Shape(er,Math.Min(2.3f,eyeH/2f)))g.FillPath(eyeBrush,ep);
            }
        }

        // Orbiting agent dots (every agent other than the front agent, capped at 8 visible dots).
        if(agents!=null&&agents.Count>1){
            var others=new List<AgentRow>();
            foreach(var a in agents)if(a!=front)others.Add(a);
            int count=Math.Min(8,others.Count);
            float baseAngle=still?-(float)(Math.PI/2.0):-(float)(Math.PI/2.0)+phase*(float)(Math.PI*2.0/18.0);
            float orbitR=31f;
            for(int i=0;i<count;i++){
                var a=others[i];
                float ang=baseAngle+i*(float)(Math.PI*2.0/count);
                float dx=(float)Math.Cos(ang)*orbitR;
                float dy=(float)Math.Sin(ang)*orbitR;
                bool live=!a.AllStopped;
                bool need=live&&(a.review||a.question);
                Color dotColor=!live?Color.FromArgb(0x5d,0x5f,0x65):need?DeskStyle.Gold:a.source.accent;
                if(need){
                    float pulse=still?0.6f:(float)(0.5+0.5*Math.Sin(phase*3.9));
                    float hr=5.5f+pulse*3.2f;
                    using(var halo=new SolidBrush(Color.FromArgb((int)(95*(1f-pulse*0.4f)),DeskStyle.Gold)))
                        g.FillEllipse(halo,dx-hr,dy-hr,hr*2f,hr*2f);
                }else if(live){
                    using(var halo=new SolidBrush(Color.FromArgb(72,dotColor)))
                        g.FillEllipse(halo,dx-5.6f,dy-5.6f,11.2f,11.2f);
                }
                using(var dot=new SolidBrush(dotColor))
                    g.FillEllipse(dot,dx-3.4f,dy-3.4f,6.8f,6.8f);
            }
        }

        g.Restore(saved);
    }
    static void DrawCloudLayer(Graphics g,float angle,float rx,float ry,int alpha,Color inner,Color mid,Color edge){
        var s=g.Save();
        g.RotateTransform(angle*57.2958f);
        using(var path=new GraphicsPath()){
            path.AddEllipse(-rx,-ry,rx*2f,ry*2f);
            using(var pgb=new PathGradientBrush(path)){
                pgb.CenterColor=Color.FromArgb(alpha,inner);
                pgb.SurroundColors=new[]{Color.FromArgb(0,edge)};
                pgb.FocusScales=new PointF(0.45f,0.45f);
                g.FillPath(pgb,path);
            }
        }
        g.Restore(s);
    }
    // Compatibility wrapper used by unit/preview harnesses.
    internal static void Draw(Graphics g,RectangleF box,IList<AgentRow> agents,float phase,bool reduced){
        float cx=box.X+box.Width/2f,cy=box.Y+box.Height/2f;
        float k=Math.Min(box.Width/76f,box.Height/76f);
        var s=g.Save();
        g.TranslateTransform(cx,cy);g.ScaleTransform(k,k);
        var front=agents!=null&&agents.Count>0?agents[0]:null;
        DrawOrb(g,0f,0f,phase,agents,front,reduced);
        g.Restore(s);
    }
}
