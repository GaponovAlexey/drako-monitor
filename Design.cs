using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

partial class MonitorWindow {
    static readonly FontFamily Inter=new FontFamily(new Uri("pack://application:,,,/"),"./fonts/#Inter, Inter, Segoe UI");
    // A full-size transparent hit area surrounds the slim thumb on both vertical viewers.
    static readonly Lazy<Style> verticalBar=new Lazy<Style>(()=>(Style)System.Windows.Markup.XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
  <Style.Resources>
    <ControlTemplate x:Key='PageArea' TargetType='RepeatButton'>
      <Border Background='Transparent'/>
    </ControlTemplate>
    <ControlTemplate x:Key='Grip' TargetType='Thumb'>
      <Border Background='Transparent' Padding='0,2'>
        <Border x:Name='pill' Width='5' Background='#94B5B9' CornerRadius='4'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'>
          <Setter TargetName='pill' Property='Width' Value='8'/>
          <Setter TargetName='pill' Property='Background' Value='#309D94'/>
        </Trigger>
        <Trigger Property='IsDragging' Value='True'>
          <Setter TargetName='pill' Property='Width' Value='8'/>
          <Setter TargetName='pill' Property='Background' Value='#00796F'/>
        </Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Style.Resources>
  <Setter Property='Focusable' Value='False'/>
  <Style.Triggers>
    <Trigger Property='Orientation' Value='Vertical'>
      <Setter Property='Width' Value='16'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ScrollBar'>
            <Track x:Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True'>
              <Track.DecreaseRepeatButton>
                <RepeatButton Template='{StaticResource PageArea}' Command='ScrollBar.PageUpCommand' Focusable='False'/>
              </Track.DecreaseRepeatButton>
              <Track.Thumb><Thumb Template='{StaticResource Grip}'/></Track.Thumb>
              <Track.IncreaseRepeatButton>
                <RepeatButton Template='{StaticResource PageArea}' Command='ScrollBar.PageDownCommand' Focusable='False'/>
              </Track.IncreaseRepeatButton>
            </Track>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Trigger>
  </Style.Triggers>
</Style>"));
    static ScrollViewer Scroller(Thickness padding=new Thickness()){
        var view=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=padding};
        if(!SystemParameters.HighContrast)view.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)]=verticalBar.Value;
        return view;
    }
    static void Typography(Window w){
        w.FontFamily=Inter;w.FontSize=15;w.Foreground=Paint(Ink);w.UseLayoutRounding=true;
        TextOptions.SetTextFormattingMode(w,TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(w,TextRenderingMode.ClearType);
        w.Resources[typeof(ToolTip)]=new Style(typeof(ToolTip)){Setters={
            new Setter(Control.FontFamilyProperty,Inter),new Setter(Control.FontSizeProperty,14.0)}};
    }
    static FrameworkElement Symbol(string id,double size,string color=Teal){
        string main,detail=null;
        switch(id){
            case "Сводка":main="M3 3H10V12H3Z M14 3H21V8H14Z M14 12H21V21H14Z";detail="M3 16H10V21H3Z";break;
            case "saved":main="M4 5H8L11 8H20Q22 8 22 10V18Q22 20 20 20H4Q2 20 2 18V7Q2 5 4 5Z";detail="M9 14L11 16 16 11";break;
            case "hosts":main="M3 5H21V13H3Z M12 13V18 M4 18H20 M4 18V21 M20 18V21";detail="M7 9H9";break;
            case "new":main="M3 5H21V12H3Z M7 8.5H9 M3 16H11V20H3Z";detail="M17.5 15V22 M14 18.5H21";break;
            case "Сервер":main="M4 3H20Q21 3 21 5V9Q21 10 20 10H4Q3 10 3 9V4Q3 3 4 3Z M4 14H20Q21 14 21 15V20Q21 21 20 21H4Q3 21 3 20V15Q3 14 4 14Z M7 6.5H10 M7 17.5H10";detail="M17 6.5H17.4 M17 17.5H17.4";break;
            case "PostgreSQL":main="M4 6C4 1.5 20 1.5 20 6S4 10.5 4 6V18C4 22.5 20 22.5 20 18V6";detail="M4 12C4 16.5 20 16.5 20 12";break;
            case "Таблицы":main="M5 4H19Q21 4 21 6V18Q21 20 19 20H5Q3 20 3 18V6Q3 4 5 4Z M3 14.5H21 M10 9V20";detail="M3 9H21";break;
            case "Запросы":main="M7 6L2 12 7 18 M17 6L22 12 17 18";detail="M14 3L10 21";break;
            case "Службы":main="M3 7H6 M12 7H21 M3 17H12 M18 17H21 M6 7A3 3 0 1 0 12 7A3 3 0 1 0 6 7";detail="M12 17A3 3 0 1 0 18 17A3 3 0 1 0 12 17";break;
            case "Безопасность":main="M12 2L20 5V11Q20 18 12 22Q4 18 4 11V5Z";detail="M8.5 11.5L11 14 16 9";break;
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
            case "blocked":main="M5 10H19V21H5Z M8 10V7A4 4 0 1 1 16 7V10";detail="M12 14V17";break;
            default:main="M2 13H7L10 5 14 19 17 12H22";break;
        }
        var grid=new Grid{Width=24,Height=24};
        void Draw(string data,string ink){
            var shape=Geometry.Parse(data);shape.Freeze();
            grid.Children.Add(new Path{Data=shape,Stroke=Paint(ink),StrokeThickness=size>30?1.65:1.9,
                StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
        }
        Draw(main,color);if(detail!=null)Draw(detail,color==Teal?"#C77C20":color);
        return new Viewbox{Child=grid,Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center};
    }
    static string Topic(string title){
        switch(title.Split('·')[0].Trim()){
            case "Процессор":case "Нагрузка по процессам":return "cpu";
            case "Оперативная память":case "Память":case "Память и сеть":case "Кэш PostgreSQL":return "ram";
            case "Системный диск":case "Диск":return "disk";
            case "База PostgreSQL":case "Размер базы":case "Кластер PostgreSQL":case "PostgreSQL":return "PostgreSQL";
            case "Журнал и временные файлы":case "Резервные копии":case "Очередь очистки":return "archive";
            case "Сеть":case "Чтение и запись":case "Подключения к базе":return "network";
            case "Среднее время":case "За последний интервал":return "clock";
            case "Транзакции":case "Вызовы":return "transactions";
            case "Изменённые строки":case "Крупные таблицы":case "Живые строки":case "Устаревшие версии":return "Таблицы";
            case "Сеансы кластера":case "Сеансы базы":case "Успешные входы":case "Последние входы по SSH":return "users";
            case "Контейнеры":return "box";
            case "Запросы с наибольшим общим временем":case "Варианты запросов":case "Веб-запросы":return "Запросы";
            case "Отказы SSH":return "blocked";
            case "События DDoS":case "Защита от DDoS":return "Безопасность";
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
        b.Padding=new Thickness(9,0,9,0);b.Margin=new Thickness(0);b.Height=46;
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
