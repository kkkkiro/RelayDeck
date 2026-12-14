using System.Windows;

namespace RelayDeck;

public partial class MainWindow
{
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
        var current=settings.Current();
        string? owner=current?.Running()==true ? current.RunningProfile : Outside(current)?.RunningProfile;
        bool changed=false;
        List<string> names=[];
        foreach(var row in accounts)
        {
            var activity=counts.GetValueOrDefault(row.Profile.Directory);
            bool selected=string.Equals(owner,row.Profile.Directory,StringComparison.OrdinalIgnoreCase);
            if(row.Activity!=activity || row.OwnsSession!=selected)changed=true;
            row.Activity=activity;
            row.OwnsSession=selected;
            if(activity.Total>0)names.Add(row.Profile.Label);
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
            var result=await Task.Run(()=>SessionActivity.Discover(profiles));
            if(closed.IsCancellationRequested)return;
            result.RemoveAll(session=>tracked.Contains((session.Pid,session.SessionId)));
            var current=settings.Current();
            var previous=Outside(current);
            bool changed=!discovered.SequenceEqual(result);
            discovered=result;
            if(previous!=Outside(current))Sessions();
            else if(UpdateActivity())Repaint();
            if(changed && Library.IsOpen)ShowEntries();
        }
        finally {scanning=false;}
    }

    void Sessions()
    {
        var current=settings.Current();
        var outside=Outside(current);
        bool running=current!=null && (current.Running() || InTransfer(current) || outside!=null);
        Sharing.IsChecked=settings.Share;
        Sharing.IsEnabled=!opening;
        ChooseFolder.IsEnabled=!opening && !running;
        LibraryButton.IsEnabled=!opening && settings.Share;
        NewSession.Visibility=current==null ? Visibility.Collapsed : Visibility.Visible;
        NewSession.IsEnabled=!opening;
        foreach(var row in accounts)
        {
            row.SessionBusy=opening || running;
            row.Resume=current!=null;
        }
        UpdateActivity();
        SessionLabels();
        Repaint();
        if(IsLoaded && (!indexedProfiles.SequenceEqual(settings.Profiles) || !settings.Share && entries.Count>0))
            _=RefreshLibrary();
    }

    void SessionLabels()
    {
        var current=settings.Current();
        var outside=Outside(current);
        var entry=current==null ? null : entries.FirstOrDefault(e=>e.Id==current.Id &&
            (current.FileName=="" || e.FileName.Equals(current.FileName,StringComparison.OrdinalIgnoreCase)));
        string title=entry?.Caption ?? (current==null ? "" : "대화 "+current.Short);
        string? owner=accounts.FirstOrDefault(r=>r.OwnsSession)?.Profile.Label;
        SessionHint.Text=!settings.Share ? "계정별로 새 대화를 시작합니다." :
            current==null ? "계정에서 실행하면 새 대화가 열립니다. 이어가려면 전체 세션을 누르세요." :
            outside!=null ? (outside.Value.Desktop ? "Claude Desktop" : "다른 창")+"에서 열려 있습니다. 해당 대화를 닫으면 이어갈 수 있습니다.  ·  "+title :
            owner!=null ? owner+" 실행 중  ·  종료하려면 터미널에서 /exit  ·  "+title :
            "이어서  ·  "+title;
        SessionHint.ToolTip=SessionHint.Text+(current==null ? "" : "\n"+current.Id+"\n"+current.FileName);
        SessionHint.Foreground=Ui.Brush(outside!=null ? "#984C13" : "#3D5176");
        FolderLabel();
    }

    void ShareClick(object sender,RoutedEventArgs e)
    {
        settings.Share=Sharing.IsChecked==true;
        if(!settings.Share) { DisarmAll();relayMessage="";Library.IsOpen=false; }
        Save();
        Sessions();
        _=RefreshLibrary();
    }

    void NewSessionClick(object sender,RoutedEventArgs e)
    {
        settings.Selected.Remove(settings.Folder);
        if(!Directory.Exists(settings.Folder) || IsRecovery(settings.Folder))settings.Folder="";
        relayMessage="";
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
        if(changed) {Save();Sessions();_=RefreshLibrary();}
        _=ScanActivity();
    }
    void StartTerminal(AccountRow row)
    {
        var existing=settings.Current();
        if(existing!=null && InTransfer(existing))throw new InvalidOperationException("자동 전환이 진행 중입니다.");
        if(existing!=null && (Outside(existing)!=null ||
            SessionActivity.Discover(settings.Profiles).Any(s=>s.SessionId==existing.Id)))
            throw new InvalidOperationException("다른 창에서 이 대화가 열려 있습니다. 먼저 해당 대화를 닫아 주세요.");
        PrepareWorkspace(existing);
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
