using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

static class Loc {
    public static readonly string[] Codes={"en","ru","uk","pl","es","de","fr","pt","it","zh"};
    public static readonly string[] Names={"English","Русский","Українська","Polski","Español","Deutsch","Français","Português","Italiano","简体中文"};
    static readonly string[] Cultures={"en-US","ru-RU","uk-UA","pl-PL","es-ES","de-DE","fr-FR","pt-BR","it-IT","zh-CN"};
    static readonly Dictionary<string,string[]> labels=new Dictionary<string,string[]>();
    static string Saved=>Path.Combine(Profile.Root,"language.txt");
    public static int Index {get;private set;}
    public static string Code=>Codes[Index].ToUpperInvariant();
    static Loc(){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("languages.tsv"))
        using(var reader=new StreamReader(stream)){
            if(reader.ReadLine()!=string.Join("\t",Codes))throw new InvalidDataException("Language columns");
            string line;
            while((line=reader.ReadLine())!=null){
                var row=line.Split('\t');
                if(row.Length!=Codes.Length || row.Any(String.IsNullOrWhiteSpace))throw new InvalidDataException("Incomplete translation");
                labels.Add(row[0],row);
            }
        }
    }
    public static void Init(string language){
        if(language==null){
            language=CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            try{if(File.Exists(Saved))language=File.ReadAllText(Saved).Trim();}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        Apply(Math.Max(0,Array.IndexOf(Codes,language)));
    }
    public static void Apply(int index){
        Index=index;
        Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo(Cultures[index]);
        Thread.CurrentThread.CurrentUICulture=Thread.CurrentThread.CurrentCulture;
    }
    public static void Save(){Directory.CreateDirectory(Profile.Root);File.WriteAllText(Saved,Codes[Index]);}
    public static string Tr(string key)=>labels.TryGetValue(key,out var row)?row[Index]:key;
    public static string English(string text){
        foreach(var entry in labels)if(entry.Value[Index]==text)return entry.Key;
        return text;
    }
}
partial class MonitorWindow {
    readonly Button now;
    readonly TextBlock cadence=T("",12,Muted);
    void ChooseLanguage(){
        var win=new Window{Owner=this,Title=Loc.Tr("Language"),Icon=Icon,Background=Paint(Bg),ResizeMode=ResizeMode.NoResize,
            Width=408,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        Typography(win);
        int choice=Loc.Index;
        var options=Columns(2,Loc.Names.Select((name,i)=>{
            var b=Btn(name,()=>{choice=i;win.DialogResult=true;},i==Loc.Index);
            b.Margin=new Thickness(4);
            return b;
        }).ToArray());
        options.Margin=new Thickness(16);
        win.Content=options;
        if(win.ShowDialog()!=true||choice==Loc.Index)return;
        var error=Loc.English(connectError);
        var alert=Loc.English(message.Text);
        var oldInfo=info.Text;
        var online=Loc.Tr("●   Online");
        var oldUnit=Loc.Tr("ms");
        var oldStatus=Loc.English(defense.Status);
        Loc.Apply(choice);
        connectError=Loc.Tr(error);
        defense.Status=Loc.Tr(oldStatus);
        RefreshLabels();
        if(demo)info.Text=Loc.Tr("Demo data");
        else if(feed.Live&&!fresh&&oldInfo.StartsWith(online)&&oldInfo.EndsWith(oldUnit))
            info.Text=Loc.Tr("●   Online")+oldInfo.Substring(online.Length,oldInfo.Length-online.Length-oldUnit.Length)+Loc.Tr("ms");
        else info.Text=feed.Stopping?Loc.Tr("Closing SSH…"):feed.Live?Loc.Tr("Connecting…"):Loc.Tr("●   Offline");
        Note(Loc.Tr(alert));Menu();ShowPage(false);
        if(!demo)try{Loc.Save();}catch{Note(Loc.Tr("Your language preference could not be saved."));}
    }
    void RefreshLabels(){
        settings.ToolTip=Loc.Tr("Settings")+"   Ctrl+,";
        System.Windows.Automation.AutomationProperties.SetName(settings,Loc.Tr("Settings"));
        toggle.Content=(feed.Live||retry.IsEnabled)?Loc.Tr("Disconnect"):LoginLabel;
        now.Content=Loc.Tr("Current metrics");
        clear.Content=Loc.Tr("Clear history");
        backDay.Content=Loc.Tr("‹ Earlier");nextDay.Content=Loc.Tr("Later ›");
        cadence.Text=Loc.Tr("Read only   ·   10 s")+"   ";
        if(profile.Host==""&&!demo)server.Text=Loc.Tr("Linux and PostgreSQL monitoring");
    }
}
