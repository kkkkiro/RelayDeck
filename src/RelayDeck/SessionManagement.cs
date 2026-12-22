using System.Windows;

namespace RelayDeck;

public partial class MainWindow
{
    bool managingDesktop;
    DesktopBackups.Receipt? lastRestore;
    Task cleanup=Task.CompletedTask;
    DateTimeOffset nextCleanup;

    void ScheduleCleanup(bool force=false)
    {
        if(force)nextCleanup=default;
        if(!saved || managingDesktop || !cleanup.IsCompleted || Now<nextCleanup ||
            settings.BackupDays==0 && settings.BackupMiB==0)return;
        nextCleanup=Now.AddDays(1);
        int days=settings.BackupDays,mib=settings.BackupMiB;
        var preserve=lastRestore?.Previous;
        cleanup=Task.Run(()=>
        {
            try { new DesktopBackups(storageRoot).Prune(days,mib,closed.Token,preserve); }
            catch(OperationCanceledException) when(closed.IsCancellationRequested) { }
            catch(Exception){DiagnosticsLog.Record(storageRoot,"backup","failed");}
        });
    }

    void ManageSessionsClick(object sender,RoutedEventArgs e)
    {
        if(managingDesktop || settings.TerminalMode || opening)return;
        managingDesktop=true;
        SessionManager.IsEnabled=false;
        try
        {
            // Modal ownership prevents edits to the account list while a scan is in progress.
            var profiles=settings.Profiles.ToArray();
            var members=DesktopMembers();
            var dialog=new SessionManagerWindow(this,storageRoot,profiles,members,
                ()=>FindDesktops(profiles).ToArray(),Task.WhenAll(desktopTask??Task.CompletedTask,cleanup),
                settings.BackupDays,settings.BackupMiB,lastRestore);
            dialog.ShowDialog();
            lastRestore=dialog.Receipt;
        }
        finally
        {
            managingDesktop=false;
            nextDesktop=Now;
            if(!closed.IsCancellationRequested)Sessions();
        }
    }
}
