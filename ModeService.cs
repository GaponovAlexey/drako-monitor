using System;
using System.Runtime.InteropServices;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;

// A local session carries only mode bytes, followed by a result and receipt.
// No paths, command lines, profile data or keys cross this boundary.
sealed class ModeService:ServiceBase {
    const string NameId="DrakoVpnModes";
    const string PipeId="DrakoMonitor.Modes.2";
    public sealed class Intent {
        VpnMode last;
        CancellationTokenSource current;
        bool committed;
        public Intent(VpnMode mode){last=mode;}
        public void Select(VpnMode mode){
            lock(this){
                if(committed||last==mode)return;
                last=mode;current?.Cancel();
            }
        }
        public CancellationToken Begin(out VpnMode mode){
            lock(this){
                current?.Dispose();current=new CancellationTokenSource();
                mode=last;return current.Token;
            }
        }
        public bool Commit(CancellationToken token,Action publish){
            lock(this){
                if(token.IsCancellationRequested)return false;
                publish();committed=true;return true;
            }
        }
        public VpnMode Last{get{lock(this)return last;}}
    }
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Drako VPN Modes");
    static readonly string Exe=Path.Combine(Root,"DrakoVpnModes.exe");
    static readonly string Owner=Path.Combine(Root,"owner.sid");
    static SecurityIdentifier SystemId=>new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
    static SecurityIdentifier Admins=>new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
    public static bool NeedsUpdate=>Installed&&new Version(System.Diagnostics.FileVersionInfo.GetVersionInfo(Exe).FileVersion)<new Version(1,18);
    public static bool Installed=>File.Exists(Exe)&&File.Exists(Owner);
    static SecurityIdentifier LocalOwner()=>new SecurityIdentifier(File.ReadAllText(Owner).Trim());
#if MODE_SERVICE
    static void Main(){
        if(!Environment.UserInteractive)Run(new ModeService{ServiceName=NameId,AutoLog=false});
    }
    readonly object sync=new object();
    readonly ManualResetEventSlim idle=new ManualResetEventSlim(true);
    NamedPipeServerStream pipe;
    SecurityIdentifier owner;
    bool stopping;
    protected override void OnStart(string[] args){
        owner=LocalOwner();
        pipe=OpenPipe();
        _=Listen();
    }
    NamedPipeServerStream OpenPipe(){
        var acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(SystemId,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(owner,PipeAccessRights.ReadWrite|PipeAccessRights.Synchronize,AccessControlType.Allow));
        return new NamedPipeServerStream(PipeId,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,64,64,acl);
    }
    async Task Listen(){
        while(true){
            try{
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                var command=new byte[1];
                var first=pipe.ReadAsync(command,0,1);
                if(await Task.WhenAny(first,Task.Delay(5000)).ConfigureAwait(false)!=first){
                    pipe.Dispose();
                    try{await first.ConfigureAwait(false);}catch(Exception){}
                    continue;
                }
                if(await first.ConfigureAwait(false)!=1)continue;
                var target=(VpnMode)command[0];
                if(!Enum.IsDefined(typeof(VpnMode),target))continue;
                // The client's SID must match even if the default pipe ACL is changed.
                bool matches=false;
                pipe.RunAsClient(()=>{using(var identity=WindowsIdentity.GetCurrent(true))matches=identity!=null&&owner.Equals(identity.User);});
                if(!matches)continue;
                lock(sync){if(stopping)return;idle.Reset();}
                var intent=new Intent(target);
                var work=Task.Run(()=>Vpn.Configure(new[]{"--vpn-service","switch",target.ToString()},intent));
                try{
                    var incoming=pipe.ReadAsync(command,0,1);
                    while(await Task.WhenAny(work,incoming).ConfigureAwait(false)==incoming){
                        if(await incoming.ConfigureAwait(false)!=1)break;
                        var latest=(VpnMode)command[0];
                        if(Enum.IsDefined(typeof(VpnMode),latest))intent.Select(latest);
                        incoming=pipe.ReadAsync(command,0,1);
                    }
                    int result=await work.ConfigureAwait(false);
                    pipe.WriteByte(result==0?(byte)(128+(int)intent.Last):(byte)(result>0&&result<128?result:127));
                    await Task.WhenAny(incoming,Task.Delay(5000)).ConfigureAwait(false);
                }finally{
                    try{await work.ConfigureAwait(false);}finally{idle.Set();}
                }
            }catch(ObjectDisposedException){return;}
            catch(IOException){}
            catch(InvalidOperationException){}
            catch(OperationCanceledException){}
            catch(UnauthorizedAccessException){}
            catch(System.Security.SecurityException){}
            finally{
                lock(sync){
                    // EOF does not release the underlying Windows pipe handle.
                    if(!stopping){
                        try{pipe.Disconnect();}
                        catch(Exception ex)when(ex is IOException||ex is InvalidOperationException){
                            pipe.Dispose();pipe=OpenPipe();
                        }
                    }
                }
            }
            lock(sync){if(stopping)return;}
        }
    }
    protected override void OnStop(){
        lock(sync){stopping=true;}
        if(!idle.IsSet){RequestAdditionalTime(220000);idle.Wait(TimeSpan.FromSeconds(210));}
        pipe.Dispose();
    }
#endif
    public sealed class Request {
        readonly AutoResetEvent changed=new AutoResetEvent(false);
        volatile VpnMode latest;
        public Request(VpnMode mode){latest=mode;}
        public void Select(VpnMode mode){latest=mode;changed.Set();}
        public int Run(){
            if(!Installed||!WindowsIdentity.GetCurrent().User.Equals(LocalOwner()))return 5;
            using(var pipe=new NamedPipeClientStream(".",PipeId,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)){
                pipe.Connect(5000);
                pipe.WriteByte((byte)latest);
                var reply=new byte[1];
                var read=pipe.ReadAsync(reply,0,1);
                var handles=new[]{((IAsyncResult)read).AsyncWaitHandle,changed};
                while(true){
                    int ready=WaitHandle.WaitAny(handles,TimeSpan.FromSeconds(215));
                    if(ready==0)break;
                    if(ready==WaitHandle.WaitTimeout)return 33;
                    pipe.WriteByte((byte)latest);
                }
                if(read.Result!=1)return 33;
                try{pipe.WriteByte(255);}catch(IOException){}
                return reply[0];
            }
        }
        public void Close()=>changed.Dispose();
    }
#if !MODE_SERVICE
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr OpenSCManager(string server,string database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateService(IntPtr manager,string name,string label,uint access,uint type,uint startup,
        uint error,string path,string group,IntPtr tag,string dependencies,string account,string password);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr OpenService(IntPtr manager,string name,uint access);
    [DllImport("advapi32.dll",SetLastError=true)]
    static extern bool DeleteService(IntPtr service);
    [DllImport("advapi32.dll")]
    static extern bool CloseServiceHandle(IntPtr handle);
    static void Register(bool install){
        var manager=OpenSCManager(null,null,install?3u:1u);
        if(manager==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
        try{
            var handle=install?CreateService(manager,NameId,"Drako VPN Modes",4,16,2,1,
                "\""+Exe+"\"",null,IntPtr.Zero,null,null,null):OpenService(manager,NameId,0x10000);
            if(handle==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
            try{if(!install&&!DeleteService(handle))throw new System.ComponentModel.Win32Exception();}
            finally{CloseServiceHandle(handle);}
        }finally{CloseServiceHandle(manager);}
    }
    static void RemoveFiles(){
        File.Delete(Exe);File.Delete(Owner);
        if(Directory.GetFileSystemEntries(Root).Length==0)Directory.Delete(Root);
    }
    static void WriteService(string file){
        using(var src=Assembly.GetExecutingAssembly().GetManifestResourceStream("DrakoVpnModes.exe"))
        using(var dest=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))src.CopyTo(dest);
    }
    public static int Upgrade(){
        if(!Installed||!WindowsIdentity.GetCurrent().User.Equals(LocalOwner())||
           (File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0)return 8;
        using(var service=new ServiceController(NameId)){
            var next=Exe+".new";
            var backup=Exe+".previous";
            try{
                WriteService(next);
                if(service.Status!=ServiceControllerStatus.Stopped){
                    service.Stop();service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(225));
                }
                try{File.Replace(next,Exe,backup);}
                catch{service.Start();throw;}
                try{
                    service.Start();service.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(20));
                }catch{
                    File.Replace(backup,Exe,null);
                    service.Start();throw;
                }
                File.Delete(backup);return 0;
            }finally{File.Delete(next);}
        }
    }
    public static int Setup(bool install){
        // Called by the administrative entry point only. Never register a binary
        // from the desktop, removable media or an existing user-writable directory.
        if(!install){
            if(!Installed||(File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0)return 8;
            using(var service=new ServiceController(NameId)){
                if(service.Status!=ServiceControllerStatus.Stopped){
                    service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(225));
                }
                Register(false);
            }
            RemoveFiles();
            return 0;
        }
        if(!Vpn.Configured||Directory.Exists(Root))return 8;
        var sid=WindowsIdentity.GetCurrent().User;
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.SetOwner(Admins);
        void Grant(SecurityIdentifier id,FileSystemRights rights){
            acl.AddAccessRule(new FileSystemAccessRule(id,rights,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,
                PropagationFlags.None,AccessControlType.Allow));
        }
        Grant(SystemId,FileSystemRights.FullControl);Grant(Admins,FileSystemRights.FullControl);
        Grant(sid,FileSystemRights.ReadAndExecute);
        Directory.CreateDirectory(Root,acl);
        bool created=false;
        try{
            WriteService(Exe);
            File.WriteAllText(Owner,sid.Value);
            Register(true);
            created=true;
            using(var service=new ServiceController(NameId)){
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(20));
            }
            return 0;
        }catch{
            if(created){
                using(var service=new ServiceController(NameId)){
                    if(service.Status!=ServiceControllerStatus.Stopped){
                        service.Stop();
                        service.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(225));
                    }
                }
                Register(false);
            }
            RemoveFiles();throw;
        }
    }
#endif
}
