using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

partial class MonitorWindow {
    static readonly Lazy<FontFamily> bundledFont=new Lazy<FontFamily>(()=>new FontFamily(new Uri("pack://application:,,,/"),"./fonts/#Inter, Inter, Segoe UI"));
    static FontFamily Inter=>bundledFont.Value;
    static ScrollViewer Scroller(Thickness padding=new Thickness()){
        var view=new ScrollViewer{VerticalScrollBarVisibility=SystemParameters.HighContrast?ScrollBarVisibility.Auto:ScrollBarVisibility.Hidden,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=padding,PanningMode=System.Windows.Controls.PanningMode.VerticalOnly};
        return view;
    }
    static void Typography(Window w){
        w.FontFamily=Inter;w.FontSize=15;w.Foreground=Paint(Ink);w.UseLayoutRounding=true;
        TextOptions.SetTextFormattingMode(w,TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(w,TextRenderingMode.ClearType);
        w.Resources[typeof(ToolTip)]=new Style(typeof(ToolTip)){Setters={
            new Setter(Control.FontFamilyProperty,Inter),new Setter(Control.FontSizeProperty,14.0)}};
    }
    Action refreshNotice;
    Grid HeaderIdentity(FrameworkElement brand){
        // Both faces share the caption slot. A long notice must never resize the dock.
        var slot=new Grid{Height=48,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetAutomationId(brand,"MonitorIdentity");
        slot.Children.Add(brand);
        var notice=new DockPanel{Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,10,0)};
        var dragon=Brand(56,poses.Value[(int)Pose.Inspect]);
        dragon.Margin=new Thickness(-5,-4,1,-4);
        notice.Children.Add(dragon);
        var paper=SystemParameters.HighContrast?SystemColors.WindowBrush:Paint("#EAF0F5");
        var ink=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Paint(Ink);
        var accent=SystemParameters.HighContrast?ink:Paint(Amber);
        var tail=new Path{Data=Geometry.Parse("M11,0 Q8,5 0,7 Q6,13 11,14 Z"),Fill=paper,
            Width=11,Height=14,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,-2,0)};
        notice.Children.Add(tail);
        message.Foreground=ink;
        message.TextWrapping=TextWrapping.Wrap;
        message.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
        message.LineHeight=18;message.MaxHeight=36;
        var content=new DockPanel();
        var dot=new Ellipse{Width=7,Height=7,Fill=accent,Margin=new Thickness(0,0,10,0)};
        var arrow=new Path{Data=Geometry.Parse("M1,1 L5,5 9,1"),Stroke=ink,StrokeThickness=1.6,
            StrokeLineJoin=PenLineJoin.Round,Width=10,Height=6,Margin=new Thickness(12,0,0,0),
            VerticalAlignment=VerticalAlignment.Center,Opacity=.75,RenderTransformOrigin=new Point(.5,.5)};
        DockPanel.SetDock(arrow,Dock.Right);
        content.Children.Add(dot);content.Children.Add(arrow);content.Children.Add(message);
        var bubble=new Border{Background=paper,CornerRadius=new CornerRadius(15),Child=content,
            BorderBrush=ink,BorderThickness=new Thickness(SystemParameters.HighContrast?1:0),
            Padding=new Thickness(13,4,13,4),MinHeight=36};
        var full=WrapText("",14,Ink);full.Foreground=ink;full.LineHeight=22;
        var scroll=Scroller();scroll.MaxHeight=225;scroll.Content=full;
        scroll.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        var detail=new Border{Child=scroll,Background=paper,Padding=new Thickness(16,12,16,12),
            CornerRadius=new CornerRadius(13),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
            BorderBrush=SystemParameters.HighContrast?ink:Paint(Teal),BorderThickness=new Thickness(1),
            Visibility=Visibility.Collapsed};
        AutomationProperties.SetAutomationId(detail,"NoticeDetails");
        Panel.SetZIndex(detail,9);
        windowStage.Children.Add(detail);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(detail,true);
        void Collapse(){
            detail.Visibility=Visibility.Collapsed;
            arrow.RenderTransform=Transform.Identity;
        }
        Button button=null;
        void Toggle(){
            if(detail.IsVisible){Collapse();return;}
            var origin=button.TranslatePoint(new Point(0,button.ActualHeight),windowStage);
            detail.Margin=new Thickness(origin.X,origin.Y+6,12,0);
            detail.Width=Math.Max(1,Math.Min(600,windowStage.ActualWidth-origin.X-14));
            detail.Visibility=Visibility.Visible;
            scroll.ScrollToTop();
            arrow.RenderTransform=new RotateTransform(180);
        }
        button=Btn("",Toggle,stretch:true);
        button.HorizontalAlignment=HorizontalAlignment.Left;
        button.Height=double.NaN;button.Margin=button.Padding=new Thickness(0);
        button.Content=bubble;button.Background=Brushes.Transparent;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button,true);
        AutomationProperties.SetAutomationId(button,"HeaderNotice");
        AutomationProperties.SetLiveSetting(button,AutomationLiveSetting.Polite);
        notice.Children.Add(button);
        slot.Children.Add(notice);
        PreviewMouseDown+=(s,e)=>{if(detail.IsVisible&&!button.IsMouseOver&&!detail.IsMouseOver)Collapse();};
        PreviewKeyDown+=(s,e)=>{
            if(!detail.IsVisible)return;
            if(e.Key==System.Windows.Input.Key.Escape){Collapse();button.Focus();e.Handled=true;}
            else if(System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control)Collapse();
        };
        Deactivated+=(s,e)=>Collapse();
        SizeChanged+=(s,e)=>Collapse();
        refreshNotice=()=>{
            bool show=message.Text.Length>0;
            bool changed=show!=(notice.Visibility==Visibility.Visible);
            if(!show)Collapse();
            else{
                full.Text=message.Text.Replace("      ·      ",Environment.NewLine);
                AutomationProperties.SetName(button,full.Text);
            }
            if(!changed)return;
            brand.Visibility=show?Visibility.Hidden:Visibility.Visible;
            notice.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            if(IsVisible&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast){
                var face=show?notice:brand;
                face.BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(0,1,
                    TimeSpan.FromMilliseconds(140)){FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
            }
        };
        refreshNotice();
        return slot;
    }
    Action refreshCaption;
    StackPanel WindowControls(Window window,double height){
        bool resize=window.ResizeMode==ResizeMode.CanResize;
        System.Windows.Shell.WindowChrome.SetWindowChrome(window,new System.Windows.Shell.WindowChrome{
            GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0),
            CaptionHeight=height,ResizeBorderThickness=new Thickness(resize?6:0),UseAeroCaptionButtons=false
        });
        var controls=Line();
        controls.VerticalAlignment=VerticalAlignment.Center;
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(controls,true);
        Button Add(Action click){
            var button=Btn("",click,radius:7);
            button.Width=36;button.Height=34;button.Padding=new Thickness(0);
            controls.Children.Add(button);
            return button;
        }
        void Label(Button button,string name,string icon,string color){
            button.Content=Symbol(icon,20,color);
            button.ToolTip=Loc.Tr(name);
            AutomationProperties.SetName(button,Loc.Tr(name));
        }
        var min=resize?Add(()=>window.WindowState=WindowState.Minimized):null;
        var max=resize?Add(()=>window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized):null;
        var close=Add(window.Close);
        void Refresh(){
            if(resize){
                bool large=window.WindowState==WindowState.Maximized;
                Label(min,"Minimize window","win-min",Muted);
                Label(max,large?"Restore window":"Maximize window",large?"win-restore":"win-max",Teal);
            }
            Label(close,window==this&&!demo?"Hide in tray":"Close","win-close",Red);
        }
        if(window==this)refreshCaption=Refresh;
        window.StateChanged+=(s,e)=>{
            // Windows extends the resize frame outside the work area when maximized.
            window.Padding=new Thickness(window.WindowState==WindowState.Maximized?8:0);
            Refresh();
        };
        Refresh();
        return controls;
    }
    static readonly System.Collections.Generic.Dictionary<string,Geometry> iconShapes=new System.Collections.Generic.Dictionary<string,Geometry>();
    static FrameworkElement Symbol(string id,double size,string color=Teal){
        string main,detail=null;
        switch(Loc.English(id)){
            case "win-min":main="M5 12H19";break;
            case "win-max":main="M7 5H17Q19 5 19 7V17Q19 19 17 19H7Q5 19 5 17V7Q5 5 7 5Z";break;
            case "win-restore":main="M8 8V6Q8 4 10 4H18Q20 4 20 6V14Q20 16 18 16H16 M6 8H14Q16 8 16 10V18Q16 20 14 20H6Q4 20 4 18V10Q4 8 6 8Z";break;
            case "win-close":main="M5 5L19 19 M19 5L5 19";break;
            case "gear":
                main="M10 2H14L14.6 4.6L16.6 5.5L19 4.2L21.8 7L20.5 9.4L21.4 11.4L23 12V14L20.6 14.7L19.8 16.4L21 18.6L18.4 21.2L16.1 20L14.4 20.7L14 23H10L9.4 20.5L7.6 19.7L5.4 21L2.8 18.4L4 16L3.3 14.4L1 14V10L3.4 9.4L4.2 7.6L3 5.4L5.6 2.8L8 4.1L9.5 3.5Z";
                detail="M15.6 12A3.6 3.6 0 1 1 8.4 12A3.6 3.6 0 1 1 15.6 12Z";break;
            case "Overview":main="M3 3H10V12H3Z M14 3H21V8H14Z M14 12H21V21H14Z";detail="M3 16H10V21H3Z";break;
            case "language":main="M2 12A10 10 0 1 1 22 12A10 10 0 1 1 2 12M2 12H22";detail="M12 2C6 8 6 16 12 22C18 16 18 8 12 2Z";break;
            case "theme":main="M12 2A10 10 0 1 0 12 22Q16 22 15 19L14 17Q13 15 16 15H19Q22 15 22 12A10 10 0 0 0 12 2Z";detail="M7 10H7.5M11 6.5H11.5M16 8H16.5M7 15H7.5";break;
            case "mcp-ok":main="M4 12L10 18 20 6";break;
            case "report-copy":main="M10 8H19Q21 8 21 10V19Q21 21 19 21H10Q8 21 8 19V10Q8 8 10 8Z M5 16Q3 16 3 14V5Q3 3 5 3H14Q16 3 16 5";break;
            case "report-save":main="M3 15V19Q3 21 5 21H19Q21 21 21 19V15 M12 3V15 M7 10L12 15 17 10";break;
            case "saved":main="M4 5H8L11 8H20Q22 8 22 10V18Q22 20 20 20H4Q2 20 2 18V7Q2 5 4 5Z";detail="M9 14L11 16 16 11";break;
            case "hosts":main="M3 5H21V13H3Z M12 13V18 M4 18H20 M4 18V21 M20 18V21";detail="M7 9H9";break;
            case "new":main="M3 5H21V12H3Z M7 8.5H9 M3 16H11V20H3Z";detail="M17.5 15V22 M14 18.5H21";break;
            case "Server":main="M4 3H20Q21 3 21 5V9Q21 10 20 10H4Q3 10 3 9V4Q3 3 4 3Z M4 14H20Q21 14 21 15V20Q21 21 20 21H4Q3 21 3 20V15Q3 14 4 14Z M7 6.5H10 M7 17.5H10";detail="M17 6.5H17.4 M17 17.5H17.4";break;
            case "PostgreSQL":main="M4 6C4 1.5 20 1.5 20 6S4 10.5 4 6V18C4 22.5 20 22.5 20 18V6";detail="M4 12C4 16.5 20 16.5 20 12";break;
            case "Tables":main="M5 4H19Q21 4 21 6V18Q21 20 19 20H5Q3 20 3 18V6Q3 4 5 4Z M3 14.5H21 M10 9V20";detail="M3 9H21";break;
            case "Ops.shell":main="M3 4H21V20H3Z M7 9L10 12L7 15";detail="M13 15H17";break;
            case "Ops.journal":main="M6 3H18V21H6Z M9 8H15 M9 12H12";detail="M15 12V15 M15 17V18";break;
            case "Docker":main="M3 6L12 2L21 6V17L12 22L3 17Z M3 6L12 11L21 6 M12 11V22";detail="M8 4L16 8";break;
            case "Queries":main="M7 6L2 12 7 18 M17 6L22 12 17 18";detail="M14 3L10 21";break;
            case "Services":main="M3 7H6 M12 7H21 M3 17H12 M18 17H21 M6 7A3 3 0 1 0 12 7A3 3 0 1 0 6 7";detail="M12 17A3 3 0 1 0 18 17A3 3 0 1 0 12 17";break;
            case "Security":main="M12 2L20 5V11Q20 18 12 22Q4 18 4 11V5Z";detail="M8.5 11.5L11 14 16 9";break;
            case "key":main="M9 12A6.5 6.5 0 1 1 12 15L6 21H3V17Z";detail="M16 8H16.4";break;
            case "cpu":main="M5 5H19V19H5Z M9 2V5 M15 2V5 M9 19V22 M15 19V22 M2 9H5 M2 15H5 M19 9H22 M19 15H22";detail="M9 9H15V15H9Z";break;
            case "ram":main="M2 6H22V17H2Z M5 17V20 M9 17V20 M15 17V20 M19 17V20";detail="M7 10V13 M12 10V13 M17 10V13";break;
            case "disk":main="M2 14L5 5H19L22 14V19H2Z M2 14H22";detail="M6 16.5H7 M11 16.5H11.2";break;
            case "network":main="M7 4L3 8 7 12 M3 8H18";detail="M17 12L21 16 17 20 M21 16H6";break;
            case "clock":main="M3 12A9 9 0 1 1 21 12A9 9 0 1 1 3 12";detail="M12 7V12L16 14";break;
            case "transactions":main="M3 11A9 9 0 0 1 19 6L21 9 M21 4V9H16";detail="M21 13A9 9 0 0 1 5 18L3 15 M3 20V15H8";break;
            case "archive":main="M3 4H21V9H3Z M5 9V20H19V9";detail="M10 13H14";break;
            case "users":main="M5 8A4 4 0 1 1 13 8A4 4 0 1 1 5 8 M2 20Q2 15 9 15T16 20";detail="M17 5Q22 9 17 12 M18 15Q22 16 22 20";break;
            case "box":main="M12 2L21 7V17L12 22 3 17V7Z M3 7L12 12 21 7 M12 12V22";detail="M7.5 4.5L16.5 9.5";break;
            case "VPN":main="M12 2L21 6V12Q20 18 12 22Q4 18 3 12V6Z";detail="M8 12L11 15 16 9";break;
            case "blocked":main="M5 10H19V21H5Z M8 10V7A4 4 0 1 1 16 7V10";detail="M12 14V17";break;
            default:main="M2 13H7L10 5 14 19 17 12H22";break;
        }
        var grid=new Grid{Width=24,Height=24};
        void Draw(string data,string ink){
            if(!iconShapes.TryGetValue(data,out var shape)){shape=Geometry.Parse(data);shape.Freeze();iconShapes[data]=shape;}
            grid.Children.Add(new Path{Data=shape,Stroke=Paint(ink),StrokeThickness=size>30?1.65:1.9,
                StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
        }
        Draw(main,color);if(detail!=null)Draw(detail,color==Teal?"#C77C20":color);
        return new Viewbox{Child=grid,Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center};
    }
    static string Topic(string title){
        switch(Loc.English(title.Split('·')[0].Trim())){
            case "CPU":case "Processes":return "cpu";
            case "Physical memory":case "Memory":case "Memory and network":case "PostgreSQL cache":return "ram";
            case "Disk space":case "Disk I/O":case "Disk operations":case "System disk":case "Disk":return "disk";
            case "PostgreSQL database":case "Block reads":case "Database size":case "PostgreSQL cluster":case "PostgreSQL":return "PostgreSQL";
            case "WAL and temporary files":case "Backups":case "Vacuum queue":return "archive";
            case "Network":case "Reads and writes":case "Database connections":return "network";
            case "Average time":case "Last interval":return "clock";
            case "Stress test":case "Transactions":case "Calls":return "transactions";
            case "Modified rows":case "Largest tables":case "Live rows":case "Dead tuples":return "Tables";
            case "Cluster sessions":case "Database sessions":case "Successful logins":case "Recent SSH logins":return "users";
            case "Containers":return "box";
            case "Queries by total time":case "Distinct queries":case "Web requests":return "Queries";
            case "Failed SSH logins":return "blocked";
            case "DDoS events":case "DDoS protection":return "Security";
            default:return title;
        }
    }
    static TextBlock WrapText(string text,double size=13,string ink=Muted,bool bold=false){
        var t=T(text,size,ink,bold);t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;return t;
    }
    static Grid Heading(string title,string id=null,double size=16,string color=Ink){
        var icon=Symbol(id??Topic(title),size<15?18:21);
        icon.Margin=new Thickness(0,0,8,0);
        var p=new Grid{Margin=new Thickness(0,0,0,5)};
        p.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});p.ColumnDefinitions.Add(new ColumnDefinition());
        var label=WrapText(title,size,color,true);Grid.SetColumn(label,1);
        p.Children.Add(icon);p.Children.Add(label);return p;
    }
    static Button Tab(string title,Action action,bool selected){
        var b=Btn(title,action,selected);b.Background=Brushes.Transparent;
        b.Padding=new Thickness(5,0,5,0);b.Margin=new Thickness(0);b.Height=46;
        var row=Heading(title,title,13,selected?Teal:Muted);row.Margin=new Thickness(0);
        var line=new Border{Height=3,Background=Paint(Teal),VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(2),Opacity=selected?1:0};
        var box=new Grid{Height=b.Height};box.Children.Add(row);box.Children.Add(line);
        b.Content=box;AutomationProperties.SetName(b,title);return b;
    }
    static TBox Entry<TBox>(TBox field) where TBox:Control{
        field.FontSize=16;field.MinHeight=41;field.Foreground=Paint(Ink);field.Background=Paint("#EDF2F6");
        field.VerticalContentAlignment=VerticalAlignment.Center;field.BorderThickness=new Thickness(0);
        var border=new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty,new CornerRadius(8));
        border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty,new Thickness(12,7,12,7));
        var area=new FrameworkElementFactory(typeof(ScrollViewer),"PART_ContentHost");
        area.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty,ScrollBarVisibility.Hidden);
        area.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty,ScrollBarVisibility.Hidden);
        area.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        border.AppendChild(area);field.Template=new ControlTemplate(field.GetType()){VisualTree=border};
        field.IsKeyboardFocusWithinChanged+=(s,e)=>field.Background=Paint(field.IsKeyboardFocusWithin?"#DAF3EF":"#EDF2F6");
        field.IsEnabledChanged+=(s,e)=>field.Opacity=field.IsEnabled?1:.5;
        return field;
    }
    static CheckBox Option(string title,bool on){
        var check=new CheckBox{IsChecked=on,Margin=new Thickness(8,10,8,3),VerticalContentAlignment=VerticalAlignment.Center,
            Cursor=System.Windows.Input.Cursors.Hand,Content=WrapText(title,13,Ink)};
        AutomationProperties.SetName(check,title);
        var panel=new FrameworkElementFactory(typeof(DockPanel));
        var mark=new FrameworkElementFactory(typeof(Border),"mark");
        mark.SetValue(Border.CornerRadiusProperty,new CornerRadius(5));
        mark.SetValue(FrameworkElement.WidthProperty,19.0);mark.SetValue(FrameworkElement.HeightProperty,19.0);
        mark.SetValue(FrameworkElement.MarginProperty,new Thickness(0,0,9,0));
        mark.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        mark.SetValue(Border.BackgroundProperty,Paint("#E4EBF1"));
        var tick=new FrameworkElementFactory(typeof(Path),"tick");
        tick.SetValue(Path.DataProperty,Geometry.Parse("M4 10L8 14 15 6"));
        tick.SetValue(Path.StrokeProperty,Brushes.White);tick.SetValue(Path.StrokeThicknessProperty,2.1);
        tick.SetValue(UIElement.OpacityProperty,0.0);mark.AppendChild(tick);panel.AppendChild(mark);
        panel.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template=new ControlTemplate(typeof(CheckBox)){VisualTree=panel};
        var trigger=new Trigger{Property=CheckBox.IsCheckedProperty,Value=true};
        trigger.Setters.Add(new Setter(Border.BackgroundProperty,Paint(Teal),"mark"));
        trigger.Setters.Add(new Setter(UIElement.OpacityProperty,1.0,"tick"));
        template.Triggers.Add(trigger);check.Template=template;return check;
    }
}
