using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    readonly List<(DateTime stamp,Row times)> collectionCosts=new List<(DateTime,Row)>();
    readonly List<(DateTime stamp,string id,string wait)> waitObservations=new List<(DateTime,string,string)>();
    readonly Dictionary<long,ArchiveResult> releaseChecks=new Dictionary<long,ArchiveResult>();
    readonly HashSet<long> attemptedReleases=new HashSet<long>();
    int auditGeneration;
    bool checkingRelease;
    void ResetAudit(){
        auditGeneration++;attemptedReleases.Clear();checkingRelease=false;collectionCosts.Clear();waitObservations.Clear();releaseChecks.Clear();
    }
    static long[] ReleaseWindow(long at){
        long minute=at/60;
        return new[]{minute-15,minute,minute+1,minute+16};
    }
    static long[] Releases(Row sample)=>sample.Rows("checks").Where(x=>x.S("trigger")=="release"&&x.N("at")>0)
        .Select(x=>(long)x.N("at")).Distinct().OrderByDescending(x=>x).ToArray();
    async void RecordAudit(Row sample){
        var stamp=AtUtc(sample);
        if(sample.TryGetValue("collectorMs",out var metrics)&&metrics is Row times)collectionCosts.Add((stamp,times));
        collectionCosts.RemoveAll(x=>x.stamp<stamp.AddHours(-1));
        foreach(var r in sample.Rows("activity").Where(x=>x.S("active")=="True"&&long.TryParse(x.S("id"),out _)))
            waitObservations.Add((stamp,r.S("id"),r.S("wait_type")));
        waitObservations.RemoveAll(x=>x.stamp<stamp.AddHours(-1));
        if(checkingRelease||feed.Comparing||BenchmarkActive||comparingQueries||mcpHost==null)return;
        var releases=Releases(sample);
        foreach(long k in releaseChecks.Keys.Except(releases).ToArray())releaseChecks.Remove(k);
        var candidate=releases.FirstOrDefault(k=>!attemptedReleases.Contains(k)&&ValidWindow(ReleaseWindow(k))&&
            Minute(DateTime.UtcNow)>=ReleaseWindow(k)[3]+1);
        if(candidate==0||!sample.ContainsKey("queryFrames")&&serverFrames.Count==0)return;
        int generation=auditGeneration;
        attemptedReleases.Add(candidate);
        checkingRelease=true;
        try{
            var result=await ReadPeriods(ReleaseWindow(candidate));
            if(generation==auditGeneration&&result!=null)releaseChecks[candidate]=result;
        }catch(Exception){ /* Missing collector history is reported as unavailable. */ }
        finally{if(generation==auditGeneration)checkingRelease=false;}
    }
    string AuditCall(string name,Row args,JavaScriptSerializer json){
        var sample=latestRow;
        if(!OpsReady||sample==null)return "Error: No current server connection.";
        const string invalid="Error: Invalid audit arguments.";
        int Num(string k,int d)=>!args.ContainsKey(k)?d:args[k] is int n?n:-1;
        int offset=Num("offset",0),minutes=Num("periodMinutes",5);
        if(offset<0||offset>100000||!new[]{5,60}.Contains(minutes))return invalid;
        var result=new Row{{"snapshotUtc",StampUtc(sample)},{"stale",Stale(sample)}};
        void Page(IEnumerable<object> data){
            var all=data.ToArray();
            result["count"]=all.Length;
            result["items"]=all.Skip(offset).Take(20).ToArray();
            result["nextOffset"]=offset+20<all.Length?(object)(offset+20):null;
        }
        if(name=="monitor_db_budget"||name=="monitor_regressions"){
            result["snapshotUtc"]=EventUtc(sample,"auditAt");
            result["stale"]=Stale(sample)||!(sample.N("auditAt")>=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-150);
            result["available"]=sample.ContainsKey("checks");
            if(name=="monitor_db_budget"){
                var data=sample.Rows("dbSteps").Where(x=>x.N("db")>=0).ToArray();
                bool Rated(Row x)=>x.N("budget")>=0||x.S("code")=="DB_BUDGET";
                bool Over(Row x)=>x.S("code")=="DB_BUDGET"||x.N("db")>x.N("budget");
                result["scope"]="Recorded server self-check steps only. Other traffic is not traced.";
                result["runs"]=sample.Rows("checks").Select(x=>new{atUtc=EventUtc(x),trigger=x.S("trigger"),status=x.S("status"),
                    stepsTotal=Finite(x.N("total")),stepsMeasured=data.Count(d=>d.N("at")==x.N("at")),
                    rated=data.Count(d=>d.N("at")==x.N("at")&&Rated(d)),violations=data.Count(d=>d.N("at")==x.N("at")&&Over(d))}).ToArray();
                result["violations"]=data.Count(Over);
                Page(data.OrderByDescending(Over).ThenByDescending(x=>x.N("at")).Select(x=>new{atUtc=EventUtc(x),step=x.S("step"),
                    calls=Finite(x.N("db")),durationMs=Finite(x.N("ms")),heldMs=Finite(x.N("held")),openLeases=Finite(x.N("leases")),
                    budgetCalls=Finite(x.N("budget")),exceeded=Rated(x)?(bool?)Over(x):null,code=x.S("code"),ok=x.S("ok")=="True"}));
            }else{
                var releases=Releases(sample);
                result["releases"]=releases.Select(t=>new{checkUtc=Iso(DateTimeOffset.FromUnixTimeSeconds(t).UtcDateTime),
                    ready=releaseChecks.ContainsKey(t),afterWindowUtc=Iso(MinuteUtc(ReleaseWindow(t)[3]))}).ToArray();
                int i=Num("releaseIndex",0);
                if(i<0||i>=Math.Max(1,releases.Length))return invalid;
                if(releases.Length==0||!releaseChecks.TryGetValue(releases[i],out var check)){
                    result["available"]=false;
                    result["reason"]=releases.Length==0?"No release marker":!ValidWindow(ReleaseWindow(releases[i]))?"Outside history or window not complete":"Archive not loaded";
                }else{
                    result["beforeMinutes"]=check.minutes[0];result["afterMinutes"]=check.minutes[1];
                    result["partial"]=check.partial.Any(v=>v)||check.minutes.Any(v=>v!=15);
                    result["available"]=check.minutes.All(v=>v>0);
                    result["host"]=CompareValues(check.host[0],check.host[1]);
                    var keys=PeriodKeys(check).ToArray();
                    result["checked"]=keys.Length;
                    var list=keys.Select(k=>new{id=k,a=PeriodStats(check,0,k),b=PeriodStats(check,1,k)})
                        .Where(x=>x.b!=null).Select(x=>new{x.id,x.a,x.b,
                            gain=x.b.N("totalMs")-(x.a==null?0:x.a.N("totalMs")),
                            slower=x.a!=null&&x.a.N("calls")>=5&&x.b.N("calls")>=5&&x.b.N("meanMs")>=x.a.N("meanMs")*1.25&&x.b.N("meanMs")-x.a.N("meanMs")>=1})
                        .Where(x=>x.slower||x.gain>=100&&x.b.N("totalMs")>=(x.a==null?0:x.a.N("totalMs")*1.25))
                        .OrderByDescending(x=>x.gain).ThenBy(x=>x.id);
                    Page(list.Select(x=>new{queryId=x.id,monitor=ownQueries.Contains(x.id),before=x.a,after=x.b,
                        changeMs=Finite(x.gain),signal=x.a==null?"newOrMissingBaseline":x.slower?"slower":"higherTotal"}));
                }
            }
        }else if(name=="monitor_query_cpu"){
            result["source"]=sample.S("cpuSource");
            result["available"]=sample.S("cpuSource")=="pg_stat_kcache";
            result["snapshotUtc"]=EventUtc(sample,"resourceAt");result["fromUtc"]=EventUtc(sample,"resourceFrom");
            result["stale"]=Stale(sample)||!(sample.N("resourceAt")>=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-150);
            var observations=waitObservations.Where(x=>x.stamp>AtUtc(sample).AddSeconds(-60)).GroupBy(x=>x.id).ToDictionary(g=>g.Key,g=>g.ToArray());
            var cpu=sample.Rows("cpuRows").ToDictionary(x=>x.S("id"));
            result["waitScope"]="Active session observations in the last 60 seconds. Counts are not wait durations.";
            Page(cpu.Keys.Union(observations.Keys).Select(id=>{
                cpu.TryGetValue(id,out var r);observations.TryGetValue(id,out var obs);
                return new{queryId=id,monitor=ownQueries.Contains(id),cpuMs=Finite(r.N("user")+r.N("system")),
                    userMs=Finite(r.N("user")),systemMs=Finite(r.N("system")),observations=obs?.Length??0,
                    ioWaitSamples=obs?.Count(x=>x.wait=="IO")??0,lockWaitSamples=obs?.Count(x=>x.wait=="Lock")??0};
            }).OrderByDescending(x=>x.cpuMs).ThenBy(x=>x.queryId));
        }else{
            var end=QueryStamp;
            var frames=Window(end==DateTime.MinValue?end:end.AddMinutes(-minutes),end);
            var all=frames.SelectMany(f=>f.values).GroupBy(x=>x.id).Select(g=>MergeDelta(g)).ToArray();
            var own=all.Where(x=>ownQueries.Contains(x.id)).ToArray();
            double sum=all.Sum(x=>x.ms),used=own.Sum(x=>x.ms);
            result["endUtc"]=Iso(end);result["observedSeconds"]=frames.Sum(x=>(x.to-x.from).TotalSeconds);
            result["partial"]=frames.Length==0||Incomplete(frames,end.AddMinutes(-minutes),end);
            result["queryCount"]=all.Length;result["monitorExecMs"]=Finite(used);result["allExecMs"]=Finite(sum);
            result["monitorSharePct"]=sum>0?Finite(100*used/sum):null;result["monitorTempBytes"]=own.Sum(x=>x.bytes);
            result["sharedQuerySample"]=sample.S("sharedQuerySample")=="True";result["dbSizeUtc"]=EventUtc(sample,"dbSizeAt");
            result["sizesReused"]=Finite(sample.N("tableSizesReused"));
            result["collector"]=collectionCosts.Where(x=>x.stamp>AtUtc(sample).AddMinutes(-minutes)).SelectMany(x=>x.times)
                .GroupBy(x=>x.Key).Select(g=>new{section=g.Key,samples=g.Count(),meanWallMs=Finite(g.Average(x=>Convert.ToDouble(x.Value))),
                    peakWallMs=Finite(g.Max(x=>Convert.ToDouble(x.Value)))}).ToArray();
            Page(own.OrderByDescending(x=>x.ms).Select(x=>x.View(sum,null)));
        }
        return json.Serialize(result);
    }
}
