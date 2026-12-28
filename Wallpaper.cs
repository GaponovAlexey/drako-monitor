using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;

partial class MonitorWindow {
    static readonly string[] sceneryNames={"Wall.none","Wall.cocoa","Wall.flight","Wall.nap"};
    static readonly string[] dragonFiles={null,"cocoa","flight","nap"};
    const int DefaultFilter=63; // Previously the palette contributed 5/8 of each pixel.
    sealed class DragonImage {
        public BitmapSource Original,Filtered;
        // Keep both layers aligned. Dragging the slider only changes compositor opacity.
        public DrawingBrush Brush(int percent,out DrawingGroup tint){
            var bounds=new Rect(0,0,Original.PixelWidth,Original.PixelHeight);
            var layers=new DrawingGroup();
            layers.Children.Add(new ImageDrawing(Original,bounds));
            tint=new DrawingGroup{Opacity=percent/100.0};
            tint.Children.Add(new ImageDrawing(Filtered,bounds));
            layers.Children.Add(tint);
            return new DrawingBrush(layers){Stretch=Stretch.UniformToFill};
        }
    }
    static readonly Task<DragonImage>[,] thumbnails=new Task<DragonImage>[skins.Length,4];
    // Decode each source once, on demand. Only the selected scene needs a large bitmap.
    static readonly Lazy<BitmapSource>[,] originals=DragonSources();
    static Lazy<BitmapSource>[,] DragonSources(){
        var sources=new Lazy<BitmapSource>[dragonFiles.Length,2];
        for(int i=1;i<dragonFiles.Length;i++){
            string name="dragon-"+dragonFiles[i]+".png";
            sources[i,0]=new Lazy<BitmapSource>(()=>DecodeDragon(name,0));
            sources[i,1]=new Lazy<BitmapSource>(()=>DecodeDragon(name,320));
        }
        return sources;
    }
    static BitmapSource DecodeDragon(string name,int width){
        using(var stream=typeof(MonitorWindow).Assembly.GetManifestResourceStream(name)){
            var image=new BitmapImage();
            image.BeginInit();
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth=width;
            image.StreamSource=stream;
            image.EndInit();
            var frame=new FormatConvertedBitmap(image,PixelFormats.Bgr32,null,0);
            frame.Freeze();
            return frame;
        }
    }
    static DragonImage ReadDragon(int skin,int number,bool small){
        try{
            var frame=originals[number,small?1:0].Value;
            int stride=frame.PixelWidth*4;
            var pixels=new byte[stride*frame.PixelHeight];
            frame.CopyPixels(pixels,stride,0);
            // Prepare the full-strength gradient once per palette.
            var theme=skins[skin];
            var low=Tone(theme.Night?theme.Base:theme.Accent);
            var high=Tone(theme.Night?theme.Accent:theme.Base);
            byte[] Ramp(int dark,int light){
                var ramp=new byte[256];
                for(int i=0;i<256;i++)ramp[i]=(byte)((dark*(255-i)+light*i+127)/255);
                return ramp;
            }
            var blue=Ramp(low.B,high.B);var green=Ramp(low.G,high.G);var red=Ramp(low.R,high.R);
            for(int i=0;i<pixels.Length;i+=4){
                int luma=(19*pixels[i]+183*pixels[i+1]+54*pixels[i+2])>>8;
                pixels[i]=blue[luma];
                pixels[i+1]=green[luma];
                pixels[i+2]=red[luma];
            }
            var image=BitmapSource.Create(frame.PixelWidth,frame.PixelHeight,96,96,PixelFormats.Bgr32,null,pixels,stride);
            image.Freeze();
            return new DragonImage{Original=frame,Filtered=image};
        }catch(Exception){return null;}
    }
    static Task<DragonImage> Thumbnail(int skin,int number){
        return thumbnails[skin,number]??(thumbnails[skin,number]=Task.Run(()=>ReadDragon(skin,number,true)));
    }
    static void WarmTiles(int skin){
        for(int i=1;i<=3;i++)_=Thumbnail(skin,i);
    }
    // Keep only the current palette's large pictures. A click can use the
    // visible thumbnail in the same dispatcher turn while decoding finishes.
    static int prepared=-1;
    static readonly Task<DragonImage>[] pictures=new Task<DragonImage>[4];
    static Task<DragonImage> Picture(int skin,int number){
        if(prepared!=skin){
            Array.Clear(pictures,0,pictures.Length);
            prepared=skin;
        }
        return pictures[number]??(pictures[number]=Task.Run(()=>ReadDragon(skin,number,false)));
    }
    int shownWall,wallRequest,dragonStrength=100,dragonFilter=DefaultFilter;
    DrawingGroup wallpaperTint;
    void SetDragonFilter(int percent){
        dragonFilter=percent;
        if(wallpaperTint!=null)wallpaperTint.Opacity=percent/100.0;
    }
    // Head and horns, including a soft outer edge, in 1672 x 941 wallpaper coordinates.
    static readonly (double x,double y,double rx,double ry,double angle)[] heads={
        (0,0,0,0,0),
        (860,222,384,292,-24), // Cocoa
        (861,251,431,315,-26), // Flight
        (966,369,620,338,-37)  // Nap
    };
    static readonly (Point left,Point right)[] eyes={
        (new Point(),new Point()),
        (new Point(747,270),new Point(889,236)),
        (new Point(731,321),new Point(895,282)),
        (new Point(727,507),new Point(929,453))
    };
    // One clock per window, so rebuilt cards join the current transition instead of restarting it.
    static readonly DependencyProperty HeadRevealProperty=DependencyProperty.Register(
        "HeadReveal",typeof(double),typeof(MonitorWindow),new PropertyMetadata(0.0,(sender,args)=>{
            var window=(MonitorWindow)sender;
            window.headReveal=(double)args.NewValue;
            foreach(var card in window.headCards)card.UpdateFade(true);
        }));
    double headReveal;
    void RevealHeadOnTab(){
        if(shownWall==0||dragonStrength==0||SystemParameters.HighContrast||!SystemParameters.ClientAreaAnimation){
            BeginAnimation(HeadRevealProperty,null);return;
        }
        var animation=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(headReveal,TimeSpan.Zero));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(1,TimeSpan.FromMilliseconds(130),
            new SineEase{EasingMode=EasingMode.EaseOut}));
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(1,TimeSpan.FromMilliseconds(625)));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0,TimeSpan.FromMilliseconds(1500),
            new SineEase{EasingMode=EasingMode.EaseInOut}));
        BeginAnimation(HeadRevealProperty,animation,HandoffBehavior.SnapshotAndReplace);
    }
    readonly System.Collections.Generic.HashSet<WallpaperCard> headCards=new System.Collections.Generic.HashSet<WallpaperCard>();
    sealed class WallpaperCard:Border {
        MonitorWindow owner;
        RadialGradientBrush fade;
        public WallpaperCard(){
            Loaded+=(s,e)=>{
                var win=System.Windows.Window.GetWindow(this) as MonitorWindow;
                if(win==null||!win.root.IsAncestorOf(this))return;
                owner=win;owner.headCards.Add(this);
                UpdateFade();
            };
            SizeChanged+=(s,e)=>UpdateFade();
            Unloaded+=(s,e)=>{
                owner?.headCards.Remove(this);owner=null;
                Restore();
            };
        }
        void Restore(){
            if(fade!=null&&Background==fade)Background=Paint("wallCard");
            fade=null;
        }
        Point position;
        public void UpdateFade(bool animating=false){
            if(owner==null)return;
            var normal=Paint("wallCard");
            if(Background!=normal&&Background!=fade)return;
            var canvas=owner.root;
            if(owner.shownWall==0||owner.dragonStrength==0||SystemParameters.HighContrast||
                !(canvas.Background is DrawingBrush)||normal.Opacity==0||(!animating&&!canvas.IsAncestorOf(this))){
                Restore();return;
            }
            double w=canvas.ActualWidth,h=canvas.ActualHeight;
            double scale=Math.Max(w/1672,h/941);
            var head=heads[owner.shownWall];
            var pair=eyes[owner.shownWall];
            var axis=pair.right-pair.left;
            var centre=pair.left+axis*.5;
            if(!animating)position=TranslatePoint(new Point(),canvas);
            double t=owner.headReveal;
            double Blend(double small,double large)=>small+(large-small)*t;
            double x=w*.5+(Blend(centre.X,head.x)-836)*scale-position.X;
            double y=h*.5+(Blend(centre.Y,head.y)-470.5)*scale-position.Y;
            var transform=Matrix.Identity;
            transform.Scale(Blend(axis.Length*.5+147,head.rx)*scale,Blend(111,head.ry)*scale);
            transform.Rotate(Blend(Math.Atan2(axis.Y,axis.X)*180/Math.PI,head.angle));
            transform.Translate(x,y);
            // Project the rotated ellipse onto both axes so its edges never pop in during scrolling.
            double dx=Math.Sqrt(transform.M11*transform.M11+transform.M21*transform.M21);
            double dy=Math.Sqrt(transform.M12*transform.M12+transform.M22*transform.M22);
            if(scale<=0||x < -dx||x>ActualWidth+dx||y < -dy||y>ActualHeight+dy){
                Restore();return;
            }
            // Only the fill changes. Children, hit testing and the card's rounded edge stay intact.
            var color=((SolidColorBrush)normal).Color;
            if(fade==null||fade.GradientStops[4].Color!=color){
                fade=new RadialGradientBrush{MappingMode=BrushMappingMode.Absolute,RadiusX=1,RadiusY=1,
                    Center=new Point(),GradientOrigin=new Point(),Transform=new MatrixTransform()};
                foreach(var stop in new[]{(0.0,0),(.70,0),(.81,45),(.94,220),(1.0,255)})
                    fade.GradientStops.Add(new GradientStop(Color.FromArgb((byte)stop.Item2,color.R,color.G,color.B),stop.Item1));
                Background=fade;
            }
            var stops=fade.GradientStops;
            stops[1].Offset=Blend(.52,.70);
            stops[2].Offset=Blend(.67,.81);
            stops[3].Offset=Blend(.88,.94);
            fade.Opacity=normal.Opacity;
            ((MatrixTransform)fade.Transform).Matrix=transform;
        }
    }
    void RefreshHeadCards(){
        foreach(var card in headCards)card.UpdateFade();
    }
    void SetCardTransparency(int percent){
        Paint("wallCard").Opacity=SystemParameters.HighContrast?1:(100-percent)/100.0;
        RefreshHeadCards();
    }
    void SetDragonStrength(int percent){
        bool toggled=(dragonStrength==0)!=(percent==0);
        dragonStrength=percent;
        // The slider only changes the wallpaper. Keep chart contrast constant.
        if(root.Background is DrawingBrush image)
            image.Opacity=(active.Night ? .52 : .40)*percent/100.0;
        if(toggled)RefreshHeadCards();
    }
    void PaintDragon(DragonImage art){
        root.Background=art.Brush(dragonFilter,out wallpaperTint);

        SetDragonStrength(dragonStrength);
        RefreshHeadCards();
    }
    static readonly Lazy<ControlTemplate> dragonTrack=new Lazy<ControlTemplate>(()=>
        (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"
        <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                         xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>
          <Grid Background='Transparent'>
            <Border Height='5' CornerRadius='2.5' Background='{TemplateBinding Background}'/>
            <Track x:Name='PART_Track'>
              <Track.DecreaseRepeatButton>
                <RepeatButton Command='Slider.DecreaseLarge' Focusable='False' Background='{TemplateBinding Foreground}'>
                  <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'>
                    <Border Height='5' CornerRadius='2.5' Background='{TemplateBinding Background}'/>
                  </ControlTemplate></RepeatButton.Template>
                </RepeatButton>
              </Track.DecreaseRepeatButton>
              <Track.Thumb>
                <Thumb Width='18' Background='{TemplateBinding Foreground}'>
                  <Thumb.Template><ControlTemplate TargetType='Thumb'>
                    <Grid Background='Transparent'><Ellipse Width='16' Height='16' Fill='{TemplateBinding Background}'/>
                    <Ellipse Width='6' Height='6' Fill='{DynamicResource DragonCore}'/></Grid>
                  </ControlTemplate></Thumb.Template>
                </Thumb>
              </Track.Thumb>
              <Track.IncreaseRepeatButton>
                <RepeatButton Command='Slider.IncreaseLarge' Focusable='False' Opacity='0'/>
              </Track.IncreaseRepeatButton>
            </Track>
          </Grid>
        </ControlTemplate>"));
    static Slider AppearanceSlider(string label){
        var slider=new System.Windows.Controls.Slider{Minimum=0,Maximum=100,SmallChange=1,LargeChange=10,
            Height=32,TickFrequency=1,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,
            Background=Paint("#EAF0F5"),Foreground=Paint(Teal),Template=dragonTrack.Value,Cursor=System.Windows.Input.Cursors.Hand};
        slider.Resources["DragonCore"]=Paint(Surface);
        // Allow dragging from anywhere on the rail, including past its ends.
        // Preserve the native thumb's grab offset, keyboard and automation.
        void MoveTo(double x){
            var track=slider.Template.FindName("PART_Track",slider) as System.Windows.Controls.Primitives.Track;
            if(track==null||track.ActualWidth<=track.Thumb.ActualWidth)return;
            var value=track.ValueFromPoint(slider.TranslatePoint(new Point(x,slider.ActualHeight/2),track));
            if(!double.IsNaN(value))slider.Value=Math.Round(Math.Max(0,Math.Min(100,value)));
        }
        slider.PreviewMouseLeftButtonDown+=(s,e)=>{
            var track=slider.Template.FindName("PART_Track",slider) as System.Windows.Controls.Primitives.Track;
            if(track==null||track.Thumb.IsMouseOver)return;
            slider.Focus();
            if(!slider.CaptureMouse())return;
            e.Handled=true;MoveTo(e.GetPosition(slider).X);
        };
        slider.PreviewMouseMove+=(s,e)=>{
            if(!slider.IsMouseCaptured)return;
            if(e.LeftButton==System.Windows.Input.MouseButtonState.Pressed)MoveTo(e.GetPosition(slider).X);
            else slider.ReleaseMouseCapture();
        };
        slider.PreviewMouseLeftButtonUp+=(s,e)=>{
            if(!slider.IsMouseCaptured)return;
            MoveTo(e.GetPosition(slider).X);
            slider.ReleaseMouseCapture();e.Handled=true;
        };
        System.Windows.Automation.AutomationProperties.SetName(slider,label);
        return slider;
    }
    async void ApplyWallpaper(int skin,int id){
        int request=++wallRequest;
        shownWall=id;
        wallpaperTint=null;
        if(id==0||SystemParameters.HighContrast){
            root.Background=Paint(Bg);
            RefreshHeadCards();

            return;
        }
        var full=Picture(skin,id);
        var small=Thumbnail(skin,id);
        if(full.Status==TaskStatus.RanToCompletion&&full.Result!=null){
            PaintDragon(full.Result);
            return;
        }
        if(small.Status==TaskStatus.RanToCompletion&&small.Result!=null)PaintDragon(small.Result);
        else {root.Background=Paint(Bg);RefreshHeadCards();}
        var art=await full.ConfigureAwait(false)??await small.ConfigureAwait(false);
        if(Dispatcher.HasShutdownStarted)return;
        _=Dispatcher.InvokeAsync(()=>{
            if(request!=wallRequest)return;
            if(art!=null)PaintDragon(art);
            else {root.Background=Paint(Bg);RefreshHeadCards();}
        });
    }
}
