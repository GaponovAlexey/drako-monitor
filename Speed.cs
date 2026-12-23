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
    int speedSeconds=15;
    string adapter="",speedStatus="";
    long received,sent;
    double down=double.NaN,up=double.NaN;
    double peakIn,peakOut,averageIn,averageOut;
    string measuredRoute="";
    long pingIdle=-1,pingIn=-1,pingOut=-1;
    void ClearSpeed(){
        averageIn=averageOut=down=up=double.NaN;measuredRoute="";peakIn=peakOut=0;pingIdle=pingIn=pingOut=-1;
    }
    static async Task<long> PingTime(CancellationToken token,Task traffic=null){
        try{
            if(traffic!=null){
                await Task.Delay(300,token).ConfigureAwait(false);
                if(traffic.IsCompleted)return -1;
            }
            using(var probe=new Ping()){
                var reply=await probe.SendPingAsync(System.Net.IPAddress.Parse("1.1.1.1"),1000).ConfigureAwait(false);
                return reply.Status==IPStatus.Success?reply.RoundtripTime:-1;
            }
        }catch(Exception){return -1;}
    }
    CancellationTokenSource measuring;
    void MeasureTraffic(){
        try{
            var nic=Vpn.ExitAdapter();
            if(nic==null){measuring?.Cancel();return;}
            double elapsed=interval.Elapsed.TotalSeconds;
            if(nic.Id!=adapter){
                adapter=nic.Id;rates.Clear();elapsed=0;measuring?.Cancel();
                if(measuring!=null){ClearSpeed();speedStatus="";}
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
        if(measuredRoute!=""){
            result.Children.Add(WrapText(measuredRoute+"  ·  "+Tr("Speed.steady"),12,Muted));
            result.Children.Add(WrapText(Tr("Speed.whole")+"   ↓ "+LinkRate(averageIn)+"     ↑ "+LinkRate(averageOut),12,Muted));
        }
        if(peakIn>0||peakOut>0){
            result.Children.Add(WrapText(Tr("Peak")+"  ·  3 "+Tr("s")+"   ↓ "+LinkRate(peakIn>0?peakIn:double.NaN)+"     ↑ "+LinkRate(peakOut>0?peakOut:double.NaN),12));
        }
        string Ms(long ms)=>ms<0?"—":ms+" "+Tr("ms");
        var latency=T("Ping   "+Ms(pingIdle)+"      ↓ "+Ms(pingIn)+"      ↑ "+Ms(pingOut),13,Muted,true);
        latency.ToolTip="ICMP  ·  1.1.1.1";latency.Margin=new System.Windows.Thickness(0,5,0,8);
        result.Children.Add(latency);
        if(measuring!=null)result.Children.Add(Btn(Tr("Cancel"),()=>measuring?.Cancel()));
        else{
            var actions=new WrapPanel();
            actions.Children.Add(Btn(Tr("Speed test"),()=>RunSpeed(false),true));
            actions.Children.Add(Btn(Tr("Stress test"),()=>RunSpeed(true)));
            actions.IsEnabled=vpn!=null&&!vpn.Busy&&vpn.Pending==""&&!vpn.Recovery;
            result.Children.Add(actions);
        }
        result.Children.Add(WrapText("Cloudflare  ·  ↓ "+speedSeconds+" "+Tr("s")+"  ↑ "+speedSeconds+" "+Tr("s")+"   "+speedStatus,12));
        var chart=rates.Count==0?Card(T(Tr("No data to display"))):Plot(Tr("Network")+"  ·  IPv4  ·  5 min","rx",Tr("Download"),Teal,LinkRate,"tx",Tr("Upload"),Violet,samples:rates);
        speedPanel.Children.Add(Columns(2,chart,Card(result)));
    }
    sealed class SpeedPayload:HttpContent {
        readonly byte[] data;
        readonly Action<int> count;
        readonly CancellationToken token;
        public SpeedPayload(byte[] data,Action<int> count,CancellationToken token){
            this.data=data;this.count=count;this.token=token;
            Headers.ContentType=new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }
        protected override bool TryComputeLength(out long length){length=data.Length;return true;}
        protected override async Task SerializeToStreamAsync(System.IO.Stream stream,System.Net.TransportContext context){
            for(int offset=0;offset<data.Length;offset+=65536){
                int n=Math.Min(65536,data.Length-offset);
                await stream.WriteAsync(data,offset,n,token).ConfigureAwait(false);
                count(n);
            }
        }
    }
    async void RunSpeed(bool stress){
        if(measuring!=null)return;
        MeasureTraffic();
        var route=Vpn.ExitAdapter();
        if(route==null)return;
        var startAdapter=route.Id;
        bool warp=vpn.Warp;
        int streams=stress?12:8;
        using(var cts=new CancellationTokenSource(TimeSpan.FromSeconds(100)))
        using(var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,MaxConnectionsPerServer=streams})){
            speedSeconds=stress?30:15;
            measuring=cts;ClearSpeed();measuredRoute=route.Name+(warp?" · WARP":"");speedStatus="Ping…";RenderSpeed();
            var token=cts.Token;
            try{
                pingIdle=await PingTime(token);token.ThrowIfCancellationRequested();
                async Task<double> Measure(bool upload){
                    int seconds=speedSeconds;
                    const double warmup=2;
                    const int size=8000000;
                    var payload=upload?new byte[4000000]:null;
                    using var phase=CancellationTokenSource.CreateLinkedTokenSource(token);
                    var stop=phase.Token;
                    long count=0,confirmed=0,steady=0;
                    var watch=Stopwatch.StartNew();
                    phase.CancelAfter(TimeSpan.FromSeconds(seconds));
                    void Add(int bytes){
                        double sec=watch.Elapsed.TotalSeconds;
                        if(sec>=seconds||stop.IsCancellationRequested)return;
                        Interlocked.Add(ref count,bytes);
                        if(sec>=warmup)Interlocked.Add(ref steady,bytes);
                    }
                    async Task StreamData(){
                        var buffer=new byte[65536];
                        try{
                            while(!stop.IsCancellationRequested){
                                using var request=new HttpRequestMessage(upload?HttpMethod.Post:HttpMethod.Get,
                                    "https://speed.cloudflare.com/"+(upload?"__up":"__down?bytes="+size+"&id="+Guid.NewGuid().ToString("N")));
                                request.Headers.ExpectContinue=false;
                                if(upload)request.Content=new SpeedPayload(payload,Add,stop);
                                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,stop).ConfigureAwait(false);
                                response.EnsureSuccessStatusCode();
                                using var body=await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                                using var registration=stop.Register(body.Dispose);
                                int n,total=0;
                                while((n=await body.ReadAsync(buffer,0,buffer.Length,stop).ConfigureAwait(false))>0){
                                    if((total+=n)>size)throw new HttpRequestException();
                                    if(!upload)Add(n);
                                }
                                if(!upload&&total!=size)throw new HttpRequestException();
                                Interlocked.Increment(ref confirmed);
                            }
                        }catch(Exception)when(stop.IsCancellationRequested){}
                        catch{phase.Cancel();throw;}
                    }
                    var active=Task.WhenAll(Enumerable.Range(0,streams).Select(_=>Task.Run(StreamData)));
                    var loaded=PingTime(token,active);
                    double last=0;
                    var samples=new Queue<(double seconds,long bytes)>();
                    samples.Enqueue((0,0));
                    while(!active.IsCompleted){
                        await Task.WhenAny(active,Task.Delay(500));
                        double elapsed=Math.Min(seconds,watch.Elapsed.TotalSeconds);
                        long bytes=Interlocked.Read(ref count);
                        if(elapsed-last>=0.35){
                            // Windowed peak: short application buffer flushes are not link capacity.
                            samples.Enqueue((elapsed,bytes));
                            while(samples.Count>1&&samples.ElementAt(1).seconds<=elapsed-3)samples.Dequeue();
                            var origin=samples.Peek();
                            double span=elapsed-origin.seconds;
                            double rate=span>=3?(bytes-origin.bytes)*0.000008/span:0;
                            double mean=bytes*0.000008/elapsed;
                            double live=elapsed<warmup+0.5?mean:Interlocked.Read(ref steady)*0.000008/(elapsed-warmup);
                            if(upload){up=live;averageOut=mean;peakOut=Math.Max(rate,peakOut);}
                            else{down=live;averageIn=mean;peakIn=Math.Max(rate,peakIn);}
                            if(vpn.Warp!=warp)cts.Cancel();
                            last=elapsed;
                            speedStatus=Tr(upload?"Upload":"Download")+"  "+Math.Ceiling(seconds-elapsed)+" "+Tr("s");
                            MeasureTraffic();
                        }
                    }
                    await active;
                    token.ThrowIfCancellationRequested();
                    if(Vpn.ExitAdapter()?.Id!=startAdapter)throw new OperationCanceledException();
                    if(count<=0||upload&&confirmed==0)throw new HttpRequestException(Tr("No data to display"));
                    if(upload)pingOut=await loaded;else pingIn=await loaded;
                    double average=count*0.000008/seconds;
                    if(upload)averageOut=average;else averageIn=average;
                    return steady*0.000008/(seconds-warmup);
                }
                down=await Measure(false);up=await Measure(true);
                speedStatus="✓  "+DateTime.Now.ToString("HH:mm:ss");
            }catch(Exception)when(cts.IsCancellationRequested){ClearSpeed();speedStatus=Tr("Stopped");}
            catch(OperationCanceledException){ClearSpeed();speedStatus=Tr("Stopped");}
            catch(Exception e){ClearSpeed();speedStatus=Tr("Error")+" · "+e.GetBaseException().Message;}
            finally{measuring=null;RenderSpeed();}
        }
    }
}
