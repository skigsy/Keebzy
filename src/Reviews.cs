using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

// A view of outstanding, single-use challenges. The worker owns authorization,
// expiry and binding to the actual target. The UI never creates a grant.
internal sealed class Review {
    public string managedClient,authorizationEpoch;
    public string id,modeKey,modeIntegration,client,origin,destination,kind,action,operation,item,collection,profile;
    public string[] items;
    public int? completed,remaining;
    public int helperPid;
    public bool granted,task;
    internal string snapshot;
    internal bool standing;
}

internal sealed class ReviewQueue {
    readonly string dir;
    readonly List<Review> frozen=new List<Review>();
    internal readonly List<Review> items=new List<Review>();
    internal Func<Review,bool> Eligible=r=>true;
    internal Func<Review,string> Label=r=>r.modeIntegration;
    internal Func<IEnumerable<Review>> Local=()=>Enumerable.Empty<Review>();
    internal Func<Review,string,bool> DecideLocal;
    internal int MaxScroll;
    readonly Dictionary<string,Review> shown=new Dictionary<string,Review>();
    readonly List<KeyValuePair<RectangleF,string>> hits=new List<KeyValuePair<RectangleF,string>>();
    internal ReviewQueue(string deskDirectory){dir=Path.Combine(deskDirectory,"reviews");}
    static readonly Regex Id=new Regex(@"\A[0-9a-f]{32}\z");
    Review Read(string file){
        try{
            string id=Path.GetFileNameWithoutExtension(file);
            if(!Id.IsMatch(id)||File.Exists(Path.Combine(dir,id+".decision")))return null;
            using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            using(var reader=new StreamReader(f)){
                if(f.Length>1024*1024)return null;
                string snapshot=reader.ReadToEnd();
                var r=new JavaScriptSerializer().Deserialize<Review>(snapshot);
                if(r==null||r.id!=id||String.IsNullOrWhiteSpace(r.modeKey)||!Eligible(r))return null;
                r.snapshot=snapshot;
                return r;
            }
        }catch{return null;}
    }
    internal bool Refresh(){
        var now=Local().ToList();
        try{
            if(Directory.Exists(dir))foreach(string file in Directory.EnumerateFiles(dir,"*.json")){
                var r=Read(file);
                if(r!=null&&now.All(x=>x.id!=r.id))now.Add(r);
            }
        }catch{}
        var order=items.Select(x=>x.id).ToList();
        now=now.OrderBy(r=>order.Contains(r.id)?order.IndexOf(r.id):Int32.MaxValue).ThenBy(r=>r.id,StringComparer.Ordinal).ToList();
        if(now.Count==items.Count&&now.Zip(items,Same).All(b=>b))return false;
        items.Clear();items.AddRange(now);
        return true;
    }
    static bool Same(Review a,Review b){return a!=null&&b!=null&&a.id==b.id&&a.snapshot==b.snapshot;}
    internal void Open(){individual=null;frozen.Clear();frozen.AddRange(items);shown.Clear();}
    Review individual;
    internal void Include(string id){individual=items.FirstOrDefault(x=>x.id==id);}
    internal string Hit(float x,float y){
        foreach(var pair in hits)if(pair.Key.Contains(x,y))return pair.Value;
        return null;
    }
    internal IEnumerable<KeyValuePair<RectangleF,string>> Hits {get{return hits;}}
    bool Choose(Review r,string choice){
        if(r.snapshot==null&&r.standing&&!r.granted&&(choice=="remember"||choice=="block"))
            return DecideLocal!=null&&Local().Contains(r)&&DecideLocal(r,choice);
        if(r.granted?choice!="revoke":choice!="once"&&choice!="deny"&&(choice!="all"||!TaskChoice(r)))return false;
        if(r.snapshot==null)return DecideLocal!=null&&Local().Contains(r)&&DecideLocal(r,choice);
        var path=Path.Combine(dir,r.id);
        if(!Same(r,Read(path+".json")))return false;
        string tmp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        try{
            File.WriteAllText(tmp,choice);
            File.Move(tmp,path+".decision");
            return true;
        }catch{return false;}
        finally{try{File.Delete(tmp);}catch{}}
    }
    internal bool Decide(string action){
        bool changed=false;
        if(action=="batch"){
            // Never use the live queue as the set of decisions. Even within
            // the frozen set skip any changed, withdrawn or granted request.
            foreach(var r in frozen)if(r.kind!="vault"&&!r.granted&&shown.ContainsKey(r.id)&&Same(r,shown[r.id]))changed|=Choose(r,"once");
        }else{
            var parts=(action??"").Split(':');
            Review r;
            if(parts.Length==2&&shown.TryGetValue(parts[1],out r))changed=Choose(r,parts[0]);
        }
        Refresh();
        return changed;
    }
    static bool Message(Review r){
        return r.kind!="desktop"&&(r.operation=="send"||
            String.IsNullOrEmpty(r.operation)&&Regex.IsMatch(r.action??"",@"^send\b",RegexOptions.IgnoreCase));
    }
    static bool TaskChoice(Review r){
        if(r.kind=="vault")return false;
        if(r.kind=="desktop")return r.task;
        // Several attachments are still one dispatch. Offer a task grant
        // only for a complete list of multiple independently reviewed actions.
        return !Message(r)&&r.items!=null&&r.items.Length>1&&(!r.remaining.HasValue||r.remaining==r.items.Length);
    }
    static readonly Color Navy=Color.FromArgb(15,22,40),Gold=Color.FromArgb(255,199,104),Soft=Color.FromArgb(177,190,214),
        Coral=Color.FromArgb(255,113,122),Paper=Color.FromArgb(245,247,255),Panel=Color.FromArgb(33,44,67);
    static void Box(Graphics g,RectangleF b,float radius,Color c){
        float d=radius*2;
        using(var p=new GraphicsPath())using(var fill=new SolidBrush(c)){
            p.AddArc(b.Left,b.Top,d,d,180,90);p.AddArc(b.Right-d,b.Top,d,d,270,90);
            p.AddArc(b.Right-d,b.Bottom-d,d,d,0,90);p.AddArc(b.Left,b.Bottom-d,d,d,90,90);p.CloseFigure();
            g.FillPath(fill,p);
        }
    }
    static float Text(Graphics g,string text,RectangleF rect,float size,bool bold,Color ink,bool middle=false){
        if(String.IsNullOrWhiteSpace(text))return 0;
        // Render untrusted page labels literally. Ignore bidirectional overrides.
        text=Regex.Replace(text,@"[\x00-\x1f\u202a-\u202e\u2066-\u2069]"," ");
        using(var font=Fonts.Ui(size,bold))using(var brush=new SolidBrush(ink))
        using(var fmt=(StringFormat)StringFormat.GenericTypographic.Clone()){
            fmt.FormatFlags&=~StringFormatFlags.NoWrap;
            if(middle){fmt.LineAlignment=fmt.Alignment=StringAlignment.Center;}
            else rect.Height=(float)Math.Ceiling(g.MeasureString(text,font,(int)rect.Width,fmt).Height)+3;
            g.DrawString(text,font,brush,rect,fmt);
            return rect.Height;
        }
    }
    void Button(Graphics g,string caption,string action,float x,float y,float w,Color bg,Color fg){
        var box=new RectangleF(x,y,w,bg==Gold?36:32);
        if(bg==Gold){
            using(var shape=new GraphicsPath()){
                float d=22;
                shape.AddArc(box.Left,box.Top,d,d,180,90);shape.AddArc(box.Right-d,box.Top,d,d,270,90);
                shape.AddArc(box.Right-d,box.Bottom-d,d,d,0,90);shape.AddArc(box.Left,box.Bottom-d,d,d,90,90);shape.CloseFigure();
                using(var fill=new LinearGradientBrush(box,Color.FromArgb(255,229,177),Color.FromArgb(247,193,104),90f))g.FillPath(fill,shape);
            }
        }else Box(g,box,11,bg);
        Text(g,caption,box,12,true,fg,true);
        hits.Add(new KeyValuePair<RectangleF,string>(box,action));
    }
    static string Join(params string[] parts){return String.Join("  \u00b7  ",parts.Where(x=>!String.IsNullOrWhiteSpace(x)).Distinct());}
    internal Func<Review,Color> Accent=r=>Color.FromArgb(73,223,179);
    static string Collection(Review r){
        bool single=r.items!=null&&r.items.Length==1;
        if(Message(r))return single?"attachment":"attachments";
        if(String.Equals(r.collection,"skills",StringComparison.OrdinalIgnoreCase))return single?"skill":"skills";
        return single?"item":"items";
    }
    static string Heading(Review r){
        string action=(r.action??r.kind??"Review request").Trim();
        if(r.items!=null&&r.items.Length>0){
            string count=r.items.Length+" "+Collection(r);
            if(Message(r))return "Send one message with "+count+"?";
            if(r.operation=="delete"||String.IsNullOrEmpty(r.operation)&&Regex.IsMatch(action,@"^delete\b",RegexOptions.IgnoreCase))
                return "Delete "+count+"?";
            if(r.operation=="archive")return "Archive "+count+"?";
            if(r.operation=="export")return "Export "+count+"?";
        }
        return action;
    }
    static float First(Graphics g,float y,string item){
        using(var font=Fonts.Ui(13,true)){
            float h=Math.Max(40,(float)Math.Ceiling(g.MeasureString(item,font,225).Height)+19);
            Box(g,new RectangleF(15,y,344,h),11,Color.FromArgb(9,15,29));
            Text(g,"First up",new RectangleF(27,y+12,78,h-12),12,false,Soft);
            using(var b=new SolidBrush(Paper))
            using(var fmt=new StringFormat{Alignment=StringAlignment.Far,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.None})
                g.DrawString(Regex.Replace(item,@"[\x00-\x1f\u202a-\u202e\u2066-\u2069]"," "),font,b,new RectangleF(110,y,235,h),fmt);
            return h;
        }
    }
    internal void Draw(Graphics g,string selectedId,float height,int scroll,bool details){
        hits.Clear();shown.Clear();
        var save=g.Save();
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Box(g,new RectangleF(0,0,376,height),22,Color.FromArgb(76,91,121));
        Box(g,new RectangleF(1,1,374,height-2),21,Navy);
        bool list=String.IsNullOrEmpty(selectedId);
        var selected=items.FirstOrDefault(r=>r.id==selectedId&&(r.granted||Same(individual,r)||frozen.Any(f=>Same(f,r))));
        if(list||selected==null)Text(g,list?"Review requests":"Review request",new RectangleF(18,16,201,26),18,true,Paper);
        else{
            using(var ink=new SolidBrush(Accent(selected)))g.FillEllipse(ink,16,21,11,11);
            string agent=Label(selected)??selected.modeIntegration??"Agent";
            using(var label=Fonts.Ui(14,true)){
                float labelWidth=g.MeasureString(agent,label).Width;
                Text(g,labelWidth<109?agent:"Agent",new RectangleF(34,16,112,24),14,true,Paper);
                float x=labelWidth<109?39+labelWidth:84;
                Text(g,selected.kind=="vault"?"Windows · 1Password":Join(selected.kind=="desktop"?"Windows":"Chrome","Copilot"),new RectangleF(x,18,242-x,24),11,false,Soft);
            }
        }
        using(var line=new Pen(Color.FromArgb(44,55,77)))g.DrawLine(line,16,52,360,52);
        if(list)Button(g,"Refresh","refresh",218,10,84,Panel,Paper);
        else Button(g,"All","back",244,10,58,Panel,Paper);
        Button(g,"Close","close",308,10,54,Panel,Soft);
        var visible=frozen.Where(f=>items.Any(r=>Same(r,f))).ToList();
        visible.AddRange(items.Where(r=>r.granted&&visible.All(f=>f.id!=r.id)));
        int count=visible.Count(r=>!r.granted&&r.kind!="vault");
        bool task=selected!=null&&TaskChoice(selected)&&!selected.granted;
        bool access=selected!=null&&selected.standing&&!selected.granted;
        float bottom=height-(task||access?100:56);
        if(list&&count>0)Button(g,"Allow all pending \u00b7 "+count+(count==1?" request":" requests"),"batch",16,height-46,344,Gold,Navy);
        if(selected!=null){
            if(selected.granted)Button(g,"Revoke remaining permission","revoke:"+selected.id,16,height-46,344,Panel,Coral);
            else{
                float yButtons=height-(task?85:47);
                Button(g,"Decline","deny:"+selected.id,15,yButtons,170,Panel,Paper);
                Button(g,selected.kind=="vault"?"Approve":"Allow once","once:"+selected.id,191,yButtons,170,task?Panel:Gold,task?Paper:Navy);
                if(access){
                    Button(g,"Always allow","remember:"+selected.id,16,height-88,203,Panel,Soft);
                    Button(g,"Block","block:"+selected.id,227,height-88,133,Panel,Coral);
                }
                if(task)Button(g,selected.items!=null&&selected.items.Length>1?
                    "Allow all \u00b7 "+selected.items.Length+" "+Collection(selected):
                    "Allow for this task","all:"+selected.id,15,height-47,346,Gold,Navy);
            }
        }
        var clip=new RectangleF(12,52,352,Math.Max(1,bottom-52));
        g.SetClip(clip,CombineMode.Intersect);
        float y=66-scroll;
        if(list&&items.Count!=visible.Count)y+=Text(g,"Requests changed. Refresh to include new work.",new RectangleF(19,y,334,0),12,true,Gold)+10;
        var rows=list?visible:selected!=null?new List<Review>{selected}:new List<Review>();
        if(rows.Count==0)y+=Text(g,list?"No requests in this view.":"This request is no longer pending.",new RectangleF(19,y,334,0),13,false,Soft);
        foreach(var r in rows){
            shown[r.id]=r;
            float top=y;
            string owner=Label(r)??r.modeIntegration;
            bool longName;
            using(var label=Fonts.Ui(14,true))longName=g.MeasureString(owner??"",label).Width>=109;
            string context=Join(list||longName?owner:null,r.origin,r.profile);
            y+=Text(g,context,new RectangleF(17,y,338,0),12,list, list?Gold:Soft)+3;
            y+=Text(g,Heading(r),new RectangleF(16,y,339,0),list?15:19,true,Paper)+6;
            if(r.destination!=r.origin&&r.destination!=r.profile)
                y+=Text(g,r.destination,new RectangleF(17,y,338,0),13,false,Soft)+6;
            if(r.completed>0||r.granted)y+=Text(g,Join(r.granted?"Permission active":null,r.completed.HasValue?r.completed+" completed":null,r.remaining.HasValue?r.remaining+" remaining":null),new RectangleF(17,y,338,0),12,true,Gold)+7;
            bool hasItems=r.items!=null&&r.items.Length>0;
            string item=String.IsNullOrWhiteSpace(r.item)&&hasItems&&!Message(r)?r.items[0]:r.item;
            if(!String.IsNullOrWhiteSpace(item)&&!r.granted){
                if(Message(r))y+=Text(g,item,new RectangleF(17,y,338,0),12,true,Soft)+3;
                else if(list)y+=Text(g,"First up  \u00b7  "+item,new RectangleF(17,y,338,0),12,true,Soft)+3;
                else y+=First(g,y,item)+7;
            }
            if(!list&&hasItems){
                string countLabel=r.items.Length+" named "+Collection(r);
                string toggle=(details?"Hide ":"Review ")+countLabel;
                Button(g,toggle,"details",16,y,342,Navy,Soft);
                using(var pen=new Pen(Soft,1.2f)){
                    for(int line=0;line<3;line++){
                        float ty=y+12+line*4;g.DrawLine(pen,24,ty,26,ty);g.DrawLine(pen,29,ty,39,ty);
                    }
                    float sign=details?-1f:1f;
                    g.DrawLines(pen,new[]{new PointF(331,y+16-2*sign),new PointF(336,y+16+2*sign),new PointF(341,y+16-2*sign)});
                }
                var h=hits.Last();hits[hits.Count-1]=new KeyValuePair<RectangleF,string>(RectangleF.Intersect(h.Key,clip),h.Value);
                y+=38;
                if(!r.granted){
                    string scope=Message(r)?"Allow once sends this message with all listed attachments.":
                        (r.operation=="delete"||String.IsNullOrEmpty(r.operation))&&String.Equals(r.collection,"skills",StringComparison.OrdinalIgnoreCase)?
                        "Includes the matching confirmation for each listed skill. Only this profile and task.":
                        TaskChoice(r)?"Allow once covers the first item. Allow all covers only the listed items for this task.":
                        "Allow once covers only this action.";
                    y+=Text(g,scope,new RectangleF(17,y,338,0),12,false,Soft)+8;
                }
                if(details){
                    int i=0;
                    foreach(string name in r.items)y+=Text(g,(++i)+".  "+name,new RectangleF(19,y,334,0),13,false,Paper)+6;
                }
            }
            if(list){
                y+=Text(g,"Review  \u203a",new RectangleF(19,y,334,0),12,true,Gold)+6;
                hits.Add(new KeyValuePair<RectangleF,string>(RectangleF.Intersect(clip,new RectangleF(16,top,344,y-top)),"open:"+r.id));
                using(var pen=new Pen(Panel))g.DrawLine(pen,19,y,350,y);
                y+=12;
            }
        }
        MaxScroll=Math.Max(0,(int)Math.Ceiling(y+scroll-bottom+6));
        if(MaxScroll>0){
            float h=Math.Max(14,clip.Height*clip.Height/(clip.Height+MaxScroll));
            Box(g,new RectangleF(359,clip.Y+(clip.Height-h)*Math.Min(MaxScroll,scroll)/MaxScroll,4,h),2,Soft);
        }
        g.Restore(save);
    }
}
