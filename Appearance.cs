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
using System.Windows.Input;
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
    static void Reveal(Grid stage,Point origin,Color accent){
        if(stage==null||!stage.IsVisible||stage.ActualWidth<1||stage.ActualHeight<1)return;
        if(stage.Children.Count>1)stage.Children.RemoveAt(1);
        var visual=stage.Children[0] as FrameworkElement;
        if(visual==null||!visual.IsArrangeValid)return;
        double w=stage.ActualWidth,h=stage.ActualHeight;
        var at=stage.PointFromScreen(origin);
        double dx=Math.Max(Math.Abs(at.X),Math.Abs(w-at.X)),dy=Math.Max(Math.Abs(at.Y),Math.Abs(h-at.Y));
        double extent=Math.Sqrt(dx*dx+dy*dy)*1.19;
        var dpi=VisualTreeHelper.GetDpi(visual);
        double scale=Math.Min(Math.Max(dpi.DpiScaleX,dpi.DpiScaleY),Math.Sqrt(4000000/(w*h)));
        var old=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w*scale),(int)Math.Ceiling(h*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        old.Render(visual);old.Freeze();
        RadialGradientBrush Circle()=>new RadialGradientBrush{MappingMode=BrushMappingMode.Absolute,Center=at,GradientOrigin=at,RadiusX=1,RadiusY=1};
        var mask=Circle();
        mask.GradientStops.Add(new GradientStop(Colors.Transparent,.86));
        mask.GradientStops.Add(new GradientStop(Colors.Black,.995));
        var glow=Circle();
        var edge=Color.FromArgb(48,accent.R,accent.G,accent.B);
        var zero=Color.FromArgb(0,accent.R,accent.G,accent.B);
        glow.GradientStops.Add(new GradientStop(zero,.83));
        glow.GradientStops.Add(new GradientStop(edge,.90));
        glow.GradientStops.Add(new GradientStop(zero,.97));
        var wave=new Grid{IsHitTestVisible=false,ClipToBounds=true};
        wave.Children.Add(new Image{Source=old,Stretch=Stretch.Fill,OpacityMask=mask});
        wave.Children.Add(new Border{Background=glow});
        stage.Children.Add(wave);
        var animation=new DoubleAnimation(1,extent,TimeSpan.FromMilliseconds(510)){
            EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}};
        foreach(var brush in new[]{mask,glow}){
            brush.BeginAnimation(RadialGradientBrush.RadiusXProperty,animation);
            brush.BeginAnimation(RadialGradientBrush.RadiusYProperty,animation);
        }
        var fade=new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(110)){BeginTime=TimeSpan.FromMilliseconds(400)};
        fade.Completed+=(s,e)=>stage.Children.Remove(wave);
        wave.BeginAnimation(OpacityProperty,fade);
    }
    void ApplySkin(int id){
        if(active==skins[id])return;
        if(IsVisible&&WindowState!=WindowState.Minimized&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast){
            try{
                var anchor=previewing?Keyboard.FocusedElement as FrameworkElement:null;
                if(anchor==null||!anchor.IsVisible||!anchor.IsDescendantOf(settingsStage??windowStage))anchor=settings;
                Point center=anchor.PointToScreen(new Point(anchor.ActualWidth/2,anchor.ActualHeight/2));
                if(previewing&&settingsStage!=null&&settingsStage.IsMouseOver)
                    center=settingsStage.PointToScreen(Mouse.GetPosition(settingsStage));
                var accent=Tone(skins[id].Accent);
                Reveal(windowStage,center,accent);Reveal(settingsStage,center,accent);
            }catch(InvalidOperationException){}catch(ArgumentException){}catch(OutOfMemoryException){}
        }
        active=skins[id];
        foreach(var pair in tones.ToArray())pair.Value.Color=Tone(active.Resolve(pair.Key));
    }
    static readonly string[] modes={"Fixed theme","Follow Windows","Schedule"};
    sealed class Appearance {
        public int Mode,Single,Day,Night=4,From=480,Until=1200;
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
        public int Current(DateTime now){
            if(Mode==0)return Single;
            if(Mode==1){
                try{return (int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)==0?Night:Day;}
                catch{return Day;}
            }
            int t=now.Hour*60+now.Minute;
            return (From<Until?t>=From&&t<Until:t>=From||t<Until)?Day:Night;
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
    UIElement ThemeChooser(Action done,Action cancel){
        var draft=appearance.Copy();
        previewing=true;
        int slot=draft.Mode==0?0:draft.Current(DateTime.Now)==draft.Day?1:2;
        var modeBar=Columns(3);
        var slots=Columns(2);
        var choices=Columns(4);
        choices.SizeChanged+=(s,e)=>{int cols=e.NewSize.Width>=490?4:2;if(choices.Columns!=cols)choices.Columns=cols;};
        TextBox TimeField(int minutes,string label){
            var t=Entry(new TextBox{Text=TimeSpan.FromMinutes(minutes).ToString(@"hh\:mm"),MaxLength=5,
                HorizontalContentAlignment=HorizontalAlignment.Center,Margin=new Thickness(4,5,4,4)});
            System.Windows.Automation.AutomationProperties.SetName(t,label);
            t.GotKeyboardFocus+=(s,e)=>t.SelectAll();
            return t;
        }
        var start=TimeField(draft.From,Tr("Day"));
        var end=TimeField(draft.Until,Tr("Night"));
        var times=Columns(2,start,end);
        var note=WrapText("",13,Muted);
        note.Margin=new Thickness(5,8,5,12);
        var warning=WrapText("",13,Red);
        var save=Btn(Tr("Save"),Save,false,true);
        var actions=Pair(warning,Line(Btn(Tr("Cancel"),cancel),save));
        actions.Margin=new Thickness(4,15,4,2);
        void Save(){
            if(draft.Mode==2){
                bool Parse(string t,out TimeSpan value)=>TimeSpan.TryParseExact(t.Trim(),new[]{@"h\:mm",@"hh\:mm"},CultureInfo.InvariantCulture,out value)&&value.TotalHours<24;
                if(!Parse(start.Text,out var day)||!Parse(end.Text,out var night)||day==night){
                    warning.Text=Tr("Enter two different times (HH:mm).");return;
                }
                draft.From=(int)day.TotalMinutes;draft.Until=(int)night.TotalMinutes;
            }
            try{if(!demo)draft.Save();}
            catch(Exception){warning.Text=Tr("Could not save theme.");return;}
            appearance=draft;
            done();
        }
        string SlotLabel(string time,string system,int id){
            var name=draft.Mode==1?system:time;
            return name==skins[id].Name?Tr(name):Tr(name)+"  ·  "+Tr(skins[id].Name);
        }
        void Draw(){
            int pick=slot==0?draft.Single:slot==1?draft.Day:draft.Night;
            ApplySkin(pick);
            modeBar.Children.Clear();slots.Children.Clear();choices.Children.Clear();
            for(int k=0;k<3;k++){
                int id=k;
                modeBar.Children.Add(Segment(Tr(modes[k]),()=>{
                    draft.Mode=id;slot=id==0?0:draft.Current(DateTime.Now)==draft.Day?1:2;
                    warning.Text="";Draw();
                },draft.Mode==id));
            }
            note.Text=Tr(new[]{"Choose a theme to preview it.","Choose themes for Windows light and dark modes.","Set the local start time for each theme."}[draft.Mode]);
            slots.Visibility=draft.Mode==0?Visibility.Collapsed:Visibility.Visible;
            times.Visibility=draft.Mode==2?Visibility.Visible:Visibility.Collapsed;
            if(draft.Mode!=0){
                slots.Children.Add(Segment(SlotLabel("Day","Light",draft.Day),()=>{slot=1;Draw();},slot==1));
                slots.Children.Add(Segment(SlotLabel("Night","Dark",draft.Night),()=>{slot=2;Draw();},slot==2));
            }
            for(int k=0;k<skins.Length;k++){
                int id=k;var skin=skins[id];bool selected=id==pick;
                Brush Fixed(string hex)=>new SolidColorBrush(Tone(hex));
                var tile=Btn(Tr(skin.Name),()=>{
                    if(slot==0)draft.Single=id;else if(slot==1)draft.Day=id;else draft.Night=id;
                    Draw();
                },selected,false,true);
                tile.Height=96;tile.Padding=new Thickness(6);tile.Margin=new Thickness(3);
                System.Windows.Automation.AutomationProperties.SetName(tile,Tr(skin.Name));
                Border Bar(double width,string color)=>new Border{Height=5,Width=width,HorizontalAlignment=HorizontalAlignment.Left,Background=Fixed(color),CornerRadius=new CornerRadius(3),Margin=new Thickness(0,3,0,2)};
                var sample=new Border{Background=Fixed(skin.Card),CornerRadius=new CornerRadius(6),Padding=new Thickness(8,4,8,4),
                    Child=Stack(Bar(32,skin.Accent),Bar(54,skin.Secondary))};
                var preview=new Border{Background=Fixed(skin.Base),CornerRadius=new CornerRadius(8),Padding=new Thickness(9),Child=sample};
                var label=Pair(T(Tr(skin.Name),13,selected?Teal:Ink,true),T(selected?"✓":"",14,Teal,true));
                label.Margin=new Thickness(4,6,4,0);
                tile.Content=Stack(preview,label);choices.Children.Add(tile);
            }
        }
        Draw();
        choices.Margin=new Thickness(0,10,0,0);
        return Stack(modeBar,note,slots,times,choices,actions);
    }
}
