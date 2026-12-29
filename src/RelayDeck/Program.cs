using System.Windows;

namespace RelayDeck;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if(BrowserLogin.ForwardIfRequested(args) || DesktopLinks.ForwardIfRequested(args))return;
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
        if(args is ["--orca-limit",..])
        {
            OrcaSwitch.Run(args).GetAwaiter().GetResult();
            return;
        }
        Guid id=default;
        bool updated=args is ["--updated",var nonce] && Guid.TryParseExact(nonce,"N",out id);
        EventWaitHandle? startup=null;
        if(updated && !EventWaitHandle.TryOpenExisting(AppInstaller.StartupSignal(id),out startup))return;
        using var signal=startup;
        // Keep the interprocess lock shared with the previous release so both cannot resume a session.
        using var mutex=new Mutex(true,@"Local\QuotaDesk_96382C0C",out var first);
        if(!first)
        {
            if(!updated && !DashboardTray.TryShowExisting())
                MessageBox.Show("대시보드가 이미 실행 중입니다. 작업 표시줄을 확인하세요.","RelayDeck");
            return;
        }
        bool initialized=false,confirmed=false;
        try
        {
            var app=new Application();
            var window=new MainWindow();
            if(signal!=null)
            {
                // Confirm on the UI thread after the first frame and the initial
                // crash window. A stalled dispatcher cannot acknowledge startup.
                async void ConfirmStartup(object? sender,EventArgs e)
                {
                    window.ContentRendered-=ConfirmStartup;
                    await Task.Delay(2500);
                    if(!window.IsLoaded)return;
                    confirmed=signal.Set();
                    if(confirmed)_=Task.Run(()=>AppInstaller.Cleanup(id));
                }
                window.ContentRendered+=ConfirmStartup;
            }
            initialized=true;
            app.Run(window);
        }
        catch(Exception e)
        {
            Environment.ExitCode=1;
            if(updated && !confirmed)return; // The installer reports the outcome after recovery.
            string message=initialized ? "대시보드 실행 중 오류가 발생했습니다. 앱을 다시 열어 주세요." :
                "대시보드를 열 수 없습니다. 기존 설정과 접근 권한을 확인하세요.\n"+Preferences.Root;
            MessageBox.Show(message+"\n"+e.GetType().Name,"RelayDeck",MessageBoxButton.OK,MessageBoxImage.Error);
        }
        finally { mutex.ReleaseMutex(); }
    }
}
