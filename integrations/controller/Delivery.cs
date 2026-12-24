// Owner-side actions that leave the desk: a fixed resume message to a T3 thread, and opening
// a source's thread, page or app. One click is one attempt. Nothing here retries, and nothing
// here ever grants or restores control: the desk clears the stop before any delivery.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

// Resume is the owner's alone. Call only while handling the mouse or keyboard message.
internal static class OwnerInput {
    [StructLayout(LayoutKind.Sequential)] struct Source {public int device,origin;}
    [DllImport("user32.dll")] static extern bool GetCurrentInputMessageSource(out Source source);
    // True while automation may be injecting input here: a Keebzy agent holds the physical
    // seat or a peer such as Muse for Windows is driving the PC.
    internal static Func<bool> Automated;
    // Hardware input or real remote desktop/KVM mouse/keyboard input (Mouse Without Borders,
    // Sunshine/Moonlight). Synthetic SendMessage/PerformClick/UIA invoke (IMO_UNAVAILABLE)
    // and system/out-of-message calls are refused. Injected input looks the same whether a
    // KVM or an agent sent it, so it counts only while no automation is driving the PC.
    internal static bool Hardware(){
        Source s;
        if(!GetCurrentInputMessageSource(out s))return false;
        if(s.origin==1)return true;
        return (Environment.GetEnvironmentVariable("KEEBZY_ALLOW_KVM")??(Sources.AllowKvm?"1":"0"))=="1"&&s.origin==2&&(s.device==1||s.device==2||s.device==4||s.device==8||s.device==16)&&!Busy();
    }
    static bool Busy(){var a=Automated;try{return a!=null&&a();}catch{return true;}}
    internal static bool Owner(){return Hardware();}
}
internal static class Delivery {
    internal static string Root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"desk");
    static readonly object auditLock=new object();
    // One line per attempt. No message text, page text or credentials.
    internal static void Audit(string kind,Source source,string thread,string route,string outcome){
        try{
            lock(auditLock){
                Directory.CreateDirectory(Root);
                string path=Path.Combine(Root,"resume-audit.jsonl");
                if(File.Exists(path)&&new FileInfo(path).Length>262144){
                    string old=path+".1";if(File.Exists(old))File.Delete(old);File.Move(path,old);
                }
                var line=new JavaScriptSerializer().Serialize(new{at=DateTime.UtcNow.ToString("o"),kind,source=source==null?"":source.id,thread=thread??"",route=route??"",outcome});
                File.AppendAllText(path,line+"\n",new UTF8Encoding(false));
            }
        }catch{}
    }
    static bool ValidThread(string thread){
        return !String.IsNullOrEmpty(thread)&&String.Equals(ModePolicy.ThreadKey(thread),thread,StringComparison.OrdinalIgnoreCase);
    }
    static string Cli(Channel channel){
        string cli=Sources.Expand(channel.cli);
        return Path.IsPathRooted(cli)&&cli.IndexOfAny(new[]{'&','|','!','%','^','<','>','"'})<0&&File.Exists(cli)?cli:"";
    }
    // Runs the channel CLI through cmd with fixed, validated arguments. stdin carries the message.
    static bool Run(string cli,string thread,string args,string input,int timeout,out string output){
        output="";
        if(!ValidThread(thread))return false;
        var info=new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec")??"cmd.exe","/d /s /c \"\""+cli+"\" "+args+"\""){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=Path.GetDirectoryName(cli)};
        info.EnvironmentVariables["KEEBZY_T3_THREAD"]=thread;
        using(var p=Process.Start(info)){
            var text=new StringBuilder();var done=new ManualResetEvent(false);
            p.OutputDataReceived+=(o,e)=>{if(e.Data==null)done.Set();else if(text.Length<262144)text.AppendLine(e.Data);};
            p.ErrorDataReceived+=(o,e)=>{};
            p.BeginOutputReadLine();p.BeginErrorReadLine();
            try{
                if(input!=null){var w=new StreamWriter(p.StandardInput.BaseStream,new UTF8Encoding(false));w.Write(input);w.Flush();}
                p.StandardInput.Close();
            }catch{}
            if(!p.WaitForExit(timeout)){
                try{Process.Start(new ProcessStartInfo("taskkill.exe","/pid "+p.Id+" /t /f"){UseShellExecute=false,CreateNoWindow=true}).WaitForExit(3000);}catch{}
                return false;
            }
            done.WaitOne(1000);output=text.ToString();
            return p.ExitCode==0;
        }
    }
    sealed class Show {public bool ok,humanApproval;public int pending;public string link="",environment="",title="",turn;}
    // A full-access host can answer external forms automatically. Only opt in
    // when the enrolled CLI confirms a supervised, active Codex turn.
    internal static bool HumanApproval(System.Collections.Generic.Dictionary<string,object> thread){
        object provider,mode,status,archived;
        return thread.TryGetValue("providerInstanceId",out provider)&&provider as string=="codex"&&
            thread.TryGetValue("runtimeMode",out mode)&&mode as string=="approval-required"&&
            thread.TryGetValue("status",out status)&&status as string=="running"&&
            thread.TryGetValue("archived",out archived)&&archived is bool&&!(bool)archived;
    }
    internal static string ApprovalTurn(Source source,int pid,string thread){
        try{
            Channel channel;
            if(!ValidThread(thread)||!Sources.OwnerHost(source,pid)||!Sources.Channels.TryGetValue(Sources.T3.channel,out channel))return null;
            string cli=Cli(channel);
            if(cli=="")return null;
            var info=Status(channel,cli,thread);
            return info.ok&&info.humanApproval?info.turn:null;
        }catch{return null;}
    }
    internal static ThreadMeta ReadTask(string thread){
        Channel channel;
        if(!ValidThread(thread)||Sources.T3==null||Sources.T3==Sources.Unknown||!Sources.Channels.TryGetValue(Sources.T3.channel,out channel))return null;
        string cli=Cli(channel);
        if(cli=="")return null;
        var info=Status(channel,cli,thread);
        return info.ok?new ThreadMeta{title=info.title,environment=info.environment,question=info.pending>0,turn=info.turn}:null;
    }
    static Show Status(Channel channel,string cli,string thread){
        string output;var s=new Show();
        if(!Run(cli,thread,"thread show \"%KEEBZY_T3_THREAD%\" --messages 0 --json",null,6000,out output))return s;
        try{
            var doc=new JavaScriptSerializer{MaxJsonLength=262144}.DeserializeObject(output) as System.Collections.Generic.Dictionary<string,object>;
            var t=doc!=null&&doc.ContainsKey("thread")?doc["thread"] as System.Collections.Generic.Dictionary<string,object>:null;
            if(t==null||!(t["threadId"] as string??"").Equals(thread,StringComparison.OrdinalIgnoreCase))return s;
            object pending;s.pending=t.TryGetValue("pendingRequestCount",out pending)&&pending is int?(int)pending:0;
            object link;s.link=t.TryGetValue("link",out link)?link as string??"":"";
            object title,turn;
            if(t.TryGetValue("title",out title))s.title=ControlState.TaskTitle(title as string);
            if(t.TryGetValue("activeRunId",out turn)&&turn is string&&((string)turn).Length>0&&((string)turn).Length<=512)s.turn=(string)turn;
            s.environment=EnvironmentOf(channel,s.link,thread);
            s.humanApproval=HumanApproval(t);
            s.ok=true;
        }catch{}
        return s;
    }
    // Reads {environment} back out of the thread's own web link, using the channel's pattern.
    internal static string EnvironmentOf(Channel channel,string link,string thread){
        if(String.IsNullOrEmpty(channel.linkFrom)||String.IsNullOrEmpty(link))return "";
        string pattern="^"+Regex.Escape(channel.linkFrom).Replace(@"\{environment}","(?<e>[A-Za-z0-9_-]{1,64})").Replace(@"\{thread}",Regex.Escape(Uri.EscapeDataString(thread)))+"$";
        var m=Regex.Match(link,pattern,RegexOptions.IgnoreCase);
        return m.Success?m.Groups["e"].Value:"";
    }
    // started or queued: delivered. question: the thread waits on the owner's answer, so
    // nothing was sent. unavailable or failed: nothing is known to have arrived.
    internal static string Message(Source source,string thread,string route){
        Channel channel;
        if(source==null||source.resume!="message"||!Sources.Channels.TryGetValue(source.channel,out channel))return "unsupported";
        if(!ValidThread(thread))return "no_thread";
        string cli=Cli(channel);
        if(cli=="")return "unavailable";
        var status=Status(channel,cli,thread);
        if(!status.ok){Audit("resume",source,thread,route,"unavailable");return "unavailable";}
        if(status.pending>0){Audit("resume",source,thread,route,"question");return "question";}
        string text=source.ResumeText(ControlState.Family(route)),output;
        bool ran=Run(cli,thread,"thread send \"%KEEBZY_T3_THREAD%\" - --json",text,9000,out output);
        var m=Regex.Match(output,"\"delivery\"\\s*:\\s*\"(started|queued)\"");
        string outcome=ran&&m.Success?m.Groups[1].Value:"failed";
        Audit("resume",source,thread,route,outcome);
        return outcome;
    }
    static void Launch(string target,string args=null){
        Process.Start(new ProcessStartInfo(target){UseShellExecute=true,Arguments=args??""});
    }
    // Chrome from its registered App Paths entry, so the page opens in the owner's own profile.
    static string Chrome(){
        foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine}){
            try{
                using(var key=hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe")){
                    var path=key==null?null:key.GetValue("") as string;
                    if(!String.IsNullOrEmpty(path)&&File.Exists(path))return path;
                }
            }catch{}
        }
        return "";
    }
    // Opens what the source's tile names. Returns a short owner-facing note.
    internal static string Open(Source source,string thread,string environment){
        var open=source==null?null:source.open;
        if(open==null)return "Nothing to open";
        try{
            switch(open.kind){
                case "url":{
                    if(!Sources.SafeWeb(open.url))return "Blocked link";
                    string chrome=open.app=="Chrome"?Chrome():"";
                    if(chrome!="")Launch(chrome,"\""+new Uri(open.url).AbsoluteUri+"\"");else Launch(new Uri(open.url).AbsoluteUri);
                    Audit("open",source,thread,"","url");return "Opened "+source.name;
                }
                case "app":{
                    string image=Sources.Expand(open.image);
                    if(!File.Exists(image))return open.app+" isn't installed";
                    Launch(image);Audit("open",source,thread,"","app");return "Opened "+open.app;
                }
                case "protocol":
                    if(!Sources.SafeProtocol(open.url))return "Blocked link";
                    Launch(open.url);Audit("open",source,thread,"","protocol");return "Opened "+source.name;
                case "thread":{
                    Channel channel;
                    if(!ValidThread(thread)||!Sources.Channels.TryGetValue(open.channel,out channel)||String.IsNullOrEmpty(channel.link))return "No thread to open";
                    if(String.IsNullOrEmpty(environment)){
                        string cli=Cli(channel);
                        if(cli!="")environment=Status(channel,cli,thread).environment;
                    }
                    if(String.IsNullOrEmpty(environment)&&channel.link.Contains("{environment}"))return "Thread link unavailable";
                    string link=channel.link.Replace("{environment}",environment??"").Replace("{thread}",Uri.EscapeDataString(ModePolicy.ThreadKey(thread)));
                    if(!Sources.SafeProtocol(link)&&!Sources.SafeWeb(link))return "Blocked link";
                    Launch(link);Audit("open",source,thread,"","thread");return "Opened thread in "+(open.app==""?source.name:open.app);
                }
            }
        }catch{Audit("open",source,thread,"","failed");return "Couldn't open "+source.name;}
        return "Nothing to open";
    }
    // Runs off the UI thread and reports back on it. One attempt per click.
    internal static void Background(Control owner,Func<string> work,Action<string> done){
        new Thread(()=>{
            string result;
            try{result=work();}catch{result="failed";}
            try{if(owner!=null&&owner.IsHandleCreated)owner.BeginInvoke(done,result);}catch{}
        }){IsBackground=true,Name="Keebzy delivery"}.Start();
    }
    // Sends a fixed end-task message to a channel (e.g. T3 thread) when the owner presses End.
    internal static string EndMessage(Source source,string thread){
        Channel channel;
        if(source==null||source.endKind!="message"||!Sources.Channels.TryGetValue(source.endChannel,out channel))return "unsupported";
        if(!ValidThread(thread))return "no_thread";
        string cli=Cli(channel);
        if(cli=="")return "unavailable";
        var status=Status(channel,cli,thread);
        if(!status.ok)return "unavailable";
        if(status.pending>0)return "question";
        string output;
        bool ran=Run(cli,thread,"thread send \"%KEEBZY_T3_THREAD%\" - --json",source.endText,9000,out output);
        var m=Regex.Match(output,"\"delivery\"\\s*:\\s*\"(started|queued)\"");
        string outcome=ran&&m.Success?m.Groups[1].Value:"failed";
        Audit("end",source,thread,"all",outcome);
        return outcome;
    }

}
