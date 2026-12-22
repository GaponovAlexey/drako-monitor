using System.Linq;
using static Loc;
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class MonitorWindow {
    static string SetupPayload(){
        string Read(string name){
            using(var r=new StreamReader(typeof(MonitorWindow).Assembly.GetManifestResourceStream(name)))
                return r.ReadToEnd().Replace("\r","");
        }
        string Pack(string name)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(Read(name)),Base64FormattingOptions.InsertLineBreaks).Replace("\r","");
        return Read("setup.sh").Replace("@NGINX_SETUP@",Read("nginx-setup.py")).Replace("@MINUTE_SETUP@",Read("minute-install.sh").Replace("@COUNTERS@",Pack("counters.py")).Replace("@MINUTE@",Pack("minute.py"))).Replace("@INSTALLER@",Pack("vpn-server.sh")).Replace("@SOURCE@",Pack("vpn-gateway.go")).TrimEnd()+"\n";
    }
    static bool PublicV4(string address){
        if(!System.Net.IPAddress.TryParse(address,out var ip)||ip.ToString()!=address)return false;
        var b=ip.GetAddressBytes();
        return b.Length==4&&b[0]>0&&b[0]<224&&b[0]!=10&&b[0]!=127&&
            !(b[0]==192&&b[1]==168||b[0]==172&&b[1]>=16&&b[1]<=31||b[0]==169&&b[1]==254||b[0]==100&&b[1]>=64&&b[1]<=127);
    }
    static bool VerifyFirewall(Profile profile,string token){
        using(var check=new Process()){
            var si=profile.Command();
            int offset=si.Arguments.IndexOf("-F ",StringComparison.Ordinal);
            si.Arguments=si.Arguments.Insert(offset,"-o ControlMaster=no -o ControlPath=none ");
            si.RedirectStandardInput=si.RedirectStandardOutput=si.RedirectStandardError=si.CreateNoWindow=true;
            check.StartInfo=si;
            check.Start();
            check.BeginErrorReadLine();
            var reply=check.StandardOutput.ReadToEndAsync();
            Feed.Write(check,"set -e\ns=(); if (( EUID )); then s=(sudo -n); fi\n"+
                "unit=drako-fw-"+token+".timer\n"+
                "\"${s[@]}\" systemctl is-active --quiet \"$unit\"\n"+
                "\"${s[@]}\" systemctl stop \"$unit\"\n"+
                "\"${s[@]}\" env LC_ALL=C ufw status | grep -qx 'Status: active'\necho VERIFIED-"+token+"\nexit\n");
            check.StandardInput.Close();
            if(!check.WaitForExit(30000)){check.Kill();return false;}
            return check.ExitCode==0&&reply.Result.TrimEnd().EndsWith("VERIFIED-"+token,StringComparison.Ordinal);
        }
    }
    static bool InstallClient(){
        var tool=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","winget.exe");
        if(!File.Exists(tool))return false;
        using(var installer=Process.Start(new ProcessStartInfo(tool,
            "install --id OpenVPNTechnologies.OpenVPN --exact --source winget --scope machine --silent --disable-interactivity"){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory})){
            if(!installer.WaitForExit(210000))return false;
            return installer.ExitCode==0;
        }
    }
    static async Task<string> ApplySetup(Process ssh,Profile profile,bool gateway,bool firewall,bool geo,bool archive,bool nginx){
        string token=Guid.NewGuid().ToString("N");
        string Bit(bool value)=>value?"1 ":"0 ";
        Feed.Write(ssh,"APPLY "+Bit(gateway)+Bit(firewall)+Bit(geo)+Bit(archive)+Bit(nginx)+string.Join(" ",new[]{profile.Database,profile.Role,profile.PgPort}.Select(x=>x==""?"-":x))+" "+token+"\n");
        string raw=null;
        bool verified=!firewall,complete=false;
        while(await ssh.StandardOutput.ReadLineAsync() is string line){
            if(line=="FIREWALL "+token&&firewall&&!verified){
                bool ok;
                try{ok=VerifyFirewall(profile,token);}catch{ok=false;}
                if(!ok)throw new Exception(Tr("SSH check failed. UFW rollback scheduled."));
                verified=true;
                Feed.Write(ssh,"VERIFIED\n");
            }else if(line.StartsWith("PROFILE ",StringComparison.Ordinal)&&gateway&&raw==null&&line.Length<90000){
                raw=Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(8)));
            }else if(line=="DONE "+token)complete=true;
        }
        ssh.WaitForExit();
        if(ssh.ExitCode==31)throw new Exception(Tr("NgRollback"));
        if(ssh.ExitCode==30)throw new Exception(Tr("NgFailed"));
        if(ssh.ExitCode==20||ssh.ExitCode==21)throw new Exception(Tr("Check UFW rules and SSH access."));
        if(ssh.ExitCode==22||ssh.ExitCode==0&&gateway&&raw==null)throw new Exception(Tr("Check Docker, TUN and UDP 1194."));
        if(ssh.ExitCode!=0||!verified||!complete)
            throw new Exception(Tr("Setup incomplete. Check APT and internet access, then run setup again."));
        return raw;
    }
    async Task<bool> PrepareServer(Window dialog, bool saveOnly, Profile p, ScrollViewer scroll, StackPanel footer){
        var original=scroll.Content;
        var review=Stack();
        var back=Btn(Tr("Cancel"),()=>{});
        var accept=Btn(saveOnly?Tr("Save"):Tr("Connect via SSH"),()=>{},false,true);
        var row=Pair(back,accept);
        row.Margin=new Thickness(28,10,26,20);
        var panel=(DockPanel)dialog.Content;
        DockPanel.SetDock(row,Dock.Bottom);
        panel.Children.Insert(0,row);
        footer.Visibility=Visibility.Collapsed;
        scroll.Content=review;
        scroll.ScrollToHome();
        var choice=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool applying=false;
        void Closing(object sender,System.ComponentModel.CancelEventArgs e){
            if(applying)e.Cancel=true;
            else choice.TrySetResult(false);
        }
        dialog.Closing+=Closing;
        back.Click+=(s,e)=>choice.TrySetResult(false);
        accept.Click+=(s,e)=>choice.TrySetResult(true);
        accept.Visibility=Visibility.Collapsed;
        void Show(string text,string color=Muted,bool bold=false){
            var t=WrapText(text,15,color,bold);
            t.Margin=new Thickness(8,6,8,6);review.Children.Add(t);
        }
        Show(Tr("Automatic setup"),Ink,true);
        Show((p.User==""?"":p.User+"@")+p.Host+(p.Config!=""&&p.Port=="22"?"":"  ·  "+p.Port),Teal,true);
        var status=WrapText(Tr("Checking server…"),15,Muted);
        status.Margin=new Thickness(8,10,8,10);review.Children.Add(status);
        using(var ssh=new Process()){
            bool started=false;
            string error=null;
            try{
                var si=p.Command();
                si.CreateNoWindow=si.RedirectStandardOutput=si.RedirectStandardError=si.RedirectStandardInput=true;
                si.StandardOutputEncoding=si.StandardErrorEncoding=new UTF8Encoding(false);
                ssh.StartInfo=si;

                ssh.ErrorDataReceived+=(s,e)=>{if(e.Data!=null)error=Feed.Reason(e.Data)??error;};
                started=ssh.Start();
                ssh.BeginErrorReadLine();
                var probe=Task.Run(async ()=>{
                    Feed.Write(ssh,SetupPayload());
                    for(int i=0;i<32;i++){
                        string line=await ssh.StandardOutput.ReadLineAsync();
                        if(line==null)break;
                        var match=Regex.Match(line,@"^DM44 ([01]{15}[012]) ([0-9.]{1,15}) ([0-9]{1,5}) ([a-z0-9 -]{0,160})$");
                        if(match.Success)return match;
                    }
                    return null;
                });
                var limit=Task.Delay(25000);
                var winner=await Task.WhenAny(probe,limit,choice.Task);
                if(winner==choice.Task)return false;
                if(winner==limit)throw new Exception(Tr("Connection timed out. Check the host, SSH port and network."));
                var plan=await probe;
                if(plan==null){
                    if(ssh.WaitForExit(500))ssh.WaitForExit();
                    throw new Exception(error??Tr("Check SSH, Linux and Bash."));
                }
                string flags=plan.Groups[1].Value, address=plan.Groups[2].Value,port=plan.Groups[3].Value,packages=plan.Groups[4].Value.Trim();
                bool admin=flags[0]=='1', python=flags[2]=='1', download=flags[4]=='0';
                bool writable=admin&&flags[1]=='1'&&!Profile.FirstRun;
                bool install=writable&&packages!="";
                status.Visibility=Visibility.Collapsed;
                var elevated=Option(Tr("Read metrics with passwordless sudo"),admin||p.Sudo);
                if(admin||p.Sudo)review.Children.Add(elevated);
                if(!writable)Show(Tr("Limited access. No packages will be installed."),Amber);
                bool usable=python||install;
                Show("Python 3.8+   ·   "+(python?"✓":"—")+"       PostgreSQL (psql)   ·   "+(flags[5]=='1'?"✓":"—"));
                if(install)Show("APT   ·   "+packages,Ink,true);
                if(!usable)Show(Tr("The server needs Bash and Python 3 to collect metrics."),Red,true);
                CheckBox Pick(string title,bool enabled,bool on=false){
                    var option=Option(title,on&&enabled);
                    option.IsEnabled=enabled;
                    if(!enabled)option.Opacity=.65;
                    review.Children.Add(option);return option;
                }
                var keep=Pick(Tr("Keep history on the server")+(flags[14]=='1'?"   ✓":""),writable&&flags[13]=='1'&&flags[14]!='1');
                Show(Tr("Every minute for 30 days. Requires sudo to sync. No open port."));
                var nginx=Pick(Tr("NgTitle")+(flags[15]=='2'?"   ✓":""),writable&&flags[15]=='1');
                Show(Tr(flags[15]=='2'?"NgReady":nginx.IsEnabled?"NgExplain":"NgSkip"));
                void SyncSudo(){
                    bool required=keep.IsChecked==true||nginx.IsChecked==true;
                    if(required)elevated.IsChecked=true;
                    elevated.IsEnabled=!required;
                }
                foreach(var b in new[]{keep,nginx}){
                    b.Checked+=(s,e)=>SyncSudo();b.Unchecked+=(s,e)=>SyncSudo();
                }
                bool needGeo=flags[3]=='0'||download;
                var geo=Pick(needGeo?(download?Tr("Download DB-IP City Lite for local lookups."):"GeoIP · python3-geoip2"):"GeoIP   ✓",writable&&needGeo,true);
                bool allowVpn=writable&&flags[8]=='1'&&PublicV4(address)&&vpn!=null&&vpn.Active==null&&!vpn.Managed&&!vpn.Recovery&&vpn.Pending==""&&!vpn.Servers.Any(e=>e.Address==address);
                var gateway=Pick(Tr("Set up VPN")+"   ·   UDP 1194",allowVpn);
                if(allowVpn){
                    Show(address+"   ·   "+(flags[12]=='0'?"APT docker.io":"Docker")+"   ·   "+(vpn.Installed?"OpenVPN":Tr("Install OpenVPN")+" (WinGet / Windows)"));
                    Show(Tr("Docker publishes UDP 1194 outside UFW. Connect manually after setup."),Amber);
                }else Show(Tr("Requires a free public IPv4 endpoint, TUN and an idle VPN client."));
                var firewall=Pick(Tr("Enable UFW")+(flags[6]=='1'?"   ✓":""),writable&&flags[9]=='1');
                string ports="SSH "+port+(flags[10]=='1'?" + HTTP 80":"")+(flags[11]=='1'?" + HTTPS 443":"");
                if(firewall.IsEnabled)Show(ports+"   ·   "+Tr("Other inbound traffic is blocked. SSH is checked twice."),Amber);
                else Show(Tr("Existing firewall or unsupported services. Rules unchanged."));
                void Refresh(){
                    bool changes=install||nginx.IsChecked==true||keep.IsChecked==true||geo.IsChecked==true||gateway.IsChecked==true||firewall.IsChecked==true;
                    accept.Content=changes?(saveOnly?Tr("Install and save"):Tr("Install and connect")):(saveOnly?Tr("Save"):Tr("Connect via SSH"));
                }
                foreach(var box in new[]{geo,gateway,firewall,keep,nginx}){
                    box.Checked+=(s,e)=>Refresh();box.Unchecked+=(s,e)=>Refresh();
                }
                Refresh();
                if(usable)accept.Visibility=Visibility.Visible;
                if(!await choice.Task||!dialog.IsVisible)return false;
                bool addVpn=gateway.IsChecked==true,addFw=firewall.IsChecked==true,addGeo=geo.IsChecked==true;
                bool addHistory=keep.IsChecked==true,addNg=nginx.IsChecked==true;
                if(addNg||addHistory||install||addVpn||addFw||addGeo){
                    applying=true;row.IsEnabled=false;
                    review.Children.Clear();Show(Tr("Installing components…"),Teal,true);
                    scroll.ScrollToHome();
                    if(addVpn&&!vpn.Installed){
                        Show(Tr("Install OpenVPN")+"   ·   Windows / WinGet");
                        if(!await Task.Run(InstallClient)||!vpn.Installed)throw new Exception(Tr("Install OpenVPN")+"   ·   Windows / WinGet");
                    }
                    var done=Task.Run(()=>ApplySetup(ssh,p,addVpn,addFw,addGeo,addHistory,addNg));
                    if(await Task.WhenAny(done,Task.Delay(900000))!=done)
                        throw new Exception(Tr("Setup incomplete. Check APT and internet access, then run setup again."));
                    string raw=await done;
                    if(addVpn){
                        try{vpn.ImportProfile(raw,"VPN-"+address.Replace('.','-'),address);}
                        catch{throw new Exception(Tr("Invalid VPN profile"));}
                        UpdateVpn();
                    }
                }
                p.Sudo=elevated.IsChecked==true;
                return true;
            }catch(IOException){
                throw new Exception(applying?Tr("Setup incomplete. Check APT and internet access, then run setup again."):error??Tr("Check SSH, Linux and Bash."));
            }finally{
                dialog.Closing-=Closing;
                if(started)try{ssh.StandardInput.Close();if(!ssh.WaitForExit(250))ssh.Kill();}catch{}
                panel.Children.Remove(row);scroll.Content=original;footer.Visibility=Visibility.Visible;
            }
        }
    }
}
