using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;

// Compact daily records. Only numerical metrics are persisted, never query or process details.
sealed class History {
    static readonly string[] fields=("cpu cpuWait ramPct rxRate txRate rdRate wrRate clients active commitsRate rollsRate writeRows deletedRate walRate tempRate "+
        "cores load1 load5 load15 ram avail busyRam swap swapUsed disk diskFree diskUsed diskPct up tasks steal ioBusy opsRate "+
        "dbSize tablesN cache clusterClients limit connPct tps waiting idle idleTx live dead pgVersion pgUp took http rps bad error accepted failed limitedCount").Split(' ');
    static readonly int record=8+1+4*fields.Length;
    readonly string folder;
    public History(Profile profile){folder=profile.CachePath();}
    string PathFor(DateTime day)=>Path.Combine(folder,day.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+".v1");
    public DateTime[] Days(){
        if(!Directory.Exists(folder))return new DateTime[0];
        return Directory.GetFiles(folder,"*.v1").Select(f=>DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f),"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var t)?t:DateTime.MinValue).Where(t=>t!=DateTime.MinValue).OrderBy(t=>t).ToArray();
    }
    public static Row Compact(Row r){
        var result=new Row{{"timestamp",r["timestamp"]}};
        if(r.ContainsKey("gap"))result["gap"]=true;
        foreach(var key in fields)if(r.TryGetValue(key,out var value))result[key]=value;
        return result;
    }
    public void Append(Row r){
        var utc=(DateTime)r["timestamp"];
        Directory.CreateDirectory(folder);
        using(var f=new FileStream(PathFor(utc),FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read))
        using(var w=new BinaryWriter(f)){
            f.Position=f.Length-f.Length%record;
            w.Write(utc.Ticks);w.Write(r.ContainsKey("gap"));
            foreach(var name in fields)w.Write((float)r.N(name));
            w.Flush();f.Flush(true);
        }
    }
    void ReadDay(DateTime day,List<Row> rows){
        string name=PathFor(day);
        if(!File.Exists(name))return;
        using(var f=new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
        using(var reader=new BinaryReader(f)){
            while(f.Length-f.Position>=record){
                long ticks=reader.ReadInt64();
                if(ticks<day.Ticks||ticks>=day.AddDays(1).Ticks){f.Position+=record-8;continue;}
                Row r=new Row{{"timestamp",new DateTime(ticks,DateTimeKind.Utc)}};
                if(reader.ReadBoolean())r["gap"]=true;
                foreach(var key in fields){
                    var n=reader.ReadSingle();
                    if(!float.IsNaN(n)&&!float.IsInfinity(n))r[key]=(double)n;
                }
                rows.Add(r);
            }
        }
    }
    public List<Row> Load(DateTime? day=null){
        var rows=new List<Row>();var days=Days();
        if(days.Length==0)return rows;
        var end=day??days.Last();
        if(!day.HasValue)ReadDay(end.AddDays(-1),rows);
        ReadDay(end,rows);
        rows.Sort((a,b)=>((DateTime)a["timestamp"]).CompareTo((DateTime)b["timestamp"]));
        if(rows.Count>0){
            var cutoff=((DateTime)rows.Last()["timestamp"]).AddDays(-1);
            rows.RemoveAll(r=>(DateTime)r["timestamp"]<cutoff);
        }
        return rows;
    }
    public void Clear(){
        foreach(var day in Days())File.Delete(PathFor(day));
    }
}
