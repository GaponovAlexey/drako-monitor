using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    bool BenchmarkComplete=>benchState=="done"&&benchSteps.Count==4&&burstResult.N("actions")==runSize;
    Lazy<Task<string>> reportSource;

    // Keep the measurements from this run, even if the next refresh replaces the live records.
    void CaptureReport(){
        var samples=benchSamples.ToArray();
        var stages=benchSteps.Concat(new[]{burstResult}).Where(x=>x!=null).ToArray();
        var db=latestRow;
        var origin=benchOrigin;
        int size=runSize,seconds=runSeconds;
        var weights=mixWeights[runMix];
        string state=BenchmarkComplete?"complete":benchState=="cancelled"?"cancelled":"incomplete";
        double gain=benchSteps.Count==4?BenchGain():double.NaN;
        string findings=BenchmarkComplete?string.Join(" ",BenchmarkAdvice().Select(a=>a.text)):"NA";
        reportSource=new Lazy<Task<string>>(()=>Task.Run(()=>BuildReport(samples,stages,db,origin,size,seconds,weights,state,gain,findings)));
    }

    static string BuildReport(Row[] samples,Row[] stages,Row db,DateTime origin,int size,int seconds,int[] weights,string state,double gain,string findings){
        var output=new StringBuilder();
        void Line(params string[] cells)=>output.AppendLine(string.Join("\t",cells));
        string F(double n)=>double.IsNaN(n)||double.IsInfinity(n)?"NA":n.ToString("0.######",CultureInfo.InvariantCulture);
        string Fields(Row r,params string[] keys)=>string.Join("\t",keys.Select(k=>F(r.N(k))));
        string Stamp(string key)=>db!=null&&db.TryGetValue(key,out var v)&&v is DateTime dt?dt.ToString("O",CultureInfo.InvariantCulture):"NA";
        string Phase(Row r)=>r.S("burst")=="True"?"queue":r.N("clients")>0?"steady":"setup_or_cleanup";
        double zero=samples.FirstOrDefault().N("time");
        Line("Drako Monitor "+typeof(MonitorWindow).Assembly.GetName().Version+" | PostgreSQL stress test | "+state);
        Line("First sample received UTC",origin==default?"NA":origin.ToString("O",CultureInfo.InvariantCulture));
        Line("Completed stages",stages.Length+" / 5","Sample count",samples.Length.ToString(),"Observed seconds",F(samples.LastOrDefault().N("time")-zero));
        Line("Temporary local PostgreSQL cluster. 100000 synthetic tasks. No application or client network latency.");
        Line("Planned: 1/4/8/16 connections for "+seconds/4+" s each, then "+size+" queued actions (not concurrent users).");
        Line("Mix %: list / search / update+history",string.Join("/",weights));
        Line("List: latest 20 tasks per owner. Search: substring in title. Write: toggle status and insert history in a transaction.");
        Line("pgbench prepared mode. shared_buffers=32MB, work_mem=1MB, max_connections=24, parallel gather workers=0.");
        Line("Throughput change 8 to 16 connections (%)",F(gain));
        Line("Monitor observations at 16 connections",findings);
        Line("NA = unavailable. Host metrics include other workloads. Rates are per second. Times below are milliseconds unless noted.");
        Line("\n[Stages] Queue times include waiting from the first start. Query counts exclude transaction boundaries.");
        Line("phase","clients","elapsed_s","actions","queries","actions_s","queries_s","mean_ms","p95_ms","max_ms");
        foreach(var s in stages)Line(Phase(s),Fields(s,"clients","span","actions","queries","aps","qps","mean","p95","peak"));
        Line("\n[Action execution excluding queue wait]");
        Line("phase","clients","operation","actions","mean_ms","p95_ms","max_ms");
        foreach(var s in stages)foreach(var a in s.Rows("breakdown")){
            double kind=a.N("kind");
            Line(Phase(s),F(s.N("clients")),kind==0?"list":kind==1?"search":kind==2?"update_and_history":"unknown",Fields(a,"actions","mean","p95","peak"));
        }
        Line("\n[Steady stages with completed actions] Sample means, not time weighted. Means require 5 valid samples.");
        Line("clients","samples","cpu_avg_pct","cpu_max_pct","ram_avg_pct","ram_max_pct","disk_busy_avg_pct","disk_busy_max_pct","io_wait_avg_pct","io_wait_max_pct");
        foreach(var group in samples.Where(r=>Phase(r)=="steady"&&r.N("aps")>0).GroupBy(r=>r.N("clients"))){
            var rows=group.ToList();
            string StatsFor(string key)=>F(StageMean(rows,key))+"\t"+F(rows.Select(r=>r.N(key)).Where(n=>n>=0&&n<=100).DefaultIfEmpty(double.NaN).Max());
            Line(F(group.Key),rows.Count.ToString(),StatsFor("cpu"),StatsFor("ramPct"),StatsFor("ioBusy"),StatsFor("cpuWait"));
        }
        Line("\n[Server and workload timeline] t_s since first sample. Per-window P95 excludes queue wait.");
        Line("t_s","phase","clients","actions_s","queries_s","p95_ms","cpu_pct","io_wait_pct","steal_pct","ram_pct","available_B","swap_used_B","disk_busy_pct","read_B_s","write_B_s","ops_s","rx_B_s","tx_B_s","load1","disk_free_B");
        var keys=new[]{"clients","aps","qps","latency","cpu","cpuWait","steal","ramPct","avail","swapUsed","ioBusy","rdRate","wrRate","opsRate","rxRate","txRate","load1","diskFree"};
        foreach(var r in samples)Line(F(r.N("time")-zero),Phase(r),Fields(r,keys));
        Line("\n[Host]","logical_cores","ram_B","swap_B","root_disk_B");
        Line("Configuration",Fields(samples.FirstOrDefault(),"cores","ram","swap","disk"));
        Line("\n[Monitored database, separate from test] Last available snapshot received UTC",Stamp("timestamp"));
        Line("pg_version_num","db_B","connections","active","waiting_locks","idle_in_transaction","cluster_connections","cluster_limit","deadlocks_cumulative");
        Line(Fields(db,"pgVersion","dbSize","clients","active","waiting","idleTx","clusterClients","limit","deadlocks"));
        Line("\n[Monitored DB queries] Cumulative pg_stat_statements, NOT test queries or proof of CPU usage. Up to 5000 by total execution time.");
        Line("Snapshot received UTC",Stamp("queryStamp"),"Reset age_s",F(db.N("qAge")),"Distinct",F(db.N("qcount")),"Total execution ms",F(db.N("execMs")));
        Line("query_id","operation_hint","calls","total_ms","avg_ms","max_ms","rows","temporary_bytes");
        var ops=" select insert update delete with copy vacuum analyze create alter drop begin commit rollback show set explain call merge truncate dbstats tablestats querystats ";
        foreach(var q in db.Rows("queries").OrderByDescending(r=>r.N("ms"))){
            string op=q.S("op");
            if(op.Length==0||op.Any(c=>c<'a'||c>'z')||!ops.Contains(" "+op+" "))op="unknown";
            string id=long.TryParse(q.S("id"),NumberStyles.Integer,CultureInfo.InvariantCulture,out var number)?number.ToString(CultureInfo.InvariantCulture):"NA";
            Line(id,op,Fields(q,"calls","ms","avg","peak","rows","spill"));
        }
        return output.ToString();
    }

    Border ReportActions(bool partial){
        return ExportActions(reportSource,"Drako-Monitor-"+benchOrigin.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-UTC.txt",partial);
    }
    Border ExportActions(Lazy<Task<string>> source,string name,bool partial,bool compact=false){
        var title=Heading(Tr("Bench.report"),"saved",14);
        Button copy=null,save=null;
        copy=Btn("",()=>Export(false),true);
        save=Btn("",()=>Export(true),true);
        void Label(Button b,bool ok=false,bool error=false){
            bool file=b==save;
            string caption=Tr(error?"Bench.exportError":ok?file?"Bench.saved":"Bench.copied":file?"Bench.save":"Bench.copy");
            b.ToolTip=caption;
            System.Windows.Automation.AutomationProperties.SetName(b,caption);
            if(!ok){
                if(compact&&!error){b.Content=Line(Symbol(file?"report-save":"report-copy",18,Teal),T("  "+caption,14,Teal,true));return;}
                b.Content=Symbol(error?"blocked":file?"report-save":"report-copy",22,error?Amber:Teal);
                return;
            }
            var tick=new System.Windows.Shapes.Path{Data=Geometry.Parse("M3 11 L9 17 L20 5"),
                Width=23,Height=23,Stroke=Paint(Teal),StrokeThickness=2.4,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
            b.Content=tick;
            bool animate=SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
            if(animate){
                tick.StrokeDashArray=new DoubleCollection{12,12};
                tick.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,
                    new DoubleAnimation(12,0,TimeSpan.FromMilliseconds(290)){EasingFunction=new SineEase{EasingMode=EasingMode.EaseOut}});
            }
            var fade=new DoubleAnimation(1,animate?0:1,TimeSpan.FromMilliseconds(170)){BeginTime=TimeSpan.FromMilliseconds(1250)};
            fade.Completed+=(s,e)=>{if(b.Content==tick)Label(b);};
            tick.BeginAnimation(OpacityProperty,fade);
        }
        foreach(var b in new[]{copy,save}){
            b.Height=40;b.Width=compact?double.NaN:54;b.Padding=compact?new Thickness(12,0,12,0):new Thickness(0);b.Margin=new Thickness(0);
            ToolTipService.SetInitialShowDelay(b,300);
            Label(b);
        }
        save.Margin=new Thickness(8,0,0,0);
        title.Margin=new Thickness(0,0,0,10);
        async void Export(bool file){
            copy.IsEnabled=save.IsEnabled=false;
            var target=file?save:copy;
            Label(target);
            try{

                string text=await source.Value;
                if(file){
                    var dialog=new SaveFileDialog{FileName=name,Filter="TXT (*.txt)|*.txt",DefaultExt=".txt",OverwritePrompt=true};
                    if(dialog.ShowDialog(this)!=true)return;
                    using(var stream=dialog.OpenFile())
                    using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))await writer.WriteAsync(text);
                }else Clipboard.SetText(text);
                Label(target,true);
            }catch(Exception){
                Label(target,error:true);
            }finally{copy.IsEnabled=save.IsEnabled=true;}
        }
        if(compact)return new Border{Child=Line(copy,save),HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,6,0,0)};
        return new Border{Child=Stack(title,Line(copy,save)),Width=144,Background=Paint(Bg),CornerRadius=new CornerRadius(10),
            Padding=new Thickness(14,10,14,10),
            HorizontalAlignment=HorizontalAlignment.Right,Margin=partial?new Thickness(0,8,0,0):new Thickness(10,0,0,0)};
    }
}
