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
        var end=new DateTime(2026,6,8,14,30,0,DateTimeKind.Local).ToUniversalTime();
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
                {"walRate",traffic*mb},{"tempRate",wave*156000},{"rps",51},{"http",510},{"bad",1},{"error",0},{"took",74},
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
        Menu();Note("");ShowPage(true);
        if(screenshots)Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(ExportDemo));
    }
    void ExportDemo(){
        var folder=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"screenshots");
        Directory.CreateDirectory(folder);
        if(Directory.GetFiles(folder,"*.png").Length>0){MessageBox.Show("Choose an empty screenshots folder before exporting.","Drako Monitor");Close();return;}
        string[] names={"overview","server","postgresql","tables","queries","services","security","vpn"};
        foreach(int i in new[]{0,1,2,3,4,5,6,7}){
            page=i;Menu();ShowPage(true);root.UpdateLayout();
            var image=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(root);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
            using(var f=File.Open(System.IO.Path.Combine(folder,names[i]+".png"),FileMode.CreateNew))png.Save(f);
        }
        Close();
    }
}
