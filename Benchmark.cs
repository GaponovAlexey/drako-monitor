using static Loc;
using static Stats;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    readonly List<Row> benchSteps=new List<Row>();
    readonly Border benchToolbar=new Border{Visibility=Visibility.Collapsed,Margin=new Thickness(15,0,15,0)};
    static readonly int[] burstSizes={100,500,1000,2000,3000,5000,10000};
    static readonly string[] mixes={"Bench.mixed","Read","Search","Write"};
    static readonly int[][] mixWeights={new[]{60,25,15},new[]{90,5,5},new[]{15,80,5},new[]{30,10,60}};
    int chosenSize=1000,chosenMix,runSize=1000,runMix;
    readonly List<Row> burstHistory=new List<Row>();
    static string BurstTitle(int n)=>Tr("Bench.burst")+"  ·  "+Num(n);
    static string MixText(int i){
        var w=mixWeights[i];
        return Tr("Bench.list")+" "+w[0]+" %    ·    "+Tr("Search")+" "+w[1]+" %    ·    "+Tr("Bench.edit")+" "+w[2]+" %";
    }
    Row burstResult;
    string benchState="";
    readonly List<Row> benchSamples=new List<Row>();
    readonly List<Action> benchCharts=new List<Action>();
    Action refreshBenchmark;
    bool graphPending;
    double benchPeakCpu=double.NaN,benchLastCpu=double.NaN;
    DateTime benchOrigin;
    bool benchBurst;
    int benchClients;
    bool BenchmarkActive=>benchState=="running"||benchState=="stopping";
    void ResetBenchmark(bool newRun=false){
        if(!newRun)burstHistory.Clear();
        benchPeakCpu=benchLastCpu=double.NaN;
        benchSteps.Clear();burstResult=null;benchState="";benchSamples.Clear();benchBurst=false;benchClients=0;
    }
    void BenchmarkEvent(Row stage){
        if(!BenchmarkActive)return;
        string state=stage.S("state");
        if(benchState=="stopping"&&(state=="sample"||state=="running"))return;
        if(state=="sample"){
            var prev=benchSamples.LastOrDefault();
            Calculate(stage,prev);
            if(prev==null)benchOrigin=DateTime.UtcNow;
            stage["timestamp"]=benchOrigin.AddSeconds(stage.N("time")-(prev==null?stage:benchSamples[0]).N("time"));
            var cpu=stage.N("cpu");
            if(!double.IsNaN(cpu)){
                benchLastCpu=cpu;
                if(double.IsNaN(benchPeakCpu)||cpu>benchPeakCpu)benchPeakCpu=cpu;
            }
            benchSamples.Add(stage);
        }else if(state=="stage"){
            if(stage.S("burst")=="True"){
                burstResult=stage;
                stage["mix"]=runMix;
                burstHistory.Insert(0,stage);
                if(burstHistory.Count>5)burstHistory.RemoveAt(5);
            }else benchSteps.Add(stage);
        }else if(state=="running"){
            benchClients=(int)stage.N("clients");
            benchBurst=stage.S("burst")=="True";
        }else benchState=state;
        if(page==9&&IsVisible)refreshBenchmark?.Invoke();
    }
    bool BenchReady=>feed.Live&&!feed.Stopping&&!fresh&&!demo&&archive==null&&d.S("dbState")=="ok"&&d.S("benchReady")=="True";
    string BenchStatus(){
        if(!feed.Live||feed.Stopping||fresh||demo||archive!=null)return Tr("Bench.online");
        if(!BenchReady)return Tr("Bench.missing");
        if(benchState=="running"&&benchClients>0)return Tr("Bench.running")+"   ·   "+
            (benchBurst?BurstTitle(runSize):Tr("Bench.clients")+"  "+benchClients+"   /   16");
        return benchState==""?"":Tr("Bench."+benchState);
    }
    double BenchGain()=>Pct(benchSteps[3].N("aps")-benchSteps[2].N("aps"),benchSteps[2].N("aps"));
    UIElement BenchSummary(int count,bool complete,Row best){
        var panel=Stack(Pair(Heading(Tr("Bench.summary"),"transactions"),
            T(count+" / 5    ·    "+Percent(count*20),14,Teal,true)));
        void Note(string message,string color=Muted){
            var label=WrapText(message,13,color);
            label.Margin=new Thickness(0,6,0,0);
            panel.Children.Add(label);
        }
        Note(Tr("Bench.scopeNote"));
        if(!complete){
            if(benchState!="")Note(benchState=="done"?Tr("Bench.failed"):BenchStatus(),BenchmarkActive?Teal:Amber);
            return Card(panel);
        }
        Note(string.Format(Tr("Bench.cleared"),Num(runSize),QueryTime(burstResult.N("p95")),QueryTime(burstResult.N("peak"))),Teal);
        Note(string.Format(Tr("Bench.steady"),Num(best.N("clients")),Num(best.N("aps")),QueryTime(best.N("p95"))),Ink);
        double gain=BenchGain();
        Note(Tr("Bench.compare")+"   "+(gain>0?"+":"")+Percent(gain)+"   ·   "+Tr(gain<10?"Bench.flat":"Bench.rising"));
        var busy=benchSamples.Where(x=>x.N("clients")==16&&x.N("aps")>0).ToList();
        double AverageOf(string key){
            var values=busy.Select(x=>x.N(key)).Where(n=>n>=0).ToList();
            return values.Count>=5?values.Average():double.NaN;
        }
        double cpu=AverageOf("cpu"),wait=AverageOf("cpuWait");
        double ram=benchSamples.Select(x=>x.N("ramPct")).Where(n=>n>=0).DefaultIfEmpty(double.NaN).Max();
        Note(Tr("Peak")+"   ·   "+Tr("CPU")+"  "+Percent(benchPeakCpu)+"     ·     "+Tr("Memory")+"  "+Percent(ram));
        if(cpu>=90)Note(string.Format(Tr("Bench.hot"),Percent(cpu)),Amber);
        if(wait>=10)Note(string.Format(Tr("Bench.io"),Percent(wait)),Amber);
        if(ram>=90)Note(Tr("Bench.ramHigh"),Amber);
        else if(ram>=0&&ram<75)Note(Tr("Bench.spare"));
        return Card(panel);
    }
    UIElement BenchmarkPanel(){
        var status=T("",14,Teal,true);
        var action=Btn(Tr("Bench.start"),()=>{
            if(!BenchReady||BenchmarkActive)return;
            ResetBenchmark(true);runSize=chosenSize;runMix=chosenMix;
            benchState="running";feed.RunBenchmark(runSize,mixWeights[runMix]);
            body.ScrollToTop();
            refreshBenchmark?.Invoke();
        },false,true);
        var stop=Btn(Tr("Cancel"),()=>{
            if(!BenchmarkActive||benchState=="stopping")return;
            benchState="stopping";feed.RunBenchmark();refreshBenchmark?.Invoke();
        });
        stop.Foreground=Paint(Amber);
        stop.MinWidth=125;
        var options=new List<Tuple<Button,Func<bool>>>();
        var mixInfo=T("",12,Muted);
        var queueInfo=T("",12,Muted);
        void Selected(){
            foreach(var pair in options){
                var btn=pair.Item1;
                bool chosen=pair.Item2();
                btn.Background=Paint(chosen?"#D9F4ED":Bg);
                btn.Foreground=Paint(chosen?Teal:Muted);
                btn.IsEnabled=!BenchmarkActive;
                System.Windows.Automation.AutomationProperties.SetItemStatus(btn,chosen?"✓":"");
            }
            mixInfo.Text=MixText(chosenMix);
            int workers=chosenSize%8==0?8:4;
            queueInfo.Text=Tr("Bench.clients")+"  "+workers+"   ×   "+Num(chosenSize/workers)+"   ·   "+Tr("Bench.queue");
            queueInfo.ToolTip=queueInfo.Text;
        }
        UIElement Choices(string heading,string[] names,Action<int> choose,Func<int,bool> picked,TextBlock info){
            var buttons=Columns(names.Length);
            for(int i=0;i<names.Length;i++){
                int idx=i;
                var btn=Btn(names[i],()=>{if(!BenchmarkActive){choose(idx);Selected();}},radius:6);
                btn.Padding=new Thickness(2,0,2,0);btn.Height=34;btn.FontSize=14;
                btn.ToolTip=names[i];buttons.Children.Add(btn);
                options.Add(Tuple.Create(btn,(Func<bool>)(()=>picked(idx))));
            }
            buttons.Margin=new Thickness(-2,6,-2,6);
            var section=Stack(T(Tr(heading),13,Ink,true),buttons,info);
            section.Margin=new Thickness(12,0,12,0);
            return section;
        }
        var controls=Columns(2,
            Choices("Bench.profile",mixes.Select(x=>Tr(x)).ToArray(),i=>chosenMix=i,i=>chosenMix==i,mixInfo),
            Choices("Bench.burst",burstSizes.Select(n=>Num(n)).ToArray(),i=>chosenSize=burstSizes[i],i=>chosenSize==burstSizes[i],queueInfo));
        var bar=Pair(status,Line(stop,action));
        bar.Margin=new Thickness(12,7,10,0);
        var top=Card(Stack(controls,bar));
        top.Padding=new Thickness(6,12,6,9);
        benchToolbar.Child=top;
        Selected();
        bool previousActive=BenchmarkActive;
        var speed=T("—",23,Teal,true);
        var latency=T("—",23,Violet,true);
        var load=T("—",23,Blue,true);
        var speedHint=T("",12,Muted);
        var latencyHint=T("",12,Muted);
        var loadHint=T("",12,Muted);
        var fill=new System.Windows.Media.ScaleTransform(0,1);
        var barFill=new Border{CornerRadius=new CornerRadius(3),Background=Paint(Blue),RenderTransform=fill};
        var cpuTrack=new Border{Height=6,Margin=new Thickness(0,5,0,0),Background=Paint("#EAF0F5"),
            CornerRadius=new CornerRadius(3),Child=barFill};
        var metrics=Columns(3,Card(Stack(Heading(Tr("Bench.aps"),"transactions",13),speed,speedHint)),
            Card(Stack(Heading("P95","transactions",13),latency,latencyHint)),
            Card(Stack(Heading(Tr("CPU"),"cpu",13),load,loadHint,cpuTrack)));
        var plots=ChartGrid(
            Plot(Tr("Bench.title"),"aps",Tr("Bench.aps"),Teal,n=>Num(n),"qps",Tr("Bench.qps"),Violet,samples:benchSamples),
            Plot("P95","latency",Tr("Time"),Amber,QueryTime,samples:benchSamples),
            Plot(Tr("CPU"),"cpu",Tr("Used"),Blue,Percent,"cpuWait",Tr("I/O wait"),Amber,100,benchSamples),
            Plot(Tr("Memory"),"ramPct",Tr("Used"),Violet,Percent,cap:100,samples:benchSamples),
            Plot(Tr("Disk I/O"),"rdRate",Tr("Read"),Blue,BytesRate,"wrRate",Tr("Write"),Amber,samples:benchSamples),
            Plot(Tr("Network"),"rxRate",Tr("In"),Teal,BytesRate,"txRate",Tr("Out"),Violet,samples:benchSamples));
        var summary=new Border();
        string summaryState=null;
        var tables=new Border();
        Row last=null;
        int completed=-1;
        refreshBenchmark=()=>{
            var row=benchSamples.LastOrDefault();
            bool live=BenchmarkActive;
            bool ended=previousActive&&!live;
            if(previousActive!=live){previousActive=live;Selected();}
            action.IsEnabled=BenchReady&&!live;
            stop.Content=Tr(benchState=="stopping"?"Bench.stopping":"Cancel");
            stop.IsEnabled=live&&benchState!="stopping";
            string text=BenchStatus();
            status.Text=text==""?Tr("Bench.preview"):text;
            if(benchState!=""&&!live)status.Text+="   ·   "+Tr(mixes[runMix])+"   ·   "+BurstTitle(runSize);
            bool complete=benchState=="done"&&benchSteps.Count==4&&burstResult.N("actions")==runSize;
            int stages=complete?5:Math.Min(4,benchSteps.Count);
            if(live)status.Text=Percent(stages*20)+"   ·   "+status.Text;
            status.ToolTip=status.Text;
            var best=benchSteps.OrderByDescending(x=>x.N("aps")).FirstOrDefault();
            var peak=benchPeakCpu;
            speed.Text=Num(live?row.N("aps"):best.N("aps"));
            latency.Text=QueryTime(live?row.N("latency"):best.N("p95"));
            double cpu=row==null?d.N("cpu"):live?benchLastCpu:peak;
            load.Text=Percent(cpu);
            double target=double.IsNaN(cpu)?0:Math.Min(1,Math.Max(0,cpu/100));
            barFill.Background=Paint(target>=.9?Amber:Blue);
            if(live&&SystemParameters.ClientAreaAnimation){
                fill.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,
                    new System.Windows.Media.Animation.DoubleAnimation(fill.ScaleX,target,TimeSpan.FromMilliseconds(75)));
            }else{
                fill.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,null);
                fill.ScaleX=target;
            }
            speedHint.Text=live?Tr("Bench."+benchState):Tr("Bench.best");
            latencyHint.Text=Tr("Bench.clients")+"  "+Num(live?row.N("clients"):best.N("clients"));
            loadHint.Text=live?Tr("Peak")+"   "+Percent(peak):row==null?Tr("Server"):Tr("Peak");
            if(last!=row||row==null||ended){
                last=row;
                if(!live||row==null){
                    foreach(var render in benchCharts)render();
                }else if(!graphPending){
                    graphPending=true;
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{
                        graphPending=false;
                        if(page==9&&BenchmarkActive&&IsVisible)foreach(var render in benchCharts)render();
                    }));
                }
            }
            int count=benchSteps.Count+(burstResult==null?0:1)+(benchState==""?10:0);
            if(count!=completed||summaryState!=status.Text){
                summaryState=status.Text;
                summary.Child=BenchSummary(stages,complete,best);
            }
            if(count!=completed){completed=count;tables.Child=BenchTables();}
        };
        refreshBenchmark();
        return Stack(metrics,plots,summary,tables);
    }
    UIElement BenchTables(){
        var rows=new[]{1,4,8,16}.Select(c=>{
            var step=benchSteps.FirstOrDefault(x=>x.N("clients")==c);
            return new[]{Num(c),Num(step.N("actions")),Num(step.N("aps")),Num(step.N("qps")),
                QueryTime(step.N("mean")),QueryTime(step.N("p95")),QueryTime(step.N("peak"))};
        });
        var burstRows=burstHistory.Select(r=>new[]{Tr(mixes[(int)r.N("mix")]),Num(r.N("actions")),Num(r.N("clients")),
            Num(r.N("aps")),QueryTime(r.N("mean")),QueryTime(r.N("p95")),QueryTime(r.N("peak"))});
        var explanation=Tr("Bench.help");
        if(benchSteps.Count==4){
            double growth=BenchGain();
            explanation+="   "+Tr("Bench.compare")+"   "+(growth>0?"+":"")+Percent(growth);
        }
        return Stack(Table(Tr("Bench.results")+(benchState==""?"":"   ·   "+Tr(mixes[runMix])),explanation,
            new[]{"Bench.clients","Bench.actions","Bench.aps","Bench.qps","Mean time","P95","Peak time"},
            new[]{1.1,1.1,1.2,1.25,1.1,1.1,1.1},rows),
            Table(Tr("Bench.history"),Tr("Bench.queue"),
                new[]{"Bench.profile","Bench.actions","Bench.clients","Bench.aps","Mean time","P95","Bench.last"},
                new[]{1.5,1.0,1.0,1.25,1.2,1.2,1.35},burstRows));
    }
}
