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

enum VpnMode { Web, Tls, Udp, WebOnly, TlsOnly, Proxy, Traffic }

partial class Vpn {
    public VpnMode Mode=VpnMode.Web;

    LoopbackBridge bridge;
    public static bool Full(VpnMode m)=>m<=VpnMode.Udp||m==VpnMode.Traffic;
    static string Service(VpnMode m){
        switch(m){
            case VpnMode.Web:case VpnMode.WebOnly:return "10.86.43.1";
            case VpnMode.Tls:case VpnMode.TlsOnly:return "10.86.43.2";
            case VpnMode.Proxy:return "10.86.43.3";
            default:return null;
        }
    }
    static string Header(string template,VpnMode m){
        int start=template.IndexOf("redirect-gateway ",StringComparison.Ordinal);
        int end=template.IndexOf("disable-dco",StringComparison.Ordinal);
        string policy="# Drako mode "+m+"\nroute-nopull\n";
        if(Full(m))policy+=template.Substring(start,template.IndexOf("block-outside-dns",StringComparison.Ordinal)-start);
        string dest=Service(m);
        if(dest!=null)policy+="route "+dest+" 255.255.255.255 vpn_gateway\n";
        if(m!=VpnMode.Proxy&&m!=VpnMode.Traffic)
            policy+="block-outside-dns\ndhcp-option DNS "+(dest??"1.1.1.1\ndhcp-option DNS 1.0.0.1")+"\n";
        return template.Substring(0,start)+policy+template.Substring(end);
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
        if(m!=VpnMode.Traffic&&m!=VpnMode.Proxy&&!props.DnsAddresses.Any(ip=>ip.ToString()==(dest??"1.1.1.1")))return false;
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
    static string ModeName(VpnMode m){
        if(m==VpnMode.Proxy)return Tr("Local proxy");
        if(m==VpnMode.Traffic)return Tr("Traffic only");
        return Tr(Vpn.Full(m)?"Traffic and DNS":"DNS only")+" ("+
            (m==VpnMode.Udp?"UDP":m==VpnMode.Tls||m==VpnMode.TlsOnly?"TLS":"HTTPS")+")";
    }
    FrameworkElement ModeMenu(bool locked){
        var m=demo?VpnMode.Web:vpn.Mode;
        var p=Stack(Heading(Tr("Mode"),"network",17));
        var button=Btn(ModeName(m)+(locked?"":expandModes?"     ▲":"     ▼"),()=>{expandModes=!expandModes;UpdateVpn();},true);
        button.IsHitTestVisible=button.Focusable=!locked;
        button.Margin=new Thickness(0,10,0,9);button.Height=44;p.Children.Add(button);
        if(expandModes&&!locked){
            foreach(VpnMode option in Enum.GetValues(typeof(VpnMode))){
                var b=Btn((m==option?"✓   ":"")+ModeName(option),()=>{
                    vpn.Mode=option;expandModes=false;vpnInfo=vpn.Notice="";UpdateVpn();
                },option==m);
                b.Margin=new Thickness(0,2,0,2);p.Children.Add(b);
            }
        }
        string hint=m==VpnMode.Proxy?"SOCKS5h   ·   127.0.0.1:1080":m==VpnMode.Traffic?Tr("System DNS stays unchanged."):
            m==VpnMode.Udp?Tr("Plain DNS from server to resolver."):Vpn.Full(m)?Tr("IPv4 and DNS use the tunnel. IPv6 is blocked. No kill switch."):Tr("Only DNS uses the tunnel. Your IP stays visible.");
        p.Children.Add(WrapText(hint,14,m==VpnMode.Traffic||m==VpnMode.Udp?Amber:Muted));
        if(m!=VpnMode.Proxy&&m!=VpnMode.Traffic&&m!=VpnMode.Udp)
            p.Children.Add(WrapText("VPN → Cloudflare   ·   "+(m==VpnMode.Web||m==VpnMode.WebOnly?"DoH":"DoT")+"   ·   X25519MLKEM768",14,Teal));
        if(locked&&!demo)p.Children.Add(WrapText(Tr("Disconnect to change mode."),14));
        return Card(p);
    }
}
