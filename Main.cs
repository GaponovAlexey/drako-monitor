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
using System.Collections.Generic;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;
[assembly:AssemblyTitle("Drako Monitor")]
[assembly:AssemblyProduct("Drako Monitor")]
[assembly:AssemblyCompany("Drako")]
[assembly:AssemblyDescription("Мониторинг VPS и PostgreSQL")]
[assembly:AssemblyVersion("1.4.0.0")]
[assembly:AssemblyFileVersion("1.4.0.0")]

partial class MonitorWindow : Window {
    readonly Feed feed;
    int page=0,period=15;
    Profile profile=Profile.Load();
    History cache;
    readonly TextBlock server=T("",12,Muted),storeState=T("",12,Muted);
    readonly Button settings,backDay,nextDay,clear;
    DateTime? archiveDay;
    bool closeReady;
    readonly string[] descriptions={
        "Текущая нагрузка и свободные ресурсы. Линии показывают изменения за выбранный период.",
        "Загрузка ядер, использование памяти и диска, скорость сети и самые активные процессы.",
        "Подключения, операции и блокировки базы. Кэш показывает долю чтений из памяти PostgreSQL.",
        "Какие таблицы занимают больше места и где накопились устаревшие строки. Обновление раз в две минуты.",
        "Какие запросы суммарно заняли больше всего времени. Видны только номера. Обновление раз в минуту.",
        "Состояние служб, ошибки сайта и нагрузка контейнеров. 100 % процессора соответствует одному ядру.",
        "Входы SSH и отказы за 24 часа по журналу сервера. Всплески нагрузки и события защиты провайдера учитываются отдельно."
    };
    readonly string[] tabs={"Сводка","Сервер","PostgreSQL","Таблицы","Запросы","Службы","Безопасность"};
    readonly TextBlock info=T("",13,Teal,true),message=T("",13,Amber,true);
    readonly WrapPanel nav=new WrapPanel();
    readonly StackPanel ranges=Line();
    readonly TextBlock description=WrapText("",13);
    string connectError="";
    readonly ScrollViewer body=Scroller();
    readonly DockPanel root=new DockPanel();
    readonly Button toggle;
    readonly bool capture;
    readonly string logDir=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DrakoMonitor");
    int samples;
    bool fresh,saveAfterLogin;
    [STAThread] public static void Main(string[] args){
        Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("ru-RU");
        using(var guard=new Mutex(true,@"Local\DrakoMonitorPortableV1",out bool first)){
            if(!first){MessageBox.Show("Мониторинг уже открыт. Переключитесь на него на панели задач.","Drako Monitor");return;}
            Profile.FirstRun=args.Contains("--first-run");
            var app=new Application(); app.Run(new MonitorWindow(args.Contains("--capture")));
        }
    }
    public MonitorWindow(bool capture){
        this.capture=capture&&!Profile.FirstRun;
        Title="Drako Monitor   ·   1.4";
        Icon=BrandFrame(32);
        Width=Math.Min(1130,SystemParameters.WorkArea.Width);Height=Math.Min(820,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(955,Width);MinHeight=Math.Min(545,Height);WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Typography(this);Background=Paint(Bg);
        feed=new Feed(Dispatcher,Sample,error=>Offline(error));
        var icon=Brand(46);
        var brand=new DockPanel{VerticalAlignment=VerticalAlignment.Center};
        brand.Children.Add(icon);brand.Children.Add(Stack(T("Drako Monitor",21,Ink,true),server));
        settings=Btn("Настройки",Settings,true);
        toggle=Btn("Войти по SSH",()=>{if(feed.Live)Disconnect();else Login();},false,true);
        toggle.MinWidth=154;
        info.Margin=new Thickness(0,0,12,0);
        var top=Pair(brand,Line(info,settings,toggle));top.Margin=new Thickness(22,12,22,12);
        var header=new Border{Background=Brushes.White,Child=top};DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        nav.Margin=new Thickness(14,0,14,0);
        var menu=new Border{Background=Brushes.White,Child=nav};
        DockPanel.SetDock(menu,Dock.Top);root.Children.Add(menu);
        description.Margin=new Thickness(3,0,14,0);
        var context=Pair(description,ranges);context.Margin=new Thickness(20,10,20,8);
        DockPanel.SetDock(context,Dock.Top);root.Children.Add(context);
        message.Margin=new Thickness(23,2,23,7);message.TextWrapping=TextWrapping.Wrap;
        DockPanel.SetDock(message,Dock.Top);root.Children.Add(message);
        clear=Btn("Сбросить историю",ResetHistory);
        backDay=Btn("‹ Раньше",()=>Browse(-1));
        nextDay=Btn("Позже ›",()=>Browse(1));
        var foot=Pair(Line(backDay,nextDay,storeState),Line(T("Только чтение   ·   10 с     ",12,Muted),clear));
        foot.Margin=new Thickness(16,5,16,8);DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        body.Padding=new Thickness(15,0,15,2);root.Children.Add(body);
        root.Background=Paint(Bg);Content=root;
        Loaded+=(s,e)=>{
            LoadHistory();
            if(profile.Host=="")Dispatcher.BeginInvoke(new Action(Settings));
            else if(this.capture)Connect();
        };
        Closing+=async(s,e)=>{
            if(closeReady||(!feed.Live&&!feed.Stopping))return;
            e.Cancel=true;IsEnabled=false;feed.Stop();
            await feed.Closed;
            closeReady=true;_ = Dispatcher.BeginInvoke(new Action(Close));
        };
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
    void LoadHistory(){
        period=profile.Period;archiveDay=null;archive=null;
        server.Text=profile.Label!=""?profile.Label:profile.Host!=""?profile.Host:"Мониторинг Linux и PostgreSQL";
        cache=new History(profile);
        history.Clear();latestRow=null;string warning="";
        try{history.AddRange(cache.Load());latestRow=history.LastOrDefault();}
        catch{warning="Не удалось прочитать локальную историю. Проверьте доступ к папке приложения.";}
        defense.Reset(); Menu();Offline(warning,false);
    }
    void Browse(int direction){
        try{
            var days=cache.Days();int index=archiveDay.HasValue?Array.IndexOf(days,archiveDay.Value):days.Length;
            int target=index+direction;
            if(target<0 || target>days.Length)return;
            var when=target<days.Length?(DateTime?)days[target]:null;
            var list=when.HasValue?cache.Load(when):null;
            if(list!=null && list.Count==0){Note("За эту дату нет сохранённых замеров.");return;}
            archiveDay=when;archive=list;period=when.HasValue?1440:profile.Period;Menu();ShowPage(true);
        }catch{Note("Не удалось открыть историю за выбранный день.");}
    }
    void ResetHistory(){
        if(feed.Live||feed.Stopping)return;
        if(MessageBox.Show(this,"Удалить локальные замеры этого подключения за все даты? Данные сервера не изменятся.","Сбросить историю",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{cache.Clear();LoadHistory();}catch{Note("Не удалось очистить всю историю. Проверьте права на папку приложения.");}
    }
    void Footer(){
        bool past=archive!=null;
        nextDay.IsEnabled=past;
        backDay.IsEnabled=history.Count>0;
        clear.IsEnabled=!feed.Live&&!feed.Stopping&&history.Count>0;
        storeState.Text=past?"   Архив за "+archiveDay.Value.ToString("dd.MM.yyyy")+" UTC":"   На ПК   ·   "+history.Count+" замеров за 24 ч";
    }
    void Menu(){
        nav.Children.Clear();ranges.Children.Clear();
        for(int i=0;i<tabs.Length;i++){
            int n=i;nav.Children.Add(Tab(tabs[i],()=>{page=n;Menu();ShowPage(true);},i==page));
        }
        foreach(int n in new[]{5,15,60,360,1440})
            ranges.Children.Add(Btn(n<60?n+" мин":n/60+" ч",()=>{
                period=n;
                if(!archiveDay.HasValue && profile.Host!=""){
                    try{profile.Period=n;if(!saveAfterLogin)profile.Save();}catch{Note("Период изменён только до закрытия окна.");}
                }
                Menu();ShowPage(false);
            },period==n));
        ranges.Visibility=page<3?Visibility.Visible:Visibility.Collapsed;
    }
    void Note(string text){
        message.Text=text;message.Visibility=text==""?Visibility.Collapsed:Visibility.Visible;
    }
    string LoginLabel=>connectError!=""?"Исправить вход":profile.Host==""?"Настроить SSH":"Войти по SSH";
    void Login(){
        if(connectError!=""||profile.Host=="")Settings();
        else Connect();
    }
    void Connect(){
        if(feed.Stopping||feed.Live)return;
        if(profile.Host==""){Settings();return;}
        connectError="";archive=null;archiveDay=null;fresh=true;period=profile.Period;Menu();
        info.Text="Подключение…";info.Foreground=Paint(Muted);Note("");
        toggle.Content="Отключить";settings.IsEnabled=false;clear.IsEnabled=false;
        feed.Start(profile);ShowPage(false);
    }
    void Disconnect(){
        info.Text="Завершаю SSH…";toggle.IsEnabled=false;
        feed.Stop("");
    }
    void Offline(string text,bool failure=true){
        info.Text=feed.Stopping?"Проверка SSH":"●   Вне сети";
        connectError=text!=""&&!feed.Stopping&&failure?text:"";
        info.Foreground=Paint(Muted);toggle.Content=LoginLabel;
        toggle.IsEnabled=!feed.Stopping;settings.IsEnabled=!feed.Stopping;
        Note(text);ShowPage(false);
        if(capture && samples<2 && text!="")Receipt("offline "+text);
    }
    void Sample(Row next){
        bool first=fresh;
        Calculate(next,first?null:latestRow);
        fresh=false;
        var stamp=(DateTime)next["timestamp"];
        if(first||!(next.N("dt")>0&&next.N("dt")<26))next["gap"]=true;
        latestRow=next;
        if(next.S("limited")=="True")next["limitedCount"]=1;
        history.Add(History.Compact(next));history.RemoveAll(r=>stamp-(DateTime)r["timestamp"]>TimeSpan.FromDays(1));
        var alerts=new List<string>();
        if(first&&saveAfterLogin){
            try{profile.Save();saveAfterLogin=false;}
            catch{alerts.Add("Вход выполнен, но Windows не сохранила профиль. Проверьте доступ к папке приложения.");}
        }
        try{cache.Append(next);}catch{alerts.Add("История не записалась на ПК. Проверьте свободное место.");}
        if(next.S("dbState")=="choose")alerts.Add("Укажите имя базы в настройках подключения.");
        if(next.S("dbState")=="old")alerts.Add("Для подробной статистики нужна PostgreSQL 14 или новее.");
        var names=new Dictionary<string,string>{{"logins","журнал SSH"},{"processes","процессы"},{"db","PostgreSQL"},{"tables","таблицы"},{"queries","запросы"},{"host","сервер"},{"system","службы"},{"web","Nginx"},{"io","диск"},{"network","сеть"},{"services","контейнеры"}};
        foreach(var v in (System.Collections.IEnumerable)next["errors"])alerts.Add("Нет данных • "+(names.ContainsKey(v.ToString())?names[v.ToString()]:v.ToString()));
        if(next.N("diskPct")>=90)alerts.Add("На диске мало места");
        if(next.N("ramPct")>=95)alerts.Add("Доступно менее 5 % памяти");
        if(next.N("connPct")>=85)alerts.Add("Занято от 85 % подключений");
        if(next.N("waiting")>0)alerts.Add("Есть ожидание блокировки");
        if(next.N("error")>0)alerts.Add("Ошибки 5xx за интервал • "+next.S("error"));
        if(next.N("archiveBad")==1)alerts.Add("Ошибка архивации WAL");
        if(next.S("backupResult")!=""&&next.S("backupResult")!="success")alerts.Add("Проверьте резервное копирование");
        if(new[]{"nginx","postgres","backup"}.Any(k=>next.S(k)!=""&&next.S(k)!="active"))alerts.Add("Служба остановлена");
        if(first&&alerts.Count==0)alerts.Add("Вход выполнен. Новые скорости появятся через 10 секунд.");
        Note(string.Join("      ·      ",alerts));
        info.Foreground=Paint(Teal);info.Text="●   В сети     "+stamp.ToLocalTime().ToString("HH:mm:ss")+"    ·    "+next.S("took")+" мс";
        samples++; ShowPage(false);
        if(capture && samples==3 && archive==null)Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(Capture));
    }
    void ShowPage(bool top){
        Footer();
        description.Text=descriptions[page];
        ranges.Visibility=page<3&&d!=null?Visibility.Visible:Visibility.Collapsed;
        var panel=Stack();
        double pos=top?0:body.VerticalOffset;
        bool offline=!feed.Live||feed.Stopping;
        if(d==null){
            string action=LoginLabel;
            string hint=profile.Host==""?"Добавьте адрес Linux-сервера, имя пользователя и SSH-ключ.":"Войдите с сохранённым ключом. Пароль сервера не требуется.";
            if(connectError!="")hint="Откройте настройки, проверьте данные и повторите вход. Поля уже заполнены.";
            var empty=Stack(Heading(connectError!=""?"Не удалось подключиться":offline?"Мониторинг выключен":"Соединение с сервером",tabs[page],20),
                WrapText(offline?hint:"Получаем первые показатели…",14));
            if(offline){
                var entry=Btn(action,Login,false,true);entry.HorizontalAlignment=HorizontalAlignment.Left;entry.Margin=new Thickness(0,16,0,0);empty.Children.Add(entry);
            }
            empty.Margin=new Thickness(15,32,15,32);panel.Children.Add(Card(empty));
        }else{
            bool historical=archive!=null||offline||fresh;
            if(historical){
                var hint=WrapText((offline?"SSH отключён. ":"")+"Сохранённые показатели на "+((DateTime)d["timestamp"]).ToLocalTime().ToString("dd.MM.yyyy  HH:mm:ss")+"   ·   Пропуски на графиках означают, что замеров не было.",13,Teal,true);
                hint.Margin=new Thickness(7,1,7,6);panel.Children.Add(hint);
            }
            if(historical && !d.ContainsKey("time") && page>=3 && page!=6){
                panel.Children.Add(Card(T("Подробные списки доступны в сети. На ПК хранятся только числовые показатели.",14,Muted)));
            }else if(page>=2&&page<=4&&!historical&&d.S("dbState")!="ok"){
                panel.Children.Add(Card(T("PostgreSQL недоступна. Проверьте psql, имя базы и права чтения статистики.",14,Muted)));
            }else{
                if(page==2 && d.S("database")!="")panel.Children.Add(T("  База   "+d.S("database"),14,Teal,true));
                Func<UIElement>[] views={Overview,Server,Database,Tables,Queries,Services,Security};
                panel.Children.Add(views[page]());
            }
        }
        body.Content=panel;body.ScrollToVerticalOffset(pos);
    }
    void Receipt(string data){
        Directory.CreateDirectory(logDir);File.WriteAllText(System.IO.Path.Combine(logDir,"receipt.txt"),data);
    }
    void Capture(){
        try{
            Directory.CreateDirectory(logDir);
            if(history.Count<2)return;
            string rates="logins="+V("accepted")+" rejected="+V("failed")+" ";
            var output="points="+history.Count+" pg="+d.S("dbState")+" "+rates+" procs="+d.Rows("processes").Count()+" samples="+samples+" interval="+V("dt","","N6")+" cpu="+F("cpu")+" memory="+B("ram")+" db="+B("dbSize")+" clients="+V("clients")+" web="+V("http")+" rx="+V("rxRate")+" rd="+V("rdRate")+" tps="+F("tps")+" tables="+d.Rows("tables").Count()+" queries="+d.Rows("queries").Count()+" docker="+d.Rows("containers").Count(x=>x.N("cpu")>=0)+" message="+message.Text;
            for(int i=0;i<tabs.Length-1;i++){
                page=i;Menu();ShowPage(true);root.UpdateLayout();
                var img=new RenderTargetBitmap((int)root.ActualWidth,(int)root.ActualHeight,96,96,PixelFormats.Pbgra32);
                img.Render(root);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(img));
                using(var f=File.Create(System.IO.Path.Combine(logDir,"page"+i+".png")))encoder.Save(f);
            }
            page=0;Menu();ShowPage(true);Receipt(output);
        }catch(Exception ex){Receipt(ex.GetType().Name);}
    }
}
