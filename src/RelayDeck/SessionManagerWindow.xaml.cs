using System.Windows;
using System.Windows.Controls;

namespace RelayDeck;

internal partial class SessionManagerWindow : Window
{
    sealed record StatusRow(string Account,string State,string Session,string Reason,DesktopSessions.Issue? Issue=null)
    {
        public string Detail=>Session+"   "+Reason;
        public string ShortId=>Session.Length>12 ? Session[..8]+"…" : Session;
    }
    sealed record BackupRow(DesktopBackups.Entry Entry,DesktopProfile? Target,string Account)
    {
        public string Time=>Entry.When.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string Session=>Entry.Name[6..^5];
        public string Size=>$"{Entry.Bytes/1024d:N1} KiB";
        public string Detail=>Time+"   "+Account+"   "+Session;
    }

    readonly Profile[] profiles,members;
    readonly Func<DesktopProfile[]> discover;
    readonly Task ready;
    readonly string root,policy;
    readonly DesktopBackups repo;
    readonly CancellationTokenSource stop=new();
    BackupRow[] archive=[];
    bool running,closing;
    internal DesktopBackups.Receipt? Receipt {get;private set;}
    internal Func<string,bool> Confirm {get;set;}

    internal SessionManagerWindow(MainWindow owner,string root,Profile[] profiles,Profile[] members,
        Func<DesktopProfile[]> discover,Task ready,int days,int mib,DesktopBackups.Receipt? receipt)
    {
        InitializeComponent();
        Owner=owner;
        Resources[typeof(Button)]=owner.FindResource(typeof(Button));
        Retry.Style=Restore.Style=(Style)owner.FindResource("Primary");
        MaxHeight=SystemParameters.WorkArea.Height-12;
        MaxWidth=SystemParameters.WorkArea.Width-12;
        this.root=root;
        this.profiles=profiles;
        this.members=members;
        this.discover=discover;
        this.ready=ready;
        repo=new(root);
        Receipt=receipt;
        policy=days==0 && mib==0 ? "자동 정리 꺼짐" :
            (days>0 ? $"{days}일 보관  " : "")+(mib>0 ? $"{mib} MiB 한도  " : "")+"· 세션별 최신 1개 보존";
        Confirm=message=>MessageBox.Show(this,message,"RelayDeck",MessageBoxButton.YesNo,
            MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        Loaded+=async (_,_)=>await Run();
        Closing+=(_,e)=>{
            if(!running)return;
            closing=e.Cancel=true;
            stop.Cancel();
            Message.Text="작업을 안전하게 마무리하고 있습니다.";
        };
        Closed+=(_,_)=>stop.Dispose();
    }

    string Label(DesktopProfile target)=>profiles.FirstOrDefault(p=>Preferences.Same(p.Directory,target.Config))?.Label??"연결 해제";
    static string Id(string name)=>name.Length>11 ? name[6..^5] : "계정 전체";
    DesktopProfile[] Find()=>discover().DistinctBy(d=>d.Data,StringComparer.OrdinalIgnoreCase).ToArray();

    // Always resolve the actual login and all deletion markers again when a user retries a row.
    (StatusRow[] Rows,string Summary,string Result) Inspect(DesktopProfile[] found,DesktopSessions.Issue? retry,CancellationToken token)
    {
        var joined=found.Where(d=>members.Any(p=>Preferences.Same(p.Directory,d.Config))).ToArray();
        var separate=found.Except(joined).ToArray();
        var rows=new List<StatusRow>();
        var verified=new List<StatusRow>();
        string result="";
        if(found.Length==profiles.Length && joined.Length>0)
        {
            if(retry!=null)
            {
                if(!joined.Contains(retry.Target))throw new InvalidOperationException();
                var attempt=new DesktopSessions(root).Sync(joined,token:token,destination:retry.Target,
                    separate:separate,onlyName:retry.Name=="" ? null : retry.Name);
                DiagnosticsLog.Record(root,"desktop",attempt.Errors>0 ? "failed" : "retry");
                result=attempt.Errors>0 ? "재시도 중 오류가 발생했습니다. 확인 결과를 참고하세요." :
                    attempt.Pending>0 ? "아직 대기 중입니다. 대상 Desktop을 종료하고 다시 시도하세요." : "선택한 항목을 다시 동기화했습니다.";
            }
            var engine=new DesktopSessions(root);
            var summary=engine.Sync(joined,false,token,separate:separate,
                verified:(p,n)=>verified.Add(new(Label(p),"완료",Id(n),"저장된 세션이 일치합니다.")));
            foreach(var issue in engine.Issues.OrderBy(i=>i.Pending))
                rows.Add(new(Label(issue.Target),issue.Pending ? "대기" : "확인 필요",Id(issue.Name),issue.Reason,issue));
            if(summary.Errors>0)DiagnosticsLog.Record(root,"desktop",summary.Conflicts>0 ? "conflict" : "check-failed");
        }
        else if(retry!=null)throw new InvalidOperationException();

        foreach(var p in profiles)
        {
            var target=found.FirstOrDefault(d=>Preferences.Same(p.Directory,d.Config));
            if(target==null)rows.Add(new(p.Label,"미연결","—","Desktop 로그인과 계정, 조직 및 세션 폴더를 확인하세요."));
            else if(!joined.Contains(target))rows.Add(new(p.Label,"계정별","—","이 계정은 세션 합치기에 참여하지 않습니다."));
            else if(found.Length!=profiles.Length)rows.Add(new(p.Label,"검사 보류","—","다른 계정의 Desktop 연결을 확인하세요."));
            else if(!rows.Any(r=>r.Account==p.Label) && !verified.Any(r=>r.Account==p.Label))
                rows.Add(new(p.Label,"참여 중","—","공유할 세션이 없거나 다른 계정의 확인이 필요합니다."));
        }
        int pending=rows.Count(r=>r.State=="대기"),failed=rows.Count(r=>r.State is "미연결" or "확인 필요");
        rows.AddRange(verified);
        return (rows.ToArray(),$"연결 {found.Length}/{profiles.Length}계정    ·    완료 {verified.Count:N0}건    ·    대기 {pending:N0}건    ·    확인 필요 {failed:N0}건",result);
    }

    async Task Run(DesktopSessions.Issue? retry=null,Func<string>? operation=null)
    {
        if(running)return;
        running=true;
        Scan.IsEnabled=Pages.IsEnabled=false;
        Message.Text=operation!=null ? "세션을 확인하고 있습니다…" : retry==null ? "저장된 세션 검사 중…" : "선택한 항목 재시도 중…";
        var token=stop.Token;
        string outcome="";
        var area=operation==null ? "desktop" : "backup";
        try
        {
            await ready;
            token.ThrowIfCancellationRequested();
            var found=await Task.Run(Find,token);
            if(operation!=null)
            {
                try {outcome=await Task.Run(operation,token);}
                catch(Exception e) when(e is not OperationCanceledException)
                {
                    DiagnosticsLog.Record(root,"backup","blocked");
                    outcome="복구를 중단했습니다. Desktop 종료 여부와 계정, 원본 기록, 복구 이후 변경 사항을 확인하세요.";
                }
            }
            area="desktop";
            try
            {
                var report=await Task.Run(()=>Inspect(found,retry,token),token);
                Summary.Text=report.Summary;
                Status.ItemsSource=report.Rows;
                if(retry!=null)outcome=report.Result;
            }
            catch(Exception e) when(e is not OperationCanceledException)
            {
                DiagnosticsLog.Record(root,"desktop","check-failed");
                Status.ItemsSource=null;
                Summary.Text="검사할 수 없습니다. Desktop 연결과 파일 접근 권한을 확인하세요.";
            }
            Status.SelectedIndex=Status.Items.Count>0 ? 0 : -1;
            ShowIssue();
            area="backup";
            try
            {
                var files=await Task.Run(()=>repo.List(token),token);
                var byAccount=found.GroupBy(p=>p.Account).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
                archive=files.Select(entry=>{
                    var target=byAccount.GetValueOrDefault(entry.Account);
                    return new BackupRow(entry,target,target==null ? "미연결" : Label(target));
                }).ToArray();
                long bytes=files.Sum(f=>f.Bytes);
                string size=bytes<1048576 ? $"{bytes/1024d:N1} KiB" : $"{bytes/1048576d:N2} MiB";
                Totals.Text=$"백업 {files.Count:N0}개  ·  {size}  ·  {policy}";
            }
            catch(Exception e) when(e is not OperationCanceledException)
            {
                DiagnosticsLog.Record(root,"backup","failed");
                archive=[];
                Totals.Text="백업 폴더를 읽을 수 없습니다. 접근 권한을 확인하세요.";
            }
            Undo.IsEnabled=Receipt!=null && found.Contains(Receipt.Target);
            FilterBackups();
            try
            {
                Log.Text=await Task.Run(()=>DiagnosticsLog.Read(root),token);
                if(Log.Text=="")Log.Text="기록된 진단 이벤트가 없습니다.";
            }
            catch(Exception e) when(DesktopProfile.FileError(e)){Log.Text="진단 기록을 읽을 수 없습니다.";}
            Message.Text=outcome!="" ? outcome : "이 창을 닫으면 자동 동기화를 재개합니다.";
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        catch(Exception)
        {
            DiagnosticsLog.Record(root,area,"failed");
            Message.Text="파일 상태를 확인하지 못했습니다. 다시 검사하세요.";
        }
        finally
        {
            running=false;
            Scan.IsEnabled=Pages.IsEnabled=true;
            if(closing)Close();
        }
    }

    void ShowIssue()
    {
        var row=Status.SelectedItem as StatusRow;
        Retry.IsEnabled=row?.Issue!=null;
        IssueDetail.Text=row?.Detail??"등록된 세션이 없습니다.";
    }

    void FilterBackups()
    {
        string filter=Search.Text.Trim();
        Backups.ItemsSource=archive.Where(b=>b.Account.Contains(filter,StringComparison.OrdinalIgnoreCase) ||
            b.Entry.Name.Contains(filter,StringComparison.OrdinalIgnoreCase)).ToArray();
        Backups.SelectedIndex=Backups.Items.Count>0 ? 0 : -1;
        ShowBackup();
    }
    void ShowBackup()
    {
        Restore.IsEnabled=false;
        Preview.Text="일치하는 백업이 없습니다.";
        if(Backups.SelectedItem is not BackupRow b)return;
        if(b.Target==null){Preview.Text="해당 계정의 Desktop 연결이 필요합니다.";return;}
        try
        {
            var saved=repo.Describe(b.Entry);
            Preview.Text=$"{saved.Title.ReplaceLineEndings(" ")}\n{saved.Mode}    {saved.Model}";
            Restore.IsEnabled=true;
        }
        catch(Exception){Preview.Text="변경되었거나 지원하지 않는 백업입니다.";}
    }

    void SelectIssue(object sender,SelectionChangedEventArgs e)=>ShowIssue();
    void Filter(object sender,TextChangedEventArgs e)=>FilterBackups();
    void SelectBackup(object sender,SelectionChangedEventArgs e)=>ShowBackup();
    async void ScanClick(object sender,RoutedEventArgs e)=>await Run();
    async void RetryClick(object sender,RoutedEventArgs e)
    {
        if(Status.SelectedItem is StatusRow {Issue:{} issue})await Run(issue);
    }

    async void RestoreClick(object sender,RoutedEventArgs e)
    {
        if(Backups.SelectedItem is not BackupRow {Target:{} target} b || running)return;
        if(!Confirm($"{b.Account} 계정의 세션을 {b.Time} 백업에서 복구할까요?\n{b.Session}\n\n"+
            "대상 Desktop을 종료하세요. 기존 대화 진행 상황과 도구 허용 내역은 유지하고 제목, 모델, 모드를 복구합니다.\n"+
            "다음 복구 전까지, 앱을 종료하거나 세션이 변경되기 전에는 되돌릴 수 있습니다."))return;
        await Run(operation:()=>{
            if(!Find().Contains(target))throw new InvalidOperationException();
            Receipt=repo.Restore(target,b.Entry);
            return "선택한 백업을 복구했습니다. 변경 전 상태로 되돌리려면 ‘복구 되돌리기’를 누르세요.";
        });
    }

    async void UndoClick(object sender,RoutedEventArgs e)
    {
        if(Receipt is not {} undo || running ||
            !Confirm($"{Label(undo.Target)} 계정에서 마지막 복구를 되돌릴까요?\n{Id(undo.Name)}\n\n복구 후 변경된 기록은 덮어쓰지 않습니다."))return;
        await Run(operation:()=>{
            if(!Find().Contains(undo.Target))throw new InvalidOperationException();
            repo.Undo(undo);
            Receipt=null;
            return "복구 직전 상태로 되돌렸습니다.";
        });
    }
}
