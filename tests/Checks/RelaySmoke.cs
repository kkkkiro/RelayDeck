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
    static Identity Login(string name)=>new(name+"@example.org","max","test");
    public static int Run(string mode)
    {
        if(mode is not ("switch" or "reset" or "cancel" or "disabled" or "throttle" or "empty" or "settings" or "rename" or "independent" or "external" or "links" or "desktop"))return 2;
        var root=Path.GetFullPath("artifacts/Checks/relay "+mode+" "+Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(root);
        var opts=new Preferences {TerminalMode=mode!="desktop",AutoSwitch=mode!="disabled",PreferSoonestReset=mode=="reset",Folder=root,Executable=Environment.ProcessPath!,Interval=0};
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
        if(mode is "settings" or "rename")return SettingsTest(app,opts,report,mode);
        if(mode is "links" or "desktop")return SharedFilesTest(app,opts,root,report);
        var window=new MainWindow(opts,false,root){ShowInTaskbar=false,ShowActivated=false,Opacity=0,TerminalStyle=ProcessWindowStyle.Hidden};
        window.Loaded+=async (_,_)=>{
            string last="";
            bool opened=false,cancelled=false,closing=false;
            var rows=window.Rows.Children.Cast<AccountRow>().ToArray();
            var marker=Path.Combine(root,"B","sessions",Environment.ProcessId+".json");
            bool Highlighted(int index)=>rows[index].Activity.Total==1 && window.RunningLabel.Text.Contains(rows[index].Profile.Label) &&
                rows.Count(r=>r.Activity.Total>0)==1;
            try
            {
                for(int i=0;i<300;i++)
                {
                    await Task.Delay(100);
                    string text=window.RelayText.Text;
                    if(text!=last){File.AppendAllText(report,text+"\n");last=text;}
                    if(!opened && rows.All(r=>r.Who!=null && !r.Busy))
                    {
                        if(rows.Any(r=>r.Activity.Total!=0))throw new Exception("background query shown as a coding session");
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
                        if(!closing && mode=="external" && Highlighted(1))
                        {
                            if(rows[1].Activity.Desktop!=1 || !rows[1].Run.IsEnabled || rows[1].OwnsSession)
                                throw new Exception("external launch locked a shared session");
                            File.Delete(marker);
                            closing=true;
                        }
                        if(!closing && mode=="independent" && File.Exists(Path.Combine(root,"ready")))
                        {
                            if(!Highlighted(0) || !rows[0].Run.IsEnabled || rows[0].OwnsSession ||
                                Preferences.Load(root).Independent.Single().Running()!=true)
                                throw new Exception("independent session not tracked");
                            File.WriteAllText(Path.Combine(root,"finished"),"");
                            closing=true;
                        }
                        if(closing && rows.All(r=>r.Activity.Total==0) && window.RunningLabel.Text=="")
                        {
                            if(opts.Conversations.Count!=0 || opts.Independent.Count!=0 ||
                                (mode=="independent" && Preferences.Load(root).Independent.Count!=0))
                                throw new Exception("stale process or unexpected shared session");
                            File.AppendAllText(report,"Running indicator appeared and cleared\nPASS\n");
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
                        if(!Highlighted(index) || !rows[index].OwnsSession || rows[0].OwnsSession)
                            throw new Exception("highlight did not move to the new account");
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
                            !Highlighted(0) || !rows[0].OwnsSession)
                            throw new Exception("source not intact");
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

    static int SharedFilesTest(Application app,Preferences opts,string root,string report)
    {
        opts.AutoSwitch=!opts.TerminalMode;
        opts.Folder="";
        var id=Guid.NewGuid();
        var directory=Directory.CreateDirectory(Path.Combine(opts.Profiles[0].Directory,"projects","sample"));
        var original=Path.Combine(directory.FullName,id+".jsonl");
        File.WriteAllText(original,JsonSerializer.Serialize(new {type="user",cwd=root,sessionId=id}));
        var second=Path.Combine(opts.Profiles[1].Directory,"projects","sample",id+".jsonl");
        var desktops=DesktopChecks.Setup(root,opts.Profiles);
        string card="local_"+Guid.NewGuid();
        string Record(DesktopProfile profile)=>Path.Combine(profile.Cards,card+".json");
        File.WriteAllText(Record(desktops[0]),JsonSerializer.Serialize(new{recordKind="ccd",sessionId=card,cliSessionId=id,cwd=root}));
        var window=new MainWindow(opts,false,root){ShowInTaskbar=false,ShowActivated=false,Opacity=0,
            TerminalStyle=ProcessWindowStyle.Hidden,DesktopExecutable=Environment.ProcessPath!};
        async Task Wait(Func<bool> condition,string message)
        {
            for(int i=0;i<90;i++){if(condition())return;await Task.Delay(100);}
            throw new Exception(message);
        }
        void Toggle(bool enabled)
        {
            window.Sharing.IsChecked=enabled;
            window.Sharing.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T match)yield return match;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var item in Find<T>(child))yield return item;
        }
        window.Loaded+=async (_,_)=>{
            try
            {
                var rows=window.Rows.Children.Cast<AccountRow>().ToArray();
                await Wait(()=>rows.All(r=>r.Who!=null && !r.Busy) && window.Sharing.IsEnabled,"no accounts");
                if(!opts.TerminalMode)
                {
                    Toggle(false);
                    await Wait(()=>window.Sharing.IsEnabled && !opts.SharingEnabled,"Desktop sharing still enabled");
                    if(!opts.Share || File.Exists(second) || !desktops.All(p=>File.Exists(Record(p))))
                        throw new Exception("Desktop toggle changed the terminal or removed records");
                    Toggle(true);
                    await Wait(()=>window.Sharing.IsEnabled && opts.SharingEnabled,"Desktop sync did not restart");
                    if(!desktops.All(p=>File.Exists(Record(p))) || !window.LinkStatus.Text.Contains("세션 1개 공유 중") ||
                        window.TerminalFolder.IsVisible || window.ConnectSession.IsVisible || window.SessionList.IsVisible)
                        throw new Exception("missing Desktop cards or terminal controls still visible");
                    rows[1].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(()=>!rows[1].Launching && File.Exists(Path.Combine(root,"desktop-open")),"Desktop launch failed");
                    if(opts.Folder!="" || opts.Conversations.Count!=0 || opts.Independent.Count!=0 ||
                       File.ReadAllText(Path.Combine(root,"desktop-open"))!="--user-data-dir="+desktops[1].Data)
                        throw new Exception("Desktop launched the wrong profile or prompted for a folder");
                    File.WriteAllText(report,"Desktop account B opened directly, no work folder, all Code records present\nPASS\n");
                    app.Shutdown(0);return;
                }
                if(!TranscriptLinks.SameFile(original,second) || opts.Folder!="" || opts.Conversations.Count!=0)
                    throw new Exception("sharing altered launch selection");
                Toggle(false);
                await Wait(()=>window.Sharing.IsEnabled && !File.Exists(second),"unlink failed");
                if(!File.Exists(original))throw new Exception("source lost");
                Toggle(true);
                await Wait(()=>window.Sharing.IsEnabled && File.Exists(second),"relink failed");
                _=window.Dispatcher.BeginInvoke(new Action(()=>{
                    var d=app.Windows.OfType<Dialog>().Single();
                    d.Opacity=0;
                    d.UpdateLayout();
                    var panel=(FrameworkElement)VisualTreeHelper.GetChild(d,0);
                    var image=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
                    image.Render(panel);
                    var png=new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using var stream=File.Create(Path.Combine(root,"sessions.png"));
                    png.Save(stream);
                    var picker=Find<ComboBox>(d).Last();
                    picker.SelectedIndex=1;
                    Find<Button>(d).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(d.IsVisible)d.DialogResult=false;
                }),System.Windows.Threading.DispatcherPriority.Loaded);
                window.ConnectSession.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(opts.Folder!=root || opts.Current()?.Id!=id || !rows[1].Resume || window.SessionList.SelectedIndex!=1)
                    throw new Exception("manual connection did not restore original project and ID");
                rows[1].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(()=>File.Exists(Path.Combine(root,"resumed")),"no resume");
                if(!rows[1].OwnsSession || opts.Current()?.RunningProfile!=opts.Profiles[1].Directory)
                    throw new Exception("wrong profile");
                File.WriteAllText(report,"Native links, sharing off/on, attach without folder dialog, resume from B\nPASS\n");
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
        static IEnumerable<T> Find<T>(DependencyObject parent) where T:DependencyObject
        {
            if(parent is T t)yield return t;
            foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                foreach(var item in Find<T>(child))yield return item;
        }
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
                                !Find<RadioButton>(dialog).Any();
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
                    bool normalDefault=false,modeVisible=false;
                    window.Dispatcher.BeginInvoke(new Action(()=>{
                        var dialog=app.Windows.OfType<Dialog>().Single();
                        dialog.Opacity=0;
                        var fields=Find<TextBox>(dialog).ToArray();
                        fields[0].Text="두 번째 계정";
                        var modes=Find<RadioButton>(dialog).Where(r=>r.GroupName=="LoginWindow").ToList();
                        var link=Find<CheckBox>(dialog).Single();
                        normalDefault=link.IsChecked==false && modes.Count==2 && modes[0].IsChecked==true &&
                            modes[1].IsChecked==false && Find<TextBlock>(dialog).Any(t=>t.Text.Contains("Google로 계속하기"));
                        if(choice==LoginMode.Private)modes[1].IsChecked=true;
                        if(choice==null)
                        {
                            link.IsChecked=true;
                            fields[1].Text=opts.Folder;
                        }
                        dialog.UpdateLayout();
                        modeVisible=modes.All(r=>r.IsVisible==choice.HasValue);
                        if(choice==LoginMode.Regular)Capture(dialog,"add-account.png");
                        Find<Button>(dialog).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }),System.Windows.Threading.DispatcherPriority.Loaded);
                    var profile=Dialog.Edit(window,opts,null,out var chosen);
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
                        var priority=Find<RadioButton>(dialog).Where(r=>r.GroupName=="SwitchPriority").ToList();
                        restored=priority.Count==2 && priority[opts.PreferSoonestReset ? 1 : 0].IsChecked==true;
                        foreach(var box in boxes)
                        {
                            if(!enabled && box!=boxes[0])continue;
                            box.IsChecked=enabled;
                            box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                        }
                        if(enabled && restored)priority[soonest ? 1 : 0].IsChecked=true;
                        if(enabled && soonest)Capture(dialog,"settings.png");
                        Find<Button>(dialog).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }),System.Windows.Threading.DispatcherPriority.Loaded);
                    window.Settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var read=Preferences.Load(opts.Folder);
                    if(!restored || read.AutoSwitch!=enabled || read.SwitchAccounts.Count!=3 ||
                        read.PreferSoonestReset!=soonest || !read.ShowRemainingTime ||
                        (enabled && !window.RelayText.Text.Contains(Ui.SwitchPriority(soonest))) ||
                        (window.RelayPanel.Visibility==Visibility.Visible)!=enabled)throw new Exception("settings not applied");
                }
                foreach(bool useTerminal in new[]{false,true})
                {
                    bool gated=false;
                    window.Dispatcher.BeginInvoke(new Action(()=>{
                        var dialog=app.Windows.OfType<Dialog>().Single();
                        dialog.Opacity=0;
                        var modes=Find<RadioButton>(dialog).Where(r=>r.GroupName=="LaunchMode").ToArray();
                        modes[useTerminal ? 1 : 0].IsChecked=true;
                        gated=Find<CheckBox>(dialog).First().IsEnabled==useTerminal;
                        if(!useTerminal)Capture(dialog,"desktop.png");
                        Find<Button>(dialog).Single(b=>b.IsDefault).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }),System.Windows.Threading.DispatcherPriority.Loaded);
                    window.Settings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var read=Preferences.Load(opts.Folder);
                    if(!gated || read.TerminalMode!=useTerminal || !read.AutoSwitch || read.SwitchAccounts.Count!=3 ||
                        RelayPolicy.Allowed(read,read.Profiles[0],Login("A"))!=useTerminal)throw new Exception("mode not applied");
                }
                File.WriteAllText(report,"PASS\n");app.Shutdown(0);
            }
            catch(Exception e){File.WriteAllText(report,e.ToString());app.Shutdown(1);}
        };
        return app.Run(window);
    }

    public static int MockCli(string root,string[] args)
    {
        string mode=Environment.GetEnvironmentVariable("RELAYDECK_SMOKE_MODE")!;
        string profile=Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")??"";
        if(args is ["--version"]){Console.WriteLine("2.1.310");return 0;}
        var name=Path.GetFileName(profile);
        var login=Login(name);
        if(args is ["auth","status"])
        {
            Console.WriteLine(JsonSerializer.Serialize(new {loggedIn=true,authMethod="claude.ai",configDirectory=profile,
                subscriptionType=login.Plan,email=login.Email,orgId=login.Organization}));
            return 0;
        }
        if(args.Contains("-p"))
        {
            Console.ReadLine();
            int used=(name=="A" && mode!="throttle") || mode=="empty" ? 100 : name=="C" ? 75 : 10;
            var reset=DateTimeOffset.UtcNow.AddMinutes(name=="C" ? 15 : 120);
            Console.WriteLine(JsonSerializer.Serialize(new {type="control_response",response=new {request_id="dashboard",
                subtype="success",response=new {rate_limits=new {five_hour=new {utilization=used,resets_at=reset}}}}}));
            return 0;
        }
        if(mode=="desktop")
        {
            if(args.Length!=1 || !args[0].StartsWith("--user-data-dir="))return 9;
            File.WriteAllText(Path.Combine(root,"desktop-open"),args[0]);
            return 0;
        }
        if(!Preferences.Same(root,Environment.CurrentDirectory))return 3;
        if(mode=="links" && name=="B" && args is ["--resume",var file])
        {
            var alias=Path.Combine(profile,"projects","sample",Path.GetFileName(file));
            if(!TranscriptLinks.SameFile(file,alias))return 8;
            File.WriteAllText(Path.Combine(root,"resumed"),"");
            Thread.Sleep(800);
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
            if(!sender.WaitForExit(4000) || sender.ExitCode!=0)
            {
                File.AppendAllText(Path.Combine(root,"result.log"),name+" test hook failed\n");
                throw new Exception("hook failed");
            }
        }
        Notify("SessionStart");
        Notify("UserPromptSubmit");
        File.WriteAllLines(path,[
            JsonSerializer.Serialize(new {type="user",sessionId=session}),
            JsonSerializer.Serialize(new {type="assistant",sessionId=session,uuid=Guid.NewGuid(),isApiErrorMessage=true,error="rate_limit"})]);
        Notify("StopFailure");
        File.WriteAllText(Path.Combine(root,"ready"),"");
        int ctrlD=0;
        for(int i=0;i<330;i++)
        {
            if(File.Exists(Path.Combine(root,"finished")))return 0;
            while(Console.KeyAvailable)
            {
                if(Console.ReadKey(true).KeyChar!='\u0004')return 6;
                if(++ctrlD==2){ File.WriteAllText(Path.Combine(root,"exit-request"),"");return 0; }
            }
            Thread.Sleep(100);
        }
        return 7;
    }
}
