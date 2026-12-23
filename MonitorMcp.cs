using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Web.Script.Serialization;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;

// One stdio process per client. Only tool calls cross the local Windows pipe.
sealed class MonitorMcp:IDisposable {
    const int Limit=16384;
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    readonly string access;
    readonly NamedPipeServerStream[] pipes=new NamedPipeServerStream[3];
    readonly Action<MonitorMcp> failed;
    readonly Func<Row,CancellationToken,Task<string>> invoke;
    volatile bool closed;
    static string Name(string key){
        using var hash=System.Security.Cryptography.SHA256.Create();
        return "DrakoMonitor-"+BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(key))).Replace("-","");
    }
    public MonitorMcp(string key,Func<Row,CancellationToken,Task<string>> invoke,Action<MonitorMcp> failed){
        this.failed=failed;
        this.invoke=invoke;access=key;
        var rules=new PipeSecurity();
        rules.SetAccessRuleProtection(true,false);
        rules.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        rules.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
        try{
            for(int i=0;i<pipes.Length;i++)
                pipes[i]=new NamedPipeServerStream(Name(key),PipeDirection.InOut,pipes.Length,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,8192,8192,rules);
            foreach(var pipe in pipes)_=Task.Run(()=>Serve(pipe));
        }catch{Dispose();throw;}
    }
    public void Dispose(){closed=true;foreach(var pipe in pipes)pipe?.Dispose();}
    async Task Serve(NamedPipeServerStream server){
        while(!closed){
            try{
                await server.WaitForConnectionAsync();
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(65));
                using var registration=timeout.Token.Register(()=>{try{server.Disconnect();}catch{}});
                using var input=new StreamReader(server,Utf8,false,1024,true);
                using var output=new StreamWriter(server,Utf8,1024,true){AutoFlush=true};
                var line=await Read(input);
                if(line==null||timeout.IsCancellationRequested)continue;
                var request=new JavaScriptSerializer{RecursionLimit=12}.Deserialize<Row>(line);
                if(request.S("key")!=access||!request.TryGetValue("call",out var call)||!(call is Row args))continue;
                string result;
                try{
                    var work=invoke(args,timeout.Token);
                    if(!work.IsCompleted&&await Task.WhenAny(work,Task.Delay(Timeout.Infinite,timeout.Token))!=work)continue;
                    result=await work;
                }
                catch{result=null;}
                if(!closed&&!timeout.IsCancellationRequested){
                    await output.WriteLineAsync(new JavaScriptSerializer().Serialize(new{result}));
                    await Read(input); // Wait for acknowledgement or an older client closing.
                }
            }catch(IOException){}catch(ArgumentException){}catch(InvalidOperationException){}
            catch(FormatException){}catch(OverflowException){}
            catch(Exception){if(!closed){Dispose();failed(this);}}
            finally{try{if(!closed)server.Disconnect();}catch{}}
        }
    }
    static async Task<string> Read(StreamReader reader){
        var buffer=new char[Limit+1];int used=0;
        while(used<buffer.Length){
            int n=await reader.ReadAsync(buffer,used,buffer.Length-used);
            if(n==0)return null;
            int end=Array.IndexOf(buffer,'\n',used,n);
            if(end>=0)return new string(buffer,0,end);
            used+=n;
        }
        return null;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);
    static bool OwnServer(NamedPipeClientStream pipe){
        try{
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid))return false;
            using var app=System.Diagnostics.Process.GetProcessById((int)pid);
            return string.Equals(app.MainModule.FileName,typeof(MonitorMcp).Assembly.Location,StringComparison.OrdinalIgnoreCase);
        }catch{return false;}
    }
    static async Task<string> Call(string key,Row request){
        if(key==null||key.Length!=44)return "Error: Pair this client in Monitor settings under the same Windows user.";
        using var pipe=new NamedPipeClientStream(".",Name(key),PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(2000);
        if(!OwnServer(pipe))return "Error: The configured executable does not match the running Monitor.";
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(70));
        using var registration=deadline.Token.Register(pipe.Dispose);
        using var writer=new StreamWriter(pipe,Utf8,1024,true){AutoFlush=true};
        using var reader=new StreamReader(pipe,Utf8,false,1024,true);
        var json=new JavaScriptSerializer();
        var message=json.Serialize(new{key,call=request});
        if(message.Length>=Limit)return "Error: Tool arguments too large.";
        await writer.WriteLineAsync(message);
        var response=await reader.ReadLineAsync();
        if(response==null)return null;
        await writer.WriteLineAsync("");
        var reply=json.Deserialize<Row>(response);
        return reply!=null&&reply.TryGetValue("result",out var result)?result as string:null;
    }
    static object Tool(string name,string description,object properties,string[] required,bool write=false)=>
        new{name,description,inputSchema=new{type="object",properties,required,additionalProperties=false},
            annotations=new{readOnlyHint=!write,destructiveHint=write,idempotentHint=!write,openWorldHint=false}};
    static readonly string[] versions={"2025-11-25","2025-06-18","2025-03-26","2024-11-05"};
    public static readonly string[] Profiles={"mixed","read","search","write"};
    public static readonly int[] Sizes={100,500,1000,2000,3000,5000,10000};
    public static readonly int[] Seconds={12,20,40,60,120};
    static readonly object periodArg=new{type="integer",@enum=new[]{5,60,1440},@default=60};
    static readonly object utcArg=new{type="string",description="UTC ISO 8601 timestamp ending in Z"};
    static readonly object idArg=new{type="string"};
    static readonly object offsetArg=new{type="integer",minimum=0};
    static object[] Tools()=>new[]{
        Tool("monitor_queries","Server or session counter deltas, complete minute intervals only. Pin endUtc for paging. maxMs null when only cumulative peak known.",
            new{periodMinutes=periodArg,endUtc=utcArg,offset=offsetArg,sort=new{type="string",@enum=new[]{"totalMs","meanMs","calls"}}},new string[0]),
        Tool("monitor_query","Redacted SQL structure and minute deltas by signed query ID. textOffset pages text independently.",
            new{queryId=idArg,periodMinutes=periodArg,endUtc=utcArg,offset=offsetArg,textOffset=offsetArg},new[]{"queryId"}),
        Tool("monitor_history","Host, DB and API bucket means and peaks. Missing values are null.",
            new{periodMinutes=periodArg,endUtc=utcArg,stepSeconds=new{type="integer",minimum=10,maximum=3600},offset=offsetArg},new string[0]),
        Tool("monitor_activity","Latest sampled active queries, transaction ages and blocking PIDs.",new{offset=offsetArg},new string[0]),
        Tool("monitor_compare","Compare host and query deltas for adjacent periods by default. Missing query observations are null. Set all four UTC boundaries for arbitrary minute windows within 30 days. Pin both ends for paging. Supply beforeEndUtc and afterEndUtc or both session report IDs.",
            new{periodMinutes=new{type="integer",minimum=1,maximum=43200},beforeStartUtc=utcArg,beforeEndUtc=utcArg,afterStartUtc=utcArg,afterEndUtc=utcArg,queryId=idArg,offset=offsetArg,beforeRunId=idArg,afterRunId=idArg},new string[0]),
        Tool("monitor_status","Current connected server metrics, stress test progress and permissions.",new{},new string[0]),
        Tool("monitor_reports","List up to 20 recent stress reports from this monitor session, newest first.",new{},new string[0]),
        Tool("monitor_report","Read a report page. Follow nextOffset until null. Monitored queries are cumulative, separate from synthetic actions.",
            new{runId=new{type="string"},offset=new{type="integer",minimum=0}},new[]{"runId"}),
        Tool("monitor_start","Only with load permission. Starts a real resource-intensive PostgreSQL test on the selected host in a temporary cluster. Queue size is actions, not users.",
            new{scenario=new{type="string",@enum=Profiles},actions=new{type="integer",@enum=Sizes},seconds=new{type="integer",@enum=Seconds}},new[]{"scenario","actions","seconds"},true),
        Tool("monitor_cancel","Stop the specified running MCP test. Cannot stop manual tests.",new{runId=new{type="string"}},new[]{"runId"},true)
    };
    public static void Stdio(){
        string key=null;
        try{
            var token=Convert.FromBase64String(Environment.GetEnvironmentVariable("DRAKO_MONITOR_PAIR")??"");
            key=Convert.ToBase64String(ProtectedData.Unprotect(token,null,DataProtectionScope.CurrentUser));
        }catch(CryptographicException){}catch(ArgumentException){}catch(FormatException){}
        var json=new JavaScriptSerializer{RecursionLimit=24};
        using var input=new StreamReader(Console.OpenStandardInput(),Utf8,false);
        using var output=new StreamWriter(Console.OpenStandardOutput(),Utf8){AutoFlush=true};
        bool initialized=false;
        var buffer=new char[Limit+1];
        while(true){
            object id=null;
            void Error(int code,string message)=>output.WriteLine(json.Serialize(new{jsonrpc="2.0",id,error=new{code,message}}));
            try{
                int n=0;
                for(int c;(c=input.Read())!='\n';){
                    if(c<0)return;
                    if(n<buffer.Length)buffer[n++]=(char)c;
                }
                if(n>Limit){Error(-32600,"Request too large");continue;}
                string line=new string(buffer,0,n);
                var req=json.Deserialize<Row>(line);
                if(req==null||req.S("jsonrpc")!="2.0"){Error(-32600,"Invalid request");continue;}
                if(!req.TryGetValue("id",out id))continue;
                var param=req.TryGetValue("params",out var p)?p as Row:null;
                string method=req.S("method");
                object result;
                if(method=="initialize"){
                    initialized=true;
                    string v=param.S("protocolVersion");
                    result=new{protocolVersion=versions.Contains(v)?v:versions[0],capabilities=new{tools=new{}},serverInfo=new{name="drako-monitor",version=typeof(MonitorMcp).Assembly.GetName().Version.ToString()}};
                }else if(method=="ping")result=new{};
                else if(!initialized){Error(-32600,"Initialize first");continue;}
                else if(method=="tools/list")result=new{tools=Tools()};
                else if(method=="tools/call"&&param!=null){
                    string text=null;
                    try{text=Call(key,param).GetAwaiter().GetResult();}catch(IOException){text="Error: Monitor connection lost. Check status before retrying.";}catch(TimeoutException){}catch(UnauthorizedAccessException){text="Error: Monitor access denied.";}catch(OperationCanceledException){text="Error: Monitor request cancelled. Check status before retrying.";}catch(ObjectDisposedException){text="Error: Monitor timeout. Check status before retrying.";}
                    bool error=text==null||text.StartsWith("Error: ",StringComparison.Ordinal);
                    var meta=!error&&text.StartsWith("{")?json.Deserialize<Row>(text):null;
                    result=new{isError=error,_meta=new{snapshotUtc=meta==null?DateTime.UtcNow.ToString("O"):meta.S("snapshotUtc"),stale=error||meta.S("stale")=="True"},content=new[]{new{type="text",text=text??"Open Drako Monitor on this PC and check MCP access and pairing. If a start timed out, check status before retrying."}}};
                }else{Error(-32601,"Method not found");continue;}
                output.WriteLine(json.Serialize(new{jsonrpc="2.0",id,result}));
            }catch(DecoderFallbackException){Error(-32700,"Invalid UTF-8");return;}
            catch(IOException){return;}
            catch(Exception){Error(-32602,"Invalid parameters");}
        }
    }
}
