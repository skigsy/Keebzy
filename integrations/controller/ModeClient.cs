// Native CLI for reading and modifying Keebzy modes, settings, badges and permissions
// directly without interacting with the UI. Works on both managed and standalone installs.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class ModeClient {
    const string Help="KeebzyMode show [default | integration NAME | session KEY]\n"+
        "KeebzyMode set autopilot|copilot|passenger|inherit [default | integration NAME | session KEY]\n"+
        "KeebzyMode setting <minimal|randomize|bottom|reducedMotion|ask|transfers|color|monitor|hideCursors> <value>\n"+
        "KeebzyMode badge <session-key> <blue|purple|cyan|green|orange|pink|yellow|red|inherit>\n"+
        "KeebzyMode permission <target> <allow|block|forget>\n"+
        "KeebzyMode shuffle\n"+
        "KeebzyMode check|verify autopilot|copilot|passenger|inherit [default | integration NAME | session KEY]\n"+
        "KeebzyMode request [--verify] autopilot|copilot|passenger|inherit [default | integration NAME | session KEY]\n"+
        "With no scope, a managed T3 shell addresses its own thread; otherwise defaults to 'default'.\n"+
        "Direct commands apply immediately with no UI click or Windows Hello prompt (unless --verify or machine policy is set).";
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static readonly string[] Palette={"blue","purple","cyan","green","orange","pink","yellow","red"};
    static string Field(Map doc,string key){object v;return doc.TryGetValue(key,out v)?v as string:null;}
    static string Exchange(string dir,string op,string command){
        var name=File.ReadAllText(Path.Combine(dir,"desk","pipe")).Trim();
        if(!Regex.IsMatch(name,@"\AT3Presence-[a-fA-F0-9]{32}\z"))throw new InvalidDataException();
        using(var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)){
            pipe.Connect(3000);
            var bytes=Encoding.UTF8.GetBytes(Json.Serialize(new{op,command})+"\n");
            pipe.Write(bytes,0,bytes.Length);pipe.Flush();
            var read=new StreamReader(pipe).ReadLineAsync();
            if(!read.Wait(op=="owner_request"?100000:10000)||read.Result==null)throw new IOException();
            return read.Result;
        }
    }
    static int ManagedMode(string dir,string verb,string scope,string value){
        if(verb=="set"){
            var answer=Exchange(dir,"owner_set",scope+" "+value);
            var reply=Json.Deserialize<Map>(answer);
            if(Field(reply,"result")!="applied"){Console.WriteLine(answer);return 1;}
        }else if(verb!="show"){
            var op=verb=="verify"?"owner_request":"owner_"+verb;
            var answer=Exchange(dir,op,scope+" "+value);
            var reply=Json.Deserialize<Map>(answer);
            if(verb=="check"||Field(reply,"result")!="applied"){
                Console.WriteLine(answer);
                return Field(reply,"result")=="ready"&&Field(reply,"verification")=="Available"?0:1;
            }
        }
        var raw=Exchange(dir,"owner_show",scope);
        var view=Json.Deserialize<Map>(raw);
        Console.WriteLine(raw);
        if(Field(view,"result")!="ok"||Field(view,"scope")!=scope)return 1;
        if(verb=="show")return 0;
        var layer=scope.Split(' ')[0];
        return (value=="inherit"?Field(view,"source")!=layer:Field(view,"mode")==value&&Field(view,"source")==layer)?0:1;
    }
    static int ManagedDirect(string dir,string command,string readScope){
        var answer=Exchange(dir,"owner_set",command);
        var reply=Json.Deserialize<Map>(answer);
        if(Field(reply,"result")!="applied"){Console.WriteLine(answer);return 1;}
        var raw=Exchange(dir,"owner_show",readScope);
        var view=Json.Deserialize<Map>(raw);
        Console.WriteLine(raw);
        return Field(view,"result")=="ok"?0:1;
    }
    static string Epoch(string dir){
        string control=Path.Combine(dir,"control.json");
        string snapshot="";
        try{
            snapshot=File.ReadAllText(control);
            var data=Json.Deserialize<Map>(snapshot);
            if(Field(data,"state")!="running"||Convert.ToInt64(data["changed_ms"])<=0)return null;
        }catch(FileNotFoundException){}
        foreach(var name in new[]{"paused","ended","reviews"}){
            var path=Path.Combine(dir,name);
            try{if(Directory.EnumerateFileSystemEntries(path).Any())return null;}
            catch(DirectoryNotFoundException){}
        }
        return snapshot;
    }
    static string StandaloneConfirm(string command){
        using(var cancel=new CancellationTokenSource(90000))
        using(var dispatcher=new Control()){
            var handle=dispatcher.Handle;
            string answer="unavailable";
            dispatcher.BeginInvoke(new Action(async ()=>{
                try{answer=await OwnerVerification.Confirm(command,cancel.Token);}
                catch{answer="unavailable";}
                finally{Application.ExitThread();}
            }));
            Application.Run();
            return answer;
        }
    }
    static void WriteAtomic(string path,string body){
        string tmp=path+"."+Guid.NewGuid().ToString("N");
        try{
            File.WriteAllText(tmp,body,new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }finally{try{File.Delete(tmp);}catch{}}
    }
    static void SetFlag(string dir,string name,bool enabled){
        string path=Path.Combine(dir,name);
        if(enabled)WriteAtomic(path,"1");
        else if(File.Exists(path))File.Delete(path);
    }
    static object LocalSettingsView(string dir){
        return new{
            minimal=File.Exists(Path.Combine(dir,"minimal-badges")),
            hideCursors=File.Exists(Path.Combine(dir,"hide-cursors")),
            randomize=!File.Exists(Path.Combine(dir,"ordered-colors")),
            bottom=File.Exists(Path.Combine(dir,"bottom")),
            reducedMotion=File.Exists(Path.Combine(dir,"reduce-motion"))
        };
    }
    static void LocalAudit(string dir,string command,string result){
        string audit=Path.Combine(dir,"owner-audit.jsonl");
        File.AppendAllText(audit,Json.Serialize(new{utc=DateTime.UtcNow.ToString("o"),command,result})+"\n",new UTF8Encoding(false));
    }
    static int LocalSetting(string dir,string key,string value){
        if(value!="true"&&value!="false")throw new ArgumentException();
        bool yes=value=="true";
        switch(key){
            case "minimal":SetFlag(dir,"minimal-badges",yes);break;
            case "hideCursors":SetFlag(dir,"hide-cursors",yes);break;
            case "randomize":SetFlag(dir,"ordered-colors",!yes);break;
            case "bottom":SetFlag(dir,"bottom",yes);break;
            case "reducedMotion":SetFlag(dir,"reduce-motion",yes);break;
            default:throw new ArgumentException();
        }
        LocalAudit(dir,"setting "+key+" "+value,"direct_applied");
        Console.WriteLine(Json.Serialize(new{result="ok",settings=LocalSettingsView(dir)}));
        return 0;
    }
    static int LocalBadge(string dir,string key,string color){
        if(color!="inherit"&&!Palette.Contains(color))throw new ArgumentException();
        if(String.IsNullOrEmpty(key)||key.Length!=64||!key.All(c=>c>='0'&&c<='9'||c>='a'&&c<='f'))throw new ArgumentException();
        string path=Path.Combine(dir,"colors",key+".json");
        if(!File.Exists(path)){Console.WriteLine("{\"result\":\"unknown_session\"}");return 1;}
        var rec=Json.Deserialize<Map>(File.ReadAllText(path));
        if(color=="inherit"){rec["chosen"]=null;rec["auto"]=Palette[new Random().Next(8)];}
        else rec["chosen"]=color;
        rec["updated_ms"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        WriteAtomic(path,Json.Serialize(rec));
        LocalAudit(dir,"badge "+key+" "+color,"direct_applied");
        Console.WriteLine(Json.Serialize(new{result="ok",badge=color=="inherit"?"inherit":color}));
        return 0;
    }
    static int LocalMode(string dir,string verb,string layer,string key,string value){
        var path=Path.Combine(dir,"modes.json");
        Guid id;
        if(layer=="session"&&(!Guid.TryParseExact(key,"D",out id)||id.ToString()!=key))throw new ArgumentException();
        string session=layer=="session"?key:null;
        string integration=layer=="integration"?key:null;
        if(session!=null){
            var active=Path.Combine(dir,"activity");
            if(Directory.Exists(active)){
                foreach(var file in Directory.GetFiles(active,"*.json")){
                    var doc=Json.Deserialize<Map>(File.ReadAllText(file));
                    foreach(Map agent in (System.Collections.IEnumerable)doc["agents"]){
                        if(Field(agent,"modeKey")==session)integration=Field(agent,"modeIntegration");
                    }
                }
            }
        }
        var before=ModePolicy.Read(path,session,integration);
        if(!before.valid)throw new InvalidDataException();
        string command=layer+" "+key+" "+value;
        if(verb=="set"){
            bool ok=ModePolicy.Set(path,layer=="default"?layer:layer+"s",key,value=="inherit"?null:value,before.revision);
            LocalAudit(dir,command,ok?"direct_applied":"conflict");
            if(!ok){Console.WriteLine("{\"result\":\"conflict\"}");return 1;}
        }else if(verb!="show"){
            string epoch=Epoch(dir);
            if(epoch==null){Console.WriteLine("{\"result\":\"stopped_or_pending\"}");return 1;}
            if(verb=="check"){
                var verification=OwnerVerification.Availability().GetAwaiter().GetResult();
                Console.WriteLine(Json.Serialize(new{result="ready",verification,command}));
                return verification=="Available"?0:1;
            }
            LocalAudit(dir,command,"windows_requested");
            var response=StandaloneConfirm(command);
            if(response=="verified"){
                LocalAudit(dir,command,"windows_verified");
                response=Epoch(dir)==epoch&&ModePolicy.Set(path,layer=="default"?layer:layer+"s",key,
                    value=="inherit"?null:value,before.revision)?"applied":"conflict";
            }
            LocalAudit(dir,command,response);
            if(response!="applied"){Console.WriteLine(Json.Serialize(new{result=response}));return 1;}
        }
        var selected=ModePolicy.Read(path,session,integration);
        if(!selected.valid)throw new InvalidDataException();
        Console.WriteLine(Json.Serialize(new{result="ok",session,integration,selected.mode,selected.source,selected.revision,
            settings=LocalSettingsView(dir)}));
        return verb=="show"||(value=="inherit"?selected.source!=layer:selected.source==layer&&selected.mode==value)?0:1;
    }
    [STAThread] static int Main(string[] args){
        try{
            if(args.Length==0||args[0]=="--help"||args[0]=="-h"){Console.WriteLine(Help);return 0;}
            string root=null;
            var positional=new List<string>();
            for(int i=0;i<args.Length;i++){
                if(args[i]=="--root"){
                    if(i+1>=args.Length||!Path.IsPathRooted(args[i+1]))throw new ArgumentException();
                    root=args[++i];
                }else positional.Add(args[i]);
            }
            if(positional.Count==0){Console.WriteLine(Help);return 0;}
            args=positional.ToArray();
            if(root==null)root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Keebzy");
            string config=Path.Combine(root,"keebzy.json");
            var profile=Json.Deserialize<Map>(File.ReadAllText(config));
            string controller=Field(profile,"controller");
            bool managed=Field(profile,"profile")=="managed";
            if(managed!=!String.IsNullOrEmpty(controller)||managed&&!Path.IsPathRooted(controller))throw new InvalidDataException();
            string stateDir=Path.Combine(root,"state");
            string verb=args[0];
            if(verb=="setting"){
                if(args.Length!=3)throw new ArgumentException();
                return managed?ManagedDirect(controller,"setting "+args[1]+" "+args[2],"default -"):
                    LocalSetting(stateDir,args[1],args[2]);
            }
            if(verb=="badge"){
                if(args.Length!=3)throw new ArgumentException();
                return managed?ManagedDirect(controller,"badge "+args[1]+" "+args[2],"session "+args[1]):
                    LocalBadge(stateDir,args[1],args[2]);
            }
            if(verb=="permission"){
                if(args.Length<3||!managed)throw new ArgumentException();
                string action=args[args.Length-1];
                string target=String.Join(" ",args.Skip(1).Take(args.Length-2));
                return ManagedDirect(controller,"permission "+target+" "+action,"default -");
            }
            if(verb=="shuffle"){
                if(args.Length!=1)throw new ArgumentException();
                if(managed)return ManagedDirect(controller,"shuffle - colors","default -");
                string colorsDir=Path.Combine(stateDir,"colors");
                var rng=new Random();
                if(Directory.Exists(colorsDir)){
                    foreach(var file in Directory.GetFiles(colorsDir,"*.json")){
                        var rec=Json.Deserialize<Map>(File.ReadAllText(file));
                        if(rec.ContainsKey("chosen")&&rec["chosen"]!=null)continue;
                        rec["auto"]=Palette[rng.Next(8)];
                        rec["updated_ms"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                        WriteAtomic(file,Json.Serialize(rec));
                    }
                }
                LocalAudit(stateDir,"shuffle - colors","direct_applied");
                Console.WriteLine(Json.Serialize(new{result="ok",settings=LocalSettingsView(stateDir)}));
                return 0;
            }
            bool verifyFlag=false;
            var clean=new List<string>();
            for(int i=1;i<args.Length;i++){
                if(args[i]=="--verify")verifyFlag=true;
                else clean.Add(args[i]);
            }
            if(verb=="request")verb=verifyFlag?"verify":"set";
            string value=null;
            if(verb!="show"){
                if((verb!="set"&&verb!="check"&&verb!="verify")||clean.Count<1||!new[]{"passenger","copilot","autopilot","inherit"}.Contains(clean[0]))
                    throw new ArgumentException();
                value=clean[0];
            }
            var targetArgs=clean.Skip(value==null?0:1).ToArray();
            if(targetArgs.Length==0){
                string launcher=Environment.GetEnvironmentVariable("T3CODE_THREAD_ID");
                if(managed&&launcher!=null){
                    string thread=ModePolicy.ThreadKey(launcher);
                    if(thread==null)throw new ArgumentException();
                    targetArgs=new[]{"session","t3:"+thread};
                }
                else if(value!="inherit")targetArgs=new[]{"default"};
            }
            if(targetArgs.Length==1&&targetArgs[0]=="default"&&value!="inherit")targetArgs=new[]{"default","-"};
            else if(managed&&targetArgs.Length==2&&targetArgs[0]=="session"&&targetArgs[1].StartsWith("t3:",StringComparison.Ordinal)){
                string thread=ModePolicy.ThreadKey(targetArgs[1].Substring(3));
                if(thread==null)throw new ArgumentException();
                targetArgs[1]="t3:"+thread;
            }
            else if(targetArgs.Length!=2||(targetArgs[0]!="integration"&&targetArgs[0]!="session")||
                !Regex.IsMatch(targetArgs[1],@"\A[a-zA-Z0-9][a-zA-Z0-9:_. -]{0,100}\z")||targetArgs[1]!=targetArgs[1].Trim())
                throw new ArgumentException();
            return managed?ManagedMode(controller,verb,String.Join(" ",targetArgs),value):
                LocalMode(stateDir,verb,targetArgs[0],targetArgs[1],value);
        }catch(ArgumentException){Console.Error.WriteLine(Help);return 2;}
        catch(IOException){
            Console.Error.WriteLine("No complete response from Keebzy. The result is unknown. Run KeebzyMode show for the same scope and check the owner audit. Do not repeat the request.");
            return 1;
        }
        catch(Exception e){
            Console.Error.WriteLine("Keebzy mode unavailable ("+e.GetType().Name+"). Check installation, session and owner audit. Read back before any further request.");
            return 1;
        }
    }
}
