using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Text.RegularExpressions;
using Microsoft.Win32;

partial class MonitorWindow {
    void Settings(){
        if(feed.Live||feed.Stopping)return;
        var dialog=ConnectionWindow();dialog.Owner=this;dialog.ShowDialog();
    }
    Window ConnectionWindow(){
        var dialog=new Window{Title="Drako Monitor  ·  Подключение по SSH",Icon=Icon,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(696,SystemParameters.WorkArea.Width),Height=Math.Min(SystemParameters.WorkArea.Height,740),MinWidth=558,MinHeight=440,
            Background=Brushes.White};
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
        int selectedPeriod=period;
        var label=field(profile.Label);var host=field(profile.Host);var user=field(profile.User);var port=field(profile.Port);
        var key=field(profile.Wsl?"":profile.Key);var linuxKey=field(profile.Wsl?profile.Key:"");var known=field(profile.KnownHosts);var database=field(profile.Database);var role=field(profile.Role);var pgPort=field(profile.PgPort);
        var distro=field(profile.Distro);var client=field(profile.Client);var config=field(profile.Config);var timerName=field(profile.Timer);
        var sudo=Option("Читать статистику через sudo без запроса пароля",profile.Sudo);
        var wsl=Option("Использовать SSH из WSL",profile.Wsl);
        var agent=Option("Использовать ssh-agent или стандартные ключи",profile.Host!=""&&!profile.Wsl&&profile.Key=="");
        var systems=Profile.LinuxSystems();
        var saved=Profile.Saved();
        var note=help(connectError);note.Foreground=Paint(Red);note.Margin=new Thickness(0,0,0,10);
        note.Visibility=connectError==""?Visibility.Collapsed:Visibility.Visible;
        void Notice(string text){note.Text=text;note.Visibility=text==""?Visibility.Collapsed:Visibility.Visible;}
        var portSummary=T("",12,Muted);portSummary.Margin=new Thickness(8,5,8,0);
        var systemChoices=new WrapPanel{Margin=new Thickness(6,5,0,0)};
        if(systems.Length>1)foreach(var name in systems)
            systemChoices.Children.Add(Btn(name,()=>distro.Text=name,true));
        var systemDetails=Stack(systemChoices,Columns(2,input("Дистрибутив WSL",distro),input("Клиент SSH в Linux",client)),
            input("Путь к профилю SSH в Linux",config),input("Файл известных серверов, если свой",known));
        var options=group("Порт, название и WSL","Службы",Stack(Columns(2,input("Порт SSH",port),input("Название сервера",label)),wsl,systemDetails));
        void BrowseKey(){
            bool inside=wsl.IsChecked==true;
            var open=new OpenFileDialog{Title="Выберите закрытый ключ OpenSSH",CheckFileExists=true,Multiselect=false,
                InitialDirectory=inside?@"\\wsl.localhost\":Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".ssh")};
            if(open.ShowDialog(dialog)!=true)return;
            var path=open.FileName;
            if(Profile.LooksLikeConfig(path)){
                Notice(saved.Host!=""?"Это файл настроек. Выберите сохранённый сервер выше или укажите закрытый ключ.":"Это файл настроек SSH. Выберите закрытый ключ. Для профиля WSL откройте дополнительные настройки.");return;
            }
            if(path.EndsWith(".pub",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".age",StringComparison.OrdinalIgnoreCase)){
                Notice("Для входа нужен закрытый ключ OpenSSH. Файл .pub или .age не подходит.");return;
            }
            var loc=Regex.Match(path,@"^\\\\(?:wsl\.localhost|wsl\$)\\([^\\]+)\\(.+)$",RegexOptions.IgnoreCase);
            if(loc.Success){
                distro.Text=loc.Groups[1].Value;linuxKey.Text="/"+loc.Groups[2].Value.Replace('\\','/');
                config.Clear();wsl.IsChecked=true;
            }else if(inside){Notice("Выберите ключ внутри WSL или отключите WSL для файла Windows.");return;}
            else{key.Text=path;agent.IsChecked=false;}
            Notice("");
        }
        var pick=Btn("Выбрать ключ",BrowseKey,true);pick.Height=41;pick.Margin=new Thickness(10,0,0,0);
        var pathBox=new Grid();pathBox.Children.Add(key);pathBox.Children.Add(linuxKey);
        var keyInput=input("Закрытый ключ OpenSSH",Pair(pathBox,pick));
        var keyHint=help("Ключ остаётся на устройстве. Если он защищён паролем, сначала разблокируйте его в ssh-agent.");
        var method=Heading("Вход по ключу","key",15);method.Margin=new Thickness(8,18,8,0);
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
            keyHint.Text=byProfile?"Пользователь и ключ берутся из профиля SSH. Укажите имя сервера из этого профиля.":
                "Ключ остаётся на устройстве. Ключ с паролем сначала разблокируйте в ssh-agent.";
            portSummary.Text=(use?"WSL  ·  "+distro.Text:"OpenSSH Windows")+(byProfile?"  ·  Профиль SSH":"  ·  Порт "+port.Text);
        }
        wsl.Checked+=(s,e)=>Mode();wsl.Unchecked+=(s,e)=>Mode();agent.Checked+=(s,e)=>Mode();agent.Unchecked+=(s,e)=>Mode();
        config.TextChanged+=(s,e)=>Mode();port.TextChanged+=(s,e)=>Mode();distro.TextChanged+=(s,e)=>{
            if(wsl.IsChecked==true)portSummary.Text="WSL  ·  "+distro.Text;
        };Mode();
        var advanced=group("PostgreSQL и резервные копии","PostgreSQL",
            Stack(Columns(3,input("База",database),input("Роль",role),input("Порт базы",pgPort)),
            help("Если база одна, монитор выберет её сам. Для статистики нужен psql на сервере."),
            input("Таймер копирования без .timer",timerName),sudo,help("Включайте sudo только на доверенном сервере с уже настроенными правами.")));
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
            var p=new Profile{Host=host.Text.Trim(),User=user.Text.Trim(),Port=port.Text.Trim(),Label=label.Text.Trim(),
                Distro=use?distro.Text.Trim():"",Client=use?client.Text.Trim():"",Config=use?config.Text.Trim():"",
                Key=use?(config.Text.Trim()==""?linuxKey.Text.Trim():""):(agent.IsChecked==true?"":key.Text.Trim()),KnownHosts=use?known.Text.Trim():"",Role=role.Text.Trim(),PgPort=pgPort.Text.Trim(),Database=database.Text.Trim(),
                Timer=timerName.Text.Trim(),Period=selectedPeriod,Sudo=sudo.IsChecked==true};
            if(use&&p.Distro==""){options.IsExpanded=true;throw new Exception("Не удалось определить WSL. Укажите дистрибутив вручную.");}
            if(p.Host=="")throw new Exception("Введите адрес, выберите сохранённый сервер или откройте файл подключения.");
            if(p.User==""&&p.Config=="")throw new Exception("Укажите пользователя SSH или вставьте адрес в виде user@server.");
            if(!use&&p.Key==""&&agent.IsChecked!=true)throw new Exception("Выберите файл ключа или включите ssh-agent.");
            p.Validate();if(!forExport)p.Command();return p;
        }
        var trust=Btn("Сверить ключ сервера",()=>{
            try{
                var p=Read();
                if(MessageBox.Show(dialog,"В окне OpenSSH сравните отпечаток с данными от владельца сервера. Подтвердите только при совпадении. Будет выполнен отдельный вход с немедленным выходом.","Доверие серверу",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
                Process.Start(p.Command(true)).Dispose();
            }catch(Exception ex){Notice(ex.Message);}
        },true);
        var top=Line(Brand(44,new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/images/ssh.png"))),Stack(T("Подключение по SSH",22,Ink,true),
            T(Profile.FirstRun?"Пробный вход без изменения сохранённых настроек":"Мониторинг Linux и PostgreSQL",12,Muted)));
        top.Margin=new Thickness(8,2,8,16);
        System.Windows.Automation.AutomationProperties.SetName(key,"Закрытый ключ OpenSSH");
        System.Windows.Automation.AutomationProperties.SetName(linuxKey,"Путь к ключу в Linux");
        var manual=Stack(Columns(2,input("Адрес сервера",host),input("Пользователь SSH",user)),
            help("Или вставьте в адрес готовую строку, например ssh user@server."),access,
            options,advanced);
        var choices=Stack();var review=Stack();review.Visibility=Visibility.Collapsed;
        var title=Heading("Новый сервер",profile.Host==""?"new":"Сервер",15);title.Margin=new Thickness(8,7,8,0);
        var form=Stack(choices,Pair(title,portSummary),manual);
        var scroller=Scroller(new Thickness(20,20,20,10));
        bool chosen=false,fromFile=false;
        void Edit(){
            chosen=false;form.Visibility=Visibility.Visible;review.Visibility=Visibility.Collapsed;
            ((TextBlock)title.Children[1]).Text=host.Text==""?"Новый сервер":"Параметры сервера";
            if(dialog.IsLoaded&&dialog.WindowState==WindowState.Normal&&dialog.Height<600){
                double h=Math.Min(SystemParameters.WorkArea.Height,740);dialog.Top=Math.Max(SystemParameters.WorkArea.Top,dialog.Top-(h-dialog.Height)/2);dialog.Height=h;
            }
            options.IsExpanded=wsl.IsChecked==true||port.Text!="22";
            scroller.ScrollToHome();host.Focus();
        }
        void Fill(Profile p,bool imported=false){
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
            var summary=Facts("Сервер","Адрес или имя",p.Host,"Пользователь",p.User==""?"Из профиля SSH":p.User,
                "Подключение",portSummary.Text,"Вход",p.Config!=""?"Ключ из профиля":p.Key!=""?"Файл ключа":"ssh-agent или стандартный ключ",
                "Чтение через sudo",p.Sudo?"Разрешено":"Выключено");
            summary.Background=Paint(Bg);summary.Effect=null;
            review.Children.Add(summary);
            if(imported){
                string source=p.Wsl?p.Client+"  ·  "+(p.Config!=""?p.Config:p.Key):
                    p.Key!=""?p.Key:"Стандартные ключи OpenSSH";
                review.Children.Add(help("Проверьте сервер и файлы перед входом. Открывайте только свои профили."));
                review.Children.Add(help(source));
                if(p.Wsl&&!Array.Exists(systems,s=>s==p.Distro))Notice("Дистрибутив не найден. Установите WSL или выберите доступный дистрибутив через «Изменить».");
                else if(!p.Wsl&&p.Key!=""&&!File.Exists(p.Key))Notice("Ключа рядом с профилем нет. Нажмите «Изменить» и выберите ключ на этом ПК.");
            }
            var edit=Btn("Изменить",Edit,true);edit.HorizontalAlignment=HorizontalAlignment.Left;edit.Margin=new Thickness(8,6,8,4);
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
        var openProfile=Btn("Открыть профиль",()=>{
            var pickFile=new OpenFileDialog{Title="Открыть профиль Drako Monitor",Filter=Portable.Filter,CheckFileExists=true};
            if(pickFile.ShowDialog(dialog)!=true)return;
            try{Fill(Portable.Load(pickFile.FileName,systems),true);}
            catch(FormatException ex){Notice(ex.Message);}
            catch{Notice("Не удалось открыть профиль. Проверьте файл и доступ к диску.");}
        },true);
        openProfile.Margin=new Thickness(8,2,8,8);openProfile.Height=46;
        if(saved.Host!=""){
            choices.Children.Add(Pair(Shortcut(saved,"Сохранённый сервер  ·  "+saved.Host),openProfile));
        }else choices.Children.Add(openProfile);
        var exportProfile=Btn("Сохранить профиль",()=>{
            try{
                var p=Read(true);
                var file=new SaveFileDialog{Title="Сохранить настройки без ключей",Filter=Portable.Filter,DefaultExt=".drakomonitor",
                    FileName="Server.drakomonitor",AddExtension=true,OverwritePrompt=false};
                if(file.ShowDialog(dialog)!=true)return;
                if(File.Exists(file.FileName)){Notice("Такой файл уже есть. Выберите другое имя.");return;}
                Portable.Save(p,file.FileName);
                Notice("");MessageBox.Show(dialog,"Профиль сохранён. В нём есть параметры сервера и базы. Не публикуйте его. Ключи остались на месте.","Drako Monitor",MessageBoxButton.OK,MessageBoxImage.Information);
            }catch(IOException){Notice("Не удалось записать профиль. Проверьте имя и место на диске.");}
            catch(Exception ex){Notice(ex.Message);}
        },true);
        exportProfile.HorizontalAlignment=HorizontalAlignment.Left;exportProfile.Margin=new Thickness(8,6,8,4);
        var transfer=group("Перенос на другой ПК","saved",Stack(
            help("Сохранённый сервер доступен только в этой учётной записи Windows. Сохраните файл на флешку и выберите «Открыть профиль» на другом ПК."),
            help("Ключи и история остаются на месте. Для WSL заранее настройте клиент и файлы SSH на новом компьютере."),exportProfile));
        var aliases=Profile.WindowsHosts();
        if(aliases.Length>0){
            var list=Stack();
            foreach(var p in aliases)list.Children.Add(Shortcut(p,p.Label+"   ·   "+p.User+"@"+p.Host));
            choices.Children.Add(group("Серверы из OpenSSH Windows","hosts",list));
        }
        var verify=group("Проверка сервера при первом входе","Безопасность",
            Stack(help("Если подключаетесь впервые, сверьте отпечаток с владельцем сервера перед подтверждением."),trust));
        trust.HorizontalAlignment=HorizontalAlignment.Left;trust.Margin=new Thickness(8,7,8,4);
        verify.IsExpanded=connectError.Contains("ключ сервера");
        var content=Stack(top,form,review,verify,transfer);
        var save=Btn(profile.Host==""||connectError!=""?"Войти по SSH":"Сохранить",async ()=>{
            try{
                bool connect=profile.Host==""||connectError!=""||chosen;
                var p=Read();
                if(fromFile&&p.Wsl){
                    dialog.IsEnabled=false;
                    try{await Portable.CheckLocalFiles(p);}
                    finally{dialog.IsEnabled=true;}
                    if(!dialog.IsVisible)return;
                }
                if(!connect)p.Save();
                saveAfterLogin=connect;profile=p;LoadHistory();dialog.DialogResult=true;
                if(connect)_ = Dispatcher.BeginInvoke(new Action(Connect));
            }catch(Exception ex){if(!dialog.IsVisible)return;if(chosen)Edit();Notice(ex.Message);}
        },false,true);
        if(profile.Host!=""){
            review.IsVisibleChanged+=(s,e)=>save.Content=chosen||connectError!=""?"Войти по SSH":"Сохранить";
        }
        var cancel=Btn("Отмена",()=>dialog.Close());cancel.IsCancel=true;
        var reset=Btn("Новый сервер",()=>Fill(new Profile()));
        reset.Visibility=profile.Host==""?Visibility.Hidden:Visibility.Visible;reset.HorizontalAlignment=HorizontalAlignment.Left;
        review.IsVisibleChanged+=(s,e)=>reset.Visibility=chosen||profile.Host!=""?Visibility.Visible:Visibility.Hidden;
        var actions=Stack(note,Pair(reset,Line(cancel,save)));actions.Margin=new Thickness(28,10,26,20);
        var panel=new DockPanel{Background=Brushes.White};DockPanel.SetDock(actions,Dock.Bottom);panel.Children.Add(actions);
        scroller.Content=content;panel.Children.Add(scroller);
        dialog.Content=panel;dialog.Loaded+=(s,e)=>Edit();return dialog;
    }
}
