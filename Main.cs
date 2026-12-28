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
// Libraries load only from the Windows folder, never from the folder the exe was started in.
[assembly:System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
[assembly:AssemblyTitle("Drako Monitor")]
[assembly:AssemblyProduct("Drako Monitor")]
[assembly:AssemblyCompany("Drako")]
[assembly:AssemblyDescription("VPS and PostgreSQL monitoring")]
[assembly:AssemblyVersion("1.81.0.0")]
[assembly:AssemblyFileVersion("1.81.58.0")]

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
    readonly TextBlock info=T("",13,Teal,true),message=T("",13,Ink,true);
    readonly WrapPanel nav=new WrapPanel();
    readonly StackPanel ranges=Line();
    readonly TextBlock description=WrapText("",13);
    string connectError="";
    readonly ScrollViewer body=Scroller();
    readonly DockPanel root=new DockPanel();
    readonly Button toggle;
    bool fresh,saveAfterLogin;
    const string LinkKey=@"Software\Classes\drako-monitor";
    static string LinkCommand=>"\""+Assembly.GetExecutingAssembly().Location+"\" --link \"%1\"";
    // drako-monitor://open for the current user; it points at the copy started last.
    static void RegisterLink(){
        try{
            using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(LinkKey)){
                key.SetValue("","URL:Drako Monitor");key.SetValue("URL Protocol","");
                using(var command=key.CreateSubKey(@"shell\open\command"))command.SetValue("",LinkCommand);
            }
        }catch(UnauthorizedAccessException){}
         catch(System.Security.SecurityException){}
         catch(System.IO.IOException){}
    }
    static void UnregisterLink(){
        using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(LinkKey+@"\shell\open\command"))
            if(!string.Equals(key?.GetValue("") as string,LinkCommand,StringComparison.OrdinalIgnoreCase))return;
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(LinkKey,false);
    }
    [STAThread] public static void Main(string[] args){
        // Any web page can open a link: it only shows the window, everything it carries is discarded.
        if(args.Length>0&&args[0]=="--link")args=new string[0];
        if(args.Length==1&&args[0]=="--unregister-link"){UnregisterLink();return;}
        if(args.Length==1&&args[0]=="--mcp"){MonitorMcp.Stdio();return;}
        if(args.Length>0&&args[0]=="--vpn-service"){
            Environment.ExitCode=Vpn.Configure(args);return;
        }
        demo=args.Contains("--demo");
        startup=args.Contains("--startup")&&!demo&&!args.Contains("--first-run");
        if(startup&&!StartupEnabled())return;
        if(!demo&&!args.Contains("--first-run")&&Place.HandOver(args))return;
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
            window.resumeAccount=!demo&&!startup&&!Profile.FirstRun&&args.Contains("--account");
            if(!demo&&!startup&&!Profile.FirstRun&&args.Length>=2&&(args[0]=="--resume-monitor"||args[0]=="--resume-tray")&&
               int.TryParse(args[1],out var previous)&&previous>=0&&previous<window.tabs.Length){
                window.ShowActivated=window.resumeAccount;
                window.page=previous;
                window.resumeConnection=true;
                window.resumeTray=args[0]=="--resume-tray";
                if(window.resumeTray)window.WindowState=WindowState.Minimized;
            }
            window.SourceInitialized+=(s,e)=>SetProp(new WindowInteropHelper(window).Handle,id,new IntPtr(1));
            window.Loaded+=(s,e)=>shown.Set();
            if(!demo)app.SessionEnding+=(s,e)=>window.quitting=true;
            app.Run(window);
        }
        // Only now has this copy let go of the profile.
        if(moved!=null&&!Place.Start(Place.Home,moved))Place.Start(Place.Exe,moved);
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
            // Probe visible windows with WM_NULL. A second launch cannot open a
            // second writer for the same profile if the first UI is busy.
            int message=IsWindowVisible(window)?0:WakeMessage;
            if(SendMessageTimeout(window,message,IntPtr.Zero,IntPtr.Zero,2,3000,out _)==IntPtr.Zero){
                MessageBox.Show(Tr("Launch.busy"),"Drako Monitor",MessageBoxButton.OK,MessageBoxImage.Information);
                return false;
            }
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
    bool quitting,wanted,resumeConnection,resumeTray,resumeAccount;
    static bool startup;
    readonly DispatcherTimer retry=new DispatcherTimer();
    int failures;
    const string RunPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
    static string StartupCommand=>StartupOf(Place.Exe);
    static string StartupOf(string exe)=>"\""+exe+"\" --startup";
    static bool StartupEnabled(){
        using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunPath))
            return string.Equals(key?.GetValue("DrakoMonitor") as string,StartupCommand,StringComparison.OrdinalIgnoreCase);
    }
    static void SetStartup(bool enable,string exe=null){
        using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunPath)){
            if(enable)key.SetValue("DrakoMonitor",StartupOf(exe??Place.Exe));
            else if(StartupEnabled())key.DeleteValue("DrakoMonitor",false);
        }
    }
    void StopRetry(){
        wanted=false;failures=0;retry.Stop();
    }
    void Report(string text){
        if(!wanted||quitting||!feed.MayRetry||feed.Stopping){
            StopRetry();Offline(text);return;
        }
        int seconds=Math.Min(300,10<<Math.Min(failures++,5));
        retry.Interval=TimeSpan.FromSeconds(seconds);
        retry.Start();
        Offline(text,false);
        clear.IsEnabled=false;
        toggle.Content=Tr("Disconnect SSH");
        Note(text+"   "+Tr("Retry in")+" "+seconds+" "+Tr("s"));
    }

    void TryReconnect(){
        if(!retry.IsEnabled||!wanted||quitting||feed.Live||feed.Stopping)return;
        if(!IsEnabled)return;
        retry.Stop();
        Connect(true);
    }
    void NetworkAvailable(object sender,System.Net.NetworkInformation.NetworkAvailabilityEventArgs e){
        if(e.IsAvailable&&!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(TryReconnect));
    }
    void SetupTray(){
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged+=NetworkAvailable;
        Closed+=(s,e)=>System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged-=NetworkAvailable;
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
        TrayLabels();
        tray.Visible=true;
    }
    void TrayLabels(){
        if(trayMenu==null)return;
        trayMenu.MenuItems[0].Text=Tr("Open");
        trayMenu.MenuItems[2].Text=Tr("Exit");
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string name,string title);
    // Without a taskbar there is no icon to return from, so the close button must exit.
    bool TrayAvailable=>tray!=null&&FindWindow("Shell_TrayWnd",null)!=IntPtr.Zero;
    static string PlacePath=>System.IO.Path.Combine(Profile.Root,"window.txt");
    // The last visible state. A start in the tray or a minimized window must not forget it.
    bool maximized;
    void RestorePlace(){
        if(demo||Profile.FirstRun)return;
        try{
            var f=System.IO.File.ReadAllText(PlacePath).Split(',')
                .Select(x=>double.Parse(x,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if(f.Length!=5||f.Any(x=>double.IsNaN(x)||double.IsInfinity(x)))return;
            double width=Math.Max(MinWidth,Math.Min(f[2],SystemParameters.VirtualScreenWidth));
            double height=Math.Max(MinHeight,Math.Min(f[3],SystemParameters.VirtualScreenHeight));
            // A monitor may be gone: keep the default unless the title bar is still reachable.
            var caption=new Rect(f[0],f[1],width,40);
            caption.Intersect(new Rect(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth,SystemParameters.VirtualScreenHeight));
            if(caption.IsEmpty||caption.Width<200||caption.Height<20)return;
            WindowStartupLocation=WindowStartupLocation.Manual;
            Left=f[0];Top=f[1];Width=width;Height=height;
            maximized=f[4]==1;
            if(maximized&&!startup)WindowState=WindowState.Maximized;
        }catch(System.IO.IOException){}
         catch(UnauthorizedAccessException){}
         catch(FormatException){}
         catch(OverflowException){}
    }
    void SavePlace(){
        if(demo||Profile.FirstRun)return;
        var r=RestoreBounds;
        if(r.IsEmpty)return;
        try{
            System.IO.Directory.CreateDirectory(Profile.Root);
            System.IO.File.WriteAllText(PlacePath,string.Join(",",new[]{r.Left,r.Top,r.Width,r.Height,maximized?1.0:0}
                .Select(x=>x.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        }catch(System.IO.IOException){}
         catch(UnauthorizedAccessException){}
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
            RegisterLink();StartAccount();
            try{vpn=new Vpn(Dispatcher,UpdateVpn);vpn.Inspect();}catch{vpnInfo="Check OpenVPN GUI";}
        }
        RefreshLinks();
        if(startup||resumeConnection){
            if(startup)HideMonitor();
            else if(resumeTray)Dispatcher.BeginInvoke(new Action(HideMonitor));
            if(profile.Host!="")Connect();
        }
        if(resumeAccount)Dispatcher.BeginInvoke(new Action(()=>OpenPreferences(false,true)),System.Windows.Threading.DispatcherPriority.Background);
    }
    void WakeFeeds(){
        if(Unseen)return;
        feed.Wake();
        foreach(var side in sides.Values)side.Link.Wake();
    }
    void HideMonitor(){
        CloseBlockPicker();
        if(quitting)return;
        Hide();
    }
    void RestoreMonitor(){
        if(quitting)return;
        ShowActivated=true;
        Show();
        var handle=new WindowInteropHelper(this).Handle;
        if(IsIconic(handle)){
            if(maximized)WindowState=WindowState.Maximized;else ShowWindowAsync(handle,9);
        }
        Activate();
        ShowPage(false);
        // Someone is looking: do not wait out a retry pause of up to five minutes.
        TryReconnect();
    }
    void QuitMonitor(){
        if(quitting)return;
        StopRetry();quitting=true;
        Close();
    }
    public MonitorWindow(){
        InitTabs();LoadConsole();LoadBenchmarkOptions();StartAppearance();if(screenshots){ApplySkin(4);ShowActivated=false;ShowInTaskbar=false;Left=-20000;}Title="Drako Monitor   ·   1.81.58";
        PreviewKeyDown+=ShortcutKey;
        Icon=BrandFrame(32);
        Width=Math.Min(SystemParameters.WorkArea.Width>=1390?1480:1130,SystemParameters.WorkArea.Width);Height=Math.Min(960,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(955,Width);MinHeight=Math.Min(545,Height);WindowStartupLocation=screenshots?WindowStartupLocation.Manual:WindowStartupLocation.CenterScreen;
        Typography(this);Background=Paint(Bg);
        feed=new Feed(Dispatcher,Sample,Report){Hidden=()=>Unseen};
        IsVisibleChanged+=(s,e)=>WakeFeeds();
        feed.Benchmark+=BenchmarkEvent;
        retry.Tick+=(s,e)=>TryReconnect();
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
        System.Windows.Documents.Typography.SetNumeralAlignment(info,FontNumeralAlignment.Tabular);
        var status=Pair(HeaderIdentity(brand),info);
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
        DockPanel.SetDock(agentBar,Dock.Top);root.Children.Add(agentBar);
        description.Margin=new Thickness(3,0,14,0);
        var context=Pair(description,ranges);context.Margin=new Thickness(20,10,20,8);
        DockPanel.SetDock(context,Dock.Top);root.Children.Add(context);
        clear=Btn(Tr("Clear history"),ResetHistory);
        backDay=Btn(Tr("‹ Earlier"),()=>Browse(-1));
        nextDay=Btn(Tr("Later ›"),()=>Browse(1));
        now=Btn(Tr("Current metrics"),ReturnToLive,true);
        var foot=Pair(Line(backDay,nextDay,now,storeState),Line(cadence,clear));
        foot.Margin=new Thickness(16,5,16,8);DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        DockPanel.SetDock(benchToolbar,Dock.Top);root.Children.Add(benchToolbar);
        body.Padding=new Thickness(15,0,15,2);root.Children.Add(body);
        root.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((s,e)=>RefreshHeadCards()),true);
        root.SizeChanged+=(s,e)=>RefreshHeadCards();
        body.SizeChanged+=(s,e)=>RefreshHeadCards();
        windowStage.Children.Add(root);Content=windowStage;
        if(startup){WindowState=WindowState.Minimized;ShowActivated=false;}
        StateChanged+=(s,e)=>{if(WindowState!=WindowState.Minimized)maximized=WindowState==WindowState.Maximized;WakeFeeds();};
        Loaded+=OnOpened;
        if(!demo)SetupTray();
        Closed+=(s,e)=>{plotRead?.Cancel();rangeRead?.Cancel();ResetOperations();mcpHost?.Dispose();vpn?.Dispose();accountEnd.Cancel();account?.Dispose();};
        Closing+=async(s,e)=>{
            SavePlace();
            if(!demo&&!quitting){
                if(TrayAvailable){
                    e.Cancel=true;
                    _ = Dispatcher.BeginInvoke(new Action(HideMonitor));
                    return;
                }
                StopRetry();quitting=true;
            }
            if(closeReady||(!feed.Live&&!feed.Stopping&&reportWrites.IsCompleted&&updateWrites.IsCompleted))return;
            e.Cancel=true;IsEnabled=false;
            if(feed.Live||feed.Stopping){feed.Stop();await feed.Closed;}
            await System.Threading.Tasks.Task.WhenAll(reportWrites,updateWrites);
            closeReady=true;_ = Dispatcher.BeginInvoke(new Action(Close));
        };
        RestorePlace();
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
    // Only the three long presets use the disk archive. Each keeps its own
    // extrema, because a 30-day bucket cannot replace a 7-day bucket.
    readonly Dictionary<int,List<Row>> savedRanges=new Dictionary<int,List<Row>>();
    int loadedPeriod,tail;
    void LeaveRange(){
        rangeRead?.Cancel();rangeRead=null;
        older=new List<Row>();loadedPeriod=0;
    }
    void ResetRange(){
        LeaveRange();savedRanges.Clear();tail=0;timelineSource=null;timelineEvents=null;healthSource=null;healthIssues=null;
    }
    async void LoadRange(){
        if(demo||archive!=null||period<=1440||history.Count==0||!IsVisible||page>2)return;
        if(loadedPeriod==period)return;
        LeaveRange();
        loadedPeriod=period;
        if(savedRanges.TryGetValue(period,out var cached)){older=cached;return;}
        var source=cache;
        var read=rangeRead=new CancellationTokenSource();
        var before=Stamp(history[0]);
        var latest=Stamp(history.Last());
        int selected=period;
        try{
            var result=await System.Threading.Tasks.Task.Run(()=>source.Older(before,latest,selected,read.Token));
            if(rangeRead!=read||read.IsCancellationRequested)return;
            result.AddRange(older);
            savedRanges[selected]=older=result;
        }catch(OperationCanceledException){return;}
        catch{if(rangeRead==read)Note(Tr("Cannot read local history. Check folder permissions."));}
        finally{read.Dispose();}
        if(rangeRead!=read)return;
        rangeRead=null;
        if(IsVisible&&page<=2&&period==selected&&archive==null)ShowPage(false);
    }
    void LoadHistory(){
        ResetOperations();
        BindMcpProfile();
        ResetBlockView();
        ResetRange();
        StopRetry();
        processPage=operationPage=eventPage=0;selectedChange=null;period=profile.Period;archiveDay=null;archive=null;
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
            storeState.Text=demo?Tr("Demo data"):page==9?Tr(Realistic(BenchmarkActive?runMix:chosenMix)?"Bench.realConfirm":"Bench.confirm"):Tr("Ops.local");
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
        DrawTabs();ranges.Children.Clear();
        foreach(int n in Profile.Periods)
            ranges.Children.Add(Btn(n==Profile.AllTime?Tr("All"):n>1440?n/1440+" "+Tr("d"):n<60?n+( " "+Tr("min")):n/60+( " "+Tr("h")),()=>{
                if(page==4){SelectQueryRange(n);return;}
                if(n==period&&archive==null&&page<3&&(n<=1440||savedRanges.ContainsKey(n)||rangeRead!=null)&&shownPeriod==n)return;
                if(n>1440){archiveDay=null;archive=null;}
                tablePage=operationPage=eventPage=0;selectedChange=null;period=n;
                // Keep the existing hit targets and keyboard focus during rapid switches.
                for(int i=0;i<ranges.Children.Count;i++){
                    var button=(Button)ranges.Children[i];
                    bool selected=Profile.Periods[i]==n;
                    button.Background=Paint(selected?"#D9F4ED":Bg);
                    button.Foreground=Paint(selected?Teal:Muted);
                }
                bool save=!demo&&!archiveDay.HasValue&&profile.Host!="";
                if(save)profile.Period=n;
                int choice=++rangeChoice;
                var owner=profile;
                int tab=page;
                plotRead?.Cancel();
                if(loadedPeriod!=0&&(loadedPeriod!=period||rangeRead==null&&!savedRanges.ContainsKey(period)))LeaveRange();
                Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    if(choice!=rangeChoice||owner!=profile)return;
                    if(tab==page&&period==n)ShowPage(false);
                    if(save&&!saveAfterLogin){
                        try{owner.Save();}catch{Note(Tr("The time range will reset when you close the window."));}
                    }
                }));
            },(page==4?queryRange:period)==n));
        ranges.Visibility=ShowRanges?Visibility.Visible:Visibility.Collapsed;
    }
    void Note(string text){
        text=text??"";
        if(message.Text==text)return;
        message.Text=text;
        refreshNotice?.Invoke();
    }
    void UpdateContextLine(){
        bool fixedLine=page==9;
        description.Height=fixedLine?22:double.NaN;
        description.TextWrapping=fixedLine?TextWrapping.NoWrap:TextWrapping.Wrap;
        description.TextTrimming=fixedLine?TextTrimming.CharacterEllipsis:TextTrimming.None;
        description.Text=page==9&&showRunHistory?Tr("Runs.hint"):page==4&&queryRange!=Profile.AllTime?Tr("Period.local"):descriptions[page];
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
        var draft=retry.IsEnabled?commandDraft:"";
        ResetOperations();
        commandDraft=draft;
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

        bool first=fresh;
        bool reuse=!first&&next.ContainsKey("reuseTables")&&latestRow!=null&&latestRow.ContainsKey("tables")&&next.S("database")==latestRow.S("database");
        if(reuse)foreach(var k in new[]{"tables","tableStamp","tableDbSize"})if(latestRow.ContainsKey(k))next[k]=latestRow[k];
        bool reuseQueries=!first&&next.ContainsKey("reuseQueries")&&latestRow!=null&&latestRow.ContainsKey("queries")&&next.S("database")==latestRow.S("database");
        if(reuseQueries){
            next["queries"]=latestRow["queries"];
            if(latestRow.ContainsKey("cpuRows"))next["cpuRows"]=latestRow["cpuRows"];
        }
        if(first){ResetQueryRange();queryFilter=QueryFilter.All;selectedQuery=querySearch=tableSearch="";tablePage=queryPage=0;}
        if(!first&&latestRow!=null)foreach(var k in new[]{"minuteAt","minutePg"})if(!next.ContainsKey(k)&&latestRow.ContainsKey(k))next[k]=latestRow[k];
        Calculate(next,first?null:latestRow);
        if(!reuseQueries&&next.ContainsKey("queries"))RecordCounters(next);
        bool framesFinished=loadingFrames&&next.ContainsKey("queryFrames")&&next.S("queryLoading")!="True";
        if(next.ContainsKey("queryFrames"))ImportQueryFrames(next);
        if(next.ContainsKey("queries"))next["queryStamp"]=reuseQueries&&latestRow.TryGetValue("queryStamp",out var received)?received:QueryTime(next);
        if(!reuse&&next.ContainsKey("tables")){next["tableStamp"]=next["timestamp"];next["tableDbSize"]=next.N("dbSize");}
        fresh=false;
        var stamp=(DateTime)next["timestamp"];
        if(first||!(next.N("dt")>0&&next.N("dt")<26))next["gap"]=true;
        latestRow=next;
        if(!demo)RecordAudit(next);
        if(next.S("limited")=="True")next["limitedCount"]=1;
        history.Add(History.Compact(next));
        int expired=0;
        while(expired<history.Count&&stamp-(DateTime)history[expired]["timestamp"]>TimeSpan.FromDays(1))expired++;
        if(expired>0){
            if(savedRanges.Count>0||loadedPeriod>1440){
                if(tail+expired>=8640)ResetRange();
                else{
                    var moved=history.GetRange(0,expired);
                    foreach(var rows in savedRanges.Values)rows.AddRange(moved);
                    if(loadedPeriod>1440&&!savedRanges.ContainsKey(loadedPeriod))older.AddRange(moved);
                    tail+=expired;
                }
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
        failures=0;
    }
    int rangeChoice,shownPage=-1,shownPeriod;
    History shownCache;
    CancellationTokenSource plotRead;
    ChartBatch chartBatch;
    async void ShowPage(bool top){
        plotRead?.Cancel();plotRead=null;
        bool samePage=page==shownPage&&cache==shownCache;
        bool switching=samePage&&shownPeriod!=period&&page<=2;
        LoadRange();
        Footer();
        if(!demo&&!feed.Stopping)toggle.Content=(feed.Live||retry.IsEnabled)?Tr("Disconnect SSH"):LoginLabel;
        benchToolbar.Child=null;benchToolbar.Visibility=page==9?Visibility.Visible:Visibility.Collapsed;
        refreshBenchmark=null;
        benchCharts.Clear();
        UpdateContextLine();
        ranges.Visibility=ShowRanges&&d!=null?Visibility.Visible:Visibility.Collapsed;
        // Keep the last complete frame until disk history and all series are ready.
        if(page<=2&&samePage&&rangeRead!=null&&archive==null&&period==loadedPeriod&&d!=null){
            if(body.Content is UIElement previous)previous.IsHitTestVisible=false;
            return;
        }
        if(body.Content is UIElement current)current.IsHitTestVisible=true;
        var panel=Stack();
        var batch=!demo&&page<=2&&d!=null?new ChartBatch():null;
        bool offline=!demo&&(!feed.Live||feed.Stopping);
        if(page==7){
            panel.Children.Add(VpnPage());
        }else if(page==9){
            panel.Children.Add(showRunHistory ? RunHistoryPanel() : BenchmarkPanel());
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
                chartBatch=batch;
                try{panel.Children.Add(page>=10?OperationsPage():views[page]());}
                finally{chartBatch=null;}
            }
        }
        if(batch!=null&&batch.Prepare.Count>0){
            var read=plotRead=new CancellationTokenSource();
            if(!samePage||switching){storeState.Text="  …";if(body.Content is UIElement pending)pending.IsHitTestVisible=false;}
            try{
                await System.Threading.Tasks.Task.Run(()=>{
                    foreach(var prepare in batch.Prepare){
                        read.Token.ThrowIfCancellationRequested();
                        prepare();
                    }
                },read.Token);
                if(read.IsCancellationRequested||quitting)return;
                foreach(var finish in batch.Finish)finish();
            }catch(OperationCanceledException)when(read.IsCancellationRequested){return;}
            catch(Exception){
                if(!read.IsCancellationRequested)Note(Tr("No data to display"));
                return;
            }finally{
                if(plotRead==read){plotRead=null;if(body.Content is UIElement prior)prior.IsHitTestVisible=true;Footer();}
                read.Dispose();
            }
        }
        double pos=top?0:body.VerticalOffset;
        bool keepMaintenance=!top&&samePage&&page<=1&&archive==null&&d!=null&&!demo&&
            maintenancePage!=null&&body.Content==maintenancePage;
        bool pinned=keepMaintenance&&body.ScrollableHeight>0&&body.ScrollableHeight-pos<1;
        if(shownPage>=0&&shownPage!=page)RevealHeadOnTab();
        shownCache=cache;shownPage=page;shownPeriod=period;
        if(page<=1&&d!=null&&archive==null&&!demo){
            // Keep the controls mounted when fresh charts replace the metrics above them.
            if(maintenancePage==null)maintenancePage=Stack(maintenanceMetrics,maintenanceHost);
            maintenanceMetrics.Child=panel;
            if(body.Content!=maintenancePage)body.Content=maintenancePage;
            RenderMaintenance();
        }else{
            HideMaintenanceOverlay();
            maintenanceKey=null;
            maintenanceHost.Child=null;maintenanceMetrics.Child=null;
            body.Content=panel;
        }
        if(pinned)body.ScrollToBottom();
        else if(!keepMaintenance)body.ScrollToVerticalOffset(pos);
        if(switching&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast)
            panel.BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(.83,1,TimeSpan.FromMilliseconds(110)){FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
    }
}
