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
                var bytes=Encoding.UTF8.GetBytes(json.Serialize(new{result,source=source.id,inventory=request.inventory,scopedPause=state.Stopped,generation=state.generation})+"\n");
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
                    Assert(request.route==(native?"Cua":"Chrome"),"unexpected route");
                    if(native&&request.op=="enter"){
                        if(request.action=="get_window_state"||request.action=="run_steps"){
                            string[] target=File.ReadAllLines(Path.Combine(dir,"target"));
                            Assert(target.Length==2&&target[0]==request.pid.ToString()&&target[1]==request.hwnd.ToString(),"fixture target mismatch");
                            Assert(!request.physicalPointer&&request.input==(request.action=="run_steps"),"fixture delivery mismatch");
                        }else Assert(!request.input&&request.action=="list_windows","unexpected fixture operation");
                    }
                    var source=Sources.Identify(request,pid,image,false);
                    Assert(source.id==(native?"fixture-node":"browser-test"),"unexpected fixture client");
                    var result=state.Handle(request,source);
                    Console.WriteLine(request.op+" "+result);
                    var data=Encoding.UTF8.GetBytes(json.Serialize(new{source=source.id,result,inventory=request.inventory,scopedPause=state.Stopped,generation=state.generation,compact=true,mode="Gold",busy=false})+"\n");
                    stream.Write(data,0,data.Length);
                }
            }
        }
    }
    static int Main(string[] args){
        try{
            if(args.Length==1&&(args[0]=="browser"||args[0]=="background")){FixtureDesk(args[0]=="background");return 0;}
            if(args.Length==1){CheckAdapter(args[0]);return 0;}
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"synthetic-"+Guid.NewGuid().ToString("N"));
            var s=new ControlState(root);
            var fixture=Sources.LocalTest;
            Assert(fixture!=Sources.Unknown,"Invalid fallback");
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
            s.privateDesktop=()=>true;
            Assert(s.Handle(request,fixture)=="sensitive_desktop","visible vault");
            s.privateDesktop=()=>false;
            Assert(s.Handle(request,fixture)=="ok","fixture read");
            request.op="leave";s.privateDesktop=()=>true;
            Assert(s.Handle(request,fixture)=="sensitive_desktop","vault appears during capture");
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
            s.Resume();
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
