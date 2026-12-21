// Managed presentation reads the same eight Chrome color names and atomic JSON
// records as the native host. A color key never grants identity or permissions.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

internal static class Crew {
    internal static readonly string[] Palette={"blue","purple","cyan","green","orange","pink","yellow","red"};
    internal static readonly Color[] Colors={Color.FromArgb(92,161,255),Color.FromArgb(182,137,255),
        Color.FromArgb(43,216,238),Color.FromArgb(63,224,163),Color.FromArgb(255,152,85),
        Color.FromArgb(255,120,187),Color.FromArgb(255,210,92),Color.FromArgb(255,108,114)};
    internal static readonly Color Ink=Color.FromArgb(9,14,26);
    internal static Color Mix(Color a,Color b,float t){
        return Color.FromArgb((int)Math.Round(a.R+(b.R-a.R)*t),(int)Math.Round(a.G+(b.G-a.G)*t),(int)Math.Round(a.B+(b.B-a.B)*t));
    }
    internal static bool Animated(IList<AgentRow> agents,bool reduced){
        return !reduced&&agents!=null&&agents.Any(a=>!a.AllStopped&&a.routes.Any(r=>r.active));
    }
    static readonly Dictionary<string,Color> assigned=new Dictionary<string,Color>();
    static readonly Dictionary<string,string> choices=new Dictionary<string,string>();
    static readonly Random random=new Random();
    static int next=random.Next(8);
    internal static void Shuffle(){
        foreach(var key in choices.Where(x=>x.Value==null).Select(x=>x.Key).ToList())assigned.Remove(key);
        next=(next+random.Next(1,8))%8;
    }
    internal static string Hex(string key){
        Color c;
        return key!=null&&assigned.TryGetValue(key,out c)?"#"+(c.ToArgb()&0xffffff).ToString("X6"):null;
    }
    internal static void Assign(List<AgentRow> agents,bool randomize){
        var used=new HashSet<int>();
        var ordered=agents.OrderBy(a=>a.ColorPreference.chosen==null).ThenByDescending(a=>assigned.ContainsKey(a.Key)).ToList();
        foreach(var a in ordered){
            var pref=a.ColorPreference;Color c;string choice;
            if(assigned.TryGetValue(a.Key,out c)&&choices.TryGetValue(a.Key,out choice)&&choice==pref.chosen&&used.Add(c.ToArgb())){a.ink=c;continue;}
            int index=pref.chosen!=null||!randomize?Array.IndexOf(Palette,pref.chosen??pref.auto):next++%8;
            c=Colors[index];
            for(int n=1;used.Contains(c.ToArgb());n++){
                // Custom colors retain their hue, with a distinct nearby shade.
                int step=pref.chosen==null?n/8:n,hue=pref.chosen==null?(index+n)%8:index;
                c=Drift.Swatch(hue+8*step);
                if(step>=169){
                    // Beyond the 169-shade lattice keep making progress for
                    // pathological catalogs with many more than 100 sessions.
                    int extra=step/169;
                    c=Color.FromArgb(c.R,c.G,Math.Abs(c.B-extra)%256);
                }
            }
            used.Add(c.ToArgb());assigned[a.Key]=a.ink=c;choices[a.Key]=pref.chosen;
        }
        if(assigned.Count>512)foreach(var k in assigned.Keys.Where(k=>!agents.Any(a=>a.Key==k)).ToList()){assigned.Remove(k);choices.Remove(k);}
    }
    internal sealed class Preference {
        public string label,agent,auto,chosen;
        internal DateTime checkedAt;
        internal string path;
        internal Color Color {get{return Colors[Array.IndexOf(Palette,chosen??auto)];}}
    }
    static readonly Dictionary<string,Preference> cache=new Dictionary<string,Preference>();
    static string Key(string label){
        using(var hash=SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(label.Trim().ToLowerInvariant()))).Replace("-","").ToLowerInvariant();
    }
    static string Label(Source source){
        switch(source.id){
            case "t3":return "T3 Code";
            case "gemini":return "Gemini CLI";
            case "copilot":return "VS Code";
            default:return source.name;
        }
    }
    // The path comes from enrollment, never a request. The renderer also runs
    // without a catalog, in which case the per-user default is used.
    static string Folder(Source source){
        string exe=source.browserImage;
        string root=!String.IsNullOrEmpty(exe)&&Path.IsPathRooted(exe)&&
            String.Equals(Path.GetFileName(exe),"keebzy.exe",StringComparison.OrdinalIgnoreCase)?
            Path.GetDirectoryName(exe):Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Keebzy");
        return Path.Combine(root,"state","colors");
    }
    static Preference Read(string path,string key){
        try{
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(file)){
                if(file.Length>4096)return null;
                var p=new JavaScriptSerializer().Deserialize<Preference>(reader.ReadToEnd());
                if(p==null||String.IsNullOrWhiteSpace(p.label)||Key(p.label)!=key||!Palette.Contains(p.auto))return null;
                if(!Palette.Contains(p.chosen))p.chosen=null;
                return p;
            }
        }catch{return null;}
    }
    internal static Preference Get(Source source,string key=null){
        string label=Label(source);
        if(key==null||key.Length!=64||key.Any(c=>!Uri.IsHexDigit(c)))key=Key(label);
        string path=Path.Combine(Folder(source),key+".json");
        Preference p;
        var now=DateTime.UtcNow;
        if(cache.TryGetValue(path,out p)&&(now-p.checkedAt).TotalMilliseconds<400)return p;
        p=Read(path,key);
        if(p==null){
            // A fresh Chrome session may still be allocating its record. Do not
            // create a record for a different label under the requested hash.
            string fallback=Key(label);
            if(key!=fallback)return Get(source,fallback);
            p=new Preference{label=label,agent=label.ToLowerInvariant(),auto=Palette[Convert.ToInt32(key.Substring(0,2),16)%Palette.Length]};
        }
        p.checkedAt=now;p.path=path;
        if(cache.Count>=128)cache.Clear();
        cache[path]=p;
        return p;
    }
    internal static bool Choose(Preference p,string choice){
        if(choice!=null&&!Palette.Contains(choice))return false;
        string tmp=Path.Combine(Path.GetDirectoryName(p.path),Guid.NewGuid().ToString("N")+".tmp");
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(p.path));
            var current=Read(p.path,Key(p.label))??p;
            var body=new {label=current.label,agent=current.label.Trim().ToLowerInvariant(),auto=current.auto,chosen=choice,
                updated_ms=(DateTime.UtcNow.Ticks-621355968000000000L)/10000L};
            File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(body),new UTF8Encoding(false));
            if(File.Exists(p.path))File.Replace(tmp,p.path,null);
            else File.Move(tmp,p.path);
            cache.Remove(p.path);
            return true;
        }catch{return false;}
        finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch{}}
    }
}
