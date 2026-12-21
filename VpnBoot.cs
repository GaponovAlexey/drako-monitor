using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;


partial class Vpn {
    const string AutoName="DrakoMonitorBoot";
    static readonly string AutoDir=Path.Combine(Path.GetDirectoryName(Bin),"config-auto");
    static readonly string AutoPath=Path.Combine(AutoDir,AutoName+".ovpn");
    static readonly string State=Path.Combine(AutoDir,AutoName+".state");
    static readonly string AutoLog=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"OpenVPN","Log",AutoName+".log");
    FileSystemWatcher serviceWatch;
    public static bool Configured=>File.Exists(State);
    public bool Managed=>Configured;
    public bool Boot=true;
    public bool Busy;
    public bool Armed;
    public bool Protection=true;
    public bool Warp=>NetworkInterface.GetAllNetworkInterfaces().Any(a=>a.OperationalStatus==OperationalStatus.Up&&a.Description.IndexOf("Cloudflare",StringComparison.OrdinalIgnoreCase)>=0);
    static NetworkInterface Tap()=>NetworkInterface.GetAllNetworkInterfaces().Single(a=>a.Description.StartsWith("TAP-Windows",StringComparison.OrdinalIgnoreCase));
    static bool ValidId(string id)=>Regex.IsMatch(id,@"\ADrakoPQ-[a-zA-Z0-9_-]{1,55}\z");
    static void Restart(ServiceController svc,bool stop){
        svc.Refresh();
        if(stop&&svc.Status!=ServiceControllerStatus.Stopped){
            svc.Stop();svc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(18));
        }else if(!stop&&svc.Status==ServiceControllerStatus.Stopped){
            svc.Start();svc.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(18));
        }
    }
    static void PrivateConfig(string path,string contents){
        var acl=new FileSecurity();
        acl.SetAccessRuleProtection(true,false);
        foreach(var id in new[]{new SecurityIdentifier("S-1-5-18"),new SecurityIdentifier("S-1-5-32-544")})
            acl.AddAccessRule(new FileSystemAccessRule(id,FileSystemRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new NTAccount(@"NT SERVICE\OpenVPNService"),FileSystemRights.Read,AccessControlType.Allow));
        using(var f=new FileStream(path,FileMode.CreateNew,FileSystemRights.FullControl,FileShare.None,4096,FileOptions.None,acl))
        using(var writer=new StreamWriter(f,new UTF8Encoding(false)))writer.Write(contents);
    }
    static bool DataReady(NetworkInterface tap,VpnMode m){
        if(tap.OperationalStatus!=OperationalStatus.Up||!Matches(tap,m))return false;
        return tap.GetIPProperties().UnicastAddresses.Any(x=>x.Address.ToString().StartsWith("10.86.42.",StringComparison.Ordinal));
    }
    static bool BootReady(NetworkInterface tap,VpnMode m){
        try{
            var log=new Endpoint();
            log.ReadLog(AutoLog);
            return log.LastState=="boot"&&log.Verified&&DataReady(tap,m);
        }catch{return false;}
    }
    static void RemoveManaged(ServiceController svc){
        TunnelLock.Apply(null,null);
        if(!File.Exists(State))return;
        Restart(svc,true);
        try{File.Delete(AutoPath);File.Delete(State);}
        finally{Restart(svc,false);}
    }
    // Privileged path: fixed service, fixed location, validated policy, no user-supplied commands.
    public static int Configure(string[] args){
        int stage=10;
        try{
            if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))return 5;
            using(var guard=new Mutex(true,@"Global\DrakoMonitorVpnChange",out bool first))
            using(var svc=new ServiceController("OpenVPNService")){
                if(!first)return 6;
                if(args.Length==2&&args[1]=="off"){RemoveManaged(svc);return 0;}
                if(args.Length!=4||!ValidId(args[1])||!Enum.TryParse(args[2],out VpnMode m)||!Enum.IsDefined(typeof(VpnMode),m)||
                    (args[3]!="lock"&&args[3]!="auto")||args[3]=="lock"&&!Full(m))return 7;
                if(File.Exists(State)||Directory.EnumerateFiles(AutoDir,"*.ovpn",SearchOption.AllDirectories).Any()||
                    svc.StartType!=ServiceStartMode.Automatic)return 8;
                var tap=Tap();
                if(tap.OperationalStatus==OperationalStatus.Up)return 9;
                var raw=ReadProfile(FileFor(args[1])).Replace("\r\n","\n");
                if(raw.Contains("\r"))return 7;
                var address=Parse(raw,out _,out var template);
                string body=Header(template,m)+"persist-key\npersist-tun\nconnect-retry 3 30\nresolv-retry infinite\nping 10\nping-restart 35\n"+
                    raw.Substring(raw.IndexOf("<ca>",StringComparison.Ordinal));
                bool protect=args[3]=="lock";
                Restart(svc,true);
                try{
                    File.WriteAllLines(State,new[]{args[1],m.ToString(),address,args[3]});
                    PrivateConfig(AutoPath,body);
                    using(var ready=new ManualResetEventSlim(false)){
                        RouteEvent route=(ctx,row,kind)=>{
                            try{if(DataReady(Tap(),m))ready.Set();}catch{}
                        };
                        if(NotifyRouteChange2(2,route,IntPtr.Zero,false,out var handle)!=0)throw new IOException();
                        try{
                            Restart(svc,false);
                            if(!ready.Wait(TimeSpan.FromSeconds(40)))throw new IOException();
                        }finally{CancelMibChangeNotify2(handle);GC.KeepAlive(route);}
                    }
                    // A single settling deadline lets the service flush its completion line.
                    Task.Delay(1200).Wait();
                    stage=11;
                    if(!BootReady(Tap(),m))throw new IOException();
                    if(protect){
                        stage=12;
                        TunnelLock.Apply(tap,address);
                        try{
                            stage=13;
                            // This VPN routes IPv4 only. Never load a per-user curl configuration.
                            var probe=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"curl.exe"),
                                "-q -4fs --noproxy * --max-time 12 https://www.cloudflare.com/cdn-cgi/trace"){
                                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=Environment.SystemDirectory};
                            using(var p=Process.Start(probe)){
                                var trace=p.StandardOutput.ReadToEnd();
                                p.WaitForExit();
                                if(p.ExitCode!=0){stage=200+p.ExitCode;throw new IOException();}
                                if(!trace.Split('\n').Any(x=>x.Trim()=="ip="+address)){stage=14;throw new IOException();}
                            }
                        }catch{TunnelLock.Apply(null,null);throw;}
                    }
                    return 0;
                }catch{
                    Restart(svc,true);
                    File.Delete(AutoPath);File.Delete(State);Restart(svc,false);throw;
                }
            }
        }catch(System.ComponentModel.Win32Exception e){return e.NativeErrorCode;}
        catch{return stage;}
    }
    public async Task ChangeBoot(bool enable){
        if(Busy)return;
        Busy=true;Notice="";update();
        try{
            string action=enable?Selected.Id+" "+Mode+" "+(Protection&&Full(Mode)?"lock":"auto"):"off";
            int result=await Task.Run(()=>{
                using(var p=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--vpn-service "+action){
                    Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory})){
                    p.WaitForExit();return p.ExitCode;
                }
            });
            if(result!=0)Notice=Loc.Tr("VPN setup failed")+" ("+result.ToString("X")+")";
        }catch{Notice="VPN setup failed";}
        finally{Busy=false;update();}
    }
    void WatchBoot(){
        var folder=Path.GetDirectoryName(AutoLog);
        if(!Directory.Exists(folder))return;
        serviceWatch=new FileSystemWatcher(folder,Path.GetFileName(AutoLog));
        serviceWatch.Changed+=Changed;serviceWatch.Created+=Changed;serviceWatch.EnableRaisingEvents=true;
    }
    void InspectBoot(){
        var lines=File.ReadAllLines(State);
        if(lines.Length!=4||!ValidId(lines[0])||!Enum.TryParse(lines[1],out VpnMode m))throw new InvalidDataException();
        Mode=m;Armed=lines[3]=="lock";
        Selected=Servers.FirstOrDefault(e=>e.Id==lines[0]&&e.Address==lines[2])??new Endpoint{Id=lines[0],Address=lines[2]};
        var tap=Tap();
        if(!BootReady(tap,m)){StopBridge();return;}
        Active=Selected;
        var local=tap.GetIPProperties().UnicastAddresses.First(x=>x.Address.ToString().StartsWith("10.86.42.",StringComparison.Ordinal));
        StartBridge(tap,local.Address.ToString());
    }
}
