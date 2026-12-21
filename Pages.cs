using static Loc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;

partial class MonitorWindow {
    Row latestRow;
    Row d=>archive!=null && archive.Count>0?archive.Last():latestRow;
    List<Row> archive;
    readonly List<Row> history=new List<Row>();
    double N(string k)=>d.N(k);
    string V(string k,string unit="",string fmt="N0")=>Num(N(k),unit,fmt);
    string F(string k)=>V(k,"","N2");
    string B(string k)=>Size(N(k));
    static string BytesRate(double n)=>Size(n,Tr("/s"));
    static string Rate(double n)=>Num(n,Tr("/s"),"0.##");
    static string Percent(double n)=>Num(n," %","0.#");
    static string Count(double n)=>Num(n,"","0.#");
    static string State(string s){
        switch(s){
            case "running": case "active": return Tr("Running");
            case "success":return Tr("Success");
            case "exited":case "inactive":return Tr("Stopped");
            case "restarting":return Tr("Restarting");
            case "failed":return Tr("Error");
            case "":return "—";
            default:return s;
        }
    }
    UIElement Capacity()=>Columns(4,
        Gauge(Tr("CPU"),Percent(N("cpu")),Blue,N("cpu"),Tr("Logical cores"),V("cores"),Tr("Load, 1 min"),F("load1"),Tr("I/O wait"),Percent(N("cpuWait"))),
        Gauge(Tr("Memory"),Percent(N("ramPct")),Violet,N("ramPct"),Tr("Total"),B("ram"),Tr("Used"),B("busyRam"),Tr("Available"),B("avail")),
        Gauge(Tr("System disk"),Percent(N("diskPct")),Teal,N("diskPct"),Tr("Total"),B("disk"),Tr("Used"),B("diskUsed"),Tr("Available"),B("diskFree")),
        Gauge(Tr("PostgreSQL database"),B("dbSize"),Blue,N("connPct"),Tr("Tables"),V("tablesN"),Tr("Sessions / max"),V("clusterClients")+" / "+V("limit"),Tr("Active sessions"),V("active")));
    Border Cpu()=>Plot((Tr("CPU   ·   cores")+"  ")+V("cores"),"cpu",Tr("Used"),Blue,Percent,"cpuWait",Tr("I/O wait"),Amber,100);
    Border Network()=>Plot(Tr("Network"),"rxRate",Tr("In"),Teal,BytesRate,"txRate",Tr("Out"),Violet);
    Border Space()=>Plot(Tr("Disk space"),"diskUsed",Tr("Used"),Teal,SpaceValue);
    Border Growth()=>Plot(Tr("Database size"),"dbSize",Tr("Total"),Violet,SpaceValue);
    Border Traffic()=>Plot(Tr("Disk I/O"),"rdRate",Tr("Read"),Blue,BytesRate,"wrRate",Tr("Write"),Amber);
    Border Connections()=>Plot(Tr("Database connections"),"clients",Tr("Total"),Violet,Count,"active",Tr("Active"),Teal);
    Border Transactions()=>Plot(Tr("Transactions"),"commitsRate",Tr("Commits"),Blue,Rate,"rollsRate",Tr("Rollbacks"),Amber);
    Border Memory()=>Plot(Tr("Memory"),"ramPct",Tr("Used")+"  "+B("busyRam")+" "+Tr("of")+" "+B("ram")+"  ·",Violet,Percent,cap:100);
    static readonly string[] operationLabels={"","Temporary PostgreSQL copy removal","PostgreSQL test restore","PostgreSQL restore","Docker cleanup","Docker image creation","System update","Package cleanup","Log cleanup","Docker build or pull","PostgreSQL backup"};
    static bool FitsDiskChange(int kind,double delta){
        return delta<0?(kind==1||kind==4||kind==7||kind==8):
               delta>0&&(kind==2||kind==3||kind==5||kind==6||kind==9||kind==10);
    }
    int operationLimit=5;
    UIElement OperationHistory(){
        var box=Stack(Heading(Tr("Disk operations history"),"Disk space"));
        var end=(DateTime)d["timestamp"];
        var start=archiveDay??end.AddMinutes(-period);
        var events=cache?.Operations(start,end).ToList();
        if(events==null||events.Count==0){
            box.Children.Add(WrapText(Tr("No recorded operations in this period."),14));
        }else{
            foreach(var e in events.Take(operationLimit)){
                var line=Pair(T(Tr(operationLabels[e.Kind]),14,Ink),T(e.Time.ToString("dd.MM  HH:mm:ss"),14,Muted));
                line.Margin=new Thickness(0,5,0,1);box.Children.Add(line);
            }
            if(events.Count>5){
                var more=Btn(operationLimit>=events.Count?Tr("Show fewer"):Tr("Show more"),()=>{
                    operationLimit=operationLimit>=events.Count?5:operationLimit+20;ShowPage(false);
                },true);
                more.HorizontalAlignment=HorizontalAlignment.Left;
                box.Children.Add(more);
            }
        }
        return Card(box);
    }
    DateTime? selectedChange;
    void DescribeChange(StackPanel panel,List<Row> rows,int i,int jump){
        panel.Children.Clear();
        var title=Heading(Tr("What changed?"),"Disk space");
        var back=Btn("◆  "+Tr("Largest change"),()=>{selectedChange=null;DescribeChange(panel,rows,jump,jump);},true);
        back.Height=30;back.FontSize=14;back.IsEnabled=i!=jump&&jump>0;
        panel.Children.Add(Pair(title,back));
        if(i<1||rows[i].ContainsKey("gap")){
            panel.Children.Add(WrapText(Tr("Select a point on the disk chart."),14));
            return;
        }
        var prev=rows[i-1];var next=rows[i];
        var time=((DateTime)next["timestamp"]).ToLocalTime();
        var then=((DateTime)prev["timestamp"]).ToLocalTime();
        if(((DateTime)next["timestamp"]-(DateTime)prev["timestamp"]).TotalSeconds>25){
            panel.Children.Add(WrapText(Tr("No sample"),14));return;
        }
        double total=next.N("diskUsed")-prev.N("diskUsed");
        if(double.IsNaN(total)){
            panel.Children.Add(WrapText(Tr("No sample"),14));return;
        }
        var header=Pair(T(then.ToString("dd.MM  HH:mm:ss")+"  →  "+time.ToString("HH:mm:ss"),13,Muted),
            T(total==0?SignedSize(total):string.Format(Tr(total>0?"Used {0} more":"Freed {0}"),Size(Math.Abs(total))),14,Teal,true));
        header.Margin=new Thickness(0,5,0,4);panel.Children.Add(header);
        var parts=new[]{
            ("PostgreSQL","dbSize"),("System logs","logBytes"),("System cache","cacheBytes"),
            ("Local backups","backupBytes"),("Temp folders","tempBytes"),("System packages","updateBytes")
        }.Select(p=>new {Label=Tr(p.Item1),Before=prev.N(p.Item2),After=next.N(p.Item2)})
         .Select(p=>new {p.Label,p.Before,p.After,Diff=p.After-p.Before})
         .OrderByDescending(p=>Math.Abs(p.Diff)).ToArray();
        var known=parts.Where(p=>!double.IsNaN(p.Diff)).ToArray();
        var lead=known.FirstOrDefault(p=>p.Diff*total>0);
        double residual=total-known.Sum(p=>p.Diff);
        // Concurrent counters may overlap or live on other volumes. Never infer a process.
        var image=total>=32*1048576?cache?.NearbyImage(time):null;
        string summary;
        if(total==0)summary=Tr("Used space stayed the same.");
        else if(lead!=null&&Math.Abs(residual)<=Math.Abs(total)*.5){
            summary=string.Format(Tr("Largest matching change in {0} ({1})."),lead.Label,SignedSize(lead.Diff));
            if(residual!=0)summary+=" "+string.Format(Tr("Unexplained difference {0}."),SignedSize(residual));
        }else if(image.HasValue)
            summary=string.Format(Tr("Docker created an image at {0}. The build may explain the increase."),image.Value.ToString("HH:mm:ss"));
        else summary=Tr("No measured category explains most of this change.");
        var matches=cache?.Operations((DateTime)prev["timestamp"],(DateTime)next["timestamp"])
            .Where(e=>FitsDiskChange(e.Kind,total)).ToList();
        if(matches!=null&&matches.Count>0){
            string clues=string.Join(" · ",matches.GroupBy(e=>e.Kind).Take(3)
                .Select(g=>g.First().Time.ToString("HH:mm:ss")+"  "+Tr(operationLabels[g.Key])));
            var message=string.Format(Tr("Possible cause based on time: {0}."),clues);
            summary=lead!=null&&Math.Abs(residual)<=Math.Abs(total)*.5?message+" "+summary:message;
        }
        int end=i;
        while(end+1<rows.Count){
            var r=rows[end+1];
            var dt=(DateTime)r["timestamp"];
            if(r.ContainsKey("gap")||(dt-(DateTime)rows[end]["timestamp"]).TotalSeconds>25||
                (dt-(DateTime)next["timestamp"]).TotalSeconds>22||double.IsNaN(r.N("diskUsed")))break;
            end++;
        }
        if(end>i&&Math.Abs(total)>=1048576){
            double later=rows[end].N("diskUsed")-next.N("diskUsed");
            var span=Duration(((DateTime)rows[end]["timestamp"]-(DateTime)next["timestamp"]).TotalSeconds);
            summary+=" "+string.Format(Tr("Next {0} — {1}."),span,SignedSize(later));
        }
        var note=WrapText(summary,13,Ink,true);
        note.Margin=new Thickness(0,0,0,5);panel.Children.Add(note);
        foreach(var part in known){
            var line=Pair(T(part.Label,13,Muted),T(SignedSize(part.Diff),13,part.Diff<0?Teal:Ink,true));
            line.ToolTip=SpaceValue(part.Before)+"  →  "+SpaceValue(part.After);
            line.Margin=new Thickness(0,1,0,1);panel.Children.Add(line);
        }
        if(known.Length<parts.Length){
            var missing=parts.Where(p=>double.IsNaN(p.Diff)).Select(p=>p.Label);
            var hint=WrapText(string.Format(Tr("Not measured — {0}."),string.Join(", ",missing)),12);
            hint.Margin=new Thickness(0,4,0,0);panel.Children.Add(hint);
        }
    }
    UIElement Overview(){
        var changes=Stack();
        var disk=Plot(Tr("Disk space"),"diskUsed",Tr("Used"),Teal,SpaceValue,breakdown:changes);
        var usage=Columns(3,
            Metric(Tr("System cache"),Size(d.N("cacheBytes")),"/var/cache"),
            Metric(Tr("Docker build cache"),Size(d.N("buildBytes")),Tr("Docker · 2 min")),
            Metric(Tr("Docker images"),Size(d.N("imageBytes")),Tr("Docker · 2 min")));
        return Stack(Capacity(),Columns(2,disk,Card(changes)),usage,OperationHistory(),
            Columns(3,Facts(Tr("Server"),Tr("Uptime"),Duration(N("up")),Tr("Disk operations"),Rate(N("opsRate")),Tr("Web server"),State(d.S("nginx"))),
            Facts("PostgreSQL",Tr("Cache hits"),Percent(N("cache")),Tr("Lock waits"),V("waiting"),Tr("Rollbacks"),Rate(N("rollsRate"))),
            Facts(Tr("Web requests"),Tr("Requests"),Rate(N("rps")),Tr("4xx / 5xx errors"),V("bad")+" / "+V("error"),Tr("Collection"),V("took",( " "+Tr("ms"))))));
    }
    UIElement Server()=>Stack(Capacity(),ChartGrid(Cpu(),Memory(),Space(),Network(),Traffic(),
            double.IsNaN(N("dbSize"))?Plot(Tr("Disk operations"),"opsRate",Tr("Total"),Violet,Rate):Growth()),
        Columns(3,
        Facts(Tr("CPU"),Tr("Cores"),V("cores"),Tr("1 min load"),F("load1"),Tr("5 / 15 min load"),F("load5")+" / "+F("load15"),
        Tr("Steal time"),Percent(N("steal")),Tr("Threads"),V("tasks"),Tr("Uptime"),Duration(N("up"))),
        Facts(Tr("Memory and network"),Tr("Total"),B("ram"),Tr("Used"),B("busyRam"),Tr("Available"),B("avail"),Tr("Swap"),B("swapUsed")+" / "+B("swap"),
        Tr("Received"),B("rx"),Tr("Sent"),B("tx"),Tr("Dropped packets"),V("drops")),
        Facts(Tr("System disk"),Tr("Total"),B("disk"),Tr("System reserve"),Size(Math.Max(0,N("disk")-N("diskUsed")-N("diskFree"))),Tr("Used"),B("diskUsed"),Tr("Available"),B("diskFree"),Tr("Utilization"),Percent(N("ioBusy")),
        Tr("Operations"),Rate(N("opsRate")),Tr("Written"),B("wr"))),
        Table(Tr("Processes"),Tr("Processes are grouped by name. CPU is per core. Memory shows the largest process in each group."),
        new[]{Tr("Process"),Tr("Count"),Tr("CPU"),Tr("Memory")},new double[]{3,1,1.2,1.3},
        d.Rows("processes").Select(x=>new[]{x.S("name"),x.S("count"),Percent(x.N("cpu")),Size(x.N("mem"))})));
    UIElement Database()=>Stack(Columns(4,
        Metric(Tr("Database size"),B("dbSize"),V("tablesN")+( " "+Tr("tables")),Blue),
        Metric(Tr("PostgreSQL cache"),Percent(N("cache")),Tr("Since statistics reset"),Teal),
        Metric(Tr("Cluster sessions"),V("clusterClients")+" / "+V("limit"),Tr("Excluding this monitor"),Violet),
        Metric(Tr("Transactions"),Rate(N("tps")),Tr("Including this monitor"),Blue)),
        CacheDetails(),
        Columns(2,Connections(),Transactions(),Plot(Tr("Modified rows"),"writeRows",Tr("Total"),Violet,Rate,"deletedRate",Tr("Deleted"),Amber),
        Plot(Tr("WAL and temporary files"),"walRate","WAL",Teal,BytesRate,"tempRate",Tr("Temporary"),Amber)),
        Columns(3,Facts(Tr("Database sessions"),Tr("Idle"),V("idle"),Tr("Idle in transaction"),V("idleTx"),Tr("Lock waits"),V("waiting"),
        Tr("Oldest transaction"),Duration(N("oldest")),Tr("Longest query"),Duration(N("longest")),Tr("Deadlocks"),V("deadlocks"),Tr("Lost sessions"),V("sessionsLost")),
        Facts(Tr("Reads and writes"),Tr("Rows returned"),Rate(N("returnedRate")),Tr("Rows fetched"),Rate(N("fetchedRate")),
        Tr("Inserted"),Rate(N("insertedRate")),Tr("Updated"),Rate(N("updatedRate")),Tr("Blocks read"),Rate(N("readsRate")),Tr("Cached blocks"),Rate(N("hitsRate")),Tr("Temporary files"),V("files")),
        Facts(Tr("PostgreSQL cluster"),Tr("Version"),double.IsNaN(N("pgVersion"))?"—":Num(Math.Floor(N("pgVersion")/10000))+"."+Num(N("pgVersion")%10000),Tr("Uptime"),Duration(N("pgUp")),
        Tr("Checkpoints"),V("checkpoints"),Tr("Requested"),V("forced"),Tr("Vacuum workers"),V("vacuum"),Tr("Lock waits"),V("locks"),Tr("Replicas"),V("replicas"))));
    UIElement CacheDetails(){
        var items=Stack(Columns(2,
            Plot(Tr("Cache hits"),"intervalCache",Tr("PostgreSQL cache"),Teal,Percent,cap:100),
            Plot(Tr("Reads and writes"),"hitsRate",Tr("Cached blocks"),Teal,Rate,"readsRate",Tr("Blocks read"),Amber)));
        bool sessions=!double.IsNaN(N("authChecks"));
        items.Children.Insert(0,Columns(3,
            Metric(Tr("Shared buffers"),B("buffers"),Tr("PostgreSQL cluster"),Blue),
            sessions?Metric(Tr("Session cache"),Percent(N("authPct")),Tr("Calls")+" · "+V("authChecks")+" / 10 "+Tr("min"),Teal)
                    :Metric(Tr("Cached blocks"),Rate(N("hitsRate")),Tr("Cache hits"),Teal),
            sessions?Metric(Tr("Database lookups avoided"),"≈ "+V("authSaved"),Tr("Session cache")+" · 10 "+Tr("min"),Violet)
                    :Metric(Tr("Blocks read"),Rate(N("readsRate")),Tr("PostgreSQL cache")+" · "+Tr("Misses"),Amber)));
        return items;
    }
    UIElement Tables(){
        var labels=new[]{Tr("Table"),Tr("Total"),Tr("Indexes"),Tr("Rows"),Tr("Dead"),Tr("Scans"),Tr("Index scans"),Tr("Vacuum")};
        return Stack(Columns(3,Metric(Tr("Tables"),V("tablesN"),Tr("User schemas"),Blue),
            Metric(Tr("Live rows"),V("live"),Tr("PostgreSQL estimate"),Teal),Metric(Tr("Dead tuples"),V("dead"),Tr("Awaiting vacuum"),Violet)),
            Table(Tr("Largest tables"),Tr("Up to 15 of the 40 largest tables by estimated pages. Size includes indexes. The last column shows time since vacuum."),
            labels,new double[]{2.9,1.25,1.25,1.1,1.1,1.05,1.25,1.2},
            d.Rows("tables").Select(x=>new[]{x.S("name"),Size(x.N("bytes")),Size(x.N("idx")),Num(x.N("live")),Num(x.N("dead")),Num(x.N("scans")),Num(x.N("indexes")),Duration(x.N("age"))})),
            Table(Tr("Vacuum queue"),Tr("Tables with the most dead tuples. Updated every two minutes."),
            new[]{Tr("Table"),Tr("Live"),Tr("Dead"),Tr("Last vacuum")},new double[]{4,1.3,1.3,2},
            d.Rows("cleanup").Select(x=>new[]{x.S("name"),Num(x.N("live")),Num(x.N("dead")),Duration(x.N("age"))})));
    }
    UIElement Queries()=>Stack(Columns(3,
        Metric(Tr("Distinct queries"),V("qcount"),(Tr("Over")+" ")+Duration(N("qAge")),Violet),
        Metric(Tr("Calls"),V("calls"),Tr("Cumulative statistics"),Blue),
        Metric(Tr("Average time"),Num(N("execMs")/N("calls"),( " "+Tr("ms")),"N2"),Tr("Execution time only"),Teal)),
        Columns(2,Metric(Tr("Slow queries"),V("slowN"),Tr("Mean, ms")+" ≥ 100",Amber),
            Metric(Tr("Share of execution time"),Percent(N("slowShare")),Tr("Slow queries"),Violet)),
        Table(Tr("Slow queries"),Tr("Mean, ms")+" ≥ 100  ·  "+Tr("Queries by total time")+"  ·  "+Tr("Cumulative statistics"),
        new[]{Tr("Query ID"),Tr("Calls"),Tr("Mean, ms"),Tr("Peak, ms"),Tr("Total, ms"),Tr("Temporary writes")},new double[]{2.3,1,1.2,1.2,1.3,1.6},
        d.Rows("slow").Select(x=>new[]{x.S("id"),Num(x.N("calls")),Num(x.N("avg"),"","N1"),Num(x.N("peak"),"","N1"),Num(x.N("ms")),Size(x.N("spill"))})),
        Table(Tr("Queries by total time"),Tr("Updated every minute. Only query IDs are shown for privacy. Times are in milliseconds."),
        new[]{Tr("Query ID"),Tr("Calls"),Tr("Total, ms"),Tr("Mean, ms"),Tr("Peak, ms"),Tr("Rows")},new double[]{2.2,1.1,1.4,1.2,1.2,1.2},
        d.Rows("queries").Select(x=>new[]{x.S("id"),Num(x.N("calls")),Num(x.N("ms")),Num(x.N("avg"),"","N2"),Num(x.N("peak"),"","N1"),Num(x.N("rows"))})));
    UIElement Services(){
        var containers=d.Rows("containers").OrderByDescending(x=>x.S("status")=="running").ThenByDescending(x=>x.N("mem")).ToList();
        return Stack(Columns(3,Facts(Tr("Services"),"Nginx",State(d.S("nginx")),"PostgreSQL",State(d.S("postgres")),Tr("Running containers"),d.ContainsKey("containers")?containers.Count(x=>x.S("status")=="running").ToString():"—"),
            Facts(Tr("Backups"),Tr("Timer"),State(d.S("backup")),Tr("Service result"),State(d.S("backupResult")),Tr("WAL archive age"),Duration(N("archiveAge"))),
            Facts(Tr("Last interval"),Tr("Nginx requests"),V("http"),Tr("4xx errors"),V("bad"),Tr("5xx errors"),V("error"))),
            Table(Tr("Containers"),Tr("100% CPU equals one core. Memory includes cache. Stopped containers may be from older releases."),
            new[]{Tr("Name"),Tr("Status"),Tr("CPU"),Tr("Memory"),Tr("Restarts")},new double[]{3.6,1.5,1.1,1.25,1.25},containers.Select(x=>new[]{x.S("name"),State(x.S("status")),Percent(x.N("cpu")),Size(x.N("mem")),x.S("restarts")})));
    }
}
