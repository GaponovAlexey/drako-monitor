using static Loc;
using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;

enum VpnMode { Web, Tls, Udp, WebOnly, TlsOnly, Proxy, Traffic, SafeWeb, SafeTls, SafeUdp, SafeWebOnly, SafeTlsOnly }

partial class Vpn {
    public VpnMode Mode=VpnMode.SafeWeb;
    public static VpnMode BaseMode(VpnMode m)=>m>=VpnMode.SafeWeb?m-7:m;
    public static bool SupportsFilter(VpnMode m)=>BaseMode(m)<=VpnMode.TlsOnly;
    public static VpnMode Policy(VpnMode m,bool enabled)=>BaseMode(m)+(enabled&&SupportsFilter(m)?7:0);
    public bool Filter {
        get{
            var m=Destination??Mode;
            return SupportsFilter(m)?m>=VpnMode.SafeWeb:Preference;
        }
    }
    static string PreferencePath=>Path.Combine(Profile.Root,"dns-filter-disabled");
    static bool Preference=>!File.Exists(PreferencePath);
    public async Task FilterChanged(bool enabled){
        var m=Destination??Mode;
        if(!SupportsFilter(m)||Busy||Recovery||Pending!="")return;
        await Choose(Policy(m,enabled));
        if(Filter!=enabled)return;
        try{
            Directory.CreateDirectory(Profile.Root);
            if(enabled)File.Delete(PreferencePath);else File.WriteAllText(PreferencePath,"1");
        }catch{SwitchError="VPN setup failed";update();}
    }

    LoopbackBridge bridge;
    public static bool Full(VpnMode m)=>BaseMode(m)<=VpnMode.Udp||m==VpnMode.Traffic;
    static string Service(VpnMode m){
        switch(m){
            case VpnMode.SafeWeb:case VpnMode.SafeWebOnly:return "10.86.43.4";
            case VpnMode.SafeTls:case VpnMode.SafeTlsOnly:return "10.86.43.5";
            case VpnMode.Web:case VpnMode.WebOnly:return "10.86.43.1";
            case VpnMode.Tls:case VpnMode.TlsOnly:return "10.86.43.2";
            case VpnMode.Proxy:return "10.86.43.3";
            default:return null;
        }
    }
    static string Header(string template,VpnMode m)=>Header(template,m,Dco(TunnelAdapter()));
    static string Header(string template,VpnMode m,bool dco){
        int start=template.IndexOf("redirect-gateway ",StringComparison.Ordinal);
        int end=template.IndexOf("disable-dco",StringComparison.Ordinal);
        string policy="# Drako mode "+m+"\nroute-nopull\n";
        if(Full(m))policy+=template.Substring(start,template.IndexOf("block-outside-dns",StringComparison.Ordinal)-start);
        string dest=Service(m);
        if(dest!=null)policy+="route "+dest+" 255.255.255.255 vpn_gateway\n";
        if(m!=VpnMode.Proxy&&m!=VpnMode.Traffic)
            policy+="block-outside-dns\ndhcp-option DNS "+(dest??(m==VpnMode.SafeUdp?"1.1.1.2\ndhcp-option DNS 1.0.0.2":"1.1.1.1\ndhcp-option DNS 1.0.0.1"))+"\n";
        string driver=template.Substring(end);
        if(dco)driver=driver.Replace("disable-dco\nwindows-driver tap-windows6\n","windows-driver ovpn-dco\n");
        return template.Substring(0,start)+policy+driver;
    }
    void Prepare(){
        string path=FileFor(Selected.Id);
        var raw=ReadProfile(path);
        if(Parse(raw,out _,out var template)!=Selected.Address)throw new InvalidDataException();
        var next=Header(template,Mode)+raw.Substring(raw.IndexOf("<ca>",StringComparison.Ordinal));
        if(raw!=next){
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".new";
            try{
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var w=new StreamWriter(f,new System.Text.UTF8Encoding(false)))w.Write(next);
                File.Replace(tmp,path,null);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        Selected.Current=Mode;
    }
    static bool Matches(NetworkInterface a,VpnMode m){
        var props=a.GetIPProperties();
        int index=props.GetIPv4Properties().Index;
        string dest=Service(m);
        if(dest!=null&&(GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(dest).GetAddressBytes(),0),out var nic)!=0||nic!=index))return false;
        if(m!=VpnMode.Traffic&&m!=VpnMode.Proxy&&!props.DnsAddresses.Any(ip=>ip.ToString()==(dest??(m==VpnMode.SafeUdp?"1.1.1.2":"1.1.1.1"))))return false;
        return GetBestInterface(0x01010101,out var x)==0&&GetBestInterface(0x01010995,out var y)==0&&
               (Full(m)?x==index&&y==index:x!=index&&y!=index);
    }

    sealed class LoopbackBridge:IDisposable {
        readonly TcpListener listener=new TcpListener(IPAddress.Loopback,1080);
        readonly IPAddress local;
        public readonly int Index;
        readonly System.Threading.CancellationTokenSource stop=new System.Threading.CancellationTokenSource();
        public LoopbackBridge(int index,string address){
            Index=index;local=IPAddress.Parse(address);
            listener.ExclusiveAddressUse=true;listener.Start(32);
            _=Accept();
        }
        async Task Accept(){
            try{
                while(!stop.IsCancellationRequested){
                    var client=await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    _=Relay(client);
                }
            }catch(ObjectDisposedException){}catch(SocketException){}
        }
        async Task Relay(TcpClient client){
            using(client)
            using(var link=new TcpClient(AddressFamily.InterNetwork))
            using(stop.Token.Register(()=>{client.Close();link.Close();})){
                try{
                    link.Client.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,IPAddress.HostToNetworkOrder(Index));
                    link.Client.Bind(new IPEndPoint(local,0));
                    await link.ConnectAsync(IPAddress.Parse(Service(VpnMode.Proxy)),1080).ConfigureAwait(false);
                    var a=client.GetStream();var b=link.GetStream();
                    await Task.WhenAny(Copy(a,b),Copy(b,a)).ConfigureAwait(false);
                }catch(Exception e)when(e is SocketException||e is IOException||e is InvalidOperationException){}
            }
        }
        static async Task Copy(Stream a,Stream b){
            try{await a.CopyToAsync(b).ConfigureAwait(false);}catch(IOException){}catch(ObjectDisposedException){}
        }
        public void Dispose(){stop.Cancel();listener.Stop();}
    }
    void StopBridge(){bridge?.Dispose();bridge=null;}
}

partial class MonitorWindow {
    bool expandModes;
    static readonly string[] protectionHints={
        "On public Wi-Fi, hide your IP from sites and encrypt DNS over HTTPS to prevent snooping.",
        "Use a dedicated TLS channel for private DNS and hide your IP when port 853 is available.",
        "For older gateways, hide your IP while DNS travels unencrypted beyond the VPN server.",
        "Keep your usual IP for local sites while HTTPS protects system DNS from snooping.",
        "For direct browsing, protect only system DNS with TLS and keep your real IP visible.",
        "Use SOCKS5 for one browser to hide its IP without redirecting other apps.",
        "With custom DNS, hide your IP through the VPN but leave DNS protection to your resolver.",
    };
    static TextBlock Level(VpnMode m){
        bool high=m==VpnMode.Web||m==VpnMode.Tls;
        return T(Tr(high?"High protection":Vpn.Full(m)?"Moderate protection":m==VpnMode.Proxy?"App protection":"DNS protection only"),
            13,high?Teal:Vpn.Full(m)?Amber:Violet,true);
    }
    static string ModeName(VpnMode m){
        m=Vpn.BaseMode(m);
        if(m==VpnMode.Proxy)return Tr("Local proxy");
        if(m==VpnMode.Traffic)return Tr("Traffic only");
        return Tr(Vpn.Full(m)?"Traffic and DNS":"DNS only")+" ("+
            (m==VpnMode.Udp?"UDP":m==VpnMode.Tls||m==VpnMode.TlsOnly?"TLS":"HTTPS")+")";
    }
    Button ModeRow(VpnMode mode,bool chosen,bool expanded,bool locked){
        var name=ModeName(mode);
        var row=Btn(name,()=>{
            if(expanded){
                expandModes=!demo&&(vpn.Active!=null||vpn.Managed||vpn.Destination.HasValue);
                if(!demo){vpnInfo=vpn.Notice=vpn.SwitchError="";_=vpn.Choose(Vpn.Policy(mode,vpn.Filter));}
            }else expandModes=true;
            UpdateVpn();
        },stretch:true);
        System.Windows.Automation.AutomationProperties.SetName(row,name);
        row.Height=double.NaN;row.Padding=new Thickness(13,11,13,12);
        row.Margin=new Thickness(0,3,0,3);
        row.IsHitTestVisible=row.Focusable=!locked;
        var normal=Paint(chosen?"#E6F7F3":"#F6F8FB");
        row.Background=normal;
        row.MouseEnter+=(s,e)=>{row.Opacity=1;row.Background=Paint(chosen?"#D9F3ED":"#EDF2F7");};
        row.MouseLeave+=(s,e)=>row.Background=normal;
        var status=Level(mode);
        var badge=new Border{Child=status,Background=Paint(!Vpn.Full(mode)?"#F0EAFF":
            mode==VpnMode.Web||mode==VpnMode.Tls?"#D1F1E9":"#FFF0DC"),
            Padding=new Thickness(9,3,9,4),CornerRadius=new CornerRadius(10),VerticalAlignment=VerticalAlignment.Center};
        var title=WrapText(name,15,Ink,true);
        title.Margin=new Thickness(0,0,8,0);
        var hint=WrapText(Tr(protectionHints[(int)mode]),13,Muted);
        hint.FontWeight=FontWeights.Normal;hint.LineHeight=21;hint.Margin=new Thickness(0,4,0,0);
        var mark=new Border{Width=20,Height=20,CornerRadius=new CornerRadius(10),
            Background=Paint(chosen?Teal:"#DFE6F0"),VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,3,11,0)};
        if(chosen){
            var tick=T(!demo&&vpn.Destination.HasValue?"…":"✓",13,"#FFFFFF",true);tick.HorizontalAlignment=HorizontalAlignment.Center;mark.Child=tick;
        }else mark.Child=new Border{Width=14,Height=14,CornerRadius=new CornerRadius(7),Background=Paint("#FFFFFF")};
        var content=new DockPanel();DockPanel.SetDock(mark,Dock.Left);content.Children.Add(mark);
        content.Children.Add(Stack(Pair(title,badge),hint));row.Content=content;
        return row;
    }
    FrameworkElement ModeMenu(bool locked){
        var m=demo?VpnMode.Web:Vpn.BaseMode(vpn.Destination??vpn.Mode);
        var p=Stack();
        bool expanded=expandModes&&!locked;
        var heading=Heading(Tr("Mode"),"network",17);
        if(locked)p.Children.Add(heading);
        else{
            var toggleModes=Btn(Tr(expanded?"Close":"Change")+(expanded?"   ▴":"   ▾"),()=>{
                expandModes=!expandModes;UpdateVpn();
            });
            toggleModes.Height=33;toggleModes.Margin=new Thickness(0,0,0,5);
            p.Children.Add(Pair(heading,toggleModes));
        }
        if(expanded){
            if(!demo&&vpn.Destination.HasValue){
                var progress=new ProgressBar{IsIndeterminate=true,Height=3,Foreground=Paint(Teal),Background=Paint("#D9F4ED"),
                    BorderThickness=new Thickness(0),Margin=new Thickness(0,2,0,6)};
                p.Children.Add(progress);
            }
            foreach(var option in new[]{VpnMode.Web,VpnMode.Tls,VpnMode.Udp,VpnMode.Traffic,VpnMode.WebOnly,VpnMode.TlsOnly,VpnMode.Proxy})
                p.Children.Add(ModeRow(option,option==m,true,false));
        }else{
            p.Children.Add(ModeRow(m,true,false,locked));
            if(m==VpnMode.Proxy)p.Children.Add(T("SOCKS5h   ·   127.0.0.1:1080",14,Teal));
            if(!demo&&vpn.Destination.HasValue)p.Children.Add(WrapText(Tr("Switching securely…"),13,Teal));
        }
        if(!demo)p.Children.Add(FilterRow());
        return Card(p);
    }
}
