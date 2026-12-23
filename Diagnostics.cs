using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    static DateTime AtUtc(Row r)=>r!=null&&r.TryGetValue("timestamp",out var t)&&t is DateTime dt?dt:DateTime.MinValue;
    static string Iso(DateTime t)=>t==DateTime.MinValue?null:t.ToUniversalTime().ToString("O");
    static string StampUtc(Row r)=>Iso(AtUtc(r));
    bool Stale(Row r)=>fresh||!feed.Live||feed.Stopping||DateTime.UtcNow-AtUtc(r)>TimeSpan.FromSeconds(25);
    bool SafeLoad=>!Stale(latestRow)&&latestRow.N("cpu")<80&&latestRow.N("ramPct")<90&&
        latestRow.N("ioBusy")<90&&latestRow.N("waiting")==0&&latestRow.N("load1")<latestRow.N("cores");
    static object Finite(double x)=>double.IsNaN(x)||double.IsInfinity(x)?null:(object)Math.Round(x,6);
    sealed class Delta {
        public string id;
        public double calls,ms,rows,bytes,peak,upper;
        public bool monitor;
        public object View(double sum,string preview)=>new{queryId=id,preview,monitor,calls,totalMs=Finite(ms),
            meanMs=Finite(ms/calls),maxMs=Finite(peak),maxUpperBoundMs=Finite(upper),rows,tempBytes=bytes,sharePct=Finite(100*ms/sum)};
    }
    sealed class Interval {
        public DateTime from,to;
        public bool incomplete;
        public Delta[] values;
    }
    readonly List<Interval> intervals=new List<Interval>();
    readonly Dictionary<string,string> structures=new Dictionary<string,string>();
    readonly Dictionary<string,Row> reportStats=new Dictionary<string,Row>();
    readonly List<Row> testHistory=new List<Row>();
    void RecordTestHost(Row r){
        if(!(r.N("cpu")>=0))return;
        var t=AtUtc(r);
        if(testHistory.Count>0&&(t-AtUtc(testHistory.Last())).TotalSeconds<1)return;
        var point=new Row{{"timestamp",t}};
        foreach(var k in sources.Take(6))point[k]=r.N(k);
        testHistory.Add(point);
        testHistory.RemoveAll(x=>AtUtc(x)<t.AddDays(-1));
    }
    Row baseline;
    void ResetDiagnostics(){intervals.Clear();testHistory.Clear();structures.Clear();baseline=null;}
    void RecordCounters(Row now){
        if(baseline!=null&&(baseline.N("qEpoch")!=now.N("qEpoch")||baseline.S("database")!=now.S("database")))ResetDiagnostics();
        if(now.TryGetValue("shapes",out var obj)&&obj is Row shapes)
            foreach(var pair in shapes)structures[pair.Key]=pair.Value as string;
        now.Remove("shapes");
        var prev=baseline;
        baseline=now;
        if(prev==null)return;
        var frame=new Interval{from=AtUtc(prev),to=AtUtc(now),incomplete=now.N("qcount")>5000};
        if(frame.to<=frame.from)return;
        string Key(Row x)=>x.S("userid")+"/"+x.S("id");
        var old=prev.Rows("queries").ToDictionary(Key);
        var changes=new List<Delta>();
        foreach(var r in now.Rows("queries")){
            if(!old.TryGetValue(Key(r),out var b)){frame.incomplete=true;continue;}
            old.Remove(Key(r));
            double Diff(string k)=>r.N(k)-b.N(k);
            double calls=Diff("calls"),ms=Diff("ms");
            if(calls<0||ms<0||Diff("rows")<0||Diff("spill")<0||Diff("peak")<0){frame.incomplete=true;continue;}
            if(calls==0)continue;
            changes.Add(new Delta{id=r.S("id"),calls=calls,ms=ms,rows=Diff("rows"),bytes=Diff("spill"),
                peak=calls==1?ms:Diff("peak")>0?r.N("peak"):double.NaN,upper=Math.Min(ms,r.N("peak")),monitor=r.S("monitor")=="True"});
        }
        frame.incomplete|=old.Count>0;
        frame.values=changes.ToArray();
        intervals.Add(frame);
        intervals.RemoveAll(x=>x.to<frame.to.AddDays(-1));
        if(structures.Count>6000){
            var live=new HashSet<string>(now.Rows("queries").Select(r=>r.S("id")));
            foreach(var id in structures.Keys.Where(k=>!live.Contains(k)).ToArray())structures.Remove(id);
        }
    }
    static Delta MergeDelta(IEnumerable<Delta> group){
        var a=group.ToArray();
        var known=a.Where(v=>!double.IsNaN(v.peak)).Select(v=>v.peak).DefaultIfEmpty(-1).Max();
        var upper=a.Max(v=>v.upper);
        return new Delta{id=a[0].id,calls=a.Sum(v=>v.calls),ms=a.Sum(v=>v.ms),rows=a.Sum(v=>v.rows),bytes=a.Sum(v=>v.bytes),
            monitor=a.Any(v=>v.monitor),peak=known>=upper-1e-8?known:double.NaN,upper=upper};
    }
    static readonly string[] sources="cpu ramPct diskPct ioBusy rdRate wrRate clients active waiting apiAvg apiPeak".Split(' ');
    static readonly string[] units="cpuPct memoryPct diskUsedPct diskBusyPct readBytesSec writeBytesSec dbConnections activeSessions waitingLocks apiResponseMs apiPeakMs".Split(' ');
    static Row Summarize(IEnumerable<Row> rows,bool hostOnly=false){
        var list=rows.ToArray();
        var data=new Row{{"sampleCount",list.Length}};
        for(int i=0;i<(hostOnly?6:sources.Length);i++){
            var nums=list.Select(x=>x.N(sources[i])).Where(x=>!double.IsNaN(x)).DefaultIfEmpty(double.NaN).ToArray();
            data[units[i]]=Finite(sources[i]=="apiPeak"?nums.Max():nums.Average());
            if(sources[i]!="apiPeak")data["max"+char.ToUpperInvariant(units[i][0])+units[i].Substring(1)]=Finite(nums.Max());
        }
        return data;
    }
    Row ReportStats(){
        var data=Summarize(loadSamples,true);
        data["snapshotUtc"]=Iso(DateTime.UtcNow);
        data["scenario"]=MonitorMcp.Profiles[runMix];data["seconds"]=runSeconds;data["actions"]=runSize;data["complete"]=BenchmarkComplete;
        foreach(var stage in benchSteps){
            var prefix="c"+stage.S("clients");
            data[prefix+"ActionsSec"]=Finite(stage.N("aps"));
            data[prefix+"P95Ms"]=Finite(stage.N("p95"));
        }
        data["queueP95Ms"]=Finite(burstResult.N("p95"));
        return data;
    }
    static object CompareValues(Row a,Row b){
        var diff=new Row();
        foreach(var key in a.Keys.Intersect(b.Keys)){
            double x=a.N(key),y=b.N(key);
            if(double.IsNaN(x)||double.IsNaN(y))continue;
            diff[key]=new{delta=Finite(y-x),changePct=x==0?null:Finite(100*(y-x)/x)};
        }
        return new{before=a,after=b,diff};
    }
    string DiagnosticCall(string name,Row args,JavaScriptSerializer json){
        const string invalid="Error: Unsupported tool or arguments.";
        bool Only(params string[] allowed)=>args.Keys.All(k=>allowed.Contains(k));
        int NumArg(string k,int fallback)=>!args.TryGetValue(k,out var v)?fallback:v is int n?n:-1;
        DateTime End(string k,DateTime fallback)=>!args.ContainsKey(k)?fallback:
            args.S(k).EndsWith("Z",StringComparison.Ordinal)&&DateTime.TryParse(args.S(k),CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal|DateTimeStyles.AssumeUniversal,out var t)?t:DateTime.MinValue;
        int period=NumArg("periodMinutes",60),offset=NumArg("offset",0),step=NumArg("stepSeconds",60);
        if((period!=5&&period!=60&&period!=1440)||offset<0||offset>100000||step<10||step>3600)return invalid;
        bool query=name=="monitor_queries"||name=="monitor_query";
        var sample=query?baseline:latestRow;
        if((name=="monitor_history"||name=="monitor_compare")&&AtUtc(testHistory.LastOrDefault())>AtUtc(sample))
            sample=testHistory.Last();
        var stamp=AtUtc(sample);
        var end=End("endUtc",stamp==DateTime.MinValue?DateTime.UtcNow:stamp);
        if(end.Year<2000||end>DateTime.UtcNow.AddMinutes(1))return invalid;
        var start=end.AddMinutes(-period);
        var result=new Row{{"snapshotUtc",Iso(stamp)},{"stale",query?fresh||!feed.Live||DateTime.UtcNow-stamp>TimeSpan.FromSeconds(150):Stale(sample)}};
        void Page(IEnumerable<object> items){
            var a=items.Skip(offset).Take(21).ToArray();
            result["items"]=a.Take(20).ToArray();
            result["nextOffset"]=a.Length>20?(object)(offset+20):null;
        }
        IEnumerable<Row> Range(DateTime stop)=>history.Concat(testHistory).Where(r=>AtUtc(r)>stop.AddMinutes(-period)&&AtUtc(r)<=stop);
        if(name=="monitor_activity"&&Only("offset")){
            result["oldestTransactionSec"]=Finite(sample.N("oldest"));
            result["available"]=sample!=null&&sample.ContainsKey("activity");
            Page(sample.Rows("activity").Select(x=>new{pid=x.N("pid"),queryId=x.S("id"),preview=structures.TryGetValue(x.S("id"),out var pat)&&pat!=null?pat.Substring(0,Math.Min(180,pat.Length)):null,active=x.S("active")=="True",
                durationMs=Finite(x.N("duration")),transactionMs=Finite(x.N("transaction")),blockingPids=x["blockers"]}));
        }else if(name=="monitor_compare"){
            Row a,b;
            if(Only("beforeRunId","afterRunId")&&args.Count==2){
                if(!reportStats.TryGetValue(args.S("beforeRunId"),out a)||!reportStats.TryGetValue(args.S("afterRunId"),out b))return "Error: Unknown report.";
                result["snapshotUtc"]=b["snapshotUtc"];result["stale"]=false;
                result["sameScenario"]=a.S("scenario")==b.S("scenario")&&a.N("seconds")==b.N("seconds")&&a.N("actions")==b.N("actions");
            }else if(Only("periodMinutes","beforeEndUtc","afterEndUtc")){
                var right=End("afterEndUtc",end);
                if(right.Year<2000||right>DateTime.UtcNow.AddMinutes(1))return invalid;
                var left=End("beforeEndUtc",right.AddMinutes(-period));
                if(left.Year<2000||left>DateTime.UtcNow.AddMinutes(1))return invalid;
                a=Summarize(Range(left));b=Summarize(Range(right));
                a["endUtc"]=Iso(left);b["endUtc"]=Iso(right);result["periodMinutes"]=period;
            }else return invalid;
            result["comparison"]=CompareValues(a,b);
        }else if(name=="monitor_history"&&Only("periodMinutes","endUtc","stepSeconds","offset")){
            result["startUtc"]=Iso(start);result["endUtc"]=Iso(end);result["stepSeconds"]=step;
            Page(Range(end).GroupBy(r=>(int)Math.Ceiling((AtUtc(r)-start).TotalSeconds/step)-1).OrderBy(g=>g.Key)
                .Select(g=>new{startUtc=Iso(start.AddSeconds(g.Key*step)),metrics=Summarize(g)}));
        }else if(query){
            var frames=intervals.Where(x=>x.from>=start&&x.to<=end).ToArray();
            result["endUtc"]=Iso(end);result["startUtc"]=Iso(start);
            result["coveredFromUtc"]=Iso(frames.FirstOrDefault()?.from??DateTime.MinValue);
            result["coveredToUtc"]=Iso(frames.LastOrDefault()?.to??DateTime.MinValue);
            result["partial"]=frames.Length==0||frames[0].from>start||frames.Any(f=>f.incomplete)||frames.Last().to<end;
            string Shape(string k)=>structures.TryGetValue(k,out var s)?s:null;
            if(name=="monitor_queries"&&Only("periodMinutes","endUtc","offset","sort")){
                var sort=args.ContainsKey("sort")?args.S("sort"):"totalMs";
                if(sort!="totalMs"&&sort!="meanMs"&&sort!="calls")return invalid;
                var rows=frames.SelectMany(x=>x.values).GroupBy(x=>x.id).Select(x=>MergeDelta(x)).ToArray();
                double sum=rows.Sum(x=>x.ms);
                Page(rows.OrderByDescending(x=>sort=="calls"?x.calls:sort=="meanMs"?x.ms/x.calls:x.ms).ThenBy(x=>x.id)
                    .Select(x=>{string s=Shape(x.id);return x.View(sum,s?.Length>180?s.Substring(0,180):s);}));
            }else if(name=="monitor_query"&&Only("queryId","periodMinutes","endUtc","offset","textOffset")){
                var k=args.S("queryId");int pos=NumArg("textOffset",0);
                if(!long.TryParse(k,out _)||pos<0)return invalid;
                string sql=Shape(k);
                if(pos>(sql?.Length??0))return invalid;
                result["queryId"]=k;
                result["sqlShape"]=sql?.Substring(pos,Math.Min(8000,sql.Length-pos));
                result["nextTextOffset"]=sql?.Length>pos+8000?(object)(pos+8000):null;
                Page(frames.Select(f=>new{f,values=f.values.Where(x=>x.id==k).ToArray()}).Where(g=>g.values.Length>0)
                    .Select(g=>new{fromUtc=Iso(g.f.from),toUtc=Iso(g.f.to),metrics=MergeDelta(g.values).View(g.f.values.Sum(x=>x.ms),null)}));
            }else return invalid;
        }else return invalid;
        return json.Serialize(result);
    }
}
