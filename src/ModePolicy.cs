using System;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

// Set requires hardware owner input or a verified, revision-bound owner command.
// The key and integration come from authenticated transport state, never tool arguments.
internal sealed class ModePolicy {
    // Preserve the project boundary when a replacement transport enrolls.
    // A thread key identifies a session, never the calling process.
    internal static string ThreadKey(string value){
        Guid id,project;
        if(String.IsNullOrEmpty(value))return null;
        if(value.Length==36&&Guid.TryParseExact(value,"D",out id))return id.ToString("D");
        const string prefix="thread:project:mcp%3A";
        if(value.Length!=prefix.Length+73||!value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||
           value[prefix.Length+36]!=':'||!Guid.TryParseExact(value.Substring(prefix.Length,36),"D",out project)||
           !Guid.TryParseExact(value.Substring(prefix.Length+37),"D",out id))return null;
        return prefix+project.ToString("D")+":"+id.ToString("D");
    }

    internal string mode="passenger",source="invalid",revision="";
    internal bool valid;
    static bool Known(object value){return Equals(value,"copilot")||Equals(value,"passenger")||Equals(value,"autopilot");}
    static Map Load(string path){
        Map doc;
        try{
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(file,new System.Text.UTF8Encoding(false,true),false)){
                if(file.Length>1024*1024)throw new InvalidDataException();
                doc=new JavaScriptSerializer().Deserialize<Map>(reader.ReadToEnd().TrimStart('\ufeff'));
            }
        }catch(FileNotFoundException){
            return new Map{{"default","copilot"},{"integrations",new Map()},{"sessions",new Map()},{"revision",""}};
        }
        if(doc==null||!Known(doc["default"])||String.IsNullOrEmpty(doc["revision"] as string))throw new InvalidDataException();
        foreach(string group in new[]{"integrations","sessions"}){
            var scope=doc[group] as Map;
            if(scope==null||scope.Any(pair=>String.IsNullOrEmpty(pair.Key)||!Known(pair.Value)))throw new InvalidDataException();
        }
        return doc;
    }
    internal static ModePolicy Read(string path,string key,string integration){
        try{
            var doc=Load(path);
            var policy=new ModePolicy{valid=true,mode=(string)doc["default"],source="default",revision=(string)doc["revision"]};
            object selected;
            if(!String.IsNullOrEmpty(key)&&((Map)doc["sessions"]).TryGetValue(key,out selected)){
                policy.mode=(string)selected;policy.source="session";
            }else if(!String.IsNullOrEmpty(integration)&&((Map)doc["integrations"]).TryGetValue(integration,out selected)){
                policy.mode=(string)selected;policy.source="integration";
            }
            return policy;
        }catch{return new ModePolicy();}
    }
    internal static bool Set(string path,string group,string key,string mode,string expected=null){
        if(mode!=null&&!Known(mode))return false;
        if(group=="default"){if(mode==null)return false;}
        else if((group!="sessions"&&group!="integrations")||String.IsNullOrEmpty(key))return false;
        string tmp=path+"."+Guid.NewGuid().ToString("N");
        try{
            using(var guard=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
                var doc=Load(path);
                if(expected!=null&&!Equals(doc["revision"],expected))return false;
                if(group=="default")doc[group]=mode;
                else if(mode==null)((Map)doc[group]).Remove(key);
                else ((Map)doc[group])[key]=mode;
                doc["revision"]=Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(doc));
                if(new FileInfo(tmp).Length>1024*1024)return false;
                if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                return true;
            }
        }catch{return false;}
        finally{try{File.Delete(tmp);}catch{}}
    }
}
