// Off-screen rendering and hit tests for the real controller. All records
// and session data are confined to the disposable checks directory.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class ControlDesk {
    // Opt-in on an interactive test desktop. Only the disposable desk's own forms.
    static void CheckSettings(ControlDesk desk){
        using(var cover=new Form()){
            var f=desk.panel;
            desk.Open();
            foreach(string scenario in new[]{"off-screen","minimized","hidden","behind","repeat"}){
                if(scenario=="off-screen")f.Location=new Point(-30000,-30000);
                if(scenario=="minimized")f.WindowState=FormWindowState.Minimized;
                if(scenario=="hidden")f.Hide();
                if(scenario=="behind"){cover.Show();cover.Activate();}
                desk.icon.ContextMenuStrip.Items[0].PerformClick();
                Application.DoEvents();
                var area=Screen.FromPoint(Cursor.Position).WorkingArea;
                if(!f.Visible||f.WindowState!=FormWindowState.Normal||!area.Contains(f.Bounds)||
                    (GetForegroundWindow()!=f.Handle&&!f.TopMost))
                    throw new Exception("Settings failed to restore: "+scenario+" "+f.Bounds+" visible="+f.Visible+" state="+f.WindowState+
                        " topmost="+f.TopMost+" active="+(Form.ActiveForm==f)+" foreground="+(GetForegroundWindow()==f.Handle));
            }
            var wait=System.Diagnostics.Stopwatch.StartNew();
            while(f.TopMost&&wait.ElapsedMilliseconds<2500){Application.DoEvents();System.Threading.Thread.Sleep(10);}
            if(f.TopMost)throw new Exception("Settings stayed pinned");
            f.Hide();
        }
    }
    internal static void RenderSettings(string directory,float scale,List<AgentRow> agents,string subject){
        using(var desk=new ControlDesk("",true)){
            if(scale==1&&Environment.GetEnvironmentVariable("KEEBZY_TEST_SETTINGS")=="1")CheckSettings(desk);
            var sample=new ControlRequest{op="enter",client="sample",id="one",action="list_windows",observe=true,route="Cua"};
            if(desk.state.Handle(sample,Sources.LocalTest)!="ok")throw new Exception("sample");
            sample.client="other";sample.id="two";sample.route="Chrome";sample.action="list_pages";
            if(desk.state.Handle(sample,Sources.LocalTest)!="ok")throw new Exception("second sample");
            desk.state.StopSession("sample","Cua");
            var rows=DeskProjection.ActivityRows(desk.state);
            desk.summary.Text=DeskProjection.PauseSummary(desk.state,rows);
            desk.DisplayActivity(rows);
            desk.permissions.Items.Add("Allow     ·     https://projects.example");
            desk.permissions.Items.Add("Block     ·     https://other.example");
            var menu=desk.icon.ContextMenuStrip;
            desk.UpdateTray(menu);desk.UpdateTray(menu);
            if(menu.Items.Count!=TrayCommands+3||!menu.Items[TrayCommands+1].Text.Contains("Windows · Paused since")||
                !menu.Items[TrayCommands+2].Text.Contains("Chrome · Running since")||
                menu.Items.Cast<ToolStripItem>().Any(i=>i.Text=="Resume all"))throw new Exception("mixed tray");
            if(!desk.work.Controls.OfType<DeskButton>().Any(b=>b.Text=="Resume"&&b.AccessibleName.Contains("Windows")))
                throw new Exception("missing row resume");
            menu.Font=DeskStyle.UiFont(9.25f*scale,FontStyle.Regular,GraphicsUnit.Point);
            foreach(ToolStripItem item in menu.Items)item.Height=(int)(item.Height*scale);
            DeskMenuRenderer.Fit(menu);
            ManagedRenders.Menu(menu,directory,scale);
            // Off-screen DrawToBitmap also paints hidden children. Check the
            // real visibility on the interactive fixture before omitting it.
            if(scale==1&&Environment.GetEnvironmentVariable("KEEBZY_TEST_SETTINGS")=="1"){
                desk.Open();
                if(desk.resumeEveryone.Visible)throw new Exception("Blanket resume for scoped pause");
                desk.panel.Hide();
            }
            desk.panel.Controls.Remove(desk.resumeEveryone);
            ManagedRenders.Capture(desk.panel,directory,"settings",scale);
            desk.panel.Controls.Add(desk.resumeEveryone);
            desk.state.Resume();
            // Exercise real close and restore handlers against a disposable desk.
            var test=new ControlRequest{op="enter",client="demo",id="test",action="list_windows",observe=true,route="Cua"};
            if(desk.state.Handle(test,Sources.LocalTest)!="ok")throw new Exception("fixture setup failed");
            desk.contextOpen=true;desk.flow.Restore();
            using(var image=DeskStyle.Context(scale,false,1,true,"",desk.context.hits)){
                desk.menuFocus="stop";desk.MenuKey(40);
                if(desk.menuFocus!="dismiss")throw new Exception("menu keyboard focus");
                desk.MenuKey(13);
                if(!desk.state.ConfirmedStop()||!desk.flow.hidden||!desk.flow.closedHold)throw new Exception("unverified stop and close");
                desk.Restore();
                if(desk.flow.hidden||!desk.state.ConfirmedStop())throw new Exception("tray restore released stop");
            }
            desk.state.Resume();
        }
    }
}

static class ManagedRenders {
    static void Require(bool yes,string reason){if(!yes)throw new Exception(reason);}
    static void Save(Bitmap image,string root,string name,float scale){
        using(image)image.Save(Path.Combine(root,name+"-"+(int)(scale*100)+".png"),ImageFormat.Png);
    }
    internal static void Menu(ContextMenuStrip menu,string root,float scale){
        var bitmap=new Bitmap(menu.Width,menu.Height);
        using(var g=Graphics.FromImage(bitmap)){
            menu.Renderer.DrawToolStripBackground(new ToolStripRenderEventArgs(g,menu));
            int y=menu.Padding.Top;
            foreach(ToolStripItem item in menu.Items){
                using(var row=new Bitmap(bitmap.Width-menu.Padding.Horizontal,Math.Max(item.Height,1))){
                    using(var line=Graphics.FromImage(row)){
                        line.DrawImageUnscaled(bitmap,-menu.Padding.Left,-y);
                        if(item is ToolStripSeparator)menu.Renderer.DrawSeparator(new ToolStripSeparatorRenderEventArgs(line,(ToolStripSeparator)item,false));
                        else menu.Renderer.DrawItemText(new ToolStripItemTextRenderEventArgs(line,item,item.Text,new Rectangle(Point.Empty,item.Size),Color.White,menu.Font,TextFormatFlags.Default));
                    }
                    g.DrawImageUnscaled(row,menu.Padding.Left,y);
                }
                y+=item.Height+item.Margin.Vertical;
            }
            menu.Renderer.DrawToolStripBorder(new ToolStripRenderEventArgs(g,menu));
        }
        Save(bitmap,root,"tray",scale);
    }
    static void FontsAt(Control parent,float scale){
        foreach(Control child in parent.Controls){
            child.Font=DeskStyle.UiFont(child.Font.Size*scale,child.Font.Style,child.Font.Unit);
            FontsAt(child,scale);
        }
    }
    static void Children(Graphics g,Control parent){
        foreach(Control child in parent.Controls.Cast<Control>().Reverse()){
            var handle=child.Handle;
            using(var bmp=new Bitmap(child.Width,child.Height)){
                child.DrawToBitmap(bmp,new Rectangle(Point.Empty,child.Size));
                using(var cg=Graphics.FromImage(bmp))Children(cg,child);
                g.DrawImageUnscaled(bmp,child.Left,child.Top);
            }
        }
    }
    internal static void Capture(Form panel,string root,string name,float scale){
        panel.AutoScaleMode=AutoScaleMode.None;
        panel.FormBorderStyle=FormBorderStyle.None;
        panel.Scale(new SizeF(scale,scale));FontsAt(panel,scale);
        foreach(Control child in panel.Controls){var h=child.Handle;}
        var image=new Bitmap(panel.Width,Math.Max(panel.Height,panel.Controls.Cast<Control>().Max(c=>c.Bottom)+(int)(24*scale)));
        using(var g=Graphics.FromImage(image)){g.Clear(panel.BackColor);Children(g,panel);}
        Save(image,root,name,scale);
    }
    static Bitmap Bar(List<AgentRow> rows,float scale,BarView v,string required){
        var bitmap=DeskStyle.Bar(rows,scale,v);

        Require(v.hits.Any(h=>h.action==required),"missing "+required);
        Require(!v.hits.Any(h=>h.action==(required=="resume"?"stop":"resume")),"conflicting Stop/Resume");
        foreach(var h in v.hits)Require(v.pillRect.Contains(h.area),"control out of capsule");
        return bitmap;
    }
    [STAThread] static int Main(string[] args){
        try{
            string root=args[0];
            var labels=new[]{"Claude","Codex","Orca"};
            var agents=new List<AgentRow>();
            for(int i=0;i<3;i++){
                var source=new Source(labels[i].ToLowerInvariant(),labels[i],labels[i],Color.White){
                    browserImage=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"keebzy.exe"),open=new OpenTarget{kind="thread"}};
                var a=new AgentRow{source=source,label=source.name,title=new[]{"Reconcile December invoices","Polish the launch brief","Compare shipping estimates"}[i],detail=new[]{"Filling · New project","Editing · Solstice budget.xlsx","Reading · Schedule"}[i],state=i==2?"Reading":"Acting"};
                a.was=a.detail;
                a.routes.Add(new RouteRow{client="sample"+i,active=true,activity=a.detail,route=i==1?"Cua":"Chrome",surface=i==1?"Windows":"Chrome"});
                agents.Add(a);
                Require(Crew.Choose(a.ColorPreference,new[]{"yellow","green","cyan"}[i]),"set color");
                Require(a.ColorPreference.Color==Crew.Get(source).Color,"cursor color");
            }
            Require(Presence.wordmark!=null&&Presence.robot!=null,"missing artwork");
            using(var f=DeskStyle.UiFont(12))Require(f.Name.StartsWith("Inter"),"missing Inter");
            string destination="https://"+String.Join(".",Enumerable.Repeat("long-subdomain-for-approval-visibility",5))+".example.org:8443";
            foreach(float s in new[]{1f,1.25f,1.5f,2f}){
                foreach(var a in agents)a.routes[0].stopped=false;
                var single=agents.Take(1).ToList();
                using(var sample=Bar(single,s,new BarView{reduced=true},"stop")){
                    foreach(var area in new[]{new Rectangle(-1680,-220,1680,1000),new Rectangle(0,0,1280,720),new Rectangle(1920,120,960,820)})
                    foreach(bool below in new[]{true,false})foreach(int lift in new[]{0,6}){
                        var box=new Rectangle(ControlDesk.CapsuleAt(area,sample.Size,s,below,lift),sample.Size);
                        Require(area.Contains(box)&&Math.Abs((area.Left+area.Right)-(box.Left+box.Right))<=1,"work area edge");
                    }
                    Save((Bitmap)sample.Clone(),root,"single",s);
                }
                var menuHits=new List<RosterHit>();
                Save(DeskStyle.Context(s,false,3,true,"",menuHits),root,"menu",s);
                Require(menuHits.Count==5&&menuHits.Last().choice=="Stop all & close","live context");
                Save(DeskStyle.Context(s,true,3,false,"dismiss",menuHits),root,"menu-held",s);
                Require(menuHits.Count==4&&menuHits.Last().choice=="Close overlay","held context");
                foreach(var caption in new[]{"All done","Check result","Interrupted","Failed","Session idle"}){
                    var done=new BarView{terminal=caption};
                    Save(DeskStyle.Bar(new List<AgentRow>(),s,done),root,caption.Replace(" ","-").ToLowerInvariant(),s);
                    Require(done.hits.Count==0,"terminal hit area");
                }
                var original=single[0].title;
                single[0].title="Reconcile the December vendor invoices and review outstanding purchase orders with the finance department";
                Save(Bar(single,s,new BarView{reduced=true},"stop"),root,"long-title",s);
                Save(Roster.Draw(new RosterView{agents=single,expandedKey=single[0].Key},s,menuHits),root,"long-detail",s);
                Presence.cursorTask=single[0].title;
                Save(Presence.Companion(s,0.26f,single[0].source,true,false),root,"cursor-task",s);
                Save(Presence.Companion(s,-1,agents[0].source,false,true,0,true),root,"cursor-edge",s);
                Presence.cursorTask="";
                single[0].title="";
                Save(Bar(single,s,new BarView{reduced=true},"stop"),root,"fallback",s);
                single[0].title=original;
                Save(Bar(agents,s,new BarView{expanded=true,below=true},"stop"),root,"working",s);
                Save(Bar(new List<AgentRow>(),s,new BarView{allHeld=true,below=true},"resume"),root,"empty",s);
                var many=new List<AgentRow>();
                for(int index=1;index<=100;index++){
                    var sample=agents[index%3];
                    var agent=new AgentRow{source=sample.source,state="Acting",label=sample.label+" "+index,detail=sample.detail,
                        pointer=index==79,review=index<=10,reviewId=index<=10?"pending"+index:null,activitySeq=index};
                    agent.routes.Add(new RouteRow{client="fixture-"+index,route=index==79?"Cua":"Chrome",surface=index==79?"Windows":"Chrome",active=true,activity=sample.detail});
                    many.Add(agent);
                }
                Crew.Assign(many,true);
                Require(many.Select(a=>a.Ink.ToArgb()).Distinct().Count()==100,"100 distinct colors with competing custom choices");
                var ordered=DeskProjection.BarOrder(many);
                Require(ordered.Take(10).All(a=>a.review)&&ordered[10].pointer,"review and pointer order");
                var keys=new HashSet<string>();
                for(int offset=0;offset<100;offset++){
                    var visible=DeskProjection.Visible(ordered,7,offset);
                    Require(visible.Count==7&&visible.Any(a=>a.pointer)&&visible.Count(a=>a.review)>=5,"pinned priority");
                    foreach(var a in visible)keys.Add(a.Key);
                }
                Require(keys.Count==100,"manual browse reachability");
                foreach(int number in new[]{0,1,4,7,10,50,100}){
                    var set=many.Take(number).ToList();
                    var summary=new BarView{pending=Math.Min(10,number),reduced=true};
                    Save(Bar(DeskProjection.BarOrder(set),s,summary,number==0?"dismiss":"stop"),root,"drift-"+number,s);
                    Require(summary.hits.Count(h=>h.action.StartsWith("agent:"))==Math.Min(number,7),"visible cap");
                    Require(number<2||summary.hits.Any(h=>h.action=="reviews"),"bulk review");
                }
                Save(Bar(ordered,s,new BarView{pending=10,capacity=3},"stop"),root,"narrow",s);
                Save(Bar(ordered,s,new BarView{pending=10,fan=1,ms=3400},"stop"),root,"fan",s);
                var dense=new RosterView{agents=ordered,expandedKey=many[78].Key,pulse=.8f};
                Roster.Reveal(dense,dense.expandedKey);
                var expandedHits=new List<RosterHit>();
                Save(Roster.Draw(dense,s,expandedHits),root,"pointer79",s);
                Require(expandedHits.Count(h=>h.action=="mode"&&h.key==many[78].Key)==4,"mode buttons revealed");
                var v=new RosterView{agents=agents,picker=agents[0].Key};
                var hits=new List<RosterHit>();
                Save(Roster.Draw(v,s,hits),root,"palette",s);
                Require(hits.Count(h=>h.action=="color")==9&&hits.Count(h=>h.action=="pause")==3,"picker or pause missing");
                Save(Presence.Companion(s,0.26f,agents[0].source,true,false),root,"cursor",s);
                var queue=new ReviewQueue(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"mock"));
                var sampleReviews=Enumerable.Range(1,10).Select(n=>new Review{id=n.ToString("x32"),modeIntegration="Agent "+n,origin="https://profile.example",
                    destination="https://profile.example",profile="Alex Morgan",action="Delete 38 skills?",collection="Skills",item="Python",remaining=38,
                    items=Enumerable.Range(1,38).Select(i=>i==1?"Python":"Synthetic skill "+i).ToArray()}).ToList();
                queue.Local=()=>sampleReviews;
                queue.Refresh();queue.Open();
                foreach(var kind in new[]{"approval","batch","list","progress","destination"}){
                    if(kind=="destination"){sampleReviews[0].destination=destination;sampleReviews[0].completed=0;sampleReviews[0].remaining=38;}
                    sampleReviews[0].granted=kind=="progress";
                    if(sampleReviews[0].granted){sampleReviews[0].completed=19;sampleReviews[0].remaining=19;}
                    int cardH=kind=="approval"||kind=="progress"?360:444;
                    var image=new Bitmap((int)(376*s),(int)(cardH*s));
                    using(var g=Graphics.FromImage(image)){
                        g.ScaleTransform(s,s);
                        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        queue.Draw(g,kind=="batch"?null:sampleReviews[0].id,cardH,0,kind=="list");
                        Require(queue.Hits.Any(h=>h.Value.StartsWith(kind=="progress"?"revoke:":kind=="batch"?"batch":"all:")),"review action");
                        Require(kind!="list"||queue.MaxScroll>0,"long list scroll");
                    }
                    Save(image,root,kind,s);
                }
                ControlDesk.RenderSettings(root,s,agents,destination);
                agents[0].routes[0].stopped=agents[1].routes[0].stopped=true;
                Save(Bar(agents,s,new BarView{allHeld=false},"stop"),root,"mixed",s);
                string head;
                Require(DeskStyle.Summary(agents,false,out head)=="2 paused"&&head=="1 working","mixed count");
                v.picker="";v.expandedKey=agents[0].Key;
                Save(Roster.Draw(v,s,hits),root,"routes",s);
                foreach(string action in new[]{"open","end","pause","resume"})Require(hits.Any(h=>h.action==action),"missing "+action);
                agents[2].routes[0].stopped=true;
                Save(Bar(agents,s,new BarView{allHeld=true},"resume"),root,"stopped",s);
            }
            Require(Crew.Choose(agents[0].ColorPreference,null)&&agents[0].ColorPreference.chosen==null,"Auto reset");
            Console.WriteLine("Managed renders passed at 100%, 125%, 150%, 200%.");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e);return 1;}
    }
}
