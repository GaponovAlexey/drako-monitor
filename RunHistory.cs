using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    bool showRunHistory;
    string runBefore,runAfter;
    int runPicker,runOffset;
    const int RunsPerPage=10;

    UIElement RunHistoryPanel(){
        var host=new Border();
        var scope=mcpProfile;
        int count=-1;
        bool loading=false;
        void Refresh(){
            if(scope!=mcpProfile||!showRunHistory||page!=9)return;
            if(BenchmarkActive){showRunHistory=false;Dispatcher.BeginInvoke(new Action(()=>{if(page==9)ShowPage(true);}));return;}
            if(count==reports.Count&&loading==!reportReads.IsCompleted)return;
            count=reports.Count;loading=!reportReads.IsCompleted;
            Draw();
        }
        async void Ready(){
            await reportReads;
            if(refreshBenchmark==(Action)Refresh)Refresh();
        }
        void Draw(bool keepScroll=false){
            var ids=reports.Select(r=>r.id).ToList();
            if(!ids.Contains(runAfter))runAfter=ids.FirstOrDefault();
            if(ids.Count>0&&(!ids.Contains(runBefore)||runBefore==runAfter))
                runBefore=ids.Skip(1).FirstOrDefault(id=>SameRunSettings(reportStats[id],reportStats[runAfter]))??ids.Skip(1).FirstOrDefault();
            string Label(string id){
                if(id==null)return "—";
                var r=reportStats[id];
                var info=reports[ids.IndexOf(id)].info as Row;
                string stamp=info.S("startedUtc");
                if(stamp=="")stamp=r.S("startedUtc");
                string date=DateTimeOffset.TryParse(stamp,out var dt)?dt.LocalDateTime.ToString("dd.MM.yy HH:mm:ss"):"—";
                int i=Array.IndexOf(MonitorMcp.Profiles,r.S("scenario"));
                return (r.S("complete")=="True"?"":"⚠  ")+date+"   ·   "+(i<0?r.S("scenario"):Tr(mixes[i]))+"   ·   "+Duration(r.N("seconds"))+"   ·   "+Num(r.N("actions"));
            }
            void Swap(){(runBefore,runAfter)=(runAfter,runBefore);runPicker=0;Draw();}
            UIElement Choose(int side,string id,string key,string color){
                var btn=Btn("",()=>{
                    runPicker=runPicker==side?0:side;
                    runOffset=0;
                    Draw();
                },runPicker==side,stretch:true);
                var title=Tr(key)+"    "+Label(id);
                btn.Content=Pair(T(title,12,color,true),T(runPicker==side?"▴":"▾",13,color));
                btn.ToolTip=title;
                System.Windows.Automation.AutomationProperties.SetName(btn,title);
                if(ids.Count<2)return btn;
                int recent=Math.Min(RunsPerPage,ids.Count);
                int at=ids.IndexOf(id);
                string other=side==1?runAfter:runBefore;
                Button Step(int step){
                    int next=at>=recent?(step>0?recent:recent-1):at+step;
                    if(next>=0&&next<recent&&ids[next]==other&&recent>2)next+=step;
                    var arrow=Btn(step>0?"‹":"›",()=>{
                        if(ids[next]==other){Swap();return;}
                        if(side==1)runBefore=ids[next];else runAfter=ids[next];
                        runPicker=0;Draw(true);
                    });
                    arrow.Width=31;arrow.Padding=new Thickness(0);
                    arrow.IsEnabled=next>=0&&next<recent;
                    string help=Tr(key)+" · "+Tr(step>0?"‹ Earlier":"Later ›")+" · "+Tr("Runs.recent");
                    if(arrow.IsEnabled)help+="\n"+Label(ids[next]);
                    arrow.ToolTip=help;
                    System.Windows.Automation.AutomationProperties.SetName(arrow,help);
                    return arrow;
                }
                var index=T((at<recent?(at+1).ToString():"—")+" / "+recent,12,Muted,true);
                index.Width=56;index.TextAlignment=TextAlignment.Center;index.ToolTip=Tr("Runs.recent");
                return Pair(btn,Line(Step(1),index,Step(-1)));
            }
            var close=Btn("←  "+Tr("Stress test"),()=>{showRunHistory=false;ShowPage(true);});
            var swap=Btn("⇄",Swap,true);swap.IsEnabled=ids.Count>1;swap.ToolTip=Tr("Runs.swap");
            System.Windows.Automation.AutomationProperties.SetName(swap,Tr("Runs.swap"));
            var heading=T(Tr("Runs.history")+"   ·   "+ids.Count+" / "+ReportLimit,16,Ink,true);
            var header=new DockPanel();
            header.Children.Add(heading);
            if(ids.Count>1&&runPicker==0){
                var a=reportStats[runBefore];var b=reportStats[runAfter];
                var summary=T(ComparisonNote(a,b),12,Muted);
                summary.ToolTip=summary.Text;
                summary.Margin=new Thickness(20,0,12,0);
                header.Children.Add(summary);
            }
            var top=Stack(Pair(header,Line(swap,close)));
            if(ids.Count>0){
                var selectors=Columns(2,Choose(1,runBefore,"Period.before",Blue),Choose(2,runAfter,"Period.after",Teal));
                selectors.Margin=new Thickness(0,7,0,0);top.Children.Add(selectors);
            }
            benchToolbar.Child=Card(top);
            if(reportArchiveWarning)top.Children.Add(WrapText(Tr("Mcp.archiveError"),12,Amber));
            if(loading){host.Child=Card(T("…"));return;}
            if(ids.Count==0){host.Child=Card(T(Tr("No data to display")));return;}
            if(runPicker!=0){
                var prev=Btn("‹",()=>{runOffset-=RunsPerPage;Draw();});
                var next=Btn("›",()=>{runOffset+=RunsPerPage;Draw();});
                prev.IsEnabled=runOffset>0;next.IsEnabled=runOffset+RunsPerPage<ids.Count;
                var range=T("  "+(runOffset+1)+"–"+Math.Min(ids.Count,runOffset+RunsPerPage)+" / "+ids.Count+"  ",12,Muted);
                var list=Stack(Pair(T((runOffset==0?Tr("Runs.recent")+"   ·   ":"")+Tr("Runs.time")+"   ·   "+Tr("Bench.profile")+"   ·   "+Tr("Bench.duration")+"   ·   "+Tr("Bench.burst"),12,Muted,true),Line(prev,range,next)));
                foreach(string id in ids.Skip(runOffset).Take(RunsPerPage)){
                    bool before=id==runBefore,after=id==runAfter;
                    var row=Btn("",()=>{
                        if(runPicker==1&&after||runPicker==2&&before){if(ids.Count>1)Swap();return;}
                        if(runPicker==1)runBefore=id;else runAfter=id;
                        runPicker=0;Draw();
                    },before||after,stretch:true);
                    string name=Label(id);
                    var tag=before?Tr("Period.before"):after?Tr("Period.after"):"";
                    row.Content=Pair(T(name,13,Ink,true),T(tag,12,before?Blue:Teal,true));
                    row.Margin=new Thickness(0,4,0,0);
                    System.Windows.Automation.AutomationProperties.SetName(row,name+" "+tag);
                    list.Children.Add(row);
                }
                host.Child=Card(list);
            }else if(ids.Count<2)host.Child=Card(T(Tr("Runs.need")));
            else host.Child=RunCharts(reportStats[runBefore],reportStats[runAfter]);
            if(!keepScroll)body.ScrollToTop();
        }
        refreshBenchmark=Refresh;Refresh();
        if(loading)Ready();
        return host;
    }

    static string ComparisonNote(Row a,Row b){
        var differences=new System.Collections.Generic.List<string>();
        if(a.S("scenario")!=b.S("scenario"))differences.Add(Tr("Bench.profile"));
        if(a.N("seconds")!=b.N("seconds"))differences.Add(Tr("Bench.duration")+" "+Duration(a.N("seconds"))+" → "+Duration(b.N("seconds")));
        if(a.N("actions")!=b.N("actions"))differences.Add(Tr("Bench.burst")+" "+Num(a.N("actions"))+" → "+Num(b.N("actions")));
        if(a.S("complete")!="True"||b.S("complete")!="True")differences.Add(Tr("Runs.partial"));
        return differences.Count==0?Tr("Runs.same"):Tr("Runs.diff")+"  ·  "+string.Join("  ·  ",differences);
    }

    static UIElement RunCharts(Row a,Row b){
        bool comparable=SameRunSettings(a,b)&&a.S("complete")=="True"&&b.S("complete")=="True";
        var panel=Stack();
        // Middle steps of a realistic run follow its own limit. Only the common first load and full speed compare.
        bool real=a.S("scenario")=="real"||b.S("scenario")=="real";
        var rates=real?new[]{"16"}:new[]{"1","4","8","16"};
        var stages=!real?rates:a.N("c1Target")==b.N("c1Target")?new[]{"1","16"}:rates;
        string Name(string stage)=>!real?stage:stage=="16"?"MAX":Times(a.N("c1Target"));
        double Change(string key)=>RelativeChange(a.N(key),b.N(key)) is double d?d:double.NaN;
        string Span(Row run,string prefix){
            double seconds=run.N(prefix+"SpanSec");
            return seconds>0?Num(seconds," "+Tr("s"),"0.00"):"—";
        }
        Border Chart(string title,string note,string[] keys,string[] labels,Func<double,string> format,int direction){
            var heading=T(title,15,Ink,true);heading.ToolTip=title;
            var stack=Stack(Pair(heading,T("Δ %",12,Muted,true)));
            bool queueChart=keys[0]=="queueP95Ms";
            double Read(Row run,string key)=>run.N(key)*(key=="queueSpanSec"?1000:1);
            double max=direction==0?100:keys.SelectMany(k=>new[]{Read(a,k),Read(b,k)}).Where(v=>v>0).DefaultIfEmpty(1).Max();
            Grid Value(Row run,double n,bool before,int i){
                string color=before?Blue:Teal;
                string legend=Tr(before?"Period.before":"Period.after");
                if(direction!=0&&!queueChart)legend+="  ·  "+Span(run,new string(keys[i].TakeWhile(ch=>ch=='c'||char.IsDigit(ch)).ToArray()));
                var tag=T(legend,12,Muted);tag.Width=direction==0||queueChart?72:120;tag.ToolTip=legend;
                var track=new Grid{Height=7,VerticalAlignment=VerticalAlignment.Center};
                double fraction=n>0?Math.Min(1,n/max):0;
                track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(fraction,GridUnitType.Star)});
                track.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-fraction,GridUnitType.Star)});
                var baseLine=new Border{Background=Paint(Bg),CornerRadius=new CornerRadius(4)};
                Grid.SetColumnSpan(baseLine,2);track.Children.Add(baseLine);
                if(fraction>0)track.Children.Add(new Border{Background=Paint(color),CornerRadius=new CornerRadius(4)});
                var number=T(format(n),13,color,true);number.TextAlignment=TextAlignment.Right;number.MinWidth=105;
                number.MinHeight=21;System.Windows.Documents.Typography.SetNumeralAlignment(number,FontNumeralAlignment.Tabular);
                var line=new DockPanel();line.Children.Add(tag);line.Children.Add(track);
                return Pair(line,number);
            }
            for(int i=0;i<keys.Length;i++){
                double x=Read(a,keys[i]),y=Read(b,keys[i]);
                double change=Change(keys[i]);
                bool neutral=!comparable||direction==0||double.IsNaN(change)||Math.Abs(change)<.05;
                string color=neutral?Muted:change*direction>0?Teal:Red;
                var pct=T(Num(change," %","+0.0;-0.0;0.0"),13,color,true);
                pct.MinWidth=84;pct.TextAlignment=TextAlignment.Right;
                var bars=Stack(Value(a,x,true,i),Value(b,y,false,i));
                var label=T(labels[i],13,Ink,true);label.Width=direction==0||queueChart?112:40;label.ToolTip=labels[i];
                var row=new DockPanel{Margin=new Thickness(0,8,0,0)};
                if(i>0)stack.Children.Add(new Border{Height=1,Background=Paint(Muted),Opacity=.14,Margin=new Thickness(0,8,0,0)});
                DockPanel.SetDock(pct,Dock.Right);row.Children.Add(pct);row.Children.Add(label);row.Children.Add(bars);
                stack.Children.Add(row);
            }
            var caption=WrapText(note,12,Muted);caption.Margin=new Thickness(0,10,0,0);
            stack.Children.Add(caption);
            return Card(stack);
        }
        string[] Keys(string suffix,string[] steps)=>steps.Select(s=>"c"+s+suffix).ToArray();
        string Ms(double n)=>Num(n," "+Tr("ms"),"0.000");
        void Group(Border first,Border second){
            var grid=Columns(2,first,second);
            grid.SizeChanged+=(sender,e)=>{
                int cols=e.NewSize.Width<1040?1:2;
                if(grid.Columns!=cols)grid.Columns=cols;
            };
            panel.Children.Add(grid);
        }
        Group(
            Chart(Tr("Bench.aps")+" ↑   ·   "+Tr(real?"Bench.realFull":"Bench.clients"),Tr(real?"Runs.realRate":"Runs.stage"),Keys("ActionsSec",rates),rates.Select(Name).ToArray(),n=>Num(n),1),
            Chart("P95 ↓   ·   "+Tr("Bench.execution"),Tr(real?"Runs.realDelay":"Runs.delay"),Keys("P95Ms",stages),stages.Select(Name).ToArray(),Ms,-1));
        string queue=Num(a.N("actions"))+(a.N("actions")==b.N("actions")?"":" → "+Num(b.N("actions")));
        Group(
            Chart(Tr("Bench.burst")+"  ·  "+queue+" ↓",Tr("Runs.queueHelp"),new[]{"queueP95Ms","queueSpanSec"},new[]{"P95",Tr("Runs.full")},Ms,-1),
            Chart(Tr("Runs.mean"),Tr("Runs.host"),new[]{"cpuPct","memoryPct","diskBusyPct"},new[]{Tr("CPU"),Tr("Memory"),Tr("Bench.diskTime")},Percent,0));
        var better=Stack();var worse=Stack();
        int flat=0,missing=0;
        void Explain(string key,string label,string gain,string loss,bool higher=false){
            double change=Change(key);
            if(double.IsNaN(change)){missing++;return;}
            if(Math.Abs(change)<.05){flat++;return;}
            bool good=(change>0)==higher;
            var where=T(label,12,Muted,true);where.Width=154;where.ToolTip=label;
            var message=WrapText(string.Format(Tr(good?gain:loss),Num(Math.Abs(change)," %","0.0")),13,Ink);
            var line=new DockPanel{Margin=new Thickness(0,7,12,0)};
            line.Children.Add(where);line.Children.Add(message);
            (good?better:worse).Children.Add(line);
        }
        foreach(string stage in stages){
            string label=Tr(real?"Bench.load":"Bench.clients")+"  ·  "+Name(stage);
            if(rates.Contains(stage))Explain("c"+stage+"ActionsSec",label,"Runs.more","Runs.less",true);
            Explain("c"+stage+"P95Ms",label,"Runs.faster","Runs.slower");
        }
        Explain("queueP95Ms",Tr("Bench.burst"),"Runs.faster","Runs.slower");
        Explain("queueSpanSec",Tr("Runs.full"),"Runs.shorter","Runs.longer");
        StackPanel Findings(StackPanel rows,string key,string color){
            var title=T(Tr(key)+"   ·   "+rows.Children.Count,14,rows.Children.Count==0?Muted:color,true);
            return Stack(title,rows);
        }
        var result=Stack(T(Tr("Runs.result"),16,Ink,true));
        var shared=stages.LastOrDefault(stage=>!double.IsNaN(Change("c"+stage+"ActionsSec"))&&!double.IsNaN(Change("c"+stage+"P95Ms")));
        if(shared!=null){
            double rate=Change("c"+shared+"ActionsSec"),delay=Change("c"+shared+"P95Ms");
            if(Math.Abs(rate)>=.05&&Math.Abs(delay)>=.05){
                string context=Tr(real?"Bench.load":"Bench.clients")+"  ·  "+Name(shared)+"     ";
                string throughput=string.Format(Tr(rate>0?"Runs.more":"Runs.less"),Num(Math.Abs(rate)," %","0.0"));
                string latency=string.Format(Tr(delay<0?"Runs.faster":"Runs.slower"),Num(Math.Abs(delay)," %","0.0"));
                var lead=WrapText(context+throughput+". "+latency+".",14,Ink,true);
                lead.Margin=new Thickness(0,8,0,0);result.Children.Add(lead);
            }
        }
        if(!comparable){
            var note=WrapText(ComparisonNote(a,b)+". "+Tr("Runs.caution"),12,Muted);
            note.Margin=new Thickness(0,5,0,0);result.Children.Add(note);
        }
        var findings=Columns(2,Findings(better,"Runs.better",Teal),Findings(worse,"Runs.worse",Red));
        findings.Margin=new Thickness(0,12,0,0);result.Children.Add(findings);
        if(flat+missing>0)result.Children.Add(WrapText(string.Format(Tr("Runs.omitted"),flat,missing),12,Muted));
        panel.Children.Add(Card(result));
        return panel;
    }
}
