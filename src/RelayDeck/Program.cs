using System.Windows;

namespace RelayDeck;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if(BrowserLogin.ForwardIfRequested(args))return;
        if(args is ["--install-update",var key,var pid] && Guid.TryParseExact(key,"N",out var updateId) && int.TryParse(pid,out var parent))
        {
            AppInstaller.Install(updateId,parent);
            return;
        }
        if(args is ["--relay-event",var channel])
        {
            RelaySignal.Forward(channel,Console.OpenStandardInput()).GetAwaiter().GetResult();
            return;
        }
        // Keep the interprocess lock shared with the previous release so both cannot resume a session.
        using var mutex=new Mutex(true,@"Local\QuotaDesk_96382C0C",out var first);
        if(!first) {MessageBox.Show("대시보드가 이미 실행 중입니다. 작업 표시줄을 확인하세요.","RelayDeck");return;}
        bool initialized=false;
        try
        {
            var app=new Application();
            var window=new MainWindow();
            if(args is ["--updated",var nonce] && Guid.TryParseExact(nonce,"N",out var id))
                _=Task.Run(()=>AppInstaller.Cleanup(id));
            initialized=true;
            app.Run(window);
        }
        catch(Exception e)
        {
            Environment.ExitCode=1;
            string message=initialized ? "대시보드 실행 중 오류가 발생했습니다. 앱을 다시 열어 주세요." :
                "대시보드를 열 수 없습니다. 기존 설정과 접근 권한을 확인하세요.\n"+Preferences.Root;
            MessageBox.Show(message+"\n"+e.GetType().Name,"RelayDeck",MessageBoxButton.OK,MessageBoxImage.Error);
        }
        finally { mutex.ReleaseMutex(); }
    }
}
