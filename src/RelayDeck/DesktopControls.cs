namespace RelayDeck;

public partial class MainWindow
{
    List<DesktopProfile> desktops=[];
    Task? desktopTask;
    bool Syncing=>desktopTask is {IsCompleted:false};
    DateTimeOffset nextDesktop;
    string desktopStatus="";
    Profile[] matchedProfiles=[];
    bool? sharingDesktop;
    bool MatchesCurrent()=>sharingDesktop==settings.Share && matchedProfiles.SequenceEqual(settings.Profiles);

    Task SyncDesktop()
    {
        if(Syncing)return desktopTask!;
        return desktopTask=RefreshDesktop();
    }

    async Task RefreshDesktop()
    {
        Sharing.IsEnabled=false;
        try
        {
            do
            {
                var profiles=settings.Profiles.ToArray();
                bool share=settings.Share;
                try
                {
                    var (matches,result)=await Task.Run(()=>
                    {
                        var list=DesktopProfile.Find(profiles,
                            testRoot==null ? null : Path.Combine(testRoot,"Desktop"),
                            testRoot==null ? null : Path.Combine(testRoot,"DesktopProfiles"));
                        return (list,share ? desktopSessions.Sync(list,token:closed.Token) : default);
                    });
                    if(closed.IsCancellationRequested)return;
                    desktops=matches;
                    int count=matches.DistinctBy(d=>d.Data,StringComparer.OrdinalIgnoreCase).Count();
                    desktopStatus=!share ? "Desktop Code 세션 동기화 꺼짐" :
                        count!=profiles.Length ? $"Desktop 연결 {count}/{profiles.Length}개 · 계정과 조직을 확인하세요." :
                        result.Errors>0 ? $"Desktop Code 세션 {result.Errors:N0}개 확인 필요" :
                        result.Pending>0 ? $"Desktop 종료 후 동기화 · {result.Pending:N0}건 대기" :
                        count<2 ? "Desktop 프로필을 2개 이상 연결하면 목록이 공유됩니다." :
                        $"Desktop Code · 세션 {result.Shared:N0}개 공유 중";
                }
                catch(OperationCanceledException) when(closed.IsCancellationRequested){return;}
                catch(Exception)
                {
                    desktops=[];
                    desktopStatus="Desktop 프로필과 세션 폴더 접근 권한을 확인하세요.";
                }
                matchedProfiles=profiles;
                sharingDesktop=share;
                nextDesktop=Now.AddSeconds(15);
                Sharing.ToolTip=desktopStatus+"\n열려 있는 Desktop 프로필은 완전히 종료된 뒤 반영됩니다.";
                if(settings.Current()==null)SessionHint.Text=desktopStatus;
            }
            while(!closed.IsCancellationRequested && !MatchesCurrent());
        }
        finally {Sharing.IsEnabled=!opening;}
    }

    async Task OpenDesktop(AccountRow row)
    {
        if(row.Who is not {} user || row.Launching || row.SigningIn || opening || !accounts.Contains(row))return;
        row.Launching=opening=true;
        Sessions();
        try
        {
            await SyncDesktop();
            if(closed.IsCancellationRequested || !accounts.Contains(row))return;
            var desktop=desktops.SingleOrDefault(d=>Preferences.Same(d.Config,row.Profile.Directory));
            if(desktop==null || row.Who!=user ||
                (Guid.TryParse(user.Organization,out var org) && desktop.Org!=org))
                throw new InvalidOperationException("계정과 조직이 일치하는 Claude Desktop 프로필을 확인할 수 없습니다. Desktop 로그인을 확인하세요.");
            desktop.Launch(user.Email,DesktopExecutable);
        }
        catch(InvalidOperationException ex){Warn(ex.Message);}
        catch {Warn("Claude Desktop을 열지 못했습니다. 앱 설치와 로그인 상태를 확인하세요.");}
        finally
        {
            row.Launching=opening=false;
            if(!closed.IsCancellationRequested)Sessions();
        }
    }
}
