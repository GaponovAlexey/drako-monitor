using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Row=System.Collections.Generic.Dictionary<string,object>;

// Offline: no answer. Unlisted: nothing is published for this version.
enum ReleaseCheck {Good,Bad,Offline,Unlisted}

// Compares a program on this PC with the release files that Drako publishes for its version.
// Drako programs share an account only when both sides pass this check.
sealed class DrakoReleases {
    const int Limit=8<<20;
    readonly string origin;
    readonly HttpClient http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=Limit};
    readonly Dictionary<string,string> good=new Dictionary<string,string>();
    readonly Dictionary<string,Task<ReleaseCheck>> running=new Dictionary<string,Task<ReleaseCheck>>();
    public DrakoReleases(string origin){this.origin=origin;}

    static string Stamp(string path){
        var file=new FileInfo(path);
        return file.CreationTimeUtc.Ticks+"."+file.LastWriteTimeUtc.Ticks+"."+file.Length;
    }
    // The checked file is still in place.
    public bool Valid(DrakoNeighbour app){
        try{var stamp=Stamp(app.Path);lock(good)return good.TryGetValue(app.Path,out var seen)&&seen==stamp;}
        catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException){return false;}
    }
    public Task<ReleaseCheck> Check(DrakoNeighbour app){
        if(Valid(app))return Task.FromResult(ReleaseCheck.Good);
        lock(running){
            if(running.TryGetValue(app.Path,out var same)&&!same.IsCompleted)return same;
            return running[app.Path]=Task.Run(()=>Compare(app));
        }
    }
    public async Task<ReleaseCheck> Check(DrakoNeighbour own,DrakoNeighbour other){
        var mine=await Check(own).ConfigureAwait(false);
        return mine!=ReleaseCheck.Good?mine:await Check(other).ConfigureAwait(false);
    }
    static bool Absent(int status)=>status==403||status==404;
    async Task<(int,byte[])> Get(string url){
        using(var reply=await http.GetAsync(url).ConfigureAwait(false))
            return ((int)reply.StatusCode,reply.IsSuccessStatusCode?await reply.Content.ReadAsByteArrayAsync().ConfigureAwait(false):null);
    }
    static Row Json(byte[] data){
        var text=new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF');
        return new JavaScriptSerializer{MaxJsonLength=Limit}.Deserialize<Row>(text)??throw new ArgumentException();
    }
    static string Text(Row row,string key)=>row.TryGetValue(key,out var v)?v as string??"":"";
    static IList List(Row row,string key)=>row.TryGetValue(key,out var v)&&v is IList list?list:throw new ArgumentException();
    static string Hash(Stream data){using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(data)).Replace("-","").ToLowerInvariant();}

    async Task<ReleaseCheck> Compare(DrakoNeighbour app){
        try{
            string stamp=Stamp(app.Path),exe=Path.GetFileName(app.Path);
            var v=FileVersionInfo.GetVersionInfo(app.Path);
            if(v.FileMajorPart+v.FileMinorPart+v.FileBuildPart==0||v.FilePrivatePart!=0)return ReleaseCheck.Bad;
            string version=v.FileMajorPart+"."+v.FileMinorPart+"."+v.FileBuildPart;
            string all=origin+(app.Scope=="drako"?"":app.Scope+"/"),folder=all+"v"+version+"/";
            var (status,data)=await Get(folder+"index.json").ConfigureAwait(false);
            if(Absent(status))return ReleaseCheck.Unlisted;
            if(data==null)return ReleaseCheck.Offline;
            var index=Json(data);
            (status,data)=await Get(all+"revoked.json").ConfigureAwait(false);
            if(data==null&&!Absent(status))return ReleaseCheck.Offline;
            if(data!=null&&List(Json(data),"versions").Cast<object>().Any(x=>!(x is string s)||s==version))return ReleaseCheck.Bad;
            string commit=Text(index,"source_commit"),name=Path.GetFileNameWithoutExtension(exe)+"-Release-"+version+".json";
            if(Text(index,"version")!=version||commit.Length!=40||!commit.All(Uri.IsHexDigit))return ReleaseCheck.Bad;
            var listed=List(index,"assets").OfType<Row>().FirstOrDefault(a=>Text(a,"name")==name);
            if(listed==null)return ReleaseCheck.Bad;
            (status,data)=await Get(folder+name).ConfigureAwait(false);
            if(data==null)return status==404?ReleaseCheck.Bad:ReleaseCheck.Offline;
            if(Text(listed,"digest")!="sha256:"+Hash(new MemoryStream(data)))return ReleaseCheck.Bad;
            var manifest=Json(data);
            var files=List(manifest,"files").OfType<Row>().Where(f=>Text(f,"path").Replace('\\','/')==exe).ToArray();
            if(Text(manifest,"release_version")!=version||files.Length!=1)return ReleaseCheck.Bad;
            string found;
            using(var file=new FileStream(app.Path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))found=Hash(file);
            if(found!=Text(files[0],"sha256").ToLowerInvariant()||Stamp(app.Path)!=stamp)return ReleaseCheck.Bad;
            lock(good)good[app.Path]=stamp;
            return ReleaseCheck.Good;
        }catch(Exception ex)when(ex is HttpRequestException||ex is OperationCanceledException){return ReleaseCheck.Offline;}
        catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is InvalidOperationException){return ReleaseCheck.Bad;}
    }
}
