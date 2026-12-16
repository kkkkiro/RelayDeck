using System.Windows;

namespace RelayDeck;

public partial class MainWindow
{
    bool connectingResets;
    internal Action<Microsoft.Web.WebView2.Core.CoreWebView2,Identity>? TestResetPage {get;init;}
    Task<(List<ResetGrant>? Grants,string? Status)> ReadResetPage(string key,Identity who,
        List<WindowLimit> limits,Window? owner=null,string? progress=null)
    {
        var mock=testRoot!=null ? TestResetPage : null;
        if(testRoot!=null && mock==null)throw new InvalidOperationException();
        return ResetWeb.Read(storageRoot,key,who,limits,closed.Token,owner,
            mock==null ? null : web=>mock(web,who),progress);
    }
    bool WebLinked(AccountRow row)=>ResetWeb.Key(row.Profile,row.Who) is {} key &&
        ResetWeb.IsLinked(settings.ResetWebProfiles.Contains(key),row.WebStatus);

    internal AccountRow[] WebCandidates()=>accounts.Where(r=>ResetWeb.Key(r.Profile,r.Who)!=null &&
        !r.Duplicate).ToArray();

    void UpdateResetButton(bool processing)
    {
        var eligible=WebCandidates();
        int linked=eligible.Count(WebLinked);
        ConnectAllResets.Visibility=eligible.Length>0 ? Visibility.Visible : Visibility.Collapsed;
        ConnectAllResets.Content=$"계정 선택  ·  웹 {linked}/{eligible.Length}";
        ConnectAllResets.ToolTip="등록된 계정 중 조회할 계정을 선택합니다. 숫자는 전용 웹 연결 수입니다.";
        ConnectAllResets.IsEnabled=!processing && !connectingResets && cli!=null &&
            !eligible.Any(r=>r.SigningIn || r.Launching);
    }

    async void ConnectAllResetsClick(object sender,RoutedEventArgs e)=>await ChooseResetAccounts();

    async Task ChooseResetAccounts(AccountRow? initial=null)
    {
        if(connectingResets || active!=0 || updating || cli==null)return;
        connectingResets=true;
        try
        {
            var eligible=WebCandidates();
            if(eligible.Length==0 || (initial!=null && !eligible.Contains(initial)))return;
            var choice=Dialog.PickResets(this,eligible,WebLinked,initial);
            if(choice.Selected.Length==0 || closed.IsCancellationRequested)return;
            var selected=choice.Selected.Where(accounts.Contains).ToArray();
            if(!choice.Connect)
            {
                await Task.WhenAll(selected.Select(Fetch));
                return;
            }
            var pending=selected.Where(r=>!WebLinked(r)).Select(r=>(Row:r,User:r.Who)).ToArray();
            for(int i=0;i<pending.Length;i++)
            {
                var (row,expected)=pending[i];
                if(closed.IsCancellationRequested || !accounts.Contains(row) || row.Who!=expected) return;
                if(row.Error!=null || row.Limits.All(l=>l.Key!="week" || l.Resets==null))
                {
                    Warn("‘"+row.Profile.Label+"’의 주간 한도를 먼저 새로고침하세요.");
                    return;
                }
                if(!await ManageResets(row,false,progress:$"{i+1} / {pending.Length}"))return;
            }
            // Confirm that all profiles still work after their setup windows close.
            if(!closed.IsCancellationRequested)await Task.WhenAll(selected.Select(Fetch));
        }
        catch(Exception) when(closed.IsCancellationRequested){ }
        finally {connectingResets=false;if(!closed.IsCancellationRequested)Repaint();}
    }

    async Task<bool> ManageResets(AccountRow row,bool disconnect,bool removing=false,string? progress=null)
    {
        if((connectingResets && progress==null) || row.Busy || row.SigningIn || row.Launching || !accounts.Contains(row) ||
           row.Who is not {} who || ResetWeb.Key(row.Profile,who) is not {} key)return false;
        if(disconnect && !removing && MessageBox.Show(this,
            "‘"+row.Profile.Label+"’의 자동 조회를 끄고 전용 브라우저의 로그인 정보를 지울까요?\nClaude Desktop과 Chrome 로그인은 유지됩니다.",
            "초기화권 연결 해제",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return false;
        if(!disconnect && (cli==null || row.Error!=null))return false;
        bool fresh=!disconnect && !settings.ResetWebProfiles.Contains(key);
        row.Busy=true;
        active++;
        Repaint();
        try
        {
            if(disconnect)
            {
                settings.ResetWebProfiles.Remove(key);
                Save();
                row.WebStatus=null;
                row.Update(new(who,row.Limits),row.Checked??Now);
                await ResetWeb.Forget(storageRoot,key);
                return true;
            }
            var result=await ReadResetPage(key,who,row.Limits,this,progress);
            if(result.Grants==null)
            {
                if(result.Status!=null)Warn("초기화권을 확인할 수 없습니다. WebView2와 웹 로그인 상태를 확인하세요.");
                return false;
            }
            // The user may have changed their CLI login during the interactive sign-in.
            if(!accounts.Contains(row) || row.Who!=who || (await cli!.Check(row.Profile,closed.Token)).User!=who)
            {
                Warn("로그인이 바뀌어 연결하지 않았습니다. 계정을 새로고침하세요.");
                return false;
            }
            settings.ResetWebProfiles.Add(key);
            Save();
            row.WebStatus=null;
            row.Update(new(who,row.Limits,Grants:result.Grants,WebReading:Now),row.Checked??Now);
            return true;
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested) { }
        catch(Exception)
        {
            if(!closed.IsCancellationRequested)Warn(disconnect ?
                "자동 조회는 껐지만 전용 브라우저 데이터를 지우지 못했습니다." :
                "초기화권 연결에 실패했습니다. 계정과 인터넷 연결을 확인하세요.");
        }
        finally
        {
            if(fresh && !settings.ResetWebProfiles.Contains(key) && !closed.IsCancellationRequested)
            {
                try {await ResetWeb.Forget(storageRoot,key);}
                catch(Exception){Warn("연결되지 않은 전용 브라우저의 데이터를 지우지 못했습니다.");}
            }
            active--;
            row.Busy=false;
            if(!closed.IsCancellationRequested)Repaint();
        }
        return false;
    }
}
