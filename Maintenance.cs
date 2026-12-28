using System;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    readonly Border agentBar=new Border{Visibility=Visibility.Collapsed};
    Row ubuntuSnapshot,updateSnapshot;
    string agentAction="",agentSelection="",agentPhase="",agentId="";
    DateTime agentTime;
    void HideAgentBar(){agentBar.Child=null;agentBar.Visibility=Visibility.Collapsed;}
    void ResetAgentMaintenance(){
        scrollToMaintenance=false;ubuntuSnapshot=updateSnapshot=null;
        agentAction=agentSelection=agentPhase=agentId="";
        HideAgentBar();
    }
    void StoreInventory(Row answer,bool ubuntu){
        var copy=new Row(answer);
        copy.Remove("ticket");copy.Remove("key");
        copy["snapshotId"]=Guid.NewGuid().ToString("N");
        copy["snapshotUtc"]=DateTime.UtcNow.ToString("O");
        copy["os"]=latestRow.S("osName");
        if(ubuntu)ubuntuSnapshot=copy;else updateSnapshot=copy;
        if(copy.ContainsKey(ubuntu?"third":"items"))ArchiveUpdate(copy,ubuntu?"ubuntu":"updates");
    }
    Row InventoryPage(Row source,bool ubuntu,int offset){
        string key=ubuntu?"compat":"items";
        var rows=source.Rows(key).ToArray();
        var result=new Row(source);
        result[key]=rows.Skip(offset).Take(20).ToArray();
        result["total"]=ubuntu?source.N("third"):rows.Length;
        result["truncated"]=ubuntu&&source.N("third")>rows.Length;
        result["nextOffset"]=offset+20<rows.Length?(object)(offset+20):null;
        result["stale"]=Stale(latestRow)||!DateTimeOffset.TryParse(source.S("snapshotUtc"),out var at)||
            DateTimeOffset.UtcNow-at>TimeSpan.FromMinutes(5);
        return result;
    }
    async Task<string> AgentInventory(bool ubuntu,int offset,string snapshot,Func<bool> allowed){
        if(offset<0||offset>4096||offset>0&&snapshot=="")return "Error: Supply the previous snapshotId and offset.";
        var source=ubuntu?ubuntuSnapshot:updateSnapshot;
        if(snapshot!=""){
            if(source==null||source.S("snapshotId")!=snapshot)return "Error: Snapshot expired.";
        }else{
            if(!PackageReady||Stale(latestRow)||ubuntu&&latestRow.S("ubuntu")!="True")return "Error: Server offline, busy or unsupported.";
            int session=opsSession;
            packageBusy=true;
            Row answer;
            try{answer=await OpsRequest(ubuntu?"release audit":"updates list");}
            finally{if(session==opsSession){packageBusy=false;RefreshPackages();}}
            if(!allowed()||session!=opsSession)return "Error: Connection changed.";
            if(answer==null)return "Error: Inventory unavailable.";
            StoreInventory(answer,ubuntu);
            source=ubuntu?ubuntuSnapshot:updateSnapshot;
            if(ubuntu&&agentPhase!="pending"&&agentPhase!="reviewing")
                AgentBanner("Ubuntu   ·   "+Tr("Ubuntu.third")+"  "+Num(source.N("third")),()=>{
                    if(maintenanceOverlay!=null||!MaintenanceReady||packageChoice!=""||releaseBackup||releaseAccess||ubuntuSnapshot==null){Note(Tr("Pkg.busy"));return;}
                    HideAgentBar();SelectPage(1);selectedUpdate="";CloseRelease();releaseView=true;releaseReport=source;
                    ScrollMaintenance();
                },HideAgentBar);
        }
        return new JavaScriptSerializer().Serialize(InventoryPage(source,ubuntu,offset));
    }
    void AgentBanner(string caption,Action review,Action dismiss){
        var panel=Pair(T("MCP    ·    "+caption,14,Teal,true),
            Line(Btn(Tr("Cancel"),dismiss),Btn(Tr("Open"),review,true)));
        panel.Margin=new Thickness(18,4,18,4);agentBar.Child=panel;
        agentBar.Background=Paint(Bg);agentBar.Visibility=Visibility.Visible;
    }
    string AgentStatus(){
        if(agentPhase=="pending"&&DateTime.UtcNow-agentTime>TimeSpan.FromMinutes(5)){
            agentPhase="expired";HideAgentBar();
        }
        return new JavaScriptSerializer().Serialize(new{snapshotUtc=DateTime.UtcNow.ToString("O"),stale=Stale(latestRow),
            requestId=agentId,action=agentAction,selection=agentSelection,phase=agentPhase==""?"none":agentPhase,
            desktopBusy=packageBusy,localConfirmationRequired=true,rebootRequired=Finite(latestRow.N("reboot"))});
    }
    string AgentRequest(string action,string selection){
        AgentStatus();
        if(maintenanceOverlay!=null||!MaintenanceReady||Stale(latestRow)||agentPhase=="pending"||agentPhase=="reviewing"||
            packageChoice!=""||releaseBackup||releaseAccess)return "Error: Desktop busy, viewing another request or offline.";
        if(!new[]{"refresh","download","install","reboot","upgrade"}.Contains(action))return "Error: Invalid action.";
        bool packages=action=="download"||action=="install";
        if(!packages&&selection!=""||packages&&selection!="all"&&selection!="security"&&
            (selection==""||!updateSnapshot.Rows("items").Any(r=>r.S("name")==selection)))return "Error: Select all, security or a package from monitor_updates.";
        if(action=="upgrade"&&latestRow.S("ubuntu")!="True"||action!="reboot"&&!PackageReady)return "Error: Unsupported server.";
        agentAction=action;agentSelection=selection;agentPhase="pending";agentTime=DateTime.UtcNow;
        var id=agentId=Guid.NewGuid().ToString("N");
        string caption=Tr(action=="upgrade"?"Ubuntu.upgrade":action=="reboot"?"Pkg.restart":action=="install"?"Pkg.install":action=="refresh"?"Pkg.check":"Pkg.get");
        if(packages)caption+="   ·   "+(selection=="all"?Tr("System packages"):selection=="security"?Tr("Security"):selection);
        AgentBanner(caption,async ()=>{
            if(id!=agentId||agentPhase!="pending")return;
            if(!MaintenanceReady||Stale(latestRow)||packageChoice!=""||releaseBackup||releaseAccess||settingsStage!=null){Note(Tr("Pkg.busy"));return;}
            HideAgentBar();
            if(DateTime.UtcNow-agentTime>TimeSpan.FromMinutes(5)){agentPhase="expired";Note(Tr("Pkg.expired"));return;}
            agentPhase="reviewing";
            SelectPage(1);selectedUpdate="";CloseRelease();
            if(action=="upgrade"){agentPhase="reviewed";CheckRelease();return;}
            if(action=="reboot"){
                packageInstall=false;packageChoice="reboot";packageLabel="MCP   ·   "+Tr("Pkg.restart");
                packagePrompt++;agentPhase="reviewed";ScrollMaintenance();return;
            }
            await RequestPackages("check");
            if(id!=agentId)return;
            agentPhase=packageOffer==null?"failed":"reviewed";
            if(page!=1||packageOffer==null||!packages){ScrollMaintenance();return;}
            var items=packageOffer.Rows("items").ToArray();
            int index=Array.FindIndex(items,r=>r.S("name")==selection);
            int count=selection=="all"?items.Length:selection=="security"?items.Count(x=>x.S("security")=="True"):index<0?0:1;
            if(count==0){agentPhase="unavailable";Note(Tr("Pkg.expired"));return;}
            packageChoice=index>=0?index.ToString(System.Globalization.CultureInfo.InvariantCulture):selection;
            packageLabel="MCP   ·   "+caption+"   × "+count+(index>=0?"   →   "+items[index].S("candidate"):"");
            packageInstall=action=="install";packagePrompt++;ScrollMaintenance();
        },()=>{if(id==agentId){agentPhase="declined";HideAgentBar();}});
        return AgentStatus();
    }
    // Explicit navigation from an agent request is the only reason to scroll the page.
    bool scrollToMaintenance;
    StackPanel maintenancePage;
    readonly Border maintenanceMetrics=new Border(),maintenanceHost=new Border();
    object maintenanceKey,dialogKey;
    Grid maintenanceOverlay;
    void ScrollMaintenance(){
        scrollToMaintenance=true;
        RefreshPackages();
    }
    void RefreshPackages(){
        if(page==9){refreshBenchmark?.Invoke();return;}
        if(page>1)return;
        if(shownPage==page&&maintenancePage!=null&&body.Content==maintenancePage&&archive==null&&d!=null)
            RenderMaintenance(true);
        else ShowPage(false);
    }
    void RenderMaintenance(bool force=false){
        bool detail=releaseView||packageChoice!=""||selectedUpdate!=""||packageList;
        var key=new{page,opsSession,Loc.Code,MaintenanceReady,PackageReady,packageBusy,BenchmarkActive,
            os=d.S("osName"),apt=d.S("aptAvailable"),ubuntu=d.S("ubuntu"),canInstall=d.S("canInstall"),
            restart=d.S("rebootKey")!="",reboot=N("reboot"),packages=N("updates"),security=N("securityUpdates"),
            savedUpdates.Count,newest=savedUpdates.FirstOrDefault(),updateWarning,packageOffer,packageStatus,packageSection,detail};
        if(force||!key.Equals(maintenanceKey)||detail!=(maintenanceOverlay!=null)){
            maintenanceKey=key;
            maintenanceHost.Child=PackagePanel(false);
            if(!detail)HideMaintenanceOverlay();
            else{
                var next=new{MaintenanceReady,PackageReady,canInstall=d.S("canInstall"),restart=d.S("rebootKey")!=""};
                if(force||maintenanceOverlay==null||!next.Equals(dialogKey)){
                    dialogKey=next;ShowMaintenanceOverlay(PackagePanel(true));
                }
            }
        }
        if(scrollToMaintenance){
            scrollToMaintenance=false;
            if(!detail)maintenanceHost.BringIntoView();
        }
    }
    void HideMaintenanceOverlay(){
        if(maintenanceOverlay==null)return;
        windowStage.Children.Remove(maintenanceOverlay);
        maintenanceOverlay=null;
        if(settingsStage==null&&blockPicker==null)root.IsEnabled=true;
    }
    void DismissMaintenance(){
        if(packageChoice!=""&&packageLabel.StartsWith("MCP   ·   ",StringComparison.Ordinal)&&agentPhase=="reviewed")
            agentPhase="declined";
        if(releaseView&&!packageBusy)packageStatus="";
        packageChoice="";packagePrompt++;selectedUpdate="";packageList=false;
        CloseRelease();HideMaintenanceOverlay();RefreshPackages();
    }
    void ShowMaintenanceOverlay(UIElement content){
        if(maintenanceOverlay==null){
            maintenanceOverlay=new Grid{Background=Paint("#99112338"),Focusable=true};
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(maintenanceOverlay,true);
            KeyboardNavigation.SetTabNavigation(maintenanceOverlay,KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetControlTabNavigation(maintenanceOverlay,KeyboardNavigationMode.Cycle);
            Panel.SetZIndex(maintenanceOverlay,9);
            windowStage.Children.Add(maintenanceOverlay);root.IsEnabled=false;
        }
        var panel=new Border{MaxWidth=990,Margin=new Thickness(24),Padding=new Thickness(24,20,24,20),
            CornerRadius=new CornerRadius(18),Background=Paint(Surface),MaxHeight=680};
        if(releaseView)panel.Child=content;
        else{
            var view=Scroller();
            view.Content=content;panel.Child=view;
            if(packageChoice!=""){panel.VerticalAlignment=VerticalAlignment.Center;panel.MaxWidth=680;}
        }
        maintenanceOverlay.Children.Clear();maintenanceOverlay.Children.Add(panel);
        if(IsActive)maintenanceOverlay.Focus();
    }
}
