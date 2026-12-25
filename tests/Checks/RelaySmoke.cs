using RelayDeck;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Optional desktop check. Only the test executable is used as the CLI, with temporary test profiles.
internal static class RelaySmoke
{
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll")] static extern nint GetConsoleWindow();
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList([Out] uint[] ids,uint size);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window,int command);
    static Identity Login(string name)=>new(name+"@example.org","max","test");
    internal static IEnumerable<T> Find<T>(DependencyObject parent) where T:DependencyObject
    {
        if(parent is T t)yield return t;
        foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            foreach(var item in Find<T>(child))yield return item;
    }
    public static int Run(string mode)
    {
        if(mode is not ("desktop" or "desktop-switch" or "desktop-keep" or "desktop-preflight" or "desktop-manage" or "switch" or "reset" or "cancel" or "disabled" or "throttle" or "empty" or "settings" or "help" or "rename" or "independent" or "external" or "grants" or "reset-batch" or "guides" or "guides-reading" or "guides-daily"))return 2;
        var root=Path.GetFullPath("artifacts/Checks/relay "+mode+" "+Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        var opts=new Preferences {AutoSwitch=mode!="disabled",PreferSoonestReset=mode=="reset",Folder=root,Executable=Environment.ProcessPath!,Interval=0};
        opts.TerminalMode=!mode.StartsWith("desktop") && mode is not ("help" or "grants");
        if(mode=="independent")opts.Share=false;
        bool expectSwitch=mode is "switch" or "reset";
        foreach(var name in new[]{"A","B","C"})
        {
            var profile=new Profile(name,Directory.CreateDirectory(Path.Combine(root,name)).FullName);
            opts.Profiles.Add(profile);
            opts.SwitchAccounts.Add(RelayPolicy.Key(profile,Login(name)));
        }
        string report=Path.Combine(root,"result.log");
        Console.WriteLine(report);
        Console.Out.Flush();
        FreeConsole(); // Match the WinExe dashboard so its test child owns an independent console.
        Environment.SetEnvironmentVariable("RELAYDECK_SMOKE_ROOT",root);
        Environment.SetEnvironmentVariable("RELAYDECK_SMOKE_MODE",mode);
        var app=new Application();
        if(mode=="reset-batch")return ResetWebChecks.Batch(app,opts,root,report);
        if(mode is "guides" or "guides-reading" or "guides-daily")return GuideChecks.Window(app,opts,root,report,mode=="guides-reading",mode=="guides-daily");
        if(mode is "settings" or "rename" or "help" or "grants")return SettingsTest(app,opts,report,mode);
        if(mode.StartsWith("desktop"))return DesktopTest(app,opts,root,report,mode);
        var window=new MainWindow(opts,false,root){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        window.Loaded+=async (_,_)=>{
            string last="";
            bool opened=false,cancelled=false,closing=false;
            var rows=window.Rows.Children.Cast<AccountRow>().ToArray();
            var marker=Path.Combine(root,"B","sessions",Environment.ProcessId+".json");
            bool Highlighted(string name="")=>window.RunningLabel.Text==(name=="" ? "" : "● 실행 중   "+name)
                && rows.All(r=>r.RunningInMode==(r.Profile.Label==name));
            try
            {
                for(int i=0;i<300;i++)
                {
                    await Task.Delay(100);
                    if(File.Exists(Path.Combine(root,"mock-error")))
                        throw new Exception(File.ReadAllText(Path.Combine(root,"mock-error")));
                    string text=window.RelayText.Text;
                    if(text!=last){File.AppendAllText(report,text+"\n");last=text;}
                    if(!opened && rows.All(r=>r.Who!=null && !r.Busy))
                    {
                        if(!Highlighted())throw new Exception("background query shown as running");
                        opened=true;
                        if(mode=="external")
                        {
                            using var self=Process.GetCurrentProcess();
                            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                            File.WriteAllText(marker,JsonSerializer.Serialize(new {pid=self.Id,procStart=self.StartTime.ToFileTimeUtc().ToString(),
                                kind="interactive",entrypoint="claude-desktop"}));
                        }
                        else rows[0].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    if(mode is "independent" or "external")
                    {
                        if(!closing && mode=="external" && i>=24)
                        {
                            if(!Highlighted() || !rows[1].Run.IsEnabled || rows[1].OwnsSession)
                                throw new Exception("a session marker without a Desktop owner was highlighted");
                            using var self=Process.GetCurrentProcess();
                            File.WriteAllText(marker,JsonSerializer.Serialize(new {pid=self.Id,procStart=self.StartTime.ToFileTimeUtc().ToString(),
                                kind="interactive",entrypoint="cli"}));
                            for(int n=0;n<65 && !Highlighted("B");n++)await Task.Delay(100);
                            if(!Highlighted("B") || rows[1].OwnsSession)throw new Exception("external terminal not detected");
                            window.DesktopMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if(!Highlighted())throw new Exception("external terminal appeared as Desktop");
                            window.TerminalMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if(!Highlighted("B"))throw new Exception("external terminal missing on return");
                            File.Delete(marker);
                            closing=true;
                        }
                        if(!closing && mode=="independent" && File.Exists(Path.Combine(root,"ready")))
                        {
                            if(!Highlighted("A") || !rows[0].Run.IsEnabled || rows[0].OwnsSession ||
                                Preferences.Load(root).Independent.Single().Running()!=true)
                                throw new Exception("independent session not tracked");
                            File.WriteAllText(Path.Combine(root,"finished"),"");
                            closing=true;
                        }
                        if(closing && Highlighted() && opts.Independent.Count==0)
                        {
                            if(opts.Conversations.Count!=0 || opts.Independent.Count!=0 ||
                                (mode=="independent" && Preferences.Load(root).Independent.Count!=0))
                                throw new Exception("stale process or unexpected shared session");
                            if(mode=="independent")await ResumeAccount(app,window,opts,rows[1]);
                            File.AppendAllText(report,"No false Desktop indicator, terminal tracking cleared\nPASS\n");
                            app.Shutdown(0);return;
                        }
                        continue;
                    }
                    if(mode=="cancel" && !cancelled && text.Contains("초 후"))
                    {
                        cancelled=true;
                        window.CancelRelay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    bool target=File.Exists(Path.Combine(root,"resumed"));
                    bool requested=File.Exists(Path.Combine(root,"exit-request"));
                    if(expectSwitch && target && requested)
                    {
                        var expected=opts.Profiles[mode=="reset" ? 2 : 1];
                        if(opts.Current()?.RunningProfile!=expected.Directory)throw new Exception("wrong target");
                        int index=opts.Profiles.IndexOf(expected);
                        if(!Highlighted(expected.Label) || !rows[index].OwnsSession || rows[0].OwnsSession)
                            throw new Exception("terminal switch affected the Desktop indicator or lost its owner");
                        File.AppendAllText(report,"PASS\n");
                        app.Shutdown(0);return;
                    }
                    if(!expectSwitch && (target || requested))throw new Exception("unexpected switch");
                    if(!expectSwitch && File.Exists(Path.Combine(root,"ready")) &&
                        (mode=="disabled" && window.RelayPanel.Visibility==Visibility.Collapsed ||
                         mode=="cancel" && text.Contains("취소했습니다") ||
                         mode=="empty" && text.Contains("전환할 계정이 없습니다") ||
                         mode=="throttle" && text.Contains("소진이 확인되지")))
                    {
                        await Task.Delay(600);
                        if(window.CancelRelay.Visibility==Visibility.Visible || opts.Current()?.Running()!=true ||
                            !Highlighted("A") || !rows[0].OwnsSession)
                            throw new Exception("source not intact");
                        if(mode=="disabled")
                        {
                            var session=opts.Current();
                            window.DesktopMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if(!Highlighted() || opts.Current()!=session || session?.Running()!=true || rows.Any(r=>r.OwnsSession || r.Resume || !r.Run.IsEnabled))
                                throw new Exception("terminal selection locked Desktop or lost its process after switching modes");
                            window.TerminalMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if(!Highlighted("A") || !rows[0].OwnsSession || rows[0].Run.IsEnabled || opts.Current()!=session || !session.Running())
                                throw new Exception("returning to Terminal did not restore the active session");
                        }
                        File.WriteAllText(Path.Combine(root,"finished"),"");
                        File.AppendAllText(report,"PASS\n");
                        app.Shutdown(0);return;
                    }
                }
                throw new TimeoutException();
            }
            catch(Exception e) {File.AppendAllText(report,e.ToString());app.Shutdown(1);}
        };
        return app.Run(window);
    }

    static async Task ResumeAccount(Application app,MainWindow window,Preferences opts,AccountRow row)
    {
        var root=opts.Folder;
        var project=System.Text.RegularExpressions.Regex.Replace(root,"[^a-zA-Z0-9]","-");
        string History(Profile profile,Guid id)
        {
            var dir=Directory.CreateDirectory(Path.Combine(profile.Directory,"projects",project));
            var path=Path.Combine(dir.FullName,id+".jsonl");
            File.WriteAllText(path,"{\"type\":\"user\"}");
            return path;
        }
        var id=Guid.NewGuid();
        string selected=History(row.Profile,id);
        History(opts.Profiles[0],Guid.NewGuid());
        var shared=new Conversation{Folder=root,Origin=row.Profile.Directory};
        shared.FileName=History(row.Profile,shared.Id);
        opts.Conversations.Add(shared);
        opts.Selected[root]=shared.Id;
        row.MergeSessions.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
        if(!row.Resume || opts.Current()!=shared)throw new Exception("lost shared selection");
        row.AccountSessions.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
        if(row.Resume || opts.Current()!=null || window.SessionList.Items.Count!=0 || window.RelayPanel.IsVisible)
            throw new Exception("shared selection in account mode");
        bool scoped=false;
        _=window.Dispatcher.BeginInvoke(new Action(()=>{
            var dialog=app.Windows.OfType<Dialog>().Single();
            dialog.Opacity=0;
            var list=Find<ListBox>(dialog).Single();
            list.SelectedItem=list.Items.Cast<ListBoxItem>().SingleOrDefault(item=>item.ToolTip as string==selected);
            scoped=list.Items.Count==2 && list.SelectedItem!=null;
            if(!scoped){dialog.DialogResult=false;return;}
            Find<Button>(dialog).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }),System.Windows.Threading.DispatcherPriority.Loaded);
        var resume=window.AccountMenu(row).Items.OfType<MenuItem>().Single(m=>m.Header?.ToString()=="이 계정 세션 이어가기…");
        resume.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var resumed=Path.Combine(root,"local-resume");
        try
        {
            for(int n=0;n<80 && (!File.Exists(resumed) || !row.RunningInMode);n++)await Task.Delay(100);
            var saved=Preferences.Load(root);
            if(!scoped || !row.RunningInMode || !File.Exists(resumed) || File.ReadAllText(resumed)!=selected ||
                saved.MergeTerminal(row.Profile) || saved.Selected[root]!=shared.Id || saved.Independent.Single().ResumedId!=id)
                throw new Exception("account-only resume did not preserve isolation and the shared selection");
        }
        finally {File.WriteAllText(Path.Combine(root,"finish-local"),"");}
    }

    static async Task ManageTest(Application app,MainWindow window,DesktopProfile[] targets,string root)
    {
        string id="local_"+Guid.NewGuid();
        string CardAt(int index)=>Path.Combine(targets[index].Cards,id+".json");
        var transcript=Guid.NewGuid();
        string Card(string permission,string title)=>JsonSerializer.Serialize(new {sessionId=id,
            cliSessionId=transcript,cwd=root,createdAt=1,permissionMode=permission,title});
        File.WriteAllText(CardAt(0),Card("auto","현재 세션"));
        var batch=DateTime.UtcNow.AddDays(-1).ToString("yyyyMMdd-HHmmss")+"-1234abcd";
        var dir=Directory.CreateDirectory(Path.Combine(root,"DesktopBackups",batch,targets[0].Account.ToString("N")));
        File.WriteAllText(Path.Combine(dir.FullName,id+".json"),Card("default","이전 세션"));
        var original=File.ReadAllText(CardAt(0));
        if(!File.Exists(Path.Combine(root,"usage.json")) || !window.Rows.Children.Cast<AccountRow>().Single(r=>r.Recommended).Profile.Label.Equals("B"))
            throw new Exception("mock CLI usage missing or recommendation not displayed");
        async Task Drive()
        {
            await Task.Yield();
            var dialog=app.Windows.OfType<SessionManagerWindow>().Single();
            dialog.Opacity=0;
            void Click(Button button)
            {
                if(!button.IsEnabled)throw new Exception("unexpectedly disabled "+button.Name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void CapturePage(string name)
            {
                dialog.UpdateLayout();
                var view=(FrameworkElement)VisualTreeHelper.GetChild(dialog,0);
                var bitmap=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);
                bitmap.Render(view);
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var file=File.Create(Path.Combine(root,name+".png"));
                png.Save(file);
            }
            async Task Ready()
            {
                for(int n=0;n<150;n++){if(dialog.IsLoaded && dialog.Pages.IsEnabled && dialog.Summary.Text!="")return;await Task.Delay(100);}
                throw new TimeoutException(dialog.Message.Text);
            }
            try
            {
                await Ready();
                CapturePage("status");
                if(!dialog.Summary.Text.Contains("대기 2건") || File.Exists(CardAt(1)) || File.Exists(CardAt(2)))
                    throw new Exception("inspection unexpectedly applied changes "+dialog.Summary.Text);
                Click(dialog.Retry);
                await Ready();
                if(File.Exists(CardAt(1))==File.Exists(CardAt(2)) || !dialog.Summary.Text.Contains("대기 1건"))
                    throw new Exception("scoped retry failed "+dialog.Summary.Text);
                dialog.Pages.SelectedIndex=1;
                dialog.Search.Text="no-such-account";
                if(dialog.Restore.IsEnabled)throw new Exception("invalid backup search");
                dialog.Search.Text=id[6..];
                if(!dialog.Preview.Text.Contains("이전 세션"))throw new Exception("wrong backup preview");
                await dialog.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
                if(dialog.Backups.Columns.Any(c=>c.ActualWidth<72))throw new Exception("backup columns collapsed");
                CapturePage("backup");
                dialog.Confirm=_=>false;
                Click(dialog.Restore);
                if(File.ReadAllText(CardAt(0))!=original || dialog.Undo.IsEnabled)throw new Exception("cancel changed files");
                dialog.Confirm=_=>true;
                Click(dialog.Restore);
                await Ready();
                if(!File.ReadAllText(CardAt(0)).Contains("default"))throw new Exception("restore failed "+dialog.Message.Text);
                Click(dialog.Undo);
                await Ready();
                if(File.ReadAllText(CardAt(0))!=original || !dialog.Log.Text.Contains("backup undo") ||
                    !dialog.Log.Text.Contains("desktop retry") || dialog.Log.Text.Contains(id) || dialog.Log.Text.Contains(root))
                    throw new Exception("undo or log safety failed");
            }
            finally {dialog.Close();}
        }
        var task=Drive();
        window.SessionManager.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await task;
        window.Close();
        if(window.IsVisible || !window.IsLoaded)throw new Exception("window did not hide in tray");
        string backgroundId="local_"+Guid.NewGuid();
        File.WriteAllText(Path.Combine(targets[0].Cards,backgroundId+".json"),
            JsonSerializer.Serialize(new {sessionId=backgroundId,cliSessionId=Guid.NewGuid(),cwd=root,permissionMode="auto"}));
        var backgroundCopy=Path.Combine(targets[1].Cards,backgroundId+".json");
        for(int n=0;n<210 && !File.Exists(backgroundCopy);n++)await Task.Delay(100);
        if(!File.Exists(backgroundCopy) || window.IsVisible)throw new Exception("background sync while hidden");
        if(!DashboardTray.TryShowExisting(window.TraySignal!))throw new Exception("tray activation event");
        for(int i=0;i<30 && !window.IsVisible;i++)await Task.Delay(100);
        if(!window.IsVisible)throw new Exception("tray activation did not restore dashboard");
    }

    static int DesktopTest(Application app,Preferences opts,string root,string report,string mode)
    {
        opts.Folder="";
        opts.KeepInTray=opts.LimitNotifications=mode=="desktop-manage";
        // The switch test opens Desktop with model guides on, the keep test with them off.
        opts.ApplyModelGuides=mode=="desktop-switch";
        var notices=new List<string>();
        var targets=DesktopChecks.Setup(root,opts.Profiles);
        var window=new MainWindow(opts,false,root){ShowInTaskbar=false,ShowActivated=false,Opacity=0,
            PostNotification=notices.Add,
            TraySignal=mode=="desktop-manage" ? @"Local\RelayDeck_Check_"+Guid.NewGuid().ToString("N") : null,
            DesktopExecutable=Environment.ProcessPath!};
        app.DispatcherUnhandledException+=(_,e)=>{File.WriteAllText(report,e.Exception.ToString());e.Handled=true;app.Shutdown(1);};
        async Task Wait(Func<bool> check)
        {
            for(int i=0;i<230;i++){if(check())return;await Task.Delay(100);}
            throw new TimeoutException();
        }
        void Toggle(AccountRow row,bool value)
        {
            var choice=value ? row.MergeSessions : row.AccountSessions;
            if(!choice.IsEnabled)throw new Exception("session modes disabled");
            choice.IsChecked=true;
            choice.RaiseEvent(new RoutedEventArgs(RadioButton.ClickEvent));
            window.UpdateLayout();
            if(row.MergeSessions.IsChecked!=value || row.AccountSessions.IsChecked==value)
                throw new Exception("session modes must be mutually exclusive");
        }
        window.Loaded+=async (_,_)=>{
            try
            {
                var rows=window.Rows.Children.Cast<AccountRow>().ToArray();
                bool Ready()=>rows.All(r=>r.MergeSessions.IsEnabled);
                await Wait(()=>rows.All(r=>r.Who!=null && !r.Busy) && Ready());
                foreach(var p in opts.Profiles)File.Delete(Path.Combine(p.Directory,"auth-confirmed"));
                if(mode=="desktop-manage")
                {
                    await ManageTest(app,window,targets.ToArray(),root);
                    if(notices.Count!=1 || !notices[0].Contains("A · 5시간 잔여 0%") || notices[0].Contains('@'))
                        throw new Exception("mock notification delivery failed");
                    File.WriteAllText(report,"Session status, isolated retry, cancel, restore, undo, diagnostics, limit notification, hidden sync and Windows tray activation\nPASS\n");
                    app.Shutdown(0);return;
                }
                if(mode is "desktop-switch" or "desktop-keep" or "desktop-preflight")
                {
                    Process Open(int index)=>Process.Start(new ProcessStartInfo(Environment.ProcessPath!){
                        UseShellExecute=false,CreateNoWindow=true,ArgumentList={"--mock-desktop",targets[index].Data,targets[index].Cards}
                    })!;
                    if(mode=="desktop-switch")
                    {
                        var moved=DesktopChecks.ScratchRewind(targets,root);
                        File.WriteAllText(DesktopChecks.ProjectTranscript(targets[2],root,moved.Child),"after");
                    }
                    using var first=Open(0);
                    if(mode=="desktop-preflight")
                    {
                        try
                        {
                            await Wait(()=>targets[0].Open && rows[0].RunningInMode && Ready());
                            var id="local_"+Guid.NewGuid();
                            string PathAt(int i)=>Path.Combine(targets[i].Cards,id+".json");
                            string CardData()=>JsonSerializer.Serialize(new {sessionId=id,cliSessionId=Guid.NewGuid(),cwd=root,permissionMode="auto"});
                            var a=CardData();
                            var b=CardData();
                            File.WriteAllText(PathAt(0),a);
                            File.WriteAllText(PathAt(1),b);
                            rows[1].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await Wait(()=>!rows[1].Launching && DiagnosticsLog.Read(root).Contains("desktop conflict"));
                            if(first.HasExited || !targets[0].Open || targets[1].Open || File.Exists(PathAt(2)) ||
                                File.ReadAllText(PathAt(0))!=a || File.ReadAllText(PathAt(1))!=b ||
                                !File.Exists(Path.Combine(targets[1].Config,"auth-confirmed")))
                                throw new Exception("preflight must keep A alive and both conflicting sessions intact");
                            File.WriteAllText(report,"Conflicting cards stopped the switch before closing the active Desktop\nPASS\n");
                        }
                        finally {File.WriteAllText(Path.Combine(root,"finish-keep"),"");}
                        app.Shutdown(0);return;
                    }
                    if(mode=="desktop-keep")
                    {
                        try
                        {
                            await Wait(()=>targets[0].Open && rows[0].RunningInMode && Ready());
                            window.TerminalMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if(window.RunningLabel.Text!="" || rows.Any(r=>r.RunningInMode))throw new Exception("Desktop A must disappear in terminal mode");
                            await Task.Delay(1750);
                            if(window.RunningLabel.Text!="")throw new Exception("Desktop appeared again on scan");
                            window.DesktopMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if(window.RunningLabel.Text!="● 실행 중   A")throw new Exception("Desktop A missing when returning");
                            using var self=Process.GetCurrentProcess();
                            var sdkDir=Directory.CreateDirectory(Path.Combine(targets[1].Config,"sessions"));
                            var sdk=Path.Combine(sdkDir.FullName,self.Id+".json");
                            File.WriteAllText(sdk,JsonSerializer.Serialize(new {pid=self.Id,
                                procStart=self.StartTime.ToFileTimeUtc().ToString(),kind="interactive",entrypoint="sdk-cli",status="busy"}));
                            await Task.Delay(3600);
                            if(!window.Notice.IsVisible || !window.NoticeText.Text.Contains("B") || rows[1].RunningInMode)
                                throw new Exception("a live SDK under B while only Desktop A is open needs a separate account warning");
                            File.Delete(sdk);
                            await Wait(()=>!window.Notice.IsVisible);
                            var saved="local_"+Guid.NewGuid();
                            var transcript=Guid.NewGuid();
                            string History(int index)=>Path.Combine(targets[index].Config,"projects","test",transcript+".jsonl");
                            Directory.CreateDirectory(Path.GetDirectoryName(History(0))!);
                            File.WriteAllText(History(0),"saved");
                            File.WriteAllText(Path.Combine(targets[0].Cards,saved+".json"),JsonSerializer.Serialize(
                                new{sessionId=saved,cliSessionId=transcript,cwd=root,permissionMode="auto",autoChosenInApp=true}));
                            var earlier="local_"+Guid.NewGuid();
                            File.WriteAllText(Path.Combine(targets[1].Cards,earlier+".json"),JsonSerializer.Serialize(
                                new{sessionId=earlier,cliSessionId=Guid.NewGuid(),cwd=root}));
                            var item=window.AccountMenu(rows[1]).Items.OfType<MenuItem>()
                                .Single(x=>x.Header?.ToString()=="기존 창 유지하고 열기");
                            if(!item.IsEnabled)throw new Exception("keep-open action disabled for B");
                            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                            await Wait(()=>targets[1].Open && rows[1].RunningInMode && !rows[1].Launching);
                            using var copied=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(targets[1].Cards,saved+".json")));
                            if(first.HasExited || !targets[0].Open || !rows[0].RunningInMode || rows[2].RunningInMode ||
                                File.Exists(Path.Combine(targets[0].Cards,earlier+".json")) || !File.Exists(History(1)) ||
                                copied.RootElement.GetProperty("cliSessionId").GetGuid()!=transcript ||
                                copied.RootElement.Str("permissionMode")!="auto" || !copied.RootElement.GetProperty("autoChosenInApp").GetBoolean())
                                throw new Exception("A must stay open and unchanged, B must have the same saved transcript and Auto selection");
                            File.WriteAllText(report,"A stayed open, B received the saved Auto session before launch, both Desktop owners highlighted\nPASS\n");
                        }
                        finally {File.WriteAllText(Path.Combine(root,"finish-keep"),"");}
                        app.Shutdown(0);return;
                    }
                    using var other=Open(2);
                    await Wait(()=>targets[0].Open && targets[2].Open);
                    // A child of Desktop can write to a different account's default session directory.
                    var marker=Directory.CreateDirectory(Path.Combine(opts.Profiles[1].Directory,"sessions"));
                    File.WriteAllText(Path.Combine(marker.FullName,first.Id+".json"),JsonSerializer.Serialize(new{
                        pid=first.Id,procStart=first.StartTime.ToFileTimeUtc().ToString(),kind="interactive",entrypoint="sdk-cli"}));
                    await Wait(()=>window.RunningLabel.Text.Length>0);
                    if(window.RunningLabel.Text!="● 실행 중   A, C" || !rows[0].RunningInMode || rows[1].RunningInMode || !rows[2].RunningInMode)
                        throw new Exception("Only the two Desktop owners should be highlighted, got: "+window.RunningLabel.Text);
                    var (file,_,child)=DesktopChecks.Rewind(targets,root,clearHistory:true);
                    var (fork,parent,_)=DesktopChecks.Rewind(targets,root,clearHistory:true);
                    string ContinuedHistory(DesktopProfile p)=>Path.Combine(p.Config,"projects","test",parent+".jsonl");
                    Directory.CreateDirectory(Path.GetDirectoryName(ContinuedHistory(targets[0]))!);
                    File.WriteAllText(ContinuedHistory(targets[0]),"continued after rewind");
                    var continued=Path.Combine(targets[0].Cards,fork);
                    var latest=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(continued))!;
                    latest["lastActivityAt"]=300;
                    File.WriteAllText(continued,latest.ToJsonString());
                    rows[1].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(()=>File.Exists(Path.Combine(root,"ordered")));
                    await Wait(()=>window.RunningLabel.Text=="");
                    if(!first.HasExited || !other.HasExited || !targets.All(d=>Directory.GetFiles(d.Cards,"local_*.json").Length==5 &&
                        File.ReadAllText(Path.Combine(d.Cards,file)).Contains(child.ToString()) &&
                        System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(d.Cards,fork)))!["cliSessionId"]!.GetValue<Guid>()==parent &&
                        File.ReadAllText(ContinuedHistory(d))=="continued after rewind"))
                        throw new Exception("target opened before both exits and final sync");
                    File.WriteAllText(report,"Both old apps exited and B received final writes, the scratch move, rewind and latest conversation before launch; B started with the guide plugin folder and a listening receiver\nPASS\n");
                    app.Shutdown(0);return;
                }
                if(window.FindName("TerminalMode") is not RadioButton terminal ||
                    window.FindName("DesktopMode") is not RadioButton desktop || desktop.IsChecked!=true)
                    throw new Exception("missing Desktop / Terminal switch or incorrect default");
                void SelectMode(RadioButton button)
                {
                    button.IsChecked=true;
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                }
                Toggle(rows[1],false);
                await Wait(Ready);
                if(rows[0].MergeSessions.IsChecked!=true || rows[2].MergeSessions.IsChecked!=true)
                    throw new Exception("changing B affected the other rows");
                SelectMode(terminal);
                if(!window.ChooseFolder.IsVisible || !window.SessionList.IsVisible || !window.ConnectSession.IsVisible ||
                    !window.RelayPanel.IsVisible || !rows.All(r=>r.MergeSessions.IsChecked==true) ||
                    window.AccountMenu(rows[1]).Items.OfType<MenuItem>().Any(m=>m.Header?.ToString()=="기존 창 유지하고 열기"))
                    throw new Exception("terminal controls and sharing must be independent");
                Toggle(rows[2],false);
                bool scoped=false;
                _=window.Dispatcher.BeginInvoke(new Action(()=>{
                    var dialog=app.Windows.OfType<Dialog>().Single();
                    dialog.Opacity=0;
                    var profiles=Find<ComboBox>(dialog).First().Items.OfType<Profile>();
                    scoped=profiles.SequenceEqual(opts.Profiles.Take(2));
                    dialog.DialogResult=false;
                }),System.Windows.Threading.DispatcherPriority.Loaded);
                opts.Folder=root;
                Dialog.Attach(window,opts);
                opts.Folder="";
                if(!scoped)throw new Exception("the existing-session picker offered an excluded account");
                var read=Preferences.Load(root);
                var restored=new MainWindow(read,true);
                if(restored.TerminalMode.IsChecked!=true || read.MergeTerminal(rows[2].Profile) || !read.MergeDesktop(rows[2].Profile) ||
                   !read.MergeTerminal(rows[1].Profile) || read.MergeDesktop(rows[1].Profile) ||
                   ((AccountRow)restored.Rows.Children[2]).AccountSessions.IsChecked!=true)
                    throw new Exception("per-account terminal and Desktop settings did not persist");
                restored.Close();
                Toggle(rows[0],false);
                Toggle(rows[1],false);
                window.ConnectSession.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(opts.Profiles.Any(opts.MergeTerminal) || window.SessionList.IsVisible || window.ConnectSession.IsVisible || window.RelayPanel.IsVisible ||
                    !window.AccountMenu(rows[1]).Items.OfType<MenuItem>().Any(m=>m.Header?.ToString()=="이 계정 세션 이어가기…"))
                    throw new Exception("per-account terminal mode exposed shared controls or enabled sharing");
                Toggle(rows[0],true);
                SelectMode(desktop);
                if(rows[1].AccountSessions.IsChecked!=true || rows[2].MergeSessions.IsChecked!=true || window.RelayPanel.IsVisible)
                    throw new Exception("desktop preferences lost");
                await Wait(Ready);
                var name="local_"+Guid.NewGuid();
                string Card(DesktopProfile d)=>Path.Combine(d.Cards,name+".json");
                File.WriteAllText(Card(targets[0]),JsonSerializer.Serialize(new {sessionId=name,cliSessionId=Guid.NewGuid(),cwd=root}));
                rows[1].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>!rows[1].Launching && File.Exists(Path.Combine(root,"opened-account2")));
                await Wait(()=>Ready() && File.Exists(Card(targets[2])));
                if(File.Exists(Card(targets[1])))throw new Exception("shared with an excluded account");
                Toggle(rows[1],true);
                await Wait(()=>Ready() && targets.All(t=>File.Exists(Card(t))));
                foreach(var index in new[]{0,2})
                {
                    rows[index].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    string file=Path.Combine(root,index==0?"opened-default":"opened-account3");
                    await Wait(()=>!rows[index].Launching && File.Exists(file));
                }
                foreach(var p in opts.Profiles)
                    if(!File.Exists(Path.Combine(p.Directory,"auth-confirmed")))
                        throw new Exception("Desktop opened without a fresh CLI login check on "+p.Label);
                if(opts.Folder!="" || opts.Conversations.Count!=0 || opts.Independent.Count!=0 ||
                    window.ChooseFolder.IsVisible || window.SessionList.IsVisible || window.ConnectSession.IsVisible ||
                    !window.SessionHint.Text.Contains("세션 1개 공유 중"))throw new Exception("unexpected Desktop controls or session state");
                await Wait(Ready);
                Toggle(rows[1],false);
                await Wait(Ready);
                File.Delete(Path.Combine(root,"opened-account2"));
                rows[1].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>!rows[1].Launching && File.Exists(Path.Combine(root,"opened-account2")));
                if(File.Exists(Card(targets[1])) || !File.Exists(Card(targets[0])) || !File.Exists(Card(targets[2])))
                    throw new Exception("per-account launch should only hide the selected profile's merged copy");
                await Wait(Ready);
                Toggle(rows[1],true);
                await Wait(()=>targets.All(t=>File.Exists(Card(t))));
                File.WriteAllText(report,"Mode switch, persistence and separate sharing, scoped Desktop launches and reversible merge\nPASS\n");
                app.Shutdown(0);
            }
            catch(Exception e){File.WriteAllText(report,e.ToString());app.Shutdown(1);}
        };
        return app.Run(window);
    }

    static int SettingsTest(Application app,Preferences opts,string report,string mode)
    {
        opts.Executable="";
        if(mode=="settings")
        {
            opts.AutoSwitch=false;
            opts.SwitchAccounts.Clear();
        }
        var window=new MainWindow(opts,true,opts.Folder){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        window.Preview(opts.Profiles.Select(p=>new Readout(Login(p.Label),[])).ToArray(),DateTimeOffset.Now);
        void Capture(Dialog dialog,string name)
        {
            dialog.UpdateLayout();
            var panel=(FrameworkElement)VisualTreeHelper.GetChild(dialog,0);
            var image=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(panel);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var stream=File.Create(Path.Combine(opts.Folder,name));
            png.Save(stream);
        }
        window.Loaded+=(_,_)=>{
            try
            {
                const string reminder="등록할 계정으로 Claude 웹(claude.ai)에 먼저 로그인해 주세요.";
                if(mode=="grants")
                {
                    var row=(AccountRow)window.Rows.Children[0];
                    var today=DateTimeOffset.Now;
                    var account=row.Who;
                    bool Has(string s)=>Find<TextBlock>(row).Any(b=>b.Text==s);
                    row.Update(new(account,[],Grants:[new(2,today.AddDays(9)),new(1,today.AddDays(2))]),today);
                    row.Paint(today,true);
                    if(!Has("3장") || !Has("2일 남음"))throw new Exception("wrong count or earliest expiry");
                    row.Paint(today.AddDays(3),true);
                    if(!Has("2장") || !Has("6일 남음"))throw new Exception("expired grant still counted");
                    row.Paint(today.AddDays(10),true);
                    if(!Has("0장"))throw new Exception("zero not shown");
                    row.Update(new(Login("changed"),[]),today);
                    row.Paint(today,true);
                    if(Has("0장") || !Has("정보 없음"))throw new Exception("unknown inventory after login was displayed as zero");
                    File.WriteAllText(report,"Automatic quantities, expiry, zero and account isolation\nPASS\n");
                    app.Shutdown(0);return;
                }
                if(mode=="help")
                {
                    var help=Find<Button>(window).SingleOrDefault(b=>b.Content as string=="?");
                    if(help==null || help.ActualWidth!=help.ActualHeight)throw new Exception("Missing circular dashboard help action");
                    List<string> Tips()=>Find<FrameworkElement>(window).Where(c=>c.IsVisible && c.ToolTip is ToolTip)
                        .Select(c=>((ToolTip)c.ToolTip).Content).OfType<TextBlock>().Select(b=>b.Text).ToList();
                    var tips=Tips();
                    bool desktopSettings=false;
                    window.Dispatcher.BeginInvoke(new Action(()=>{
                        var dialog=app.Windows.OfType<Dialog>().Single();
                        dialog.Opacity=0;
                        desktopSettings=!Find<CheckBox>(dialog).Any(b=>b.IsVisible && b.Content as string=="한도 소진 시 다른 계정으로 자동 전환");
                        Find<Button>(dialog).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }),System.Windows.Threading.DispatcherPriority.Loaded);
                    Dialog.Configure(window,opts,null,[]);
                    if(!desktopSettings || opts.SwitchAccounts.Count!=3 || !opts.AutoSwitch)
                        throw new Exception("Desktop settings displayed or changed Terminal-only options");
                    window.TerminalMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.UpdateLayout();
                    if(!Tips().Any(t=>t.Contains("터미널") && t.Contains("기존 세션 연결")) ||
                       !tips.Any(t=>t.Contains("Code 탭")) || !tips.Any(t=>t.Contains("모델별")))
                        throw new Exception("Missing Desktop, terminal or quota hover explanations");
                    bool valid=false;
                    window.Dispatcher.BeginInvoke(new Action(()=>{
                        var guide=app.Windows.OfType<Dialog>().Single();
                        guide.Opacity=0;
                        var labels=Find<TextBlock>(guide).Select(b=>b.Text).ToList();
                        var close=Find<Button>(guide).Single(b=>b.IsVisible && b.IsCancel);
                        valid=guide.Owner==window && guide.IsVisible && labels.Any(s=>s.Contains("기존 세션 연결")) &&
                            labels.Any(s=>s.Contains("기존 창 유지하고 열기")) && labels.Any(s=>s.Contains("터미널")) &&
                            labels.Any(s=>s.Contains("F5")) && labels.Contains("세션 관리") &&
                            labels.Contains("추천 · 사용량 추이") && labels.Contains("알림 · 트레이");
                        Capture(guide,"guide.png");
                        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }),System.Windows.Threading.DispatcherPriority.Loaded);
                    help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(!valid || window.OwnedWindows.Count!=0 || !opts.Share || opts.Conversations.Count!=0)
                        throw new Exception("Help must return from a closable modal without changing sessions");
                    File.WriteAllText(report,"Guide modal, dismissal and contextual tips verified\nPASS\n");
                    app.Shutdown(0);return;
                }
                if(mode=="rename")
                {
                    var row=(AccountRow)window.Rows.Children[1];
                    var original=row.Profile;
                    var login=row.Who!;
                    var session=new Conversation {Folder=opts.Folder,Origin=original.Directory};
                    opts.Conversations.Add(session);
                    opts.Selected[opts.Folder]=session.Id;
                    opts.Save(opts.Folder);
                    foreach(bool save in new[]{false,true})
                    {
                        bool valid=false;
                        window.Dispatcher.BeginInvoke(new Action(()=>{
                            var dialog=app.Windows.OfType<Dialog>().Single();
                            dialog.Opacity=0;
                            var fields=Find<TextBox>(dialog).ToArray();
                            valid=fields.Length==2 && fields[0].Text==original.Label && !fields[0].IsReadOnly &&
                                fields[1].IsReadOnly && fields[1].Text==original.Directory &&
                                !Find<RadioButton>(dialog).Any() && !Find<TextBlock>(dialog).Any(t=>t.Text==reminder);
                            if(!valid){dialog.DialogResult=false;return;}
                            fields[0].Text="취소할 이름";
                            if(!save){dialog.DialogResult=false;return;}
                            var ok=Find<Button>(dialog).Single(b=>b.IsDefault);
                            fields[0].Text=opts.Profiles[0].Label.ToLowerInvariant();
                            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            valid=dialog.IsVisible && Find<TextBlock>(dialog).Any(t=>t.Text.Contains("이미 사용 중인"));
                            if(!dialog.IsVisible)return;
                            fields[0].Text="  두 번째 작업 계정  ";
                            ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            if(dialog.IsVisible){valid=false;dialog.DialogResult=false;}
                        }),System.Windows.Threading.DispatcherPriority.Loaded);
                        window.RenameAccount(row);
                        var read=Preferences.Load(opts.Folder);
                        var expected=save ? original with {Label="두 번째 작업 계정"} : original;
                        if(!valid || row.Profile!=expected || read.Profiles[1]!=expected || row.Who!=login ||
                           !RelayPolicy.Allowed(read,expected,login) || read.Current()?.Id!=session.Id ||
                           read.Current()?.Origin!=original.Directory || read.Profiles.Count!=3)
                            throw new Exception("rename changed account, login or shared session");
                    }
                    File.WriteAllText(report,"Rename, cancel, duplicate name, reload and session checks\nPASS\n");
                    app.Shutdown(0);return;
                }
                foreach(LoginMode? choice in new LoginMode?[]{LoginMode.Regular,LoginMode.Private,LoginMode.Regular,null})
                {
                    bool normalDefault=false,modeVisible=false,reminderAboveName=false;
                    window.Dispatcher.BeginInvoke(new Action(()=>{
                        var dialog=app.Windows.OfType<Dialog>().Single();
                        dialog.Opacity=0;
                        var fields=Find<TextBox>(dialog).ToArray();
                        fields[0].Text="두 번째 계정";
                        var modes=Find<RadioButton>(dialog).Where(r=>r.GroupName=="LoginWindow").ToList();
                        var link=Find<CheckBox>(dialog).Single();
                        var notice=Find<TextBlock>(dialog).SingleOrDefault(t=>t.Text==reminder);
                        normalDefault=link.IsChecked==false && modes.Count==2 && modes[0].IsChecked==true &&
                            modes[1].IsChecked==false && notice!=null &&
                            Find<TextBlock>(dialog).Any(t=>t.Text.Contains("Claude 웹에 로그인된 계정이 연동됩니다"));
                        if(choice==LoginMode.Private)modes[1].IsChecked=true;
                        if(choice==LoginMode.Regular)
                        {
                            modes[1].IsChecked=true;
                            modes[0].IsChecked=true;
                            link.IsChecked=true;
                            link.IsChecked=false;
                        }
                        if(choice==null)
                        {
                            link.IsChecked=true;
                            fields[1].Text=opts.Folder;
                        }
                        dialog.UpdateLayout();
                        modeVisible=modes.All(r=>r.IsVisible==choice.HasValue);
                        var expectedNotice=choice switch {
                            LoginMode.Private => "시크릿 창에서 로그인",
                            LoginMode.Regular => reminder,
                            _ => "웹 로그인이 필요 없습니다"
                        };
                        reminderAboveName=notice?.IsVisible==true && notice.Text.Contains(expectedNotice) &&
                            !Find<TextBlock>(dialog).Any(t=>t.IsVisible && t.Text.Contains("Claude Desktop")) &&
                            notice.TranslatePoint(new Point(0,notice.ActualHeight),dialog).Y < fields[0].TranslatePoint(new Point(),dialog).Y;
                        if(choice==LoginMode.Regular)Capture(dialog,"add-account.png");
                        if(choice==LoginMode.Private)Capture(dialog,"add-private.png");
                        Find<Button>(dialog).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }),System.Windows.Threading.DispatcherPriority.Loaded);
                    var profile=Dialog.Edit(window,opts,null,out var chosen);
                    if(!reminderAboveName)throw new Exception("Wrong account setup instructions above account name for "+choice);
                    if(!normalDefault || !modeVisible || choice!=chosen || profile==null ||
                        !Directory.Exists(profile.Directory) || (chosen==null)!=Preferences.Same(profile.Directory,opts.Folder))
                        throw new Exception("wrong login choice or default for "+choice);
                }
                foreach(var (enabled,soonest) in new[]{(true,true),(false,true),(true,false)})
                {
                    bool restored=false;
                    window.Dispatcher.BeginInvoke(new Action(()=>{
                        var dialog=app.Windows.OfType<Dialog>().Single();
                        dialog.Opacity=0;
                        var boxes=Find<CheckBox>(dialog).ToList();
                        var choices=Find<ComboBox>(dialog).ToArray();
                        choices[^2].SelectedIndex=Array.IndexOf(Preferences.DayOptions,30);
                        choices[^1].SelectedIndex=Array.IndexOf(Preferences.SizeOptions,512);
                        var priority=Find<RadioButton>(dialog).Where(r=>r.GroupName=="SwitchPriority").ToList();
                        restored=priority.Count==2 && priority[opts.PreferSoonestReset ? 1 : 0].IsChecked==true;
                        foreach(var box in boxes)
                        {
                            if(!enabled && box!=boxes[0])continue;
                            // docs/auto-switch.png: the shared session choices made, the model guide choices as they come.
                            if(enabled && soonest && restored && box.Content as string=="사용 중인 모델의 가이드를 Claude Code 세션에 자동 적용")
                            {
                                priority[1].IsChecked=true;
                                Capture(dialog,"auto-switch.png");
                            }
                            box.IsChecked=enabled;
                            box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        }
                        if(enabled && restored)priority[soonest ? 1 : 0].IsChecked=true;
                        if(enabled && soonest)
                        {
                            Capture(dialog,"settings.png");
                            // The model guide choices are below the fold.
                            boxes.Single(b=>b.Content as string=="문구를 넣기 전에 Claude가 읽어 확인").BringIntoView(new Rect(0,0,10,160));
                            dialog.UpdateLayout();
                            Capture(dialog,"settings-guides.png");
                        }
                        Find<Button>(dialog).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }),System.Windows.Threading.DispatcherPriority.Loaded);
                    window.Settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var read=Preferences.Load(opts.Folder);
                    if(!restored || read.AutoSwitch!=enabled || read.SwitchAccounts.Count!=3 ||
                        !read.KeepInTray || !read.LimitNotifications || read.BackupDays!=30 || read.BackupMiB!=512 ||
                        read.PreferSoonestReset!=soonest || !read.ShowRemainingTime || !read.ApplyModelGuides || !read.FillModelGuides || !read.JudgeModelGuides ||
                        ModelGuides.PluginUrl(Path.Combine(opts.Folder,"GuidePlugin"))==null ||
                        (enabled && !window.RelayText.Text.Contains(Ui.SwitchPriority(soonest))) ||
                        (window.RelayPanel.Visibility==Visibility.Visible)!=enabled)throw new Exception("settings not applied");
                }
                var update=new AppRelease("1.7.0-desktop.15","업데이트 안내 테스트",123,500,"");
                bool details=false;
                window.Dispatcher.BeginInvoke(new Action(()=>{
                    var dialog=app.Windows.OfType<Dialog>().Single();
                    dialog.Opacity=0;
                    var labels=Find<TextBlock>(dialog).Select(t=>t.Text).ToList();
                    details=labels.Any(t=>t.Contains(update.Version)) && labels.Contains(update.Notes);
                    dialog.DialogResult=false;
                }),System.Windows.Threading.DispatcherPriority.Loaded);
                if(Dialog.OfferUpdate(window,update) || !details)throw new Exception("missing release notes or cancel failed");
                File.WriteAllText(report,"Update version, notes and cancel verified\nPASS\n");app.Shutdown(0);
            }
            catch(Exception e){File.WriteAllText(report,e.ToString());app.Shutdown(1);}
        };
        return app.Run(window);
    }

    static bool GuidePluginNamed(string root)=>Environment.GetEnvironmentVariable(ModelGuides.PluginVariable)?
        .Split(Path.PathSeparator).Contains(Path.Combine(root,"GuidePlugin"),StringComparer.OrdinalIgnoreCase)==true;

    public static int MockCli(string root,string[] args)
    {
        string mode=Environment.GetEnvironmentVariable("RELAYDECK_SMOKE_MODE")!;
        string profile=Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")??"";
        if(args is ["--version"]){Console.WriteLine("2.1.310");return 0;}
        var name=Path.GetFileName(profile);
        var login=Login(name);
        if(mode=="reset-batch" && name is "A" or "B" or "C")login=login with {
            Organization=$"00000000-0000-0000-0000-00000000000{name}"};
        if(args is ["auth","status"])
        {
            if(mode.StartsWith("desktop"))File.WriteAllText(Path.Combine(profile,"auth-confirmed"),"");
            Console.WriteLine(JsonSerializer.Serialize(new {loggedIn=true,authMethod="claude.ai",configDirectory=profile,
                subscriptionType=login.Plan,email=login.Email,orgId=login.Organization}));
            return 0;
        }
        if(args.Contains("-p"))
        {
            Console.ReadLine();
            if(mode=="reset-batch")
            {
                Console.WriteLine(JsonSerializer.Serialize(new {type="control_response",response=new {request_id="dashboard",
                    subtype="success",response=new {rate_limits=new {seven_day=new {utilization=34,resets_at=ResetWebChecks.Period}}}}}));
                return 0;
            }
            int used=(name=="A" && mode!="throttle") || mode=="empty" ? 100 : name=="C" ? 75 : 10;
            var reset=DateTimeOffset.UtcNow.AddMinutes(name=="C" ? 15 : 120);
            Console.WriteLine(JsonSerializer.Serialize(new {type="control_response",response=new {request_id="dashboard",
                subtype="success",response=new {rate_limits=new {five_hour=new {utilization=used,resets_at=reset}}}}}));
            return 0;
        }
        if(mode is "desktop-keep" or "desktop-preflight")
        {
            string target=Path.Combine(root,"DesktopProfiles","account2");
            if(args is ["--mock-desktop",var source,_])target=source;
            else if(name!="B" || !File.Exists(Path.Combine(profile,"auth-confirmed")) ||
                args.Length!=1 || args[0]!="--user-data-dir="+target ||
                Directory.GetFiles(target,"local_*.json",SearchOption.AllDirectories).Length!=2)return 10;
            // With model guides off, Desktop is not told about the guide plugin folder.
            else if(mode=="desktop-keep" && (GuidePluginNamed(root) || Directory.Exists(Path.Combine(root,"GuidePlugin"))))return 11;
            using var owner=File.Open(Path.Combine(target,"lockfile"),FileMode.Create,FileAccess.ReadWrite,FileShare.None);
            for(int i=0;i<350 && !File.Exists(Path.Combine(root,"finish-keep"));i++)Thread.Sleep(100);
            return 0;
        }
        if(mode=="desktop-switch")
        {
            if(args is ["--mock-desktop",var data,var cards])
            {
                var app=new Application();
                var owner=new Window {ShowInTaskbar=false,ShowActivated=false,Opacity=0};
                FileStream? locked=null;
                owner.Loaded+=(_,_)=>locked=File.Open(Path.Combine(data,"lockfile"),FileMode.Create,FileAccess.ReadWrite,FileShare.None);
                app.Exit+=(_,_)=>{
                    var name="local_"+Guid.NewGuid();
                    File.WriteAllText(Path.Combine(cards,name+".json"),JsonSerializer.Serialize(new{sessionId=name,cliSessionId=Guid.NewGuid(),cwd=root}));
                    locked?.Dispose();
                };
                _=Task.Delay(30000).ContinueWith(_=>app.Dispatcher.InvokeAsync(()=>app.Shutdown()));
                return app.Run(owner);
            }
            var target=Path.Combine(root,"DesktopProfiles","account2");
            if(name!="B" || !File.Exists(Path.Combine(profile,"auth-confirmed")) ||
                args.Length!=1 || args[0]!="--user-data-dir="+target)return 10;
            var files=Directory.GetFiles(target,"local_*.json",SearchOption.AllDirectories);
            if(files.Length!=5)return 10;
            var moved=files.Select(path=>JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(path)))
                .Single(row=>row.Field("rewindEdges").ValueKind==JsonValueKind.Array);
            var child=moved.Field("rewindEdges")[0].GetProperty("child").GetGuid();
            var project=System.Text.RegularExpressions.Regex.Replace(root,"[^a-zA-Z0-9]","-");
            if(moved.Str("cwd")!=root || moved.Str("originCwd")!=root || moved.GetProperty("cliSessionId").GetGuid()!=child ||
                File.ReadAllText(Path.Combine(profile,"projects",project,child+".jsonl"))!="after")return 10;
            // With model guides on, Desktop starts with the guide plugin folder in its environment,
            // and the address in that folder is the dashboard's receiver, already listening.
            if(!GuidePluginNamed(root) || ModelGuides.PluginUrl(Path.Combine(root,"GuidePlugin")) is not {} hook)return 11;
            using(var client=new System.Net.Http.HttpClient {Timeout=TimeSpan.FromSeconds(5)})
            using(var reply=client.PostAsync(hook,new System.Net.Http.StringContent("{}",System.Text.Encoding.UTF8,"application/json")).GetAwaiter().GetResult())
                if(reply.StatusCode!=System.Net.HttpStatusCode.OK || reply.Content.ReadAsStringAsync().GetAwaiter().GetResult()!="{}")return 11;
            File.WriteAllText(Path.Combine(root,"ordered"),"");
            return 0;
        }
        if(mode=="desktop")
        {
            foreach(var key in new[]{"default","account2","account3"})
            {
                string[] expected=key=="default" ? [] : ["--user-data-dir="+Path.Combine(root,"DesktopProfiles",key)];
                if(!args.SequenceEqual(expected))continue;
                if(name!=(key=="default" ? "A" : key=="account2" ? "B" : "C"))return 11;
                File.WriteAllText(Path.Combine(root,"opened-"+key),"");
                return 0;
            }
            return 8;
        }
        if(!Preferences.Same(root,Environment.CurrentDirectory))return 3;
        if(mode=="independent" && name=="B" && args is ["--resume",var local])
        {
            File.WriteAllText(Path.Combine(root,"local-resume"),local);
            for(int i=0;i<120 && !File.Exists(Path.Combine(root,"finish-local"));i++)Thread.Sleep(100);
            return 0;
        }
        if(mode=="independent" && args.Length==0)
        {
            File.WriteAllText(Path.Combine(root,"ready"),"");
            for(int i=0;i<300 && !File.Exists(Path.Combine(root,"finished"));i++)Thread.Sleep(100);
            return 0;
        }
        if(name is "B" or "C")
        {
            if(!File.Exists(Path.Combine(root,"exit-request")) || args.Length!=5 || args[0]!="--resume" ||
               args[1]!=File.ReadAllText(Path.Combine(root,"file")) || args[2]!="--settings" || args[4]!=RelayPolicy.ContinuePrompt)return 4;
            File.WriteAllText(Path.Combine(root,"resumed"),args[1]);
            Thread.Sleep(500);
            return 0;
        }
        if(args[0]!="--session-id" || (args.Length==2)!=(mode=="disabled"))return 5;
        // Keep the simulated CLI's private console out of the foreground. We still
        // require the genuine Ctrl+D sequence and fail on all other input.
        var owners=new uint[2];
        if(GetConsoleProcessList(owners,2)==1 && owners[0]==Environment.ProcessId &&
            GetConsoleWindow() is var console && console!=0)ShowWindow(console,0);
        Guid session=Guid.Parse(args[1]);
        var dir=Directory.CreateDirectory(Path.Combine(profile,"projects","sample"));
        string path=Path.Combine(dir.FullName,session+".jsonl");
        File.WriteAllText(Path.Combine(root,"file"),path);
        void Notify(string name)
        {
            if(mode=="disabled")return;
            using var config=JsonDocument.Parse(args[3]);
            var hook=config.RootElement.Field("hooks").Field(name)[0].Field("hooks")[0];
            var start=new ProcessStartInfo(hook.Str("command")){UseShellExecute=false,RedirectStandardInput=true,CreateNoWindow=true};
            foreach(var arg in hook.Field("args").EnumerateArray())start.ArgumentList.Add(arg.GetString()!);
            using var sender=Process.Start(start)!;
            sender.StandardInput.WriteLine(JsonSerializer.Serialize(new {hook_event_name=name,session_id=session,error="rate_limit",prompt_id="001"}));
            sender.StandardInput.Close();
            if(!sender.WaitForExit(4000) || sender.ExitCode!=0)throw new Exception("hook failed");
        }
        Notify("SessionStart");
        Notify("UserPromptSubmit");
        File.WriteAllLines(path,[
            JsonSerializer.Serialize(new {type="user",sessionId=session}),
            JsonSerializer.Serialize(new {type="assistant",sessionId=session,uuid=Guid.NewGuid(),isApiErrorMessage=true,error="rate_limit"})]);
        Notify("StopFailure");
        File.WriteAllText(Path.Combine(root,"ready"),"");
        int ctrlD=0;
        try
        {
            for(int i=0;i<330;i++)
            {
                if(File.Exists(Path.Combine(root,"finished")))return 0;
                while(Console.KeyAvailable)
                {
                    if(Console.ReadKey(true).KeyChar!='\u0004')
                    {
                        File.WriteAllText(Path.Combine(root,"mock-error"),"Unexpected input in private test console");
                        return 6;
                    }
                    if(++ctrlD==2){ File.WriteAllText(Path.Combine(root,"exit-request"),"");return 0; }
                }
                Thread.Sleep(100);
            }
        }
        catch(Exception e)
        {
            File.WriteAllText(Path.Combine(root,"mock-error"),"Test console unavailable: "+e.GetType().Name);
            throw;
        }
        return 7;
    }
}
