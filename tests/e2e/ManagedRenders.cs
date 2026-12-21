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
    internal static void RenderSettings(string directory,float scale,List<AgentRow> agents,string subject){
        using(var desk=new ControlDesk("",true)){
            desk.summary.Text="3 agents · 3 working";
            desk.work.Display(agents.Take(2).Select(a=>new SessionRow{label=a.label,source=a.source,surface=a.routes[0].surface,activity=a.detail}).ToList(),new string[0],true);
            desk.permissions.Items.Add("Allow     ·     https://projects.example");
            desk.permissions.Items.Add("Block     ·     https://other.example");
            var menu=desk.icon.ContextMenuStrip;
            menu.Items[1].Text="Show activity · 3 agents";
            menu.Font=DeskStyle.UiFont(9.25f*scale,FontStyle.Regular,GraphicsUnit.Point);
            foreach(ToolStripItem item in menu.Items)item.Height=(int)(item.Height*scale);
            DeskMenuRenderer.Fit(menu);
            ManagedRenders.Menu(menu,directory,scale);
            ManagedRenders.Capture(desk.panel,directory,"settings",scale);
            using(var dialog=Window("Keebzy",574,264)){
                DecisionLayout(dialog,subject,"Access","Opening page",_=>{},"Claude");
                ManagedRenders.Capture(dialog,directory,"dialog",scale);
            }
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
        DeskStyle.CrewInto(bitmap,scale,rows,0,true);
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
                var a=new AgentRow{source=source,label=source.name,detail=new[]{"Filling · New project","Editing · Solstice budget.xlsx","Reading · Schedule"}[i],state=i==2?"Reading":"Acting"};
                a.was=a.detail;
                a.routes.Add(new RouteRow{client="sample"+i,active=true,activity=a.detail,surface=i==1?"Windows":"Chrome"});
                agents.Add(a);
                Require(Crew.Choose(a.ColorPreference,new[]{"yellow","green","cyan"}[i]),"set color");
                Require(a.ColorPreference.Color==Crew.Get(source).Color,"cursor color");
            }
            Require(Presence.wordmark!=null&&Presence.robot!=null,"missing artwork");
            using(var f=DeskStyle.UiFont(12))Require(f.Name.StartsWith("Inter"),"missing Inter");
            string destination="https://"+String.Join(".",Enumerable.Repeat("long-subdomain-for-approval-visibility",5))+".example.org:8443";
            foreach(float s in new[]{1f,1.25f,1.5f,2f}){
                foreach(var a in agents)a.routes[0].stopped=false;
                Save(Bar(agents,s,new BarView{expanded=true,below=true},"stop"),root,"working",s);
                Save(Bar(new List<AgentRow>(),s,new BarView{allHeld=true,below=true},"resume"),root,"empty",s);
                var many=Enumerable.Repeat(agents[0],32).ToList();
                Save(Bar(many,s,new BarView{below=true},"stop"),root,"busy",s);
                var v=new RosterView{agents=agents,picker=agents[0].Key};
                var hits=new List<RosterHit>();
                Save(Roster.Draw(v,s,hits),root,"palette",s);
                Require(hits.Count(h=>h.action=="color")==9&&hits.Count(h=>h.action=="pause")==3,"picker or pause missing");
                Save(Presence.Companion(s,0.26f,agents[0].source,true,false),root,"cursor",s);
                var state=new ControlState(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"fixture"));
                state.pendingSource=agents[0].source;
                var first=ControlDesk.Requester(state,new List<AgentRow>());
                Require(first!=null&&first.label=="Claude","first request identity");
                var ask=new BarView{askSubject=destination,askRisk="Access",askAction="Opening page",askAgent=first};
                Save(Bar(agents,s,ask,"stop"),root,"approval",s);
                Require(ask.hits.Any(h=>h.action=="remember"),"no persistent access option");
                ask.askRisk="Payment";
                using(Bar(agents,s,ask,"stop"))Require(!ask.hits.Any(h=>h.action=="remember"),"sensitive grant");
                ControlDesk.RenderSettings(root,s,agents,destination);
                agents[0].routes[0].stopped=agents[1].routes[0].stopped=true;
                Save(Bar(agents,s,new BarView{allHeld=true},"stop"),root,"mixed",s);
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
