using System.IO.Pipes;
using System.Text.Json;

namespace RelayDeck;

// Only routing metadata crosses the per-launch local pipe. No prompt, error text or login is saved.
internal sealed record RelaySignal(Guid Session,string Kind,string Model,string Prompt)
{
    public static RelaySignal? Parse(JsonElement data)
    {
        if(data.Str("agent_id")!="" || !Guid.TryParse(data.Str("session_id"),out var session))return null;
        string name=data.Str("hook_event_name");
        string kind=name switch
        {
            "SessionStart"=>"start",
            "UserPromptSubmit"=>"prompt",
            "PostModelSwitch"=>"model",
            "Stop"=>"done",
            "StopFailure" when data.Str("error")=="rate_limit"=>"limit",
            "StopFailure"=>"other",
            _=>""
        };
        if(kind=="")return null;
        string model=data.Str(name=="PostModelSwitch" ? "to_model" : "model");
        string prompt=data.Str("prompt_id");
        return new(session,kind,model.Length<=160 ? model : "",prompt.Length<=128 ? prompt : "");
    }

    public static string Pipe(Guid id)=>"RelayDeck-"+id.ToString("N");

    // guide: the model-guide hook address, given only when the CLI is new enough for those hooks.
    public static string Settings(Guid channel,string exe,string? guide=null)
    {
        var entries=new Dictionary<string,object>();
        // Keep the event list compatible with 2.1.310. Unknown hooks block interactive startup.
        foreach(string name in new[]{"SessionStart","UserPromptSubmit","PostModelSwitch","Stop","StopFailure"})
            entries[name]=new[]{new {hooks=new[]{new {type="command",command=exe,
                args=new[]{"--relay-event",channel.ToString("N")},timeout=4}}}};
        if(guide!=null)ModelGuides.AddHooks(entries,guide);
        return JsonSerializer.Serialize(new {hooks=entries});
    }

    // Runs in a short-lived helper process launched directly by Claude Code.
    public static async Task Forward(string nonce,Stream stdin)
    {
        if(!Guid.TryParseExact(nonce,"N",out var id))return;
        using var timeout=new CancellationTokenSource(2200);
        try
        {
            using var doc=await JsonDocument.ParseAsync(stdin,cancellationToken:timeout.Token);
            if(Parse(doc.RootElement) is not {} signal)return;
            await using var client=new NamedPipeClientStream(".",Pipe(id),PipeDirection.Out,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(400,timeout.Token);
            await JsonSerializer.SerializeAsync(client,signal,cancellationToken:timeout.Token);
            await client.FlushAsync(timeout.Token);
        }
        catch(Exception) { /* No listener or unsupported input must never block Claude Code. */ }
    }
}

internal sealed class RelayWatch : IDisposable
{
    public readonly Guid Channel=Guid.NewGuid();
    public readonly Conversation Session;
    public Profile Profile;
    public readonly Identity User;
    public readonly HashSet<string> Tried;
    public readonly CancellationTokenSource Lifetime = new();
    public string Model="";
    public string Prompt="";
    public System.Diagnostics.Process? Child;
    public bool Pending,Listening,InTurn;
    public CancellationTokenSource? Attempt;
    public bool Confirmed;
    public RelayWatch(Conversation s,Profile profile,Identity user,HashSet<string>? tried=null)
    {
        Session=s;Profile=profile;User=user;
        Tried=tried ?? new(StringComparer.OrdinalIgnoreCase);
        Tried.Add(user.Email);
    }
    public void Cancel()
    {
        Attempt?.Cancel();
    }
    public void Dispose(){ Cancel(); Lifetime.Cancel(); Child?.Dispose(); }

    // The listener is created before the terminal opens. Callbacks run on the WPF dispatcher.
    public async Task Listen(Action<RelaySignal> receive,Action disconnected)
    {
        var ct=Lifetime.Token;
        try
        {
            while(!ct.IsCancellationRequested)
            {
                await using var server=new NamedPipeServerStream(RelaySignal.Pipe(Channel),PipeDirection.In,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                Listening=true;
                await server.WaitForConnectionAsync(ct);
                using var time=CancellationTokenSource.CreateLinkedTokenSource(ct);
                time.CancelAfter(2200);
                RelaySignal? signal;
                try { signal=await JsonSerializer.DeserializeAsync<RelaySignal>(server,cancellationToken:time.Token); }
                catch(Exception e) when(e is IOException or JsonException or OperationCanceledException) {continue;}
                if(!ct.IsCancellationRequested && signal is {Kind:not null, Model:not null, Prompt:not null})receive(signal);
            }
        }
        catch(Exception) { if(!ct.IsCancellationRequested)disconnected(); }
        finally {Listening=false;}
    }
}
