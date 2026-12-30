using static Loc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows;
using System.Windows.Controls;
using System.Web.Script.Serialization;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;

sealed class Defense {
    public string Count="—",Status=Tr("No provider report");
    public string[] Details=new string[0];
    public void Reset(){Count="—";Status=Tr("No provider report");Details=new string[0];}
    public async System.Threading.Tasks.Task Read(string address,string token){
        if(!IPAddress.TryParse(address,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)
            throw new FormatException(Tr("Enter the server IPv4 address."));
        if(string.IsNullOrWhiteSpace(token)||token.Any(char.IsWhiteSpace))throw new FormatException(Tr("Enter a temporary OVHcloud read token."));
        var now=DateTimeOffset.UtcNow;
        var since=now.AddDays(-1);
        var url="https://api.ca.ovhcloud.com/v2/networkDefense/vac/event?after="+Uri.EscapeDataString(since.ToString("yyyy-MM-ddTHH:mm:ssZ"))+"&subnets="+ip+"%2F32";
        using(var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})){
            http.Timeout=TimeSpan.FromSeconds(12);
            http.MaxResponseContentBufferSize=1048576;
            http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",token);
            http.DefaultRequestHeaders.Add("X-Pagination-Size","100");
            http.DefaultRequestHeaders.Add("X-Schemas-Version","2026-06");
            using(var response=await http.GetAsync(url)){
                if(!response.IsSuccessStatusCode)throw new InvalidOperationException(Tr("No events returned. Check the region, token expiry and VAC read access."));
                var result=new JavaScriptSerializer().Deserialize<Row>(await response.Content.ReadAsStringAsync());
                if(result==null||!result.ContainsKey("events")||!(result["events"] is System.Collections.IList items))
                    throw new InvalidOperationException(Tr("Unexpected OVHcloud response format."));
                var rows=result.Rows("events").ToArray();
                if(rows.Length!=items.Count)throw new InvalidOperationException(Tr("Incomplete OVHcloud response."));
                var entries=new List<string>();
                foreach(var row in rows){
                    if(row.S("subnet")!=ip.ToString() && row.S("subnet")!=ip+"/32")throw new InvalidOperationException(Tr("Different subnet returned. Check the server address."));
                    if(!DateTimeOffset.TryParse(row.S("startedAt"),out var at))throw new InvalidOperationException(Tr("Cannot read the event date."));
                    if(at>=since && at<=DateTimeOffset.UtcNow)
                        entries.Add(at.LocalDateTime.ToString("dd.MM HH:mm")+"   ·   "+(row.S("endedAt")==""?Tr("ongoing"):Tr("ended")));
                }
                bool partial=rows.Length>=100 || response.Headers.Any(x=>x.Key.IndexOf("cursor",StringComparison.OrdinalIgnoreCase)>=0&&x.Value.Any(v=>!string.IsNullOrWhiteSpace(v)));
                Count=(partial?"≥ ":"")+entries.Count;
                Status=(partial?Tr("Partial"):Tr("24 h"))+" · "+DateTime.Now.ToString("HH:mm")+" · "+ip;
                Details=entries.Take(6).ToArray();
            }
        }
    }
}
partial class MonitorWindow {
    readonly Defense defense=new Defense();
    void Provider(){
        if(demo){Note(Tr("Demo data"));return;}
        var dialog=new Window{Owner=this,Title=Tr("OVHcloud Canada protection events"),Width=520,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Paint(Bg),FontFamily=FontFamily,ResizeMode=ResizeMode.NoResize};
        Typography(dialog);
        var ip=Entry(new TextBox{Text=IPAddress.TryParse(profile.Host,out _)?profile.Host:"",Margin=new Thickness(0,5,0,14)});
        var token=Entry(new PasswordBox{Margin=new Thickness(0,5,0,14)});
        var status=T(Tr("Verify the server IPv4 address. The temporary VAC read token is sent only to OVHcloud Canada and is never saved."),13,Muted);
        status.TextWrapping=TextWrapping.Wrap;status.Margin=new Thickness(0,0,0,12);
        Button load=null;
        load=Btn(Tr("Fetch last 24 h"),async()=>{
            load.IsEnabled=false;
            try{
                var request=defense.Read(ip.Text.Trim(),token.Password.Trim());token.Clear();
                await request;
                load.IsEnabled=true;ShowPage(false);if(dialog.IsVisible)dialog.Close();
            }catch(Exception ex){
                status.Text=ex is FormatException||ex is InvalidOperationException?ex.Message:Tr("Cannot load data. Check the connection and token.");
                load.IsEnabled=true;
            }
        },false,true);
        dialog.Closing+=(s,e)=>{if(!load.IsEnabled )e.Cancel=true;};
        var close=Btn(Tr("Cancel"),()=>dialog.Close());
        dialog.Content=Card(Stack(Pair(Heading(Tr("DDoS protection"),Tr("Security")),WindowControls(dialog,51)),T(Tr("Public server IPv4"),13,Muted),ip,T(Tr("OVHcloud read token"),13,Muted),token,status,Pair(close,load)));
        dialog.ShowDialog();
    }
    // Optional, manually supplied notes stay on this PC. They never grant trust.
    static Dictionary<string,string> LoginNotes(Profile p){
        var notes=new Dictionary<string,string>(StringComparer.Ordinal);
        if(demo||Profile.FirstRun)return notes;
        try{
            string file=System.IO.Path.Combine(p.CachePath(),"login-labels.tsv");
            if(System.IO.File.Exists(file)&&new System.IO.FileInfo(file).Length<=65536)
                foreach(string line in System.IO.File.ReadLines(file)){
                    string[] pair=line.Split('\t');
                    if(pair.Length==2&&pair[1].Length>0&&pair[1].Length<=80&&!pair[1].Any(char.IsControl))
                        notes[pair[0]]=pair[1];
                }
        }catch(System.IO.IOException){}catch(UnauthorizedAccessException){}
        return notes;
    }
    string openLogin;
    readonly Dictionary<string[],Action> loginActions=new Dictionary<string[],Action>();
    static bool CloudExit(Row r)=>r.S("network").Contains("Cloudflare");
    static string ExitLabel(Row r,string fallback=""){
        if(CloudExit(r))return Tr("Device city unknown");
        var region=r.S("region");
        if(region=="")region=fallback;
        if(region=="")region=r.S("country");
        return region==""?"—":"≈ "+region;
    }

    IEnumerable<(string key,DateTime utc,bool monitor,string[] cells)> LoginEntries(){
        var notes=LoginNotes(profile);
        var logins=d.Rows("logins").ToArray();
        foreach(var r in logins){
            var time=r.N("at");
            if(!(time>=0&&time<=253402214400L))continue;
            var at=DateTimeOffset.FromUnixTimeSeconds((long)time);
            string ip=r.S("address"),user=r.S("user"),device="—",region=r.S("region");
            bool monitor=r.N("current")==1||(!demo&&cache!=null&&cache.FromHere(r));
            if(r.N("current")==1)device=Tr("This PC · Monitor");
            else if(demo)device=r.S("device");
            else if(monitor)device=Tr("PC · Monitor");
            else if(r.S("device")!="")device=r.S("device");
            else if(notes.TryGetValue(r.S("at")+" "+user+" "+ip,out var label)&&
                logins.Count(l=>l.N("at")==time&&l.S("user")==user&&l.S("address")==ip)==1)device=label;
            if(region==""&&notes.TryGetValue(ip,out var place))region=place;
            var identity=r.S("group");
            var key=identity==""?Guid.NewGuid().ToString():string.Join("|",user,ip,r.S("method"),identity,monitor?"monitor":"other");
            yield return (key,at.UtcDateTime,monitor,new[]{at.LocalDateTime.ToString("dd.MM.yyyy  HH:mm:ss"),user,device,r.S("network")==""?ip:ip+"\n"+r.S("network"),ExitLabel(r,region),
                r.S("method")=="publickey"?Tr("SSH key"):r.S("method")});
        }
    }
    IEnumerable<string[]> LoginRows(){
        loginActions.Clear();
        var entries=LoginEntries().OrderByDescending(x=>x.utc).ToList();
        if(!entries.Any(x=>x.key==openLogin))openLogin=null;
        foreach(var group in entries.GroupBy(x=>x.key)){
            var rows=group.Select(x=>x.cells).ToArray();
            var first=rows[0];
            if(rows.Length>1){
                var id=group.Key;
                bool expanded=openLogin==id;
                first[0]=(expanded?"▾  ":"▸  ")+"×"+rows.Length+"   "+first[0];
                loginActions[first]=()=>{openLogin=expanded?null:id;ShowPage(false);};
            }
            yield return first;
            if(openLogin==group.Key)foreach(var row in rows.Skip(1)){
                row[0]="       "+row[0];yield return row;
            }
        }
    }
    bool showBlocks;
    sealed class BlockView {
        public int Page,Sort=4;
        public bool Descending=true;
        public string Country,Port;
    }
    BlockView blocks=new BlockView();
    Grid blockPicker;
    void CloseBlockPicker(){
        if(blockPicker==null)return;
        windowStage.Children.Remove(blockPicker);
        blockPicker=null;
        root.IsEnabled=true;
    }
    void ResetBlockView(){
        CloseBlockPicker();
        openOverviewLogin=null;hideOverviewLogins=false;openLogin=null;loginActions.Clear();showBlocks=false;blocks=new BlockView();mapZoom=1;mapOffset=new Vector();
    }
    static string Target(Row r)=>(r.S("port")==""?"":r.S("port")+"/")+r.S("proto");
    static string IpOrder(Row r){
        if(!IPAddress.TryParse(r.S("address"),out var ip))return "";
        var bytes=ip.GetAddressBytes();
        return (bytes.Length==4?"4":"6")+BitConverter.ToString(bytes);
    }
    void PickBlockFilter(string title,string all,string selected,IEnumerable<Row> rows,Func<Row,string> key,Func<string,string> name,Action<string> apply){
        var options=rows.GroupBy(key).Select(g=>new{Key=g.Key,Name=name(g.Key),Packets=g.Sum(r=>r.N("packets"))})
            .OrderByDescending(g=>g.Packets).ThenBy(g=>g.Name).ToArray();
        if(blockPicker!=null)return;
        var overlay=new Grid{Background=Paint("#66112338")};
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(overlay,true);
        Panel.SetZIndex(overlay,15);
        overlay.MouseLeftButtonDown+=(s,e)=>{if(e.OriginalSource==overlay)CloseBlockPicker();};
        var search=Entry(new TextBox{MaxLength=80,Margin=new Thickness(0,8,0,8)});
        System.Windows.Automation.AutomationProperties.SetName(search,Tr("Search"));
        var list=Stack();
        var scroll=Scroller();scroll.Height=Math.Min(Math.Min(340,Math.Max(120,ActualHeight-270)),Math.Max(48,options.Length*42));scroll.Content=list;
        void Choose(string value){
            CloseBlockPicker();apply(value);blocks.Page=0;ShowPage(false);
        }
        Button Choice(string id,string text,double count){
            var b=Btn("",()=>Choose(id),selected==id,stretch:true);
            b.Margin=new Thickness(0,2,0,2);
            b.Content=Pair(T(text,13,selected==id?Teal:Ink,true),T(Count(count),13,Teal,true));
            System.Windows.Automation.AutomationProperties.SetName(b,text);
            return b;
        }
        void Draw(int offset=0){
            list.Children.Clear();
            string q=search.Text.Trim();
            var matches=options.Where(o=>o.Name.IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0).ToArray();
            const int size=40;
            if(offset>0)list.Children.Add(Btn(Tr("Previous page"),()=>Draw(offset-size)));
            foreach(var item in matches.Skip(offset).Take(size))
                list.Children.Add(Choice(item.Key,item.Name,item.Packets));
            if(offset+size<matches.Length)list.Children.Add(Btn(Tr("Next page"),()=>Draw(offset+size)));
            if(list.Children.Count==0)list.Children.Add(T(Tr("No data to display"),13,Muted));
            scroll.ScrollToTop();
        }
        var close=Btn(Tr("Close"),CloseBlockPicker);
        var box=Card(Stack(Pair(Heading(title,"blocked"),close),Pair(T(Tr("Search"),13,Muted),T(Tr("Packets"),13,Muted)),
            search,Choice(null,all,options.Sum(o=>o.Packets)),scroll));
        box.Width=420;box.Margin=new Thickness(16);
        box.Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=20,ShadowDepth=4,Opacity=.35};
        box.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape){CloseBlockPicker();e.Handled=true;}};
        search.TextChanged+=(s,e)=>Draw();
        box.VerticalAlignment=VerticalAlignment.Center;
        overlay.Children.Add(box);
        Draw();
        blockPicker=overlay;
        windowStage.Children.Add(overlay);
        root.IsEnabled=false;
        search.Focus();
    }
    static string Country(string code){
        if(code.Length!=2)return "—";
        try{return new System.Globalization.RegionInfo(code).DisplayName+" · "+code;}
        catch(ArgumentException){return code;}
    }
    UIElement BlockList(BlockView state,Row[] all,Action redraw,bool pinned=false){
        const int perPage=12;

        bool ByCountry(Row r)=>state.Country==null||r.S("country")==state.Country;
        bool ByPort(Row r)=>state.Port==null||Target(r)==state.Port;
        var subset=all.Where(r=>ByCountry(r)&&ByPort(r));
        object Order(Row r){
            switch(state.Sort){
                case 0:return IpOrder(r);
                case 1:return Country(r.S("country"));
                case 2:return r.N("port");
                case 3:return r.N("attempts");
                case 5:return r.N("at");
                default:return r.N("packets");
            }
        }
        var valid=subset.OrderBy(r=>state.Sort==3&&r.S("proto")!="TCP"||state.Sort==2&&r.S("port")==""||state.Sort==1&&r.S("country")=="");
        var sources=(state.Descending?valid.ThenByDescending(Order):valid.ThenBy(Order))
            .ThenByDescending(r=>r.N("packets")).ThenByDescending(r=>r.N("at")).ThenBy(Target).ToArray();
        void Sort(int column){
            state.Descending=column==state.Sort?!state.Descending:column>=3;
            state.Sort=column;state.Page=0;redraw();
        }
        string Region(Row r)=>r.S("country");
        var countries=Btn((state.Country==null?Tr("All countries"):Country(state.Country))+"   ▾",
            ()=>PickBlockFilter(Tr("Country"),Tr("All countries"),state.Country,all.Where(ByPort),Region,Country,v=>state.Country=v),state.Country!=null);
        var ports=Btn((state.Port??Tr("All ports"))+"   ▾",
            ()=>PickBlockFilter(Tr("Destination port"),Tr("All ports"),state.Port,all.Where(ByCountry),Target,v=>v,v=>state.Port=v),state.Port!=null);
        var reset=Btn(Tr("Clear filters"),()=>{state.Country=state.Port=null;state.Page=0;redraw();});
        reset.Visibility=state.Country!=null||state.Port!=null?Visibility.Visible:Visibility.Collapsed;
        string Top(Func<Row,string> key,Func<string,string> label){
            var g=sources.GroupBy(key).Select(x=>new{Id=x.Key,Total=x.Sum(r=>r.N("packets"))}).OrderByDescending(x=>x.Total).FirstOrDefault();
            return g==null?"—":label(g.Id)+"  "+Count(g.Total);
        }
        var filters=new WrapPanel{Margin=new Thickness(0,9,0,2)};
        if(!pinned){filters.Children.Add(countries);filters.Children.Add(ports);filters.Children.Add(reset);}
        var leaders=WrapText(Tr("Most packets")+"   ·   "+(pinned?"":Top(Region,Country)+"   ·   ")+Top(Target,x=>x),13,Teal,true);
        leaders.Margin=new Thickness(10,8,0,6);if(sources.Length>0)filters.Children.Add(leaders);
        int pages=Math.Max(1,(sources.Length+perPage-1)/perPage);
        state.Page=Math.Max(0,Math.Min(state.Page,pages-1));
        var prev=Btn("‹",()=>{state.Page--;redraw();});
        var next=Btn("›",()=>{state.Page++;redraw();});
        prev.IsEnabled=state.Page>0;next.IsEnabled=state.Page+1<pages;
        prev.Height=next.Height=32;prev.Width=next.Width=36;
        prev.FontSize=next.FontSize=20;
        System.Windows.Automation.AutomationProperties.SetName(prev,Tr("Previous page"));
        System.Windows.Automation.AutomationProperties.SetName(next,Tr("Next page"));
        prev.ToolTip=Tr("Previous page");next.ToolTip=Tr("Next page");
        var controls=Line(prev,T("   "+(state.Page+1)+" / "+pages+"   ",13,Ink,true),next);
        controls.Visibility=pages>1?Visibility.Visible:Visibility.Collapsed;
        int[] indices=pinned?new[]{0,2,3,4,5}:new[]{0,1,2,3,4,5};
        var rows=sources.Skip(state.Page*perPage).Take(perPage).Select(r=>{
            double at=r.N("at");
            string stamp=at>=0&&at<253402214400?DateTimeOffset.FromUnixTimeSeconds((long)at).LocalDateTime.ToString("dd.MM  HH:mm:ss"):"—";
            var fields=new[]{r.S("address")==""?"—":r.S("address"),Country(r.S("country")),
                Target(r),
                r.S("proto")=="TCP"?Count(r.N("attempts")):"—",Count(r.N("packets")),stamp};
            return indices.Select(i=>fields[i]).ToArray();
        });
        string help=Tr("Country estimates refer to the source IP. UDP has no connection count.");
        if(sources.Any(r=>r.N("dbip")==1))help+="  ·  IP Geolocation by DB-IP (db-ip.com)";
        var headers=new[]{"Source IP","Country","Destination port","TCP attempts","Packets","Last seen"};
        TextBlock inline=null;
        UIElement options=filters;
        if(pinned){
            inline=WrapText(help,12,Muted);
            inline.Height=48;inline.LineHeight=20;
            inline.TextTrimming=TextTrimming.CharacterEllipsis;
            options=Stack(inline,filters);
        }
        return Table(Tr("Blocked sources")+"  ·  "+sources.Select(r=>r.S("address")).Where(a=>a!="").Distinct().Count()+" IP",
            pinned?"":help,indices.Select(i=>headers[i]).ToArray(),
            pinned?new double[]{2.65,1.55,1.5,1.25,1.65}:new double[]{2.25,2,1.55,1.5,1.1,1.65},
            rows,controls,options,i=>Sort(indices[i]),Array.IndexOf(indices,state.Sort),state.Descending,inlineHelp:inline);
    }
    void OpenCountryBlocks(string code,Row[] sources,bool limited){
        if(blockPicker!=null||code==null)return;
        var overlay=new Grid{Background=Paint("#88112338")};
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(overlay,true);
        Panel.SetZIndex(overlay,15);
        overlay.MouseLeftButtonDown+=(s,e)=>{if(e.OriginalSource==overlay)CloseBlockPicker();};
        overlay.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape){e.Handled=true;CloseBlockPicker();}};
        var close=Btn(Tr("Close"),CloseBlockPicker);
        var dock=new DockPanel();
        var heading=Pair(Heading(Country(code)+"   ·   "+Tr("Blocked by UFW"),"blocked",17),close);
        DockPanel.SetDock(heading,Dock.Top);dock.Children.Add(heading);
        var scroll=Scroller();dock.Children.Add(scroll);
        var panel=Stack();scroll.Content=panel;
        if(sources==null)panel.Children.Add(WrapText(Tr("No records available. Check system journal permissions.")));
        else{
            var items=sources.Where(r=>r.S("country")==code).ToArray();
            string hint=Tr("Last 24 hours")+"   ·   "+(limited?Tr("Last 5,000 entries")+"   ·   ":"")+Tr("Logged packets only. Repeated TCP SYNs within 60 s count once.");
            panel.Children.Add(WrapText(hint));
            if(items.Length==0)panel.Children.Add(WrapText(Tr("Map.empty"),15,Ink,true));
            else{
                UIElement Total(string label,double n,string accent)=>Card(Stack(T(label,12,Muted),T(Num(n),19,accent,true)));
                panel.Children.Add(Columns(3,Total(Tr("Packets"),items.Sum(r=>r.N("packets")),Amber),
                    Total(Tr("TCP attempts"),items.Where(r=>r.S("proto")=="TCP").Sum(r=>r.N("attempts")),Teal),
                    Total(Tr("Map.ports"),items.Where(r=>r.S("port")!="").Select(r=>r.S("port")).Distinct().Count(),Ink)));
                var table=new Border();
                var state=new BlockView{Country=code};
                void Draw(){table.Child=BlockList(state,items,Draw,true);}
                Draw();panel.Children.Add(table);
            }
        }
        var frame=Card(dock);
        frame.MaxWidth=1180;frame.Margin=new Thickness(22,30,22,30);frame.VerticalAlignment=VerticalAlignment.Center;
        overlay.Children.Add(frame);blockPicker=overlay;
        windowStage.Children.Add(overlay);root.IsEnabled=false;close.Focus();
    }
    UIElement FirewallPanel(){
        string state=d.S("ufw");
        string color=state=="on"?Teal:state=="off"?Amber:Muted;
        var status=T(state=="on"?Tr("Running"):state=="off"?Tr("Stopped"):Tr("No sample"),14,color,true);
        var current=Stack(Pair(Heading(Tr("UFW firewall"),"Security"),status));
        if(!d.ContainsKey("fwAt")){
            current.Children.Add(WrapText(Tr(d.ContainsKey("fwPending")?"Collecting server metrics":"Connect to see details. Only numeric metrics are saved locally."),13));
            return Card(current);
        }
        void Ports(string title,string key){
            var value=d.ContainsKey(key)?d.S(key):Tr("No sample");
            var row=new Grid{Margin=new Thickness(0,6,0,2)};
            row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(225)});
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(WrapText(Tr(title),13,Muted));
            var list=new WrapPanel();
            foreach(var port in value.Split(new[]{"   ·   "},StringSplitOptions.None)){
                var item=T(port==""?Tr("None found"):port,13,Ink,true);
                item.Margin=new Thickness(0,0,16,2);
                item.ToolTip=item.Text;list.Children.Add(item);
            }
            Grid.SetColumn(list,1);row.Children.Add(list);current.Children.Add(row);
        }
        Ports("Allowed by UFW","fwRules");
        Ports("Listening outside localhost","fwPorts");
        var info=WrapText(Tr("A listening port may still be filtered. Docker can bypass UFW."),12);
        info.Margin=new Thickness(0,6,0,0);current.Children.Add(info);
        bool available=d.ContainsKey("fwSources");
        bool expanded=available&&showBlocks;
        var counts=Stack(Pair(Heading(Tr("Blocked by UFW"),"blocked"),T(Tr("Last 24 hours"),12,Muted)));
        if(d.ContainsKey("fwPackets")){
            var cells=new Grid{Margin=new Thickness(0,4,0,6)};
            void Value(string key,string label,string ink){
                var cell=Stack(T(V(key),19,ink,true),WrapText(Tr(label),12));
                Grid.SetColumn(cell,cells.ColumnDefinitions.Count);
                cells.ColumnDefinitions.Add(new ColumnDefinition());cells.Children.Add(cell);
            }
            Value("fwAttempts","TCP attempts",Amber);
            Value("fwUdp","UDP packets",Violet);
            Value("fwPackets","All packets",Ink);
            counts.Children.Add(cells);
            var help=Tr("Logged packets only. Repeated TCP SYNs within 60 s count once.");
            if(N("fwLimit")==1)help=Tr("Last 5,000 entries")+" · "+help;
            counts.Children.Add(WrapText(help,12));
        }else counts.Children.Add(WrapText(Tr("No records available. Check system journal permissions."),13));
        if(!available)return Columns(2,Card(current),Card(counts));
        string action=Tr(expanded?"Hide details":"Show details");
        var link=T(action+(expanded?"  ▴":"  ▾"),13,Teal,true);
        link.Margin=new Thickness(0,6,0,0);counts.Children.Add(link);
        var button=Btn("",()=>{showBlocks=!showBlocks;blocks.Page=0;ShowPage(false);},stretch:true,radius:13);
        button.Height=double.NaN;button.VerticalAlignment=VerticalAlignment.Stretch;
        button.Content=counts;button.Background=Paint(Surface);button.Margin=new Thickness(0);
        button.Padding=new Thickness(17,13,17,14);
        System.Windows.Automation.AutomationProperties.SetName(button,Tr("Blocked by UFW")+" · "+action);
        var card=Card(button);card.Padding=new Thickness(0);
        var cards=Columns(2,Card(current),card);
        return expanded?Stack(cards,BlockList(blocks,d.Rows("fwSources").ToArray(),()=>ShowPage(false))):(UIElement)cards;
    }
    UIElement Security(){
        var rows=(archive??history);
        int bursts=0;bool high=false;
        double peak=double.NaN;
        foreach(var r in rows){
            if(r.ContainsKey("gap"))high=false;
            var rate=r.N("rps");
            if(!double.IsNaN(rate))peak=double.IsNaN(peak)?rate:Math.Max(peak,rate);
            if(rate>=100&&!high)bursts++;
            high=rate>=100;
        }
        bool partial=N("limitedCount")==1;
        string prefix=partial?"≥ ":"";
        string scope=partial?Tr("Last 5,000 entries"):Tr("Last 24 hours");
        var details=Stack(Heading(Tr("DDoS protection  ·  OVHcloud")),
            WrapText(Tr("The provider report counts detected events that started in the last 24 hours."),12,Muted));
        foreach(var s in defense.Details)details.Children.Add(T(s,13));
        return Stack(
            Columns(4,Metric(Tr("Successful logins"),prefix+V("accepted"),scope,Teal),
                Metric(Tr("Failed SSH logins"),prefix+V("failed"),scope,Amber),
                Metric(Tr("Traffic spikes"),double.IsNaN(peak)?"—":bursts.ToString(),(Tr("Peak")+"  ")+Rate(peak),Blue),
                Metric(Tr("DDoS events"),defense.Count,defense.Status,Violet)),
            FirewallPanel(),
            Card(Pair(details,Btn(Tr("Get report"),Provider,true))),
            Card(Stack(Heading(Tr("What counts as a spike")),
                WrapText(Tr("At least 100 requests per second in Nginx samples. A spike alone does not prove an attack."),13,Muted))),
            Table(Tr("Recent SSH logins"),double.IsNaN(N("accepted"))?Tr("No records available. Check system journal permissions."):archive!=null||!d.ContainsKey("time")?Tr("Names and addresses are never cached."):Tr("GroupHint")+"   ·   "+Tr("Local time · Updated every 30 s. The region is the network exit. A dash means unknown.")+(d.Rows("logins").Any(r=>r.N("dbip")==1)?"  ·  IP Geolocation by DB-IP (db-ip.com)":""),
            new[]{"Time","User","Device","Address and network","Exit region","Method"},
            new double[]{2.45,1.35,1.85,2.05,2.25,1.08},LoginRows(),actions:loginActions));
    }
}
