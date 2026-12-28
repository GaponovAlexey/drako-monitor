using static Loc;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Text;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Threading;
using Row=System.Collections.Generic.Dictionary<string,object>;

static class Stats {
    public static string S(this Row row,string key) => row!=null && row.TryGetValue(key,out object v) && v!=null ? v.ToString() : "";
    public static double N(this Row row,string key){
        if(row==null||!row.TryGetValue(key,out object value)||value==null)return double.NaN;
        if(value is double number)return double.IsInfinity(number)?double.NaN:number;
        if(value is int integer)return integer;
        if(value is long counter)return counter;
        if(value is decimal amount)return (double)amount;
        return double.TryParse(Convert.ToString(value,CultureInfo.InvariantCulture),NumberStyles.Float,
            CultureInfo.InvariantCulture,out double n)&&!double.IsInfinity(n)?n:double.NaN;
    }
    public static IEnumerable<Row> Rows(this Row row,string key) => row!=null && row.TryGetValue(key,out object v) && v is System.Collections.IEnumerable a ? a.OfType<Row>() : Enumerable.Empty<Row>();
    public static string Num(double n,string unit="",string fmt="N0") => double.IsNaN(n)||double.IsInfinity(n) ? "—" : n.ToString(fmt)+unit;
    public static string Size(double n,string ending="") {
        if(double.IsNaN(n))return "—";
        string[] u={Tr("B"),Tr("KiB"),Tr("MiB"),Tr("GiB"),Tr("TiB")};
        int i=0;
        while(n>=1024 && i<4){ n/=1024; i++; }
        return Num(n," "+u[i]+ending,i==0||n>=100?"N0":n>=10?"N1":"N2");
    }
    public static string Duration(double n) => double.IsNaN(n) ? "—" : n<60 ? Num(n,( " "+Tr("s")),"0.#") : n<3600 ? Num(Math.Floor(n/60),( " "+Tr("min"))) : n<86400 ? (int)n/3600+( " "+Tr("h")+" ")+(int)n/60%60+( " "+Tr("min")) : (int)n/86400+( " "+Tr("d")+" ")+(int)n/3600%24+( " "+Tr("h"));
    public static double Pct(double x,double y) => y>0?100*x/y:double.NaN;
    public static void Calculate(Row d,Row prev) {
        double n(string k)=>d.N(k);
        double diff(string k)=>n(k)>=prev.N(k)?n(k)-prev.N(k):double.NaN;
        var dt=diff("time");
        d["dt"]=dt;
        d["timestamp"]=DateTime.UtcNow;
        if(n("diskUtc")>0)d["diskOffset"]=n("diskUtc")-new DateTimeOffset((DateTime)d["timestamp"]).ToUnixTimeSeconds();
        d["busyRam"]=n("ram")-n("avail");
        d["ramPct"]=Pct(n("busyRam"),n("ram"));
        d["diskPct"]=Pct(n("diskUsed"),n("disk"));
        d["swapUsed"]=n("swap")-n("swapFree");
        d["cache"]=Pct(n("hits"),n("hits")+n("reads"));
        d["slowShare"]=Pct(n("slowN")==0?0:n("slowMs"),n("execMs"));
        d["connPct"]=Pct(n("clusterClients"),n("limit"));
        if(!(dt>0 && dt<26))return;
        d["cpu"]=Pct(diff("ticks")-diff("rest"),diff("ticks"));
        d["cpuWait"]=Pct(diff("iow"),diff("ticks"));
        d["steal"]=Pct(diff("stolen"),diff("ticks"));
        d["ioBusy"]=Math.Min(100,diff("ioMs")/(dt*10));
        foreach(var k in new[]{"rd","wr","ops","rx","tx","drops","wal","temp","reads","hits","commits","rolls","returned","fetched","inserted","updated","deleted"})
            d[k+"Rate"]=diff(k)/dt;
        if(d.S("dbReset")==prev.S("dbReset") && n("pgUp")>=prev.N("pgUp"))
            d["intervalCache"]=Pct(diff("hits"),diff("hits")+diff("reads"));
        d["tps"]=n("commitsRate")+n("rollsRate");
        d["writeRows"]=n("insertedRate")+n("updatedRate")+n("deletedRate");
        d["rps"]=n("http")/dt;
        foreach(var c in d.Rows("containers")){
            var p=prev.Rows("containers").FirstOrDefault(x=>x.S("name")==c.S("name"));
            var delta=c.N("usec")-p.N("usec");
            if(delta>=0)c["cpu"]=delta/(dt*10000);
        }
    }
}
sealed class Feed {
    readonly Dispatcher ui;
    readonly Action<Row> receive;
    readonly Action<string> report;
    readonly DispatcherTimer timer;
    Process proc;
    DateTime started;
    bool busy;
    string options;
    const string Lost="SSH disconnected. Check the address, port and sign-in method.";
    // Diagnostics belong to one SSH process. A late stderr line must never
    // change the retry decision for another connection.
    sealed class Attempt {
        internal volatile string Failure=Lost;
        internal volatile bool Blocked;
        internal bool Ready;
        internal readonly TaskCompletionSource<bool> Exited=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<bool> ErrorsEnded=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    Attempt attempt;
    const string BadSample="Cannot read metrics. Please reconnect.";
    public bool MayRetry {get;private set;}
    const string Timeout="Server not responding. Check your network and reconnect.";
    internal static string Reason(string line){
        var s=line.Replace("\0","").ToLowerInvariant();
        if(s.Contains("could not resolve")||s.Contains("name or service not known"))return Tr("Host not found. Check the address or select the SSH profile for this alias.");
        if(s.Contains("connection refused"))return Tr("Connection refused. Check the SSH port.");
        if(s.Contains("timed out")||s.Contains("timeout"))return Tr("Connection timed out. Check the host, SSH port and network.");
        if(s.Contains("no route")||s.Contains("network is unreachable"))return Tr("Server unreachable. Check the address and network.");
        if(s.Contains("host identification has changed")||s.Contains("offending "))return Tr("The host key changed. Stop and verify the fingerprint with the server owner.");
        if(s.Contains("host key"))return Tr("Unknown host key. Verify the fingerprint with the server owner in Settings.");
        if(s.Contains("no matching")||s.Contains("unsupported key")||s.Contains("bad key types"))return Tr("SSH algorithm mismatch. Check the SSH client and WSL profile.");
        if(s.Contains("bad configuration")||s.Contains("bad owner")||s.Contains("config file"))return Tr("Check the SSH configuration file path, format and permissions.");
        if(s.Contains("unprotected private key")||s.Contains("bad permissions"))return Tr("SSH rejected the key file permissions.");
        if(s.Contains("identity file")||s.Contains("load key")||s.Contains("invalid format")||s.Contains("signing failed"))return Tr("Choose a private key or unlock it in ssh-agent.");
        if(s.Contains("permission denied"))return Tr("Sign-in denied. Check the username, key and ssh-agent.");
        if(s.Contains("python3")||s.Contains("bash: command not found"))return Tr("The server needs Bash and Python 3 to collect metrics.");
        if(s.Contains("wsl/")||s.Contains("execvpe"))return Tr("Check the WSL distribution and SSH client path.");
        if(s.Contains("no such file")||s.Contains("not found"))return Tr("SSH could not find a file or command. Check the client, key and profile paths.");
        return null;
    }
    public bool Live=>proc!=null;
    public bool Stopping {get;private set;}
    public Task Closed {get;private set;}=Task.CompletedTask;
    public Feed(Dispatcher ui,Action<Row> receive,Action<string> report) {
        this.ui=ui; this.receive=receive; this.report=report;
        timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(10)};
        timer.Tick+=(s,e)=>Request();
    }
    void Dispatch(Process p,Action a){
        if(!ui.HasShutdownStarted)ui.BeginInvoke(new Action(()=>{ if(p==proc)a(); }));
    }
    public void Start(Profile profile){
        if(Live||Stopping)return;
        var current=attempt=new Attempt();
        outgoing=Task.CompletedTask;
        MayRetry=false;
        var p=new Process();
        try{
            p.StartInfo=profile.Command();
            var si=p.StartInfo;
            si.CreateNoWindow=true;
            si.RedirectStandardInput=si.RedirectStandardOutput=si.RedirectStandardError=true;
            si.StandardOutputEncoding=si.StandardErrorEncoding=new UTF8Encoding(false);
        }catch(Exception ex){p.Dispose();report(ex.Message);return;}
        proc=p;
        p.Exited+=(s,e)=>{
            current.Exited.TrySetResult(true);
            Dispatch(p,()=>Stop(Lost));
        };
        p.OutputDataReceived+=(s,e)=>Dispatch(p,()=>OnLine(e.Data));
        p.ErrorDataReceived+=(s,e)=>{
            if(e.Data==null){current.ErrorsEnded.TrySetResult(true);return;}
            if(current.Blocked)return;
            var line=e.Data.ToLowerInvariant();
            var reason=Reason(line);
            if(reason==null)return;
            if(!new[]{"could not resolve","name or service not known","connection refused","timed out","timeout","no route","network is unreachable"}.Any(line.Contains))current.Blocked=true;
            current.Failure=reason;
        };
        try {
            p.Start(); p.BeginErrorReadLine();p.BeginOutputReadLine();p.EnableRaisingEvents=true;
            using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("collect.py"))){
                options=profile.CollectorOptions();
                using var common=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("counters.py"));
                using var bench=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("bench.py"));
                using var replay=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("replay.py"));
                using var stale=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("stale.py"));
                using var compat=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("compat.py"));
                var counters=common.ReadToEnd();
                var cleanup=stale.ReadToEnd();
                var worker=bench.ReadToEnd().Replace("# @HOST_METRICS@",counters).Replace("# @REPLAY@",replay.ReadToEnd()).Replace("# @STALE@",cleanup);
                var script=reader.ReadToEnd().Replace("None  # @BENCH@",new JavaScriptSerializer().Serialize(worker)).Replace("# @COUNTERS@",counters).Replace("\n# @STALE@","\n"+cleanup).Replace("None  # @COMPAT@",new JavaScriptSerializer().Serialize(compat.ReadToEnd())).Replace("\r","");
                SendCommand("exec python3 -u - 3<&0 <<'DRAKO_SAMPLE_END'\n"+script+"\nDRAKO_SAMPLE_END\n");
            }
            busy=true; started=DateTime.UtcNow;timer.Start();
        }catch{ Stop(Tr("Cannot start SSH. Check your SSH client and settings.")); }
    }
    internal static void Write(Process p,string text){
        var b=Encoding.UTF8.GetBytes(text);
        var input=p.StandardInput.BaseStream;
        input.Write(b,0,b.Length);
        input.Flush();
    }
    Task outgoing=Task.CompletedTask;
    void SendCommand(string command){
        var p=proc;
        outgoing=outgoing.ContinueWith(_=>{
            try{Write(p,command);}
            catch{Dispatch(p,()=>Stop(Lost));}
        },TaskScheduler.Default);
    }
    TaskCompletionSource<Row> desktop;
    string streamToken;
    Action<Row> streamOutput;
    public Task<Row> Desktop(string command){
        if(!Live||Stopping||desktop!=null)return Task.FromResult<Row>(null);
        desktop=new TaskCompletionSource<Row>(TaskCreationOptions.RunContinuationsAsynchronously);
        SendCommand("desktop "+command+"\n");
        return desktop.Task;
    }
    public void Follow(string id,Action<Row> output){
        Unfollow();
        if(!Live||Stopping)return;
        streamToken=Guid.NewGuid().ToString("N");streamOutput=output;
        SendCommand("follow "+streamToken+" "+id+"\n");
    }
    public void Unfollow(){
        if(streamToken!=null&&Live&&!Stopping)SendCommand("unfollow\n");
        streamOutput=null;streamToken=null;
    }
    TaskCompletionSource<Row[]> comparison;
    public bool Comparing=>comparison!=null;
    public Task<Row[]> Compare(long[] minutes){
        if(!Live||Stopping||testing||Comparing)return Task.FromResult<Row[]>(null);
        comparison=new TaskCompletionSource<Row[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        SendCommand("compare "+string.Join(" ",minutes)+"\n");
        return comparison.Task;
    }
    bool testing;
    public event Action<Row> Benchmark;
    // No weights: replay the monitored application's own statements on a temporary copy.
    public void RunBenchmark(int count=0,int[] weights=null,int seconds=12){
        if(!Live||Stopping)return;
        if(count>0)testing=true;
        SendCommand(count==0?"cancel-bench\n":weights==null?"bench real "+count+" "+seconds+"\n":"bench "+count+" "+string.Join(" ",weights)+" "+seconds+"\n");
    }
    void Request(){
        if(!Live)return;
        if(busy){
            if((DateTime.UtcNow-started).TotalSeconds>24)Stop(Timeout);
            return;
        }
        if(testing)return;
        busy=true;started=DateTime.UtcNow;
        Quiet=Hidden?.Invoke()==true;
        SendCommand(Quiet?"sample quiet\n":"sample\n");
    }
    // A hidden window gets the readings that are costly for PostgreSQL less often.
    public Func<bool> Hidden;
    public bool Quiet {get;private set;}
    // The window is back: refresh them without waiting for the next tick.
    public void Wake(){
        if(!Quiet||busy||testing||!Live||(DateTime.UtcNow-started).TotalSeconds<2)return;
        timer.Stop();Request();if(Live)timer.Start();
    }
    void OnLine(string line){
        if(line==null){Stop(Lost);return;}
        if(line=="CONFIG" && options!=null){
            SendCommand(options+"\n");options=null;
            return;
        }
        if(line=="READY"){attempt.Ready=true;busy=false;timer.Stop();Request();if(Live)timer.Start();return;}
        if(!line.StartsWith("{"))return;
        try{
            var data=new JavaScriptSerializer{MaxJsonLength=8388608}.Deserialize<Row>(line);
            if(data.ContainsKey("desktop")){
                var request=desktop;desktop=null;
                request?.TrySetResult(data["desktop"] as Row);return;
            }
            if(data.ContainsKey("stream")){
                if(data.S("stream")==streamToken)streamOutput?.Invoke(data);
                return;
            }
            if(data.ContainsKey("compare")){
                var task=comparison;comparison=null;
                task?.TrySetResult(data.Rows("compare").ToArray());return;
            }
            if(data.TryGetValue("bench",out var result)&&result is Row stage){
                var state=stage.S("state");
                bool terminal=!new[]{"sample","running","stage","prepare","plan"}.Contains(state);
                if(terminal)testing=false;
                Benchmark?.Invoke(stage);
                if(terminal&&Live&&!Stopping){timer.Stop();Request();if(Live)timer.Start();}
                return;
            }
            busy=false;
            if(!data.ContainsKey("time"))throw new FormatException();
            receive(data);
        }catch{Stop(BadSample);}
    }
    public void Stop(string message=null){
        if(Stopping)return;
        timer.Stop();
        Unfollow();desktop?.TrySetResult(null);desktop=null;
        comparison?.TrySetResult(null);comparison=null;
        var p=proc;proc=null;busy=testing=false;
        if(p==null){if(message!=null)report(message);return;}
        Stopping=true;
        var current=attempt;
        // Closing a pipe while a write is blocked must not stall the dispatcher.
        _=Task.Run(()=>{try{p.StandardInput.BaseStream.Close();}catch{}});
        Closed=Task.Run(async ()=>{
            try{
                if(!p.WaitForExit(5000)){
                    try{p.Kill();}catch(System.ComponentModel.Win32Exception){}
                    // No second login while the old process is still alive.
                    if(!p.WaitForExit(2000))await current.Exited.Task.ConfigureAwait(false);
                }
                // WSL descendants can keep a redirected pipe open after wsl.exe exits.
                if(!current.Ready&&message==Lost)
                    await Task.WhenAny(current.ErrorsEnded.Task,Task.Delay(750)).ConfigureAwait(false);
            }catch(InvalidOperationException){}
            finally{p.Dispose();}
            if(!ui.HasShutdownStarted)_=ui.BeginInvoke(new Action(()=>{
                Stopping=false;
                bool transient=current.Ready||!current.Blocked;
                MayRetry=transient&&(message==Lost||message==Timeout||message==BadSample);
                if(message!=null)report(message==Lost?Tr(current.Ready?Lost:current.Failure):Tr(message));
            }));
        });
    }
}
