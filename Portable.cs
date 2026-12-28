using static Loc;
using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

// Deliberately separate from the PC settings format. This file contains connection
// metadata, never a private key, environment variables, commands or account secrets.
static class Portable {
    public static string Filter=>Tr("Drako Monitor profile")+"|*.drakomonitor";
    const string Header="Drako Monitor 1";
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    static readonly string[] Fields={"Label","Host","User","Port","Database","Role","PgPort","Timer","Period","Distro","Client","Config","KnownHosts","Key","Sudo"};
    static Exception Invalid()=>new FormatException(Tr("Invalid profile. Select a .drakomonitor file saved by the app."));
    static void Check(Profile p){
        p.Validate();
        if(!p.Wsl){
            if(p.Client!=""||p.Config!=""||p.KnownHosts!="")throw Invalid();
            return;
        }
        if(!Regex.IsMatch(p.Client,@"\A/(?:usr/(?:local/)?bin|opt/[a-zA-Z0-9][a-zA-Z0-9_.-]*/bin)/ssh\z"))
            throw new FormatException(Tr("Use an installed SSH client in /usr/bin, /usr/local/bin or /opt/<package>/bin."));
        foreach(string name in new[]{p.Config,p.Key,p.KnownHosts})
            if(name!=""&&!Regex.IsMatch(name,@"\A/(?:root|home/[a-zA-Z0-9_][a-zA-Z0-9_.-]*)/\.ssh/[a-zA-Z0-9_][a-zA-Z0-9_.-]*\z"))
                throw new FormatException(Tr("Portable profiles require SSH files in the Linux user's .ssh folder."));
        // SSH writes the server key into this file, so a received profile may not point it at config or authorized_keys.
        if(p.KnownHosts!=""&&!Regex.IsMatch(p.KnownHosts,@"/known_hosts(?:[._-][a-zA-Z0-9_.-]+)?\z"))
            throw new FormatException(Tr("Portable profiles require SSH files in the Linux user's .ssh folder."));
    }
    // Only after the user asks to sign in. No server contact or key contents.
    public static Task CheckLocalFiles(Profile p){
        return Task.Run(()=>{
            bool Accessible(string option,string location){
                var si=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"wsl.exe"),
                    "-d "+p.Distro+" --exec /usr/bin/test "+option+" "+location){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory};
                using(var child=Process.Start(si)){
                    if(!child.WaitForExit(10000)){
                        try{child.Kill();}catch(InvalidOperationException){}
                        throw new Exception(Tr("WSL did not respond. Start the distribution and check its status."));
                    }
                    return child.ExitCode==0;
                }
            }
            if(!Accessible("-x",p.Client))throw new Exception(Tr("SSH client not found in WSL. Check the Linux distribution and client path."));
            foreach(var name in new[]{p.Config,p.Key,p.KnownHosts})
                if(name!=""&&!Accessible("-r",name))
                    throw new Exception((Tr("Missing WSL file")+" ")+Path.GetFileName(name)+Tr(". Configure SSH on this PC or change the path."));
        });
    }
    public static void Save(Profile p,string file){
        Check(p);
        if(!file.EndsWith(".drakomonitor",StringComparison.OrdinalIgnoreCase))throw Invalid();
        var data=new[]{p.Label,p.Host,p.User,p.Port,p.Database,p.Role,p.PgPort,p.Timer,p.Period.ToString(),
            p.Distro,p.Client,p.Config,p.KnownHosts,p.Wsl?p.Key:Path.GetFileName(p.Key),p.Sudo?"1":"0"};
        if(!p.Wsl&&p.Key!=""&&!Regex.IsMatch(data[13],@"\A[\p{L}\p{N}_-][\p{L}\p{N}_. -]*\z"))
            throw new FormatException(Tr("Choose a key with a simple file name for portability."));
        var lines=new List<string>{Header};
        for(int i=0;i<Fields.Length;i++){
            if(data[i].Any(char.IsControl))throw Invalid();
            lines.Add(Fields[i]+"="+data[i]);
        }
        var bytes=Utf8.GetBytes(string.Join("\n",lines)+"\n");
        using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            f.Write(bytes,0,bytes.Length);f.Flush(true);
        }
    }
    public static Profile Load(string file,string[] systems){
        string path=Path.GetFullPath(file);
        if(!path.EndsWith(".drakomonitor",StringComparison.OrdinalIgnoreCase)||!Regex.IsMatch(path,@"\A[A-Za-z]:\\"))throw Invalid();
        var values=new Dictionary<string,string>();
        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
            if(f.Length>16384)throw Invalid();
            using(var reader=new StreamReader(f,Utf8,false)){
                if(reader.ReadLine()!=Header)throw Invalid();
                string line;
                while((line=reader.ReadLine())!=null){
                    int i=line.IndexOf('=');
                    if(i<1||line.Any(char.IsControl))throw Invalid();
                    var name=line.Substring(0,i);
                    if(!Fields.Contains(name)||values.ContainsKey(name))throw Invalid();
                    values.Add(name,line.Substring(i+1));
                }
            }
        }
        if(values.Count!=Fields.Length||!int.TryParse(values["Period"],out var period)||
            (values["Sudo"]!="0"&&values["Sudo"]!="1"))throw Invalid();
        var p=new Profile{Label=values["Label"],Host=values["Host"],User=values["User"],Port=values["Port"],
            Database=values["Database"],Role=values["Role"],PgPort=values["PgPort"],Timer=values["Timer"],
            Period=period,Distro=values["Distro"],Client=values["Client"],Config=values["Config"],
            KnownHosts=values["KnownHosts"],Key=values["Key"],Sudo=values["Sudo"]=="1"};
        if(!p.Wsl&&p.Key!=""){
            if(!Regex.IsMatch(p.Key,@"\A[\p{L}\p{N}_-][\p{L}\p{N}_. -]*\z")||p.Key.EndsWith(".")||p.Key.EndsWith(" "))throw Invalid();
            p.Key=Path.Combine(Path.GetDirectoryName(path),p.Key);
        }
        Check(p);
        if(p.Wsl&&!systems.Contains(p.Distro)&&systems.Length==1)p.Distro=systems[0];
        return p;
    }
}
