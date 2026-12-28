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
                case "wallCard":case Surface:return Card;
                case Ink:return Text;
                case Muted:return Secondary;
                case Teal:return Accent;
                case "#133B43":return Action;
                case "#D1F1E9":case "#D9F3ED":case "#D9F4ED":case "#DAF3EF":case "#E2F7F1":case "#E6F7F3":return Tint;
                case "#DFE6F0":case "#E4EBF1":case "#E8EEF5":case "#EAF0F5":
                case "#EDF2F6":case "#EDF2F7":case "#F1F5FA":case "#F5F8FB":case "#F6F8FB":return Soft;
            }
            if(Name=="Ocean"||Name=="Sunset"){
                bool ocean=Name=="Ocean";
                switch(key){
                    case Blue:return ocean?"#7FCBD8":"#95BFD1";
                    case Violet:return ocean?"#C7AAEC":"#C6ABDA";
                    case Amber:case "#C77C20":case "#863500":return ocean?"#EBC488":"#E9BD76";
                    case Red:return ocean?"#F19DA6":"#F88C7E";
                    case "#FFD29E":case "#FFE3C2":case "#FFF0DC":return ocean?"#493426":"#50311D";
                    case "#F0EAFF":return ocean?"#382B51":"#442D40";
                }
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
        new Skin("Ocean","#10172B","#19243E","#A2B4F2","#2D3962","#213052","#D5DDF3","#A6B2D0","#425587",true),
        new Skin("Forest","#00170C","#062A1B","#65E2A5","#114932","#103B29","#E6FAEF","#ADCFBE","#136044",true),
        new Skin("Sunset","#201817","#302321","#E7999A","#51312F","#402D28","#EADAD0","#C5ADA1","#81443E",true)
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
    void Reveal(Grid stage){
        if(stage==null||!stage.IsVisible||stage.ActualWidth<1||stage.ActualHeight<1)return;

        if(!stage.IsArrangeValid)return;
        double w=stage.ActualWidth,h=stage.ActualHeight;
        var dpi=VisualTreeHelper.GetDpi(stage);
        double scale=Math.Min(Math.Max(dpi.DpiScaleX,dpi.DpiScaleY),Math.Sqrt(4000000/(w*h)));
        var old=new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w*scale),(int)Math.Ceiling(h*scale),96*scale,96*scale,PixelFormats.Pbgra32);
        // Keep the interactive settings panel above the transitioning dashboard.
        old.Render(root);old.Freeze();
        for(int i=stage.Children.Count-1;i>=0;i--)
            if(stage.Children[i] is Image prior&&ReferenceEquals(prior.Tag,WaveTag))stage.Children.RemoveAt(i);
        var mask=new LinearGradientBrush{StartPoint=new Point(0,1),EndPoint=new Point(1,0)};
        // Move a broad, feathered edge along the diagonal. Both corners fully settle.
        var slide=new TranslateTransform();
        mask.RelativeTransform=slide;
        foreach(var stop in new[]{(0.0,0),(.08,18),(.20,128),(.32,237),(.40,255)})
            mask.GradientStops.Add(new GradientStop(Color.FromArgb((byte)stop.Item2,0,0,0),stop.Item1));
        var wave=new Image{Tag=WaveTag,Source=old,Stretch=Stretch.Fill,OpacityMask=mask,IsHitTestVisible=false};
        Panel.SetZIndex(wave,1);
        stage.Children.Add(wave);
        DoubleAnimation Move(double sign)=>new DoubleAnimation(-.4*sign,sign,TimeSpan.FromMilliseconds(920)){
            EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}};
        var forward=Move(1);
        forward.Completed+=(s,e)=>stage.Children.Remove(wave);
        slide.BeginAnimation(TranslateTransform.XProperty,forward);
        slide.BeginAnimation(TranslateTransform.YProperty,Move(-1));
    }

    void ApplySkin(int id,int wall=0,int strength=100,int transparency=0,int filter=DefaultFilter){
        SetCardTransparency(transparency);
        SetDragonStrength(strength);
        SetDragonFilter(filter);
        if(active==skins[id]&&shownWall==wall)return;
        bool recolor=active!=skins[id];
        if(recolor&&IsVisible&&WindowState!=WindowState.Minimized&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast){
            try{
                Reveal(windowStage);
            }catch(InvalidOperationException){}catch(ArgumentException){}catch(OutOfMemoryException){}
        }
        active=skins[id];
        ApplyWallpaper(id,wall);
        if(!recolor)return;
        UpdateConsole();
        foreach(var pair in tones.ToArray())pair.Value.Color=Tone(active.Resolve(pair.Key));
        RefreshHeadCards();
    }
    static readonly string[] modes={"Wall.manual","Follow Windows","Schedule"};
    sealed class Appearance {
        public int Mode=1,Single,Day,Night=4,From=480,Until=1200;
        public int[] Walls=new int[skins.Length];
        public int[] Strength=skins.Select(s=>s.Night?97:83).ToArray();
        public int[] Filter=Enumerable.Repeat(DefaultFilter,skins.Length).ToArray();
        public int[] Transparency=skins.Select(s=>s.Night?8:5).ToArray();
        public Appearance Copy(){var copy=(Appearance)MemberwiseClone();copy.Walls=(int[])Walls.Clone();copy.Filter=(int[])Filter.Clone();copy.Strength=(int[])Strength.Clone();copy.Transparency=(int[])Transparency.Clone();return copy;}
        static string FileName=>Path.Combine(Profile.Root,"appearance.txt");
        public static Appearance Load(){
            try{
                var a=File.ReadAllText(FileName).Split(',').Select(x=>int.Parse(x,CultureInfo.InvariantCulture)).ToArray();
                if((a.Length==6||a.Length==7||a.Length==6+skins.Length||a.Length==6+2*skins.Length||a.Length==6+3*skins.Length||a.Length==6+4*skins.Length)&&a.All(x=>x>=0)&&a[0]<3&&a.Skip(1).Take(3).All(x=>x<skins.Length)&&a[4]<1440&&a[5]<1440&&a[4]!=a[5])
                    {
                    var settings=new Appearance{Mode=a[0],Single=a[1],Day=a[2],Night=a[3],From=a[4],Until=a[5]};
                    if(a.Length==7&&a[6]<sceneryNames.Length)settings.Walls[settings.Current(DateTime.Now)]=a[6];
                    if(a.Length>=6+skins.Length)
                        for(int i=0;i<skins.Length;i++)if(a[i+6]<sceneryNames.Length)settings.Walls[i]=a[i+6];
                    if(a.Length>=6+2*skins.Length)
                        for(int i=0;i<skins.Length;i++)if(a[6+skins.Length+i]<=100)settings.Strength[i]=a[6+skins.Length+i];
                    if(a.Length>=6+3*skins.Length){
                        for(int i=0;i<skins.Length;i++){
                            int value=a[6+2*skins.Length+i];
                            if(value<=100)settings.Transparency[i]=value;
                        }
                    }
                    if(a.Length==6+4*skins.Length)
                        for(int i=0;i<skins.Length;i++)if(a[6+3*skins.Length+i]<=100)settings.Filter[i]=a[6+3*skins.Length+i];
                    return settings;
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(FormatException){}catch(OverflowException){}
            return new Appearance();
        }
        public void Save(){
            Directory.CreateDirectory(Profile.Root);
            string temp=FileName+".new";
            File.WriteAllText(temp,string.Join(",",new[]{Mode,Single,Day,Night,From,Until}.Concat(Walls).Concat(Strength).Concat(Transparency).Concat(Filter)));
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
    void PowerChanged(object s,PowerModeChangedEventArgs e){if(e.Mode!=PowerModes.Resume||Dispatcher.HasShutdownStarted)return;
        ClockChanged(s,e);
        Dispatcher.BeginInvoke(new Action(TryReconnect));
    }
    void ClockChanged(object s,EventArgs e){
        if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(SyncAppearance));
    }
    void SyncAppearance(){
        boundary.Stop();
        if(previewing)return;
        var now=DateTime.Now;
        int skin=appearance.Current(now);
        ApplySkin(skin,appearance.Walls[skin],appearance.Strength[skin],appearance.Transparency[skin],appearance.Filter[skin]);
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
        var backdrops=Columns(4);
        choices.SizeChanged+=(s,e)=>{
            int cols=e.NewSize.Width>=490?4:2;
            if(choices.Columns!=cols)choices.Columns=backdrops.Columns=cols;
        };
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
        var hint=new Border{Child=note,MinHeight=36};
        var details=new Grid{MinHeight=48};
        details.Children.Add(slots);
        var paletteTitle=T(Tr("Wall.colors"),14,Ink,true);
        paletteTitle.Margin=new Thickness(6,0,0,0);
        details.Children.Add(paletteTitle);
        var walls=new Button[sceneryNames.Length];
        var previews=new Border[walls.Length];
        var previewTints=new DrawingGroup[walls.Length];
        int gallery=-1;
        bool settingValue=false;
        var adjustments=new Grid{Margin=new Thickness(6,8,6,0)};
        adjustments.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        adjustments.ColumnDefinitions.Add(new ColumnDefinition());
        adjustments.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        int Pick()=>slot==0?draft.Single:slot==1?draft.Day:draft.Night;
        async void Preview(int skin,int i){
            previewTints[i]=null;
            previews[i].Background=Paint(Surface);
            var picture=await Thumbnail(skin,i);
            if(gallery==skin&&picture!=null)previews[i].Background=picture.Brush(draft.Filter[skin],out previewTints[i]);
        }
        var wallChecks=new TextBlock[walls.Length];
        var wallLabels=new TextBlock[walls.Length];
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
        Action<int,bool> AddAdjustment(string title,int[] values,Action<int> apply){
            int row=adjustments.RowDefinitions.Count;
            adjustments.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var slider=AppearanceSlider(title);
            var amount=T("",13,Teal,true);
            amount.Width=60;amount.TextAlignment=TextAlignment.Right;
            var caption=T(title,13,Ink,true);
            caption.Margin=new Thickness(0,0,12,0);
            var cells=new FrameworkElement[]{caption,slider,amount};
            for(int col=0;col<cells.Length;col++){
                Grid.SetColumn(cells[col],col);Grid.SetRow(cells[col],row);
                adjustments.Children.Add(cells[col]);
            }
            bool dirty=false;
            void Save(){
                if(!dirty)return;
                dirty=false;Commit();
            }
            slider.ValueChanged+=(s,e)=>{
                if(settingValue||!slider.IsEnabled)return;
                int value=(int)Math.Round(e.NewValue);
                values[Pick()]=value;
                amount.Text=value+" %";
                apply(value);
                dirty=true;
                if(!slider.IsMouseCaptureWithin)Save();
            };
            slider.LostMouseCapture+=(s,e)=>Save();
            slider.Unloaded+=(s,e)=>Save();
            return (pick,enabled)=>{
                slider.Value=values[pick];
                slider.IsEnabled=enabled;
                foreach(var cell in cells)cell.Opacity=enabled?1:.5;
                amount.Text=enabled?values[pick]+" %":"—";
            };
        }
        var showStrength=AddAdjustment(Tr("Wall.strength"),draft.Strength,SetDragonStrength);
        var showFilter=AddAdjustment(Tr("Wall.filter"),draft.Filter,value=>{
            SetDragonFilter(value);
            foreach(var tint in previewTints)if(tint!=null)tint.Opacity=value/100.0;
        });
        var showTransparency=AddAdjustment(Tr("Wall.cards"),draft.Transparency,SetCardTransparency);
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
            int pick=Pick();
            if(gallery!=pick){
                gallery=pick;
                for(int i=1;i<walls.Length;i++)Preview(pick,i);
            }

            for(int i=0;i<buttons.Length;i++)Mark(buttons[i],Tr(modes[i]),draft.Mode==i);
            slots.Visibility=draft.Mode==0?Visibility.Collapsed:Visibility.Visible;
            paletteTitle.Visibility=draft.Mode==0?Visibility.Visible:Visibility.Collapsed;
            for(int i=0;i<walls.Length;i++){
                bool selected=i==draft.Walls[pick];
                walls[i].Background=Paint(selected?"#D9F4ED":Bg);
                wallChecks[i].Visibility=selected?Visibility.Visible:Visibility.Hidden;
                wallLabels[i].Foreground=Paint(selected?Teal:Ink);
            }
            start.Visibility=end.Visibility=draft.Mode==2?Visibility.Visible:Visibility.Collapsed;
            Mark(targets[0],SlotLabel("Day","Light",draft.Day),slot==1);
            Mark(targets[1],SlotLabel("Night","Dark",draft.Night),slot==2);
            for(int i=0;i<tiles.Length;i++){
                tiles[i].Background=Paint(i==pick?"#D9F4ED":Bg);
                names[i].Foreground=Paint(i==pick?Teal:Ink);
                checks[i].Visibility=i==pick?Visibility.Visible:Visibility.Hidden;
            }
            settingValue=true;
            showStrength(pick,draft.Walls[pick]!=0&&!SystemParameters.HighContrast);
            showFilter(pick,draft.Walls[pick]!=0&&!SystemParameters.HighContrast);
            showTransparency(pick,!SystemParameters.HighContrast);
            settingValue=false;
            ApplySkin(pick,draft.Walls[pick],draft.Strength[pick],draft.Transparency[pick],draft.Filter[pick]);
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

            tile.Height=80;tile.Padding=new Thickness(6);tile.Margin=new Thickness(3);
            System.Windows.Automation.AutomationProperties.SetName(tile,Tr(skin.Name));
            var chips=Line();
            foreach(var color in new[]{skin.Accent,skin.Secondary,skin.Soft})
                chips.Children.Add(new Border{Width=17,Height=17,CornerRadius=new CornerRadius(9),
                    Background=Fixed(color),Margin=new Thickness(2,0,2,0)});
            chips.HorizontalAlignment=HorizontalAlignment.Center;
            var preview=new Border{Height=36,Background=Fixed(skin.Card),CornerRadius=new CornerRadius(6),Child=chips};
            names[id]=T(Tr(skin.Name),13,Ink,true);
            checks[id]=T("✓",14,Teal,true);
            var label=Pair(names[id],checks[id]);
            label.Margin=new Thickness(4,6,4,0);
            tile.Content=Stack(preview,label);choices.Children.Add(tile);
        }
        for(int k=0;k<walls.Length;k++){
            int id=k;
            string title=Tr(sceneryNames[id]);
            var tile=walls[id]=Btn(title,()=>{
                if(draft.Walls[Pick()]==id)return;
                draft.Walls[Pick()]=id;Draw();Commit();
            },false,false,true);
            tile.Height=126;tile.Padding=new Thickness(6);tile.Margin=new Thickness(3);
            System.Windows.Automation.AutomationProperties.SetName(tile,title);
            var preview=previews[id]=new Border{Height=82,Background=Paint(Surface),CornerRadius=new CornerRadius(6)};
            if(id==0){
                var empty=T("∅",23,Muted);
                empty.HorizontalAlignment=HorizontalAlignment.Center;
                preview.Child=empty;
            }
            wallLabels[id]=T(title,12,Ink,true);
            wallChecks[id]=T("✓",14,Teal,true);
            var label=Pair(wallLabels[id],wallChecks[id]);
            label.Margin=new Thickness(3,5,3,0);
            tile.Content=Stack(preview,label);
            tile.ToolTip=title;
            backdrops.Children.Add(tile);
        }
        Draw();Hint();
        var wallTitle=T(Tr("Wall.title"),14,Ink,true);
        wallTitle.Margin=new Thickness(6,15,0,7);
        return Stack(modeBar,hint,details,choices,wallTitle,backdrops,adjustments);
    }
}
