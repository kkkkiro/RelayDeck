using System.Windows;

namespace RelayDeck;

public partial class MainWindow
{
    async Task ManageResets(AccountRow row,bool disconnect,bool removing=false)
    {
        if(row.Busy || row.SigningIn || row.Launching || !accounts.Contains(row) ||
           row.Who is not {} who || ResetWeb.Key(row.Profile,who) is not {} key)return;
        if(disconnect && !removing && MessageBox.Show(this,
            "‘"+row.Profile.Label+"’의 자동 조회를 끄고 전용 브라우저의 로그인 정보를 지울까요?\nClaude Desktop과 Chrome 로그인은 유지됩니다.",
            "초기화권 연결 해제",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        if(!disconnect && (cli==null || row.Error!=null))return;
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
                return;
            }
            var result=await ResetWeb.Read(storageRoot,key,who,row.Limits,closed.Token,this);
            if(result.Grants==null)
            {
                if(result.Status!=null)Warn("초기화권을 확인할 수 없습니다. WebView2와 웹 로그인 상태를 확인하세요.");
                return;
            }
            // The user may have changed their CLI login during the interactive sign-in.
            if(!accounts.Contains(row) || row.Who!=who || (await cli!.Check(row.Profile,closed.Token)).User!=who)
            {
                Warn("로그인이 바뀌어 연결하지 않았습니다. 계정을 새로고침하세요.");
                return;
            }
            settings.ResetWebProfiles.Add(key);
            Save();
            row.WebStatus=null;
            row.Update(new(who,row.Limits,Grants:result.Grants),row.Checked??Now);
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
    }
}
