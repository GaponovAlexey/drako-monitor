using static Loc;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text.RegularExpressions;
using Microsoft.Win32;

partial class MonitorWindow {
    void Settings(){
        if(feed.Live||feed.Stopping)return;
        EditConnection(profile,false);
    }
    void EditConnection(Profile item,bool saveOnly){
        if(demo||feed.Stopping)return;
        var dialog=ConnectionWindow(item,saveOnly,saveOnly?"":connectError);
        dialog.Owner=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsActive)??this;
        dialog.ShowDialog();
    }
    Window ConnectionWindow(Profile profile,bool saveOnly,string connectError){
        var dialog=new Window{Title=Tr("Drako Monitor  ·  SSH connection"),Icon=Icon,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(696,SystemParameters.WorkArea.Width),Height=Math.Min(SystemParameters.WorkArea.Height,740),MinWidth=558,MinHeight=440,
            Background=Paint(Surface)};
        Typography(dialog);
        TextBox field(string value)=>Entry(new TextBox{Text=value});
        StackPanel input(string label,UIElement box){
            var title=T(label,12,Ink,true);title.Margin=new Thickness(0,0,0,6);
            System.Windows.Automation.AutomationProperties.SetName(box,label);
            var p=Stack(title,box);p.Margin=new Thickness(8,9,8,3);return p;
        }
        TextBlock help(string text){
            var t=WrapText(text,12);t.Margin=new Thickness(8,6,8,4);return t;
        }
        Expander group(string name,string id,UIElement details){
            var h=Heading(name,id,13);h.Margin=new Thickness(7,0,0,0);
            var exp=new Expander{Header=h,Padding=new Thickness(0),BorderThickness=new Thickness(0),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(5,12,5,4),Content=details};
            System.Windows.Automation.AutomationProperties.SetName(exp,name);return exp;
        }
        int selectedPeriod=profile.Period;
        string localId=profile.LocalId;
        var label=field(profile.Label);var host=field(profile.Host);var user=field(profile.User);var port=field(profile.Port);
        var key=field(profile.Wsl?"":profile.Key);var linuxKey=field(profile.Wsl?profile.Key:"");var known=field(profile.KnownHosts);var database=field(profile.Database);var role=field(profile.Role);var pgPort=field(profile.PgPort);
        var distro=field(profile.Distro);var client=field(profile.Client);var config=field(profile.Config);var timerName=field(profile.Timer);
        var sudo=Option(Tr("Read metrics with passwordless sudo"),profile.Sudo);
        var wsl=Option(Tr("Use SSH in WSL"),profile.Wsl);
        var agent=Option(Tr("Use ssh-agent or default keys"),profile.Host!=""&&!profile.Wsl&&profile.Key=="");
        var systems=Profile.LinuxSystems();
        var saved=Profile.Saved();
        var note=help(connectError);note.Foreground=Paint(Red);note.Margin=new Thickness(0,0,0,10);
        note.Visibility=connectError==""?Visibility.Collapsed:Visibility.Visible;
        void Notice(string text){note.Text=text;note.Visibility=text==""?Visibility.Collapsed:Visibility.Visible;}
        var portSummary=T("",12,Muted);portSummary.Margin=new Thickness(8,5,8,0);
        var systemChoices=new WrapPanel{Margin=new Thickness(6,5,0,0)};
        if(systems.Length>1)foreach(var name in systems)
            systemChoices.Children.Add(Btn(name,()=>distro.Text=name,true));
        var systemDetails=Stack(systemChoices,Columns(2,input(Tr("WSL distribution"),distro),input(Tr("Linux SSH client"),client)),
            input(Tr("Linux SSH config path"),config),input(Tr("Custom known hosts file"),known));
        var options=group(Tr("Port, name and WSL"),Tr("Services"),Stack(Columns(2,input(Tr("SSH port"),port),input(Tr("Server name"),label)),wsl,systemDetails));
        void BrowseKey(){
            bool inside=wsl.IsChecked==true;
            var open=new OpenFileDialog{Title=Tr("Select an OpenSSH private key"),CheckFileExists=true,Multiselect=false,
                InitialDirectory=inside?@"\\wsl.localhost\":Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".ssh")};
            if(open.ShowDialog(dialog)!=true)return;
            var path=open.FileName;
            if(Profile.LooksLikeConfig(path)){
                Notice(saved.Host!=""?Tr("This is a configuration file. Select a saved server above or choose a private key."):Tr("This is an SSH configuration file. Choose a private key or open WSL settings."));return;
            }
            if(path.EndsWith(".pub",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".age",StringComparison.OrdinalIgnoreCase)){
                Notice(Tr("Choose an OpenSSH private key. You cannot use a .pub or .age file."));return;
            }
            var loc=Regex.Match(path,@"^\\\\(?:wsl\.localhost|wsl\$)\\([^\\]+)\\(.+)$",RegexOptions.IgnoreCase);
            if(loc.Success){
                distro.Text=loc.Groups[1].Value;linuxKey.Text="/"+loc.Groups[2].Value.Replace('\\','/');
                config.Clear();wsl.IsChecked=true;
            }else if(inside){Notice(Tr("Choose a key inside WSL or disable WSL for a Windows file."));return;}
            else{key.Text=path;agent.IsChecked=false;}
            Notice("");
        }
        var pick=Btn(Tr("Choose key"),BrowseKey,true);pick.Height=41;pick.Margin=new Thickness(10,0,0,0);
        var pathBox=new Grid();pathBox.Children.Add(key);pathBox.Children.Add(linuxKey);
        var keyInput=input(Tr("OpenSSH private key"),Pair(pathBox,pick));
        var keyHint=help(Tr("The key stays on this device. Unlock encrypted keys in ssh-agent first."));
        var method=Heading(Tr("Key authentication"),"key",15);method.Margin=new Thickness(8,18,8,0);
        var access=Stack(method,keyInput,agent,keyHint);
        void Mode(){
            bool use=wsl.IsChecked==true;
            if(use&&distro.Text==""&&systems.Length>0)distro.Text=systems[0];
            if(use&&client.Text=="")client.Text="/usr/bin/ssh";
            bool byProfile=use&&config.Text.Trim()!="";
            key.Visibility=agent.Visibility=use?Visibility.Collapsed:Visibility.Visible;
            linuxKey.Visibility=systemDetails.Visibility=use?Visibility.Visible:Visibility.Collapsed;
            key.IsEnabled=agent.IsChecked!=true;
            keyInput.Visibility=byProfile?Visibility.Collapsed:Visibility.Visible;
            keyHint.Text=byProfile?Tr("The SSH profile supplies the user and key. Enter your server alias."):
                Tr("Your key stays on this device. Unlock it in ssh-agent first if encrypted.");
            portSummary.Text=(use?"WSL  ·  "+distro.Text:"OpenSSH Windows")+(byProfile?( "  "+Tr("·  SSH profile")):( "  "+Tr("·  Port")+" ")+port.Text);
        }
        wsl.Checked+=(s,e)=>Mode();wsl.Unchecked+=(s,e)=>Mode();agent.Checked+=(s,e)=>Mode();agent.Unchecked+=(s,e)=>Mode();
        config.TextChanged+=(s,e)=>Mode();port.TextChanged+=(s,e)=>Mode();distro.TextChanged+=(s,e)=>{
            if(wsl.IsChecked==true)portSummary.Text="WSL  ·  "+distro.Text;
        };Mode();
        var advanced=group(Tr("PostgreSQL and backups"),"PostgreSQL",
            Stack(Columns(3,input(Tr("Database"),database),input(Tr("Role"),role),input(Tr("Database port"),pgPort)),
            help(Tr("A single database is selected automatically. Statistics require psql on the server.")),
            input(Tr("Backup timer without .timer"),timerName),sudo,help(Tr("Only enable sudo on a trusted server with existing permissions."))));
        void SplitAddress(){
            var m=Regex.Match(host.Text.Trim(),@"^(?:ssh\s+)?(?:([a-zA-Z0-9_][a-zA-Z0-9_.-]*)@)?(\[[a-fA-F0-9:]+\]|[a-zA-Z0-9_.-]+)(?::([0-9]{1,5}))?$");
            if(!m.Success)return;
            if(m.Groups[1].Success)user.Text=m.Groups[1].Value;
            if(m.Groups[3].Success)port.Text=m.Groups[3].Value;
            host.Text=m.Groups[2].Value.Trim('[',']');
        }
        host.LostKeyboardFocus+=(s,e)=>SplitAddress();
        Profile Read(bool forExport=false){
            SplitAddress();
            bool use=wsl.IsChecked==true;
            var p=new Profile{LocalId=localId,Host=host.Text.Trim(),User=user.Text.Trim(),Port=port.Text.Trim(),Label=label.Text.Trim(),
                Distro=use?distro.Text.Trim():"",Client=use?client.Text.Trim():"",Config=use?config.Text.Trim():"",
                Key=use?(config.Text.Trim()==""?linuxKey.Text.Trim():""):(agent.IsChecked==true?"":key.Text.Trim()),KnownHosts=use?known.Text.Trim():"",Role=role.Text.Trim(),PgPort=pgPort.Text.Trim(),Database=database.Text.Trim(),
                Timer=timerName.Text.Trim(),Period=selectedPeriod,Sudo=sudo.IsChecked==true};
            if(use&&p.Distro==""){options.IsExpanded=true;throw new Exception(Tr("Cannot detect WSL. Enter the distribution manually."));}
            if(p.Host=="")throw new Exception(Tr("Enter an address, select a saved server or open a profile."));
            if(p.User==""&&p.Config=="")throw new Exception(Tr("Enter an SSH username or paste user@server."));
            if(!use&&p.Key==""&&agent.IsChecked!=true)throw new Exception(Tr("Select a key file or enable ssh-agent."));
            p.Validate();if(!forExport)p.Command();return p;
        }
        var trust=Btn(Tr("Verify host key"),()=>{
            try{
                var p=Read();
                if(MessageBox.Show(dialog,Tr("Compare the fingerprint in OpenSSH with the server owner. Confirm only an exact match. This opens and closes a separate connection."),Tr("Trust this server"),MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
                Process.Start(p.Command(true)).Dispose();
            }catch(Exception ex){Notice(ex.Message);}
        },true);
        var top=new DockPanel{Children={Brand(44,new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/images/ssh.png"))),Stack(T(Tr("SSH connection"),22,Ink,true),
            T(Profile.FirstRun?Tr("Try a connection without changing saved settings"):Tr("Linux and PostgreSQL monitoring"),12,Muted))}};
        top.Margin=new Thickness(0,0,8,0);
        System.Windows.Automation.AutomationProperties.SetName(key,Tr("OpenSSH private key"));
        System.Windows.Automation.AutomationProperties.SetName(linuxKey,Tr("Linux key path"));
        var manual=Stack(Columns(2,input(Tr("Server address"),host),input(Tr("SSH username"),user)),
            help(Tr("You can also paste a command such as ssh user@server.")),access,
            options,advanced);
        var choices=Stack();var review=Stack();review.Visibility=Visibility.Collapsed;
        var title=Heading(Tr("New server"),profile.Host==""?"new":Tr("Server"),15);title.Margin=new Thickness(8,7,8,0);
        var form=Stack(choices,Pair(title,portSummary),manual);
        var scroller=Scroller(new Thickness(20,20,20,10));
        bool chosen=false,fromFile=false;
        void Edit(){
            chosen=false;form.Visibility=Visibility.Visible;review.Visibility=Visibility.Collapsed;
            ((TextBlock)title.Children[1]).Text=host.Text==""?Tr("New server"):Tr("Server settings");
            if(dialog.IsLoaded&&dialog.WindowState==WindowState.Normal&&dialog.Height<600){
                double h=Math.Min(SystemParameters.WorkArea.Height,740);dialog.Top=Math.Max(SystemParameters.WorkArea.Top,dialog.Top-(h-dialog.Height)/2);dialog.Height=h;
            }
            options.IsExpanded=wsl.IsChecked==true||port.Text!="22";
            scroller.ScrollToHome();host.Focus();
        }
        void Fill(Profile p,bool imported=false){
            localId=p.LocalId;
            selectedPeriod=p.Period;fromFile=imported;
            wsl.IsChecked=false;distro.Text=p.Distro;client.Text=p.Client;config.Text=p.Config;known.Text=p.KnownHosts;
            label.Text=p.Label;host.Text=p.Host;user.Text=p.User;port.Text=p.Port;
            linuxKey.Text=p.Wsl?p.Key:"";key.Text=p.Wsl?"":p.Key;
            database.Text=p.Database;role.Text=p.Role;pgPort.Text=p.PgPort;timerName.Text=p.Timer;
            sudo.IsChecked=p.Sudo;agent.IsChecked=p.Host!=""&&!p.Wsl&&p.Key=="";wsl.IsChecked=p.Wsl;
            Mode();Notice("");advanced.IsExpanded=false;
            if(p.Host==""){Edit();return;}
            chosen=true;form.Visibility=Visibility.Collapsed;review.Visibility=Visibility.Visible;
            review.Children.Clear();
            var summary=Facts(Tr("Server"),Tr("Address or alias"),p.Host,Tr("User"),p.User==""?Tr("From SSH profile"):p.User,
                Tr("Connection"),portSummary.Text,Tr("In"),p.Config!=""?Tr("Key from profile"):p.Key!=""?Tr("Key file"):Tr("ssh-agent or default key"),
                Tr("Read with sudo"),p.Sudo?Tr("Enabled"):Tr("Disabled"));
            summary.Background=Paint(Bg);summary.Effect=null;
            review.Children.Add(summary);
            if(imported){
                string source=p.Wsl?p.Client+"  ·  "+(p.Config!=""?p.Config:p.Key):
                    p.Key!=""?p.Key:Tr("Default OpenSSH keys");
                review.Children.Add(help(Tr("Check the server and files before connecting. Only open your own profiles.")));
                review.Children.Add(help(source));
                if(p.Wsl&&!Array.Exists(systems,s=>s==p.Distro))Notice(Tr("Distribution not found. Install WSL or edit the connection to select another distribution."));
                else if(!p.Wsl&&p.Key!=""&&!File.Exists(p.Key))Notice(Tr("Key missing next to the profile. Select Edit and choose a key on this PC."));
            }
            var edit=Btn(Tr("Edit"),Edit,true);edit.HorizontalAlignment=HorizontalAlignment.Left;edit.Margin=new Thickness(8,6,8,4);
            review.Children.Add(edit);scroller.ScrollToHome();
            double target=imported?666:548;
            if(dialog.WindowState==WindowState.Normal&&dialog.Height>target){
                dialog.Top+=(dialog.Height-target)/2;dialog.Height=target;
            }
        }
        Button Shortcut(Profile p,string caption){
            var b=Btn(caption,()=>Fill(p),true);b.Height=46;b.Margin=new Thickness(8,2,8,8);
            b.Content=Heading(caption,"saved",13,Teal);((Grid)b.Content).Margin=new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetName(b,caption);return b;
        }
        var openProfile=Btn(Tr("Open profile"),()=>{
            var pickFile=new OpenFileDialog{Title=Tr("Open Drako Monitor profile"),Filter=Portable.Filter,CheckFileExists=true};
            if(pickFile.ShowDialog(dialog)!=true)return;
            try{Fill(Portable.Load(pickFile.FileName,systems),true);}
            catch(FormatException ex){Notice(ex.Message);}
            catch{Notice(Tr("Cannot open profile. Check the file and disk permissions."));}
        },true);
        openProfile.Margin=new Thickness(8,2,8,8);openProfile.Height=46;
        if(saved.Host!=""&&!saveOnly){
            choices.Children.Add(Pair(Shortcut(saved,(Tr("Saved server  ·")+"  ")+saved.Host),openProfile));
        }else choices.Children.Add(openProfile);
        var exportProfile=Btn(Tr("Save profile"),()=>{
            try{
                var p=Read(true);
                var file=new SaveFileDialog{Title=Tr("Save settings without keys"),Filter=Portable.Filter,DefaultExt=".drakomonitor",
                    FileName="Server.drakomonitor",AddExtension=true,OverwritePrompt=false};
                if(file.ShowDialog(dialog)!=true)return;
                if(File.Exists(file.FileName)){Notice(Tr("File already exists. Choose a different name."));return;}
                Portable.Save(p,file.FileName);
                Notice("");MessageBox.Show(dialog,Tr("Profile saved with server and database settings. Keep it private. Keys were not copied."),"Drako Monitor",MessageBoxButton.OK,MessageBoxImage.Information);
            }catch(IOException){Notice(Tr("Cannot save profile. Check the file name and disk space."));}
            catch(Exception ex){Notice(ex.Message);}
        },true);
        exportProfile.HorizontalAlignment=HorizontalAlignment.Left;exportProfile.Margin=new Thickness(8,6,8,4);
        var transfer=group(Tr("Move to another PC"),"saved",Stack(
            help(Tr("Saved connections belong to this Windows account. Save a profile to a USB drive and open it on another PC.")),
            help(Tr("Keys and history stay here. Set up WSL and SSH files on the new PC first.")),exportProfile));
        var aliases=Profile.WindowsHosts();
        if(aliases.Length>0){
            var list=Stack();
            foreach(var p in aliases)list.Children.Add(Shortcut(p,p.Label+"   ·   "+p.User+"@"+p.Host));
            choices.Children.Add(group(Tr("Windows OpenSSH servers"),"hosts",list));
        }
        var verify=group(Tr("First connection verification"),Tr("Security"),
            Stack(help(Tr("Verify the fingerprint with the server owner before accepting it.")),trust));
        trust.HorizontalAlignment=HorizontalAlignment.Left;trust.Margin=new Thickness(8,7,8,4);
        verify.IsExpanded=connectError==Tr("The host key changed. Stop and verify the fingerprint with the server owner.") || connectError==Tr("Unknown host key. Verify the fingerprint with the server owner in Settings.");
        var content=Stack(form,review,verify,transfer);
        StackPanel actions=null;
        async void Submit(bool automatic){
            try{
                bool connect=!saveOnly&&(automatic||profile.Host==""||connectError!=""||chosen||localId!=profile.LocalId);
                var p=Read();
                if(fromFile&&p.Wsl){
                    dialog.IsEnabled=false;
                    try{await Portable.CheckLocalFiles(p);}
                    finally{dialog.IsEnabled=true;}
                    if(!dialog.IsVisible)return;
                }
                if(automatic){
                    Notice("");
                    try{
                        if(!await PrepareServer(dialog,saveOnly,p,scroller,actions))return;
                    }catch(Exception ex)when(dialog.IsVisible&&ex.Message==Tr("Unknown host key. Verify the fingerprint with the server owner in Settings.")){
                        Notice(Tr("Verify the fingerprint with the server owner before accepting it."));
                        dialog.IsEnabled=false;
                        try{
                            using(var verifyHost=Process.Start(p.Command(true))){
                                await System.Threading.Tasks.Task.Run(()=>verifyHost.WaitForExit());
                                if(!dialog.IsVisible||verifyHost.ExitCode!=0)return;
                            }
                        }finally{dialog.IsEnabled=true;}
                        Notice("");
                        if(!await PrepareServer(dialog,saveOnly,p,scroller,actions))return;
                    }
                }
                if(saveOnly){
                    p.Save(false);
                    if(!feed.Live&&(this.profile.Host==""||this.profile.LocalId==p.LocalId)){
                        this.profile=p;saveAfterLogin=false;LoadHistory();
                    }
                    dialog.DialogResult=true;return;
                }
                if(!connect)p.Save();
                saveAfterLogin=connect;this.profile=p;LoadHistory();dialog.DialogResult=true;
                if(connect)_ = Dispatcher.BeginInvoke(new Action(Connect));
            }catch(Exception ex){if(!dialog.IsVisible)return;if(chosen)Edit();Notice(ex.Message);}
        }
        var save=Btn(saveOnly?Tr("Save"):profile.Host==""||connectError!=""?Tr("Connect via SSH"):Tr("Save"),()=>Submit(false));
        var automaticSetup=Btn(Tr("Automatic setup"),()=>Submit(true),false,true);
        if(!saveOnly&&profile.Host!=""){
            review.IsVisibleChanged+=(s,e)=>save.Content=chosen||connectError!=""?Tr("Connect via SSH"):Tr("Save");
        }
        var cancel=Btn(Tr("Cancel"),()=>dialog.Close());cancel.IsCancel=true;
        var reset=Btn(Tr("New server"),()=>Fill(new Profile()));
        reset.Visibility=saveOnly||profile.Host==""?Visibility.Hidden:Visibility.Visible;reset.HorizontalAlignment=HorizontalAlignment.Left;
        review.IsVisibleChanged+=(s,e)=>reset.Visibility=!saveOnly&&(chosen||profile.Host!="")?Visibility.Visible:Visibility.Hidden;
        actions=Stack(note,Pair(reset,Line(cancel,save,automaticSetup)));actions.Margin=new Thickness(28,10,26,20);
        var panel=new DockPanel{Background=Paint(Surface)};DockPanel.SetDock(actions,Dock.Bottom);panel.Children.Add(actions);
        var caption=Pair(top,WindowControls(dialog,62));
        caption.Margin=new Thickness(28,16,20,0);
        DockPanel.SetDock(caption,Dock.Top);panel.Children.Add(caption);
        scroller.Content=content;panel.Children.Add(scroller);
        dialog.Content=panel;dialog.Loaded+=(s,e)=>Edit();return dialog;
    }
}
