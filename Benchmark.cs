using static Loc;
using static Stats;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    readonly List<Row> benchSteps=new List<Row>();
    readonly Border benchToolbar=new Border{Visibility=Visibility.Collapsed,Margin=new Thickness(15,0,15,0)};
    static readonly int[] burstSizes=MonitorMcp.Sizes;
    static readonly string[] mixes={"Bench.real","Bench.mixed","Read","Search","Write"};
    static readonly int[][] mixWeights={null,new[]{60,25,15},new[]{90,5,5},new[]{15,80,5},new[]{30,10,60}};
    // The first scenario replays the monitored application's own statements on a temporary copy of its data.
    static bool Realistic(int mix)=>mix==0;
    Row benchPlan;
    string prepStep="",benchReason="";
    double prepPercent;
    int chosenSeconds=20,runSeconds=20;
    int chosenSize=1000,chosenMix,runSize=1000,runMix;
    static string BenchmarkOptionsPath=>Path.Combine(Profile.Root,"benchmark-options.txt");
    void LoadBenchmarkOptions(){
        if(demo||!File.Exists(BenchmarkOptionsPath))return;
        try{
            var fields=File.ReadAllText(BenchmarkOptionsPath).Split(',');
            if(fields.Length!=3&&fields.Length!=4)return;
            // Files with three fields predate the realistic scenario. It becomes the default for them too.
            int mix=Array.IndexOf(MonitorMcp.Profiles,fields[0]);
            if(mix>=0&&fields.Length==4)chosenMix=mix;
            if(int.TryParse(fields[1],out int size)&&burstSizes.Contains(size))chosenSize=size;
            if(int.TryParse(fields[2],out int seconds)&&testDurations.Contains(seconds))chosenSeconds=seconds;
        }catch(IOException){Note(Tr("Bench.optionsError"));}
         catch(UnauthorizedAccessException){Note(Tr("Bench.optionsError"));}
    }
    // Only manual choices are preferences. Agent runs and archived results have separate settings.
    void SaveBenchmarkOptions(){
        if(demo)return;
        try{
            Directory.CreateDirectory(Profile.Root);
            string path=BenchmarkOptionsPath,temp=path+".new";
            File.WriteAllText(temp,MonitorMcp.Profiles[chosenMix]+","+chosenSize+","+chosenSeconds+",2");
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }catch(IOException){Note(Tr("Bench.optionsError"));}
         catch(UnauthorizedAccessException){Note(Tr("Bench.optionsError"));}
    }
    readonly List<Row> burstHistory=new List<Row>();
    static string BurstTitle(int n)=>Tr("Bench.burst")+"  ·  "+Num(n);
    static string MixText(int i){
        if(Realistic(i))return Tr("Bench.realInfo");
        var w=mixWeights[i];
        return Tr("Bench.list")+" "+w[0]+" %    ·    "+Tr("Search")+" "+w[1]+" %    ·    "+Tr("Bench.edit")+" "+w[2]+" %";
    }
    static string Times(double n)=>double.IsNaN(n)?"—":"×"+Num(n,"",n<10?"0.#":"N0");
    // Realistic steps are named by load. Synthetic steps are named by connections.
    static string StageName(Row stage,int mix)=>!Realistic(mix)?Num(stage.N("clients")):stage.N("clients")==16?Times(stage.N("factor")):Times(stage.N("target"));
    Row burstResult;
    string benchState="";
    readonly List<Row> loadSamples=new List<Row>();
    readonly List<Row> benchSamples=new List<Row>();
    readonly List<Action> benchCharts=new List<Action>();
    Action refreshBenchmark;
    bool graphPending;
    static readonly string[] dialKeys={"cpu","ramPct","ioBusy"};
    readonly double[] dialPeaks={double.NaN,double.NaN,double.NaN};
    DateTime benchOrigin;
    bool benchBurst;
    int benchClients;
    double benchFactor;
    bool BenchmarkActive=>benchState=="running"||benchState=="stopping";
    void ResetBenchmark(bool newRun=false){
        if(!newRun)burstHistory.Clear();
        benchPlan=null;prepStep=benchReason="";prepPercent=0;
        reportSource=null;benchOrigin=default;agentRun=false;runId="";
        livePose=pendingPose=Pose.Notes;poseSince=0;
        for(int i=0;i<dialPeaks.Length;i++)dialPeaks[i]=double.NaN;
        benchSteps.Clear();burstResult=null;benchState="";benchSamples.Clear();loadSamples.Clear();benchBurst=false;benchClients=0;
    }
    void BenchmarkEvent(Row stage){
        if(!BenchmarkActive)return;
        string state=stage.S("state");
        if(benchState=="stopping"&&new[]{"sample","running","prepare","plan"}.Contains(state))return;
        if(state=="sample"){
            var prev=benchSamples.LastOrDefault();
            Calculate(stage,prev);
            // Smooth scheduler ticks over ~0.5 s within the current stage only.
            int i0=benchSamples.Count;
            while(i0>0 && benchSamples[i0-1].N("clients")==stage.N("clients") &&
                benchSamples[i0-1].S("burst")==stage.S("burst")){
                i0--;
                if(stage.N("time")-benchSamples[i0].N("time")>=0.48)break;
            }
            if(i0<benchSamples.Count){
                var start=benchSamples[i0];
                double ticks=stage.N("ticks")-start.N("ticks");
                stage["cpu"]=Pct(ticks-stage.N("rest")+start.N("rest"),ticks);
                stage["cpuWait"]=Pct(stage.N("iow")-start.N("iow"),ticks);
            }
            if(prev==null)benchOrigin=DateTime.UtcNow;
            stage["timestamp"]=benchOrigin.AddSeconds(stage.N("time")-(prev==null?stage:benchSamples[0]).N("time"));
            if(stage.N("clients")>0&&stage.S("burst")!="True"){
                loadSamples.Add(stage);
                ObserveLoad(stage);
                for(int i=0;i<dialKeys.Length;i++){
                    double n=stage.N(dialKeys[i]);
                    if(n>=0&&n<=100&&!(dialPeaks[i]>=n))dialPeaks[i]=n;
                }
            }
            RecordTestHost(stage);
            benchSamples.Add(stage);
        }else if(state=="stage"){
            if(stage.S("burst")=="True"){
                burstResult=stage;
                stage["mix"]=runMix;
                burstHistory.Insert(0,stage);
                if(burstHistory.Count>5)burstHistory.RemoveAt(5);
            }else benchSteps.Add(stage);
        }else if(state=="prepare"){
            prepStep=stage.S("step");prepPercent=stage.N("percent");
        }else if(state=="plan"){
            benchPlan=stage;
        }else if(state=="running"){
            prepStep="";benchFactor=stage.N("factor");
            benchClients=(int)stage.N("clients");
            benchBurst=stage.S("burst")=="True";
        }else{
            benchState=state;benchReason=stage.S("reason");prepStep="";
            // A refused or cancelled preparation has measured nothing yet.
            if(benchSteps.Count>0||benchSamples.Count>0&&!Realistic(runMix)){CaptureReport();if(!demo&&!Profile.FirstRun&&mcpProfile!=""&&mcpProfile==GrantName()&&runId!="")RememberReport();}
        }
        if(page==9&&IsVisible)refreshBenchmark?.Invoke();
    }
    bool BenchReady=>!packageBusy&&!feed.Comparing&&feed.Live&&!feed.Stopping&&!fresh&&!demo&&archive==null&&d.S("dbState")=="ok"&&d.S("benchReady")=="True";
    string BenchStatus(){
        if(!feed.Live||feed.Stopping||fresh||demo||archive!=null)return Tr("Bench.online");
        if(packageBusy)return Tr("System update")+"…";
        if(feed.Comparing)return Tr("Period.compare")+"…";
        if(d.S("dbState")!="ok")return Tr("PostgreSQL unavailable. Check psql, the database name and read permissions.");
        if(d.S("benchReason")=="root")return Tr("Bench.root");
        if(d.S("missingTools")!="")return Tr("Bench.tools")+"  "+d.S("missingTools");
        if(!BenchReady)return Tr("Bench.online");
        if(benchState=="running"&&prepStep!="")return Tr("Bench.step."+prepStep)+(prepPercent>0?"   "+Percent(prepPercent):"…");
        if(benchState=="running"&&benchClients>0)return Tr("Bench.running")+"   ·   "+
            (benchBurst?BurstTitle(runSize):Realistic(runMix)?benchFactor>0?string.Format(Tr("Bench.realNow"),Times(benchFactor)):Tr("Bench.realFull"):
            Tr("Bench.clients")+"  "+benchClients+"   /   16");
        if(benchState=="failed"&&benchReason!="")return Tr("Bench.why."+benchReason);
        return benchState==""?"":Tr("Bench."+benchState);
    }
    double BenchGain()=>Pct(benchSteps[3].N("aps")-benchSteps[2].N("aps"),benchSteps[2].N("aps"));
    // Only compare measurements from the same sustained stage.
    static double StageMean(List<Row> samples,string key){
        var values=samples.Select(x=>x.N(key)).Where(n=>n>=0&&n<=100).ToList();
        return values.Count>=5?values.Average():double.NaN;
    }
    List<Row> HighStage()=>loadSamples.Where(x=>x.N("clients")==16&&x.N("aps")>0).ToList();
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
    enum Pose { Ready, Notes, Inspect, Hot, Cheer }
    static BitmapSource LoadMascot(string file,int width){
        using var stream=typeof(MonitorWindow).Assembly.GetManifestResourceStream(file);
        var source=new BitmapImage();
        source.BeginInit();source.CacheOption=BitmapCacheOption.OnLoad;
        source.StreamSource=stream;source.DecodePixelWidth=width;source.EndInit();
        source.Freeze();
        return source;
    }
    static readonly Lazy<BitmapSource[]> poses=new Lazy<BitmapSource[]>(()=>{
        var sheet=LoadMascot("biskvit-poses.png",640);
        int w=sheet.PixelWidth/2,h=sheet.PixelHeight/2;
        var frames=new BitmapSource[5];
        frames[0]=LoadMascot("biskvit.png",320);
        for(int i=0;i<4;i++){
            var frame=new CroppedBitmap(sheet,new Int32Rect(i%2*w,i/2*h,w,h));
            frame.Freeze();frames[i+1]=frame;
        }
        return frames;
    });
    Pose livePose=Pose.Notes,pendingPose=Pose.Notes;
    double poseSince;
    void ObserveLoad(Row sample){
        double cpu=sample.N("cpu"),ram=sample.N("ramPct"),wait=sample.N("cpuWait"),disk=sample.N("ioBusy");
        var next=cpu>=90||ram>=90||wait>=10||disk>=90?Pose.Hot:
            cpu>=65||ram>=75||wait>=5||disk>=65?Pose.Inspect:Pose.Notes;
        double time=sample.N("time");
        if(next!=pendingPose){pendingPose=next;poseSince=time;}
        else if(time-poseSince>=.8)livePose=next;
    }
    // Render-only animation keeps text layout and input targets stationary.
    static void BenchMotion(FrameworkElement owner,Action<bool> animate){
        void Update()=>animate(owner.IsVisible&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast);
        owner.IsVisibleChanged+=(s,e)=>Update();
        owner.Unloaded+=(s,e)=>animate(false);
    }
    static DoubleAnimation Breathe(double from,double to,int ms,int delay=0)=>new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(ms)){
        AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,BeginTime=TimeSpan.FromMilliseconds(delay),
        EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}
    };
    static FrameworkElement Biskvit(Pose pose,out Action<Pose> change,string accent=null){
        var art=new Canvas{Width=172,Height=146,IsHitTestVisible=false};
        var tint=accent!=null&&Paint(accent) is SolidColorBrush brush?brush.Color:Color.FromRgb(51,207,184);
        var glow=new System.Windows.Shapes.Ellipse{Width=168,Height=144,Opacity=.18,
            Fill=new RadialGradientBrush(tint,Color.FromArgb(0,tint.R,tint.G,tint.B))};
        art.Children.Add(glow);
        var orbit=new System.Windows.Shapes.Path{Data=Geometry.Parse("M12 81 A74 61 0 0 1 110 14 M144 35 A74 61 0 0 1 153 96 M132 120 A74 61 0 0 1 29 113"),
            Stroke=Paint(accent??Teal),StrokeThickness=1.4,Opacity=.35,StrokeDashArray=new DoubleCollection{3,6}};
        art.Children.Add(orbit);
        var floatY=new TranslateTransform();
        var dragon=new Image{Source=poses.Value[(int)pose],Width=136,Height=136,RenderTransform=floatY};
        RenderOptions.SetBitmapScalingMode(dragon,BitmapScalingMode.HighQuality);
        Canvas.SetLeft(dragon,15);Canvas.SetTop(dragon,5);art.Children.Add(dragon);
        var previous=new Image{Width=136,Height=136,RenderTransform=floatY,Opacity=0};
        RenderOptions.SetBitmapScalingMode(previous,BitmapScalingMode.HighQuality);
        Canvas.SetLeft(previous,15);Canvas.SetTop(previous,5);art.Children.Add(previous);
        change=next=>{
            if(next==pose)return;
            pose=next;
            previous.Source=dragon.Source;dragon.Source=poses.Value[(int)pose];
            bool fade=art.IsVisible&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
            var duration=TimeSpan.FromMilliseconds(240);
            previous.BeginAnimation(OpacityProperty,fade?new DoubleAnimation(1,0,duration):null);
            dragon.BeginAnimation(OpacityProperty,fade?new DoubleAnimation(0,1,duration):null);
        };
        BenchMotion(art,on=>{
            floatY.BeginAnimation(TranslateTransform.YProperty,on?Breathe(1.5,-2.5,2100):null);
            glow.BeginAnimation(OpacityProperty,on?Breathe(.14,.28,2050):null);
            orbit.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,on?
                new DoubleAnimation(0,-9,TimeSpan.FromSeconds(3)){RepeatBehavior=RepeatBehavior.Forever}:null);
        });
        void Star(int x,int y,int size,string color,int delay){
            var scale=new ScaleTransform();
            var spark=new System.Windows.Shapes.Path{Data=Geometry.Parse("M8 0 Q9 7 16 8 Q9 9 8 16 Q7 9 0 8 Q7 7 8 0Z"),
                Stretch=Stretch.Fill,Width=size,Height=size,Fill=Paint(color),RenderTransformOrigin=new Point(.5,.5),RenderTransform=scale};
            Canvas.SetLeft(spark,x);Canvas.SetTop(spark,y);art.Children.Add(spark);
            BenchMotion(spark,on=>{
                var pulse=on?Breathe(.65,1.1,1100,delay):null;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,pulse);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,pulse);
                spark.BeginAnimation(OpacityProperty,on?Breathe(.32,1,1100,delay):null);
            });
        }
        if(accent!=null){
            // Vector accents stay sharp at every display scale.
            string mark=pose==Pose.Cheer?"M0 9 L6 15 L19 1":
                pose==Pose.Notes?"M0 10 L5 10 9 2 13 16 17 10 22 10":
                pose==Pose.Inspect?"M3 6 C3 -1 16 -1 16 6 Q16 10 10 12 L10 13 M10 18 L10 18.5":
                "M5 0 L5 12 M5 18 L5 18.5 M15 0 L15 12 M15 18 L15 18.5";
            var sign=new System.Windows.Shapes.Path{Data=Geometry.Parse(mark),Stroke=Paint(accent),
                StrokeThickness=3.8,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round};
            Canvas.SetLeft(sign,141);Canvas.SetTop(sign,22);art.Children.Add(sign);
            Star(12,32,13,accent,0);Star(150,99,9,accent,650);
            return art;
        }
        Star(20,18,14,Amber,0);Star(5,52,8,Teal,540);Star(141,22,9,Teal,760);
        Star(148,59,16,Amber,310);Star(21,105,10,Teal,870);Star(136,123,7,Amber,440);
        return art;
    }
    UIElement StageBars(){
        double max=benchSteps.Max(r=>r.N("aps"));
        var bars=Line();bars.VerticalAlignment=VerticalAlignment.Center;
        bars.Margin=new Thickness(12,0,0,0);
        for(int i=0;i<benchSteps.Count;i++){
            var r=benchSteps[i];double rate=r.N("aps");
            var rise=new ScaleTransform();
            var bar=new Border{Width=11,Height=max>0?Math.Max(2,32*rate/max):2,CornerRadius=new CornerRadius(3),
                Background=Paint(rate==max?Teal:Blue),Opacity=rate==max?1:.65,
                VerticalAlignment=VerticalAlignment.Bottom,RenderTransformOrigin=new Point(.5,1),RenderTransform=rise};
            var slot=new Grid{Height=34,Children={bar}};
            bool real=Realistic(runMix);
            var label=T(StageName(r,runMix),12,Muted);label.TextAlignment=TextAlignment.Center;
            var cell=Stack(slot,label);cell.Width=real?50:25;
            cell.ToolTip=(real?Tr("Bench.load"):Tr("Bench.clients"))+"  "+StageName(r,runMix)+"   ·   "+Tr("Bench.aps")+"  "+Num(rate);
            bars.Children.Add(cell);
            int delay=i*80;
            BenchMotion(bar,on=>rise.BeginAnimation(ScaleTransform.ScaleYProperty,on?
                new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(480)){BeginTime=TimeSpan.FromMilliseconds(delay),
                    EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop}:null));
        }
        return bars;
    }
    IEnumerable<(string text,Action open,string label)> BenchmarkAdvice(){
        var busy=HighStage();
        double PeakOf(string key)=>busy.Select(x=>x.N(key)).Where(n=>n>=0&&n<=100).DefaultIfEmpty(double.NaN).Max();
        double cpu=StageMean(busy,"cpu"),wait=StageMean(busy,"cpuWait"),ram=PeakOf("ramPct");
        if(Realistic(runMix)){
            foreach(var stage in new[]{benchSteps[0],benchSteps[2]}){
                double id=stage.N("clients");
                yield return (string.Format(Tr("Bench.realStage"),Times(stage.N("target")),
                    Percent(StageMean(loadSamples.Where(x=>x.N("clients")==id).ToList(),"cpu")),QueryTime(stage.N("p95"))),null,null);
            }
            double errors=benchSteps.Concat(new[]{burstResult}).Sum(s=>s.N("errors"));
            if(errors>0)yield return (string.Format(Tr("Bench.realErrors"),Num(errors)),null,null);
            if(wait>=10)yield return (string.Format(Tr("Bench.realIo"),Percent(wait)),()=>OpenBenchQueries(true),Tr("Queries")+" · "+Tr("Temporary writes"));
            if(ram>=90)yield return (Tr("Bench.ramHigh"),()=>SelectPage(1),Tr("Server")+" · "+Tr("Memory"));
            yield return (string.Format(Tr("Bench.realScope"),Percent(benchPlan.N("coverage")),Num(benchPlan.N("statements")),Duration(benchPlan.N("days")*86400)),null,null);
            yield break;
        }
        if(cpu>=90)yield return (string.Format(Tr("Bench.hot"),Percent(cpu)),null,null);
        if(wait>=10)yield return (string.Format(Tr("Bench.io"),Percent(wait)),()=>OpenBenchQueries(true),Tr("Queries")+" · "+Tr("Temporary writes"));
        if(ram>=90)yield return (Tr("Bench.ramHigh"),()=>SelectPage(1),Tr("Server")+" · "+Tr("Memory"));
        if(!(cpu>=90||wait>=10||ram>=90))yield return (Tr(BenchGain()<10?"Bench.flat":"Bench.rising"),null,null);
    }
    UIElement BenchSummary(int count,bool complete,TextBlock clock){
        var steps=Columns(5);
        for(int i=0;i<5;i++){
            bool current=BenchmarkActive&&i==count;
            var step=new Border{Height=6,Width=18,Margin=new Thickness(2,0,2,0),CornerRadius=new CornerRadius(3),
                Background=Paint(i<count?Teal:current?Amber:"#EAF0F5")};
            if(current)BenchMotion(step,on=>step.BeginAnimation(OpacityProperty,on?Breathe(.35,1,620):null));
            steps.Children.Add(step);
        }
        var progress=Line(steps,T("   "+count+" / 5    "+Percent(count*20),13,complete?Teal:Muted,true));
        progress.VerticalAlignment=VerticalAlignment.Center;
        bool real=Realistic(runMix);
        double capacity=benchSteps.FirstOrDefault(s=>s.N("clients")==16).N("factor");
        var title=complete&&real?string.Format(Tr("Bench.realCleared"),Times(capacity)):complete?string.Format(Tr("Bench.cleared"),Num(runSize),QueryTime(burstResult.N("peak"))):Tr("Bench.summary");
        var heading=Heading(title,"transactions",17);
        heading.Margin=new Thickness(0,0,14,0);
        var panel=Stack(Pair(heading,Line(clock,progress)));
        var context=WrapText(complete?string.Format(Tr("Bench.queued95"),QueryTime(burstResult.N("p95")))+"   ·   "+Tr("Bench.queue"):benchState==""?Tr("Bench.scopeNote"):
            benchState=="done"?Tr("Bench.failed"):BenchStatus());
        context.Margin=new Thickness(0,6,0,0);
        panel.Children.Add(context);
        if(!complete){
            if(reportSource!=null)panel.Children.Add(ReportActions(true));
            return panel;
        }
        double gain=BenchGain();
        var notes=Stack();
        void Note(string text,Action open=null,string label=null){
            var message=WrapText(text,14,Ink);
            message.LineHeight=23;message.Margin=new Thickness(0,3,0,0);
            if(open==null){notes.Children.Add(message);return;}
            var link=Btn("",open,stretch:true);
            link.Height=double.NaN;link.Padding=new Thickness(0);link.Margin=new Thickness(0);
            link.Content=Stack(message,T(label+"  ›",14,Teal,true));
            System.Windows.Automation.AutomationProperties.SetName(link,label);
            notes.Children.Add(link);
        }
        var findings=BenchmarkAdvice().ToList();
        foreach(var finding in findings)Note(finding.text,finding.open,finding.label);
        bool pressure=findings.Any(f=>f.open!=null);
        var resultPose=pressure?Pose.Hot:real?capacity>=10?Pose.Cheer:Pose.Inspect:gain>=10&&!double.IsNaN(StageMean(HighStage(),"cpu"))?Pose.Cheer:Pose.Inspect;
        var growth=Stack(Heading(Tr(real?"Bench.headroom":"Bench.compare"),"transactions",13),
            Folding(290,real?T(Times(capacity),20,capacity<3?Amber:Teal,true):T((gain>0?"+":"")+Percent(gain),20,gain<0?Amber:Teal,true),StageBars()));
        growth.VerticalAlignment=VerticalAlignment.Center;
        var advice=Stack(Heading(Tr("Bench.advice"),"cpu",14),notes);
        var line=new Grid{Margin=new Thickness(0,14,0,0)};
        var art=new Viewbox{Child=Biskvit(resultPose,out _),Width=154,Height=132,Margin=new Thickness(12,-9,-6,-8)};
        var layout=Pair(line,art);
        layout.SizeChanged+=(s,e)=>{
            bool compact=e.NewSize.Width<1100;
            art.Width=compact?115:154;art.Height=compact?100:132;
            line.ColumnDefinitions[1].Width=new GridLength(compact?1.35:2,GridUnitType.Star);
        };
        line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});
        line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var report=ReportActions(false);Grid.SetColumn(report,2);line.Children.Add(report);
        var left=new Border{Child=growth,Background=Paint(Bg),CornerRadius=new CornerRadius(10),Padding=new Thickness(16,10,14,10),Margin=new Thickness(0,0,10,0)};
        var right=new Border{Child=advice,Background=Paint(Bg),CornerRadius=new CornerRadius(10),Padding=new Thickness(16,10,14,10)};
        Grid.SetColumn(right,1);line.Children.Add(left);line.Children.Add(right);
        panel.Children.Add(layout);
        return panel;
    }
    static readonly int[] testDurations=MonitorMcp.Seconds;
    bool StartBenchmark(int mix,int size,int seconds,bool agent){
        if(!BenchReady||BenchmarkActive||mix<0||mix>=mixWeights.Length||
           !burstSizes.Contains(size)||!testDurations.Contains(seconds))return false;
        ResetBenchmark(true);
        runSize=size;runMix=mix;runSeconds=seconds;
        runId=Guid.NewGuid().ToString("N");agentRun=agent;
        benchState="running";feed.RunBenchmark(size,mixWeights[mix],seconds);
        if(page==9){
            if(!agent)body.ScrollToTop();
            refreshBenchmark?.Invoke();
        }
        return true;
    }
    void StopBenchmark(){
        if(!BenchmarkActive||benchState=="stopping")return;
        benchState="stopping";feed.RunBenchmark();refreshBenchmark?.Invoke();
    }
    UIElement BenchmarkPanel(){
        var status=T("",14,Teal,true);
        var action=Btn(Tr("Bench.start"),()=>{
            if(!StartBenchmark(chosenMix,chosenSize,chosenSeconds,false)){
                string reason=BenchStatus();
                Note(reason==""?Tr("Bench.busy"):reason);
            }
        },false,true);
        var stop=Btn(Tr("Cancel"),StopBenchmark);
        stop.Foreground=Paint(Amber);
        stop.MinWidth=125;
        var options=new List<Tuple<Button,Func<bool>>>();
        var mixInfo=T("",12,Muted);
        var queueInfo=T("",12,Muted);
        var planInfo=WrapText("",12);
        planInfo.Margin=new Thickness(12,6,12,0);
        int ShownSize()=>BenchmarkActive?runSize:chosenSize;
        int ShownMix()=>BenchmarkActive?runMix:chosenMix;
        void Selected(){
            foreach(var pair in options){
                var btn=pair.Item1;
                bool chosen=pair.Item2();
                btn.Background=Paint(chosen?"#D9F4ED":Bg);
                btn.Foreground=Paint(chosen?Teal:Muted);
                btn.IsEnabled=!BenchmarkActive;
                System.Windows.Automation.AutomationProperties.SetItemStatus(btn,chosen?"✓":"");
            }
            mixInfo.Text=MixText(ShownMix());mixInfo.ToolTip=mixInfo.Text;
            int workers=ShownSize()%8==0?8:4;
            bool real=Realistic(ShownMix());
            queueInfo.Text=real?Tr("Bench.queue"):Tr("Bench.clients")+"  "+workers+"   ×   "+Num(ShownSize()/workers)+"   ·   "+Tr("Bench.queue");
            queueInfo.ToolTip=queueInfo.Text;
            planInfo.Text=string.Format(Tr(real?"Bench.realPlan":"Bench.plan"),Duration((BenchmarkActive?runSeconds:chosenSeconds)/4),Num(ShownSize()));
        }
        UIElement Choices(string heading,string[] names,Action<int> choose,Func<int,bool> picked,TextBlock info){
            var buttons=Columns(names.Length);
            for(int i=0;i<names.Length;i++){
                int idx=i;
                var btn=Btn(names[i],()=>{if(!BenchmarkActive){choose(idx);Selected();SaveBenchmarkOptions();}},radius:6);
                btn.Padding=new Thickness(2,0,2,0);btn.Height=34;btn.FontSize=14;
                btn.ToolTip=names[i];buttons.Children.Add(btn);
                options.Add(Tuple.Create(btn,(Func<bool>)(()=>picked(idx))));
            }
            buttons.SizeChanged+=(s,e)=>{foreach(Button b in buttons.Children)b.FontSize=e.NewSize.Width/names.Length<95?12.5:14;};
            buttons.Margin=new Thickness(-2,6,-2,6);
            var section=Stack(T(Tr(heading),13,Ink,true),buttons,info);
            section.Margin=new Thickness(12,0,12,0);
            return section;
        }
        var controls=Columns(2,
            Choices("Bench.profile",mixes.Select(x=>Tr(x)).ToArray(),i=>{chosenMix=i;Footer();refreshBenchmark?.Invoke();},i=>ShownMix()==i,mixInfo),
            Choices("Bench.burst",burstSizes.Select(n=>Num(n)).ToArray(),i=>chosenSize=burstSizes[i],i=>ShownSize()==burstSizes[i],queueInfo));
        var times=Line(T(Tr("Bench.duration")+"  ",12,Muted,true));
        times.Margin=new Thickness(8,0,10,0);
        times.VerticalAlignment=VerticalAlignment.Center;
        foreach(int seconds in testDurations){
            var choice=Btn(Duration(seconds),()=>{if(!BenchmarkActive){chosenSeconds=seconds;Selected();SaveBenchmarkOptions();refreshBenchmark?.Invoke();}},radius:6);
            choice.Padding=new Thickness(7,0,7,0);choice.Height=34;choice.FontSize=14;
            choice.ToolTip=string.Format(Tr("Bench.durationHelp"),Duration(seconds/4));
            times.Children.Add(choice);
            options.Add(Tuple.Create(choice,(Func<bool>)(()=>(BenchmarkActive?runSeconds:chosenSeconds)==seconds)));
        }
        var past=Btn(Tr("Runs.history"),()=>{showRunHistory=true;runPicker=0;ShowPage(true);},true);
        status.TextWrapping=TextWrapping.Wrap;
        var bar=Folding(1100,status,Line(past,times,stop,action));
        bar.Margin=new Thickness(12,7,10,0);
        var top=Card(Stack(controls,planInfo,bar));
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
            Plot(Tr("Bench.title"),"aps",Tr("Bench.aps"),Teal,n=>Num(n),"qps",Tr("Bench.qps"),Violet,samples:loadSamples),
            Plot(Tr("Bench.execution"),"latency",Tr("Bench.within"),Amber,QueryTime,samples:loadSamples),
            Plot(Tr("CPU"),"cpu",Tr("Used"),Blue,Percent,"cpuWait",Tr("I/O wait"),Amber,100,loadSamples),
            Plot(Tr("Memory"),"ramPct",Tr("Used"),Violet,Percent,cap:100,samples:loadSamples),
            Plot(Tr("Disk I/O"),"rdRate",Tr("Read"),Blue,BytesRate,"wrRate",Tr("Write"),Amber,samples:loadSamples),
            Plot(Tr("Network"),"rxRate",Tr("In"),Teal,BytesRate,"txRate",Tr("Out"),Violet,samples:loadSamples));
        var summary=new Border();
        var liveArt=new Viewbox{Child=Biskvit(Pose.Ready,out var showPose),Width=98,Height=83,Margin=new Thickness(8,-4,0,-4)};
        var summaryRow=Pair(summary,liveArt);
        string summaryState=null;
        TextBlock clock=null;
        var gaugeCaption=T("",12,Muted,true);
        gaugeCaption.Margin=new Thickness(8,5,8,2);
        List<Row> finalStage=null;
        var tables=new Border();
        Row last=null;
        int completed=-1;
        refreshBenchmark=()=>{
            var row=loadSamples.LastOrDefault();
            bool live=BenchmarkActive;
            bool ended=previousActive&&!live;
            if(previousActive!=live){previousActive=live;Selected();}
            past.IsEnabled=!live;
            stop.Content=Tr(benchState=="stopping"?"Bench.stopping":"Cancel");
            stop.IsEnabled=live&&benchState!="stopping";
            string text=BenchStatus();
            action.ToolTip=live||!BenchReady?text:string.Format(Tr("Bench.durationHelp"),Duration(chosenSeconds/4));
            status.Text=text==""?Tr(Realistic(chosenMix)?"Bench.realPreview":"Bench.preview"):text;
            if(benchState!=""&&!live)status.Text+="   ·   "+Tr(mixes[runMix])+"   ·   "+Duration(runSeconds)+"   ·   "+BurstTitle(runSize);
            bool complete=BenchmarkComplete;
            finalStage=complete?(finalStage??HighStage()):null;
            gaugeCaption.Text=complete?Tr(Realistic(runMix)?"Bench.realStageLoad":"Bench.stageLoad"):live?Tr("Bench.live"):Tr("Bench.current");
            int stages=complete?5:Math.Min(4,benchSteps.Count);
            if(agentRun)status.Text="MCP   ·   "+status.Text;
            if(live)status.Text=Percent(stages*20)+"   ·   "+status.Text;
            status.ToolTip=status.Text;
            var best=benchSteps.OrderByDescending(x=>x.N("aps")).FirstOrDefault();
            speed.Text=Num(live?row.N("aps"):best.N("aps"));
            latency.Text=QueryTime(live?row.N("latency"):best.N("p95"));
            perf.ToolTip=live?Tr("Bench.running"):Tr("Bench.best")+"   ·   "+Tr(Realistic(runMix)?"Bench.load":"Bench.clients")+"  "+StageName(best,runMix);
            for(int i=0;i<gauges.Length;i++){
                string key=dialKeys[i];
                double n=complete?StageMean(finalStage,key):(live?row??benchSamples.LastOrDefault():d).N(key);
                double highest=complete?finalStage.Select(r=>r.N(key)).Where(x=>x>=0&&x<=100).DefaultIfEmpty(double.NaN).Max():dialPeaks[i];
                gauges[i].ShowReading(n,highest);
            }
            if(!complete)showPose(benchState=="running"?livePose:benchState=="failed"||benchState=="done"?Pose.Inspect:Pose.Ready);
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
            int count=benchSteps.Count+(burstResult==null?0:1)+(benchState==""?chosenSeconds+1000*chosenMix:0);
            if(count!=completed||summaryState!=status.Text){
                summaryState=status.Text;
                clock=T("",16,Teal,true);
                clock.TextAlignment=TextAlignment.Right;clock.Margin=new Thickness(0,0,18,0);
                System.Windows.Documents.Typography.SetNumeralAlignment(clock,FontNumeralAlignment.Tabular);
                clock.ToolTip=Tr("Bench.elapsed");
                liveArt.Visibility=complete?Visibility.Collapsed:Visibility.Visible;
                summary.Child=BenchSummary(stages,complete,clock);
            }
            double elapsed=benchSamples.Count>0?benchSamples.Last().N("time")-benchSamples[0].N("time"):0;
            clock.Text=benchState==""?"":TimeSpan.FromSeconds(Math.Max(0,elapsed)).ToString(@"mm\:ss\.fff");
            if(count!=completed){completed=count;tables.Child=BenchTables();}
        };
        refreshBenchmark();
        return Stack(gaugeCaption,metrics,plots,Card(summaryRow),tables);
    }
    UIElement BenchTables(){
        bool real=Realistic(benchState==""?chosenMix:runMix);
        var rows=new[]{1,4,8,16}.Select(c=>{
            var step=benchSteps.FirstOrDefault(x=>x.N("clients")==c);
            string name=!real?Num(c):c==16?Tr("Bench.realFull")+(step==null?"":"  "+Times(step.N("factor"))):step==null?"—":Times(step.N("target"));
            return new[]{name,Num(step.N("actions")),Num(step.N("aps")),Num(step.N(real?"errors":"qps")),
                QueryTime(step.N("mean")),QueryTime(step.N("p95")),QueryTime(step.N("peak")),
                Percent(StageMean(loadSamples.Where(x=>x.N("clients")==c).ToList(),"cpu"))};
        });
        var burstRows=burstHistory.Select(r=>new[]{Tr(mixes[(int)r.N("mix")]),Num(r.N("actions")),Num(r.N("clients")),
            Num(r.N("aps")),QueryTime(r.N("mean")),QueryTime(r.N("p95")),QueryTime(r.N("peak"))});
        var explanation=string.Format(Tr("Bench.durationHelp"),Duration((benchState==""?chosenSeconds:runSeconds)/4))+"  "+Tr(real?"Bench.realHelp":"Bench.help");
        return Stack(Table(Tr("Bench.results")+(benchState==""?"":"   ·   "+Tr(mixes[runMix])),explanation,
            new[]{real?"Bench.load":"Bench.clients","Bench.actions","Bench.aps",real?"Bench.errors":"Bench.qps","Mean time","P95","Peak time","CPU"},
            new[]{real?2.15:1.1,1.05,1.15,1.1,1.05,1.05,1.05,1.1},rows),
            Table(Tr("Bench.history"),Tr("Bench.queue"),
                new[]{"Bench.profile","Bench.actions","Bench.clients","Bench.aps","Mean time","P95","Bench.last"},
                new[]{1.5,1.0,1.0,1.25,1.2,1.2,1.35},burstRows));
    }
}
