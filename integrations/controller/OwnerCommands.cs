// Local management commands for Keebzy modes, settings, badges and target permissions.
// Direct commands work by default for the local Windows account without UI clicks.
// When an administrator enrolls HKLM\SOFTWARE\Policies\Keebzy\OwnerPublicKey, direct
// writes require a signed owner_apply payload. ResumePublicKey alone only
// authorizes signed releases and never locks ordinary direct writes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal sealed class OwnerCommands {
    readonly ControlState state;
    string epoch=Guid.NewGuid().ToString("N");
    readonly Func<string,object> readPolicy;
    internal OwnerCommands(ControlState state,Func<string,object> readPolicy=null){
        this.state=state;
        this.readPolicy=readPolicy??ReadMachinePolicy;
    }
    static object ReadMachinePolicy(string name){
        using(var policy=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Keebzy"))
            return policy==null?null:policy.GetValue(name);
    }
    // Only the command inside the signed envelope can select the resume key.
    // Never consult it for direct writes or for a mode, permission or setting.
    static bool ResumeRequest(ControlRequest request){
        if(request.op=="owner_show")return request.command=="holds";
        string command=request.command??"";
        if(request.op=="owner_apply"){
            var fields=command.Split('|');
            if(fields.Length!=7)return false;
            command=fields[6];
        }else if(request.op!="owner_plan")return false;
        return command.StartsWith("resume ",StringComparison.Ordinal);
    }
    RSACryptoServiceProvider Verifier(ControlRequest request,out string signerPolicy){
        // Only an absent dedicated policy allows legacy owner-key recovery.
        object value=ResumeRequest(request)?readPolicy("ResumePublicKey"):null;
        signerPolicy=value==null?"OwnerPublicKey":"ResumePublicKey";
        if(value==null)value=readPolicy(signerPolicy);
        if(value==null){signerPolicy=null;return null;}
        var blob=value as byte[];
        if(blob==null||blob.Length<1||blob.Length>2048||blob[0]!=6)throw new InvalidDataException();
        var key=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey});
        try{
            key.ImportCspBlob(blob);
            if(!key.PublicOnly||key.KeySize<2048)throw new InvalidDataException();
            return key;
        }catch{key.Dispose();throw;}
    }
    static bool Integration(string id){
        var source=Sources.Get(id);
        return source!=Sources.Unknown&&source!=Sources.LocalTest;
    }
    string IntegrationFor(string key){
        var parts=key.Split(new[]{':'},2);
        if(parts.Length!=2)return null;
        if(parts[0]=="client"){
            var job=state.jobs.Values.FirstOrDefault(j=>j.modeKey==key&&Integration(j.modeIntegration));
            return job==null?null:job.modeIntegration;
        }
        if(!Integration(parts[0])||ModePolicy.ThreadKey(parts[1])!=parts[1]||
            (parts[1].Length!=36&&parts[0]!="t3"))return null;
        return parts[0];
    }
    bool ParsePermission(string command,out string target,out string action){
        target=null;action=null;
        if(String.IsNullOrEmpty(command)||!command.StartsWith("permission ",StringComparison.Ordinal))return false;
        int split=command.LastIndexOf(' ');
        if(split<=11||split>=command.Length-1)return false;
        target=command.Substring(11,split-11);
        action=command.Substring(split+1);
        if(action!="allow"&&action!="block"&&action!="forget")return false;
        if(target.Length==0||target.Length>512||target!=target.Trim()||target.Contains("|")||target.Any(Char.IsControl))return false;
        if(action=="forget"&&state.settings.permissions.ContainsKey(target))return true;
        Uri url;
        if(Uri.TryCreate(target,UriKind.Absolute,out url)&&(url.Scheme=="http"||url.Scheme=="https")&&url.UserInfo=="")
            return target==url.GetLeftPart(UriPartial.Authority);
        if(Path.IsPathRooted(target)&&target.IndexOfAny(Path.GetInvalidPathChars())<0)return true;
        return Regex.IsMatch(target,@"\A(Chrome|Cua|Desktop) / [A-Za-z0-9 _.-]{1,80}\z");
    }
    bool ValidCommand(string command){
        if(String.IsNullOrEmpty(command)||command.Length>600||command.Any(Char.IsControl)||command.Contains("|"))return false;
        if(command.StartsWith("permission ",StringComparison.Ordinal)){
            string target,action;
            return ParsePermission(command,out target,out action);
        }
        var p=command.Split(' ');
        if(p.Length!=3||p.Any(String.IsNullOrEmpty))return false;
        var key=p[1];var value=p[2];
        if(p[0]=="shuffle")return key=="-"&&value=="colors";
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
    // A signed plan names a real parked row. Never accept wildcards, an arbitrary
    // client supplied by the caller, or this verb via the direct settings path.
    Parked HeldRow(string command){
        if(!state.valid||!state.Stopped||command==null||!command.StartsWith("resume ",StringComparison.Ordinal))return null;
        return state.scoped.parked.SingleOrDefault(p=>p.ResumeCommand==command&&
            (state.hold!=""||state.scoped.all||state.scoped.units.Contains(p.key)||state.scoped.clients.Contains(p.client)));
    }
    internal string Plan(string command,long ticks){
        if(!ValidCommand(command)&&HeldRow(command)==null)return null;
        var mode=ModePolicy.Read(state.ModeFile,null,null);
        if(!state.valid||!mode.valid)return null;
        return String.Join("|","keebzy-owner-v1",epoch,state.generation,state.revision.ToString(CultureInfo.InvariantCulture),
            mode.revision,ticks.ToString(CultureInfo.InvariantCulture),command);
    }
    void Record(string command,string result,string signer=null){
        var line=new JavaScriptSerializer().Serialize(new{utc=DateTime.UtcNow.ToString("o"),command,result,signer});
        File.AppendAllText(Path.Combine(state.root,"owner-audit.jsonl"),line+"\n",new UTF8Encoding(false));
    }
    internal Func<bool> reviewOpen=()=>false;
    string Execute(string command,string expectedModeRevision){
        if(command.StartsWith("permission ",StringComparison.Ordinal)){
            string target,action;
            if(!ParsePermission(command,out target,out action))return "invalid_command";
            var old=state.settings;
            var json=new JavaScriptSerializer();
            var next=json.Deserialize<Preferences>(json.Serialize(old));
            next.permissions=new Dictionary<string,string>(old.permissions,StringComparer.OrdinalIgnoreCase);
            if(action=="forget")next.permissions.Remove(target);
            else next.permissions[target]=action;
            state.settings=next;
            try{state.Save();}catch{state.settings=old;throw;}
            state.PolicyChanged();
            return "applied";
        }
        var p=command.Split(' ');
        if(p[0]=="shuffle"){
            Crew.Shuffle();
            state.Change(false);
            return "applied";
        }
        if(p[0]=="setting"||p[0]=="badge"){
            var old=state.settings;
            var json=new JavaScriptSerializer();
            var next=json.Deserialize<Preferences>(json.Serialize(old));
            next.permissions=new Dictionary<string,string>(old.permissions,StringComparer.OrdinalIgnoreCase);
            var yes=p[2]=="true";
            if(p[0]=="badge"){
                if(p[2]=="inherit")next.sessionColors.Remove(p[1]);else next.sessionColors[p[1]]=p[2];
            }else switch(p[1]){
                case "minimal":next.minimal=yes;break;
                case "randomize":next.randomize=yes;if(yes)Crew.Shuffle();break;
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
            return "applied";
        }
        if(!ModePolicy.Set(state.ModeFile,p[0]=="default"?"default":p[0]+"s",p[1],p[2]=="inherit"?null:p[2],expectedModeRevision))
            return "conflict";
        state.CheckModes();
        return "applied";
    }
    // Direct local setting/mode update. Preserves all Stop holds and pending reviews.
    // Refuses only when an admin-enrolled machine policy key locks direct writes.
    internal string Set(string command,RSACryptoServiceProvider policyKey){
        if(policyKey!=null)return "signature_required";
        if(!ValidCommand(command))return "invalid_command";
        var mode=ModePolicy.Read(state.ModeFile,null,null);
        if(!state.valid||!mode.valid)return "policy_unavailable";
        epoch=Guid.NewGuid().ToString("N");
        var result=Execute(command,mode.revision);
        Record(command,result=="applied"?"direct_applied":result);
        return result;
    }
    internal string Apply(string payload,string signature,RSACryptoServiceProvider key){
        if(key==null||String.IsNullOrEmpty(payload)||String.IsNullOrEmpty(signature))return "unauthorized";
        try{
            if(!key.VerifyData(Encoding.UTF8.GetBytes(payload),"SHA256",Convert.FromBase64String(signature)))return "unauthorized";
        }catch{return "unauthorized";}
        var fields=payload.Split('|');long ticks;
        if(fields.Length!=7||!long.TryParse(fields[5],out ticks)||ticks<DateTime.UtcNow.AddMinutes(-5).Ticks||
            ticks>DateTime.UtcNow.Ticks||Plan(fields[6],ticks)!=payload)return "stale";
        var row=HeldRow(fields[6]);
        if(!state.valid||reviewOpen()||state.pending!=""||state.waiting.Count!=0||state.Reviews.Any()||
            state.seat!=null||state.contenders.Count!=0||state.jobs.Values.Any(j=>j.active)||state.Peer!=""||
            File.Exists(Path.Combine(state.root,"pending-stop"))||File.Exists(Path.Combine(state.root,"recovery.blocked")))return "busy";
        bool persisted=File.Exists(Path.Combine(state.root,"hold"));
        if(row!=null){
            if(persisted!=(state.hold!="")||state.Now-state.stoppedAt<900)return "busy";
            string signer;
            using(var hash=SHA256.Create())
                signer=BitConverter.ToString(hash.ComputeHash(key.ExportCspBlob(false))).Replace("-","");
            epoch=Guid.NewGuid().ToString("N");
            // Persist authorization before touching the latch. A failed log write
            // must never silently release a route.
            Record(payload,"authorized",signer);
            var released=state.ResumeUnit(row.key,"Signed owner resume",true);
            if(released=="ok")released="applied";
            Record(payload,released,signer);
            return released;
        }
        if(state.Stopped||persisted)return "busy";
        epoch=Guid.NewGuid().ToString("N");
        Record(payload,"authorized");
        var result=Execute(fields[6],fields[4]);
        Record(payload,result);
        return result;
    }
    object View(string scope,string signerPolicy){
        bool signerConfigured=signerPolicy!=null;
        if(scope=="holds"){
            if(!state.valid)return new{result="policy_unavailable"};
            return new{result="ok",signerConfigured,signerPolicy,holdsPresent=state.Stopped,globalStop=state.hold!="",
                gate=state.scoped.all,globalOrigin=state.scoped.global,
                pendingStop=File.Exists(Path.Combine(state.root,"pending-stop")),
                rows=state.scoped.parked.Select(row=>new{agent=Sources.Get(row.source).name,row.source,row.client,row.thread,
                    surface=ControlState.Family(row.route),row.ended,row.origin,command=row.ResumeCommand}).ToArray()};
        }
        var p=(scope??"").Split(' ');
        if(p.Length!=2||!ValidCommand(p[0]+" "+p[1]+" copilot"))return new{result="invalid_scope"};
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
            sessionMode=chosen.source=="session"?chosen.mode:"inherit",holdsPresent=state.Stopped,signerConfigured,
            settings=new{s.minimal,s.randomize,s.reducedMotion,s.bottom,s.ask,s.transfers,s.color,s.monitor,
                badge=session!=null&&s.sessionColors.ContainsKey(session)?s.sessionColors[session]:"inherit"},
            permissions=s.permissions,
            integrations=Sources.All.Where(x=>Integration(x.id)).Select(x=>x.id).ToArray(),
            sessions=state.jobs.Values.Where(j=>j.modeKey!=null&&Integration(j.modeIntegration)).Select(j=>j.modeKey).Distinct().Take(128).ToArray()};
    }
    bool prompting;
    internal bool Prompting {get{return prompting;}}
    long nextPrompt;
    internal string NativeGate(string command){
        var p=(command??"").Split(' ');
        if(p.Length!=3||(p[0]!="default"&&p[0]!="session"&&p[0]!="integration")||
            command.Length>160||command.Any(Char.IsControl)||!ValidCommand(command))return "invalid_command";
        if(!state.valid||state.hold!=""||File.Exists(Path.Combine(state.root,"pending-stop"))||
            File.Exists(Path.Combine(state.root,"hold"))||File.Exists(Path.Combine(state.root,"recovery.blocked")))return "stopped";
        if(state.Stopped){
            // An independently resumed thread may choose its own future mode.
            // Never change a default or integration across an existing fence.
            if(p[0]!="session"||p[1].StartsWith("client:",StringComparison.Ordinal))return "stopped";
            var thread=p[1].Substring(p[1].IndexOf(':')+1);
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
            string signerPolicy;
            using(var key=Verifier(request,out signerPolicy)){
                if(request.op=="owner_show")return View(request.command,signerPolicy);
                if(request.op=="owner_set"){
                    var result=Set(request.command,key);
                    applied=result=="applied";
                    return new{result,command=request.command};
                }
                if(request.op=="owner_plan"){
                    var payload=Plan(request.command,DateTime.UtcNow.Ticks);
                    return new{result=payload==null?"invalid_command":"preview",payload,signerConfigured=key!=null,signerPolicy};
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
