using static Loc;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Row=System.Collections.Generic.Dictionary<string,object>;

enum SignInAnswer {Done,Denied,Expired,Ended,Offline,Another,Limited,Failed,Unsaved,TimedOut,Cancelled,NoBrowser}

// The Drako account is optional: no other part of Monitor reads it. The password is entered only on
// the Drako page. Session keys stay in one DPAPI file and never reach a URL, a log or the clipboard.
sealed class DrakoAccount {
    public sealed class Person {
        public long Id;
        public string Name="",Email="",Token="";
    }
    sealed class Saved {
        public string Device=Guid.NewGuid().ToString("N");
        public long Current;
        public List<Person> People=new List<Person>();
        // Sessions closed on this PC that the server has not confirmed yet.
        public List<string> Ending=new List<string>();
    }
    const string Scope="monitor";
    const int Remembered=8;
    static readonly byte[] entropy=Encoding.UTF8.GetBytes("DrakoMonitor.account.v1");
    readonly string file,api,site;
    readonly TimeSpan patience;
    readonly HttpClient http;
    readonly object gate=new object();
    Saved saved;
    bool damaged,finishing;

    public DrakoAccount(string file,string api="https://api.drako.world",string site="https://drako.world",int waitSeconds=300){
        this.file=file;this.api=api;this.site=site;patience=TimeSpan.FromSeconds(waitSeconds);
        http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
            Timeout=TimeSpan.FromSeconds(8),MaxResponseContentBufferSize=262144};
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
            damaged=true;return saved=new Saved();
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
        public Row Body=new Row();
        public string Text(string key)=>Body.TryGetValue(key,out var v)?v as string??"":"";
        public long Number(string key){
            if(!Body.TryGetValue(key,out var v))return 0;
            return v is int i?i:v is long l?l:0;
        }
    }
    // Status 0 means no usable answer, which says nothing about the session.
    async Task<Reply> Post(string path,object body,string token,CancellationToken stop){
        try{
            using(var request=new HttpRequestMessage(HttpMethod.Post,api+path)){
                request.Content=new StringContent(Json(body),new UTF8Encoding(false),"application/json");
                if(token!=null&&!request.Headers.TryAddWithoutValidation("Authorization",token))return new Reply();
                using(var response=await http.SendAsync(request,stop).ConfigureAwait(false)){
                    var reply=new Reply{Status=(int)response.StatusCode};
                    var text=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    try{reply.Body=new JavaScriptSerializer().Deserialize<Row>(text)??new Row();}
                    catch(Exception ex)when(ex is ArgumentException||ex is InvalidOperationException){if(reply.Status==200)reply.Status=0;}
                    return reply;
                }
            }
        }catch(Exception ex)when(ex is HttpRequestException||ex is OperationCanceledException||ex is IOException||ex is InvalidOperationException){return new Reply();}
    }

    // A key starts with base64url("email::session").
    static bool Owner(string token,out string email,out string session){
        email=session="";
        if(token.Length==0||token.Length>8192||token.Any(c=>c<=' '||c>'~'))return false;
        var head=token.Split('.')[0].Replace('-','+').Replace('_','/');
        try{
            var text=new UTF8Encoding(false,true).GetString(Convert.FromBase64String(head.PadRight((head.Length+3)/4*4,'=')));
            int split=text.LastIndexOf("::",StringComparison.Ordinal);
            if(split<=0||split+2>=text.Length)return false;
            email=text.Substring(0,split);session=text.Substring(split+2);
            return true;
        }catch(ArgumentException){return false;}catch(FormatException){return false;}
    }
    static bool SameSession(string a,string b)=>Owner(a,out _,out var left)&&Owner(b,out _,out var right)&&left==right;
    static string Url64(byte[] data)=>Convert.ToBase64String(data).TrimEnd('=').Replace('+','-').Replace('/','_');
    static string Secret(){
        var data=new byte[32];
        using(var random=RandomNumberGenerator.Create())random.GetBytes(data);
        return Url64(data);
    }

    // The address of the Drako page and the names it returns are defined only here.
    string Page(string challenge,string state,int port)=>
        site+"/login/program?app_scope="+Scope+"&code_challenge="+challenge+"&state="+state+"&port="+port;

    // expected is the account being signed in again, or 0 for any account.
    public async Task<SignInAnswer> SignIn(long expected,Action<string> open,CancellationToken stop){
        if(!Load())return SignInAnswer.Unsaved;
        string verifier=Secret(),challenge;
        using(var hash=SHA256.Create())challenge=Url64(hash.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        var (answer,code)=await Approval(challenge,open,stop).ConfigureAwait(false);
        if(answer!=SignInAnswer.Done)return answer;
        string device;
        lock(gate)device=saved.Device;
        // The server replaces the previous session of this PC, so the file must accept changes first.
        if(!Change(s=>{}))return SignInAnswer.Unsaved;
        // The exchange is not cancelled halfway, or the server would keep a session nobody holds.
        var reply=await Post("/api/login/companion/exchange",new{request_id=code,app_scope=Scope,code_verifier=verifier,
            device_identifier=device+":"+Scope,platform="windows"},null,CancellationToken.None).ConfigureAwait(false);
        if(reply.Status!=200)return reply.Status==401?SignInAnswer.Expired:reply.Status==429?SignInAnswer.Limited:
            reply.Status==0||reply.Status>=500?SignInAnswer.Offline:SignInAnswer.Failed;
        string token=reply.Text("token"),email=reply.Text("email");
        long id=reply.Number("user_id");
        if(!Owner(token,out var owner,out _))return SignInAnswer.Failed;
        var refusal=id<=0||!string.Equals(owner,email,StringComparison.OrdinalIgnoreCase)?SignInAnswer.Failed:
            expected>0&&id!=expected?SignInAnswer.Another:stop.IsCancellationRequested?SignInAnswer.Cancelled:SignInAnswer.Done;
        if(refusal==SignInAnswer.Done&&!Change(s=>{
            var person=s.People.Find(p=>p.Id==id);
            if(person==null)s.People.Add(person=new Person{Id=id});
            if(!SameSession(person.Token,token))End(s,person);
            s.Ending.RemoveAll(old=>SameSession(old,token));
            person.Name=reply.Text("user_name");person.Email=email;person.Token=token;
            s.Current=id;
            while(s.People.Count>Remembered){
                int old=s.People.FindIndex(p=>p.Token=="");
                if(old<0)break;
                s.People.RemoveAt(old);
            }
        }))refusal=SignInAnswer.Unsaved;
        // A known account keeps working under its new key even if another one was wanted.
        else if(refusal==SignInAnswer.Another||refusal==SignInAnswer.Cancelled)Change(s=>{
            var known=s.People.Find(p=>p.Id==id&&p.Token!="");
            if(known==null)return;
            if(!SameSession(known.Token,token))End(s,known);
            known.Token=token;
        });
        if(refusal!=SignInAnswer.Done)await CloseUnused(token).ConfigureAwait(false);
        return refusal;
    }
    // A key that is not kept is closed at once. A session already in use stays.
    async Task CloseUnused(string token){
        lock(gate)if(saved.People.Any(p=>SameSession(p.Token,token)))return;
        if(await Close(token).ConfigureAwait(false)!=true)Change(s=>s.Ending.Add(token));
    }

    async Task<(SignInAnswer,string)> Approval(string challenge,Action<string> open,CancellationToken stop){
        var listener=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        try{listener.Start(8);}catch(SocketException){return (SignInAnswer.Failed,"");}
        var result=new TaskCompletionSource<(SignInAnswer,string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        try{
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            var state=Secret();
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(stop)){
                limit.CancelAfter(patience);
                using(limit.Token.Register(()=>result.TrySetResult((stop.IsCancellationRequested?SignInAnswer.Cancelled:SignInAnswer.TimedOut,"")))){
                    _ = Listen(listener,port,state,result);
                    try{open(Page(challenge,state,port));}catch(Exception){result.TrySetResult((SignInAnswer.NoBrowser,""));}
                    return await result.Task.ConfigureAwait(false);
                }
            }
        }finally{listener.Stop();}
    }
    static async Task Listen(TcpListener listener,int port,string state,TaskCompletionSource<(SignInAnswer,string)> result){
        try{while(!result.Task.IsCompleted)_ = Serve(await listener.AcceptTcpClientAsync().ConfigureAwait(false),port,state,result);}
        catch(ObjectDisposedException){}catch(SocketException){}catch(InvalidOperationException){}
    }
    static async Task Serve(TcpClient client,int port,string state,TaskCompletionSource<(SignInAnswer,string)> result){
        using(client)using(var idle=new CancellationTokenSource(10000))using(idle.Token.Register(client.Close)){
            try{
                var stream=client.GetStream();
                var data=new byte[8192];
                int size=0;
                string head="";
                while(size<data.Length&&head.IndexOf("\r\n\r\n",StringComparison.Ordinal)<0){
                    int read=await stream.ReadAsync(data,size,data.Length-size).ConfigureAwait(false);
                    if(read==0)return;
                    size+=read;head=Encoding.ASCII.GetString(data,0,size);
                }
                var (answer,code)=Returned(head,port,state);
                bool known=answer!=SignInAnswer.Failed;
                var text=known?Tr(answer==SignInAnswer.Done?"Account.pageDone":"Account.pageDenied"):"404";
                var page=Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>Drako Monitor</title><style>body{font:18px 'Segoe UI',sans-serif;max-width:32em;margin:18vh auto;padding:0 24px;color:#17324a;background:#f4f7fa}</style><h1>Drako Monitor</h1><p>"+WebUtility.HtmlEncode(text)+"</p>");
                var top=Encoding.ASCII.GetBytes("HTTP/1.1 "+(known?"200 OK":"404 Not Found")+"\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "+page.Length+
                    "\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'\r\nConnection: close\r\n\r\n");
                try{
                    await stream.WriteAsync(top,0,top.Length).ConfigureAwait(false);
                    await stream.WriteAsync(page,0,page.Length).ConfigureAwait(false);
                    client.Client.Shutdown(SocketShutdown.Send);
                }finally{if(known)result.TrySetResult((answer,code));}
            }catch(Exception ex)when(ex is IOException||ex is ObjectDisposedException||ex is SocketException||ex is InvalidOperationException){}
        }
    }
    // Failed means the request did not come from the page opened for this sign-in. It is ignored.
    static (SignInAnswer,string) Returned(string head,int port,string state){
        var refused=(SignInAnswer.Failed,"");
        var lines=head.Split(new[]{"\r\n"},StringSplitOptions.None);
        var first=lines[0].Split(' ');
        if(first.Length!=3||first[0]!="GET"||!first[1].StartsWith("/?",StringComparison.Ordinal))return refused;
        if(!lines.Any(l=>l.StartsWith("Host:",StringComparison.OrdinalIgnoreCase)&&l.Substring(5).Trim()=="127.0.0.1:"+port))return refused;
        var fields=new Dictionary<string,string>();
        foreach(var part in first[1].Substring(2).Split('&')){
            int split=part.IndexOf('=');
            if(split<=0||fields.ContainsKey(part.Substring(0,split)))return refused;
            fields.Add(part.Substring(0,split),part.Substring(split+1));
        }
        if(!fields.TryGetValue("state",out var given)||given!=state)return refused;
        if(fields.ContainsKey("error"))return (SignInAnswer.Denied,"");
        return fields.TryGetValue("code",out var code)&&Guid.TryParseExact(code,"D",out var id)?(SignInAnswer.Done,id.ToString("D")):refused;
    }

    // true: closed or already gone. false: ask later. null: the server asks to slow down.
    async Task<bool?> Close(string token){
        var reply=await Post("/api/logoff",new{logoff=true,device_identifier=(string)null,app_scope=Scope},token,CancellationToken.None).ConfigureAwait(false);
        if(reply.Status==429)return null;
        return reply.Status==401||reply.Status==200&&reply.Body.TryGetValue("logged_off",out var done)&&done is true;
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
            bool? closed=false;
            for(int turn=0;turn<3&&closed==false;turn++){
                if(turn>0)await Task.Delay(turn*1000).ConfigureAwait(false);
                closed=await Close(token).ConfigureAwait(false);
            }
            if(closed==true)Change(s=>s.Ending.Remove(token));
            else{lock(gate)finishing=false;return;}
        }
    }
    // Ended only on an explicit refusal. No answer keeps the session.
    public async Task<SignInAnswer> Check(){
        var person=Current;
        if(person==null)return SignInAnswer.Done;
        string device;
        lock(gate)device=saved.Device;
        var reply=await Post("/api/rpc",new{id=device+":"+Scope,is_json=true,method="get_user_data",@params=new{data=new{}}},person.Token,CancellationToken.None).ConfigureAwait(false);
        if(reply.Status==401){
            bool ended=false;
            Change(s=>{
                var kept=s.People.Find(p=>p.Id==person.Id&&p.Token==person.Token);
                if(kept==null)return;
                kept.Token="";ended=true;
                if(s.Current==kept.Id)s.Current=0;
            });
            return ended?SignInAnswer.Ended:SignInAnswer.Done;
        }
        if(reply.Status!=200||!reply.Body.TryGetValue("result",out var value)||!(value is Row row))return SignInAnswer.Offline;
        var fresh=new Reply{Body=row};
        string name=fresh.Text("user_name"),email=fresh.Text("email");
        if(fresh.Number("user_id")==person.Id&&email!=""&&(name!=person.Name||email!=person.Email))
            Change(s=>{var kept=s.People.Find(p=>p.Id==person.Id);if(kept!=null){kept.Name=name;kept.Email=email;}});
        return SignInAnswer.Done;
    }
}

partial class MonitorWindow {
    DrakoAccount account;
    DateTime accountChecked;
    // Finishes sign-outs that the server has not confirmed. Without a saved account there is no request.
    void StartAccount(){
        if(demo||Profile.FirstRun)return;
        account=new DrakoAccount(System.IO.Path.Combine(Profile.Root,"account.dat"));
        Task.Run(()=>{if(account.Load())_ = account.Finish();});
    }
    string AccountCaption(){
        var person=account?.Current;
        return (person==null?Tr("Account.signIn"):person.Name!=""?person.Name:person.Email)+"   ›";
    }
    static string AccountProblem(SignInAnswer answer){
        switch(answer){
            case SignInAnswer.Done:case SignInAnswer.Cancelled:return "";
            case SignInAnswer.Denied:return Tr("Account.denied");
            case SignInAnswer.Expired:return Tr("Account.expired");
            case SignInAnswer.Ended:return Tr("Account.ended");
            case SignInAnswer.Offline:return Tr("Account.offline");
            case SignInAnswer.Another:return Tr("Account.another");
            case SignInAnswer.Limited:return Tr("Account.limited");
            case SignInAnswer.Unsaved:return Tr("Account.unsaved");
            case SignInAnswer.TimedOut:return Tr("Account.timedOut");
            case SignInAnswer.NoBrowser:return Tr("Account.noBrowser");
            default:return Tr("Account.failed");
        }
    }
    UIElement AccountPanel(Action changed,Action<string> browser=null){
        var panel=new StackPanel{Margin=new Thickness(4,0,4,6)};
        browser=browser??(url=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true})?.Dispose());
        CancellationTokenSource waiting=null;
        string ask="",problem="";
        long target=0;
        bool busy=false,gone=false;
        Button first=null;
        Button Act(string label,Action action,bool primary=false,bool selected=false){
            var b=Btn(label,action,selected,primary);
            b.IsEnabled=!busy;b.Margin=new Thickness(0,0,8,8);
            if(first==null)first=b;
            return b;
        }
        TextBlock Text(string text,double size=14,string ink=Muted){
            var t=WrapText(text,size,ink);t.Margin=new Thickness(0,0,0,12);return t;
        }
        async void Run(Func<bool> action,bool check=false){
            if(busy)return;
            busy=true;problem="";
            bool saved=await Task.Run(action);
            var answer=saved?SignInAnswer.Done:SignInAnswer.Unsaved;
            _ = Task.Run(()=>account.Finish());
            if(saved){
                ask="";changed();
                if(check){Draw();accountChecked=DateTime.UtcNow;answer=await account.Check();changed();}
            }
            busy=false;problem=AccountProblem(answer==SignInAnswer.Offline?SignInAnswer.Done:answer);
            if(!gone)Draw();
        }
        async void Enter(long expected){
            if(busy)return;
            busy=true;problem="";
            var mine=waiting=new CancellationTokenSource();
            Draw();
            var answer=await Task.Run(()=>account.SignIn(expected,browser,mine.Token));
            waiting=null;mine.Dispose();busy=false;
            if(answer==SignInAnswer.Done)accountChecked=DateTime.UtcNow;
            problem=AccountProblem(answer);
            _ = Task.Run(()=>account.Finish());
            changed();
            if(!gone)Draw();
        }
        UIElement Card(DrakoAccount.Person p,UIElement right,bool active=false){
            var who=Stack(WrapText(p.Name!=""?p.Name:p.Email,15,active?Teal:Ink,true));
            if(p.Name!="")who.Children.Add(WrapText(p.Email,13));
            if(p.Token=="")who.Children.Add(WrapText(Tr("Account.again"),13,Amber));
            var row=Folding(430,who,right);row.Margin=new Thickness(0,4,0,12);return row;
        }
        void Draw(){
            panel.Children.Clear();first=null;
            var people=account.People;
            var me=account.Current;
            if(waiting!=null){
                panel.Children.Add(Text(Tr("Account.wait"),15,Ink));
                var stop=Btn(Tr("Cancel"),()=>waiting?.Cancel(),true);
                stop.HorizontalAlignment=HorizontalAlignment.Left;first=stop;panel.Children.Add(stop);
            }else if(ask!=""){
                bool all=ask=="all";
                var chosen=people.FirstOrDefault(p=>p.Id==target);
                panel.Children.Add(Text(Tr(all?"Account.askAll":"Account.askRemove"),17,Ink));
                panel.Children.Add(Text(all?Tr("Account.allText"):(chosen?.Email??"")+"\n"+Tr("Account.removeText")));
                var keep=Act(Tr("Cancel"),()=>{ask="";problem="";Draw();},false,true);
                var sure=Act(Tr(all?"Account.everywhere":"Account.remove"),()=>Run(all?(Func<bool>)account.SignOutEverywhere:()=>account.Remove(target)));
                sure.Foreground=Paint(Red);
                panel.Children.Add(new WrapPanel{Children={keep,sure}});
            }else{
                if(me!=null)panel.Children.Add(Card(me,T("●  "+Tr("Account.active"),13,Teal,true),true));
                else{
                    panel.Children.Add(Text(Tr("Account.none"),15,Ink));
                    panel.Children.Add(Text(Tr("Account.how")));
                }
                var others=people.Where(p=>p.Id!=me?.Id).ToArray();
                if(me==null&&others.Length==0)panel.Children.Add(new WrapPanel{Children={Act(Tr("Account.browser"),()=>Enter(0),true)}});
                if(others.Length>0)panel.Children.Add(Text(Tr("Account.saved"),14,Ink));
                foreach(var p in others){
                    var use=Act(Tr(p.Token==""||me==null?"Account.signIn":"Switch"),()=>{if(p.Token=="")Enter(p.Id);else Run(()=>account.Switch(p.Id),true);},false,true);
                    var drop=Act(Tr("Account.remove"),()=>{ask="remove";target=p.Id;problem="";Draw();});
                    AutomationProperties.SetName(use,use.Content+" · "+p.Email);AutomationProperties.SetName(drop,drop.Content+" · "+p.Email);
                    panel.Children.Add(Card(p,Line(use,drop)));
                }
                if(me!=null||others.Length>0){
                    var actions=new WrapPanel{Margin=new Thickness(0,6,0,0)};
                    actions.Children.Add(Act(Tr("Account.add"),()=>Enter(0)));
                    if(me!=null){
                        actions.Children.Add(Act(Tr("Account.signOut"),()=>Run(account.SignOut)));
                        actions.Children.Add(Act(Tr("Account.remove"),()=>{ask="remove";target=me.Id;problem="";Draw();}));
                    }
                    if(people.Any(p=>p.Token!=""))actions.Children.Add(Act(Tr("Account.everywhere"),()=>{ask="all";problem="";Draw();}));
                    panel.Children.Add(actions);
                }
            }
            if(problem!=""){
                var note=Text(problem,14,Red);note.Margin=new Thickness(0,8,0,4);
                AutomationProperties.SetLiveSetting(note,AutomationLiveSetting.Assertive);
                panel.Children.Add(note);
            }
            if(panel.IsLoaded)first?.Focus();
        }
        panel.Loaded+=async(s,e)=>{
            gone=false;
            if(busy)return;
            busy=true;
            bool read=await Task.Run(()=>account.Load());
            var answer=read?SignInAnswer.Done:SignInAnswer.Unsaved;
            busy=false;problem=AccountProblem(answer);Draw();changed();
            _ = Task.Run(()=>account.Finish());
            if(!read||account.Current==null||DateTime.UtcNow-accountChecked<TimeSpan.FromMinutes(10))return;
            accountChecked=DateTime.UtcNow;
            answer=await account.Check();
            changed();
            if(gone||busy||ask!=""||answer!=SignInAnswer.Ended)return;
            problem=AccountProblem(answer);Draw();
        };
        // Closing the panel abandons an unfinished browser sign-in.
        panel.Unloaded+=(s,e)=>{gone=true;waiting?.Cancel();};
        return panel;
    }
}
