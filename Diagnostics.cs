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
    bool Unseen=>!IsVisible||WindowState==System.Windows.WindowState.Minimized;
    // The archive arrives every minute even when the window is hidden. The other readings then come less often.
    TimeSpan QueryLimit=>TimeSpan.FromSeconds(feed.Quiet&&serverFrames.Count==0?390:150);
    bool Outdated(Row r,string key,int quiet)=>Stale(r)||!(r.N(key)>=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-(feed.Quiet?quiet:150));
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
    readonly SortedDictionary<DateTime,Interval> serverFrames=new SortedDictionary<DateTime,Interval>();
    readonly HashSet<string> ownQueries=new HashSet<string>();
    bool loadingFrames;
    int archivedChanges;
    void ImportQueryFrames(Row data){
        loadingFrames=data.S("queryLoading")=="True";
        static object[] ArrayOf(object v)=>((System.Collections.IEnumerable)v).Cast<object>().ToArray();
        static double Number(object v)=>v==null?double.NaN:Convert.ToDouble(v,CultureInfo.InvariantCulture);
        static DateTime Time(object v)=>DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(v)).UtcDateTime;
        try{
            foreach(var item in (System.Collections.IEnumerable)data["queryFrames"]){
                var parts=ArrayOf(item);
                var frame=new Interval{from=Time(parts[0]),to=Time(parts[1]),incomplete=(bool)parts[2]};
                if(frame.to<=frame.from||frame.to> DateTime.UtcNow.AddMinutes(2)||serverFrames.ContainsKey(frame.to))continue;
                var list=new List<Delta>();
                foreach(var raw in (System.Collections.IEnumerable)parts[3]){
                    var a=ArrayOf(raw);
                    if(a.Length!=7||!(a[0] is string id)||!long.TryParse(id,out _))continue;
                    list.Add(new Delta{id=id,calls=Number(a[1]),ms=Number(a[2]),rows=Number(a[3]),bytes=Number(a[4]),
                        peak=Number(a[5]),upper=Number(a[6]),monitor=ownQueries.Contains(id)});
                }
                frame.values=list.ToArray();
                serverFrames[frame.to]=frame;
                archivedChanges+=list.Count;
                while(serverFrames.Count>0&&(serverFrames.First().Key<DateTime.UtcNow.AddHours(-49)||archivedChanges>500000)){
                    var first=serverFrames.First();
                    archivedChanges-=first.Value.values.Length;
                    serverFrames.Remove(first.Key);
                }
            }
        }catch(Exception){loadingFrames=true;}
        finally{data.Remove("queryFrames");}
    }
    static DateTime QueryTime(Row sample)=>sample.N("queryAt")>0&&sample.N("queryAt")<253402300800?
        DateTimeOffset.FromUnixTimeSeconds((long)sample.N("queryAt")).UtcDateTime:AtUtc(sample);
    DateTime QueryStamp=>serverFrames.Count>0?serverFrames.Last().Key:QueryTime(baseline);
    Interval[] Window(DateTime start,DateTime end){
        // Never count the same calls twice. On upgraded servers use only the authoritative minute series.
        IEnumerable<Interval> source=serverFrames.Count==0?intervals:serverFrames.Values;
        return source.Where(x=>x.from>=start&&x.to<=end).ToArray();
    }
    static bool Incomplete(Interval[] frames,DateTime start,DateTime end)=>
        frames.Length==0||frames[0].from>start||frames.Last().to<end||frames.Any(f=>f.incomplete)||
        frames.Skip(1).Where((f,i)=>frames[i].to!=f.from).Any();
    void CompareQueries(Row result,DateTime left,DateTime right,int period,string id,int offset){
        var prior=Window(left.AddMinutes(-period),left);
        var current=Window(right.AddMinutes(-period),right);
        result["beforePartial"]=Incomplete(prior,left.AddMinutes(-period),left);
        result["afterPartial"]=Incomplete(current,right.AddMinutes(-period),right);
        result["beforeObservedSeconds"]=prior.Sum(f=>(f.to-f.from).TotalSeconds);
        result["afterObservedSeconds"]=current.Sum(f=>(f.to-f.from).TotalSeconds);
        result["querySnapshotUtc"]=Iso(QueryStamp);
        result["queryStale"]=fresh||!feed.Live||DateTime.UtcNow-QueryStamp>QueryLimit;
        result["querySource"]=serverFrames.Count==0?"session":"server";
        result["queryLoading"]=loadingFrames;
        Dictionary<string,Delta> Totals(Interval[] frames)=>frames.SelectMany(f=>f.values)
            .Where(x=>id==""||id==x.id).GroupBy(x=>x.id).ToDictionary(g=>g.Key,g=>MergeDelta(g));
        var a=Totals(prior);var b=Totals(current);
        double sumA=a.Values.Sum(d=>d.ms),sumB=b.Values.Sum(d=>d.ms);
        Row Metrics(Dictionary<string,Delta> map,string key){
            if(!map.TryGetValue(key,out var d))return null;
            return new Row{{"calls",d.calls},{"totalMs",Finite(d.ms)},{"meanMs",Finite(d.ms/d.calls)},
                {"maxMs",Finite(d.peak)},{"sharePct",Finite(100*d.ms/(map==a?sumA:sumB))},{"tempBytes",d.bytes},{"rows",d.rows}};
        }
        var page=a.Keys.Union(b.Keys).OrderByDescending(k=>Math.Max(a.TryGetValue(k,out var x)?x.ms:0,
            b.TryGetValue(k,out var y)?y.ms:0)).ThenBy(k=>k).Skip(offset).Take(21).ToArray();
        result["queries"]=page.Take(20).Select(k=>{
            Row x=Metrics(a,k),y=Metrics(b,k);
            return new{queryId=k,monitor=ownQueries.Contains(k),before=x,after=y,
                diff=x==null||y==null?null:Differences(x,y)};
        }).ToArray();
        result["nextOffset"]=page.Length>20?(object)(offset+20):null;
    }
    Row baseline;
    void ResetDiagnostics(){ResetQueryRange();lastComparison=null;periodBar=null;comparingQueries=false;comparisonGeneration++;serverFrames.Clear();archivedChanges=0;loadingFrames=false;ownQueries.Clear();intervals.Clear();testHistory.Clear();structures.Clear();baseline=null;}
    void RecordCounters(Row now){
        if(baseline!=null&&(!baseline.N("qEpoch").Equals(now.N("qEpoch"))||baseline.S("database")!=now.S("database"))){
            // Invalidate both the display and an outstanding archive response.
            queryRevision++;querySummary=null;lastComparison=null;comparisonGeneration++;
            selectedQuery="";queryPage=0;intervals.Clear();structures.Clear();ownQueries.Clear();
            if(baseline.S("database")!=now.S("database")){serverFrames.Clear();archivedChanges=0;loadingFrames=false;}
            baseline=null;
        }
        foreach(var q in now.Rows("queries"))if(q.S("monitor")=="True")ownQueries.Add(q.S("id"));
        if(now.TryGetValue("shapes",out var obj)&&obj is Row shapes)
            foreach(var pair in shapes)structures[pair.Key]=pair.Value as string;
        now.Remove("shapes");
        var prev=baseline;
        baseline=now;
        if(prev==null)return;
        var frame=new Interval{from=QueryTime(prev),to=QueryTime(now),incomplete=now.N("qcount")>5000};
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
    static Row Summarize(IEnumerable<Row> rows,bool hostOnly=false,bool historyMetrics=false){
        var list=rows.ToArray();
        var data=new Row{{"sampleCount",list.Length}};
        for(int i=0;i<(hostOnly?6:sources.Length);i++){
            var nums=list.Select(x=>x.N(sources[i])).Where(x=>!double.IsNaN(x)).DefaultIfEmpty(double.NaN).ToArray();
            data[units[i]]=Finite(sources[i]=="apiPeak"?nums.Max():nums.Average());
            if(sources[i]!="apiPeak")data["max"+char.ToUpperInvariant(units[i][0])+units[i].Substring(1)]=Finite(nums.Max());
        }
        if(historyMetrics){
            foreach(var pair in historyFields){
                var nums=list.Select(x=>x.N(pair.Key)).Where(x=>!double.IsNaN(x)).ToArray();
                data[pair.Value]=nums.Length==0?null:Finite(nums.Average());
                data["max"+char.ToUpperInvariant(pair.Value[0])+pair.Value.Substring(1)]=nums.Length==0?null:Finite(nums.Max());
            }
            data["sessionSamples"]=list.Count(x=>Finite(x.N("clients"))!=null);
        }
        return data;
    }
    static readonly Dictionary<string,string> historyFields=new Dictionary<string,string>{
        {"idle","idleSessions"},{"idleTx","idleInTransaction"},{"clusterClients","clusterConnections"},
        {"limit","clusterLimit"},{"tps","transactionsSec"},{"cache","cacheHitPct"},{"dbSize","databaseBytes"},
        {"rxRate","rxBytesSec"},{"txRate","txBytesSec"},{"rps","requestsSec"},{"cpuWait","ioWaitPct"},
        {"diskFree","diskFreeBytes"},{"avail","availableBytes"},{"walRate","walBytesSec"},{"tempRate","tempBytesSec"}
    };
    Row ReportStats(){
        var data=Summarize(loadSamples,true);
        foreach(var metric in new[]{("linuxCached","linuxCachedBytes"),("linuxBuffers","linuxBuffersBytes"),("dirty","dirtyBytes"),
            ("swapUsed","swapUsedBytes"),("cpuWait","ioWaitPct"),("steal","stealPct"),("opsRate","diskOpsSec"),
            ("rxRate","rxBytesSec"),("txRate","txBytesSec"),("runQueue","runnableTasks")}){
            var values=loadSamples.Select(r=>r.N(metric.Item1)).Where(v=>!double.IsNaN(v)).ToArray();
            if(values.Length==0)continue;
            data[metric.Item2+"Mean"]=Finite(values.Average());
            data[metric.Item2+"Peak"]=Finite(values.Max());
        }
        data["snapshotUtc"]=Iso(DateTime.UtcNow);
        data["scenario"]=MonitorMcp.Profiles[runMix];data["seconds"]=runSeconds;data["actions"]=runSize;data["complete"]=BenchmarkComplete;
        foreach(var stage in benchSteps){
            var prefix="c"+stage.S("clients");
            data[prefix+"SpanSec"]=Finite(stage.N("span"));
            data[prefix+"ActionsSec"]=Finite(stage.N("aps"));
            data[prefix+"P95Ms"]=Finite(stage.N("p95"));
            if(Realistic(runMix)){
                data[prefix+"Factor"]=Finite(stage.N("factor"));
                data[prefix+"Target"]=Finite(stage.N("target"));
                data[prefix+"Errors"]=Finite(stage.N("errors"));
            }
        }
        foreach(var s in benchSteps)data["c"+s.S("clients")+"CacheHitPct"]=Finite(s.N("benchHitPct"));
        data["queueSpanSec"]=Finite(burstResult.N("span"));
        data["queueP95Ms"]=Finite(burstResult.N("p95"));
        return data;
    }
    static bool SameRunSettings(Row a,Row b)=>a.S("scenario")==b.S("scenario")&&a.N("seconds")==b.N("seconds")&&a.N("actions")==b.N("actions");
    static object RelativeChange(double x,double y)=>x==0?null:Finite(100*(y-x)/x);
    static Row Differences(Row a,Row b){
        var diff=new Row();
        foreach(var key in a.Keys.Intersect(b.Keys)){
            double x=a.N(key),y=b.N(key);
            if(double.IsNaN(x)||double.IsNaN(y))continue;
            diff[key]=new{delta=Finite(y-x),changePct=RelativeChange(x,y)};
        }
        return diff;
    }
    static object CompareValues(Row a,Row b)=>new{before=a,after=b,diff=Differences(a,b)};
    static object SessionCounts(Row r)=>new{
        dbConnections=Finite(r.N("clients")),active=Finite(r.N("active")),idle=Finite(r.N("idle")),
        idleInTransaction=Finite(r.N("idleTx")),waitingLocks=Finite(r.N("waiting")),
        clusterConnections=Finite(r.N("clusterClients")),clusterLimit=Finite(r.N("limit")),
        oldestTransactionSec=Finite(r.N("oldest")),longestActiveQuerySec=Finite(r.N("longest")),
        deadlocksTotal=Finite(r.N("deadlocks")),sessionsLostTotal=Finite(r.N("sessionsLost"))
    };
    static object SnapshotMetrics(Row r){
        object M(string key)=>Finite(r.N(key));
        var services=r.Rows("containers").ToArray();
        return new{
            host=new{cores=M("cores"),cpuPct=M("cpu"),load1=M("load1"),load5=M("load5"),load15=M("load15"),
                ioWaitPct=M("cpuWait"),stealPct=M("steal"),uptimeSec=M("up"),ramBytes=M("ram"),availableBytes=M("avail"),
                memoryPct=M("ramPct"),linuxCachedBytes=M("linuxCached"),buffersBytes=M("linuxBuffers"),reclaimableBytes=M("reclaimable"),
                dirtyBytes=M("dirty"),writebackBytes=M("writeback"),runnableTasks=M("runQueue"),swapBytes=M("swap"),swapUsedBytes=M("swapUsed"),collectionMs=M("took")},
            storage=new{diskBytes=M("disk"),usedBytes=M("diskUsed"),freeBytes=M("diskFree"),usedPct=M("diskPct"),
                busyPct=M("ioBusy"),operationsSec=M("opsRate"),readBytesSec=M("rdRate"),writeBytesSec=M("wrRate"),
                monitorBytes=M("monitorBytes"),containerBytes=M("containerBytes"),packagesBytes=M("updateBytes"),logsBytes=M("logBytes"),cacheBytes=M("cacheBytes"),backupsBytes=M("backupBytes"),tempBytes=M("tempBytes")},
            network=new{rxBytesSec=M("rxRate"),txBytesSec=M("txRate"),droppedPacketsSec=M("dropsRate")},
            sessions=SessionCounts(r),
            postgres=new{databaseBytes=M("dbSize"),tables=M("tablesN"),liveRows=M("live"),deadRows=M("dead"),uptimeSec=M("pgUp"),
                transactionsSec=M("tps"),commitsSec=M("commitsRate"),rollbacksSec=M("rollsRate"),walBytesSec=M("walRate"),
                tempBytesSec=M("tempRate"),cacheHitPct=M("cache"),blocksReadSec=M("readsRate"),cacheHitsSec=M("hitsRate"),
                modifiedRowsSec=M("writeRows"),deletedRowsSec=M("deletedRate"),locksWaiting=M("locks"),replicas=M("replicas"),
                checkpointsTotal=M("checkpoints"),vacuumWorkers=M("vacuum"),slowQueries=M("slowN"),slowTimePct=M("slowShare")},
            web=new{intervalSec=M("dt"),requestsSec=M("rps"),http4xx=M("bad"),http5xx=M("error"),apiMeanMs=M("apiAvg"),
                apiPeakMs=M("apiPeak"),slowRequests=M("apiSlow"),sessionChecks10min=M("authChecks"),
                cacheHitPct=M("authPct"),avoidedLookups10min=M("authSaved"),healthMs=M("healthMs")},
            security=new{sshAccepted24h=M("accepted"),sshFailed24h=M("failed"),sshTruncated=M("limited"),
                blockedTcpAttempts=M("fwAttempts"),blockedUdpPackets=M("fwUdp"),blockedPackets=M("fwPackets"),truncated=M("fwLimit")},
            containers=r!=null&&r.ContainsKey("containers")?new{total=services.Length,running=services.Count(x=>x.S("status")=="running"),
                restarting=services.Count(x=>x.S("status")=="restarting"),restarts=services.Sum(x=>Finite(x.N("restarts"))==null?0:x.N("restarts"))}:null
        };
    }
    async System.Threading.Tasks.Task<string> HistoryPage(Row args,JavaScriptSerializer json,History source){
        const string invalid="Error: Invalid history window. Use 1–43200 minutes, a 10–3600 second step and a UTC end time.";
        int Number(string key,int fallback)=>!args.TryGetValue(key,out var v)?fallback:v is int n?n:-1;
        int period=Number("periodMinutes",60),step=Number("stepSeconds",60),offset=Number("offset",0);
        if(period<1||period>43200||step<10||step>3600||offset<0||offset>259200)return invalid;
        var sample=AtUtc(testHistory.LastOrDefault())>AtUtc(latestRow)?testHistory.Last():latestRow;
        var stamp=AtUtc(sample);
        bool stale=Stale(sample);
        DateTime end=stamp==DateTime.MinValue?DateTime.UtcNow:stamp;
        if(args.ContainsKey("endUtc")&&(!args.S("endUtc").EndsWith("Z",StringComparison.Ordinal)||
            !DateTime.TryParse(args.S("endUtc"),CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal|DateTimeStyles.AssumeUniversal,out end)))return invalid;
        if(end.Year<2000||end>DateTime.UtcNow.AddMinutes(1))return invalid;
        var start=end.AddMinutes(-period);
        var from=start.AddSeconds((long)offset*step);
        var live=history.Concat(testHistory).Where(r=>AtUtc(r)>from&&AtUtc(r)<=end).ToArray();
        var first=AtUtc(history.FirstOrDefault());
        var archiveEnd=first==DateTime.MinValue||first>end?end:first.AddTicks(-1);
        try{
            return await System.Threading.Tasks.Task.Run(()=>{
                var stored=source==null?Enumerable.Empty<Row>():source.Between(from,archiveEnd);
                var items=new List<object>();
                int? next=null;
                var bucket=new List<Row>();
                int index=-1;
                void Flush(){
                    if(bucket.Count==0)return;
                    items.Add(new{startUtc=Iso(start.AddSeconds((long)index*step)),firstSampleUtc=StampUtc(bucket.First()),
                        lastSampleUtc=StampUtc(bucket.Last()),metrics=Summarize(bucket,historyMetrics:true)});
                    bucket.Clear();
                }
                foreach(var r in stored.Concat(live.OrderBy(AtUtc))){
                    int key=(int)(((AtUtc(r)-start).Ticks-1)/(TimeSpan.TicksPerSecond*step));
                    if(key!=index){
                        Flush();
                        if(items.Count==20){next=key;break;}
                        index=key;
                    }
                    bucket.Add(r);
                }
                Flush();
                return json.Serialize(new{snapshotUtc=Iso(stamp),stale,startUtc=Iso(start),endUtc=Iso(end),
                    stepSeconds=step,items,nextOffset=next});
            });
        }catch(System.IO.IOException){return "Error: Local history could not be read.";}
        catch(UnauthorizedAccessException){return "Error: Local history is not accessible.";}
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
        if(name=="monitor_compare"&&AtUtc(testHistory.LastOrDefault())>AtUtc(sample))
            sample=testHistory.Last();
        var stamp=query?QueryStamp:AtUtc(sample);
        var end=End("endUtc",stamp==DateTime.MinValue?DateTime.UtcNow:stamp);
        if(end.Year<2000||end>DateTime.UtcNow.AddMinutes(1))return invalid;
        var start=end.AddMinutes(-period);
        var result=new Row{{"snapshotUtc",Iso(stamp)},{"stale",query?fresh||!feed.Live||DateTime.UtcNow-stamp>QueryLimit:Stale(sample)}};
        void Page(IEnumerable<object> items){
            var a=items.Skip(offset).Take(21).ToArray();
            result["items"]=a.Take(20).ToArray();
            result["nextOffset"]=a.Length>20?(object)(offset+20):null;
        }
        IEnumerable<Row> Range(DateTime stop)=>history.Concat(testHistory).Where(r=>AtUtc(r)>stop.AddMinutes(-period)&&AtUtc(r)<=stop);
        if(name=="monitor_statistics"&&args.Count==0){
            result["metrics"]=SnapshotMetrics(sample);
            if(ubuntuSnapshot!=null)result["ubuntu"]=InventoryPage(ubuntuSnapshot,true,0);
        }else if((name=="monitor_activity"||name=="monitor_sessions")&&Only("offset")){
            bool all=name=="monitor_sessions";
            result["sessions"]=SessionCounts(sample);
            result["oldestTransactionSec"]=Finite(sample.N("oldest"));
            result["available"]=sample!=null&&sample.ContainsKey("activity");
            var sessions=sample.Rows("activity").Where(x=>all||x.S("active")=="True"||Finite(x.N("transaction"))!=null).ToArray();
            result["returnedScopeCount"]=result["available"] is true?(object)sessions.Length:null;
            Page(sessions.Select(x=>new{pid=Finite(x.N("pid")),queryId=x.S("id"),state=x.S("session_state"),waitType=x.S("wait_type"),
                ageSec=Finite(x.N("age_sec")),preview=!all&&structures.TryGetValue(x.S("id"),out var pat)&&pat!=null?pat.Substring(0,Math.Min(180,pat.Length)):null,
                active=x.S("active")=="True",durationMs=Finite(x.N("duration")),transactionMs=Finite(x.N("transaction")),
                blockingPids=x.TryGetValue("blockers",out var blockers)?blockers:null}));
        }else if(name=="monitor_compare"){
            Row a,b;
            if(Only("beforeRunId","afterRunId")&&args.Count==2){
                if(!reportStats.TryGetValue(args.S("beforeRunId"),out a)||!reportStats.TryGetValue(args.S("afterRunId"),out b))return "Error: Unknown report.";
                result["snapshotUtc"]=b["snapshotUtc"];result["stale"]=false;
                result["sameScenario"]=SameRunSettings(a,b);
            }else if(Only("periodMinutes","beforeEndUtc","afterEndUtc","queryId","offset")){
                var right=End("afterEndUtc",serverFrames.Count>0&&DateTime.UtcNow-QueryStamp<TimeSpan.FromSeconds(150)?QueryStamp:end);
                if(right.Year<2000||right>DateTime.UtcNow.AddMinutes(1))return invalid;
                var left=End("beforeEndUtc",right.AddMinutes(-period));
                if(left.Year<2000||left>DateTime.UtcNow.AddMinutes(1))return invalid;
                if(args.ContainsKey("queryId")&&!long.TryParse(args.S("queryId"),out _))return invalid;
                CompareQueries(result,left,right,period,args.S("queryId"),offset);
                a=Summarize(Range(left));b=Summarize(Range(right));
                a["endUtc"]=Iso(left);b["endUtc"]=Iso(right);result["periodMinutes"]=period;
            }else return invalid;
            result["comparison"]=CompareValues(a,b);
        }else if(query){
            var frames=Window(start,end);
            result["source"]=serverFrames.Count>0?"server":"session";result["loading"]=loadingFrames;
            result["endUtc"]=Iso(end);result["startUtc"]=Iso(start);
            result["coveredFromUtc"]=Iso(frames.FirstOrDefault()?.from??DateTime.MinValue);
            result["coveredToUtc"]=Iso(frames.LastOrDefault()?.to??DateTime.MinValue);
            result["partial"]=Incomplete(frames,start,end);
            result["observedSeconds"]=frames.Sum(f=>(f.to-f.from).TotalSeconds);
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
