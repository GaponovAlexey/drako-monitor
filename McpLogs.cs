using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    sealed class LogSnapshot {
        public string Id=Guid.NewGuid().ToString("N"),Scope,Filter;
        public DateTime Stamp=DateTime.UtcNow;
        public int Read;
        public bool Limited;
        public object[] Items;
    }
    readonly List<LogSnapshot> logSnapshots=new List<LogSnapshot>();
    static string EventUtc(Row row,string key="at"){
        var n=row.N(key);
        return n>=0&&n<253402300800?Iso(DateTimeOffset.FromUnixTimeSeconds((long)n).UtcDateTime):null;
    }
    // Only fixed diagnostic phrases cross the agent boundary. Never echo a log line or an arbitrary token.
    static readonly string[] LogSignals={"out of memory","oom-kill","killed process","segfault","panic","deadlock","lock timeout",
        "too many connections","connection refused","connection reset","broken pipe","permission denied","authentication failed",
        "failed password","invalid user","no space left","read-only file system","input/output error","timed out","timeout",
        "slow_request","e2e_fail","pooltimedout","duplicate key","foreign key","syntax error","certificate expired",
        "rate limit","slow statement","slow query","slow request","pool timed out","pooltimedout","sqlx","statement timeout","lock wait",
        "too many requests","not authorized","unauthorized","invalid token","expired","fallback","retry","dropped","quota exceeded",
        "connection closed","closed connection","channel full","client disconnected","connection aborted","broken connection",
        "response time","e2e_slow","db_budget","db_regression","server e2e","bootstrap","slow","mcp","session","websocket",
        "sync","postgres","cache","failed to","request failed","network","not ready","unavailable","aborted","cancelled","ufw block","ufw reject","bad gateway","service unavailable","not found","traceback","exception",
        "starting","started","stopping","stopped","restart","shutdown","failed","denied","error","warning"};
    static (string level,object item) LogEntry(Row r,bool docker){
        string text=Regex.Replace(r.S("text"),@"\x1b\[[0-9;]*m","").ToLowerInvariant();
        string level=!docker?(r.N("level")==4?"warning":"error"):
            Regex.IsMatch(text,@"\b(error|fatal|critical|panic|exception|err)\b")?"error":
            Regex.IsMatch(text,@"\b(warn|warning)\b")?"warning":Regex.IsMatch(text,@"\binfo\b")?"info":"unknown";
        string source=r.S("source").ToLowerInvariant();
        string service=docker?"docker":new[]{"kernel","sshd","ssh","docker","containerd","nginx","postgresql","systemd","ufw","sudo","cron"}
            .FirstOrDefault(s=>source==s||source.StartsWith(s+".")||source.StartsWith(s+"@"))??"other";
        var code=Regex.Match(text,@"\b(?:status|http_status|status_code)[""']?[:= ]+\s*([1-5][0-9]{2})\b");
        var ms=Regex.Match(text,@"\b(?:elapsed_ms|duration_ms)[""']?[:= ]+\s*([0-9]{1,8})\b");
        return (level,new{atUtc=docker?r.S("utc"):EventUtc(r),service,level,priority=Finite(r.N("level")),
            signals=LogSignals.Where(s=>text.Contains(s)).Take(5).ToArray(),
            httpStatus=code.Success?(int?)int.Parse(code.Groups[1].Value):null,
            durationMs=ms.Success?(int?)int.Parse(ms.Groups[1].Value):null});
    }
    async Task<string> ReadMcpLogs(string name,Row args,JavaScriptSerializer json,int session){
        const string invalid="Error: Invalid log filter or offset.";
        int offset=!args.ContainsKey("offset")?0:args["offset"] is int n?n:-1;
        if(offset<0||offset>100000)return invalid;
        var sample=latestRow;
        if(!OpsReady||sample==null)return "Error: Connect the monitor to this server first.";
        int? Next(int count)=>offset+20<count?(int?)(offset+20):null;
        if(name=="monitor_ssh_logins"){
            var rows=sample.Rows("logins").ToArray();
            var items=rows.Skip(offset).Take(20).Select(r=>new{atUtc=EventUtc(r),currentMonitor=r.N("current")==1,
                knownDevice=r.S("device")!="",method=new[]{"publickey","password","keyboard-interactive"}.Contains(r.S("method"))?r.S("method"):"other",
                network=r.S("network").Contains("Cloudflare")?"Cloudflare":null,
                country=Regex.IsMatch(r.S("country"),@"\A[A-Z]{2}\z")?r.S("country"):null}).ToArray();
            return json.Serialize(new{snapshotUtc=EventUtc(sample,"loginAt"),stale=Stale(sample)||!(sample.N("loginAt")>=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-60),
                available=sample.ContainsKey("logins"),accepted24h=Finite(sample.N("accepted")),failed24h=Finite(sample.N("failed")),
                journalLimited=sample.S("limited")=="True",returned=rows.Length,items,nextOffset=Next(rows.Length)});
        }
        bool docker=name=="monitor_docker_logs";
        string window="";
        if(docker&&(args.ContainsKey("sinceUtc")||args.ContainsKey("untilUtc"))){
            bool Parse(string k,out DateTimeOffset date)=>DateTimeOffset.TryParse(args.S(k),System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,out date)&&args.S(k).EndsWith("Z",StringComparison.Ordinal);
            if(!args.ContainsKey("container")||!Parse("sinceUtc",out var a)||!Parse("untilUtc",out var b)||
                b<=a||b-a>TimeSpan.FromHours(24)||a<DateTimeOffset.UtcNow.AddDays(-7)||b>DateTimeOffset.UtcNow.AddMinutes(1))return invalid;
            window=":"+a.ToUnixTimeSeconds()+":"+b.ToUnixTimeSeconds();
        }
        if(docker&&!args.ContainsKey("container")){
            if(args.ContainsKey("level")||args.ContainsKey("snapshotId"))return invalid;
            var containers=sample.Rows("containers").Where(r=>Regex.IsMatch(r.S("log_id"),@"\A[a-f0-9]{64}\z")).ToArray();
            return json.Serialize(new{snapshotUtc=StampUtc(sample),stale=Stale(sample),available=sample.ContainsKey("containers"),
                items=containers.Skip(offset).Take(20).Select(r=>new{container=r.S("log_id").Substring(0,12),
                    service=new[]{"rustapp","drako-mcp-remote","nginx","postgres","redis"}.Contains(r.S("name"))?r.S("name"):"other",
                    state=r.S("status"),restarts=Finite(r.N("restarts")),memoryBytes=Finite(r.N("mem"))}).ToArray(),nextOffset=Next(containers.Length)});
        }
        int hours=!args.ContainsKey("hours")?24:args["hours"] is int h?h:-1;
        string level=args.ContainsKey("level")?args.S("level"):"all",container=args.S("container");
        if(!new[]{1,24,168}.Contains(hours)||!new[]{"all","warning","error"}.Contains(level)||
            docker&&!Regex.IsMatch(container,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}\z"))return invalid;
        if(args.ContainsKey("firewall")&&!(args["firewall"] is bool))return invalid;
        bool firewall=args.ContainsKey("firewall")&&(bool)args["firewall"];
        string filter=name+"/"+hours+"/"+level+"/"+firewall+"/"+container+window,scope=mcpProfile;
        logSnapshots.RemoveAll(x=>x.Stamp<DateTime.UtcNow.AddMinutes(-3));
        LogSnapshot page;
        if(args.ContainsKey("snapshotId")){
            page=logSnapshots.FirstOrDefault(x=>x.Id==args.S("snapshotId")&&x.Scope==scope&&x.Filter==filter);
            if(page==null)return "Error: Log snapshot expired or filters changed. Request the first page.";
        }else{
            if(offset!=0)return "Error: Pass snapshotId for additional pages.";
            if(opsBusy||BenchmarkActive)return "Error: Monitor busy. Try after the current operation.";
            string command=(level=="error"?"journal-errors":level=="warning"?"journal-warnings":"journal")+(firewall||level=="error"?"":"-services")+" "+hours;
            if(docker){
                var ids=sample.Rows("containers").Where(r=>r.S("name")==container||r.S("log_id").StartsWith(container,StringComparison.Ordinal)&&container.Length==12)
                    .Select(r=>r.S("log_id")).Where(id=>Regex.IsMatch(id,@"\A[a-f0-9]{64}\z")).ToArray();
                if(ids.Length!=1)return "Error: Unknown or ambiguous container. List containers first.";
                command="log-snapshot "+ids[0]+window;
            }
            var answer=await feed.Desktop(command);
            if(session!=opsSession||scope!=mcpProfile||!OpsReady)return "Error: Connection changed.";
            if(answer==null||!answer.ContainsKey("items"))return answer.S("error")=="oversize"?"Error: Too many log bytes. Narrow the time interval.":"Error: Logs unavailable or collector busy.";
            var rows=answer.Rows("items").Reverse().ToArray();
            page=new LogSnapshot{Scope=scope,Filter=filter,Read=rows.Length,Limited=answer.S("limited")=="True"||(!docker&&rows.Length==200),Items=rows.Select(r=>LogEntry(r,docker))
                .Where(e=>level=="all"||e.level==level).Select(e=>e.item).ToArray()};
            logSnapshots.Insert(0,page);
            if(logSnapshots.Count>6)logSnapshots.RemoveAt(6);
        }
        return json.Serialize(new{snapshotUtc=Iso(page.Stamp),stale=DateTime.UtcNow-page.Stamp>TimeSpan.FromSeconds(30),
            snapshotId=page.Id,redacted=true,firewallHidden=docker?(bool?)null:!firewall,read=page.Read,limit=docker?(window==""?100:1000):200,possiblyTruncated=page.Limited,matched=page.Items.Length,
            items=page.Items.Skip(offset).Take(20).ToArray(),nextOffset=Next(page.Items.Length)});
    }
}
