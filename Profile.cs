using static Loc;
using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Diagnostics;

sealed class Profile {
    public string Label="",Host="",User="",Key="",Port="22",Database="",Role="",PgPort="",Timer="";
    public string Distro="",Client="",Config="",KnownHosts="";
    public static bool FirstRun;
    public bool Sudo=false;
    public const int AllTime=int.MaxValue;
    public static readonly int[] Periods={5,15,60,360,1440,10080,43200,AllTime};
    public int Period=15;
    public bool Wsl => Distro!="";
    public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DrakoMonitor");
    // Local identifiers never leave the PC in a portable profile.
    public string LocalId=Guid.NewGuid().ToString("N");
    static string Settings=>Path.Combine(Root,"connections.json");
    public static Profile Load(){
        return FirstRun?new Profile():Saved();
    }
    public static Profile Saved()=>All().FirstOrDefault()??new Profile();
    static Profile[] ReadProfiles(){
        var json=new JavaScriptSerializer();
        var legacy=Path.Combine(Root,"connection.json");
        if(File.Exists(Settings))return json.Deserialize<Profile[]>(File.ReadAllText(Settings))??throw new InvalidDataException();
        if(!File.Exists(legacy))return new Profile[0];
        var prior=json.Deserialize<Profile>(File.ReadAllText(legacy));
        prior.LocalId="legacy";
        return new[]{prior};
    }
    public static Profile[] All(){
        try{return ReadProfiles().Where(p=>{try{p.Validate();return true;}catch{return false;}}).ToArray();}
        catch{return new Profile[0];}
    }
    public void Save(bool select=true){
        Validate(); if(FirstRun)return; Directory.CreateDirectory(Root);
        var rows=ReadProfiles().ToList();
        var index=rows.FindIndex(p=>p.LocalId==LocalId);
        if(index>=0)rows.RemoveAt(index);
        rows.Insert(select?0:index<0?rows.Count:index,this);
        var tmp=Settings+".new";
        File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(rows),new UTF8Encoding(false));
        if(File.Exists(Settings))File.Replace(tmp,Settings,null);else File.Move(tmp,Settings);
    }
    public string CachePath(){
        var id=string.Join("\n",Host.ToLowerInvariant(),User,Port,Database,Role,PgPort,Distro,Config);
        using(var hash=SHA256.Create())return Path.Combine(Root,FirstRun?"first-run-history":"history",BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(id))).Replace("-",""));
    }
    public static string[] LinuxSystems(){
        var names=new System.Collections.Generic.List<string>();
        try{
            using(var root=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss")){
                if(root==null)return names.ToArray();
                var preferred=root.GetValue("DefaultDistribution") as string;
                foreach(var id in root.GetSubKeyNames()){
                    using(var item=root.OpenSubKey(id)){
                        var name=item?.GetValue("DistributionName") as string;
                        if(string.IsNullOrEmpty(name)||!Regex.IsMatch(name,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*\z")||
                           Regex.IsMatch(name,@"^(docker-desktop|rancher-desktop|podman-machine)(-|$)",RegexOptions.IgnoreCase))continue;
                        if(string.Equals(id,preferred,StringComparison.OrdinalIgnoreCase))names.Insert(0,name);
                        else names.Add(name);
                    }
                }
            }
        }catch{/* WSL can still be specified manually. */}
        return names.ToArray();
    }
    public static bool LooksLikeConfig(string path){
        var name=Path.GetFileName(path)??"";
        return Regex.IsMatch(name,@"^(?:ssh_)?config(?:$|[._-])",RegexOptions.IgnoreCase);
    }
    // Import plain, direct Windows hosts as data only. Never run a shell or evaluate directives.
    public static Profile[] WindowsHosts(){
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var file=Path.Combine(home,".ssh","config");
        var result=new System.Collections.Generic.List<Profile>();
        try{
            if(!File.Exists(file)||new FileInfo(file).Length>524288)return result.ToArray();
            Profile current=null;
            var names=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Finish(){
                if(current==null)return;
                try{current.Validate();result.Add(current);}catch(Exception){/* Incomplete host: use the manual form. */}
            }
            foreach(var line in File.ReadLines(file)){
                var raw=line.Trim();
                if(raw.Length==0||raw.StartsWith("#"))continue;
                var match=Regex.Match(raw,@"^([a-zA-Z]+)(?:\s*=\s*|\s+)(.+)$");
                if(!match.Success)return Array.Empty<Profile>();
                string field=match.Groups[1].Value.ToLowerInvariant(),value=match.Groups[2].Value.Trim().Trim('"');
                if(field=="include"||field=="match")return Array.Empty<Profile>();
                if(field=="host"){
                    Finish();current=null;seen.Clear();
                    if(value.IndexOfAny(new[]{'*','?','!',' ',(char)9})>=0||!names.Add(value))return Array.Empty<Profile>();
                    if(Regex.IsMatch(value,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,63}\z"))
                        current=new Profile{Host=value,Label=value,User=Environment.UserName};
                    continue;
                }
                if(names.Count==0)return Array.Empty<Profile>();
                if(current==null)continue;
                if(!seen.Add(field)){current=null;continue;}
                switch(field){
                    case "hostname":current.Host=value;break;
                    case "user":current.User=value;break;
                    case "port":current.Port=value;break;
                    case "identityfile":
                        current.Key=value.StartsWith("~/")||value.StartsWith(@"~\")?Path.Combine(home,value.Substring(2)):value;
                        break;
                    case "identitiesonly":if(value!="no"&&current.Key=="")current=null;break;
                    default:current=null;break;
                }
            }
            Finish();return result.ToArray();
        }catch{return Array.Empty<Profile>();}
    }
    static bool ValidPort(string s)=>ushort.TryParse(s,out var n) && n>0 && s==n.ToString();
    public void Validate(){
        if(Host.Length>253||!(Regex.IsMatch(Host,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]*\z")||
            (Regex.IsMatch(Host,@"\A[0-9a-fA-F:]+\z") && IPAddress.TryParse(Host,out _))))
            throw new Exception(Tr("Enter a host name or address without https://."));
        if(!ValidPort(Port)||PgPort!=""&&!ValidPort(PgPort))throw new Exception(Tr("Enter a port between 1 and 65535."));
        if(!Regex.IsMatch(User,@"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,63}\z")&&!(Wsl&&Config!=""&&User==""))
            throw new Exception(Tr("Check your SSH username."));
        foreach(var item in new[]{Database,Role,Timer})if(item!=""&&!Regex.IsMatch(item,@"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,62}\z"))
            throw new Exception(Tr("Check the database, role and timer names."));
        if(Wsl){
            if(!Regex.IsMatch(Distro,@"\A[A-Za-z0-9][A-Za-z0-9_.-]*\z") ||
               Client==""||new[]{Config,Client,KnownHosts,Key}.Any(v=>v!=""&&!Regex.IsMatch(v,@"\A/(?:[A-Za-z0-9_.-]+/)*[A-Za-z0-9_.-]+\z")))
                throw new Exception(Tr("Use absolute Linux paths without spaces in WSL."));
            if(!Client.EndsWith("/ssh",StringComparison.Ordinal))throw new Exception(Tr("Enter the installed SSH client path."));
            if(Config=="" && Key=="")throw new Exception(Tr("Choose a key in WSL or an SSH profile."));
            if(Config!="" && Key!="")throw new Exception(Tr("Clear the SSH profile field to use a key file."));
        }else if(Key!="" && (!Regex.IsMatch(Key,@"\A[A-Za-z]:[\\/][^""%$\r\n]*\z") || Key.Any(char.IsControl) || Key.EndsWith("\\") || Key.EndsWith("/")))
            throw new Exception(Tr("Choose a local key file with a standard path."));
        if(Key!=""&&LooksLikeConfig(Key))throw new Exception(Tr("This is an SSH profile. Choose a private key or open a saved connection."));
        if(Key.EndsWith(".pub",StringComparison.OrdinalIgnoreCase)||Key.EndsWith(".age",StringComparison.OrdinalIgnoreCase))
            throw new Exception(Tr("Select an OpenSSH private key without .pub or .age."));
        if(!Periods.Contains(Period))Period=15;
        if(Label.Length>64 || Label.Any(char.IsControl))throw new Exception(Tr("Use a name of up to 64 characters."));
    }
    public ProcessStartInfo Command(bool trust=false,bool interactive=false){
        Validate();
        var tool=Wsl?"wsl.exe":@"OpenSSH\ssh.exe";
        var file=Path.Combine(Environment.SystemDirectory,tool);
        if(!File.Exists(file))throw new Exception(Wsl?Tr("Install WSL or choose Windows OpenSSH."):Tr("Enable the OpenSSH client in Windows optional features."));
        if(!Wsl && Key!="" && !File.Exists(Key))throw new Exception(Tr("SSH key not found. Select it again."));
        var args=Wsl?"-d "+Distro+" --exec "+Client+" -F "+(Config==""?"none":Config):"-F none";
        if(Wsl&&KnownHosts!="")args+=" -o UserKnownHostsFile="+KnownHosts;
        args+=" -o PreferredAuthentications=publickey -o ForwardAgent=no -o ClearAllForwardings=yes -o ConnectTimeout=10 -o ServerAliveInterval=15 -o ServerAliveCountMax=2";
        args+=trust?" -o StrictHostKeyChecking=ask":" -o BatchMode=yes -o StrictHostKeyChecking=yes";
        if(Key!="")args+=" -o IdentitiesOnly=yes -i \""+Key.Replace('\\','/')+"\"";
        if(User!="")args+=" -l "+User;
        if(!Wsl||Config==""||Port!="22")args+=" -p "+Port;
        args+=interactive?" -tt "+Host:" -T "+Host+(trust?" exit":" bash -s");
        return new ProcessStartInfo(file,args){WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false};
    }
    public string CollectorOptions(){
        return new JavaScriptSerializer().Serialize(new{database=Database,role=Role,port=PgPort,timer=Timer,sudo=Sudo});
    }
}
