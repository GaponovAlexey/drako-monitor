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
    public string Count="—",Status="Нет отчёта провайдера";
    public string[] Details=new string[0];
    public void Reset(){Count="—";Status="Нет отчёта провайдера";Details=new string[0];}
    public async System.Threading.Tasks.Task Read(string address,string token){
        if(!IPAddress.TryParse(address,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)
            throw new FormatException("Введите IPv4 сервера.");
        if(string.IsNullOrWhiteSpace(token)||token.Any(char.IsWhiteSpace))throw new FormatException("Укажите временный токен чтения OVHcloud.");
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
                if(!response.IsSuccessStatusCode)throw new InvalidOperationException("OVHcloud не вернул события. Проверьте регион, срок токена и право чтения событий VAC.");
                var result=new JavaScriptSerializer().Deserialize<Row>(await response.Content.ReadAsStringAsync());
                if(result==null||!result.ContainsKey("events")||!(result["events"] is System.Collections.IList items))
                    throw new InvalidOperationException("Формат ответа OVHcloud не распознан.");
                var rows=result.Rows("events").ToArray();
                if(rows.Length!=items.Count)throw new InvalidOperationException("Ответ OVHcloud неполный.");
                var entries=new List<string>();
                foreach(var row in rows){
                    if(row.S("subnet")!=ip.ToString() && row.S("subnet")!=ip+"/32")throw new InvalidOperationException("Ответ содержит другую подсеть. Уточните адрес сервера.");
                    if(!DateTimeOffset.TryParse(row.S("startedAt"),out var at))throw new InvalidOperationException("Не удалось прочитать дату события.");
                    if(at>=since && at<=DateTimeOffset.UtcNow)
                        entries.Add(at.LocalDateTime.ToString("dd.MM HH:mm")+"   ·   "+(row.S("endedAt")==""?"продолжается":"завершено"));
                }
                bool partial=rows.Length>=100 || response.Headers.Any(x=>x.Key.IndexOf("cursor",StringComparison.OrdinalIgnoreCase)>=0&&x.Value.Any(v=>!string.IsNullOrWhiteSpace(v)));
                Count=(partial?"≥ ":"")+entries.Count;
                Status=(partial?"Часть":"24 ч")+" · "+DateTime.Now.ToString("HH:mm")+" · "+ip;
                Details=entries.Take(6).ToArray();
            }
        }
    }
}
partial class MonitorWindow {
    readonly Defense defense=new Defense();
    void Provider(){
        var dialog=new Window{Owner=this,Title="События защиты OVHcloud Canada",Width=520,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Paint(Bg),FontFamily=FontFamily,ResizeMode=ResizeMode.NoResize};
        Typography(dialog);
        var ip=Entry(new TextBox{Text=IPAddress.TryParse(profile.Host,out _)?profile.Host:"",Margin=new Thickness(0,5,0,14)});
        var token=Entry(new PasswordBox{Margin=new Thickness(0,5,0,14)});
        var status=T("Сверьте IPv4 с выбранным сервером. Нужен временный токен OVHcloud с правом чтения событий VAC. Он отправляется только в OVHcloud Canada и не сохраняется.",13,Muted);
        status.TextWrapping=TextWrapping.Wrap;status.Margin=new Thickness(0,0,0,12);
        Button load=null;
        load=Btn("Получить за 24 ч",async()=>{
            load.IsEnabled=false;
            try{
                var request=defense.Read(ip.Text.Trim(),token.Password.Trim());token.Clear();
                await request;
                load.IsEnabled=true;ShowPage(false);if(dialog.IsVisible)dialog.Close();
            }catch(Exception ex){
                status.Text=ex is FormatException||ex is InvalidOperationException?ex.Message:"Не удалось получить данные. Проверьте соединение и токен.";
                load.IsEnabled=true;
            }
        },false,true);
        dialog.Closing+=(s,e)=>{if(!load.IsEnabled )e.Cancel=true;};
        var close=Btn("Отмена",()=>dialog.Close());
        dialog.Content=Card(Stack(Heading("Защита от DDoS","Безопасность"),T("Публичный IPv4 сервера",13,Muted),ip,T("Токен чтения OVHcloud",13,Muted),token,status,Pair(close,load)));
        dialog.ShowDialog();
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
        string scope=partial?"Последние 5 000 записей":"По журналу за 24 ч";
        var details=Stack(Heading("Защита от DDoS  ·  OVHcloud Canada"),
            WrapText("Отдельный отчёт провайдера. Считаются обнаруженные события, начавшиеся за 24 часа до запроса.",12,Muted));
        foreach(var s in defense.Details)details.Children.Add(T(s,13));
        var recent=d.Rows("logins").Select(r=>new[]{
            DateTimeOffset.FromUnixTimeSeconds((long)r.N("at")).LocalDateTime.ToString("dd.MM.yyyy  HH:mm:ss"),
            r.S("user"),r.S("address"),r.S("method")=="publickey"?"SSH-ключ":r.S("method")});
        return Stack(
            Columns(4,Metric("Успешные входы",prefix+V("accepted"),scope,Teal),
                Metric("Отказы SSH",prefix+V("failed"),scope,Amber),
                Metric("Всплески сайта",double.IsNaN(peak)?"—":bursts.ToString(),"Пик за период  "+Rate(peak),Blue),
                Metric("События DDoS",defense.Count,defense.Status,Violet)),
            Card(Pair(details,Btn("Запросить отчёт",Provider,true))),
            Card(Stack(Heading("Что считается всплеском"),
                WrapText("Период от 100 запросов в секунду по замерам Nginx. Всплеск сам по себе не доказывает атаку.",13,Muted))),
            Table("Последние входы по SSH",double.IsNaN(N("accepted"))?"Нет доступных записей. Проверьте доступ к системному журналу на сервере.":archive!=null||!d.ContainsKey("time")?"Имена и адреса в кэше не хранятся.":"До 25 входов, включая монитор. Время на этом ПК. Обновление раз в 30 секунд.",
            new[]{"Время","Пользователь","Адрес подключения","Способ"},new double[]{2.2,1.8,3,1.5},recent));
    }
}
