using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Loc;

partial class MonitorWindow {
    void SelectPage(int n){
        page=n;
        if(DetailOnly&&archive!=null){ReturnToLive();return;}
        Menu();ShowPage(true);
    }
    void ShortcutKey(object sender,KeyEventArgs e){
        if(Keyboard.Modifiers!=ModifierKeys.Control||e.IsRepeat||!IsEnabled)return;
        int tab=(int)e.Key-(int)Key.D1;
        if(tab>=0&&tab<tabs.Length)SelectPage(tab);
        else switch(e.Key){
            case Key.OemComma:Preferences();break;
            case Key.N:AddConnection();break;
            case Key.L:ChooseLanguage();break;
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
    void Preferences(){
        if(feed.Stopping||!IsEnabled)return;
        var dialog=new Window{Owner=this,Icon=Icon,Title="Drako Monitor  ·  "+Tr("Settings"),
            Width=Math.Min(620,SystemParameters.WorkArea.Width),Height=Math.Min(665,SystemParameters.WorkArea.Height),
            MinWidth=410,MinHeight=350,Background=Paint(Bg),WindowStartupLocation=WindowStartupLocation.CenterOwner};
        Typography(dialog);
        var dock=new DockPanel();
        var close=Btn(Tr("Close"),dialog.Close);close.IsCancel=true;
        var head=Pair(Heading(Tr("Settings"),"gear",19),close);
        var bar=new Border{Child=head,Padding=new Thickness(22,13,18,13),Background=Brushes.White};
        DockPanel.SetDock(bar,Dock.Top);dock.Children.Add(bar);
        var content=Stack();
        var scroll=Scroller(new Thickness(12,12,12,16));scroll.Content=content;dock.Children.Add(scroll);
        var pin=Option(Tr("Always on top"),Topmost);
        pin.Checked+=(s,e)=>Topmost=true;pin.Unchecked+=(s,e)=>Topmost=false;
        var locale=Btn(Names[Index]+"   ›",()=>{dialog.Close();ChooseLanguage();},true);
        var choice=Pair(T(Tr("Language"),14,Ink,true),locale);
        choice.Margin=new Thickness(0,0,0,10);content.Children.Add(Card(Stack(choice,pin)));
        if(!Profile.FirstRun){
            var boot=Option(Tr("Connect in the tray at Windows sign-in"),StartupEnabled());
            boot.Click+=(s,e)=>{
                try{SetStartup(boot.IsChecked==true);}
                catch{boot.IsChecked=StartupEnabled();MessageBox.Show(dialog,Tr("Could not change startup settings."));}
            };
            content.Children.Add(Card(boot));
            if(!demo&&(Vpn.Configured||ModeService.Installed)){
                var modes=Option(Tr("Switch VPN modes without repeated prompts"),ModeService.Installed);
                modes.IsEnabled=vpn==null||!vpn.Busy;
                modes.Click+=async(s,e)=>{
                    modes.IsEnabled=false;dialog.IsEnabled=false;
                    string action=modes.IsChecked==true?"install-modes":"remove-modes";
                    try{
                        if(await System.Threading.Tasks.Task.Run(()=>Vpn.Admin(action))!=0)throw new InvalidOperationException();
                    }catch{if(dialog.IsVisible)MessageBox.Show(dialog,Tr("VPN setup failed"));}
                    finally{modes.IsChecked=ModeService.Installed;dialog.IsEnabled=modes.IsEnabled=true;}
                };
                content.Children.Add(Card(Stack(modes,WrapText(Tr("Windows asks once to install or remove the mode service for automatic VPN."),13))));
            }
        }
        var connections=Stack();
        void Rebuild(){
            connections.Children.Clear();
            var add=Btn("+  "+Tr("Add connection"),()=>{AddConnection();Rebuild();},false,true);
            var row=Pair(Heading(Tr("Connections"),"hosts",16),add);
            row.Margin=new Thickness(0,0,0,8);connections.Children.Add(row);
            connections.Children.Add(WrapText(Tr("One live connection at a time. Adding a server keeps this session open."),12));
            foreach(var p in Profile.All()){
                bool active=p.LocalId==profile.LocalId&&feed.Live;
                var caption=p.Label!=""?p.Label:p.Host;
                var address=(p.User==""?"":p.User+"@")+p.Host+" · "+p.Port+(p.Database!=""?" · "+p.Database:"");
                var connect=Btn(active?Tr("Connected"):feed.Live?Tr("Switch"):Tr("Connect via SSH"),()=>{
                    dialog.Close();SwitchServer(p);
                },true);
                connect.IsEnabled=!active;
                var edit=Btn(Tr("Edit"),()=>{EditConnection(p,true);Rebuild();});
                edit.IsEnabled=!active;
                var item=Pair(Stack(WrapText(caption,14,active?Teal:Ink,true),WrapText(address,12)),Line(edit,connect));
                item.Margin=new Thickness(0,13,0,2);connections.Children.Add(item);
            }
        }
        if(!demo&&!Profile.FirstRun){
            Rebuild();content.Children.Add(Card(connections));
        }else if(Profile.FirstRun&&!demo&&!feed.Live){
            content.Children.Add(Card(Btn(Tr("Set up SSH"),()=>{dialog.Close();Settings();},true)));
        }
        var keys=Stack(Heading(Tr("Keyboard shortcuts"),"key"));
        void Hint(string name,string shortcut){
            var line=Pair(WrapText(Tr(name),13),T(shortcut,13,Teal,true));
            line.Margin=new Thickness(0,4,0,4);keys.Children.Add(line);
        }
        Hint("Settings","Ctrl + ,");
        if(!demo)Hint("Add connection","Ctrl + N");
        Hint("Language","Ctrl + L");Hint("Switch tabs","Ctrl + 1 … 8");
        Hint("Current metrics","Ctrl + 0");Hint("Always on top","Ctrl + T");
        content.Children.Add(Card(keys));
        Hint("Exit","Ctrl + Q");
        dialog.Content=dock;dialog.ShowDialog();
    }
}
