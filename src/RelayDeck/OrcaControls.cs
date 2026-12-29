using System.Windows;

namespace RelayDeck;

public partial class MainWindow
{
    OrcaLink? orcaLink;
    internal OrcaLink Orca=>orcaLink??=new(storageRoot);
    bool orcaChecked;
    internal string[] OrcaMissing {get;private set;}=[];

    // Returns the problem to show, or null.
    internal async Task<string?> ConnectOrca(bool connect)
    {
        try
        {
            if(connect)
            {
                if(cli==null)return "Claude Code를 찾지 못했습니다. 실행 파일 경로를 먼저 확인하세요.";
                OrcaMissing=await Orca.Connect(cli,accounts.ToArray(),closed.Token);
                orcaChecked=true;
            }
            else await Orca.Disconnect(closed.Token);
            settings.OrcaConnected=connect;
            Save();
            return null;
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested){return null;}
        catch(OrcaLink.OrcaException e)
        {
            DiagnosticsLog.Record(storageRoot,"orca","failed");
            return e.Message;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            DiagnosticsLog.Record(storageRoot,"orca","failed");
            return "Orca 연결 파일을 저장하거나 실행하지 못했습니다.";
        }
    }

    // Keeps the names and limits in Orca's panel current. Orca may be closed, so a failure waits for the next check.
    async Task SyncOrca()
    {
        if(!settings.OrcaConnected || cli is not {} claude || !Orca.Installed || closed.IsCancellationRequested)return;
        try
        {
            if(!orcaChecked)
            {
                await Orca.Upgrade(closed.Token);
                orcaChecked=true;
            }
            OrcaMissing=await Orca.Update(claude,accounts.ToArray(),closed.Token);
        }
        catch(OperationCanceledException) when(closed.IsCancellationRequested) { }
        catch(Exception e) when(e is OrcaLink.OrcaException or IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or InvalidOperationException)
        { DiagnosticsLog.Record(storageRoot,"orca","unavailable"); }
    }
}
