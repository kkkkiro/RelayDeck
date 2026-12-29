using System.Diagnostics;

namespace RelayDeck;

// Moves one Orca session to another account after its limit ran out. The launcher starts this without a window when
// Claude Code reports the failed turn, so it works whether or not RelayDeck is open.
internal sealed class OrcaSwitch(OrcaStore store,Preferences settings,Func<Profile,CancellationToken,Task<Readout>> fetch)
{
    // The folder whose projects all accounts share.
    internal string Shared {get;init;}=Preferences.DefaultConfig;

    // --orca-limit <data folder> <session> <launcher> <model> <Orca chat, or empty in a terminal>
    public static async Task Run(string[] args,Func<Profile,CancellationToken,Task<Readout>>? fetch=null,string? shared=null,string? cli=null)
    {
        if(args.Length!=6 || !Guid.TryParse(args[2],out var session) || !int.TryParse(args[3],out var launcher))return;
        string root=Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(args[1]))!;
        var link=cli==null ? new OrcaLink(root) : new OrcaLink(root) {Cli=cli};
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            if(link.Store.Load() is not {} state)return;
            // Several sessions can hit the same limit together. Each checks in turn.
            using var turn=new Semaphore(1,1,@"Local\RelayDeckOrcaSwitch");
            if(!turn.WaitOne(TimeSpan.FromSeconds(90)))return;
            try
            {
                var move=new OrcaSwitch(link.Store,Preferences.Load(root),fetch ?? new Claude(state.Claude,state.Script).Fetch) {Shared=shared ?? Preferences.DefaultConfig};
                await Task.Delay(1000,limit.Token); // The transcript can be written just after the report.
                if(await move.Target(session,args[4],limit.Token) is not {} target)
                {
                    DiagnosticsLog.Record(root,"orca","switch-none");
                    return;
                }
                await move.Move(session,launcher,target,args[5],link,limit.Token);
                DiagnosticsLog.Record(root,"orca","switched");
            }
            finally {turn.Release();}
        }
        catch(Exception e) when(e is OrcaLink.OrcaException or IOException or UnauthorizedAccessException or OperationCanceledException or
            InvalidOperationException or InvalidDataException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception)
        { DiagnosticsLog.Record(root,"orca","switch-failed"); }
    }

    LimitFailure? Failure(Guid session)=>LimitFailure.Latest(new Conversation {Id=session,Origin=Shared});

    // Null unless the turn really stopped at a limit, a fresh check confirms it, and another account has room.
    public async Task<OrcaAccount?> Target(Guid session,string model,CancellationToken token)
    {
        if(!store.AutoSwitch || store.Load() is not {} state || store.Bound(session) is not {} own || Failure(session) is not {} failure)return null;
        if(failure.Model!="")model=failure.Model;
        var profiles=settings.Profiles.Select(p=>(Profile:p,Account:state.Accounts.FirstOrDefault(a=>a.Id==OrcaLink.IdOf(p) && !a.Hidden)))
            .Where(p=>p.Account!=null).ToArray();
        if(profiles.FirstOrDefault(p=>p.Account!.Id==own).Profile is not {} current)return null;
        var source=await fetch(current,token);
        if(!RelayPolicy.Exhausted(source,model,DateTimeOffset.Now))return null;
        var others=await Task.WhenAll(profiles.Where(p=>p.Profile!=current).Select(async p=>(p.Profile,Data:await fetch(p.Profile,token))));
        var best=RelayPolicy.Best(settings.PreferSoonestReset,model,others.Where(o=>o.Data.User is {} user &&
            !user.Email.Equals(source.User!.Email,StringComparison.OrdinalIgnoreCase)),DateTimeOffset.Now);
        // The person may have sent something else, moved the session or turned this off while the limits were checked.
        if(best==null || !store.AutoSwitch || store.Bound(session)!=own || Failure(session)?.Message!=failure.Message)return null;
        return profiles.First(p=>p.Profile==best).Account;
    }

    public async Task Move(Guid session,int launcher,OrcaAccount target,string chat,OrcaLink link,CancellationToken token)
    {
        store.Bind(session,target.Id);
        using var running=Process.GetProcesses().FirstOrDefault(p=>p.Id==launcher);
        if(running==null || !EventWaitHandle.TryOpenExisting(OrcaStore.RestartSignal(launcher),out var signal))return; // Closed. It reopens on the new account.
        using(signal)
        {
            // A terminal is continued by its launcher. A chat is started again by Orca when it gets a message.
            if(chat=="")store.Move(launcher,session);
            signal.Set();
        }
        if(chat=="")return;
        await running.WaitForExitAsync(token);
        await link.Send(chat,OrcaStore.ContinuePrompt,token);
    }
}
