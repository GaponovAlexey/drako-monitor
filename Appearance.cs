using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Animation;

using Microsoft.Win32;
using static Loc;

partial class MonitorWindow {
    const string Surface="surface";
    sealed class Skin {
        public readonly string Name,Base,Card,Accent,Tint,Soft,Text,Secondary,Action;
        public readonly bool Night;
        public Skin(string name,string bg,string card,string accent,string tint,string soft,string text,string secondary,string action,bool night=false){
            Name=name;Base=bg;Card=card;Accent=accent;Tint=tint;Soft=soft;Text=text;Secondary=secondary;Action=action;Night=night;
        }
        public string Resolve(string key){
            switch(key){
                case Bg:return Base;
                case Surface:return Card;
                case Ink:return Text;
                case Muted:return Secondary;
                case Teal:return Accent;
                case "#133B43":return Action;
                case "#D1F1E9":case "#D9F3ED":case "#D9F4ED":case "#DAF3EF":case "#E2F7F1":case "#E6F7F3":return Tint;
                case "#DFE6F0":case "#E4EBF1":case "#E8EEF5":case "#EAF0F5":
                case "#EDF2F6":case "#EDF2F7":case "#F1F5FA":case "#F5F8FB":case "#F6F8FB":return Soft;
            }
            if(Night)switch(key){
                case Blue:return "#83B7FF";
                case Violet:return "#C5A5FF";
                case Amber:case "#C77C20":case "#863500":return "#FFBC74";
                case Red:return "#FF939F";
                case "#FFD29E":case "#FFE3C2":case "#FFF0DC":return "#60391C";
                case "#F0EAFF":return "#3B2B53";
            }
            return key;
        }
    }
    static readonly Skin[] skins={
        new Skin("Light",Bg,"#FFFFFF",Teal,"#D9F4ED","#EAF0F5",Ink,Muted,"#133B43"),
        new Skin("Sky","#ECF7FF","#F9FDFF","#006B9A","#D2EFFF","#E0F0FA","#10314A","#40617B","#145879"),
        new Skin("Sepia","#F2E9DA","#FBF5EB","#885127","#F5DEBE","#EEE2D0","#412F21","#735C45","#714421"),
        new Skin("Sakura","#F7F1F8","#FFF9FC","#AB3865","#FCE0EB","#F3E6EF","#392438","#74516B","#903458"),
        new Skin("Dark","#090A0E","#181A20","#60DBCA","#193D39","#292D36","#F4F5FA","#B6C0D1","#18645F",true),
        new Skin("Ocean","#041C2C","#0A3047","#61DDF4","#104A60","#133D54","#EAFBFF","#ABCADA","#096783",true),
        new Skin("Forest","#00170C","#062A1B","#65E2A5","#114932","#103B29","#E6FAEF","#ADCFBE","#136044",true),
        new Skin("Sunset","#28131F","#422437","#FFA97E","#613644","#523044","#FFF1ED","#E3BBCF","#963C4A",true)
    };
    static Skin active=skins[0];
    static readonly Dictionary<string,SolidColorBrush> tones=new Dictionary<string,SolidColorBrush>();
    static Color Tone(string value)=>(Color)ColorConverter.ConvertFromString(value);
    static Brush LiveBrush(string key){
        var source=new SolidColorBrush(Tone(active.Resolve(key)));
        tones.Add(key,source);
        // Templates can freeze static brushes. Bind the color so existing controls follow changes.
        var brush=new SolidColorBrush();
        System.Windows.Data.BindingOperations.SetBinding(brush,SolidColorBrush.ColorProperty,
            new System.Windows.Data.Binding("Color"){Source=source,Mode=System.Windows.Data.BindingMode.OneWay});
        return brush;
    }
    readonly Grid windowStage=new Grid();
    Grid settingsStage;
    static readonly object WaveTag=new object();
    static void Reveal(Grid stage){
        if(stage==null||!stage.IsVisible||stage.ActualWidth<1||stage.ActualHeight<1)return;

        if(!stage.IsArrangeValid)return;
        double w=stage.ActualWidth,h=stage.ActualHeight;
        var dpi=VisualTreeHelper.GetDpi(stage);
        double scale=Math.Min(Math.Max(dpi.DpiScaleX,dpi.DpiScaleY),Math.Sqrt(4000000/(w*h)));
        var old=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w*scale),(int)Math.Ceiling(h*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        // Capture the visible blend as well when another palette is chosen mid-transition.
        old.Render(stage);old.Freeze();
        for(int i=stage.Children.Count-1;i>=0;i--)
            if(stage.Children[i] is Image prior&&ReferenceEquals(prior.Tag,WaveTag))stage.Children.RemoveAt(i);
        var mask=new LinearGradientBrush{StartPoint=new Point(0,1),EndPoint=new Point(1,0)};
        // Move a broad, feathered edge along the diagonal. Both corners fully settle.
        var slide=new TranslateTransform();
        mask.RelativeTransform=slide;
        foreach(var stop in new[]{(0.0,0),(.08,18),(.20,128),(.32,237),(.40,255)})
            mask.GradientStops.Add(new GradientStop(Color.FromArgb((byte)stop.Item2,0,0,0),stop.Item1));
        var wave=new Image{Tag=WaveTag,Source=old,Stretch=Stretch.Fill,OpacityMask=mask,IsHitTestVisible=false};
        Panel.SetZIndex(wave,int.MaxValue);
        stage.Children.Add(wave);
        DoubleAnimation Move(double sign)=>new DoubleAnimation(-.4*sign,sign,TimeSpan.FromMilliseconds(920)){
            EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}};
        var forward=Move(1);
        forward.Completed+=(s,e)=>stage.Children.Remove(wave);
        slide.BeginAnimation(TranslateTransform.XProperty,forward);
        slide.BeginAnimation(TranslateTransform.YProperty,Move(-1));
    }

    void ApplySkin(int id){
        if(active==skins[id])return;
        if(IsVisible&&WindowState!=WindowState.Minimized&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast){
            try{
                Reveal(windowStage);Reveal(settingsStage);
            }catch(InvalidOperationException){}catch(ArgumentException){}catch(OutOfMemoryException){}
        }
        active=skins[id];
        UpdateConsole();
        foreach(var pair in tones.ToArray())pair.Value.Color=Tone(active.Resolve(pair.Key));
    }
    static readonly string[] modes={"Fixed theme","Follow Windows","Schedule"};
    sealed class Appearance {
        public int Mode=1,Single,Day,Night=4,From=480,Until=1200;
        public Appearance Copy()=>(Appearance)MemberwiseClone();
        static string FileName=>Path.Combine(Profile.Root,"appearance.txt");
        public static Appearance Load(){
            try{
                var a=File.ReadAllText(FileName).Split(',').Select(x=>int.Parse(x,CultureInfo.InvariantCulture)).ToArray();
                if(a.Length==6&&a.All(x=>x>=0)&&a[0]<3&&a.Skip(1).Take(3).All(x=>x<skins.Length)&&a[4]<1440&&a[5]<1440&&a[4]!=a[5])
                    return new Appearance{Mode=a[0],Single=a[1],Day=a[2],Night=a[3],From=a[4],Until=a[5]};
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(FormatException){}catch(OverflowException){}
            return new Appearance();
        }
        public void Save(){
            Directory.CreateDirectory(Profile.Root);
            string temp=FileName+".new";
            File.WriteAllText(temp,string.Join(",",new[]{Mode,Single,Day,Night,From,Until}));
            if(File.Exists(FileName))File.Replace(temp,FileName,null);else File.Move(temp,FileName);
        }
        public int Current(DateTime now)=>Mode==0?Single:ActiveSlot(now)==1?Day:Night;
        public int ActiveSlot(DateTime now){
            if(Mode==0)return 0;
            if(Mode==1){
                try{return (int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)==0?2:1;}
                catch{return 1;}
            }
            int t=now.Hour*60+now.Minute;
            return (From<Until?t>=From&&t<Until:t>=From||t<Until)?1:2;
        }
    }
    Appearance appearance;
    bool previewing;
    readonly DispatcherTimer boundary=new DispatcherTimer();
    void StartAppearance(){
        appearance=demo?new Appearance():Appearance.Load();
        boundary.Tick+=(s,e)=>SyncAppearance();
        SystemEvents.UserPreferenceChanged+=WindowsAppearance;
        SystemEvents.TimeChanged+=ClockChanged;
        SystemEvents.PowerModeChanged+=PowerChanged;
        Closed+=(s,e)=>{
            boundary.Stop();
            SystemEvents.UserPreferenceChanged-=WindowsAppearance;
            SystemEvents.TimeChanged-=ClockChanged;
            SystemEvents.PowerModeChanged-=PowerChanged;
        };
        SyncAppearance();
    }
    void WindowsAppearance(object s,UserPreferenceChangedEventArgs e)=>ClockChanged(s,e);
    void PowerChanged(object s,PowerModeChangedEventArgs e){if(e.Mode==PowerModes.Resume)ClockChanged(s,e);}
    void ClockChanged(object s,EventArgs e){
        if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(SyncAppearance));
    }
    void SyncAppearance(){
        boundary.Stop();
        if(previewing)return;
        var now=DateTime.Now;
        ApplySkin(appearance.Current(now));
        if(appearance.Mode!=2)return;
        var next=new[]{appearance.From,appearance.Until}.Select(n=>now.Date.AddMinutes(n)).Select(t=>t<=now?t.AddDays(1):t).Min();
        boundary.Interval=next-now+TimeSpan.FromMilliseconds(100);
        boundary.Start();
    }
    static Button Segment(string name,Action click,bool selected){
        var b=Btn(name,click,selected);
        b.Margin=new Thickness(3);b.Padding=new Thickness(6,0,6,0);
        b.Content=WrapText(name,13,selected?Teal:Muted,true);
        b.MinHeight=40;b.Height=double.NaN;
        System.Windows.Automation.AutomationProperties.SetName(b,name);
        return b;
    }
    UIElement Languages(Action<int> choose){
        var grid=Columns(2);
        for(int k=0;k<Names.Length;k++){
            int id=k;
            var b=Btn(Names[id],()=>choose(id),id==Index,false,true);
            b.Margin=new Thickness(4);b.Height=48;
            b.Content=Pair(T(Names[id],14,id==Index?Teal:Ink,true),T(id==Index?"✓":Codes[id].ToUpperInvariant(),13,id==Index?Teal:Muted,true));
            System.Windows.Automation.AutomationProperties.SetName(b,Names[id]);
            grid.Children.Add(b);
        }
        return grid;
    }
    UIElement ThemeChooser(Action changed){
        previewing=true;
        var draft=appearance.Copy();
        int slot=draft.ActiveSlot(DateTime.Now);
        var modeBar=Columns(3);
        var slots=Columns(2);
        var choices=Columns(4);
        choices.SizeChanged+=(s,e)=>{int cols=e.NewSize.Width>=490?4:2;if(choices.Columns!=cols)choices.Columns=cols;};
        TextBox TimeField(int minutes,string label){
            var t=Entry(new TextBox{Text=TimeSpan.FromMinutes(minutes).ToString(@"hh\:mm"),MaxLength=5,
                HorizontalContentAlignment=HorizontalAlignment.Center,Width=88,Margin=new Thickness(4,3,3,3)});
            System.Windows.Automation.AutomationProperties.SetName(t,label);
            t.GotKeyboardFocus+=(s,e)=>t.SelectAll();
            return t;
        }
        var start=TimeField(draft.From,Tr("Day"));
        var end=TimeField(draft.Until,Tr("Night"));
        var note=WrapText("",13,Muted);
        note.Margin=new Thickness(6,0,6,0);
        var selectedName=T("",14,Teal,true);
        var summary=Pair(Heading(Tr("Theme"),"theme",15),selectedName);
        summary.Margin=new Thickness(6,0,6,0);summary.VerticalAlignment=VerticalAlignment.Center;
        var detail=new Grid{Height=52};
        detail.Children.Add(slots);detail.Children.Add(summary);
        var hint=new Border{Child=note,Height=50};
        var buttons=new Button[3];
        var targets=new Button[2];
        var tiles=new Button[skins.Length];
        var names=new TextBlock[skins.Length];
        var checks=new TextBlock[skins.Length];
        string Help()=>Tr(new[]{"Theme changes are saved automatically.","Choose themes for Windows light and dark modes.","Set the local start time for each theme."}[draft.Mode]);
        void Hint(string error=""){
            note.Text=error==""?Help():Tr(error);
            note.Foreground=Paint(error==""?Muted:Red);
        }
        bool Times(){
            bool Parse(string t,out TimeSpan value)=>TimeSpan.TryParseExact(t.Trim(),new[]{@"h\:mm",@"hh\:mm"},CultureInfo.InvariantCulture,out value)&&value.TotalHours<24;
            if(!Parse(start.Text,out var day)||!Parse(end.Text,out var night)||day==night)return false;
            draft.From=(int)day.TotalMinutes;draft.Until=(int)night.TotalMinutes;
            return true;
        }
        void Commit(){
            bool invalid=draft.Mode==2&&!Times();
            try{
                if(!demo)draft.Save();
                appearance=draft.Copy();
                changed();
            }catch(IOException){Hint("Could not save theme.");return;}
             catch(UnauthorizedAccessException){Hint("Could not save theme.");return;}
            Hint(invalid?"Enter two different times (HH:mm).":"");
        }
        bool resetting=false;
        void EditTime(object sender,TextChangedEventArgs args){
            if(resetting)return;
            if(!Times()){Hint("Enter two different times (HH:mm).");return;}
            Commit();
            slot=draft.ActiveSlot(DateTime.Now);
            Draw();
        }
        void Mark(Button b,string title,bool selected){
            b.Background=Paint(selected?"#D9F4ED":Bg);
            var label=(TextBlock)b.Content;
            label.Text=title;label.Foreground=Paint(selected?Teal:Muted);
            System.Windows.Automation.AutomationProperties.SetName(b,title);
        }
        string SlotLabel(string time,string system,int id){
            var name=draft.Mode==1?system:time;
            return name==skins[id].Name?Tr(name):Tr(name)+"  ·  "+Tr(skins[id].Name);
        }
        void Draw(){
            int pick=slot==0?draft.Single:slot==1?draft.Day:draft.Night;

            for(int i=0;i<buttons.Length;i++)Mark(buttons[i],Tr(modes[i]),draft.Mode==i);
            slots.Visibility=draft.Mode==0?Visibility.Collapsed:Visibility.Visible;
            summary.Visibility=draft.Mode==0?Visibility.Visible:Visibility.Collapsed;
            selectedName.Text=Tr(skins[draft.Single].Name);
            start.Visibility=end.Visibility=draft.Mode==2?Visibility.Visible:Visibility.Collapsed;
            Mark(targets[0],SlotLabel("Day","Light",draft.Day),slot==1);
            Mark(targets[1],SlotLabel("Night","Dark",draft.Night),slot==2);
            for(int i=0;i<tiles.Length;i++){
                tiles[i].Background=Paint(i==pick?"#D9F4ED":Bg);
                names[i].Foreground=Paint(i==pick?Teal:Ink);
                checks[i].Visibility=i==pick?Visibility.Visible:Visibility.Hidden;
            }
            // Snapshot the new selection with the old colors so the wave never duplicates labels.
            if(active!=skins[pick])settingsStage?.UpdateLayout();
            ApplySkin(pick);
        }
        for(int k=0;k<3;k++){
            int id=k;
            buttons[id]=Segment(Tr(modes[id]),()=>{
                if(draft.Mode==id)return;
                draft.Mode=id;
                if(id==2){
                    resetting=true;
                    start.SetCurrentValue(TextBox.TextProperty,TimeSpan.FromMinutes(draft.From).ToString(@"hh\:mm"));
                    end.SetCurrentValue(TextBox.TextProperty,TimeSpan.FromMinutes(draft.Until).ToString(@"hh\:mm"));
                    resetting=false;
                }
                slot=draft.ActiveSlot(DateTime.Now);
                Draw();Commit();
            },false);
            modeBar.Children.Add(buttons[id]);
        }
        for(int k=0;k<2;k++){
            int id=k;
            targets[id]=Segment("",()=>{slot=id+1;Draw();},false);
            slots.Children.Add(Pair(targets[id],id==0?start:end));
        }
        start.TextChanged+=EditTime;end.TextChanged+=EditTime;
        for(int k=0;k<skins.Length;k++){
            int id=k;var skin=skins[id];
            Brush Fixed(string hex)=>new SolidColorBrush(Tone(hex));
            var tile=tiles[id]=Btn(Tr(skin.Name),()=>{
                if(slot==0)draft.Single=id;else if(slot==1)draft.Day=id;else draft.Night=id;
                Draw();Commit();
            },false,false,true);

            tile.Height=96;tile.Padding=new Thickness(6);tile.Margin=new Thickness(3);
            System.Windows.Automation.AutomationProperties.SetName(tile,Tr(skin.Name));
            Border Bar(double width,string color)=>new Border{Height=5,Width=width,HorizontalAlignment=HorizontalAlignment.Left,Background=Fixed(color),CornerRadius=new CornerRadius(3),Margin=new Thickness(0,3,0,2)};
            var sample=new Border{Background=Fixed(skin.Card),CornerRadius=new CornerRadius(6),Padding=new Thickness(8,4,8,4),
                Child=Stack(Bar(32,skin.Accent),Bar(54,skin.Secondary))};
            var preview=new Border{Background=Fixed(skin.Base),CornerRadius=new CornerRadius(8),Padding=new Thickness(9),Child=sample};
            names[id]=T(Tr(skin.Name),13,Ink,true);
            checks[id]=T("✓",14,Teal,true);
            var label=Pair(names[id],checks[id]);
            label.Margin=new Thickness(4,6,4,0);
            tile.Content=Stack(preview,label);choices.Children.Add(tile);
        }
        Draw();Hint();
        choices.Margin=new Thickness(0,6,0,0);
        return Stack(modeBar,hint,detail,choices);
    }
}