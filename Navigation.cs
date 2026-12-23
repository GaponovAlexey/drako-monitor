using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static Loc;

partial class MonitorWindow {
    readonly List<int> tabOrder=new List<int>();
    int pinnedTabs;
    Popup tabOptions;
    static string TabsFile=>Path.Combine(Profile.Root,"tabs.txt");

    void InitTabs(){
        int count=tabs.Length;
        if(!demo)try{
            var saved=File.ReadAllText(TabsFile).Split(',');
            if(int.TryParse(saved[0],out int pins)){
                foreach(var key in saved.Skip(1))
                    if(int.TryParse(key,out int id)&&id>=0&&id<count&&!tabOrder.Contains(id))tabOrder.Add(id);
                pinnedTabs=Math.Max(0,Math.Min(pins,tabOrder.Count));
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        for(int i=0;i<count;i++)if(!tabOrder.Contains(i))tabOrder.Add(i);
        // Keep the original single row. Compact only when the buttons wrap.
        nav.SizeChanged+=(s,e)=>{
            if(nav.Children.Count==0)return;
            var first=(Button)nav.Children[0];
            double height=nav.ActualHeight>first.Height+1?34:46;
            foreach(Button button in nav.Children){
                button.Height=height;
                ((Grid)button.Content).Height=height;
            }
        };
    }
    void SaveTabs(){
        DrawTabs();
        if(demo)return;
        try{
            Directory.CreateDirectory(Profile.Root);
            string tmp=TabsFile+".new";
            File.WriteAllText(tmp,pinnedTabs+","+string.Join(",",tabOrder));
            if(File.Exists(TabsFile))File.Replace(tmp,TabsFile,null);else File.Move(tmp,TabsFile);
        }catch(IOException){Note(Tr("Nav.saveFail"));}catch(UnauthorizedAccessException){Note(Tr("Nav.saveFail"));}
    }
    void TabOptions(Button anchor,int id){
        if(tabOptions!=null)tabOptions.IsOpen=false;
        bool pinned=tabOrder.IndexOf(id)<pinnedTabs;
        var pop=tabOptions=new Popup{PlacementTarget=anchor,Placement=PlacementMode.Bottom,
            AllowsTransparency=true,StaysOpen=false,VerticalOffset=3};
        var pin=Btn(Tr(pinned?"Nav.unpin":"Nav.pin"),()=>{
            pop.IsOpen=false;
            tabOrder.Remove(id);
            if(pinned)pinnedTabs--;
            tabOrder.Insert(pinnedTabs,id);
            if(!pinned)pinnedTabs++;
            SaveTabs();
        },true);
        var reset=Btn(Tr("Nav.reset"),()=>{
            pop.IsOpen=false;tabOrder.Sort();pinnedTabs=0;SaveTabs();
        });
        reset.Margin=new Thickness(2,4,2,0);
        var panel=Stack(pin,reset);
        panel.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){pop.IsOpen=false;anchor.Focus();e.Handled=true;}};
        pop.Child=new Border{Background=Paint(Surface),CornerRadius=new CornerRadius(12),Padding=new Thickness(7),Child=panel,
            Margin=new Thickness(8),Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=12,ShadowDepth=2,Opacity=.25}};
        pop.IsOpen=true;pin.Focus();
    }
    void DrawTabs(){
        if(tabOptions!=null)tabOptions.IsOpen=false;
        double height=nav.Children.Count==0?46:((Button)nav.Children[0]).Height;
        nav.Children.Clear();
        var titles=tabs;
        foreach(int id in tabOrder){
            var b=Tab(titles[id],()=>SelectPage(id),page==id);
            var box=(Grid)b.Content;
            b.Height=box.Height=height;
            bool pinned=tabOrder.IndexOf(id)<pinnedTabs;
            if(pinned){
                box.Children.Add(new System.Windows.Shapes.Path{
                    Data=Geometry.Parse("M1,0 L8,0 7,4 9,6 5,6 4.5,10 4,6 0,6 2,4 Z"),
                    Fill=Paint(Teal),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
                    Margin=new Thickness(-3,2,0,0),IsHitTestVisible=false});
            }
            b.ToolTip=Tr(pinned?"Nav.unpin":"Nav.pin")+"   ·   "+Tr("Nav.hint");
            b.PreviewMouseRightButtonUp+=(s,e)=>{e.Handled=true;TabOptions(b,id);};
            b.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Apps||(e.Key==Key.F10&&Keyboard.Modifiers==ModifierKeys.Shift)){
                    e.Handled=true;TabOptions(b,id);
                }
            };
            EnableTabMove(b,id);
            nav.Children.Add(b);
        }
    }
    void EnableTabMove(Button b,int id){
        Point start=new Point();
        bool moving=false;
        int slot=-1;
        Border marker=null;
        void ClearMarker(){
            if(marker?.Parent is Grid parent)parent.Children.Remove(marker);
            marker=null;slot=-1;
        }
        void Finish(){
            ClearMarker();moving=false;b.Opacity=1;b.Cursor=Cursors.Hand;
        }
        void Track(Point pos){
            ClearMarker();
            if(pos.X<0||pos.X>nav.ActualWidth||pos.Y<0||pos.Y>nav.ActualHeight)return;
            int index=tabOrder.IndexOf(id);
            int lo=index<pinnedTabs?0:pinnedTabs,hi=index<pinnedTabs?pinnedTabs:tabOrder.Count;
            int target=-1;
            bool after=false;
            for(int i=0;i<nav.Children.Count;i++){
                var item=(Button)nav.Children[i];
                var p=item.TranslatePoint(new Point(),nav);
                if(pos.Y<p.Y||pos.Y>=p.Y+item.ActualHeight)continue;
                target=i;
                after=pos.X>=p.X+item.ActualWidth/2;
                if(pos.X<p.X+item.ActualWidth)break;
            }
            if(target<0)return;
            slot=Math.Max(lo,Math.Min(hi,target+(after?1:0)));
            if(slot==index||slot==index+1)return;
            if(slot!=target+(after?1:0)){after=slot==hi;target=after?hi-1:lo;}
            var box=(Grid)((Button)nav.Children[target]).Content;
            marker=new Border{Background=Paint(Teal),Width=3,CornerRadius=new CornerRadius(2),
                HorizontalAlignment=after?HorizontalAlignment.Right:HorizontalAlignment.Left,
                Margin=new Thickness(-5,6,-5,6),IsHitTestVisible=false};
            box.Children.Add(marker);
        }
        b.PreviewMouseLeftButtonDown+=(s,e)=>start=e.GetPosition(nav);
        b.PreviewMouseMove+=(s,e)=>{
            if(!b.IsMouseCaptured||e.LeftButton!=MouseButtonState.Pressed)return;
            var pos=e.GetPosition(nav);
            if(!moving&&Math.Abs(pos.X-start.X)<SystemParameters.MinimumHorizontalDragDistance&&
               Math.Abs(pos.Y-start.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            moving=true;e.Handled=true;b.Opacity=.55;b.Cursor=Cursors.SizeAll;Track(pos);
        };
        b.PreviewMouseLeftButtonUp+=(s,e)=>{
            if(!moving)return;
            e.Handled=true;Track(e.GetPosition(nav));
            int from=tabOrder.IndexOf(id),to=slot>from?slot-1:slot;
            b.ReleaseMouseCapture();Finish();
            if(to<0||to==from)return;
            tabOrder.RemoveAt(from);tabOrder.Insert(to,id);SaveTabs();
        };
        b.LostMouseCapture+=(s,e)=>Finish();
        b.PreviewKeyDown+=(s,e)=>{if(moving&&e.Key==Key.Escape){e.Handled=true;b.ReleaseMouseCapture();}};
    }
}
