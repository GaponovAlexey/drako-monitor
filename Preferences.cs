using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Loc;

partial class MonitorWindow {
    void SelectPage(int n){
        if(n==12&&page==12&&logName!=""){LeaveLogViewer();return;}
        if(n!=page){
            HideMaintenanceOverlay();packageList=false;
            packageChoice="";packagePrompt++;selectedUpdate="";CloseRelease();
            if(logName!="")StopLogs();
            operation=target=opsError="";
            showContainers=false;
            if(n==11)journal=null;
            if(n==12)machines=null;
        }
        if(n==4&&page!=4&&queryRange!=Profile.AllTime)querySummary=null;
        if(n!=4)periodBar?.Collapse();
        if(n!=4)fromBenchmark=openTopQuery=false;
        page=n;
        if(DetailOnly&&archive!=null){ReturnToLive();return;}
        Menu();ShowPage(true);
    }
    void ShortcutKey(object sender,KeyEventArgs e){
        if(settingsStage!=null)return;
        if(maintenanceOverlay!=null){
            if(e.Key==Key.Escape){e.Handled=true;DismissMaintenance();}
            return;
        }
        if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control&&logField?.IsVisible==true&&IsEnabled){
            logField.Focus();logField.SelectAll();e.Handled=true;return;
        }
        if(ConsoleKey(e)){e.Handled=true;return;}
        if(blockPicker!=null||Keyboard.Modifiers!=ModifierKeys.Control||e.IsRepeat||!IsEnabled)return;
        int tab=(int)e.Key-(int)Key.D1;
        if(tab>=0&&tab<9)SelectPage(tab);
        else switch(e.Key){
            case Key.OemComma:Preferences();break;
            case Key.N:AddConnection();break;
            case Key.L:OpenPreferences(true);break;
            case Key.B:SelectPage(9);break;
            case Key.D0:ReturnToLive();break;
            case Key.Q:QuitMonitor();break;
            case Key.T:Topmost=!Topmost;break;
            default:return;
        }
        e.Handled=true;
    }
    void AddConnection(){
        if(demo||feed.Stopping)return;
        if(Profile.FirstRun){Settings();return;}
        EditConnection(new Profile(),true);
    }
    async void SwitchServer(Profile next){
        if(demo||feed.Stopping||!IsEnabled)return;
        try{next.Command();}catch(Exception ex){Note(ex.Message);return;}
        if(feed.Live){
            if(next.LocalId==profile.LocalId)return;
            IsEnabled=false;
            try{
                feed.Stop();
                await feed.Closed;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            }finally{if(!closeReady)IsEnabled=true;}
            if(closeReady||!IsVisible||feed.Stopping||feed.Live)return;
        }
        profile=next;saveAfterLogin=true;LoadHistory();Connect();
    }
    static CheckBox Switch(string title,bool value,string detail=""){
        var b=new CheckBox{IsChecked=value,Cursor=Cursors.Hand,Margin=new Thickness(0,7,0,7),HorizontalContentAlignment=HorizontalAlignment.Stretch};
        System.Windows.Automation.AutomationProperties.SetName(b,title);
        var labels=Stack(WrapText(title,14,Ink,true));
        if(detail!=""){var d=WrapText(detail,13,Muted);d.Margin=new Thickness(0,4,0,0);labels.Children.Add(d);}
        var knob=new Border{Width=18,Height=18,Background=Brushes.White,CornerRadius=new CornerRadius(9)};
        var track=new Border{Child=knob,Width=43,Height=24,CornerRadius=new CornerRadius(12),Padding=new Thickness(3),Margin=new Thickness(14,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        void Draw(){bool on=b.IsChecked==true;track.Background=Paint(on?Teal:"#9AAABB");knob.HorizontalAlignment=on?HorizontalAlignment.Right:HorizontalAlignment.Left;}
        b.Checked+=(s,e)=>Draw();b.Unchecked+=(s,e)=>Draw();Draw();
        b.Template=new ControlTemplate(typeof(CheckBox)){VisualTree=new FrameworkElementFactory(typeof(ContentPresenter))};
        var hit=Pair(labels,track);hit.Background=Brushes.Transparent;b.Content=hit;return b;
    }
    static void OnSwitch(CheckBox box,RoutedEventHandler handler){
        bool changing=false;
        void Apply(object sender,RoutedEventArgs e){
            if(changing||!box.IsEnabled)return;
            changing=true;
            try{handler(sender,e);}finally{changing=false;}
        }
        box.Checked+=Apply;box.Unchecked+=Apply;
    }
    CheckBox FilterRow(){
        bool available=Vpn.SupportsFilter(vpn.Destination??vpn.Mode);
        var row=Switch(Tr("Block dangerous sites"),available&&vpn.Filter,available?"Cloudflare Security DNS":Tr("Select a DNS mode"));
        row.IsEnabled=available&&!vpn.Busy&&!vpn.Recovery&&vpn.Pending=="";
        row.Opacity=row.IsEnabled?1:.58;
        OnSwitch(row,async(s,e)=>{
            row.IsEnabled=false;
            bool enabled=row.IsChecked==true;
            try{await vpn.FilterChanged(enabled);}
            finally{row.IsChecked=vpn.Filter;row.IsEnabled=true;}
            if(vpn.Filter!=enabled)MessageBox.Show(Tr("VPN setup failed"));
        });
        return row;
    }
    void Preferences()=>OpenPreferences(false);
    void OpenPreferences(bool openLanguage,bool openAccount=false){
        if(feed.Stopping||!IsEnabled||settingsStage!=null||blockPicker!=null||maintenanceOverlay!=null)return;
        CloseVpnMenu();
        WarmTiles(appearance.Current(DateTime.Now));
        var previous=Keyboard.FocusedElement;
        var dialog=new Grid{Focusable=true};
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(dialog,true);
        KeyboardNavigation.SetTabNavigation(dialog,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(dialog,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(dialog,KeyboardNavigationMode.Contained);
        var dock=new DockPanel{Background=Paint(Bg)};
        var shade=new Grid{Background=Paint("#66112338")};
        const double radius=22;
        var panel=new Border{CornerRadius=new CornerRadius(radius),Background=Paint(Bg),Child=dock,
            MaxHeight=844,MaxWidth=730,Margin=new Thickness(24),VerticalAlignment=VerticalAlignment.Center};
        dock.SizeChanged+=(s,e)=>dock.Clip=new RectangleGeometry(new Rect(e.NewSize),radius,radius);
        shade.Children.Add(panel);
        bool closing=false;
        Button mainClose=null;
        void Dismiss(){
            if(closing||!dialog.IsEnabled)return;
            closing=true;
            windowStage.Children.Remove(dialog);
            settingsStage=null;
            root.IsEnabled=true;
            if(previewing){previewing=false;SyncAppearance();}
            if(IsActive&&previous is UIElement prior&&prior.IsVisible&&prior.IsEnabled)prior.Focus();
        }
        var backplate=new Button{Background=Brushes.Transparent,Focusable=false,IsTabStop=false};
        var hit=new FrameworkElementFactory(typeof(Border));
        hit.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        backplate.Template=new ControlTemplate(typeof(Button)){VisualTree=hit};
        System.Windows.Automation.AutomationProperties.SetName(backplate,Tr("Close")+" · "+Tr("Settings"));
        backplate.Click+=(s,e)=>Dismiss();
        shade.Children.Insert(0,backplate);
        Button theme=null,person=null;
        string ThemeCaption()=>(appearance.Mode==0?Tr(skins[appearance.Single].Name):Tr(modes[appearance.Mode]))+"   ›";
        Grid layer=null;
        Action closeLayer=null;
        void HideLayer(Action after=null){
            if(layer==null||closing)return;
            shade.Children.Remove(layer);layer=null;closeLayer=null;
            panel.Visibility=Visibility.Visible;
            shade.Background=Paint("#66112338");
            panel.IsEnabled=true;backplate.IsEnabled=true;
            if(previewing){previewing=false;SyncAppearance();}
            after?.Invoke();
        }
        void ShowLayer(bool language,bool mcp=false,bool drako=false){
            if(layer!=null||closing)return;
            var prior=Keyboard.FocusedElement;
            panel.IsEnabled=false;backplate.IsEnabled=false;
            bool gallery=!language&&!mcp&&!drako;
            if(gallery){
                panel.Visibility=Visibility.Hidden;
                shade.Background=Brushes.Transparent;
            }
            layer=new Grid{Background=gallery?Paint("#14112338"):Paint("#66112338")};
            void ClosePanel(){
                if(gallery)Dismiss();
                else HideLayer(()=>Keyboard.Focus(prior));
            }
            closeLayer=ClosePanel;
            var dismiss=new Button{Template=backplate.Template,Focusable=false,IsTabStop=false};
            System.Windows.Automation.AutomationProperties.SetName(dismiss,Tr("Close"));
            dismiss.Click+=(s,e)=>ClosePanel();
            layer.Children.Add(dismiss);
            var box=new Border{CornerRadius=new CornerRadius(20),Background=Paint(Surface),Margin=new Thickness(26),
                MaxWidth=language?484:632,VerticalAlignment=VerticalAlignment.Center,Padding=new Thickness(20)};
            var inner=new DockPanel();
            var exit=Btn(Tr("Close"),ClosePanel);
            var title=Pair(Heading(mcp?"MCP":Tr(drako?"Account.title":language?"Language":"Wall.appearance"),mcp?"Queries":drako?"users":language?"language":"theme",18),exit);
            title.Margin=new Thickness(4,0,3,14);DockPanel.SetDock(title,Dock.Top);inner.Children.Add(title);
            var view=Scroller();
            view.Content=drako?AccountPanel(()=>person.Content=AccountCaption()):mcp?McpSettings():language?Languages(i=>HideLayer(()=>{ChangeLanguage(i);Build();mainClose.Focus();})):ThemeChooser(()=>theme.Content=ThemeCaption());
            inner.Children.Add(view);
            if(gallery){
                var backdrop=new Border{CornerRadius=box.CornerRadius,Opacity=.24,IsHitTestVisible=false};
                backdrop.SetBinding(Border.BackgroundProperty,new System.Windows.Data.Binding("Background"){Source=root});
                var surface=new Grid();
                surface.Children.Add(backdrop);
                inner.Margin=box.Padding;box.Padding=new Thickness(0);
                surface.Children.Add(inner);box.Child=surface;
            }else box.Child=inner;
            layer.Children.Add(box);
            KeyboardNavigation.SetTabNavigation(layer,KeyboardNavigationMode.Cycle);
            shade.Children.Add(layer);exit.Focus();
        }
        dialog.PreviewKeyDown+=(s,e)=>{
            if(e.Key==Key.Escape){e.Handled=true;if(closeLayer!=null)closeLayer();else Dismiss();}
            if(e.Key==Key.L&&Keyboard.Modifiers==ModifierKeys.Control){e.Handled=true;ShowLayer(true);}
        };
        void Build(){
        dock.Children.Clear();
        System.Windows.Automation.AutomationProperties.SetName(backplate,Tr("Close")+" · "+Tr("Settings"));

        var close=mainClose=Btn(Tr("Close"),Dismiss);
        var head=Pair(Heading(Tr("Settings"),"gear",19),close);
        var bar=new Border{Child=head,CornerRadius=new CornerRadius(radius,radius,0,0),Padding=new Thickness(24,15,18,15),Background=Paint(Surface)};
        DockPanel.SetDock(bar,Dock.Top);dock.Children.Add(bar);
        var content=Stack();
        var scroll=Scroller(new Thickness(12,12,12,16));scroll.Content=content;dock.Children.Add(scroll);
        var pin=Switch(Tr("Always on top"),Topmost);
        pin.Checked+=(s,e)=>Topmost=true;pin.Unchecked+=(s,e)=>Topmost=false;
        var locale=Btn(Names[Index]+"   ›",()=>ShowLayer(true),true);
        var choice=Pair(T(Tr("Language"),14,Ink,true),locale);
        theme=Btn(ThemeCaption(),()=>ShowLayer(false),true);
        var appearanceRow=Pair(T(Tr("Theme"),14,Ink,true),theme);
        appearanceRow.Margin=new Thickness(0,8,0,4);
        var general=Stack(choice,appearanceRow,pin);content.Children.Add(Card(general));
        if(account!=null){
            person=Btn(AccountCaption(),async()=>{
                if(MovesFirst){
                    dialog.IsEnabled=false;
                    if(await MoveHome(true))return;
                    dialog.IsEnabled=moveFailed=true;
                }
                ShowLayer(false,false,true);
            },true);
            content.Children.Add(Card(Pair(Heading(Tr("Account.title"),"users",16),person)));
        }
        if(!demo&&!Profile.FirstRun)content.Children.Add(Card(Pair(Heading(Tr("Mcp.agents"),"Queries",16),Btn("MCP   ›",()=>ShowLayer(false,true),true))));
        var protection=Stack(Heading("VPN","VPN",16));
        if(!demo){try{if(vpn==null){vpn=new Vpn(Dispatcher,UpdateVpn);vpn.Inspect();}protection.Children.Add(FilterRow());}catch{protection.Children.Add(WrapText(Tr("Check OpenVPN GUI"),14));}content.Children.Add(Card(protection));}
        if(!Profile.FirstRun){
            var boot=Switch(Tr("Connect in the tray at Windows sign-in"),StartupEnabled());
            OnSwitch(boot,(s,e)=>{
                try{SetStartup(boot.IsChecked==true);}
                catch{boot.IsChecked=StartupEnabled();MessageBox.Show(this,Tr("Could not change startup settings."));}
            });
            general.Children.Add(boot);
            if(!demo&&(Vpn.Configured||ModeService.Installed)){
                var modes=Switch(Tr("Switch VPN modes without repeated prompts"),ModeService.Installed,Tr("Windows asks once to install or remove the mode service for automatic VPN."));
                modes.IsEnabled=vpn==null||!vpn.Busy;
                OnSwitch(modes,async(s,e)=>{
                    modes.IsEnabled=false;dialog.IsEnabled=false;
                    string action=modes.IsChecked==true?"install-modes":"remove-modes";
                    try{
                        if(await System.Threading.Tasks.Task.Run(()=>Vpn.Admin(action))!=0)throw new InvalidOperationException();
                    }catch{if(dialog.IsVisible)MessageBox.Show(this,Tr("VPN setup failed"));}
                    finally{modes.IsChecked=ModeService.Installed;dialog.IsEnabled=modes.IsEnabled=true;}
                });
                protection.Children.Add(modes);
            }
        }
        var connections=Stack();
        void Rebuild(){
            connections.Children.Clear();
            var add=Btn("+  "+Tr("Add connection"),()=>{AddConnection();Rebuild();},false,true);
            var row=Pair(Heading(Tr("Connections"),"hosts",16),add);
            row.Margin=new Thickness(0,0,0,8);connections.Children.Add(row);
            connections.Children.Add(WrapText(Tr("Watch other servers in Overview."),12));
            foreach(var p in Profile.All()){
                bool active=p.LocalId==profile.LocalId&&feed.Live;
                var caption=p.Label!=""?p.Label:p.Host;
                var address=(p.User==""?"":p.User+"@")+p.Host+" · "+p.Port+(p.Database!=""?" · "+p.Database:"");
                var connect=Btn(active?Tr("Connected"):feed.Live?Tr("Switch"):Tr("Connect via SSH"),()=>{
                    Dismiss();SwitchServer(p);
                },true);
                connect.IsEnabled=!active;
                var edit=Btn(Tr("Edit"),()=>{EditConnection(p,true);Rebuild();});
                bool watching=sides.ContainsKey(p.CachePath());
                var watch=Btn(watching?Tr("Stop watching"):Tr("Watch"),()=>{Watch(p);Rebuild();ShowPage(false);},watching);
                watch.IsEnabled=feed.Live&&profile.CachePath()!=p.CachePath()||watching;
                edit.IsEnabled=!active&&!watching;
                var item=Pair(Stack(WrapText(caption,14,active?Teal:Ink,true),WrapText(address,12)),active?(UIElement)T("●  "+Tr("Connected"),14,Teal,true):Line(watch,edit,connect));
                item.Margin=new Thickness(0,13,0,2);connections.Children.Add(item);
            }
        }
        if(!demo&&!Profile.FirstRun){
            Rebuild();content.Children.Add(Card(connections));
        }else if(Profile.FirstRun&&!demo&&!feed.Live){
            content.Children.Add(Card(Btn(Tr("Set up SSH"),()=>{Dismiss();Settings();},true)));
        }
        var hints=Columns(2);
        hints.SizeChanged+=(s,e)=>{int count=e.NewSize.Width>=590?2:1;if(hints.Columns!=count)hints.Columns=count;};
        var keys=Stack(Heading(Tr("Keyboard shortcuts"),"key"),hints);
        void Hint(string name,string shortcut){
            var line=Pair(WrapText(Tr(name),14),new Border{Child=T(shortcut,13,Ink,true),CornerRadius=new CornerRadius(6),Background=Paint("#EAF0F5"),Padding=new Thickness(10,4,10,4)});
            line.Margin=new Thickness(0,5,14,3);hints.Children.Add(line);
        }
        Hint("Settings","Ctrl + ,");
        if(!demo)Hint("Add connection","Ctrl + N");
        Hint("Language","Ctrl + L");Hint("Switch tabs","Ctrl + 1 … 9");
        Hint("Stress test","Ctrl + B");Hint("Current metrics","Ctrl + 0");Hint("Always on top","Ctrl + T");
        content.Children.Add(Card(keys));
        Hint("Exit","Ctrl + Q");
        }
        Build();
        dialog.Children.Add(shade);
        Panel.SetZIndex(dialog,11);
        settingsStage=dialog;
        root.IsEnabled=false;
        windowStage.Children.Add(dialog);
        mainClose.Focus();
        if(openLanguage)ShowLayer(true);
        else if(openAccount&&account!=null)ShowLayer(false,false,true);
    }
}
