using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace RelayDeck;

internal sealed partial class Dialog
{
    public static FileInfo? PickAccountSession(MainWindow owner,Preferences settings,Profile profile)
    {
        var d=new Dialog(owner,"계정별 세션 이어가기","이어서 실행");
        d.body.Children.Add(Caption(profile.Label));
        d.body.Children.Add(Info(settings.Folder));
        d.body.Children.Add(Info("이 계정에만 저장된 최근 대화입니다. 다른 터미널에서 사용 중인 대화는 먼저 /exit로 종료하세요."));
        var files=Conversation.Recent(profile.Directory,settings.Folder,f=>Conversation.AccountOnly(settings,profile,f));
        var recent=new ListBox {Margin=new Thickness(0,12,0,0),MaxHeight=280};
        foreach(var file in files)
            recent.Items.Add(new ListBoxItem {Content=file.LastWriteTime.ToString("yyyy-MM-dd  HH:mm:ss")+"     "+file.Name[..8],
                ToolTip=file.FullName,Padding=new Thickness(8,6,8,6)});
        if(files.Count==0)d.body.Children.Add(Info("이 폴더에서 이어갈 대화가 없습니다. ‘실행’으로 새 대화를 시작하세요."));
        else {d.body.Children.Add(recent);recent.SelectedIndex=0;}
        d.accept.IsEnabled=files.Count!=0;
        d.accept.Click+=(_,_)=>{if(recent.SelectedIndex>=0)d.DialogResult=true;};
        return d.ShowDialog()==true ? files[recent.SelectedIndex] : null;
    }

    public static Conversation? Attach(MainWindow owner,Preferences settings)
    {
        var d=new Dialog(owner,"기존 세션 연결","이 대화 연결");
        d.body.Children.Add(Info("먼저 원래 터미널에서 /exit로 종료하세요. 연결한 대화는 다음에 실행하는 계정의 Claude Code가 원본에 이어서 기록합니다."));
        d.body.Children.Add(Caption("대화를 시작한 계정"));
        var members=settings.Profiles.Where(settings.MergeTerminal).ToArray();
        var account=new ComboBox { Height=34,Padding=new Thickness(8,5,8,5), ItemsSource=members,DisplayMemberPath="Label" };
        d.body.Children.Add(account);
        d.body.Children.Add(Caption("작업 폴더의 최근 세션"));
        var recent=new ComboBox { Height=34,Padding=new Thickness(8,5,8,5) };
        d.body.Children.Add(recent);
        d.body.Children.Add(Caption("세션 ID 또는 원본 .jsonl 파일 경로"));
        var row=new DockPanel();
        var browse=new Button { Content="찾기", Margin=new Thickness(8,0,0,0) };
        DockPanel.SetDock(browse,Dock.Right);
        row.Children.Add(browse);
        var path=Input("");
        row.Children.Add(path);
        d.body.Children.Add(row);
        d.body.Children.Add(Info("목록에 없는 경우 원본 설정 폴더의 projects 아래에서 파일을 선택하세요. 대화 내용은 새 계정의 요청에 포함될 수 있습니다."));
        List<FileInfo> files=[];
        account.SelectionChanged+=(_,_)=>{
            path.Clear();
            recent.Items.Clear();
            files=[];
            if(account.SelectedItem is Profile p)
            {
                try{files=Conversation.Recent(p.Directory,settings.Folder,f=>settings.CanShareFile(p,f.FullName));}
                catch(IOException){}catch(UnauthorizedAccessException){}
                recent.Items.Add(files.Count==0 ? "일치하는 대화 없음 · ID 또는 파일로 연결" : "최근 저장 시각과 ID로 선택");
                foreach(var file in files)recent.Items.Add(file.LastWriteTime.ToString("yyyy-MM-dd  HH:mm:ss")+"     "+file.Name[..8]);
                recent.SelectedIndex=0;
            }
        };
        recent.SelectionChanged+=(_,_)=>{
            if(recent.SelectedIndex>0 && recent.SelectedIndex<=files.Count)path.Text=files[recent.SelectedIndex-1].FullName;
        };
        if(members.Length>0)account.SelectedIndex=0;
        browse.Click+=(_,_)=>{
            var dlg=new OpenFileDialog { Title="Claude Code 대화 기록 선택",Filter="Claude Code 세션 (*.jsonl)|*.jsonl",CheckFileExists=true };
            if(account.SelectedItem is Profile p)
            {
                var projects=Path.Combine(p.Directory,"projects");
                if(Directory.Exists(projects))dlg.InitialDirectory=projects;
            }
            if(dlg.ShowDialog(d)==true) {recent.SelectedIndex=0;path.Text=dlg.FileName;}
        };
        Conversation? result=null;
        d.accept.Click+=(_,_)=>{
            try
            {
                var input=path.Text.Trim().Trim('"');
                if(account.SelectedItem is not Profile p || input.Length==0){d.problem.Text="계정과 세션을 선택하세요.";return;}
                string file;
                if(Guid.TryParse(input,out var id))
                {
                    var matches=Conversation.Find(p.Directory,id).Take(2).ToList();
                    if(matches.Count!=1){d.problem.Text="일치하는 원본 하나를 찾지 못했습니다. 파일을 직접 선택하세요.";return;}
                    file=matches[0];
                }
                else
                {
                    if(!Path.IsPathFullyQualified(input) || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(input),"D",out id))
                    {d.problem.Text="정확한 세션 ID나 원본 파일을 선택하세요.";return;}
                    file=Path.GetFullPath(input);
                }
                if(!settings.CanShareFile(p,file))
                {d.problem.Text="‘계정별’ 계정과 연결되지 않은 참여 계정의 projects 파일을 선택하세요.";return;}
                if(settings.Independent.Any(t=>t.ResumedId==id && t.Running()))
                {d.problem.Text="계정별 세션에서 /exit로 먼저 종료하세요.";return;}
                var existing=settings.Conversations.FirstOrDefault(s=>s.Id==id);
                if(existing!=null)
                {
                    if(!Preferences.Same(existing.Folder,settings.Folder))
                    {d.problem.Text="이미 다른 작업 폴더에 연결한 세션입니다.";return;}
                    if(existing.Running()){d.problem.Text="현재 터미널에서 /exit로 먼저 종료하세요.";return;}
                    if(existing.FileName!="" && File.Exists(existing.FileName) && !Preferences.Same(existing.FileName,file))
                    {d.problem.Text="같은 ID의 다른 파일이 이미 연결되어 있습니다.";return;}
                }
                var s=new Conversation {Id=id,Origin=p.Directory,Folder=settings.Folder,FileName=file};
                if(!s.Locate() || !Conversation.HasMessages(file)) {d.problem.Text="이 파일에서 이어갈 대화를 찾지 못했습니다.";return;}
                s.Created=File.GetLastWriteTimeUtc(file);
                result=s;
                d.DialogResult=true;
            }
            catch {d.problem.Text="세션 파일 경로와 접근 권한을 확인하세요.";}
        };
        return d.ShowDialog()==true ? result : null;
    }
}

public partial class MainWindow
{
    bool binding;
    bool opening;
    bool scanning;
    readonly DesktopExit.Activity desktopActivity=new();
    HashSet<string> openDesktops=new(StringComparer.OrdinalIgnoreCase);
    Dictionary<int,string> terminalMarkers=[];
    string otherSdkFolders="";

    bool UpdateActivity()
    {
        var current=settings.TerminalMode ? settings.Current() : null;
        var active=settings.TerminalMode ? SessionActivity.TerminalOwners(settings,terminalMarkers) : openDesktops;
        string? owner=current?.Running(requireVerifiedStart:true)==true ? current.RunningProfile : null;
        bool changed=false;
        List<string> names=[];
        foreach(var row in accounts)
        {
            bool running=active.Contains(row.Profile.Directory);
            bool selected=settings.MergeTerminal(row.Profile) && string.Equals(owner,row.Profile.Directory,StringComparison.OrdinalIgnoreCase);
            if(row.RunningInMode!=running || row.OwnsSession!=selected)changed=true;
            row.RunningInMode=running;
            row.OwnsSession=selected;
            if(running)names.Add(row.Profile.Label);
        }
        string label=names.Count==0 ? "" : "● 실행 중   "+string.Join(", ",names);
        if(RunningLabel.Text!=label)
        {
            RunningLabel.Text=label;
            RunningLabel.ToolTip=label;
        }
        return changed;
    }

    async Task ScanActivity()
    {
        if(scanning || closed.IsCancellationRequested)return;
        scanning=true;
        try
        {
            var profiles=settings.Profiles.ToArray();
            var (result,(terminals,other))=await Task.Run(()=>{
                var open=desktopActivity.Scan(FindDesktops(profiles,requireCards:false),DesktopExecutable);
                return (open,SessionActivity.Scan(profiles,open));
            });
            if(closed.IsCancellationRequested || !profiles.SequenceEqual(settings.Profiles))return;
            openDesktops=result;
            terminalMarkers=terminals;
            bool warningChanged=otherSdkFolders!=other;
            otherSdkFolders=other;
            if(UpdateActivity() || warningChanged)Repaint();
        }
        finally {scanning=false;}
    }

    void ModeClick(object sender,RoutedEventArgs e)
    {
        if(opening || settings.TerminalMode==(sender==TerminalMode))return;
        settings.TerminalMode=sender==TerminalMode;
        if(!settings.TerminalMode)nextDesktop=Now;
        Save();
        Sessions();
        Fit(false);
    }

    void Sessions()
    {
        binding=true;
        bool terminal=settings.TerminalMode;
        TerminalMode.IsChecked=terminal;
        DesktopMode.IsChecked=!terminal;
        DesktopMode.IsEnabled=TerminalMode.IsEnabled=!opening;
        FolderPanel.Visibility=terminal ? Visibility.Visible : Visibility.Collapsed;
        ActionTitle.Text=terminal ? "터미널" : "Desktop";
        SharingHelp.Topic=terminal ? "TerminalShare" : "Share";
        LaunchHelp.Topic=terminal ? "TerminalLaunch" : "Launch";
        var members=accounts.Where(r=>settings.Merges(r.Profile,terminal)).ToArray();
        bool merge=members.Length>0;
        SessionSummary.Text=$"세션 합치기 {members.Length}  ·  계정별 {accounts.Count-members.Length}";
        SessionSummary.ToolTip=merge ? "합치기 참여 계정\n"+string.Join("\n",members.Select(r=>r.Profile.Label)) :
            "각 계정의 실행 버튼 아래에서 세션 모드를 선택하세요.";
        Settings.ToolTip=terminal && merge ? "한도 표시, 자동 계정 전환, 새로고침 및 실행 파일 설정" : "한도 표시, 새로고침 및 실행 파일 설정";
        var current=terminal ? settings.Current() : null;
        bool running=current!=null && (current.Running() || InTransfer(current) ||
            settings.Independent.Any(t=>t.ResumedId==current.Id && t.Running()));
        EnableSessionModes(!opening && (terminal || !Syncing));
        ChooseFolder.IsEnabled=!opening;
        SessionManager.Visibility=terminal ? Visibility.Collapsed : Visibility.Visible;
        SessionManager.IsEnabled=!opening && !managingDesktop;
        ConnectSession.Visibility=terminal && merge ? Visibility.Visible : Visibility.Collapsed;
        ConnectSession.IsEnabled=terminal && merge && !opening && accounts.Count!=0;
        SessionList.IsEnabled=terminal && merge && !opening && settings.Folder.Length>0;
        SessionList.Items.Clear();
        if(terminal && merge)
        {
            SessionList.Items.Add(new ComboBoxItem {Content="＋  새 공유 대화 시작"});
            SessionList.SelectedIndex=0;
        }
        if(terminal && merge && settings.Folder.Length>0)
        {
            foreach(var s in settings.Conversations.Where(s=>Preferences.Same(settings.Folder,s.Folder) && settings.CanShare(s)).OrderByDescending(s=>s.Created))
            {
                var item=new ComboBoxItem { Content=s.Created.LocalDateTime.ToString("MM'/'dd  HH:mm")+"    ·    "+s.Short,Tag=s,
                    ToolTip="세션 "+s.Id+"\n"+(s.FileName=="" ? s.Origin : s.FileName) };
                SessionList.Items.Add(item);
                if(current==s)SessionList.SelectedItem=item;
            }
        }
        SessionList.ToolTip=current==null?"실행할 계정을 선택하면 새 대화가 시작됩니다.":"세션 "+current.Id+"\n"+current.FileName;
        var source=settings.Profiles.FirstOrDefault(p=>p.Directory==(running ? current?.RunningProfile : current?.Origin))?.Label;
        string label=source==null ? "" : (source.Length>12 ? source[..11]+"…" : source)+" ";
        SessionHint.Text=!terminal ? (!merge ? AccountDesktopHint :
            MatchesCurrent() && desktopStatus!="" ? desktopStatus : "실행 버튼 아래에서 ‘합치기’를 선택한 계정끼리 Code 세션을 공유합니다.") :
            !merge ? "‘실행’으로 새 대화를 시작하거나 계정의 ••• 메뉴에서 이전 세션을 이어가세요." :
            running ? label+"터미널 사용 중 · 전환하려면 /exit로 종료하세요." :
            current==null ? "‘합치기’를 선택한 계정끼리 대화를 이어갑니다." :
            label+"대화는 ‘합치기’ 계정에서만 이어갈 수 있습니다.";
        SessionHint.Foreground=Ui.Brush(running?"#984C13":"#3D5176");
        foreach(var row in accounts)
        {
            row.TerminalMode=terminal;
            bool joined=settings.Merges(row.Profile,terminal);
            row.MergeSessions.IsChecked=joined;
            row.AccountSessions.IsChecked=!joined;
            row.SessionBusy=opening || (joined && running);
            row.Resume=joined && current!=null;
        }
        UpdateActivity();
        binding=false;
        if(sessionClock.IsEnabled && !terminal && (!MatchesCurrent() || Now>=nextDesktop))_=SyncDesktop();
        UpdateRelay();
        Repaint();
    }
    void EnableSessionModes(bool enabled)
    {
        foreach(var row in accounts)row.MergeSessions.IsEnabled=row.AccountSessions.IsEnabled=enabled;
    }
    void StopExcludedWatches()
    {
        foreach(var watch in watches.Values.Where(w=>!settings.Profiles.Contains(w.Profile) ||
            !settings.MergeTerminal(w.Profile) || !settings.CanShare(w.Session)).ToArray())Disarm(watch.Session.Id);
        CancelTransfers();
        relayMessage="";
    }
    void SetSessionMode(AccountRow row,bool merge)
    {
        if(!row.MergeSessions.IsEnabled || !accounts.Contains(row) || merge==settings.Merges(row.Profile,settings.TerminalMode))return;
        settings.SetMerge(row.Profile,settings.TerminalMode,merge);
        if(settings.TerminalMode && !merge)StopExcludedWatches();
        Save();
        Sessions();
        Fit(false);
    }
    void SessionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(binding || !IsLoaded || !settings.TerminalMode || !settings.Profiles.Any(settings.MergeTerminal) || settings.Folder.Length==0) return;
        var s=(SessionList.SelectedItem as ComboBoxItem)?.Tag as Conversation;
        if(s==null) settings.Selected.Remove(settings.Folder);
        else settings.Selected[settings.Folder]=s.Id;
        Save();
        Sessions();
    }
    void ConnectClick(object sender,RoutedEventArgs e)
    {
        if(!settings.TerminalMode || !settings.Profiles.Any(settings.MergeTerminal) || opening)return;
        if(!Directory.Exists(settings.Folder) && !Pick())return;
        var s=Dialog.Attach(this,settings);
        if(s==null)return;
        settings.Conversations.RemoveAll(other=>other.Id==s.Id);
        settings.Conversations.Add(s);
        settings.Selected[settings.Folder]=s.Id;
        Save();
        Sessions();
    }
    void CheckSessions()
    {
        bool changed=settings.Independent.RemoveAll(t=>!t.Running())>0;
        foreach(var s in settings.Conversations.Where(s=>s.Pid>0).ToArray())
        {
            if(s.Running() || InTransfer(s))continue;
            Disarm(s.Id);
            s.Pid=0;
            s.RunningProfile="";
            s.StartUtc=0;
            changed=true;
            bool first=s.FileName=="";
            try
            {
                bool found=s.Locate();
                if(first && (!found || !Conversation.HasMessages(s.FileName)))
                {
                    // Claude can exit before the first prompt. No transcript is removed.
                    if(settings.Selected.GetValueOrDefault(s.Folder)==s.Id)settings.Selected.Remove(s.Folder);
                    settings.Conversations.Remove(s);
                }
            }
            catch(IOException){} catch(UnauthorizedAccessException){}
        }
        if(changed) {Save();Sessions();}
        if(!settings.TerminalMode && (!MatchesCurrent() || (settings.Profiles.Any(settings.MergeDesktop) && Now>=nextDesktop)))_=SyncDesktop();
        _=ScanActivity();
    }
    void StartTerminal(AccountRow row,FileInfo? local)
    {
        if(!settings.MergeTerminal(row.Profile))
        {
            string[] args=[];
            var terminal=new RunningTerminal();
            if(local!=null)
            {
                if(!Conversation.AccountOnly(settings,row.Profile,local) || !Conversation.HasMessages(local.FullName))
                    throw new InvalidDataException("이 계정에서 이어갈 수 있는 대화인지 확인하세요.");
                terminal.ResumedId=Guid.Parse(Path.GetFileNameWithoutExtension(local.Name));
                args=["--resume",local.FullName];
            }
            using var independent=cli!.Open(row.Profile,settings.Folder,WithGuide(args));
            terminal.Track(independent,row.Profile);
            settings.Independent.Add(terminal);
            Save();
            return;
        }
        var existing=settings.Current();
        if(existing!=null && settings.Independent.Any(t=>t.ResumedId==existing.Id && t.Running()))
            throw new InvalidOperationException("계정별 세션에서 /exit로 먼저 종료하세요.");
        if(existing!=null && InTransfer(existing))throw new InvalidOperationException("자동 전환이 진행 중입니다.");
        var session=existing ?? new Conversation {Origin=row.Profile.Directory,Folder=settings.Folder};
        StartShared(session,row.Profile,row.Who!,session.Arguments(existing==null),null);
        if(existing==null)settings.Conversations.Add(session);
        settings.Selected[settings.Folder]=session.Id;
        Save();
    }
}
