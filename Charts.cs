using static Loc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;
using System.Windows.Input;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;

partial class MonitorWindow {
    const string Ink="#172840",Muted="#506580",Teal="#00796F",Blue="#2C66CD",Violet="#7852CE",Amber="#B3620B",Red="#BE3843",Bg="#F4F7FA";
    static readonly Dictionary<string,Brush> palette=new Dictionary<string,Brush>();
    static Brush Paint(string c){
        if(!palette.ContainsKey(c)){
            palette.Add(c,LiveBrush(c));
        }
        return palette[c];
    }
    static TextBlock T(string text,double sz=14,string color=Ink,bool bold=false){
        return new TextBlock{Text=text,FontFamily=Inter,FontSize=Math.Max(14,sz+2),Foreground=Paint(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    }
    static StackPanel Stack(params UIElement[] children){
        var p=new StackPanel(); foreach(var c in children)p.Children.Add(c); return p;
    }
    static StackPanel Line(params UIElement[] children){
        var p=Stack(children); p.Orientation=Orientation.Horizontal;return p;
    }
    static Grid Pair(UIElement left,UIElement right){
        var p=new Grid();p.ColumnDefinitions.Add(new ColumnDefinition());
        p.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        Grid.SetColumn(right,1);p.Children.Add(left);p.Children.Add(right);return p;
    }
    // A heading breaks between words, never inside one. The unused sort arrow gives way first, then the type shrinks.
    static void FitHeading(Grid grid,int column,TextBlock text,double taken,FrameworkElement spare=null){
        var probe=new TextBlock{FontFamily=text.FontFamily,FontWeight=FontWeights.SemiBold};
        double full=text.FontSize;
        grid.SizeChanged+=(s,e)=>{
            double room=grid.ColumnDefinitions[column].ActualWidth-taken,need=0;
            probe.FontSize=full;
            foreach(var word in text.Text.Split(' ')){
                probe.Text=word;probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                need=Math.Max(need,probe.DesiredSize.Width+1);
            }
            if(spare!=null){
                bool tight=room>0&&need>room;
                spare.Visibility=tight?Visibility.Collapsed:Visibility.Visible;
                if(tight)room+=spare.Width;
            }
            text.FontSize=need<=room||room<=0?full:Math.Max(10.5,full*room/need);
        };
    }
    // Below the given width the right part moves under the left one.
    static Grid Folding(double width,UIElement left,UIElement right){
        var p=Pair(left,right);
        foreach(var height in new[]{GridLength.Auto,new GridLength(0),GridLength.Auto})p.RowDefinitions.Add(new RowDefinition{Height=height});
        p.SizeChanged+=(s,e)=>{
            bool fold=e.NewSize.Width<width;
            p.RowDefinitions[1].Height=new GridLength(fold?6:0);
            Grid.SetRow(right,fold?2:0);Grid.SetColumn(right,fold?0:1);
            Grid.SetColumnSpan(left,fold?2:1);Grid.SetColumnSpan(right,fold?2:1);
        };
        return p;
    }
    static UniformGrid Columns(int n,params UIElement[] cells){
        var g=new UniformGrid{Columns=n}; foreach(var c in cells)g.Children.Add(c);return g;
    }
    static Border Card(UIElement content){
        return new WallpaperCard{Background=Paint("wallCard"),CornerRadius=new CornerRadius(13),Margin=new Thickness(6),Padding=new Thickness(17,13,17,14),Child=content,
            Effect=new DropShadowEffect{BlurRadius=10,ShadowDepth=2,Direction=270,Opacity=.07,Color=Color.FromRgb(29,56,86)}};
    }
    static readonly Dictionary<(bool,double),ControlTemplate> buttonStyles=new Dictionary<(bool,double),ControlTemplate>();
    static ControlTemplate ButtonStyle(bool stretch,double radius){
        if(buttonStyles.TryGetValue((stretch,radius),out var existing))return existing;
        var root=new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.CornerRadiusProperty,new CornerRadius(radius));
        root.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
        root.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var cp=new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty,stretch?HorizontalAlignment.Stretch:HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        root.AppendChild(cp);
        return buttonStyles[(stretch,radius)]=new ControlTemplate(typeof(Button)){VisualTree=root};
    }
    static Button Btn(string label,Action action,bool selected=false,bool dark=false,bool stretch=false,double radius=8){
        var b=new Button{Content=label,Foreground=Paint(dark?"#FFFFFF":selected?Teal:Muted),Background=Paint(dark?"#133B43":selected?"#D9F4ED":Bg),
            Padding=new Thickness(dark?15:10,0,dark?15:10,0),Height=dark?42:38,
            VerticalAlignment=VerticalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center,Margin=new Thickness(2,0,2,0),FontWeight=FontWeights.SemiBold,FontSize=15,Cursor=Cursors.Hand,BorderThickness=new Thickness(0)};
        b.Template=ButtonStyle(stretch,radius);
        b.IsEnabledChanged+=(s,e)=>b.Opacity=b.IsEnabled?1:.48;
        b.MouseEnter+=(s,e)=>{if(b.IsEnabled)b.Opacity=.77;};b.MouseLeave+=(s,e)=>b.Opacity=b.IsEnabled?1:.48;
        b.Click+=(s,e)=>action();return b;
    }
    static Border Metric(string title,string val,string sub,string color=Ink){
        var v=T(val,25,color,true);v.Margin=new Thickness(0,3,0,4);
        var p=Stack(Heading(title,null,13),v,WrapText(sub,12));
        return Card(p);
    }
    // On a narrow card the value stays whole and the badge gives way.
    static Grid Fitting(TextBlock value,UIElement badge){
        var free=new Size(double.PositiveInfinity,double.PositiveInfinity);
        var line=Pair(value,badge);
        value.Measure(free);badge.Measure(free);
        double need=value.DesiredSize.Width+badge.DesiredSize.Width;
        line.SizeChanged+=(s,e)=>badge.Visibility=e.NewSize.Width<need?Visibility.Collapsed:Visibility.Visible;
        return line;
    }
    static Border Gauge(string title,string headline,string color,double pct,int railAfter,UIElement badge,params string[] pairs){
        var valueText=T(headline,24,color,true);
        var p=Stack(Heading(title,null,13),badge==null?(UIElement)valueText:Fitting(valueText,badge));
        var rail=new Grid{Height=5,Margin=new Thickness(0,7,0,4)};
        double value=double.IsNaN(pct)?0:Math.Max(0,Math.Min(100,pct));
        rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(value,GridUnitType.Star)});
        rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(100-value,GridUnitType.Star)});
        var track=new Border{CornerRadius=new CornerRadius(3),Background=Paint("#EAF0F5")};Grid.SetColumnSpan(track,2);
        rail.Children.Add(track);rail.Children.Add(new Border{CornerRadius=new CornerRadius(3),Background=Paint(pct>=90?Amber:color)});
        if(railAfter==0)p.Children.Add(rail);
        for(int i=0;i<pairs.Length;i+=2){
            var row=Pair(WrapText(pairs[i]+" ",12),T(pairs[i+1],12,Ink,true));row.Margin=new Thickness(0,3,0,0);p.Children.Add(row);
            if(railAfter==i/2+1)p.Children.Add(rail);
        }
        return Card(p);
    }
    static Border Facts(string title,params string[] pairs){
        var p=Stack(Heading(title));
        for(int i=0;i+1<pairs.Length;i+=2){
            var g=Pair(WrapText(pairs[i]+" ",13),T(pairs[i+1],13,Ink,true));g.Margin=new Thickness(0,9,0,0);p.Children.Add(g);
        }
        return Card(p);
    }
    static void ExplainColumn(FrameworkElement target,string key,string scope,TextBlock inline=null){
        var caption=Tr(key);
        var id=key=="Rows"&&(scope==Tr("Queries")||scope==Tr("Slow queries"))?"Query rows":
            key=="Memory"&&scope==Tr("Containers")?"Container memory":key;
        var text=Tr("Column."+id);
        if(inline!=null){
            if(text=="Column."+id)return;
            string normal=inline.Text;
            void Show(){inline.Text=caption+"   ·   "+text;}
            void Hide(){if(!target.IsMouseOver&&!target.IsKeyboardFocusWithin)inline.Text=normal;}
            target.MouseEnter+=(s,e)=>Show();target.MouseLeave+=(s,e)=>Hide();
            target.GotKeyboardFocus+=(s,e)=>Show();target.LostKeyboardFocus+=(s,e)=>Hide();
            System.Windows.Automation.AutomationProperties.SetHelpText(target,text);
            return;
        }
        if(text=="Column."+id){target.ToolTip=caption;return;}
        var tipBody=Stack(T(caption,14,Teal,true),WrapText(text,13,Ink));
        tipBody.MaxWidth=335;
        TextBlock.SetTextAlignment(tipBody,TextAlignment.Left);
        tipBody.Children[0].SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,0,5));
        var tip=new ToolTip{Content=new Border{Child=tipBody,Background=Paint("#EAF0F5"),CornerRadius=new CornerRadius(9),
            Padding=new Thickness(15,12,15,13)},Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0),
            Placement=PlacementMode.Bottom,VerticalOffset=4};
        target.ToolTip=tip;
        ToolTipService.SetInitialShowDelay(target,550);
        ToolTipService.SetShowDuration(target,30000);
        System.Windows.Automation.AutomationProperties.SetHelpText(target,text);
    }
    Border Table(string title,string help,string[] labels,double[] weights,IEnumerable<string[]> rows,UIElement tools=null,UIElement filters=null,Action<int> sort=null,int sorted=-1,bool descending=false,bool prose=false,Dictionary<string[],Action> actions=null,string actionHint="GroupHint",Action<string[],Grid,Button> styleRow=null,Func<string[],UIElement> detail=null,TextBlock inlineHelp=null,UIElement customHeading=null){
        var heading=customHeading??Heading(title);
        var p=Stack(tools==null?heading:Pair(heading,tools));
        if(!string.IsNullOrEmpty(help))p.Children.Add(WrapText(help,12));
        if(filters!=null)p.Children.Add(filters);
        Action<string[],bool,int> add=(values,head,no)=>{
            var grid=new Grid{Margin=new Thickness(9,6,9,6)};
            if(head&&styleRow!=null)grid.Margin=new Thickness(9,2,9,2);
            for(int i=0;i<values.Length;i++){
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(weights[i],GridUnitType.Star)});
                var item=T(values[i],head?12:13,head?Muted:(values[i]==Tr("Stopped")||values[i]==Tr("Error")?Amber:Ink),head||i==0);
                item.Margin=new Thickness(3,1,3,1);item.ToolTip=values[i];if(head)item.TextWrapping=TextWrapping.Wrap; if(i>0&&!prose)item.TextAlignment=TextAlignment.Right;
                if(head){
                    item.ToolTip=null;item.Text=Tr(values[i]=="Temporary writes"?"Temp I/O":values[i]);item.TextTrimming=TextTrimming.None;
                    if(sort!=null){
                        int index=i;
                        bool picked=i==sorted;
                        var change=Btn("",()=>sort(index),picked,stretch:true,radius:6);
                        change.Padding=new Thickness(2,5,2,5);
                        change.Height=double.NaN;change.MinHeight=38;
                        change.VerticalAlignment=VerticalAlignment.Stretch;
                        if(!picked||styleRow!=null)change.Background=Brushes.Transparent;
                        if(inlineHelp!=null){
                            change.Margin=new Thickness(0,0,0,4);
                            change.Padding=new Thickness(3,6,3,6);
                            change.Background=Paint(picked?"#D9F4ED":Bg);
                        }
                        var arrow=T(picked?(descending?"↓":"↑"):"↕",13,Teal,true);
                        arrow.Width=17;arrow.TextAlignment=TextAlignment.Center;
                        arrow.Opacity=picked?1:inlineHelp==null?0:.55;
                        item.Foreground=Paint(picked?Teal:Muted);
                        var content=i==0?null:Pair(arrow,item);
                        if(i>0){
                            content.HorizontalAlignment=HorizontalAlignment.Right;
                            content.ColumnDefinitions[0].Width=GridLength.Auto;
                            content.ColumnDefinitions[1].Width=new GridLength(1,GridUnitType.Star);
                        }
                        change.Content=i==0?(UIElement)Line(item,arrow):content;
                        if(!picked){
                            change.MouseEnter+=(s,e)=>{arrow.Opacity=1;change.Background=Paint("#EDF2F6");};
                            change.MouseLeave+=(s,e)=>{arrow.Opacity=inlineHelp==null?0:.55;change.Background=inlineHelp==null?Brushes.Transparent:Paint(Bg);};
                        }
                        System.Windows.Automation.AutomationProperties.SetName(change,item.Text+(picked?(descending?"  ↓":"  ↑"):"  ↕"));
                        ExplainColumn(change,values[i],title,inlineHelp);
                        FitHeading(grid,i,item,inlineHelp==null?32:30,picked?null:arrow);
                        Grid.SetColumn(change,i);grid.Children.Add(change);
                    }else{
                        ExplainColumn(item,values[i],title);
                        FitHeading(grid,i,item,6);
                        Grid.SetColumn(item,i);grid.Children.Add(item);
                    }
                }else{

                    if(labels[i]=="Growth"&&values[i].Length>0&&(values[i][0]=='+'||values[i][0]=='−')){
                        item.Foreground=Paint(values[i][0]=='+'?Amber:Teal);item.FontWeight=FontWeights.SemiBold;
                    }
                    if(prose){
                        item.TextWrapping=TextWrapping.Wrap;item.TextTrimming=TextTrimming.None;
                        item.TextAlignment=TextAlignment.Left;
                    }
                    Grid.SetColumn(item,i);grid.Children.Add(item);
                }
            }
            if(!head&&actions!=null&&actions.TryGetValue(values,out var action)){
                var button=Btn("",action,false,false,true,6);
                button.Content=grid;button.Height=double.NaN;button.MinHeight=38;button.Margin=new Thickness(0);
                button.Padding=new Thickness(0);button.Background=Paint("#F5F8FB");
                button.ToolTip=Tr(actionHint);
                styleRow?.Invoke(values,grid,button);
                System.Windows.Automation.AutomationProperties.SetName(button,string.Join(" ",values));
                p.Children.Add(button);
                var extra=detail?.Invoke(values);
                if(extra!=null)p.Children.Add(extra);
                return;
            }
            p.Children.Add(new Border{Background=no%2==0?Paint("#F5F8FB"):Brushes.Transparent,Child=grid,CornerRadius=new CornerRadius(6)});
        };
        add(labels,true,1);int count=0;foreach(var row in rows)add(row,false,count++);
        if(count==0)p.Children.Add(T(Tr("No data to display"),14,Muted));
        return Card(p);
    }
    UniformGrid ChartGrid(params UIElement[] cards){
        var grid=Columns(body.ViewportWidth>=1260?3:2,cards);
        grid.SizeChanged+=(s,e)=>{
            int columns=e.NewSize.Width>=1260?3:2;
            if(grid.Columns!=columns)grid.Columns=columns;
        };
        return grid;
    }
    static string SignedSize(double value){
        return double.IsNaN(value)?"—":(value>0?"+":value<0?"−":"")+Size(Math.Abs(value));
    }
    // Keep small changes visible without rounding the top and bottom of the scale to the same value.
    static string SpaceValue(double n){
        if(double.IsNaN(n))return "—";
        const double gb=1073741824;
        return n>=gb?Num(n/gb," "+Tr("GiB"),"N3"):Num(n/1048576," "+Tr("MiB"),"N2");
    }
    static string ScalePath=>System.IO.Path.Combine(Profile.Root,"chart-scales.txt");
    static HashSet<string> LoadScales(){
        try{if(!demo&&System.IO.File.Exists(ScalePath))return new HashSet<string>(System.IO.File.ReadAllLines(ScalePath));}
        catch(System.IO.IOException){}catch(UnauthorizedAccessException){}
        return new HashSet<string>();
    }
    readonly HashSet<string> zoomed=LoadScales();
    void SaveScale(string key,bool full){
        if(full)zoomed.Remove(key);else zoomed.Add(key);
        if(demo||Profile.FirstRun)return;
        try{
            System.IO.Directory.CreateDirectory(Profile.Root);
            System.IO.File.WriteAllLines(ScalePath,zoomed);
        }catch(System.IO.IOException){Note(Tr("Could not save scale."));}
        catch(UnauthorizedAccessException){Note(Tr("Could not save scale."));}
    }
    sealed class ChartBatch {
        public List<Row> Rows;
        public readonly List<Action> Prepare=new List<Action>();
        public readonly List<Action> Finish=new List<Action>();
    }
    readonly Dictionary<string,double> chartWidths=new Dictionary<string,double>();
    IEnumerable<Row> WindowRows(DateTime latest,int minutes,List<Row> samples=null){
        var source=samples??(archive==null&&minutes>1440?older.Concat(history):archive??history);
        var span=TimeSpan.FromMinutes(minutes);
        return source.Where(r=>Stamp(r)<=latest&&latest-Stamp(r)<=span);
    }
    // A rounded axis with breathing room, independent of the host disk and any quota.
    static double DatabaseAxis(double peak){
        double target=Math.Max(1048576,peak*1.30);
        double step=Math.Pow(2,Math.Floor(Math.Log(target,2))-2);
        return Math.Ceiling(target/step)*step;
    }
    // Keep at most four real observations per horizontal pixel, in time order.
    // Run IDs survive thinning so a missing interval never becomes a connecting line.
    static IEnumerable<(int index,int run)> PlotPoints(List<Row> rows,string key,Func<int,double> x,Func<int,bool> gap){
        int run=1,column=-1;
        var bucket=new (int index,int run)[4];
        double min=0,max=0;
        IEnumerable<(int index,int run)> Flush(){
            var first=bucket[0];var low=bucket[1];var high=bucket[2];var last=bucket[3];
            yield return first;
            if(low.index>high.index)(low,high)=(high,low);
            if(low.index>first.index)yield return low;
            if(high.index>low.index)yield return high;
            if(last.index>high.index)yield return last;
        }
        for(int i=0;i<rows.Count;i++){
            double n=rows[i].N(key);
            if(double.IsNaN(n)){run++;continue;}
            if(gap(i))run++;
            int pixel=(int)Math.Floor(x(i));
            if(bucket[0].run==0||pixel!=column){
                if(bucket[0].run!=0)foreach(var item in Flush())yield return item;
                column=pixel;min=max=n;
                bucket[0]=bucket[1]=bucket[2]=bucket[3]=(i,run);
            }else{
                if(n<min){min=n;bucket[1]=(i,run);}
                if(n>max){max=n;bucket[2]=(i,run);}
                bucket[3]=(i,run);
            }
        }
        if(bucket[0].run!=0)foreach(var item in Flush())yield return item;
    }
    Border Plot(string title,string a,string name,string color,Func<double,string> fmt,string b=null,string name2="",string color2=Teal,double cap=0,List<Row> samples=null,StackPanel breakdown=null){
        bool disk=a=="diskUsed",database=a=="dbSize",space=disk||database;
        bool bench=samples==loadSamples;
        var latest=bench&&samples.Count==0?DateTime.UtcNow:(DateTime)(samples==null?d:samples.Last())["timestamp"];
        int period=samples==null?this.period:5;
        DateTime at(Row r)=>(DateTime)r["timestamp"];
        var batch=samples==null?chartBatch:null;
        var data=batch?.Rows??WindowRows(latest,period,samples).ToList();
        if(batch!=null)batch.Rows=data;
        if(samples==null&&archive==null&&benchSamples.Count>0&&(a=="cpu"||a=="ramPct"||a=="rdRate"||a=="rxRate")){
            var from=at(benchSamples[0]);
            var to=at(benchSamples.Last());
            if(to>latest)latest=to;
            if(to>=latest.AddMinutes(-period)){
                data=data.Where(r=>at(r)<from||at(r)>to)
                    .Concat(benchSamples.Where(r=>at(r)>=latest.AddMinutes(-period)&&!double.IsNaN(r.N(a))))
                    .OrderBy(at).ToList();
            }
        }
        if(data.Count==0)data.Add(bench?new Row{{"timestamp",latest}}:d);
        double span=Math.Max(bench?1:60,(latest-at(data[0])).TotalSeconds);
        double pos(Row r)=>bench?(at(r)-at(data[0])).TotalSeconds/span:1-(latest-at(r)).TotalSeconds/span;
        bool gap(int i)=>i==0||(data[i].ContainsKey("compact")?data[i].ContainsKey("gap"):History.Break(data[i-1],data[i]));
        double delta(int i)=>gap(i)?double.NaN:data[i].ContainsKey("compact")?data[i].N(a+"Change"):data[i].N(a)-data[i-1].N(a);
        double low=0,high=1,min=double.PositiveInfinity,max=0,biggest=0;
        int jump=-1;
        void Include(double value){
            if(double.IsNaN(value))return;
            min=Math.Min(value,min);max=Math.Max(value,max);
        }
        double zoomLow=0,zoomHigh=1,capacity=0,fullHigh=1;
        bool diskReference=false;
        int scanned=0;
        double minimum=double.PositiveInfinity,peakA=double.NaN,peakB=double.NaN;
        var transitions=new List<int>();
        void Bounds(){
            if(!bench||samples.Count==0||scanned>data.Count){
                scanned=0;minimum=double.PositiveInfinity;max=0;
                peakA=peakB=double.NaN;transitions.Clear();
            }
            min=minimum;
            for(int i=scanned;i<data.Count;i++){
                double firstValue=data[i].N(a),secondValue=b==null?double.NaN:data[i].N(b);
                Include(firstValue);Include(secondValue);
                if(bench){
                    if(double.IsNaN(peakA)||firstValue>peakA)peakA=firstValue;
                    if(double.IsNaN(peakB)||secondValue>peakB)peakB=secondValue;
                    if(i>0&&data[i].N("clients")>0&&data[i].N("clients")!=data[i-1].N("clients"))transitions.Add(i);
                }
                if(!space)continue;
                var change=Math.Abs(delta(i));
                if(change>biggest){biggest=change;jump=i;}
            }
            minimum=min;
            scanned=bench?samples.Count:0;
            if(double.IsInfinity(min))min=0;
            double floor=space?1048576:cap==100?.01:a=="clients"?1:.01;
            double pad=Math.Max(floor,Math.Max((max-min)*.16,max*.00001));
            zoomLow=Math.Max(0,min-pad);zoomHigh=max+pad;
            if(cap==100&&max<=100)zoomHigh=Math.Min(100,zoomHigh);
            if(a=="clients"){zoomLow=Math.Floor(zoomLow);zoomHigh=Math.Ceiling(zoomHigh);}
            string limit=space?"disk":a=="clients"?"limit":null;
            capacity=limit==null?cap:data.Select(r=>r.N(limit)).Where(v=>v>0).DefaultIfEmpty(0).Max();
            diskReference=database&&capacity>0&&max<=capacity;
            fullHigh=database&&!diskReference?DatabaseAxis(max):capacity>0?Math.Max(capacity,max):max>0?max*1.25:1;
        }
        // Workers only consume snapshots of numeric history. WPF controls and
        // live palette brushes stay on the dispatcher, including during resize.
        Dictionary<string,(int index,int run)[]> prepared=null;
        double preparedWidth=0;
        if(batch!=null&&data.Count>300){
            var slot=new Border();
            chartWidths.TryGetValue(a,out preparedWidth);
            batch.Prepare.Add(()=>{
                Bounds();
                if(preparedWidth<4)return;
                double screenX(int i)=>3+preparedWidth*pos(data[i]);
                prepared=new Dictionary<string,(int index,int run)[]>();
                prepared[a]=PlotPoints(data,a,screenX,gap).ToArray();
                if(b!=null)prepared[b]=PlotPoints(data,b,screenX,gap).ToArray();
            });
            batch.Finish.Add(()=>slot.Child=BuildCard());
            return slot;
        }
        Bounds();
        return BuildCard();

        Border BuildCard(){
            var lastRow=data.Last();
            string scaleKey=bench?"test."+a:a;
            bool full=!zoomed.Contains(scaleKey);
            bool curved=false;
            string axisValue(double n)=>cap==100&&!full?Num(n," %","0.###"):fmt(n);
            string legendText=fmt(lastRow.N(a))+(disk?"  ·  "+Percent(lastRow.N("diskPct")):
                diskReference?"  ·  "+Percent(Pct(lastRow.N(a),lastRow.N("disk"))):"");
            var legend=new WrapPanel{Children={T("●  "+name+"   "+legendText+"     ",12,color,true)}};
            if(b!=null)legend.Children.Add(T("●  "+name2+"   "+fmt(data.Last().N(b)),12,color2,true));
            if(space&&jump>=0){
                var marker=T("◆  "+at(data[jump]).ToLocalTime().ToString(period>1440?"dd.MM HH:mm":"HH:mm:ss")+"   "+SignedSize(delta(jump)),12,Amber,true);
                marker.ToolTip=Tr("Largest change between samples");legend.Children.Add(marker);
            }
            if(space){
                string free=database?Tr("Free on system disk")+"  "+Size(lastRow.N("diskFree")):
                    Tr("Available")+"  "+Size(lastRow.N("diskFree"))+" "+Tr("of")+" "+Size(lastRow.N("disk"));
                legend.Children.Add(T("   "+free,12,Muted));
            }
            double top=bench?22:8;
            const double bottom=98;
            var visibleA=new List<(int index,Point point)>();
            var visibleB=new List<(int index,Point point)>();
            var cv=new Canvas{Height=105,UseLayoutRounding=false,Margin=new Thickness(0,4,0,0),Background=Brushes.Transparent,Cursor=Cursors.Cross};
            double width=0;
            double x(int i)=>3+width*pos(data[i]);
            double y(double n){
                var relative=Math.Max(0,Math.Min(1,(n-low)/(high-low)));
                return bottom-(curved?Math.Sqrt(relative):relative)*(bottom-top);
            }
            var guide=new Line{Y1=top-4,Y2=bottom+4,Stroke=Paint("#849BB1"),StrokeThickness=1,StrokeDashArray=new DoubleCollection{3,3}};
            var cursor=new Canvas{IsHitTestVisible=false,Visibility=Visibility.Hidden};
            cursor.Children.Add(guide);
            Ellipse focus(string ink){
                var p=new Ellipse{Width=10,Height=10,Stroke=Paint(Surface),StrokeThickness=2,Fill=Paint(ink)};
                cursor.Children.Add(p);return p;
            }
            var first=focus(color);var second=focus(color2);
            var clock=T("",12,"#A4EBDD",true);var value1=T("",12,"#FFFFFF",true);
            var value2=T("",12,"#E0ECF6");var changeText=T("",12,"#FFD396",true);
            var tip=new Border{Child=Stack(clock,value1,value2,changeText),Background=Paint("#142D40"),CornerRadius=new CornerRadius(9),
                Padding=new Thickness(11,7,11,7),MaxWidth=310};
            cursor.Children.Add(tip);
            void point(Ellipse dot,double px,double n){
                dot.Visibility=double.IsNaN(n)?Visibility.Hidden:Visibility.Visible;
                if(!double.IsNaN(n)){Canvas.SetLeft(dot,px-5);Canvas.SetTop(dot,y(n)-5);}
            }
            // Pick the actual plotted peak when several samples share a pixel.
            int NearVertex(double px,double py){
                double best=25;
                int match=-1;
                void Scan(List<(int index,Point point)> vertices){
                    int lo=0,hi=vertices.Count;
                    while(lo<hi){
                        int mid=(lo+hi)/2;
                        if(vertices[mid].point.X<px-2)lo=mid+1;else hi=mid;
                    }
                    for(int j=lo;j<vertices.Count&&vertices[j].point.X<=px+2;j++){
                        var v=vertices[j];
                        double dx=v.point.X-px,dy=v.point.Y-py;
                        double distance=4*dx*dx+dy*dy;
                        if(distance<best){match=v.index;best=distance;}
                    }
                }
                Scan(visibleA);Scan(visibleB);
                return match;
            }
            int hovered=-1;
            void inspect(double mouseX,double mouseY){
                hovered=-1;
                if(width<1||(bench&&samples.Count==0))return;
                int left=0,right=data.Count-1;
                while(left<right){
                    int mid=(left+right)/2;
                    if(x(mid)<mouseX)left=mid+1;else right=mid;
                }
                int i=left;
                if(i>0 && Math.Abs(x(i-1)-mouseX)<Math.Abs(x(i)-mouseX))i--;
                // Snap to the marked jump, including when several measurements share a pixel.
                bool onMark=jump>=0&&Math.Abs(mouseX-x(jump))<=5&&Math.Abs(mouseY-y(data[jump].N(a)))<=6;
                int snapped=onMark?jump:NearVertex(mouseX,mouseY);
                if(snapped>=0)i=snapped;
                var r=data[i];
                bool missing=(snapped<0&&Math.Abs(mouseX-x(i))>Math.Max(1,(bench?.75:15)*width/span))
                    ||(double.IsNaN(r.N(a))&&(b==null||double.IsNaN(r.N(b))));
                double px=missing?mouseX:x(i);
                guide.X1=guide.X2=px;
                cursor.Visibility=Visibility.Visible;
                point(first,px,missing?double.NaN:r.N(a));
                point(second,px,missing||b==null?double.NaN:r.N(b));
                if(!missing)hovered=i;
                var when=missing&&bench?at(data[0]).AddSeconds(Math.Max(0,Math.Min(1,(px-3)/width))*span):missing?latest.AddSeconds((Math.Max(0,Math.Min(1,(px-3)/width))-1)*span):at(r);
                clock.Text=when.ToLocalTime().ToString(bench?"HH:mm:ss.fff":"dd.MM.yyyy   HH:mm:ss");
                if(bench&&!missing)clock.Text+="   ·   "+(r.S("burst")=="True"?BurstTitle(runSize):Tr("Bench.clients")+"  "+Num(r.N("clients")));
                value1.Text=missing?Tr("No sample"):name+"   "+fmt(r.N(a))+(disk?"  ·  "+Percent(r.N("diskPct")):"");
                value2.Text=missing?"":disk?Tr("Available")+"   "+SpaceValue(r.N("diskFree"))+"\n"+Tr("Total")+"   "+SpaceValue(r.N("disk")):
                    database?Tr("Free on system disk")+"   "+Size(r.N("diskFree")):
                    b!=null?name2+"   "+fmt(r.N(b)):a=="ramPct"?Tr("Used")+"   "+Size(r.N("busyRam")):"";
                value2.Visibility=value2.Text==""?Visibility.Collapsed:Visibility.Visible;
                double diff=space&&!missing?delta(i):double.NaN;
                changeText.Visibility=double.IsNaN(diff)?Visibility.Collapsed:Visibility.Visible;
                if(!double.IsNaN(diff))changeText.Text="Δ   "+SignedSize(diff)+"   /   "+Duration(r.ContainsKey("compact")?r.N("interval"):(when-at(data[i-1])).TotalSeconds);
                tip.MaxWidth=Math.Min(330,width-1);
                tip.Measure(new Size(tip.MaxWidth,cv.Height));
                double tw=tip.DesiredSize.Width;
                Canvas.SetLeft(tip,Math.Max(0,px+14+tw<=width?px+14:px-tw-14));
                Canvas.SetTop(tip,Math.Max(0,(cv.Height-tip.DesiredSize.Height)/2));
            }
            var zero=T(Tr("From zero"),12,Teal,true);
            var auto=T(Tr("Auto scale"),12,Teal,true);
            Button scale=null;
            bool animateTail=false;
            void Redraw(){
                bool entire=full;
                low=entire?0:zoomLow;
                high=entire?fullHigh:zoomHigh;
                curved=!entire&&low==0&&max>0&&!space&&cap==0&&a!="clients";
                cursor.Visibility=Visibility.Hidden;
                ShowScale();
                visibleA.Clear();visibleB.Clear();
                cv.Children.Clear();width=cv.ActualWidth-6;
                if(width<4)return;
                void add(UIElement el,double px,double py){Canvas.SetLeft(el,px);Canvas.SetTop(el,py);cv.Children.Add(el);}
                for(int i=0;i<3;i++){
                    double lineY=top+(bottom-top)*i/2;
                    cv.Children.Add(new Line{X1=3,X2=width+3,Y1=lineY,Y2=lineY,Stroke=Paint(Muted),Opacity=SystemParameters.HighContrast?.5:.16,StrokeThickness=1,SnapsToDevicePixels=true});
                }
                void path(string key,string col){
                    var vertices=key==a?visibleA:visibleB;
                    var curve=new StreamGeometry();
                    int run=-1,lastIndex=-1;
                    Point last=default,prev=default;
                    bool connected=false;
                    using(var line=curve.Open()){
                        // Preserve isolated measurements without marking every gap.
                        void Single(){
                            if(lastIndex<0||connected)return;
                            line.BeginFigure(new Point(last.X-.2,last.Y),false,false);
                            line.LineTo(new Point(last.X+.2,last.Y),true,false);
                        }
                        foreach(var sample in PreparedPoints(key)){
                            int i=sample.index;
                            var pt=new Point(x(i),y(data[i].N(key)));
                            vertices.Add((i,pt));
                            if(sample.run!=run){
                                Single();
                                line.BeginFigure(pt,false,false);
                                connected=false;
                            }else{
                                line.LineTo(pt,true,false);
                                connected=true;
                            }
                            prev=last;last=pt;lastIndex=i;run=sample.run;
                        }
                        Single();
                    }
                    if(lastIndex<0)return;
                    curve.Freeze();
                    var ink=Paint(col);
                    var trace=new Path{Data=curve,Stroke=ink,StrokeThickness=SystemParameters.HighContrast?2:1.55,
                        StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,
                        StrokeEndLineCap=PenLineCap.Round,IsHitTestVisible=false};
                    cv.Children.Add(trace);
                    if(lastIndex!=data.Count-1)return;
                    var marker=new Ellipse{Width=5,Height=5,Fill=ink,IsHitTestVisible=false};
                    add(marker,last.X-2.5,last.Y-2.5);
                    if(!animateTail||!connected)return;
                    var clip=new RectangleGeometry(new Rect(0,0,prev.X,cv.Height));
                    trace.Clip=clip;
                    var duration=TimeSpan.FromMilliseconds(85);
                    clip.BeginAnimation(RectangleGeometry.RectProperty,new RectAnimation(clip.Rect,new Rect(0,0,last.X+1,cv.Height),duration));
                    marker.BeginAnimation(Canvas.LeftProperty,new DoubleAnimation(prev.X-2.5,last.X-2.5,duration));
                    marker.BeginAnimation(Canvas.TopProperty,new DoubleAnimation(prev.Y-2.5,last.Y-2.5,duration));
                }
                if(bench)foreach(int i in transitions)
                    cv.Children.Add(new Line{X1=x(i),X2=x(i),Y1=top,Y2=bottom,Stroke=Paint(Muted),Opacity=.35,StrokeDashArray=new DoubleCollection{3,4}});
                path(a,color);if(b!=null)path(b,color2);
                if(jump>=0){
                    double px=x(jump),py=y(data[jump].N(a));
                    add(new Polygon{Points=new PointCollection{new Point(5,0),new Point(10,5),new Point(5,10),new Point(0,5)},
                        Fill=Paint(Amber),Stroke=Paint(Surface),StrokeThickness=1},px-5,py-5);
                }
                if(data.Count<2&&feed.Live&&!space&&!bench)add(T(Tr("Rates appear after the second sample"),12,Muted),0,45);
                if(bench&&!curved&&samples.Count>0){
                    double peak=peakA,other=peakB;
                    bool secondHigher=!double.IsNaN(other)&&(double.IsNaN(peak)||other>peak);
                    var label=T((b==null?Tr("Peak"):Tr("Peak")+" · "+(secondHigher?name2:name))+"  "+fmt(secondHigher?other:peak),12,secondHigher?color2:color);
                    label.Width=Math.Max(0,width-150);
                    label.TextAlignment=TextAlignment.Right;
                    label.ToolTip=label.Text;
                    add(label,150,0);
                }
                cv.Children.Add(cursor);
                if(screenshots&&disk&&page==1&&jump>=0)inspect(x(jump),y(data[jump].N(a)));
                else if(cv.IsMouseOver)hover();
            }
            IEnumerable<(int index,int run)> PreparedPoints(string key){
                if(prepared!=null&&Math.Abs(width-preparedWidth)<.001)return prepared[key];
                return PlotPoints(data,key,x,gap);
            }
            cv.SizeChanged+=(s,e)=>{
                if(samples==null&&e.NewSize.Width>10)chartWidths[a]=e.NewSize.Width-6;
                Redraw();
            };
            void hover(){var pt=Mouse.GetPosition(cv);inspect(pt.X,pt.Y);}
            cv.MouseEnter+=(s,e)=>hover();
            cv.MouseMove+=(s,e)=>hover();
            cv.MouseLeave+=(s,e)=>cursor.Visibility=Visibility.Hidden;
            var heading=Heading(title);
            var caption=(TextBlock)heading.Children[1];
            caption.TextWrapping=TextWrapping.NoWrap;
            caption.TextTrimming=TextTrimming.CharacterEllipsis;
            caption.ToolTip=title;
            zero.HorizontalAlignment=auto.HorizontalAlignment=HorizontalAlignment.Center;
            scale=Btn("",()=>{
                full=!full;
                SaveScale(scaleKey,full);
                Redraw();
            },selected:true,radius:4);
            scale.Content=new Grid{Children={zero,auto}};
            scale.Height=24;
            scale.Padding=new Thickness(8,0,8,0);
            scale.Margin=new Thickness(6,0,0,2);
            void ShowScale(){
                zero.Visibility=full?Visibility.Visible:Visibility.Hidden;
                auto.Visibility=full?Visibility.Hidden:Visibility.Visible;
                auto.Text=(curved?"√  ":"")+Tr("Auto scale");
                string label=Tr(full&&diskReference?"System disk":"Chart scale");
                string range=label+"   "+axisValue(low)+" – "+(full&&space?Size(high):axisValue(high));
                string help=database?Tr(full&&diskReference?"Disk reference help":"Chart scale help"):"";
                scale.ToolTip=range+"\n"+(curved?Tr("Root scale")+"\n":"")+
                    (help==""?"":help+"\n")+(full?Tr("Zoom in on changes"):Tr("Start scale at zero"))+"\n"+Tr("Range help");
                System.Windows.Automation.AutomationProperties.SetHelpText(scale,range);
                ToolTipService.SetInitialShowDelay(scale,300);
                scale.Background=Paint(full?"#F5F8FB":"#D9F4ED");
                System.Windows.Automation.AutomationProperties.SetName(scale,(full?zero:auto).Text+" · "+title);
            }
            if(samples==null)cv.MouseLeftButtonDown+=(s,e)=>{
                hover();if(hovered<0)return;
                if(data[hovered].S("state")=="sample")return;
                this.inspect=data[hovered];
                Dispatcher.BeginInvoke(new Action(()=>ShowPage(true)));
            };
            if(breakdown!=null){
                void ShowChange(int i)=>DescribeChange(breakdown,data,i,jump);
                int pinned=selectedChange.HasValue?data.FindIndex(r=>at(r)==selectedChange.Value):-1;
                int fallback=jump;
                if(fallback<1)for(int i=data.Count-1;i>0;i--){
                    if(!gap(i)&&!double.IsNaN(delta(i))){fallback=i;break;}
                }
                ShowChange(pinned>0?pinned:fallback);
                cv.MouseLeftButtonDown+=(s,e)=>{
                    hover();
                    if(hovered<1||gap(hovered))return;
                    selectedChange=hovered==jump?(DateTime?)null:at(data[hovered]);ShowChange(hovered);
                };
            }
            if(bench){
                if(a=="latency"){
                    var hint=T(Tr("Bench.noQueue"),12,Muted);
                    hint.ToolTip=Tr("Bench.help");
                    legend.Children.Add(hint);
                }
                legend.Height=38;
                legend.Orientation=Orientation.Vertical;
                benchCharts.Add(()=>{
                    animateTail=BenchmarkActive&&SystemParameters.ClientAreaAnimation&&samples.Count>1&&samples.Count==data.Count+1;
                    if(samples.Count==0||scanned==0||samples.Count<scanned)data.Clear();
                    for(int j=data.Count;j<samples.Count;j++)data.Add(samples[j]);
                    if(data.Count==0){
                        var empty=new Row{{"timestamp",DateTime.UtcNow}};
                        if(!BenchmarkActive&&d!=null&&a!="aps"&&a!="latency"){
                            empty[a]=d.N(a);if(b!=null)empty[b]=d.N(b);
                        }
                        data.Add(empty);
                    }
                    lastRow=data.Last();
                    latest=at(lastRow);
                    span=Math.Max(runSeconds+4,Math.Ceiling((latest-at(data[0])).TotalSeconds/4)*4);
                    Bounds();
                    if(cap==0&&max>0){
                        double step=Math.Pow(2,Math.Floor(Math.Log(max,2))-1);
                        fullHigh=Math.Ceiling(max*1.05/step)*step;
                    }
                    bool result=benchState=="done"&&samples.Count>0;
                    string prefix=result?Tr("Peak time")+" · ":"";
                    ((TextBlock)legend.Children[0]).Text="●  "+prefix+name+"   "+fmt(result?peakA:lastRow.N(a));
                    if(b!=null)((TextBlock)legend.Children[1]).Text="●  "+prefix+name2+"   "+fmt(result?peakB:lastRow.N(b));
                    Redraw();
                    animateTail=false;
                });
            }
            var panel=Stack(Pair(heading,scale),legend,cv);
            var description=Tr("Plot."+a);
            if(description!="Plot."+a){
                var explanation=WrapText(description,12,Muted);
                explanation.Margin=new Thickness(0,7,0,0);
                panel.Children.Add(explanation);
            }
            return Card(panel);
        }
    }
}