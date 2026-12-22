// Read-only projection of the desk's sessions. Renderers never pick or reorder work themselves.
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class SessionRow {
    internal Source source;
    internal string label,surface,activity,lastActivity,client,route,key,colorKey,title;
    internal bool pointer,waiting,chrome,active,stopped,completed;
    internal long activitySeq;
    internal System.Drawing.Color ink;
    internal long seq;
    internal string since="",cause="";
    internal string Status {get{return stopped?"Paused":active?"Running":waiting?"Waiting":"Idle";}}
    internal string StatusLine {get{return label+" · "+surface+" · "+Status+since;}}
    internal string Detail {get{return stopped?cause:activity+(String.IsNullOrEmpty(title)?"":" · "+title);}}
    internal string Accessible {get {return label+", "+surface+", "+activity+(pointer?", has the mouse":"");}}
}
// One listed route of an agent: Chrome or Windows. key is what Pause and Play act on.
internal sealed class RouteRow {
    internal string client,route,surface,activity,lastActivity,key;
    internal bool pointer,waiting,active,acting,stopped;
    internal long seq;
}
// One agent: a T3 thread, a Muse session, or a thread-less client.
internal sealed class AgentRow {
    internal Source source;
    internal string thread,title,label,state,environment,detail,was,colorKey;
    internal Crew.Preference sessionColor;
    internal Crew.Preference ColorPreference {get{return sessionColor??Crew.Get(source,colorKey);}}
    internal string mode="copilot",modeSource="default",reviewId,expression;
    internal long activitySeq;
    internal System.Drawing.Color ink;
    internal System.Drawing.Color Ink {get{return ink.IsEmpty?ColorPreference.Color:ink;}}
    internal bool Desktop {get{return routes.Any(r=>r.route!="Chrome"&&!r.stopped);}}
    internal string Badge(bool minimal){
        if(review||question)return "approval";
        if(reviewId!=null)return "done";
        if(AllStopped)return minimal?"":routes.Any(r=>r.route!="Chrome")?"desktop":"browser";
        if(expression=="reconnecting")return "recovery";
        if(expression=="done")return "done";
        if(pointer)return "pointer";
        return minimal?"":Desktop?"desktop":"browser";
    }
    internal string Expression {get{
        if(expression!=null)return expression;
        if(review||question)return "approval";
        if(AllStopped)return "paused";
        if(state=="Waiting")return routes.Any(r=>r.waiting)?"waiting":"thinking";
        if(state=="Reading")return "reading";
        if(routes.Any(r=>r.activity!=null&&(r.activity.StartsWith("Filling")||r.activity.StartsWith("Typing")||r.activity.StartsWith("Editing"))))return "typing";
        return "working";
    }}
    internal bool pointer,question,review;
    internal long seq;
    internal readonly List<RouteRow> routes=new List<RouteRow>();
    internal bool AllStopped {get{return routes.Count>0&&routes.All(r=>r.stopped);}}
    internal string DisplayState {get{return state=="Stopped"?"Paused":state;}}
    internal string Key {get{return thread!=null?source.id+":"+thread:"client:"+routes[0].client;}}
    internal string Heading {get{
        if(!String.IsNullOrWhiteSpace(title))return title;
        string activity=AllStopped?was:detail;
        if(!String.IsNullOrWhiteSpace(activity)&&activity!="Waiting"&&activity!="Paused")return activity.Split('·')[0].Trim();
        return label;
    }}
    internal string Status {get{return AllStopped?"Paused":review?"Review":expression=="reconnecting"?"Check result":
        state=="Waiting"?"Thinking":routes.Any(r=>r.stopped)?"Partly paused":"Working";}}
    internal string Accessible {get{
        return Heading+", "+label+", "+DisplayState+", "+String.Join(" and ",routes.Select(r=>r.surface).Distinct())+(pointer?", has the mouse":"");
    }}
}
internal static class DeskProjection {
    internal static string Surface(string route){
        switch(route){
            case "Chrome":return "Chrome";
            case "Desktop":case "Cua":return "Windows";
            default:return "Browser";
        }
    }
    internal static string Activity(Work job){
        if(!job.active)return "Waiting";
        switch(job.action){
            case "fill form":return "Filling form";
            case "run verified":return "Completing steps";
            case "list pages":return "Finding tabs";
            case "wait for":return "Waiting for page";
            case "list windows":return "Finding windows";
            case "get window state":return "Reading window";
            case "get screen size":return "Checking display";
            case "set value":return "Editing control";
            case "run steps":return "Working in window";
            case "drag":return "Dragging";
            case "scroll":return "Scrolling";
            case "end session":return "Finishing";
            default:return job.action;
        }
    }
    internal static bool IsWorkstation(Work job){return job.route=="Desktop"&&job.client=="workstation";}
    internal static string WorkstationActivity(Work job){
        if(!job.active)return "Waiting";
        switch(job.action){
            case "guard status":return "Checking desktop";
            case "ui tree":return "Reading window";
            case "list monitors":return "Checking display";
            case "open app":return "Opening app";
            case "focus window":return "Focusing window";
            default:return Activity(job);
        }
    }
    static string Capital(string s){return String.IsNullOrEmpty(s)?s:Char.ToUpperInvariant(s[0])+s.Substring(1);}
    // One row per client connection, in first-seen order. Same-source rows get stable ordinals.
    internal static List<SessionRow> Rows(ControlState s,bool includeEnded=false){
        var rows=new List<SessionRow>();
        foreach(var group in s.jobs.Values.Concat(s.contenders.Values).Concat(s.waiting.Values).GroupBy(j=>j.client)){
            var job=group.Where(j=>!j.contender).OrderByDescending(j=>j.active).ThenByDescending(j=>j.activity).FirstOrDefault()??group.First();
            bool pointer=s.seat!=null&&group.Any(j=>!j.contender&&j.Key==s.seat);
            bool waiting=!pointer&&group.Any(j=>j.contender);
            bool stopped=s.IsStopped(group.Key,job.route);
            string unit=s.UnitOf(group.Key,job.route);
            string key=unit!=""?unit:group.Key;
            var parkedItem=s.scoped.parked.FirstOrDefault(p=>p.key==key);
            string liveAct=Capital(IsWorkstation(job)?WorkstationActivity(job):Activity(job));
            if(job.active&&!String.IsNullOrEmpty(job.subject)){
                Uri uri;
                if(Uri.TryCreate(job.subject,UriKind.Absolute,out uri)&&!String.IsNullOrEmpty(uri.Host)
                    &&(uri.Scheme=="https"||uri.Scheme=="http"))liveAct+=" · "+uri.Host;
                else if(System.IO.Path.IsPathRooted(job.subject))liveAct+=" · "+System.IO.Path.GetFileName(job.subject);
            }
            string lastAct=parkedItem!=null&&!String.IsNullOrEmpty(parkedItem.last)?Capital(parkedItem.last):liveAct;
            rows.Add(new SessionRow{
                source=job.source??Sources.Unknown,title=job.source==Sources.T3?s.Title(group.Key,job.source):job.title,client=group.Key,surface=Surface(job.route),route=job.route,key=key,colorKey=job.colorKey,activitySeq=job.activity,completed=job.completed,
                activity=stopped?"Paused":waiting?"Waiting for mouse":liveAct,lastActivity=lastAct,
                pointer=pointer,waiting=waiting,chrome=job.route=="Chrome",active=job.active&&!job.contender,stopped=stopped,seq=s.FirstSeen(group.Key)
            });
        }
        // Paused units whose work expired stay listed so Play and End are always reachable.
        foreach(var p in s.scoped.parked){
            if((p.ended&&!includeEnded)||rows.Any(r=>r.key==p.key))continue;
            rows.Add(new SessionRow{source=Sources.Get(p.source),client=p.client,surface=Surface(p.route),route=p.route,key=p.key,
                activity="Paused",lastActivity=String.IsNullOrEmpty(p.last)?"Paused":Capital(p.last),chrome=p.route=="Chrome",stopped=true,seq=long.MaxValue/2+p.seq});
        }
        rows=rows.OrderBy(r=>r.seq).ThenBy(r=>r.client,StringComparer.Ordinal).ToList();
        foreach(var same in rows.GroupBy(r=>r.source)){
            int n=0;bool many=same.Count()>1;
            foreach(var row in same)row.label=many?row.source.name+" "+(++n):row.source.name;
        }
        return rows;
    }
    internal static string Since(string utc){
        DateTimeOffset at;
        return DateTimeOffset.TryParse(utc,System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind,out at)?" since "+at.ToLocalTime().ToString("MMM d HH:mm"):"";
    }
    // Keep the roster's arrival order independent from Settings and the tray.
    internal static List<SessionRow> ActivityRows(ControlState state){
        var rows=Rows(state,true).GroupBy(r=>r.key).Select(g=>g.OrderByDescending(r=>r.active).First()).OrderByDescending(r=>r.stopped).ToList();
        foreach(var row in rows){
            var held=state.scoped.parked.FirstOrDefault(p=>p.key==row.key);
            var origin=held==null?state.scoped.global:held.origin;
            if(row.stopped){
                row.since=origin==null?"":Since(origin.utc);
                row.cause=(held!=null&&held.ended?"Session ended · ":"")+
                    (origin==null?"Time and cause unknown":origin.app+" · "+origin.control);
            }else{
                string utc;
                if(state.runningSince.TryGetValue(row.client,out utc))row.since=Since(utc);
            }
        }
        return rows;
    }
    internal static string PauseSummary(ControlState state,List<SessionRow> rows){
        if(!state.valid)return "Control locked · Check storage";
        if(state.hold!=""){
            var origin=state.scoped.global;
            return origin==null?"Everyone paused · Cause unknown":"Everyone paused · "+origin.control+Since(origin.utc);
        }
        int count=rows.Count(r=>r.stopped);
        if(count==0&&state.scoped.all)return "New arrivals paused";
        return (count==0?"Pause active":count+" paused")+(state.scoped.all?" · New arrivals paused":"");
    }
    static readonly HashSet<string> Observing=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        "Reading page","Reading screen","Finding windows","Reading window","Checking display","Checking desktop","Waiting","Opening page","get browser state","list pages","take snapshot","list apps"};
    // Agents in arrival order. A T3 thread groups its Chrome and Windows routes.
    internal static List<AgentRow> Agents(ControlState s,IEnumerable<Review> reviews=null){
        var agents=new List<AgentRow>();
        foreach(var row in Rows(s)){
            string thread=null;
            if(row.key!=null&&ControlState.Unit(row.key))thread=row.key.Split('|')[0];
            string id=thread!=null?row.source.id+":"+thread:"client:"+row.client;
            var agent=agents.FirstOrDefault(a=>(a.thread!=null?a.source.id+":"+a.thread:"client:"+a.routes[0].client)==id);
            if(agent==null){
                var meta=thread!=null&&row.source==Sources.T3?s.Meta(thread):null;
                agent=new AgentRow{source=row.source,thread=thread,seq=row.seq,title=meta!=null&&meta.title!=""?meta.title:row.title??"",environment=meta!=null?meta.environment:"",question=meta!=null&&meta.question};
                agents.Add(agent);
            }
            if(String.IsNullOrEmpty(agent.title)&&!String.IsNullOrEmpty(row.title))agent.title=row.title;
            if(!String.IsNullOrEmpty(row.colorKey))agent.colorKey=row.colorKey;
            if(row.completed)agent.expression="done";
            if(row.activitySeq<0)agent.expression="reconnecting";
            agent.activitySeq=Math.Max(agent.activitySeq,Math.Abs(row.activitySeq));
            agent.seq=Math.Min(agent.seq,row.seq);
            agent.routes.Add(new RouteRow{client=row.client,route=row.route,surface=row.surface,activity=row.activity,lastActivity=row.lastActivity,key=row.key,pointer=row.pointer,waiting=row.waiting,
                active=row.active,stopped=row.stopped,seq=row.seq,acting=row.active&&!Observing.Contains(row.activity.Split('·')[0].TrimEnd())});
        }
        if(reviews!=null)foreach(var review in reviews.OrderBy(x=>x.granted)){
            var match=agents.FirstOrDefault(a=>a.Key==review.modeKey&&a.source.id==review.modeIntegration);
            if(match!=null&&match.reviewId==null)match.reviewId=review.id;
        }
        foreach(var a in agents){
            var policy=s.DisplayPolicy(a.Key,a.source.id);
            a.mode=policy.mode;a.modeSource=policy.source;
            a.routes.Sort((x,y)=>String.CompareOrdinal(x.surface,y.surface));
            a.pointer=a.routes.Any(r=>r.pointer&&!r.stopped);
            a.review=!a.AllStopped&&(a.reviewId!=null&&reviews.Any(r=>r.id==a.reviewId&&!r.granted)||s.pending!=""&&a.routes.Any(r=>s.deciding.StartsWith(r.client+".",StringComparison.Ordinal))||a.question);
            if(a.AllStopped||a.review||a.routes.Any(r=>r.active))a.expression=null;
            a.state=a.AllStopped?"Stopped":a.review?"Review":a.routes.Any(r=>r.acting&&!r.stopped)?"Acting":a.routes.Any(r=>r.active&&!r.stopped)?"Reading":"Waiting";
            var live=a.routes.FirstOrDefault(r=>r.pointer&&!r.stopped)??a.routes.FirstOrDefault(r=>r.active&&!r.stopped)??a.routes.FirstOrDefault(r=>!r.stopped)??a.routes[0];
            a.was=a.routes.Select(r=>r.lastActivity).FirstOrDefault(x=>!String.IsNullOrEmpty(x)&&x!="Paused"&&x!="Stopped")??"Paused";
            a.detail=a.expression=="done"?"Completed":a.expression=="reconnecting"?"Needs a fresh observation":a.review&&a.question?"Asked you a question":a.review?"Needs your approval":a.AllStopped?a.was:live.activity;
        }
        agents=agents.OrderBy(a=>a.seq).ToList();
        foreach(var same in agents.GroupBy(a=>a.source)){
            int n=0;bool many=same.Count()>1;
            foreach(var a in same)a.label=many?a.source.name+" "+(++n):a.source.name;
        }
        foreach(var a in agents){
            string choice;
            if(s.settings.sessionColors.TryGetValue(a.Key,out choice)&&Crew.Palette.Contains(choice)){
                var shared=a.ColorPreference;
                a.sessionColor=new Crew.Preference{label=shared.label,agent=shared.agent,path=shared.path,chosen=choice,auto=shared.auto};
            }
        }
        Crew.Assign(agents,s.settings.randomize);
        return agents;
    }
    static int Rank(AgentRow a){return a.review||a.question||a.state=="Review"?0:a.pointer?1:a.Desktop?2:3;}
    internal static List<AgentRow> BarOrder(List<AgentRow> agents){
        return agents.OrderBy(Rank).ThenByDescending(a=>a.activitySeq).ThenBy(a=>a.Key,StringComparer.Ordinal).ToList();
    }
    internal static List<AgentRow> Visible(List<AgentRow> ordered,int limit,int offset){
        if(ordered.Count<=limit)return ordered;
        var pointer=ordered.FirstOrDefault(a=>a.pointer);
        var requests=ordered.Where(a=>!a.pointer&&Rank(a)==0).ToList();
        var ordinary=ordered.Where(a=>!a.pointer&&Rank(a)!=0).ToList();
        var result=new List<AgentRow>();
        int room=Math.Max(0,limit-(pointer==null?0:1)-(ordinary.Count==0?0:1));
        if(requests.Count>0){
            int start=requests.Count>room?(offset%requests.Count+requests.Count)%requests.Count:0;
            result.AddRange(requests.Skip(start).Concat(requests.Take(start)).Take(room));
        }
        if(pointer!=null&&result.Count<limit)result.Add(pointer);
        if(ordinary.Count>0){
            int start=(offset%ordinary.Count+ordinary.Count)%ordinary.Count;
            result.AddRange(ordinary.Skip(start).Concat(ordinary.Take(start)).Take(limit-result.Count));
        }
        return result;
    }
    internal static string Header(List<AgentRow> agents){
        return agents.Count+(agents.Count==1?" agent":" agents");
    }
    internal static string Seat(List<AgentRow> agents){
        if(agents.Count>0&&agents.All(a=>a.AllStopped))return "Everyone paused";
        var owner=agents.FirstOrDefault(a=>a.pointer);
        return owner!=null?owner.label+" has the mouse":"Mouse free";
    }
    internal static string Summary(List<SessionRow> rows){
        if(rows.Count==0)return "Ready";
        var owner=rows.FirstOrDefault(r=>r.pointer);
        string count=rows.Count==1?"1 session":rows.Count+" sessions";
        return count+
            (owner!=null?" · "+owner.label+" has the mouse":"");
    }
}
