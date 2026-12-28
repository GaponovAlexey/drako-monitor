using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    Row packageOffer,releaseReport;
    bool releaseView,releaseBackup,releaseAccess;
    int releaseViewId,releaseStep=1;
    string checkingTarget="",terminalNote="";
    bool terminalOpen;
    void CloseRelease(){
        releaseView=releaseBackup=releaseAccess=false;
        releaseReport=null;releaseStep=1;checkingTarget=terminalNote="";terminalOpen=false;releaseViewId++;ResetReportView();
    }
    // Reconnect only to a verified session. This request cannot create an installer or issue a ticket.
    async void InspectInstaller(bool attach,int? exitCode=null){
        if(!releaseView||releaseReport.S("session")==""||terminalOpen)return;
        terminalNote=exitCode.HasValue&&exitCode!=0?string.Format(Tr("Release.sshError"),exitCode):"";
        if(!PackageReady||page>1){
            if(terminalNote=="")terminalNote=Tr("Release.verify");
            RefreshPackages();return;
        }
        int generation=releaseViewId,connection=opsSession;
        packageBusy=true;
        var request=OpsRequest("release session");
        RefreshPackages();
        var state=await request;
        if(connection!=opsSession)return;
        packageBusy=false;
        if(generation==releaseViewId){
            if(state==null)terminalNote=opsError!=""?opsError:Tr("Release.verify");
            else if(state.S("session")==""){
                releaseReport=null;packageStatus=Tr("Release.closed");terminalNote="";
            }else{
                releaseReport=state;
                if(attach)OpenInstaller(state.S("session"));
            }
        }
        RefreshPackages();
    }
    async void OpenInstaller(string session){
        if(!OpsReady||archive!=null||page>1||releaseReport.S("session")!=session||terminalOpen)return;
        if(session!="tmux"&&session!="screen")return;
        int generation=releaseViewId;
        terminalOpen=true;terminalNote="";
        try{
            var terminal=profile.Command(interactive:true);
            string attach=session=="tmux"?"tmux attach-session -t =drako-ubuntu-release":"screen -r drako-ubuntu-release";
            // Leave a failed remote attach visible. A successful attach owns the tty until it exits.
            terminal.Arguments+=" \"case $TERM in ''|dumb) export TERM=xterm-256color;; esac; "+
                attach+" || { rc=$?; echo 'SSH: press Enter to close'; read -r answer; exit $rc; }\"";
            using var process=new System.Diagnostics.Process{StartInfo=terminal,EnableRaisingEvents=true};
            var done=new System.Threading.Tasks.TaskCompletionSource<bool>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            process.Exited+=(sender,e)=>done.TrySetResult(true);
            if(!process.Start())throw new InvalidOperationException();
            await done.Task;
            if(generation!=releaseViewId||quitting)return;
            terminalOpen=false;
            InspectInstaller(false,process.ExitCode);
        }catch(Exception){
            if(generation!=releaseViewId||quitting)return;
            terminalOpen=false;terminalNote=Tr("Cannot start SSH. Check your SSH client and settings.");RefreshPackages();
        }
    }
    async void CheckRelease(bool start=false){
        if(!PackageReady||page>1||latestRow.S("ubuntu")!="True")return;
        if(start&&(releaseStep!=2||!releaseView||!releaseBackup||!releaseAccess||releaseReport.S("ticket")==""))return;
        string releaseTarget=releaseReport.S("target");
        string arg=start?"start:"+releaseReport.S("ticket"):"check";
        CloseRelease();releaseView=true;packageSection="ubuntu";
        checkingTarget=releaseTarget==""?CheckedVersion(LastCheck(latestRow.S("osName"),true)):releaseTarget;
        releaseStep=start?3:1;
        int generation=releaseViewId,session=opsSession;
        packageBusy=true;packageStatus=Tr(start?"Release.opening":"Ubuntu.checking");
        if(start){packageOffer=null;packageList=false;}
        var receipt=start?BeginUpdate("upgrade",new[]{new Row{{"name","Ubuntu"},{"current",latestRow.S("osName")},{"candidate",releaseTarget}}}):null;
        var task=OpsRequest("release "+arg);
        RefreshPackages();
        var result=await task;
        if(session!=opsSession)return;
        packageBusy=false;packageStatus="";
        if(start&&result.S("session")!="")FinishUpdate(receipt,"requested");
        if(result!=null&&result.ContainsKey("third"))StoreInventory(result,true);
        if(generation!=releaseViewId){RefreshPackages();return;}
        releaseReport=result;
        releaseStep=result.S("session")!=""?3:1;
        if(result.S("error")!=""){
            packageStatus=Tr(result.S("error")=="expired"?"Ubuntu.expired":result.S("error")=="busy"?"Pkg.busy":"Ops.denied");
            releaseReport=null;
        }
        if(result==null)packageStatus=opsError!=""?opsError:Tr("Ops.denied");
        else if(start&&result.S("session")!="")OpenInstaller(result.S("session"));
        RefreshPackages();
    }
    // Compare Ubuntu's numeric release components, never localized labels or Debian package strings.
    static (string caption,string brief,string color) ReleaseDirection(string installed,string proposed){
        var absent=("", "", Muted);
        if(proposed==""||proposed=="none")return absent;
        Version Parse(string value){
            var match=System.Text.RegularExpressions.Regex.Match(value.Trim(),
                @"^(?:Ubuntu\s+)?(\d{2}\.\d{2})(?:\.(\d+))?(?:\s+LTS)?$");
            if(!match.Success)return null;
            string patch=match.Groups[2].Success?match.Groups[2].Value:"0";
            return Version.TryParse(match.Groups[1].Value+"."+patch,out var v)?v:null;
        }
        var from=Parse(installed);var to=Parse(proposed);
        if(from==null||to==null)return absent;
        if(from==to)return (Tr("Release.same"),"",Muted);
        bool patchOnly=from.Major==to.Major&&from.Minor==to.Minor;
        string Short(Version v)=>v.Major+"."+v.Minor.ToString("00")+(patchOnly?"."+v.Build:"");
        string pair=Short(from)+" → "+Short(to);
        return to>from?("↑  "+Tr("Release.newer"),pair,Teal):("↓  "+Tr("Release.older"),pair,Amber);
    }
    static string ReleaseAdvice(Row report){
        var rows=report.Rows("compat").ToArray();
        var issues=rows.Where(p=>p.S("status")!="available").ToArray();
        if(issues.Length>0){
            string names=string.Join(", ",issues.Take(2).Select(p=>p.S("name")));
            if(issues.Length>2)names+="  +"+Num(issues.Length-2);
            return string.Format(Tr(issues.All(p=>p.S("status")=="switch")?"Release.switch":"Release.inspect"),names);
        }
        if(!(report.N("third")>=0)||report.N("third")>rows.Length)return Tr("Compat.unknown");
        return Tr("Release.clear");
    }
    UIElement ReleasePanel(){
        var r=releaseReport;
        int generation=releaseViewId;
        string host=profile.Label==""?profile.Host:profile.Label+"  ·  "+profile.Host;
        string target=r.S("target");
        if(target==""&&(packageBusy||r.S("session")!=""))target=checkingTarget;
        string version=target=="none"?Tr("Pkg.current"):target==""?"—":"Ubuntu "+target;
        bool session=r.S("session")!="";
        int step=session?3:releaseStep;
        var shell=new DockPanel();
        void Edge(UIElement element,Dock dock){
            DockPanel.SetDock(element,dock);shell.Children.Add(element);
        }
        var header=Pair(Stack(Heading(Tr("Release.title"),"Server",18),T(host,12,Muted)),Btn(Tr("Close"),DismissMaintenance));
        Edge(header,Dock.Top);
        Border Stage(int i,string key){
            bool active=i==step;
            var label=T((i<step?"✓":i.ToString())+"    "+Tr(key),13,active?Teal:Muted,true);
            label.ToolTip=Tr(key);
            return new Border{Child=label,Padding=new Thickness(10,9,10,9),Margin=new Thickness(0,0,5,0),
                Background=Paint(active?"#D9F4ED":Bg),CornerRadius=new CornerRadius(8)};
        }
        var stages=Columns(3,Stage(1,"Release.review"),Stage(2,"Release.prepare"),Stage(3,"Release.wizard"));
        stages.Margin=new Thickness(0,17,-5,12);Edge(stages,Dock.Top);
        UIElement Version(string label,string value,string color){
            var line=Stack(T(label,12,Muted),WrapText(value,16,color,true));
            line.Margin=new Thickness(3,2,12,3);return line;
        }
        var direction=ReleaseDirection(d.S("osName"),target);
        var badge=Stack(T(direction.caption,16,direction.color,true),T(direction.brief,13,Muted));
        badge.HorizontalAlignment=HorizontalAlignment.Center;
        var versions=Columns(3,Version(Tr("Release.current"),d.S("osName"),Ink),badge,Version(Tr("Release.target"),version,Ink));
        versions.Margin=new Thickness(0,0,0,12);Edge(versions,Dock.Top);
        var content=Stack();
        var view=Scroller(new Thickness(0,0,5,0));view.Content=content;
        void FooterRow(string note,params UIElement[] controls){
            var footer=Pair(WrapText(note,12,Muted),Line(controls));
            footer.Margin=new Thickness(0,13,0,0);Edge(footer,Dock.Bottom);
        }
        void Summary(string label,string info,string tone){
            var sub=WrapText(info,13,Muted);
            sub.Margin=new Thickness(0,5,0,0);
            content.Children.Add(new Border{Background=Paint(Bg),CornerRadius=new CornerRadius(10),
                Padding=new Thickness(15,12,15,12),Margin=new Thickness(0,2,0,7),
                Child=Stack(WrapText(label,15,tone,true),sub)});
        }
        var again=Btn(Tr("Release.check"),()=>CheckRelease());
        again.IsEnabled=PackageReady;
        if(r==null){
            Summary(packageStatus,Tr(step==3?(packageBusy?"Ubuntu.type":"Release.verify"):"Release.readOnly"),packageBusy?Teal:Amber);
            if(!packageBusy)FooterRow("",again);
        }else if(session){
            Summary(terminalOpen?Tr("Release.terminal"):terminalNote!=""?terminalNote:Tr("Ubuntu.active"),
                Tr(terminalOpen?"Ubuntu.type":"Release.attachHint"),terminalNote==""?Teal:Amber);
            var refresh=Btn(Tr("Ops.refresh"),()=>InspectInstaller(false));
            var resume=Btn(Tr("Ubuntu.resume"),()=>InspectInstaller(true),true);
            refresh.IsEnabled=resume.IsEnabled=PackageReady&&!terminalOpen;
            FooterRow("",refresh,resume);
        }else if(step==2){
            Summary(Tr("Release.prepare"),Tr("Ubuntu.warning")+" "+Tr("Release.gate"),Ink);
            var backup=Option(Tr("Ubuntu.backup"),releaseBackup);
            var access=Option(Tr("Ubuntu.console"),releaseAccess);
            var begin=Btn(Tr("Release.open"),()=>{
                if(generation==releaseViewId&&r==releaseReport)CheckRelease(true);
            },true);
            void Sync(){
                if(generation!=releaseViewId)return;
                releaseBackup=backup.IsChecked==true;releaseAccess=access.IsChecked==true;
                begin.IsEnabled=PackageReady&&releaseBackup&&releaseAccess;
            }
            OnSwitch(backup,(s,e)=>Sync());OnSwitch(access,(s,e)=>Sync());Sync();
            content.Children.Add(backup);content.Children.Add(access);
            if(r.Rows("compat").Any(p=>p.S("status")!="available")){
                var note=WrapText(ReleaseAdvice(r),13,Amber);note.Margin=new Thickness(8,18,8,0);
                content.Children.Add(note);
            }
            FooterRow(Tr("Ubuntu.type"),Btn("←  "+Tr("Release.review"),()=>{
                releaseBackup=releaseAccess=false;releaseStep=1;RefreshPackages();
            }),begin);
        }else{
            UseReport(r);
            bool Good(string key)=>r.S(key)=="True";
            string Count(string key)=>r.N(key)>=0?Num(r.N(key)):"—";
            bool ready=Good("ready")&&r.S("target")!=""&&r.S("target")!="none";
            bool hasTicket=ready&&r.S("ticket")!="";
            int issues=target==""||target=="none"?0:r.Rows("compat").Count(p=>p.S("status")!="available");
            string finding=ready?Tr("Release.passed"):target=="none"?Tr("Pkg.current"):target==""?Tr("Pkg.unknown"):Tr("Ubuntu.blocked");
            bool pending=r.N("pending")>0,restart=Good("reboot");
            string advice=ready?ReleaseAdvice(r):Good("busy")?Tr("Pkg.busy"):pending?Tr("Release.pending"):
                restart?Tr("Pkg.reboot"):Tr("Release.readOnly");
            if(target==""){
                string reason=r.S("offerError");
                advice=Tr("Release.noOffer");
                if(reason=="timeout")advice+="  "+Tr("Ops.timeout");
                else if(reason=="network")advice+="  "+Tr("Release.network");
                else if(reason=="missing")advice+="  do-release-upgrade  —";
                else if(reason.StartsWith("exit ",StringComparison.Ordinal))advice+="  do-release-upgrade -c  ·  "+reason;
            }
            Summary(finding,advice,ready&&issues==0?Ink:Amber);
            var checks=new[]{
                (Good("healthy")&&!Good("busy"),"APT / dpkg",Good("busy")?Tr("Pkg.busy"):Tr("Ubuntu.clean")),
                (Good("ssh")&&Good("auth"),"SSH","sshd -t   ·   sudo"),
                (r.N("pending")==0&&r.N("held")==0,Tr("System packages"),Count("pending")+"   ·   "+Tr("Ubuntu.held")+"  "+Count("held")),
                (r.S("reboot")=="False",Tr("Restart"),Good("reboot")?Tr("Pkg.required"):r.S("reboot")=="False"?Tr("Pkg.notRequired"):"—"),
                (Good("space"),Tr("Available"),"/  "+Size(r.N("free"))+"     /var  "+Size(r.N("var"))+"     /boot  "+Size(r.N("boot"))),
                (Good("tools"),Tr("Release.wizard"),"tmux / screen")
            };
            int passed=checks.Count(c=>c.Item1);
            content.Children.Add(ReportFold("releaseChecks",Tr("Update.checks"),"Server",passed==checks.Length?Ink:Amber,
                passed+" / "+checks.Length,passed<checks.Length,()=>{
                    var rows=Stack();
                    foreach(var check in checks){
                        var text=WrapText(check.Item3,12,Muted);text.TextAlignment=TextAlignment.Right;
                        var line=Pair(WrapText((check.Item1?"✓   ":"!   ")+check.Item2,13,check.Item1?Ink:Amber,true),text);
                        line.Margin=new Thickness(3,5,3,5);rows.Children.Add(line);
                    }
                    if(!Good("space"))rows.Children.Add(WrapText(Tr("Ubuntu.space")+"   /  5 GiB    /var  3 GiB    /boot  300 MiB",12,Amber));
                    return rows;
                }));
            var packages=Pair(T(Tr("Ubuntu.third")+"   "+Count("third"),14,Ink,true),T("pgBackRest   ·   "+Tr("Last backup")+"   "+ShortDate(r.N("backup")),12,Muted));
            packages.Margin=new Thickness(3,13,3,3);content.Children.Add(packages);
            ShowCompatibility(content,r);
            if(hasTicket){
                var next=Btn(Tr("Release.next")+"  →",()=>{
                    if(generation!=releaseViewId||r!=releaseReport||!PackageReady)return;
                    releaseStep=2;RefreshPackages();
                },true);
                next.IsEnabled=PackageReady;
                FooterRow(issues>0?Tr("Insight.actions")+"   ·   "+issues:Tr("Release.gate"),again,next);
            }else if(!ready&&!Good("busy")&&(pending||restart)){
                var review=Btn(Tr(pending?"System packages":"Restart")+"  →",()=>{
                    packageSection=pending?"all":"restart";scrollToMaintenance=true;DismissMaintenance();
                },true);
                FooterRow("",again,review);
            }else FooterRow(ready?Tr("Release.recheck"):"",again);
        }
        shell.Children.Add(view);
        return shell;
    }
    bool packageBusy,packageList,packageInstall;
    int packagePrompt;
    int packagePage;
    string packageSection="";
    string packageStatus="",packageChoice="",packageLabel="";
    DateTime packageChecked;
    void ResetPackages(){
        CloseRelease();selectedUpdate="";packageSection="";
        packageOffer=null;packageList=packageBusy=packageInstall=false;packagePage=0;packagePrompt++;
        packageChoice=packageLabel=packageStatus="";
    }
    bool MaintenanceReady=>OpsReady&&!opsBusy&&!packageBusy&&!BenchmarkActive&&archive==null&&reportWrites.IsCompleted;
    bool PackageReady=>MaintenanceReady&&latestRow.S("aptAvailable")=="True";
    async System.Threading.Tasks.Task RequestPackages(string choice,int prompt=-1){
        bool check=choice=="check",restart=choice=="reboot",install=!check&&!restart&&packageInstall;
        if(!MaintenanceReady||page>1||(!restart&&!PackageReady))return;
        if(!check&&(prompt!=packagePrompt||choice!=packageChoice||choice==""))return;
        if(restart?latestRow.S("rebootKey")=="":!check&&packageOffer==null)return;
        if(install&&latestRow.S("canInstall")!="True")return;
        bool requested=!check&&packageLabel.StartsWith("MCP   ·   ",StringComparison.Ordinal)&&agentPhase=="reviewed";
        if(requested)agentPhase="executing";
        int session=opsSession;
        string arg=check?"check":restart?"reboot:"+latestRow.S("rebootKey"):
            (install?"install:":"")+packageOffer.S("key")+":"+choice;
        if(check){string prior=packageSection;ResetPackages();packageSection=prior;}
        packageList=false;packageChoice="";packageBusy=true;packagePrompt++;
        packageStatus=Tr(check?"Pkg.checking":restart?"Pkg.restartCheck":install?"Installing components…":"Pkg.downloading");
        var receipt=check?null:BeginUpdate(restart?"reboot":install?"install":"download",
            packageOffer.Rows("items").Where((x,i)=>choice=="all"||choice=="security"&&x.S("security")=="True"||
                choice==i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        var task=OpsRequest("packages "+arg);
        RefreshPackages();
        Row answer=await task;
        if(session!=opsSession)return;
        packageBusy=false;
        if(!check&&answer.S("ok")=="True")FinishUpdate(receipt,restart?"requested":"completed");
        if(requested)agentPhase=answer.S("ok")=="True"?(restart?"restartRequested":"completed"):"unconfirmed";
        if(answer==null||answer.S("ok")!="True"){
            packageStatus=opsError!=""?opsError:Tr("Ops.denied");
            packageOffer=null;packageList=false;
        }else if(restart){
            packageStatus=Tr("Pkg.restarting");packageOffer=null;packageList=false;
        }else if(install){
            packageOffer=null;packageList=false;
            packageStatus=Tr("Pkg.installed")+"  ·  "+answer.S("count");
            latestRow["reboot"]=answer["reboot"];latestRow["updates"]=answer["remaining"];
            latestRow["securityUpdates"]=answer["security"];
        }else if(check){
            packageChecked=DateTime.Now;packageOffer=answer;StoreInventory(answer,false);
            packageStatus=Tr("Updated")+"  "+packageChecked.ToString("HH:mm:ss");
        }else packageStatus=Tr("Pkg.saved")+"  ·  "+answer.S("count");
        RefreshPackages();
    }
    UIElement PackagePanel(bool detail){
        if(archive!=null||demo)return new Border();
        var items=packageOffer.Rows("items").ToArray();
        int security=items.Count(x=>x.S("security")=="True");
        bool ready=PackageReady;
        Button ActionButton(string name,Action run,bool enabled,bool highlight=false){
            var btn=Btn(name,run,highlight);
            btn.IsEnabled=enabled;btn.Margin=new Thickness(0,6,6,0);return btn;
        }
        void Pick(string choice,string label,bool install=false){
            if(choice=="reboot"?!MaintenanceReady:!PackageReady||packageOffer==null)return;
            packageInstall=install;packagePrompt++;
            packageChoice=choice;packageLabel=label;RefreshPackages();
        }
        var title=Heading(Tr("System update")+"   ·   "+d.S("osName"),"Server",15);
        string count=packageOffer==null?V("updates"):Num(items.Length);
        string fixes=packageOffer==null?V("securityUpdates"):Num(security);
        var box=Stack();
        if(detail&&releaseView)return ReleasePanel();
        if(detail&&selectedUpdate!="")return SavedUpdatePanel(box);
        bool canInstall=ready&&d.S("canInstall")=="True";
        if(detail&&packageChoice!=""){
            box.Children.Add(title);
            string selected=packageChoice;
            int prompt=packagePrompt;
            bool restart=selected=="reboot";
            string serverName=profile.Label==""?profile.Host:profile.Label+"  ·  "+profile.Host;
            string message=Tr(restart?"Pkg.restartAsk":packageInstall?"Pkg.installAsk":"Pkg.only");
            var server=WrapText(serverName,12,Muted);
            server.Margin=new Thickness(0,0,0,14);box.Children.Add(server);
            box.Children.Add(WrapText(packageLabel,15,Ink,true));
            var warning=WrapText(message,13,restart?Red:Muted);
            warning.Margin=new Thickness(0,8,0,6);
            var cancel=ActionButton(Tr("Cancel"),()=>{
                if(packageLabel.StartsWith("MCP   ·   ",StringComparison.Ordinal)&&agentPhase=="reviewed")agentPhase="declined";
                packageChoice="";packagePrompt++;RefreshPackages();
            },true);
            var confirm=ActionButton(Tr(restart?"Pkg.restartYes":packageInstall?"Pkg.installYes":"Pkg.get"),
                async ()=>await RequestPackages(selected,prompt),restart?MaintenanceReady:packageInstall?canInstall:ready,true);
            confirm.Foreground=Paint(restart?Red:Teal);
            box.Children.Add(warning);
            var confirmation=Line(cancel,confirm);
            confirmation.HorizontalAlignment=HorizontalAlignment.Right;
            box.Children.Add(confirmation);
            return box;
        }
        bool apt=d.S("aptAvailable")=="True",ubuntu=d.S("ubuntu")=="True";
        string current=packageSection==""||(packageSection=="ubuntu"&&!ubuntu)?"all":packageSection;
        bool protection=current=="security";
        int total=protection?security:items.Length;
        string group=Tr(protection?"Security":"System packages");
        if(detail&&packageList){
            box.Children.Add(Pair(Heading(group+"   ·   "+Tr("Pkg.versions"),"box",16),Btn(Tr("Close"),DismissMaintenance)));
            // Keep original offer indexes when showing only security packages.
            var ids=Enumerable.Range(0,items.Length).Where(i=>!protection||items[i].S("security")=="True").ToArray();
            const int size=8;
            int start=packagePage*size;
            if(total>size){
                var pages=Line(ActionButton("‹",()=>{packagePage--;RefreshPackages();},start>0),
                    T((start+1)+"–"+Math.Min(start+size,total)+" / "+total+"  ",12,Muted),
                    ActionButton("›",()=>{packagePage++;RefreshPackages();},start+size<total));
                box.Children.Add(Pair(T(Tr("Period.before")+"  →  "+Tr("Period.after"),12,Muted),pages));
            }
            foreach(int index in ids.Skip(start).Take(size)){
                var r=items[index];string id=index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                string versions="↑  "+Tr("Release.newer")+"    "+r.S("current")+"  →  "+r.S("candidate");
                string name=r.S("name")+"   "+versions;
                bool secure=r.S("security")=="True";
                box.Children.Add(ReportFold("offer/"+id,r.S("name"),secure?"Security":"box",secure?Teal:Muted,versions,false,()=>{
                    var actions=Line(ActionButton(Tr("Pkg.get"),()=>Pick(id,name),ready),
                        ActionButton(Tr("Pkg.install"),()=>Pick(id,name,true),canInstall,true));
                    actions.HorizontalAlignment=HorizontalAlignment.Right;
                    return actions;
                },true));
            }
            return box;
        }
        string os=d.S("osName");
        var versionCheck=LastCheck(os,true);
        string release=CheckedVersion(versionCheck);
        var direction=ReleaseDirection(d.S("osName"),release);
        string version=release=="none"?Tr("Pkg.current"):release==""?
            (versionCheck==null?Tr("Release.unchecked"):Tr("Pkg.unknown")):Tr("Available")+"  "+release;
        if(direction.caption!="")version=direction.caption+(direction.brief==""?"":"   "+direction.brief);
        string restartState=N("reboot")==1?Tr("Pkg.required"):N("reboot")==0?Tr("Pkg.notRequired"):"—";
        bool busy=packageBusy||BenchmarkActive;
        var tools=Line();
        if(savedUpdates.Count>0){
            var reports=Btn(Tr("Update.history")+"   "+savedUpdates.Count,()=>{
                if(savedUpdates.Count==0||packageBusy)return;
                selectedUpdate=savedUpdates[0].S("snapshotId");ResetReportView();RefreshPackages();
            });
            reports.Background=System.Windows.Media.Brushes.Transparent;
            reports.IsEnabled=!busy;tools.Children.Add(reports);
        }
        if(apt){
            var check=Btn(Tr("Pkg.check"),async ()=>await RequestPackages("check"),true);
            check.IsEnabled=ready;tools.Children.Add(check);
        }
        title.Margin=new Thickness(0);title.VerticalAlignment=VerticalAlignment.Center;
        box.Children.Add(Pair(title,tools));
        var sections=Columns(ubuntu?4:3);
        sections.Margin=new Thickness(-3,9,-3,0);
        void Section(string id,string icon,string label,string value,string tone){
            bool selected=current==id;
            var glyph=Symbol(icon,18,selected?Teal:Muted);glyph.Margin=new Thickness(0,0,10,0);
            var text=T(label,12,selected?Teal:Muted,true);
            var detailText=T(value,id=="ubuntu"&&direction.caption!=""?13:14,tone,true);detailText.Margin=new Thickness(0,3,0,0);
            if(id=="ubuntu"&&direction.brief!=""){
                text.Text="Ubuntu   ·   "+direction.caption;
                detailText.Text=direction.brief;
            }
            var fields=new DockPanel();
            fields.Children.Add(glyph);fields.Children.Add(Stack(text,detailText));
            var button=Btn("",()=>{
                if(packageBusy)return;
                if(packageOffer==null)packageStatus="";
                if(selected&&packageOffer!=null)return;
                packageSection=id;packageList=false;packagePage=0;
                RefreshPackages();
            },selected,stretch:true,radius:9);
            button.IsEnabled=!busy;button.Height=62;button.Margin=new Thickness(3,0,3,0);
            button.Padding=new Thickness(0);
            fields.Margin=new Thickness(12,0,8,0);
            button.Content=fields;
            System.Windows.Automation.AutomationProperties.SetName(button,label+"  ·  "+value);
            System.Windows.Automation.AutomationProperties.SetItemStatus(button,selected?"✓":"");
            sections.Children.Add(button);
        }
        Section("all","box",Tr("System packages"),count,Ink);
        Section("security","Security",Tr("Security"),fixes,(packageOffer==null?N("securityUpdates"):security)>0?Amber:Ink);
        if(ubuntu)Section("ubuntu","Server",Tr("Release.title"),version,direction.caption==""?Ink:direction.color);
        Section("restart","transactions",Tr("Restart"),restartState,N("reboot")==1?Amber:Ink);
        box.Children.Add(sections);
        void Detail(string heading,string caption,params UIElement[] controls){
            var description=WrapText(caption,12,Muted);
            description.Margin=new Thickness(0,4,9,0);
            var row=Pair(Stack(T(heading,13,Ink,true),description),Line(controls));
            row.VerticalAlignment=VerticalAlignment.Center;
            box.Children.Add(new Border{Child=row,MinHeight=68,Padding=new Thickness(2,7,0,0)});
        }
        Button OpenReport(Row report)=>ActionButton(Tr("Bench.report"),()=>{
            selectedUpdate=report.S("snapshotId");ResetReportView();RefreshPackages();
        },true);
        string status=BenchmarkActive?Tr("Bench.running"):packageStatus;
        if(updateWarning&&!busy)box.Children.Add(WrapText(Tr("Mcp.archiveError"),12,Amber));
        if(busy)Detail(Tr("System update"),status==""?Tr("Pkg.checking"):status);
        else if(packageOffer==null&&status!="")Detail(Tr("System update"),status,ActionButton(Tr("Close"),()=>{packageStatus="";RefreshPackages();},true));
        else if(current=="restart"){
            var restart=ActionButton(Tr("Pkg.restart")+"…",()=>Pick("reboot",Tr("Pkg.restart")),
                MaintenanceReady&&d.S("rebootKey")!="");
            restart.Foreground=Paint(Red);
            Detail(N("reboot")==1?Tr("Pkg.reboot"):N("reboot")==0?Tr("Ubuntu.noRestart"):Tr("Restart"),Tr("Pkg.restartHint"),restart);
        }else if(!apt)Detail(Tr("System update"),Tr("Pkg.unavailable"));
        else if(current=="ubuntu"){
            string versions=Tr("Release.current")+"   "+d.S("osName");
            if(release!=""&&release!="none")versions+="      "+Tr("Available")+"   Ubuntu "+release;
            var check=ActionButton(Tr("Release.check"),()=>CheckRelease(),ready,true);
            if(versionCheck==null)Detail(versions,Tr("Pkg.preflight"),check);
            else{
                string note=release=="none"?Tr("Pkg.current"):release==""?Tr("Pkg.unknown"):
                    versionCheck.S("kind")!="ubuntu"?Tr("Pkg.preflight"):
                    versionCheck.S("ready")=="True"?ReleaseAdvice(versionCheck):Tr("Release.recheck");
                Detail(versions+"     ·     "+CheckDate(versionCheck),note,OpenReport(versionCheck),check);
            }
        }else if(packageOffer==null){
            var report=LastCheck(os,false);
            if(report!=null){
                int n=report.Rows("items").Count(x=>!protection||x.S("security")=="True");
                Detail(CheckDate(report)+"     ·     "+group+"   "+Num(n),Tr("Update.refresh"),OpenReport(report));
            }else if(versionCheck!=null)Detail("Ubuntu   ·   "+CheckDate(versionCheck),Tr("Pkg.checkFirst"),OpenReport(versionCheck));
            else Detail(group,Tr("Pkg.checkFirst"));
        }
        else if(total==0)Detail(Tr("Pkg.none"),status);
        else{
            string description=group+"  × "+total;
            Detail(description,status,
                ActionButton(Tr("Pkg.versions"),()=>{packageList=true;packagePage=0;RefreshPackages();},true),
                ActionButton(Tr("Pkg.get")+"…",()=>Pick(current,description),ready),
                ActionButton(Tr("Pkg.install")+"…",()=>Pick(current,description,true),canInstall,true));
        }
        return Card(box);
    }
}
