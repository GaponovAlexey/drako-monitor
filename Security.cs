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
    IEnumerable<string[]> LoginRows(){
        var notes=LoginNotes(profile);
        var logins=d.Rows("logins").ToArray();
        foreach(var r in logins){
            var time=r.N("at");
            if(!(time>=0&&time<=253402214400L))continue;
            var at=DateTimeOffset.FromUnixTimeSeconds((long)time).LocalDateTime;
            string ip=r.S("address"),user=r.S("user"),device="—",region=r.S("region");
            if(r.N("current")==1)device=Tr("This PC · Monitor");
            else if(demo)device=r.S("device");
            else if(cache.FromHere(r))device=Tr("PC · Monitor");
            else if(r.S("device")!="")device=r.S("device");
            else if(notes.TryGetValue(r.S("at")+" "+user+" "+ip,out var label)&&
                logins.Count(l=>l.N("at")==time&&l.S("user")==user&&l.S("address")==ip)==1)device=label;
            if(region==""&&notes.TryGetValue(ip,out var place))region=place;
            yield return new[]{at.ToString("dd.MM.yyyy  HH:mm:ss"),user,device,r.S("network")==""?ip:ip+"\n"+r.S("network"),region==""?"—":region,
                r.S("method")=="publickey"?Tr("SSH key"):r.S("method")};
        }
    }
    UIElement FirewallPanel(){
        string state=d.S("ufw");
        string color=state=="on"?Teal:state=="off"?Amber:Muted;
        var status=T(state=="on"?Tr("Running"):state=="off"?Tr("Stopped"):Tr("No sample"),14,color,true);
        var current=Stack(Pair(Heading(Tr("UFW firewall"),"Security"),status));
        if(!d.ContainsKey("fwAt")){
            current.Children.Add(WrapText(Tr("Connect to see details. Only numeric metrics are saved locally."),13));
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
        return Columns(2,Card(current),Card(counts));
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
        var details=Stack(Heading(Tr("DDoS protection  ·  OVHcloud Canada")),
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
            Table(Tr("Recent SSH logins"),double.IsNaN(N("accepted"))?Tr("No records available. Check system journal permissions."):archive!=null||!d.ContainsKey("time")?Tr("Names and addresses are never cached."):Tr("Local time · Updated every 30 s. The region is the network exit. A dash means unknown.")+(d.Rows("logins").Any(r=>r.N("dbip")==1)?"  ·  IP Geolocation by DB-IP (db-ip.com)":""),
            new[]{Tr("Time"),Tr("User"),Tr("Device"),Tr("Address and network"),Tr("Exit region"),Tr("Method")},
            new double[]{2.25,1.0,1.85,2.05,2.25,1.08},LoginRows()));
    }
}
