using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace RelayDeck;

internal sealed partial class Dialog
{
    public static Conversation? Attach(MainWindow owner,Preferences settings)
    {
        var d=new Dialog(owner,"기존 세션 연결","이 대화 연결");
        d.body.Children.Add(Info(settings.TerminalMode ?
            "먼저 원래 터미널에서 /exit로 종료하세요. 다음 계정이 원본에 이어서 기록합니다." :
            "다른 창에서 열려 있는 대화는 먼저 닫아 주세요. 선택한 대화를 Desktop에 로그인된 계정으로 이어갑니다."));
        d.body.Children.Add(Caption("대화를 시작한 계정"));
        var account=new ComboBox { Height=34,Padding=new Thickness(8,5,8,5), ItemsSource=settings.Profiles,DisplayMemberPath="Label" };
        d.body.Children.Add(account);
        d.body.Children.Add(Caption("최근 세션"));
        var all=new CheckBox {Content="모든 작업 폴더에서 보기",IsChecked=!settings.TerminalMode || !Directory.Exists(settings.Folder) ||
            settings.Folder.Equals(Path.Combine(Preferences.Root,"Workspace"),StringComparison.OrdinalIgnoreCase),
            Margin=new Thickness(0,1,0,8)};
        d.body.Children.Add(all);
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
        void LoadRecent()
        {
            path.Clear();
            recent.Items.Clear();
            files=[];
            if(account.SelectedItem is Profile p)
            {
                try{files=Conversation.Recent(p.Directory,all.IsChecked==true ? "" : settings.Folder);}catch(IOException){}catch(UnauthorizedAccessException){}
                recent.Items.Add(files.Count==0 ? "일치하는 대화 없음 · ID 또는 파일로 연결" : "최근 저장 시각과 제목으로 선택");
                foreach(var file in files)
                {
                    string name=file.Name[..8];
                    try
                    {
                        var meta=SessionCatalog.Read(file,Guid.Parse(Path.GetFileNameWithoutExtension(file.Name)));
                        name=meta.Caption;
                    }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException) { }
                    recent.Items.Add(file.LastWriteTime.ToString("yy.MM.dd  HH:mm")+"   "+(name.Length>28 ? name[..27]+"…" : name));
                }
                recent.SelectedIndex=0;
            }
        }
        all.Click+=(_,_)=>LoadRecent();
        account.SelectionChanged+=(_,_)=>LoadRecent();
        recent.SelectionChanged+=(_,_)=>{
            if(recent.SelectedIndex>0 && recent.SelectedIndex<=files.Count)path.Text=files[recent.SelectedIndex-1].FullName;
        };
        if(settings.Profiles.Count>0)account.SelectedIndex=0;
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
                string folder=all.IsChecked==true ? "" : settings.Folder;
                if(!Directory.Exists(folder) && File.Exists(file))
                    folder=SessionCatalog.Read(new FileInfo(file),id).Folder;
                if(!Directory.Exists(folder))
                {d.problem.Text="원래 작업 폴더를 찾지 못했습니다. ‘폴더 선택’에서 프로젝트 위치를 지정해 주세요.";return;}
                var existing=settings.Conversations.FirstOrDefault(s=>s.Id==id);
                if(existing!=null)
                {
                    if(!Preferences.Same(existing.Folder,folder))
                    {d.problem.Text="이미 다른 작업 폴더에 연결한 세션입니다.";return;}
                    if(existing.Running()){d.problem.Text="현재 터미널에서 /exit로 먼저 종료하세요.";return;}
                    if(existing.FileName!="" && File.Exists(existing.FileName) && !TranscriptLinks.SameFile(existing.FileName,file))
                    {d.problem.Text="같은 ID의 다른 파일이 이미 연결되어 있습니다.";return;}
                    if(existing.FileName!="" && File.Exists(existing.FileName)){result=existing;d.DialogResult=true;return;}
                }
                var s=new Conversation {Id=id,Origin=p.Directory,Folder=folder,FileName=file};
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
    List<SessionActivity.Detected> discovered=[];
    SessionActivity.Detected? Outside(Conversation? session)
    {
        if(session!=null)
            foreach(var marker in discovered)
                if(marker.SessionId==session.Id && marker.Pid!=session.Pid)return marker;
        return null;
    }

    bool UpdateActivity()
    {
        var counts=SessionActivity.Count(settings,discovered);
        var current=settings.TerminalMode ? settings.Current() : null;
        string? owner=current?.Running()==true ? current.RunningProfile : Outside(current)?.RunningProfile;
        bool changed=false;
        List<string> names=[];
        foreach(var row in accounts)
        {
            var activity=counts.GetValueOrDefault(row.Profile.Directory);
            bool appOpen=!settings.TerminalMode && openDesktops.Contains(row.Profile.Directory);
            if(row.DesktopOpen!=appOpen)changed=true;
            row.DesktopOpen=appOpen;
            bool selected=string.Equals(owner,row.Profile.Directory,StringComparison.OrdinalIgnoreCase);
            if(row.Activity!=activity || row.OwnsSession!=selected)changed=true;
            row.Activity=activity;
            row.OwnsSession=selected;
            if(activity.Total>0 || appOpen)names.Add(row.Profile.Label);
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
            // Keep only outside processes in the cache. A transfer must not briefly show its old owner.
            var tracked=settings.Conversations.Where(t=>t.Pid>0).Select(t=>(t.Pid,t.Id)).ToHashSet();
            var desktops=desktopProfiles;
            var (result,activeApps)=await Task.Run(()=>
            {
                var apps=desktops.Where(d=>d.Open).ToArray();
                var items=SessionActivity.Discover(profiles);
                for(int i=0;i<items.Count;i++)
                {
                    if(!items[i].Desktop)continue;
                    var actual=apps.FirstOrDefault(d=>string.Equals(d.Data,items[i].DesktopData,StringComparison.OrdinalIgnoreCase))
                        ?? (apps.Length==1 && items[i].DesktopData=="" ? apps[0] : null);
                    if(actual!=null)items[i]=items[i] with {RunningProfile=actual.Config};
                }
                return (items,apps.Select(d=>d.Config).ToHashSet(StringComparer.OrdinalIgnoreCase));
            });
            if(closed.IsCancellationRequested)return;
            if(!openDesktops.SetEquals(activeApps))nextLinkCheck=Now;
            openDesktops=activeApps;
            result.RemoveAll(session=>tracked.Contains((session.Pid,session.SessionId)));
            var current=settings.Current();
            var previous=Outside(current);
            discovered=result;
            if(previous!=Outside(current))Sessions();
            else if(UpdateActivity())Repaint();
        }
        finally {scanning=false;}
    }

    void Sessions()
    {
        binding=true;
        var current=settings.TerminalMode ? settings.Current() : null;
        var outside=Outside(current);
        bool running=current!=null && (current.Running() || InTransfer(current) || outside!=null);
        Sharing.IsChecked=settings.SharingEnabled;
        Sharing.IsEnabled=!opening && !linking;
        AppName.Text=LaunchHeading.Text=settings.TerminalMode ? "Claude Code" : "Claude Desktop";
        Title="RelayDeck  ·  "+AppName.Text;
        TerminalFolder.Visibility=TerminalDivider.Visibility=ConnectSession.Visibility=SessionList.Visibility=
            settings.TerminalMode ? Visibility.Visible : Visibility.Collapsed;
        RefreshCards.Visibility=settings.TerminalMode ? Visibility.Collapsed : Visibility.Visible;
        RefreshCards.IsEnabled=settings.SharingEnabled && !opening && !linking;
        Sharing.Content=settings.TerminalMode ? "세션 공유" : "Code 전체 세션 공유";
        Sharing.ToolTip=settings.TerminalMode ? "모든 등록 계정의 로컬 세션 파일을 연결합니다." :
            "계정과 조직이 일치하는 Desktop 프로필끼리 모든 프로젝트의 Code 목록을 맞춥니다. 끄면 추가 동기화가 중지됩니다.";
        ChooseFolder.IsEnabled=!opening;
        ConnectSession.IsEnabled=!opening && accounts.Count!=0;
        SessionList.IsEnabled=!opening && settings.Share && settings.Folder.Length>0;
        SessionList.Items.Clear();
        SessionList.Items.Add(new ComboBoxItem {Content=settings.Share ? "＋  새 공유 대화 시작" : settings.TerminalMode ? "계정별 새 대화" : "Desktop 새 대화"});
        SessionList.SelectedIndex=0;
        if(settings.TerminalMode && settings.Folder.Length>0)
        {
            foreach(var s in settings.Conversations.Where(s=>Preferences.Same(settings.Folder,s.Folder)).OrderByDescending(s=>s.Created))
            {
                var item=new ComboBoxItem { Content=s.Created.LocalDateTime.ToString("MM'/'dd  HH:mm")+"    ·    "+s.Short,Tag=s,
                    ToolTip="세션 "+s.Id+"\n"+(s.FileName=="" ? s.Origin : s.FileName) };
                SessionList.Items.Add(item);
                if(current==s)SessionList.SelectedItem=item;
            }
        }
        SessionList.ToolTip=current!=null ? "세션 "+current.Id+"\n"+current.FileName :
            settings.TerminalMode ? "실행할 계정을 선택하면 새 대화가 시작됩니다." : "‘앱 열기’를 누르면 Desktop에서 새 대화를 시작합니다.";
        var source=settings.Profiles.FirstOrDefault(p=>p.Directory==(running ? current?.RunningProfile : current?.Origin))?.Label;
        string label=source==null ? "" : (source.Length>12 ? source[..11]+"…" : source)+" ";
        SessionHint.Text=!settings.TerminalMode ? settings.SharingEnabled ? "앱을 열고 Code 탭에서 대화를 선택하세요." : "목록 동기화가 꺼져 있습니다. 이미 공유한 대화는 유지됩니다." :
            !settings.Share ? "각 계정에서 독립적인 새 대화를 시작합니다." :
            outside!=null ? "다른 창에서 이 대화가 열려 있습니다. 해당 창을 닫으면 이어갈 수 있습니다." :
            running ? label+"사용 중 · 전환하려면 터미널에서 /exit로 종료하세요." :
            current==null ? "Claude Code에서 /resume → Ctrl+A로 모든 프로젝트의 대화 보기" :
            label+"대화가 선택한 계정에 전달됩니다.";
        SessionHint.Foreground=Ui.Brush(running?"#984C13":"#3D5176");
        foreach(var row in accounts)
        {
            row.TerminalMode=settings.TerminalMode;
            row.SessionBusy=opening || running;
            row.Resume=current!=null;
        }
        UpdateActivity();
        binding=false;
        if(sessionClock.IsEnabled && !LinksCurrent())_=SyncLinks();
        UpdateRelay();
        Repaint();
    }
    void ShareClick(object sender,RoutedEventArgs e)
    {
        if(settings.TerminalMode)
        {
            settings.DesktopShare??=settings.Share;
            settings.Share=Sharing.IsChecked==true;
            if(!settings.Share) { DisarmAll();relayMessage=""; }
        }
        else settings.DesktopShare=Sharing.IsChecked==true;
        Save();
        Sessions();
    }
    void SessionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(binding || !IsLoaded || settings.Folder.Length==0) return;
        var s=(SessionList.SelectedItem as ComboBoxItem)?.Tag as Conversation;
        if(s==null) settings.Selected.Remove(settings.Folder);
        else settings.Selected[settings.Folder]=s.Id;
        Save();
        Sessions();
    }
    void ConnectClick(object sender,RoutedEventArgs e)
    {
        var s=Dialog.Attach(this,settings);
        if(s==null)return;
        settings.Folder=s.Folder;
        FolderLabel();
        settings.Conversations.RemoveAll(other=>other.Id==s.Id);
        settings.Conversations.Add(s);
        settings.Selected[settings.Folder]=s.Id;
        settings.Share=true;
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
        if(!LinksCurrent() || ((settings.SharingEnabled || !settings.TerminalMode) && (changed || Now>=nextLinkCheck)))_=SyncLinks();
        _=ScanActivity();
    }
    void StartSession(AccountRow row)
    {
        var existing=settings.Current();
        if(existing!=null && InTransfer(existing))throw new InvalidOperationException("자동 전환이 진행 중입니다.");
        if(existing!=null && (Outside(existing)!=null ||
            SessionActivity.Discover(settings.Profiles).Any(s=>s.SessionId==existing.Id)))
            throw new InvalidOperationException("다른 창에서 이 대화가 열려 있습니다. 먼저 해당 대화를 닫아 주세요.");
        Conversation? session=null;
        string[] args=[];
        if(settings.Share)
        {
            session=existing ?? new Conversation {Origin=row.Profile.Directory,Folder=settings.Folder};
            args=session.Arguments(existing==null);
        }
        if(session==null)
        {
            using var independent=cli!.Open(row.Profile,settings.Folder,args);
            var terminal=new RunningTerminal();
            terminal.Track(independent,row.Profile);
            settings.Independent.Add(terminal);
            Save();
            return;
        }
        StartShared(session,row.Profile,row.Who!,args,null);
        if(existing==null)settings.Conversations.Add(session);
        settings.Selected[settings.Folder]=session.Id;
        Save();
    }
}
