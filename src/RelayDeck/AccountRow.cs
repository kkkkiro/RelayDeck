using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace RelayDeck;

internal static class Ui
{
    public static string SwitchPriority(bool soonest) => soonest ? "초기화가 빠른 순" : "잔여율이 높은 순";
    public static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);
        brush.Freeze();
        return brush;
    }
    public static TextBlock Text(string text, double size = 13, string color = "#18243C", bool bold = false) =>
        new() { Text = text, FontSize = size, Foreground = Brush(color),
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };

    public static Border Tag(string label, string ink, string paper) => new() {
        Background = Brush(paper), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 6, 2),
        VerticalAlignment = VerticalAlignment.Center, Child = Text(label, 12, ink, true) };
}

internal sealed class Strip(double remaining, string color) : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var gray = Ui.Brush("#E6EAF2");
        var ink = Ui.Brush(color);
        const int n = 20;
        var w = ActualWidth;
        if (w < 60) return;
        for (int i = 0; i < n; i++)
        {
            double x = Math.Round(w * i / n);
            double width = Math.Round(w * (i + 1) / n) - x - 2;
            dc.DrawRoundedRectangle(gray, null, new Rect(x, 0, width, ActualHeight), 1.6, 1.6);
            double amount = Math.Clamp(remaining / 5.0 - i, 0, 1);
            if (amount > 0) dc.DrawRoundedRectangle(ink, null, new Rect(x, 0, Math.Max(1, width * amount), ActualHeight), 1.6, 1.6);
        }
    }
}

internal sealed class AccountRow : Border
{
    public Profile Profile { get; set; }
    public Identity? Who { get; private set; }
    public List<WindowLimit> Limits { get; private set; } = [];
    public List<ResetGrant>? Grants { get; private set; }
    internal Action? ConnectResets;
    internal string? WebStatus;
    bool webStale;
    DateTimeOffset? desktopReading;
    internal DateTimeOffset? WebReading {get;private set;}
    readonly ContentControl resetReading=new() {HorizontalAlignment=HorizontalAlignment.Left,
        VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
    public DateTimeOffset? Checked { get; private set; }
    public string? Error { get; private set; }
    public bool NeedsLogin { get; private set; }
    public bool Busy { get; set; }
    public bool SigningIn { get; set; }
    public bool Launching { get; set; }
    public bool SessionBusy { get; set; }
    public bool OwnsSession { get; set; }
    public bool RunningInMode { get; set; }
    public bool TerminalMode { get; set; }
    public bool Resume { get; set; }
    public bool NoCli { get; set; }
    public bool Duplicate { get; set; }
    internal bool Recommended {get;set;}
    internal string? Forecast {get;set;}
    readonly StackPanel identity = new();
    readonly Grid columns = new();
    readonly Border indicator = new() { Width=4, Background=Ui.Brush("#119879"), CornerRadius=new CornerRadius(2),
        HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,12,0,12), IsHitTestVisible=false,
        Visibility=Visibility.Collapsed };
    readonly StackPanel[] gauges = [new(),new(),new()];
    public Button Run { get; } = new() { Height = 36, Width = 81, Padding = new Thickness(5,0,5,0) };
    public RadioButton MergeSessions {get;}=Mode("합치기","‘합치기’를 선택한 계정끼리 세션을 공유합니다.");
    public RadioButton AccountSessions {get;}=Mode("계정별","이 계정의 대화만 사용합니다.");
    static RadioButton Mode(string label,string hint)
    {
        var button=new RadioButton {Content=label,ToolTip=hint,Width=55,Height=26,FontSize=12};
        button.SetResourceReference(StyleProperty,"Mode");
        return button;
    }
    public Button More { get; } = new() { Height = 34, Width = 31, MinWidth = 30, Padding = new Thickness(0),
        Margin = new Thickness(4,0,0,0), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent,
        Content = Ui.Text("•••", 12, "#455976", true), ToolTip = "계정 메뉴" };
    readonly int palette;
    const string Sub = "#5A6A82";
    public AccountRow(Profile p, int index)
    {
        Profile = p;
        palette = index % 5;
        BorderBrush = Ui.Brush("#E7EAF1");
        BorderThickness = new Thickness(0, index == 0 ? 0 : 1, 0, 0);
        Background = Brushes.Transparent;
        MouseEnter += (_,_) => Highlight();
        MouseLeave += (_,_) => Highlight();
        MinHeight = 118;
        Child = columns;
        foreach (var weight in new []{1.23, 1.0, 1.0, 1.0}) columns.ColumnDefinitions.Add(new() { Width = new GridLength(weight, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new() { Width = new GridLength(150) });
        columns.ColumnDefinitions.Add(new() { Width = new GridLength(137) });
        identity.Margin = new Thickness(21, 15, 6, 15);
        identity.VerticalAlignment = VerticalAlignment.Center;
        columns.Children.Add(indicator);
        columns.Children.Add(identity);
        for (int i=0;i<3;i++)
        {
            var slot = gauges[i];
            slot.VerticalAlignment = VerticalAlignment.Center;
            slot.Margin = new Thickness(16,13,14,13);
            Grid.SetColumn(slot, i+1);
            columns.Children.Add(slot);
        }
        var actions=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,0,0)};
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        Grid.SetColumn(resetReading,4);
        columns.Children.Add(resetReading);
        Grid.SetColumn(actions,5);
        buttons.Children.Add(Run);
        ToolTipService.SetShowOnDisabled(Run,true);
        buttons.Children.Add(More);
        actions.Children.Add(buttons);
        var modes=new StackPanel {Orientation=Orientation.Horizontal};
        modes.Children.Add(MergeSessions);
        modes.Children.Add(AccountSessions);
        actions.Children.Add(new Border {Background=Ui.Brush("#EAF0F8"),CornerRadius=new CornerRadius(8),
            HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(3),Margin=new Thickness(0,7,0,0),Child=modes});
        columns.Children.Add(actions);
    }

    void Highlight()
    {
        bool running=RunningInMode;
        indicator.Visibility=running ? Visibility.Visible : Visibility.Collapsed;
        Background=running ? Ui.Brush(IsMouseOver ? "#E3F7F0" : "#EFFBF6") :
            IsMouseOver ? Ui.Brush("#F9FBFF") : Brushes.Transparent;
    }

    // Show fresh limits while the slower reset lookup continues. Reset readings stay untouched,
    // and the limits from before are kept so Update can still detect a usage drop or a new period.
    List<WindowLimit>? baseline;
    public bool Preview(Readout data, DateTimeOffset now)
    {
        if(Who==null || Who!=data.User || data.Error!=null || data.Limits.Count==0)return false;
        baseline??=Limits;
        Limits=data.Limits;
        Checked=now;
        Error=null;
        NeedsLogin=false;
        return true;
    }

    public void Update(Readout data, DateTimeOffset now)
    {
        var before=baseline??Limits;
        baseline=null;
        // Never carry a reading from one login to the next.
        bool keep = Who != null && Who.Email != "" && Who == data.User && data.Error != null;
        bool previousScreen=Who!=null && Who==data.User && desktopReading!=null && data.Grants==null &&
            (keep || (WebStatus==null && !before.Any(old=>data.Limits.Any(fresh=>old.Key==fresh.Key &&
                old.Name==fresh.Name && (old.Resets!=fresh.Resets || fresh.Used<old.Used)))));
        // A web reading survives a transient or unusable refresh, but never a new period,
        // a usage drop (a reset may have been spent) or an expired web login.
        bool previousWeb=Who!=null && Who==data.User && WebReading!=null && Grants!=null && data.Grants==null &&
            data.Error==null && WebStatus!=null && WebStatus!=ResetWeb.Reconnect &&
            !before.Any(old=>data.Limits.Any(fresh=>old.Key==fresh.Key && old.Name==fresh.Name &&
                (fresh.Used<old.Used || (old.Resets==null)!=(fresh.Resets==null) ||
                 (old.Resets is {} a && fresh.Resets is {} b && (a-b).Duration()>TimeSpan.FromMinutes(2)))));
        if(Who!=data.User && data.User==null)WebStatus=null;
        Who = data.User;
        Error = data.Error;
        NeedsLogin = data.LoginNeeded;
        webStale=previousWeb;
        if(!previousWeb && !previousScreen && (!keep || data.Grants!=null))
        {
            Grants=data.Grants;
            desktopReading=data.DesktopReading;
            WebReading=data.WebReading;
        }
        if (!keep)
        {
            Limits = data.Limits;
            Checked = data.Limits.Count > 0 ? now : null;
        }
    }

    void PaintResets(DateTimeOffset now,bool remaining,bool stale)
    {
        var inventory=Grants;
        stale|=webStale;
        var panel=new StackPanel {Width=129,Margin=new Thickness(0,7,0,7)};
        string tip;
        if(inventory==null)
        {
            panel.Children.Add(Ui.Text(Who==null ? "—" : Busy ? "조회 중…" : WebStatus??"정보 없음",13,Sub));
            tip=Who==null ? "로그인 후 확인할 수 있습니다." : (WebStatus switch {
                ResetWeb.Withheld=>"Claude 웹이 이번 응답에서 초기화권 목록을 제공하지 않았습니다. 보유 수량 0장을 뜻하지 않습니다.\n",
                ResetWeb.Mismatch=>"웹과 CLI의 주간 초기화 시각이 달라 값을 사용하지 않았습니다. 잠시 후 다시 조회하세요.\n",
                ResetWeb.Malformed=>"웹 응답 형식을 해석하지 못했습니다.\n",
                ResetWeb.Unavailable=>"웹 조회가 시간 안에 끝나지 않았거나 실패했습니다.\n",
                ResetWeb.Reconnect=>"전용 웹 로그인이 만료되었습니다. 계정 선택에서 다시 연결하세요.\n",
                _=>""})+"계정별로 한 번 인증하면 이후에는 자동 조회합니다. 일반 Chrome과 분리된 전용 창을 사용합니다.\nDesktop의 설정 → 사용량을 열어 놓고 새로고침해도 됩니다.";
            if(!Busy && Error==null && ResetWeb.Key(Profile,Who)!=null && ConnectResets!=null)
            {
                var connect=new Button {Content="계정 선택",FontSize=12,
                    Foreground=Ui.Brush("#244FCE"),Background=Ui.Brush("#EEF3FF"),BorderThickness=new Thickness(0),
                    Padding=new Thickness(8,4,8,4),Margin=new Thickness(0,5,0,0),HorizontalAlignment=HorizontalAlignment.Left};
                AutomationProperties.SetName(connect,Profile.Label+" 초기화권 계정 선택");
                connect.Click+=(_,_)=>ConnectResets?.Invoke();
                panel.Children.Add(connect);
            }
        }
        else
        {
            var active=inventory.Where(g=>g.Current(now)).OrderBy(g=>g.Ends??DateTimeOffset.MaxValue).ToArray();
            var groups=active.GroupBy(g=>g.Kind).ToArray();
            string total=active.Sum(g=>(long)g.Count)+"장"+(active.Any(g=>g.Estimated) ? " 추정" : "");
            tip="초기화권 "+total+(stale ? " · 이전 조회 값" : "");
            if(groups.Length==0)panel.Children.Add(Ui.Text("0장",20,Sub,true));
            if(groups.Length>1)panel.Children.Add(Ui.Text("총 "+total,13,Sub,true));
            foreach(var group in groups)
            {
                var (count,earliest)=ResetGrant.Summary(group,now);
                var heading=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,groups.Length>1 ? 4 : 0,0,1)};
                var (ink,paper)=group.Key switch {
                    "Fable"=>("#6941AC","#F0EAFF"),"전체"=>("#2352AA","#E8F0FF"),
                    "5시간"=>("#006657","#DDF6F0"),"주간"=>("#944809","#FFF0D9"),_=>(Sub,"#EDF1F7")};
                var tag=Ui.Tag(group.Key,ink,paper);
                tag.Margin=new Thickness(0,0,6,0);
                heading.Children.Add(tag);
                heading.Children.Add(Ui.Text(count+"장",groups.Length>1 ? 15 : 18,stale ? Sub : ink,true));
                if(group.Any(g=>g.Estimated))
                    heading.Children.Add(new TextBlock {Text=" 추정",Foreground=Ui.Brush(Sub),FontSize=11,VerticalAlignment=VerticalAlignment.Center});
                panel.Children.Add(heading);
                string caption=earliest is not {} end ? "만료 시각 미제공" : remaining ?
                    LimitTime.Duration(end,now,true) : LimitTime.Calendar(end,now)+" 만료";
                var expiry=Ui.Text(caption,12,earliest<=now.AddDays(1) ? "#A14916" : Sub);
                expiry.TextWrapping=TextWrapping.Wrap;
                panel.Children.Add(expiry);
                foreach(var g in group)
                    tip+="\n"+g.Kind+"  "+g.Count+"장"+(g.Estimated ? " 추정" : "")+"  ·  "+
                        (g.Ends is {} at ? at.LocalDateTime.ToString("yyyy-MM-dd HH:mm")+" 만료" : "만료 시각 미제공");
            }
            if(WebReading is {} web)
            {
                string seen=web.LocalDateTime.ToString(web.LocalDateTime.Date==now.LocalDateTime.Date ? "HH:mm:ss" : "M/d HH:mm");
                panel.Children.Add(Ui.Text((stale ? "이전 값 " : "웹 확인 ")+seen,11,Sub));
                if(webStale && WebStatus!=null)panel.Children.Add(Ui.Text(WebStatus,11,"#A14916"));
                tip+="\nClaude 웹 확인  "+web.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")+
                    (webStale ? "\n이번 조회 결과: "+WebStatus+" · 위 값은 마지막으로 확인된 값입니다." : "");
            }
            else if(desktopReading is {} observed)
            {
                string source="Desktop "+observed.LocalDateTime.ToString("M/d HH:mm");
                panel.Children.Add(Ui.Text(source,11,Sub));
                tip+="\n"+source+" 화면에서 마지막으로 확인한 값입니다.\nClaude 설정 → 사용량을 열고 RelayDeck을 새로고침하세요.";
            }
        }
        resetReading.Content=panel;
        resetReading.ToolTip=tip;
        AutomationProperties.SetName(resetReading,Profile.Label+" "+tip);
    }

    public void Paint(DateTimeOffset now, bool showRemaining, bool showUsed=false)
    {
        Highlight();
        identity.Children.Clear();
        string[] inks = ["#294FCE","#086F68","#8253B8","#AB5521","#366682"];
        string[] tints = ["#E7EDFF","#DDF6F0","#F0E9FF","#FEEBDB","#DFEFF8"];
        var top = new DockPanel();
        var marker = new Border { Background = Ui.Brush(tints[palette]), CornerRadius = new CornerRadius(7),
            Width = 29, Height = 29, Margin = new Thickness(0,0,8,0) };
        var letter = Ui.Text(System.Globalization.StringInfo.GetNextTextElement(Profile.Label).ToUpperInvariant(),14,inks[palette],true);
        letter.HorizontalAlignment = HorizontalAlignment.Center;
        marker.Child = letter;
        top.Children.Add(marker);
        if (Who != null)
        {
            var badge = Ui.Tag(Who.Label, "#405779", "#EBEFF6");
            DockPanel.SetDock(badge, Dock.Right);
            badge.Margin = new Thickness(4,0,0,0);
            top.Children.Add(badge);
        }
        var name = Ui.Text(Profile.Label, 16, bold:true);
        name.ToolTip = Profile.Label;
        top.Children.Add(name);
        identity.Children.Add(top);
        string line = Who?.Email is { Length: > 0 } address ? address :
            SigningIn ? "브라우저에서 로그인하세요" : Busy ? "계정을 확인하는 중" :
            NeedsLogin ? "로그인하지 않음" : Who != null ? "Claude 구독" : "연결 대기";
        var detail = Ui.Text(line, 13, "#435575");
        detail.Margin = new Thickness(0,5,0,0);
        detail.ToolTip = line + "\n" + Profile.Directory;
        identity.Children.Add(detail);
        bool stale = Error != null || NoCli;
        PaintResets(now,showRemaining,stale);
        string state = SigningIn ? "로그인 중…" : Launching ? "실행 준비 중…" :
            Busy ? "한도 확인 중…" : NoCli ? "CLI 경로를 설정하세요" :
            Error != null ? Error : Duplicate ? "같은 계정이 이미 연결됨" :
            Checked is { } t ? t.LocalDateTime.ToString("HH:mm:ss") + " 확인" : "조회 대기";
        if (stale && Checked != null) state = "이전 값 · " + Checked.Value.LocalDateTime.ToString("HH:mm") + " 확인";
        var status = Ui.Text(state,12, stale || Duplicate ? "#A14916" : Sub);
        status.ToolTip = Error ?? state;
        if (Error != null && Checked == null) { status.TextWrapping = TextWrapping.Wrap; status.MaxHeight = 38; }
        var footer=new DockPanel {Margin=new Thickness(0,4,0,0)};
        if(Recommended && !Busy && !SigningIn && !stale)
        {
            var tag=Ui.Tag("추천","#254BC4","#E7EDFF");
            tag.Margin=new Thickness(0,0,6,0);
            tag.ToolTip="최근 15분 안에 조회한 계정 중 5시간·주간 잔여율의 최솟값이 가장 높습니다. 같으면 먼저 초기화될 계정을 추천합니다.";
            footer.Children.Add(tag);
        }
        if(RunningInMode)
        {
            var badge=Ui.Tag("● 실행 중","#07644E","#C9F2E4");
            badge.Margin=new Thickness(0,0,8,0);
            string hint=Profile.Label+(TerminalMode ? " · Claude Code 터미널 실행 중" : " · Claude Desktop 실행 중");
            badge.ToolTip=hint;
            AutomationProperties.SetName(badge,hint);
            footer.Children.Add(badge);
        }
        footer.Children.Add(status);
        identity.Children.Add(footer);
        if(!stale && !Busy && !SigningIn && Forecast is {} estimate)
        {
            var trend=Ui.Text(estimate,12,"#395180");
            trend.ToolTip=estimate+"\n최근 1시간 안에 관측된 사용 속도를 기준으로 추정합니다.";
            identity.Children.Add(trend);
        }
        for (int i=0; i<3; i++)
        {
            var g = gauges[i];
            g.Children.Clear();
            string key = i==0 ? "session" : i==1 ? "week" : "model";
            var list = Limits.Where(v=>v.Key==key).ToList();
            if (list.Count==0)
            {
                var none = Ui.Text(Limits.Count == 0 ? "—" : "정보 없음",13,Sub);
                none.ToolTip = Limits.Count == 0 ? Error ?? "한도 데이터 대기 중" : "Claude Code가 이번 조회에 이 한도를 제공하지 않았습니다.";
                g.Children.Add(none);
            }
            foreach (var limit in list) g.Children.Add(MakeGauge(limit, now, stale, showRemaining, showUsed));
        }
        bool login = NeedsLogin;
        Run.Background = Ui.Brush(login ? "#294FCE" : "#EAF0FE");
        Run.BorderBrush = Ui.Brush(login ? "#294FCE" : "#D6E1FD");
        Run.Foreground = Ui.Brush(login ? "#FFFFFF" : "#2649BC");
        var launch = new StackPanel {Orientation=Orientation.Horizontal};
        if (!login && !SessionBusy)
            launch.Children.Add(new System.Windows.Shapes.Path { Data=Geometry.Parse("M1,1 L1,12 10,6.5 Z"),
                Fill=Run.Foreground, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(0,0,7,0) });
        string action=SigningIn ? "인증 중" : login ? "로그인" : Launching ? "준비 중" :
            OwnsSession ? "터미널" : Resume ? "이어서" : !TerminalMode && RunningInMode ? "새 창" : "실행";
        launch.Children.Add(new TextBlock {Text=action, FontWeight=FontWeights.Bold });
        Run.Content = launch;
        Run.ToolTip = login ? "일반 창에서 로그인 · 시크릿 창은 ••• 메뉴에서 선택" : SessionBusy ?
            (TerminalMode && Resume ? "현재 공유 세션의 터미널에서 먼저 /exit를 실행하세요." : "실행 준비 중입니다.") :
            Profile.Label + (Resume ? " 계정으로 선택한 대화 이어서 실행" : TerminalMode ? " 계정으로 새 터미널 실행" :
            " 계정으로 전환 · 기존 Desktop 종료 후 선택한 세션 모드로 열기");
        Run.IsEnabled = !NoCli && !SigningIn && !Launching && (login ? !Busy : Who != null && !SessionBusy);
        More.IsEnabled = !SigningIn && !Launching;
        AutomationProperties.SetName(Run, (string)Run.ToolTip);
        AutomationProperties.SetName(More, Profile.Label + " 계정 메뉴");
        AutomationProperties.SetName(MergeSessions,Profile.Label+" 세션 합치기");
        AutomationProperties.SetName(AccountSessions,Profile.Label+" 계정별 세션");
    }

    static FrameworkElement MakeGauge(WindowLimit v, DateTimeOffset now, bool stale, bool showRemaining, bool showUsed)
    {
        var box = new StackPanel { Margin = new Thickness(0,4,0,4) };
        bool expired = v.Expired(now);
        bool model = v.Key == "model";
        string ink = stale || expired ? "#6D778B" : v.Left <= 10 ? "#B43244" : v.Left <= 25 ? "#AD540E" : "#087460";
        string bar = stale ? "#9BA7BD" : v.Left <= 10 ? "#D84554" : v.Left <= 25 ? "#E88C32" : "#12A088";
        // Colours always follow what is left, so a nearly spent limit is red in either display.
        string left = expired ? "—" : showUsed ? v.UsedPercent : v.Percent;
        string reset = v.ResetText(now,showRemaining);
        string after = v.TimeLeft(now);
        var line = new DockPanel();
        var pct = Ui.Text(left,25,ink,true);
        pct.Margin = new Thickness(0,0,7,0);
        line.Children.Add(pct);
        line.LastChildFill=false;
        if (model || !showRemaining)
        {
            var hint = Ui.Text(model ? v.Name : after,12,Sub,model);
            DockPanel.SetDock(hint,Dock.Right);
            hint.Margin = new Thickness(0,5,1,0);
            line.Children.Add(hint);
        }
        box.Children.Add(line);
        box.Children.Add(new Strip(expired ? 0 : showUsed ? 100-v.Left : v.Left,bar){ Height=9, Margin=new Thickness(0,6,0,7) });
        var resetLabel=Ui.Text(reset,showRemaining ? 13 : 12,Sub);
        resetLabel.TextWrapping=TextWrapping.Wrap;
        box.Children.Add(resetLabel);
        string text = (v.Name=="" ? "" : v.Name+"\n") + (expired ? "재확인 필요" : showUsed ? "사용 "+left+" · 잔여 "+v.Percent : "잔여 "+left+" · 사용 "+v.UsedPercent) +
            (v.Resets is { } dt ? "\n" + dt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") + " 초기화" + (expired ? "" : " ("+after+")") : "") +
            (stale ? "\n마지막 확인 시점의 값입니다." : "");
        box.ToolTip=text;
        AutomationProperties.SetName(box,text);
        return box;
    }
}
