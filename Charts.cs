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
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;

partial class MonitorWindow {
    const string Ink="#172840",Muted="#506580",Teal="#00796F",Blue="#2C66CD",Violet="#7852CE",Amber="#B3620B",Red="#BE3843",Bg="#F4F7FA";
    static readonly Dictionary<string,Brush> palette=new Dictionary<string,Brush>();
    static Brush Paint(string c){
        if(!palette.ContainsKey(c)){
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)); b.Freeze();palette.Add(c,b);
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
    static UniformGrid Columns(int n,params UIElement[] cells){
        var g=new UniformGrid{Columns=n}; foreach(var c in cells)g.Children.Add(c);return g;
    }
    static Border Card(UIElement content){
        return new Border{Background=Brushes.White,CornerRadius=new CornerRadius(13),Margin=new Thickness(6),Padding=new Thickness(17,13,17,14),Child=content,
            Effect=new DropShadowEffect{BlurRadius=10,ShadowDepth=2,Direction=270,Opacity=.07,Color=Color.FromRgb(29,56,86)}};
    }
    static Button Btn(string label,Action action,bool selected=false,bool dark=false){
        var b=new Button{Content=label,Foreground=Paint(dark?"#FFFFFF":selected?Teal:Muted),Background=Paint(dark?"#133B43":selected?"#D9F4ED":Bg),
            Padding=new Thickness(dark?15:10,0,dark?15:10,0),Height=dark?42:38,
            VerticalAlignment=VerticalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Center,Margin=new Thickness(2,0,2,0),FontWeight=FontWeights.SemiBold,FontSize=15,Cursor=Cursors.Hand,BorderThickness=new Thickness(0)};
        var root=new FrameworkElementFactory(typeof(Border));
        root.SetValue(Border.CornerRadiusProperty,new CornerRadius(8));
        root.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
        root.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var cp=new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        root.AppendChild(cp);
        b.Template=new ControlTemplate(typeof(Button)){VisualTree=root};
        b.IsEnabledChanged+=(s,e)=>b.Opacity=b.IsEnabled?1:.48;
        b.MouseEnter+=(s,e)=>{if(b.IsEnabled)b.Opacity=.77;};b.MouseLeave+=(s,e)=>b.Opacity=b.IsEnabled?1:.48;
        b.Click+=(s,e)=>action();return b;
    }
    static Border Metric(string title,string val,string sub,string color=Ink){
        var v=T(val,25,color,true);v.Margin=new Thickness(0,3,0,4);
        var p=Stack(Heading(title,null,13),v,WrapText(sub,12));
        return Card(p);
    }
    static Border Gauge(string title,string headline,string color,double pct,params string[] pairs){
        var p=Stack(Heading(title,null,13),T(headline,24,color,true));
        var rail=new Grid{Height=5,Margin=new Thickness(0,7,0,4)};
        double value=double.IsNaN(pct)?0:Math.Max(0,Math.Min(100,pct));
        rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(value,GridUnitType.Star)});
        rail.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(100-value,GridUnitType.Star)});
        var track=new Border{CornerRadius=new CornerRadius(3),Background=Paint("#EAF0F5")};Grid.SetColumnSpan(track,2);
        rail.Children.Add(track);rail.Children.Add(new Border{CornerRadius=new CornerRadius(3),Background=Paint(pct>=90?Amber:color)});
        p.Children.Add(rail);
        for(int i=0;i<pairs.Length;i+=2){
            var row=Pair(WrapText(pairs[i]+" ",12),T(pairs[i+1],12,Ink,true));row.Margin=new Thickness(0,3,0,0);p.Children.Add(row);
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
    Border Table(string title,string help,string[] labels,double[] weights,IEnumerable<string[]> rows){
        var p=Stack(Heading(title),WrapText(help,12));
        Action<string[],bool,int> add=(values,head,no)=>{
            var grid=new Grid{Margin=new Thickness(9,6,9,6)};
            for(int i=0;i<values.Length;i++){
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(weights[i],GridUnitType.Star)});
                var item=T(values[i],head?12:13,head?Muted:(values[i]==Tr("Stopped")||values[i]==Tr("Error")?Amber:Ink),head||i==0);
                item.Margin=new Thickness(3,1,3,1);item.ToolTip=values[i];if(head)item.TextWrapping=TextWrapping.Wrap; if(i>0)item.TextAlignment=TextAlignment.Right;
                Grid.SetColumn(item,i);grid.Children.Add(item);
            }
            p.Children.Add(new Border{Background=no%2==0?Paint("#F5F8FB"):Brushes.Transparent,Child=grid,CornerRadius=new CornerRadius(6)});
        };
        add(labels,true,1);int count=0;foreach(var row in rows)add(row,false,count++);
        if(count==0)p.Children.Add(T(Tr("No data to display"),14,Muted));
        return Card(p);
    }
    Border Plot(string title,string a,string name,string color,Func<double,string> fmt,string b=null,string name2="",string color2=Teal,double cap=0){
        var legend=new WrapPanel{Children={T("●  "+name+"   "+fmt(N(a))+"     ",12,color,true)}};
        if(b!=null)legend.Children.Add(T("●  "+name2+"   "+fmt(N(b)),12,color2,true));
        var cv=new Canvas{Height=96,Margin=new Thickness(0,6,0,0),Background=Brushes.Transparent};
        var start=T("",11,Muted);var end=T("",11,Muted);
        var latest=(DateTime)d["timestamp"];
        var data=(archive??history).Where(r=>latest-(DateTime)r["timestamp"]<=TimeSpan.FromMinutes(period)).ToList();
        double max=cap;
        if(cap==0){
            var values=data.SelectMany(r=>new[]{r.N(a),b==null?double.NaN:r.N(b)}).Where(x=>!double.IsNaN(x));
            max=Math.Max(1,values.DefaultIfEmpty(0).Max()*1.12);
        }
        double span=Math.Max(60,(latest-(DateTime)data.First()["timestamp"]).TotalSeconds);
        double pos(Row r)=>1-(latest-(DateTime)r["timestamp"]).TotalSeconds/span;
        string stamp=period>=360?"dd.MM  HH:mm":"HH:mm:ss";
        start.Text=latest.AddSeconds(-span).ToLocalTime().ToString(stamp);end.Text=latest.ToLocalTime().ToString(stamp);
        cv.SizeChanged+=(s,e)=>{
            cv.Children.Clear();double w=cv.ActualWidth-6;
            if(w<=1)return;
            for(int i=0;i<3;i++){
                double y=17+37*i;
                cv.Children.Add(new Line{X1=0,X2=w,Y1=y,Y2=y,Stroke=Paint("#E8EEF5"),StrokeThickness=1});
            }
            cv.Children.Add(T(fmt(max),11,Muted));
            void path(string key,string col){
                var points=new PointCollection();
                Action draw=()=>{
                    if(points.Count==0)return;
                    var last=points.Last();
                    if(points.Count>1){
                        var area=new PointCollection(points){new Point(last.X,91),new Point(points.First().X,91)};
                        cv.Children.Add(new Polygon{Points=area,Fill=Paint(col),Opacity=.072});
                        cv.Children.Add(new Polyline{Points=points,Stroke=Paint(col),StrokeThickness=2,StrokeLineJoin=PenLineJoin.Round});
                    }
                    var dot=new Ellipse{Width=6,Height=6,Fill=Paint(col)};Canvas.SetLeft(dot,last.X-3);Canvas.SetTop(dot,last.Y-3);cv.Children.Add(dot);
                    points=new PointCollection();
                };
                DateTime? prior=null;
                foreach(var r in data){
                    var when=(DateTime)r["timestamp"];
                    if(r.ContainsKey("gap")||prior.HasValue && (when-prior.Value).TotalSeconds>25)draw();
                    prior=when;
                    var n=r.N(key); if(double.IsNaN(n)){draw();continue;}
                    points.Add(new Point(w*pos(r),91-Math.Min(1,n/max)*74));
                }
                draw();
            }
            path(a,color); if(b!=null)path(b,color2);
            if(data.Count<2 && feed.Live){var hint=T(Tr("Rates appear after the second sample"),12,Muted);Canvas.SetTop(hint,35);cv.Children.Add(hint);}
        };
        cv.MouseMove+=(s,e)=>{
            double ratio=e.GetPosition(cv).X/Math.Max(1,cv.ActualWidth-6);
            var r=data.OrderBy(x=>Math.Abs(pos(x)-ratio)).First();
            if(Math.Abs(pos(r)-ratio)*span>15){cv.ToolTip=Tr("No sample");return;}
            cv.ToolTip=((DateTime)r["timestamp"]).ToLocalTime().ToString("dd.MM HH:mm:ss")+"   "+name+"  "+fmt(r.N(a))+(b==null?"":"     "+name2+"  "+fmt(r.N(b)));
        };
        ToolTipService.SetInitialShowDelay(cv,80);
        return Card(Stack(Heading(title),legend,cv,Pair(start,end)));
    }
}
