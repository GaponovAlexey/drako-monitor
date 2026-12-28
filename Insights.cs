using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Threading.Tasks;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    static DateTime Stamp(Row row)=>(DateTime)row["timestamp"];
    static string ShortDate(double at)=>at>0&&at<253402214400?DateTimeOffset.FromUnixTimeSeconds((long)at).LocalDateTime.ToString("dd.MM.yy HH:mm"):"—";
    static double UnixNow=>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    sealed class Side {
        public Feed Link; public Row Last; public string Name,Message;
    }
    readonly Dictionary<string,Side> sides=new Dictionary<string,Side>();
    void DropSide(string id){
        if(sides.TryGetValue(id,out var side)){sides.Remove(id);side.Link.Stop("");}
    }
    void Watch(Profile p){
        string id=p.CachePath();
        if(sides.ContainsKey(id)){DropSide(id);return;}
        if(id==profile.CachePath())return;
        var side=new Side{Name=p.Label!=""?p.Label:p.Host,Message=Tr("Connecting to the server")};
        sides.Add(id,side);
        var local=new History(p);
        side.Link=new Feed(Dispatcher,r=>{
            Calculate(r,side.Last);
            side.Message="";
            try{local.Append(r);local.MergeMinutes(r);local.RecordTables(r);}catch{side.Message=Tr("Cannot save history. Check disk space.");}
            r.Remove("minutes");side.Last=r;
            if(IsVisible&&page==0)ShowPage(false);
        },msg=>{side.Message=string.IsNullOrEmpty(msg)?Tr("Offline"):msg;side.Last=null;
            if(IsVisible&&page==0)ShowPage(false);}){Hidden=()=>Unseen};
        side.Link.Start(p);
    }
    UIElement Fleet(){
        var panel=Stack();
        if(archive!=null)return panel;
        foreach(var s in sides.Values){
            var r=s.Last;
            var title=s.Name+"   "+s.Message;
            panel.Children.Add(Card(Pair(WrapText(title,15,Ink,true),T(r==null?"—":
                "CPU  "+Percent(r.N("cpu"))+"       RAM  "+Percent(r.N("ramPct"))+"       "+Tr("Disk space")+"  "+Percent(r.N("diskPct"))+"       PostgreSQL  "+Size(r.N("dbSize")),14,Teal,true))));
        }
        return panel;
    }
    Row inspect;
    UIElement Moment(){
        var p=Stack();var r=inspect;if(r==null)return p;
        p.Children.Add(Card(Stack(Pair(T(Tr("At this time")+"   "+Stamp(r).ToLocalTime().ToString("dd.MM HH:mm:ss"),16,Ink,true),
            Btn("×",()=>{inspect=null;ShowPage(false);})),WrapText("CPU  "+Percent(r.N("cpu"))+"      RAM  "+Percent(r.N("ramPct"))+"      "+Tr("Disk space")+"  "+Size(r.N("diskUsed"))+
            "      ↓ "+BytesRate(r.N("rxRate"))+"      ↑ "+BytesRate(r.N("txRate"))+"      HTTP 5xx  "+Num(r.N("error"))+"      API ≥ 1 "+Tr("s")+"  "+Num(r.N("apiSlow"))+"      "+Tr("Peak, ms")+"  "+Num(r.N("apiPeak"))+"      PostgreSQL  "+Size(r.N("dbSize"))+"      "+Tr("Lock waits")+"  "+Num(r.N("waiting")),15))));
        return p;
    }
    bool hideOverviewLogins;
    string openOverviewLogin;
    // Keep the whole row clickable without painting a separate box around each timestamp.
    static void QuietAction(Button b){
        b.Background=Brushes.Transparent;
        b.Margin=new Thickness(0);
        b.Padding=new Thickness(5,0,5,0);
        b.MouseEnter+=(s,e)=>{b.Opacity=1;b.Background=Paint("#EAF0F5");};
        b.MouseLeave+=(s,e)=>b.Background=Brushes.Transparent;
    }
    Button EventTime(DateTime time,string label=null,string color=null,bool first=false,bool last=false){
        var local=time.ToLocalTime();
        string stamp=local.ToString("dd.MM HH:mm:ss");
        var button=Btn(stamp,()=>{
            var samples=archive??older.Concat(history);
            var match=samples.OrderBy(x=>Math.Abs((Stamp(x)-time).TotalSeconds)).FirstOrDefault();
            if(match!=null&&Math.Abs((Stamp(match)-time).TotalSeconds)<65){
                if(label!=null&&label.StartsWith(Tr("Disk space")+"  ",StringComparison.Ordinal))selectedChange=Stamp(match);
                inspect=match;ShowPage(true);
            }
            else Note(Tr("No data to display"));
        },stretch:true);
        QuietAction(button);
        var date=T(local.ToString("dd.MM"),13,Muted);
        var clock=T(local.ToString("HH:mm:ss"),13,Ink,true);
        date.MinWidth=53;clock.MinWidth=76;
        System.Windows.Documents.Typography.SetNumeralAlignment(date,FontNumeralAlignment.Tabular);
        System.Windows.Documents.Typography.SetNumeralAlignment(clock,FontNumeralAlignment.Tabular);
        var content=new DockPanel();
        if(label!=null){
            var rail=new Grid{Width=12,Margin=new Thickness(0,0,12,0)};
            rail.RowDefinitions.Add(new RowDefinition());rail.RowDefinitions.Add(new RowDefinition());
            for(int i=0;i<2;i++){
                if(i==0?first:last)continue;
                var segment=new Border{Width=2,Background=Paint("#EAF0F5")};
                Grid.SetRow(segment,i);rail.Children.Add(segment);
            }
            var dot=new Ellipse{Width=8,Height=8,Fill=Paint(color),VerticalAlignment=VerticalAlignment.Center};
            Grid.SetRowSpan(dot,2);rail.Children.Add(dot);content.Children.Add(rail);
        }
        content.Children.Add(date);content.Children.Add(clock);
        if(label!=null){
            var text=WrapText(label,14,Ink);
            text.Margin=new Thickness(12,5,0,5);
            content.Children.Add(text);
        }
        button.Content=content;
        button.Height=double.NaN;button.MinHeight=32;
        System.Windows.Automation.AutomationProperties.SetName(button,label==null?stamp:stamp+"  "+label);
        return button;
    }
    void OverviewLogins(StackPanel box,DateTime begin,DateTime end){
        var entries=LoginEntries().Where(x=>x.utc>=begin&&x.utc<=end).OrderByDescending(x=>x.utc).ToList();
        if(entries.Count==0){openOverviewLogin=null;return;}
        var groups=entries.GroupBy(x=>x.key).ToArray();
        if(!groups.Any(g=>g.Key==openOverviewLogin&&g.Count()>1))openOverviewLogin=null;
        string host=demo?"atlas.example":profile.Host;
        string destination=demo||profile.Label==""?host:profile.Label+"  ·  "+host;
        string title=Tr("Recent SSH logins");
        var toggle=Btn(title,()=>{hideOverviewLogins=!hideOverviewLogins;ShowPage(false);});
        QuietAction(toggle);
        var badge=new Border{Child=T(entries.Count.ToString(),13,Teal,true),Background=Paint("#D9F4ED"),
            CornerRadius=new CornerRadius(6),Padding=new Thickness(8,2,8,2),Margin=new Thickness(10,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        toggle.Content=Line(T(title,15,Ink,true),badge,T(hideOverviewLogins?"▸":"▾",14,Muted,true));
        System.Windows.Automation.AutomationProperties.SetName(toggle,title+" · "+entries.Count);
        var header=new DockPanel();
        var users=Symbol("users",19);users.Margin=new Thickness(0,0,4,0);
        toggle.Margin=new Thickness(0,0,14,0);toggle.Height=32;
        header.Children.Add(users);header.Children.Add(toggle);
        header.Children.Add(WrapText(destination,13,Muted));
        header.Margin=new Thickness(0,0,0,hideOverviewLogins?0:4);
        box.Children.Add(header);
        if(hideOverviewLogins)return;
        Grid.SetIsSharedSizeScope(box,true);
        foreach(var group in groups){
            var latest=group.First();
            var cells=latest.cells;
            string device=string.IsNullOrWhiteSpace(cells[2])||cells[2]=="—"?Tr("Unidentified device"):cells[2];
            string purpose=Tr(latest.monitor?"Collecting server metrics":"Purpose not recorded by SSH");
            var identity=Stack(WrapText(device,14,Ink,true),WrapText(cells[1]+"@"+host,13,Muted));
            var address=Stack(WrapText(cells[3].Replace("\n"," · "),14,Ink,true),WrapText(cells[4],13,Muted));
            var reason=Stack(WrapText(cells[5],14,Ink,true),WrapText(purpose,13,Muted));
            var details=new Grid();
            foreach(double width in new[]{1.0,1.25,1.5})
                details.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(width,GridUnitType.Star)});
            foreach(var column in new[]{identity,address,reason}){
                column.Margin=new Thickness(0,0,12,0);
                Grid.SetColumn(column,details.Children.Count);details.Children.Add(column);
            }
            var row=Pair(details,EventTime(latest.utc));
            row.Margin=new Thickness(0,6,0,6);
            int count=group.Count();
            string id=group.Key;
            bool expanded=count>1&&openOverviewLogin==id;
            var line=new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto,SharedSizeGroup="SshCounts"});
            line.ColumnDefinitions.Add(new ColumnDefinition());
            if(count>1){
                var button=Btn((expanded?"▾ ":"▸ ")+"×"+count,()=>{
                    openOverviewLogin=expanded?null:id;ShowPage(false);
                },true,radius:6);
                button.Padding=new Thickness(10,0,10,0);
                button.MinWidth=76;button.Height=30;button.Margin=new Thickness(0,0,12,0);
                line.Children.Add(button);
            }else{
                var single=T("×1",13,Muted,true);
                single.Margin=new Thickness(0,0,12,0);single.MinWidth=76;single.TextAlignment=TextAlignment.Center;
                line.Children.Add(single);
            }
            Grid.SetColumn(row,1);line.Children.Add(row);box.Children.Add(line);
            if(!expanded)continue;
            var times=new WrapPanel{Margin=new Thickness(0,0,0,6)};
            foreach(var previous in group.Skip(1)){
                var time=EventTime(previous.utc);time.Margin=new Thickness(2);times.Children.Add(time);
            }
            box.Children.Add(times);
        }
    }
    int eventPage,operationPage;
    UIElement EventList(string title,string icon,List<(DateTime time,string label,string color)> entries,
                        int index,Action<int> setPage,string empty){
        const int size=5;
        int last=Math.Max(0,(entries.Count-1)/size);
        index=Math.Min(index,last);
        setPage(index);
        int offset=index*size;
        var heading=Heading(title,icon,15);
        var count=T(last==0?entries.Count.ToString():(offset+1)+"–"+Math.Min(offset+size,entries.Count)+" / "+entries.Count,13,Muted,true);
        count.Margin=new Thickness(8,0,8,0);
        var box=Stack();
        if(last>0){
            var prev=Btn("‹",()=>{setPage(index-1);ShowPage(false);});
            var next=Btn("›",()=>{setPage(index+1);ShowPage(false);});
            prev.IsEnabled=index>0;next.IsEnabled=index<last;
            QuietAction(prev);QuietAction(next);
            prev.Height=next.Height=30;
            prev.MinWidth=next.MinWidth=30;
            prev.FontSize=next.FontSize=18;
            System.Windows.Automation.AutomationProperties.SetName(prev,Tr("Previous page"));
            System.Windows.Automation.AutomationProperties.SetName(next,Tr("Next page"));
            var pager=new Border{Child=Line(prev,count,next),Background=Paint("#EAF0F5"),CornerRadius=new CornerRadius(7)};
            box.Children.Add(Pair(heading,pager));
        }else box.Children.Add(Pair(heading,count));
        if(entries.Count==0)box.Children.Add(WrapText(empty,13,Muted));
        int stop=Math.Min(offset+size,entries.Count);
        for(int i=offset;i<stop;i++){
            var item=entries[i];
            box.Children.Add(EventTime(item.time,item.label,item.color,i==offset,i==stop-1));
        }
        return Card(box);
    }
    Row timelineSource;
    int timelineLanguage;
    List<(DateTime time,string label,string color)> timelineEvents;
    static List<(DateTime time,string label,string color)> TimelineEvents(IEnumerable<Row> rows,DateTime begin,DateTime end){
        var events=new List<(DateTime time,string label,string color)>();
        Row prev=null;string lastId=null;
        foreach(var r in rows){
            var time=Stamp(r);
            if(time<begin||time>end)continue;
            var warning=Findings(r,null).FirstOrDefault();
            if(warning!=null&&lastId!=warning.Id)events.Add((time,warning.Title,warning.Cost>=25?Red:Amber));
            lastId=warning?.Id;
            if(prev!=null&&r.N("up")<prev.N("up"))events.Add((time,Tr("Restart"),Blue));
            if(prev!=null&&!History.Break(prev,r)){
                double change=r.N("diskUsed")-prev.N("diskUsed");
                if(Math.Abs(change)>=512*1024){
                    var biggest=diskCategories.Select(c=>(c.Label,delta:r.N(c.Key)-prev.N(c.Key)))
                        .Where(c=>c.delta*change>0).OrderByDescending(c=>Math.Abs(c.delta)).FirstOrDefault();
                    var text=Tr("Disk space")+"  "+SignedSize(change);
                    if(biggest.Label!=null)text+="  ·  "+Tr(biggest.Label)+"  "+SignedSize(biggest.delta);
                    events.Add((time,text,change>0?Amber:Teal));
                }
            }
            prev=r;
        }
        events.Reverse();
        return events;
    }
    UIElement Timeline(){
        var end=Stamp(d);var begin=end.AddHours(-24);
        var box=Stack();
        OverviewLogins(box,begin,end);
        var recent=new Border();
        var snapshot=d;
        int language=Loc.Index;
        void Present(List<(DateTime time,string label,string color)> events){
            timelineSource=snapshot;timelineLanguage=language;timelineEvents=events;
            recent.Child=EventList(Tr("Events"),"Server",events,eventPage,n=>eventPage=n,Tr("No recorded events in this period."));
        }
        // The event list always covers 24 hours. A range change only affects disk operations.
        if(timelineSource==snapshot&&timelineLanguage==language)Present(timelineEvents);
        else if(chartBatch!=null){
            var rows=(archive??history).ToArray();
            List<(DateTime time,string label,string color)> events=null;
            chartBatch.Prepare.Add(()=>events=TimelineEvents(rows,begin,end));
            chartBatch.Finish.Add(()=>Present(events));
        }else Present(TimelineEvents(archive??history,begin,end));
        var start=archiveDay??(period==Profile.AllTime?DateTimeOffset.FromUnixTimeSeconds(0).UtcDateTime:end.AddMinutes(-period));
        var operations=new List<(DateTime time,string label,string color)>();
        if(cache!=null)foreach(var e in cache.Operations(start,end))
            operations.Add((e.Time.ToUniversalTime(),Tr(operationLabels[e.Kind]),Teal));
        var disk=EventList(Tr("Disk operations history"),"Disk space",operations,operationPage,n=>operationPage=n,Tr("No recorded operations in this period."));
        var cards=Columns(2,recent,disk);
        cards.SizeChanged+=(s,e)=>{int n=e.NewSize.Width<870?1:2;if(cards.Columns!=n)cards.Columns=n;};
        var result=Stack();
        if(box.Children.Count>0)result.Children.Add(Card(box));
        result.Children.Add(cards);
        return result;
    }
    int heat;
    DateTime refreshHeat;
    bool readingHeat;
    Dictionary<DateTime,double[]> buckets=new Dictionary<DateTime,double[]>();
    async void StartHeat(){
        if(cache==null||demo||readingHeat||DateTime.UtcNow<refreshHeat)return;
        readingHeat=true;var owner=cache;
        try{
            var result=await Task.Run(()=>owner.Hourly());
            if(cache==owner){buckets=result;refreshHeat=DateTime.UtcNow.AddMinutes(10);}
        }catch{Note(Tr("Cannot read history."));refreshHeat=DateTime.UtcNow.AddMinutes(5);}
        finally{readingHeat=false;}
        if(IsVisible&&page==8&&cache==owner)ShowPage(false);
    }
    UIElement Heat(){
        StartHeat();
        var selectors=Line();
        var labels=new[]{"CPU","RAM",Tr("Web requests"),Tr("Network")};
        for(int i=0;i<labels.Length;i++){int j=i;selectors.Children.Add(Btn(labels[i],()=>{heat=j;ShowPage(false);},i==heat));}
        var box=Stack(Pair(Heading(Tr("By hour"),"Server"),selectors));
        var today=DateTime.Today;
        var values=buckets.Where(x=>x.Key>=today.AddDays(-6)).Select(x=>x.Value[heat]).Where(x=>!double.IsNaN(x)).ToArray();
        double max=heat<2?100:Math.Max(.01,values.DefaultIfEmpty(0).Max());
        double intensity=heat<2?Math.Max(10,values.DefaultIfEmpty(0).Max()):max;
        string Format(double x)=>heat<2?Percent(x):heat==2?Rate(x):BytesRate(x);
        int unit=heat==3?Math.Min(4,(int)Math.Floor(Math.Log(Math.Max(1,max),1024))):0;
        string units=heat<2?"%":(heat==2?"":Tr(new[]{"B","KiB","MiB","GiB","TiB"}[unit]))+Tr("/s");
        string Cell(double n){
            if(heat<2)return (n>0&&n<.5?"<1":Num(n))+"%";
            double scaled=n/Math.Pow(1024,unit);
            return scaled>0&&scaled<.1?"<0.1":scaled>=1000?Num(scaled/1000,"k","0.#"):Num(scaled,"",scaled<10?"0.#":"0");
        }
        for(int day=-7;day<=0;day++){
            var line=new Grid();var date=today.AddDays(day);
            line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(62)});
            line.ColumnDefinitions.Add(new ColumnDefinition());
            var dateLabel=T(day==-7?units:date.ToString("dd.MM"),12,day==0?Teal:Muted,day==0);
            line.Children.Add(dateLabel);
            var hours=Columns(24);hours.Margin=new Thickness(0,0,0,day==0?10:0);
            Grid.SetColumn(hours,1);line.Children.Add(hours);
            for(int h=0;h<24;h++){
                if(day==-7){
                    var hour=T(h.ToString("00"),12,Muted);
                    hour.TextAlignment=TextAlignment.Center;hour.Height=22;
                    hours.Children.Add(hour);continue;
                }
                var at=date.AddHours(h);
                double n=buckets.TryGetValue(at,out var b)?b[heat]:double.NaN;
                bool missing=double.IsNaN(n);
                var cell=new Grid{Height=29,Margin=new Thickness(1.2),ToolTip=at.ToString("dd.MM HH:mm")+"  ·  "+Format(n)};
                cell.Children.Add(new Border{CornerRadius=new CornerRadius(5),Background=Paint(missing?Muted:Teal),
                    Opacity=missing?.09:.10+.36*Math.Sqrt(Math.Max(0,Math.Min(1,n/intensity)))});
                if(!missing){
                    var value=T(Cell(n),12,Ink,true);
                    System.Windows.Documents.Typography.SetNumeralAlignment(value,FontNumeralAlignment.Tabular);
                    cell.Children.Add(new Viewbox{Child=value,StretchDirection=StretchDirection.DownOnly,Margin=new Thickness(1,0,1,0)});
                }
                hours.Children.Add(cell);
            }
            box.Children.Add(line);
        }
        double Avg(int from,int to)=>buckets.Where(x=>x.Key>=today.AddDays(from)&&x.Key<today.AddDays(to))
            .Select(x=>x.Value[heat]).Where(x=>!double.IsNaN(x)).DefaultIfEmpty(double.NaN).Average();
        box.Children.Add(WrapText(Tr("Today / yesterday")+"   "+Format(Avg(0,1))+"  /  "+Format(Avg(-1,0))+
            "        "+Tr("Last 7 days / previous 7")+"   "+Format(Avg(-6,1))+"  /  "+Format(Avg(-13,-6)),14));
        return Card(box);
    }
    UIElement IndexPanel(){
        return Table(Tr("Indexes without scans"),Tr("Review only. Statistics reset")+"  "+ShortDate(N("statsSince")),
            new[]{"Table","Index","Total"},new double[]{3,4,1},d.Rows("unused").Select(r=>new[]{r.S("relation"),r.S("name"),Size(r.N("bytes"))}));
    }
    UIElement Listeners(){
        var ports=d.S("fwPorts");
        var panel=Stack(Heading(Tr("Listening outside localhost"),"Security"),WrapText(string.IsNullOrWhiteSpace(ports)?"—":ports));
        if(!demo&&!string.IsNullOrWhiteSpace(ports)){
            var file=System.IO.Path.Combine(profile.CachePath(),"ports.txt");
            string[] Split(string text)=>text.Split('·').Select(x=>x.Trim().Split(' ')[0]).Where(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"^[0-9]+/(tcp|udp)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)).Distinct().ToArray();
            var now=Split(ports);
            try{
                if(File.Exists(file)){
                    var extra=now.Except(File.ReadAllLines(file)).ToArray();
                    panel.Children.Add(T(Tr("New listeners")+"   "+(extra.Length==0?"0":string.Join(", ",extra)),14,extra.Length==0?Teal:Amber));
                }
                if(now.Length>0)panel.Children.Add(Btn(Tr("Remember these ports"),()=>{
                    try{Directory.CreateDirectory(profile.CachePath());File.WriteAllLines(file,now);ShowPage(false);}
                    catch{Note(Tr("Cannot save history. Check disk space."));}
                }));
            }catch{panel.Children.Add(T("—"));}
        }
        return Card(panel);
    }
    double mapZoom=1;
    Vector mapOffset;
    static readonly Lazy<List<(string Code,Geometry Shape)>> worldLand=new Lazy<List<(string,Geometry)>>(WorldOutline);
    static List<(string,Geometry)> WorldOutline(){
        var result=new List<(string,Geometry)>();
        try{
            using var stream=typeof(MonitorWindow).Assembly.GetManifestResourceStream("world.geojson");
            using var reader=new StreamReader(stream);
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            var world=(Row)json.DeserializeObject(reader.ReadToEnd());
            foreach(var feature in world.Rows("features")){
                var props=(Row)feature["properties"];
                var code=props.S("ISO_A2_EH");
                if(code.Length!=2)code=props.S("ADM0_A3")=="CYN"?"CY":props.S("ADM0_A3")=="SOL"?"SO":null;
                var geo=(Row)feature["geometry"];
                var coords=(object[])geo["coordinates"];
                var land=new StreamGeometry{FillRule=FillRule.EvenOdd};
                using(var g=land.Open()){
                    void PolygonRings(object[] polygon){
                        foreach(object[] ring in polygon){
                            bool first=true;
                            foreach(object[] xy in ring){
                                var pt=new Point(540+3*Convert.ToDouble(xy[0]),270-3*Convert.ToDouble(xy[1]));
                                if(first)g.BeginFigure(pt,true,true);
                                else g.LineTo(pt,true,false);
                                first=false;
                            }
                        }
                    }
                    if(geo.S("type")=="Polygon")PolygonRings(coords);
                    else if(geo.S("type")=="MultiPolygon")foreach(object[] polygon in coords)PolygonRings(polygon);
                }
                land.Freeze();result.Add((code,land));
            }
        }catch(Exception){return new List<(string,Geometry)>();}
        return result;
    }
    UIElement Geography(){
        var sources=d.ContainsKey("fwSources")?d.Rows("fwSources").ToArray():null;
        bool limited=N("fwLimit")==1;
        var rows=d.Rows("logins").Concat(sources??Array.Empty<Row>()).ToArray();
        var totals=(sources??Array.Empty<Row>()).GroupBy(r=>r.S("country")).ToDictionary(g=>g.Key,g=>g.Sum(r=>r.N("packets")));
        void Open(string code)=>OpenCountryBlocks(code,sources,limited);
        var map=new Canvas{Width=1080,Height=540};
        var viewport=new Canvas{Width=1080,Height=540,ClipToBounds=true,Background=Brushes.Transparent};
        viewport.Children.Add(map);
        var scale=T("",13,Ink,true);scale.TextAlignment=TextAlignment.Center;scale.Width=66;
        var boundaries=new List<System.Windows.Shapes.Path>();
        var markers=new ScaleTransform();
        Button back=null,plus=null,reset=null;
        back=Btn("−",()=>Zoom(1/1.5,new Point(540,270)));
        plus=Btn("+",()=>Zoom(1.5,new Point(540,270)));
        reset=Btn("1×",()=>{mapZoom=1;mapOffset=new Vector();Position();UpdateScale();});
        foreach(var entry in new[]{(back,"Map.out"),(plus,"Map.in"),(reset,"Map.reset")}){
            entry.Item1.ToolTip=Tr(entry.Item2);
            System.Windows.Automation.AutomationProperties.SetName(entry.Item1,Tr(entry.Item2));
            entry.Item1.FontSize=17;entry.Item1.MinWidth=38;
        }
        var box=Stack(Pair(Heading(Tr("Network exits"),"Security"),Line(back,scale,plus,reset)));
        var help=WrapText(Tr("Map.help"));help.Margin=new Thickness(0,2,0,9);box.Children.Add(help);
        for(int x=90;x<1080;x+=90)map.Children.Add(new Line{X1=x,X2=x,Y2=540,Stroke=Paint(Muted),Opacity=.12});
        for(int y=90;y<540;y+=90)map.Children.Add(new Line{Y1=y,Y2=y,X2=1080,Stroke=Paint(Muted),Opacity=y==270?.27:.12});
        foreach(var part in worldLand.Value){
            var code=part.Code;
            var shape=new System.Windows.Shapes.Path{Data=part.Shape,Fill=Paint(Muted),Opacity=.41,
                Stroke=Paint(Bg),StrokeLineJoin=PenLineJoin.Round,Tag=code};
            if(code!=null){
                shape.Cursor=System.Windows.Input.Cursors.Hand;
                shape.ToolTip=Country(code)+"   ·   "+(sources==null?Tr("No sample"):Tr("Packets")+"  "+Num(totals.TryGetValue(code,out var n)?n:0));
                shape.MouseEnter+=(s,e)=>{shape.Fill=Paint(Teal);shape.Opacity=.7;};
                shape.MouseLeave+=(s,e)=>{shape.Fill=Paint(Muted);shape.Opacity=.41;};
            }
            boundaries.Add(shape);map.Children.Add(shape);
        }
        void Position(){
            mapOffset.X=Math.Min(0,Math.Max((1-mapZoom)*1080,mapOffset.X));
            mapOffset.Y=Math.Min(0,Math.Max((1-mapZoom)*540,mapOffset.Y));
            map.RenderTransform=new MatrixTransform(mapZoom,0,0,mapZoom,mapOffset.X,mapOffset.Y);
            viewport.Cursor=mapZoom>1?System.Windows.Input.Cursors.SizeAll:System.Windows.Input.Cursors.Arrow;
        }
        void Zoom(double factor,Point focus){
            double old=mapZoom;
            mapZoom=Math.Min(16,Math.Max(1,old*factor));
            mapOffset=new Vector(focus.X-(focus.X-mapOffset.X)*mapZoom/old,focus.Y-(focus.Y-mapOffset.Y)*mapZoom/old);
            Position();UpdateScale();
        }
        void UpdateScale(){
            scale.Text=Num(mapZoom,"×","0.#");
            back.IsEnabled=reset.IsEnabled=mapZoom>1;plus.IsEnabled=mapZoom<16;
            markers.ScaleX=markers.ScaleY=1/mapZoom;
            foreach(var shape in boundaries)shape.StrokeThickness=1/mapZoom;
        }
        viewport.PreviewMouseWheel+=(s,e)=>{
            if(e.Delta<0&&mapZoom<=1)return;
            Zoom(e.Delta>0?1.3:1/1.3,e.GetPosition(viewport));e.Handled=true;
        };
        Point down=new Point();Vector original=new Vector();string picked=null;bool dragging=false;
        viewport.MouseLeftButtonDown+=(s,e)=>{
            down=e.GetPosition(viewport);original=mapOffset;dragging=false;
            picked=(e.OriginalSource as FrameworkElement)?.Tag as string;
            viewport.CaptureMouse();e.Handled=true;
        };
        viewport.MouseMove+=(s,e)=>{
            if(!viewport.IsMouseCaptured)return;
            var delta=e.GetPosition(viewport)-down;
            if(!dragging&&delta.Length<5)return;
            dragging=true;mapOffset=original+delta;Position();
        };
        viewport.MouseLeftButtonUp+=(s,e)=>{
            if(!viewport.IsMouseCaptured)return;
            viewport.ReleaseMouseCapture();e.Handled=true;
            if(!dragging&&picked!=null&&(e.GetPosition(viewport)-down).Length<5)Open(picked);
        };
        var groups=rows.Where(x=>(x.ContainsKey("packets")||!CloudExit(x))&&Math.Abs(x.N("lat"))<=90&&Math.Abs(x.N("lon"))<=180)
            .GroupBy(x=>new{x=x.N("lon"),y=x.N("lat"),fw=x.ContainsKey("packets")})
            .Select(r=>new{r.Key,n=r.Sum(x=>r.Key.fw?x.N("packets"):1),code=r.First().S("country")})
            .OrderBy(r=>r.Key.fw).ThenByDescending(r=>r.n).Take(400).Reverse();
        foreach(var r in groups){
            double w=r.Key.fw?Math.Min(19,7+Math.Log(1+r.n)*1.6):17;
            var color=Paint(r.Key.fw?Amber:Teal);
            void Dot(double size,bool halo){
                var dot=new Ellipse{Width=size,Height=size,Fill=color,Opacity=halo?.17:.96,IsHitTestVisible=!halo&&r.code.Length==2,Tag=r.code,RenderTransformOrigin=new Point(.5,.5),RenderTransform=markers,Cursor=System.Windows.Input.Cursors.Hand};
                if(!halo){
                    dot.Stroke=Paint(Bg);dot.StrokeThickness=1.5;
                    dot.ToolTip=(r.Key.fw?"UFW":"SSH")+"  ·  "+Country(r.code)+"  ·  "+Num(r.n);
                }
                Canvas.SetLeft(dot,540+3*r.Key.x-size/2);Canvas.SetTop(dot,270-3*r.Key.y-size/2);
                map.Children.Add(dot);
            }
            Dot(w*1.85,true);Dot(w,false);
        }
        var ranking=Stack();ranking.Width=260;ranking.Margin=new Thickness(20,0,0,0);
        ranking.VerticalAlignment=VerticalAlignment.Center;
        void Leaders(bool fw){
            string color=fw?Amber:Teal;
            string Place(Row r){
                if(!fw)return CloudExit(r)?r.S("network"):ExitLabel(r);
                if(r.S("country")!="")return Country(r.S("country"));
                if(r.S("region")!="")return r.S("region");
                return r.S("network")!=""?r.S("network"):"—";
            }
            var countries=rows.Where(r=>r.ContainsKey("packets")==fw)
                .GroupBy(Place).Select(g=>new{g.Key,Code=g.First().S("country"),n=g.Sum(x=>fw?x.N("packets"):1)})
                .OrderByDescending(g=>g.n).Take(6).ToArray();
            var title=T(fw?"●  UFW":"●  SSH",14,color,true);
            title.Margin=new Thickness(0,fw?16:0,0,5);
            ranking.Children.Add(title);
            if(!fw&&rows.Any(x=>!x.ContainsKey("packets")&&CloudExit(x)))
                ranking.Children.Add(WrapText(Tr("Relay address only. SSH does not report device location."),12,Muted));
            if(countries.Length==0)ranking.Children.Add(T("—",13,Muted));
            foreach(var item in countries){
                var name=T(item.Key,13,Ink);
                name.ToolTip=name.Text;
                var bar=new Border{Background=Paint(color),Height=3,CornerRadius=new CornerRadius(2),
                    RenderTransform=new ScaleTransform(item.n/Math.Max(1,countries[0].n),1)};
                var row=Stack(Pair(name,T(Num(item.n),13,color,true)),bar);
                row.Margin=new Thickness(0,2,0,4);
                if(fw){
                    var link=Btn("",()=>Open(item.Code),stretch:true);
                    link.Height=double.NaN;link.Padding=new Thickness(6,2,6,2);link.Content=row;
                    link.ToolTip=item.Key+"  ·  "+Num(item.n);
                    System.Windows.Automation.AutomationProperties.SetName(link,"UFW · "+item.Key);
                    ranking.Children.Add(link);
                }else ranking.Children.Add(row);
            }
        }
        Leaders(false);Leaders(true);
        Position();UpdateScale();
        var view=new Viewbox{Child=viewport,MaxHeight=500,Stretch=Stretch.Uniform};
        var frame=new Border{Child=view,Background=Paint(Bg),CornerRadius=new CornerRadius(10),Padding=new Thickness(8)};
        box.Children.Add(Pair(frame,ranking));
        var source=T("Natural Earth   ·   IP Geolocation by DB-IP (db-ip.com)",12,Muted);
        source.Margin=new Thickness(0,8,0,0);box.Children.Add(source);
        return Card(box);
    }
    UIElement Reliability(){
        double age=UnixNow-N("copyAt"),left=N("certUntil")-UnixNow;
        return Stack(Columns(3,Metric(Tr("Server history"),ShortDate(N("minuteAt")),N("minuteAt")>0?"1 "+Tr("min")+" · 30 "+Tr("d")+"   PostgreSQL "+(N("minutePg")==1?"✓":"—"):Tr("Automatic setup"),UnixNow-N("minuteAt")>420?Amber:Ink),
            Metric("TLS · Let’s Encrypt",Num(Math.Floor(left/86400)," "+Tr("d")),ShortDate(N("certUntil")),left<14*86400?Amber:Ink),
            Metric("APT",V("updates"),Tr("Security")+"  "+V("securityUpdates")+(N("reboot")==1?"   ·   "+Tr("Restart"):""),N("securityUpdates")>0?Amber:Ink)),
            Columns(2,Facts("pgBackRest",Tr("Backups"),V("copies"),Tr("Last backup"),ShortDate(N("copyAt")),Tr("Database"),B("copySize"),Tr("Age"),Duration(age)),
            Facts(Tr("Recovery"),"pgBackRest",N("repoStatus")==0&&N("copies")>0?"✓":N("repoStatus")>0?"!":"—","WAL",N("archiveBad")==0?"✓":N("archiveBad")==1?"!":"—",Tr("Restore"),Tr("Not verified"),"API · /health/deep",V("healthMs"," "+Tr("ms")))),
            Listeners(),Heat(),Geography(),
            Table("API · Nginx",Tr("Current interval")+"   ·   /api/   ·   "+Tr("Mean, ms")+"  "+V("apiAvg","","0.#")+"   ·   ≥ 1 "+Tr("s")+"   "+V("apiSlow"),
            new[]{"HTTP","Requests","5xx","≥ 1 "+Tr("s"),"Peak, ms"},new double[]{2,1,1,1,1},
            d.Rows("methods").Select(r=>new[]{r.S("method"),r.S("n"),r.S("errors"),r.N("timed")==r.N("n")?r.S("slow"):"—",Num(r.N("peak"))})));
    }
}
