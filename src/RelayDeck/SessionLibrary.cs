using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RelayDeck;

internal sealed record LibraryItem(SessionEntry Entry,string Account,bool Active)
{
    public string Date=>Entry.Updated.LocalDateTime.ToString("yy.MM.dd  HH:mm");
    public string State=>Active ? "● 실행 중   " : "";
    public string Detail=>Account+"   ·   "+(Entry.Missing ? "원래 폴더 없음   ·   " : "")+Entry.Folder+"   ·   "+Entry.Id.ToString("D")[..8];
    public bool Matches(string keyword)=>Entry.Caption.Contains(keyword,StringComparison.OrdinalIgnoreCase) ||
        Detail.Contains(keyword,StringComparison.OrdinalIgnoreCase) || Entry.Id.ToString("D").Contains(keyword,StringComparison.OrdinalIgnoreCase);
}

public partial class MainWindow
{
    SessionCatalog catalog=new();
    List<SessionEntry> entries=[];
    Profile[] indexedProfiles=[];
    DateTimeOffset nextCatalogScan;
    bool loadingLibrary;

    async Task RefreshLibrary()
    {
        if(loadingLibrary || closed.IsCancellationRequested)return;
        if(!settings.Share)
        {
            entries.Clear();
            catalog=new();
            indexedProfiles=[];
            LibraryCount.Text="";
            return;
        }
        var profiles=settings.Profiles.ToArray();
        loadingLibrary=true;
        if(entries.Count==0)LibraryCount.Text="조회 중";
        try
        {
            var result=await Task.Run(()=>catalog.Scan(profiles,closed.Token));
            if(closed.IsCancellationRequested || !settings.Share || !profiles.SequenceEqual(settings.Profiles))return;
            indexedProfiles=profiles;
            entries=result;
            LibraryCount.Text=entries.Count.ToString("N0");
            SessionLabels();
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested) { }
        finally
        {
            loadingLibrary=false;
            nextCatalogScan=Now.AddSeconds(30);
            if(!closed.IsCancellationRequested)
            {
                if(!settings.Share || !profiles.SequenceEqual(settings.Profiles))_=RefreshLibrary();
                else if(Library.IsOpen)ShowEntries();
            }
        }
    }

    void LibraryClick(object sender,RoutedEventArgs e)=>Library.IsOpen=true;
    void LibraryOpened(object sender,EventArgs e)
    {
        LibraryPanel.Width=Math.Min(650,SystemParameters.WorkArea.Width-24);
        SessionList.Height=Math.Clamp(SystemParameters.WorkArea.Height-350,120,304);
        Query.Clear();
        ShowEntries();
        Query.Focus();
        _=RefreshLibrary();
    }
    void RefreshLibraryClick(object sender,RoutedEventArgs e)=>_=RefreshLibrary();
    void QueryChanged(object sender,TextChangedEventArgs e)
    {
        if(Library.IsOpen)ShowEntries();
    }
    void ShowEntries()
    {
        var selected=(SessionList.SelectedItem as LibraryItem)?.Entry.FileName;
        var live=discovered.Select(s=>s.SessionId).ToHashSet();
        var items=new List<LibraryItem>();
        var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string account(string origin)=>settings.Profiles.FirstOrDefault(p=>
            p.Directory.Equals(origin,StringComparison.OrdinalIgnoreCase))?.Label ?? "기존 연결";
        foreach(var s in settings.Conversations)if(s.Running() || InTransfer(s))live.Add(s.Id);
        foreach(var entry in entries)
        {
            if(!settings.Profiles.Any(p=>p.Directory.Equals(entry.Origin,StringComparison.OrdinalIgnoreCase)))continue;
            known.Add(entry.FileName);
            items.Add(new(entry,account(entry.Origin),live.Contains(entry.Id)));
        }
        // Include old manual links and new windows that have not yet written a transcript.
        foreach(var s in settings.Conversations)
        {
            if(known.Contains(s.FileName) || items.Any(i=>i.Entry.Id==s.Id) ||
               !settings.Profiles.Any(p=>p.Directory.Equals(s.Origin,StringComparison.OrdinalIgnoreCase)))continue;
            if(s.FileName!="" && !File.Exists(s.FileName) && !live.Contains(s.Id))continue;
            items.Add(new(new(s.Id,s.Origin,s.FileName,s.Folder,s.Created,""),account(s.Origin),live.Contains(s.Id)));
        }
        string keyword=Query.Text.Trim();
        var results=items.Where(i=>keyword=="" || i.Matches(keyword)).OrderByDescending(i=>i.Entry.Updated).ToList();
        SearchHint.Visibility=Query.Text=="" ? Visibility.Visible : Visibility.Collapsed;
        if(SessionList.ItemsSource is not List<LibraryItem> prior || !prior.SequenceEqual(results))
        {
            SessionList.ItemsSource=results;
            var chosen=results.FirstOrDefault(i=>i.Entry.FileName==selected);
            if(chosen!=null)SessionList.SelectedItem=chosen;
            else if(results.Count>0)SessionList.ScrollIntoView(results[0]);
        }
        LibraryStatus.Text=loadingLibrary && items.Count==0 ? "목록을 불러오는 중…" :
            $"{results.Count:N0}개   ·   최근 활동순";
        NoResults.Text=results.Count>0 || loadingLibrary ? "" :
            keyword!="" ? "일치하는 대화가 없습니다." : "저장된 대화가 없습니다. 계정에서 새 대화를 시작하세요.";
    }
    void LibraryKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){Library.IsOpen=false;e.Handled=true;}
        else if(e.Key==Key.Down && Query.IsKeyboardFocusWithin && SessionList.Items.Count>0)
        {
            SessionList.SelectedIndex=0;
            SessionList.Focus();
            e.Handled=true;
        }
        else if(e.Key==Key.Enter && SessionList.Items.Count>0)
        {
            var item=SessionList.SelectedItem as LibraryItem ?? (LibraryItem)SessionList.Items[0];
            SelectEntry(item.Entry);
            e.Handled=true;
        }
    }
    void PickSessionClick(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is DependencyObject child &&
            ItemsControl.ContainerFromElement(SessionList,child) is ListBoxItem {DataContext:LibraryItem item})
            SelectEntry(item.Entry);
    }

    internal void SelectEntry(SessionEntry entry)
    {
        if(opening || !settings.Share)return;
        Library.IsOpen=false;
        var s=settings.Conversations.FirstOrDefault(c=>c.Id==entry.Id);
        if(s!=null && s.FileName!="" && !s.FileName.Equals(entry.FileName,StringComparison.OrdinalIgnoreCase))
        {
            // Two copies can have the same session ID. Respect the exact file chosen, never replace a live link.
            if(s.Running() || InTransfer(s)){Warn("같은 ID의 대화가 이미 열려 있습니다. 해당 창을 먼저 닫아 주세요.");return;}
            settings.Conversations.Remove(s);
            s=null;
        }
        if(s==null)
        {
            s=new Conversation {Id=entry.Id,Folder=Directory.Exists(entry.Folder) ? entry.Folder : Recovery(entry.Id),
                Origin=entry.Origin,FileName=entry.FileName,Created=entry.Updated};
            settings.Conversations.Add(s);
        }
        else if(!s.Running() && !InTransfer(s))
        {
            if(s.FileName=="" && entry.FileName!="")s.FileName=entry.FileName;
            if(IsRecovery(s.Folder) && Directory.Exists(entry.Folder))s.Folder=entry.Folder;
        }
        SetFolder(s.Folder,s);
        relayMessage="";
        Save();
        Sessions();
    }
}
