using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;

// Compact daily records. Only numerical metrics are persisted, never query or process details.
sealed class History {
    static readonly string[] legacy=("cpu cpuWait ramPct rxRate txRate rdRate wrRate clients active commitsRate rollsRate writeRows deletedRate walRate tempRate "+
        "cores load1 load5 load15 ram avail busyRam swap swapUsed disk diskFree diskUsed diskPct up tasks steal ioBusy opsRate "+
        "dbSize tablesN cache clusterClients limit connPct tps waiting idle idleTx live dead pgVersion pgUp took http rps bad error accepted failed limitedCount").Split(' ');
    static readonly string[] v2=legacy.Concat(new[]{"logBytes","cacheBytes","backupBytes"}).ToArray();
    static readonly string[] v3=v2.Concat(new[]{"tempBytes","updateBytes"}).ToArray();
    static readonly string[] v4=v3.Concat(new[]{"buffers","hitsRate","readsRate","authChecks","authSaved","authPct","intervalCache","slowN","slowShare"}).ToArray();
    static readonly string[] v5=v4.Concat(new[]{"apiAvg","apiPeak","apiSlow"}).ToArray();
    static readonly string[] fields=v5.Concat(new[]{"monitorBytes","containerBytes","diskOffset","diskLow"}).ToArray();
    static readonly string[][] schemas={legacy,v2,v3,v4,v5,fields};
    // Preserve block-sized deltas above the single-precision range without rewriting old files.
    static float Stored(Row r,string key){
        if(key!="diskLow")return (float)r.N(key);
        double used=r.N("diskUsed");
        return (float)(used-(double)(float)used);
    }
    static void RestoreDisk(Row r){
        if(r.ContainsKey("diskLow")&&r.ContainsKey("diskUsed")){
            r["diskUsed"]=r.N("diskUsed")+r.N("diskLow");r.Remove("diskLow");
        }
    }
    static readonly int record=9+4*fields.Length;
    readonly string folder;
    public History(Profile profile){folder=profile.CachePath();}
    string PathFor(DateTime day,int version=6)=>Path.Combine(folder,day.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+".v"+version);
    IEnumerable<string> Files(DateTime day)=>Enumerable.Range(1,schemas.Length).Select(v=>PathFor(day,v)).Where(File.Exists);
    static string[] Schema(string name)=>schemas[int.Parse(Path.GetExtension(name).Substring(2),CultureInfo.InvariantCulture)-1];
    public Dictionary<DateTime,double[]> Hourly(){
        var bins=new Dictionary<DateTime,double[]>();
        foreach(var day in Days().Where(x=>x>=DateTime.UtcNow.Date.AddDays(-15))){
            var rows=new List<Row>();ReadDay(day,rows);
            foreach(var r in rows){
                var t=((DateTime)r["timestamp"]).ToLocalTime();
                var key=t.Date.AddHours(t.Hour);
                if(!bins.TryGetValue(key,out var sums))bins[key]=sums=new double[8];
                double weight=r.ContainsKey("minute")?60:10;
                void Add(int i,double n){if(!double.IsNaN(n)){sums[i]+=n*weight;sums[i+4]+=weight;}}
                Add(0,r.N("cpu"));Add(1,r.N("ramPct"));Add(2,r.N("rps"));Add(3,r.N("rxRate")+r.N("txRate"));
            }
        }
        foreach(var b in bins.Values)for(int i=0;i<4;i++)b[i]=b[i+4]>0?b[i]/b[i+4]:double.NaN;
        return bins;
    }
    public DateTime[] Days(){
        if(!Directory.Exists(folder))return new DateTime[0];
        return Enumerable.Range(1,schemas.Length).SelectMany(v=>Directory.GetFiles(folder,"*.v"+v)).Select(f=>DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f),"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var t)?t:DateTime.MinValue).Where(t=>t!=DateTime.MinValue).Distinct().OrderBy(t=>t).ToArray();
    }
    public static Row Compact(Row r){
        var result=new Row{{"timestamp",r["timestamp"]}};
        if(r.ContainsKey("gap"))result["gap"]=true;
        foreach(var key in fields)if(r.TryGetValue(key,out var value))result[key]=value;
        return result;
    }
    // Only fill holes. An existing live sample within half a minute always wins.
    public int MergeMinutes(Row sample){
        var incoming=sample.Rows("minutes").Where(r=>r.N("minute")>0&&r.N("minute")<253402214400L/60)
            .Select(r=>new{r,t=DateTimeOffset.FromUnixTimeSeconds((long)r.N("minute")*60).UtcDateTime})
            .Where(x=>x.t<=DateTime.UtcNow&&x.t>DateTime.UtcNow.AddDays(-31)).Take(1440).ToArray();
        if(incoming.Length==0)return 0;
        var day=incoming[0].t.Date;
        var list=new List<Row>();ReadDay(day,list);
        var stamps=new SortedSet<long>(list.Select(r=>((DateTime)r["timestamp"]).Ticks));
        long margin=30*TimeSpan.TicksPerSecond;
        var additions=new List<Row>();
        foreach(var x in incoming){
            if(x.t.Date!=day||stamps.GetViewBetween(x.t.Ticks-margin,x.t.Ticks+margin).Count>0||double.IsNaN(x.r.N("diskUsed")))continue;
            x.r["timestamp"]=x.t;x.r["minute"]=true;
            additions.Add(x.r);stamps.Add(x.t.Ticks);
        }
        if(additions.Count==0)return 0;
        int added=additions.Count;
        Directory.CreateDirectory(folder);
        var path=PathFor(day);
        if(File.Exists(path)){
            if(new FileInfo(path).Length%record!=0)throw new InvalidDataException();
            int n=additions.Count;ReadFile(day,path,additions);
            if((additions.Count-n)*record!=new FileInfo(path).Length)throw new InvalidDataException();
        }
        var temp=path+".merge";
        using(var file=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None))
        using(var w=new BinaryWriter(file)){
            foreach(var r in additions.OrderBy(r=>(DateTime)r["timestamp"])){
                w.Write(((DateTime)r["timestamp"]).Ticks);
                w.Write((byte)(r.ContainsKey("minute")?2:r.ContainsKey("gap")?1:0));
                foreach(var name in fields)w.Write(Stored(r,name));
            }
            w.Flush();file.Flush(true);
        }
        if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        return added;
    }
    static readonly string[] DiskFields={"diskUsed","diskOffset","logBytes","cacheBytes","backupBytes","tempBytes","updateBytes","monitorBytes","containerBytes","dbSize"};
    public static bool Break(Row a,Row b){
        bool minute=a.ContainsKey("minute")||b.ContainsKey("minute");
        return (DateTime)b["timestamp"]<=(DateTime)a["timestamp"]||(!minute&&b.ContainsKey("gap"))||((DateTime)b["timestamp"]-(DateTime)a["timestamp"]).TotalSeconds>(minute?91:25);
    }
    public void Append(Row r){
        var utc=(DateTime)r["timestamp"];
        Directory.CreateDirectory(folder);
        using(var f=new FileStream(PathFor(utc),FileMode.OpenOrCreate,FileAccess.Write,FileShare.Read))
        using(var w=new BinaryWriter(f)){
            f.Position=f.Length-f.Length%record;
            w.Write(utc.Ticks);w.Write(r.ContainsKey("gap"));
            foreach(var name in fields)w.Write(Stored(r,name));
            w.Flush();f.Flush(true);
        }
    }
    void ReadDay(DateTime day,List<Row> rows){
        foreach(string name in Files(day))ReadFile(day,name,rows);
    }
    public IEnumerable<Row> Between(DateTime start,DateTime end){
        if(end<=start)yield break;
        foreach(var day in Days().Where(d=>d>=start.Date&&d<=end.Date)){
            var rows=new List<Row>();
            foreach(string file in Files(day))ReadFile(day,file,rows,start.Ticks,end.Ticks);
            foreach(var row in rows.OrderBy(r=>(DateTime)r["timestamp"]))yield return row;
        }
    }
    void ReadFile(DateTime day,string name,List<Row> rows,long after=0,long through=long.MaxValue,System.Threading.CancellationToken stop=default){
        var schema=Schema(name);
        int record=9+4*schema.Length;
        if(!File.Exists(name))return;
        using(var f=new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new BinaryReader(f)){
            while(f.Length-f.Position>=record){
                stop.ThrowIfCancellationRequested();
                long ticks=reader.ReadInt64();
                if(ticks<=after||ticks>through||ticks<day.Ticks||ticks>=day.AddDays(1).Ticks){f.Position+=record-8;continue;}
                Row r=new Row{{"timestamp",new DateTime(ticks,DateTimeKind.Utc)}};
                byte flags=reader.ReadByte();if(flags==1)r["gap"]=true;else if(flags==2)r["minute"]=true;
                foreach(var key in schema){
                    var n=reader.ReadSingle();
                    if(!float.IsNaN(n)&&!float.IsInfinity(n))r[key]=(double)n;
                }
                RestoreDisk(r);rows.Add(r);
            }
        }
    }
    public List<Row> Load(DateTime? day=null){
        if(!day.HasValue&&File.Exists(ActivityFile))foreach(var line in File.ReadLines(ActivityFile).Take(4096))
            if(long.TryParse(line,out long code)&&code>=100&&code<25340230079900L&&code%100>=1&&code%100<=12)activity.Add(code);
        if(File.Exists(ImageFile))foreach(string line in File.ReadLines(ImageFile).Take(512))
            if(long.TryParse(line,out var t)&&t>0&&t<253402300799)images.Add(t);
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
    // The journal timestamp in microseconds is the only retained session attribute.
    string ActivityFile=>Path.Combine(folder,"disk.events");
    readonly SortedSet<long> activity=new SortedSet<long>();
    public void RememberOperations(Row sample){
        bool changed=false;
        foreach(var row in sample.Rows("diskEvents")){
            var t=row.N("utc");var k=row.N("kind");
            if(t>0&&t<253402300799&&k>=1&&k<=12)changed|=activity.Add((long)t*100+(int)k);
        }
        if(!changed)return;
        while(activity.Count>4096)activity.Remove(activity.Min);
        var temp=ActivityFile+".tmp";
        File.WriteAllLines(temp,activity.Select(x=>x.ToString(CultureInfo.InvariantCulture)));
        if(File.Exists(ActivityFile))File.Replace(temp,ActivityFile,null);
        else File.Move(temp,ActivityFile);
    }
    public IEnumerable<(DateTime Time,int Kind)> Operations(DateTime start,DateTime end){
        long from=new DateTimeOffset(start).ToUnixTimeSeconds(),to=new DateTimeOffset(end).ToUnixTimeSeconds();
        if(to<=from)yield break;
        foreach(var value in activity.GetViewBetween((from+1)*100,to*100+99).Reverse())
            yield return (DateTimeOffset.FromUnixTimeSeconds(value/100).LocalDateTime,(int)(value%100));
    }
    string ImageFile=>Path.Combine(folder,"images.times");
    readonly SortedSet<long> images=new SortedSet<long>();
    public DateTime? IntervalImage(DateTime start,DateTime time){
        long at=new DateTimeOffset(time.ToUniversalTime()).ToUnixTimeSeconds();
        long from=new DateTimeOffset(start).ToUnixTimeSeconds();
        if(at<=from)return null;
        var nearby=images.GetViewBetween(from+1,at);
        return nearby.Count==0?(DateTime?)null:DateTimeOffset.FromUnixTimeSeconds(nearby.Min).LocalDateTime;
    }
    public void RememberImages(Row sample){
        bool changed=false;
        foreach(var row in sample.Rows("imageEvents")){
            var seconds=row.N("utc");
            if(seconds>0&&seconds<253402300799)changed|=images.Add((long)seconds);
        }
        if(!changed)return;
        while(images.Count>512)images.Remove(images.Min);
        File.WriteAllLines(ImageFile,images.Select(t=>t.ToString(CultureInfo.InvariantCulture)));
    }
    string MonitorFile=>Path.Combine(folder,"monitor.times");
    readonly HashSet<long> monitorEvents=new HashSet<long>();
    bool loaded;
    void LoadEvents(){
        if(loaded)return;
        if(File.Exists(MonitorFile))
            foreach(string line in File.ReadLines(MonitorFile).Take(25))
                if(long.TryParse(line,out var value)&&value>0)monitorEvents.Add(value);
        loaded=true;
    }
    public bool FromHere(Row r)=>long.TryParse(r.S("event"),out var id)&&monitorEvents.Contains(id);
    public void RememberMonitor(Row sample){
        LoadEvents();
        var current=sample.Rows("logins").FirstOrDefault(r=>r.N("current")==1);
        if(current==null||!long.TryParse(current.S("event"),out var id)||id<=0||monitorEvents.Contains(id))return;
        var times=monitorEvents.Append(id).OrderByDescending(n=>n).Take(25).ToArray();
        File.WriteAllLines(MonitorFile,times.Select(n=>n.ToString(CultureInfo.InvariantCulture)));
        monitorEvents.Clear();monitorEvents.UnionWith(times);
    }
    // Older samples are streamed once per selected range. Keep real observations
    // for bucket extrema, discontinuities and both sides of the largest changes.
    public List<Row> Older(DateTime before,DateTime latest,int minutes,System.Threading.CancellationToken stop){
        var rows=new List<Row>();
        var days=Days();
        if(days.Length==0)return rows;
        var from=minutes==Profile.AllTime?days[0]:latest.AddMinutes(-minutes);
        long stride=Math.Max(1,(before-from).Ticks/480);
        int[] plotted=Enumerable.Range(0,15).Concat(new[]{26,32,33}).Concat(new[]{"http","rps","error","bad","apiAvg","apiPeak","apiSlow","hitsRate","readsRate","intervalCache"}.Select(key=>Array.IndexOf(fields,key))).ToArray();
        int[] values=plotted.Concat(new[]{21,24,25,27,Array.IndexOf(fields,"limit")}).Concat(Enumerable.Range(legacy.Length,fields.Length-legacy.Length)).Distinct().ToArray();
        long bin=-1;
        Row previous=null;
        var keep=new HashSet<Row>();
        var min=new Row[fields.Length];var max=new Row[fields.Length];
        var delta=new double[2];
        var pair=new Row[4];
        void Flush(){
            if(previous==null)return;
            keep.Add(previous);
            foreach(var r in min.Concat(max).Concat(pair))if(r!=null)keep.Add(r);
            if(rows.Count>0)keep.Remove(rows.Last());
            rows.AddRange(keep.OrderBy(r=>(DateTime)r["timestamp"]));
            keep.Clear();Array.Clear(min,0,min.Length);Array.Clear(max,0,max.Length);
            Array.Clear(delta,0,2);Array.Clear(pair,0,4);
        }
        void Include(Row row){
            var at=(DateTime)row["timestamp"];
            long ticks=at.Ticks;
            row["compact"]=true;
            long next=(ticks-from.Ticks)/stride;
            if(next!=bin){Flush();bin=next;}

            bool gap=previous==null||Break(previous,row);
            if(gap){
                row["gap"]=true;keep.Add(row);
                if(previous!=null&&rows.LastOrDefault()!=previous)keep.Add(previous);
            }
            foreach(int i in plotted){
                string key=fields[i];
                if(!row.TryGetValue(key,out var val))continue;
                double v=(double)val;
                if(min[i]==null||v<(double)min[i][key])min[i]=row;
                if(max[i]==null||v>(double)max[i][key])max[i]=row;
            }
            // Never retain a chain of all raw samples through predecessor references.
            if(!gap&&row.ContainsKey("diskUsed")&&previous.ContainsKey("diskUsed")){
                var prior=new Row{{"timestamp",previous["timestamp"]}};
                foreach(var key in DiskFields)if(previous.TryGetValue(key,out var val))prior[key]=val;
                row["diskPrevious"]=prior;
            }
            if(!gap)for(int k=0;k<2;k++){
                string key=k==0?"diskUsed":"dbSize";
                if(!row.TryGetValue(key,out var curr)||!previous.TryGetValue(key,out var last))continue;
                double diff=(double)curr-(double)last;
                row[key+"Change"]=diff;row["interval"]=(at-(DateTime)previous["timestamp"]).TotalSeconds;
                if(Math.Abs(diff)>delta[k]){
                    delta[k]=Math.Abs(diff);pair[k*2]=previous;pair[k*2+1]=row;
                }
            }
            previous=row;
        }
        foreach(var day in days.Where(t=>t>=from.Date&&t<=before.Date)){
            var files=Files(day).ToArray();
            if(files.Length>1){
                // Backfilled minutes in a newer schema can precede the older file.
                var mixed=new List<Row>();
                foreach(var file in files){stop.ThrowIfCancellationRequested();ReadFile(day,file,mixed,from.Ticks-1,before.Ticks-1,stop);}
                foreach(var row in mixed.OrderBy(x=>(DateTime)x["timestamp"]).ThenBy(x=>x.ContainsKey("minute"))){
                    var stamp=(DateTime)row["timestamp"];
                    if(stamp>=from&&stamp<before&&(previous==null||stamp>(DateTime)previous["timestamp"]))Include(row);
                }
                continue;
            }
            if(files.Length==0)continue;
            string name=files[0];
            int count=Schema(name).Length,record=9+4*count;
            stop.ThrowIfCancellationRequested();
            using(var f=new FileStream(name,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                var buf=new byte[record*256];
                while(f.Position+record<=f.Length){
                    stop.ThrowIfCancellationRequested();
                    int size=(int)Math.Min(buf.Length,(f.Length-f.Position)/record*record);
                    for(int offset=0;offset<size;){
                        int n=f.Read(buf,offset,size-offset);
                        if(n==0)throw new EndOfStreamException();
                        offset+=n;
                    }
                    for(int pos=0;pos<size;pos+=record){
                        long ticks=BitConverter.ToInt64(buf,pos);
                        if(ticks<day.Ticks||ticks>=day.AddDays(1).Ticks||ticks<from.Ticks||ticks>=before.Ticks)continue;
                        var at=new DateTime(ticks,DateTimeKind.Utc);
                        var row=new Row(values.Length+8){{"timestamp",at},{"compact",true}};
                        if(buf[pos+8]==2)row["minute"]=true;
                        if(buf[pos+8]==1)row["gap"]=true;
                        foreach(int i in values){
                            if(i>=count)continue;
                            float v=BitConverter.ToSingle(buf,pos+9+4*i);
                            if(!float.IsNaN(v)&&!float.IsInfinity(v))row[fields[i]]=(double)v;
                        }
                        RestoreDisk(row);Include(row);
                    }
                }
            }
        }
        Flush();return rows;
    }
    // Numeric OIDs and bytes only. A full frame starts each UTC day/session.
    // Changes include tombstones so a disappeared relation cannot keep its old size.
    public sealed class TableSizes {
        public DateTime At;
        public double Database;
        public Dictionary<uint,long> Bytes=new Dictionary<uint,long>();
    }
    TableSizes previousTables;
    uint previousDatabase;
    string TableFile(DateTime at,uint database)=>Path.Combine(folder,at.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"-"+database.ToString(CultureInfo.InvariantCulture)+".sizes");
    public void RecordTables(Row sample){
        if(sample.ContainsKey("reuseTables")||!sample.ContainsKey("tables")||!uint.TryParse(sample.S("databaseOid"),out var database))return;
        var snapshot=new TableSizes{At=(DateTime)sample["timestamp"],Database=sample.N("dbSize")};
        foreach(var row in sample.Rows("tables"))
            if(uint.TryParse(row.S("relid"),out var id)&&row.N("bytes")>=0)snapshot.Bytes[id]=(long)row.N("bytes");
        if(snapshot.Bytes.Count==0||snapshot.Bytes.Count>3000)return;
        Directory.CreateDirectory(folder);
        var name=TableFile(snapshot.At,database);
        var prev=previousDatabase==database&&previousTables?.At.Date==snapshot.At.Date&&File.Exists(name)?previousTables:null;
        var delta=new Dictionary<uint,long>();
        foreach(var pair in snapshot.Bytes)
            if(prev==null||!prev.Bytes.TryGetValue(pair.Key,out var old)||old!=pair.Value)delta[pair.Key]=pair.Value;
        if(prev!=null)foreach(var id in prev.Bytes.Keys)if(!snapshot.Bytes.ContainsKey(id))delta[id]=-1;
        previousTables=null;
        using(var f=new FileStream(name,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read))
        using(var w=new BinaryWriter(f)){
            if(prev==null){
                // A crash can leave an incomplete trailing frame. Preserve all complete frames.
                using(var reader=new BinaryReader(f,System.Text.Encoding.UTF8,true)){
                    long valid=0;
                    while(f.Length-f.Position>=21){
                        f.Position+=17;
                        var n=reader.ReadInt32();
                        if(n<0||n>6000)throw new InvalidDataException();
                        if(f.Length-f.Position<12L*n)break;
                        f.Position+=12L*n;valid=f.Position;
                    }
                    if(valid!=f.Length)f.SetLength(valid);
                }
            }
            f.Position=f.Length;
            w.Write(snapshot.At.Ticks);w.Write(snapshot.Database);w.Write(prev==null);w.Write(delta.Count);
            foreach(var pair in delta){w.Write(pair.Key);w.Write(pair.Value);}
            w.Flush();
        }
        previousTables=snapshot;previousDatabase=database;
    }
    public TableSizes FirstTables(uint database,DateTime start,DateTime end){
        if(!Directory.Exists(folder))return null;
        var first=Path.GetFileName(TableFile(start,database));
        foreach(var name in Directory.GetFiles(folder,"????????-"+database.ToString(CultureInfo.InvariantCulture)+".sizes").OrderBy(x=>x,StringComparer.Ordinal)){
            if(string.CompareOrdinal(Path.GetFileName(name),first)<0)continue;
            var result=new TableSizes();
            using(var reader=new BinaryReader(File.Open(name,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))){
                var f=reader.BaseStream;
                while(f.Length-f.Position>=21){
                    long ticks=reader.ReadInt64();result.Database=reader.ReadDouble();
                    if(reader.ReadBoolean())result.Bytes.Clear();
                    int n=reader.ReadInt32();
                    if(n<0||n>6000||f.Length-f.Position<12L*n)break;
                    for(int i=0;i<n;i++){
                        uint id=reader.ReadUInt32();long size=reader.ReadInt64();
                        if(size<0)result.Bytes.Remove(id);else result.Bytes[id]=size;
                    }
                    if(ticks>=start.Ticks&&ticks<end.Ticks){
                        result.At=new DateTime(ticks,DateTimeKind.Utc);
                        return result;
                    }
                }
            }
        }
        return null;
    }
    public void Clear(){
        previousTables=null;
        if(Directory.Exists(folder))foreach(var file in Directory.GetFiles(folder,"????????-*.sizes"))
            if(System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file),@"^[0-9]{8}-[0-9]+\.sizes$"))File.Delete(file);
        activity.Clear();if(File.Exists(ActivityFile))File.Delete(ActivityFile);
        images.Clear();if(File.Exists(ImageFile))File.Delete(ImageFile);
        monitorEvents.Clear();
        if(File.Exists(MonitorFile))File.Delete(MonitorFile);
        foreach(var day in Days())foreach(var file in Files(day))File.Delete(file);
    }
}
