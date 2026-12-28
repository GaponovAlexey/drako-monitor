using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Row=System.Collections.Generic.Dictionary<string,object>;

enum SignInAnswer {Done,Denied,Ended,Offline,Another,Limited,Failed,Unsaved,TimedOut,Cancelled,NoBrowser,BadEmail,WrongCode,Refused,NotYet}

// Only tests replace these values. The three Google values are added by build.ps1 from its environment.
sealed class DrakoServices {
    public string Api="https://api.drako.world";
    public string GooglePage="https://accounts.google.com/o/oauth2/v2/auth";
    public string GoogleToken="https://oauth2.googleapis.com/token";
    public string GoogleIdentity="https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp";
    public string GoogleClient="",GoogleSecret="",GoogleKey="";
    public int BrowserSeconds=180,AnswerSeconds=20,StartSeconds=45;
    public DrakoNeighbour[] Neighbours=DrakoNeighbour.All();
    public DrakoNeighbour Own=DrakoNeighbour.Monitor();
    public string Releases="https://s3idyllback.s3.ca-central-1.amazonaws.com/drako/releases/windows/";
    public string Notes=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Drako","accounts");
    public DrakoServices(){
        using(var data=typeof(DrakoServices).Assembly.GetManifestResourceStream("google.txt")){
            if(data==null)return;
            var values=new StreamReader(data).ReadToEnd().Split('\n').Select(v=>v.Trim()).ToArray();
            if(values.Length<3)return;
            GoogleClient=values[0];GoogleSecret=values[1];GoogleKey=values[2];
        }
    }
}

// The Drako account is optional: no other part of Monitor reads it. Monitor has no password field.
// Session keys stay in one DPAPI file and never reach a URL, a log, the clipboard or another program.
sealed partial class DrakoAccount:IDisposable {
    public sealed class Person {
        public long Id;
        public string Name="",Email="",Token="";
    }
    sealed class Saved {
        public string Device=Guid.NewGuid().ToString("D");
        public long Current;
        public List<Person> People=new List<Person>();
        // Sessions closed on this PC that the server has not confirmed yet.
        public List<string> Ending=new List<string>();
        // Someone has signed in here before, so nobody comes in without a click any more.
        public bool Known;
        // When a closed neighbour was last started to let Monitor in.
        public DateTime Started;
    }
    const string Scope="monitor",Called="Drako Monitor";
    const int Remembered=8;
    static readonly byte[] entropy=Encoding.UTF8.GetBytes("DrakoMonitor.account.v1");
    readonly string file;
    readonly DrakoServices services;
    readonly HttpClient http;
    readonly DrakoReleases releases;
    readonly object gate=new object();
    Saved saved;
    bool damaged,finishing,closed;

    public DrakoAccount(string file,DrakoServices services=null){
        this.file=file;this.services=services??new DrakoServices();releases=new DrakoReleases(this.services.Releases);
        http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
            Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=262144};
    }

    // Storage. Every change is written first and shown only after the write succeeds.
    static string Json(object value)=>new JavaScriptSerializer().Serialize(value);
    static Saved Parse(string text){
        var value=new JavaScriptSerializer().Deserialize<Saved>(text);
        if(value==null||string.IsNullOrEmpty(value.Device)||value.People==null||value.Ending==null)throw new InvalidDataException();
        value.People.RemoveAll(p=>p==null||p.Id<=0);
        foreach(var p in value.People){p.Name=p.Name??"";p.Email=p.Email??"";p.Token=p.Token??"";}
        value.Ending.RemoveAll(string.IsNullOrEmpty);
        if(!value.People.Any(p=>p.Id==value.Current&&p.Token!=""))value.Current=0;
        return value;
    }
    static T Retry<T>(Func<T> action){
        for(int turn=0;;turn++){
            try{return action();}
            catch(Exception ex)when(turn<3&&(ex is IOException||ex is UnauthorizedAccessException)&&!(ex is FileNotFoundException)&&!(ex is DirectoryNotFoundException)){Thread.Sleep(40<<turn);}
        }
    }
    // A busy file is not an empty one: it throws, and nobody is signed out because of it.
    Saved Read(){
        if(saved!=null)return saved;
        byte[] data;
        try{data=Retry(()=>File.ReadAllBytes(file));}
        catch(FileNotFoundException){return saved=new Saved();}
        catch(DirectoryNotFoundException){return saved=new Saved();}
        try{return saved=Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(data,entropy,DataProtectionScope.CurrentUser)));}
        catch(Exception ex)when(ex is CryptographicException||ex is ArgumentException||ex is InvalidOperationException||ex is InvalidDataException){
            damaged=true;return saved=new Saved{Known=true};
        }
    }
    void Write(Saved next){
        Directory.CreateDirectory(Path.GetDirectoryName(file));
        var temp=file+".new";
        var data=ProtectedData.Protect(Encoding.UTF8.GetBytes(Json(next)),entropy,DataProtectionScope.CurrentUser);
        Retry(()=>{
            if(damaged){File.Copy(file,file+".damaged",true);damaged=false;}
            File.WriteAllBytes(temp,data);
            if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
            return true;
        });
        saved=next;
    }
    bool Change(Action<Saved> edit){
        lock(gate){
            try{
                var next=Parse(Json(Read()));
                edit(next);
                Write(next);
                Told();
                return true;
            }catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is CryptographicException){return false;}
        }
    }
    public bool Load(){
        lock(gate)try{Read();return true;}catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException){return false;}
    }
    static Person Copy(Person p)=>p==null?null:new Person{Id=p.Id,Name=p.Name,Email=p.Email,Token=p.Token};
    public Person Current{get{lock(gate)return Copy(saved?.People.Find(p=>p.Id==saved.Current));}}
    public Person[] People{get{lock(gate)return saved==null?new Person[0]:saved.People.Select(Copy).ToArray();}}

    // Local actions work offline. The server is told in the background.
    public bool SignOut()=>Change(s=>s.Current=0);
    public bool Switch(long id){
        bool open=false;
        return Change(s=>{open=s.People.Any(p=>p.Id==id&&p.Token!="");if(open)s.Current=id;})&&open;
    }
    static void End(Saved s,Person p){if(p.Token!="")s.Ending.Add(p.Token);p.Token="";}
    public bool Remove(long id)=>Change(s=>{
        foreach(var p in s.People.Where(p=>p.Id==id))End(s,p);
        s.People.RemoveAll(p=>p.Id==id);
        if(s.Current==id)s.Current=0;
    });
    public bool SignOutEverywhere()=>Change(s=>{foreach(var p in s.People)End(s,p);s.Current=0;});

    sealed class Reply {
        public int Status;
        public string Raw="";
        public Row Body=new Row();
        public string Text(string key)=>Body.TryGetValue(key,out var v)?v as string??"":"";
        public long Number(string key)=>Digits(Body.TryGetValue(key,out var v)?v:null);
        public bool Refused=>Status>=400&&Status<500&&Status!=429;
    }
    static long Digits(object value){
        var text=value is int||value is long?value.ToString():value as string??"";
        return text.Length>0&&text.All(c=>c>='0'&&c<='9')&&long.TryParse(text,out long number)?number:0;
    }
    // Status 0 means no usable answer, which says nothing about the session.
    static async Task<Reply> Send(HttpClient client,string url,HttpContent content,string token,CancellationToken stop){
        try{
            using(var request=new HttpRequestMessage(HttpMethod.Post,url){Content=content}){
                if(token!=null&&!request.Headers.TryAddWithoutValidation("Authorization",token))return new Reply();
                using(var response=await client.SendAsync(request,stop).ConfigureAwait(false)){
                    var reply=new Reply{Status=(int)response.StatusCode,Raw=await response.Content.ReadAsStringAsync().ConfigureAwait(false)};
                    try{reply.Body=new JavaScriptSerializer().Deserialize<Row>(reply.Raw)??new Row();}
                    catch(Exception ex)when(ex is ArgumentException||ex is InvalidOperationException){if(reply.Status==200)reply.Status=0;}
                    return reply;
                }
            }
        }catch(Exception ex)when(ex is HttpRequestException||ex is OperationCanceledException||ex is IOException||ex is InvalidOperationException){return new Reply();}
    }
    static HttpContent Body(object value)=>new StringContent(Json(value),new UTF8Encoding(false),"application/json");
    // A sign-in spends a one-time code, so its answer is worth a long wait. A request with a key can be repeated.
    async Task<Reply> Post(string path,object body,string token=null){
        using(var limit=new CancellationTokenSource(TimeSpan.FromSeconds(token==null?30:8)))
            return await Send(http,services.Api+path,Body(body),token,limit.Token).ConfigureAwait(false);
    }

    // A key starts with base64url("email::session") or base64url("email").
    static bool Owner(string token,out string email,out string session){
        email=session="";
        if(token.Length==0||token.Length>8192||token.Any(c=>c<=' '||c>'~'))return false;
        var head=token.Split('.')[0].Replace('-','+').Replace('_','/');
        try{
            var text=new UTF8Encoding(false,true).GetString(Convert.FromBase64String(head.PadRight((head.Length+3)/4*4,'=')));
            int split=text.LastIndexOf("::",StringComparison.Ordinal);
            email=split<0?text:text.Substring(0,split);session=split<0?"":text.Substring(split+2);
            return email.Contains("@");
        }catch(ArgumentException){return false;}catch(FormatException){return false;}
    }
    static bool SameSession(string a,string b)=>a!=""&&a==b||Owner(a,out _,out var left)&&Owner(b,out _,out var right)&&left!=""&&left==right;
    static string Url64(byte[] data)=>Convert.ToBase64String(data).TrimEnd('=').Replace('+','-').Replace('/','_');
    static string Secret(){
        var data=new byte[32];
        using(var random=RandomNumberGenerator.Create())random.GetBytes(data);
        return Url64(data);
    }
    static string Challenge(string verifier){using(var hash=SHA256.Create())return Url64(hash.ComputeHash(Encoding.ASCII.GetBytes(verifier)));}

    static readonly string version=typeof(DrakoAccount).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version??"";
    string Device{get{lock(gate)return saved.Device;}}
    Row WithDevice(Row body){
        body["app_scope"]=Scope;body["platform"]="windows";body["app_version"]=version;body["device_identifier"]=Device;body["device_model"]=Called;
        return body;
    }
    // A new key replaces the previous one on the server, so the file must accept changes first.
    bool Ready()=>Load()&&Change(s=>{});
    static SignInAnswer Silent(Reply reply)=>reply.Status==429?SignInAnswer.Limited:SignInAnswer.Offline;

    public static bool Address(string text,out string email){
        email=(text??"").Trim().ToLowerInvariant();
        int at=email.IndexOf('@');
        return at>0&&at==email.LastIndexOf('@')&&at<email.Length-1&&email.Length<=320&&!email.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c));
    }
    public async Task<SignInAnswer> SendCode(string address){
        if(!Address(address,out var email))return SignInAnswer.BadEmail;
        var reply=await Post("/api/login/code/send",new Row{["email"]=email}).ConfigureAwait(false);
        // The server answers 401 when the code is on its way.
        if(reply.Status==401&&reply.Raw.Contains("CODE_SENDING_TO_EMAIL"))return SignInAnswer.Done;
        if(reply.Status/100==2){
            if(reply.Text("token")=="")return SignInAnswer.Done;
            await CloseUnused(reply.Text("token")).ConfigureAwait(false);
            return SignInAnswer.Failed;
        }
        return reply.Status==400||reply.Status==422?SignInAnswer.BadEmail:reply.Refused?SignInAnswer.Failed:Silent(reply);
    }
    // expected is the account being signed in again, or 0 for any account.
    public async Task<SignInAnswer> EnterCode(long expected,string address,string text){
        if(!Address(address,out var email))return SignInAnswer.BadEmail;
        text=new string((text??"").Where(c=>!char.IsWhiteSpace(c)).ToArray());
        if(text==""||!text.All(c=>c>='0'&&c<='9')||!int.TryParse(text,out int code))return SignInAnswer.WrongCode;
        if(!Ready())return SignInAnswer.Unsaved;
        var reply=await Post("/api/login/code/verify",WithDevice(new Row{["email"]=email,["code"]=code})).ConfigureAwait(false);
        if(reply.Status!=200)return reply.Status==401?SignInAnswer.WrongCode:reply.Refused?SignInAnswer.Failed:Silent(reply);
        return await Accept(reply,email,expected,CancellationToken.None).ConfigureAwait(false);
    }

    sealed class Owned {
        public int Status;
        public long Id;
        public string Name="",Email="";
    }
    async Task<Owned> WhoOwns(string token){
        var reply=await Post("/api/rpc",new Row{["id"]=Device,["is_json"]=true,["method"]="get_user_data",["params"]=new{data=new{}}},token).ConfigureAwait(false);
        if(reply.Status!=200)return new Owned{Status=reply.Status};
        if(reply.Body.TryGetValue("error",out var error)&&error!=null)return new Owned();
        var row=new Reply{Body=reply.Body.TryGetValue("result",out var result)&&result is Row inner?inner:reply.Body};
        long id=row.Number("user_id");
        if(id==0)id=row.Number("active_account_id");
        if(id==0&&row.Body.TryGetValue("principal",out var principal)&&principal is Row who)id=new Reply{Body=who}.Number("subject");
        return id==0||row.Text("email")==""?new Owned():new Owned{Status=200,Id=id,Name=row.Text("user_name").Trim(),Email=row.Text("email").Trim()};
    }
    // Every way in ends here. Nothing is kept until the server has named the owner of the new key.
    // email is the address that was signed in, or "" if only the server knows it.
    async Task<SignInAnswer> Accept(Reply reply,string email,long expected,CancellationToken stop){
        string token=reply.Text("token").Trim();
        if(!Owner(token,out var owner,out _))return SignInAnswer.Failed;
        string named=reply.Text("email").Trim();
        if(email=="")email=named;
        bool Mine(string address)=>string.Equals(owner,address,StringComparison.OrdinalIgnoreCase);
        var refusal=Mine(email)&&(named==""||Mine(named))?SignInAnswer.Done:SignInAnswer.Failed;
        var me=new Owned();
        for(int turn=0;turn<4&&refusal==SignInAnswer.Done&&(me.Status==0||me.Status==429||me.Status>=500);turn++){
            if(turn>0)await Task.Delay(250<<turn).ConfigureAwait(false);
            me=await WhoOwns(token).ConfigureAwait(false);
        }
        // The code is spent and the session is open. If the server is only too busy to repeat whose it is,
        // the number from the sign-in itself is enough.
        if((me.Status==0||me.Status==429||me.Status>=500)&&reply.Number("user_id")>0)
            me=new Owned{Status=200,Id=reply.Number("user_id"),Name=reply.Text("user_name").Trim(),Email=owner};
        if(refusal==SignInAnswer.Done)refusal=me.Status==401?SignInAnswer.Failed:me.Status!=200?Silent(new Reply{Status=me.Status}):
            !Mine(me.Email)?SignInAnswer.Failed:
            expected>0&&me.Id!=expected?SignInAnswer.Another:stop.IsCancellationRequested?SignInAnswer.Cancelled:SignInAnswer.Done;
        if(refusal==SignInAnswer.Done&&!Change(s=>{
            var person=s.People.Find(p=>p.Id==me.Id);
            if(person==null)s.People.Add(person=new Person{Id=me.Id});
            if(!SameSession(person.Token,token))End(s,person);
            s.Ending.RemoveAll(old=>SameSession(old,token));
            if(me.Name!=""||person.Name==null)person.Name=me.Name;
            person.Email=me.Email;person.Token=token;
            s.Current=me.Id;s.Known=true;
            while(s.People.Count>Remembered){
                int old=s.People.FindIndex(p=>p.Token=="");
                if(old<0)break;
                s.People.RemoveAt(old);
            }
        }))refusal=SignInAnswer.Unsaved;
        // A known account keeps working under its new key even if another one was wanted.
        else if(refusal==SignInAnswer.Another||refusal==SignInAnswer.Cancelled)Change(s=>{
            var known=s.People.Find(p=>p.Id==me.Id&&p.Token!="");
            if(known==null)return;
            if(!SameSession(known.Token,token))End(s,known);
            known.Token=token;
        });
        if(refusal!=SignInAnswer.Done)await CloseUnused(token).ConfigureAwait(false);
        return refusal;
    }
    // A key that is not kept is closed at once. A session already in use stays.
    async Task CloseUnused(string token){
        if(!Load())return;
        lock(gate)if(saved.People.Any(p=>SameSession(p.Token,token)))return;
        if(await Close(token).ConfigureAwait(false)!=200)Change(s=>s.Ending.Add(token));
    }

    // 200: closed or already gone. Any other status: ask later.
    async Task<int> Close(string token){
        var reply=await Post("/api/logoff",new{logoff=true,device_identifier=(string)null,app_scope=Scope},token).ConfigureAwait(false);
        if(reply.Status==200)return reply.Body.TryGetValue("logged_off",out var done)&&done is true?200:500;
        return reply.Status==401?200:reply.Status;
    }
    public async Task Finish(){
        lock(gate){if(finishing||saved==null)return;finishing=true;}
        var tried=new HashSet<string>();
        while(true){
            string token;
            lock(gate){
                token=saved.Ending.Find(t=>!tried.Contains(t));
                if(token==null){finishing=false;return;}
            }
            tried.Add(token);
            int closed=0;
            for(int turn=0;turn<3&&(closed==0||closed>=500);turn++){
                if(turn>0)await Task.Delay(turn*1000).ConfigureAwait(false);
                closed=await Close(token).ConfigureAwait(false);
            }
            if(closed==200)Change(s=>s.Ending.Remove(token));
            // Without a server, or when it asks to slow down, the rest waits. A key it cannot close does not hold up the others.
            else if(closed==0||closed==429){lock(gate)finishing=false;return;}
        }
    }
    // Ended only on an explicit refusal. No answer keeps the session.
    public Task<SignInAnswer> Check()=>Check(Current);
    async Task<SignInAnswer> Check(Person person){
        if(person==null)return SignInAnswer.Done;
        var me=await WhoOwns(person.Token).ConfigureAwait(false);
        if(me.Status==401||me.Status==200&&me.Id!=person.Id){
            bool ended=false;
            Change(s=>{
                var kept=s.People.Find(p=>p.Id==person.Id&&p.Token==person.Token);
                if(kept==null)return;
                if(me.Status==200)End(s,kept);
                kept.Token="";ended=true;
                if(s.Current==kept.Id)s.Current=0;
            });
            return ended?SignInAnswer.Ended:SignInAnswer.Done;
        }
        if(me.Status!=200)return SignInAnswer.Offline;
        if(me.Name!=person.Name||me.Email!=person.Email)
            Change(s=>{var kept=s.People.Find(p=>p.Id==person.Id);if(kept!=null){kept.Name=me.Name;kept.Email=me.Email;}});
        return SignInAnswer.Done;
    }

    // A key lives for a limited time and is exchanged for a new one long before its end.
    async Task<SignInAnswer> Renew(Person person){
        var reply=await Post("/api/native/auth/v1/refresh",new Row(),"Bearer "+person.Token).ConfigureAwait(false);
        if(reply.Status==401)return await Check(person).ConfigureAwait(false);
        string token=reply.Text("token").Trim();
        if(reply.Status!=200||!SameSession(person.Token,token))return SignInAnswer.Offline;
        bool kept=true;
        // The key may have been replaced or signed out meanwhile.
        if(!Change(s=>{var p=s.People.Find(x=>x.Id==person.Id&&x.Token==person.Token);kept=p!=null;if(kept)p.Token=token;}))return SignInAnswer.Unsaved;
        if(!kept)await CloseUnused(token).ConfigureAwait(false);
        return SignInAnswer.Done;
    }
    // The second part of a key is its last moment as text.
    static TimeSpan Half(string token){
        var parts=token.Split('.');
        try{
            var text=parts.Length<2?"":Encoding.UTF8.GetString(Convert.FromBase64String(parts[1].Replace('-','+').Replace('_','/').PadRight((parts[1].Length+3)/4*4,'=')));
            if(DateTime.TryParse(text,System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AdjustToUniversal|System.Globalization.DateTimeStyles.AssumeUniversal,out var last)){
                double minutes=(last-DateTime.UtcNow).TotalMinutes/2;
                return TimeSpan.FromMinutes(Math.Max(1,Math.Min(minutes,1440)));
            }
        }catch(FormatException){}
        return TimeSpan.FromHours(6);
    }
    // Runs while Monitor is open: every saved account at the start, then before its key runs out.
    public async Task Keep(CancellationToken stop,Action ended,int tick=30000){
        var due=new Dictionary<long,DateTime>();
        var failures=new Dictionary<long,int>();
        for(bool start=true;;start=false){
            foreach(var p in People.Where(p=>p.Token!="")){
                if(!due.TryGetValue(p.Id,out var at))due[p.Id]=at=start?DateTime.UtcNow:DateTime.UtcNow+Half(p.Token);
                if(at>DateTime.UtcNow||stop.IsCancellationRequested)continue;
                var answer=await Renew(p).ConfigureAwait(false);
                if(answer==SignInAnswer.Ended){due.Remove(p.Id);ended?.Invoke();continue;}
                if(answer==SignInAnswer.Done){failures[p.Id]=0;due[p.Id]=DateTime.UtcNow+Half(People.FirstOrDefault(x=>x.Id==p.Id)?.Token??"");continue;}
                failures.TryGetValue(p.Id,out int turn);failures[p.Id]=turn+1;
                due[p.Id]=DateTime.UtcNow+TimeSpan.FromSeconds(Math.Min(1800,30<<Math.Min(turn,6)));
            }
            try{await Task.Delay(tick,stop).ConfigureAwait(false);}catch(OperationCanceledException){return;}
        }
    }
}
