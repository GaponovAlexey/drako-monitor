using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Markup;
using static Loc;

partial class MonitorWindow {
    // Background, text, timestamp, success, details, warning, error.
    static readonly string[][] consoleSchemes={
        new[]{"Mint F4FBF9 193D38 526D68 00755B 2858B2 905000 AF254B","Porcelain F9FAFF 263046 556581 14627C 6243B1 985100 BA2A38","Citrus FFFBEF 393324 756442 387012 126398 994909 B32943"},
        new[]{"Glacier ECF7FF 10314A 42607A 006B81 3948BE 914F00 AF234C","Lagoon E6FBFB 163E49 426769 00664F 3656BD 894900 AC2648","Cirrus F3F5FF 21315A 535F80 155F96 6836AD 994B00 B11A43"},
        new[]{"Mocha F7EDDC 402D20 72573D 456320 81408B 8D4900 A92730","Dune FFF4DE 483825 735D40 166646 275D8C 884900 AA262E","Cedar F2E8DE 3F2B23 6D5548 476013 7F3C68 8F3F09 A61E34"},
        new[]{"Petal FFF3F8 492638 78516B 00705F 9A3061 924602 B32038","Lilac F8F2FF 392450 715480 216580 6E39B2 905100 AB1855","Peach FFF1EB 4B2B31 79534E 306735 953072 904204 B11939"},
        new[]{"Aurora 090D14 E2EAF5 97A9C1 5DE4BB 8BBFFF FFBA68 FF7D90","Nebula 141122 EFE8FF AFA2D1 86ECD4 C9A2FF FFD478 FF819F","Ember 171311 FBEDE3 BEACA0 B1E780 FFA876 FFDA70 FF7979"},
        new[]{"Abyss 041C2C EAFBFF 97B8CC 52E3F6 9FABFF FFD27C FF8995","Reef 06242D DCF8F5 99C1CC 65F4B4 78C4FF FFBE79 FF8EAE","Tide 091832 E2EEFF 9AAFD0 86CAFF C5AEFF FFD383 FF91A9"},
        new[]{"Fern 031D13 E6FAEF 98BCAB 65E2A5 91C6FF FFCC78 FF8787","Moss 141F10 EDF6DB B2C49B C5E87C 6FE5CD FFBD6A FF8F94","Jade 052321 E4FFF8 98C7BC 6BF6C2 9ABFFF FFD076 FF91A1"},
        new[]{"Coral 28131F FFF1ED D7ADC3 83E2C5 FFA97E FFDC82 FF879C","Plum 26132D F8E6F9 C7A3C8 EBA4FF 98D4FF FFC773 FF8D96","Solstice 291817 FFEADD D6ADA0 FFC08E 97DEED F8E56B FF8990"}
    };
    readonly int[] schemeIds=new int[8];
    int consoleSize=15;
    static string ConsoleFile=>Path.Combine(Profile.Root,"terminal.txt");
    void LoadConsole(){
        try{
            var a=File.ReadAllText(ConsoleFile).Split(',');
            if(a.Length!=schemeIds.Length+1)return;
            if(int.TryParse(a[0],out int v)&&v>=10&&v<=32)consoleSize=v;
            for(int i=0;i<schemeIds.Length;i++)
                if(int.TryParse(a[i+1],out int j)&&j>=0&&j<3)schemeIds[i]=j;
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    void SaveConsole(){
        if(demo)return;
        try{
            Directory.CreateDirectory(Profile.Root);
            var tmp=ConsoleFile+".new";
            File.WriteAllText(tmp,consoleSize+","+string.Join(",",schemeIds));
            if(File.Exists(ConsoleFile))File.Replace(tmp,ConsoleFile,null);else File.Move(tmp,ConsoleFile);
        }catch(IOException){schemeButton.ToolTip=Tr("Ops.saveFail");}catch(UnauthorizedAccessException){schemeButton.ToolTip=Tr("Ops.saveFail");}
    }
    Button schemeButton;
    Popup schemePopup;
    TextBox consoleInput;
    int ThemeIndex=>Array.IndexOf(skins,active);
    RichTextBox CurrentBox=>logName!=""?logView:shellView;
    static Brush Swatch(string hex){
        var b=new SolidColorBrush(Tone("#"+hex));b.Freeze();return b;
    }
    StackPanel Sample(int index,bool menu){
        var colors=consoleSchemes[ThemeIndex][index].Split(' ');
        var p=Line();
        foreach(int j in new[]{4,5,6})
            p.Children.Add(new Border{Width=9,Height=9,CornerRadius=new CornerRadius(5),Background=Swatch(colors[j]),Margin=new Thickness(0,0,4,0)});
        p.Children.Add(T(" "+colors[0]+(menu?(index==schemeIds[ThemeIndex]?"   ✓":""):"   ▾"),12,Ink,true));
        return p;
    }
    void UpdateConsole(){
        if(schemeButton==null)return;
        schemePopup.IsOpen=false;
        schemeButton.Content=Sample(schemeIds[ThemeIndex],false);
        var view=CurrentBox;
        if(view==null)return;
        var colors=consoleSchemes[ThemeIndex][schemeIds[ThemeIndex]].Split(' ');
        view.Background=Swatch(colors[1]);view.Foreground=Swatch(colors[2]);
        for(int i=3;i<=7;i++)view.Resources["terminal"+i]=Swatch(colors[i]);
        view.SelectionBrush=Swatch(colors[5]);view.SelectionOpacity=.32;
    }
    Button SchemePicker(){
        var pop=schemePopup=new Popup{Placement=PlacementMode.Bottom,StaysOpen=false,AllowsTransparency=true,VerticalOffset=5};
        var button=schemeButton=Btn("",()=>{
            if(pop.IsOpen){pop.IsOpen=false;return;}
            var list=Stack();
            foreach(int i in new[]{0,1,2}){
                var choice=Btn(consoleSchemes[ThemeIndex][i].Split(' ')[0],()=>{schemeIds[ThemeIndex]=i;UpdateConsole();SaveConsole();},i==schemeIds[ThemeIndex],stretch:true);
                System.Windows.Automation.AutomationProperties.SetName(choice,(string)choice.Content);
                choice.Content=Sample(i,true);choice.Margin=new Thickness(2);choice.Width=182;
                list.Children.Add(choice);
            }
            pop.Child=new Border{Background=Paint(Surface),Padding=new Thickness(6),CornerRadius=new CornerRadius(10),Child=list};
            list.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){pop.IsOpen=false;e.Handled=true;schemeButton.Focus();}};
            pop.IsOpen=true;
            ((Button)list.Children[schemeIds[ThemeIndex]]).Focus();
        });
        button.ToolTip=Tr("Ops.scheme");button.Content=Sample(schemeIds[ThemeIndex],false);
        System.Windows.Automation.AutomationProperties.SetName(button,Tr("Ops.scheme"));
        pop.PlacementTarget=button;button.Unloaded+=(s,e)=>pop.IsOpen=false;
        return button;
    }
    void ZoomConsole(int delta){
        int size=delta==0?15:Math.Max(10,Math.Min(32,consoleSize+delta));
        if(consoleSize==size)return;
        consoleSize=size;
        var box=CurrentBox;
        bool bottom=box.VerticalOffset+box.ViewportHeight>=box.ExtentHeight-3;
        box.FontSize=size;
        if(consoleInput!=null)consoleInput.FontSize=size;
        if(bottom)box.ScrollToEnd();
        SaveConsole();
    }
    bool ConsoleKey(KeyEventArgs e){
        if(!(CurrentBox?.IsVisible??false)||settingsStage!=null||!IsEnabled||
            (Keyboard.Modifiers&~ModifierKeys.Shift)!=ModifierKeys.Control)return false;
        switch(e.Key){
            case Key.Add:case Key.OemPlus:ZoomConsole(1);break;
            case Key.Subtract:case Key.OemMinus:ZoomConsole(-1);break;
            case Key.D0:case Key.NumPad0:ZoomConsole(0);break;
            default:return false;
        }
        return true;
    }
    // Fixed local template only. No server text is parsed as markup.
    static readonly Lazy<Style> slimBar=new Lazy<Style>(()=>(Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
  <Setter Property='Width' Value='14'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='ScrollBar'>
        <Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='Vertical'>
          <Track.DecreaseRepeatButton><RepeatButton Opacity='0' Command='ScrollBar.PageUpCommand' Focusable='False'/></Track.DecreaseRepeatButton>
          <Track.Thumb>
            <Thumb MinHeight='26' Cursor='Hand'>
              <Thumb.Template>
                <ControlTemplate TargetType='Thumb'>
                  <Grid Background='Transparent'>
                    <Border x:Name='grip' Margin='4,1' CornerRadius='4' Background='{DynamicResource terminal3}' Opacity='.55'/>
                  </Grid>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'>
                      <Setter TargetName='grip' Property='Opacity' Value='1'/>
                      <Setter TargetName='grip' Property='Margin' Value='3,1'/>
                      <Setter TargetName='grip' Property='Background' Value='{DynamicResource terminal4}'/>
                    </Trigger>
                    <Trigger Property='IsDragging' Value='True'>
                      <Setter TargetName='grip' Property='Opacity' Value='1'/>
                      <Setter TargetName='grip' Property='Background' Value='{DynamicResource terminal4}'/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Thumb.Template>
            </Thumb>
          </Track.Thumb>
          <Track.IncreaseRepeatButton><RepeatButton Opacity='0' Command='ScrollBar.PageDownCommand' Focusable='False'/></Track.IncreaseRepeatButton>
        </Track>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>"));
    RichTextBox ConsoleBox(string text,double height,Func<string,bool> include=null){
        var box=new RichTextBox{IsReadOnly=true,IsUndoEnabled=false,IsDocumentEnabled=false,
            FontFamily=new FontFamily("Cascadia Mono, Consolas"),FontSize=consoleSize,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            BorderThickness=new Thickness(0),Height=height,Padding=new Thickness(0),Margin=new Thickness(0,7,0,0),
            Document=new FlowDocument(new Paragraph{Margin=new Thickness(0)}){PagePadding=new Thickness(10,8,8,8)}};
        if(!SystemParameters.HighContrast)box.Resources[typeof(ScrollBar)]=slimBar.Value;
        box.PreviewMouseWheel+=ConsoleWheel;
        WriteConsole(box,text,true,include);
        box.Loaded+=(s,e)=>box.ScrollToEnd();
        return box;
    }
    void ConsoleWheel(object sender,MouseWheelEventArgs e){
        if(Keyboard.Modifiers!=ModifierKeys.Control||e.Delta==0)return;
        e.Handled=true;ZoomConsole(Math.Sign(e.Delta));
    }
    // Keep incomplete escape sequences and the last partial line until the next chunk.
    static readonly Regex escapes=new Regex(@"\x1b(?:\[[0-?]*[ -/]*(?:[@-~]|\z)|\][^\a\x1b]*(?:\a|\x1b\\|\z)|.|\z)|[\x00-\x08\x0b-\x1f\x7f]");
    static readonly Regex highlights=new Regex(@"(?<stamp>\b(?:\d{4}-\d\d-\d\d[T ])?\d\d:\d\d:\d\d(?:[.,]\d+)?Z?)|(?<bad>\b(?:error|err|fatal|panic|failed|denied|exception|ошибка)\b)|(?<warn>\b(?:warn(?:ing)?|timeout|предупреждение)\b)|(?<ok>\b(?:info|success|ok|running|started)\b)|(?<detail>^\$ .*|\b(?:trace|debug)\b|\b[a-z_][a-z_0-9.]{0,48}(?==))",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Multiline);
    static void WriteConsole(RichTextBox box,string text,bool reset,Func<string,bool> include=null){
        var p=(Paragraph)box.Document.Blocks.FirstBlock;
        box.BeginChange();
        try{
            if(reset)p.Inlines.Clear();
            else{
                text=(box.Tag as string??"")+text;
                while(p.Inlines.LastInline?.Tag!=null)p.Inlines.Remove(p.Inlines.LastInline);
            }
            int cut=text.LastIndexOf('\n')+1;
            if(include==null&&text.Length-cut>8192){
                cut=text.Length-256;
                if(char.IsLowSurrogate(text[cut]))cut--;
            }
            box.Tag=text.Substring(cut);
            void PaintPart(string raw,bool partial){
                string clean=escapes.Replace(raw,"");
                if(include!=null){
                    if(partial){
                        if(!include(clean))return;
                    }else{
                        var selected=new StringBuilder();
                        foreach(var line in clean.Split('\n'))
                            if(include(line))selected.Append(line).Append('\n');
                        clean=selected.ToString();
                    }
                }
                void Add(string value,int color){
                    if(value.Length==0)return;
                    var run=new Run(value);
                    if(partial)run.Tag=true;
                    if(color!=0)run.SetResourceReference(TextElement.ForegroundProperty,"terminal"+color);
                    p.Inlines.Add(run);
                }
                int pos=0;
                foreach(Match m in highlights.Matches(clean)){
                    Add(clean.Substring(pos,m.Index-pos),0);
                    Add(m.Value,m.Groups["stamp"].Success?3:m.Groups["bad"].Success?7:m.Groups["warn"].Success?6:m.Groups["ok"].Success?4:5);
                    pos=m.Index+m.Length;
                }
                Add(clean.Substring(pos),0);
            }
            PaintPart(text.Substring(0,cut),false);
            PaintPart((string)box.Tag,true);
        }finally{box.EndChange();}
    }
    static bool AppendOutput(StringBuilder buffer,RichTextBox view,string text,Func<string,bool> include=null){
        text=text.Replace("\r\n","\n").Replace('\r','\n');
        buffer.Append(text);
        bool trim=buffer.Length>128000;
        if(trim){
            int start=buffer.Length-96000;
            while(start<buffer.Length-92000&&buffer[start]!='\n')start++;
            buffer.Remove(0,buffer[start]=='\n'?start+1:buffer.Length-96000);
        }
        if(view==null||!view.IsVisible)return trim;
        bool atEnd=view.VerticalOffset+view.ViewportHeight>=view.ExtentHeight-3;
        WriteConsole(view,trim?buffer.ToString():text,trim,include);
        if(atEnd)view.ScrollToEnd();
        return trim;
    }
}
