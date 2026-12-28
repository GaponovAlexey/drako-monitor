using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Row=System.Collections.Generic.Dictionary<string,object>;

// Public preview. Never reads profiles or history, starts SSH or requests a provider report.
partial class MonitorWindow {
    static bool demo,screenshots;
    void LoadDemo(){
        toggle.Visibility=clear.Visibility=Visibility.Collapsed;
        server.Text="atlas.example  /  PostgreSQL 16";
        info.Text=Loc.Tr("Demo data");info.Foreground=Paint(Teal);
        var end=DateTime.UtcNow.AddSeconds(-10);
        var rng=new Random(128);
        const double gb=1073741824,mb=1048576;
        for(int i=0;i<=90;i++){
            double wave=Math.Pow(Math.Sin(i*.085),6),traffic=wave+.4*rng.NextDouble();
            double used=(50.8+i*.008+Math.Sin(i/5.0)*.03+(i>=38?1.1:0)-(i>=72?.62:0))*gb;
            var r=new Row{
                {"timestamp",end.AddSeconds((i-90)*10)},{"time",i},{"dbState","ok"},{"database","catalog"},
                {"cpu",11+32*traffic+5*Math.Sin(i*.42)},{"cpuWait",1+3*wave},{"cores",8},{"load1",1.37},{"load5",1.12},{"load15",.94},
                {"ram",16*gb},{"busyRam",(6.5+traffic)*gb},{"avail",(9.5-traffic)*gb},{"ramPct",(6.5+traffic)*6.25},
                {"logBytes",(340+i)*mb},{"cacheBytes",(i<72?840:220)*mb},{"backupBytes",(i<38?0:1.1*gb)},{"disk",160*gb},{"diskUsed",used},{"diskFree",158*gb-used},{"diskPct",used*100/(160*gb)},{"up",273166},{"opsRate",88},{"tasks",185},
                {"rxRate",mb*(.4+traffic)},{"txRate",mb*(.7+traffic*2+rng.NextDouble())},{"rdRate",mb*(.1+wave*.7+rng.NextDouble()*.28)},
                {"wrRate",mb*(traffic+Math.Pow(Math.Cos(i*.19),12)+(i==38?112:0))},{"clients",15+Math.Round(12*traffic)},{"active",2+Math.Round(4*wave)},
                {"clusterClients",31},{"limit",100},{"connPct",31},{"dbSize",(8.62+i*.00065+(i>=58?.0215:0))*gb},{"tablesN",84},{"cache",99.4},{"waiting",0},
                {"commitsRate",58+traffic*44},{"rollsRate",rng.NextDouble()},{"tps",58+traffic*44},{"writeRows",traffic*100},{"deletedRate",wave*12},
                {"walRate",traffic*mb},{"tempRate",wave*156000},{"rps",50+traffic*38},{"intervalCache",99.4-wave*1.2},{"hitsRate",320+traffic*870},{"readsRate",8+wave*30},{"apiAvg",34+traffic*26},{"apiPeak",80+wave*145},{"apiTimingVersion",1},{"apiSlow",0},{"ioBusy",12+15*traffic},{"http",510},{"bad",1},{"error",0},{"took",74},
                {"live",2741013},{"dead",7215},{"qcount",392},{"calls",172942},{"execMs",421919},{"qAge",78210},
                {"nginx","active"},{"postgres","active"},{"backup","active"},{"backupResult","success"},{"archiveAge",735},
                {"idle",12},{"idleTx",0},{"pgVersion",160004},{"pgUp",259800},{"accepted",3},{"failed",1}
            };
            history.Add(History.Compact(r));latestRow=r;
        }
        var tables=new[]{"events","order_items","products","orders","invoices","customers","regions","tags"}.Select((name,i)=>
            new Row{{"name","public."+name},{"bytes",mb*2412/(i+1)},{"idx",mb*377/(i+1)},{"live",1000000/(i+1)},
                {"reads",43+i*7+14720/(i+1)},{"recent",100/(i+1)},{"writes",3000/(i+1)},{"dead",2500/(i+1)},{"scans",43+i*7},{"indexes",14720/(i+1)},{"age",224+i*560}}).ToArray();
        latestRow["tables"]=tables;latestRow["tablesN"]=tables.Length;
        latestRow["queries"]=Enumerable.Range(1,8).Select(i=>new Row{{"id",(91872542159L+i*3928347).ToString()},
            {"calls",16102/i},{"ms",100241/i},{"avg",6.23},{"peak",120-i*8},{"rows",87212/i}}).ToArray();
        latestRow["containers"]=new[]{"api","worker","proxy","scheduler"}.Select((name,i)=>new Row{
            {"name",name},{"status","running"},{"cpu",13.7/(i+1)},{"mem",720*mb/(i+1)},{"restarts",0}}).ToArray();
        latestRow["fwAt"]=new DateTimeOffset(end).ToUnixTimeSeconds();
        latestRow["ufw"]="on";latestRow["fwRules"]="22/TCP   ·   80/TCP   ·   443/TCP";
        latestRow["fwPorts"]="22/TCP (sshd)   ·   80/TCP (nginx)   ·   443/TCP (nginx)";
        latestRow["fwAttempts"]=87;latestRow["fwUdp"]=14;latestRow["fwPackets"]=129;
        latestRow["fwSources"]=Enumerable.Range(1,16).Select(i=>new Row{
            {"address","192.0.2."+i},{"country",new[]{"CA","PL","DE","US"}[i%4]},
            {"proto",i==2?"UDP":"TCP"},{"port",i==2?"53":i%2==1?"8080":"445"},
            {"at",new DateTimeOffset(end.AddMinutes(-i)).ToUnixTimeSeconds()},
            {"attempts",i==2?0:i==1?17:5},{"packets",i==1?17:i==2?14:7}}).ToArray();
        latestRow["logins"]=new[]{"192.0.2.19","198.51.100.40","203.0.113.75"}.Select((ip,i)=>new Row{
            {"at",new DateTimeOffset(end.AddMinutes(-16-i*53)).ToUnixTimeSeconds()},{"address",ip},
            {"user",i==1?"deploy":"ops"},{"method","publickey"},{"current",i==0?1:0},
            {"device",i==1?"MacBook Pro":"—"},{"region",new[]{"Toronto, ON, CA","London, GB","—"}[i]}}).ToArray();
        var now=new DateTimeOffset(end).ToUnixTimeSeconds();
        latestRow["copyAt"]=now-3220;latestRow["certUntil"]=now+64*86400;
        latestRow["minuteAt"]=now-40;latestRow["minutePg"]=1;latestRow["updates"]=3;
        latestRow["securityUpdates"]=0;latestRow["copies"]=7;latestRow["copySize"]=5.3*gb;
        latestRow["repoStatus"]=0;latestRow["archiveBad"]=0;latestRow["healthMs"]=37;
        for(int j=0;j<320;j++){
            var hour=DateTime.Today.AddHours(DateTime.Now.Hour-j);
            double busy=Math.Pow(Math.Sin(hour.Hour*.105),4)*(.68+.32*rng.NextDouble());
            buckets[hour]=new[]{8+busy*74,31+busy*34,12+busy*85,mb*(.3+busy*7)};
        }
        int k=0;
        foreach(var source in (Row[])latestRow["fwSources"]){
            int city=k++%4;
            source["lat"]=new[]{52.2,52.5,40.7,43.6}[city];
            source["lon"]=new[]{21,13.4,-74,-79.4}[city];
        }
        var login=((Row[])latestRow["logins"])[1];login["lat"]=51.5;login["lon"]=-.12;
        var queries=(Row[])latestRow["queries"];
        for(int i=0;i<queries.Length;i++){
            var q=queries[i];q["relation"]=tables[i]["name"];
            q["op"]=new[]{"select","insert","update","with"}[i%4];
            double avg=new[]{124.3,36.2,8.7,5.8,142.5,61.4,4.8,14.2}[i];
            structures[(string)q["id"]]=new[]{"SELECT ? FROM ? WHERE ? = ?","INSERT INTO ? (?) VALUES (?)","UPDATE ? SET ? = ? WHERE ? = ?","WITH ? AS (SELECT ? FROM ?) SELECT ? FROM ?"}[i%4];
            q["avg"]=avg;q["peak"]=avg*3.4;q["calls"]=(int)((double)(int)q["ms"]/avg)+1;
            q["ms"]=(int)q["calls"]*avg;q["spill"]=i==3?8*mb:0;
        }
        latestRow["processes"]=new[]{"postgres","api","nginx"}.Select((name,i)=>new Row{
            {"name",name},{"count",8-i*3},{"mem",mb*680/(i+1)},{"cpu",34.8/(i+1)}}).ToArray();
        latestRow["unused"]=new[]{new Row{{"relation","public.events"},{"name","events_region_idx"},{"bytes",18*mb}}};
        latestRow["statsSince"]=now-78210;
        foreach(var item in new Row{{"buffers",4*gb},{"imageBytes",3.2*gb},{"buildBytes",403*mb},{"steal",.2},
            {"swapUsed",0},{"swap",2*gb},{"rx",23*gb},{"tx",31*gb},{"wr",44*gb},{"drops",0},{"checkpoints",86},
            {"forced",2},{"vacuum",1},{"locks",0},{"replicas",1},{"returnedRate",2470},{"fetchedRate",335},
            {"insertedRate",18},{"updatedRate",35},{"files",4},{"oldest",2},{"longest",1},{"deadlocks",0},{"sessionsLost",0}})latestRow[item.Key]=item.Value;
        latestRow["qcount"]=queries.Length;latestRow["calls"]=queries.Sum(x=>(int)x["calls"]);
        double total=queries.Sum(x=>(double)x["ms"]);
        latestRow["execMs"]=total;latestRow["slowN"]=queries.Count(SlowQuery);
        latestRow["slowShare"]=100*queries.Where(SlowQuery).Sum(x=>(double)x["ms"])/total;
        for(int i=15;i>0;i--){
            var start=end.AddMinutes(-i);
            intervals.Add(new Interval{from=start,to=start.AddMinutes(1),values=queries.Select((q,k)=>{
                double calls=1+(k*11+i*3)%31,avg=(double)q["avg"];
                return new Delta{id=(string)q["id"],calls=calls,ms=calls*avg,rows=calls*2,peak=avg*2,upper=avg*2};
            }).ToArray()});
        }
        if(screenshots)DemoBenchmark(end,rng,mb);
        period=15;
        Menu();Note("");ShowPage(true);
        if(screenshots)Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(ExportDemo));
    }
    void DemoBenchmark(DateTime end,Random rng,double mb){
        runMix=chosenMix=0;benchState="done";benchOrigin=end.AddSeconds(-12);
        for(int j=0;j<4;j++){
            int clients=new[]{1,4,8,16}[j],speed=new[]{140,630,2940,4200}[j];
            double delay=new[]{3.1,3.8,9.6,24.5}[j],target=new[]{10,45,210,300}[j];
            benchSteps.Add(new Row{{"clients",clients},{"span",3},{"actions",speed*3},{"aps",speed},
                {"qps",speed},{"mean",delay*.42},{"p95",delay},{"peak",delay*5},{"target",j==3?0:target},{"factor",target},{"errors",0}});
            for(int i=0;i<30;i++){
                double t=j*3+i*.1,noise=rng.NextDouble(),aps=speed*(.92+noise*.16);
                var point=new Row{{"time",t},{"timestamp",benchOrigin.AddSeconds(t)},{"clients",clients},
                    {"aps",aps},{"qps",aps},{"latency",delay*(1.18-noise*.36)},
                    {"cpu",new[]{6,19,63,91}[j]+noise*7},{"cpuWait",noise*2},{"ramPct",39+t*.6},
                    {"ioBusy",13+j*6+noise*8},{"rdRate",noise*mb},{"wrRate",mb*(j+noise*4+(i==6?22:0))},
                    {"rxRate",noise*28000},{"txRate",(noise+j)*45000}};
                loadSamples.Add(point);benchSamples.Add(point);
            }
        }
        benchPlan=new Row{{"coverage",97.2},{"statements",164},{"days",6.5}};
        burstResult=new Row{{"actions",1000},{"clients",16},{"span",.24},{"mean",118},{"p95",226},{"peak",240},{"aps",4170},{"errors",0},{"mix",0}};
        burstHistory.Add(burstResult);
    }
    void ExportDemo(){
        var folder=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots");
        Directory.CreateDirectory(folder);
        if(Directory.GetFiles(folder,"*.png").Length>0){MessageBox.Show("Choose an empty screenshots folder before exporting.","Drako Monitor");Close();return;}
        string[] names={"overview","server","postgresql","tables","queries","services","security","vpn","reliability","stress-test","terminal","error-log","docker"};
        var surface=new System.Windows.Controls.Canvas();
        windowStage.Children.Remove(root);
        windowStage.Children.Add(surface);
        surface.Children.Add(root);root.Width=1480;
        for(int i=0;i<names.Length;i++){
            root.Height=1000;
            page=i;Menu();ShowPage(true);root.UpdateLayout();
            double height=Math.Ceiling(root.ActualHeight+body.ExtentHeight-body.ViewportHeight);
            root.Height=height;

            root.UpdateLayout();
            var image=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
            using(var f=File.Open(System.IO.Path.Combine(folder,names[i]+".png"),FileMode.CreateNew))png.Save(f);
        }
        Close();
    }
}
