namespace RelayDeck;

public partial class MainWindow
{
    Task? linkTask;
    bool linking=>linkTask is { IsCompleted:false };
    bool? linked;
    string[] linkedRoots=[];
    DateTimeOffset nextLinkCheck;
    DateTimeOffset nextVerification;
    bool LinksCurrent()=>linked==settings.Share &&
        linkedRoots.SequenceEqual(settings.Profiles.Select(p=>p.Directory),StringComparer.OrdinalIgnoreCase);

    Task SyncLinks()
    {
        if(linking)return linkTask!;
        return linkTask=ApplyLinks();
    }

    async Task ApplyLinks()
    {
        Sharing.IsEnabled=false;
        try
        {
            do
            {
                var profiles=settings.Profiles.ToArray();
                bool enabled=settings.Share;
                bool verify=!LinksCurrent() || Now>=nextVerification;
                if(!LinksCurrent())LinkStatus.Text=enabled ? "세션 연결 중…" : "공유 해제 중…";
                try
                {
                    var result=await Task.Run(()=>new TranscriptLinks(storageRoot).Sync(profiles,enabled,verify));
                    if(closed.IsCancellationRequested)return;
                    if(verify)nextVerification=Now.AddMinutes(5);
                    LinkStatus.Text=result.Skipped>0 ? $"연결 확인 필요 {result.Skipped:N0}개" :
                        !enabled || profiles.Length<2 ? "" : $"● 세션 {result.Sessions:N0}개 공유 중";
                    LinkStatus.Foreground=Ui.Brush(result.Skipped>0 ? "#984C13" : "#087460");
                    LinkStatus.ToolTip=result.Skipped>0 ?
                        "같은 이름의 다른 대화, 권한 문제 또는 다른 드라이브의 파일은 변경하지 않았습니다." :
                        $"계정 {profiles.Length}개 · 동일한 원본을 가리키는 연결 {result.Links:N0}개\n로그인 정보, 설정, 메모리는 계정별로 유지됩니다.";
                }
                catch(Exception)
                {
                    LinkStatus.Text="세션 공유 확인 필요";
                    LinkStatus.Foreground=Ui.Brush("#984C13");
                    LinkStatus.ToolTip="세션 연결 상태를 확인할 수 없습니다. 설정 폴더와 저장 위치의 접근 권한을 확인하세요.";
                }
                linked=enabled;
                linkedRoots=profiles.Select(p=>p.Directory).ToArray();
                nextLinkCheck=Now.AddSeconds(5);
            }
            while(!closed.IsCancellationRequested && !LinksCurrent());
        }
        finally {Sharing.IsEnabled=!opening;}
    }
}
