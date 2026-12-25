using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace RelayDeck;

public partial class MainWindow : Window
{
    readonly Preferences settings;
    readonly string storageRoot;
    internal string NewProfileDirectory()=>Path.Combine(storageRoot,"Profiles",Guid.NewGuid().ToString("N"));
    readonly List<AccountRow> accounts = [];
    readonly CancellationTokenSource closed = new();
    readonly SemaphoreSlim slots = new(2);
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly DispatcherTimer sessionClock = new() { Interval = TimeSpan.FromSeconds(1.5) };
    Claude? cli;
    internal string? DesktopExecutable { get; init; }
    readonly string? testRoot;
    readonly DesktopSessions desktopSessions;
    readonly UsageInsights insights;
    int active;
    bool updating;
    DateTimeOffset? last;
    DateTimeOffset nextRefresh = DateTimeOffset.MaxValue;
    DateTimeOffset? lastAttempt;
    bool saved = true;
    readonly double scale;
    static DateTimeOffset Now => DateTimeOffset.Now;
    public MainWindow() : this(Preferences.Open(Preferences.Root,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuotaDesk")),false) { }
    internal MainWindow(Preferences options, bool preview, string? dataRoot=null)
    {
        settings=options;
        settings.DesktopShare??=settings.Share;
        storageRoot=dataRoot??Preferences.Root;
        testRoot=dataRoot;
        desktopSessions=new(storageRoot);
        insights=new(preview && dataRoot==null ? Path.Combine(Path.GetTempPath(),"RelayDeck-preview-"+Guid.NewGuid().ToString("N")) : storageRoot);
        InitializeComponent();
        var area=SystemParameters.WorkArea;
        scale=preview ? 1 : Math.Min(1,Math.Min((area.Width-24)/970,(area.Height-55)/485));
        if(scale<1)
        {
            Dashboard.LayoutTransform=new ScaleTransform(scale,scale);
            MinWidth=940*scale;
            MinHeight=450*scale;
        }
        if(!preview) Width=Math.Min(Width,area.Width-12);
        foreach(var p in settings.Profiles) Insert(p);
        Fit(true);
        FolderLabel();
        Sessions();
        UpdateLabels(Now);
        if (preview) return;
        Loaded+=async (_,_)=>{
            if(sessionClock.IsEnabled)return;
            clock.Start();CheckSessions();sessionClock.Start();
            StartTray();
            ScheduleCleanup();
            if(testRoot==null){DesktopLinks.Refresh();_=CheckRelease(false);}
            if(settings.ApplyModelGuides)PrepareGuides();
            await Connect();
        };
        sessionClock.Tick+=(_,_)=>CheckSessions();
        Closed+=(_,_)=>{clock.Stop();sessionClock.Stop();closed.Cancel(); DisarmAll(); guideServer?.Dispose();};
        clock.Tick+=async (_,_)=>{
            var now=Now;
            Repaint();
            ScheduleCleanup();
            if(testRoot==null)_=FillGuidesWhenDue(now);
            if(settings.Interval==0 || updating || active!=0 || cli==null || connectingResets) return;
            bool expired=accounts.Any(r=>r.Limits.Any(v=>v.Expired(now)));
            if(now>=nextRefresh || (expired && lastAttempt is {} t && now-t>TimeSpan.FromMinutes(1))) await RefreshAll();
        };
        PreviewKeyDown+=async (_,e)=>{
            if(e.Key==Key.F5 && Refresh.IsEnabled) {e.Handled=true;await RefreshAll();}
        };
    }

    void Fit(bool initial)
    {
        bool relay=settings.AutoSwitch && settings.Profiles.Any(settings.MergeTerminal);
        double desired=Math.Min(SystemParameters.WorkArea.Height-16,(320+(settings.TerminalMode ? relay?96:56 : 0)+Math.Max(1,Math.Min(6, accounts.Count))*122)*scale+38);
        if(WindowState==WindowState.Normal && (initial||Height<desired))
        {
            Height=desired;
            if(!initial && IsVisible && Top+Height>SystemParameters.WorkArea.Bottom) Top=Math.Max(SystemParameters.WorkArea.Top,SystemParameters.WorkArea.Bottom-Height);
        }
    }
    void Insert(Profile p)
    {
        var r=new AccountRow(p,accounts.Count);
        r.MergeSessions.Click+=(_,_)=>SetSessionMode(r,true);
        r.AccountSessions.Click+=(_,_)=>SetSessionMode(r,false);
        r.Run.Click+=async (_,_)=>{
            if(r.NeedsLogin)await SignIn(r);
            else if(settings.TerminalMode)await LaunchTerminal(r);
            else await OpenDesktop(r);
        };
        r.More.Click+=(_,_)=>AccountMenu(r).IsOpen=true;
        r.ConnectResets=async ()=>await ChooseResetAccounts(r);
        r.Paint(Now,settings.ShowRemainingTime,settings.ShowUsed);
        accounts.Add(r);
        Rows.Children.Add(r);
    }
    internal ContextMenu AccountMenu(AccountRow r)
    {
        var m=new ContextMenu { PlacementTarget=r.More, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            FontSize=14, MinWidth=175 };
        void Item(string title, Action act, bool enabled=true,string? hint=null)
        {
            var opt=new MenuItem{Header=title,IsEnabled=enabled,Padding=new Thickness(6,6,12,6),ToolTip=hint};
            ToolTipService.SetShowOnDisabled(opt,true);
            opt.Click+=(_,_)=>act();
            m.Items.Add(opt);
        }
        bool ready=!connectingResets && !r.Busy && !r.SigningIn && !r.Launching && !switchingDesktop;
        if(!settings.TerminalMode)
        {
            Item("기존 창 유지하고 열기",async ()=>await OpenDesktop(r,keepOpen:true),
                ready && !opening && r.Who!=null && !r.RunningInMode,
                r.RunningInMode ? "이 계정의 Claude Desktop이 이미 열려 있습니다." :
                settings.MergeDesktop(r.Profile) ? "참여 계정의 Code 세션을 반영합니다. 같은 대화를 두 창에서 동시에 진행하지 마세요." :
                "기존 창은 유지하고 이 계정의 Code 세션만 표시합니다.");
            m.Items.Add(new Separator());
        }
        else if(!settings.MergeTerminal(r.Profile))
        {
            Item("이 계정 세션 이어가기…",async ()=>await LaunchTerminal(r,resumeAccount:true),
                ready && !opening && r.Who!=null && cli!=null,"현재 작업 폴더에서 이 계정에만 저장된 대화를 고릅니다.");
            m.Items.Add(new Separator());
        }
        Item("한도 새로고침",async ()=>await Fetch(r),ready && cli!=null);
        Item("사용량 추이…",()=>insights.Show(this,accounts.ToArray(),r));
        if(ResetWeb.Key(r.Profile,r.Who) is {} key)
        {
            bool linked=settings.ResetWebProfiles.Contains(key);
            Item(linked ? "초기화권 웹 다시 연결…" : "초기화권 자동 조회 연결…",
                async ()=>await ManageResets(r,false),ready && cli!=null && r.Error==null,
                "계정별로 한 번 연결하면 사용량 창을 직접 열지 않아도 됩니다.");
            if(linked)Item("초기화권 연결 해제…",async ()=>await ManageResets(r,true),ready);
        }
        bool canLogin=ready && cli!=null && !settings.Conversations.Any(s=>s.Pid>0 && s.RunningProfile==r.Profile.Directory);
        Item(r.Who!=null ? "다시 로그인…" : "로그인…",async ()=>await SignIn(r),canLogin);
        Item("시크릿 창에서 로그인…",async ()=>await SignIn(r,LoginMode.Private),canLogin);
        Item("계정 이름 변경…",()=>RenameAccount(r));
        m.Items.Add(new Separator());
        Item("목록에서 제거…",async ()=>{
            if(MessageBox.Show(this,"‘"+r.Profile.Label+"’ 계정을 목록에서 제거할까요?\n로그인과 대화 기록은 폴더에 남습니다.\n\n"+r.Profile.Directory,
                "계정 제거",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            if(ResetWeb.Key(r.Profile,r.Who) is {} key && settings.ResetWebProfiles.Contains(key))
                await ManageResets(r,true,removing:true);
            settings.SetMerge(r.Profile,true,false);
            settings.SetMerge(r.Profile,false,false);
            settings.Profiles.Remove(r.Profile);
            settings.SwitchAccounts.Remove(RelayPolicy.Key(r.Profile,r.Who));
            StopExcludedWatches();
            accounts.Remove(r);
            Rows.Children.Remove(r);
            Save();
            Sessions();
        },ready);
        return m;
    }

    internal void RenameAccount(AccountRow row)
    {
        var updated=Dialog.Edit(this,settings,row.Profile,out _);
        if(updated==null)return;
        foreach(var watch in watches.Values.Where(w=>w.Profile==row.Profile))watch.Profile=updated;
        settings.Profiles[accounts.IndexOf(row)]=updated;
        row.Profile=updated;
        Save();
        Sessions();
    }

    void Save()
    {
        try { settings.Save(storageRoot); saved=true; }
        catch { saved=false; DiagnosticsLog.Record(storageRoot,"settings","failed"); Warn("변경 사항을 저장할 수 없습니다. 다음 실행에 적용되지 않습니다.\n"+storageRoot); }
        UpdateLabels(Now);
    }

    void FolderLabel()
    {
        bool empty=string.IsNullOrEmpty(settings.Folder);
        Folder.Text=empty ? "실행할 프로젝트 폴더를 선택하세요" : settings.Folder;
        Folder.ToolTip=Folder.Text;
        ChooseFolder.Content=empty ? "폴더 선택" : "변경";
    }
    bool Pick()
    {
        string? dir=Dialog.Browse(this,settings.Folder,"Claude Code를 실행할 작업 폴더 선택");
        if(dir==null) return false;
        settings.Folder=dir;
        FolderLabel();
        Save();
        Sessions();
        return true;
    }

    void UsageHistoryClick(object sender,RoutedEventArgs e)=>insights.Show(this,accounts.ToArray());
    void Repaint(DateTimeOffset? at=null)
    {
        var now=at??Now;
        var best=insights.Recommend(accounts,now);
        foreach(var r in accounts)
        {
            r.Recommended=r==best;
            r.Forecast=insights.Forecast(r,now);
            r.Duplicate=r.Who is {Email.Length:>0} id && accounts.Any(a=>a!=r && a.Who==id);
            r.Paint(now,settings.ShowRemainingTime,settings.ShowUsed);
        }
        UpdateLabels(now);
    }
    void UpdateLabels(DateTimeOffset now)
    {
        UpdateRelay();
        CountLabel.Text=accounts.Count.ToString();
        Heading.Text=settings.ShowUsed ? "계정별 사용량" : "계정별 잔여 한도";
        Empty.Visibility=accounts.Count==0 ? Visibility.Visible : Visibility.Collapsed;
        LastUpdate.Text=updating||active>0 ? "계정 확인 중…" :
            last is { } t ? "최근 조회  " + t.LocalDateTime.ToString("HH:mm:ss") : "";
        bool processing=active!=0||updating;
        UpdateResetButton(processing);
        Refresh.IsEnabled=!processing && accounts.Count!=0;
        UsageHistory.IsEnabled=accounts.Count!=0;
        Settings.IsEnabled=!processing && !accounts.Any(r=>r.SigningIn||r.Launching);
        Add.IsEnabled=!updating && !opening;
        ClockLabel.Text="PC 현지 시각  " + now.LocalDateTime.ToString("M'/'d  HH:mm");
        IntervalLabel.Text=settings.Interval==0 ? "수동 새로고침" : settings.Interval+"분마다 자동 조회";
        string msg=!saved ? "설정을 저장하지 못했습니다. 폴더 접근 권한을 확인하세요." :
            otherSdkFolders!="" ? $"별도 Claude 작업이 {otherSdkFolders} 설정 폴더를 사용 중입니다. 이 계정의 한도가 줄어들 수 있습니다." :
            cli==null && !updating ? "Claude Code를 찾지 못했습니다. 위의 설정 버튼에서 claude.exe를 선택하세요." :
            settings.TerminalMode && settings.Folder.Length>0 && !Directory.Exists(settings.Folder) ? "작업 폴더를 찾을 수 없습니다. 다른 폴더를 선택하세요." :
            accounts.Any(r=>r.Error!=null && r.Checked!=null) ? "일부 계정을 새로 확인하지 못했습니다. 회색 막대는 마지막으로 확인된 값입니다." : "";
        NoticeText.Text=msg;
        Notice.Visibility=msg=="" ? Visibility.Collapsed : Visibility.Visible;
    }

    async Task Connect()
    {
        updating=true;
        UpdateLabels(Now);
        cli=Claude.Resolve(settings.Executable);
        if(cli!=null)cli=cli with {QueryFolder=Path.Combine(storageRoot,"Query")};
        string version="";
        if(cli!=null)
        {
            try { version=await cli.Version(closed.Token); }
            catch (Exception) { if(closed.IsCancellationRequested) return; }
        }
        cliVersion=version;
        CliLabel.Text=cli==null ? "Claude Code 미연결" : "Claude Code "+version;
        CliLabel.ToolTip=cli?.Script??cli?.Exe;
        CliDot.Fill=Ui.Brush(cli==null ? "#C86A14" : "#087460");
        foreach(var r in accounts) r.NoCli=cli==null;
        updating=false;
        Repaint();
        if(cli!=null) await RefreshAll();
    }

    async Task RefreshAll()
    {
        if(updating) return;
        if(sessionClock.IsEnabled)_=SyncDesktop();
        if(cli==null) {await Connect();return;}
        updating=true;
        lastAttempt=Now;
        UpdateLabels(Now);
        try
        {
            await Task.WhenAll(accounts.ToArray().Where(r=>!r.SigningIn && !r.Launching).Select(Fetch));
        }
        finally
        {
            nextRefresh=Now.AddMinutes(settings.Interval);
            updating=false;
            Repaint();
        }
    }

    async Task Fetch(AccountRow r)
    {
        if(cli==null || r.Busy || r.SigningIn || !accounts.Contains(r)) return;
        active++;
        r.Busy=true;
        r.Paint(Now,settings.ShowRemainingTime,settings.ShowUsed);
        UpdateLabels(Now);
        try
        {
            await slots.WaitAsync(closed.Token);
            try
            {
                var result=await cli.Fetch(r.Profile,closed.Token);
                r.WebStatus=null;
                // Limits come from the CLI alone. Do not make them wait for the reset lookup.
                if(result.Grants==null && accounts.Contains(r) && r.Preview(result,Now))
                {
                    r.Paint(Now,settings.ShowRemainingTime,settings.ShowUsed);
                    UpdateLabels(Now);
                }
                if((testRoot==null || TestResetPage!=null) && result.Grants==null && result.Error==null && result.User is {} user &&
                   ResetWeb.Key(r.Profile,user) is {} key && settings.ResetWebProfiles.Contains(key))
                {
                    var read=await ReadResetPage(key,user,result.Limits);
                    r.WebStatus=read.Status;
                    if(read.Grants!=null)result=result with {Grants=read.Grants,WebReading=Now};
                }
                if(testRoot==null && !switchingDesktop && result.Grants==null)
                    result=await DesktopResets.Supplement(r.Profile,result,closed.Token);
                if(!accounts.Contains(r)) return;
                r.Update(result,Now);
                RecordUsage(r);
                last=Now;
            }
            finally {slots.Release();}
        }
        catch(Exception) when(closed.IsCancellationRequested) { }
        finally
        {
            active--;
            r.Busy=false;
            if(!closed.IsCancellationRequested) Repaint();
        }
    }

    async Task SignIn(AccountRow r,LoginMode mode=LoginMode.Regular)
    {
        if(cli==null || r.Busy || r.SigningIn || r.Launching || !accounts.Contains(r)) return;
        if(r.Who!=null && MessageBox.Show(this,"이 설정 폴더의 로그인을 변경합니다.\n다른 계정을 추가하려면 ‘계정 추가’를 사용하세요.\n\n다시 로그인할까요?",
            "다시 로그인",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        r.SigningIn=true;
        r.Update(new(null,[]),Now);
        Repaint();
        try
        {
            if(!Directory.Exists(r.Profile.Directory)) { Warn("계정 설정 폴더를 찾지 못했습니다.");return; }
            var browser=LoginBrowser.Resolve(mode);
            string window=mode==LoginMode.Private ? "시크릿 창" : "일반 창";
            if(browser==null)
            {
                Warn($"{window}을 열 수 있는 Chrome 또는 Edge를 찾지 못했습니다. 브라우저 설치와 사용 가능 여부를 확인하세요.");
                return;
            }
            await cli.Login(r.Profile,browser.Open,
                ()=>Warn($"{window}을 열지 못했습니다. 로그인 터미널에 표시된 주소를 브라우저의 {window}에 붙여 넣어 주세요."),closed.Token);
        }
        catch(OperationCanceledException) { return; }
        catch { Warn("로그인 창을 열지 못했습니다. 설정에서 Claude Code 경로를 확인하세요."); }
        finally
        {
            r.SigningIn=false;
            if(!closed.IsCancellationRequested) await Fetch(r);
        }
    }

    internal async Task LaunchTerminal(AccountRow r,bool resumeAccount=false)
    {
        if(!settings.TerminalMode || cli==null || r.Launching || r.SigningIn || r.Who==null || opening ||
            (resumeAccount && settings.MergeTerminal(r.Profile))) return;
        var intended=r.Who;
        if(!Directory.Exists(settings.Folder) && !Pick()) return;
        if(!accounts.Contains(r)) return;
        r.Launching=true;
        opening=true;
        Sessions();
        try
        {
            var local=resumeAccount ? Dialog.PickAccountSession(this,settings,r.Profile) : null;
            if(resumeAccount && local==null)return;
            var auth=await cli.Check(r.Profile,closed.Token);
            if(auth.User==null || auth.User!=intended || auth.User!=r.Who)
            {
                r.Update(auth,Now);
                Warn("계정의 로그인 상태가 바뀌었습니다. 새로 확인한 계정을 확인한 뒤 다시 실행하세요.");
                await Fetch(r);
                return;
            }
            StartTerminal(r,local);
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested) { }
        catch(Exception ex) when (ex is FileNotFoundException or InvalidDataException or InvalidOperationException)
        { DiagnosticsLog.Record(storageRoot,"terminal","blocked"); Warn(ex.Message); }
        catch { DiagnosticsLog.Record(storageRoot,"terminal","launch-failed"); Warn("Claude Code를 실행하지 못했습니다. 계정, 작업 폴더 및 CLI 경로를 확인하세요."); }
        finally
        {
            r.Launching=false;
            opening=false;
            if(!closed.IsCancellationRequested) Sessions();
        }
    }
    void Warn(string message) => MessageBox.Show(this,message,"RelayDeck",MessageBoxButton.OK,MessageBoxImage.Warning);
    async void RefreshClick(object sender,RoutedEventArgs e) => await RefreshAll();
    void ChooseClick(object sender,RoutedEventArgs e) => Pick();
    async void SettingsClick(object sender,RoutedEventArgs e)
    {
        if(watches.Values.Any(w=>w.Pending))CancelRelayClick(sender,e);
        string previousPath=settings.Executable;
        int previousInterval=settings.Interval;
        if(!Dialog.Configure(this,settings,cli,accounts)) return;
        if(previousPath!=settings.Executable || !settings.AutoSwitch)DisarmAll();
        else CancelTransfers();
        relayMessage="";
        if(settings.ApplyModelGuides)PrepareGuides();
        Save();
        ConfigureTray();
        ScheduleCleanup(force:true);
        Sessions();
        Fit(false);
        if(cli==null || previousPath!=settings.Executable) await Connect();
        else if(previousInterval!=settings.Interval) nextRefresh=Now.AddMinutes(settings.Interval);
    }
    async void AddClick(object sender,RoutedEventArgs e)
    {
        var p=Dialog.Edit(this,settings,null,out var loginMode);
        if(p==null) return;
        settings.Profiles.Add(p);
        // Adding a profile must not start copying its sessions before a choice is made.
        settings.SetMerge(p,false,false);
        settings.SetMerge(p,true,false);
        Insert(p);
        var row=accounts[^1];
        row.NoCli=cli==null;
        Fit(false);
        Save();
        Sessions();
        Scroller.ScrollToBottom();
        if(cli==null) { SettingsClick(sender,e); return; }
        await Fetch(row);
        if(row.NeedsLogin && !closed.IsCancellationRequested && loginMode is {} mode)
            await SignIn(row,mode);
    }
    void ScrollChanged(object sender,ScrollChangedEventArgs e)
    {
        Headings.Margin=new Thickness(0,0,Scroller.ComputedVerticalScrollBarVisibility==Visibility.Visible ? SystemParameters.VerticalScrollBarWidth : 0,0);
    }
    internal void Preview(Readout[] readouts, DateTimeOffset t,string? desktop=null)
    {
        if(desktop!=null)openDesktops.Add(desktop);
        UpdateActivity();
        cli=new Claude("claude.exe");
        last=t;
        for(int i=0;i<readouts.Length;i++)accounts[i].Update(readouts[i],t);
        Repaint(t);
        Notice.Visibility=Visibility.Collapsed;
        CliLabel.Text="Claude Code 2.1.310";
        LastUpdate.Text="예시 데이터    ·    최근 조회  "+t.LocalDateTime.ToString("HH:mm:ss");
    }
}
