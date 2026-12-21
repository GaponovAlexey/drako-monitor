using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using static Loc;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class Vpn {
    public static NetworkInterface ExitAdapter(){
        if(GetBestInterface(0x01010101,out var index)!=0)return null;
        return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>n.OperationalStatus==OperationalStatus.Up&&n.Supports(NetworkInterfaceComponent.IPv4)&&n.GetIPProperties().GetIPv4Properties().Index==index);
    }
}
partial class MonitorWindow {
    StackPanel speedPanel;
    readonly List<Row> rates=new List<Row>();
    readonly Stopwatch interval=new Stopwatch();
    string adapter="",speedStatus="";
    long received,sent;
    double down=double.NaN,up=double.NaN;
    CancellationTokenSource measuring;
    void MeasureTraffic(){
        try{
            var nic=Vpn.ExitAdapter();
            if(nic==null){measuring?.Cancel();return;}
            double elapsed=interval.Elapsed.TotalSeconds;
            if(nic.Id!=adapter){
                adapter=nic.Id;rates.Clear();elapsed=0;measuring?.Cancel();
                down=up=double.NaN;speedStatus="";
            }else if(elapsed<0.25)return;
            var stat=nic.GetIPv4Statistics();
            var rx=stat.BytesReceived;var tx=stat.BytesSent;
            var row=new Row{{"timestamp",DateTime.UtcNow}};
            if(elapsed>0&&elapsed<26&&rx>=received&&tx>=sent){
                row["rx"]=(rx-received)*0.000008/elapsed;row["tx"]=(tx-sent)*0.000008/elapsed;
            }else{row["gap"]=true;row["rx"]=row["tx"]=double.NaN;}
            rates.Add(row);rates.RemoveAll(r=>(DateTime)r["timestamp"]<DateTime.UtcNow.AddMinutes(-5));
            received=rx;sent=tx;interval.Restart();
            if(page==7&&IsVisible)RenderSpeed();
        }catch(NetworkInformationException){measuring?.Cancel();}
    }
    static string LinkRate(double value)=>double.IsNaN(value)?"—":value.ToString("N2")+" "+Tr("Mbps");
    void RenderSpeed(){
        if(speedPanel==null)return;
        speedPanel.Children.Clear();
        var result=Stack(Heading(Tr("Speed test"),"network",16));
        var metrics=Columns(2,Stack(T("↓ "+Tr("Download"),13,Muted),T(LinkRate(down),17,Teal,true)),
            Stack(T("↑ "+Tr("Upload"),13,Muted),T(LinkRate(up),17,Violet,true)));
        metrics.Margin=new System.Windows.Thickness(0,12,0,10);result.Children.Add(metrics);
        if(measuring!=null)result.Children.Add(Btn(Tr("Cancel"),()=>measuring?.Cancel()));
        else{
            var actions=new WrapPanel();
            actions.Children.Add(Btn(Tr("Speed test"),()=>RunSpeed(false),true));
            actions.Children.Add(Btn(Tr("Stress test"),()=>RunSpeed(true)));
            actions.IsEnabled=vpn!=null&&!vpn.Busy&&vpn.Pending==""&&!vpn.Recovery;
            result.Children.Add(actions);
        }
        result.Children.Add(WrapText("Cloudflare  ·  4×  ·  48 MB / 144 MB   "+speedStatus,12));
        var chart=rates.Count==0?Card(T(Tr("No data to display"))):Plot(Tr("Network")+"  ·  IPv4  ·  5 min","rx",Tr("Download"),Teal,LinkRate,"tx",Tr("Upload"),Violet,samples:rates);
        speedPanel.Children.Add(Columns(2,chart,Card(result)));
    }
    async void RunSpeed(bool stress){
        if(measuring!=null)return;
        MeasureTraffic();
        var startAdapter=adapter;
        using(var cts=new CancellationTokenSource(TimeSpan.FromSeconds(65)))
        using(var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,MaxConnectionsPerServer=4})){
            measuring=cts;down=up=double.NaN;
            var token=cts.Token;
            try{
                async Task<double> Measure(bool upload){
                    speedStatus=Tr(upload?"Upload":"Download")+"…";RenderSpeed();
                    const int streams=4;
                    int bytes=upload?4000000:8000000,rounds=stress?3:1;
                    var payload=upload?new byte[bytes]:null;
                    async Task Transfer(){
                        token.ThrowIfCancellationRequested();
                        using(var request=new HttpRequestMessage(upload?HttpMethod.Post:HttpMethod.Get,
                            "https://speed.cloudflare.com/"+(upload?"__up":"__down?bytes="+bytes+"&id="+Guid.NewGuid().ToString("N")))){
                            request.Headers.ExpectContinue=false;
                            if(upload)request.Content=new ByteArrayContent(payload);
                            using(var response=await client.SendAsync(request,token)){
                                response.EnsureSuccessStatusCode();
                                if(!upload&&(await response.Content.ReadAsByteArrayAsync()).Length!=bytes)throw new HttpRequestException();
                            }
                        }
                    }
                    var clock=Stopwatch.StartNew();
                    for(int i=0;i<rounds;i++){
                        if(Vpn.ExitAdapter()?.Id!=startAdapter)throw new OperationCanceledException();
                        var batch=new Task[streams];
                        for(int j=0;j<streams;j++)batch[j]=Transfer();
                        await Task.WhenAll(batch);
                        if(Vpn.ExitAdapter()?.Id!=startAdapter)throw new OperationCanceledException();
                        MeasureTraffic();token.ThrowIfCancellationRequested();
                    }
                    return (double)bytes*streams*rounds*0.000008/clock.Elapsed.TotalSeconds;
                }
                down=await Measure(false);up=await Measure(true);
                speedStatus="✓  "+DateTime.Now.ToString("HH:mm:ss");
            }catch(OperationCanceledException){speedStatus=Tr("Stopped");}
            catch(Exception e){speedStatus=Tr("Error")+" · "+e.GetBaseException().Message;}
            finally{measuring=null;RenderSpeed();}
        }
    }
}
