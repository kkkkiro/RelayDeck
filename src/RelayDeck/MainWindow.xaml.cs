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
    readonly DesktopSessions desktopSessions;
    readonly string? testRoot;
    internal string? DesktopExecutable { get; init; }
    internal string NewProfileDirectory()=>Path.Combine(storageRoot,"Profiles",Guid.NewGuid().ToString("N"));
    readonly List<AccountRow> accounts = [];
    readonly CancellationTokenSource closed = new();
    readonly SemaphoreSlim slots = new(2);
    readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly DispatcherTimer sessionClock = new() { Interval = TimeSpan.FromSeconds(1.5) };
    Claude? cli;
    internal System.Diagnostics.ProcessWindowStyle TerminalStyle { get; init; }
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
        storageRoot=dataRoot??Preferences.Root;
        testRoot=dataRoot;
        desktopSessions=new(storageRoot);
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
        Loaded+=async (_,_)=>{clock.Start();sessionClock.Start();CheckSessions();await Connect();};
        sessionClock.Tick+=(_,_)=>CheckSessions();
        Closed+=(_,_)=>{clock.Stop();sessionClock.Stop();closed.Cancel(); DisarmAll();};
        clock.Tick+=async (_,_)=>{
            var now=Now;
            foreach(var r in accounts) r.Paint(now,settings.ShowRemainingTime);
            UpdateLabels(now);
            if(settings.Interval==0 || updating || active!=0 || cli==null) return;
            bool expired=accounts.Any(r=>r.Limits.Any(v=>v.Expired(now)));
            if(now>=nextRefresh || (expired && lastAttempt is {} t && now-t>TimeSpan.FromMinutes(1))) await RefreshAll();
        };
        PreviewKeyDown+=async (_,e)=>{
            if(e.Key==Key.F5 && Refresh.IsEnabled) {e.Handled=true;await RefreshAll();}
        };
    }

    void Fit(bool initial)
    {
        double desired=Math.Min(SystemParameters.WorkArea.Height-16,(376+(settings.TerminalMode ? settings.AutoSwitch?40:0 : -48)+Math.Max(1,Math.Min(6, accounts.Count))*122)*scale+38);
        if(WindowState==WindowState.Normal && (initial||Height<desired))
        {
            Height=desired;
            if(!initial && IsVisible && Top+Height>SystemParameters.WorkArea.Bottom) Top=Math.Max(SystemParameters.WorkArea.Top,SystemParameters.WorkArea.Bottom-Height);
        }
    }
    void Insert(Profile p)
    {
        var r=new AccountRow(p,accounts.Count);
        r.Run.Click+=async (_,_)=>{ if(r.NeedsLogin && !r.OpenDesktop) await SignIn(r); else await Launch(r); };
        r.More.Click+=(_,_)=>Menu(r);
        r.Paint(Now,settings.ShowRemainingTime);
        accounts.Add(r);
        Rows.Children.Add(r);
    }
    void Menu(AccountRow r)
    {
        var m=new ContextMenu { PlacementTarget=r.More, Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,
            FontSize=14, MinWidth=175 };
        void Item(string title, Action act, bool enabled=true)
        {
            var opt=new MenuItem{Header=title,IsEnabled=enabled,Padding=new Thickness(6,6,12,6)};
            opt.Click+=(_,_)=>act();
            m.Items.Add(opt);
        }
        bool ready=!r.Busy && !r.SigningIn && !r.Launching;
        Item("한도 새로고침",async ()=>await Fetch(r),ready && cli!=null);
        bool canLogin=ready && cli!=null && !settings.Conversations.Any(s=>s.Pid>0 && s.RunningProfile==r.Profile.Directory);
        Item(r.Who!=null ? "다시 로그인…" : "로그인…",async ()=>await SignIn(r),canLogin);
        Item("시크릿 창에서 로그인…",async ()=>await SignIn(r,LoginMode.Private),canLogin);
        Item("계정 이름 변경…",()=>RenameAccount(r));
        m.Items.Add(new Separator());
        Item("목록에서 제거…",()=>{
            if(MessageBox.Show(this,"‘"+r.Profile.Label+"’ 계정을 목록에서 제거할까요?\n로그인과 대화 기록은 폴더에 남습니다.\n\n"+r.Profile.Directory,
                "계정 제거",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            settings.Profiles.Remove(r.Profile);
            settings.SwitchAccounts.Remove(RelayPolicy.Key(r.Profile,r.Who));
            foreach(var w in watches.Values.Where(w=>w.Profile==r.Profile).ToArray())Disarm(w.Session.Id);
            accounts.Remove(r);
            Rows.Children.Remove(r);
            Save();
            Sessions();
        },ready);
        m.IsOpen=true;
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
        catch { saved=false; Warn("변경 사항을 저장할 수 없습니다. 다음 실행에 적용되지 않습니다.\n"+storageRoot); }
        UpdateLabels(Now);
    }

    void FolderLabel()
    {
        bool empty=string.IsNullOrEmpty(settings.Folder);
        Folder.Text=empty ? "새 작업은 폴더 선택 · 이어갈 대화는 기존 세션 연결" : settings.Folder;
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

    void Repaint()
    {
        var now=Now;
        foreach(var r in accounts)
        {
            r.Duplicate=r.Who is {Email.Length:>0} id && accounts.Any(a=>a!=r && a.Who==id);
            r.Paint(now,settings.ShowRemainingTime);
        }
        UpdateLabels(now);
    }
    void UpdateLabels(DateTimeOffset now)
    {
        UpdateRelay();
        CountLabel.Text=accounts.Count.ToString();
        Empty.Visibility=accounts.Count==0 ? Visibility.Visible : Visibility.Collapsed;
        LastUpdate.Text=updating||active>0 ? "계정 확인 중…" :
            last is { } t ? "최근 조회  " + t.LocalDateTime.ToString("HH:mm:ss") : "";
        bool processing=active!=0||updating;
        Refresh.IsEnabled=!processing && accounts.Count!=0;
        Settings.IsEnabled=!processing && !accounts.Any(r=>r.SigningIn||r.Launching);
        Add.IsEnabled=!updating && !opening;
        ClockLabel.Text="PC 현지 시각  " + now.LocalDateTime.ToString("M'/'d  HH:mm");
        IntervalLabel.Text=settings.Interval==0 ? "수동 새로고침" : settings.Interval+"분마다 자동 조회";
        string msg=!saved ? "설정을 저장하지 못했습니다. 폴더 접근 권한을 확인하세요." :
            cli==null && !updating ? "한도 조회용 CLI를 찾지 못했습니다. 설정에서 claude.exe를 선택하세요." :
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
        if(cli!=null)cli=cli with {QueryFolder=Path.Combine(storageRoot,"Query"),TerminalStyle=TerminalStyle};
        string version="";
        if(cli!=null)
        {
            try { version=await cli.Version(closed.Token); }
            catch (Exception) { if(closed.IsCancellationRequested) return; }
        }
        CliLabel.Text=cli==null ? "한도 조회 미연결" : "한도 조회 연결됨";
        CliLabel.ToolTip="Claude Code "+version+"\n"+(cli?.Script??cli?.Exe);
        CliDot.Fill=Ui.Brush(cli==null ? "#C86A14" : "#087460");
        foreach(var r in accounts) r.NoCli=cli==null;
        updating=false;
        Repaint();
        if(cli!=null) await RefreshAll();
    }

    async Task RefreshAll()
    {
        if(updating) return;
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
        r.Paint(Now,settings.ShowRemainingTime);
        UpdateLabels(Now);
        try
        {
            await slots.WaitAsync(closed.Token);
            try
            {
                var result=await cli.Fetch(r.Profile,closed.Token);
                if(!accounts.Contains(r)) return;
                r.Update(result,Now);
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
                ()=>Warn($"{window}에서 로그인을 완료하지 못했습니다. 브라우저와 Claude Code를 확인하고 다시 로그인하세요."),closed.Token);
        }
        catch(OperationCanceledException) { return; }
        catch { Warn("로그인 창을 열지 못했습니다. 설정에서 Claude Code 경로를 확인하세요."); }
        finally
        {
            r.SigningIn=false;
            if(!closed.IsCancellationRequested) await Fetch(r);
        }
    }

    async Task Launch(AccountRow r)
    {
        if(r.Launching || r.SigningIn || opening || settings.TerminalMode && (cli==null || r.Who==null)) return;
        var intended=r.Who;
        if(!accounts.Contains(r) || r.SessionBusy) return;
        if(settings.TerminalMode && !Directory.Exists(settings.Folder))
        {
            SessionHint.Text="새 작업은 ‘폴더 선택’, 기존 대화는 ‘기존 세션 연결’을 누르세요.";
            ChooseFolder.Focus();
            return;
        }
        r.Launching=true;
        opening=true;
        Sessions();
        try
        {
            await SyncLinks();
            if(closed.IsCancellationRequested)return;
            if(!settings.TerminalMode)
            {
                var profile=desktopProfiles.SingleOrDefault(p=>Preferences.Same(p.Config,r.Profile.Directory));
                if(profile==null)throw new InvalidOperationException("이 계정과 일치하는 Claude Desktop 프로필을 찾지 못했습니다. Desktop의 계정과 조직을 확인하세요.");
                profile.Launch(intended?.Email??"",DesktopExecutable);
                return;
            }
            var auth=await cli!.Check(r.Profile,closed.Token);
            if(auth.User==null || auth.User!=intended || auth.User!=r.Who)
            {
                r.Update(auth,Now);
                Warn("계정의 로그인 상태가 바뀌었습니다. 새로 확인한 계정을 확인한 뒤 다시 실행하세요.");
                await Fetch(r);
                return;
            }
            StartSession(r);
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested) { }
        catch(Exception ex) when (ex is FileNotFoundException or InvalidDataException or InvalidOperationException)
        { Warn(ex.Message); }
        catch { Warn(settings.TerminalMode ? "Claude Code를 실행하지 못했습니다. 계정, 작업 폴더 및 CLI 경로를 확인하세요." : "Claude Desktop 앱을 열지 못했습니다. 설치 상태를 확인하세요."); }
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
        if(previousPath!=settings.Executable || !settings.TerminalMode || !settings.AutoSwitch)DisarmAll();
        else CancelTransfers();
        relayMessage="";
        Save();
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
    internal void Preview(Readout[] readouts, DateTimeOffset t)
    {
        cli=new Claude("claude.exe");
        last=t;
        for(int i=0;i<readouts.Length;i++) {accounts[i].Update(readouts[i],t);accounts[i].Paint(t,settings.ShowRemainingTime);}
        UpdateLabels(t);
        Notice.Visibility=Visibility.Collapsed;
        CliLabel.Text="한도 조회 연결됨";
        LastUpdate.Text="예시 데이터    ·    최근 조회  "+t.LocalDateTime.ToString("HH:mm:ss");
    }
}
