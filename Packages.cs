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
    int releaseViewId;
    void CloseRelease(){
        releaseView=releaseBackup=releaseAccess=false;
        releaseReport=null;releaseViewId++;ResetReportView();
    }
    void OpenInstaller(string session){
        if(!OpsReady||archive!=null||page>1||releaseReport.S("session")!=session)return;
        if(session!="tmux"&&session!="screen")return;
        try{
            var terminal=profile.Command(interactive:true);
            terminal.Arguments+=session=="tmux"?" tmux attach-session -t =drako-ubuntu-release":" screen -r drako-ubuntu-release";
            System.Diagnostics.Process.Start(terminal);
        }catch(Exception){Note(Tr("Ops.denied"));}
    }
    async void CheckRelease(bool start=false){
        if(!PackageReady||page>1||latestRow.S("ubuntu")!="True")return;
        if(start&&(!releaseView||!releaseBackup||!releaseAccess||releaseReport.S("ticket")==""))return;
        string releaseTarget=releaseReport.S("target");
        string arg=start?"start:"+releaseReport.S("ticket"):"check";
        CloseRelease();releaseView=true;
        int generation=releaseViewId,session=opsSession;
        packageBusy=true;packageStatus=Tr("Ubuntu.checking");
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
        if(agentAction=="upgrade"&&agentPhase=="reviewed")scrollToMaintenance=true;
        releaseReport=result;
        if(result==null)packageStatus=opsError!=""?opsError:Tr("Ops.denied");
        else if(start&&result.S("session")!="")OpenInstaller(result.S("session"));
        RefreshPackages();
    }
    UIElement ReleasePanel(StackPanel box){
        int generation=releaseViewId;
        string host=profile.Label==""?profile.Host:profile.Label+"  ·  "+profile.Host;
        var r=releaseReport;
        string target=r.S("target");
        string version=target=="none"?Tr("Pkg.current"):target==""?Tr("Pkg.unknown"):"Ubuntu "+target;
        var caption=WrapText(host+(r!=null&&r.S("session")==""?"   →   "+version:""),14,Ink,true);
        caption.ToolTip=caption.Text;
        var cancel=Btn(Tr("Close"),()=>{CloseRelease();packageStatus="";RefreshPackages();});
        box.Children.Add(Pair(caption,cancel));
        if(r==null){
            box.Children.Add(WrapText(packageStatus,13,packageBusy?Muted:Amber));
            return Card(box);
        }
        if(r.S("session")!=""){
            box.Children.Add(WrapText(Tr("Ubuntu.active"),13,Amber));
            var connect=Btn(Tr("Ubuntu.resume"),()=>OpenInstaller(r.S("session")),true);
            box.Children.Add(Line(connect,Btn(Tr("Ops.refresh"),()=>CheckRelease())));
            return Card(box);
        }
        bool Good(string key)=>r.S(key)=="True";
        string CountOrDash(string key)=>r.N(key)>=0?Num(r.N(key)):"—";
        TextBlock Item(bool ok,string label){
            var t=WrapText((ok?"✓  ":"!  ")+label,13,ok?Teal:Amber,true);
            t.Margin=new Thickness(0,4,8,4);return t;
        }
        box.Children.Add(Columns(2,
            Item(Good("healthy")&&!Good("busy"),"APT / dpkg   ·   "+Tr("Ubuntu.clean")),
            Item(Good("ssh")&&Good("auth"),"SSH   ·   sshd -t   ·   sudo"),
            Item(r.N("pending")==0&&r.N("held")==0,Tr("System packages")+"  "+CountOrDash("pending")+"   ·   "+Tr("Ubuntu.held")+"  "+CountOrDash("held")),
            Item(!Good("reboot"),Good("reboot")?Tr("Pkg.reboot"):Tr("Ubuntu.noRestart")),
            Item(Good("space"),Tr("Available")+"   /  "+Size(r.N("free"))+"    /var  "+Size(r.N("var"))+"    /boot  "+Size(r.N("boot"))),
            Item(Good("tools"),"tmux / screen")));
        if(!Good("space"))box.Children.Add(WrapText(Tr("Ubuntu.space")+"   /  5 GiB    /var  3 GiB    /boot  300 MiB",12,Amber));
        box.Children.Add(WrapText("pgBackRest   ·   "+Tr("Last backup")+"   "+ShortDate(r.N("backup")),12));
        box.Children.Add(WrapText(Tr("Ubuntu.third")+"  "+CountOrDash("third")+"   ·   "+Tr("Ubuntu.warning"),13,Amber));
        ShowCompatibility(box,r);
        var again=Btn(Tr("Ops.refresh"),()=>CheckRelease());
        if(Good("ready")&&r.S("ticket")==""){
            box.Children.Add(Pair(T(Tr("Ubuntu.upgrade"),13,Teal,true),Btn(Tr("Ubuntu.upgrade"),()=>CheckRelease(),true)));
            return Card(box);
        }
        if(!Good("ready")){
            var issues=Tr("Ubuntu.blocked");
            if(r.N("pending")>0)issues+="   ·   "+Tr("Pkg.installAll")+"  "+Num(r.N("pending"));
            if(Good("reboot"))issues+="   ·   "+Tr("Pkg.restart");
            box.Children.Add(Pair(WrapText(issues,13,Amber,true),again));
            return Card(box);
        }
        var backup=Option(Tr("Ubuntu.backup"),releaseBackup);
        var access=Option(Tr("Ubuntu.console"),releaseAccess);
        var begin=Btn(Tr("Ubuntu.launch")+"   "+target,()=>{
            if(generation==releaseViewId&&r==releaseReport)CheckRelease(true);
        },true);
        void Sync(){
            if(generation!=releaseViewId)return;
            releaseBackup=backup.IsChecked==true;releaseAccess=access.IsChecked==true;
            begin.IsEnabled=PackageReady&&releaseBackup&&releaseAccess;
        }
        OnSwitch(backup,(s,e)=>Sync());OnSwitch(access,(s,e)=>Sync());Sync();
        box.Children.Add(backup);box.Children.Add(access);
        box.Children.Add(Pair(WrapText(Tr("Ubuntu.type"),12),Line(again,begin)));
        return Card(box);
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
    void RefreshPackages(){
        if(page==0||page==1)ShowPage(false);
        if(page==9)refreshBenchmark?.Invoke();
    }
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
        if(check)ResetPackages();
        packageChoice="";packageBusy=true;packagePrompt++;
        packageStatus=Tr(check?"Pkg.checking":restart?"Pkg.restarting":install?"Installing components…":"Pkg.downloading");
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
    UIElement PackagePanel(){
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
        if(releaseView||selectedUpdate==""&&packageChoice!="")box.Children.Add(title);
        box.Loaded+=OnMaintenanceLoaded;
        if(releaseView)return ReleasePanel(box);
        if(selectedUpdate!="")return SavedUpdatePanel(box);
        if(updateWarning&&packageChoice!="")box.Children.Add(WrapText(Tr("Mcp.archiveError"),12,Amber));
        bool canInstall=ready&&d.S("canInstall")=="True";
        if(packageChoice!=""){
            string selected=packageChoice;
            int prompt=packagePrompt;
            bool restart=selected=="reboot";
            string serverName=profile.Label==""?profile.Host:profile.Label+"  ·  "+profile.Host;
            string message=Tr(restart?"Pkg.restartAsk":packageInstall?"Pkg.installAsk":"Pkg.only");
            var warning=WrapText(serverName+"    ·    "+packageLabel+"\n"+message,13,restart?Red:Amber,true);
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
            return Card(box);
        }
        bool apt=d.S("aptAvailable")=="True",ubuntu=d.S("ubuntu")=="True";
        string release=packageOffer.S("release");
        string version=release=="none"?Tr("Pkg.current"):release==""?
            (packageOffer==null?d.S("osName"):Tr("Pkg.unknown")):"→  "+release;
        if(version.StartsWith("Ubuntu ",StringComparison.OrdinalIgnoreCase))version=version.Substring(7);
        bool reboot=N("reboot")==1;
        string restartState=reboot?Tr("Pkg.required"):N("reboot")==0?Tr("Pkg.notRequired"):"—";
        bool busy=packageBusy||BenchmarkActive;
        var tools=Line();
        if(!busy){
            if(savedUpdates.Count>0){
                var reports=Btn(Tr("Update.history")+"   "+savedUpdates.Count,()=>{
                    if(savedUpdates.Count==0||packageBusy)return;
                    selectedUpdate=savedUpdates[0].S("snapshotId");ResetReportView();ScrollMaintenance();
                });
                reports.Background=System.Windows.Media.Brushes.Transparent;
                tools.Children.Add(reports);
            }
            if(apt){
                var check=Btn(Tr("Pkg.check"),async ()=>await RequestPackages("check"),true);
                check.IsEnabled=ready;tools.Children.Add(check);
            }
        }
        title.VerticalAlignment=VerticalAlignment.Center;
        box.Children.Add(Pair(title,tools));
        if(updateWarning)box.Children.Add(WrapText(Tr("Mcp.archiveError"),12,Amber));
        var sections=Columns(ubuntu?4:3);
        sections.Margin=new Thickness(-3,6,-3,-3);
        sections.SizeChanged+=(sender,e)=>{
            int columns=ubuntu?(e.NewSize.Width<1120?2:4):3;
            if(sections.Columns!=columns)sections.Columns=columns;
        };
        void Section(string id,string icon,string label,string value,string tone){
            bool open=!busy&&packageSection==id;
            var text=T(label,12,open?Teal:Muted,true);
            var detail=T(value,14,tone,true);
            detail.Margin=new Thickness(0,3,0,0);
            var row=new DockPanel();
            var glyph=Symbol(icon,19,open?Teal:tone);glyph.Margin=new Thickness(0,0,11,0);
            row.Children.Add(glyph);
            if(!busy){
                var arrow=T(open?"▾":"▸",14,open?Teal:Muted,true);
                arrow.Margin=new Thickness(7,0,0,0);DockPanel.SetDock(arrow,Dock.Right);
                row.Children.Add(arrow);
            }
            row.Children.Add(Stack(text,detail));
            string name=label+"  ·  "+value;
            if(busy){
                sections.Children.Add(new Border{Child=row,Padding=new Thickness(13,9,13,9),
                    Background=Paint(Bg),CornerRadius=new CornerRadius(9),Margin=new Thickness(3),ToolTip=name});
                return;
            }
            var button=Btn("",()=>{
                packageSection=open?"":id;
                packageList=false;packagePage=0;
                if(open)RefreshPackages();else ScrollMaintenance();
            },open,stretch:true,radius:9);
            button.Height=60;button.Margin=new Thickness(3);
            button.Padding=new Thickness(13,0,13,0);button.Content=row;button.ToolTip=name;
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            System.Windows.Automation.AutomationProperties.SetItemStatus(button,open?"▾":"▸");
            sections.Children.Add(button);
        }
        Section("all","box",Tr("System packages"),count,Ink);
        Section("security","Security",Tr("Security"),fixes,(packageOffer==null?N("securityUpdates"):security)>0?Amber:Teal);
        if(ubuntu)Section("ubuntu","Server","Ubuntu",version,release!=""&&release!="none"?Teal:Ink);
        Section("restart","transactions",Tr("Restart"),restartState,reboot?Amber:Muted);
        box.Children.Add(sections);
        string status=BenchmarkActive?Tr("Bench.running"):packageStatus;
        if(packageBusy&&status=="")status=Tr("Pkg.checking");
        if(!apt&&status==""&&!busy&&packageSection=="")status=Tr("Pkg.unavailable");
        if(status!=""){
            var info=WrapText(status,13,busy?Teal:Muted,busy);
            info.Margin=new Thickness(2,10,2,0);box.Children.Add(info);
        }
        if(busy||packageSection=="")return Card(box);
        void Detail(string caption,params UIElement[] controls){
            var row=Pair(WrapText(caption,13,Muted),Line(controls));
            row.Margin=new Thickness(2,9,0,0);box.Children.Add(row);
        }
        if(packageSection=="restart"){
            var restart=ActionButton(Tr("Pkg.restart"),()=>Pick("reboot",Tr("Pkg.restart")),
                MaintenanceReady&&d.S("rebootKey")!="");
            restart.Foreground=Paint(Red);
            Detail(Tr("Pkg.restartAsk"),restart);
        }else if(!apt){
            Detail(Tr("Pkg.unavailable"));
        }else if(packageSection=="ubuntu"&&ubuntu){
            Detail(Tr("Pkg.preflight"),ActionButton(Tr("Ubuntu.upgrade"),()=>CheckRelease(),ready,true));
        }else if(packageSection=="all"||packageSection=="security"){
            bool protection=packageSection=="security";
            int total=protection?security:items.Length;
            string group=Tr(protection?"Security":"System packages");
            if(packageOffer==null)Detail(Tr("Pkg.checkFirst"));
            else if(total==0)Detail(Tr("Pkg.none"));
            else{
                string selection=packageSection,description=group+"  × "+total;
                Detail(description,
                    ActionButton(Tr("Version")+(packageList?"  ▴":"  ▾"),()=>{packageList=!packageList;if(packageList)ScrollMaintenance();else RefreshPackages();},true,packageList),
                    ActionButton(Tr("Pkg.get"),()=>Pick(selection,description),ready),
                    ActionButton(Tr("Pkg.install"),()=>Pick(selection,description,true),canInstall,true));
                if(packageList){
                    // Keep original offer indexes when showing only security packages.
                    var ids=Enumerable.Range(0,items.Length).Where(i=>!protection||items[i].S("security")=="True").ToArray();
                    const int size=8;
                    int start=packagePage*size;
                    if(total>size){
                        var pages=Line(ActionButton("‹",()=>{packagePage--;RefreshPackages();},start>0),
                            T((start+1)+"–"+Math.Min(start+size,total)+" / "+total+"  ",12,Muted),
                            ActionButton("›",()=>{packagePage++;RefreshPackages();},start+size<total));
                        Detail(Tr("Period.before")+"  →  "+Tr("Period.after"),pages);
                    }
                    foreach(int index in ids.Skip(start).Take(size)){
                        var r=items[index];string id=index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        string versions=r.S("current")+"  →  "+r.S("candidate");
                        string name=r.S("name")+"   "+versions;
                        bool secure=r.S("security")=="True";
                        box.Children.Add(ReportFold("offer/"+id,r.S("name"),secure?"Security":"box",secure?Teal:Muted,versions,false,()=>{
                            var actions=Line(ActionButton(Tr("Pkg.get"),()=>Pick(id,name),ready),
                                ActionButton(Tr("Pkg.install"),()=>Pick(id,name,true),canInstall,true));
                            actions.HorizontalAlignment=HorizontalAlignment.Right;
                            return actions;
                        },true));
                    }
                }
            }
        }
        return Card(box);
    }
}
