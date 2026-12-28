using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    MonitorMcp mcpHost;
    Action mcpFailed;
    string mcpProfile="",mcpKey="",runId="";
    bool agentRun,mcpLoad;
    DateTime nextAgentRun;
    const string McpRegistry=@"Software\DrakoMonitor\MCP";
    readonly List<(string id,object info,Lazy<Task<string>> source)> reports=new List<(string,object,Lazy<Task<string>>)>();
    string GrantName(){
        using var hash=SHA256.Create();
        var fields=new[]{profile.CachePath(),profile.LocalId,profile.Key,profile.Client};
        return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n",fields)))).Replace("-","");
    }
    void BindMcpProfile(){
        if(demo||Profile.FirstRun)return;
        string id=GrantName();
        if(id==mcpProfile)return;
        mcpHost?.Dispose();mcpHost=null;mcpKey="";mcpLoad=false;
        showRunHistory=false;runBefore=runAfter=null;mcpProfile=id;reports.Clear();reportStats.Clear();reportTimelines.Clear();savedFiles.Clear();detailRead=null;detailPath=null;
        if(profile.Host=="")return;
        reportReads=RestoreReports(id);updateReads=RestoreUpdates(id);
        try{
            using var registry=Registry.CurrentUser.OpenSubKey(McpRegistry);
            if(registry?.GetValue(id) is byte[] data){
                var saved=ProtectedData.Unprotect(data,Encoding.UTF8.GetBytes(id),DataProtectionScope.CurrentUser);
                if(saved.Length==33)StartMcp(Convert.ToBase64String(saved,1,32),saved[0]==1);
            }
        }catch(Exception){Note(Tr("Mcp.error"));}
    }
    void StartMcp(string key,bool load){
        var scope=mcpProfile;
        mcpHost=new MonitorMcp(key,(call,token)=>Dispatcher.InvokeAsync(()=>McpCall(call,scope,key),
            System.Windows.Threading.DispatcherPriority.Normal,token).Task.Unwrap(),host=>Dispatcher.BeginInvoke(new Action(()=>{
                if(mcpHost!=host)return;
                mcpHost=null;mcpKey="";mcpLoad=false;
                ResetAgentMaintenance();mcpFailed?.Invoke();Note(Tr("Mcp.error"));
            })));
        mcpKey=key;mcpLoad=load;
    }
    void SetMcp(bool enabled,bool load){
        using var registry=Registry.CurrentUser.CreateSubKey(McpRegistry);
        if(!enabled){
            logSnapshots.Clear();ResetAgentMaintenance();
            registry.DeleteValue(mcpProfile,false);
            // Disabling the transport does not erase local measurement history.
            mcpHost?.Dispose();mcpHost=null;mcpKey="";mcpLoad=false;
        }else{
            var data=new byte[33];
            if(mcpHost==null){using var rng=RandomNumberGenerator.Create();rng.GetBytes(data);}
            else Convert.FromBase64String(mcpKey).CopyTo(data,1);
            data[0]=(byte)(load?1:0);
            var blob=ProtectedData.Protect(data,Encoding.UTF8.GetBytes(mcpProfile),DataProtectionScope.CurrentUser);
            bool created=mcpHost==null;
            if(created)StartMcp(Convert.ToBase64String(data,1,32),load);
            try{registry.SetValue(mcpProfile,blob,RegistryValueKind.Binary);mcpLoad=load;}
            catch{if(created){mcpHost.Dispose();mcpHost=null;mcpKey="";mcpLoad=false;}throw;}
        }
        if(!mcpLoad&&agentRun&&BenchmarkActive)StopBenchmark();
    }
    static void PairingButton(Button button,bool power,bool ignite,bool copied=false){
        bool animate=SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
        bool color=power&&!SystemParameters.HighContrast;
        var box=new Grid{Height=48,ClipToBounds=true,IsHitTestVisible=false};
        box.SizeChanged+=(s,e)=>box.Clip=new RectangleGeometry(new Rect(e.NewSize),11,11);
        button.Height=48;button.Padding=new Thickness(0);
        button.Background=Paint("#D9F4ED");
        if(color){
            var gradient=new LinearGradientBrush{StartPoint=new Point(0,.2),EndPoint=new Point(1,.8)};
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(90,228,202),0));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(137,232,235),.39));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(172,208,255),.69));
            gradient.GradientStops.Add(new GradientStop(Color.FromRgb(192,164,255),1));
            var surface=new Border{Background=gradient,CornerRadius=new CornerRadius(11)};
            box.Children.Add(surface);
            if(ignite&&animate)surface.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(440)));
            foreach(bool left in new[]{true,false}){
                var waves=new Grid{Width=152,HorizontalAlignment=left?HorizontalAlignment.Left:HorizontalAlignment.Right};
                var mask=new LinearGradientBrush(Colors.White,Colors.Transparent,0);
                mask.GradientStops.Insert(1,new GradientStop(Colors.White,.38));
                waves.OpacityMask=mask;
                var shift=new TranslateTransform();
                waves.RenderTransformOrigin=new Point(.5,.5);
                waves.RenderTransform=new TransformGroup{Children={new ScaleTransform(left?1:-1,left?1:-1),shift}};
                var curve=Geometry.Parse("M-10 36 C28 46 43 -13 85 14 S124 57 168 21");
                curve.Freeze();
                for(int i=0;i<6;i++){
                    var path=new System.Windows.Shapes.Path{Data=curve,Stroke=Brushes.White,Opacity=.57-.055*i,
                        StrokeThickness=i==0?1.8:1,RenderTransform=new TranslateTransform(0,i*5-7)};
                    waves.Children.Add(path);
                }
                box.SizeChanged+=(s,e)=>waves.Visibility=e.NewSize.Width>=500?Visibility.Visible:Visibility.Collapsed;
                box.Children.Add(waves);
                if(ignite&&animate){
                    var ease=new CubicEase{EasingMode=EasingMode.EaseOut};
                    shift.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(left?86:-86,0,TimeSpan.FromMilliseconds(1120)){EasingFunction=ease});
                    waves.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(760)));
                }
            }
        }
        string ink=color?"#12253E":Teal;
        var center=Line();center.HorizontalAlignment=HorizontalAlignment.Center;
        var mark=Symbol(copied?"mcp-ok":"report-copy",21,ink);
        mark.Margin=new Thickness(0,0,10,0);
        center.Children.Add(mark);
        center.Children.Add(T(Tr(copied?"Bench.copied":"Mcp.copy"),14,ink,true));
        box.Children.Add(center);
        button.Content=box;
        System.Windows.Automation.AutomationProperties.SetName(button,Tr("Mcp.copy"));
        if(copied){
            var restore=new DoubleAnimation(1,1,TimeSpan.FromMilliseconds(1350));
            restore.Completed+=(s,e)=>{if(button.Content==box)PairingButton(button,power,false);};
            box.BeginAnimation(OpacityProperty,restore);
        }
    }
    UIElement McpSettings(){
        if(profile.Host=="")return WrapText(Tr("Set up SSH"),14);
        var access=Switch(Tr("Mcp.read"),mcpHost!=null,Tr("Mcp.scope"));
        var load=Switch(Tr("Mcp.load"),mcpLoad,Tr("Mcp.warning"));
        var status=WrapText("",14,Teal,true);
        Button copy=null;
        copy=Btn("",()=>{
            try{
                if(mcpHost==null)return;
                var config=new{mcpServers=new{drako_monitor=new{command=Assembly.GetExecutingAssembly().Location,
                    args=new[]{"--mcp"},env=new{DRAKO_MONITOR_PAIR=Convert.ToBase64String(ProtectedData.Protect(Convert.FromBase64String(mcpKey),null,DataProtectionScope.CurrentUser))}}}};
                Clipboard.SetText(new JavaScriptSerializer().Serialize(config));
                PairingButton(copy,mcpLoad,false,true);
            }catch{status.Text=Tr("Mcp.error");}
        },true,stretch:true,radius:11);
        bool updating=false;
        void Sync(bool error,bool ignite=false){
            updating=true;
            access.IsChecked=mcpHost!=null;copy.IsEnabled=mcpHost!=null;
            PairingButton(copy,mcpLoad,ignite);
            load.IsChecked=mcpLoad;
            status.Text=error?Tr("Mcp.error"):Tr(mcpHost==null?"Disabled":"Enabled");
            updating=false;
        }
        void Update(object sender,RoutedEventArgs args){
            if(updating)return;
            bool ignite=sender==load&&load.IsChecked==true;
            try{SetMcp(access.IsChecked==true||ignite,load.IsChecked==true);Sync(false,ignite);}
            catch{Sync(true);}
        }
        Sync(false);OnSwitch(access,Update);OnSwitch(load,Update);
        var title=Pair(WrapText(profile.Label==""?profile.Host:profile.Label,15,Ink,true),status);
        title.Margin=new Thickness(0,0,0,10);
        var help=WrapText(Tr("Mcp.help"),14);
        help.Margin=new Thickness(0,12,0,12);
        var content=Stack(title,access,load,
            WrapText(Tr("Mcp.privacy"),14,Amber),help,copy);
        content.Loaded+=(s,e)=>mcpFailed=()=>Sync(true);
        content.Unloaded+=(s,e)=>mcpFailed=null;
        return content;
    }
    void RememberReport(){
        var peakCpu=benchSamples.Where(s=>s.N("cpu")>=0).OrderByDescending(s=>s.N("cpu")).FirstOrDefault();
        var peakRam=benchSamples.Where(s=>s.N("ramPct")>=0).OrderByDescending(s=>s.N("ramPct")).FirstOrDefault();
        double zero=benchSamples.FirstOrDefault().N("time");
        var info=new{cpuPeakPct=Finite(peakCpu.N("cpu")),cpuPeakAtSec=Finite(peakCpu.N("time")-zero),
            memoryPeakPct=Finite(peakRam.N("ramPct")),memoryPeakAtSec=Finite(peakRam.N("time")-zero),snapshotUtc=DateTime.UtcNow.ToString("O"),stale=false,runId,startedUtc=benchOrigin.ToString("O"),scenario=MonitorMcp.Profiles[runMix],
            actions=runSize,seconds=runSeconds,complete=BenchmarkComplete,byAgent=agentRun,timesAverageLoad=Finite(benchSteps.FirstOrDefault(s=>s.N("clients")==16).N("factor"))};
        // Materialize the text and second buckets once, without holding onto the original samples.
        _=reportSource.Value;
        reports.Insert(0,(runId,info,reportSource));
        if(!showRunHistory)runBefore=runAfter=null;
        reportStats[runId]=ReportStats();
        reportStats[runId]["startedUtc"]=info.startedUtc;
        reportTimelines[runId]=currentTimeline;
        SaveReport(mcpProfile,runId,info,reportStats[runId],reportSource.Value,currentTimeline);
        if(reports.Count>ReportLimit){savedFiles.Remove(reports[ReportLimit].id);reportStats.Remove(reports[ReportLimit].id);reportTimelines.Remove(reports[ReportLimit].id);reports.RemoveAt(ReportLimit);}
    }
    async Task<string> McpCall(Row call,string scope,string key){
        bool Allowed()=>!quitting&&mcpHost!=null&&key==mcpKey&&scope==mcpProfile&&scope==GrantName();
        if(!Allowed())return "Error: Access revoked.";
        var json=new JavaScriptSerializer();
        Row args=call.TryGetValue("arguments",out var a)?a as Row:new Row();
        if(args==null)return "Error: Expected an arguments object.";
        bool Only(params string[] keys)=>args.Keys.All(k=>keys.Contains(k));
        int Number(string k,int missing=-1)=>args.TryGetValue(k,out var n)?n is int i?i:-1:missing;
        if(call.S("name")=="monitor_timeline"||call.S("name")=="monitor_reports"||call.S("name")=="monitor_report"||args.ContainsKey("beforeRunId")||args.ContainsKey("afterRunId")){
            await reportReads;
            if(!Allowed())return "Error: Connection changed.";
        }
        switch(call.S("name")){
            case "monitor_update_reports" when Only("snapshotId","offset"):
                await updateReads;
                return Allowed()?UpdateHistoryReply(args.S("snapshotId"),Number("offset",0)):"Error: Access revoked.";
            case "monitor_ubuntu" when Only("offset","snapshotId"):
            case "monitor_updates" when Only("offset","snapshotId"):
                return await AgentInventory(call.S("name")=="monitor_ubuntu",Number("offset",0),args.S("snapshotId"),Allowed);
            case "monitor_maintenance_request" when Only("action","selection"):
                return AgentRequest(args.S("action"),args.S("selection"));
            case "monitor_maintenance_status" when Only():return AgentStatus();
            case "monitor_status" when Only():
                bool connected=feed.Live&&!fresh&&!feed.Stopping;
                var row=BenchmarkActive?benchSamples.LastOrDefault():connected?latestRow:null;
                object Metric(string k)=>double.IsNaN(row.N(k))?null:(object)row.N(k);
                return json.Serialize(new{snapshotUtc=StampUtc(row),stale=Stale(row),connected,allowTests=mcpLoad,ready=SafeLoad&&BenchReady&&!BenchmarkActive&&mcpLoad&&DateTime.UtcNow>=nextAgentRun,
                    state=benchState==""?"idle":benchState,runId,byAgent=agentRun,completedStages=benchSteps.Count+(burstResult!=null?1:0),
                    sampleUtc=row!=null&&row.TryGetValue("timestamp",out var t)&&t is DateTime dt?dt.ToString("O"):null,
                    cpuPct=Metric("cpu"),memoryPct=Metric("ramPct"),diskUsedPct=Metric("diskPct"),diskBusyPct=Metric("ioBusy"),
                    ioWaitPct=Metric("cpuWait"),availableBytes=Metric("avail"),diskFreeBytes=Metric("diskFree"),
                    readBytesSec=Metric("rdRate"),writeBytesSec=Metric("wrRate"),rxBytesSec=Metric("rxRate"),txBytesSec=Metric("txRate"),
                    preparing=BenchmarkActive&&prepStep!=""?prepStep:null,failure=benchState=="failed"&&benchReason!=""?benchReason:null,testActionsSec=Metric("aps"),testTimesAverage=Metric("factor"),testP95ms=Metric("latency"),activeDbSessions=Metric("active"),waitingLocks=Metric("waiting"),
                    sessions=SessionCounts(connected?latestRow:null),sessionsUtc=connected?StampUtc(latestRow):null,
                    sessionsStale=!connected||Stale(latestRow),reportArchiveWarning,reportArchiveLoading=!reportReads.IsCompleted,reportSavePending=!reportWrites.IsCompleted||!updateWrites.IsCompleted});
            case "monitor_db_budget" when Only("offset"):
            case "monitor_query_cpu" when Only("offset"):
            case "monitor_regressions" when Only("releaseIndex","offset"):
            case "monitor_overhead" when Only("periodMinutes","offset"):
                return AuditCall(call.S("name"),args,json);
            case "monitor_errors" when Only("hours","level","firewall","offset","snapshotId"):
            case "monitor_ssh_logins" when Only("offset"):
            case "monitor_docker_logs" when Only("container","level","offset","snapshotId","sinceUtc","untilUtc"):
                var session=opsSession;
                var logs=await ReadMcpLogs(call.S("name"),args,json,session);
                return Allowed()&&session==opsSession?logs:"Error: Connection changed.";
            case "monitor_history" when Only("periodMinutes","endUtc","stepSeconds","offset"):
                var source=cache;
                string pageResult=await HistoryPage(args,json,source);
                return Allowed()&&source==cache?pageResult:"Error: Connection changed.";
            case "monitor_timeline" when Only("runId","offset"):{
                string id=args.S("runId");
                if(!reportStats.ContainsKey(id))return "Error: Unknown report. Use monitor_reports.";
                var seconds=reportTimelines.TryGetValue(id,out var timeline)?await timeline:(await SavedDetails(id))?.Rows("timeline").ToArray();
                if(seconds==null)return "Error: Report unavailable.";
                if(!Allowed()||!reportStats.ContainsKey(id))return "Error: Access revoked.";
                int index=Number("offset",0);
                if(index<0||index>seconds.Length)return "Error: Invalid offset.";
                return json.Serialize(new{runId=id,snapshotUtc=reportStats[id]["snapshotUtc"],stale=false,
                    total=seconds.Length,items=seconds.Skip(index).Take(20).ToArray(),nextOffset=index+20<seconds.Length?(int?)(index+20):null});
            }
            case "monitor_reports" when Only("offset"):return json.Serialize(reports.Skip(Math.Max(0,Number("offset",0))).Take(20).Select(r=>r.info).ToArray());
            case "monitor_report" when Only("runId","offset"):
                var report=reports.FirstOrDefault(r=>r.id==args.S("runId"));
                if(report.id==null)return "Error: Unknown report. Use monitor_reports.";
                int offset=Number("offset",0);
                string text=report.source!=null?await report.source.Value:(await SavedDetails(report.id)).S("text");
                if(string.IsNullOrEmpty(text))return "Error: Report unavailable.";
                if(!Allowed()||!reportStats.ContainsKey(report.id))return "Error: Access revoked.";
                if(offset<0||offset>=text.Length)return "Error: Invalid offset.";
                int end=Math.Min(text.Length,offset+16000);
                if(end<text.Length){int line=text.LastIndexOf('\n',end-1,end-offset);if(line>=offset)end=line+1;}
                return json.Serialize(new{snapshotUtc=reportStats[report.id]["snapshotUtc"],stale=false,offset,nextOffset=end<text.Length?(int?)end:null,text=text.Substring(offset,end-offset)});
            case "monitor_start" when Only("scenario","actions","seconds"):
                if(!mcpLoad)return "Error: Test permission is disabled.";
                if(DateTime.UtcNow<nextAgentRun)return "Error: Cooldown until "+nextAgentRun.ToString("O");
                if(!SafeLoad)return "Error: Missing, stale or busy server metrics.";
                int mix=Array.IndexOf(MonitorMcp.Profiles,args.S("scenario"));
                if(!StartBenchmark(mix,Number("actions"),Number("seconds"),true))return "Error: Check scenario, actions, seconds and monitor_status. Only one test can run.";
                nextAgentRun=DateTime.UtcNow.AddMinutes(5);
                return json.Serialize(new{snapshotUtc=DateTime.UtcNow.ToString("O"),stale=false,runId,state=benchState});
            case "monitor_cancel" when Only("runId"):
                if(!mcpLoad||!BenchmarkActive||!agentRun||args.S("runId")!=runId)return "Error: No matching MCP test.";
                StopBenchmark();return json.Serialize(new{snapshotUtc=DateTime.UtcNow.ToString("O"),stale=false,runId,state=benchState});
            case "monitor_compare" when Only("periodMinutes","beforeStartUtc","beforeEndUtc","afterStartUtc","afterEndUtc","queryId","offset")&&
                (args.ContainsKey("beforeStartUtc")||args.ContainsKey("afterStartUtc")||args.ContainsKey("beforeEndUtc")||args.ContainsKey("afterEndUtc")||
                (!new[]{5,60,1440}.Contains(Number("periodMinutes",60)))):
                string reply=await ArchiveCall(args,json);
                return Allowed()?reply:"Error: Access revoked.";
            default:return DiagnosticCall(call.S("name"),args,json);
        }
    }
}
