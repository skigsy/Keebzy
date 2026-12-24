// Source registry and connection attribution. sources.json (v2) beside the executable
// is authoritative. The built-in catalog below is the fallback and matches the shipped
// file (SessionTests compares them). Matching rules, icons, open targets and resume
// behaviors are a small closed set of mechanisms in code; each agent type is
// configuration that picks among them. The scheduler has no per-source preference.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// Where a source's footer tile and open-type Resume go.
//   thread: a channel resolves the thread's own link   url: https page in Chrome
//   app: launch an executable                          protocol: a registered link scheme
internal sealed class OpenTarget {
    internal string kind="",app="",url="",image="",channel="";
}
internal sealed class Source {
    internal readonly string id,name,accessible;internal readonly Color accent;
    // match: adapter (an adapter image plus a UUID client, optionally under a host app),
    // workstation (the enrolled executor, request ID = PID), image (an exact executable),
    // fixture, fallback.
    internal string match="fallback",matchImage="",browserImage="",matchRoute="",matchClient="",matchHost="",primaryHost="";
    internal string ownerLauncher="",ownerProvider="",launcherDigest="",routeDigest="";
    internal string iconKind="monogram",iconImage="",glyph="";
    internal OpenTarget open;
    // resume: message (fixed text through a channel), open (reuse the open target), release.
    internal string resume="release",channel="";
    internal string endKind="",endChannel="",endText="";
    internal readonly Dictionary<string,string> text=new Dictionary<string,string>(StringComparer.Ordinal);
    internal Source(string id,string name,string accessible,Color accent){this.id=id;this.name=name;this.accessible=accessible;this.accent=accent;}
    internal string ResumeText(string route){
        string s;
        if(text.TryGetValue(route??"",out s))return s;
        return text.TryGetValue("all",out s)?s:"Resume control.";
    }
    internal string OpenLabel {get{
        if(open==null)return "";
        return open.kind=="thread"?"Open thread in "+(open.app==""?name:open.app):"Open "+name+(open.app!=""&&open.app!=name?" in "+open.app:"");
    }}
}
internal sealed class Channel {
    internal string id="",cli="",link="",linkFrom="";
}
internal static class Sources {
    internal static Source T3,Muse,Unknown,LocalTest,Claude,Codex,Gemini,Antigravity,Copilot;
    internal static Source[] All;
    internal static readonly Dictionary<string,Channel> Channels=new Dictionary<string,Channel>(StringComparer.Ordinal);
    internal static string Product="Keebzy",LoadNote="";
    internal static bool AllowKvm;
    internal static string ActivityPath="",ActivitySchema="",SessionsPath="",SessionsSchema="";
    static string FeedPath(Dictionary<string,object> options,string key,string schema){
        var raw=Str(options,key);
        if(raw==""&&schema=="")return "";
        var absolute=Expand(raw);
        if(!Regex.IsMatch(absolute,@"^[a-zA-Z]:[\\/]")||absolute.Contains("%")||
           !absolute.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||
           !Regex.IsMatch(schema,@"^[a-zA-Z0-9./_-]{1,100}$"))throw new InvalidDataException(key);
        return Path.GetFullPath(absolute);
    }
    static Sources(){
        string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"sources.json");
        string why="";
        try{if(File.Exists(file)&&Apply(File.ReadAllText(file),out why))return;}catch(Exception e){why=e.GetType().Name;}
        string note=why;
        if(!Apply(Builtin,out why))throw new InvalidDataException("Built-in source catalog: "+why);
        LoadNote="Using the built-in source catalog"+(note==""?"":" ("+note+")");
    }
    // The shipped sources.json, embedded at build time. A broken edit beside the exe falls back to it.
    internal static string Builtin {get{
        using(var stream=typeof(Sources).Assembly.GetManifestResourceStream("sources.json"))
        using(var reader=new StreamReader(stream,Encoding.UTF8))return reader.ReadToEnd();
    }}
    static readonly HashSet<string> MatchKinds=new HashSet<string>{"adapter","workstation","image","fixture","fallback"},
        IconKinds=new HashSet<string>{"app-image","file","resource","glyph","monogram"},
        OpenKinds=new HashSet<string>{"thread","url","app","protocol"},
        ResumeKinds=new HashSet<string>{"message","open","release"};
    static string Str(Dictionary<string,object> m,string k,int max=400){
        object v;if(m==null||!m.TryGetValue(k,out v)||v==null)return "";
        var s=v as string;if(s==null||s.Length>max)throw new InvalidDataException(k);
        return s;
    }
    static Dictionary<string,object> Obj(Dictionary<string,object> m,string k){
        object v;return m!=null&&m.TryGetValue(k,out v)?v as Dictionary<string,object>:null;
    }
    // Validate the whole document before replacing anything. Any error keeps the built-in catalog.
    internal static bool Apply(string json,out string why){
        why="";
        try{
            var doc=new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=8}.DeserializeObject(json) as Dictionary<string,object>;
            if(doc==null)throw new InvalidDataException("document");
            object version;doc.TryGetValue("version",out version);
            if(!(version is int)||(int)version!=2)throw new InvalidDataException("version");
            var list=(doc["sources"] as object[]??new object[0]).Cast<Dictionary<string,object>>().ToList();
            if(list.Count<2||list.Count>32)throw new InvalidDataException("sources");
            var made=new List<Source>();
            foreach(var e in list){
                string id=Str(e,"id",24),name=Str(e,"name",16),accessible=Str(e,"accessible",40),accent=Str(e,"accent",7);
                if(!Regex.IsMatch(id,"^[a-z0-9-]{1,24}$")||made.Any(x=>x.id==id))throw new InvalidDataException("id "+id);
                if(name.Trim()==""||!Regex.IsMatch(accent,"^#[0-9A-Fa-f]{6}$"))throw new InvalidDataException("source "+id);
                var s=new Source(id,name,accessible==""?name:accessible,Color.FromArgb(
                    int.Parse(accent.Substring(1,2),NumberStyles.HexNumber),int.Parse(accent.Substring(3,2),NumberStyles.HexNumber),int.Parse(accent.Substring(5,2),NumberStyles.HexNumber)));
                var match=Obj(e,"match");
                s.match=Str(match,"kind",20);s.matchImage=Str(match,"image");s.matchRoute=Str(match,"route",20);
                s.browserImage=Str(match,"browserImage");
                if(s.browserImage!=""&&(s.match!="adapter"||!AbsoluteExe(s.browserImage)||!AbsoluteExe(s.matchImage)))throw new InvalidDataException("adapter paths "+id);
                s.matchClient=Str(match,"client",10);s.matchHost=Str(match,"host");s.primaryHost=Str(match,"primaryHost");
                s.ownerLauncher=Str(match,"ownerLauncher");s.ownerProvider=Str(match,"ownerProvider");
                s.launcherDigest=Str(match,"launcherDigest",64);s.routeDigest=Str(match,"routeDigest",64);
                if(!MatchKinds.Contains(s.match))throw new InvalidDataException("match "+id);
                if((s.match=="adapter"||s.match=="image"||s.match=="workstation")&&s.matchImage=="")throw new InvalidDataException("match image "+id);
                if(s.match=="workstation"&&s.matchRoute=="")throw new InvalidDataException("match route "+id);
                var icon=Obj(e,"icon");
                s.iconKind=icon==null?"monogram":Str(icon,"kind",20);s.iconImage=Str(icon,"image");s.glyph=Str(icon,"glyph",20);
                if(!IconKinds.Contains(s.iconKind))throw new InvalidDataException("icon "+id);
                var open=Obj(e,"open");
                if(open!=null){
                    s.open=new OpenTarget{kind=Str(open,"kind",20),app=Str(open,"app",24),url=Str(open,"url",300),image=Str(open,"image"),channel=Str(open,"channel",24)};
                    if(!OpenKinds.Contains(s.open.kind))throw new InvalidDataException("open "+id);
                    if(s.open.kind=="url"&&!SafeWeb(s.open.url))throw new InvalidDataException("open url "+id);
                    if(s.open.kind=="protocol"&&!SafeProtocol(s.open.url))throw new InvalidDataException("open protocol "+id);
                    if(s.open.kind=="app"&&s.open.image=="")throw new InvalidDataException("open app "+id);
                }
                var resume=Obj(e,"resume");
                s.resume=resume==null?"release":Str(resume,"kind",20);s.channel=Str(resume,"channel",24);
                if(!ResumeKinds.Contains(s.resume))throw new InvalidDataException("resume "+id);
                if(s.resume=="open"&&s.open==null)throw new InvalidDataException("resume needs open "+id);
                var text=Obj(resume,"text");
                if(text!=null)foreach(var k in text.Keys){
                    var t=Str(text,k,200);
                    if(!Regex.IsMatch(k,"^(Chrome|Desktop|all)$")||t.Trim()==""||t.Any(Char.IsControl))throw new InvalidDataException("resume text "+id);
                    s.text[k]=t;
                }
                var end=Obj(e,"end");
                if(end!=null){
                    s.endKind=Str(end,"kind",20);s.endChannel=Str(end,"channel",24);s.endText=Str(end,"text",240);
                    if(s.endKind!="message"||s.endText.Trim()==""||s.endText.Any(Char.IsControl))throw new InvalidDataException("end "+id);
                }
                made.Add(s);
            }
            var channels=new Dictionary<string,Channel>(StringComparer.Ordinal);
            var cdoc=Obj(doc,"channels");
            if(cdoc!=null)foreach(var k in cdoc.Keys){
                var c=cdoc[k] as Dictionary<string,object>;
                if(c==null||!Regex.IsMatch(k,"^[a-z0-9-]{1,24}$"))throw new InvalidDataException("channel");
                var ch=new Channel{id=k,cli=Str(c,"cli"),link=Str(c,"link",200),linkFrom=Str(c,"linkFrom",200)};
                if(ch.cli==""||!ch.cli.EndsWith(".cmd",StringComparison.OrdinalIgnoreCase)&&!ch.cli.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("channel cli");
                channels[k]=ch;
            }
            foreach(var s in made){
                string needs=s.resume=="message"?s.channel:s.open!=null&&s.open.kind=="thread"?s.open.channel:"";
                if(needs!=""&&!channels.ContainsKey(needs))throw new InvalidDataException("missing channel "+needs);
                if(s.endKind=="message"&&!channels.ContainsKey(s.endChannel))throw new InvalidDataException("missing end channel "+s.endChannel);
                if(s.resume=="message"&&s.text.Count==0)throw new InvalidDataException("resume text "+s.id);
            }
            Source unknown=made.FirstOrDefault(x=>x.match=="fallback"),fixture=made.FirstOrDefault(x=>x.match=="fixture");
            if(unknown==null||fixture==null||made.Count(x=>x.match=="fallback")>1||made.Count(x=>x.match=="fixture")>1)
                throw new InvalidDataException("fallback and fixture");
            var options=Obj(doc,"integrations");
            object remote=false;
            if(options!=null){
                if(options.Keys.Except(new[]{"allowKvm","activityFile","activitySchema","sessionsFile","sessionsSchema"}).Any())throw new InvalidDataException("integration");
                if(options.ContainsKey("allowKvm"))remote=options["allowKvm"];
            }
            if(!(remote is bool))throw new InvalidDataException("allowKvm");
            var activity=Str(options,"activitySchema",100);
            var sessions=Str(options,"sessionsSchema",100);
            var activityPath=FeedPath(options,"activityFile",activity);
            var sessionsPath=FeedPath(options,"sessionsFile",sessions);
            var product=Str(doc,"product",24);
            AllowKvm=(bool)remote;ActivityPath=activityPath;ActivitySchema=activity;
            SessionsPath=sessionsPath;SessionsSchema=sessions;
            All=made.ToArray();Unknown=unknown;LocalTest=fixture;
            T3=made.FirstOrDefault(x=>x.id=="t3")??unknown;
            Muse=made.FirstOrDefault(x=>x.id=="muse")??made.FirstOrDefault(x=>x.match=="workstation")??unknown;
            Claude=made.FirstOrDefault(x=>x.id=="claude")??unknown;
            Codex=made.FirstOrDefault(x=>x.id=="codex")??unknown;
            Gemini=made.FirstOrDefault(x=>x.id=="gemini")??unknown;
            Antigravity=made.FirstOrDefault(x=>x.id=="antigravity")??unknown;
            Copilot=made.FirstOrDefault(x=>x.id=="copilot")??unknown;
            Channels.Clear();foreach(var c in channels)Channels[c.Key]=c.Value;
            Product=product.Trim()==""?"Keebzy":product;
            return true;
        }catch(Exception e){why=e.Message;return false;}
    }
    internal static bool SafeWeb(string url){
        Uri u;return url!=null&&url.Length<=300&&Uri.TryCreate(url,UriKind.Absolute,out u)&&u.Scheme=="https"&&u.UserInfo=="";
    }
    internal static bool SafeProtocol(string url){
        var m=Regex.Match(url??"","^([a-z][a-z0-9+.-]{1,30}):");
        return m.Success&&url.Length<=300&&!new[]{"file","javascript","vbscript","data","http","https","ms-settings","shell"}.Contains(m.Groups[1].Value);
    }
    internal static Source Get(string id){return All.FirstOrDefault(x=>x.id==id)??Unknown;}
    internal static string Expand(string path){return Environment.ExpandEnvironmentVariables(path??"");}
    static bool AbsoluteExe(string path){
        var image=Expand(path);
        return Regex.IsMatch(image,@"^[a-zA-Z]:[\\/]")&&image.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)&&!image.Contains("%");
    }
    static bool Adapter(Source s,ControlRequest r,string full){
        // An enrolled pair has disjoint entry points. The host alone cannot act as an adapter.
        return Same(full,r.route=="Chrome"&&s.browserImage!=""?s.browserImage:s.matchImage);
    }
    static bool Same(string full,string configured){
        try{return String.Equals(full,Path.GetFullPath(Expand(configured)),StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
    static bool MatchesHost(string full,string hostSpec){
        if(String.IsNullOrEmpty(hostSpec)||String.IsNullOrEmpty(full))return false;
        string fileName=Path.GetFileName(full);
        foreach(var raw in hostSpec.Split('|')){
            string item=raw.Trim();
            if(item=="")continue;
            if(item.IndexOf('\\')>=0||item.IndexOf('/')>=0||item.IndexOf('%')>=0){
                if(Same(full,item))return true;
            }else if(String.Equals(fileName,item,StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }
    static bool Uuid(string client){Guid id;return Guid.TryParseExact(client??"","D",out id);}
    // Muse reaches this desk only through the enrolled Workstation executor, whose
    // request ID is its own PID. T3 Code (the primary host) wins whenever it is an
    // ancestor, even when driving Claude, Codex or Antigravity providers. Standalone
    // native AI apps (Claude, Codex, Gemini, Antigravity, Copilot) match by ancestor
    // or executable. A UUID and adapter image alone identify only a generic agent.
    internal static Source Identify(ControlRequest r,int pid,string image,bool fixture){
        if(r==null||pid<=0||String.IsNullOrEmpty(image))return Unknown;
        string full;
        try{full=Path.GetFullPath(image);}catch{return Unknown;}
        bool workstation=r.client=="workstation";
        if(workstation){
            foreach(var s in All.Where(x=>x.match=="workstation")){
                if(Same(full,s.matchImage)&&r.route==s.matchRoute&&r.id==pid.ToString(CultureInfo.InvariantCulture))return s;
            }
            return fixture?LocalTest:Unknown;
        }
        // Never reuse identity across requests. Each match uses the same verified chain.
        var chain=new Lazy<List<string>>(()=>Parents(pid));
        Func<string,bool> ancestor=host=>chain.Value.Any(imagePath=>MatchesHost(imagePath,host));
        // 1. Primary driver host (T3 Code) wins when present in the process tree.
        foreach(var s in All.Where(x=>x.match=="adapter"&&x.primaryHost!="")){
            if((s.matchClient!="uuid"||Uuid(r.client))&&
               Adapter(s,r,full)&&ancestor(s.primaryHost))return s;
        }
        // 2. Standalone native AI apps constrained to a host app (or exact image).
        foreach(var s in All.Where(x=>x.matchHost!=""||x.match=="image")){
            if(s.match=="adapter"){
                if((s.matchClient!="uuid"||Uuid(r.client))&&
                   Adapter(s,r,full)&&ancestor(s.matchHost))return s;
            }else if(s.match=="image"){
                if(Same(full,s.matchImage)&&(s.matchClient!="uuid"||Uuid(r.client))&&(s.matchHost==""||ancestor(s.matchHost)))return s;
            }
        }
        // 3. Only explicitly host-independent adapters may match without an ancestor.
        foreach(var s in All.Where(x=>x.match=="adapter"&&x.matchHost==""&&x.primaryHost=="")){
            if((s.matchClient!="uuid"||Uuid(r.client))&&
               Adapter(s,r,full))return s;
        }
        return fixture?LocalTest:Unknown;
    }
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetNamedPipeClientProcessId(IntPtr pipe,out uint pid);
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool QueryFullProcessImageName(IntPtr h,uint flags,StringBuilder name,ref uint size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h,out long created,out long exited,out long kernel,out long user);
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags,uint pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap,ref ProcessEntry entry);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap,ref ProcessEntry entry);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct ProcessEntry {
        public uint size,usage,pid;public IntPtr heap;public uint module,threads,parent;public int priority;public uint flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string exe;
    }
    internal static bool Describe(uint pid,out string image,out long created){
        image="";created=0;
        IntPtr h=OpenProcess(0x1000,false,pid);
        if(h==IntPtr.Zero)return false;
        try{
            var text=new StringBuilder(1024);uint size=(uint)text.Capacity;long e,k,u;
            if(!QueryFullProcessImageName(h,0,text,ref size)||!GetProcessTimes(h,out created,out e,out k,out u))return false;
            image=text.ToString();return true;
        }finally{CloseHandle(h);}
    }
    // Attribution alone permits descendants such as terminals. A form needs the
    // enrolled Cua adapter and launcher, with no extra scripts, flags or shells.
    internal static bool OwnerChain(Source s,List<string> parents){
        return s.match=="adapter"&&AbsoluteExe(s.matchImage)&&AbsoluteExe(s.ownerProvider)&&
            parents.Count>=3&&Same(parents[0],s.matchImage)&&Same(parents[1],s.ownerProvider)&&
            s.primaryHost.Split('|').Any(path=>AbsoluteExe(path.Trim())&&Same(parents[2],path.Trim()));
    }
    internal static bool ScriptCommand(string command,string node,string script){
        if(String.IsNullOrEmpty(command)||String.IsNullOrEmpty(script)||!Path.IsPathRooted(script))return false;
        foreach(var exe in new[]{node,"\""+node+"\""})foreach(var file in new[]{script,"\""+script+"\""})
            if(String.Equals(command,exe+" "+file+" Cua",StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }
    static bool EnrolledScript(int pid,string node,string script,string digest){
        if(digest.Length!=64||!File.Exists(script))return false;
        using(var hash=System.Security.Cryptography.SHA256.Create())
        using(var file=File.OpenRead(script))
            if(!String.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-",""),digest,StringComparison.OrdinalIgnoreCase))return false;
        using(var query=new System.Management.ManagementObjectSearcher(
            "SELECT CommandLine FROM Win32_Process WHERE ProcessId="+pid.ToString(CultureInfo.InvariantCulture))){
            query.Options.Timeout=TimeSpan.FromSeconds(2);
            using(var rows=query.Get()){
                foreach(System.Management.ManagementObject row in rows)using(row)
                    return ScriptCommand(row["CommandLine"] as string,node,script);
            }
        }
        return false;
    }
    internal static bool OwnerHost(Source s,int pid){
        if(s==Unknown||s!=T3||pid<=0)return false;
        try{
            var ids=new List<int>();
            if(!OwnerChain(s,Parents(pid,ids)))return false;
            string node=Expand(s.matchImage),route=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"route.mjs");
            if(!EnrolledScript(pid,node,route,s.routeDigest)||
               !EnrolledScript(ids[0],node,Expand(s.ownerLauncher),s.launcherDigest))return false;
            var current=new List<int>();
            return OwnerChain(s,Parents(pid,current))&&ids.Take(3).SequenceEqual(current.Take(3));
        }catch{return false;}
    }
    // A parent created after its child is a recycled PID, not an ancestor.
    static List<string> Parents(int pid,List<int> ids=null){
        var chain=new List<string>();
        var parents=new Dictionary<uint,uint>();
        IntPtr snap=CreateToolhelp32Snapshot(2,0);
        if(snap==IntPtr.Zero||snap==new IntPtr(-1))return chain;
        try{
            var e=new ProcessEntry{size=(uint)Marshal.SizeOf(typeof(ProcessEntry))};
            for(bool ok=Process32FirstW(snap,ref e);ok;ok=Process32NextW(snap,ref e))parents[e.pid]=e.parent;
        }finally{CloseHandle(snap);}
        uint child=(uint)pid;string image;long childCreated;
        if(!Describe(child,out image,out childCreated))return chain;
        for(int depth=0;depth<8;depth++){
            uint parent;
            if(!parents.TryGetValue(child,out parent)||parent==0||parent==child)return chain;
            long created;
            if(!Describe(parent,out image,out created)||created>childCreated)return chain;
            chain.Add(image);if(ids!=null)ids.Add((int)parent);
            child=parent;childCreated=created;
        }
        return chain;
    }
    // The client stays connected while this runs, so its PID cannot be recycled.
    internal static bool Client(IntPtr pipe,out int pid,out string image){
        pid=0;image="";uint id;
        if(!GetNamedPipeClientProcessId(pipe,out id)||id==0)return false;
        long created;
        if(!Describe(id,out image,out created))return false;
        pid=(int)id;return true;
    }
}
