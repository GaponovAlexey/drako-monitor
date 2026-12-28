using static Loc;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Row=System.Collections.Generic.Dictionary<string,object>;

// Google opens its own page in the default browser. Monitor receives a one-time code on 127.0.0.1.
sealed partial class DrakoAccount {
    static readonly HttpClient googleHttp=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){
        Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=262144};
    public bool GoogleReady=>services.GoogleClient!=""&&services.GoogleSecret!=""&&services.GoogleKey!="";
    static string Back(int port)=>"http://127.0.0.1:"+port;
    static string Form(params string[] pairs)=>string.Join("&",Enumerable.Range(0,pairs.Length/2).Select(i=>pairs[i*2]+"="+Uri.EscapeDataString(pairs[i*2+1])));

    public async Task<SignInAnswer> EnterGoogle(long expected,Action<string> open,CancellationToken stop){
        if(!GoogleReady)return SignInAnswer.Failed;
        if(!Ready())return SignInAnswer.Unsaved;
        // Signing in again is about one account: Google is told which, and another one is refused before the server hears of it.
        string verifier=Secret(),known=expected>0?(People.FirstOrDefault(p=>p.Id==expected)?.Email??"").Trim():"";
        var ask=new List<string>{"response_type","code","scope","openid email profile","code_challenge",Challenge(verifier),"code_challenge_method","S256","prompt","select_account"};
        if(known!="")ask.AddRange(new[]{"login_hint",known});
        var (answer,returned)=await Approval((back,state)=>services.GooglePage+"?"+Form("client_id",services.GoogleClient,"redirect_uri",back,"state",state)+"&"+Form(ask.ToArray()),open,stop).ConfigureAwait(false);
        if(answer!=SignInAnswer.Done)return answer;
        int split=returned.IndexOf(' ');
        var form=new StringContent(Form("grant_type","authorization_code","code",returned.Substring(split+1),"code_verifier",verifier,
            "client_id",services.GoogleClient,"client_secret",services.GoogleSecret,"redirect_uri",Back(int.Parse(returned.Substring(0,split)))),
            new UTF8Encoding(false),"application/x-www-form-urlencoded");
        var keys=await Send(googleHttp,services.GoogleToken,form,null,stop).ConfigureAwait(false);
        var person=new Reply();
        foreach(var key in new[]{"id_token","access_token"}){
            if(person.Status==200||keys.Status!=200||keys.Text(key)=="")continue;
            person=await Send(googleHttp,services.GoogleIdentity+"?key="+Uri.EscapeDataString(services.GoogleKey),Body(new Row{
                ["postBody"]=Form(key,keys.Text(key),"providerId","google.com"),["requestUri"]="http://127.0.0.1",["returnSecureToken"]=true}),null,stop).ConfigureAwait(false);
        }
        if(stop.IsCancellationRequested)return SignInAnswer.Cancelled;
        if(person.Status!=200)return keys.Refused||person.Refused?SignInAnswer.Failed:Silent(person.Status==0?keys:person);
        if(person.Text("localId")==""||!Address(person.Text("email"),out var email))return SignInAnswer.Failed;
        if(known!=""&&!string.Equals(email,known,StringComparison.OrdinalIgnoreCase))return SignInAnswer.Another;
        // From here the server may open a session, so the request is not cancelled halfway.
        var reply=await Post("/api/oauth",WithDevice(new Row{["email"]=email,["pwd"]=person.Text("localId"),["user_name"]=person.Text("displayName"),
            ["url_photo"]=person.Text("photoUrl").Replace("s96-c","s300-c"),["id_token"]=person.Text("idToken")})).ConfigureAwait(false);
        if(reply.Status!=200)return reply.Refused?SignInAnswer.Failed:Silent(reply);
        return await Accept(reply,email,expected,stop).ConfigureAwait(false);
    }

    // Opens the page in the browser and waits for its answer on a free port of this PC.
    async Task<(SignInAnswer,string)> Approval(Func<string,string,string> page,Action<string> open,CancellationToken stop){
        var listener=new TcpListener(IPAddress.Loopback,0){ExclusiveAddressUse=true};
        try{listener.Start(8);}catch(SocketException){return (SignInAnswer.Failed,"");}
        var result=new TaskCompletionSource<(SignInAnswer,string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        try{
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            var state=Secret();
            using(var limit=CancellationTokenSource.CreateLinkedTokenSource(stop)){
                limit.CancelAfter(TimeSpan.FromSeconds(services.BrowserSeconds));
                using(limit.Token.Register(()=>result.TrySetResult((stop.IsCancellationRequested?SignInAnswer.Cancelled:SignInAnswer.TimedOut,"")))){
                    _ = Listen(listener,port,state,result);
                    try{open(page(Back(port),state));}catch(Exception){result.TrySetResult((SignInAnswer.NoBrowser,""));}
                    var (answer,code)=await result.Task.ConfigureAwait(false);
                    return (answer,answer==SignInAnswer.Done?port+" "+code:"");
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
        return fields.TryGetValue("code",out var code)&&code!=""?(SignInAnswer.Done,Uri.UnescapeDataString(code)):refused;
    }
}
