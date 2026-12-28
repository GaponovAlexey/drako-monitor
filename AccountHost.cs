using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Row=System.Collections.Generic.Dictionary<string,object>;

// Lets the other Drako programs of this Windows user come in after Monitor. A visitor learns who is
// signed in here and may ask to approve its own one-time request. No session key crosses the pipe.
sealed class DrakoHost:IDisposable {
    [StructLayout(LayoutKind.Sequential)]
    struct Attributes {public int Length;public IntPtr Descriptor;public int Inherit;}
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern SafePipeHandle CreateNamedPipe(string name,uint open,uint mode,uint instances,uint output,uint input,uint wait,ref Attributes security);

    const int Room=16;
    readonly DrakoNeighbour own;
    readonly DrakoNeighbour[] others;
    readonly DrakoReleases releases;
    readonly Func<DrakoAccount.Person> signedIn;
    readonly Func<DrakoAccount.Person,string,string,string,Task<bool>> approve;
    readonly CancellationTokenSource end=new CancellationTokenSource();
    readonly HashSet<Stream> open=new HashSet<Stream>();
    TaskCompletionSource<bool> news=News();
    static TaskCompletionSource<bool> News()=>new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    // approve: account, request, challenge, program.
    public DrakoHost(DrakoNeighbour own,DrakoNeighbour[] others,DrakoReleases releases,Func<DrakoAccount.Person> signedIn,Func<DrakoAccount.Person,string,string,string,Task<bool>> approve){
        this.own=own;this.others=others;this.releases=releases;this.signedIn=signedIn;this.approve=approve;
        Task.Run(Listen);
    }
    public void Dispose(){
        end.Cancel();
        lock(open)foreach(var pipe in open)pipe.Dispose();
    }
    // The account may have changed.
    public void Tell()=>Interlocked.Exchange(ref news,News()).TrySetResult(true);

    // The first instance must be the first on this PC: a name that is already taken belongs to a stranger.
    NamedPipeServerStream Create(bool first){
        var rules=new PipeSecurity();
        rules.SetAccessRuleProtection(true,false);
        rules.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        using(var me=WindowsIdentity.GetCurrent())rules.AddAccessRule(new PipeAccessRule(me.User,PipeAccessRights.FullControl,AccessControlType.Allow));
        var text=rules.GetSecurityDescriptorBinaryForm();
        var pinned=GCHandle.Alloc(text,GCHandleType.Pinned);
        try{
            var security=new Attributes{Length=Marshal.SizeOf(typeof(Attributes)),Descriptor=pinned.AddrOfPinnedObject()};
            const uint duplex=3,overlapped=0x40000000,alone=0x80000,local=8;
            var handle=CreateNamedPipe(@"\\.\pipe\"+own.Pipe,duplex|overlapped|(first?alone:0),local,Room,8192,8192,0,ref security);
            if(handle.IsInvalid)throw new IOException("pipe",Marshal.GetLastWin32Error());
            var pipe=new NamedPipeServerStream(PipeDirection.InOut,true,false,handle);
            lock(open)open.Add(pipe);
            return pipe;
        }finally{pinned.Free();}
    }
    void Close(Stream pipe){lock(open)open.Remove(pipe);pipe.Dispose();}
    async Task Listen(){
        // One free instance always waits, so the name stays taken by Monitor.
        NamedPipeServerStream free=null;
        while(!end.IsCancellationRequested){
            try{
                bool first;
                lock(open)first=open.Count==0;
                free=free??Create(first);
                await free.WaitForConnectionAsync(end.Token).ConfigureAwait(false);
                var visitor=free;var met=DateTime.UtcNow;free=null;
                try{free=Create(false);}catch(IOException){}
                _ = Task.Run(async()=>{try{await Serve(visitor,met).ConfigureAwait(false);}catch(Exception ex)when(DrakoNeighbours.Broken(ex)){}finally{Close(visitor);}});
            }catch(Exception ex)when(DrakoNeighbours.Broken(ex)){
                if(free!=null){Close(free);free=null;}
                try{await Task.Delay(1000,end.Token).ConfigureAwait(false);}catch(OperationCanceledException){}
            }
        }
    }
    static Task Send(Stream pipe,byte[] data)=>pipe.WriteAsync(data,0,data.Length);
    static Task Say(Stream pipe,object word){
        var text=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(word));
        return Send(pipe,new[]{(byte)(text.Length>>24),(byte)(text.Length>>16),(byte)(text.Length>>8),(byte)text.Length}.Concat(text).ToArray());
    }
    static bool Same(DrakoAccount.Person a,DrakoAccount.Person b)=>a?.Id==b?.Id&&a?.Name==b?.Name&&a?.Email==b?.Email;
    async Task Serve(NamedPipeServerStream pipe,DateTime met){
        var app=others.FirstOrDefault(n=>n.Trusts(pipe,met,true));
        if(app==null)return;
        bool Still()=>releases.Valid(own)&&releases.Valid(app)&&app.Trusts(pipe,met,true);
        var seen=await releases.Check(own,app).ConfigureAwait(false);
        if(seen==ReleaseCheck.Offline||seen==ReleaseCheck.Unlisted){
            // The visitor is told why nothing follows. It closes the pipe after reading.
            byte word=seen==ReleaseCheck.Offline?(byte)0:(byte)255;
            if(!app.Trusts(pipe,met,true))return;
            await Send(pipe,new[]{word,word,word,word}).ConfigureAwait(false);
            await Task.WhenAny(DrakoNeighbours.Take(pipe,1),Task.Delay(30000,end.Token)).ConfigureAwait(false);
            return;
        }
        if(seen!=ReleaseCheck.Good)return;
        var asked=DrakoNeighbours.Take(pipe,2);
        DrakoAccount.Person told=null;
        bool spent=false;
        for(bool first=true;;first=false){
            var change=Volatile.Read(ref news).Task;
            var person=signedIn();
            if(person!=null&&!DrakoNeighbours.Shown(person.Id,person.Email,person.Name))person=null;
            if(first||!Same(person,told)){
                if(!Still())return;
                told=person;spent=false;
                await Say(pipe,new{profile=person==null?null:new{user_id=person.Id,email=person.Email,name=person.Name,avatar=(string)null}}).ConfigureAwait(false);
            }
            if(await Task.WhenAny(asked,change).ConfigureAwait(false)!=asked)continue;
            var head=await asked.ConfigureAwait(false);
            int size=head==null?0:head[0]<<8|head[1];
            if(size==0||size>1024)return;
            var data=await DrakoNeighbours.Take(pipe,size).ConfigureAwait(false);
            if(data==null)return;
            var ask=new JavaScriptSerializer().Deserialize<Row>(new UTF8Encoding(false,true).GetString(data));
            string Part(string key)=>ask.TryGetValue(key,out var v)?v as string??"":"";
            string request=ask==null?"":Part("request_id"),challenge=ask==null?"":Part("code_challenge");
            // Only the account this visitor was shown, only for the visitor itself, only once.
            if(ask==null||ask.Count!=4||!Guid.TryParseExact(request,"D",out _)||challenge.Length!=43||
               !challenge.All(c=>c>='0'&&c<='9'||c>='a'&&c<='z'||c>='A'&&c<='Z'||c=='-'||c=='_')||Part("app_scope")!=app.Scope||
               told==null||spent||!ask.TryGetValue("expected_user_id",out var wanted)||!(wanted is int||wanted is long)||Convert.ToInt64(wanted)!=told.Id||!Still())return;
            spent=true;
            var now=signedIn();
            bool yes=now!=null&&now.Id==told.Id&&await approve(now,request,challenge,app.Scope).ConfigureAwait(false);
            if(end.IsCancellationRequested)return;
            asked=DrakoNeighbours.Take(pipe,2);
            await Say(pipe,new{decision=new object[]{request,yes}}).ConfigureAwait(false);
        }
    }
}

sealed partial class DrakoAccount {
    DrakoHost host;
    // The account this visitor sees is approved with Monitor's own session. The visitor gets a separate one.
    async Task<bool> Approve(Person person,string request,string challenge,string scope){
        var reply=await Post("/api/login/companion/authorize",new Row{["request_id"]=request,["app_scope"]=scope,["expected_user_id"]=person.Id,["code_challenge"]=challenge},person.Token).ConfigureAwait(false);
        return reply.Status==200&&reply.Body.TryGetValue("authorized",out var yes)&&yes is true;
    }
    // Only the copy in the permanent place is known to the others.
    public void OpenDoor(){
        lock(gate){
            if(!Settled||host!=null||closed)return;
            host=new DrakoHost(services.Own,services.Neighbours,releases,()=>Current,Approve);
        }
        Told();
    }
    public void Dispose(){
        lock(gate){closed=true;host?.Dispose();}
    }
    // Closed neighbours read here which account was used last: its number, or "left" after a sign-out.
    void Told(){
        string text;
        lock(gate){
            host?.Tell();
            if(!Settled||saved==null||damaged)return;
            text=saved.Current>0?saved.Current.ToString():saved.Known||saved.People.Count>0?"left":null;
            if(text==null)return;
            try{
                var path=Path.Combine(services.Notes,services.Own.Scope);
                if(File.Exists(path)&&File.ReadAllText(path)==text)return;
                Directory.CreateDirectory(services.Notes);File.WriteAllText(path,text);
            }catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException){}
        }
    }
}
