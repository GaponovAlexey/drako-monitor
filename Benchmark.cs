using static Loc;
using static Stats;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    readonly List<Row> benchSteps=new List<Row>();
    readonly Border benchToolbar=new Border{Visibility=Visibility.Collapsed,Margin=new Thickness(15,0,15,0)};
    static readonly int[] burstSizes={100,500,1000,2000,3000,5000,10000};
    static readonly string[] mixes={"Bench.mixed","Read","Search","Write"};
    static readonly int[][] mixWeights={new[]{60,25,15},new[]{90,5,5},new[]{15,80,5},new[]{30,10,60}};
    int chosenSeconds=12,runSeconds=12;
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
    static readonly string[] dialKeys={"cpu","ramPct","ioBusy"};
    readonly double[] dialPeaks={double.NaN,double.NaN,double.NaN};
    DateTime benchOrigin;
    bool benchBurst;
    int benchClients;
    bool BenchmarkActive=>benchState=="running"||benchState=="stopping";
    void ResetBenchmark(bool newRun=false){
        if(!newRun)burstHistory.Clear();
        for(int i=0;i<dialPeaks.Length;i++)dialPeaks[i]=double.NaN;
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
            for(int i=0;i<dialKeys.Length;i++){
                double n=stage.N(dialKeys[i]);
                if(n>=0&&n<=100&&!(dialPeaks[i]>=n))dialPeaks[i]=n;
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
    // Only compare measurements from the same sustained stage.
    static double StageMean(List<Row> samples,string key){
        var values=samples.Select(x=>x.N(key)).Where(n=>n>=0&&n<=100).ToList();
        return values.Count>=5?values.Average():double.NaN;
    }
    List<Row> HighStage()=>benchSamples.Where(x=>x.N("clients")==16&&x.N("aps")>0).ToList();
    sealed class LoadDial : Grid {
        readonly Canvas face=new Canvas{Width=136,Height=92};
        readonly System.Windows.Shapes.Path fill=new System.Windows.Shapes.Path();
        readonly System.Windows.Shapes.Line marker=new System.Windows.Shapes.Line{Stroke=Paint(Ink),StrokeThickness=3,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};
        readonly TextBlock value=T("",19,Ink,true),peak=T("",12,Muted),available=T("",12,Ink,true);
        readonly string spare;
        static Point At(double pct,double radius){
            double angle=Math.PI*(1.12-1.24*pct/100);
            return new Point(68+radius*Math.Cos(angle),66-radius*Math.Sin(angle));
        }
        static Geometry Arc(double pct){
            if(!(pct>0))return Geometry.Empty;
            var path=new StreamGeometry();
            using(var g=path.Open()){
                g.BeginFigure(At(0,56),false,false);
                g.ArcTo(At(pct,56),new Size(56,56),0,pct>100/1.24,SweepDirection.Clockwise,true,false);
            }
            path.Freeze();
            return path;
        }
        public LoadDial(string label,string icon,string free){
            spare=Tr(free);
            Margin=new Thickness(5,6,5,6);
            ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(.93,GridUnitType.Star),MaxWidth=144});
            ColumnDefinitions.Add(new ColumnDefinition{MinWidth=136});
            var track=new System.Windows.Shapes.Path{Data=Arc(100),Stroke=Paint("#EAF0F5")};
            foreach(var arc in new[]{track,fill}){
                arc.StrokeThickness=9;arc.StrokeStartLineCap=arc.StrokeEndLineCap=PenLineCap.Round;
                face.Children.Add(arc);
            }
            for(int i=0;i<=20;i++){
                var a=At(i*5,47);var b=At(i*5,i%5==0?40:44);
                face.Children.Add(new System.Windows.Shapes.Line{X1=a.X,Y1=a.Y,X2=b.X,Y2=b.Y,
                    Stroke=Paint(Muted),Opacity=i%5==0?.8:.45,StrokeThickness=i%5==0?1.8:1});
            }
            face.Children.Add(marker);
            value.Width=106;value.TextAlignment=TextAlignment.Center;
            Canvas.SetLeft(value,15);Canvas.SetTop(value,46);face.Children.Add(value);
            Children.Add(new Viewbox{Child=face,StretchDirection=StretchDirection.DownOnly,Height=92});
            var info=Stack(Heading(label,icon,13),peak,available);
            available.Margin=new Thickness(0,3,0,0);
            info.VerticalAlignment=VerticalAlignment.Center;info.Margin=new Thickness(6,0,0,0);
            Grid.SetColumn(info,1);Children.Add(info);
        }
        public void ShowReading(double n,double max){
            if(!(n>=0&&n<=100))n=double.NaN;
            string text=Percent(n);
            if(value.Text!=text){
                value.Text=text;
                fill.Data=Arc(n);
                fill.Stroke=value.Foreground=Paint(n>=90?Amber:n>=75?Blue:Teal);
                available.Text=spare+"  "+Percent(100-n);
                available.ToolTip=available.Text;
            }
            peak.Text=Tr("Peak time")+"  "+Percent(max);
            marker.Visibility=max>=0?Visibility.Visible:Visibility.Hidden;
            if(max>=0){
                var a=At(max,49);var b=At(max,63);
                marker.X1=a.X;marker.Y1=a.Y;marker.X2=b.X;marker.Y2=b.Y;
            }
        }
    }
    static UIElement ResourceDial(string label,string icon,double mean,double peak,string spare){
        var dial=new LoadDial(label,icon,spare);
        dial.ShowReading(mean,peak);
        return new Border{Child=dial,Background=Paint(Bg),CornerRadius=new CornerRadius(10),Margin=new Thickness(4,0,4,0)};
    }
    UIElement BenchSummary(int count,bool complete){
        var steps=Columns(5);
        for(int i=0;i<5;i++)steps.Children.Add(new Border{
            Height=5,Width=18,Margin=new Thickness(2,0,2,0),CornerRadius=new CornerRadius(2),
            Background=Paint(i<count?Teal:"#EAF0F5")});
        var progress=Line(steps,T("   "+count+" / 5    "+Percent(count*20),13,complete?Teal:Muted,true));
        progress.VerticalAlignment=VerticalAlignment.Center;
        var title=complete?string.Format(Tr("Bench.cleared"),Num(runSize),QueryTime(burstResult.N("peak"))):Tr("Bench.summary");
        var heading=Heading(title,"transactions",17);
        heading.Margin=new Thickness(0,0,14,0);
        var panel=Stack(Pair(heading,progress));
        var context=WrapText(complete?string.Format(Tr("Bench.queued95"),QueryTime(burstResult.N("p95")))+"   ·   "+Tr("Bench.queue"):benchState==""?Tr("Bench.scopeNote"):
            benchState=="done"?Tr("Bench.failed"):BenchStatus());
        context.Margin=new Thickness(0,6,0,0);
        panel.Children.Add(context);
        if(!complete)return Card(panel);
        double gain=BenchGain();
        var busy=HighStage();
        double PeakOf(string key)=>busy.Select(x=>x.N(key)).Where(n=>n>=0&&n<=100).DefaultIfEmpty(double.NaN).Max();
        double cpu=StageMean(busy,"cpu"),wait=StageMean(busy,"cpuWait"),ram=PeakOf("ramPct");
        var resourceTitle=WrapText(Tr("Bench.stageLoad"),13,Ink,true);
        resourceTitle.Margin=new Thickness(0,14,0,9);
        panel.Children.Add(resourceTitle);
        var meters=Columns(3,
            ResourceDial(Tr("CPU"),"cpu",cpu,PeakOf("cpu"),"Bench.idle"),
            ResourceDial(Tr("Memory"),"ram",StageMean(busy,"ramPct"),ram,"Available"),
            ResourceDial(Tr("Bench.diskTime"),"disk",StageMean(busy,"ioBusy"),PeakOf("ioBusy"),"Bench.idle"));
        meters.Margin=new Thickness(-4,0,-4,13);
        panel.Children.Add(meters);
        var change=WrapText(Tr("Bench.compare")+"    "+(gain>0?"+":"")+Percent(gain),13,Ink,true);
        panel.Children.Add(change);
        void Insight(string icon,string message,bool caution){
            var mark=Symbol(icon,18,caution?Amber:Teal);
            mark.VerticalAlignment=VerticalAlignment.Top;
            mark.Margin=new Thickness(0,2,9,0);
            var note=WrapText(message,14,Ink);
            note.LineHeight=23;
            var line=new Grid{Margin=new Thickness(0,6,0,0)};
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            line.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(note,1);
            line.Children.Add(mark);line.Children.Add(note);
            panel.Children.Add(line);
        }
        if(cpu>=90)Insight("cpu",string.Format(Tr("Bench.hot"),Percent(cpu)),true);
        if(wait>=10)Insight("disk",string.Format(Tr("Bench.io"),Percent(wait)),true);
        if(ram>=90)Insight("ram",Tr("Bench.ramHigh"),true);
        if(!(cpu>=90||wait>=10||ram>=90))Insight("transactions",Tr(gain<10?"Bench.flat":"Bench.rising"),false);
        return Card(panel);
    }
    UIElement BenchmarkPanel(){
        var status=T("",14,Teal,true);
        var action=Btn(Tr("Bench.start"),()=>{
            if(!BenchReady||BenchmarkActive)return;
            ResetBenchmark(true);runSize=chosenSize;runMix=chosenMix;
            runSeconds=chosenSeconds;
            benchState="running";feed.RunBenchmark(runSize,mixWeights[runMix],runSeconds);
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
        var times=Line(T(Tr("Bench.duration")+"  ",12,Muted,true));
        times.Margin=new Thickness(8,0,10,0);
        times.VerticalAlignment=VerticalAlignment.Center;
        foreach(int seconds in new[]{12,20,40,60,120}){
            var choice=Btn(Duration(seconds),()=>{if(!BenchmarkActive){chosenSeconds=seconds;Selected();if(benchState=="")refreshBenchmark?.Invoke();}},radius:6);
            choice.Padding=new Thickness(7,0,7,0);choice.Height=34;choice.FontSize=14;
            choice.ToolTip=string.Format(Tr("Bench.durationHelp"),Duration(seconds/4));
            times.Children.Add(choice);
            options.Add(Tuple.Create(choice,(Func<bool>)(()=>chosenSeconds==seconds)));
        }
        var bar=Pair(status,Line(times,stop,action));
        bar.Margin=new Thickness(12,7,10,0);
        var top=Card(Stack(controls,bar));
        top.Padding=new Thickness(6,12,6,9);
        benchToolbar.Child=top;
        Selected();
        bool previousActive=BenchmarkActive;
        var speed=T("—",18,Teal,true);
        var latency=T("—",18,Violet,true);
        var perf=Card(Stack(T(Tr("Bench.aps"),12,Muted,true),speed,T("P95",12,Muted,true),latency));
        perf.Padding=new Thickness(12,8,10,8);
        var gauges=new[]{new LoadDial(Tr("CPU"),"cpu","Bench.idle"),new LoadDial(Tr("Memory"),"ram","Available"),
            new LoadDial(Tr("Bench.diskTime"),"disk","Bench.idle")};
        var meters=Columns(3);
        foreach(var gauge in gauges){
            var card=Card(gauge);card.Padding=new Thickness(3,0,3,0);meters.Children.Add(card);
        }
        var metrics=new Grid();
        metrics.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(160)});
        metrics.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(meters,1);metrics.Children.Add(perf);metrics.Children.Add(meters);
        var plots=ChartGrid(
            Plot(Tr("Bench.title"),"aps",Tr("Bench.aps"),Teal,n=>Num(n),"qps",Tr("Bench.qps"),Violet,samples:benchSamples),
            Plot(Tr("Bench.execution"),"latency",Tr("Bench.within"),Amber,QueryTime,samples:benchSamples),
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
            if(benchState!=""&&!live)status.Text+="   ·   "+Tr(mixes[runMix])+"   ·   "+Duration(runSeconds)+"   ·   "+BurstTitle(runSize);
            bool complete=benchState=="done"&&benchSteps.Count==4&&burstResult.N("actions")==runSize;
            int stages=complete?5:Math.Min(4,benchSteps.Count);
            if(live)status.Text=Percent(stages*20)+"   ·   "+status.Text;
            status.ToolTip=status.Text;
            var best=benchSteps.OrderByDescending(x=>x.N("aps")).FirstOrDefault();
            speed.Text=Num(live?row.N("aps"):best.N("aps"));
            latency.Text=QueryTime(live?row.N("latency"):best.N("p95"));
            perf.ToolTip=live?Tr("Bench.running"):Tr("Bench.best")+"   ·   "+Tr("Bench.clients")+"  "+Num(best.N("clients"));
            for(int i=0;i<gauges.Length;i++){
                var current=(live?row:d).N(dialKeys[i]);
                gauges[i].ShowReading(current,dialPeaks[i]);
            }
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
            int count=benchSteps.Count+(burstResult==null?0:1)+(benchState==""?chosenSeconds:0);
            if(count!=completed||summaryState!=status.Text){
                summaryState=status.Text;
                summary.Child=BenchSummary(stages,complete);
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
        var explanation=string.Format(Tr("Bench.durationHelp"),Duration((benchState==""?chosenSeconds:runSeconds)/4))+"  "+Tr("Bench.help");
        return Stack(Table(Tr("Bench.results")+(benchState==""?"":"   ·   "+Tr(mixes[runMix])),explanation,
            new[]{"Bench.clients","Bench.actions","Bench.aps","Bench.qps","Mean time","P95","Peak time"},
            new[]{1.1,1.1,1.2,1.25,1.1,1.1,1.1},rows),
            Table(Tr("Bench.history"),Tr("Bench.queue"),
                new[]{"Bench.profile","Bench.actions","Bench.clients","Bench.aps","Mean time","P95","Bench.last"},
                new[]{1.5,1.0,1.0,1.25,1.2,1.2,1.35},burstRows));
    }
}
