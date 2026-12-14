namespace RelayDeck;

public partial class MainWindow
{
    Task? linkTask;
    bool linking=>linkTask is { IsCompleted:false };
    bool? linked;
    bool linkedTerminal;
    List<DesktopProfile> desktopProfiles=[];
    HashSet<string> openDesktops=new(StringComparer.OrdinalIgnoreCase);
    string[] linkedRoots=[];
    DateTimeOffset nextLinkCheck;
    DateTimeOffset nextVerification;
    bool LinksCurrent()=>linked==settings.SharingEnabled && linkedTerminal==settings.TerminalMode &&
        linkedRoots.SequenceEqual(settings.Profiles.Select(p=>p.Directory),StringComparer.OrdinalIgnoreCase);

    async void SyncClick(object sender,System.Windows.RoutedEventArgs e)
    {
        LinkStatus.Text="Code 목록 확인 중…";
        await SyncLinks();
    }

    Task SyncLinks()
    {
        if(linking)return linkTask!;
        return linkTask=ApplyLinks();
    }

    async Task ApplyLinks()
    {
        Sharing.IsEnabled=false;
        RefreshCards.IsEnabled=false;
        try
        {
            do
            {
                var profiles=settings.Profiles.ToArray();
                bool enabled=settings.SharingEnabled;
                bool terminal=settings.TerminalMode;
                bool verify=!LinksCurrent() || Now>=nextVerification;
                if(!LinksCurrent())LinkStatus.Text=enabled ? "세션 연결 중…" : "공유 해제 중…";
                try
                {
                    var (result,desktops,cards)=await Task.Run(()=>
                    {
                        var links=terminal ? new TranscriptLinks(storageRoot).Sync(profiles,enabled,verify) : default;
                        var matched=terminal ? [] : DesktopProfile.Find(profiles,
                            testRoot==null ? null : Path.Combine(testRoot,"Desktop"),
                            testRoot==null ? null : Path.Combine(testRoot,"DesktopProfiles"));
                        var sessions=enabled && matched.Count>0 ?
                            desktopSessions.Sync(matched,token:closed.Token) : default;
                        return (links,matched,sessions);
                    });
                    if(closed.IsCancellationRequested)return;
                    desktopProfiles=desktops;
                    foreach(var row in accounts)
                    {
                        bool connected=desktops.Any(d=>Preferences.Same(d.Config,row.Profile.Directory));
                        if(row.DesktopConnected==connected)continue;
                        row.DesktopConnected=connected;
                        row.Paint(Now,settings.ShowRemainingTime);
                    }
                    if(verify)nextVerification=Now.AddMinutes(5);
                    LinkStatus.Text=result.Skipped>0 ? $"연결 확인 필요 {result.Skipped:N0}개" :
                        !enabled || profiles.Length<2 ? "" : $"● 세션 {result.Sessions:N0}개 공유 중";
                    LinkStatus.Foreground=Ui.Brush(result.Skipped>0 ? "#984C13" : "#087460");
                    LinkStatus.ToolTip=result.Skipped>0 ?
                        "같은 이름의 다른 대화, 권한 문제 또는 다른 드라이브의 파일은 변경하지 않았습니다." :
                        $"계정 {profiles.Length}개 · 동일한 원본을 가리키는 연결 {result.Links:N0}개\n로그인 정보, 설정, 메모리는 계정별로 유지됩니다.";
                    if(!terminal && enabled)
                    {
                        int matched=desktops.DistinctBy(d=>d.Data).Count();
                        bool incomplete=matched!=profiles.Length || cards.Errors>0 || cards.Pending>0 || result.Skipped>0;
                        LinkStatus.Text=matched!=profiles.Length ? $"Desktop 연결 {matched}/{profiles.Length}개" :
                            cards.Errors>0 || result.Skipped>0 ? $"연결 확인 필요 {cards.Errors+result.Skipped}개" :
                            cards.Pending>0 ? $"앱 종료 후 반영 · {cards.Pending:N0}건" :
                            matched<2 ? $"Code 세션 {cards.Total:N0}개" : $"● 계정 {matched}개 · 세션 {cards.Shared:N0}개 공유 중";
                        LinkStatus.Foreground=Ui.Brush(incomplete ? "#984C13" : "#087460");
                        LinkStatus.ToolTip=$"Desktop Code 탭 · 보관함 포함 {cards.Total:N0}개\n"+
                            "실행 중인 앱에는 쓰지 않습니다. 앱이 완전히 종료되면 목록을 다시 맞춥니다.\n"+
                            "계정과 조직이 일치하는 프로필만 연결합니다. 채팅, Cowork, 로그인과 권한 설정은 공유하지 않습니다.";
                    }
                }
                catch(Exception)
                {
                    LinkStatus.Text="세션 공유 확인 필요";
                    LinkStatus.Foreground=Ui.Brush("#984C13");
                    LinkStatus.ToolTip="세션 연결 상태를 확인할 수 없습니다. 설정 폴더와 저장 위치의 접근 권한을 확인하세요.";
                }
                linked=enabled;
                linkedTerminal=terminal;
                linkedRoots=profiles.Select(p=>p.Directory).ToArray();
                nextLinkCheck=Now.AddSeconds(terminal ? 5 : 15);
            }
            while(!closed.IsCancellationRequested && !LinksCurrent());
        }
        finally {Sharing.IsEnabled=!opening;RefreshCards.IsEnabled=settings.SharingEnabled && !opening;}
    }
}
