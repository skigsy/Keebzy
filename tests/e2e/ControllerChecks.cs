// State tests and disposable pipe fixture. No desktop hooks, input, clipboard or driver.
using System;
using System.IO;
using System.Linq;
using System.IO.Pipes;
using System.Text;
using System.Web.Script.Serialization;
sealed class ControllerChecks {
    static int count;
    static void Assert(bool condition,string reason){
        if(!condition)throw new InvalidOperationException(reason);
        ++count;
    }
    // Isolated fixture, no owner hooks or desktop calls. Accept one enrolled
    // process and a fixed read-only request sequence on a disposable pipe.
    static void CheckAdapter(string pipe){
        var state=new ControlState(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"sandbox"));
        var json=new JavaScriptSerializer();
        int polls=0;
        foreach(string op in new[]{"enter","poll","leave","enter","poll","failed"}){
            using(var stream=new NamedPipeServerStream(pipe,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous)){
                var wait=stream.BeginWaitForConnection(null,null);
                Console.WriteLine("ready");
                Assert(wait.AsyncWaitHandle.WaitOne(8000),"adapter connection timeout");
                stream.EndWaitForConnection(wait);
                int pid;string image;
                Assert(Sources.Client(stream.SafePipeHandle.DangerousGetHandle(),out pid,out image),"missing pipe peer");
                var wire=new StreamReader(stream).ReadLine();
                var request=json.Deserialize<ControlRequest>(wire);
                Assert(request.op==op&&!request.input,"unexpected fixture operation");
                var source=Sources.Identify(request,pid,image,false);
                Assert(source.id=="test-node","unattributed fixture");
                if(op=="poll"&&++polls==2)state.Hold("stopped");
                var result=state.Handle(request,source);
                var bytes=Encoding.UTF8.GetBytes(json.Serialize(new{result,source=source.id,inventory=request.inventory,scopedPause=state.Stopped,generation=state.generation,authorizationEpoch=state.AuthorizationEpoch(request.client,request.route),mode="copilot",modeKey=request.modeKey??"client:"+request.client,modeIntegration=source.id,modeSource="default",modeRevision="",edgeColor="Gold",colorHex="#5CA1FF"})+"\n");
                stream.Write(bytes,0,bytes.Length);
            }
        }
    }
    // Browser integration uses the real state machine and process attribution,
    // on a generated pipe that is never advertised outside the fixture.
    static void FixtureDesk(bool native){
        var dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"desk");
        var state=new ControlState(dir);
        state.settings.permissions["http://127.0.0.1:9"]="block";
        if(!native)state.settings.permissions[Environment.GetEnvironmentVariable("KEEBZY_TEST_DENIED")]="block";
        var pipe="T3Presence-"+Guid.NewGuid().ToString("N");
        var json=new JavaScriptSerializer();
        using(var deadline=new System.Threading.Timer(_=>Environment.Exit(2),null,180000,System.Threading.Timeout.Infinite)){
            bool first=true;
            for(;;){
                using(var stream=new NamedPipeServerStream(pipe,PipeDirection.InOut,1)){
                    if(first){File.WriteAllText(Path.Combine(dir,"pipe"),pipe);first=false;}
                    stream.WaitForConnection();
                    int pid;string image;
                    Assert(Sources.Client(stream.SafePipeHandle.DangerousGetHandle(),out pid,out image),"unknown browser peer");
                    var request=json.Deserialize<ControlRequest>(new StreamReader(stream).ReadLine());
                    request.caller=pid;
                    if(!native&&request.op=="owner_show"&&request.command=="holds"){
                        var inventory=new OwnerCommands(state).Dispatch(request);
                        var bytes=Encoding.UTF8.GetBytes(json.Serialize(inventory)+"\n");
                        stream.Write(bytes,0,bytes.Length);
                        continue;
                    }
                    Assert(request.route==(native?"Cua":"Chrome"),"unexpected route");
                    if(native&&request.op=="enter"){
                        if(request.action=="get_window_state"||request.action=="run_steps"){
                            string[] target=File.ReadAllLines(Path.Combine(dir,"target"));
                            Assert(target.Length==2&&target[0]==request.pid.ToString()&&target[1]==request.hwnd.ToString(),"fixture target mismatch");
                            Assert(!request.physicalPointer&&request.input==(request.action=="run_steps"),"fixture delivery mismatch");
                        }else Assert(!request.input&&!request.physicalPointer&&(request.action=="list_windows"||request.action=="end_session"),"unexpected fixture operation");
                    }
                    var source=Sources.Identify(request,pid,image,false);
                    Assert(source.id==(native?"fixture-node":"t3"),"unexpected fixture client");
                    var result=state.Handle(request,source);
                    Console.WriteLine(request.op+" "+result);
                    var data=Encoding.UTF8.GetBytes(json.Serialize(new{source=source.id,result,inventory=request.inventory,scopedPause=state.Stopped,generation=state.generation,authorizationEpoch=state.AuthorizationEpoch(request.client,request.route),compact=true,mode=request.policy==null?"passenger":request.policy.mode,modeSource=request.policy==null?"invalid":request.policy.source,modeRevision=request.policy==null?"":request.policy.revision,modeKey=request.modeKey,modeIntegration=request.modeIntegration,edgeColor="Gold",colorHex="#5CA1FF",busy=false})+"\n");
                    stream.Write(data,0,data.Length);
                }
            }
        }
    }
    static ControlRequest Enter(string client,string action,bool read=false){
        return new ControlRequest{client=client,id=Guid.NewGuid().ToString("N"),op="enter",route="Cua",observe=read,input=!read,action=action};
    }
    static void ModesAndQueue(string root,Source fixture){
        var desk=new ControlState(Path.Combine(root,"policy")){ownerQueue=true};
        var one=Enter("one","list_windows",true);
        var two=Enter("two","get_window_state",true);
        Assert(desk.Handle(one,fixture)=="ok"&&one.modeKey=="client:one"&&one.policy.mode=="copilot"&&one.policy.source=="default","default policy");
        Assert(ModePolicy.Set(desk.ModeFile,"integrations",fixture.id,"passenger"),"integration mode");
        Assert(desk.Handle(two,fixture)=="ok"&&two.policy.mode=="passenger"&&two.policy.source=="integration","Passenger observation");
        foreach(var op in new[]{"hotkey","run_steps","press_key","type_text","click","clipboard_write","set_value","navigate_page","focus_window","bring_to_front","desktop_handoff","future_method"}){
            var spoof=Enter("two",op,true);
            Assert(desk.Handle(spoof,fixture)=="passenger","Passenger spoofed "+op);
        }
        var readOnly=Enter("two","list_windows",true);
        readOnly.op="resume";
        Assert(desk.Handle(readOnly,fixture)=="passenger","Passenger cannot resume");
        Assert(ModePolicy.Set(desk.ModeFile,"sessions",one.modeKey,"autopilot"),"session mode");
        var action=Enter("one","click");action.risk="possible_submit";
        Assert(desk.Handle(action,fixture)=="ok"&&action.policy.mode=="autopilot"&&action.policy.source=="session"&&!desk.Reviews.Any(),"authorized Autopilot");
        Assert(desk.Handle(Enter("two","click"),fixture)=="passenger","same integration separate client");
        var persisted=new ControlState(desk.root);
        var gate=Enter("one","list_windows",true);gate.op="gate";
        Assert(persisted.Handle(gate,fixture)=="ok"&&gate.policy.mode=="autopilot","owner mode survives restart");
        Assert(ModePolicy.Set(desk.ModeFile,"default",null,"passenger"),"owner default");
        action.op="poll";
        Assert(desk.Handle(action,fixture)=="ok","unrelated change preserves session override");
        Assert(ModePolicy.Set(desk.ModeFile,"sessions",one.modeKey,null),"use default");
        desk.CheckModes();
        Assert(desk.Handle(action,fixture)=="mode_changed","downgrade cancels outstanding input");
        desk.settings.permissions["https://blocked.invalid"]="block";
        Assert(ModePolicy.Set(desk.ModeFile,"integrations",fixture.id,"autopilot"),"Autopilot policy");
        var browser=Enter("browser","list_pages",true);browser.route="Chrome";
        Assert(desk.Handle(browser,fixture)=="ok","browser policy");
        browser.op="witness";browser.sites=new[]{"https://blocked.invalid","https://permitted.invalid"};
        desk.settings.ask=true;
        Assert(desk.Handle(browser,fixture)=="ok"&&browser.inventory=="01","Autopilot preserves inventory blocks");
        browser.sites=null;browser.site="https://blocked.invalid";browser.observe=false;
        Assert(desk.Handle(browser,fixture)=="blocked_target","Autopilot hard block");
        browser.site="https://permitted.invalid";
        Assert(desk.Handle(browser,fixture)=="ok"&&!desk.Reviews.Any(),"Autopilot allowed access");
        desk.Hold("stopped");
        Assert(desk.Handle(Enter("one","click"),fixture)=="stopped","Autopilot honors Stop");
        File.WriteAllText(desk.ModeFile,"{}");
        Assert(!ModePolicy.Read(desk.ModeFile,null,null).valid,"malformed mode is closed");

        var work=new ControlState(Path.Combine(root,"waiting")){ownerQueue=true};
        var first=Enter("first","click");first.risk="possible_submit";
        var second=Enter("second","hotkey");second.risk="paste";
        Assert(work.Handle(first,fixture)=="owner_pending"&&work.seat==null,"pending does not take seat");
        Assert(work.Handle(second,fixture)=="owner_pending"&&work.Reviews.Count()==2,"independent queue");
        Assert(work.Handle(Enter("ordinary","list_windows",true),fixture)=="ok","unrelated work proceeds");
        work.Expire(work.Now+60000);
        Assert(work.Reviews.Count()==2,"no approval countdown");
        Assert(work.Choose(second.review,"deny")&&work.Handle(second,fixture)=="owner_declined","decline");
        Assert(work.Choose(first.review,"once")&&work.Handle(first,fixture)=="ok","approve one request");
        Assert(!work.Choose(first.review,"once"),"single use");
        first.op="leave";Assert(work.Handle(first,fixture)=="ok","drain");
        var cancelled=Enter("third","click");cancelled.risk="possible_submit";
        Assert(work.Handle(cancelled,fixture)=="owner_pending","revoke setup");
        var cancel=Enter("third","click");cancel.id=cancelled.id;cancel.op="cancel";
        Assert(work.Handle(cancel,fixture)=="ok"&&!work.Choose(cancelled.review,"once")&&work.Handle(cancelled,fixture)=="interrupted","cancel before decision");
        var changed=Enter("fourth","click");changed.risk="possible_submit";
        Assert(work.Handle(changed,fixture)=="owner_pending","change setup");
        Assert(ModePolicy.Set(work.ModeFile,"default",null,"passenger"),"change owner mode");
        work.CheckModes();
        Assert(!work.Choose(changed.review,"once")&&work.Handle(changed,fixture)=="mode_changed","mode change invalidates pending");
        Assert(ModePolicy.Set(work.ModeFile,"default",null,"copilot"),"restore Copilot");
        var a=Enter("a","list_windows",true);var b=Enter("b","list_windows",true);
        Assert(work.Handle(a,fixture)=="ok"&&work.Handle(b,fixture)=="ok","parallel sessions");
        string epoch=work.generation;work.StopSession(a.client,a.route);
        b.op="poll";a.op="poll";
        Assert(work.Handle(a,fixture)=="stopped"&&work.Handle(b,fixture)=="ok"&&work.generation==epoch,"individual stop isolation");
        Assert(work.ResumeUnit("a","owner")=="ok"&&work.Handle(b,fixture)=="ok"&&work.generation==epoch,"individual resume isolation");
        Assert(work.Handle(Enter("a","click"),fixture)=="observe_first","scoped resume reobserve");
        var cleanup=Enter("a","end_session");
        Assert(work.Handle(cleanup,fixture)=="observe_first","cleanup cannot carry input");
        cleanup.input=false;cleanup.physicalPointer=true;
        Assert(work.Handle(cleanup,fixture)=="observe_first","cleanup cannot move the pointer");
        cleanup.physicalPointer=false;
        Assert(work.Handle(cleanup,fixture)=="ok","end a Windows session without a new observation");
        cleanup.op="leave";
        Assert(work.Handle(cleanup,fixture)=="ok","acknowledge Windows session cleanup");
        Assert(work.Handle(Enter("a","click"),fixture)=="observe_first","cleanup cannot authorize input");
        b.op="poll";
        Assert(work.Handle(b,fixture)=="ok","cleanup does not interrupt a different active session");
        var stop=Enter("fifth","click");stop.risk="possible_submit";
        Assert(work.Handle(stop,fixture)=="owner_pending","stop setup");
        work.Hold("stopped");
        Assert(!work.Choose(stop.review,"once")&&work.Handle(stop,fixture)=="stopped","Stop revokes pending");
    }
    static void ApprovalBindings(string root,Source fixture){
        // Exercise the actual review, admission and poll paths without
        // resolving or sending input to a real desktop window.
        var desk=new ControlState(Path.Combine(root,"grant")){ownerQueue=true};
        var policy=ModePolicy.Read(desk.ModeFile,null,null);
        string task=Guid.NewGuid().ToString("N"),app="Fixture.exe";
        Func<string,ControlRequest> request=scope=>new ControlRequest{op="enter",action="click",client="agent",route="Cua",
            task=scope,hwnd=101,pid=17,modeKey="client:agent",modeIntegration=fixture.id,policy=policy,
            risk="possible_submit",id=Guid.NewGuid().ToString("N"),input=true};
        Func<ControlRequest,Work> job=r=>new Work{client=r.client,id=r.id,route=r.route,source=fixture,
            policy=policy,modeKey=r.modeKey,modeIntegration=r.modeIntegration,action="Clicking",active=true,until=desk.Now+8000};
        var vault=request(null);vault.action="vault_favorites";vault.vaultStarted=123;
        Assert(ControlState.VaultNavigation(vault,"1password"),"bounded vault navigation");
        vault.transfer="tc-test";
        Assert(!ControlState.VaultNavigation(vault,"1password"),"handoff cannot request protected navigation");
        vault.transfer=null;
        Assert(!ControlState.VaultNavigation(request(task),"1password"),"generic vault click remains blocked");
        // Session policy comes from the owner, independently of T3 form support.
        Assert(ModePolicy.Set(desk.ModeFile,"sessions",vault.modeKey,"autopilot"),"select vault Autopilot");
        var autoPolicy=ModePolicy.Read(desk.ModeFile,vault.modeKey,fixture.id);
        vault.policy=new ModePolicy{mode="autopilot",valid=false};
        Assert(desk.Permit("1Password.exe","",job(vault),vault)=="blocked_target","unverified Autopilot");
        vault.policy=autoPolicy;
        desk.peer=()=>"active";
        Assert(desk.Permit("1Password.exe","",job(vault),vault)=="blocked_target","peer retains control");
        desk.peer=null;
        Assert(desk.Permit("Other.exe","",job(vault),vault)=="blocked_target","wrong vault app");
        Assert(desk.Permit("1Password.exe","",job(vault),vault)=="ok"&&vault.review==null,
            "Autopilot works without a chat form");
        foreach(string action in new[]{"vault_favorites","vault_all_items","vault_watchtower","vault_rename"}){
            var auto=request(null);
            auto.vaultStarted=123;auto.action=action;auto.policy=autoPolicy;auto.ownerForm=true;
            if(action=="vault_rename")auto.rename=new[]{"Sandbox","Test entry","Updated entry"};
            var item=job(auto);item.policy=autoPolicy;
            Assert(desk.Permit("1Password.exe","",item,auto)=="ok"&&auto.review==null&&
                !desk.waiting.ContainsKey(auto)&&!desk.DecideForm(auto,true),"no Autopilot prompt for "+action);
            desk.settings.permissions["1Password.exe"]="block";
            Assert(desk.Permit("1Password.exe","",item,auto)=="blocked_target","block beats Autopilot");
            desk.settings.permissions.Remove("1Password.exe");
            auto.transfer="handoff";
            Assert(desk.Permit("1Password.exe","",item,auto)=="blocked_target","no vault handoff");
            auto.transfer=null;
            if(action=="vault_rename")auto.rename=new[]{"Sandbox","Same","Same"};
            else auto.action="click";
            Assert(desk.Permit("1Password.exe","",item,auto)=="blocked_target","no broader vault controls");
        }
        Assert(ModePolicy.Set(desk.ModeFile,"sessions",vault.modeKey,"passenger"),"select Passenger");
        vault.policy=ModePolicy.Read(desk.ModeFile,vault.modeKey,fixture.id);
        Assert(desk.Permit("1Password.exe","",job(vault),vault)=="blocked_target","Passenger cannot edit");
        Assert(ModePolicy.Set(desk.ModeFile,"sessions",vault.modeKey,null),"clear fixture override");
        vault.policy=policy;
        desk.settings.permissions["1Password.exe"]="block";
        Assert(desk.Permit("1Password.exe","",job(vault),vault)=="blocked_target","explicit vault block");
        desk.settings.permissions["1Password.exe"]="allow";
        Assert(desk.Permit("1Password.exe","",job(vault),vault)=="owner_pending"&&vault.review.kind=="vault"&&
            !vault.review.standing&&!vault.review.task,"standing allow still requires individual approval");
        vault.policy=autoPolicy;
        Assert(desk.Permit("1Password.exe","",job(vault),vault)=="mode_changed","mode switch cannot grant pending review");
        vault.policy=policy;
        Assert(desk.Choose(vault.review,"once")&&!desk.Choose(vault.review,"once")&&
            desk.Permit("1Password.exe","",job(vault),vault)=="ok","one owner decision");
        Assert(desk.Permit("1Password.exe","",job(vault),vault)=="interrupted","decision consumed");
        foreach(string scenario in new[]{"chat","button","decline","expired","revoked","changed","untrusted"}){
            var rename=request(null);
            rename.action="vault_rename";rename.rename=new[]{"Sandbox","Test entry","Updated entry"};
            rename.vaultStarted=123;rename.ownerForm=scenario!="untrusted";
            Assert(ControlState.VaultNavigation(rename,"1password"),"bounded title change");
            Assert(!ControlState.VaultNavigation(rename,"other"),"app mismatch");
            var workItem=job(rename);
            Assert(desk.Permit("1Password.exe","",workItem,rename)=="owner_pending"&&
                rename.review.action.Contains("Updated entry")&&!rename.review.task&&!rename.review.standing,"exact title review");
            Assert(!desk.DecideForm(vault,true),"other review cannot approve");
            string expect="ok";
            if(scenario=="button"||scenario=="untrusted"){
                if(scenario=="untrusted")Assert(!desk.DecideForm(rename,true),"untrusted transport");
                Assert(desk.Choose(rename.review,"once")&&!desk.DecideForm(rename,true),"button first");
            }else if(scenario=="expired"||scenario=="revoked"){
                if(scenario=="revoked")desk.CancelReviews(rename.client,rename.id);
                else rename.reviewUntil=desk.Now;
                Assert(!desk.DecideForm(rename,true)&&!desk.Choose(rename.review,"once"),"expired or revoked");
                expect=scenario=="revoked"?"interrupted":"approval_timeout";
            }else{
                Assert(desk.DecideForm(rename,scenario!="decline")&&!desk.Choose(rename.review,"once"),"single chat decision");
                if(scenario=="changed"){rename.rename[1]="Decoy";expect="interrupted";}
                if(scenario=="decline")expect="owner_declined";
            }
            Assert(desk.Permit("1Password.exe","",workItem,rename)==expect,"rename outcome "+scenario);
            desk.CancelReviews(rename.client,rename.id);
        }
        Assert(!ControlState.ValidRename(new[]{"A","name","name"})&&!ControlState.ValidRename(new[]{"A","x|y","z"}),"invalid title scope");
        var first=request(task);var owner=job(first);
        Assert(desk.Permit(app,first.risk,owner,first)=="owner_pending"&&first.review.task,"task review");
        Assert(desk.Choose(first.review,"all")&&desk.Permit(app,first.risk,owner,first)=="ok","task grant");
        desk.AdmitGrant(first,owner);desk.jobs[owner.Key]=owner;
        var next=request(task);var admitted=job(next);
        Assert(desk.Permit(app,next.risk,admitted,next)=="ok"&&next.review==null,"same action and target reuse grant");
        desk.jobs[admitted.Key]=admitted;desk.seat=admitted.Key;
        var other=request(Guid.NewGuid().ToString("N"));
        Assert(desk.Permit(app,other.risk,job(other),other)=="owner_pending","different task requires review");
        desk.Disconnect(other);
        var changed=request(task);changed.hwnd++;
        Assert(desk.Permit(app,changed.risk,job(changed),changed)=="owner_pending","different window requires review");
        desk.Disconnect(changed);
        first.op=next.op="poll";
        Assert(desk.Handle(next,fixture)=="ok"&&desk.Handle(first,fixture)=="ok","admitted leases can poll");
        Assert(desk.Choose(first.review,"revoke")&&!desk.Choose(first.review,"revoke"),"one revoke");
        Assert(desk.Handle(first,fixture)=="permission_revoked"&&desk.Handle(next,fixture)=="permission_revoked"&&
            desk.seat==admitted.Key,"revoke fences both leases while driver drains");
        next.op="target";Assert(desk.Handle(next,fixture)=="permission_revoked","target recheck fenced");
        next.op="leave";Assert(desk.Handle(next,fixture)=="permission_revoked"&&desk.seat==null,"completion withheld and seat released");
        var again=request(task);
        Assert(desk.Permit(app,again.risk,job(again),again)=="owner_pending","revoked permission cannot be reused");
    }
    static void ScopedEpochs(string root,Source fixture){
        var desk=new ControlState(Path.Combine(root,"epochs")){ownerQueue=true};
        var thread=Guid.NewGuid().ToString("D");
        var a=Enter("first","list_pages",true);a.thread=thread;a.route="Chrome";
        var twin=Enter("twin","list_pages",true);twin.thread=thread;twin.route="Chrome";
        var other=Enter("other","list_pages",true);other.thread=Guid.NewGuid().ToString("D");other.route="Chrome";
        var native=Enter("native","list_windows",true);native.thread=thread;
        foreach(var r in new[]{a,twin,other,native})Assert(desk.Handle(r,fixture)=="ok","scoped observation");
        var card=new Review{managedClient=a.client,modeKey=a.modeKey,modeIntegration=a.modeIntegration,
            authorizationEpoch=desk.AuthorizationEpoch(a.client,a.route)};
        Assert(desk.BrowserReview(card),"managed file bound to active agent");
        card.managedClient=other.client;
        Assert(!desk.BrowserReview(card),"other client cannot inherit browser file");
        card.managedClient=a.client;card.granted=true;
        string before=card.authorizationEpoch,otherEpoch=desk.AuthorizationEpoch(other.client,other.route),
            nativeEpoch=desk.AuthorizationEpoch(native.client,native.route);
        var waiting=Enter(twin.client,"new_page");waiting.thread=thread;waiting.route="Chrome";waiting.risk="upload";
        Assert(desk.Handle(waiting,fixture)=="owner_pending","pending sibling");
        desk.StopSession(a.client,a.route);
        string stopped=desk.AuthorizationEpoch(a.client,a.route);
        Assert(stopped!=before&&!desk.BrowserReview(card)&&!desk.Choose(waiting.review,"once"),"scoped stop fences files and sibling reviews");
        Assert(desk.ResumeUnit(desk.UnitOf(a.client,a.route),"owner")=="ok","scoped resume");
        string resumed=desk.AuthorizationEpoch(a.client,a.route);
        Assert(resumed!=before&&resumed!=stopped&&resumed==desk.AuthorizationEpoch(twin.client,twin.route)&&
            !desk.BrowserReview(card),"scoped resume cannot resurrect grant");
        twin.op="witness";twin.thread=null;
        Assert(desk.Handle(twin,fixture)=="expired","sibling witness cannot outlive stop");
        twin.op="target";Assert(desk.Handle(twin,fixture)=="expired","sibling target cannot revive lease");
        other.op=native.op="poll";
        Assert(desk.Handle(other,fixture)=="ok"&&desk.Handle(native,fixture)=="ok"&&
            desk.AuthorizationEpoch(other.client,other.route)==otherEpoch&&desk.AuthorizationEpoch(native.client,native.route)==nativeEpoch,
            "unrelated threads and other family keep their epochs");
        Assert(desk.Handle(a,fixture)=="ok"&&!desk.BrowserReview(card),"fresh observation cannot revive old approval");
        desk.PolicyChanged();
        Assert(desk.AuthorizationEpoch(a.client,a.route)!=resumed&&desk.AuthorizationEpoch(other.client,other.route)!=otherEpoch,
            "global change resets scoped and unscoped epochs");
    }
    static void Lifecycle(string root,Source fixture){
        var desk=new ControlState(Path.Combine(root,"lifecycle"));
        var a=Enter("one","list_windows",true);a.title="Reconcile invoices";
        var b=Enter("two","list_windows",true);
        Assert(desk.Handle(a,fixture)=="ok"&&desk.Title(a.client,fixture)==a.title,"trusted display title");
        a.op="thinking";Assert(desk.Handle(a,fixture)=="expired","thinking never extends active input");
        a.op="leave";Assert(desk.Handle(a,fixture)=="ok","complete first tool");
        var retained=desk.jobs[a.client+"."+a.id];
        retained.until=desk.Now+50;
        a.op="thinking";Assert(desk.Handle(a,fixture)=="ok"&&!retained.active&&retained.until>desk.Now+18000,"verified thinking");
        long expires=retained.until;a.op="status";
        Assert(desk.Handle(a,fixture)=="ok"&&retained.until==expires,"open transport not evidence of activity");
        Assert(desk.Handle(b,fixture)=="ok","overlap started");
        a.op="finish";Assert(desk.Handle(a,fixture)=="ok"&&desk.jobs.Count==1&&desk.jobs.Values.First().client==b.client,"only finished task leaves");
        b.op="leave";desk.Handle(b,fixture);b.op="finish";
        Assert(desk.Handle(b,fixture)=="ok"&&desk.jobs.Count==0&&desk.outcome=="All done","confirmed success");
        var c=Enter("three","click");
        Assert(desk.Handle(c,fixture)=="ok","uncertain input starts");
        c.op="disconnect";Assert(desk.Handle(c,fixture)=="ok"&&desk.seat!=null,"uncertain seat retained");
        c.op="poll";Assert(desk.Handle(c,fixture)=="expired","no disconnected dispatch");
        desk.Expire(desk.Now+30000);
        Assert(desk.seat==null&&desk.outcome=="Check result","uncertain input never presented as success");
        var d=Enter("four","list_windows",true);desk.Handle(d,fixture);
        d.op="leave";desk.Handle(d,fixture);desk.Expire(desk.Now+30000);
        Assert(desk.jobs.Count==0&&desk.outcome=="Session idle","sleeping adapter neutral expiry");
        Assert(ControlState.TaskTitle("Secret: abc")==""&&ControlState.TaskTitle("https://example.invalid")==""&&
            ControlState.TaskTitle("safe\u202etitle")=="safetitle","unsafe titles excluded");
        var flow=new OverlayFlow();
        flow.Step(1,false,false,false,false,null);Assert(flow.hidden,"idle hidden");
        flow.Step(2,true,false,false,false,null);Assert(!flow.hidden,"wake");
        flow.Step(10,false,false,true,false,"All done");
        Assert(flow.fold&&flow.endAt==150,"140 ms fold");
        flow.Step(150,false,false,true,false,"All done");Assert(!flow.fold&&flow.opacity==255,"confirmation");
        flow.Step(1090,false,false,false,false,"All done");Assert(flow.opacity==255&&flow.lift==0,"940 ms hold");
        flow.Step(1160,false,false,false,false,"All done");Assert(flow.opacity<140&&flow.opacity>120&&flow.lift==3,"140 ms fade");
        flow.Step(1170,true,false,false,false,null);Assert(!flow.hidden&&flow.opacity==255&&flow.endAt<0&&flow.lift==0,"cancel fade");
        flow.Step(1200,false,false,true,true,"Interrupted");flow.Step(2139,false,false,false,true,"Interrupted");
        Assert(flow.opacity==255&&!flow.fold&&!flow.hidden&&flow.caption=="Interrupted","reduced motion");
        flow.Step(2140,false,false,false,true,"Interrupted");Assert(flow.hidden,"clear");
        Assert(desk.StopAndClose()&&new ControlState(desk.root).ConfirmedStop(),"hold persisted before close");
        flow.Close(true);flow.Step(2500,true,true,false,false,null);Assert(flow.hidden,"blocked work cannot reopen held overlay");
        flow.Restore();flow.Step(2600,true,true,false,false,null);Assert(!flow.hidden&&desk.ConfirmedStop(),"restore preserves hold");
        var isolated=new ControlState(Path.Combine(root,"scoped-close"));
        var own=Enter("paused","list_windows",true);isolated.Handle(own,fixture);isolated.StopSession(own.client,own.route);
        Assert(isolated.StopAndClose()&&isolated.hold==""&&new ControlState(isolated.root).IsStopped("paused","Cua"),"close retains exact scoped hold");
        var broken=new ControlState(Path.Combine(root,"broken-stop"));
        Directory.CreateDirectory(Path.Combine(broken.root,"hold"));
        Assert(!broken.StopAndClose()&&broken.Stopped,"failed stop keeps controls");
    }
    static void FileQueue(string root){
        var queue=new ReviewQueue(root);
        var dir=Directory.CreateDirectory(Path.Combine(root,"reviews")).FullName;
        var json=new JavaScriptSerializer();
        Func<int,string> id=n=>n.ToString("x32");
        Func<int,string> file=n=>Path.Combine(dir,id(n));
        Action<int,string> add=(n,name)=>File.WriteAllText(file(n)+".json",json.Serialize(new {id=id(n),modeKey="client:"+n,modeIntegration="test",
            action="Delete",destination=name,items=new[]{"Alpha","Beta"}}));
        using(var bmp=new System.Drawing.Bitmap(376,444))
        using(var g=System.Drawing.Graphics.FromImage(bmp)){
            for(int i=1;i<=5;i++)add(i,"original");
            Assert(queue.Refresh()&&queue.items.Count==5,"files read");
            queue.Open();queue.Draw(g,null,444,0,false);
            add(6,"late");queue.Refresh();
            Assert(queue.Decide("batch"),"bulk decision");
            Assert(Enumerable.Range(1,5).All(n=>File.ReadAllText(file(n)+".decision")=="once")&&!File.Exists(file(6)+".decision"),"frozen five exclude sixth");
            queue.Open();queue.Draw(g,id(6),444,0,false);
            add(6,"different");
            Assert(!queue.Decide("all:"+id(6))&&!File.Exists(file(6)+".decision"),"changed target invalidates choice");
            queue.Open();queue.Draw(g,id(6),444,0,false);
            Assert(queue.Decide("all:"+id(6))&&File.ReadAllText(file(6)+".decision")=="all","named task only");
            Assert(!queue.Decide("deny:"+id(6)),"no second decision");
        }
    }
    static void HoldChecks(string root,Source fixture){
        var dir=Path.Combine(root,"managed-holds");
        var state=new ControlState(dir);
        var first=Enter("workstation","list_windows",true);
        var other=Enter("second","list_windows",true);
        other.thread="11111111-1111-4111-8111-111111111111";
        Assert(state.Handle(first,fixture)=="ok"&&state.Handle(other,fixture)=="ok","two routes");
        state.Hold("stopped");
        state=new ControlState(dir);
        var owner=new OwnerCommands(state);
        var query=new ControlRequest{op="owner_show",command="holds"};
        var json=new JavaScriptSerializer();
        string listing=json.Serialize(owner.Dispatch(query));
        Assert(listing.Contains("workstation")&&listing.Contains("Desktop")&&listing.Contains("utc"),"owner can inspect persisted Stop rows");
        const string command="resume client:workstation Desktop";
        Func<string,string> plan=c=>owner.Plan(c,DateTime.UtcNow.Ticks);
        using(var signer=new System.Security.Cryptography.RSACryptoServiceProvider(2048)){
            signer.PersistKeyInCsp=false;
            Func<string,string> sign=p=>Convert.ToBase64String(signer.SignData(Encoding.UTF8.GetBytes(p),"SHA256"));
            var payload=plan(command);
            Assert(payload!=null&&plan("resume client:workstation Chrome")==null&&plan("resume all Desktop")==null,"plan exact held row only");
            Assert(owner.Set(command,null)!="applied"&&owner.Apply(payload,"fake",signer)=="unauthorized"&&owner.Apply(payload,sign(payload),null)=="unauthorized","no direct, forged or unenrolled release");
            owner.reviewOpen=()=>true;
            Assert(owner.Apply(payload,sign(payload),signer)=="busy"&&state.Stopped,"review blocks release");
            owner.reviewOpen=()=>false;
            File.WriteAllText(Path.Combine(dir,"pending-stop"),"stopped");
            Assert(owner.Apply(payload,sign(payload),signer)!="applied"&&state.Stopped,"pending Stop wins");
            state.Handle(first,fixture);
            Assert(owner.Apply(payload,sign(payload),signer)=="stale","new Stop invalidates plan");
            payload=plan(command);
            var audit=Path.Combine(dir,"owner-audit.jsonl");
            using(var locked=new FileStream(audit,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                try{owner.Apply(payload,sign(payload),signer);Assert(false,"audit write should fail");}
                catch(IOException){Assert(state.IsStopped("workstation","Desktop"),"failed audit blocks release");}
            }
            payload=plan(command);
            Assert(owner.Apply(payload,sign(payload),signer)=="applied","signed single-row release");
            Assert(owner.Apply(payload,sign(payload),signer)=="stale"&&plan(command)==null,"no replay");
            state=new ControlState(dir);
            Assert(!state.IsStopped("workstation","Desktop")&&state.IsStopped("second","Desktop")&&state.IsStopped("new","Desktop"),"other rows and new arrivals stay gated");
            owner=new OwnerCommands(state);
            string single=plan("resume thread:"+other.thread+" Desktop");
            Assert(single!=null&&owner.Apply(single,sign(single),signer)=="applied","release remaining exact thread");
            Assert(state.IsStopped("new","Desktop")&&!state.IsStopped("second","Desktop"),"last signed release preserves new-arrival gate");
            Assert(state.Handle(Enter("workstation","click"),fixture)=="observe_first","release still requires observation");
            Assert(state.Handle(first,fixture)=="ok","fresh observation allowed");
            Assert(File.ReadAllLines(Path.Combine(dir,"owner-audit.jsonl")).Any(l=>l.Contains("workstation")&&l.Contains("applied")&&l.Contains("signer")&&l.Contains("utc")),"release audit binds signer and row");
        }
    }
    static void Provenance(string root,Source fixture){
        var dir=Path.Combine(root,"causes");
        var state=new ControlState(dir);
        var row=Enter("demo","list_windows",true);
        Assert(state.Handle(row,fixture)=="ok","provenance setup");
        row.op="pause_control";
        Assert(state.Handle(row,fixture)=="stopped","chat pause");
        var origin=state.scoped.parked.Single().origin;
        Assert(origin.control=="Chat Pause"&&origin.app==fixture.name,"attributed chat");
        Assert(state.EndAgent(DeskProjection.Agents(state).Single()),"end paused session");
        state=new ControlState(dir);
        Assert(!DeskProjection.Agents(state).Any()&&DeskProjection.ActivityRows(state).Single().Detail.Contains("Session ended"),"ended hold remains discoverable");
        Assert(state.scoped.parked.Single().origin.utc==origin.utc&&state.IsStopped("demo","Cua"),"original time and hold survive end and restart");
        state.Resume();
        state.Hold("stopped","Escape");
        var late=Enter("later","list_windows",true);
        Assert(state.Handle(late,fixture)=="stopped","late arrival");
        state=new ControlState(dir);
        Assert(state.scoped.global.control=="Escape"&&state.scoped.parked.Single().origin.utc==state.scoped.global.utc,"arrival inherits original Escape");
        state.Resume();
        File.WriteAllText(Path.Combine(dir,"sessions.json"),"{\"clients\":[\"older\"],\"parked\":[{\"key\":\"older\",\"client\":\"older\",\"route\":\"Desktop\"}]}");
        state=new ControlState(dir);
        Assert(state.valid&&state.IsStopped("older","Desktop")&&DeskProjection.ActivityRows(state).Single().Detail.Contains("unknown"),"legacy holds keep unknown provenance");
    }
    static void Reconnect(string root,Source fixture){
        var path=Path.Combine(root,"reconnect");
        var t3=new Source("t3","T3","T3",System.Drawing.Color.Black);
        var project=Guid.NewGuid().ToString("D");
        var leaf=Guid.NewGuid().ToString("D");
        var thread="thread:project:mcp%3A"+project+":"+leaf;
        Func<string,ControlRequest> read=id=>new ControlRequest{route="Chrome",id="op",
            client=Guid.NewGuid().ToString("D"),action="list_pages",op="enter",observe=true,thread=id};
        var launch="mcp:launch:"+new string('a',64);
        var launched=new ControlState(Path.Combine(root,"launch"));
        var windows=read(launch);windows.route="Cua";windows.action="list_windows";
        var result=launched.Handle(windows,t3);
        Assert(result=="ok"&&windows.modeKey=="t3:"+launch,"T3 list_windows returned "+result);
        launched.StopSession(windows.client,"Cua");
        windows.client=Guid.NewGuid().ToString("D");
        var reopened=new ControlState(Path.Combine(root,"launch"));
        Assert(reopened.Handle(windows,t3)=="stopped","launcher inherits Windows Stop");
        Assert(reopened.Handle(read(launch),t3)=="ok","Windows Stop leaves Chrome independent");
        Assert(reopened.Handle(read("mcp:"+new string('x',32)),fixture)=="unattributed_source","length alone cannot prove UUID");
        Assert(ModePolicy.ThreadKey(launch+"|Desktop")==null,"no route delimiter in label");
        var desk=new ControlState(path);
        var a=read(thread);
        Assert(desk.Handle(a,t3)=="ok"&&a.modeKey=="t3:"+thread,"qualified T3 enrollment");
        var other=thread.Replace(project,Guid.NewGuid().ToString("D"));
        a.thread=other;
        Assert(desk.Handle(a,t3)=="unattributed_source","client cannot switch projects");
        a.thread=thread;
        Assert(desk.Handle(read(thread),fixture)=="unattributed_source","thread is not source proof");
        foreach(var bad in new[]{thread+"|Chrome",thread+":extra",thread.Replace(project,"bad"),thread.Replace(leaf,"bad")})
            Assert(desk.Handle(read(bad),t3)=="unattributed_source","invalid qualified thread");
        var witness=new ControlRequest{route="Chrome",id=a.id,client=a.client,op="witness"};
        Assert(desk.Handle(witness,Sources.Unknown)=="unattributed_source","unknown witness rejected");
        Assert(desk.Handle(witness,fixture)=="ok"&&witness.modeKey==a.modeKey,"new native witness inherits verified job");
        desk.StopSession(a.client,"Chrome");
        var fresh=new ControlState(path);
        Assert(fresh.Handle(read(thread),t3)=="stopped","scoped Stop survives replacement");
        Assert(fresh.Handle(read(other),t3)=="ok","project isolation for equal thread UUIDs");
        var desktop=read(thread);desktop.route="Cua";desktop.action="list_windows";
        Assert(fresh.Handle(desktop,t3)=="ok","Chrome Stop stays route scoped");
        Assert(fresh.ResumeUnit(thread+"|Chrome","test")=="ok","scoped resume after restart");
        var b=read(thread);
        Assert(fresh.Handle(b,t3)=="ok"&&b.modeKey==a.modeKey,"new client restores same session on observation");
        var pool=new ControlState(Path.Combine(root,"adapter-pool"));
        var live=read(thread);
        live.op="gate";live.caller=System.Diagnostics.Process.GetCurrentProcess().Id;
        Assert(pool.Handle(live,t3)=="ok","live adapter binding");
        var held=read(other);held.caller=Int32.MaxValue;
        Assert(pool.Handle(held,t3)=="ok","held client setup");
        pool.StopSession(held.client,"Chrome");
        for(int i=0;i<300;i++){
            var replacement=read(thread);
            replacement.op="gate";replacement.caller=Int32.MaxValue;
            if(pool.Handle(replacement,t3)!="ok")throw new InvalidOperationException("binding pool exhausted at "+i);
        }
        Assert(pool.clientThread.Count<=256&&pool.ThreadOf(live.client)==thread,"retire dead transports only");
        Assert(pool.ThreadOf(held.client)==other&&pool.Handle(read(other),t3)=="stopped","reclamation preserves Stop");
    }
    static void ResumePolicy(string root,Source fixture){
        var state=new ControlState(Path.Combine(root,"resume-policy"));
        var req=Enter("demo","list_windows",true);
        Assert(state.Handle(req,fixture)=="ok","policy hold setup");
        state.StopSession(req.client,req.route);
        state=new ControlState(state.root);
        using(var resume=new System.Security.Cryptography.RSACryptoServiceProvider(2048))
        using(var full=new System.Security.Cryptography.RSACryptoServiceProvider(2048)){
            resume.PersistKeyInCsp=full.PersistKeyInCsp=false;
            object limited=resume.ExportCspBlob(false),general=null;
            var client=new OwnerCommands(state,name=>name=="ResumePublicKey"?limited:general);
            Func<string,string,string,dynamic> call=(op,command,sig)=>client.Dispatch(new ControlRequest{op="owner_"+op,command=command,signature=sig});
            Func<System.Security.Cryptography.RSACryptoServiceProvider,string,string> sign=(key,preview)=>
                Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(preview),"SHA256"));
            const string change="resume client:demo Desktop";
            Assert(call("show","holds",null).signerConfigured&&!call("show","default -",null).signerConfigured,"resume-only policy advertised separately");
            Assert(call("set","setting minimal true",null).result=="applied"&&state.settings.minimal&&state.Stopped,"ordinary setting remains direct");
            Assert(call("set","default - copilot",null).result=="applied"&&state.Stopped,"ordinary mode remains direct");
            Assert(call("set",change,null).result!="applied"&&state.Stopped,"direct release forbidden");
            string payload=call("plan",change,null).payload;
            general=full.ExportCspBlob(false);
            Assert(call("set","setting minimal false",null).result=="signature_required","full policy still locks settings");
            Assert(call("apply",payload,sign(full,payload)).result=="unauthorized"&&state.Stopped,"dedicated signer takes precedence");
            limited=new byte[0];
            Assert(call("apply",payload,sign(full,payload)).result!="applied"&&state.Stopped,"bad resume key cannot fall back");
            limited=resume.ExportCspBlob(false);
            Assert(call("apply",payload,sign(resume,payload)).result=="applied"&&!state.Stopped,"dedicated release");
            string setting=call("plan","setting minimal false",null).payload;
            Assert(call("apply",setting,sign(resume,setting)).result=="unauthorized"&&state.settings.minimal,"resume key cannot authorize settings");
            Assert(call("apply",setting,sign(full,setting)).result=="applied"&&!state.settings.minimal,"full signer retains settings");
            limited=null;
            state.StopSession(req.client,req.route);
            state.stoppedAt=-1000;
            payload=call("plan",change,null).payload;
            Assert(call("apply",payload,sign(full,payload)).result=="applied"&&!state.Stopped,"legacy single key remains compatible");
        }
    }
    static void OwnerChecks(string root){
        var state=new ControlState(Path.Combine(root,"owner"));
        // Windows may ignore IAsyncInfo.Cancel until the owner closes the dialog.
        // Only the controller deadline can decide when the caller stops waiting.
        var never=new System.Threading.Tasks.TaskCompletionSource<string>();
        using(var deadline=new System.Threading.CancellationTokenSource()){
            var pending=OwnerVerification.WaitForDecision(never.Task,deadline.Token);
            Assert(!pending.IsCompleted,"wait for owner");
            deadline.Cancel();
            Assert(pending.Wait(1500)&&pending.Result=="verification_timeout","unresponsive Windows verification expires");
            never.SetResult("verified");
            Assert(pending.Result=="verification_timeout","late verification cannot change result");
            Assert(OwnerVerification.WaitForDecision(never.Task,deadline.Token).Result=="verification_timeout","deadline wins a race");
        }
        Assert(OwnerVerification.WaitForDecision(System.Threading.Tasks.Task.FromResult("declined"),System.Threading.CancellationToken.None).Result=="declined","decline returned");
        var owner=new OwnerCommands(state);
        var session="t3:11111111-1111-4111-8111-111111111111";
        var path=state.ModeFile;
        state.settings.permissions["example"]="block";
        using(var signer=new System.Security.Cryptography.RSACryptoServiceProvider(2048)){
            signer.PersistKeyInCsp=false;
            Func<string,string> sign=payload=>Convert.ToBase64String(signer.SignData(Encoding.UTF8.GetBytes(payload),"SHA256"));
            Func<string,string> plan=command=>owner.Plan(command,DateTime.UtcNow.Ticks);
            string change=plan("default - autopilot");
            Assert(!File.Exists(path),"preview cannot write");
            Assert(owner.Apply(change,"true",signer)=="unauthorized","reject forged flag");
            Assert(owner.Apply(change,sign(change),null)=="unauthorized","missing trust anchor");
            Assert(owner.Apply(change.Replace("autopilot","passenger"),sign(change),signer)=="unauthorized","reject changed value");
            owner.reviewOpen=()=>true;
            Assert(owner.Apply(change,sign(change),signer)=="busy","file review preserved");
            owner.reviewOpen=()=>false;
            state.pending="pending";
            Assert(owner.Apply(change,sign(change),signer)=="busy"&&!File.Exists(path)&&state.pending=="pending","pending review preserved");
            state.pending="";
            Assert(owner.Apply(change,sign(change),signer)=="applied","owner signed default");
            Assert(owner.Apply(change,sign(change),signer)=="stale","replay");
            var stale=owner.Plan("default - passenger",DateTime.UtcNow.AddMinutes(-6).Ticks);
            Assert(owner.Apply(stale,sign(stale),signer)=="stale","expired");
            var demo=new Source("t3","Test","Test",System.Drawing.Color.Black);
            var saved=Sources.All;
            try{
                Sources.All=saved.Concat(new[]{demo}).ToArray();
                var qualified="thread:project:mcp%3A"+Guid.NewGuid().ToString("D")+":"+Guid.NewGuid().ToString("D");
                var channel=new Channel{linkFrom="https://example.test/threads/{environment}/{thread}"};
                var link="https://example.test/threads/demo/"+Uri.EscapeDataString(qualified);
                Assert(Delivery.EnvironmentOf(channel,link,qualified)=="demo","qualified thread link");
                Assert(Delivery.EnvironmentOf(channel,link,Guid.NewGuid().ToString("D"))=="","wrong thread link");
                var scopedMode="session t3:"+qualified+" passenger";
                Assert(owner.NativeGate(scopedMode)=="ready","qualified session mode");
                Assert(owner.NativeGate(scopedMode.Replace("%3A","%2F"))=="invalid_command","malformed project");
                Assert(owner.NativeGate(scopedMode.Replace("t3:","client:"))=="invalid_command","qualified T3 only");
                state.scoped.all=true;
                state.scoped.allowed.Add(qualified+"|Chrome");
                Assert(owner.NativeGate(scopedMode)=="stopped","one route still held");
                state.scoped.allowed.Add(qualified+"|Desktop");
                Assert(owner.NativeGate(scopedMode)=="ready","full qualified key used for both routes");
                state.scoped.all=false;state.scoped.allowed.Clear();
                var native="session "+session+" autopilot";
                Assert(owner.NativeGate(native)=="ready","ordinary session can request Windows verification");
                Assert(owner.NativeGate("setting ask false")=="invalid_command","native mode only");
                Assert(owner.NativeGate("session t3:* autopilot")=="invalid_command","no wildcard requests");
                state.scoped.all=true;
                Assert(owner.NativeGate(native)=="stopped","global stop cannot request");
                var unit=session.Substring(3);
                state.scoped.allowed.Add(unit+"|Chrome");
                Assert(owner.NativeGate(native)=="stopped","both route families must be free");
                state.scoped.allowed.Add(unit+"|Desktop");
                Assert(owner.NativeGate(native)=="ready","unrelated holds do not fence a resumed session");
                Assert(owner.NativeGate("default - autopilot")=="stopped"&&owner.NativeGate("integration t3 autopilot")=="stopped","no widening");
                state.scoped.units.Add(unit+"|Chrome");
                Assert(owner.NativeGate(native)=="stopped","a fresh session stop wins");
                state.scoped.units.Clear();
                state.pending="request";
                Assert(owner.NativeGate(native)=="busy"&&state.pending=="request","no pending decision is changed");
                state.pending="";
                state.scoped=new SessionHolds();
                Assert(owner.NativeGate("default - inherit")=="invalid_command","cannot inherit default");
                Assert(owner.NativeGate("default - copilot")=="ready","default may request verification");
                foreach(string action in new[]{"integration t3 passenger","session "+session+" copilot","session "+session+" inherit","integration t3 inherit","setting minimal true"}){
                    var cmd=plan(action);
                    Assert(owner.Apply(cmd,sign(cmd),signer)=="applied",action);
                    var selected=ModePolicy.Read(path,session,"t3");
                    Assert(selected.mode==(action.EndsWith("copilot")?"copilot":action.StartsWith("integration t3 passenger")||action.StartsWith("session")?"passenger":"autopilot"),"precedence");
                }
                var view=new JavaScriptSerializer().Serialize(owner.Dispatch(new ControlRequest{op="owner_show",command="session "+session}));
                Assert(view.Contains("\"source\":\"default\"")&&view.Contains("\"sessionMode\":\"inherit\""),"wire readback");
                var proposed=plan("session "+session+" passenger");
                Assert(ModePolicy.Set(path,"default",null,"copilot")&&owner.Apply(proposed,sign(proposed),signer)=="stale","owner edit wins");
                Assert(!ModePolicy.Set(path,"default",null,"autopilot","wrong"),"compare revision inside lock");
                Assert(File.ReadAllLines(Path.Combine(state.root,"owner-audit.jsonl")).Length==12,"authorized and applied audit");
                Assert(state.settings.minimal&&state.settings.permissions["example"]=="block","preserve denials");
                foreach(var invalid in new[]{"default - inherit","integration fake autopilot","session t3:* autopilot","setting permissions allow","review all approve","resume all true","setting ask true extra"}){
                    Assert(plan(invalid)==null,"refuse "+invalid);
                }
                state.Hold("stopped");
                var held=plan("default - copilot");
                Assert(owner.Apply(held,sign(held),signer)=="busy"&&state.Stopped,"hold preserved");
                // Direct agent-modifiable controls work without UI clicks or Windows Hello,
                // preserve all holds and pending reviews, and defer to signature_required when a policy key is enrolled.
                Assert(owner.Set("default - autopilot",signer)=="signature_required","enrolled policy key locks direct writes");
                Assert(owner.Set("default - autopilot",null)=="applied"&&state.Stopped,"direct default mode change preserves global hold");
                Assert(ModePolicy.Read(path,null,null).mode=="autopilot","direct default persisted");
                Assert(owner.Set("integration t3 copilot",null)=="applied","direct integration mode");
                Assert(ModePolicy.Read(path,session,"t3").mode=="copilot"&&ModePolicy.Read(path,session,"t3").source=="integration","integration override");
                Assert(owner.Set("session "+session+" autopilot",null)=="applied","direct session mode");
                Assert(ModePolicy.Read(path,session,"t3").mode=="autopilot"&&ModePolicy.Read(path,session,"t3").source=="session","session override");
                Assert(owner.Set("session "+session+" inherit",null)=="applied"&&ModePolicy.Read(path,session,"t3").mode=="copilot","direct inherit");
                Assert(owner.Set("setting ask true",null)=="applied"&&state.settings.ask,"direct ask setting");
                Assert(owner.Set("setting transfers false",null)=="applied"&&!state.settings.transfers,"direct transfers setting");
                Assert(owner.Set("setting color Blue",null)=="applied"&&state.settings.color=="Blue","direct color setting");
                Assert(owner.Set("setting bottom true",null)=="applied"&&state.settings.bottom,"direct bottom setting");
                Assert(owner.Set("setting reducedMotion true",null)=="applied"&&state.settings.reducedMotion,"direct reducedMotion setting");
                Assert(owner.Set("setting randomize true",null)=="applied"&&state.settings.randomize,"direct randomize setting");
                Assert(owner.Set("shuffle - colors",null)=="applied","direct color shuffle");
                Assert(owner.Set("badge "+session+" cyan",null)=="applied"&&state.settings.sessionColors[session]=="cyan","direct badge color");
                Assert(owner.Set("badge "+session+" inherit",null)=="applied"&&!state.settings.sessionColors.ContainsKey(session),"direct badge inherit");
                Assert(owner.Set("permission https://example.com allow",null)=="applied"&&state.settings.permissions["https://example.com"]=="allow","direct site allow");
                Assert(owner.Set("permission C:\\Program Files\\Demo App\\demo.exe block",null)=="applied"&&state.settings.permissions["C:\\Program Files\\Demo App\\demo.exe"]=="block","direct path with spaces block");
                Assert(owner.Set("permission https://example.com forget",null)=="applied"&&!state.settings.permissions.ContainsKey("https://example.com"),"direct permission forget");
                Assert(owner.Set("permission https://example.com/path allow",null)=="invalid_command","reject non-origin URL permission");
                Assert(state.Stopped,"holds intact after all direct changes");
                var directView=new JavaScriptSerializer().Serialize(owner.Dispatch(new ControlRequest{op="owner_show",command="session "+session}));
                Assert(directView.Contains("\"permissions\"")&&directView.Contains("demo.exe")&&directView.Contains("\"signerConfigured\":false"),"owner_show returns permissions and signer state");
            }finally{Sources.All=saved;}
        }
    }
    // Test executable only. Accept a disposable public key on stdin. No machine
    // policy, installed controller, live pipe or input driver is involved.
    static void OwnerPipe(){
        var publicKey=Convert.FromBase64String(Console.ReadLine());
        string root=Path.Combine(Path.GetTempPath(),"keebzy-owner-"+Guid.NewGuid().ToString("N"));
        var dir=Path.Combine(root,"desk");
        var desk=new ControlState(dir);
        desk.StopSession("demo","Desktop");desk.StopSession("other","Desktop");
        var owner=new OwnerCommands(new ControlState(dir),name=>name=="ResumePublicKey"?publicKey:null);
        string nameOfPipe="T3Presence-"+Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(dir,"pipe"),nameOfPipe);
        var json=new JavaScriptSerializer();
        using(var timeout=new System.Threading.Timer(_=>Environment.Exit(2),null,30000,System.Threading.Timeout.Infinite)){
            for(int i=0;i<7;i++){
                using(var pipe=new NamedPipeServerStream(nameOfPipe,PipeDirection.InOut,1)){
                    if(i==0){Console.WriteLine(root);Console.Out.Flush();}
                    pipe.WaitForConnection();
                    var request=json.Deserialize<ControlRequest>(new StreamReader(pipe).ReadLine());
                    var bytes=Encoding.UTF8.GetBytes(json.Serialize(owner.Dispatch(request))+"\n");
                    pipe.Write(bytes,0,bytes.Length);pipe.Flush();
                }
            }
        }
        var saved=new ControlState(dir);
        Assert(saved.settings.minimal&&!saved.IsStopped("demo","Desktop")&&saved.IsStopped("other","Desktop"),"persisted signed release");
        Assert(saved.Handle(Enter("demo","click"),Sources.LocalTest)=="observe_first","fresh observation on resumed pipe");
    }
    static void OwnerHostChecks(){
        string node=@"C:\Program Files\Node\node.exe",provider=@"C:\Provider\codex.exe",host=@"C:\T3\T3.exe";
        string script=@"C:\Test Launcher\mcp-session.mjs";
        var source=new Source("t3","T3","T3",System.Drawing.Color.White){
            match="adapter",matchImage=node,ownerProvider=provider,primaryHost=host};
        var chain=new System.Collections.Generic.List<string>{node,provider,host};
        Assert(Sources.OwnerChain(source,chain),"exact enrolled launcher chain");
        foreach(var wrong in new[]{new[]{node,host},new[]{node,@"C:\Other\codex.exe",host},
            new[]{node,provider,@"C:\Other\T3.exe"},new[]{node,"shell",provider,host}})
            Assert(!Sources.OwnerChain(source,wrong.ToList()),"wrong host chain");
        string command="\""+node+"\" \""+script+"\" Cua";
        Assert(Sources.ScriptCommand(command,node,script),"two quoted script paths");
        Assert(!Sources.ScriptCommand(command+" extra",node,script),"no extra arguments");
        Assert(!Sources.ScriptCommand(command.Replace(" Cua"," Chrome"),node,script),"no wrong route");
        Assert(!Sources.ScriptCommand(command.Replace("mcp-session","other"),node,script),"no other launcher");
        var meta=new System.Collections.Generic.Dictionary<string,object>{
            {"runtimeMode","approval-required"},{"providerInstanceId","codex"},{"archived",false},{"status","running"}};
        Assert(Delivery.HumanApproval(meta),"supervised Codex");
        foreach(var mode in new[]{"full-access","auto-accept-edits","auto","unknown",null}){
            meta["runtimeMode"]=mode;
            Assert(!Delivery.HumanApproval(meta),"never auto-accept "+mode);
        }
        meta["runtimeMode"]="approval-required";meta["archived"]=true;
        Assert(!Delivery.HumanApproval(meta),"archived thread");
        meta["archived"]=false;meta["status"]="idle";
        Assert(!Delivery.HumanApproval(meta),"idle thread");
        meta["status"]="running";meta["providerInstanceId"]="other";
        Assert(!Delivery.HumanApproval(meta),"unenrolled provider");
    }
    static int Main(string[] args){
        try{
            // Fixture-only provenance probe. No controller, lease, review or input.
            if(args.Length==3&&args[0]=="form-probe"){
                var turn=Delivery.ApprovalTurn(Sources.T3,int.Parse(args[1]),args[2]);
                Console.WriteLine(turn??"withheld");return 0;
            }
            if(args.Length==1&&args[0]=="owner-pipe"){OwnerPipe();return 0;}
            if(args.Length==1&&(args[0]=="browser"||args[0]=="background")){FixtureDesk(args[0]=="background");return 0;}
            if(args.Length==1){CheckAdapter(args[0]);return 0;}
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"synthetic-"+Guid.NewGuid().ToString("N"));
            OwnerHostChecks();
            var s=new ControlState(root);
            var fixture=Sources.LocalTest;
            Assert(fixture!=Sources.Unknown,"Invalid fallback");
            Reconnect(root,fixture);ResumePolicy(root,fixture);HoldChecks(root,fixture);Provenance(root,fixture);OwnerChecks(root);Lifecycle(root,fixture);ModesAndQueue(root,fixture);ApprovalBindings(root,fixture);ScopedEpochs(root,fixture);FileQueue(root);
            Assert(Sources.Channels.Count==0,"A public build cannot carry local channels");
            Assert(!OwnerInput.Hardware(),"No message must not confer approval");
            var sites=new ControlState(Path.Combine(root,"sites"));
            var visit=new ControlRequest{route="Chrome",id="op",client="site",action="take_snapshot",op="enter",observe=true};
            Assert(sites.Handle(visit,fixture)=="ok","open site lease");
            visit.op="witness";visit.site="https://example.invalid";
            sites.settings.ask=true;
            Assert(sites.Handle(visit,fixture)=="blocked_target","unapproved site inventory hidden");
            visit.sites=new[]{"https://allowed.invalid","https://example.invalid","bad"};
            visit.site=null;
            sites.settings.permissions[visit.sites[0]]="allow";
            Assert(sites.Handle(visit,fixture)=="ok"&&visit.inventory=="100","batch inventory filters unknown and invalid sites");
            string generationBeforeEdit=sites.generation;
            sites.settings.permissions[visit.sites[0]]="block";
            sites.PolicyChanged();
            Assert(generationBeforeEdit!=sites.generation,"policy changes invalidate inventory and handoff generation");
            Assert(sites.Handle(visit,fixture)=="ok"&&visit.inventory=="000","inventory honors changed permission");
            Assert(sites.Handle(visit,Sources.Unknown)=="unattributed_source","inventory requires identity");
            visit.observe=false;
            Assert(sites.Handle(visit,fixture)=="invalid_request","inventory cannot grant dispatch");
            visit.sites=null;visit.site="https://example.invalid";
            int asks=0;
            sites.askOwner=(a,b,c)=>{asks++;return "once";};
            Assert(sites.Handle(visit,fixture)=="ok"&&sites.Handle(visit,fixture)=="ok"&&asks==1,"one decision per call");
            sites.settings.permissions[visit.site]="block";
            Assert(sites.Handle(visit,fixture)=="blocked_target","block applies during lease");
            visit.site="https://pending.invalid";
            sites.askOwner=(a,b,c)=>{
                var closed=new ControlRequest{route="Chrome",op="failed",client=visit.client,id=visit.id};
                Assert(sites.Handle(closed,fixture)=="withdrawn","withdraw pending site");
                return "allow";
            };
            Assert(sites.Handle(visit,fixture)=="interrupted"&&!sites.settings.permissions.ContainsKey(visit.site),"late site approval discarded");
            var transfers=new ControlState(Path.Combine(root,"transfers"));
            var token="tc-"+Guid.NewGuid().ToString("N");
            var tid=Guid.NewGuid().ToString("D");
            var web=new ControlRequest{client="web",id="request",route="Chrome",thread=tid,op="enter",action="desktop_handoff",caller=System.Diagnostics.Process.GetCurrentProcess().Id};
            Assert(transfers.Handle(web,fixture)=="ok","open Chrome lease");
            web.op="offer";web.transfer=token;
            Assert(transfers.Handle(web,fixture)=="ok","offer");
            web.op="leave";web.transfer=null;
            Assert(transfers.Handle(web,fixture)=="ok","return session");
            var native=new ControlRequest{client="foreign",id="request",route="Cua",thread=Guid.NewGuid().ToString("D"),op="enter",action="list_windows",observe=true,transfer=token};
            Assert(transfers.Handle(native,fixture)=="withdrawn","wrong thread denied");
            native.client="native";native.thread=tid;native.input=true;native.observe=false;native.action="run_steps";
            Assert(transfers.Handle(native,fixture)=="ok","same-thread Cua");
            native.client="other";
            Assert(transfers.Handle(native,fixture)=="withdrawn","second adapter denied");
            native.client="native";native.op="poll";native.transfer=null;
            Assert(transfers.Handle(native,fixture)=="ok","authorized live session");
            web.id="other";web.action="list_pages";web.op="enter";web.observe=true;
            Assert(transfers.Handle(web,fixture)=="ok","return to Chrome");
            Assert(transfers.Handle(native,fixture)=="withdrawn","active Cua withdrawn on Chrome call");
            var competing=new ControlRequest{client="rival",id="second",route="Cua",input=true,action="run_steps",op="enter"};
            Assert(transfers.Handle(competing,fixture)=="input_busy","withdrawal still draining");
            native.op="failed";
            Assert(transfers.Handle(native,fixture)=="ok","driver drained");
            Assert(transfers.Handle(competing,fixture)=="ok","seat available after completion");
            competing.op="leave";
            Assert(transfers.Handle(competing,fixture)=="ok","rival finished");
            native.input=false;
            web.id="handoff-end";web.action="desktop_handoff";web.op="enter";web.observe=false;
            Assert(transfers.Handle(web,fixture)=="ok","new browser lease");
            web.op="offer";web.transfer=token;
            Assert(transfers.Handle(web,fixture)=="ok","new transfer");
            native.action="end_session";native.observe=false;native.id="end";native.op="enter";native.transfer=token;
            Assert(transfers.Handle(native,fixture)=="ok","end starts");
            native.op="leave";
            Assert(transfers.Handle(native,fixture)=="ok","end returns");
            native.id="later";native.op="enter";
            Assert(transfers.Handle(native,fixture)=="withdrawn","cannot reuse ended transfer");
            Assert(transfers.Handle(web,fixture)=="ok","fresh offer");
            transfers.settings.ask=true;
            transfers.askOwner=(a,b,c)=>{
                web.op="withdraw";
                Assert(transfers.Handle(web,fixture)=="withdrawn","client withdraw while reviewing");
                return "once";
            };
            native.action="set_value";native.input=true;
            Assert(transfers.Handle(native,fixture)=="interrupted"&&transfers.seat==null,"late grant cannot win");
            native.transfer=null;
            transfers.askOwner=(a,b,c)=>{
                var cancel=new ControlRequest{client=native.client,id=native.id,route="Cua",op="cancel"};
                Assert(transfers.Handle(cancel,fixture)=="withdrawn","cancel pending enter");
                return "once";
            };
            Assert(transfers.Handle(native,fixture)=="interrupted"&&transfers.pending=="","cancelled approval retired");
            File.WriteAllText(Path.Combine(root,"transfers","pending-stop"),"stopped");
            Assert(transfers.Handle(native,fixture)=="stopped","Stop queued during recovery");
            Assert(new ControlState(Path.Combine(root,"transfers")).Stopped,"queued Stop is durable");
            var job=new Work{route="Cua",client="a",id="one",action="clipboard write"};
            s.settings.ask=true;
            Assert(s.Permit("","clipboard_text",job)=="ok","plain text");
            s.settings.ask=false;
            s.settings.transfers=false;
            Assert(s.Permit("","clipboard",job)=="approval_required","file or image");
            job.action="clipboard read";
            Assert(s.Permit("","clipboard",job)=="approval_required","clipboard read");
            job.action="hotkey";
            Assert(s.Permit("","paste",job)=="approval_required","paste");
            job.client="workstation";job.route="Desktop";job.action="clipboard set";
            Assert(s.Permit("","clipboard",job)=="ok","enrolled Unicode text");
            job.action="clipboard get";
            Assert(s.Permit("","",job)=="approval_required","enrolled read");
            s.askOwner=(a,b,c)=>"timeout";
            Assert(s.Permit("","clipboard",job)=="approval_timeout"&&s.pending=="","timeout retires pending request");
            s.askOwner=(a,b,c)=>"dismissed";
            Assert(s.Permit("","clipboard",job)=="approval_dismissed"&&s.pending=="","dismiss retires pending request");
            var request=new ControlRequest{op="enter",client="fixture",route="Cua",action="get_desktop_state",id="one",observe=true};
            Assert(!ControlState.OnPrimary(-500,1,0,30,800,600),"left display");
            Assert(!ControlState.OnPrimary(800,10,802,30,800,600),"right edge");
            Assert(!ControlState.OnPrimary(0,-30,10,0,800,600),"above primary");
            Assert(!ControlState.OnPrimary(0,600,10,900,800,600),"below primary");
            Assert(!ControlState.OnPrimary(4,2,4,60,800,600),"empty surface");
            Assert(ControlState.OnPrimary(-300,-300,1,1,800,600),"one visible pixel");
            Assert(ControlState.OnPrimary(799,599,1000,900,800,600),"one pixel over taskbar");
            Assert(ControlState.OnPrimary(900,10,980,50,0,0),"unknown display dimensions");
            s.privateDesktop=primary=>true;
            Assert(s.Handle(request,fixture)=="sensitive_desktop","visible vault");
            var scoped=new JavaScriptSerializer().Deserialize<ControlRequest>(
                @"{""op"":""enter"",""client"":""fixture"",""route"":""Cua"",""action"":""get_desktop_state"",""id"":""preview"",""observe"":true,""windowAlternative"":true}");
            Assert(s.Handle(scoped,fixture)=="window_only","choose the verified window before capturing an unsafe display");
            Assert(!s.jobs.ContainsKey("fixture.preview"),"choosing a narrower scope never creates a desktop lease");
            s.privateDesktop=primary=>!primary;
            Assert(s.Handle(scoped,fixture)=="ok","ordinary primary capture preferred");
            scoped.op="poll";
            Assert(s.Handle(scoped,fixture)=="ok","poll still checks only primary");
            s.privateDesktop=primary=>true;
            Assert(s.Handle(scoped,fixture)=="sensitive_desktop","no switch mid-capture");
            scoped.op="failed";
            Assert(s.Handle(scoped,fixture)=="ok","release unsafe capture");
            s.privateDesktop=primary=>!primary;
            Assert(s.Handle(request,fixture)=="ok","fixture read");
            request.op="leave";s.privateDesktop=primary=>true;
            Assert(s.Handle(request,fixture)=="sensitive_desktop","vault appears during capture");
            var screen=new ControlRequest{op="enter",client="workstation",route="Desktop",action="screenshot",id="screen",observe=true};
            s.settings.permissions[@"C:\Fixture\Closed.exe"]="block";
            s.privateDesktop=primary=>!primary;
            screen.windowAlternative=true;
            Assert(s.Handle(screen,fixture)=="sensitive_desktop","Workstation retains full display scope");
            s.privateDesktop=primary=>false;
            Assert(s.Handle(screen,fixture)=="ok","closed blocked app has no visible pixels");
            screen.op="leave";s.privateDesktop=primary=>true;
            Assert(s.Handle(screen,fixture)=="sensitive_desktop","private pixels before screen delivery");
            s.settings.permissions.Remove(@"C:\Fixture\Closed.exe");
            request.op="enter";request.input=true;request.action="set_value";request.observe=false;
            s.peer=()=>"other";
            Assert(s.Handle(request,fixture)=="peer_control","peer conflict");
            s.peer=()=>"";
            Assert(s.Handle(request,fixture)=="ok","ordinary action");
            string epoch=s.generation;
            s.peer=()=>"remote";request.op="poll";
            Assert(s.Handle(request,fixture)=="peer_control"&&s.seat==null&&epoch!=s.generation,"peer revokes granted input");
            s.peer=()=>"";request.op="enter";
            Assert(s.Handle(request,fixture)=="observe_first","reobserve after peer");
            request.observe=true;request.input=false;request.action="list_windows";
            Assert(s.Handle(request,fixture)=="ok","reobserve after peer leaves");
            epoch=s.generation;
            s.Hold("stopped");
            Assert(s.generation!=epoch&&s.seat==null&&s.Stopped,"Stop revokes seat");
            var agent=DeskProjection.Agents(s).Single(a=>a.routes.Any(r=>r.client=="fixture"));
            Assert(agent.AllStopped&&s.EndAgent(agent),"remove stopped row");
            Assert(s.Handle(request,fixture)=="stopped","End cannot enable input");
            s=new ControlState(root);
            Assert(s.valid&&s.Handle(request,fixture)=="stopped","Stop survives restart");
            var close=Enter("fixture","end_session");close.input=false;
            Assert(s.Handle(close,fixture)=="stopped","cleanup respects Stop after restart");
            s.Resume();
            var restarted=new ControlState(root);
            Assert(restarted.Handle(close,fixture)=="ok","cleanup reaches the driver after a controller restart");
            close.op="leave";
            Assert(restarted.Handle(close,fixture)=="ok"&&restarted.Handle(Enter("fixture","click"),fixture)=="observe_first","restart cleanup preserves the observation requirement");
            request.observe=false;request.input=true;request.action="set_value";
            Assert(s.Handle(request,fixture)=="observe_first","resume needs observation");
            Assert(Protection.passwordApps.Contains("1password")&&Protection.passwordApps.Contains("keepassxc"),"shared protection policy");
            var json=new JavaScriptSerializer();
            var settings=json.Deserialize<System.Collections.Generic.Dictionary<string,object>>(Sources.Builtin);
            var browser=Path.Combine(root,"keebzy.exe");
            var desktop=Path.Combine(root,"node.exe");
            var pair=new {id="pair",name="Pair",accent="#123456",match=new {kind="adapter",client="uuid",image=desktop,browserImage=browser}};
            settings["sources"]=((System.Collections.IEnumerable)settings["sources"]).Cast<object>().Concat(new object[]{pair}).ToArray();
            string why;
            Assert(Sources.Apply(json.Serialize(settings),out why),"enrolled pair "+why);
            var probe=new ControlRequest{route="Chrome",client=Guid.NewGuid().ToString()};
            Assert(Sources.Identify(probe,1,browser,false).id=="pair","enrolled browser");
            Assert(Sources.Identify(probe,1,desktop,false)==Sources.Unknown,"no desktop impersonation");
            probe.route="Cua";
            Assert(Sources.Identify(probe,1,browser,false)==Sources.Unknown,"no browser impersonation");
            Assert(Sources.Identify(probe,1,desktop,false).id=="pair","enrolled desktop");
            Assert(!Sources.Apply(json.Serialize(settings).Replace("keebzy.exe","keebzy.dll"),out why),"invalid pair");
            Assert(!Sources.AllowKvm&&Sources.ActivityPath=="","integrations off by default");
            settings["integrations"]=new {allowKvm=true,activityFile=Path.Combine(root,"activity.json"),activitySchema="activity/v1"};
            Assert(Sources.Apply(json.Serialize(settings),out why)&&Sources.AllowKvm&&Sources.ActivitySchema=="activity/v1","typed integration");
            settings["integrations"]=new {allowKvm="true"};
            Assert(!Sources.Apply(json.Serialize(settings),out why),"reject text switch");
            settings["integrations"]=new {sessionsFile="relative.json",sessionsSchema="sessions/v1"};
            Assert(!Sources.Apply(json.Serialize(settings),out why),"reject relative feed");
            Console.WriteLine("{0} controller assertions passed.",count);
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
    }
}
