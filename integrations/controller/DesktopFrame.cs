// Non-overlapping strips keep the middle of the screen out of the composition surface.
// Their pixels are built once per display configuration and reused across leases.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Windows.Forms;

internal sealed class DesktopFrame : IDisposable {
    internal static Color Tint(string mode){
        return mode=="Muse"?Sources.Muse.accent:mode=="Violet"?Color.FromArgb(126,89,255):mode=="Teal"?Color.FromArgb(0,186,176):mode=="Blue"?Color.FromArgb(23,118,255):Color.FromArgb(227,201,143);
    }
    sealed class Strip : IDisposable {
        internal PresenceWindow window;
        internal Bitmap image;
        internal Point origin;
        public void Dispose(){window.Dispose();image.Dispose();}
    }
    readonly List<Strip> strips=new List<Strip>();
    readonly Rectangle[] geometry;
    internal readonly string mode;
    int opacity=-1;
    internal bool FullyShown { get { return opacity==255; } }
    internal static Bitmap Glow(Rectangle local,Size screen,float scale,Color color){
        int w=local.Width,h=local.Height;
        var bmp=new Bitmap(w,h,PixelFormat.Format32bppPArgb);
        int[] pixels=new int[w*h];
        // Two solid gold pixels, bronze contrast over light windows and a soft inner falloff.
        // A radial corner term avoids a visible diagonal join between strips.
        int depth=(int)Math.Ceiling(40*scale);
        var fall=new double[depth+1];var core=new double[depth+1];
        for(int d=0;d<depth;d++){
            double u=d/scale;
            fall[d]=u<2?1:.7*Math.Pow((40-u)/38,2.6)+.17*Math.Exp(-(u-2)/5);
            core[d]=Math.Exp(-u/1.7);
        }
        for(int y=0,i=0;y<h;y++)for(int x=0;x<w;x++,i++){
            int px=local.X+x,py=local.Y+y;
            int dx=Math.Min(depth,Math.Min(px,screen.Width-1-px)),dy=Math.Min(depth,Math.Min(py,screen.Height-1-py));
            double k=1-(1-fall[dx])*(1-fall[dy]);
            double shine=.53*Math.Max(core[dx],core[dy])+.16*fall[dx]*fall[dy];
            int a=(int)Math.Round(249*k);
            if(color.R==227&&color.G==201&&color.B==143){
                double edge=Math.Min(dx,dy)/scale;
                Color warm=edge<2?Color.FromArgb(255,221,157):edge<4?Color.FromArgb(150,103,42):Color.FromArgb(205,158,78);
                pixels[i]=(a<<24)|((warm.R*a/255)<<16)|((warm.G*a/255)<<8)|(warm.B*a/255);
                continue;
            }
            int r=(int)((color.R+(202-color.R)*shine)*a/255);
            int g=(int)((color.G+(246-color.G)*shine)*a/255);
            int b=(int)((color.B+(255-color.B)*shine)*a/255);
            pixels[i]=(a<<24)|(r<<16)|(g<<8)|b;
        }
        var data=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,bmp.PixelFormat);
        try{Marshal.Copy(pixels,0,data.Scan0,pixels.Length);}finally{bmp.UnlockBits(data);}
        return bmp;
    }
    internal DesktopFrame(string color,bool recordable=true,string title="Keebzy edge"){
        mode=color;
        var screens=Screen.AllScreens;
        geometry=new Rectangle[screens.Length];
        try{
            for(int n=0;n<screens.Length;n++){
                var b=geometry[n]=screens[n].Bounds;
                float scale=Presence.Dpi(b.Location);
                int t=Math.Min((int)Math.Ceiling(40*scale),Math.Min(b.Height,b.Width)/4);
                var areas=new[]{new Rectangle(0,0,b.Width,t),new Rectangle(0,b.Height-t,b.Width,t),
                    new Rectangle(0,t,t,b.Height-2*t),new Rectangle(b.Width-t,t,t,b.Height-2*t)};
                for(int i=0;i<areas.Length;i++){
                    var a=areas[i];
                    var strip=new Strip{origin=new Point(b.Left+a.X,b.Top+a.Y),image=Glow(a,b.Size,scale,Tint(mode)),
                        window=new PresenceWindow(true,recordable:recordable){Text=title+" "+n+" "+i}};
                    strips.Add(strip);
                }
            }
        }catch{Dispose();throw;}
    }
    internal bool Current(){
        var screens=Screen.AllScreens;
        if(screens.Length!=geometry.Length)return false;
        for(int n=0;n<geometry.Length;n++)if(geometry[n]!=screens[n].Bounds)return false;
        return true;
    }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    internal void Show(int level){
        // A newly shown topmost app can cover visible strips. Reassert their
        // stacking order on a new command, without a hide/repaint cycle.
        if(opacity==level){
            if(level!=0)foreach(var s in strips)
                if(!SetWindowPos(s.window.Handle,new IntPtr(-1),0,0,0,0,0x213))throw new InvalidOperationException();
            return;
        }
        opacity=level;
        foreach(var s in strips){
            if(level==0){s.window.Hide();continue;}
            s.window.PaintAt(s.image,s.origin,(byte)level);
            if(!s.window.Visible)throw new InvalidOperationException();
        }
    }
    public void Dispose(){foreach(var s in strips)s.Dispose();strips.Clear();}
}
