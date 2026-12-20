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
    public int Period=15;
    public bool Wsl => Distro!="";
    public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DrakoMonitor");
    static string Settings=>Path.Combine(Root,"connection.json");
    public static Profile Load(){
        return FirstRun?new Profile():Saved();
    }
    public static Profile Saved(){
        try{var p=new JavaScriptSerializer().Deserialize<Profile>(File.ReadAllText(Settings));p.Validate();return p;}
        catch{return new Profile();}
    }
    public void Save(){
        Validate(); if(FirstRun)return; Directory.CreateDirectory(Root);
        var tmp=Settings+".new";
        File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this),new UTF8Encoding(false));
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
            throw new Exception("Укажите адрес сервера или его имя без https://.");
        if(!ValidPort(Port)||PgPort!=""&&!ValidPort(PgPort))throw new Exception("Порт должен быть числом от 1 до 65535.");
        if(!Regex.IsMatch(User,@"\A[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,63}\z")&&!(Wsl&&Config!=""&&User==""))
            throw new Exception("Проверьте имя пользователя SSH.");
        foreach(var item in new[]{Database,Role,Timer})if(item!=""&&!Regex.IsMatch(item,@"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,62}\z"))
            throw new Exception("Проверьте имя базы, роли и таймера.");
        if(Wsl){
            if(!Regex.IsMatch(Distro,@"\A[A-Za-z0-9][A-Za-z0-9_.-]*\z") ||
               Client==""||new[]{Config,Client,KnownHosts,Key}.Any(v=>v!=""&&!Regex.IsMatch(v,@"\A/(?:[A-Za-z0-9_.-]+/)*[A-Za-z0-9_.-]+\z")))
                throw new Exception("В WSL укажите полные пути Linux без пробелов, начиная с /.");
            if(!Client.EndsWith("/ssh",StringComparison.Ordinal))throw new Exception("Укажите путь к установленному клиенту ssh.");
            if(Config=="" && Key=="")throw new Exception("Выберите файл ключа в WSL или готовый профиль SSH.");
            if(Config!="" && Key!="")throw new Exception("Для входа по файлу ключа оставьте поле профиля SSH пустым.");
        }else if(Key!="" && (!Regex.IsMatch(Key,@"\A[A-Za-z]:[\\/][^""%$\r\n]*\z") || Key.Any(char.IsControl) || Key.EndsWith("\\") || Key.EndsWith("/")))
            throw new Exception("Выберите локальный файл ключа с обычным путём.");
        if(Key!=""&&LooksLikeConfig(Key))throw new Exception("Выбран профиль SSH. Выберите закрытый ключ или откройте готовое подключение с этого ПК.");
        if(Key.EndsWith(".pub",StringComparison.OrdinalIgnoreCase)||Key.EndsWith(".age",StringComparison.OrdinalIgnoreCase))
            throw new Exception("Нужен закрытый ключ OpenSSH. Выберите файл без .pub или .age.");
        if(!new[]{5,15,60,360,1440}.Contains(Period))Period=15;
        if(Label.Length>64 || Label.Any(char.IsControl))throw new Exception("Сократите название до 64 символов.");
    }
    public ProcessStartInfo Command(bool trust=false){
        Validate();
        var tool=Wsl?"wsl.exe":@"OpenSSH\ssh.exe";
        var file=Path.Combine(Environment.SystemDirectory,tool);
        if(!File.Exists(file))throw new Exception(Wsl?"Установите WSL или выберите OpenSSH Windows.":"Включите клиент OpenSSH в дополнительных компонентах Windows.");
        if(!Wsl && Key!="" && !File.Exists(Key))throw new Exception("Файл SSH-ключа не найден. Выберите его заново.");
        var args=Wsl?"-d "+Distro+" --exec "+Client+" -F "+(Config==""?"none":Config):"-F none";
        if(Wsl&&KnownHosts!="")args+=" -o UserKnownHostsFile="+KnownHosts;
        args+=" -o PreferredAuthentications=publickey -o ForwardAgent=no -o ClearAllForwardings=yes -o ConnectTimeout=10 -o ServerAliveInterval=15 -o ServerAliveCountMax=2";
        args+=trust?" -o StrictHostKeyChecking=ask":" -o BatchMode=yes -o StrictHostKeyChecking=yes";
        if(Key!="")args+=" -o IdentitiesOnly=yes -i \""+Key.Replace('\\','/')+"\"";
        if(User!="")args+=" -l "+User;
        if(!Wsl||Config==""||Port!="22")args+=" -p "+Port;
        args+=" -T "+Host+(trust?" exit":" bash -s");
        return new ProcessStartInfo(file,args){WorkingDirectory=Environment.SystemDirectory,UseShellExecute=false};
    }
    public string CollectorOptions(){
        return new JavaScriptSerializer().Serialize(new{database=Database,role=Role,port=PgPort,timer=Timer,sudo=Sudo});
    }
}
