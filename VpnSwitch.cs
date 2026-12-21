using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

partial class Vpn {
    const string RetryPolicy="persist-key\npersist-tun\nconnect-retry 3 30\nresolv-retry infinite\nping 10\nping-restart 35\n";
    static string BootProfile(string template,VpnMode mode,string raw)=>
        Header(template,mode)+RetryPolicy+raw.Substring(raw.IndexOf("<ca>",StringComparison.Ordinal));
    static void StartChecked(ServiceController svc,VpnMode m,CancellationToken change=default){
        using(var ready=new ManualResetEventSlim(false)){
            RouteEvent route=(ctx,row,kind)=>{
                try{if(DataReady(TunnelAdapter(),m))ready.Set();}catch{}
            };
            if(NotifyRouteChange2(2,route,IntPtr.Zero,false,out var handle)!=0)throw new IOException();
            try{
                Restart(svc,false);
                if(!ready.Wait(TimeSpan.FromSeconds(40),change))throw new IOException();
            }finally{CancelMibChangeNotify2(handle);GC.KeepAlive(route);}
        }
        // A single settling deadline lets the service flush its completion line.
        Task.Delay(1200,change).GetAwaiter().GetResult();
        if(!BootReady(TunnelAdapter(),m))throw new IOException();
    }
    static void VerifyExit(string address){
        // This VPN routes IPv4 only. Never load a per-user curl configuration.
        var probe=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"curl.exe"),
            "-q -4fs --noproxy * --max-time 12 https://www.cloudflare.com/cdn-cgi/trace"){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=Environment.SystemDirectory};
        using(var p=Process.Start(probe)){
            var trace=p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if(p.ExitCode!=0)throw new IOException();
            if(!trace.Split('\n').Any(x=>x.Trim()=="ip="+address))throw new IOException();
        }
    }

    static string Transition=>State+".changing";
    public bool Recovery=>!Busy&&File.Exists(Transition);
    public VpnMode? Destination;
    static void Protect(string address){
        // Leave a recovery action available even after a crash or power loss.
        var tap=TunnelAdapter();
        File.WriteAllText(Transition,"1");
        try{TunnelLock.Apply(tap,address,true);}
        catch{File.Delete(Transition);throw;}
    }
    static void Finish(string address,bool keep){
        TunnelLock.Apply(keep?TunnelAdapter():null,address);
        File.Delete(Transition);
    }
    static void InstallMode(ServiceController svc,string body,string[] state,VpnMode m,CancellationToken change=default){
        Restart(svc,true);
        change.ThrowIfCancellationRequested();
        string next=AutoPath+".new",info=State+".new";
        try{
            PrivateConfig(next,body);
            File.Replace(next,AutoPath,null);
            File.WriteAllLines(info,state);
            File.Replace(info,State,null);
        }finally{
            File.Delete(next);File.Delete(info);
        }
        StartChecked(svc,m,change);
        change.ThrowIfCancellationRequested();
        if(Full(m))VerifyExit(state[2]);
    }
    static int SwitchService(ServiceController svc,VpnMode target,ModeService.Intent intent){
        var before=File.ReadAllLines(State);
        if(before.Length!=4||!ValidId(before[0])||!Enum.TryParse(before[1],out VpnMode old)||
            !Enum.IsDefined(typeof(VpnMode),old)||File.Exists(Transition)||
            Directory.EnumerateFiles(AutoDir,"*.ovpn",SearchOption.AllDirectories).Count()!=1)return 8;
        if(old==target){
            var initial=intent.Begin(out target);
            if(target==old&&intent.Commit(initial,()=>{}))return 0;
        }
        // Keep the service's original credentials. Never import a new key during a mode change.
        var original=ReadProfile(AutoPath).Replace("\r\n","\n");
        var address=Parse(original.Replace(RetryPolicy,""),out var current,out var template);
        if(address!=before[2]||current!=old||BootProfile(template,old,original)!=original)return 7;
        bool wantLock=before[3]=="lock"||before[3]=="resume"||(!Full(old)&&before[3]=="auto");
        Protect(address);
        // Each pass consumes a new selection. Keep the same network lock until
        // the last requested mode is verified or rollback has completed.
        while(true){
            var change=intent.Begin(out target);
            string policy=Full(target)?(wantLock?"lock":"auto"):(wantLock?"resume":"plain");
            var after=new[]{before[0],target.ToString(),address,policy};
            try{
                InstallMode(svc,BootProfile(template,target,original),after,target,change);
                if(!intent.Commit(change,()=>Finish(address,policy=="lock")))continue;
                return 0;
            }catch{
                if(change.IsCancellationRequested)continue;
                try{
                    InstallMode(svc,original,before,old,change);
                    if(!intent.Commit(change,()=>Finish(address,before[3]=="lock")))continue;
                    return 31;
                }catch{
                    if(change.IsCancellationRequested)continue;
                    return 32;
                }
            }
        }
    }

    // For non-service sessions only the filter operation is elevated. All commands
    // sent to the user's OpenVPN GUI stay in the original unelevated process.
    static string Signal(Guid id,string kind)=>@"Local\DrakoVPN-"+id.ToString("N")+"-"+kind;
    static int GuardGui(string id,Guid nonce){
        if(Configured||File.Exists(Transition)||!ValidId(id))return 8;
        var address=Parse(ReadProfile(FileFor(id)),out _,out _);
        using(var ready=EventWaitHandle.OpenExisting(Signal(nonce,"ready")))
        using(var selected=EventWaitHandle.OpenExisting(Signal(nonce,"selected")))
        using(var release=EventWaitHandle.OpenExisting(Signal(nonce,"release")))
        using(var failed=EventWaitHandle.OpenExisting(Signal(nonce,"failed"))){
            Protect(address);
            ready.Set();
            int signal;
            do{signal=WaitHandle.WaitAny(new[]{release,failed,selected},TimeSpan.FromMinutes(4));}while(signal==2);
            if(signal!=0)return 32;
            Finish(address,false);
            return 0;
        }
    }
    TaskCompletionSource<bool> guiEvent;
    bool expectUp;
    void CheckGui(){
        if(guiEvent==null)return;
        try{
            if(expectUp?Active!=null&&Active.Current==Mode&&Notice=="":
                TunnelAdapter().OperationalStatus!=OperationalStatus.Up&&Active==null)guiEvent.TrySetResult(true);
        }catch{}
    }
    async Task WaitGui(bool up){
        expectUp=up;
        var done=guiEvent=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try{
            Inspect();CheckGui();
            if(await Task.WhenAny(done.Task,Task.Delay(up?50000:14000))!=done.Task||!await done.Task)throw new IOException();
        }finally{guiEvent=null;}
    }
    async Task MoveGui(Endpoint server,VpnMode next){
        StopBridge();
        if(TunnelAdapter().OperationalStatus==OperationalStatus.Up||Pending!=""){
            Command("disconnect "+server.Id);
            Pending="";deadline.Stop();
            await WaitGui(false);
        }
        Selected=server;Mode=next;Notice="";
        Prepare();
        server.Offset=0;server.LastState=server.Cipher=server.Handshake="";
        Command("connect "+server.Id);
        Pending=server.Id;
        await WaitGui(true);
        if(Active!=server||Mode!=next||!Matches(TunnelAdapter(),next))throw new IOException();
        if(Full(next))await Task.Run(()=>VerifyExit(server.Address));
    }
    async Task<int> SwitchGui(VpnMode next){
        var old=Mode;var server=Active;
        var id=Guid.NewGuid();
        using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id,"ready")))
        using(var selected=new EventWaitHandle(false,EventResetMode.AutoReset,Signal(id,"selected")))
        using(var release=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id,"release")))
        using(var failed=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id,"failed")))
        using(var exited=new ManualResetEvent(false)){
            var helper=Task.Run(()=>{try{return Admin("guard "+server.Id+" "+id.ToString("N"));}finally{exited.Set();}});
            if(await Task.Run(()=>WaitHandle.WaitAny(new WaitHandle[]{ready,exited}))!=0)return await helper;
            int result=0;
            try{
                do{
                    next=Destination??next;
                    selected.Set();result=0;
                    try{await MoveGui(server,next);}
                    catch{
                        if(Destination!=next)continue;
                        result=31;
                        try{await MoveGui(server,old);}
                        catch{if(Destination==next)throw;}
                    }
                }while(Destination!=next);
                release.Set();
            }catch{failed.Set();Pending="";result=32;}
            int status=await helper;
            return status==0?result:status;
        }
    }
    ModeService.Request request;
    public async Task Choose(VpnMode next){
        if(Busy&&Destination.HasValue){
            if(Destination!=next){
                Destination=next;
                request?.Select(next);
                if(expectUp)guiEvent?.TrySetResult(false);
                update();
            }
            return;
        }
        if(Busy||Recovery||Pending!=""||next==Mode)return;
        if(!Managed&&Active==null){Mode=next;update();return;}
        Destination=next;Busy=true;Notice="";update();
        try{
            int code;
            if(Managed){
                do{
                    next=Destination.Value;
                    if(ModeService.Installed){
                        if(ModeService.NeedsUpdate){
                            code=await Task.Run(()=>Admin("update-modes"));
                            if(code!=0)break;
                        }
                        request=new ModeService.Request(next);
                        try{code=await Task.Run(request.Run);}
                        finally{request.Close();request=null;}
                        if(code>=128&&code<=139){next=(VpnMode)(code-128);code=0;}
                    }else code=await Task.Run(()=>Admin("switch "+next));
                }while(code==0&&Destination!=next);
            }else code=await SwitchGui(next);
            SwitchError=code==0?"":code==31?"Previous mode restored":"VPN setup failed";
        }catch{SwitchError="VPN setup failed";}
        finally{Busy=false;Destination=null;update();}
    }
    public string SwitchError="";
}
