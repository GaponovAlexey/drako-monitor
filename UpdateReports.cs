using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using static Loc;
using static Stats;
using Row=System.Collections.Generic.Dictionary<string,object>;

partial class MonitorWindow {
    const int UpdateLimit=30;
    readonly List<Row> savedUpdates=new List<Row>();
    Task updateReads=Task.CompletedTask,updateWrites=Task.CompletedTask;
    string selectedUpdate="";

    bool updateWarning;
    static string UpdateFolder(string scope)=>Path.Combine(Profile.Root,"update-reports",scope);
    static byte[] UpdateEntropy(string scope,string file)=>Encoding.UTF8.GetBytes("updates-v1/"+scope+"/"+file);
    static JavaScriptSerializer UpdateJson()=>new JavaScriptSerializer{MaxJsonLength=4194304};
    async Task RestoreUpdates(string scope){
        savedUpdates.Clear();selectedUpdate="";updateWarning=false;
        await updateWrites;
        var restored=new List<Row>();bool failed=false;
        try{
            await Task.Run(()=>{
                var dir=UpdateFolder(scope);
                if(!Directory.Exists(dir))return;
                foreach(var path in ReportFiles(dir).Take(UpdateLimit)){
                    try{
                        var name=Path.GetFileName(path);
                        if(new FileInfo(path).Length>5*1024*1024)throw new InvalidDataException();
                        var data=ProtectedData.Unprotect(File.ReadAllBytes(path),UpdateEntropy(scope,name),DataProtectionScope.CurrentUser);
                        var row=UpdateJson().Deserialize<Row>(Encoding.UTF8.GetString(data));
                        if(row.S("snapshotId")!=name.Substring(20,32)||!DateTimeOffset.TryParse(row.S("snapshotUtc"),out _))throw new InvalidDataException();
                        restored.Add(row);
                    }catch{failed=true;}
                }
            });
        }catch{failed=true;}
        if(scope!=mcpProfile||quitting)return;
        foreach(var r in restored)
            if(savedUpdates.Count<UpdateLimit&&!savedUpdates.Any(x=>x.S("snapshotId")==r.S("snapshotId")))savedUpdates.Add(r);
        updateWarning|=failed;
        if(failed)Note(Tr("Mcp.archiveError"));
        if(page<=1&&shownPage==page&&maintenancePage!=null&&body.Content==maintenancePage&&archive==null&&d!=null)
            RenderMaintenance();
    }
    // Saved reports are display-only. Never restore package keys, release tickets or agent snapshots.
    Row LastCheck(string os,bool release){
        if(os=="")return null;
        return savedUpdates.FirstOrDefault(r=>r.S("os")==os&&(release
            ?(r.S("kind")=="ubuntu"&&r.ContainsKey("target"))||(r.S("kind")=="updates"&&r.ContainsKey("release"))
            :r.S("kind")=="updates"&&r.ContainsKey("items")));
    }
    static string CheckedVersion(Row r)=>r.S(r.S("kind")=="ubuntu"?"target":"release");
    static string CheckDate(Row r){
        return DateTimeOffset.TryParse(r.S("snapshotUtc"),out var stamp)
            ?Tr("Update.last")+"   "+stamp.LocalDateTime.ToString("dd.MM.yyyy  HH:mm"):"";
    }
    Row BeginUpdate(string kind,Row[] items){
        var receipt=new Row{{"snapshotId",Guid.NewGuid().ToString("N")},{"snapshotUtc",DateTime.UtcNow.ToString("O")},
            {"items",items},{"outcome","unconfirmed"},{"kind",kind}};
        ArchiveUpdate(receipt,kind);return receipt;
    }
    void FinishUpdate(Row receipt,string outcome){
        receipt["outcome"]=outcome;receipt["answeredUtc"]=DateTime.UtcNow.ToString("O");
        ArchiveUpdate(receipt,receipt.S("kind"));
    }
    void ArchiveUpdate(Row data,string kind){
        if(demo||Profile.FirstRun||string.IsNullOrEmpty(mcpProfile))return;
        var scope=mcpProfile;
        var row=new Row(data);
        row.Remove("key");row.Remove("ticket");
        row["kind"]=kind;
        if(!row.ContainsKey("snapshotId"))row["snapshotId"]=Guid.NewGuid().ToString("N");
        if(!row.ContainsKey("snapshotUtc"))row["snapshotUtc"]=DateTime.UtcNow.ToString("O");
        if(!row.ContainsKey("os"))row["os"]=latestRow.S("osName");
        string file=DateTimeOffset.Parse(row.S("snapshotUtc")).UtcDateTime.Ticks.ToString("D19",System.Globalization.CultureInfo.InvariantCulture)+"-"+row.S("snapshotId")+".report";
        savedUpdates.RemoveAll(x=>x.S("snapshotId")==row.S("snapshotId"));
        savedUpdates.Insert(0,row);
        if(savedUpdates.Count>UpdateLimit)savedUpdates.RemoveAt(UpdateLimit);
        updateWrites=WriteAfter(updateWrites);
        async Task WriteAfter(Task prior){
            try{
                await prior;
                await Task.Run(()=>{
                    var dir=UpdateFolder(scope);Directory.CreateDirectory(dir);
                    var path=Path.Combine(dir,file);
                    var dataBytes=Encoding.UTF8.GetBytes(UpdateJson().Serialize(row));
                    if(dataBytes.Length>4194304)throw new InvalidDataException();
                    var encrypted=ProtectedData.Protect(dataBytes,UpdateEntropy(scope,file),DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(path+".part",encrypted);
                    if(File.Exists(path))File.Replace(path+".part",path,null);else File.Move(path+".part",path);
                    foreach(string old in ReportFiles(dir).Skip(UpdateLimit))File.Delete(old);
                });
            }catch{if(scope==mcpProfile){updateWarning=true;Note(Tr("Mcp.archiveError"));}}
        }
    }
    string UpdateHistoryReply(string id,int offset){
        if(offset<0)return "Error: Invalid offset.";
        var json=UpdateJson();
        if(id==""){
            if(offset!=0)return "Error: Supply snapshotId for details.";
            return json.Serialize(new{snapshotUtc=DateTime.UtcNow.ToString("O"),stale=false,archiveWarning=updateWarning,
                reports=savedUpdates.Select(x=>new{snapshotId=x.S("snapshotId"),snapshotUtc=x.S("snapshotUtc"),
                    kind=x.S("kind"),os=x.S("os"),target=x.S("target"),outcome=x.S("outcome"),
                    total=x.ContainsKey("third")?x.N("third"):x.Rows("items").Count()}).ToArray()});
        }
        var r=savedUpdates.FirstOrDefault(x=>x.S("snapshotId")==id);
        if(r==null)return "Error: Unknown saved report.";
        var result=InventoryPage(r,r.ContainsKey("third"),offset);
        result["historical"]=true;result["stale"]=true;
        return json.Serialize(result);
    }
    readonly Dictionary<string,bool> reportFolds=new Dictionary<string,bool>();
    readonly Dictionary<string,int> reportOffsets=new Dictionary<string,int>();
    Row reportView;
    void ResetReportView(){
        reportFolds.Clear();reportOffsets.Clear();reportView=null;
    }
    void UseReport(Row r){
        if(reportView==r)return;
        ResetReportView();reportView=r;
    }
    static Border ReportBadge(string label,string color){
        return new Border{Child=T(label,12,color,true),Padding=new Thickness(9,4,9,4),
            CornerRadius=new CornerRadius(7),Background=Paint(Bg),Margin=new Thickness(5,0,0,0)};
    }
    static UIElement ReportIcon(string icon,string text,string color){
        var label=T(text,13,color,true);label.Margin=new Thickness(8,0,0,0);
        return Line(Symbol(icon,17,color),label);
    }
    UIElement ReportFold(string id,string title,string icon,string color,string summary,bool initial,Func<UIElement> content,bool inner=false){
        var details=new Border{Margin=new Thickness(inner?32:12,3,12,8)};
        var arrow=T("",15,color,true);arrow.Width=22;arrow.TextAlignment=TextAlignment.Center;
        bool open=reportFolds.TryGetValue(id,out bool state)?state:initial;
        Button header=null;
        header=Btn("",()=>{open=!open;reportFolds[id]=open;Sync();},stretch:true);
        header.Padding=new Thickness(12,7,10,7);header.Margin=new Thickness(0);header.Height=double.NaN;
        header.MinHeight=inner?38:44;
        if(inner)header.Background=System.Windows.Media.Brushes.Transparent;
        var label=T(title,inner?13:14,inner?Ink:color,true);label.MaxWidth=380;label.ToolTip=title;label.Margin=new Thickness(9,0,0,0);
        var info=WrapText(summary,12,inner?Muted:color,!inner);
        info.TextAlignment=TextAlignment.Right;info.VerticalAlignment=VerticalAlignment.Center;
        info.Margin=new Thickness(12,0,9,0);
        var fields=new DockPanel();
        DockPanel.SetDock(arrow,Dock.Right);fields.Children.Add(arrow);
        fields.Children.Add(Line(Symbol(icon,inner?15:18,color),label));fields.Children.Add(info);
        header.Content=fields;
        System.Windows.Automation.AutomationProperties.SetName(header,title+"  "+summary);
        void Sync(){
            arrow.Text=open?"▾":"▸";
            if(open&&details.Child==null)details.Child=content();
            details.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetItemStatus(header,open?"▾":"▸");
        }
        Sync();
        var section=Stack(header,details);section.Margin=new Thickness(0,inner?1:6,0,0);
        return section;
    }
    UIElement ReportList(string id,Row[] items,Func<Row,UIElement> render){
        const int size=10;
        var panel=Stack();
        int offset=reportOffsets.TryGetValue(id,out var value)?value:0;
        void Display(){
            panel.Children.Clear();reportOffsets[id]=offset;
            foreach(var item in items.Skip(offset).Take(size))panel.Children.Add(render(item));
            if(items.Length<=size)return;
            var prev=Btn("‹",()=>{offset-=size;Display();});
            var next=Btn("›",()=>{offset+=size;Display();});
            prev.IsEnabled=offset>0;next.IsEnabled=offset+size<items.Length;
            System.Windows.Automation.AutomationProperties.SetName(prev,Tr("Previous page"));
            System.Windows.Automation.AutomationProperties.SetName(next,Tr("Next page"));
            var pages=Line(prev,T("  "+(offset+1)+"–"+Math.Min(offset+size,items.Length)+" / "+items.Length+"  ",12,Muted),next);
            pages.HorizontalAlignment=HorizontalAlignment.Right;
            panel.Children.Add(pages);
        }
        Display();return panel;
    }
    void ShowCompatibility(StackPanel box,Row r){
        if(r.S("target")==""||r.S("target")=="none")return;
        UseReport(r);
        var rows=r.Rows("compat").ToArray();
        if(r.N("third")<0){box.Children.Add(WrapText(Tr("Compat.unknown"),13,Amber));return;}
        if(rows.Length==0)return;
        var issues=rows.Where(x=>x.S("status")!="available").ToArray();
        var ok=rows.Where(x=>x.S("status")=="available").ToArray();
        UIElement Package(Row p){
            string status=p.S("status");
            bool good=status=="available";
            string current=(p.S("source")=="PGDG"?"PGDG  ":"")+p.S("installed");
            string target=p.S("candidate")==""?"—":p.S("provider")+"  "+p.S("candidate");
            string name=p.S("name")+"   ·   "+p.S("arch");
            string direction=status=="older"?"↓  "+Tr("Release.older"):
                p.S("candidate")==""?"":p.S("candidate")==p.S("installed")?Tr("Release.same"):
                p.S("direction")=="newer"?"↑  "+Tr("Release.newer"):p.S("direction")=="same"?Tr("Release.same"):"";
            if(direction!="")name+="    "+direction;
            return ReportFold("pkg/"+name,name,"box",good?Teal:Amber,
                good?current+"   →   "+target:Tr("Compat."+status),!good,()=>{
                    var detail=Stack();
                    if(!good)detail.Children.Add(WrapText(current+"   →   "+target,13,Ink,true));
                    else detail.Children.Add(T(Tr("Compat.available"),12,Teal));
                    if(!good){
                        string key=status=="switch"?"switch":status=="dependency"?"dependency":status=="older"?"older":"missing";
                        var help=WrapText(Tr("Compat.help."+key),13,Ink);
                        help.Margin=new Thickness(0,4,0,4);detail.Children.Add(help);
                    }
                    if(p.S("unresolved")!="")detail.Children.Add(WrapText(p.S("unresolved"),12,Amber));
                    if(p.S("oldUnresolved")!="")detail.Children.Add(WrapText(Tr("Compat.old")+"   "+p.S("oldUnresolved"),12,Muted));
                    return detail;
                },true);
        }
        if(issues.Length>0)box.Children.Add(ReportFold("attention",Tr("Insight.actions"),"Security",Amber,
            Num(issues.Length),true,()=>ReportList("attention",issues,Package)));
        if(ok.Length>0)box.Children.Add(ReportFold("available",Tr("Compat.available"),"box",Teal,
            Num(ok.Length)+" / "+Num(r.N("third")),false,()=>ReportList("available",ok,Package)));
        var hint=WrapText(Tr("Compat.scope"),12,Muted);hint.Margin=new Thickness(3,9,0,0);
        box.Children.Add(hint);
        if(r.N("third")>rows.Length)box.Children.Add(T(Tr("Ops.limit"),12,Amber));
    }
    UIElement SavedUpdatePanel(StackPanel box){
        int i=savedUpdates.FindIndex(x=>x.S("snapshotId")==selectedUpdate);
        if(i<0){selectedUpdate="";return box;}
        var r=savedUpdates[i];UseReport(r);
        void Go(int index){selectedUpdate=savedUpdates[index].S("snapshotId");RefreshPackages();}
        var prev=Btn("‹",()=>Go(i+1));prev.IsEnabled=i+1<savedUpdates.Count;
        var next=Btn("›",()=>Go(i-1));next.IsEnabled=i>0;
        System.Windows.Automation.AutomationProperties.SetName(prev,Tr("Update.history")+" ‹");
        System.Windows.Automation.AutomationProperties.SetName(next,Tr("Update.history")+" ›");
        string when=DateTimeOffset.Parse(r.S("snapshotUtc")).LocalDateTime.ToString("dd.MM.yyyy   HH:mm:ss");
        var close=Btn(Tr("Close"),DismissMaintenance);
        var nav=Line(prev,T("  "+(i+1)+" / "+savedUpdates.Count+"  ",12,Muted,true),next,close);
        var title=Heading(Tr("Update.history"),"Server",15);
        var meta=WrapText(Tr("Update.archived")+"   ·   "+when,12,Muted);
        meta.Margin=new Thickness(0,3,0,0);
        var top=Pair(Stack(title,meta),nav);top.Margin=new Thickness(0,0,0,10);box.Children.Add(top);
        string type=r.S("kind");
        if(type=="ubuntu"){
            string target=r.S("target")==""?"—":r.S("target")=="none"?Tr("Pkg.current"):r.S("target");
            bool restart=r.S("reboot")=="True";
            string Count(string key)=>r.N(key)>=0?Num(r.N(key)):"—";
            var direction=ReleaseDirection(r.S("os"),r.S("target"));
            var version=Stack();
            if(direction.caption!="")version.Children.Add(WrapText(direction.caption+"    "+direction.brief,17,direction.color,true));
            version.Children.Add(WrapText(r.S("os")+"    →    "+target,12,Muted));
            version.VerticalAlignment=VerticalAlignment.Center;
            var badges=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            badges.Children.Add(ReportBadge(Tr("System packages")+"   "+Count("pending"),r.N("pending")>0?Amber:Muted));
            badges.Children.Add(ReportBadge(Tr("Ubuntu.third")+"   "+Count("third"),Muted));
            badges.Children.Add(ReportBadge(Tr(restart?"Pkg.reboot":"Ubuntu.noRestart"),restart?Amber:Teal));
            var summary=new Grid();
            summary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});
            summary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});
            Grid.SetColumn(badges,1);summary.Children.Add(version);summary.Children.Add(badges);
            summary.Margin=new Thickness(0,1,0,8);box.Children.Add(summary);
            bool Pass(string key)=>r.S(key)=="True";
            bool healthy=Pass("healthy")&&!Pass("busy")&&Pass("ssh")&&Pass("auth")&&Pass("space")&&Pass("tools")&&r.N("held")==0;
            string Check(string key)=>Pass(key)?" ✓":" !";
            box.Children.Add(ReportFold("system",Tr("Update.checks"),"Server",healthy?Ink:Amber,
                "APT"+Check("healthy")+"     SSH"+Check("ssh")+"     sudo"+Check("auth"),!healthy,()=>{
                    var facts=Stack(
                        Pair(ReportIcon("Security","APT / dpkg",Teal),T(Tr("Ubuntu.held")+"   "+Count("held")+"    ·    tmux / screen"+Check("tools"),12,Muted)),
                        Pair(ReportIcon("disk",Tr("Available"),Pass("space")?Teal:Amber),T("/   "+Size(r.N("free"))+"      /var   "+Size(r.N("var"))+"      /boot   "+Size(r.N("boot")),12,Muted)),
                        Pair(ReportIcon("archive","pgBackRest",Teal),T(Tr("Last backup")+"    "+ShortDate(r.N("backup")),12,Muted)));
                    foreach(FrameworkElement fact in facts.Children)fact.Margin=new Thickness(0,6,0,4);
                    if(Pass("busy"))facts.Children.Add(WrapText(Tr("Pkg.busy"),12,Amber));
                    return facts;
                }));
            if(r.S("target")=="")box.Children.Add(WrapText(Tr("Pkg.unknown")+"  ·  "+Tr("Release.noOffer"),13,Amber));
            else if(r.S("target")!="none"&&r.Rows("compat").Any(x=>x.S("status")!="available")){
                var advice=WrapText(ReleaseAdvice(r),13,Ink,true);
                advice.Margin=new Thickness(3,12,3,2);box.Children.Add(advice);
            }
            ShowCompatibility(box,r);
        }else{
            var items=r.Rows("items").ToArray();
            var name=Tr(type=="install"?"Pkg.install":type=="download"?"Pkg.get":type=="reboot"?"Pkg.restart":type=="upgrade"?"Ubuntu.upgrade":"System packages");
            string outcome=r.S("outcome");
            box.Children.Add(Pair(T(r.S("os"),16,Ink,true),ReportBadge(Tr("Security")+"   "+items.Count(x=>x.S("security")=="True"),Teal)));
            if(outcome!="")box.Children.Add(WrapText(Tr(outcome=="completed"?(type=="install"?"Pkg.installed":"Pkg.saved"):
                outcome=="requested"?"Update.requested":"Update.unconfirmed"),13,outcome=="completed"?Teal:Amber,true));
            if(items.Length==0)box.Children.Add(T(name+"   ·   0",13,Muted));
            else box.Children.Add(ReportFold("updates",name,"box",Ink,Num(items.Length),true,()=>ReportList("updates",items,x=>{
                bool security=x.S("security")=="True";
                var row=Columns(2,ReportIcon(security?"Security":"box",x.S("name"),security?Teal:Ink),
                    WrapText(x.S("current")+"    →    "+x.S("candidate"),12,Muted));
                row.Margin=new Thickness(0,7,0,7);return row;
            })));
        }
        return box;
    }
}
