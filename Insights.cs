using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Threading.Tasks;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    static DateTime Stamp(Row row)=>(DateTime)row["timestamp"];
    static string ShortDate(double at)=>at>0&&at<253402214400?DateTimeOffset.FromUnixTimeSeconds((long)at).LocalDateTime.ToString("dd.MM.yy HH:mm"):"—";
    static double UnixNow=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    sealed class Side {
        public Feed Link; public Row Last; public string Name,Message;
    }
    readonly Dictionary<string,Side> sides=new Dictionary<string,Side>();
    void DropSide(string id){
        if(sides.TryGetValue(id,out var side)){sides.Remove(id);side.Link.Stop("");}
    }
    void Watch(Profile p){
        string id=p.CachePath();
        if(sides.ContainsKey(id)){DropSide(id);return;}
        if(id==profile.CachePath())return;
        var side=new Side{Name=p.Label!=""?p.Label:p.Host,Message=Tr("Connecting to the server")};
        sides.Add(id,side);
        var local=new History(p);
        side.Link=new Feed(Dispatcher,r=>{
            Calculate(r,side.Last);
            side.Message="";
            try{local.Append(r);local.MergeMinutes(r);}catch{side.Message=Tr("Cannot save history. Check disk space.");}
            r.Remove("minutes");side.Last=r;
            if(IsVisible&&page==0)ShowPage(false);
        },msg=>{side.Message=string.IsNullOrEmpty(msg)?Tr("Offline"):msg;side.Last=null;
            if(IsVisible&&page==0)ShowPage(false);});
        side.Link.Start(p);
    }
    UIElement Fleet(){
        var panel=Stack();
        if(archive!=null)return panel;
        foreach(var s in sides.Values){
            var r=s.Last;
            var title=s.Name+"   "+s.Message;
            panel.Children.Add(Card(Pair(WrapText(title,15,Ink,true),T(r==null?"—":
                "CPU  "+Percent(r.N("cpu"))+"       RAM  "+Percent(r.N("ramPct"))+"       "+Tr("Disk space")+"  "+Percent(r.N("diskPct"))+"       PostgreSQL  "+Size(r.N("dbSize")),14,Teal,true))));
        }
        return panel;
    }
    static string WarningFor(Row r){
        if(r.N("archiveBad")==1)return Tr("WAL archive error");
        if(r.N("repoStatus")>0||r.N("copies")==0||UnixNow-r.N("copyAt")>172800)return Tr("Check your backups");
        if(r.N("diskPct")>=90)return Tr("Low disk space");
        if(r.N("ramPct")>=95)return Tr("Less than 5% memory available");
        if(r.N("connPct")>=85)return Tr("At least 85% of connections in use");
        if(r.N("cpu")>=90)return Tr("CPU above 90%");
        if(r.N("error")>0)return "HTTP 5xx";
        if(r.N("waiting")>0)return Tr("Waiting for a lock");
        return "";
    }
    readonly Dictionary<string,DateTime> notified=new Dictionary<string,DateTime>();
    string previousSignal="";
    int repeats;
    void Signal(Row r,bool first){
        if(demo)return;
        var msg=WarningFor(r);
        repeats=first||previousSignal!=msg?1:repeats+1;previousSignal=msg;
        if(msg==""||repeats!=3||!tray.Visible)return;
        string id=profile.LocalId+"|"+msg;
        if(notified.TryGetValue(id,out var last)&&DateTime.UtcNow-last<TimeSpan.FromHours(1))return;
        notified[id]=DateTime.UtcNow;
        tray.ShowBalloonTip(6000,"Drako Monitor · "+(profile.Label!=""?profile.Label:profile.Host),msg,System.Windows.Forms.ToolTipIcon.Warning);
    }
    UIElement SummaryLine(){
        string msg=WarningFor(d);
        var rows=archive??history;
        var end=Stamp(d);
        var past=rows.Where(x=>Stamp(x)>=end.AddMinutes(-60)&&Stamp(x)<end.AddMinutes(-5)).ToArray();
        var avg=Mean(past,"cpu");
        if(msg==""&&past.Length>=20&&N("cpu")>Math.Max(50,avg+30))msg="CPU  "+Percent(avg)+" → "+Percent(N("cpu"));
        string advice=Tr("No threshold exceeded");
        if(!d.ContainsKey("time")&&msg=="")advice=Tr("At this time")+"   "+end.ToLocalTime().ToString("dd.MM HH:mm");
        if(msg!="")advice=msg+"   ·   "+(N("diskPct")>=90?Tr("Check disk operations"):msg.StartsWith("CPU")||N("cpu")>=90||N("ramPct")>=95?Tr("Review processes"):Tr("Review events"));
        var start=rows.Where(x=>Stamp(x)<=end.AddHours(-6)&&x.N("diskUsed")>=0).Take(10).ToList();
        string forecast="—";
        if(start.Count>=3&&rows.Count>100){
            double hours=(end-Stamp(start[0])).TotalHours;
            double growth=(Mean(rows.Skip(Math.Max(0,rows.Count-10)),"diskUsed")-Mean(start,"diskUsed"))*24/hours;
            if(growth>0&&N("diskFree")>0)forecast=SignedSize(growth)+" / "+Tr("d")+"  ·  ≈ "+Num(N("diskFree")/growth," "+Tr("d"),"N1");
        }
        return Card(Pair(WrapText(advice,15,msg==""?Teal:Amber,true),T(Tr("Disk trend")+"   "+forecast,14,Muted)));
    }
    static double Mean(IEnumerable<Row> rows,string k)=>rows.Select(r=>r.N(k)).Where(x=>!double.IsNaN(x)).DefaultIfEmpty(double.NaN).Average();
    Row inspect;
    UIElement Moment(){
        var p=Stack();var r=inspect;if(r==null)return p;
        p.Children.Add(Card(Stack(Pair(T(Tr("At this time")+"   "+Stamp(r).ToLocalTime().ToString("dd.MM HH:mm:ss"),16,Ink,true),
            Btn("×",()=>{inspect=null;ShowPage(false);})),WrapText("CPU  "+Percent(r.N("cpu"))+"      RAM  "+Percent(r.N("ramPct"))+"      "+Tr("Disk space")+"  "+Size(r.N("diskUsed"))+
            "      ↓ "+BytesRate(r.N("rxRate"))+"      ↑ "+BytesRate(r.N("txRate"))+"      HTTP 5xx  "+Num(r.N("error"))+"      API ≥ 1 "+Tr("s")+"  "+Num(r.N("apiSlow"))+"      "+Tr("Peak, ms")+"  "+Num(r.N("apiPeak"))+"      PostgreSQL  "+Size(r.N("dbSize"))+"      "+Tr("Lock waits")+"  "+Num(r.N("waiting")),15))));
        return p;
    }
    UIElement Timeline(){
        var box=Stack(Heading(Tr("Events"),"Server"));
        var events=new List<Tuple<DateTime,string>>();
        var end=Stamp(d);var begin=end.AddHours(-24);
        if(cache!=null)foreach(var e in cache.Operations(begin,end))events.Add(Tuple.Create(e.Time.ToUniversalTime(),Tr(operationLabels[e.Kind])));
        foreach(var e in d.Rows("logins").Where(x=>x.N("at")>0&&x.N("at")<=UnixNow))
            events.Add(Tuple.Create(DateTimeOffset.FromUnixTimeSeconds((long)e.N("at")).UtcDateTime,"SSH · "+e.S("user")));
        Row prev=null;
        foreach(var r in archive??history){
            var warning=WarningFor(r);
            if(warning!=""&&(prev==null||WarningFor(prev)!=warning))events.Add(Tuple.Create(Stamp(r),warning));
            if(prev!=null&&r.N("up")<prev.N("up"))events.Add(Tuple.Create(Stamp(r),Tr("Restart")));
            prev=r;
        }
        foreach(var e in events.Where(x=>x.Item1>=begin&&x.Item1<=end).OrderByDescending(x=>x.Item1).Take(8)){
            var time=e.Item1;
            box.Children.Add(Pair(T(e.Item2),Btn(time.ToLocalTime().ToString("dd.MM HH:mm:ss"),()=>{
                var match=(archive??history).OrderBy(x=>Math.Abs((Stamp(x)-time).TotalSeconds)).FirstOrDefault();
                if(match!=null&&Math.Abs((Stamp(match)-time).TotalSeconds)<65){inspect=match;ShowPage(true);}else Note(Tr("No data to display"));
            })));
        }
        if(box.Children.Count==1)box.Children.Add(T("—"));
        return Card(box);
    }

    int heat;
    DateTime refreshHeat;
    bool readingHeat;
    Dictionary<DateTime,double[]> buckets=new Dictionary<DateTime,double[]>();
    async void StartHeat(){
        if(cache==null||demo||readingHeat||DateTime.UtcNow<refreshHeat)return;
        readingHeat=true;var owner=cache;
        try{
            var result=await Task.Run(()=>owner.Hourly());
            if(cache==owner){buckets=result;refreshHeat=DateTime.UtcNow.AddMinutes(10);}
        }catch{Note(Tr("Cannot read history."));refreshHeat=DateTime.UtcNow.AddMinutes(5);}
        finally{readingHeat=false;}
        if(IsVisible&&page==8&&cache==owner)ShowPage(false);
    }
    UIElement Heat(){
        StartHeat();
        var selectors=Line();
        var labels=new[]{"CPU","RAM",Tr("Web requests"),Tr("Network")};
        for(int i=0;i<labels.Length;i++){int j=i;selectors.Children.Add(Btn(labels[i],()=>{heat=j;ShowPage(false);},i==heat));}
        var box=Stack(Pair(Heading(Tr("By hour"),"Server"),selectors));
        var today=DateTime.Today;
        var values=buckets.Where(x=>x.Key>=today.AddDays(-6)).Select(x=>x.Value[heat]).Where(x=>!double.IsNaN(x)).ToArray();
        double max=heat<2?100:Math.Max(.01,values.DefaultIfEmpty(0).Max());
        string Format(double x)=>heat<2?Percent(x):heat==2?Rate(x):BytesRate(x);
        for(int day=-7;day<=0;day++){
            var line=Columns(25);var date=today.AddDays(day);
            line.Children.Add(T(day==-7?"":date.ToString("dd.MM"),12,Muted));
            for(int h=0;h<24;h++){
                if(day==-7){line.Children.Add(T(h.ToString("00"),12,Muted));continue;}
                var at=date.AddHours(h);
                double n=buckets.TryGetValue(at,out var b)?b[heat]:double.NaN;
                line.Children.Add(new Border{Height=20,Margin=new Thickness(1),CornerRadius=new CornerRadius(3),
                    ToolTip=at.ToString("dd.MM HH:mm")+"  ·  "+Format(n),Background=Paint(double.IsNaN(n)?Muted:Teal),
                    Opacity=double.IsNaN(n)?.10:.22+.78*Math.Max(0,Math.Min(1,n/max))});
            }
            box.Children.Add(line);
        }
        double Avg(int from,int to)=>buckets.Where(x=>x.Key>=today.AddDays(from)&&x.Key<today.AddDays(to))
            .Select(x=>x.Value[heat]).Where(x=>!double.IsNaN(x)).DefaultIfEmpty(double.NaN).Average();
        box.Children.Add(WrapText(Tr("Today / yesterday")+"   "+Format(Avg(0,1))+"  /  "+Format(Avg(-1,0))+
            "        "+Tr("Last 7 days / previous 7")+"   "+Format(Avg(-6,1))+"  /  "+Format(Avg(-13,-6)),14));
        return Card(box);
    }
    UIElement IndexPanel(){
        return Table(Tr("Indexes without scans"),Tr("Review only. Statistics reset")+"  "+ShortDate(N("statsSince")),
            new[]{"Table","Index","Total"},new double[]{3,4,1},d.Rows("unused").Select(r=>new[]{r.S("relation"),r.S("name"),Size(r.N("bytes"))}));
    }
    UIElement Listeners(){
        var ports=d.S("fwPorts");
        var panel=Stack(Heading(Tr("Listening outside localhost"),"Security"),WrapText(string.IsNullOrWhiteSpace(ports)?"—":ports));
        if(!demo&&!string.IsNullOrWhiteSpace(ports)){
            var file=System.IO.Path.Combine(profile.CachePath(),"ports.txt");
            string[] Split(string text)=>text.Split('·').Select(x=>x.Trim().Split(' ')[0]).Where(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"^[0-9]+/(tcp|udp)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Distinct().ToArray();
            var now=Split(ports);
            try{
                if(File.Exists(file)){
                    var extra=now.Except(File.ReadAllLines(file)).ToArray();
                    panel.Children.Add(T(Tr("New listeners")+"   "+(extra.Length==0?"0":string.Join(", ",extra)),14,extra.Length==0?Teal:Amber));
                }
                if(now.Length>0)panel.Children.Add(Btn(Tr("Remember these ports"),()=>{
                    try{Directory.CreateDirectory(profile.CachePath());File.WriteAllLines(file,now);ShowPage(false);}
                    catch{Note(Tr("Cannot save history. Check disk space."));}
                }));
            }catch{panel.Children.Add(T("—"));}
        }
        return Card(panel);
    }
    UIElement Geography(){
        var box=Stack(Heading(Tr("Network exits"),"Security"));
        var rows=d.Rows("logins").Concat(d.Rows("fwSources")).ToArray();
        var map=new Canvas{Width=360,Height=180,ClipToBounds=true};
        foreach(string outline in new[]{"10,23 40,17 70,22 84,18 119,34 106,44 96,59 83,65 98,81 83,82 67,69 57,57 51,43 18,30","98,81 115,79 146,98 135,116 126,124 111,146 104,128 103,107 98,100","121,8 158,12 139,30 126,26","163,61 178,53 193,55 211,59 216,74 231,80 219,94 213,115 202,125 193,119 186,96 165,94 161,77","170,52 179,38 187,35 197,21 224,23 238,15 288,16 331,22 359,28 340,41 307,52 302,68 286,71 281,84 266,70 258,84 243,65 225,77 214,61 194,49 185,55","293,112 314,101 324,105 334,119 329,131 319,127 313,122 294,126","276,88 294,91 309,98 287,96"})
            map.Children.Add(new Polygon{Points=PointCollection.Parse(outline),Fill=Paint(Muted),Opacity=.21});
        foreach(var r in rows.Where(x=>Math.Abs(x.N("lat"))<=90&&Math.Abs(x.N("lon"))<=180).GroupBy(x=>new{x=x.N("lon"),y=x.N("lat"),fw=x.ContainsKey("packets")}).Take(400)){
            double n=r.Sum(x=>r.Key.fw?x.N("packets"):1);double w=Math.Min(14,4+Math.Log(1+n));
            var dot=new Ellipse{Width=w,Height=w,Fill=Paint(r.Key.fw?Amber:Teal),Opacity=.84,ToolTip=r.First().S("country")+" · "+Num(n)};
            Canvas.SetLeft(dot,180+r.Key.x-w/2);Canvas.SetTop(dot,90-r.Key.y-w/2);map.Children.Add(dot);
        }
        box.Children.Add(new Viewbox{Height=200,Child=map});
        string Top(bool fw)=>string.Join("   ·   ",rows.Where(r=>r.ContainsKey("packets")==fw&&r.S("country")!="").GroupBy(r=>r.S("country")).Select(g=>new{g.Key,n=g.Sum(x=>fw?x.N("packets"):1)}).OrderByDescending(g=>g.n).Take(6).Select(x=>x.Key+" "+Num(x.n)));
        box.Children.Add(WrapText("●  SSH    "+Top(false),14,Teal,true));
        box.Children.Add(WrapText("●  UFW    "+Top(true),14,Amber,true));
        box.Children.Add(T("IP Geolocation by DB-IP (db-ip.com)",13,Muted));
        return Card(box);
    }
    UIElement Reliability(){
        double age=UnixNow-N("copyAt"),left=N("certUntil")-UnixNow;
        return Stack(Columns(3,Metric(Tr("Server history"),ShortDate(N("minuteAt")),N("minuteAt")>0?"1 "+Tr("min")+" · 30 "+Tr("d")+"   PostgreSQL "+(N("minutePg")==1?"✓":"—"):Tr("Automatic setup"),UnixNow-N("minuteAt")>420?Amber:Ink),
            Metric("TLS · Let’s Encrypt",Num(Math.Floor(left/86400)," "+Tr("d")),ShortDate(N("certUntil")),left<14*86400?Amber:Ink),
            Metric("APT",V("updates"),Tr("Security")+"  "+V("securityUpdates")+(N("reboot")==1?"   ·   "+Tr("Restart"):""),N("securityUpdates")>0?Amber:Ink)),
            Columns(2,Facts("pgBackRest",Tr("Backups"),V("copies"),Tr("Last backup"),ShortDate(N("copyAt")),Tr("Database"),B("copySize"),Tr("Age"),Duration(age)),
            Facts(Tr("Recovery"),"pgBackRest",N("repoStatus")==0&&N("copies")>0?"✓":N("repoStatus")>0?"!":"—","WAL",N("archiveBad")==0?"✓":N("archiveBad")==1?"!":"—",Tr("Restore"),Tr("Not verified"),"API · /health/deep",V("healthMs"," ms"))),
            Listeners(),Heat(),Geography(),
            Table("API · Nginx",Tr("Current interval")+"   ·   /api/   ·   "+Tr("Mean, ms")+"  "+V("apiAvg","","0.#")+"   ·   ≥ 1 "+Tr("s")+"   "+V("apiSlow"),
            new[]{"HTTP","Requests","5xx","≥ 1 s","Peak, ms"},new double[]{2,1,1,1,1},
            d.Rows("methods").Select(r=>new[]{r.S("method"),r.S("n"),r.S("errors"),r.N("timed")==r.N("n")?r.S("slow"):"—",Num(r.N("peak"))})));
    }
}
