namespace RelayDeck;

public partial class MainWindow
{
    const string AccountDesktopHint="각 계정의 대화만 표시합니다. 실행 버튼 아래에서 세션을 합칠 계정을 선택하세요.";
    Task? desktopTask;
    bool Syncing=>desktopTask is {IsCompleted:false};
    DateTimeOffset nextDesktop;
    string desktopStatus="";
    Profile[] matchedProfiles=[];
    Profile[]? matchedMembers;
    bool switchingDesktop;
    Profile[] DesktopMembers()=>settings.Profiles.Where(settings.MergeDesktop).ToArray();
    bool MatchesCurrent()=>matchedMembers!=null && matchedMembers.SequenceEqual(DesktopMembers()) &&
        matchedProfiles.SequenceEqual(settings.Profiles);
    static DesktopProfile[] Participants(IEnumerable<DesktopProfile> all,Profile[] members)=>
        all.Where(d=>members.Any(p=>Preferences.Same(p.Directory,d.Config))).ToArray();
    List<DesktopProfile> FindDesktops(Profile[] profiles,bool requireCards=true)=>DesktopProfile.Find(profiles,
        testRoot==null ? null : Path.Combine(testRoot,"Desktop"),
        testRoot==null ? null : Path.Combine(testRoot,"DesktopProfiles"),requireCards);

    Task SyncDesktop()
    {
        if(settings.TerminalMode || Syncing || switchingDesktop || managingDesktop)return desktopTask??Task.CompletedTask;
        return desktopTask=RefreshDesktop();
    }

    async Task RefreshDesktop()
    {
        EnableSessionModes(false);
        try
        {
            do
            {
                var profiles=settings.Profiles.ToArray();
                var members=DesktopMembers();
                try
                {
                    var (matches,result)=await Task.Run(()=>
                    {
                        var list=FindDesktops(profiles).DistinctBy(d=>d.Data,StringComparer.OrdinalIgnoreCase).ToArray();
                        var joined=Participants(list,members);
                        // Check the underlying files once at launch, not on every sidebar poll.
                        return (list,list.Length==profiles.Length && joined.Length>0 ?
                            desktopSessions.Sync(joined,token:closed.Token,includeTranscripts:false,separate:list.Except(joined).ToArray()) : default);
                    });
                    if(closed.IsCancellationRequested)return;
                    int count=matches.Length;
                    if(result.Errors>0)DiagnosticsLog.Record(storageRoot,"desktop",result.Conflicts>0 ? "conflict" : "failed");
                    desktopStatus=members.Length==0 ? AccountDesktopHint :
                        count!=profiles.Length ? $"Desktop 연결 {count}/{profiles.Length}개 · 계정과 조직을 확인하세요." :
                        result.Conflicts>0 ? $"Desktop Code 세션 {result.Conflicts:N0}개에서 대화 기록 충돌" :
                        result.Errors>0 ? $"Desktop Code 세션 {result.Errors:N0}개 확인 필요" :
                        result.Pending>0 ? $"Desktop 종료 후 동기화 · {result.Pending:N0}건 대기" :
                        members.Length<2 ? "계정 두 개 이상에서 ‘합치기’를 선택하면 Code 세션이 공유됩니다." :
                        $"‘합치기’ 계정끼리 Code 세션 {result.Shared:N0}개 공유 중 · 열린 창은 다음 실행부터 적용됩니다.";
                }
                catch(OperationCanceledException) when(closed.IsCancellationRequested){return;}
                catch(Exception)
                {
                    DiagnosticsLog.Record(storageRoot,"desktop","check-failed");
                    desktopStatus="Desktop 프로필과 세션 폴더 접근 권한을 확인하세요.";
                }
                matchedProfiles=profiles;
                matchedMembers=members;
                nextDesktop=Now.AddSeconds(15);
                if(settings.TerminalMode)return;
                SessionHint.Text=desktopStatus;
            }
            while(!closed.IsCancellationRequested && !MatchesCurrent());
        }
        finally {EnableSessionModes(!opening);}
    }

    // Ask once. The same choice stays available in settings.
    void OfferLoginLinks()
    {
        if(testRoot!=null || DesktopExecutable!=null || settings.LoginLinkAsked || settings.Profiles.Count<2 || DesktopLinks.Connected)return;
        settings.LoginLinkAsked=true;
        Save();
        if(System.Windows.MessageBox.Show(this,"브라우저에서 Claude에 로그인하면 사용 중인 계정 창 대신 기본 Claude 창이 열릴 수 있습니다. RelayDeck이 로그인 링크를 올바른 창으로 전달하도록 설정할까요?\n\n"+
            "‘예’를 누르면 Windows 설정이 열립니다. CLAUDE 항목에서 RelayDeck을 선택하세요.","Claude 로그인 링크",
            System.Windows.MessageBoxButton.YesNo,System.Windows.MessageBoxImage.Question)!=System.Windows.MessageBoxResult.Yes)return;
        try {DesktopLinks.Connect();}
        catch(Exception){Warn("Windows 기본 앱 설정을 열지 못했습니다. RelayDeck 설정에서 다시 시도하세요.");}
    }

    // The web is a convenience: a browser problem must never stop Desktop from opening.
    void OpenWebAccount(AccountRow row,string email)
    {
        if(testRoot!=null || DesktopExecutable!=null || !settings.MatchWeb || WebAccount.Folder(storageRoot,email) is not {} folder)return;
        try
        {
            var browser=LoginBrowser.Resolve(LoginMode.Regular);
            if(browser==null)return;
            if(!WebAccount.Exists(folder))
                System.Windows.MessageBox.Show(this,"‘"+row.Profile.Label+"’ 계정 전용 Claude 웹 창을 엽니다. 열리는 창에서 아래 계정으로 한 번만 로그인하세요. 평소 쓰는 브라우저의 로그인은 바뀌지 않습니다.\n\n"+email,
                    "웹 계정 연결",System.Windows.MessageBoxButton.OK,System.Windows.MessageBoxImage.Information);
            WebAccount.Open(browser,folder);
        }
        catch(Exception){DiagnosticsLog.Record(storageRoot,"desktop","unavailable");}
    }

    async Task OpenDesktop(AccountRow row,bool keepOpen=false)
    {
        if(settings.TerminalMode || row.Who is not {} user || row.Launching || row.SigningIn || opening || managingDesktop || !accounts.Contains(row))return;
        OfferLoginLinks();
        row.Launching=opening=switchingDesktop=true;
        Sessions();
        try
        {
            if(desktopTask!=null)await desktopTask;
            if(closed.IsCancellationRequested || !accounts.Contains(row))return;
            var token=closed.Token;
            var profiles=settings.Profiles.ToArray();
            var members=DesktopMembers();
            bool share=members.Contains(row.Profile);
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
                if(row.Who!=user || !profiles.SequenceEqual(settings.Profiles) || !members.SequenceEqual(DesktopMembers()) ||
                    !targets.All(d=>d.Matches() && d.Ordinary()))
                    throw new InvalidOperationException("계정 또는 세션 모드가 변경되어 전환을 중단했습니다.");
            }
            Validate();
            if(!keepOpen && targets.Any(d=>d.Open))
            {
                SessionHint.Text="기존 창을 유지하며 세션 충돌 확인 중…";
                // Pending changes are expected until the old window releases its lock.
                // Never let an unreadable source or a known conflict trigger an exit.
                var problem=await Task.Run(()=>
                {
                    var sync=new DesktopSessions(storageRoot);
                    try
                    {
                        if(!share)sync.UseAccount(targets,desktop,token,apply:false);
                        else
                        {
                            var joined=Participants(targets,members);
                            var check=sync.Sync(joined,false,token,separate:targets.Except(joined).ToArray());
                            if(check.Errors>0)return (int?)check.Conflicts;
                        }
                        return null;
                    }
                    catch(Exception e) when(DesktopProfile.FileError(e) || e is InvalidDataException or InvalidOperationException)
                    {return 0;}
                },token);
                Validate();
                if(problem!=null)
                {
                    DiagnosticsLog.Record(storageRoot,"desktop",problem>0 ? "conflict" : "check-failed");
                    desktopStatus=(problem>0 ? $"세션 {problem:N0}개의 대화 기록 충돌" : "세션 확인 오류")+"로 기존 창을 유지했습니다. ‘세션 관리’에서 확인하세요.";
                    if(DesktopExecutable==null)Warn(desktopStatus);
                    return;
                }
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
                SessionHint.Text=keepOpen ? "선택한 계정에 저장된 Code 세션 반영 중…" : "참여 계정의 Code 세션 동기화 중…";
                var result=await Task.Run(()=>
                {
                    // Re-read and verify persisted records before launch. Open profiles remain read-only.
                    var sync=new DesktopSessions(storageRoot);
                    var joined=Participants(targets,members);
                    var separate=targets.Except(joined).ToArray();
                    var destination=keepOpen ? desktop : null;
                    var written=sync.Sync(joined,token:token,destination:destination,separate:separate);
                    if(written.Errors!=0 || written.Pending!=0)return written;
                    return sync.Sync(joined,false,token,destination,separate:separate);
                },token);
                if(result.Conflicts!=0)
                    throw new InvalidOperationException($"세션 {result.Conflicts:N0}개의 최신 대화 기록을 확인할 수 없어 계정 전환을 중단했습니다.\n‘세션 관리’에서 해당 세션과 원인을 확인하세요.");
                if(result.Pending!=0 || result.Errors!=0 || result.Shared!=result.Total)
                    throw new InvalidOperationException($"세션 동기화가 끝나지 않아 계정 전환을 중단했습니다.\n완료 {result.Shared:N0}/{result.Total:N0}개 · 대기 {result.Pending:N0}건 · 오류 {result.Errors:N0}건");
                desktopStatus=keepOpen ? $"{row.Profile.Label} · 저장된 세션 {result.Shared:N0}개 반영 완료" :
                    $"Desktop Code · 세션 {result.Shared:N0}개 공유 중";
            }
            else
            {
                SessionHint.Text=row.Profile.Label+" 계정의 Code 세션 확인 중…";
                await Task.Run(()=>new DesktopSessions(storageRoot).UseAccount(targets,desktop,token),token);
            }
            Validate();
            if(!keepOpen && targets.Any(d=>d.Open))throw new InvalidOperationException("다른 Desktop이 다시 열려 전환을 중단했습니다.");
            SessionHint.Text=row.Profile.Label+" Desktop 여는 중…";
            // Open the browser first so that Desktop ends up in front.
            OpenWebAccount(row,user.Email);
            Validate();
            desktop.Launch(user.Email,DesktopExecutable,GuidePlugin());
            if(DesktopExecutable==null)
            {
                for(int i=0;i<80 && !desktop.Open;i++)await Task.Delay(150,token);
                if(!desktop.Open)throw new InvalidOperationException("선택한 계정의 Claude Desktop 실행을 확인하지 못했습니다.");
            }
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested){ }
        catch(InvalidOperationException ex) when(DesktopExecutable==null){DiagnosticsLog.Record(storageRoot,"desktop","blocked");Warn(ex.Message);}
        catch(Exception) when(DesktopExecutable==null){DiagnosticsLog.Record(storageRoot,"desktop","launch-failed");Warn("Claude Desktop을 전환하지 못했습니다. 기존 창의 종료 상태와 계정 로그인을 확인하세요.");}
        finally
        {
            row.Launching=opening=switchingDesktop=false;
            nextDesktop=Now;
            if(!closed.IsCancellationRequested)Sessions();
        }
    }
}
