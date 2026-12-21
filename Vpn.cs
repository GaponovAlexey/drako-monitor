using static Loc;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

sealed partial class Vpn : IDisposable {
    public bool Offloaded;
    public sealed class Endpoint {
        public bool Offload;
        public string Id,Address;
        public VpnMode Current;
        public long Offset;
        public DateTime Created;
        public string LastState="",Handshake="",Cipher="";
        public bool Verified=>Handshake.Contains("TLSv1.3")&&Handshake.Contains("X25519MLKEM768")&&
            Handshake.Contains("ML-DSA-65")&&Cipher.Contains("Data Channel: cipher 'AES-256-GCM'");
        public void ReadLog(string file){
            using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                var created=File.GetCreationTimeUtc(file);
                if(created!=Created||Offset>f.Length){
                    Created=created;Offset=0;Offload=false;LastState=Handshake=Cipher="";
                }
                f.Position=Offset;
                using(var reader=new StreamReader(f)){
                    string line;
                    while((line=reader.ReadLine())!=null){
                        if(line.IndexOf("DCO device ",StringComparison.OrdinalIgnoreCase)>=0&&line.Contains(" opened"))Offload=true;
                        if(line.Contains("Control Channel: TLS")){
                            // A TLS rekey does not repeat tunnel initialization or the data cipher line.
                            if(LastState!="boot"&&!LastState.Contains(",CONNECTED,SUCCESS,"))LastState=Cipher="";
                            Handshake=line;
                        }else if(line.Contains("Data Channel: cipher"))Cipher=line;
                        else if(line.Contains(">STATE:"))LastState=line;
                        else if(line.Contains("Initialization Sequence Completed")&&file==AutoLog)LastState="boot";
                        else if(line.Contains("Exiting due to fatal error")||line.Contains("process exiting")||line.Contains("process restarting"))LastState="";
                    }
                    Offset=f.Position;
                }
            }
        }
        public string Name=>Id.Substring(8).Replace('-',' ');
    }
    const string Prefix="DrakoPQ-";
    static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"OpenVPN");
    static readonly string Config=Path.Combine(Root,"config"),Log=Path.Combine(Root,"log");
    static readonly string Bin=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"OpenVPN","bin");
    static readonly string Gui=Path.Combine(Bin,"openvpn-gui.exe");
    public bool Installed=>File.Exists(Gui)&&File.Exists(Path.Combine(Bin,"openvpn.exe"));
    readonly FileSystemWatcher watch;
    readonly Action update;
    readonly Dispatcher ui;
    readonly DispatcherTimer deadline;
    public readonly List<Endpoint> Servers=new List<Endpoint>();
    public Endpoint Selected,Active;
    public string Pending="",Notice="";
    bool disposed,queued;
    static string FileFor(string id)=>Path.Combine(Config,id+".ovpn");
    // Accept exactly the bundled client policy and inline credentials. Never execute arbitrary profiles.
    static string Parse(string input,out VpnMode mode,out string template){
        if(input.Length>65536||input.Any(c=>c>126||(c<32&&c!='\r'&&c!='\n')))throw new InvalidDataException();
        string text=input.Replace("\r\n","\n").TrimEnd('\n');
        var m=Regex.Match(text,@"\nremote ([0-9.]{7,15}) 1194\n");
        string address=m.Groups[1].Value;
        if(!IPAddress.TryParse(address,out var ip)||address!=ip.ToString()||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)throw new InvalidDataException();
        string header;
        using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("vpn-server.sh"))){
            var policy=reader.ReadToEnd().Replace("\r\n","\n").Split(new[]{"cat <<CLIENT\n","\nCLIENT\n"},StringSplitOptions.None);
            if(policy.Length!=3)throw new InvalidDataException();
            header=policy[1].Replace("$1",address)+"\n";
        }
        template=header;mode=VpnMode.Udp;
        if(!text.StartsWith(header,StringComparison.Ordinal)){
            int pos=text.IndexOf("<ca>",StringComparison.Ordinal);
            if(pos<0)throw new InvalidDataException();
            header=text.Substring(0,pos);
            bool found=false;
            foreach(VpnMode value in Enum.GetValues(typeof(VpnMode))){
                if(header==Header(template,value,false)||header==Header(template,value,true)){mode=value;found=true;break;}
            }
            if(!found)throw new InvalidDataException();
        }
        const string cert=@"-----BEGIN CERTIFICATE-----\n[A-Za-z0-9+/=\n]+-----END CERTIFICATE-----";
        const string key=@"-----BEGIN PRIVATE KEY-----\n[A-Za-z0-9+/=\n]+-----END PRIVATE KEY-----";
        const string control=@"(?:#[^\n]*\n)*-----BEGIN OpenVPN Static key V1-----\n(?:[a-f0-9]{32}\n){16}-----END OpenVPN Static key V1-----";
        var pattern=@"\A<ca>\n"+cert+@"\n</ca>\n<cert>\n"+cert+@"\n</cert>\n<key>\n"+key+@"\n</key>\n<tls-crypt>\n"+control+@"\n</tls-crypt>\z";
        if(!Regex.IsMatch(text.Substring(header.Length),pattern,RegexOptions.None,TimeSpan.FromMilliseconds(150)))throw new InvalidDataException();
        return address;
    }
    static string ReadProfile(string path){
        var f=new FileInfo(path);
        if(f.Length>65536||(f.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        return File.ReadAllText(path);
    }
    public void Import(string file){
        ImportProfile(ReadProfile(file),Path.GetFileNameWithoutExtension(file),null);
    }
    public void ImportProfile(string raw,string name,string expected){
        var address=Parse(raw,out var current,out _);
        if(expected!=null&&address!=expected)throw new InvalidDataException();
        var id=Prefix+Regex.Replace(name,@"[^A-Za-z0-9_-]","-");
        if(id.Length>53)id=id.Substring(0,53);
        if(Servers.Any(e=>e.Address==address))throw new InvalidOperationException();
        if(File.Exists(FileFor(id)))id=Prefix+address.Replace('.','-');
        using(var f=new FileStream(FileFor(id),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var w=new StreamWriter(f,new UTF8Encoding(false)))w.Write(raw);
        Selected=new Endpoint{Id=id,Address=address,Current=current};Servers.Add(Selected);Notice="";
        if(Installed&&Process.GetProcessesByName("openvpn-gui").Length!=0)Command("rescan");
    }
    public Vpn(Dispatcher dispatcher,Action redraw){
        ui=dispatcher;update=redraw;Mode=Policy(VpnMode.Web,Preference);
        Directory.CreateDirectory(Config);Directory.CreateDirectory(Log);
        foreach(string path in Directory.EnumerateFiles(Config,Prefix+"*.ovpn")){
            string id=Path.GetFileNameWithoutExtension(path);
            if(!Regex.IsMatch(id,@"\ADrakoPQ-[a-zA-Z0-9_-]{1,55}\z"))continue;
            try{Servers.Add(new Endpoint{Address=Parse(ReadProfile(path),out var current,out _),Id=id,Current=current});}
            catch{Notice="Invalid VPN profile";}
        }
        Selected=Servers.FirstOrDefault();
        deadline=new DispatcherTimer{Interval=TimeSpan.FromSeconds(60)};
        deadline.Tick+=(s,e)=>{
            deadline.Stop();
            try{Inspect();}catch{Notice="Check OpenVPN GUI";}
            if(Pending!=""){
                try{Command("disconnect "+Pending);}catch{}
                Pending="";Notice="Check OpenVPN GUI";update();
            }
        };
        watch=new FileSystemWatcher(Log,Prefix+"*.log");
        watch.Changed+=Changed;watch.Created+=Changed;watch.Deleted+=Changed;
        watch.EnableRaisingEvents=true;
        NetworkChange.NetworkAddressChanged+=Changed;
        WatchBoot();
        routeEvent=(context,row,change)=>Changed(null,EventArgs.Empty);
        if(NotifyRouteChange2(2,routeEvent,IntPtr.Zero,false,out routeHandle)!=0)routeHandle=IntPtr.Zero;
    }
    delegate void RouteEvent(IntPtr context,IntPtr row,int change);
    readonly RouteEvent routeEvent;
    readonly IntPtr routeHandle;
    [DllImport("iphlpapi.dll")] static extern uint NotifyRouteChange2(ushort family,RouteEvent callback,IntPtr context,[MarshalAs(UnmanagedType.U1)]bool initial,out IntPtr handle);
    [DllImport("iphlpapi.dll")] static extern uint CancelMibChangeNotify2(IntPtr handle);
    void Changed(object sender,EventArgs args){
        lock(this){if(disposed||queued)return;queued=true;}
        // OpenVPN publishes CONNECTED just after the route notification. Coalesce that burst.
        ui.BeginInvoke(new Action(async ()=>{
            await System.Threading.Tasks.Task.Delay(450);
            lock(this){queued=false;if(disposed)return;}
            update();
        }));
    }
    public void Dispose(){
        lock(this){disposed=true;}
        serviceWatch?.Dispose();
        if(routeHandle!=IntPtr.Zero)CancelMibChangeNotify2(routeHandle);
        StopBridge();
        NetworkChange.NetworkAddressChanged-=Changed;watch.Dispose();deadline.Stop();
    }
    static void Command(string command){
        using(var p=Process.Start(new ProcessStartInfo(Gui,"--command "+command){WorkingDirectory=Bin,UseShellExecute=false})){}
    }
    public void Toggle(){
        if(Busy||Managed)return;
        if(Active!=null||Pending!=""){
            StopBridge();Command("disconnect "+(Active?.Id??Pending));
            deadline.Stop();Pending="";Notice="";return;
        }
        if(Selected==null||!Installed)throw new InvalidDataException();
        if(Warp){
            Notice="Disconnect WARP first";return;
        }
        Prepare();
        Selected.Offset=0;Selected.LastState=Selected.Handshake=Selected.Cipher="";
        Command("connect "+Selected.Id);Pending=Selected.Id;Notice="";deadline.Start();
    }
    [DllImport("iphlpapi.dll")] static extern int GetBestInterface(uint ip,out uint index);
    public void Inspect(){
        try{InspectTunnel();}finally{CheckGui();}
    }
    void InspectTunnel(){
        Active=null;Offloaded=false;
        if(Managed){InspectBoot();return;}
        var adapters=NetworkInterface.GetAllNetworkInterfaces().Where(a=>a.OperationalStatus==OperationalStatus.Up&&(Dco(a)||LegacyTap(a))).ToArray();
        foreach(var server in Servers.OrderByDescending(e=>File.GetLastWriteTimeUtc(Path.Combine(Log,e.Id+".log")))){
            string file=Path.Combine(Log,server.Id+".log");
            if(!File.Exists(file))continue;
            server.ReadLog(file);
            var parts=server.LastState.Split(',');
            if(parts.Length<6||parts[1]!="CONNECTED"||parts[2]!="SUCCESS"||parts[4]!=server.Address||!server.Verified)continue;
            var tap=adapters.FirstOrDefault(a=>a.GetIPProperties().UnicastAddresses.Any(ip=>ip.Address.ToString()==parts[3]));
            if(tap==null||(Dco(tap)&&!server.Offload))continue;
            Offloaded=Dco(tap);
            Active=Selected=server;Mode=server.Current;
            if(!Matches(tap,Mode)){
                StopBridge();
                if(Pending!=""){Active=null;continue;}
                Notice="Check VPN routes and DNS";return;
            }
            Pending=Notice="";deadline.Stop();
            StartBridge(tap,parts[3]);
            return;
        }
        StopBridge();
    }
    void StartBridge(NetworkInterface tap,string local){
            if(Mode==VpnMode.Proxy){
                int index=tap.GetIPProperties().GetIPv4Properties().Index;
                if(bridge!=null&&bridge.Index!=index)StopBridge();
                try{if(bridge==null)bridge=new LoopbackBridge(index,local);}
                catch{Notice="Local proxy unavailable";}
            }else StopBridge();
    }
}

partial class MonitorWindow {
    Vpn vpn;
    string vpnInfo="";
    void UpdateVpn(){
        if(IsVisible&&page==7)ShowPage(false);
        else if(vpn!=null){
            try{vpn.Inspect();}catch{vpn.Notice="Check OpenVPN GUI";}
        }
        RefreshLinks();
    }
    Button vpnMenu,vpnAction,vpnSettings;
    Border vpnPanel;
    TextBlock vpnState,vpnRoute,vpnMode;
    Button HeaderLinks(){
        vpnMenu=Btn("",()=>{
            if(vpnPanel.Visibility==Visibility.Visible){CloseVpnMenu();return;}
            if(!demo&&vpn==null){
                try{vpn=new Vpn(Dispatcher,UpdateVpn);vpn.Inspect();}
                catch{vpnInfo="Check OpenVPN GUI";}
            }
            vpnPanel.Visibility=Visibility.Visible;
            var point=vpnMenu.TranslatePoint(new Point(vpnMenu.ActualWidth,vpnMenu.ActualHeight),windowStage);
            vpnPanel.Margin=new Thickness(0,point.Y+5,Math.Max(8,windowStage.ActualWidth-point.X-5),0);
            RefreshLinks();
            vpnSettings.Focus();
        },true);
        vpnMenu.Height=42;
        vpnState=T("",13,Teal,true);
        vpnRoute=T("",15,Ink,true);
        vpnRoute.Margin=new Thickness(0,10,0,2);
        vpnMode=WrapText("",12);
        vpnMode.Margin=new Thickness(0,0,0,12);
        vpnSettings=Btn("",()=>{CloseVpnMenu();SelectPage(7);});

        vpnAction=Btn("",()=>{CloseVpnMenu();ToggleDrako();});
        vpnAction.Margin=new Thickness(2,7,2,0);
        vpnPanel=Card(Stack(Pair(Heading("Drako VPN","VPN"),vpnState),vpnRoute,vpnMode,vpnSettings,vpnAction));
        vpnPanel.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=22,ShadowDepth=5,Direction=270,Opacity=.28};
        vpnPanel.Width=346;vpnPanel.Visibility=Visibility.Collapsed;
        vpnPanel.HorizontalAlignment=HorizontalAlignment.Right;vpnPanel.VerticalAlignment=VerticalAlignment.Top;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(vpnPanel,true);
        System.Windows.Controls.Panel.SetZIndex(vpnPanel,10);
        windowStage.Children.Add(vpnPanel);
        PreviewMouseDown+=(s,e)=>{if(!vpnMenu.IsMouseOver&&!vpnPanel.IsMouseOver)CloseVpnMenu();};
        PreviewKeyDown+=(s,e)=>{
            if(vpnPanel.Visibility!=Visibility.Visible)return;
            if(e.Key==System.Windows.Input.Key.Escape){CloseVpnMenu();vpnMenu.Focus();e.Handled=true;}
            else if(System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control)CloseVpnMenu();
        };
        Deactivated+=(s,e)=>CloseVpnMenu();
        SizeChanged+=(s,e)=>CloseVpnMenu();
        return vpnMenu;
    }
    void CloseVpnMenu(){
        if(vpnPanel.Visibility!=Visibility.Visible)return;
        vpnPanel.Visibility=Visibility.Collapsed;
        RefreshLinks();
    }
    string VpnCommandLabel(bool managed,bool recovery,bool busy,bool installed,bool online,bool waiting,bool selected)=>
        Tr(busy?"Applying…":recovery?"Restore direct internet":managed?"Disable automatic VPN":!installed?"Install OpenVPN":online?"Disconnect VPN":waiting?"Cancel":!selected?"Add server":"Connect VPN");
    void RefreshLinks(){
        if(vpnMenu==null)return;
        bool busy=vpn?.Busy==true,managed=vpn?.Managed==true,recovery=vpn?.Recovery==true;
        bool online=demo||vpn?.Active!=null,waiting=busy||managed&&!online||!string.IsNullOrEmpty(vpn?.Pending);
        bool expanded=vpnPanel.Visibility==Visibility.Visible;
        var state=Tr(recovery?"Network locked":busy?"Applying…":online?"Connected":waiting?"Connecting…":"Not connected");
        string color=recovery||waiting?Amber:online?Teal:Muted;
        vpnMenu.Content=Line(Symbol("VPN",20,color),T("  VPN   "+(expanded?"▴":"▾"),13,color,true));
        vpnMenu.Background=Paint(online?"#D9F4ED":Bg);
        vpnMenu.ToolTip="Drako VPN · "+state;
        System.Windows.Automation.AutomationProperties.SetName(vpnMenu,"Drako VPN · "+state);
        if(!expanded)return;
        System.Windows.Automation.AutomationProperties.SetName(vpnSettings,Tr("VPN settings"));
        vpnSettings.Content=Line(Symbol("gear",18),T("  "+Tr("VPN settings"),13,Ink,true));
        vpnState.Text=state;vpnState.Foreground=Paint(color);
        vpnRoute.Text=demo?"Canada":(vpn?.Active??vpn?.Selected)?.Name??Tr("Add server");
        vpnMode.Text=demo?ModeName(VpnMode.SafeWeb):vpn==null?Tr("Check OpenVPN GUI"):ModeName(vpn.Mode);
        vpnAction.Content=VpnCommandLabel(managed,recovery,busy,demo||vpn?.Installed==true,online,waiting,demo||vpn?.Selected!=null);
        vpnAction.IsEnabled=!demo&&!busy&&vpn!=null;
        vpnAction.Background=Paint(online||managed||recovery?"#FFE3C2":"#D9F4ED");
        vpnAction.Foreground=Paint(online||managed||recovery?"#863500":Teal);
    }
    void ToggleDrako(){
        if(demo||vpn?.Busy==true)return;
        if(vpn==null||vpn.Recovery||(!vpn.Managed&&vpn.Active==null&&vpn.Pending==""&&(!vpn.Installed||vpn.Selected==null))){
            if(page!=7){SelectPage(7);return;}
            if(vpn==null)return;
            if(!vpn.Recovery&&!vpn.Managed){
                if(!vpn.Installed)OpenLink("https://openvpn.net/community-downloads/");
                else ImportVpn();
                return;
            }
        }
        try{
            vpnInfo="";expandModes=false;
            if(vpn.Managed||vpn.Recovery){_=vpn.ChangeBoot(false);return;}
            if(vpn.Active==null&&vpn.Pending==""){
                if(vpn.Warp){Note(Tr("Disconnect WARP first"));return;}
                if(vpn.Boot){_=vpn.ChangeBoot(true);return;}
            }
            vpn.Toggle();
        }catch{vpnInfo="Check OpenVPN GUI";Note(Tr(vpnInfo));}
        UpdateVpn();
    }
    void ImportVpn(){
        if(demo)return;
        var picker=new Microsoft.Win32.OpenFileDialog{Filter="Drako VPN (*.ovpn)|*.ovpn",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        try{vpn.Import(picker.FileName);vpnInfo="";}
        catch(InvalidOperationException){vpnInfo="Server already listed";}
        catch{vpnInfo="Invalid VPN profile";}
        UpdateVpn();
    }
    static void OpenLink(string url){
        try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
        catch{MessageBox.Show(url,"Drako Monitor");}
    }
    UIElement VpnPage(){
        try{
            if(!demo){
                if(vpn==null)vpn=new Vpn(Dispatcher,UpdateVpn);
                vpn.Inspect();
            }
            bool recovery=!demo&&vpn.Recovery;
            bool managed=!demo&&vpn.Managed,busy=!demo&&vpn.Busy;
            bool online=demo||vpn.Active!=null,waiting=!demo&&(vpn.Pending!=""||managed&&!online||busy);
            bool installed=demo||vpn.Installed;
            var entries=demo?new[]{new Vpn.Endpoint{Id="DrakoPQ-Canada",Address="192.0.2.10"},
                new Vpn.Endpoint{Id="DrakoPQ-Germany",Address="203.0.113.22"}}:vpn.Servers.ToArray();
            var selected=demo?entries[0]:vpn.Selected;
            var box=Stack();
            box.Margin=new Thickness(15,12,15,12);
            void Center(FrameworkElement el,int space){
                el.HorizontalAlignment=HorizontalAlignment.Center;
                el.Margin=new Thickness(0,space,0,0);box.Children.Add(el);
            }
            var ring=new Border{CornerRadius=new CornerRadius(72),Width=144,Height=144,
                Background=Paint(online?"#E2F7F1":"#F1F5FA"),Child=Symbol("VPN",78,online?Teal:Muted)};
            Center(ring,8);
            Center(T(Tr(recovery?"Network locked":busy?"Applying…":online&&!demo&&vpn.Notice!=""?"Check OpenVPN GUI":online?"Connected":waiting?"Connecting…":"Not connected"),23,online?Teal:Ink,true),17);
            Center(T(selected==null?Tr("Add server"):selected.Name+"   ·   "+selected.Address,15),8);
            bool switching=!demo&&vpn.Destination.HasValue;
            RefreshLinks();
            var main=Btn(VpnCommandLabel(managed,recovery,busy,installed,online,waiting,selected!=null),ToggleDrako,false,true);
            main.IsHitTestVisible=main.Focusable=!demo&&!busy;main.MinWidth=196;main.Height=48;
            if(!busy&&(managed||recovery||online&&installed)){
                main.Background=Paint("#FFE3C2");
                main.Foreground=Paint("#863500");
                main.MouseEnter+=(s,e)=>{main.Opacity=1;main.Background=Paint("#FFD29E");};
                main.MouseLeave+=(s,e)=>main.Background=Paint("#FFE3C2");
            }
            if(switching){
                Center(T(ModeName(vpn.Destination.Value),17,Teal,true),18);
                Center(WrapText(Tr("Choose another mode at any time."),14),8);
            }else Center(main,22);
            if(!demo&&!online&&!waiting&&!recovery){
                var auto=Option(Tr("Start with Windows and reconnect"),vpn.Boot);
                auto.Click+=(s,e)=>{vpn.Boot=auto.IsChecked==true;UpdateVpn();};
                Center(auto,17);
                if(vpn.Boot&&Vpn.Full(vpn.Mode)){
                    var protect=Option(Tr("Block internet on VPN loss"),vpn.Protection);
                    protect.Click+=(s,e)=>vpn.Protection=protect.IsChecked==true;
                    Center(protect,10);
                }
            }
            if(managed&&!busy)Center(WrapText(Tr(vpn.Armed?"Auto VPN · Network lock":"Start with Windows and reconnect"),14,Teal,true),14);
            if(!demo&&!Vpn.Full(vpn.Mode))Center(WrapText(Tr("Direct traffic stays online."),14,Amber),10);
            Center(T(Tr("Hybrid post-quantum VPN"),14,Teal,true),20);
            Center(T("X25519 + ML-KEM-768   ·   AES-256-GCM"+(!demo&&online&&vpn.Offloaded?"   ·   DCO":""),13,Muted),6);
            string warning=demo?"":recovery?"Network locked":vpnInfo!=""?vpnInfo:vpn.SwitchError!=""?vpn.SwitchError:vpn.Notice;
            if(warning!="")Center(WrapText(Tr(warning),14,Amber,true),10);
            var add=Btn("+  "+Tr("Add server"),ImportVpn,true);
            add.IsHitTestVisible=add.Focusable=!demo&&!waiting&&!online;
            var list=Stack(Pair(Heading(Tr("Exit server"),"hosts",17),add));
            if(entries.Length==0)list.Children.Add(WrapText(Tr("Import a private .ovpn file from your Drako VPN server."),14));
            foreach(var item in entries){
                bool chosen=selected==item;
                var select=Btn(item.Name,()=>{if(demo||online||waiting)return;vpn.Selected=item;vpn.Notice=vpnInfo="";UpdateVpn();},chosen);
                select.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                select.Height=65;select.Margin=new Thickness(0,10,0,0);
                var body=Pair(Stack(T(item.Name,14,chosen?Teal:Ink,true),T(item.Address,13,Muted)),Symbol(chosen?"VPN":"network",24,chosen?Teal:Muted));
                select.SizeChanged+=(s,e)=>body.Width=Math.Max(10,select.ActualWidth-36);
                select.Content=body;
                select.IsHitTestVisible=select.Focusable=!online&&!waiting&&!demo;
                list.Children.Add(select);
            }
            if(online){
                var hint=WrapText(Tr("Disconnect before switching servers."),13);
                hint.Margin=new Thickness(0,10,0,2);list.Children.Add(hint);
            }
            var guide=Btn(Tr("Setup guide"),()=>OpenLink("https://github.com/GaponovAlexey/drako-monitor#vpn"),true);
            guide.IsEnabled=!demo;
            var right=Stack(ModeMenu(demo||recovery||!switching&&(busy||waiting&&!managed)),Card(list),Card(Pair(T("TLS 1.3   ·   ML-DSA-65   ·   UDP 1194",14,Muted),guide)));
            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(right,1);grid.Children.Add(Card(box));grid.Children.Add(right);
            if(demo)return grid;
            speedPanel=Stack();
            MeasureTraffic();RenderSpeed();
            return Stack(grid,speedPanel);
        }catch{return Card(WrapText(Tr("Check OpenVPN GUI"),15,Amber));}
    }
}
