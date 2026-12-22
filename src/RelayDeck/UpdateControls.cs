using System.Diagnostics;
using System.Windows;

namespace RelayDeck;

internal sealed partial class Dialog
{
    internal static bool OfferUpdate(MainWindow owner,AppRelease update)
    {
        var dialog=new Dialog(owner,"RelayDeck 새 버전","업데이트 후 다시 시작");
        dialog.body.Children.Add(Caption($"현재 {AppRelease.Current}   →   새 버전 {update.Version}"));
        dialog.body.Children.Add(Info(update.Notes.Length==0 ? "새 버전을 설치할 수 있습니다." : update.Notes));
        dialog.body.Children.Add(Info("RelayDeck만 다시 시작합니다. 열린 Claude Desktop 창과 계정 설정은 유지됩니다."));
        dialog.accept.Click+=(_,_)=>dialog.DialogResult=true;
        return dialog.ShowDialog()==true;
    }
}

public partial class MainWindow
{
    AppRelease? available;
    bool installing;
    bool CanInstall()=>!opening && !switchingDesktop && !Syncing && !watches.Any() &&
        !accounts.Any(a=>a.SigningIn || a.Launching) && saved;

    async Task CheckRelease(bool manual)
    {
        AppUpdate.IsEnabled=false;
        AppUpdate.Content="업데이트 확인 중…";
        try
        {
            var release=await Task.Run(()=>AppRelease.Latest(AppRelease.Current,closed.Token));
            if(closed.IsCancellationRequested)return;
            available=release;
            AppUpdate.Content=release==null ? "업데이트 확인" : "새 버전 업데이트";
            AppUpdate.Background=Ui.Brush(release==null ? "#FFFFFF" : "#E2EAFF");
            AppUpdate.ToolTip=release==null ? "RelayDeck "+AppRelease.Current+" · 최신 버전" : "RelayDeck "+release.Version+" 설치";
            if(manual && release==null)MessageBox.Show(this,"최신 버전을 사용 중입니다.\nRelayDeck "+AppRelease.Current,"RelayDeck");
        }
        catch(Exception)
        {
            if(closed.IsCancellationRequested)return;
            DiagnosticsLog.Record(storageRoot,"update","check-failed");
            AppUpdate.Content="업데이트 재확인";
            AppUpdate.ToolTip="업데이트를 확인하지 못했습니다. 인터넷 연결을 확인하고 잠시 후 다시 시도하세요.";
            if(manual && MessageBox.Show(this,"업데이트를 확인하지 못했습니다. 인터넷 연결을 확인하고 잠시 후 다시 시도하세요.\nGitHub가 짧은 시간의 반복 확인을 제한할 수 있습니다.\n\nGitHub 릴리스 페이지를 열까요?",
                "RelayDeck",MessageBoxButton.YesNo,MessageBoxImage.Information)==MessageBoxResult.Yes)
            {
                try {using var browser=Process.Start(new ProcessStartInfo(AppRelease.Page){UseShellExecute=true});}
                catch {Warn(AppRelease.Page);}
            }
        }
        finally {AppUpdate.IsEnabled=true;}
    }

    async void AppUpdateClick(object sender,RoutedEventArgs args)
    {
        if(installing)return;
        if(available==null)await CheckRelease(true);
        if(closed.IsCancellationRequested || available is not {} release || !Dialog.OfferUpdate(this,release))return;
        if(!CanInstall())
        {
            Warn("로그인, 계정 전환, 세션 동기화 또는 자동 전환 감시가 끝나고 설정이 저장된 뒤 다시 시도하세요.");
            return;
        }
        installing=true;
        AppUpdate.IsEnabled=false;
        AppUpdate.Content="다운로드 중…";
        try
        {
            var bytes=await Task.Run(()=>release.Download(closed.Token));
            if(closed.IsCancellationRequested)return;
            if(!CanInstall() || !IsEnabled || OwnedWindows.Count!=0)
            {
                Warn("다른 작업이 시작되어 업데이트를 보류했습니다. 작업을 마친 후 다시 시도하세요.");
                return;
            }
            AppUpdate.Content="업데이트 중…";
            IsEnabled=false;
            sessionClock.Stop();
            clock.Stop();
            await Task.Run(()=>AppInstaller.Stage(release,bytes));
            Close();
        }
        catch(Exception ex)
        {
            if(closed.IsCancellationRequested)return;
            DiagnosticsLog.Record(storageRoot,"update","failed");
            available=null;
            IsEnabled=true;
            if(testRoot==null){sessionClock.Start();clock.Start();}
            AppUpdate.Content="업데이트 재확인";
            AppUpdate.Background=Ui.Brush("#FFFFFF");
            Warn(ex is InvalidDataException ? "업데이트 파일의 버전이나 SHA-256이 일치하지 않아 설치하지 않았습니다."
                : "업데이트를 시작하지 못했습니다. 네트워크와 실행 파일 폴더의 쓰기 권한을 확인하세요.");
        }
        finally {installing=false;AppUpdate.IsEnabled=true;}
    }
}
