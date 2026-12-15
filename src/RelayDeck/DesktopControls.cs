namespace RelayDeck;

public partial class MainWindow
{
    Task? desktopTask;
    bool Syncing=>desktopTask is {IsCompleted:false};
    DateTimeOffset nextDesktop;
    string desktopStatus="";
    Profile[] matchedProfiles=[];
    bool? sharingDesktop;
    bool switchingDesktop;
    bool DesktopSharing=>settings.DesktopShare??settings.Share;
    bool MatchesCurrent()=>sharingDesktop==DesktopSharing && matchedProfiles.SequenceEqual(settings.Profiles);
    List<DesktopProfile> FindDesktops(Profile[] profiles,bool requireCards=true)=>DesktopProfile.Find(profiles,
        testRoot==null ? null : Path.Combine(testRoot,"Desktop"),
        testRoot==null ? null : Path.Combine(testRoot,"DesktopProfiles"),requireCards);

    Task SyncDesktop()
    {
        if(settings.TerminalMode || Syncing || switchingDesktop)return desktopTask??Task.CompletedTask;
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
                bool share=DesktopSharing;
                try
                {
                    var (matches,result)=await Task.Run(()=>
                    {
                        var list=FindDesktops(profiles);
                        // Check the underlying files once at launch, not on every sidebar poll.
                        return (list,share ? desktopSessions.Sync(list,token:closed.Token,includeTranscripts:false) : default);
                    });
                    if(closed.IsCancellationRequested)return;
                    int count=matches.DistinctBy(d=>d.Data,StringComparer.OrdinalIgnoreCase).Count();
                    desktopStatus=!share ? "Desktop Code 세션 동기화 꺼짐" :
                        count!=profiles.Length ? $"Desktop 연결 {count}/{profiles.Length}개 · 계정과 조직을 확인하세요." :
                        result.Conflicts>0 ? $"Desktop Code 세션 {result.Conflicts:N0}개에서 대화 기록 충돌" :
                        result.Errors>0 ? $"Desktop Code 세션 {result.Errors:N0}개 확인 필요" :
                        result.Pending>0 ? $"Desktop 종료 후 동기화 · {result.Pending:N0}건 대기" :
                        count<2 ? "Desktop 프로필을 2개 이상 연결하면 목록이 공유됩니다." :
                        $"Desktop Code · 세션 {result.Shared:N0}개 공유 중";
                }
                catch(OperationCanceledException) when(closed.IsCancellationRequested){return;}
                catch(Exception)
                {
                    desktopStatus="Desktop 프로필과 세션 폴더 접근 권한을 확인하세요.";
                }
                matchedProfiles=profiles;
                sharingDesktop=share;
                nextDesktop=Now.AddSeconds(15);
                if(settings.TerminalMode)return;
                Sharing.ToolTip=desktopStatus+"\n열려 있는 Desktop 프로필은 완전히 종료된 뒤 반영됩니다.";
                SessionHint.Text=desktopStatus;
            }
            while(!closed.IsCancellationRequested && !MatchesCurrent());
        }
        finally {Sharing.IsEnabled=!opening;}
    }

    async Task OpenDesktop(AccountRow row,bool keepOpen=false)
    {
        if(settings.TerminalMode || row.Who is not {} user || row.Launching || row.SigningIn || opening || !accounts.Contains(row))return;
        row.Launching=opening=switchingDesktop=true;
        Sessions();
        try
        {
            if(desktopTask!=null)await desktopTask;
            if(closed.IsCancellationRequested || !accounts.Contains(row))return;
            var token=closed.Token;
            var profiles=settings.Profiles.ToArray();
            bool share=DesktopSharing;
            SessionHint.Text="Desktop 계정 확인 중…";
            var matches=await Task.Run(()=>FindDesktops(profiles),token);
            var desktop=matches.SingleOrDefault(d=>Preferences.Same(d.Config,row.Profile.Directory));
            if(desktop==null || cli==null || string.IsNullOrWhiteSpace(user.Email) || row.Who!=user || !desktop.Matches(user.Email) ||
                (Guid.TryParse(user.Organization,out var org) && desktop.Org!=org))
                throw new InvalidOperationException("계정과 조직이 일치하는 Claude Desktop 프로필을 확인할 수 없습니다. Desktop 로그인을 확인하세요.");
            // The dashboard may still show a cached login. Recheck the exact CLI
            // configuration before closing a window or sharing any session.
            var current=await cli.Check(row.Profile,token);
            if(current.User!=user || !desktop.Matches(user.Email))
                throw new InvalidOperationException("선택한 계정의 Claude Code 로그인이 바뀌었습니다. 한도를 새로고침하고 계정을 확인하세요.");
            var targets=matches.DistinctBy(d=>d.Data,StringComparer.OrdinalIgnoreCase).ToArray();
            if(targets.Length!=profiles.Length)
                throw new InvalidOperationException("모든 계정의 Desktop 프로필을 확인하지 못했습니다. 기존 창을 유지합니다.");
            string app=desktop.LaunchOptions(DesktopExecutable).FileName;
            void Validate()
            {
                token.ThrowIfCancellationRequested();
                if(keepOpen && desktop.Open)
                    throw new InvalidOperationException("선택한 계정의 Claude Desktop이 이미 열려 있습니다. 기존 창을 유지합니다.");
                if(row.Who!=user || !profiles.SequenceEqual(settings.Profiles) || DesktopSharing!=share ||
                    !targets.All(d=>d.Matches() && d.Ordinary()))
                    throw new InvalidOperationException("계정 또는 공유 설정이 변경되어 전환을 중단했습니다.");
            }
            Validate();
            if(!keepOpen && targets.Any(d=>d.Open))
            {
                if(SessionActivity.Discover(profiles).Any(s=>s.Desktop && s.Working) &&
                    System.Windows.MessageBox.Show(this,"진행 중인 Desktop 작업이 중단될 수 있습니다. 기존 앱을 종료하고 계정을 전환할까요?",
                    "Claude Desktop",System.Windows.MessageBoxButton.YesNo,System.Windows.MessageBoxImage.Warning,
                    System.Windows.MessageBoxResult.No)!=System.Windows.MessageBoxResult.Yes)return;
                SessionHint.Text="기존 Claude Desktop 종료 중…";
                await Task.Run(()=>DesktopExit.Close(targets,app,false,token),token);
                Validate();
                if(targets.Any(d=>d.Open))
                {
                    if(DesktopExecutable!=null)throw new InvalidOperationException("Test owner did not exit.");
                    if(System.Windows.MessageBox.Show(this,"기존 Desktop이 종료되지 않았습니다. 강제 종료하면 저장하지 않은 입력과 실행 중인 작업이 사라질 수 있습니다. 강제 종료 후 전환할까요?",
                        "Claude Desktop",System.Windows.MessageBoxButton.YesNo,System.Windows.MessageBoxImage.Warning,
                        System.Windows.MessageBoxResult.No)!=System.Windows.MessageBoxResult.Yes)return;
                    await Task.Run(()=>DesktopExit.Close(targets,app,true,token),token);
                }
            }
            Validate();
            if(!keepOpen && targets.Any(d=>d.Open))throw new InvalidOperationException("기존 Desktop이 열려 있어 전환을 중단했습니다.");
            if(share)
            {
                SessionHint.Text=keepOpen ? "선택한 계정에 저장된 Code 세션 반영 중…" : "Desktop Code 전체 세션 동기화 중…";
                var result=await Task.Run(()=>
                {
                    // Re-read and verify persisted records before launch. Open profiles remain read-only.
                    var sync=new DesktopSessions(storageRoot);
                    var destination=keepOpen ? desktop : null;
                    var written=sync.Sync(targets,token:token,destination:destination);
                    if(written.Errors!=0 || written.Pending!=0)return written;
                    return sync.Sync(targets,false,token,destination);
                },token);
                if(result.Conflicts!=0)
                    throw new InvalidOperationException($"세션 {result.Conflicts:N0}개에서 이전 대화와 새 대화의 연결을 확인할 수 없습니다. 해당 기록을 덮어쓰지 않고 계정 전환을 중단했습니다.");
                if(result.Pending!=0 || result.Errors!=0 || result.Shared!=result.Total)
                    throw new InvalidOperationException($"세션 동기화가 끝나지 않아 계정 전환을 중단했습니다.\n완료 {result.Shared:N0}/{result.Total:N0}개 · 대기 {result.Pending:N0}건 · 오류 {result.Errors:N0}건");
                desktopStatus=keepOpen ? $"{row.Profile.Label} · 저장된 세션 {result.Shared:N0}개 반영 완료" :
                    $"Desktop Code · 세션 {result.Shared:N0}개 공유 중";
            }
            Validate();
            if(!keepOpen && targets.Any(d=>d.Open))throw new InvalidOperationException("다른 Desktop이 다시 열려 전환을 중단했습니다.");
            SessionHint.Text=row.Profile.Label+" Desktop 여는 중…";
            desktop.Launch(user.Email,DesktopExecutable);
            if(DesktopExecutable==null)
            {
                for(int i=0;i<80 && !desktop.Open;i++)await Task.Delay(150,token);
                if(!desktop.Open)throw new InvalidOperationException("선택한 계정의 Claude Desktop 실행을 확인하지 못했습니다.");
            }
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested){ }
        catch(InvalidOperationException ex) when(DesktopExecutable==null){Warn(ex.Message);}
        catch(Exception) when(DesktopExecutable==null){Warn("Claude Desktop을 전환하지 못했습니다. 기존 창의 종료 상태와 계정 로그인을 확인하세요.");}
        finally
        {
            row.Launching=opening=switchingDesktop=false;
            nextDesktop=Now;
            if(!closed.IsCancellationRequested)Sessions();
        }
    }
}
