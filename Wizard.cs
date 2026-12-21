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
                    using(var reader=new StreamReader(typeof(MonitorWindow).Assembly.GetManifestResourceStream("setup.sh"))){
                        Feed.Write(ssh,reader.ReadToEnd().Replace("\r","").TrimEnd()+"\n");
                    }
                    for(int i=0;i<32;i++){
                        string line=await ssh.StandardOutput.ReadLineAsync();
                        if(line==null)break;
                        var match=Regex.Match(line,@"^DM36 ([01]{8}) ([a-z0-9 -]{0,160})$");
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
                string flags=plan.Groups[1].Value, packages=plan.Groups[2].Value.Trim();
                bool admin=flags[0]=='1', python=flags[2]=='1', download=flags[4]=='0';
                bool install=admin&&flags[1]=='1'&&(packages!=""||download)&&!Profile.FirstRun;
                status.Visibility=Visibility.Collapsed;
                var elevated=Option(Tr("Read metrics with passwordless sudo"),admin||p.Sudo);
                if(admin||p.Sudo)review.Children.Add(elevated);
                if(!admin)Show(Tr("Limited access. No packages will be installed."),Amber);
                bool usable=python||install;
                Show("Python 3.8+   ·   "+(python?"✓":"—")+"       PostgreSQL (psql)   ·   "+(flags[5]=='1'?"✓":"—"));
                Show("GeoIP   ·   "+(flags[3]=='1'&&!download?"✓":"—")+"       UFW   ·   "+(flags[6]=='1'?"✓":"—")+"       UDP 1194   ·   "+(flags[7]=='1'?"✓":"—"));
                Show(Tr("A dash means not detected. Network settings stay unchanged."));
                if(install){
                    if(packages!="")Show("APT   ·   "+packages,Ink,true);
                    if(download)Show(Tr("Download DB-IP City Lite for local lookups."),Ink,true);
                    accept.Content=saveOnly?Tr("Install and save"):Tr("Install and connect");
                }else if(!usable)Show(Tr("The server needs Bash and Python 3 to collect metrics."),Red,true);
                else if(admin&&(packages!=""||download))Show(Tr("Limited access. No packages will be installed."),Amber);
                if(usable)accept.Visibility=Visibility.Visible;
                if(!await choice.Task||!dialog.IsVisible)return false;
                if(install){
                    applying=true;row.IsEnabled=false;
                    review.Children.Clear();Show(Tr("Installing components…"),Teal,true);
                    scroll.ScrollToHome();
                    var done=Task.Run(()=>{
                        Feed.Write(ssh,"APPLY\n");
                        ssh.StandardInput.Close();
                        ssh.WaitForExit();
                        return ssh.ExitCode;
                    });
                    if(await Task.WhenAny(done,Task.Delay(420000))!=done||await done!=0)
                        throw new Exception(Tr("Setup incomplete. Check APT and internet access, then run setup again."));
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
