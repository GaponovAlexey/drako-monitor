using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    int opsSession,logHours=24,severity;
    bool opsBusy,showContainers,runningOnly;
    string opsError="",operation="",target="",logName="",logSearch="",containerSearch="";
    Row[] machines,journal;
    Process shell;
    string commandMarker,commandDraft="",shellStatus="";
    RichTextBox shellView,logView;
    readonly StringBuilder shellBuffer=new StringBuilder(),logBuffer=new StringBuilder();
    bool OpsReady=>!demo&&feed.Live&&!feed.Stopping&&!fresh;
    void ResetOperations(){
        opsSession++;opsBusy=false;showContainers=false;
        StopLogs();CloseShell();
        machines=null;journal=null;operation=target=logName=opsError=logSearch=containerSearch=commandDraft=shellStatus="";
        shellView=null;consoleInput=null;schemeButton=null;schemePopup=null;shellBuffer.Clear();
    }
    void RedrawOps(){
        if(page>=10&&IsVisible)ShowPage(false);
    }
    static Border Screen(UIElement content)=>new Border{Background=Paint(Bg),CornerRadius=new CornerRadius(10),
        Margin=new Thickness(0,12,0,10),Padding=new Thickness(14,12,12,12),Child=content};
    void CloseShell(){
        var old=shell;shell=null;commandMarker=null;
        if(old==null)return;
        Task.Run(()=>{
            try{old.StandardInput.Close();if(!old.WaitForExit(750))old.Kill();}catch(Exception){}
            finally{old.Dispose();}
        });
    }
    async Task ShellOutput(Process p,bool errors){
        var reader=errors?p.StandardError:p.StandardOutput;
        char[] chars=new char[4096];
        string tail="";
        try{
            while(shell==p){
                int n=await reader.ReadAsync(chars,0,chars.Length);
                if(n==0||shell!=p)break;
                string value=tail+new string(chars,0,n);tail="";
                if(!errors&&commandMarker!=null){
                    int pos=value.IndexOf('\u001e');
                    if(pos>=0){
                        int end=value.IndexOf('\u001f',pos);
                        if(end<0&&value.Length-pos<100){tail=value.Substring(pos);value=value.Substring(0,pos);}
                        else if(end>pos&&value.Substring(pos+1,end-pos-1).StartsWith(commandMarker,StringComparison.Ordinal)){
                            string code=value.Substring(pos+1+commandMarker.Length,end-pos-1-commandMarker.Length);
                            value=value.Substring(0,pos)+value.Substring(end+1);
                            commandMarker=null;shellStatus=Tr("Ops.exit")+" "+code;
                            AppendOutput(shellBuffer,shellView,value);RedrawOps();continue;
                        }
                    }
                }
                AppendOutput(shellBuffer,shellView,value);
            }
        }catch(IOException){}catch(ObjectDisposedException){}catch(InvalidOperationException){}
        if(!errors&&shell==p){
            if(tail!="")AppendOutput(shellBuffer,shellView,tail);
            CloseShell();shellStatus=Tr("Ops.closed");RedrawOps();
        }
    }
    async void RunShell(){
        string cmd=commandDraft.Trim();
        if(!OpsReady||commandMarker!=null||cmd.Length==0||cmd.IndexOfAny(new[]{'\r','\n','\0'})>=0)return;
        int session=opsSession;
        Process current=null;
        try{
            if(shell==null){
                var si=profile.Command();
                si.CreateNoWindow=true;si.RedirectStandardInput=si.RedirectStandardOutput=si.RedirectStandardError=true;
                si.StandardOutputEncoding=si.StandardErrorEncoding=new UTF8Encoding(false);
                shell=Process.Start(si);
                _=ShellOutput(shell,true);_=ShellOutput(shell,false);
            }
            var p=current=shell;
            if(p==null)return;
            commandMarker=Guid.NewGuid().ToString("N");
            // The command goes to the remote Bash via stdin, never to a Windows command line.
            var line="eval '"+cmd.Replace("'","'\\''")+"' </dev/null 2>&1; printf '\\036"+commandMarker+"%s\\037' \"$?\"\n";
            shellStatus=Tr("Ops.executing");commandDraft="";
            AppendOutput(shellBuffer,shellView,"\n$ "+cmd+"\n");RedrawOps();
            await Task.Run(()=>Feed.Write(p,line));
        }catch(Exception){
            if(session!=opsSession||current!=shell)return;
            CloseShell();shellStatus=Tr("Ops.closed");RedrawOps();
        }
    }
    void InteractiveShell(){
        if(!OpsReady)return;
        try{Process.Start(profile.Command(interactive:true));}
        catch(Exception){shellStatus=Tr("Ops.closed");RedrawOps();}
    }
    UIElement TerminalPanel(){
        bool busy=commandMarker!=null;
        var field=consoleInput=Entry(new TextBox{Text=commandDraft,MaxLength=8192,IsUndoEnabled=false,IsEnabled=OpsReady&&!busy,
            FontFamily=new FontFamily("Cascadia Mono, Consolas"),ToolTip=Tr("Ops.enter")});
        System.Windows.Automation.AutomationProperties.SetName(field,Tr("Ops.enter"));
        field.FontSize=consoleSize;field.PreviewMouseWheel+=ConsoleWheel;
        var run=Btn(Tr("Ops.run"),RunShell,true,true);
        run.IsEnabled=field.IsEnabled&&!string.IsNullOrWhiteSpace(commandDraft);
        field.TextChanged+=(s,e)=>{commandDraft=field.Text;run.IsEnabled=field.IsEnabled&&!string.IsNullOrWhiteSpace(commandDraft);};
        field.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;RunShell();}};
        var stop=Btn(Tr("Ops.end"),()=>{CloseShell();shellStatus=Tr("Ops.closed");RedrawOps();});
        stop.IsEnabled=shell!=null;
        var full=Btn(Tr("Ops.full"),InteractiveShell);full.IsEnabled=OpsReady;
        var clear=Btn(Tr("Ops.clear"),()=>{shellBuffer.Clear();WriteConsole(shellView,"",true);});
        var logs=Btn(Tr("Ops.logs"),()=>{showContainers=!showContainers;if(showContainers)ReadMachines();RedrawOps();},showContainers);
        var title=Heading("SSH   ·   "+(demo?"atlas.example":profile.Host),"Ops.shell",16);
        var actions=Line(SchemePicker(),logs,full,clear,stop);
        UIElement head=ActualWidth<1160?Stack(title,actions):Pair(title,actions);
        var panel=Stack(head);
        if(showContainers){
            var choices=new WrapPanel{Margin=new Thickness(0,10,0,0)};
            foreach(var item in (machines??new Row[0]).Where(r=>r.S("state")=="running"))
                choices.Children.Add(Btn(item.S("name"),()=>OpenLogs(item),item.S("name")==logName));
            if(choices.Children.Count==0)choices.Children.Add(T(opsBusy?"…":Tr("No data to display"),13,Muted));
            panel.Children.Add(choices);
        }
        if(logName!=""){
            panel.Children.Add(LogScreen());
            return Card(panel);
        }
        var tips=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        foreach(var cmd in new[]{"uptime","df -h","free -h","systemctl --failed","docker ps"}){
            var tip=Btn(cmd,()=>{field.Text=cmd;field.Focus();field.CaretIndex=cmd.Length;});
            tip.IsEnabled=!busy&&OpsReady;tips.Children.Add(tip);
        }
        shellView=ConsoleBox(shellBuffer.Length>0?shellBuffer.ToString():demo?"$ uptime\n 14:30:00 up 3 days,  4:22,  load average: 0.41, 0.32, 0.28\n\n$ df -h /\nFilesystem    Size   Used   Avail   Use%   Mounted on\n/dev/vda1     160G    52G    106G    33%   /":"",Math.Max(210,ActualHeight-490));
        UpdateConsole();
        panel.Children.Add(tips);
        panel.Children.Add(Screen(Stack(T(shellStatus==""?Tr("Ops.enter"):shellStatus,13,busy?Amber:Teal,true),shellView)));
        if(!busy&&shell!=null&&IsActive)field.Loaded+=(s,e)=>{if(IsActive&&page==10&&field.IsVisible)field.Focus();};
        panel.Children.Add(Pair(field,run));
        return Card(panel);
    }
    async Task<Row> OpsRequest(string command){
        if(!OpsReady||opsBusy)return null;
        int session=opsSession;
        opsBusy=true;opsError="";RedrawOps();
        Row result=null;
        try{result=await feed.Desktop(command);}
        catch(Exception){}
        if(session!=opsSession)return null;
        opsBusy=false;
        if(result==null||result.S("error")!=""){
            opsError=Tr(result.S("error")=="timeout"?"Ops.timeout":"Ops.denied");
            RedrawOps();return null;
        }
        return result;
    }
    async void ReadMachines(){
        if(demo||opsBusy)return;
        operation=target="";
        var answer=await OpsRequest("containers all");
        if(answer==null)return;
        machines=answer.Rows("items").OrderByDescending(x=>x.S("state")=="running").ThenBy(x=>x.S("name")).ToArray();
        if(answer.N("count")>machines.Length)opsError=Tr("Ops.limit");
        RedrawOps();
    }
    async void ReadJournal(int hours){
        if(opsBusy||demo)return;
        logHours=hours;journal=null;
        var answer=await OpsRequest("journal "+hours.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if(answer==null)return;
        journal=answer.Rows("items").Reverse().ToArray();RedrawOps();
    }
    string logNeedle="",pausedText,streamStatus="";
    int logLevel;
    long waitingLines;
    bool rolled;
    TextBlock logNotice;
    TextBox logField;
    static readonly Regex levelToken=new Regex(@"\b(?:(?<error>error|err|fatal|critical|crit|panic|emerg|alert|ошибка)|(?<warning>warn(?:ing)?|предупреждение)|info|debug|trace|notice)\b(?![=])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex levelFallback=new Regex(@"\b(?:(?<error>failed|denied|exception|failure)|timeout)\b",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    bool MatchLog(string line){
        if(line.Length==0||line.IndexOf(logNeedle.Trim(),StringComparison.OrdinalIgnoreCase)<0)return false;
        if(logLevel==0)return true;
        var m=levelToken.Match(line);
        if(!m.Success)m=levelFallback.Match(line);
        return m.Success&&(logLevel==1?m.Groups["error"].Success:m.Groups["warning"].Success||m.Value.Equals("timeout",StringComparison.OrdinalIgnoreCase));
    }
    Func<string,bool> LogFilter=>logLevel==0&&string.IsNullOrWhiteSpace(logNeedle)?null:(Func<string,bool>)MatchLog;
    void UpdateLogNotice(){
        if(logNotice==null)return;
        string msg=streamStatus;
        if(pausedText!=null)msg+="  "+Tr("Ops.pause")+"  ·  +"+Num(waitingLines);
        if(rolled)msg+="  ·  "+Tr("Ops.rolled");
        if(LogFilter!=null&&logView.Document.Blocks.FirstBlock is System.Windows.Documents.Paragraph para&&para.Inlines.Count==0)
            msg+="  "+Tr("Ops.noHits");
        logNotice.Text=msg.Trim();
        logNotice.ToolTip=logNotice.Text;
    }
    void RefreshLogText(){
        WriteConsole(logView,pausedText??logBuffer.ToString(),true,LogFilter);
        logView.ScrollToEnd();
        UpdateLogNotice();
    }
    void ReceiveLog(string chunk){
        if(pausedText!=null){
            waitingLines+=chunk.Count(c=>c=='\n');
            rolled|=AppendOutput(logBuffer,null,chunk);
        }else AppendOutput(logBuffer,logView,chunk,LogFilter);
        UpdateLogNotice();
    }
    void StopLogs(){
        feed?.Unfollow();logName="";logBuffer.Clear();logView=null;
        logField=null;logNotice=null;logNeedle=streamStatus="";logLevel=0;
        pausedText=null;waitingLines=0;rolled=false;
    }
    void OpenLogs(Row item){
        StopLogs();logName=item.S("name");showContainers=false;
        if(demo)logBuffer.Append("14:30:00  INFO  Listening on port 8080\n14:30:03  INFO  GET /health  200  12ms\n14:30:08  WARN  Worker queue near capacity\n14:30:11  ERROR  Worker request timed out");
        else if(OpsReady)feed.Follow(item.S("id"),line=>{
            if(line.S("ended")=="True"){
                streamStatus=Tr(line.S("failed")=="True"?"Ops.denied":"Ops.closed");
                UpdateLogNotice();feed.Unfollow();
            }else ReceiveLog(line.S("text"));
        });
        RedrawOps();
    }
    UIElement LogScreen(){
        var end=Btn(Tr("Ops.stopLogs"),()=>{StopLogs();RedrawOps();},true);
        logView=ConsoleBox(pausedText??logBuffer.ToString(),Math.Max(200,ActualHeight-502),LogFilter);
        UIElement controls=page==12?Line(SchemePicker(),end):end;
        UpdateConsole();
        logNotice=T("",12,Amber,true);
        var tools=new WrapPanel{VerticalAlignment=VerticalAlignment.Center};
        tools.Children.Add(T(Tr("Search")+"  ",13,Muted));
        logField=SearchField(logNeedle,v=>{logNeedle=v;RefreshLogText();});
        logField.Width=202;
        logField.KeyDown+=(s,e)=>{if(e.Key==Key.Escape){logField.Clear();e.Handled=true;}};
        tools.Children.Add(logField);
        var filters=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(10,0,0,0)};
        void DrawFilters(){
            filters.Children.Clear();
            foreach(int i in new[]{0,1,2}){
                var b=Btn(Tr(new[]{"All","Ops.errors","Ops.warnings"}[i]),()=>{
                    if(logLevel==i)return;
                    logLevel=i;DrawFilters();RefreshLogText();
                },logLevel==i);
                if(i==logLevel&&i!=0)b.Foreground=Paint(i==1?Red:Amber);
                filters.Children.Add(b);
            }
        }
        DrawFilters();tools.Children.Add(filters);
        Button pause=null;
        void LabelPause(){
            pause.Content=(pausedText==null?"Ⅱ   ":"▶   ")+Tr(pausedText==null?"Ops.pause":"Ops.resume");
            pause.Foreground=Paint(pausedText==null?Muted:Teal);
        }
        pause=Btn("",()=>{
            if(pausedText==null){
                pausedText=logBuffer.ToString();waitingLines=0;rolled=false;
                UpdateLogNotice();
            }else{
                pausedText=null;RefreshLogText();
            }
            LabelPause();
        });
        LabelPause();pause.MinWidth=140;
        var row=Pair(logNotice,pause);
        row.ColumnDefinitions[0].Width=new GridLength(1,GridUnitType.Star);
        var bar=new DockPanel();
        DockPanel.SetDock(tools,Dock.Left);bar.Children.Add(tools);bar.Children.Add(row);
        tools.MaxWidth=Math.Max(420,ActualWidth-310);
        bar.Margin=new Thickness(0,8,0,0);
        UpdateLogNotice();
        return Screen(Stack(Pair(Heading(logName+"   ·   "+Tr("Ops.tail"),"Docker",14),controls),bar,logView));
    }
    static TextBox SearchField(string value,Action<string> changed){
        var field=Entry(new TextBox{Text=value,Width=240,MaxLength=120,ToolTip=Tr("Search")});
        System.Windows.Automation.AutomationProperties.SetName(field,Tr("Search"));
        field.TextChanged+=(s,e)=>changed(field.Text);
        return field;
    }
    UIElement JournalPanel(){
        var output=Stack();
        var count=T("",13,Teal,true);
        void Render(){
            var entries=(journal??new Row[0]).Where(x=>(severity==0||(severity==1?x.N("level")<=3:x.N("level")==4))&&
                (x.S("source")+" "+x.S("text")).IndexOf(logSearch.Trim(),StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            count.Text=Num(entries.Length)+" / "+Num(journal?.Length??0);
            output.Children.Clear();
            foreach(var entry in entries){
                bool warning=entry.N("level")==4;
                string stamp=DateTimeOffset.FromUnixTimeSeconds((long)entry.N("at")).UtcDateTime.ToString("dd.MM.yyyy   HH:mm:ss");
                var title=Pair(T(entry.S("source"),14,Ink,true),T(stamp,12,Muted));
                var message=WrapText(entry.S("text"),13,Muted);
                message.Margin=new Thickness(0,4,0,0);
                var icon=Symbol("Ops.journal",18,warning?Amber:Red);
                icon.ToolTip=Tr(warning?"Ops.warnings":"Ops.errors");
                var row=Pair(icon,Stack(title,message));
                row.ColumnDefinitions[0].Width=new GridLength(34);row.ColumnDefinitions[1].Width=new GridLength(1,GridUnitType.Star);
                output.Children.Add(new Border{Child=row,Background=Paint(Bg),CornerRadius=new CornerRadius(8),
                    Padding=new Thickness(12,10,14,10),Margin=new Thickness(0,3,0,3)});
            }
            if(entries.Length==0)output.Children.Add(T(opsBusy?"…":Tr("No data to display"),14,Muted));
        }
        var periods=new WrapPanel();
        foreach(int h in new[]{1,24,168}){
            var b=Btn(h==168?"7 "+Tr("d"):h+" "+Tr("h"),()=>ReadJournal(h),h==logHours);
            b.IsEnabled=!opsBusy&&!demo;periods.Children.Add(b);
        }
        foreach(int index in new[]{0,1,2}){
            var b=Btn(Tr(new[]{"All","Ops.errors","Ops.warnings"}[index]),()=>{severity=index;RedrawOps();},severity==index);
            if(index==0)b.Margin=new Thickness(20,0,2,0);
            periods.Children.Add(b);
        }
        var reload=Btn(Tr("Ops.refresh"),()=>ReadJournal(logHours),true);
        reload.IsEnabled=!opsBusy&&!demo;periods.Children.Add(reload);
        var search=SearchField(logSearch,v=>{logSearch=v;Render();});
        var header=Pair(Heading(Tr("Ops.journal")+"   ·   UTC","Ops.journal"),Line(count,T("     "+Tr("Search")+"   ",13,Muted),search));
        periods.Margin=new Thickness(0,10,0,10);
        Render();
        return Card(Stack(header,periods,output));
    }
    async void ApplyContainer(Row item,string action){
        if(!OpsReady||opsBusy||target!=item.S("id")||operation!=action||action=="")return;
        operation=target="";
        var answer=await OpsRequest(action+" "+item.S("id"));
        if(answer!=null)ReadMachines();
    }
    UIElement DockerPanel(){
        if(logName!="")return Card(LogScreen());
        var list=Stack();
        var items=machines??new Row[0];
        int running=items.Count(x=>x.S("state")=="running");
        void Render(){
            list.Children.Clear();
            foreach(var item in items){
                string state=item.S("state"),id=item.S("id"),name=item.S("name");
                bool active=state=="running";
                if(runningOnly&&!active||(name+" "+item.S("image")).IndexOf(containerSearch.Trim(),StringComparison.OrdinalIgnoreCase)<0)continue;
                var info=Stack(T(name,15,Ink,true),T(item.S("image")+"   ·   "+item.S("status"),12,Muted));
                info.ToolTip=item.S("image")+"\n"+item.S("status");
                var controls=Line(Btn(Tr("Ops.logs"),()=>OpenLogs(item),true));
                foreach(var verb in active?new[]{"restart","stop"}:new[]{"start"}){
                    var b=Btn(Tr("Ops."+verb),()=>{target=id;operation=verb;Render();});
                    b.IsEnabled=OpsReady&&!opsBusy&&(active||state=="created"||state=="exited");
                    if(verb=="stop")b.Foreground=Paint(Amber);
                    controls.Children.Add(b);
                }
                var status=T("●  "+(active?Tr("Running"):state),13,active?Teal:Muted,true);
                status.Width=145;
                var panel=Stack(Pair(info,Line(status,controls)));
                if(id==target&&operation!=""){
                    string chosen=operation;
                    var warning=WrapText(Tr("Ops."+chosen)+"   ·   "+name+"   ·   "+profile.Host+"  ?   "+(chosen=="start"?"":Tr("Ops.impact")),13,Amber,true);
                    var confirm=Pair(warning,Line(Btn(Tr("Cancel"),()=>{target=operation="";Render();}),
                        Btn(Tr("Ops.confirm"),()=>ApplyContainer(item,chosen),true,true)));
                    confirm.Margin=new Thickness(0,12,0,0);panel.Children.Add(confirm);
                }
                list.Children.Add(new Border{Child=panel,Padding=new Thickness(14,11,14,11),Background=Paint(Bg),
                    Margin=new Thickness(0,3,0,3),CornerRadius=new CornerRadius(9)});
            }
            if(list.Children.Count==0)list.Children.Add(T(opsBusy?"…":Tr("No data to display"),14,Muted));
        }
        var reload=Btn(Tr("Ops.refresh"),ReadMachines,true);reload.IsEnabled=!demo&&!opsBusy;
        var search=SearchField(containerSearch,v=>{containerSearch=v;target=operation="";Render();});
        var head=Pair(Heading("Docker   ·   "+running+" / "+items.Length,"Docker"),
            Line(Btn(Tr("All"),()=>{runningOnly=false;target=operation="";RedrawOps();},!runningOnly),
                Btn(Tr("Running"),()=>{runningOnly=true;target=operation="";RedrawOps();},runningOnly),
                T("    "+Tr("Search")+"   ",13,Muted),search,reload));
        head.Margin=new Thickness(0,0,0,12);Render();
        return Card(Stack(head,list));
    }
    UIElement OperationsPage(){
        if(demo){
            machines=latestRow.Rows("containers").Select(x=>new Row{{"id",x.S("name")},{"name",x.S("name")},
                {"state","running"},{"image","atlas/"+x.S("name")+":stable"},{"status","Up 3 days"}}).ToArray();
            journal=new[]{new Row{{"at",1780927338},{"source","nginx.service"},{"level",3},{"text","Upstream response delayed"}},
                new Row{{"at",1780924460},{"source","worker.service"},{"level",4},{"text","Retry scheduled after timeout"}}};
        }
        int session=opsSession;
        if(OpsReady&&!opsBusy&&opsError==""&&(page==11&&journal==null||page==12&&machines==null)){
            Dispatcher.BeginInvoke(new Action(()=>{
                if(session!=opsSession||!OpsReady||opsBusy)return;
                if(page==11&&journal==null)ReadJournal(logHours);
                if(page==12&&machines==null)ReadMachines();
            }));
        }
        var panel=Stack();
        if(opsError!="")panel.Children.Add(WrapText(opsError,14,Amber,true));
        panel.Children.Add(page==10?TerminalPanel():page==11?JournalPanel():DockerPanel());
        return panel;
    }
}
