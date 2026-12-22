using static Loc;
using static Stats;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    readonly List<Row> benchSteps=new List<Row>();
    Row burstResult;
    string benchState="";
    bool benchConfirm;
    int benchClients;
    bool BenchmarkActive=>benchState=="running"||benchState=="stopping";
    void ResetBenchmark(){
        benchSteps.Clear();burstResult=null;benchState="";benchConfirm=false;benchClients=0;
    }
    void BenchmarkEvent(Row stage){
        if(!BenchmarkActive)return;
        string state=stage.S("state");
        if(state=="stage"){if(stage.S("burst")=="True")burstResult=stage;else benchSteps.Add(stage);}
        else if(state=="running")benchClients=(int)stage.N("clients");
        else benchState=state;
        if(page==2)ShowPage(false);
    }
    UIElement BenchmarkPanel(){
        bool live=feed.Live&&!feed.Stopping&&!fresh&&!demo&&archive==null&&d.S("dbState")=="ok";
        bool ready=live&&d.S("benchReady")=="True";
        string status=!live?Tr("Bench.online"):!ready?Tr("Bench.missing"):
            benchState==""?"":Tr("Bench."+benchState);
        if(benchState=="running"&&benchClients>0)status+="  ·  "+Tr("Bench.clients")+"  "+benchClients;
        var action=Btn(Tr(BenchmarkActive?"Cancel":benchConfirm?"Bench.start":"Stress test"),()=>{
            if(!feed.Live||feed.Stopping)return;
            if(BenchmarkActive){
                benchState="stopping";feed.RunBenchmark(true);
            }else if(!benchConfirm)benchConfirm=true;
            else{
                ResetBenchmark();benchState="running";feed.RunBenchmark(false);
            }
            ShowPage(false);
        },false,true);
        action.IsEnabled=BenchmarkActive?live&&benchState!="stopping":ready;
        UIElement tools=benchConfirm?Line(Btn(Tr("Cancel"),()=>{benchConfirm=false;ShowPage(false);}),action):action;
        var header=Stack(Pair(Heading(Tr("Bench.title"),"transactions"),tools),
            WrapText(Tr("Bench.mix"),13,Muted));
        if(benchConfirm)header.Children.Add(WrapText(Tr("Bench.confirm"),13,Amber,true));
        else if(status!="")header.Children.Add(WrapText(status,13,ready&&(BenchmarkActive||benchState=="done")?Teal:Amber,true));
        if(benchSteps.Count>0){
            var best=benchSteps.OrderByDescending(x=>x.N("aps")).First();
            var summary=WrapText(Tr("Bench.best")+"   "+Num(best.N("aps")," "+Tr("Bench.aps"))+
                "    ·    "+Tr("Bench.clients")+"  "+Num(best.N("clients"))+
                "    ·    P95  "+QueryTime(best.N("p95")),14,Teal,true);
            summary.Margin=new Thickness(0,8,0,0);header.Children.Add(summary);
        }
        var rows=new[]{1,4,8,16}.Select(c=>{
            var step=benchSteps.FirstOrDefault(x=>x.N("clients")==c);
            return new[]{Num(c),Num(step.N("actions")),Num(step.N("aps")),Num(step.N("qps")),
                QueryTime(step.N("mean")),QueryTime(step.N("p95")),QueryTime(step.N("peak"))};
        });
        var burst=burstResult;
        var burstRows=new[]{new[]{Num(1000),Num(8),Num(burst.N("aps")),QueryTime(burst.N("mean")),QueryTime(burst.N("p95")),QueryTime(burst.N("peak"))}};
        return Stack(Card(header),Table(Tr("Bench.results"),Tr("Bench.help"),
            new[]{"Bench.clients","Bench.actions","Bench.aps","Bench.qps","Mean time","P95","Peak time"},
            new[]{1.1,1.1,1.2,1.25,1.1,1.1,1.1},rows),
            Table(Tr("Bench.burst"),Tr("Bench.queue"),
                new[]{"Bench.actions","Bench.clients","Bench.aps","Mean time","P95","Bench.last"},
                new[]{1.0,1.0,1.25,1.2,1.2,1.35},burstRows));
    }
}
