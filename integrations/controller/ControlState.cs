// Owner decisions live here. No page text, clipboard contents, key names or screenshots enter this protocol.
// There is no pause state. Stop and Esc are the only owner holds. The owner clears them with Resume
// (one unit or all) by hardware input at the desk, or an agent clears its own unit after the owner
// directs it in chat. A signed owner command may also release one parked row. Stopped units stay listed, persisted, so the owner can always find Resume.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

internal sealed class ControlRequest {
    public string command,signature;
    public string op, client, route, action, site, risk, id, thread;
    internal int caller;
    internal long callerStarted;
    internal long vaultStarted,reviewUntil;
    public bool ownerForm {get;set;}
    public string[] rename {get;set;}
    public string[] sites {get;set;}
    public string colorKey {get;set;}
    internal string inventory,modeKey,modeIntegration;
    internal ModePolicy policy;
    internal Review review;
    internal string decision;
    public string task {get;set;}
    public string transfer {get;set;}
    public string scope {get;set;}
    public string turn {get;set;}
    // Display-only thread facts from the launcher's own T3 lookup. Never authorization.
    public string title {get;set;}
    public string environment {get;set;}
    public bool question {get;set;}
    public long hwnd {get;set;}
    public int pid {get;set;}
    public bool observe;
    public bool windowAlternative {get;set;}
    public bool input {get;set;}
    public bool physicalPointer {get;set;}
}
internal sealed class Work {
    internal string colorKey;
    internal long vaultStarted;
    internal ControlRequest grant;
    internal long activity;
    internal bool completed,lost;
    internal int caller;
    internal long callerStarted;
    internal string title="",outcome="",turn;
    internal ModePolicy policy;
    internal string modeKey,modeIntegration;
    public string client, route, action, id, subject, risk, thread;
    public long hwnd, until, seq;
    public int pid;
    public bool active, input, physicalPointer, contender, fullDisplay, siteChecked;
    public Source source;
    public string transfer;
    public string Key {get {return client+"."+id;}}
    public string Label {get {return route+"   /   "+(active?action:"Waiting for next step");}}
}
internal sealed class Preferences {
    public bool reducedMotion, quiet, ask, compact,bottom;
    public bool transfers=true,randomize=true,minimal;
    public string monitor;
    public string color="Gold";
    public Dictionary<string,string> sessionColors=new Dictionary<string,string>();
    public Dictionary<string,string> permissions=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
}
// A stopped unit the owner can resume: one agent thread on one route family, or one
// thread-less client. Kept for display so Resume stays reachable after work expires.
internal sealed class HoldOrigin {
    public string utc,control,app;
    public HoldOrigin(){}
    internal HoldOrigin(string control,string app){
        utc=DateTime.UtcNow.ToString("o");this.control=control;this.app=app;
    }
}
internal sealed class Parked {
    public HoldOrigin origin;
    public bool ended;
    internal string ResumeCommand {get{return "resume "+(ControlState.Unit(key)?"thread:"+key.Split('|')[0]:"client:"+client)+" "+ControlState.Family(route);}}
    public string key, client, source, thread, route, last;
    public long seq;
}
// Persisted stops. A stopped client stays stopped. A fenced unit (thread and route family)
// or fenced source cannot open a replacement session. After Stop All is partly resumed,
// the gate keeps every arrival not explicitly allowed stopped until nothing remains stopped.
internal sealed class SessionHolds {
    public List<string> clients=new List<string>(), sources=new List<string>(), allowed=new List<string>(), units=new List<string>();
    public List<Parked> parked=new List<Parked>();
    public bool all;
    public HoldOrigin global;
    internal bool Empty {get{return clients.Count==0&&sources.Count==0&&units.Count==0&&!all;}}
    internal SessionHolds Copy(){
        return new SessionHolds{global=global,clients=new List<string>(clients),sources=new List<string>(sources),allowed=new List<string>(allowed),
            units=new List<string>(units),parked=parked.Select(p=>new Parked{ended=p.ended,origin=p.origin,key=p.key,client=p.client,source=p.source,thread=p.thread,route=p.route,last=p.last,seq=p.seq}).ToList(),all=all};
    }
}
internal sealed class ThreadMeta {
    internal string title="",environment="",turn;
    internal bool question;
    internal long at;
}
// A presentation state machine only. A hidden view never clears a hold or
// admits a request. Timings use the desk's monotonic clock.
internal sealed class OverlayFlow {
    internal bool hidden=true,manual,closedHold,fold;
    internal long endAt=-1;
    internal string caption="";
    internal byte opacity=255;
    internal int lift;
    bool hadTasks;
    internal void Restore(){closedHold=false;manual=true;hidden=false;Reset();}
    internal void Close(bool held){closedHold=held;manual=false;hidden=true;hadTasks=false;Reset();}
    void Reset(){fold=false;endAt=-1;caption="";opacity=255;lift=0;}
    internal void Step(long now,bool work,bool held,bool expanded,bool reduced,string result){
        if(!held)closedHold=false;
        if(closedHold){hidden=true;return;}
        if(work||held){
            hadTasks=work;manual=false;hidden=false;Reset();return;
        }
        if(hadTasks){
            hadTasks=false;
            endAt=now+(expanded&&!reduced?140:0);
            caption=String.IsNullOrEmpty(result)?"Task ended":result;
        }
        if(endAt<0){hidden=!manual;return;}
        fold=now<endAt&&!reduced;
        long elapsed=now-endAt;
        if(elapsed<(reduced?940:1080)){
            float t=Math.Max(0,elapsed-940)/140f;
            opacity=(byte)Math.Max(1,255-(int)Math.Round(t*255));lift=(int)Math.Round(6*t);
            return;
        }
        Close(false);
    }
}
internal sealed class ControlState {
    internal readonly string root;
    internal readonly Dictionary<string,Work> jobs=new Dictionary<string,Work>();
    // Requests waiting for the single physical seat, keyed like jobs. Never a queued action.
    internal readonly Dictionary<string,Work> contenders=new Dictionary<string,Work>();
    internal readonly HashSet<string> observeFirst=new HashSet<string>();
    internal readonly HashSet<string> released=new HashSet<string>();
    internal readonly Dictionary<string,string> runningSince=new Dictionary<string,string>();
    readonly Dictionary<string,long> firstSeen=new Dictionary<string,long>();
    readonly Dictionary<string,Source> clientSource=new Dictionary<string,Source>();
    // Launcher-provided thread per client and display facts per thread.
    internal readonly Dictionary<string,string> clientThread=new Dictionary<string,string>();
    readonly Dictionary<string,int> adapterPids=new Dictionary<string,int>();
    internal readonly Dictionary<string,ThreadMeta> threads=new Dictionary<string,ThreadMeta>(StringComparer.Ordinal);
    // When the last stop landed. Resume ignores clicks inside the following 0.9 s.
    internal long stoppedAt=-100000;
    sealed class Probe {
        internal string owner,turn;
        internal long started;
        internal bool ready;
    }
    readonly Dictionary<string,Probe> probes=new Dictionary<string,Probe>();
    internal SessionHolds scoped=new SessionHolds();
    internal Preferences settings;
    internal Source pendingSource;
    internal string outcome="Task ended";
    internal string hold="", note="Ready", pending="", show="", deciding="", pendingAction="", pendingRisk="";
    // Key of the one request allowed to move the real pointer or send keys.
    internal string seat;
    internal long revision;
    internal string generation=Guid.NewGuid().ToString("N");
    long sequence;
    internal bool valid=true;
    internal Func<string,string,string,string> askOwner;
    // Name of an outside peer that is driving this PC on its own right now (Muse for Windows
    // computer control), or "". Keebzy observes it and never controls it.
    internal Func<string> peer;
    internal string Peer {get{var p=peer;return p==null?"":p()??"";}}
    internal Action<string> notify;
    internal Action changed;
    internal readonly Stopwatch clock=Stopwatch.StartNew();
    internal long Now {get{return clock.ElapsedMilliseconds;}}
    internal ControlState(string dir){
        privateDesktop=PrivatePixels;
        root=dir;Directory.CreateDirectory(root);
        settings=new Preferences();
        try {
            if(File.Exists(FileName("settings.json")))settings=new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(FileName("settings.json")));
            if(settings==null||settings.permissions==null)throw new InvalidDataException();
            if(settings.sessionColors==null)settings.sessionColors=new Dictionary<string,string>();
            // Earlier releases also persisted a soft pause. Pausing no longer exists.
            if(File.Exists(FileName("hold"))){
                if(File.ReadAllText(FileName("hold")).Trim()=="paused")File.Delete(FileName("hold"));
                else hold="stopped";
            }
            if(File.Exists(FileName("sessions.json"))){
                scoped=new JavaScriptSerializer().Deserialize<SessionHolds>(File.ReadAllText(FileName("sessions.json")));
                if(scoped==null||scoped.clients==null||scoped.sources==null||scoped.allowed==null)throw new InvalidDataException();
                // 0.5.x files have no units, parked or gate.
                if(scoped.units==null)scoped.units=new List<string>();
                if(scoped.parked==null)scoped.parked=new List<Parked>();
                if(scoped.parked.Count>512||scoped.parked.Any(p=>p==null||!Safe(p.client)||!(Unit(p.key)||p.key==p.client)))throw new InvalidDataException();
                foreach(var p in scoped.parked)if(p.thread!=null)clientThread[p.client]=p.thread;
                sequence=scoped.parked.Count==0?0:scoped.parked.Max(p=>p.seq);
            }
            if(File.Exists(FileName("observe")))observeFirst.Add("*");
        }catch{valid=false;hold="stopped";settings=new Preferences();scoped=new SessionHolds();note="Settings unavailable. Review before enabling.";}
    }
    string FileName(string name){return Path.Combine(root,name);}
    void Write(string name,string text){
        string path=FileName(name),tmp=path+".new";
        File.WriteAllText(tmp,text,new UTF8Encoding(false));
        if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
    }
    // An explicit permission edit invalidates outstanding observations and
    // handoffs without releasing the input seat while dispatch is draining.
    internal void PolicyChanged(){
        CancelReviews(null);
        NewGeneration();
        released.Clear();observeFirst.Add("*");
        foreach(var job in jobs.Values)job.siteChecked=false;
        Change();
    }
    internal void Save(){Write("settings.json",new JavaScriptSerializer().Serialize(settings));valid=true;Change();}
    internal void Change(bool invalidateApproval=true){if(invalidateApproval)revision++;if(changed!=null)changed();}
    void Release(){seat=null;contenders.Clear();}
    internal void RevokeForPeer(){
        CancelReviews(null);
        NewGeneration();
        foreach(var j in jobs.Values){j.active=false;j.input=false;}
        Release();released.Clear();observeFirst.Add("*");Change();
    }
    // Stop everything on this PC. Persist first, then invalidate every grant and waiter.
    bool ReconcileStop(){
        string marker=FileName("pending-stop");
        if(!File.Exists(marker))return false;
        string control="Pending Stop",app="Unknown";
        try{
            string markerText=File.ReadAllText(marker);
            if(new[]{"chrome:popup","chrome:page","chrome:esc","chrome:owner"}.Contains(markerText)){
                app="Chrome";control=markerText=="chrome:esc"?"Escape":markerText=="chrome:popup"?"Popup Stop":markerText=="chrome:page"?"Page Stop":"Stop";
            }
        }catch{} // Unreadable provenance must not delay Stop.
        Hold("stopped",control,app);
        try{if(valid&&File.Exists(FileName("hold")))File.Delete(marker);}catch{valid=false;}
        return true;
    }
    void AuditHold(string action,string row,HoldOrigin origin){
        try{
            var line=new JavaScriptSerializer().Serialize(new{utc=DateTime.UtcNow.ToString("o"),action,row,origin});
            File.AppendAllText(FileName("owner-audit.jsonl"),line+"\n",new UTF8Encoding(false));
        }catch{note="Check storage · hold audit unavailable";}
    }
    internal void Hold(string why,string control="Stop all",string app="Keebzy"){
        NewGeneration();
        if(why!="stopped")return;
        var origin=new HoldOrigin(control,app);
        if(hold=="stopped"){AuditHold("stop repeated","all",origin);return;}
        try{Write("hold","stopped");Write("observe","1");}catch{valid=false;note="Storage error. Control locked.";}
        CancelReviews(null);probes.Clear();hold="stopped";note="Paused by owner";stoppedAt=Now;
        var next=scoped.Copy();
        next.global=origin;
        foreach(var j in jobs.Values.Concat(contenders.Values).OrderBy(j=>FirstSeen(j.client)))Park(next,j.client,j.route,j.source,j.active?DeskProjection.Activity(j):"");
        foreach(var j in jobs.Values){j.active=false;j.input=false;}
        try{Write("sessions.json",new JavaScriptSerializer().Serialize(next));scoped=next;}catch{valid=false;note="Storage error. Control locked.";}
        AuditHold("stop","all",origin);
        Release();released.Clear();observeFirst.Add("*");
        Change();
        if(notify!=null)notify(note);
    }
    internal Source SourceOf(string client){Source s;return clientSource.TryGetValue(client??"",out s)?s:Sources.Unknown;}
    internal static string Family(string route){return route=="Chrome"?"Chrome":"Desktop";}
    internal static bool Unit(string key){
        var parts=(key??"").Split('|');
        return parts.Length==2&&ModePolicy.ThreadKey(parts[0])!=null&&(parts[1]=="Chrome"||parts[1]=="Desktop");
    }
    // A T3 thread is the unit of work. Its route families stop and resume independently,
    // and a replacement transport for the same thread inherits the stop.
    internal string UnitOf(string client,string route){
        string thread=ModePolicy.ThreadKey(ThreadOf(client));
        return thread==null?"":thread+"|"+Family(route);
    }
    // Keep scoped stops independent. Restart and global permission changes
    // fence every scope, including a session stopped and resumed between polls.
    readonly Dictionary<string,string> authorizationEpochs=new Dictionary<string,string>();
    void NewGeneration(){
        generation=Guid.NewGuid().ToString("N");
        authorizationEpochs.Clear();
    }
    internal string AuthorizationEpoch(string client,string route){
        string unit=UnitOf(client,route),epoch;
        return authorizationEpochs.TryGetValue(unit!=""?unit:client??"",out epoch)?epoch:generation;
    }
    internal bool BrowserReview(Review r){
        string client=r.managedClient;
        if(!valid||!Safe(client)||IsStopped(client,"Chrome")||r.authorizationEpoch!=AuthorizationEpoch(client,"Chrome"))return false;
        var source=SourceOf(client);
        if(source==Sources.Unknown||r.modeIntegration!=source.id||r.modeKey!=AgentKey(source,client))return false;
        if(r.granted)return DisplayPolicy(r.modeKey,r.modeIntegration).mode=="copilot";
        return jobs.Values.Any(j=>j.active&&j.client==client&&j.modeKey==r.modeKey&&j.modeIntegration==r.modeIntegration&&
            j.route=="Chrome"&&j.until>=Now&&j.policy!=null&&j.policy.mode=="copilot");
    }
    static string UnitOf(ControlRequest r){
        string thread=r==null||r.client=="workstation"?null:ModePolicy.ThreadKey(r.thread);
        return thread==null?"":thread+"|"+Family(r.route);
    }
    void Park(SessionHolds next,string client,string route,Source source,string last="",HoldOrigin origin=null){
        if(String.IsNullOrEmpty(client))return;
        string unit=UnitOf(client,route),key=unit!=""?unit:client;
        var existing=next.parked.FirstOrDefault(p=>p.key==key);
        if(existing!=null){
            if(!String.IsNullOrEmpty(last)&&String.IsNullOrEmpty(existing.last))existing.last=Clean(last,120);
            return;
        }
        if(next.parked.Count>=512)return;
        string thread;clientThread.TryGetValue(client,out thread);
        if(String.IsNullOrEmpty(last)){
            var activeJob=jobs.Values.FirstOrDefault(j=>j.client==client&&j.active);
            if(activeJob!=null)last=DeskProjection.Activity(activeJob);
        }
        next.parked.Add(new Parked{origin=origin??next.global,key=key,client=client,source=(source??Sources.Unknown).id,thread=unit!=""?thread:null,route=route,last=Clean(last,120),seq=++sequence});
    }
    // Pause every route of one agent (one thread across Chrome+Windows, or one thread-less client).
    internal void PauseAgent(AgentRow agent){
        if(agent==null||agent.routes.Count==0)return;
        foreach(var r in agent.routes)if(!r.stopped)StopSession(r.client,r.route,"Roster Pause");
    }
    // End removes jobs from the roster but keeps their holds available for recovery.
    // Returns true if anything was removed.
    internal bool EndAgent(AgentRow agent){
        if(agent==null||!agent.AllStopped||!valid||pending!="")return false;
        var keys=new HashSet<string>(agent.routes.Select(r=>r.key),StringComparer.Ordinal);
        var clients=new HashSet<string>(agent.routes.Select(r=>r.client),StringComparer.Ordinal);
        string thread=agent.thread;
        var next=scoped.Copy();
        bool changed=false;
        foreach(var p in next.parked.Where(p=>keys.Contains(p.key)||clients.Contains(p.client)||
            (!String.IsNullOrEmpty(thread)&&p.thread==thread))){
            p.ended=true;p.last="";changed=true;
        }
        // Ending a roster entry never authorizes this or another agent to resume.
        foreach(var k in jobs.Where(x=>clients.Contains(x.Value.client)||(!String.IsNullOrEmpty(thread)&&ThreadOf(x.Value.client)==thread)).Select(x=>x.Key).ToList()){
            jobs.Remove(k);changed=true;
        }
        foreach(var k in contenders.Where(x=>clients.Contains(x.Value.client)).Select(x=>x.Key).ToList()){
            contenders.Remove(k);changed=true;
        }
        if(seat!=null&&!jobs.ContainsKey(seat))seat=null;
        Forget();
        try{
            Write("sessions.json",new JavaScriptSerializer().Serialize(next));
            scoped=next;
        }catch{valid=false;note="Storage error. Control locked.";Change();return false;}
        note=agent.label+" ended";
        Change();
        return changed;
    }
    // Owner Stop on one listed route.
    internal void StopSession(string client){StopSession(client,null);}
    internal void StopSession(string client,string route,string control="Activity Pause",string app="Keebzy"){
        if(String.IsNullOrEmpty(client))return;
        var source=SourceOf(client);
        if(route==null)route=jobs.Values.Concat(contenders.Values).Where(j=>j.client==client).Select(j=>j.route).FirstOrDefault()??"Desktop";
        string unit=UnitOf(client,route);
        var next=scoped.Copy();
        if(!next.clients.Contains(client))next.clients.Add(client);
        if(unit!=""){
            if(!next.units.Contains(unit))next.units.Add(unit);
            next.allowed.Remove(unit);
        }else if(source!=Sources.Unknown&&!next.sources.Contains(source.id)){
            next.sources.Add(source.id);
            foreach(var other in clientSource.Where(x=>x.Value==source&&x.Key!=client&&!next.allowed.Contains(x.Key)))next.allowed.Add(other.Key);
        }
        next.allowed.Remove(client);
        var origin=new HoldOrigin(control,app);
        Park(next,client,route,source,"",origin);
        try{Write("sessions.json",new JavaScriptSerializer().Serialize(next));Write("observe","1");}
        catch{Hold("stopped","Pause storage failure");return;}
        scoped=next;stoppedAt=Now;
        AuditHold("pause",unit!=""?unit:client,origin);
        authorizationEpochs[unit!=""?unit:client]=Guid.NewGuid().ToString("N");
        probes.Clear();
        // One thread can hold several transport connections in this family.
        // Fence admitted jobs and pending decisions on all of them, even when
        // Stop and Resume both land before the next poll.
        var affected=new HashSet<string>{client};
        if(unit!="")foreach(var j in jobs.Values.Concat(contenders.Values).Concat(waiting.Values).Concat(grants.Values))
            if(UnitOf(j.client,j.route)==unit)affected.Add(j.client);
        foreach(var c in affected){
            CancelReviews(c);
            released.Remove(c);observeFirst.Add(c);
        }
        foreach(var j in jobs.Values.Where(j=>affected.Contains(j.client))){
            j.active=false;j.input=false;
            if(seat==j.Key)seat=null;
        }
        foreach(var k in contenders.Where(x=>affected.Contains(x.Value.client)).Select(x=>x.Key).ToList())contenders.Remove(k);
        note=source.name+" "+(unit!=""?Family(route)+" ":"")+"stopped";Change();
        if(notify!=null)notify(note);
    }
    internal bool Stopped {get{return hold!=""||!scoped.Empty;}}
    // Whether a listed route is stopped, for display.
    internal bool IsStopped(string client,string route){
        if(hold!="")return true;
        return Scoped(client,SourceOf(client),UnitOf(client,route))!="";
    }
    // Resume one stopped unit, by owner hardware input or by the stopped agent after the
    // owner directs it in chat. A global Stop All becomes a gate so every other stopped
    // unit, and anything new, stays stopped. When nothing remains stopped, all clears.
    internal string ResumeUnit(string key,string reason,bool preserveGate=false){
        if(ReconcileStop())return "stopped";
        if(hold!="")NewGeneration();
        if(!valid||pending!="")return "approval_pending";
        if(String.IsNullOrEmpty(key))return "invalid_request";
        var next=scoped.Copy();
        if(hold!=""){
            foreach(var j in jobs.Values.Concat(contenders.Values))Park(next,j.client,j.route,j.source);
            foreach(var p in next.parked){
                if(Unit(p.key)){if(!next.units.Contains(p.key))next.units.Add(p.key);}
                else if(!next.clients.Contains(p.client))next.clients.Add(p.client);
            }
            next.all=true;
        }
        var parked=next.parked.FirstOrDefault(p=>p.key==key);
        string client=parked!=null?parked.client:key;
        next.parked.RemoveAll(p=>p.key==key);
        if(Unit(key)){
            string family=key.Split('|')[1],thread=key.Split('|')[0];
            next.units.Remove(key);
            // Clients bound to this thread on this family, and none still parked elsewhere.
            foreach(var c in clientThread.Where(x=>x.Value==thread).Select(x=>x.Key).ToList())
                if(!next.parked.Any(p=>p.client==c)&&!jobs.Values.Concat(contenders.Values).Any(j=>j.client==c&&Family(j.route)!=family))next.clients.Remove(c);
            if(parked!=null&&!next.parked.Any(p=>p.client==parked.client))next.clients.Remove(parked.client);
            if(next.all&&!next.allowed.Contains(key))next.allowed.Add(key);
        }else{
            next.clients.Remove(client);
            var source=parked!=null?Sources.Get(parked.source):SourceOf(client);
            if(!next.parked.Any(p=>p.source==source.id&&!Unit(p.key)))next.sources.Remove(source.id);
            if((next.all||next.sources.Contains(source.id))&&!next.allowed.Contains(client))next.allowed.Add(client);
        }
        // A signature for one route never authorizes opening the gate to future clients.
        bool done=!(preserveGate&&next.all)&&next.clients.Count==0&&next.units.Count==0&&next.sources.Count==0&&next.parked.Count==0;
        try{
            Write("observe","1");
            if(done){if(File.Exists(FileName("sessions.json")))File.Delete(FileName("sessions.json"));}
            else Write("sessions.json",new JavaScriptSerializer().Serialize(next));
            if(File.Exists(FileName("hold")))File.Delete(FileName("hold"));
        }catch{valid=false;note="Storage error. Control locked.";Change();return "storage_error";}
        scoped=done?new SessionHolds():next;hold="";
        authorizationEpochs[key]=Guid.NewGuid().ToString("N");
        released.Remove(client);observeFirst.Add(client);probes.Clear();
        if(Unit(key))foreach(var c in clientThread.Where(x=>x.Value==key.Split('|')[0]).Select(x=>x.Key)){
            released.Remove(c);observeFirst.Add(c);
        }
        if(firstSeen.ContainsKey(client))runningSince[client]=DateTime.UtcNow.ToString("o");
        AuditHold(reason,key,parked==null?null:parked.origin);
        note=reason;Change();
        return "ok";
    }
    // The unit an agent may resume for itself: its thread on this route family, else its client.
    internal string ResumeKey(ControlRequest r){
        string unit=UnitOf(r);
        if(unit!="")return unit;
        var parked=scoped.parked.FirstOrDefault(p=>p.client==r.client);
        return parked!=null?parked.key:r.client;
    }
    string Scoped(string client,Source source,string unit=""){
        if(scoped.clients.Contains(client))return "stopped";
        if(unit!=""&&scoped.units.Contains(unit))return "stopped";
        bool allowed=scoped.allowed.Contains(client)||unit!=""&&scoped.allowed.Contains(unit);
        if(scoped.sources.Contains(source.id)&&!allowed)return "stopped";
        if(scoped.all&&!allowed)return "stopped";
        return "";
    }
    // Resume All: the owner's local control clears every stop.
    internal void Resume(string reason="Ready for a fresh observation"){
        if(ReconcileStop())return;
        NewGeneration();
        if(!valid||pending!="")return;
        Write("observe","1");File.Delete(FileName("hold"));File.Delete(FileName("sessions.json"));
        AuditHold(reason,"all",scoped.global);
        CancelReviews(null);scoped=new SessionHolds();Release();probes.Clear();clientThread.Clear();adapterPids.Clear();runningSince.Clear();
        released.Clear();observeFirst.Add("*");hold="";jobs.Clear();firstSeen.Clear();note=reason;Change();
    }
    // Explicit terminal results are distinct from retirement of stale
    // display records. Neither an open socket nor time alone proves success.
    internal static string TaskTitle(string text){
        text=Clean(text,120);
        if(Regex.IsMatch(text,@"(?i)(?:https?://|[a-z]+://|\b(?:bearer|password|passcode|api[_ -]?key|secret|token)\s*[:= ]\s*\S+|[a-z0-9_-]{36,})"))return "";
        return text;
    }
    internal void ReconcileThread(string thread,ThreadMeta current,long started){
        var prev=Meta(thread);
        if(current==null||(prev!=null&&prev.at>started))return;
        current.at=Now;
        if(current.title==""&&prev!=null)current.title=prev.title;
        threads[thread]=current;
        foreach(var j in jobs.Values.Where(w=>w.source==Sources.T3&&ThreadOf(w.client)==thread&&!w.active&&!w.lost&&w.activity>=0).ToList()){
            if(current.turn!=null&&(j.turn==null||current.turn==j.turn)){j.turn=current.turn;j.until=Now+20000;}
            else if(j.turn!=null&&current.turn!=j.turn&&!current.question){
                CancelReviews(j.client);
                Retire(j,"Task ended");
            }else if(current.question)j.until=Now+20000;
        }
        Forget();Change(false);
    }
    internal string Title(string client,Source source){
        var meta=source==Sources.T3&&source!=Sources.Unknown?Meta(ThreadOf(client)):null;
        if(meta!=null&&meta.title!="")return meta.title;
        return jobs.Values.Where(j=>j.client==client&&j.source==source&&j.title!="").Select(j=>j.title).FirstOrDefault()??"";
    }
    internal bool ConfirmedStop(){
        try{return hold=="stopped"&&valid&&seat==null&&!jobs.Values.Any(j=>j.active)&&waiting.Count==0&&
            File.ReadAllText(FileName("hold")).Trim()=="stopped"&&File.ReadAllText(FileName("observe")).Trim()=="1";}
        catch{return false;}
    }
    internal bool Running {get{return hold==""&&(waiting.Count>0||contenders.Count>0||jobs.Values.Any(j=>!IsStopped(j.client,j.route)));}}
    internal bool StopAndClose(){
        if(hold==""&&!scoped.Empty&&!Running){
            // A scoped pause must not silently become a global Stop.
            try{
                var json=new JavaScriptSerializer();
                var disk=json.Deserialize<SessionHolds>(File.ReadAllText(FileName("sessions.json")));
                if(valid&&seat==null&&disk!=null&&disk.all==scoped.all&&disk.clients.SequenceEqual(scoped.clients)&&
                    disk.units.SequenceEqual(scoped.units)&&disk.allowed.SequenceEqual(scoped.allowed)&&disk.sources.SequenceEqual(scoped.sources))return true;
            }catch{}
            note="Pause could not be verified";Change(false);return false;
        }
        if(!ConfirmedStop()){
            if(hold=="")Hold("stopped","Stop and close");
            if(!ConfirmedStop()){note="Stop could not be verified";Change(false);return false;}
        }
        return true;
    }
    long nextReconcile;
    static bool Gone(Work j){
        if(j.caller<=0||j.callerStarted==0)return false;
        long born;string image;
        return !Sources.Describe((uint)j.caller,out image,out born)||j.callerStarted!=born;
    }
    void Retire(Work j,string reason){
        jobs.Remove(j.Key);
        string result=j.outcome!=""?j.outcome:reason;
        if(outcome!="Check result"&&(result!="All done"||outcome=="Task ended"||outcome=="All done"))outcome=result;
    }
    void Lose(Work j){
        j.lost=true;
        if(j.active){
            // Retain the seat until the native dispatch drains or expires.
            j.outcome=j.input?"Check result":"Interrupted";
            j.activity=-Math.Abs(j.activity);
        }else Retire(j,"Disconnected");
    }
    internal void Expire(long now){
        ReconcileStop();
        foreach(var w in waiting.Values)w.until=now+8000;
        foreach(var id in probes.Where(p=>now-p.Value.started>=5000).Select(p=>p.Key).ToList())probes.Remove(id);
        // The approval dialog pumps timer ticks. Dropping an unrelated waiting
        // row must refresh the roster without revoking the pending decision.
        bool dirty=false,invalidate=false;
        if(now>=nextReconcile){
            nextReconcile=now+1800;
            foreach(var j in jobs.Values.Concat(grants.Values).Distinct().Where(w=>!w.lost&&Gone(w)).ToList()){
                CancelReviews(j.client);
                if(jobs.ContainsKey(j.Key))Lose(j);
                dirty=true;
            }
        }
        foreach(var k in jobs.Where(x=>x.Value.until<now).Select(x=>x.Key).ToList()){
            invalidate|=jobs[k].active||k==deciding;
            var j=jobs[k];
            Retire(j,j.active?(j.input?"Check result":"Interrupted"):"Session idle");
            dirty=true;
        }
        foreach(var k in contenders.Where(x=>x.Value.until<now).Select(x=>x.Key).ToList()){
            invalidate|=k==deciding;
            contenders.Remove(k);outcome="Interrupted";dirty=true;
        }
        if(seat!=null&&!jobs.ContainsKey(seat)){seat=null;dirty=invalidate=true;}
        if(dirty){Forget();if(hold=="")note="Activity expired";Change(invalidate);}
    }
    void Forget(){
        foreach(var c in firstSeen.Keys.Where(c=>!jobs.Values.Any(j=>j.client==c)&&!contenders.Values.Any(j=>j.client==c)).ToList()){firstSeen.Remove(c);runningSince.Remove(c);}
    }
    internal long FirstSeen(string client){long n;return firstSeen.TryGetValue(client,out n)?n:long.MaxValue;}
    void Seen(string client,Source source){
        if(!firstSeen.ContainsKey(client))firstSeen[client]=++sequence;
        if(!runningSince.ContainsKey(client))runningSince[client]=DateTime.UtcNow.ToString("o");
        clientSource[client]=source;
    }
    void Bind(ControlRequest r,Source source){
        string thread=ModePolicy.ThreadKey(r.thread,source.id=="t3");
        if(thread==null||r.client=="workstation")return;
        if(clientThread.Count>=256&&!clientThread.ContainsKey(r.client)){
            // A new stdio process gets a new client UUID. Only reclaim bindings
            // whose pipe peer has exited and which carry no outstanding work.
            var keep=new HashSet<string>(scoped.clients.Concat(scoped.allowed));
            foreach(var row in scoped.parked)keep.Add(row.client);
            foreach(var job in jobs.Values.Concat(contenders.Values).Concat(waiting.Values).Concat(grants.Values))
                keep.Add(job.client);
            foreach(var offer in offers.Values){keep.Add(offer.browser);keep.Add(offer.desktop);}
            var live=new HashSet<int>();
            try{
                foreach(var process in Process.GetProcesses())using(process)live.Add(process.Id);
            }catch{return;}
            foreach(var pair in adapterPids.ToList()){
                var client=pair.Key;
                if(keep.Contains(client)||live.Contains(pair.Value))continue;
                adapterPids.Remove(client);clientThread.Remove(client);clientSource.Remove(client);
                released.Remove(client);observeFirst.Remove(client);
            }
            if(clientThread.Count>=256)return;
        }
        clientThread[r.client]=thread;
        if(r.caller>0)adapterPids[r.client]=r.caller;
    }
    internal static string Clean(string s,int max){
        if(String.IsNullOrEmpty(s))return "";
        var t=new string(s.Where(c=>!Char.IsControl(c)&&!(c>='\u202A'&&c<='\u202E')&&!(c>='\u2066'&&c<='\u2069')).ToArray()).Trim();
        return t.Length>max?t.Substring(0,max-1).TrimEnd()+"\u2026":t;
    }
    internal string ThreadOf(string client){string t;return clientThread.TryGetValue(client??"",out t)?t:null;}
    internal ThreadMeta Meta(string thread){ThreadMeta m;return threads.TryGetValue(thread??"",out m)?m:null;}
    static bool Safe(string s){return s!=null&&Regex.IsMatch(s,@"^[a-zA-Z0-9_-]{1,90}$");}
    // The elected adapter runs its own launcher. A sample is display lifecycle
    // information only: it never grants a lease, unblocks input or consumes Show.
    internal object SampleTurn(ControlRequest r,Source source,long now){
        string thread=ModePolicy.ThreadKey(r.thread);
        if(source!=Sources.T3||source==Sources.Unknown||!Safe(r.client)||!Safe(r.id)||thread==null)
            return new {result="invalid_request"};
        if(hold!=""||Scoped(r.client,source,UnitOf(r))!="")return new {result="stopped"};
        if(pending!="")return new {result="approval_pending"};
        string key=r.client+"."+r.id;
        Probe p;
        if(!probes.TryGetValue(thread,out p)||now-p.started>=5000){
            if(r.op!="probe")return new {result="expired"};
            probes[thread]=new Probe{owner=key,started=now};
            return new {result="lookup"};
        }
        if(r.op=="publish"){
            if(p.owner!=key||p.ready)return new {result="expired"};
            if(r.turn!=null&&(r.turn.Length==0||r.turn.Length>512))return new {result="invalid_request"};
            p.turn=r.turn;p.ready=true;
            if(r.title!=null||r.environment!=null){
                string env=r.environment!=null&&Regex.IsMatch(r.environment,"^[A-Za-z0-9_-]{1,64}$")?r.environment:"";
                string id=thread;
                if(threads.Count>=256&&!threads.ContainsKey(id))threads.Remove(threads.OrderBy(x=>x.Value.at).First().Key);
                var old=Meta(id);
                string title=TaskTitle(r.title);
                threads[id]=new ThreadMeta{title=title==""&&old!=null?old.title:title,environment=env,question=r.question,at=now,turn=r.turn};
                Change();
            }
        }
        if(!p.ready)return new {result="pending"};
        return new {result="sample",turn=p.turn,age=now-p.started};
    }
    static string Friendly(string s){
        switch(s){
            case "take_snapshot":case "browser_snapshot":return "Reading page";
            case "evaluate_script":return "Running page script";
            case "screenshot":case "take_screenshot":case "browser_take_screenshot":return "Reading screen";
            case "type_text":case "fill":case "browser_type":case "browser_fill_form":return "Typing";
            case "press_keys":case "press_key":return "Using keyboard";
            case "mouse_move":case "hover":return "Moving pointer";
            case "wait":return "Waiting";
            case "new_page":case "navigate_page":case "browser_navigate":return "Opening page";
            case "click":case "click_at":case "browser_click":return "Clicking";
            case "vault_rename":return "Rename 1Password item";
            case "vault_favorites":return "Favorites";
            case "vault_all_items":return "All Items";
            case "vault_watchtower":return "Watchtower";
            case "verified_input":return "Editing control";
            default:return s.Replace('_',' ');
        }
    }
    [DllImport("user32.dll")] internal static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    // Full-display capture can include an unrelated protected window even
    // when a browser handoff is bound to the right tab. Never read window text.
    delegate bool VisitWindow(IntPtr window,IntPtr context);
    [DllImport("user32.dll")] static extern bool EnumWindows(VisitWindow callback,IntPtr context);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds {internal int left,top,right,bottom;}
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out Bounds bounds);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    internal Func<bool,bool> privateDesktop;
    // The pinned Cua driver captures the primary display, whose origin is (0,0).
    // Workstation may capture other monitors. Never infer scope from the largest overlap.
    internal static bool OnPrimary(int left,int top,int right,int bottom,int width,int height){
        if(width<=0||height<=0||right<left||bottom<top)return true;
        return left<right&&top<bottom&&right>0&&bottom>0&&left<width&&top<height;
    }
    static bool CanAppear(IntPtr window,int width,int height){
        if(!IsWindowVisible(window)||IsIconic(window))return false;
        int cloaked;
        if(DwmGetWindowAttribute(window,14,out cloaked,sizeof(int))==0&&cloaked!=0)return false;
        Bounds b;
        return width<=0||!GetWindowRect(window,out b)||OnPrimary(b.left,b.top,b.right,b.bottom,width,height);
    }
    bool PrivatePixels(bool primary){
        try{
            int width=primary?GetSystemMetrics(0):0,height=primary?GetSystemMetrics(1):0;
            int self=Process.GetCurrentProcess().Id;
            return !EnumWindows(delegate(IntPtr window,IntPtr unused){
                if(!CanAppear(window,width,height))return true;
                int pid;
                string image;
                if(GetWindowThreadProcessId(window,out pid)==0)return !CanAppear(window,width,height);
                if(pid==self)return true;
                if(WindowIdentity(window.ToInt64(),pid,out image)!="ok")return !CanAppear(window,width,height);
                string name=Path.GetFileNameWithoutExtension(image).ToLowerInvariant(),decision;
                return !Protection.builtinProtected.Contains(name)&&!Protection.passwordApps.Contains(name)&&
                    !(settings.permissions.TryGetValue(image,out decision)&&decision=="block");
            },IntPtr.Zero);
        }catch{return true;}
    }
    internal static string App(long hwnd,int expected){
        string image;
        return WindowIdentity(hwnd,expected,out image)=="ok"?image:"";
    }
    static string WindowIdentity(long hwnd,int expected,out string image){
        image="";
        int pid;long created;
        if(hwnd==0||expected<=0||GetWindowThreadProcessId((IntPtr)hwnd,out pid)==0||pid!=expected)return "target_changed";
        // MainModule needs memory access that hardened apps can deny.
        bool known=Sources.Describe((uint)pid,out image,out created);
        if(GetWindowThreadProcessId((IntPtr)hwnd,out pid)==0||pid!=expected)return "target_changed";
        return known&&!String.IsNullOrEmpty(image)?"ok":"identity_unavailable";
    }
    static string Site(ControlRequest r){
        if(String.IsNullOrEmpty(r.site))return "";
        Uri url;
        if(r.site.Length>512||!Uri.TryCreate(r.site,UriKind.Absolute,out url)||!(url.Scheme=="http"||url.Scheme=="https")||url.UserInfo!="")return "";
        return url.GetLeftPart(UriPartial.Authority);
    }
    internal string ModeFile {get{return FileName("modes.json");}}
    internal bool ownerQueue;
    internal readonly Dictionary<ControlRequest,Work> waiting=new Dictionary<ControlRequest,Work>();
    readonly Dictionary<ControlRequest,Work> grants=new Dictionary<ControlRequest,Work>();
    internal IEnumerable<Review> Reviews {
        get{return waiting.Keys.Where(r=>r.decision==null).Concat(grants.Keys).Select(r=>r.review);}
    }
    internal bool Choose(Review review,string choice){
        var r=waiting.Keys.Concat(grants.Keys).FirstOrDefault(q=>q.review==review);
        if(r==null||r.vaultStarted!=0&&Now>=r.reviewUntil)return false;
        // Active leases keep the grant reference until completion. Removing
        // the grant blocks their next poll without releasing the physical seat.
        if(choice=="revoke")return grants.Remove(r);
        if(r.decision!=null||!waiting.ContainsKey(r))return false;
        r.decision=choice;
        return true;
    }
    bool Revoked(Work job){return job!=null&&job.grant!=null&&!grants.ContainsKey(job.grant);}
    internal void AdmitGrant(ControlRequest r,Work job){
        if(r.review==null||!r.review.task||r.decision!="all")return;
        grants[r]=job;job.grant=r;r.review.granted=true;
    }
    internal void CancelReviews(string client,string key=null){
        foreach(var r in waiting.Keys.Where(q=>client==null||q.client==client&&(key==null||q.id==key)).ToList()){
            r.decision="interrupted";waiting.Remove(r);
        }
        foreach(var r in grants.Keys.Where(q=>client==null||q.client==client&&(key==null||q.id==key)).ToList())grants.Remove(r);
    }
    internal void Disconnect(ControlRequest r){
        if(r!=null&&waiting.Remove(r)){r.decision="interrupted";Change(false);}
    }
    internal string AgentKey(Source source,string client){
        string thread=ThreadOf(client);
        return String.IsNullOrEmpty(thread)?"client:"+client:source.id+":"+thread;
    }
    static bool Changed(ModePolicy a,ModePolicy b){
        return a!=null&&(!b.valid||a.mode!=b.mode||a.source!=b.source);
    }
    readonly Dictionary<string,ModePolicy> displayPolicies=new Dictionary<string,ModePolicy>();
    // This cache is display-only. Handle reads the policy on every gate.
    internal ModePolicy DisplayPolicy(string key,string integration){
        ModePolicy policy;
        string id=key+"|"+integration;
        if(!displayPolicies.TryGetValue(id,out policy)){
            if(displayPolicies.Count>=512)displayPolicies.Clear();
            displayPolicies[id]=policy=ModePolicy.Read(ModeFile,key,integration);
        }
        return policy;
    }
    internal void CheckModes(){
        displayPolicies.Clear();
        foreach(var w in jobs.Values.Concat(waiting.Values).Concat(grants.Values).Distinct().ToList()){
            if(w.modeKey==null)continue;
            if(!Changed(w.policy,ModePolicy.Read(ModeFile,w.modeKey,w.modeIntegration)))continue;
            CancelReviews(w.client);released.Remove(w.client);observeFirst.Add(w.client);w.siteChecked=false;
            if(w.active)w.policy=new ModePolicy(); // fence the lease even if the mode changes back
        }
    }
    static readonly HashSet<string> ReadOnlyChrome=new HashSet<string>{
        "list_pages","take_snapshot","screenshot","take_screenshot","wait_for","get_browser_state","list_frames","get_page_state"};
    static readonly HashSet<string> ReadOnlyCua=new HashSet<string>{
        "list_windows","get_window_state","get_desktop_state","get_accessibility_tree","get_screen_size","list_apps"};
    static readonly HashSet<string> ReadOnlyDesktop=new HashSet<string>{
        "list_windows","list_monitors","ui_tree","screenshot","guard_status","list_dir","read_file"};
    static bool Inspection(ControlRequest r){
        if(r.input||r.physicalPointer)return false;
        if(r.action=="end_session")return true;
        return r.route=="Chrome"?r.observe&&ReadOnlyChrome.Contains(r.action):
            r.route=="Cua"?r.observe&&ReadOnlyCua.Contains(r.action):r.route=="Desktop"&&ReadOnlyDesktop.Contains(r.action);
    }
    string ReviewAction(ControlRequest r,Work job,string subject,string risk){
        string scope=(job.action??r.action??"Requested access")+" / "+risk;
        bool task=r.route=="Cua"&&r.op=="enter"&&r.hwnd!=0&&r.pid>0&&Regex.IsMatch(r.task??"",@"\A[a-f0-9]{32}\z");
        if(task&&r.review==null){
            var match=grants.Keys.FirstOrDefault(q=>q.client==r.client&&q.task==r.task&&q.modeKey==r.modeKey&&q.modeIntegration==r.modeIntegration&&
                q.hwnd==r.hwnd&&q.pid==r.pid&&q.action==r.action&&q.review.destination==subject&&q.review.action==scope);
            if(match!=null){job.grant=match;return "ok";}
        }
        if(r.review!=null){
            if(r.review.destination!=subject||r.review.action!=scope||!waiting.ContainsKey(r))return "interrupted";
            if(r.decision==null)return "owner_pending";
            waiting.Remove(r);
            if(r.review.standing&&(r.decision=="remember"||r.decision=="block")){
                settings.permissions[subject]=r.decision=="remember"?"allow":"block";
                if(r.decision=="block")PolicyChanged();
                Save();
                return r.decision=="remember"?"ok":"blocked_target";
            }
            return r.decision=="once"||r.decision=="all"&&task?"ok":r.decision=="deny"?"owner_declined":"interrupted";
        }
        if(waiting.Values.Any(w=>w.Key==job.Key))return "approval_pending";
        r.review=new Review{id=Guid.NewGuid().ToString("N"),modeKey=r.modeKey,modeIntegration=r.modeIntegration,client=r.client,
            destination=subject,action=scope,kind=r.vaultStarted!=0?"vault":"desktop",task=task,
            standing=!task&&risk=="Access"&&(subject.StartsWith("https://",StringComparison.Ordinal)||subject.StartsWith("http://",StringComparison.Ordinal)||Path.IsPathRooted(subject))};
        if(seat==job.Key)seat=null;
        contenders.Remove(job.Key);
        waiting.Add(r,job);Seen(job.client,job.source);Change(false);
        return "owner_pending";
    }
    // A title change always names the vault, original item and new title.
    internal static bool ValidRename(string[] names){
        return names!=null&&names.Length==3&&names.All(s=>s!=null&&s.Length<=80&&s==s.Trim()&&
            Regex.IsMatch(s,@"\A[\p{L}\p{N}][\p{L}\p{M}\p{N} ._@()+-]*\z"))&&
            names.Distinct(StringComparer.OrdinalIgnoreCase).Count()==3;
    }
    internal bool DecideForm(ControlRequest r,bool approve){
        return r.ownerForm&&r.vaultStarted!=0&&r.review!=null&&r.review.kind=="vault"&&
            waiting.ContainsKey(r)&&Choose(r.review,approve?"once":"deny");
    }
    // It never grants get_window_state, arbitrary clicks or display capture.
    internal static bool VaultNavigation(ControlRequest r,string app){
        return app=="1password"&&r.route=="Cua"&&r.op=="enter"&&r.input&&!r.observe&&
            !r.physicalPointer&&String.IsNullOrEmpty(r.transfer)&&String.IsNullOrEmpty(r.task)&&
            (r.action=="vault_rename"?ValidRename(r.rename):r.rename==null&&
             (r.action=="vault_favorites"||r.action=="vault_all_items"||r.action=="vault_watchtower"));
    }
    internal string Permit(string subject,string risk,Work job,ControlRequest request=null){
        string decision="";
        if(subject!=""&&settings.permissions.TryGetValue(subject,out decision)&&decision=="block")return "blocked_target";
        if(request!=null&&request.vaultStarted!=0){
            if(!ownerQueue||request.policy==null||!request.policy.valid||Peer!=""||
               !VaultNavigation(request,Path.GetFileNameWithoutExtension(subject).ToLowerInvariant()))return "blocked_target";
            // Never convert a pending or denied Copilot review into an automatic grant.
            if(request.policy.mode=="autopilot")return request.review==null?"ok":"mode_changed";
            if(request.policy.mode!="copilot")return "blocked_target";
            if(request.review==null)request.reviewUntil=Now+55000;
            if(Now>=request.reviewUntil)return "approval_timeout";
            string purpose="Select this section in 1Password once";
            if(request.action=="vault_rename"){
                purpose=String.Format("Vault “{0}” · Change only “{1}” to “{2}”",request.rename[0],request.rename[1],request.rename[2]);
            }
            return ReviewAction(request,job,subject,purpose);
        }
        // Full display requests check the live desktop at enter, verify and leave.
        // A rule for a closed app alone does not indicate its pixels are present.
        // Browser worker separately binds consequential operations to the observed target.
        bool inferred=job.route=="Chrome"&&risk=="possible_submit";
        // Cua distinguishes text locally. The enrolled Workstation clipboard_set
        // accepts only Unicode text. Never infer the format of an older Cua call.
        bool workstation=job.route=="Desktop"&&job.client=="workstation";
        bool textWrite=(job.route=="Cua"&&job.action=="clipboard write"&&risk=="clipboard_text")||
            (workstation&&job.action=="clipboard set"&&(String.IsNullOrEmpty(risk)||risk=="clipboard"));
        if(textWrite&&subject==""){
            if(settings.permissions.TryGetValue(job.route+" / "+job.action,out decision)&&decision=="block")return "blocked_target";
            return "ok"; // No new site or application to authorize.
        }
        if(workstation&&job.action=="clipboard get"&&String.IsNullOrEmpty(risk))risk="clipboard";
        bool sensitive=(!textWrite&&(risk=="clipboard"||risk=="paste"||risk=="upload"||risk=="download"))||
            (settings.transfers&&!inferred&&!textWrite&&!String.IsNullOrEmpty(risk));
        if(!sensitive&&(!settings.ask||decision=="allow"))return "ok";

        // Never open a prompt over a peer's session. Ask once it has ended.
        if(Peer!="")return "peer_control";
        if(subject==""){
            subject=job.route+" / "+job.action;
            if(settings.permissions.TryGetValue(subject,out decision)&&decision=="block")return "blocked_target";
            if(!sensitive&&decision=="allow")return "ok";
        }
        if(request!=null&&request.policy!=null){
            if(request.policy.mode=="autopilot")return "ok";
            if(request.policy.mode=="passenger")return "blocked_target";
            if(ownerQueue)return ReviewAction(request,job,subject,sensitive?risk:"Access");
        }
        if(askOwner==null||pending!="")return "approval_required";
        pendingSource=job.source;pending=subject;deciding=job.client+"."+job.id;pendingAction=job.action;pendingRisk=sensitive?risk:"Access";long before=revision;
        try{
            string answer=askOwner(subject,sensitive?risk:"Access",job.action);
            if(ReconcileStop()||hold!=""||revision!=before)return "interrupted";
            if(Peer!=""||answer=="peer_control")return "peer_control";
            if(answer=="interrupted")return "interrupted";
            if(answer=="timeout")return "approval_timeout";
            if(answer=="dismissed")return "approval_dismissed";
            if(answer=="block"||(!sensitive&&answer=="allow")){
                settings.permissions[subject]=answer;if(answer=="block")PolicyChanged();Save();
            }
            return answer=="once"||(!sensitive&&answer=="allow")?"ok":"owner_declined";
        } finally {pendingSource=null;pending="";deciding="";pendingAction="";pendingRisk="";}
    }
    internal bool HasDesktopLease(ControlRequest r){
        Work item;
        return r!=null&&r.route=="Desktop"&&r.op=="enter"&&
            jobs.TryGetValue(r.client+"."+r.id,out item)&&item.active&&item.route=="Desktop";
    }
    // Physical pointer, keyboard and foreground effects share one owner per signed-in desktop.
    // Browser DOM work and observation never take the seat.
    static bool NeedsSeat(ControlRequest r){
        return (r.op=="enter"||r.op=="target")&&(r.physicalPointer||(r.input&&(r.route=="Desktop"||r.route=="Cua")));
    }
    // FIFO among live waiters. A waiter only earns permission to re-observe and ask again.
    bool SeatFree(string key){
        if(seat!=null&&seat!=key)return false;
        var first=contenders.Values.OrderBy(c=>c.seq).FirstOrDefault();
        return first==null||first.Key==key;
    }
    string Contend(ControlRequest r,Source source,string key){
        Work c;
        if(!contenders.TryGetValue(key,out c)){
            Seen(r.client,source);
            c=new Work{client=r.client,route=r.route,id=r.id,thread=r.thread,source=source,contender=true,seq=++sequence,action=Friendly(r.action)};
            contenders[key]=c;Change();
        }
        c.until=Now+900;
        return "input_busy";
    }
    // An attributed agent that arrives while stopped is listed so the owner can resume it.
    void Arrive(ControlRequest r,Source source){
        if(source==Sources.Unknown||!Safe(r.client))return;
        string unit=UnitOf(r),key=unit!=""?unit:r.client;
        if(scoped.parked.Any(p=>p.key==key)||scoped.parked.Count>=512)return;
        var next=scoped.Copy();
        Seen(r.client,source);
        if(hold==""){
            if(unit!=""){if(!next.units.Contains(unit))next.units.Add(unit);}
            else if(!next.clients.Contains(r.client))next.clients.Add(r.client);
        }
        var parent=next.parked.FirstOrDefault(p=>p.source==source.id&&!Unit(p.key));
        Park(next,r.client,r.route,source,"",next.global??(parent==null?null:parent.origin));
        try{Write("sessions.json",new JavaScriptSerializer().Serialize(next));scoped=next;Change();}catch{}
    }
    // A browser grants liveness only. The Cua request still needs its own
    // process attribution, target, owner decision, input seat and generation.
    sealed class Handoff {
        internal string browser,desktop,thread,epoch;
        internal long until,created;
        internal int caller;
    internal long callerStarted;
    }
    readonly Dictionary<string,Handoff> offers=new Dictionary<string,Handoff>();
    bool Live(Handoff offer){
        string image;long created;
        return Sources.Describe((uint)offer.caller,out image,out created)&&created==offer.created&&offer.epoch==AuthorizationEpoch(offer.browser,"Chrome")&&offer.until>Now&&hold==""&&valid&&
            !IsHeldBrowser(offer.browser);
    }
    bool IsHeldBrowser(string client){
        return Scoped(client,SourceOf(client),UnitOf(client,"Chrome"))!="";
    }
    string Transfer(ControlRequest r,Source source,Work item){
        if(source==Sources.Unknown)return "unattributed_source";
        if(!Regex.IsMatch(r.transfer??"","^tc-[0-9a-f]{32}$"))return "withdrawn";
        foreach(var id in offers.Where(x=>!Live(x.Value)).Select(x=>x.Key).ToList())offers.Remove(id);
        Handoff link;
        if(r.op=="offer"){
            if(String.IsNullOrEmpty(ThreadOf(r.client))||r.route!="Chrome"||item==null||!item.active||item.action!="desktop handoff"||
               item.route!="Chrome"||item.source!=source||item.until<Now||Peer!=""||
               offers.Count>=32||offers.ContainsKey(r.transfer))return "withdrawn";
            string image;long created;
            if(r.caller<=0||!Sources.Describe((uint)r.caller,out image,out created))return "withdrawn";
            offers[r.transfer]=new Handoff{caller=r.caller,created=created,browser=r.client,thread=ThreadOf(r.client),epoch=AuthorizationEpoch(r.client,"Chrome"),until=Now+120000};
            return "ok";
        }
        if(!offers.TryGetValue(r.transfer,out link))return "withdrawn";
        if(r.op=="withdraw"&&r.route=="Chrome"&&r.client==link.browser){
            offers.Remove(r.transfer);
            if(link.desktop!=null&&deciding.StartsWith(link.desktop+".",StringComparison.Ordinal)){
                Change();return "withdrawn";
            }
            return "ok";
        }
        if(r.route!="Cua"||ThreadOf(r.client)!=link.thread||
           (link.desktop!=null&&link.desktop!=r.client))return "withdrawn";
        link.desktop=r.client;
        return "ok";
    }
    internal string Handle(ControlRequest r,Source source){
        if(ReconcileStop())return "stopped";
        if(r==null||!Safe(r.client)||!Safe(r.id)||!Safe(r.route))return "invalid_request";
        string key=r.client+"."+r.id;
        Work item; jobs.TryGetValue(key,out item);
        if(r.thread!=null&&ThreadOf(r.client)!=null&&ModePolicy.ThreadKey(r.thread)!=ThreadOf(r.client))return "unattributed_source";
        if(source!=Sources.Unknown&&r.op!="witness"&&(SourceOf(r.client)==Sources.Unknown||SourceOf(r.client)==source)){
            Bind(r,source);
            if(!String.IsNullOrEmpty(r.thread)&&ThreadOf(r.client)==null&&r.client!="workstation")return "unattributed_source";
        }
        var bound=r.op=="witness"&&item!=null?item.source:source;
        if(r.op!="witness"&&r.op!="stop"&&SourceOf(r.client)!=Sources.Unknown&&SourceOf(r.client)!=source)return "unattributed_source";
        r.modeKey=AgentKey(bound,r.client);
        r.modeIntegration=bound.id;
        var policy=ModePolicy.Read(ModeFile,r.modeKey,r.modeIntegration);
        if(r.review!=null&&Changed(r.policy,policy))return "mode_changed";
        r.policy=policy;
        // A native witness has no launcher thread. Use the enrollment bound at enter.
        string unit=UnitOf(r.client,r.route);
        if(r.op=="stop"){Hold("stopped","Adapter Stop",source.name);return hold;}
        if(r.op=="withdraw")return Transfer(r,source,item);
        if(r.op=="enter"&&r.route=="Chrome"&&r.action=="desktop_handoff"&&String.IsNullOrEmpty(ThreadOf(r.client)))return "unattributed_source";
        if(source!=Sources.Unknown&&(r.op=="failed"||r.op=="cancel"||r.op=="finish"))
            CancelReviews(r.client,r.op=="finish"||r.route=="Cua"?null:r.id);
        if(r.op=="failed"&&source!=Sources.Unknown&&r.route=="Chrome"&&deciding==key&&item!=null&&item.source==source){
            // The requesting MCP client disconnected during the site prompt.
            jobs.Remove(key);Change();return "withdrawn";
        }
        if(r.op=="cancel"&&source!=Sources.Unknown){
            if(item!=null&&item.active)item.outcome=item.input?"Check result":"Interrupted";
            if(deciding==key){Change();return "withdrawn";}
            contenders.Remove(key);
            return "ok";
        }
        if(!valid)return "stopped";
        if(r.op=="gate"){
            if(hold!="")return "stopped";
            if(source==Sources.Unknown){
                // The native health probe has no agent identity. It may see
                // running/stopped, never a client mode or a usable grant.
                r.policy=new ModePolicy();r.modeKey=null;r.modeIntegration=null;
                return r.client=="keebzy-host"?"ok":"unattributed_source";
            }
            return valid&&policy.valid?"ok":"mode_changed";
        }
        // Chat pause_control: twin of resume_control. Scope "all" pauses everyone; default pauses own agent.
        if(r.op=="pause_control"){
            if(r.scope=="all"){
                Hold("stopped","Chat Pause all",source.name);
                note=(source!=Sources.Unknown?source.name:"Chat")+" paused everyone";
                Change();
                return "stopped";
            }
            if(source==Sources.Unknown)return "unattributed_source";
            Seen(r.client,source);
            string thread=ThreadOf(r.client);
            if(!String.IsNullOrEmpty(thread)){
                var matching=jobs.Values.Concat(contenders.Values).Where(j=>ThreadOf(j.client)==thread).Select(j=>new{j.client,j.route}).Distinct().ToList();
                if(matching.Count>0){
                    foreach(var m in matching)StopSession(m.client,m.route,"Chat Pause",source.name);
                    if(!matching.Any(m=>Family(m.route)==Family(r.route)))StopSession(r.client,r.route,"Chat Pause",source.name);
                }else StopSession(r.client,r.route,"Chat Pause",source.name);
            }else StopSession(r.client,r.route,"Chat Pause",source.name);
            return "stopped";
        }
        // An agent resumes only its own unit, after the owner directs it in chat.
        if(r.op=="resume"){
            if(policy.mode=="passenger")return "passenger";
            if(source==Sources.Unknown)return "unattributed_source";
            if(!valid||pending!="")return "approval_pending";
            if(hold==""&&Scoped(r.client,source,unit)=="")return "ok";
            return ResumeUnit(ResumeKey(r),source.name+" resumed by owner via chat");
        }
        // Owner activity interrupts the single action that saw it. It never pauses the PC.
        if(r.op=="pause")return hold==""?"ok":hold;
        if(r.op=="status"){
            if(hold!="")return hold;
            string held=Scoped(r.client,source,unit);if(held!="")return held;
            if(show==r.client){show="";return "show";}
            return pending!=""?"approval_pending":"ok";
        }
        if(hold!=""){if(r.op=="enter"||r.op=="target")Arrive(r,source);return hold;}
        string scope=Scoped(r.client,source,unit);
        if(scope!=""&&r.op!="leave"&&r.op!="failed"&&r.op!="finish"){if(r.op=="enter"||r.op=="target")Arrive(r,source);return scope;}
        if(source==Sources.Unknown&&(r.op=="enter"||r.op=="target"))return "unattributed_source";
        if(r.op=="enter"||r.op=="target"||r.op=="poll"||r.op=="witness"||r.op=="offer"){
            if(!policy.valid)return "mode_changed";
            if(Revoked(item))return "permission_revoked";
            if(item!=null&&r.op!="enter"&&(Changed(item.policy,policy)||item.source!=bound||item.modeKey!=r.modeKey)){
                CancelReviews(r.client);return "mode_changed";
            }
            if(policy.mode=="passenger"&&((r.op=="enter"||r.op=="target")&&!Inspection(r)||r.op=="offer"))return "passenger";
            if(r.decision=="interrupted")return "interrupted";
        }
        if(pending!=""&&!((r.op=="poll"||(r.op=="witness"&&r.sites==null&&String.IsNullOrEmpty(r.site)))&&deciding==key))return "approval_pending";
        // Typed command and file reads already have Workstation policy. They are not desktop input.
        if(r.route=="Desktop"&&r.op=="enter"&&!settings.ask&&
            (r.action=="run_command"||r.action=="list_dir"||r.action=="read_file"))return "ok";
        // A warm executor reuses its PID. A background operation completing
        // under that PID must not renew the preceding desktop step.
        if(r.route=="Desktop"&&(item==null||!item.active)&&(r.op=="leave"||r.op=="failed")){
            contenders.Remove(key);if(seat==key)seat=null;return "ok";
        }
        if(r.op=="thinking"){
            // A launcher heartbeat extends only a completed tool's display.
            // Never renew an active input lease, alter policy or clear a hold.
            if(item==null||item.active||item.lost||item.source!=source||source==Sources.Unknown||item.route!=r.route||
                item.caller!=r.caller||item.callerStarted!=r.callerStarted||item.until<Now)return "expired";
            item.until=Now+20000;
            string title=TaskTitle(r.title);
            if(title!=""&&title!=item.title){item.title=title;Change(false);}
            return "ok";
        }
        if(r.op=="finish"||r.op=="disconnect"){
            if(source==Sources.Unknown)return "unattributed_source";
            var ended=jobs.Values.Where(j=>j.client==r.client&&j.route==r.route&&j.source==source).ToList();
            if(r.op=="disconnect")CancelReviews(r.client);
            foreach(var j in ended){
                if(r.op=="disconnect")Lose(j);
                else if(!j.active)Retire(j,"All done");
            }
            foreach(string k in contenders.Keys.Where(k=>k.StartsWith(r.client+".",StringComparison.Ordinal)).ToList())contenders.Remove(k);
            if(seat!=null&&!jobs.ContainsKey(seat))seat=null;
            Forget();
            if(ended.Count>0){note=outcome;Change(false);}
            return "ok";
        }
        if(r.op=="offer")return Transfer(r,source,item);
        if(r.op=="enter"&&r.route=="Chrome"){
            foreach(var id in offers.Where(x=>x.Value.browser==r.client).Select(x=>x.Key).ToList())offers.Remove(id);
        }
        if(item!=null&&item.transfer!=null)r.transfer=item.transfer;
        if(r.transfer!=null&&r.op!="failed"){
            string status=Transfer(r,source,item);
            if(status!="ok"){
                // A withdrawn poll starts cancellation. Only the driver completion
                // (failed/leave) or expiry can relinquish a still-active seat.
                if(seat==key&&item!=null&&item.active&&r.op!="leave")return status;
                if(seat==key)seat=null;
                jobs.Remove(key);return status;
            }
        }
        if(r.op=="leave"||r.op=="failed"){
            contenders.Remove(key);
            if(seat==key)seat=null;
            if(item==null){Forget();Change();return "expired";}
            if(item.transfer!=null&&item.action=="end session")offers.Remove(item.transfer);
            if((r.op=="failed"||item.lost)&&item.outcome=="")item.outcome=item.input?"Check result":"Failed";
            item.active=false;item.input=false;item.until=Now+20000;
            if(!jobs.Values.Any(j=>j.client==r.client&&j.active))runningSince[r.client]=DateTime.UtcNow.ToString("o");
            if(r.op=="failed"||item.lost){item.activity=-Math.Abs(item.activity);item.until=Now+2500;}
            // The adapter withholds the response until the final desk check.
            if(r.op=="leave"&&item.fullDisplay&&privateDesktop(item.route=="Cua")){
                jobs.Remove(key);Forget();Change();return "sensitive_desktop";
            }
            if(r.op=="leave"&&item.lost){Change();return "expired";}
            if(r.op=="leave"&&Revoked(item)){Change();return "permission_revoked";}
            if(r.op=="leave"&&r.observe&&!Changed(item.policy,policy))released.Add(r.client);
            if(r.op=="failed"){note="Action needs attention";if(notify!=null)notify(note);}
            Change();return "ok";
        }
        if(r.op=="poll"||r.op=="witness"){
            if(item==null||item.lost||!item.active||item.route!=r.route||item.until<Now)return "expired";
            if(r.op=="witness"&&(source==Sources.Unknown||r.route!="Chrome"))return "unattributed_source";
            if(item.vaultStarted!=0){
                string image;long started;
                if(App(item.hwnd,item.pid)!=item.subject||!Sources.Describe((uint)item.pid,out image,out started)||
                   image!=item.subject||started!=item.vaultStarted)return "target_changed";
            }
            if(item.input&&Peer!=""){RevokeForPeer();return "peer_control";}
            if(item.active&&item.fullDisplay&&privateDesktop(item.route=="Cua"))return "sensitive_desktop";
            if(r.sites!=null){
                // Only the current observation lease can ask for an inventory. This never
                // grants access, mutates item.siteChecked, or replaces dispatch checks.
                if(r.op!="witness"||!r.observe||item.input||r.site!=null||r.sites.Length<1||r.sites.Length>128)return "invalid_request";
                var bits=new StringBuilder();
                foreach(string site in r.sites){
                    var origin=Site(new ControlRequest{site=site});
                    string decision;
                    settings.permissions.TryGetValue(origin,out decision);
                    bits.Append(origin!=""&&decision!="block"&&(!settings.ask||decision=="allow"||policy.mode=="autopilot")?'1':'0');
                }
                r.inventory=bits.ToString();
            }
            if(r.op=="witness"&&!String.IsNullOrEmpty(r.site)){
                var origin=Site(r);
                if(origin=="")return "target_changed";
                string decision;
                settings.permissions.TryGetValue(origin,out decision);
                if(decision=="block")return "blocked_target";
                if(r.observe){
                    // Inventory never opens one approval per tab.
                    if(settings.ask&&decision!="allow"&&policy.mode!="autopilot")return "blocked_target";
                }else if(item.subject!=origin||!item.siteChecked){
                    var outcome=Permit(origin,null,item,r);
                    if(outcome!="ok")return outcome;
                    if(!item.active||!jobs.ContainsKey(key)||item.until<Now)return "expired";
                    item.subject=origin;item.siteChecked=true;
                }
            }
            if(r.op=="witness"&&item.input&&waiting.Values.Contains(item))return "approval_pending";
            item.until=Now+8000;
            if(show==r.client){show="";return "show";}
            return "ok";
        }
        if((r.op!="enter"&&r.op!="target")||!Safe(r.action))return "invalid_request";
        // Cleanup must still reach the driver after a reconnect. It is not an
        // observation, so leaving this lease cannot unlock subsequent input.
        bool cleanup=r.op=="enter"&&r.route=="Cua"&&r.action=="end_session"&&Inspection(r);
        if(!cleanup&&!r.observe&&(observeFirst.Contains("*")||observeFirst.Contains(r.client))&&!released.Contains(r.client))return "observe_first";
        if(r.op=="target"&&(item==null||item.lost||!item.active||item.until<Now))return "expired";
        string subject;
        if(r.hwnd!=0){
            string status=WindowIdentity(r.hwnd,r.pid,out subject);
            if(status!="ok")return status;
            string app=Path.GetFileNameWithoutExtension(subject).ToLowerInvariant();
            if(Protection.builtinProtected.Contains(app))return "blocked_target";
            if(Protection.passwordApps.Contains(app)){
                if(!VaultNavigation(r,app))return "blocked_target";
                string image;long started;
                if(!Sources.Describe((uint)r.pid,out image,out started)||image!=subject||started<=0||
                   (r.vaultStarted!=0&&r.vaultStarted!=started))return "target_changed";
                r.vaultStarted=started;
            }else if(r.action.StartsWith("vault_",StringComparison.Ordinal)||r.vaultStarted!=0)return "blocked_target";
        }else{
            subject=Site(r);
            if(!String.IsNullOrEmpty(r.site)&&subject=="")return "target_changed";
        }
        if(r.hwnd!=0&&r.pid==Process.GetCurrentProcess().Id)return "protected_control";
        if(!String.IsNullOrEmpty(r.risk)&&!Safe(r.risk))return "invalid_risk";
        bool physical=NeedsSeat(r);
        // A live peer session holds this desktop. Keebzy input of any route waits for it
        // to end without queueing anything; observation continues. Not an owner hold.
        if((physical||r.input)&&Peer!="")return "peer_control";
        if(physical&&!SeatFree(key))return Contend(r,source,key);
        if(r.op=="enter"&&item!=null&&item.active&&Changed(item.policy,policy))return "mode_changed";
        if(r.op=="target"&&item!=null&&item.route!=r.route)return "unattributed_source";
        if(item==null)item=new Work{client=r.client,route=r.route,id=r.id,thread=r.thread};
        item.source=source;
        if(r.op=="enter"){
            item.caller=r.caller;item.callerStarted=r.callerStarted;item.lost=false;item.outcome="";
            var meta=source==Sources.T3?Meta(ThreadOf(r.client)):null;
            item.turn=meta==null?null:meta.turn;
            item.title=TaskTitle(r.title);
            if(item.title=="")item.title=Title(r.client,source);
        }
        item.modeKey=r.modeKey;item.modeIntegration=r.modeIntegration;item.policy=policy;
        item.completed=false;item.activity=++sequence;
        if(r.route=="Chrome"&&r.colorKey!=null&&Regex.IsMatch(r.colorKey,@"\A[a-f0-9]{64}\z"))item.colorKey=r.colorKey;
        item.action=Friendly(r.action);item.subject=subject;item.risk=r.risk;
        item.transfer=r.transfer;
        item.physicalPointer=r.physicalPointer;
        if(r.action.StartsWith("vault_",StringComparison.Ordinal)&&r.vaultStarted==0)return "blocked_target";
        item.vaultStarted=r.vaultStarted;
        item.hwnd=r.hwnd;item.pid=r.pid;
        if(r.op=="target"||subject!=""||!String.IsNullOrEmpty(r.risk)||r.route=="Desktop"||r.route=="Cua"){
            string outcome=Permit(subject,r.risk,item,r);
            if(outcome!="ok")return outcome;
            if(r.hwnd!=0){
                string current;
                string status=WindowIdentity(r.hwnd,r.pid,out current);
                if(status!="ok")return status;
                if(current!=subject)return "target_changed";
            }
        }
        if(hold!="")return hold;
        scope=Scoped(r.client,source,unit);if(scope!="")return scope;
        // An approval prompt runs a nested message loop. Recheck before granting.
        if((physical||r.input)&&Peer!="")return "peer_control";
        if(r.op=="enter")item.fullDisplay=(r.route=="Cua"&&r.action=="get_desktop_state")||
            (r.route=="Desktop"&&item.action=="Reading screen");
        if(item.fullDisplay&&privateDesktop(item.route=="Cua")){
            // Choose a scope before granting any lease or taking any pixels. A
            // window read must still pass its own normal PID, HWND and app checks.
            if(r.op=="enter"&&r.route=="Cua"&&r.windowAlternative&&Inspection(r))return "window_only";
            return "sensitive_desktop";
        }
        if(r.transfer!=null&&Transfer(r,source,item)!="ok")return "withdrawn";
        if(physical){
            if(!SeatFree(key))return Contend(r,source,key);
            seat=key;contenders.Remove(key);
        }
        Seen(r.client,source);
        if(!jobs.Values.Any(j=>j.client==r.client&&j.active))runningSince[r.client]=DateTime.UtcNow.ToString("o");
        foreach(string k in jobs.Where(x=>x.Value.client==r.client&&!x.Value.active).Select(x=>x.Key).ToList())jobs.Remove(k);
        item.active=true;item.input=r.input;item.until=Now+Math.Max(8000,r.route=="Desktop"?125000:8000);
        item.seq=FirstSeen(r.client);
        AdmitGrant(r,item);
        if(jobs.Count==0)this.outcome="Task ended";
        jobs[key]=item;note=item.Label;Change();return hold==""?"ok":hold;
    }
}
