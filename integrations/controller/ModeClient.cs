// Native mode client. Session selectors are addresses only. On an enrolled
// install the controller owns verification and persistence, even after errors.
using System;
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
        "KeebzyMode check|request autopilot|copilot|passenger|inherit [default | integration NAME | session KEY]\n"+
        "With no scope a managed T3 session uses its own thread. Otherwise supply a scope.\n"+
        "Only request opens Windows verification on this PC. Never retry an uncertain result.";
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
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
    static int Managed(string dir,string verb,string scope,string value){
        if(verb!="show"){
            var answer=Exchange(dir,"owner_"+verb,scope+" "+value);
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
    static int Local(string dir,string verb,string layer,string key,string value){
        var path=Path.Combine(dir,"modes.json");
        Guid id;
        if(layer=="session"&&(!Guid.TryParseExact(key,"D",out id)||id.ToString()!=key))throw new ArgumentException();
        string session=layer=="session"?key:null;
        string integration=layer=="integration"?key:null;
        if(session!=null){
            var active=Path.Combine(dir,"activity");
            foreach(var file in Directory.GetFiles(active,"*.json")){
                var doc=Json.Deserialize<Map>(File.ReadAllText(file));
                foreach(Map agent in (System.Collections.IEnumerable)doc["agents"]){
                    if(Field(agent,"modeKey")==session)integration=Field(agent,"modeIntegration");
                }
            }
            if(String.IsNullOrEmpty(integration))throw new InvalidDataException();
        }
        var before=ModePolicy.Read(path,session,integration);
        if(!before.valid)throw new InvalidDataException();
        string command=layer+" "+key+" "+value;
        if(verb!="show"){
            string epoch=Epoch(dir);
            if(epoch==null){Console.WriteLine("{\"result\":\"stopped_or_pending\"}");return 1;}
            if(verb=="check"){
                var verification=OwnerVerification.Availability().GetAwaiter().GetResult();
                Console.WriteLine(Json.Serialize(new{result="ready",verification,command}));
                return verification=="Available"?0:1;
            }
            string audit=Path.Combine(dir,"owner-audit.jsonl");
            Action<string> record=result=>File.AppendAllText(audit,Json.Serialize(new{utc=DateTime.UtcNow.ToString("o"),command,result})+"\n");
            record("windows_requested");
            var response=StandaloneConfirm(command);
            if(response=="verified"){
                record("windows_verified");
                response=Epoch(dir)==epoch&&ModePolicy.Set(path,layer=="default"?layer:layer+"s",key,
                    value=="inherit"?null:value,before.revision)?"applied":"conflict";
            }
            record(response);
            if(response!="applied"){Console.WriteLine(Json.Serialize(new{result=response}));return 1;}
        }
        var selected=ModePolicy.Read(path,session,integration);
        if(!selected.valid)throw new InvalidDataException();
        Console.WriteLine(Json.Serialize(new{result="ok",session,integration,selected.mode,selected.source,selected.revision}));
        return verb=="show"||(value=="inherit"?selected.source!=layer:selected.source==layer&&selected.mode==value)?0:1;
    }
    [STAThread] static int Main(string[] args){
        try{
            if(args.Length==0||args[0]=="--help"){Console.WriteLine(Help);return 0;}
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Keebzy");
            string config=Path.Combine(root,"keebzy.json");
            var profile=Json.Deserialize<Map>(File.ReadAllText(config));
            string controller=Field(profile,"controller");
            bool managed=Field(profile,"profile")=="managed";
            if(managed!=!String.IsNullOrEmpty(controller)||managed&&!Path.IsPathRooted(controller))throw new InvalidDataException();
            string verb=args[0],value=null;
            if(verb!="show"){
                if((verb!="check"&&verb!="request")||args.Length<2||!new[]{"passenger","copilot","autopilot","inherit"}.Contains(args[1]))throw new ArgumentException();
                value=args[1];
            }
            var target=args.Skip(value==null?1:2).ToArray();
            Guid thread;
            if(target.Length==0&&managed&&Guid.TryParseExact(Environment.GetEnvironmentVariable("T3CODE_THREAD_ID"),"D",out thread))
                target=new[]{"session","t3:"+thread};
            if(target.Length==1&&target[0]=="default"&&value!="inherit")target=new[]{"default","-"};
            else if(target.Length!=2||(target[0]!="integration"&&target[0]!="session")||
                !Regex.IsMatch(target[1],@"\A[a-zA-Z0-9][a-zA-Z0-9:_. -]{0,100}\z")||target[1]!=target[1].Trim())throw new ArgumentException();
            return managed?Managed(controller,verb,String.Join(" ",target),value):
                Local(Path.Combine(root,"state"),verb,target[0],target[1],value);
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
