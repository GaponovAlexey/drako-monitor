using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

// The permanent place of Monitor on this PC. Monitor works from any folder, but other Drako programs
// recognize it only here: a program can be checked by its place, not by a name it gives itself.
static class Place {
    public static readonly string Exe=typeof(Place).Assembly.Location;
    public static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","DrakoMonitor","DrakoMonitor.exe");
    public static bool Is(string path)=>string.Equals(Exe,path,StringComparison.OrdinalIgnoreCase);

    static Version Number(string exe){
        var v=FileVersionInfo.GetVersionInfo(exe);
        return new Version(v.FileMajorPart,v.FileMinorPart,v.FileBuildPart,v.FilePrivatePart);
    }
    static bool Same(string a,string b){
        using(var left=new FileStream(a,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var right=new FileStream(b,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
            if(left.Length!=right.Length)return false;
            using(var hash=System.Security.Cryptography.SHA256.Create())return hash.ComputeHash(left).SequenceEqual(hash.ComputeHash(right));
        }
    }
    static bool Failed(Exception ex)=>ex is IOException||ex is UnauthorizedAccessException||ex is System.Security.SecurityException||
        ex is System.ComponentModel.Win32Exception||ex is InvalidOperationException;
    // Leaves a working copy at home. A newer one that is already there stays.
    public static bool Settle(string exe,string home){
        string fresh=home+".new",old=home+"."+DateTime.UtcNow.Ticks+".old";
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(home));
            foreach(var left in Directory.GetFiles(Path.GetDirectoryName(home),Path.GetFileName(home)+".*.old"))
                try{File.Delete(left);}catch(Exception ex)when(Failed(ex)){}
            bool replace=File.Exists(home);
            if(replace&&(Same(exe,home)||Number(home)>Number(exe)))return true;
            File.Copy(exe,fresh,true);
            // An MCP client may still run the previous copy: Windows lets it be renamed, not overwritten.
            if(replace)File.Move(home,old);
            try{File.Move(fresh,home);}
            catch(Exception ex)when(Failed(ex)){if(replace)File.Move(old,home);return false;}
            return true;
        }catch(Exception ex)when(Failed(ex)){return false;}
    }
    public static bool Start(string home,string args){
        try{
            using(var started=Process.Start(new ProcessStartInfo(home,args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(home)}))return started!=null;
        }catch(Exception ex)when(Failed(ex)){return false;}
    }
    // A shortcut or a habit may still open the file that Monitor was moved from.
    public static bool HandOver(string[] args){
        try{return !Is(Home)&&File.Exists(Home)&&Same(Exe,Home)&&Start(Home,string.Join(" ",args));}
        catch(Exception ex)when(Failed(ex)){return false;}
    }
}
