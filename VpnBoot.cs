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
    static bool Dco(NetworkInterface a)=>a.Description.Equals("OpenVPN Data Channel Offload",StringComparison.OrdinalIgnoreCase);
    static bool LegacyTap(NetworkInterface a)=>a.Description.Equals("TAP-Windows Adapter V9",StringComparison.OrdinalIgnoreCase);
    static NetworkInterface TunnelAdapter(){
        var adapters=NetworkInterface.GetAllNetworkInterfaces();
        return adapters.SingleOrDefault(Dco)??adapters.Single(LegacyTap);
    }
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
            return log.LastState=="boot"&&log.Verified&&(!Dco(tap)||log.Offload)&&DataReady(tap,m);
        }catch{return false;}
    }
    static void RemoveManaged(ServiceController svc){
        if(File.Exists(State)){
            File.WriteAllText(Transition,"1");
            Restart(svc,true);
            try{File.Delete(AutoPath);File.Delete(State);}
            finally{Restart(svc,false);}
        }
        TunnelLock.Apply(null,null);
        File.Delete(Transition);
    }
    // Privileged path: fixed service, fixed location, validated policy, no user-supplied commands.
    public static int Configure(string[] args,ModeService.Intent intent=null){
        int stage=10;
        try{
            if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))return 5;
            using(var guard=new Mutex(true,@"Global\DrakoMonitorVpnChange",out bool first))
            using(var svc=new ServiceController("OpenVPNService")){
                if(!first)return 6;
#if !MODE_SERVICE
                if(args.Length==2&&args[1]=="install-modes")return ModeService.Setup(true);
                if(args.Length==2&&args[1]=="update-modes")return ModeService.Upgrade();
                if(args.Length==2&&args[1]=="remove-modes")return ModeService.Setup(false);
#endif
                if(args.Length==2&&args[1]=="off"){RemoveManaged(svc);return 0;}
                if(args.Length==3&&args[1]=="switch"&&Enum.TryParse(args[2],out VpnMode target)&&Enum.IsDefined(typeof(VpnMode),target))
                    return SwitchService(svc,target,intent??new ModeService.Intent(target));
                if(args.Length==4&&args[1]=="guard"&&Guid.TryParseExact(args[3],"N",out var nonce))return GuardGui(args[2],nonce);
                if(File.Exists(Transition))return 32;
                if(args.Length!=4||!ValidId(args[1])||!Enum.TryParse(args[2],out VpnMode m)||!Enum.IsDefined(typeof(VpnMode),m)||
                    (args[3]!="lock"&&args[3]!="auto")||args[3]=="lock"&&!Full(m))return 7;
                if(File.Exists(State)||Directory.EnumerateFiles(AutoDir,"*.ovpn",SearchOption.AllDirectories).Any()||
                    svc.StartType!=ServiceStartMode.Automatic)return 8;
                var tap=TunnelAdapter();
                if(tap.OperationalStatus==OperationalStatus.Up)return 9;
                var raw=ReadProfile(FileFor(args[1])).Replace("\r\n","\n");
                if(raw.Contains("\r"))return 7;
                var address=Parse(raw,out _,out var template);
#if !MODE_SERVICE
                if(ModeService.NeedsUpdate&&ModeService.Upgrade()!=0)return 8;
#endif
                bool protect=args[3]=="lock";
                Restart(svc,true);
                try{
                    File.WriteAllLines(State,new[]{args[1],m.ToString(),address,args[3]});
                    PrivateConfig(AutoPath,BootProfile(template,m,raw));
                    StartChecked(svc,m);
                    if(protect){
                        stage=12;
                        TunnelLock.Apply(tap,address);
                        try{stage=13;VerifyExit(address);}
                        catch{TunnelLock.Apply(null,null);throw;}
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
    public static int Admin(string action){
        using(var p=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--vpn-service "+action){
            Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory})){
            p.WaitForExit();return p.ExitCode;
        }
    }
    public async Task ChangeBoot(bool enable){
        if(Busy)return;
        Busy=true;Notice=SwitchError="";update();
        try{
            string action=enable?Selected.Id+" "+Mode+" "+(Protection&&Full(Mode)?"lock":"auto"):"off";
            int result=await Task.Run(()=>Admin(action));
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
        Mode=m;Armed=lines[3]=="lock";Protection=Armed||lines[3]=="resume";
        Selected=Servers.FirstOrDefault(e=>e.Id==lines[0]&&e.Address==lines[2])??new Endpoint{Id=lines[0],Address=lines[2]};
        NetworkInterface tap;
        try{tap=TunnelAdapter();}
        catch(InvalidOperationException){StopBridge();return;}
        if(!BootReady(tap,m)){StopBridge();return;}
        Active=Selected;Offloaded=Dco(tap);
        var local=tap.GetIPProperties().UnicastAddresses.First(x=>x.Address.ToString().StartsWith("10.86.42.",StringComparison.Ordinal));
        StartBridge(tap,local.Address.ToString());
    }
}
