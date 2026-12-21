using System;
using System.Drawing;
using System.Runtime.InteropServices;

// Inter ships inside the helper (SIL Open Font License 1.1, assets/fonts/OFL.txt)
// so the owner surfaces match the extension. Falls back to Segoe UI.
static class Fonts {
    [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr data,uint size,IntPtr reserved,out uint count);
    static readonly System.Drawing.Text.PrivateFontCollection loaded=new System.Drawing.Text.PrivateFontCollection();
    static FontFamily regular,semibold;
    static Fonts(){
        try{
            foreach(var name in new[]{"Inter-Regular.ttf","Inter-SemiBold.ttf"}){
                byte[] bytes;
                using(var stream=typeof(Fonts).Assembly.GetManifestResourceStream(name)){
                    if(stream==null)continue;
                    bytes=new byte[stream.Length];
                    for(int read=0;read<bytes.Length;){int n=stream.Read(bytes,read,bytes.Length-read);if(n<=0)break;read+=n;}
                }
                // GDI+ draws the overlay; GDI draws WinForms controls. Both read
                // this memory for the life of the process, so it is never freed.
                IntPtr memory=Marshal.AllocCoTaskMem(bytes.Length);
                Marshal.Copy(bytes,0,memory,bytes.Length);
                loaded.AddMemoryFont(memory,bytes.Length);
                uint count;AddFontMemResourceEx(memory,(uint)bytes.Length,IntPtr.Zero,out count);
            }
            foreach(var family in loaded.Families){
                if(family.Name=="Inter")regular=family;
                else if(family.Name=="Inter SemiBold")semibold=family;
            }
        }catch{regular=semibold=null;}
    }
    internal static Font Make(float size,bool bold,GraphicsUnit unit){
        var family=bold?semibold??regular:regular;
        if(family==null)return new Font("Segoe UI",size,bold?FontStyle.Bold:FontStyle.Regular,unit);
        return new Font(family,size,bold&&semibold==null?FontStyle.Bold:FontStyle.Regular,unit);
    }
    internal static Font Ui(float px,bool bold){return Make(px,bold,GraphicsUnit.Pixel);}
    internal static Font Points(float pt,bool bold){return Make(pt,bold,GraphicsUnit.Point);}
}
