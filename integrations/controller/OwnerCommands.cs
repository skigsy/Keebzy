// The pipe is a transport. Only a signature under the machine policy key can
// authorize one exact change. No message metadata or caller identity grants it.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal sealed class OwnerCommands {
    readonly ControlState state;
    string epoch=Guid.NewGuid().ToString("N");
    internal OwnerCommands(ControlState state){this.state=state;}

    static RSACryptoServiceProvider Verifier(){
        using(var policy=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Keebzy")){
            var blob=policy==null?null:policy.GetValue("OwnerPublicKey") as byte[];
            if(blob==null||blob.Length<1||blob.Length>2048||blob[0]!=6)return null;
            var key=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey});
            try{
                key.ImportCspBlob(blob);
                if(!key.PublicOnly||key.KeySize<2048)throw new InvalidDataException();
                return key;
            }catch{key.Dispose();throw;}
        }
    }
    static bool Integration(string id){
        var source=Sources.Get(id);
        return source!=Sources.Unknown&&source!=Sources.LocalTest;
    }
    string IntegrationFor(string key){
        var parts=key.Split(':');
        Guid id;
        if(parts.Length!=2)return null;
        if(parts[0]=="client"){
            var job=state.jobs.Values.FirstOrDefault(j=>j.modeKey==key&&Integration(j.modeIntegration));
            return job==null?null:job.modeIntegration;
        }
        if(!Integration(parts[0])||!Guid.TryParseExact(parts[1],"D",out id)||id.ToString()!=parts[1])return null;
        return parts[0];
    }
    bool Valid(string[] p){
        if(p.Length!=3||p.Any(String.IsNullOrEmpty))return false;
        var key=p[1];var value=p[2];
        if(p[0]=="setting"){
            switch(key){
                case "minimal":case "randomize":case "bottom":case "reducedMotion":
                case "ask":case "transfers":return value=="true"||value=="false";
                case "color":return new[]{"Gold","Blue","Violet","Teal"}.Contains(value);
                case "monitor":return value=="primary"||System.Windows.Forms.Screen.AllScreens.Any(s=>s.DeviceName==value);
                default:return false;
            }
        }
        if(p[0]=="badge")return IntegrationFor(key)!=null&&(value=="inherit"||Crew.Palette.Contains(value));
        if(value!="autopilot"&&value!="copilot"&&value!="passenger"&&value!="inherit")return false;
        return p[0]=="default"&&key=="-"&&value!="inherit"||
            p[0]=="integration"&&Integration(key)||p[0]=="session"&&IntegrationFor(key)!=null;
    }
    internal string Plan(string command,long ticks){
        if(String.IsNullOrEmpty(command)||command.Length>256||command.Any(Char.IsControl)||!Valid(command.Split(' ')))return null;
        var mode=ModePolicy.Read(state.ModeFile,null,null);
        if(!state.valid||!mode.valid)return null;
        return String.Join("|","keebzy-owner-v1",epoch,state.generation,state.revision.ToString(CultureInfo.InvariantCulture),
            mode.revision,ticks.ToString(CultureInfo.InvariantCulture),command);
    }
    void Record(string command,string result){
        var line=new JavaScriptSerializer().Serialize(new{utc=DateTime.UtcNow.ToString("o"),command,result});
        File.AppendAllText(Path.Combine(state.root,"owner-audit.jsonl"),line+"\n",new UTF8Encoding(false));
    }
    internal Func<bool> reviewOpen=()=>false;
    internal string Apply(string payload,string signature,RSACryptoServiceProvider key){
        if(key==null||String.IsNullOrEmpty(payload)||String.IsNullOrEmpty(signature))return "unauthorized";
        try{
            if(!key.VerifyData(Encoding.UTF8.GetBytes(payload),"SHA256",Convert.FromBase64String(signature)))return "unauthorized";
        }catch{return "unauthorized";}
        var fields=payload.Split('|');long ticks;
        if(fields.Length!=7||!long.TryParse(fields[5],out ticks)||ticks<DateTime.UtcNow.AddMinutes(-5).Ticks||
            ticks>DateTime.UtcNow.Ticks||Plan(fields[6],ticks)!=payload)return "stale";
        if(!state.valid||state.Stopped||reviewOpen()||state.pending!=""||state.waiting.Count!=0||state.Reviews.Any()||
            state.seat!=null||state.contenders.Count!=0||state.jobs.Values.Any(j=>j.active)||state.Peer!=""||
            File.Exists(Path.Combine(state.root,"pending-stop"))||File.Exists(Path.Combine(state.root,"hold")))return "busy";
        var p=fields[6].Split(' ');
        epoch=Guid.NewGuid().ToString("N");
        Record(payload,"authorized");
        var result="applied";
        if(p[0]=="setting"||p[0]=="badge"){
            var old=state.settings;
            var json=new JavaScriptSerializer();
            var next=json.Deserialize<Preferences>(json.Serialize(old));
            next.permissions=old.permissions;
            var yes=p[2]=="true";
            if(p[0]=="badge"){
                if(p[2]=="inherit")next.sessionColors.Remove(p[1]);else next.sessionColors[p[1]]=p[2];
            }else switch(p[1]){
                case "minimal":next.minimal=yes;break;
                case "randomize":next.randomize=yes;break;
                case "reducedMotion":next.reducedMotion=yes;break;
                case "bottom":next.bottom=yes;break;
                case "ask":next.ask=yes;break;
                case "transfers":next.transfers=yes;break;
                case "color":next.color=p[2];break;
                case "monitor":next.monitor=p[2]=="primary"?"":p[2];break;
                default:throw new InvalidDataException();
            }
            state.settings=next;
            try{state.Save();}catch{state.settings=old;throw;}
            if(p[1]=="ask"||p[1]=="transfers")state.PolicyChanged();
        }else{
            if(!ModePolicy.Set(state.ModeFile,p[0]=="default"?"default":p[0]+"s",p[1],p[2]=="inherit"?null:p[2],fields[4]))result="conflict";
            else state.CheckModes();
        }
        Record(payload,result);
        return result;
    }
    object View(string scope){
        var p=(scope??"").Split(' ');
        if(p.Length!=2||!Valid(new[]{p[0],p[1],"copilot"}))return new{result="invalid_scope"};
        string session=p[0]=="session"?p[1]:null;
        string integration=session!=null?IntegrationFor(session):p[0]=="integration"?p[1]:null;
        var chosen=ModePolicy.Read(state.ModeFile,session,integration);
        var parent=ModePolicy.Read(state.ModeFile,null,integration);
        var baseline=ModePolicy.Read(state.ModeFile,null,null);
        if(!state.valid||!chosen.valid||!parent.valid||!baseline.valid||baseline.revision!=chosen.revision||parent.revision!=chosen.revision)
            return new{result="policy_unavailable"};
        var s=state.settings;
        return new{result="ok",scope,session,integration,chosen.mode,chosen.source,chosen.revision,
            defaultMode=baseline.mode,integrationMode=parent.source=="integration"?parent.mode:"inherit",
            sessionMode=chosen.source=="session"?chosen.mode:"inherit",holdsPresent=state.Stopped,
            settings=new{s.minimal,s.randomize,s.reducedMotion,s.bottom,s.ask,s.transfers,s.color,s.monitor,
                badge=session!=null&&s.sessionColors.ContainsKey(session)?s.sessionColors[session]:"inherit"},
            integrations=Sources.All.Where(x=>Integration(x.id)).Select(x=>x.id).ToArray(),
            sessions=state.jobs.Values.Where(j=>j.modeKey!=null&&Integration(j.modeIntegration)).Select(j=>j.modeKey).Distinct().Take(128).ToArray()};
    }
    bool prompting;
    internal bool Prompting {get{return prompting;}}
    long nextPrompt;
    internal string NativeGate(string command){
        var p=(command??"").Split(' ');
        if(p.Length!=3||(p[0]!="default"&&p[0]!="session"&&p[0]!="integration")||
            command.Length>160||command.Any(Char.IsControl)||!Valid(p))return "invalid_command";
        if(!state.valid||state.hold!=""||File.Exists(Path.Combine(state.root,"pending-stop"))||
            File.Exists(Path.Combine(state.root,"hold"))||File.Exists(Path.Combine(state.root,"recovery.blocked")))return "stopped";
        if(state.Stopped){
            // An independently resumed thread may choose its own future mode.
            // Never change a default or integration across an existing fence.
            if(p[0]!="session"||p[1].StartsWith("client:",StringComparison.Ordinal))return "stopped";
            var thread=p[1].Split(':')[1];
            foreach(string route in new[]{"Chrome","Desktop"}){
                string unit=thread+"|"+route;
                if(!state.scoped.allowed.Contains(unit)||state.scoped.units.Contains(unit)||
                    state.scoped.parked.Any(x=>x.key==unit))return "stopped";
            }
            if(state.clientThread.Any(x=>x.Value==thread&&state.scoped.clients.Contains(x.Key)))return "stopped";
        }
        if(reviewOpen()||state.pending!=""||state.waiting.Count!=0||state.Reviews.Any()||state.seat!=null||
            state.contenders.Count!=0||state.jobs.Values.Any(j=>j.active)||state.Peer!="")return "busy";
        return "ready";
    }
    // Called only on the controller UI thread. The Windows response never crosses the pipe.
    internal async System.Threading.Tasks.Task<object> Request(string command,bool check,Func<bool> connected,System.Threading.CancellationToken cancel){
        var gate=NativeGate(command);
        if(gate!="ready")return new{result=gate};
        if(prompting)return new{result="busy"};
        if(!Presence.DefaultDesktop())return new{result="control_offline"};
        var now=DateTime.UtcNow.Ticks;
        var plan=Plan(command,now);
        if(plan==null)return new{result="policy_unavailable"};
        if(check)return new{result="ready",verification=await OwnerVerification.Availability(),command};
        if(state.Now<nextPrompt)return new{result="cooldown"};
        prompting=true;
        try{
            if(!connected())return new{result="disconnected"};
            Record(plan,"windows_requested");
            var result=await OwnerVerification.Confirm(command,cancel);
            if(result=="verified"){
                if(cancel.IsCancellationRequested||!connected()||!Presence.DefaultDesktop()||
                    NativeGate(command)!="ready"||Plan(command,now)!=plan)result="stale";
                else{
                    var p=command.Split(' ');
                    epoch=Guid.NewGuid().ToString("N");
                    Record(plan,"windows_verified");
                    var ok=ModePolicy.Set(state.ModeFile,p[0]=="default"?"default":p[0]+"s",p[1],p[2]=="inherit"?null:p[2],plan.Split('|')[4]);
                    result=ok?"applied":"conflict";
                    if(ok)state.CheckModes();
                }
            }
            Record(plan,result);
            return new{result,command};
        }finally{prompting=false;nextPrompt=state.Now+15000;}
    }
    internal bool applied;
    internal object Dispatch(ControlRequest request){
        applied=false;
        try{
            if(request.op=="owner_show")return View(request.command);
            using(var key=Verifier()){
                if(request.op=="owner_plan"){
                    var payload=Plan(request.command,DateTime.UtcNow.Ticks);
                    return new{result=payload==null?"invalid_command":"preview",payload,signerConfigured=key!=null};
                }
                if(request.op=="owner_apply"){
                    var result=Apply(request.command,request.signature,key);
                    applied=result=="applied";
                    return new{result};
                }
                return new{result="invalid_request"};
            }
        }catch{return new{result="unavailable_check_audit"};}
    }
}
