using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Row=System.Collections.Generic.Dictionary<string,object>;

// Another Drako program of this Windows user, known by its install path.
sealed class DrakoNeighbour {
    public string Scope="",Pipe="",Title="",Path="";
    // Knows --let-in: starts without a window to let a neighbour in.
    public bool Hidden=true;
    public static DrakoNeighbour[] All(){
        string pipes="Drako.ProfileHint.1."+Process.GetCurrentProcess().SessionId+".";
        DrakoNeighbour App(string scope,string title,string folder,string exe,bool hidden=true)=>new DrakoNeighbour{Scope=scope,Pipe=pipes+scope,Title=title,Hidden=hidden,
            Path=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs",folder,exe)};
        return new[]{
            new DrakoNeighbour{Scope="drako",Pipe=pipes+"world",Title="Drako",Path=@"C:\DrakoWorld\DrakoWorld.exe"},
            App("ember","Drako Ember","DrakoEmber","DrakoEmber.exe",false),
            App("flint","Drako Flint","DrakoFlint","DrakoFlint.exe"),
            App("visit","Drako Visit","Drako Visit","DrakoVisit.exe"),
            App("keep","Drako Keep","Drako Keep","DrakoKeep.exe")};
    }

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern bool WaitNamedPipe(string name,uint milliseconds);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
    public bool Open=>WaitNamedPipe(@"\\.\pipe\"+Pipe,1)||Marshal.GetLastWin32Error()!=2;
    // The pipe name proves nothing. The process behind it must be the installed program of the same user.
    public bool Trusts(NamedPipeClientStream pipe,DateTime met){
        try{
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid))return false;
            using(var app=Process.GetProcessById((int)pid))using(var own=Process.GetCurrentProcess())using(var me=WindowsIdentity.GetCurrent()){
                if(app.SessionId!=own.SessionId||!string.Equals(app.MainModule.FileName,Path,StringComparison.OrdinalIgnoreCase))return false;
                var started=app.StartTime.ToUniversalTime();
                if(started>met||File.GetCreationTimeUtc(Path)>started||File.GetLastWriteTimeUtc(Path)>started)return false;
                if(!OpenProcessToken(app.Handle,8,out var token))return false;
                try{using(var owner=new WindowsIdentity(token))return owner.User==me.User;}finally{CloseHandle(token);}
            }
        }catch(Exception ex)when(ex is System.ComponentModel.Win32Exception||ex is InvalidOperationException||ex is ArgumentException||
            ex is IOException||ex is UnauthorizedAccessException||ex is NotSupportedException||ex is System.Security.SecurityException){return false;}
    }
}

// Conversations with the open neighbours. They say who is signed in there and approve one-time
// requests. No session key and no secret crosses the pipe. Dispose ends every conversation.
sealed class DrakoNeighbours:IDisposable {
    public sealed class Guest {
        public long Id;
        public string Name="",Email="",Title="";
    }
    sealed class Talk {
        public DrakoNeighbour App;
        public NamedPipeClientStream Pipe;
        public DateTime Met;
        public Guest Guest;
        public bool Unclear;
        public string Request;
        public TaskCompletionSource<bool> Decision;
    }
    readonly List<Talk> talks=new List<Talk>();
    readonly CancellationTokenSource end=new CancellationTokenSource();
    readonly TimeSpan answer;
    readonly Action changed;
    // Completes when every neighbour has answered or has kept silent for too long.
    public readonly Task Settled;

    public DrakoNeighbours(IEnumerable<DrakoNeighbour> installed,int answerSeconds,Action changed){
        answer=TimeSpan.FromSeconds(answerSeconds);this.changed=changed;
        Settled=Task.WhenAll(installed.Select(app=>Task.Run(()=>Meet(app,TimeSpan.Zero))).ToArray());
    }
    public void Dispose(){
        end.Cancel();
        lock(talks)foreach(var t in talks)t.Pipe?.Dispose();
    }
    public Guest[] Guests{get{lock(talks)return talks.Where(t=>t.Guest!=null).Select(t=>t.Guest).GroupBy(g=>g.Id).Select(g=>g.First()).ToArray();}}
    public bool Unclear{get{lock(talks)return talks.Any(t=>t.Unclear);}}

    static bool Broken(Exception ex)=>ex is IOException||ex is ObjectDisposedException||ex is OperationCanceledException||
        ex is InvalidOperationException||ex is UnauthorizedAccessException||ex is TimeoutException||ex is ArgumentException;
    // wait is how long a program that has just been started may take to open its pipe.
    public async Task Meet(DrakoNeighbour app,TimeSpan wait){
        var talk=new Talk{App=app};
        lock(talks)talks.Add(talk);
        try{
            var limit=DateTime.UtcNow+wait;
            while(talk.Pipe==null){
                bool open=app.Open;
                if(open){
                    var pipe=new NamedPipeClientStream(".",app.Pipe,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
                    try{await pipe.ConnectAsync(1000,end.Token).ConfigureAwait(false);lock(talks)talk.Pipe=pipe;}
                    catch(Exception ex)when(Broken(ex)){pipe.Dispose();}
                }
                end.Token.ThrowIfCancellationRequested();
                if(talk.Pipe!=null)break;
                if(DateTime.UtcNow>=limit){talk.Unclear=open;return;}
                await Task.Delay(200,end.Token).ConfigureAwait(false);
            }
            talk.Met=DateTime.UtcNow;
            if(!app.Trusts(talk.Pipe,talk.Met)){talk.Unclear=true;talk.Pipe.Dispose();return;}
            var first=Next(talk);
            if(await Task.WhenAny(first,Task.Delay(answer,end.Token)).ConfigureAwait(false)!=first){talk.Unclear=true;talk.Pipe.Dispose();return;}
            var word=await first.ConfigureAwait(false);
            talk.Unclear=word==null;
            if(word!=true){talk.Pipe.Dispose();return;}
            changed?.Invoke();
            _ = Listen(talk);
        }catch(Exception ex)when(Broken(ex)){talk.Unclear=talk.Pipe!=null;talk.Pipe?.Dispose();}
    }
    async Task Listen(Talk talk){
        while(await Next(talk).ConfigureAwait(false)==true)changed?.Invoke();
        talk.Guest=null;talk.Pipe.Dispose();
        lock(talks)talk.Decision?.TrySetResult(false);
        changed?.Invoke();
    }
    static async Task<byte[]> Take(Stream stream,int size){
        var data=new byte[size];
        for(int used=0;used<size;){
            int read=await stream.ReadAsync(data,used,size-used).ConfigureAwait(false);
            if(read==0)return null;
            used+=read;
        }
        return data;
    }
    // true: a word was understood. false: the neighbour ended the conversation. null: it said something unclear.
    async Task<bool?> Next(Talk talk){
        try{
            var head=await Take(talk.Pipe,4).ConfigureAwait(false);
            if(head==null)return false;
            uint size=(uint)(head[0]<<24|head[1]<<16|head[2]<<8|head[3]);
            if(size==0||size>8192)return null;
            var data=await Take(talk.Pipe,(int)size).ConfigureAwait(false);
            if(data==null)return false;
            var word=new JavaScriptSerializer().Deserialize<Row>(new UTF8Encoding(false,true).GetString(data));
            if(word==null||word.Count!=1)return null;
            if(word.TryGetValue("profile",out var profile)){
                var guest=profile is Row row?Known(row,talk.App.Title):null;
                if(profile!=null&&guest==null)return null;
                talk.Guest=guest;
                return true;
            }
            if(!word.TryGetValue("decision",out var said)||!(said is IList pair)||pair.Count!=2||!(pair[0] is string request)||!(pair[1] is bool yes))return null;
            lock(talks)if(talk.Request==request)talk.Decision?.TrySetResult(yes);
            return true;
        }catch(Exception ex)when(Broken(ex)){return ex is IOException||ex is ObjectDisposedException?false:(bool?)null;}
    }
    static Guest Known(Row row,string title){
        if(!row.TryGetValue("user_id",out var number)||!(number is int||number is long)||Convert.ToInt64(number)<=0)return null;
        if(!row.TryGetValue("email",out var mail)||!(mail is string email)||!DrakoAccount.Address(email,out _)||email!=email.Trim())return null;
        if(!row.TryGetValue("name",out var called)||!(called is string name)||name.Length>512||name.Any(char.IsControl))return null;
        return new Guest{Id=Convert.ToInt64(number),Email=email,Name=name.Trim(),Title=title};
    }
    // Asks the program where this account is signed in to approve one request.
    public async Task<bool> Ask(long id,string request,string challenge,string scope,CancellationToken stop){
        Talk talk;
        lock(talks){
            talk=talks.Find(t=>t.Guest?.Id==id);
            if(talk==null)return false;
            talk.Request=request;
            talk.Decision=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try{
            if(!talk.App.Trusts(talk.Pipe,talk.Met))return false;
            var text=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new{request_id=request,expected_user_id=id,code_challenge=challenge,app_scope=scope}));
            var data=new[]{(byte)(text.Length>>8),(byte)text.Length}.Concat(text).ToArray();
            await talk.Pipe.WriteAsync(data,0,data.Length,stop).ConfigureAwait(false);
            var said=await Task.WhenAny(talk.Decision.Task,Task.Delay(answer,stop)).ConfigureAwait(false);
            return said==talk.Decision.Task&&await talk.Decision.Task.ConfigureAwait(false);
        }catch(Exception ex)when(Broken(ex)){return false;}
    }
}

sealed partial class DrakoAccount {
    const string Visitor="monitor";
    DrakoNeighbour[] Installed=>services.Neighbours.Where(n=>File.Exists(n.Path)).ToArray();
    public DrakoNeighbours LookAround(Action changed)=>new DrakoNeighbours(Installed,services.AnswerSeconds,changed);

    // The neighbour approves a one-time request with its own session. The server then gives Monitor a separate one.
    public async Task<SignInAnswer> EnterFrom(DrakoNeighbours around,long id,CancellationToken stop){
        if(!Ready())return SignInAnswer.Unsaved;
        string verifier=Secret(),challenge=Challenge(verifier);
        var asked=await Post("/api/login/companion/start",new Row{["app_scope"]=Visitor,["expected_user_id"]=id,["code_challenge"]=challenge}).ConfigureAwait(false);
        if(asked.Status!=200)return asked.Refused?SignInAnswer.Refused:Silent(asked);
        string request=asked.Text("request_id");
        if(!Guid.TryParseExact(request,"D",out _))return SignInAnswer.Failed;
        bool approved=await around.Ask(id,request,challenge,Visitor,stop).ConfigureAwait(false);
        if(stop.IsCancellationRequested)return SignInAnswer.Cancelled;
        if(!approved)return SignInAnswer.Refused;
        var reply=await Post("/api/login/companion/exchange",new Row{["request_id"]=request,["app_scope"]=Visitor,["code_verifier"]=verifier,
            ["device_identifier"]=Device+":"+Visitor,["platform"]="windows"}).ConfigureAwait(false);
        if(reply.Status!=200)return reply.Refused?SignInAnswer.Refused:Silent(reply);
        return await Accept(reply,"",id,stop).ConfigureAwait(false);
    }

    // The account number a program left on this PC, 0 if nobody signed in there, -1 if it is unknown.
    long Note(DrakoNeighbour app){
        try{return long.TryParse(File.ReadAllText(Path.Combine(services.Notes,app.Scope)).Trim(),out long id)&&id>0?id:-1;}
        catch(FileNotFoundException){return 0;}catch(DirectoryNotFoundException){return 0;}
        catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException){return -1;}
    }
    // The first time on this PC Monitor signs in by itself if every neighbour names one and the same account.
    // Without another Drako program there is no request.
    public async Task<bool> EnterByItself(CancellationToken stop){
        if(!Load())return false;
        DateTime started;
        lock(gate){if(saved.Known||saved.People.Count>0)return false;started=saved.Started;}
        var installed=Installed;
        if(installed.Length==0)return false;
        using(var around=LookAround(null)){
            await around.Settled.ConfigureAwait(false);
            if(around.Unclear||stop.IsCancellationRequested)return false;
            var notes=installed.Select(Note).Where(id=>id>0).Distinct().ToArray();
            // A program that does not let Monitor in must not be started again at every launch.
            if(around.Guests.Length==0&&notes.Length==1&&(DateTime.UtcNow-started).Duration()>TimeSpan.FromDays(1))
                foreach(var app in installed.Where(n=>n.Hidden&&Note(n)>0&&!n.Open)){
                    if(!Change(s=>s.Started=DateTime.UtcNow))return false;
                    try{Process.Start(new ProcessStartInfo(app.Path,"--let-in"){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(app.Path)})?.Dispose();}
                    catch(Exception ex)when(ex is System.ComponentModel.Win32Exception||ex is InvalidOperationException||ex is IOException){continue;}
                    await around.Meet(app,TimeSpan.FromSeconds(services.StartSeconds)).ConfigureAwait(false);
                    if(around.Guests.Length>0||stop.IsCancellationRequested)break;
                }
            var accounts=around.Guests.Select(g=>g.Id).Concat(notes).Distinct().ToArray();
            if(around.Guests.Length==0||accounts.Length!=1||stop.IsCancellationRequested)return false;
            return await EnterFrom(around,accounts[0],stop).ConfigureAwait(false)==SignInAnswer.Done;
        }
    }
}
