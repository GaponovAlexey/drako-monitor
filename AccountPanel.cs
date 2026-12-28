using static Loc;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

partial class MonitorWindow {
    DrakoAccount account;
    DateTime accountChecked;
    // Ends as soon as the person starts to sign in, so two sign-ins never meet.
    readonly CancellationTokenSource accountAlone=new CancellationTokenSource();
    readonly CancellationTokenSource accountEnd=new CancellationTokenSource();
    Action accountEntered;
    // How the copy in the permanent place starts after this one has closed.
    static string moved;
    bool moveFailed;
    // Finishes sign-outs that the server has not confirmed, and comes in after another Drako program.
    void StartAccount(){
        if(demo||Profile.FirstRun)return;
        account=new DrakoAccount(System.IO.Path.Combine(Profile.Root,"account.dat"));
        Task.Run(async()=>{
            // The account file may be busy for a moment.
            while(!account.Load()){
                try{await Task.Delay(30000,accountEnd.Token);}catch(OperationCanceledException){return;}
            }
            void Tell()=>Dispatcher.BeginInvoke(new Action(()=>accountEntered?.Invoke()));
            account.OpenDoor();
            _ = account.Finish();
            _ = account.Keep(accountEnd.Token,Tell);
            if(await account.EnterByItself(accountAlone.Token))Tell();
        });
    }
    // Other Drako programs recognize Monitor only in its permanent place.
    static bool Move(){
        if(!Place.Settle(Place.Exe,Place.Home))return false;
        try{if(StartupEnabled())SetStartup(true,Place.Home);}
        catch(Exception ex)when(ex is UnauthorizedAccessException||ex is System.Security.SecurityException||ex is System.IO.IOException){}
        return true;
    }
    // Continues in the permanent place. person opens the account window there.
    async Task<bool> MoveHome(bool person){
        if(!await Task.Run(()=>Move()))return false;
        moved=((wanted?"--resume-monitor "+page:"")+(person?" --account":"")).Trim();
        QuitMonitor();
        return true;
    }
    // The first sign-in happens where the other Drako programs can recognize Monitor. A running test is not interrupted.
    bool MovesFirst=>account.Movable&&account.Current==null&&account.People.Length==0&&!BenchmarkActive;
    string AccountCaption(){
        var person=account?.Current;
        return (person==null?Tr("Account.signIn"):person.Name!=""?person.Name:person.Email)+"   ›";
    }
    static string AccountProblem(SignInAnswer answer){
        switch(answer){
            case SignInAnswer.Done:case SignInAnswer.Cancelled:return "";
            case SignInAnswer.Denied:return Tr("Account.denied");
            case SignInAnswer.BadEmail:return Tr("Account.badEmail");
            case SignInAnswer.WrongCode:return Tr("Account.wrongCode");
            case SignInAnswer.NotYet:return Tr("Account.notYet");
            case SignInAnswer.Refused:return Tr("Account.refused");
            case SignInAnswer.Ended:return Tr("Account.ended");
            case SignInAnswer.Offline:return Tr("Account.offline");
            case SignInAnswer.Another:return Tr("Account.another");
            case SignInAnswer.Limited:return Tr("Account.limited");
            case SignInAnswer.Unsaved:return Tr("Account.unsaved");
            case SignInAnswer.TimedOut:return Tr("Account.timedOut");
            case SignInAnswer.NoBrowser:return Tr("Account.noBrowser");
            default:return Tr("Account.failed");
        }
    }
    UIElement AccountPanel(Action changed,Action<string> browser=null){
        var panel=new StackPanel{Margin=new Thickness(4,0,4,6)};
        browser=browser??(url=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true})?.Dispose());
        CancellationTokenSource waiting=null;
        // step: "" the accounts, "mail" the way in, "code" the code from the email.
        string ask="",problem="",step="",mail="",code="",wait="";
        long target=0,expected=0;
        bool busy=false,gone=false;
        Control first=null;
        DrakoNeighbours around=null;
        StackPanel guests=null;
        // The server sends the next code a minute after the last one.
        var sent=new System.Diagnostics.Stopwatch();
        Button again=null;
        var clock=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        void Count(){
            int left=60-(int)sent.Elapsed.TotalSeconds;
            again.Content=left>0?string.Format(Tr("Account.resendIn"),left/60+":"+(left%60).ToString("00")):Tr("Account.resend");
            again.IsEnabled=left<=0&&!busy;
            if(left<=0)clock.Stop();
        }
        clock.Tick+=(s,e)=>Count();
        Button Act(string label,Action action,bool primary=false,bool selected=false){
            var b=Btn(label,action,selected,primary);
            b.IsEnabled=!busy;b.Margin=new Thickness(0,0,8,8);
            if(first==null)first=b;
            return b;
        }
        TextBox Field(string label,string value,int limit,Action<string> typed,Action enter){
            var f=Entry(new TextBox{Text=value,MaxLength=limit,CaretIndex=value.Length,IsEnabled=!busy,Margin=new Thickness(0,0,0,12)});
            f.TextChanged+=(s,e)=>typed(f.Text);
            f.KeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;enter();}};
            AutomationProperties.SetName(f,label);
            first=f;
            return f;
        }
        TextBlock Text(string text,double size=14,string ink=Muted){
            var t=WrapText(text,size,ink);t.Margin=new Thickness(0,0,0,12);return t;
        }
        async void Run(Func<bool> action,bool check=false){
            if(busy)return;
            busy=true;problem="";
            bool saved=await Task.Run(action);
            var answer=saved?SignInAnswer.Done:SignInAnswer.Unsaved;
            _ = Task.Run(()=>account.Finish());
            if(saved){
                ask="";if(account.Current!=null)Leave();changed();
                if(check){Draw();accountChecked=DateTime.UtcNow;answer=await account.Check();changed();}
            }
            busy=false;problem=AccountProblem(answer==SignInAnswer.Offline?SignInAnswer.Done:answer);
            if(!gone){Draw();Look();}
        }
        // Every request to sign in goes through here. A wait that depends on another window can be cancelled.
        async void Enter(Func<CancellationToken,Task<SignInAnswer>> action,string waitText="",Action done=null,bool guest=false){
            if(busy)return;
            accountAlone.Cancel();
            busy=true;problem="";wait=waitText;
            var mine=waiting=new CancellationTokenSource();
            Draw();
            var answer=await Task.Run(()=>action(mine.Token));
            waiting=null;mine.Dispose();busy=false;wait="";
            problem=AccountProblem(answer);
            if(answer==SignInAnswer.Done){
                if(done!=null)done();
                else{accountChecked=DateTime.UtcNow;Leave();}
            }
            _ = Task.Run(()=>account.Finish());
            changed();
            // A program that has refused once may have closed the conversation. The next attempt needs a new one.
            if(guest&&answer!=SignInAnswer.Done){around?.Dispose();around=null;}
            if(!gone){Draw();if(guest)Look();}
        }
        void SendCode()=>Enter(stop=>account.SendCode(mail),"",()=>{step="code";code="";sent.Restart();});
        void EnterCode()=>Enter(stop=>account.EnterCode(expected,mail,code));
        void Leave(){step=mail=code="";expected=0;around?.Dispose();around=null;}
        void Look(){
            if(around!=null||gone||account.Current!=null&&step=="")return;
            DrakoNeighbours mine=null;
            mine=account.LookAround(()=>Dispatcher.BeginInvoke(new Action(()=>{if(!gone&&mine!=null&&around==mine)ShowGuests();})));
            around=mine;
            ShowGuests();
        }
        // Filled apart from the rest, so that an answer does not disturb typing.
        void ShowGuests(){
            if(guests==null)return;
            guests.Children.Clear();
            var here=around;
            if(here==null)return;
            var own=account.People;
            foreach(var g in here.Guests.Where(g=>expected>0?g.Id==expected:!own.Any(p=>p.Id==g.Id&&p.Token!=""))){
                var use=Btn(Tr("Account.signIn"),()=>Enter(stop=>account.EnterFrom(here,g.Id,stop),string.Format(Tr("Account.asking"),g.Title),guest:true),true);
                use.IsEnabled=!busy;use.Margin=new Thickness(0,0,8,8);
                AutomationProperties.SetName(use,use.Content+" · "+g.Email+" · "+g.Title);
                var who=Stack(WrapText(g.Name!=""?g.Name:g.Email,15,Ink,true));
                if(g.Name!="")who.Children.Add(WrapText(g.Email,13));
                who.Children.Add(WrapText(string.Format(Tr("Account.from"),g.Title),13,Teal));
                var row=Folding(430,who,use);row.Margin=new Thickness(0,4,0,12);
                guests.Children.Add(row);
            }
            foreach(var title in here.Old)guests.Children.Add(Text(string.Format(Tr("Account.update"),title),14,Amber));
            if(here.Unchecked)guests.Children.Add(Text(Tr("Account.unchecked")));
        }
        async void Settle(){
            if(busy)return;
            busy=true;problem="";Draw();
            bool done=await MoveHome(true);
            busy=false;
            if(done)return;
            problem=Tr("Account.moveFailed");
            if(!gone)Draw();
        }
        void Open(long id,string email){step="mail";expected=id;mail=email;code=problem="";Draw();Look();}
        void Form(bool back){
            if(step!="code"){
                var label=Tr("Account.email");
                panel.Children.Add(Text(label,14,Ink));
                panel.Children.Add(Field(label,mail,320,v=>mail=v,SendCode));
                var line=new WrapPanel{Children={Act(Tr("Account.send"),SendCode,true)}};
                var google=Act(Tr("Account.google"),()=>Enter(stop=>account.EnterGoogle(expected,browser,stop),Tr("Account.wait")),false,true);
                line.Children.Add(google);
                if(back)line.Children.Add(Act(Tr("Cancel"),()=>{Leave();problem="";Draw();}));
                panel.Children.Add(line);
                if(!account.GoogleReady){google.IsEnabled=false;panel.Children.Add(Text(Tr("Account.googleOff"),13));}
            }else{
                panel.Children.Add(Text(string.Format(Tr("Account.sent"),mail.Trim()),15,Ink));
                var label=Tr("Account.code");
                panel.Children.Add(Text(label,14,Ink));
                panel.Children.Add(Field(label,code,16,v=>code=v,EnterCode));
                again=Act(Tr("Account.resend"),SendCode);
                panel.Children.Add(new WrapPanel{Children={Act(Tr("Account.signIn"),EnterCode,true),again,
                    Act(Tr("Account.otherEmail"),()=>{step="mail";problem="";Draw();})}});
                panel.Children.Add(Text(Tr("Account.noLetter"),13));
                clock.Start();Count();
            }
        }
        UIElement Card(DrakoAccount.Person p,UIElement right,bool active=false){
            var who=Stack(WrapText(p.Name!=""?p.Name:p.Email,15,active?Teal:Ink,true));
            if(p.Name!="")who.Children.Add(WrapText(p.Email,13));
            if(p.Token=="")who.Children.Add(WrapText(Tr("Account.again"),13,Amber));
            var row=Folding(430,who,right);row.Margin=new Thickness(0,4,0,12);return row;
        }
        void Draw(){
            panel.Children.Clear();clock.Stop();first=null;guests=null;
            var people=account.People;
            var me=account.Current;
            if(wait!=""){
                panel.Children.Add(Text(wait,15,Ink));
                var stop=Btn(Tr("Cancel"),()=>waiting?.Cancel(),true);
                stop.HorizontalAlignment=HorizontalAlignment.Left;first=stop;panel.Children.Add(stop);
            }else if(ask!=""){
                bool all=ask=="all";
                var chosen=people.FirstOrDefault(p=>p.Id==target);
                panel.Children.Add(Text(Tr(all?"Account.askAll":"Account.askRemove"),17,Ink));
                panel.Children.Add(Text(all?Tr("Account.allText"):(chosen?.Email??"")+"\n"+Tr("Account.removeText")));
                var keep=Act(Tr("Cancel"),()=>{ask="";problem="";Draw();},false,true);
                var sure=Act(Tr(all?"Account.everywhere":"Account.remove"),()=>Run(all?(Func<bool>)account.SignOutEverywhere:()=>account.Remove(target)));
                sure.Foreground=Paint(Red);
                panel.Children.Add(new WrapPanel{Children={keep,sure}});
            }else{
                var others=people.Where(p=>p.Id!=me?.Id).ToArray();
                bool form=step!=""||people.Length==0;
                if(form)others=new DrakoAccount.Person[0];
                if(me!=null&&!form)panel.Children.Add(Card(me,T("●  "+Tr("Account.active"),13,Teal,true),true));
                if(me==null&&step!="code")panel.Children.Add(Text(Tr("Account.none"),15,Ink));
                if(form&&step!="code")panel.Children.Add(Text(Tr("Account.how")));
                if(step!="code"&&(form||me==null)){panel.Children.Add(guests=new StackPanel());ShowGuests();}
                if(step!="code"&&account.Movable){
                    panel.Children.Add(Text(Tr("Account.move")));
                    var move=Act(Tr("Account.moveButton"),Settle);
                    move.HorizontalAlignment=HorizontalAlignment.Left;first=null;panel.Children.Add(move);
                }
                if(form)Form(people.Length>0);
                if(others.Length>0)panel.Children.Add(Text(Tr("Account.saved"),14,Ink));
                foreach(var p in others){
                    var use=Act(Tr(p.Token==""||me==null?"Account.signIn":"Switch"),()=>{if(p.Token=="")Open(p.Id,p.Email);else Run(()=>account.Switch(p.Id),true);},false,true);
                    var drop=Act(Tr("Account.remove"),()=>{ask="remove";target=p.Id;problem="";Draw();});
                    AutomationProperties.SetName(use,use.Content+" · "+p.Email);AutomationProperties.SetName(drop,drop.Content+" · "+p.Email);
                    panel.Children.Add(Card(p,Line(use,drop)));
                }
                if(!form){
                    var actions=new WrapPanel{Margin=new Thickness(0,6,0,0)};
                    actions.Children.Add(Act(Tr("Account.add"),()=>Open(0,"")));
                    if(me!=null){
                        actions.Children.Add(Act(Tr("Account.signOut"),()=>Run(account.SignOut)));
                        actions.Children.Add(Act(Tr("Account.remove"),()=>{ask="remove";target=me.Id;problem="";Draw();}));
                    }
                    if(people.Any(p=>p.Token!=""))actions.Children.Add(Act(Tr("Account.everywhere"),()=>{ask="all";problem="";Draw();}));
                    panel.Children.Add(actions);
                }
            }
            if(problem!=""){
                var note=Text(problem,14,Red);note.Margin=new Thickness(0,8,0,4);
                AutomationProperties.SetLiveSetting(note,AutomationLiveSetting.Assertive);
                panel.Children.Add(note);
            }
            if(panel.IsLoaded)first?.Focus();
        }
        panel.Loaded+=async(s,e)=>{
            gone=false;
            if(busy)return;
            busy=true;
            bool read=await Task.Run(()=>account.Load());
            var answer=read?SignInAnswer.Done:SignInAnswer.Unsaved;
            busy=false;problem=moveFailed?Tr("Account.moveFailed"):AccountProblem(answer);moveFailed=false;Draw();changed();
            _ = Task.Run(()=>account.Finish());
            if(read)Look();
            if(!read||account.Current==null||DateTime.UtcNow-accountChecked<TimeSpan.FromMinutes(10))return;
            accountChecked=DateTime.UtcNow;
            answer=await account.Check();
            changed();
            if(gone||busy||ask!=""||step!=""||answer!=SignInAnswer.Ended)return;
            problem=AccountProblem(answer);Draw();
        };
        accountEntered=()=>{changed();if(gone||busy)return;Leave();Draw();};
        // Closing the panel abandons a sign-in that waits for the browser or for another program.
        panel.Unloaded+=(s,e)=>{gone=true;clock.Stop();waiting?.Cancel();around?.Dispose();around=null;};
        return panel;
    }
}
