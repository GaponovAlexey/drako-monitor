using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    sealed class Finding {
        public string Id,Title,Advice;
        public int Cost,Page;
        public Finding(string id,int cost,string title,string advice,int page){
            Id=id;Cost=cost;Title=title;Advice=advice;Page=page;
        }
    }
    static double Median(IEnumerable<double> source){
        var a=source.Where(x=>!double.IsNaN(x)).OrderBy(x=>x).ToArray();
        return a.Length==0?double.NaN:(a[(a.Length-1)/2]+a[a.Length/2])/2;
    }
    // Compare equally weighted minutes. Exclude the current spike from the baseline.
    static IGrouping<long,Row>[] ReferenceMinutes(List<Row> rows,DateTime end){
        return rows.Where(x=>Stamp(x)>=end.AddHours(-1)&&Stamp(x)<end.AddMinutes(-5))
            .GroupBy(x=>Stamp(x).Ticks/TimeSpan.TicksPerMinute).ToArray();
    }
    static double[] UsualValues(IGrouping<long,Row>[] reference,string k){
        return reference.Select(g=>Median(g.Select(t=>t.N(k)))).Where(v=>v>=0).ToArray();
    }
    static IEnumerable<Finding> Findings(Row r,IGrouping<long,Row>[] reference){
        var end=Stamp(r);
        if(r.N("archiveBad")==1)yield return new Finding("wal",25,Tr("WAL archive error"),Tr("Check your backups"),8);
        if(r.N("repoStatus")>0||r.N("copies")==0||new DateTimeOffset(end).ToUnixTimeSeconds()-r.N("copyAt")>172800||
            (r.S("backupResult")!=""&&r.S("backupResult")!="success"))
            yield return new Finding("backup",20,Tr("Check your backups"),Tr("Backups"),8);
        var stopped=new[]{"nginx","postgres","backup"}.Where(k=>r.S(k)!=""&&r.S(k)!="active").ToArray();
        if(stopped.Length>0)yield return new Finding("service",40,Tr("Service stopped")+" · "+string.Join(", ",stopped),Tr("Check service logs"),5);
        if(r.N("diskPct")>=90||r.N("diskFree")==0)
            yield return new Finding("disk",r.N("diskPct")>=97||r.N("diskFree")==0?35:15,Tr("Low disk space")+" · "+Percent(r.N("diskPct")),Tr("Check disk operations"),0);
        if(r.N("error")>0)yield return new Finding("http",15,"HTTP 5xx · "+Count(r.N("error")),Tr("Check service logs"),5);
        if(r.N("waiting")>0)yield return new Finding("lock",10,Tr("Lock waits")+" · "+Count(r.N("waiting")),Tr("Check long transactions"),2);
        foreach(var k in loadKeys){
            double x=r.N(k);
            if(!(x>=0))continue;
            bool cpu=k=="cpu",ram=k=="ramPct",io=k=="cpuWait",api=k=="apiAvg";
            double limit=cpu?90:ram?95:io?20:api?1000:85;
            double floor=cpu?50:ram?75:io?10:api?300:60;
            if(x<floor)continue;
            string Format(double v)=>api?Num(v," "+Tr("ms")):Percent(v);
            string title=(api?"API":Tr(cpu?"CPU":ram?"Memory":io?"I/O wait":"Database connections"))+" · "+Format(x);
            if(reference!=null){
                var values=UsualValues(reference,k);
                if(values.Length>=20){
                    double usual=Median(values),spread=Median(values.Select(v=>Math.Abs(v-usual)));
                    double margin=api?Math.Max(200,usual):cpu?25:io?8:15;
                    if(x-usual>=Math.Max(margin,5*spread))title+=" · "+Tr("Typical")+" "+Format(usual);
                    else if(x<limit)continue;
                }else if(x<limit)continue;
            }else if(x<limit)continue;
            string advice=io?Tr("Check disk operations"):api?Tr("Check service logs"):Tr("Check long transactions");
            if(cpu||ram){
                string field=cpu?"cpu":"mem";
                var top=r.Rows("processes").Where(p=>p.N(field)>0).OrderByDescending(p=>p.N(field)).FirstOrDefault();
                advice=Tr("Review processes");
                if(top!=null)advice+=" · "+top.S("name")+" "+(cpu?Percent(top.N(field)):Size(top.N(field)));
            }
            yield return new Finding(k,x>=limit?20:10,title,advice,io||cpu||ram?1:api?5:2);
        }
    }
    static readonly string[] loadKeys={"cpu","ramPct","cpuWait","connPct","apiAvg"};

    // Theil–Sen slope over half-hour medians. Ignore short pairs and capacity changes.
    static double DailyGrowth(Row current,List<Row> rows){
        var end=Stamp(current);
        if(!(current.N("disk")>0&&current.N("diskFree")>=0))return double.NaN;
        var points=rows.Where(r=>Stamp(r)<=end&&Stamp(r)>end.AddHours(-24)&&r.N("diskUsed")>=0)
            .OrderByDescending(Stamp).TakeWhile(r=>Math.Abs(r.N("disk")-current.N("disk"))<current.N("disk")*.001)
            .GroupBy(r=>(int)((end-Stamp(r)).TotalMinutes/30))
            .Where(g=>g.Select(r=>Stamp(r).Ticks/TimeSpan.TicksPerMinute).Distinct().Count()>=10)
            .Select(g=>new {hours=Median(g.Select(r=>(end-Stamp(r)).TotalHours)),used=Median(g.Select(r=>r.N("diskUsed")))})
            .ToArray();
        if(points.Length<12||points[0].hours>1||points.Last().hours-points[0].hours<6)return double.NaN;
        var slopes=new List<double>();
        foreach(var a in points)foreach(var b in points)
            if(b.hours-a.hours>=3)slopes.Add((a.used-b.used)*24/(b.hours-a.hours));
        return Median(slopes);
    }
    readonly Dictionary<string,DateTime> notified=new Dictionary<string,DateTime>();
    readonly Dictionary<string,int> streaks=new Dictionary<string,int>();
    void Signal(Row r,bool first,List<string> alerts){
        if(demo)return;
        if(first||!(r.N("dt")>0&&r.N("dt")<26))streaks.Clear();
        var issues=Findings(r,ReferenceMinutes(history,Stamp(r))).OrderByDescending(f=>f.Cost).ToList();
        foreach(var key in streaks.Keys.Where(k=>!issues.Any(i=>i.Id==k)).ToArray())streaks.Remove(key);
        var messages=new List<string>();
        foreach(var issue in issues){
            alerts.Add(issue.Title);
            int count=streaks.TryGetValue(issue.Id,out var n)?n+1:1;
            streaks[issue.Id]=count;
            if(count<3||IsActive&&IsVisible&&WindowState!=WindowState.Minimized)continue;
            string id=profile.LocalId+"|"+issue.Id;
            if(notified.TryGetValue(id,out var last)&&Stamp(r)-last<TimeSpan.FromHours(1))continue;
            notified[id]=Stamp(r);
            messages.Add(issue.Title);
        }
        if(messages.Count==0)return;
        tray.Visible=true;
        tray.ShowBalloonTip(6000,"Drako Monitor · "+(profile.Label!=""?profile.Label:profile.Host),
            string.Join("\n",messages),System.Windows.Forms.ToolTipIcon.Warning);
    }
    Row healthSource;
    int healthLanguage;
    List<Finding> healthIssues;
    double healthGrowth,healthTypical;
    UIElement SummaryLine(){
        // The health baseline and forecast depend on the sample, not the selected range.
        var sample=d;
        if(healthSource==sample&&healthLanguage==Loc.Index)return HealthCards(healthIssues,healthGrowth,healthTypical);
        var rows=new List<Row>(archive??history);
        int language=Loc.Index;
        List<Finding> findings=null;
        double growth=double.NaN,typical=double.NaN;
        void Prepare(){
            var reference=ReferenceMinutes(rows,Stamp(sample));
            findings=Findings(sample,reference).OrderByDescending(f=>f.Cost).ToList();
            growth=DailyGrowth(sample,rows);
            if(findings.Count==0){
                var cpu=UsualValues(reference,"cpu");
                if(cpu.Length>=20)typical=Median(cpu);
            }
        }
        UIElement Finish(){
            healthSource=sample;healthLanguage=language;healthIssues=findings;
            healthGrowth=growth;healthTypical=typical;
            return HealthCards(findings,growth,typical);
        }
        if(chartBatch==null){Prepare();return Finish();}
        var slot=new Border();
        chartBatch.Prepare.Add(Prepare);
        chartBatch.Finish.Add(()=>slot.Child=Finish());
        return slot;
    }
    UIElement HealthCards(List<Finding> issues,double growth,double typical){
        int score=Math.Max(0,100-issues.Sum(f=>f.Cost));
        var missing=new[]{"cpu","ramPct","diskPct"}.Where(k=>!(N(k)>=0)).ToArray();
        bool stale=!demo&&archive==null&&Stale(d);
        bool rated=!stale&&missing.Length==0;
        int band=score>75?3:score>50?2:score>25?1:0;
        string color=!rated?Muted:band==3?Teal:band==2?Blue:band==1?Amber:Red;
        var value=T(rated?score+" / 100":"—",25,color,true);
        value.Margin=new Thickness(0,3,0,4);
        var label=Stack(Heading(Tr("Server health"),null,13),value,
            WrapText(Tr(stale?"Waiting for the first sample…":rated?"Based on available metrics":"Missing core metrics"),12));
        UIElement body=label;
        if(rated){
            var pose=band==3?Pose.Cheer:band==2?Pose.Notes:band==1?Pose.Inspect:Pose.Hot;
            var art=new Viewbox{Child=Biskvit(pose,out _,color),Width=112,Height=94,
                Margin=new Thickness(4,-10,-8,-10),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
            var pair=Pair(label,art);
            pair.SizeChanged+=(s,e)=>art.Width=Math.Max(65,Math.Min(112,e.NewSize.Width*.30));
            body=pair;
        }
        var health=Card(body);
        double free=N("diskFree");
        string eta=double.IsNaN(growth)?Tr("Need 6 h of samples"):Tr("No sustained growth");
        if(free==0)eta=Tr("Low disk space");
        else if(growth>0){
            double days=free/growth;
            eta=Tr("Disk trend")+" "+(days>365?"> 365 "+Tr("d"):days<1?"≈ "+Duration(days*86400):"≈ "+Num(days," "+Tr("d"),"0.#"));
        }
        var disk=Card(Stack(Heading(Tr("Disk forecast"),"Disk",13),
            WrapText(eta,16,growth>0&&free/growth<7||free==0?Amber:Teal,true),
            WrapText(Tr("Available")+"  "+Size(free)+(double.IsNaN(growth)?"":"   ·   "+SignedSize(growth)+" / "+Tr("d")),13,Muted)));
        var details=Stack(Heading(Tr("Diagnostics"),"Server",13));
        if(issues.Count==0)details.Children.Add(WrapText(Tr(rated?"No threshold exceeded":"Missing core metrics"),14,Muted));
        if(issues.Count==0){
            details.Children.Add(WrapText(!double.IsNaN(typical)?Tr("Typical CPU")+" · "+Percent(typical):Tr("Learning baseline"),13,Muted));
        }
        foreach(var f in issues){
            details.Children.Add(WrapText("−"+f.Cost+"   "+f.Title,14,f.Cost>=25?Red:Amber,true));
            details.Children.Add(WrapText(f.Advice,13,Muted));
        }
        if(issues.Count>0){
            var links=new System.Windows.Controls.WrapPanel();
            foreach(int tab in issues.Select(x=>x.Page).Where(x=>x>0&&!(archive!=null&&x>2)).Distinct().Take(2))
                links.Children.Add(Btn(tabs[tab]+"  ›",()=>SelectPage(tab)));
            links.Margin=new Thickness(0,6,0,0);details.Children.Add(links);
        }
        return Columns(3,health,Card(details),disk);
    }
}
