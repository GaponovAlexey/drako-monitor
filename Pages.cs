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
        Gauge(Tr("CPU"),Percent(N("cpu")),Blue,N("cpu"),0,null,Tr("Logical cores"),V("cores"),Tr("Load, 1 min"),F("load1"),Tr("I/O wait"),Percent(N("cpuWait"))),
        Gauge(Tr("Memory"),Percent(N("ramPct")),Violet,N("ramPct"),0,null,Tr("Total"),B("ram"),Tr("Used"),B("busyRam"),Tr("Available"),B("avail")),
        Gauge(Tr("System disk"),Percent(N("diskPct")),Teal,N("diskPct"),0,null,Tr("Total"),B("disk"),Tr("Used"),B("diskUsed"),Tr("Available"),B("diskFree")),
        DatabaseGauge());
    Border DatabaseGauge(){
        var first=WindowRows(Stamp(d),period).FirstOrDefault(r=>r.N("dbSize")>=0);
        double change=N("dbSize")-first.N("dbSize");
        Border badge=null;
        if(!double.IsNaN(change)&&Stamp(first)<Stamp(d)){
            var label=T("Δ  "+SignedSize(change),12,Violet,true);
            label.MaxWidth=123;
            badge=new Border{Child=label,Background=Paint("#F0EAFF"),CornerRadius=new CornerRadius(6),
                Padding=new Thickness(7,3,7,3),VerticalAlignment=VerticalAlignment.Center,
                ToolTip=Tr("Period change")+"   "+SignedSize(change)+"   ·   "+Duration((Stamp(d)-Stamp(first)).TotalSeconds)};
        }
        return Gauge(Tr("PostgreSQL database"),B("dbSize"),Violet,N("connPct"),3,badge,
            Tr("Tables"),V("tablesN"),Tr("Active sessions"),V("active"),Tr("Sessions / max"),V("clusterClients")+" / "+V("limit"));
    }
    Border Cpu()=>Plot((Tr("CPU   ·   cores")+"  ")+V("cores"),"cpu",Tr("Used"),Blue,Percent,"cpuWait",Tr("I/O wait"),Amber,100);
    Border Network()=>Plot(Tr("Network"),"rxRate",Tr("In"),Teal,BytesRate,"txRate",Tr("Out"),Violet);
    Border Space()=>Plot(Tr("Disk space"),"diskUsed",Tr("Used"),Teal,SpaceValue);
    Border Growth()=>Plot(Tr("Database size"),"dbSize",Tr("Total"),Violet,SpaceValue);
    Border Traffic()=>Plot(Tr("Disk I/O"),"rdRate",Tr("Read"),Blue,BytesRate,"wrRate",Tr("Write"),Amber);
    Border Connections()=>Plot(Tr("Database connections"),"clients",Tr("Total"),Violet,Count,"active",Tr("Active"),Teal);
    Border Transactions()=>Plot(Tr("Transactions"),"commitsRate",Tr("Commits"),Blue,Rate,"rollsRate",Tr("Rollbacks"),Amber);
    Border Memory()=>Plot(Tr("Memory"),"ramPct",Tr("Used")+"  "+B("busyRam")+" "+Tr("of")+" "+B("ram")+"  ·",Violet,Percent,cap:100);
    static readonly string[] operationLabels={"","Temporary PostgreSQL copy removal","PostgreSQL test restore","PostgreSQL restore","Docker cleanup","Docker image creation","System update","Package cleanup","Log cleanup","Docker build or pull","PostgreSQL backup","Disk.rotate","Disk.cleanup"};
    static readonly (string Label,string Key)[] diskCategories={
        ("System logs","logBytes"),("System cache","cacheBytes"),("Local backups","backupBytes"),
        ("Temp folders","tempBytes"),("System packages","updateBytes"),
        ("Disk.monitor","monitorBytes"),("Disk.containers","containerBytes")
    };
    static DateTime DiskTime(Row row){
        double offset=row.N("diskOffset");
        return Math.Abs(offset)<86400?Stamp(row).AddSeconds(offset):Stamp(row);
    }
    DateTime? selectedChange;
    void DescribeChange(StackPanel panel,List<Row> rows,int i,int jump){
        panel.Children.Clear();
        var title=Heading(Tr("What changed?"),"Disk space");
        var back=Btn("◆  "+Tr("Largest change"),()=>{selectedChange=null;DescribeChange(panel,rows,jump,jump);},true);
        back.Height=30;back.FontSize=14;back.IsEnabled=i!=jump&&jump>0;
        panel.Children.Add(Pair(title,back));
        if(i<1){
            panel.Children.Add(WrapText(Tr("Select a point on the disk chart."),14));
            return;
        }
        var next=rows[i];
        var prev=next.TryGetValue("diskPrevious",out var prior)?(Row)prior:rows[i-1];
        var time=DiskTime(next).ToLocalTime();
        var then=DiskTime(prev).ToLocalTime();
        if(next.ContainsKey("compact")?next.ContainsKey("gap"):History.Break(prev,next)){
            panel.Children.Add(WrapText(Tr("No sample"),14));return;
        }
        double total=next.N("diskUsed")-prev.N("diskUsed");
        if(double.IsNaN(total)){
            panel.Children.Add(WrapText(Tr("No sample"),14));return;
        }
        var header=Pair(T(then.ToString("dd.MM  HH:mm:ss")+"  →  "+time.ToString("HH:mm:ss"),13,Muted),
            T(total==0?SignedSize(total):string.Format(Tr(total>0?"Used {0} more":"Freed {0}"),Size(Math.Abs(total))),14,Teal,true));
        header.Margin=new Thickness(0,5,0,4);panel.Children.Add(header);
        var parts=diskCategories.Select(p=>new {Label=Tr(p.Label),Before=prev.N(p.Key),After=next.N(p.Key)})
            .Select(p=>new {p.Label,p.Before,p.After,Diff=p.After-p.Before})
            .OrderByDescending(p=>Math.Abs(p.Diff)).ToArray();
        var known=parts.Where(p=>!double.IsNaN(p.Diff)).ToArray();
        double measured=known.Sum(p=>p.Diff),residual=total-measured;
        string summary=known.Length==0?Tr("No sample"):
            string.Format(Tr("Disk.balance"),SignedSize(measured),SignedSize(residual));
        // Journal entries document activity, not the success or disk impact of a command.
        var from=DiskTime(prev);var to=DiskTime(next);
        var matches=cache?.Operations(from,to).ToList();
        if(matches!=null){
            var image=cache.IntervalImage(from,to);
            if(image.HasValue&&!matches.Any(e=>e.Kind==5))matches.Add((image.Value,5));
            if(matches.Count>0)summary+="  "+Tr("Disk.concurrent")+"  "+string.Join(" · ",
                matches.OrderBy(e=>e.Time).GroupBy(e=>e.Kind).Select(g=>g.First().Time.ToString("HH:mm:ss")+"  "+
                    Tr(operationLabels[g.Key])+(g.Count()>1?" ×"+g.Count():"")));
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
            summary=summary.TrimEnd();
            summary+=(summary.EndsWith(".")?" ":". ")+string.Format(Tr("Next {0} — {1}."),span,SignedSize(later));
        }
        var note=WrapText(summary,13,Ink,true);
        note.Margin=new Thickness(0,0,0,5);panel.Children.Add(note);
        foreach(var part in known.Where(p=>p.Diff!=0)){
            var line=Pair(T(part.Label,13,Muted),T(SignedSize(part.Diff),13,part.Diff<0?Teal:Ink,true));
            line.ToolTip=SpaceValue(part.Before)+"  →  "+SpaceValue(part.After);
            line.Margin=new Thickness(0,1,0,1);panel.Children.Add(line);
        }
        // Database size is cached for a minute and can span other volumes.
        double dbDelta=next.N("dbSize")-prev.N("dbSize");
        if(!double.IsNaN(dbDelta)&&dbDelta!=0)
            panel.Children.Add(Pair(T(Tr("Disk.db"),12,Muted),T(SignedSize(dbDelta),12,Violet,true)));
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
            Metric(Tr("Docker build cache"),Size(d.N("buildBytes")),Tr("Docker · on change or hourly")),
            Metric(Tr("Docker images"),Size(d.N("imageBytes")),Tr("Docker · on change or hourly")));
        return Stack(Fleet(),SummaryLine(),Capacity(),Columns(2,disk,Card(changes)),usage,Timeline(),
            Columns(3,Facts(Tr("Server"),Tr("Uptime"),Duration(N("up")),Tr("Disk operations"),Rate(N("opsRate")),Tr("Web server"),State(d.S("nginx"))),
            Facts("PostgreSQL",Tr("Cache hits"),Percent(N("cache")),Tr("Lock waits"),V("waiting"),Tr("Rollbacks"),Rate(N("rollsRate"))),
            Facts(Tr("Web requests"),Tr("Requests"),Rate(N("rps")),Tr("4xx / 5xx errors"),V("bad")+" / "+V("error"),Tr("Collection"),V("took",( " "+Tr("ms"))))));
    }
    UIElement Server()=>Stack(Capacity(),ChartGrid(Cpu(),Memory(),Space(),Network(),Traffic(),
            double.IsNaN(N("dbSize"))?Plot(Tr("Disk operations"),"opsRate",Tr("Total"),Violet,Rate):Growth()),
        Columns(2,Plot("Nginx · API","apiAvg",Tr("Average time"),Teal,n=>Num(n," "+Tr("ms"),"0.#"),
            "apiPeak",Tr("Maximum"),Amber),
            Plot(Tr("Web requests"),"rps",Tr("Requests"),Blue,Rate)),
        Columns(3,
        Facts(Tr("CPU"),Tr("Cores"),V("cores"),Tr("1 min load"),F("load1"),Tr("5 / 15 min load"),F("load5")+" / "+F("load15"),
        Tr("Steal time"),Percent(N("steal")),Tr("Threads"),V("tasks"),Tr("Uptime"),Duration(N("up"))),
        Facts(Tr("Memory and network"),Tr("Total"),B("ram"),Tr("Used"),B("busyRam"),Tr("Available"),B("avail"),Tr("Swap"),B("swapUsed")+" / "+B("swap"),
        Tr("Received"),B("rx"),Tr("Sent"),B("tx"),Tr("Dropped packets"),V("drops")),
        Facts(Tr("System disk"),Tr("Total"),B("disk"),Tr("System reserve"),Size(Math.Max(0,N("disk")-N("diskUsed")-N("diskFree"))),Tr("Used"),B("diskUsed"),Tr("Available"),B("diskFree"),Tr("Utilization"),Percent(N("ioBusy")),
        Tr("Operations"),Rate(N("opsRate")),Tr("Written"),B("wr"))),
        ProcessTable());
    int processSort=2,processPage;
    bool processDescending=true;
    UIElement ProcessTable(){
        const int size=12;
        var host=new Border();
        var rows=d.Rows("processes").ToArray();
        var keys=new[]{"name","count","cpu","mem"};
        void Render(){
            string key=keys[processSort];
            var ordered=processSort==0
                ?(processDescending?rows.OrderByDescending(r=>r.S(key),StringComparer.OrdinalIgnoreCase):
                    rows.OrderBy(r=>r.S(key),StringComparer.OrdinalIgnoreCase))
                :rows.OrderBy(r=>double.IsNaN(r.N(key))).ThenBy(r=>r.N(key)*(processDescending?-1:1));
            var list=ordered.ThenByDescending(r=>r.N("mem")).ThenBy(r=>r.S("name"),StringComparer.Ordinal).ToArray();
            int last=Math.Max(0,(list.Length-1)/size);
            processPage=Math.Max(0,Math.Min(last,processPage));
            int start=processPage*size;
            var prev=Btn("‹",()=>{processPage--;Render();});
            var next=Btn("›",()=>{processPage++;Render();});
            prev.IsEnabled=processPage>0;next.IsEnabled=processPage<last;
            System.Windows.Automation.AutomationProperties.SetName(prev,Tr("Previous page"));
            System.Windows.Automation.AutomationProperties.SetName(next,Tr("Next page"));
            var range=T("   "+(start+1)+"–"+Math.Min(start+size,list.Length)+" / "+list.Length+"   ",13,Muted,true);
            host.Child=Table(Tr("Processes"),Tr("Processes are grouped by name. CPU is per core. Memory shows the largest process in each group."),
                new[]{"Process","Count","CPU","Memory"},new double[]{3,1,1.2,1.3},
                list.Skip(start).Take(size).Select(x=>new[]{x.S("name"),x.S("count"),Percent(x.N("cpu")),Size(x.N("mem"))}),
                tools:last>0?Line(prev,range,next):null,sort:i=>{
                    processDescending=i==processSort?!processDescending:i!=0;
                    processPage=0;processSort=i;Render();
                },sorted:processSort,descending:processDescending);
        }
        Render();return host;
    }
    UIElement Database()=>Stack(Columns(4,
        Metric(Tr("Database size"),B("dbSize"),Tr("Tables")+"  "+V("tablesN"),Blue),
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
            Plot(Tr("Cache hits"),"intervalCache",Tr("PostgreSQL cache"),Teal,n=>Num(n," %","0.###"),cap:100),
            Plot(Tr("Block reads"),"hitsRate",Tr("Cached blocks"),Teal,Rate,"readsRate",Tr("Blocks read"),Amber)));
        bool sessions=!double.IsNaN(N("authChecks"));
        items.Children.Insert(0,Columns(3,
            Metric(Tr("Shared buffers"),B("buffers"),Tr("PostgreSQL cluster"),Blue),
            sessions?Metric(Tr("Session cache"),Percent(N("authPct")),Tr("Calls")+" · "+V("authChecks")+" / 10 "+Tr("min"),Teal)
                    :Metric(Tr("Cached blocks"),Rate(N("hitsRate")),Tr("Cache hits"),Teal),
            sessions?Metric(Tr("Database lookups avoided"),"≈ "+V("authSaved"),Tr("Session cache")+" · 10 "+Tr("min"),Violet)
                    :Metric(Tr("Blocks read"),Rate(N("readsRate")),Tr("PostgreSQL cache")+" · "+Tr("Misses"),Amber)));
        return items;
    }
    UIElement TableAdvice(List<Row> list){
        if(list.Count==0||d.S("tracking")=="False")return Stack();
        var window=list.Where(r=>!double.IsNaN(r.N("recent"))&&!double.IsNaN(r.N("writeDelta"))&&!double.IsNaN(r.N("deadDelta"))).ToList();
        var hot=window.OrderByDescending(r=>r.N("recent")).FirstOrDefault();
        var large=list.OrderByDescending(r=>r.N("bytes")).First();
        var flagged=list.Where(r=>r.N("dead")>=1000&&r.N("dead")>=.1*(r.N("live")+r.N("dead")))
            .OrderByDescending(r=>r.N("dead")).ToList();
        var scans=window.Where(r=>r.N("seqDelta")>=10&&r.N("live")>=10000)
            .OrderByDescending(r=>r.N("seqDelta")).ToList();
        var quiet=list.Where(r=>r.N("reads")==0&&r.N("writes")==0).ToList();
        string a=string.Format(Tr("Insight.scope"),Num(list.Count),large.S("name"),Size(large.N("bytes")));
        if(hot==null)a+=" "+Tr("Insight.wait");
        else{
            a+=" "+string.Format(Tr("Insight.changes"),Num(window.Count),Num(window.Sum(r=>r.N("recent"))),
                Num(window.Sum(r=>r.N("writeDelta"))),Num(window.Sum(r=>r.N("deadDelta")),"","+#,0;-#,0;0"));
            if(hot.N("recent")>0)a+=" "+string.Format(Tr("Insight.top"),hot.S("name"),Num(hot.N("recent")));
        }
        string b=flagged.Count==0?Tr("Insight.clean"):string.Format(Tr("Insight.vac"),Num(flagged.Count));
        if(scans.Count>0)b+=" "+string.Format(Tr("Insight.scan"),Num(scans.Count));
        if(quiet.Count>0)b+=" "+string.Format(Tr("Insight.idle"),Num(quiet.Count));
        var notes=Stack(Heading(Tr("What changed?"),"Tables"),WrapText(a,14,Ink),WrapText(b,14,flagged.Count+scans.Count>0?Amber:Muted));
        notes.Children[2].SetValue(FrameworkElement.MarginProperty,new Thickness(0,7,0,0));
        var actions=new List<string[]>();
        foreach(var r in scans.Take(2))actions.Add(new[]{r.S("name"),Tr("Scans")+"  +"+Num(r.N("seqDelta")),Tr("Insight.plan")});
        foreach(var r in flagged.Take(2))actions.Add(new[]{r.S("name"),Tr("Dead")+"  "+Num(r.N("dead"))+" · "+Percent(100*r.N("dead")/(r.N("dead")+r.N("live"))),Tr("Insight.check")});
        if(quiet.Count>0)actions.Add(new[]{quiet.First().S("name"),Tr("No scans or writes"),Tr("Insight.keep")});
        if(actions.Count==0)actions.Add(new[]{large.S("name"),Tr("Total")+"  "+Size(large.N("bytes")),Tr("Insight.watch")});
        return Stack(Card(notes),Table(Tr("Insight.actions"),Tr("Insight.help"),new[]{"Table","Signal","Action"},new double[]{2.4,1.7,4},actions,prose:true));
    }
    int tableMode,tablePage,tableSort=1;
    bool tableDesc=true;
    string tableSearch="";
    static string TableTime(double value)=>value>0&&value<253402300799?
        DateTimeOffset.FromUnixTimeSeconds((long)value).LocalDateTime.ToString("dd.MM.yy HH:mm"):"—";
    string TableChanges(List<Row> rows){
        if(demo||cache==null||!d.ContainsKey("tableStamp")||!uint.TryParse(d.S("databaseOid"),out var db))return Tr("No sample");
        var end=(DateTime)d["tableStamp"];
        var start=period==Profile.AllTime?DateTimeOffset.FromUnixTimeSeconds(0).UtcDateTime:end.AddMinutes(-period);
        History.TableSizes first;
        try{first=cache.FirstTables(db,start,end);}
        catch{return Tr("Cannot read local history. Check folder permissions.");}
        if(first==null)return Tr("Table warmup");
        int compared=0;
        double net=0,largest=0;
        string lead="";
        foreach(var row in rows){
            if(!uint.TryParse(row.S("relid"),out var id)||!first.Bytes.TryGetValue(id,out var old)||!(row.N("bytes")>=0))continue;
            double delta=row.N("bytes")-old;
            row["growth"]=delta;
            net+=delta;compared++;
            if(delta>largest){largest=delta;lead=row.S("name");}
        }
        string When(DateTime t)=>t.ToLocalTime().ToString("dd.MM.yy HH:mm");
        double change=d.N("tableDbSize")-first.Database;
        var summary=When(first.At)+"  →  "+When(end)+"     ·     "+Tr("Database size")+"  "+SignedSize(change)
            +"     ·     "+Tr("Matched tables")+"  "+compared+"/"+V("tablesN")+"   "+SignedSize(net)
            +"     ·     "+Tr("Other differences")+"  "+SignedSize(change-net);
        if(largest>0)summary+="\n"+Tr("Largest increase")+"   "+lead+"   "+SignedSize(largest);
        return summary;
    }
    UIElement Tables(){
        var rows=d.Rows("tables").Select(r=>new Row(r)).ToList();
        var comparison=TableChanges(rows);
        bool active=tableMode==1;
        bool modern=N("pgVersion")>=160000;
        var fields=active?new[]{"name","reads","recent","scans","indexes","writes","lastscan"}:
            new[]{"name","bytes","growth","idx","live","dead","ratio","age"};
        var labels=active?new[]{"Table","Total scans","Since sample","Scans","Index scans","Modified rows",modern?"Last scan":"Observed scan"}:
            new[]{"Table","Total","Growth","Indexes","Rows","Dead","Dead %","Vacuum"};
        var weights=active?new[]{2.85,1.25,1.18,1,1.17,1.55,1.65}:new[]{3.3,1.25,1.42,1.2,1.1,1.05,1,1.25};
        double Value(Row r,string key){
            if(key!="ratio")return r.N(key);
            double all=r.N("dead")+r.N("live");
            return all>0?100*r.N("dead")/all:double.NaN;
        }
        string Cell(Row r,string key){
            double v=Value(r,key);
            switch(key){
                case "name":return r.S(key);
                case "bytes":case "idx":return Size(v);
                case "growth":return SignedSize(v);
                case "age":return Duration(v);
                case "ratio":return Percent(v);
                case "lastscan":return TableTime(v);
                default:return Num(v);
            }
        }
        var modes=Line();
        var titles=new[]{"Disk space","Activity","No scans or writes","Vacuum queue"};
        for(int j=0;j<titles.Length;j++){
            int m=j;
            var b=Btn(Tr(titles[m]),()=>{
                tableMode=m;tablePage=0;tableDesc=true;tableSort=m==3?5:1;ShowPage(false);
            },m==tableMode,radius:6);
            b.Margin=new Thickness(0,0,4,0);modes.Children.Add(b);
        }
        var search=Entry(new TextBox{Text=tableSearch,MaxLength=128,MinWidth=145,ToolTip=Tr("Search")});
        System.Windows.Automation.AutomationProperties.SetName(search,Tr("Search"));
        var caption=T(Tr("Search"),13,Muted);caption.Margin=new Thickness(10,0,10,0);
        var toolbar=Pair(Line(modes,caption),search);
        // Keep the search input mounted as the result list changes.
        toolbar.ColumnDefinitions[0].Width=GridLength.Auto;
        toolbar.ColumnDefinitions[1].Width=new GridLength(1,GridUnitType.Star);
        toolbar.Margin=new Thickness(5,6,5,6);
        var results=Stack();
        void Render(){
            var filtered=rows.Where(r=>r.S("name").IndexOf(tableSearch.Trim(),StringComparison.OrdinalIgnoreCase)>=0);
            if(tableMode==2)filtered=filtered.Where(r=>r.N("reads")==0&&r.N("writes")==0);
            if(tableMode==3)filtered=filtered.Where(r=>r.N("dead")>0);
            var key=fields[tableSort];
            var ordered=tableSort==0?
                (tableDesc?filtered.OrderByDescending(r=>r.S("name"),StringComparer.OrdinalIgnoreCase):filtered.OrderBy(r=>r.S("name"),StringComparer.OrdinalIgnoreCase)):
                filtered.OrderBy(r=>double.IsNaN(Value(r,key))).ThenBy(r=>Value(r,key)*(tableDesc?-1:1));
            var list=ordered.ThenBy(r=>r.S("name"),StringComparer.Ordinal).ToList();
            const int take=15;
            int last=Math.Max(0,(list.Count-1)/take);
            tablePage=Math.Max(0,Math.Min(tablePage,last));
            var prev=Btn("‹",()=>{tablePage--;Render();});
            var next=Btn("›",()=>{tablePage++;Render();});
            prev.IsEnabled=tablePage>0;next.IsEnabled=tablePage<last;
            var range=T(list.Count==0?"0":(1+tablePage*take)+"–"+Math.Min(list.Count,(tablePage+1)*take)+" / "+list.Count,13,Muted,true);
            range.Margin=new Thickness(12,0,12,0);
            string help=Tr(active?"Scans are not query counts. Changes count affected rows.":tableMode==2?
                "Zero counters do not mean a table is obsolete.":tableMode==3?"Tables with the most dead tuples. Updated every two minutes.":"Size includes indexes. Vacuum shows elapsed time.");
            if(active)help+=" "+Tr(modern?"Last scan in local time.":"Approximate detection time since connecting.");
            if(active||tableMode==2)help+="  "+Tr("Statistics reset")+" "+TableTime(N("resetAt"));
            if(N("tablesN")>rows.Count)help+="  "+Tr("Tables")+" "+rows.Count+" / "+V("tablesN");
            if(d.S("tracking")=="False")help=Tr("PostgreSQL statistics disabled.");
            if(!active)help+="\n"+comparison;
            results.Children.Clear();
            results.Children.Add(Table(Tr("Tables"),help,labels,weights,
                list.Skip(tablePage*take).Take(take).Select(r=>fields.Select(k=>Cell(r,k)).ToArray()),
                tools:Line(prev,range,next),sort:i=>{
                    tableDesc=i==tableSort?!tableDesc:i!=0;
                    tableSort=i;tablePage=0;Render();
                },sorted:tableSort,descending:tableDesc));
            results.Children.Add(TableAdvice(list));
        }
        search.TextChanged+=(s,e)=>{tableSearch=search.Text;tablePage=0;Render();};
        Render();
        return Stack(Columns(3,Metric(Tr("Tables"),V("tablesN"),Tr("User schemas"),Blue),
            Metric(Tr("Live rows"),V("live"),Tr("PostgreSQL estimate"),Teal),Metric(Tr("Dead tuples"),V("dead"),Tr("Awaiting vacuum"),Violet)),
            toolbar,results,IndexPanel());
    }
    static bool SlowQuery(Row row)=>row.N("avg")>=100;
    enum QueryFilter { All, Slow, Temp, Stats, Top }
    QueryFilter queryFilter;
    const int TotalTimeColumn=4,TempWritesColumn=7;
    int querySort=TotalTimeColumn,queryPage;
    bool fromBenchmark,openTopQuery;
    void OpenBenchQueries(bool writes){
        ResetQueryRange();querySort=writes?TempWritesColumn:TotalTimeColumn;
        queryPage=0;queryDescending=true;queryFilter=QueryFilter.All;
        selectedQuery=querySearch="";
        fromBenchmark=openTopQuery=true;
        SelectPage(4);
    }
    bool queryDescending=true;
    string querySearch="",selectedQuery="";
    static string QueryAction(Row r){
        string op=r.S("op");
        string action=op=="dbstats"?Tr("Database statistics"):op=="tablestats"?Tr("Table statistics"):
            op=="querystats"?Tr("Query statistics"):r.S("fn")=="True"?Tr("Function"):op=="with"?Tr("Compound query"):
            op=="select"?Tr("Read"):op=="insert"?Tr("Insert rows"):op=="delete"?Tr("Delete rows"):
            op=="update"?Tr("Update rows"):op==""?Tr("Unclassified"):op.ToUpperInvariant();
        return action;
    }
    static string QueryObject(Row r){
        string hint=r.S("relation");
        if(hint.StartsWith("public.",StringComparison.Ordinal))hint=hint.Substring(7);
        return hint.Replace('_',' ');
    }
    static string QueryLabel(Row r){
        string hint=QueryObject(r);
        return hint==""?QueryAction(r):hint+" · "+QueryAction(r);
    }
    static string QueryTime(double ms){
        if(ms>=3600000)return Duration(ms/1000);
        if(ms>=60000)return Num(Math.Floor(ms/60000))+" "+Tr("min")+" "+Num(Math.Floor(ms/1000)%60)+" "+Tr("s");
        return ms>=1000?Num(ms/1000," "+Tr("s"),"0.##"):Num(ms," "+Tr("ms"),"0.##");
    }
    UIElement QueryTimeline((Interval frame,Delta v)[] recent){
        var panel=Stack();
        panel.Margin=new Thickness(0,16,0,0);
        if(recent.Length==0){
            panel.Children.Add(WrapText(Tr("SQL.intervals")+"   ·   "+Tr("No sample"),13,Muted));
            return panel;
        }
        double Mean(Delta v)=>v.calls>0?v.ms/v.calls:double.NaN;
        double first=Mean(recent.Last().v),last=Mean(recent[0].v);
        double change=Pct(last-first,first);
        var trend=T("",13,Teal,true);
        if(recent.Length>1&&!double.IsNaN(last)&&!double.IsNaN(first)){
            trend.Text=QueryTime(first)+"   →   "+QueryTime(last);
            if(!double.IsNaN(change))trend.Text+="     "+Num(change," %","+#,0.##;-#,0.##;0");
            trend.Foreground=Paint(change>0?Amber:change<0?Teal:Muted);
            trend.ToolTip=Tr("SQL.trend");
        }
        var caption=Pair(WrapText(Tr("SQL.intervals"),13,Ink,true),trend);
        caption.Margin=new Thickness(0,0,0,8);panel.Children.Add(caption);
        var max=recent.Max(x=>Mean(x.v));
        Grid LineOf(string[] text,bool heading,double average=0){
            var grid=new Grid{Margin=new Thickness(0,3,0,3)};
            double[] widths={2.6,1,2.55,1.15,1.1,1,1.3};
            for(int c=0;c<widths.Length;c++){
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(widths[c],GridUnitType.Star)});
                var label=T(text[c],12,heading||c==0?Muted:c==2?Teal:Ink,!heading&&c==2);
                label.TextAlignment=c==0?TextAlignment.Left:TextAlignment.Right;
                label.ToolTip=text[c];
                FrameworkElement item=label;
                if(c==2&&!heading&&average>=0&&max>0){
                    var rail=new Grid{Height=6,Margin=new Thickness(16,0,10,0),Background=Paint("#EAF0F5")};
                    rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(average/max,GridUnitType.Star)});
                    rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-average/max,GridUnitType.Star)});
                    rail.Children.Add(new Border{Background=Paint(Teal),CornerRadius=new CornerRadius(3)});
                    label.MinWidth=86;
                    item=Pair(rail,label);
                }
                Grid.SetColumn(item,c);grid.Children.Add(item);
            }
            return grid;
        }
        panel.Children.Add(LineOf(new[]{"Time","Calls","Mean time","Peak time","Time spent","Rows","Temporary writes"}.Select(Tr).ToArray(),true));
        foreach(var x in recent){
            var a=x.frame.from.ToLocalTime();var b=x.frame.to.ToLocalTime();
            string time=a.ToString("dd.MM  HH:mm")+" → "+b.ToString(a.Date==b.Date?"HH:mm":"dd.MM HH:mm")+(x.frame.incomplete?" *":"");
            var v=x.v;
            panel.Children.Add(LineOf(new[]{time,Num(v.calls),QueryTime(Mean(v)),QueryTime(v.peak),QueryTime(v.ms),Num(v.rows),Size(v.bytes)},false,Mean(v)));
        }
        if(recent.Any(x=>x.frame.incomplete))panel.Children.Add(WrapText(Tr("Period.gaps"),12,Muted));
        return panel;
    }
    UIElement Queries(){

        bool limited=queryRange!=Profile.AllTime;
        if(limited&&querySummary==null){
            RefreshQueryRange();
            return Card(T(Tr("Queries")+" …",15,Muted));
        }
        Row summary=limited?querySummary:d;
        var comparison=InlineComparison();
        var records=summary.Rows("queries").ToList();
        string Key(Row row)=>row.S("userid")+"/"+row.S("id");
        var fields=new[]{"op","calls","avg","peak","ms","share","rows","spill"};
        var labels=new[]{"Query type","Calls","Mean time","Peak time","Time spent","Time share","Rows","Temporary writes"};
        double Value(Row row,string field)=>field=="share"?Pct(row.N("ms"),summary.N("execMs")):row.N(field);
        string Cell(Row row,string field){
            double n=Value(row,field);
            switch(field){
                case "op":return QueryLabel(row);
                case "avg":case "peak":case "ms":return QueryTime(n);
                case "share":return Num(n," %","0.##");
                case "spill":return Size(n);
                default:return Num(n);
            }
        }
        var results=Stack();
        var search=Entry(new TextBox{Text=querySearch,MaxLength=100,MinWidth=120,ToolTip=Tr("Search")});
        System.Windows.Automation.AutomationProperties.SetName(search,Tr("Search"));
        Border QueryExport(List<Row> scope,bool single){
            DateTime at=limited&&summary.TryGetValue("until",out var boundary)?(DateTime)boundary:
                d.TryGetValue("queryStamp",out var stamp)?(DateTime)stamp:AtUtc(d);
            double observed=summary.N("qAge"),total=summary.N("execMs");
            bool partial=limited?summary.S("partial")=="True":summary.N("qcount")>records.Count;
            int length=queryRange;
            string Build(){
                var buf=new System.Text.StringBuilder();
                string F(double x)=>double.IsNaN(x)||double.IsInfinity(x)?"NA":x.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture);
                buf.AppendLine("Drako Monitor | PostgreSQL | "+Iso(at));
                buf.AppendLine("Window: "+(limited?length+" min":"since statistics reset")+" | observed_s="+F(observed)+
                    " | partial="+partial+" | matching_rows="+scope.Count+" | database_ms="+F(total));
                buf.AppendLine("Check latency, total cost and temporary writes. These are leads, not proven causes. NA = unavailable.");
                var picks=new List<Row>();
                void Pick(Row row){if(row!=null&&!picks.Contains(row)&&picks.Count<5)picks.Add(row);}
                var ranked=scope.OrderByDescending(x=>x.N("ms")).ToArray();
                Pick(ranked.FirstOrDefault());
                Pick(scope.Where(SlowQuery).OrderByDescending(x=>x.N("avg")).FirstOrDefault());
                Pick(scope.Where(x=>x.N("spill")>0).OrderByDescending(x=>x.N("spill")).FirstOrDefault());
                foreach(var row in ranked.Take(5))Pick(row);
                foreach(var r in picks){
                    string id=r.S("id");
                    if(!long.TryParse(id,out _))continue;
                    var reasons=new List<string>();
                    if(ranked.Take(3).Contains(r))reasons.Add("top total time");
                    if(SlowQuery(r))reasons.Add("mean >=100 ms");
                    if(r.N("spill")>0)reasons.Add("temp writes");
                    if(reasons.Count==0)reasons.Add("top 5 total time");
                    buf.AppendLine("ID "+id+" | "+(single?"selected":string.Join(", ",reasons))+" | monitor="+ownQueries.Contains(id));
                    buf.AppendLine("calls="+F(r.N("calls"))+" mean_ms="+F(r.N("avg"))+" peak_ms="+F(r.N("peak"))+
                        " total_ms="+F(r.N("ms"))+" share_pct="+F(Pct(r.N("ms"),total))+" rows="+F(r.N("rows"))+" temp_bytes="+F(r.N("spill")));
                    if(structures.TryGetValue(id,out var pattern)&&!string.IsNullOrEmpty(pattern))
                        buf.AppendLine("Pattern: "+(pattern.Length>360?pattern.Substring(0,360)+"...":pattern));
                }
                return buf.ToString();
            }
            return ExportActions(new Lazy<System.Threading.Tasks.Task<string>>(()=>System.Threading.Tasks.Task.FromResult(Build())),
                "Drako-Queries-"+at.ToString("yyyyMMdd-HHmmss")+"-UTC.txt",false,true);
        }
        bool Statistics(Row r)=>r.S("monitor")=="True"||ownQueries.Contains(r.S("id"));
        var leaders=records.Where(r=>r.N("ms")>0).OrderByDescending(r=>r.N("ms")).ThenBy(Key,StringComparer.Ordinal).Take(3).ToArray();
        double leaderShare=Pct(leaders.Sum(r=>r.N("ms")),summary.N("execMs"));
        var chips=new Dictionary<QueryFilter,Button>();
        bool Match(Row r){
            switch(queryFilter){
                case QueryFilter.Slow:return SlowQuery(r);
                case QueryFilter.Temp:return r.N("spill")>0;
                case QueryFilter.Stats:return Statistics(r);
                case QueryFilter.Top:return leaders.Contains(r);
                default:return true;
            }
        }
        void Render(){
            string term=querySearch.Trim();
            var filtered=records.Where(r=>Match(r)&&(term.Length==0||
                (QueryLabel(r)+" "+r.S("relation")+" "+r.S("op")+" "+r.S("id")).IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0));
            var field=fields[querySort];
            var sorted=querySort==0?
                (queryDescending?filtered.OrderByDescending(QueryLabel):filtered.OrderBy(QueryLabel)):
                filtered.OrderBy(r=>double.IsNaN(Value(r,field))).ThenBy(r=>Value(r,field)*(queryDescending?-1:1));
            var list=sorted.ThenBy(Key,StringComparer.Ordinal).ToList();
            if(openTopQuery&&list.Count>0){
                openTopQuery=false;
                if(Value(list[0],field)>0)selectedQuery=Key(list[0]);
            }
            const int take=12;
            int last=Math.Max(0,(list.Count-1)/take);
            queryPage=Math.Min(last,Math.Max(0,queryPage));
            var previous=Btn("‹",()=>{queryPage--;selectedQuery="";Render();});
            var next=Btn("›",()=>{queryPage++;selectedQuery="";Render();});
            previous.IsEnabled=queryPage>0;next.IsEnabled=queryPage<last;
            System.Windows.Automation.AutomationProperties.SetName(previous,Tr("Previous page"));
            System.Windows.Automation.AutomationProperties.SetName(next,Tr("Next page"));
            int offset=queryPage*take;
            var range=T(list.Count==0?"0":(offset+1)+"–"+Math.Min(offset+take,list.Count)+" / "+list.Count,13,Muted,true);
            range.Margin=new Thickness(10,0,10,0);
            results.Children.Clear();
            if(fromBenchmark){
                var context=WrapText(Tr("Bench.queryScope"),14,Muted);
                context.VerticalAlignment=VerticalAlignment.Center;
                results.Children.Add(Card(Pair(context,Btn("‹  "+Tr("Stress test"),()=>SelectPage(9),true))));
            }
            var values=new List<string[]>();
            var actions=new Dictionary<string[],Action>();
            var data=new Dictionary<string[],Row>();
            foreach(var row in list.Skip(offset).Take(take)){
                var cells=fields.Select(k=>Cell(row,k)).ToArray();
                string id=Key(row);
                values.Add(cells);
                data[cells]=row;
                actions[cells]=()=>{selectedQuery=selectedQuery==id?"":id;Render();};
            }
            void StyleRow(string[] cells,Grid grid,Button button){
                var row=data[cells];
                bool open=selectedQuery==Key(row);
                string number=row.S("id"),name=QueryObject(row);
                var caption=T(name==""?QueryAction(row):name,13,Ink,true);
                caption.ToolTip=row.S("relation")==""?QueryAction(row):row.S("relation");
                var sub=T((name==""?"":QueryAction(row)+"   ·   ")+"#"+number.Substring(Math.Max(0,number.Length-5)),12,Muted);
                sub.Margin=new Thickness(0,3,0,0);
                var caret=T(open?"⌄":"›",17,open?Teal:Muted,true);
                caret.Width=23;
                var marker=Line(caret);
                if(Statistics(row)){
                    var icon=Symbol("PostgreSQL",16,Violet);
                    icon.Margin=new Thickness(0,0,7,0);icon.ToolTip=Tr("SQL.statsHint");
                    marker.Children.Add(icon);
                }
                var title=Pair(marker,Stack(caption,sub));
                title.ColumnDefinitions[0].Width=GridLength.Auto;
                title.ColumnDefinitions[1].Width=new GridLength(1,GridUnitType.Star);
                title.Margin=new Thickness(3,2,8,2);
                grid.Children.RemoveAt(0);
                grid.Children.Add(title);
                foreach(var text in grid.Children.OfType<TextBlock>()){
                    int col=Grid.GetColumn(text);
                    if(col==querySort){text.Foreground=Paint(Teal);text.FontWeight=FontWeights.SemiBold;}
                    if(col==2&&SlowQuery(row)){
                        text.Foreground=Paint(Amber);text.FontWeight=FontWeights.SemiBold;
                        text.ToolTip=Tr("Slow queries")+" ≥ 100 "+Tr("ms");
                    }
                    if(col==7&&row.N("spill")>0){
                        text.Foreground=Paint(Violet);text.FontWeight=FontWeights.SemiBold;
                        text.ToolTip=Tr("Column.Temporary writes");
                    }else if(col==7&&row.N("spill")==0)text.Foreground=Paint(Muted);
                }
                var share=grid.Children.OfType<TextBlock>().Single(t=>Grid.GetColumn(t)==5);
                grid.Children.Remove(share);
                double part=Value(row,"share");
                var rail=new Grid{Height=4,Margin=new Thickness(10,4,3,0)};
                if(!double.IsNaN(part)){
                    part=Math.Max(0,Math.Min(100,part));
                    rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(part,GridUnitType.Star)});
                    rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(100-part,GridUnitType.Star)});
                    var track=new Border{Background=Paint("#EAF0F5"),CornerRadius=new CornerRadius(2)};
                    Grid.SetColumnSpan(track,2);
                    rail.Children.Add(track);
                    rail.Children.Add(new Border{Background=Paint(Teal),CornerRadius=new CornerRadius(2)});
                }
                var fraction=Stack(share,rail);
                fraction.VerticalAlignment=VerticalAlignment.Center;
                Grid.SetColumn(fraction,5);grid.Children.Add(fraction);
                var normal=open?Paint("#D9F4ED"):values.IndexOf(cells)%2==0?Paint("#F5F8FB"):System.Windows.Media.Brushes.Transparent;
                button.Background=normal;
                button.Margin=new Thickness(0,0,0,3);
                button.ToolTip=cells[0]+"   ·   "+number;
                button.MouseEnter+=(sender,e)=>{button.Opacity=1;button.Background=Paint("#D9F4ED");};
                button.MouseLeave+=(sender,e)=>button.Background=normal;
            }
            UIElement Detail(string[] cells){
                var row=data[cells];
                if(selectedQuery!=Key(row))return null;
                string id=row.S("id");
                string op=row.S("op");
                string title=op=="tablestats"?Tr("SQL.tables"):op=="dbstats"?Tr("SQL.database"):
                    op=="querystats"?Tr("SQL.queries"):QueryAction(row);
                if(row.S("relation")!="")title+="   ·   "+row.S("relation");
                var identity=Heading(title,"Queries",15);
                identity.ToolTip=Tr("Query ID")+"   "+id;
                double share=Value(row,"share");
                string insight=double.IsNaN(share)?Tr("Query ID")+"   "+id:
                    string.Format(Tr("SQL.share"),Num(share," %","0.##"),Num(row.N("calls")));
                if(row.N("spill")>0)insight+="   ·   "+Tr("Temporary writes")+"  "+Size(row.N("spill"));
                var header=Pair(Stack(identity,WrapText(insight,13,Muted)),QueryExport(new List<Row>{row},true));
                var facts=Stack(header);
                var until=limited&&summary.TryGetValue("until",out var boundary)?(DateTime)boundary:DateTime.UtcNow;
                var since=limited?until.AddMinutes(-queryRange):DateTime.MinValue;
                var recent=Window(since,until).Reverse()
                    .Select(f=>(frame:f,changes:f.values.Where(v=>v.id==id).ToArray()))
                    .Where(x=>x.changes.Length>0).Take(5)
                    .Select(x=>(x.frame,v:MergeDelta(x.changes))).ToArray();
                facts.Children.Add(QueryTimeline(recent));
                var number=T(Tr("Query ID")+"   "+id,12,Muted);
                number.Margin=new Thickness(0,9,0,0);
                facts.Children.Add(number);
                return new Border{Child=facts,Background=Paint(Bg),CornerRadius=new CornerRadius(10),
                    Padding=new Thickness(18,14,18,12),Margin=new Thickness(0,1,0,10)};
            }
            var help=limited?(!(summary.N("qAge")>0)?Tr("Period.missing"):summary.S("partial")=="True"?Tr("Period.gaps"):""):"";
            if(!limited&&N("qcount")>records.Count)help+="  "+Tr("Queries by total time")+"  "+records.Count+" / "+V("qcount");
            var tools=Line(previous,range,next);
            if(leaders.Length>0&&!double.IsNaN(leaderShare)){
                var top=Btn(string.Format(Tr("SQL.top"),leaders.Length,Percent(leaderShare)),
                    ()=>Filter(queryFilter==QueryFilter.Top?QueryFilter.All:QueryFilter.Top),queryFilter==QueryFilter.Top);
                top.ToolTip=Tr("SQL.topHint");
                top.Margin=new Thickness(0,0,14,0);
                tools.Children.Insert(0,top);
            }
            results.Children.Add(Table(Tr("Queries"),help,labels,
                new[]{3.55,1.2,1.4,1.22,1.42,1.08,1.04,1.1},values,tools:tools,
                customHeading:comparison.AttachHeader(),filters:comparison.AttachDetails(),
                sort:i=>{openTopQuery=false;queryDescending=i==querySort?!queryDescending:i!=0;querySort=i;queryPage=0;selectedQuery="";Render();},
                sorted:querySort,descending:queryDescending,actions:actions,actionHint:"Query hint",styleRow:StyleRow,detail:Detail));
            if(list.Count>0)results.Children.Add(Pair(Heading(Tr("SQL.report"),"saved",14),QueryExport(list,false)));
        }
        void Filter(QueryFilter choice,bool clearSearch=false){
            comparison.Collapse();
            openTopQuery=false;queryFilter=choice;queryPage=0;selectedQuery="";
            foreach(var pair in chips){
                bool active=pair.Key==choice;
                pair.Value.Background=Paint(active?"#D9F4ED":Bg);
                pair.Value.Foreground=Paint(active?Teal:Muted);
            }
            if(choice==QueryFilter.Top){querySort=TotalTimeColumn;queryDescending=true;}
            if((clearSearch||choice==QueryFilter.Top)&&search.Text.Length>0){
                search.Clear(); // TextChanged renders the new filter once.
                return;
            }
            Render();
        }
        Button Chip(string label,QueryFilter choice,string hint){
            var button=Btn(label,()=>Filter(choice),queryFilter==choice);
            button.ToolTip=hint;
            return chips[choice]=button;
        }
        var filters=new WrapPanel();
        filters.Children.Add(Chip(Tr("All"),QueryFilter.All,Tr("Queries")));
        filters.Children.Add(Chip(Tr("SQL.slow")+" ≥ 100 "+Tr("ms"),QueryFilter.Slow,Tr("Slow queries")));
        filters.Children.Add(Chip(Tr("Temporary writes"),QueryFilter.Temp,Tr("Column.Temporary writes")));
        filters.Children.Add(Chip(Tr("SQL.stats"),QueryFilter.Stats,Tr("SQL.statsHint")));

        var searchBox=Pair(T(Tr("Search")+"   ",13,Muted),search);
        searchBox.ColumnDefinitions[0].Width=GridLength.Auto;
        searchBox.ColumnDefinitions[1].Width=new GridLength(1,GridUnitType.Star);
        searchBox.Margin=new Thickness(12,0,0,0);
        var toolbar=Pair(filters,searchBox);
        toolbar.ColumnDefinitions[1].Width=new GridLength(1,GridUnitType.Star);
        toolbar.ColumnDefinitions[0].Width=new GridLength(2.8,GridUnitType.Star);
        toolbar.Margin=new Thickness(6);
        search.TextChanged+=(s,e)=>{openTopQuery=false;querySearch=search.Text;queryPage=0;selectedQuery="";Render();};
        Render();
        // Use the exact rows this table can show. Cumulative data can be capped at 5,000.
        int visibleSlow=records.Count(SlowQuery);
        double totalSlow=summary.N("slowN");
        string slowCount=double.IsNaN(totalSlow)?Num(totalSlow):Num(visibleSlow);
        if(totalSlow>visibleSlow)slowCount+=" / "+Num(totalSlow);
        var slowCard=Btn("",()=>Filter(QueryFilter.Slow,true),stretch:true);
        slowCard.Height=double.NaN;slowCard.Margin=slowCard.Padding=new Thickness(0);
        slowCard.Background=System.Windows.Media.Brushes.Transparent;
        slowCard.Content=Metric(Tr("Slow queries"),slowCount,Tr("Share of execution time")+" · "+Percent(summary.N("slowShare")),Amber);
        slowCard.ToolTip=Tr("SQL.slow")+" ≥ 100 "+Tr("ms");
        slowCard.IsEnabled=!double.IsNaN(totalSlow);
        System.Windows.Automation.AutomationProperties.SetName(slowCard,Tr("Slow queries")+" · "+slowCount);
        string coverage=limited?QueryCoverage():Tr("Cumulative statistics");
        return Stack(Columns(4,
            Metric(Tr("Distinct queries"),Num(summary.N("qcount")),Tr("Over")+" "+Duration(summary.N("qAge")),Violet),
            Metric(Tr("Calls"),Num(summary.N("calls")),coverage,Blue),
            Metric(Tr("Average time"),QueryTime(summary.N("execMs")/summary.N("calls")),Tr("Execution time only"),Teal),
            slowCard),
            toolbar,results);
    }
    UIElement Services(){
        var containers=d.Rows("containers").OrderByDescending(x=>x.S("status")=="running").ThenByDescending(x=>x.N("mem")).ToList();
        return Stack(Columns(3,Facts(Tr("Services"),"Nginx",State(d.S("nginx")),"PostgreSQL",State(d.S("postgres")),Tr("Running containers"),d.ContainsKey("containers")?containers.Count(x=>x.S("status")=="running").ToString():"—"),
            Facts(Tr("Backups"),Tr("Timer"),State(d.S("backup")),Tr("Service result"),State(d.S("backupResult")),Tr("WAL archive age"),Duration(N("archiveAge"))),
            Facts(Tr("Last interval"),Tr("Nginx requests"),V("http"),Tr("4xx errors"),V("bad"),Tr("5xx errors"),V("error"))),
            Table(Tr("Containers"),Tr("100% CPU equals one core. Memory includes cache. Stopped containers may be from older releases."),
            new[]{"Name","Status","CPU","Memory","Restarts"},new double[]{3.6,1.5,1.1,1.25,1.25},containers.Select(x=>new[]{x.S("name"),State(x.S("status")),Percent(x.N("cpu")),Size(x.N("mem")),x.S("restarts")})));
    }
}
