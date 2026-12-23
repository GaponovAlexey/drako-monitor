using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Web.Script.Serialization;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    sealed class ArchiveResult {
        public long[] dates;
        public DateTime received;
        public Row[] host;
        public Dictionary<string,Row>[] stats;
        public int[] minutes;
        public bool[] partial;
    }
    ArchiveResult lastComparison;
    int comparisonGeneration;
    static long Minute(DateTime t)=>new DateTimeOffset(t.ToUniversalTime()).ToUnixTimeSeconds()/60;
    static DateTime MinuteUtc(long t)=>DateTimeOffset.FromUnixTimeSeconds(t*60).UtcDateTime;
    static bool ValidWindow(long[] t){
        long now=Minute(DateTime.UtcNow);
        return t.All(x=>x>=now-43200&&x<=now)&&t[0]<t[1]&&t[2]<t[3];
    }
    static ArchiveResult DecodePeriods(Row[] packet,long[] t){
        var a=new ArchiveResult{dates=t,received=DateTime.UtcNow,host=new Row[2],stats=new Dictionary<string,Row>[2],
            minutes=new int[2],partial=new bool[2]};
        double[] Numbers(object obj)=>((System.Collections.IEnumerable)obj).Cast<object>().Select(v=>Convert.ToDouble(v,CultureInfo.InvariantCulture)).ToArray();
        for(int i=0;i<2;i++){
            var p=packet[i];
            a.minutes[i]=(int)p.N("minutes");a.partial[i]=p.S("partial")=="True";
            var host=a.host[i]=new Row{{"sampleCount",p.N("samples")},{"startUtc",Iso(MinuteUtc(t[i*2]))},{"endUtc",Iso(MinuteUtc(t[i*2+1]))}};
            var metrics=(Row)p["metrics"];
            for(int j=0;j<sources.Length;j++){
                var v=metrics.TryGetValue(sources[j],out var raw)?Numbers(raw):new[]{0d,0d,double.NaN};
                host[units[j]]=Finite(sources[j]=="apiPeak"?v[2]:v[0]/v[1]);
                if(sources[j]!="apiPeak")host["max"+char.ToUpperInvariant(units[j][0])+units[j].Substring(1)]=Finite(v[2]);
            }
            var map=a.stats[i]=new Dictionary<string,Row>();
            double sum=0;
            foreach(var raw in (System.Collections.IEnumerable)p["queries"]){
                var arr=((System.Collections.IEnumerable)raw).Cast<object>().ToArray();
                string id=arr[0] as string;
                if(!long.TryParse(id,out _))continue;
                var x=Numbers(arr.Skip(1));
                sum+=x[1];
                map[id]=new Row{{"calls",x[0]},{"totalMs",Finite(x[1])},{"meanMs",Finite(x[1]/x[0])},{"rows",x[2]},
                    {"tempBytes",x[3]},{"maxMs",x[4]>=0&&x[4]>=x[5]-1e-8?Finite(x[4]):null}};
            }
            foreach(var row in map.Values)row["sharePct"]=Finite(100*row.N("totalMs")/sum);
        }
        return a;
    }
    async Task<ArchiveResult> ReadPeriods(long[] dates){
        if(!ValidWindow(dates)||!feed.Live||feed.Stopping||BenchmarkActive||fresh)return null;
        if(lastComparison!=null&&dates.SequenceEqual(lastComparison.dates)&&DateTime.UtcNow-lastComparison.received<TimeSpan.FromMinutes(3))return lastComparison;
        int generation=comparisonGeneration;
        var packet=await feed.Compare(dates);
        if(packet==null||packet.Length!=2||generation!=comparisonGeneration)return null;
        var result=await Task.Run(()=>DecodePeriods(packet,dates));
        if(generation!=comparisonGeneration||!feed.Live)return null;
        return lastComparison=result;
    }
    static IEnumerable<string> PeriodKeys(ArchiveResult data)=>data.stats[0].Keys.Union(data.stats[1].Keys);
    static Row PeriodStats(ArchiveResult data,int i,string id)=>data.stats[i].TryGetValue(id,out var r)?r:null;
    async Task<string> ArchiveCall(Row args,JavaScriptSerializer json){
        const string error="Error: Select two valid UTC minute intervals within the last 30 days.";
        int period=args.TryGetValue("periodMinutes",out var duration)?duration is int n?n:0:60;
        int offset=args.TryGetValue("offset",out var pos)?pos is int o?o:-1:0;
        string id=args.S("queryId");
        if(period<1||period>43200||offset<0||offset>100000||args.ContainsKey("queryId")&&!long.TryParse(id,out _))return error;
        long Read(string key,long fallback)=>!args.ContainsKey(key)?fallback:args.S(key).EndsWith("Z",StringComparison.Ordinal)&&
            DateTimeOffset.TryParse(args.S(key),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var v)?v.ToUnixTimeSeconds()/60:-1;
        long d=Read("afterEndUtc",Minute(DateTime.UtcNow)),c=Read("afterStartUtc",d-period);
        long b=Read("beforeEndUtc",c),a=Read("beforeStartUtc",b-period);
        var dates=new[]{a,b,c,d};
        if(!ValidWindow(dates))return error;
        var result=await ReadPeriods(dates);
        if(result==null)return "Error: Archive unavailable. Check the minute collector, current connection and running tests.";
        var keys=PeriodKeys(result).Where(k=>id==""||k==id)
            .OrderByDescending(k=>Math.Max(result.stats[0].TryGetValue(k,out var x)?x.N("totalMs"):0,result.stats[1].TryGetValue(k,out var y)?y.N("totalMs"):0))
            .ThenBy(k=>k,StringComparer.Ordinal).Skip(offset).Take(21).ToArray();
        return json.Serialize(new{snapshotUtc=Iso(result.received),stale=Stale(latestRow),querySource="server",querySnapshotUtc=Iso(QueryStamp),
            queryStale=DateTime.UtcNow-QueryStamp>TimeSpan.FromSeconds(150),queryLoading=false,
            beforePartial=result.partial[0],afterPartial=result.partial[1],beforeObservedSeconds=result.minutes[0]*60,afterObservedSeconds=result.minutes[1]*60,
            comparison=CompareValues(result.host[0],result.host[1]),nextOffset=keys.Length>20?(int?)(offset+20):null,
            queries=keys.Take(20).Select(k=>{
                var x=PeriodStats(result,0,k);var y=PeriodStats(result,1,k);
                return new{queryId=k,monitor=ownQueries.Contains(k),before=x,after=y,diff=x==null||y==null?null:Differences(x,y)};
            }).ToArray()});
    }
    bool ShowRanges=>page<=3||page==4&&!comparingQueries;
    int queryRange=Profile.AllTime,queryRevision;
    bool readingRange;
    Row querySummary;
    void ResetQueryRange(){
        queryRevision++;
        queryRange=Profile.AllTime;
        querySummary=null;
    }
    void SelectQueryRange(int minutes){
        ResetQueryRange();
        queryRange=minutes;
        fromBenchmark=openTopQuery=false;
        queryPage=0;selectedQuery="";
        Menu();ShowPage(false);
    }
    string QueryCoverage(){
        if(!(querySummary.N("qAge")>0))return Tr("No sample");
        return Num(querySummary.N("qAge")/60)+" / "+Num(queryRange)+" "+Tr("min")+
            (querySummary.S("partial")=="True"?" *":"");
    }
    // Share the comparison archive. Request just one extra minute for the unused window.
    // Coalesce rapid selections and never render a response from an older connection.
    async void RefreshQueryRange(){
        if(readingRange||queryRange==Profile.AllTime)return;
        readingRange=true;
        int revision=queryRevision;
        int minutes=queryRange;
        long end=Minute(DateTime.UtcNow);
        Row result=new Row();
        try{
            await Task.Yield();
            if(revision!=queryRevision)return;
            ArchiveResult archiveData=null;
            if(!demo&&!BenchmarkActive&&feed.Live&&!feed.Stopping&&(minutes>1440||loadingFrames||serverFrames.Count==0||serverFrames.First().Value.from>MinuteUtc(end-minutes))){
                try{archiveData=await ReadPeriods(new[]{end-1,end,end-minutes,end});}
                catch(Exception){archiveData=null;}
            }
            if(revision!=queryRevision)return;
            var rows=new List<Row>();
            var names=d.Rows("queries").GroupBy(x=>x.S("id")).ToDictionary(g=>g.Key,g=>g.First());
            void Add(string id,double calls,double ms,double peak,double count,double bytes){
                if(!(calls>0))return;
                var row=new Row{{"id",id},{"calls",calls},{"ms",ms},{"avg",ms/calls},{"peak",peak},{"rows",count},{"spill",bytes}};
                if(names.TryGetValue(id,out var name))
                    foreach(string key in new[]{"op","relation","fn"})if(name.ContainsKey(key))row[key]=name[key];
                rows.Add(row);
            }
            if(archiveData!=null&&archiveData.minutes[1]>0){
                foreach(var entry in archiveData.stats[1]){
                    var r=entry.Value;
                    Add(entry.Key,r.N("calls"),r.N("totalMs"),r.N("maxMs"),r.N("rows"),r.N("tempBytes"));
                }
                result["until"]=MinuteUtc(end);
                result["qAge"]=archiveData.minutes[1]*60;
                result["partial"]=archiveData.partial[1];
            }else{
                DateTime until=QueryStamp!=DateTime.MinValue&&Math.Abs(end-Minute(QueryStamp))<=1?QueryStamp:DateTime.UtcNow;
                var frames=Window(until.AddMinutes(-minutes),until);
                if(frames.Length==0)return;
                var merged=await Task.Run(()=>frames.SelectMany(f=>f.values).GroupBy(v=>v.id).Select(MergeDelta).ToArray());
                foreach(var v in merged)Add(v.id,v.calls,v.ms,v.peak,v.rows,v.bytes);
                result["until"]=until;
                result["qAge"]=frames.Sum(f=>(f.to-f.from).TotalSeconds);
                result["partial"]=Incomplete(frames,until.AddMinutes(-minutes),until);
            }
            double total=rows.Sum(x=>x.N("ms"));
            var slow=rows.Where(x=>x.N("avg")>=100).ToArray();
            result["queries"]=rows.ToArray();result["qcount"]=rows.Count;result["calls"]=rows.Sum(x=>x.N("calls"));
            result["execMs"]=total;result["slowN"]=slow.Length;result["slowShare"]=Pct(slow.Sum(x=>x.N("ms")),total);
        }catch(Exception){result=new Row();}
        finally{
            readingRange=false;
            if(revision==queryRevision)querySummary=result;
            if(page==4&&!comparingQueries&&queryRange!=Profile.AllTime){
                if(revision!=queryRevision)RefreshQueryRange();
                else ShowPage(false);
            }
        }
    }
    bool comparingQueries;
    UIElement PeriodView(){
        const string format="yyyy-MM-dd HH:mm";
        var output=Stack();
        var boxes=Enumerable.Range(0,4).Select(i=>Entry(new TextBox{MaxLength=16,MinWidth=144,ToolTip=format})).ToArray();
        var note=WrapText("",13,Muted);
        var run=Btn(Tr("Period.compare"),()=>{},true);
        ArchiveResult current=null;
        int metric=0,sort=3,pageNo=0;
        bool desc=true;
        var fields=new[]{"totalMs","meanMs","calls","rows","tempBytes","maxMs"};
        var titles=new[]{"Time spent","Mean time","Calls","Rows","Temporary writes","Peak time"};
        string Name(string k){
            var hint=latestRow.Rows("queries").FirstOrDefault(r=>r.S("id")==k);
            return hint==null?"#"+k:QueryLabel(hint)+"  ·  #"+k.Substring(Math.Max(0,k.Length-5));
        }
        void Render(){
            output.Children.Clear();
            if(current==null)return;
            string key=fields[metric];
            string Cell(double n)=>double.IsNaN(n)?"—":key=="tempBytes"?Size(n):key.EndsWith("Ms")?QueryTime(n):Num(n);
            var rows=PeriodKeys(current).Select(k=>{
                var x=PeriodStats(current,0,k).N(key);var y=PeriodStats(current,1,k).N(key);
                return new{id=k,x,y,diff=y-x,pct=x>0?100*(y-x)/x:double.NaN};
            }).ToArray();
            var chips=new WrapPanel();
            for(int i=0;i<fields.Length;i++){
                int pick=i;
                chips.Children.Add(Btn(Tr(titles[i]),()=>{metric=pick;pageNo=0;Render();},metric==i));
            }
            output.Children.Add(chips);
            int total=rows.Length;
            var prev=Btn("‹",()=>{pageNo--;Render();});prev.IsEnabled=pageNo>0;
            var next=Btn("›",()=>{pageNo++;Render();});next.IsEnabled=pageNo*12+12<total;
            var tools=Line(prev,T("  "+(total==0?0:pageNo*12+1)+"–"+Math.Min(total,pageNo*12+12)+" / "+total+"  ",13,Muted),next);
            var list=rows.Select(r=>new{r,n=sort==1?r.x:sort==2?r.y:sort==3?r.diff:r.pct})
                .OrderBy(x=>sort!=0&&double.IsNaN(x.n)).ThenBy(x=>sort==0?0:x.n*(desc?-1:1))
                .ThenBy(x=>x.r.id,sort==0&&desc?Comparer<string>.Create((a,b)=>string.CompareOrdinal(b,a)):StringComparer.Ordinal)
                .Skip(pageNo*12).Take(12).Select(x=>x.r);
            var lines=list.Select(r=>new[]{Name(r.id),Cell(r.x),Cell(r.y),
                double.IsNaN(r.diff)?"—":(r.diff>0?"+":r.diff<0?"−":"")+Cell(Math.Abs(r.diff)),
                double.IsNaN(r.pct)?"—":Num(r.pct," %","+0.##;-0.##;0")}).ToArray();
            var ids=list.Select(r=>r.id).ToArray();
            output.Children.Add(Table(Tr(titles[metric]),Tr("Period.gaps"),
                new[]{"Query ID","Period.before","Period.after","Growth","Δ %"},new[]{3.2,1.25,1.25,1.25,1d},lines,tools,
                sort:i=>{desc=sort!=i||!desc;sort=i;pageNo=0;Render();},sorted:sort,descending:desc,
                styleRow:(cells,grid,button)=>{int index=Array.IndexOf(lines,cells);if(index>=0)grid.ToolTip=ids[index];}));
        }
        void Preset(int length){
            long t=Minute(DateTime.UtcNow);
            int i=0;
            foreach(long n in new[]{t-2*length,t-length,t-length,t})boxes[i++].Text=MinuteUtc(n).ToLocalTime().ToString(format,CultureInfo.InvariantCulture);
        }
        void Edit(){
            current=null;output.Children.Clear();note.Text=Tr("Period.local")+"  ·  "+format;
        }
        var presets=new WrapPanel();
        foreach(int length in new[]{5,60,1440,10080}){
            presets.Children.Add(Btn(length==5?"5 "+Tr("min"):length==60?"1 "+Tr("h"):length/1440+" "+Tr("d"),()=>Preset(length)));
        }
        foreach(var box in boxes)box.TextChanged+=(s,e)=>Edit();
        Preset(60);
        var controls=Line(Btn("‹  "+Tr("Queries"),()=>{comparingQueries=false;ShowPage(false);}),presets);
        UIElement Inputs(int i,string title,string color){
            var fields=new Grid{Margin=new Thickness(0,6,0,0)};
            fields.ColumnDefinitions.Add(new ColumnDefinition());
            fields.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            fields.ColumnDefinitions.Add(new ColumnDefinition());
            var arrow=T("  →  ",14,Muted);
            Grid.SetColumn(arrow,1);Grid.SetColumn(boxes[i+1],2);
            fields.Children.Add(boxes[i]);fields.Children.Add(arrow);fields.Children.Add(boxes[i+1]);
            var group=Stack(T(Tr(title),14,color,true),fields);
            group.Margin=i==0?new Thickness(0,0,14,0):new Thickness(14,0,0,0);
            return group;
        }
        var dates=Columns(2,Inputs(0,"Period.before",Muted),Inputs(2,"Period.after",Teal));
        dates.Margin=new Thickness(0,10,0,10);
        var panel=Stack(Card(Stack(Pair(Heading(Tr("Period.compare")),controls),dates,Pair(note,run))),output);
        run.Click+=async(s,e)=>{
            Edit();
            var t=new long[4];
            for(int i=0;i<4;i++){
                if(!DateTime.TryParseExact(boxes[i].Text,format,CultureInfo.InvariantCulture,DateTimeStyles.None,out var dt)
                    ||TimeZoneInfo.Local.IsInvalidTime(dt)||TimeZoneInfo.Local.IsAmbiguousTime(dt)){note.Text=Tr("Period.invalid")+"  ·  "+format;return;}
                t[i]=Minute(dt.ToUniversalTime());
            }
            if(!ValidWindow(t)){note.Text=Tr("Period.invalid");return;}
            run.IsEnabled=controls.IsEnabled=dates.IsEnabled=false;
            note.Text=Tr("Period.compare")+"…";
            try{
                current=await ReadPeriods(t);
                if(current==null){note.Text=Tr("Period.missing");return;}
                string Coverage(int i)=>current.minutes[i]+" / "+(t[i*2+1]-t[i*2])+" "+Tr("min")+(current.partial[i]?" *":"");
                note.Text=Tr("Period.before")+"   "+Coverage(0)+"      "+Tr("Period.after")+"   "+Coverage(1);
                pageNo=0;Render();
            }catch{note.Text=Tr("Period.missing");}
            finally{run.IsEnabled=controls.IsEnabled=dates.IsEnabled=true;}
        };
        return panel;
    }
}
