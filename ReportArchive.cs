using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using static Stats;
using static Loc;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    const int ReportLimit=500;
    Task reportWrites=Task.CompletedTask,reportReads=Task.CompletedTask;
    bool reportArchiveWarning;
    static string ReportFolder(string scope)=>Path.Combine(Profile.Root,"stress-reports",scope);
    static byte[] ReportEntropy(string scope,string file)=>Encoding.UTF8.GetBytes("stress-v1/"+scope+"/"+file);
    static string[] ReportFiles(string folder)=>Directory.GetFiles(folder,"*.report")
        .Where(path=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),@"\A[0-9]{19}-[a-f0-9]{32}\.report\z"))
        .OrderByDescending(path=>path,StringComparer.Ordinal).ToArray();

    static void WriteReport(string scope,string file,Row record){
        var folder=ReportFolder(scope);
        Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,file);
        var bytes=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(record));
        var encrypted=ProtectedData.Protect(bytes,ReportEntropy(scope,file),DataProtectionScope.CurrentUser);
        using(var stream=new FileStream(path+".part",FileMode.Create,FileAccess.Write,FileShare.None)){
            stream.Write(encrypted,0,encrypted.Length);
            stream.Flush(true);
        }
        File.Move(path+".part",path);
        foreach(var old in ReportFiles(folder).Skip(ReportLimit))File.Delete(old);
    }
    void SaveReport(string scope,string id,object info,Row stats,Task<string> text,Task<Row[]> timeline){
        var file=DateTime.UtcNow.Ticks.ToString("D19",System.Globalization.CultureInfo.InvariantCulture)+"-"+id+".report";
        reportWrites=SaveAfter(reportWrites);
        async Task SaveAfter(Task previous){
            try{
                await previous;
                var body=await text;var seconds=await timeline;
                await Task.Run(()=>WriteReport(scope,file,new Row{{"info",info},{"stats",stats},{"text",body},{"timeline",seconds}}));
                if(scope==mcpProfile){
                    int index=reports.FindIndex(r=>r.id==id);
                    if(index>=0){
                        savedFiles[id]=Path.Combine(ReportFolder(scope),file);
                        reports[index]=(id,info,null);
                        reportTimelines.Remove(id);
                    }
                }
            }catch(Exception){if(scope==mcpProfile){reportArchiveWarning=true;Note(Tr("Mcp.archiveError"));}}
        }
    }
    // Only the summaries of saved runs stay resident. Reuse one detail page source for MCP.
    readonly Dictionary<string,string> savedFiles=new Dictionary<string,string>();
    string detailPath;
    Task<Row> detailRead;
    static Row ReadRecord(string scope,string path){
        string file=Path.GetFileName(path);
        if(new FileInfo(path).Length>3*1024*1024)throw new InvalidDataException();
        var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),ReportEntropy(scope,file),DataProtectionScope.CurrentUser);
        var row=new JavaScriptSerializer().Deserialize<Row>(Encoding.UTF8.GetString(bytes));
        if(!(row["info"] is Row info)||!(row["stats"] is Row)||row.S("text")==""||
            info.S("runId")!=file.Substring(20,32))throw new InvalidDataException();
        return row;
    }
    async Task<Row> SavedDetails(string id){
        if(!savedFiles.TryGetValue(id,out string path))return null;
        var scope=mcpProfile;
        if(detailPath!=path){
            detailPath=path;
            detailRead=Task.Run(()=>ReadRecord(scope,path));
        }
        try{return await detailRead;}
        catch(Exception){
            if(detailPath==path){detailPath=null;detailRead=null;reportArchiveWarning=true;}
            return null;
        }
    }
    // Older reports stored measured spans only in the English stage table.
    static void RestoreStageSpans(Row stats,string report){
        if(stats.ContainsKey("queueSpanSec"))return;
        using(var reader=new StringReader(report)){
            string line;
            while((line=reader.ReadLine())!=null){
                if(!line.StartsWith("phase\tclients\telapsed_s\t",StringComparison.Ordinal))continue;
                while((line=reader.ReadLine())!=null){
                    var cells=line.Split('\t');
                    if(cells.Length<3||(cells[0]!="steady"&&cells[0]!="queue"))break;
                    string prefix=cells[0]=="queue"?"queue":"c"+cells[1];
                    if(stats.ContainsKey(prefix+"P95Ms")&&double.TryParse(cells[2],System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,out double seconds)&&seconds>0&&!double.IsInfinity(seconds))
                        stats[prefix+"SpanSec"]=seconds;
                }
                break;
            }
        }
    }
    static List<Row> ReadReports(string scope,out bool damaged){
        var folder=ReportFolder(scope);
        damaged=false;
        var rows=new List<Row>();
        if(!Directory.Exists(folder))return rows;
        foreach(string path in ReportFiles(folder).Take(ReportLimit)){
            try{
                var row=ReadRecord(scope,path);
                RestoreStageSpans((Row)row["stats"],row.S("text"));
                row.Remove("text");row.Remove("timeline");row["path"]=path;
                rows.Add(row);
            }catch(Exception){damaged=true;}
        }
        return rows;
    }
    async Task RestoreReports(string scope){
        reportArchiveWarning=false;
        try{
            await reportWrites;
            bool damaged=false;
            var saved=await Task.Run(()=>ReadReports(scope,out damaged));
            if(scope!=mcpProfile||quitting)return;
            reportArchiveWarning|=damaged;
            foreach(var row in saved){
                if(reports.Count>=ReportLimit)break;
                var info=(Row)row["info"];
                string id=info.S("runId");
                if(reportStats.ContainsKey(id))continue;
                savedFiles[id]=row.S("path");
                reports.Add((id,info,null));
                reportStats[id]=(Row)row["stats"];

            }
        }catch(Exception){if(scope==mcpProfile)reportArchiveWarning=true;}
        if(reportArchiveWarning&&!quitting)Note(Tr("Mcp.archiveError"));
    }
}
