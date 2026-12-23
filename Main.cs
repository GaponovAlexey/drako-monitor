using static Loc;
using Forms=System.Windows.Forms;
using System;
using System.IO;
using System.Threading;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Collections.Generic;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;
[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly:AssemblyTitle("Drako Monitor")]
[assembly:AssemblyProduct("Drako Monitor")]
[assembly:AssemblyCompany("Drako")]
[assembly:AssemblyDescription("VPS and PostgreSQL monitoring")]
[assembly:AssemblyVersion("1.79.0.0")]
[assembly:AssemblyFileVersion("1.79.0.0")]

partial class MonitorWindow : Window {
    readonly Feed feed;
    int page=0,period=15;
    Profile profile=Profile.Load();
    History cache;
    readonly TextBlock server=T("",12,Muted),storeState=T("",12,Muted);
    readonly Button settings,backDay,nextDay,clear;
    DateTime? archiveDay;
    bool closeReady;
    string[] descriptions=>new[]{
        Tr("Select a point on the disk chart to compare it with the previous sample."),
        Tr("CPU, memory, disk, network traffic and the busiest processes."),
        Tr("Database connections, activity and locks. Cache hits show reads served from memory."),
        Tr("Sort by column or search by name. Updated every two minutes."),
        Tr("Query overview"),
        Tr("Services, HTTP errors and containers. 100% CPU equals one core."),
        Tr("SSH logins and failures over 24 hours. Traffic spikes and provider events are counted separately."),
        Tr("Choose an exit server for this PC. SSH monitoring runs separately."),Tr("Server history")+"   ·   TLS   ·   pgBackRest   ·   API",Tr("Bench.scope"),Tr("Ops.shellHint"),Tr("Ops.logHint"),Tr("Ops.dockerHint")
    };
    string[] tabs=>new[]{Tr("Overview"),Tr("Server"),"PostgreSQL",Tr("Tables"),Tr("Queries"),Tr("Services"),Tr("Security"),"VPN",Tr("Reliability"),Tr("Stress test"),Tr("Ops.shell"),Tr("Ops.journal"),"Docker"};
    readonly TextBlock info=T("",13,Teal,true),message=T("",13,Amber,true);
    readonly WrapPanel nav=new WrapPanel();
    readonly StackPanel ranges=Line();
    readonly TextBlock description=WrapText("",13);
    string connectError="";
    readonly ScrollViewer body=Scroller();
    readonly DockPanel root=new DockPanel();
    readonly Button toggle;
    bool fresh,saveAfterLogin;
    [STAThread] public static void Main(string[] args){
        if(args.Length==1&&args[0]=="--mcp"){MonitorMcp.Stdio();return;}
        if(args.Length>0&&args[0]=="--vpn-service"){
            Environment.ExitCode=Vpn.Configure(args);return;
        }
        demo=args.Contains("--demo");
        startup=args.Contains("--startup")&&!demo&&!args.Contains("--first-run");
        if(startup&&!StartupEnabled())return;
        screenshots=demo&&args.Contains("--screenshots");
        Loc.Init(args.FirstOrDefault(a=>a.StartsWith("--lang="))?.Substring(7));
        string id=demo?"DrakoMonitorDemo":"DrakoMonitorPortableV1";
        // The launcher can have a different file name (download or USB copy).
        // Wait for a real window handle if a double-click races the first launch.
        using(var shown=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\"+id+".Shown"))
        using(var guard=new Mutex(true,@"Local\"+id,out bool first)){
            if(!first){
                if(!startup&&shown.WaitOne(TimeSpan.FromSeconds(5)))BringBack(id);
                return;
            }
            shown.Reset();
            Profile.FirstRun=demo||args.Contains("--first-run");
            var app=new Application();
            var window=new MonitorWindow();
            window.SourceInitialized+=(s,e)=>SetProp(new WindowInteropHelper(window).Handle,id,new IntPtr(1));
            window.Loaded+=(s,e)=>shown.Set();
            if(!demo)app.SessionEnding+=(s,e)=>window.quitting=true;
            app.Run(window);
        }
    }
    delegate bool WindowVisitor(IntPtr handle,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visit,IntPtr state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool SetProp(IntPtr window,string key,IntPtr value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetProp(IntPtr window,string key);
    [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window,int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    const int WakeMessage=0x8000+71;
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h,int message,IntPtr w,IntPtr l,uint flags,uint timeout,out IntPtr result);
    static void BringBack(string id){
        const int restore=9;
        EnumWindows((window,state)=>{
            if(GetProp(window,id)==IntPtr.Zero)return true;
            if(!IsWindowVisible(window))
                SendMessageTimeout(window,WakeMessage,IntPtr.Zero,IntPtr.Zero,2,3000,out _);
            if(IsIconic(window))ShowWindowAsync(window,restore);
            // Keep a modal dialog (including a file picker) above its owner.
            var target=GetLastActivePopup(window);
            if(target==IntPtr.Zero||!IsWindowVisible(target))target=window;
            if(target!=window&&IsIconic(target))ShowWindowAsync(target,restore);
            SetForegroundWindow(target);
            return false;
        },IntPtr.Zero);
    }
    Forms.NotifyIcon tray;
    Forms.ContextMenu trayMenu;
    System.Drawing.Icon trayIcon;
    bool quitting,wanted;
    static bool startup;
    readonly DispatcherTimer retry=new DispatcherTimer();
    int failures;
    const string RunPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
    static string StartupCommand=>"\""+Assembly.GetExecutingAssembly().Location+"\" --startup";
    static bool StartupEnabled(){
        using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunPath))
            return string.Equals(key?.GetValue("DrakoMonitor") as string,StartupCommand,StringComparison.OrdinalIgnoreCase);
    }
    static void SetStartup(bool enable){
        using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunPath)){
            if(enable)key.SetValue("DrakoMonitor",StartupCommand);
            else if(StartupEnabled())key.DeleteValue("DrakoMonitor",false);
        }
    }
    void StopRetry(){
        wanted=false;failures=0;retry.Stop();
    }
    void Report(string text){
        Offline(text);
        if(!wanted||quitting||!feed.MayRetry||feed.Stopping){StopRetry();return;}
        int seconds=Math.Min(300,10<<Math.Min(failures++,5));
        retry.Interval=TimeSpan.FromSeconds(seconds);
        retry.Start();clear.IsEnabled=false;
        toggle.Content=Tr("Disconnect SSH");
        Note(text+"   "+Tr("Retry in")+" "+seconds+" "+Tr("s"));
    }

    void SetupTray(){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("monitor.ico"))
        using(var icon=new System.Drawing.Icon(stream,24,24))
            trayIcon=(System.Drawing.Icon)icon.Clone();
        trayMenu=new Forms.ContextMenu();
        trayMenu.MenuItems.Add("",(s,e)=>RestoreMonitor());
        trayMenu.MenuItems.Add("-");
        trayMenu.MenuItems.Add("",(s,e)=>Dispatcher.BeginInvoke(new Action(QuitMonitor)));
        tray=new Forms.NotifyIcon{Icon=trayIcon,Text="Drako Monitor",ContextMenu=trayMenu};
        tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left)RestoreMonitor();};
        SourceInitialized+=(s,e)=>HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(Wake);
        Closed+=(s,e)=>{foreach(var key in sides.Keys.ToArray())DropSide(key);tray.Dispose();trayMenu.Dispose();trayIcon.Dispose();};
    }
    IntPtr Wake(IntPtr handle,int message,IntPtr w,IntPtr l,ref bool handled){
        if(message==WakeMessage){
            handled=true;
            if(!IsVisible)RestoreMonitor();
        }
        return IntPtr.Zero;
    }
    void OnOpened(object sender,RoutedEventArgs e){
        Loaded-=OnOpened;
        RefreshLabels();
        if(demo){LoadDemo();return;}
        LoadHistory();
        if(!Profile.FirstRun){
            try{vpn=new Vpn(Dispatcher,UpdateVpn);vpn.Inspect();}catch{vpnInfo="Check OpenVPN GUI";}
        }
        RefreshLinks();
        if(startup){
            HideMonitor();
            if(profile.Host!="")Connect();
        }
    }
    void HideMonitor(){
        CloseBlockPicker();
        if(quitting)return;
        trayMenu.MenuItems[0].Text=Tr("Open");
        trayMenu.MenuItems[2].Text=Tr("Exit");
        tray.Visible=true;
        Hide();
    }
    void RestoreMonitor(){
        if(quitting)return;
        ShowActivated=true;
        Show();
        var handle=new WindowInteropHelper(this).Handle;
        if(IsIconic(handle))ShowWindowAsync(handle,9);
        Activate();
        tray.Visible=false;
        ShowPage(false);
    }
    void QuitMonitor(){
        if(quitting)return;
        StopRetry();quitting=true;
        Close();
    }
    public MonitorWindow(){
        LoadConsole();StartAppearance();if(screenshots){ApplySkin(4);ShowActivated=false;ShowInTaskbar=false;Left=-20000;}Title="Drako Monitor   ·   1.79";
        PreviewKeyDown+=ShortcutKey;
        Icon=BrandFrame(32);
        Width=Math.Min(SystemParameters.WorkArea.Width>=1390?1480:1130,SystemParameters.WorkArea.Width);Height=Math.Min(960,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(955,Width);MinHeight=Math.Min(545,Height);WindowStartupLocation=screenshots?WindowStartupLocation.Manual:WindowStartupLocation.CenterScreen;
        Typography(this);Background=Paint(Bg);
        feed=new Feed(Dispatcher,Sample,Report);
        feed.Benchmark+=BenchmarkEvent;
        retry.Tick+=(s,e)=>{
            if(IsVisible&&!IsEnabled)return;
            retry.Stop();
            if(wanted&&!quitting&&!feed.Live&&!feed.Stopping)Connect(true);
        };
        var icon=Brand(46);
        var brand=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
        brand.Children.Add(icon);brand.Children.Add(Stack(T("Drako Monitor",21,Ink,true),server));
        settings=Btn("",Preferences,true);
        settings.Width=42;settings.Height=42;settings.Padding=new Thickness(0);
        settings.Content=Symbol("gear",24);
        toggle=Btn(Tr("Connect via SSH"),()=>{if(feed.Live||retry.IsEnabled)Disconnect();else Login();},false,true);
        toggle.MinWidth=154;
        info.Margin=new Thickness(0,0,12,0);
        var controls=WindowControls(this,64);
        controls.Margin=new Thickness(12,0,0,0);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(settings,true);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(toggle,true);
        var links=HeaderLinks();
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(links,true);
        var status=Pair(brand,info);
        void FitStatus(){
            info.Visibility=status.ActualWidth<500?Visibility.Collapsed:Visibility.Visible;
            if(info.Visibility==Visibility.Collapsed)brand.SetBinding(ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=info});
            else brand.ToolTip=null;
        }
        status.SizeChanged+=(s,e)=>FitStatus();
        var top=Pair(status,Line(settings,toggle,links,controls));top.Margin=new Thickness(22,12,16,12);
        var header=new Border{Background=Paint(Surface),Child=top};DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        nav.Margin=new Thickness(14,0,14,0);
        var menu=new Border{Background=Paint(Surface),Child=nav};
        DockPanel.SetDock(menu,Dock.Top);root.Children.Add(menu);
        description.Margin=new Thickness(3,0,14,0);
        var context=Pair(description,ranges);context.Margin=new Thickness(20,10,20,8);
        DockPanel.SetDock(context,Dock.Top);root.Children.Add(context);
        message.Margin=new Thickness(23,2,23,7);message.TextWrapping=TextWrapping.Wrap;
        DockPanel.SetDock(message,Dock.Top);root.Children.Add(message);
        clear=Btn(Tr("Clear history"),ResetHistory);
        backDay=Btn(Tr("‹ Earlier"),()=>Browse(-1));
        nextDay=Btn(Tr("Later ›"),()=>Browse(1));
        now=Btn(Tr("Current metrics"),ReturnToLive,true);
        var foot=Pair(Line(backDay,nextDay,now,storeState),Line(cadence,clear));
        foot.Margin=new Thickness(16,5,16,8);DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        DockPanel.SetDock(benchToolbar,Dock.Top);root.Children.Add(benchToolbar);
        body.Padding=new Thickness(15,0,15,2);root.Children.Add(body);
        root.Background=Paint(Bg);windowStage.Children.Add(root);Content=windowStage;
        if(startup){WindowState=WindowState.Minimized;ShowActivated=false;}
        Loaded+=OnOpened;
        if(!demo)SetupTray();
        Closed+=(s,e)=>{ResetOperations();mcpHost?.Dispose();vpn?.Dispose();};
        Closing+=async(s,e)=>{
            if(!demo&&!quitting){
                e.Cancel=true;
                _ = Dispatcher.BeginInvoke(new Action(HideMonitor));
                return;
            }
            if(closeReady||(!feed.Live&&!feed.Stopping))return;
            e.Cancel=true;IsEnabled=false;feed.Stop();
            await feed.Closed;
            closeReady=true;_ = Dispatcher.BeginInvoke(new Action(Close));
        };
    }
    static BitmapFrame BrandFrame(int size){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("monitor.ico")){
            var decoder=new IconBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            var frame=decoder.Frames.OrderBy(f=>Math.Abs(f.PixelWidth-size)).First();
            frame.Freeze();return frame;
        }
    }
    static Image Brand(int size,ImageSource source=null){
        var mark=new Image{Source=source??BrandFrame(128),Width=size,Height=size,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,12,0)};
        RenderOptions.SetBitmapScalingMode(mark,BitmapScalingMode.HighQuality);return mark;
    }
    List<Row> older=new List<Row>();
    CancellationTokenSource rangeRead;
    int loadedPeriod;
    int tail;
    void ResetRange(){
        rangeRead?.Cancel();rangeRead=null;
        older=new List<Row>();tail=0;loadedPeriod=0;
    }
    async void LoadRange(){
        if(demo||archive!=null||period<=1440||history.Count==0||!IsVisible||page>2)return;
        if(loadedPeriod==period&&tail<8640)return;
        ResetRange();
        loadedPeriod=period;
        var source=cache;
        var read=rangeRead=new CancellationTokenSource();
        var before=(DateTime)history[0]["timestamp"];
        var latest=(DateTime)history.Last()["timestamp"];
        int selected=period;
        try{
            var result=await System.Threading.Tasks.Task.Run(()=>source.Older(before,latest,selected,read.Token));
            if(rangeRead!=read)return;
            result.AddRange(older);older=result;
        }catch(OperationCanceledException){return;}
        catch{if(rangeRead==read)Note(Tr("Cannot read local history. Check folder permissions."));}
        finally{read.Dispose();}
        if(rangeRead==read){
            rangeRead=null;
            if(IsVisible&&page!=7)ShowPage(false);
        }
    }
    void LoadHistory(){
        ResetOperations();
        BindMcpProfile();
        ResetBlockView();
        ResetRange();
        StopRetry();
        operationPage=eventPage=0;selectedChange=null;period=profile.Period;archiveDay=null;archive=null;
        server.Text=profile.Label!=""?profile.Label:profile.Host!=""?profile.Host:Tr("Linux and PostgreSQL monitoring");
        inspect=null;buckets.Clear();refreshHeat=DateTime.MinValue;cache=new History(profile);
        ResetDiagnostics();history.Clear();latestRow=null;string warning="";
        try{history.AddRange(cache.Load());latestRow=history.LastOrDefault();}
        catch{warning=Tr("Cannot read local history. Check folder permissions.");}
        defense.Reset(); Menu();Offline(warning,false);
    }
    bool DetailOnly=>page>=3&&page<=5||page>=8;
    void ReturnToLive(){
        operationPage=eventPage=0;
        archiveDay=null;archive=null;period=profile.Period;
        Menu();ShowPage(true);
    }
    void Browse(int direction){
        if(DetailOnly||demo)return;
        try{
            var days=cache.Days();int index=archiveDay.HasValue?Array.IndexOf(days,archiveDay.Value):days.Length;
            int target=index+direction;
            if(target<0 || target>days.Length)return;
            var when=target<days.Length?(DateTime?)days[target]:null;
            var list=when.HasValue?cache.Load(when):null;
            if(list!=null && list.Count==0){Note(Tr("No saved samples for this date."));return;}
            operationPage=eventPage=0;selectedChange=null;archiveDay=when;archive=list;period=when.HasValue?1440:profile.Period;Menu();ShowPage(true);
        }catch{Note(Tr("Cannot open the selected day."));}
    }
    void ResetHistory(){
        if(feed.Live||feed.Stopping||retry.IsEnabled)return;
        if(MessageBox.Show(this,Tr("Clear all local history for this connection? Server data will stay intact."),Tr("Clear history"),MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{cache.Clear();LoadHistory();}catch{Note(Tr("Cannot clear history. Check folder permissions."));}
    }
    void Footer(){
        bool past=archive!=null;
        now.Visibility=past?Visibility.Visible:Visibility.Collapsed;
        backDay.Visibility=nextDay.Visibility=DetailOnly||demo?Visibility.Collapsed:Visibility.Visible;
        nextDay.IsEnabled=past;
        backDay.IsEnabled=history.Count>0;
        clear.IsEnabled=!demo&&!feed.Live&&!feed.Stopping&&!retry.IsEnabled&&history.Count>0;
        if(page==7){
            backDay.Visibility=nextDay.Visibility=now.Visibility=clear.Visibility=cadence.Visibility=Visibility.Collapsed;
            storeState.Text=demo?Tr("Demo data"):Tr("VPN stays on when you exit the monitor.");
            return;
        }
        if(page>=9){
            backDay.Visibility=nextDay.Visibility=now.Visibility=clear.Visibility=cadence.Visibility=Visibility.Collapsed;
            storeState.Text=demo?Tr("Demo data"):page==9?Tr("Bench.confirm"):Tr("Ops.local");
            return;
        }
        cadence.Visibility=Visibility.Visible;
        clear.Visibility=demo?Visibility.Collapsed:Visibility.Visible;
        if(demo){storeState.Text=Tr("Demo data");return;}
        if(DetailOnly){storeState.Text=feed.Live&&!fresh?Tr("Current metrics"):"";return;}
        if(!past&&period>1440&&history.Count>0){
            var end=(DateTime)history.Last()["timestamp"];
            var start=older.Concat(history).First(r=>end-(DateTime)r["timestamp"]<=TimeSpan.FromMinutes(period));
            storeState.Text=rangeRead!=null?"  …":"  "+((DateTime)start["timestamp"]).ToLocalTime().ToString("dd.MM.yy")+" — "+end.ToLocalTime().ToString("dd.MM.yy");
            return;
        }
        storeState.Text=past?( "   "+Tr("Archive for")+" ")+archiveDay.Value.ToString("dd.MM.yyyy")+" UTC":( "   "+Tr("Local   ·")+"   ")+history.Count+( " "+Tr("samples in 24 h"));
    }
    void Menu(){
        nav.Children.Clear();ranges.Children.Clear();
        var titles=tabs;
        for(int i=0;i<titles.Length;i++){
            int n=i;nav.Children.Add(Tab(titles[i],()=>SelectPage(n),i==page));
        }
        foreach(int n in Profile.Periods)
            ranges.Children.Add(Btn(n==Profile.AllTime?Tr("All"):n>1440?n/1440+" "+Tr("d"):n<60?n+( " "+Tr("min")):n/60+( " "+Tr("h")),()=>{
                if(page==4){SelectQueryRange(n);return;}
                if(n>1440){archiveDay=null;archive=null;}
                if(n<=1440)ResetRange();
                tablePage=operationPage=eventPage=0;selectedChange=null;period=n;
                if(!demo&&!archiveDay.HasValue && profile.Host!=""){
                    try{profile.Period=n;if(!saveAfterLogin)profile.Save();}catch{Note(Tr("The time range will reset when you close the window."));}
                }
                Menu();ShowPage(false);
            },(page==4?queryRange:period)==n));
        ranges.Visibility=ShowRanges?Visibility.Visible:Visibility.Collapsed;
    }
    void Note(string text){
        message.Text=text;
        UpdateContextLine();
    }
    void UpdateContextLine(){
        bool fixedLine=page==9,alert=message.Text.Length>0;
        message.Visibility=alert&&!fixedLine?Visibility.Visible:Visibility.Collapsed;
        description.Height=fixedLine?22:double.NaN;
        description.TextWrapping=fixedLine?TextWrapping.NoWrap:TextWrapping.Wrap;
        description.TextTrimming=fixedLine?TextTrimming.CharacterEllipsis:TextTrimming.None;
        description.Text=fixedLine&&alert?message.Text:page==4&&queryRange!=Profile.AllTime?Tr("Period.local"):descriptions[page];
        description.Foreground=Paint(fixedLine&&alert?Amber:Muted);
        description.ToolTip=fixedLine?description.Text:null;
    }
    string LoginLabel=>connectError!=""?Tr("Edit connection"):profile.Host==""?Tr("Set up SSH"):Tr("Connect via SSH");
    void Login(){
        StopRetry();
        if(connectError!=""||profile.Host=="")Settings();
        else Connect();
    }
    void Connect()=>Connect(false);
    void Connect(bool recovering){
        if(feed.Stopping||feed.Live)return;
        if(profile.Host==""){Settings();return;}
        if(!recovering)StopRetry();
        wanted=true;connectError="";fresh=true;
        if(!recovering){archive=null;archiveDay=null;period=profile.Period;}
        Menu();
        info.Text=Tr("Connecting…");info.Foreground=Paint(Muted);Note("");
        toggle.Content=Tr("Disconnect SSH");settings.IsEnabled=true;clear.IsEnabled=false;
        ResetBenchmark();DropSide(profile.CachePath());feed.Start(profile);ShowPage(false);
    }
    void Disconnect(){
        StopRetry();
        if(!feed.Live){Offline("",false);return;}
        info.Text=Tr("Closing SSH…");toggle.IsEnabled=false;
        feed.Stop("");
    }
    void Offline(string text,bool failure=true){
        ResetOperations();
        ResetBenchmark();
        CloseBlockPicker();
        info.Text=feed.Stopping?Tr("Checking SSH"):Tr("●   Offline");
        connectError=text!=""&&!feed.Stopping&&failure?text:"";
        info.Foreground=Paint(Muted);toggle.Content=LoginLabel;
        toggle.IsEnabled=!feed.Stopping;settings.IsEnabled=!feed.Stopping;
        Note(text);ShowPage(false);
    }
    void Sample(Row next){
        if(!demo)MeasureTraffic();
        failures=0;
        bool first=fresh;
        bool reuse=!first&&next.ContainsKey("reuseTables")&&latestRow!=null&&latestRow.ContainsKey("tables")&&next.S("database")==latestRow.S("database");
        if(reuse)foreach(var k in new[]{"tables","tableStamp","tableDbSize"})if(latestRow.ContainsKey(k))next[k]=latestRow[k];
        bool reuseQueries=!first&&next.ContainsKey("reuseQueries")&&latestRow!=null&&latestRow.ContainsKey("queries")&&next.S("database")==latestRow.S("database");
        if(reuseQueries)next["queries"]=latestRow["queries"];
        if(first){ResetQueryRange();queryFilter=QueryFilter.All;selectedQuery=querySearch=tableSearch="";tablePage=queryPage=0;}
        if(!first&&latestRow!=null)foreach(var k in new[]{"minuteAt","minutePg"})if(!next.ContainsKey(k)&&latestRow.ContainsKey(k))next[k]=latestRow[k];
        Calculate(next,first?null:latestRow);
        if(!reuseQueries&&next.ContainsKey("queries"))RecordCounters(next);
        bool framesFinished=loadingFrames&&next.ContainsKey("queryFrames")&&next.S("queryLoading")!="True";
        if(next.ContainsKey("queryFrames"))ImportQueryFrames(next);
        if(next.ContainsKey("queries"))next["queryStamp"]=reuseQueries&&latestRow.TryGetValue("queryStamp",out var received)?received:next["timestamp"];
        if(!reuse&&next.ContainsKey("tables")){next["tableStamp"]=next["timestamp"];next["tableDbSize"]=next.N("dbSize");}
        fresh=false;
        var stamp=(DateTime)next["timestamp"];
        if(first||!(next.N("dt")>0&&next.N("dt")<26))next["gap"]=true;
        latestRow=next;
        if(next.S("limited")=="True")next["limitedCount"]=1;
        history.Add(History.Compact(next));
        int expired=0;
        while(expired<history.Count&&stamp-(DateTime)history[expired]["timestamp"]>TimeSpan.FromDays(1))expired++;
        if(expired>0){
            if(loadedPeriod>1440){
                if(tail+expired>=8640)ResetRange();
                else{older.AddRange(history.Take(expired));tail+=expired;}
            }
            history.RemoveRange(0,expired);
        }
        var alerts=new List<string>();
        if(first&&saveAfterLogin){
            try{profile.Save();saveAfterLogin=false;}
            catch{alerts.Add(Tr("Connected, but Windows could not save the profile. Check folder permissions."));}
        }
        try{
            cache.Append(next);cache.RememberMonitor(next);cache.RememberImages(next);cache.RememberOperations(next);
            if(cache.MergeMinutes(next)>0){
                refreshHeat=DateTime.MinValue;ResetRange();
                if(next.Rows("minutes").Any(x=>x.N("minute")*60>=UnixNow-86400)){
                    var restored=cache.Load();history.Clear();history.AddRange(restored);
                }
            }
            next.Remove("minutes");
        }catch{alerts.Add(Tr("Cannot save history. Check disk space."));}
        try{cache.RecordTables(next);}catch{alerts.Add(Tr("Cannot save history. Check disk space."));}
        if(next.S("dbState")=="choose")alerts.Add(Tr("Enter the database name in Settings."));
        if(next.S("dbState")=="old")alerts.Add(Tr("Detailed statistics require PostgreSQL 14 or later."));
        var names=new Dictionary<string,string>{{"minutes",Tr("Server history")},{"indexes",Tr("Indexes without scans")},{"firewall",Tr("UFW firewall")},{"logins",Tr("SSH log")},{"processes",Tr("processes")},{"db","PostgreSQL"},{"tables",Tr("tables")},{"authCache",Tr("Session cache")},{"queries",Tr("queries")},{"host",Tr("server")},{"system",Tr("services")},{"web","Nginx"},{"io",Tr("disk")},{"network",Tr("network")},{"services",Tr("containers")}};
        foreach(var v in (System.Collections.IEnumerable)next["errors"])alerts.Add((Tr("No data •")+" ")+(names.ContainsKey(v.ToString())?names[v.ToString()]:v.ToString()));
        if(page==4&&!comparingQueries&&(!reuseQueries||framesFinished)&&queryRange!=Profile.AllTime&&IsVisible)RefreshQueryRange();
        Signal(next,first,alerts);
        if(first&&alerts.Count==0)alerts.Add(Tr("Connected. Rates will appear in 10 seconds."));
        Note(string.Join("      ·      ",alerts));
        info.Foreground=Paint(Teal);info.Text=(Tr("●   Online")+"     ")+stamp.ToLocalTime().ToString("HH:mm:ss")+"    ·    "+next.S("took")+( " "+Tr("ms"));
        if(page==9&&IsVisible&&refreshBenchmark!=null){refreshBenchmark?.Invoke();}
        else if(IsVisible&&(page<10||first)&&page!=7&&!(page==3&&reuse)&&!(page==4&&(reuseQueries||comparingQueries&&!first)))ShowPage(false);
    }
    void ShowPage(bool top){
        LoadRange();
        Footer();
        if(!demo&&!feed.Stopping)toggle.Content=(feed.Live||retry.IsEnabled)?Tr("Disconnect SSH"):LoginLabel;
        benchToolbar.Child=null;benchToolbar.Visibility=page==9?Visibility.Visible:Visibility.Collapsed;
        refreshBenchmark=null;
        benchCharts.Clear();
        UpdateContextLine();
        ranges.Visibility=ShowRanges&&d!=null?Visibility.Visible:Visibility.Collapsed;
        var panel=Stack();
        double pos=top?0:body.VerticalOffset;
        bool offline=!demo&&(!feed.Live||feed.Stopping);
        if(page==7){
            panel.Children.Add(VpnPage());
        }else if(page==9){
            panel.Children.Add(BenchmarkPanel());
        }else if(d==null){
            string action=LoginLabel;
            string hint=profile.Host==""?Tr("Enter the Linux server address, username and SSH key."):Tr("Connect with your saved key. No server password required.");
            if(connectError!="")hint=Tr("Open Settings, check the saved details and try again.");
            var empty=Stack(Heading(connectError!=""?Tr("Connection failed"):offline?Tr("Monitoring is off"):Tr("Connecting to the server"),tabs[page],20),
                WrapText(offline?hint:Tr("Waiting for the first sample…"),14));
            if(offline){
                var entry=Btn(action,Login,false,true);entry.HorizontalAlignment=HorizontalAlignment.Left;entry.Margin=new Thickness(0,16,0,0);empty.Children.Add(entry);
            }
            empty.Margin=new Thickness(15,32,15,32);panel.Children.Add(Card(empty));
        }else{
            bool historical=archive!=null||offline||fresh;
            if(historical&&!DetailOnly){
                var hint=WrapText((offline?(Tr("SSH disconnected.")+" "):"")+(Tr("Saved metrics at")+" ")+((DateTime)d["timestamp"]).ToLocalTime().ToString("dd.MM.yyyy  HH:mm:ss")+( "   "+Tr("·   Gaps indicate missing samples.")),13,Teal,true);
                hint.Margin=new Thickness(7,1,7,6);panel.Children.Add(hint);
            }
            if(historical && DetailOnly){
                var box=Stack(WrapText(offline?Tr("Connect to see details. Only numeric metrics are saved locally."):Tr("SSH is connecting. Details will appear with the first sample.")));
                if(offline&&!feed.Stopping)box.Children.Add(Btn(LoginLabel,Login,true));
                panel.Children.Add(Card(box));
            }else if(page>=2&&page<=4&&!historical&&d.S("dbState")!="ok"){
                panel.Children.Add(Card(T(Tr("PostgreSQL unavailable. Check psql, the database name and read permissions."),14,Muted)));
            }else{
                if(page==2 && d.S("database")!="")panel.Children.Add(T(( "  "+Tr("Database")+"   ")+d.S("database"),14,Teal,true));
                Func<UIElement>[] views={Overview,Server,Database,Tables,Queries,Services,Security,null,Reliability};
                if(page<3)panel.Children.Add(Moment());
                panel.Children.Add(page>=10?OperationsPage():views[page]());
            }
        }
        body.Content=panel;body.ScrollToVerticalOffset(pos);
    }
}
