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
    public static double N(this Row row,string key) => row!=null && row.TryGetValue(key,out object v) && v!=null && double.TryParse(Convert.ToString(v,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out double n) && !double.IsInfinity(n) ? n : double.NaN;
    public static IEnumerable<Row> Rows(this Row row,string key) => row!=null && row.TryGetValue(key,out object v) && v is System.Collections.IEnumerable a ? a.OfType<Row>() : Enumerable.Empty<Row>();
    public static string Num(double n,string unit="",string fmt="N0") => double.IsNaN(n)||double.IsInfinity(n) ? "—" : n.ToString(fmt)+unit;
    public static string Size(double n,string ending="") {
        if(double.IsNaN(n))return "—";
        string[] u={"Б","КиБ","МиБ","ГиБ","ТиБ"};
        int i=0;
        while(n>=1024 && i<4){ n/=1024; i++; }
        return Num(n," "+u[i]+ending,i==0||n>=100?"N0":n>=10?"N1":"N2");
    }
    public static string Duration(double n) => double.IsNaN(n) ? "—" : n<60 ? Num(n," с","0.#") : n<3600 ? Num(Math.Floor(n/60)," мин") : n<86400 ? (int)n/3600+" ч "+(int)n/60%60+" мин" : (int)n/86400+" д "+(int)n/3600%24+" ч";
    public static double Pct(double x,double y) => y>0?100*x/y:double.NaN;
    public static void Calculate(Row d,Row prev) {
        double n(string k)=>d.N(k);
        double diff(string k)=>n(k)>=prev.N(k)?n(k)-prev.N(k):double.NaN;
        var dt=diff("time");
        d["dt"]=dt;
        d["timestamp"]=DateTime.UtcNow;
        d["busyRam"]=n("ram")-n("avail");
        d["ramPct"]=Pct(n("busyRam"),n("ram"));
        d["diskPct"]=Pct(n("diskUsed"),n("disk"));
        d["swapUsed"]=n("swap")-n("swapFree");
        d["cache"]=Pct(n("hits"),n("hits")+n("reads"));
        d["connPct"]=Pct(n("clusterClients"),n("limit"));
        if(!(dt>0 && dt<26))return;
        d["cpu"]=Pct(diff("ticks")-diff("rest"),diff("ticks"));
        d["cpuWait"]=Pct(diff("iow"),diff("ticks"));
        d["steal"]=Pct(diff("stolen"),diff("ticks"));
        d["ioBusy"]=Math.Min(100,diff("ioMs")/(dt*10));
        foreach(var k in new[]{"rd","wr","ops","rx","tx","drops","wal","temp","reads","hits","commits","rolls","returned","fetched","inserted","updated","deleted"})
            d[k+"Rate"]=diff(k)/dt;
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
    const string Lost="SSH закрыл соединение. Проверьте адрес, порт и способ входа в настройках.";
    volatile string fail;
    static string Reason(string line){
        var s=line.Replace("\0","").ToLowerInvariant();
        if(s.Contains("could not resolve")||s.Contains("name or service not known"))return "Имя сервера не найдено. Проверьте адрес. Для короткого имени из профиля выберите файл настроек SSH.";
        if(s.Contains("connection refused"))return "Сервер отклонил соединение. Проверьте порт SSH.";
        if(s.Contains("timed out")||s.Contains("timeout"))return "Сервер не ответил вовремя. Проверьте адрес, порт SSH и сеть.";
        if(s.Contains("no route")||s.Contains("network is unreachable"))return "Сервер недоступен из этой сети. Проверьте подключение и адрес.";
        if(s.Contains("host identification has changed")||s.Contains("offending "))return "Ключ сервера изменился. Прервите вход и уточните отпечаток у владельца сервера.";
        if(s.Contains("host key"))return "Не удалось подтвердить ключ сервера. В настройках сверьте его отпечаток с данными владельца.";
        if(s.Contains("no matching")||s.Contains("unsupported key")||s.Contains("bad key types"))return "Клиент и сервер не согласовали алгоритм SSH. Проверьте выбор клиента и профиля в WSL.";
        if(s.Contains("bad configuration")||s.Contains("bad owner")||s.Contains("config file"))return "SSH не может использовать файл настроек. Проверьте его путь, формат и права доступа.";
        if(s.Contains("unprotected private key")||s.Contains("bad permissions"))return "SSH отказался читать ключ. Проверьте права доступа к файлу.";
        if(s.Contains("identity file")||s.Contains("load key")||s.Contains("invalid format")||s.Contains("signing failed"))return "SSH не смог прочитать или использовать ключ. Выберите закрытый ключ или разблокируйте его в ssh-agent.";
        if(s.Contains("permission denied"))return "Сервер не принял вход. Проверьте пользователя, ключ и доступ через ssh-agent.";
        if(s.Contains("python3")||s.Contains("bash: command not found"))return "Не удалось запустить сбор показателей. На сервере нужны Bash и Python 3.";
        if(s.Contains("wsl/")||s.Contains("execvpe"))return "Не удалось запустить клиент в WSL. Проверьте дистрибутив и путь к SSH.";
        if(s.Contains("no such file")||s.Contains("not found"))return "SSH не нашёл файл или команду. Проверьте пути к клиенту, ключу и профилю.";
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
        fail=Lost;
        var p=new Process();
        try{
            p.StartInfo=profile.Command();
            var si=p.StartInfo;
            si.CreateNoWindow=true;
            si.RedirectStandardInput=si.RedirectStandardOutput=si.RedirectStandardError=true;
            si.StandardOutputEncoding=si.StandardErrorEncoding=new UTF8Encoding(false);
        }catch(Exception ex){p.Dispose();report(ex.Message);return;}
        proc=p;
        p.OutputDataReceived+=(s,e)=>Dispatch(p,()=>OnLine(e.Data));
        p.ErrorDataReceived+=(s,e)=>{
            if(e.Data==null||fail!=Lost)return;
            var reason=Reason(e.Data);
            if(reason!=null)fail=reason;
        };
        try {
            p.Start(); p.BeginErrorReadLine();p.BeginOutputReadLine();
            using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("collect.py"))){
                options=profile.CollectorOptions();
                var script=reader.ReadToEnd().Replace("\r","");
                Task.Run(()=>{
                    try{Write(p,"exec python3 -u - 3<&0 <<'DRAKO_SAMPLE_END'\n"+script+"\nDRAKO_SAMPLE_END\n");}
                    catch{Dispatch(p,()=>Stop(Lost));}
                });
            }
            busy=true; started=DateTime.UtcNow;timer.Start();
        }catch{ Stop("Не удалось запустить SSH. Проверьте клиент и настройки."); }
    }
    static void Write(Process p,string text){
        var b=Encoding.UTF8.GetBytes(text);
        var input=p.StandardInput.BaseStream;
        input.Write(b,0,b.Length);
        input.Flush();
    }
    void Request(){
        if(!Live)return;
        if(busy){
            if((DateTime.UtcNow-started).TotalSeconds>24)Stop("Нет ответа от сервера. Проверьте сеть и подключитесь снова.");
            return;
        }
        try{busy=true;started=DateTime.UtcNow;Write(proc,"sample\n");}
        catch{Stop(Lost);}
    }
    void OnLine(string line){
        if(line==null){Stop(Lost);return;}
        if(line=="CONFIG" && options!=null){
            try{Write(proc,options+"\n");options=null;}catch{Stop(Lost);}
            return;
        }
        if(line=="READY"){busy=false;timer.Stop();Request();if(Live)timer.Start();return;}
        if(!line.StartsWith("{"))return;
        busy=false;
        try{
            var data=new JavaScriptSerializer().Deserialize<Row>(line);
            if(!data.ContainsKey("time"))throw new FormatException();
            receive(data);
        }catch{Stop("Не удалось прочитать показатели. Подключитесь снова.");}
    }
    public void Stop(string message=null){
        if(Stopping)return;
        timer.Stop();
        var p=proc;proc=null;busy=false;
        if(p==null){if(message!=null)report(message);return;}
        Stopping=true;
        try{p.StandardInput.BaseStream.Close();}catch{}
        Closed=Task.Run(()=>{
            bool done=false;
            try{
                done=p.WaitForExit(5000);
                if(!done){p.Kill();done=p.WaitForExit(2000);}
            }catch(InvalidOperationException){done=true;}catch{}
            if(done){
                // Wait for redirected error output before choosing a message.
                try{p.WaitForExit();}catch(InvalidOperationException){}
                p.Dispose();
            }
            if(!ui.HasShutdownStarted)ui.BeginInvoke(new Action(()=>{
                Stopping=!done;
                if(!done){report("Завершение SSH пока не подтверждено. Повторный вход заблокирован.");return;}
                if(message!=null)report(message==Lost?fail:message);
            }));
        });
    }
}
