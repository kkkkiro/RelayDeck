using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RelayDeck;

// Lets Orca start each Claude session with its own account. Every account in RelayDeck is offered. One that Orca is
// also signed in to runs from Orca's folder, which shares the skills and history there; the others run from RelayDeck's.
// Neither credential file is ever opened.
internal sealed class OrcaLink(string storageRoot)
{
    internal const string PluginKey="local.relaydeck-accounts";
    readonly SemaphoreSlim gate=new(1);
    readonly OrcaStore store=new(Path.Combine(storageRoot,"orca"));
    internal OrcaStore Store=>store;
    internal string Cli {get;init;}=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs","orca","resources","bin","orca.exe");
    internal string UserData {get;init;}=Environment.GetEnvironmentVariable("ORCA_USER_DATA_PATH") is {Length:>0} set ? set :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"orca");
    internal string LauncherPath=>Path.Combine(store.Root,"bin",OrcaStore.Launcher);
    string PluginFolder=>Path.Combine(store.Root,"plugin");
    public bool Installed=>File.Exists(Cli);

    internal sealed record Login(string Id,string Email,string Organization,string Home);
    internal sealed class OrcaException(string message) : Exception(message);

    async Task<JsonElement> Run(CancellationToken token,params string[] args)
    {
        var start=new ProcessStartInfo(Cli) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,StandardOutputEncoding=new UTF8Encoding(false),StandardErrorEncoding=new UTF8Encoding(false)};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        start.ArgumentList.Add("--json");
        // Always this computer's own Orca, not a remote one that a parent terminal pointed at.
        foreach(var key in new[]{"ORCA_ENVIRONMENT","ORCA_PAIRING_CODE","ORCA_REMOTE_PAIRING","ELECTRON_RUN_AS_NODE"})start.Environment.Remove(key);
        using var process=Process.Start(start)!;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var output=process.StandardOutput.ReadToEndAsync(limit.Token);
            var errors=process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);
            await errors;
            using var doc=JsonDocument.Parse(await output);
            return doc.RootElement.Clone();
        }
        catch(OperationCanceledException)
        {
            try {process.Kill(entireProcessTree:true);} catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            token.ThrowIfCancellationRequested();
            throw new OrcaException("Orca가 응답하지 않습니다.");
        }
        catch(JsonException){throw new OrcaException("Orca의 응답을 읽을 수 없습니다.");}
    }
    static bool Ok(JsonElement reply)=>reply.Field("ok").ValueKind==JsonValueKind.True;
    static JsonElement Result(JsonElement reply,string problem)=>Ok(reply) ? reply.Field("result") : throw new OrcaException(problem);

    // The one setting that Orca's own CLI does not offer, sent the way that CLI talks to the app.
    async Task<JsonElement> Call(string method,object? parameters,CancellationToken token)
    {
        const string closed="Orca를 실행한 뒤 다시 시도하세요.";
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var runtime=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(UserData,"orca-runtime.json"),limit.Token));
            var pipe=runtime.RootElement.Field("transports") is {ValueKind:JsonValueKind.Array} list ?
                list.EnumerateArray().FirstOrDefault(t=>t.Str("kind")=="named-pipe").Str("endpoint") : "";
            const string prefix=@"\\.\pipe\";
            if(!pipe.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new OrcaException(closed);
            await using var client=new NamedPipeClientStream(".",pipe[prefix.Length..],PipeDirection.InOut,PipeOptions.Asynchronous);
            await client.ConnectAsync(5000,limit.Token);
            string id=Guid.NewGuid().ToString("N");
            var request=JsonSerializer.Serialize(new {id,authToken=runtime.RootElement.Str("authToken"),method,@params=parameters});
            await client.WriteAsync(Encoding.UTF8.GetBytes(request+"\n"),limit.Token);
            using var reader=new StreamReader(client,Encoding.UTF8);
            while(await reader.ReadLineAsync(limit.Token) is {} line)
            {
                using var reply=JsonDocument.Parse(line);
                if(reply.RootElement.Str("id")==id && reply.RootElement.Field("ok").ValueKind is JsonValueKind.True or JsonValueKind.False)
                    return Result(reply.RootElement.Clone(),"Orca가 설정 변경을 거부했습니다.");
            }
            throw new OrcaException(closed);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or TimeoutException or JsonException ||
            e is OperationCanceledException && !token.IsCancellationRequested){throw new OrcaException(closed);}
    }
    // Orca reads this value as a command line, so a path with spaces needs quotes.
    internal string Command=>LauncherPath.Contains(' ') ? '"'+LauncherPath+'"' : LauncherPath;
    async Task<string> CurrentCommand(CancellationToken token)=>
        (await Call("settings.getAgentLaunch",null,token)).Field("settings").Field("agentCmdOverrides").Str("claude").Trim();
    async Task SetCommand(string value,CancellationToken token)
    {
        await Call("settings.mutateAgentLaunch",new {type="command",agent="claude",value},token);
        if(await CurrentCommand(token)!=value)throw new OrcaException("Orca에 Claude 실행 설정이 저장되지 않았습니다.");
    }

    internal List<Login>? TestLogins {get;init;}
    public async Task<List<Login>> Logins(CancellationToken token)
    {
        if(TestLogins!=null)return TestLogins;
        var claude=Result(await Run(token,"account","list","--agent","claude"),"Orca의 계정 목록을 읽을 수 없습니다.").Field("claude");
        return ReadLogins(claude);
    }
    internal static List<Login> ReadLogins(JsonElement claude)
    {
        var result=new List<Login>();
        if(claude.Field("accounts") is {ValueKind:JsonValueKind.Array} rows)
            foreach(var row in rows.EnumerateArray())
                if(row.Str("managedAuthRuntime")=="host" && row.Str("id") is {Length:>0} id && Path.IsPathFullyQualified(row.Str("home")))
                    result.Add(new(id,row.Str("email"),row.Str("organizationUuid"),row.Str("home")));
        // Orca's own sign-in, unless the same account is also managed.
        var home=claude.Str("systemDefaultHome");
        var email=claude.Str("systemDefaultEmail");
        var organization=claude.Str("systemDefaultOrganizationUuid");
        if(email!="" && Path.IsPathFullyQualified(home) && !result.Any(l=>Same(l,email,organization)))
            result.Add(new("system",email,organization,home));
        return result;
    }
    static bool Same(Login login,string email,string organization)=>login.Email.Equals(email,StringComparison.OrdinalIgnoreCase) &&
        login.Organization.Equals(organization,StringComparison.OrdinalIgnoreCase);

    internal static string IdOf(Profile profile)=>"relaydeck-"+Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Preferences.Normalize(profile.Directory).ToUpperInvariant())))[..16].ToLowerInvariant();
    internal static OrcaState Build(Claude claude,IEnumerable<Login> logins,IEnumerable<AccountRow> rows,OrcaState? previous)
    {
        static List<OrcaLimit> Limits(AccountRow row)=>row.Limits.Where(l=>l.Key is "session" or "week" or "model")
            .Select(l=>new OrcaLimit(UsageInsights.Title(l),Math.Round(l.Left,1),l.Resets,l.Key!="model")).ToList();
        var accounts=new List<OrcaAccount>();
        var used=new HashSet<Login>();
        var seen=new List<Identity>();
        foreach(var row in rows)
        {
            string own=IdOf(row.Profile);
            if(row.Who is not {} who)
            {
                // Not checked yet, or the check failed. Keep offering what was known.
                if(previous?.Accounts.FirstOrDefault(a=>a.Id==own && !a.Hidden) is {} known)accounts.Add(known with {Name=row.Profile.Label});
                continue;
            }
            if(seen.Any(i=>i.Email.Equals(who.Email,StringComparison.OrdinalIgnoreCase) && i.Organization==who.Organization))continue;
            seen.Add(who);
            var login=logins.FirstOrDefault(l=>Same(l,who.Email,who.Organization));
            if(login!=null)used.Add(login);
            accounts.Add(new(login?.Id ?? own,row.Profile.Label,login?.Home ?? row.Profile.Directory,Limits(row),row.Checked));
        }
        foreach(var login in logins.Where(l=>!used.Contains(l)))
        {
            var old=previous?.Accounts.FirstOrDefault(a=>a.Id==login.Id);
            accounts.Add(new(login.Id,old?.Name ?? login.Email,login.Home,old?.Limits ?? [],old?.Checked));
        }
        if(previous!=null)accounts.AddRange(previous.Accounts.Where(a=>accounts.All(n=>n.Id!=a.Id) && Directory.Exists(a.Home))
            .Select(a=>a with {Hidden=true}).ToArray());
        return new(1,claude.Exe,claude.Script,accounts);
    }

    public async Task Update(Claude claude,IReadOnlyList<AccountRow> rows,CancellationToken token)
    {
        await gate.WaitAsync(token);
        try {await UpdateAccounts(claude,rows,token);}
        finally {gate.Release();}
    }
    async Task UpdateAccounts(Claude claude,IReadOnlyList<AccountRow> rows,CancellationToken token)
    {
        var state=Build(claude,await Logins(token),rows,store.Load());
        if(state.Accounts.All(a=>a.Hidden))throw new OrcaException("RelayDeck에 로그인된 계정이 없습니다. 계정을 먼저 추가하세요.");
        store.Save(state);
    }

    static byte[] Resource(string name)
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ??
            throw new OrcaException("이 RelayDeck에는 Orca 연결 파일이 없습니다. 배포된 RelayDeck.exe를 사용하세요.");
        using var copy=new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
    // Running sessions keep the old file open. Windows allows renaming it, so they finish on the version they started with.
    internal void InstallLauncher()
    {
        var bytes=Resource("orca/"+OrcaStore.Launcher);
        string folder=Path.GetDirectoryName(LauncherPath)!;
        Directory.CreateDirectory(folder);
        foreach(var old in Directory.GetFiles(folder,"*.old"))
            try {File.Delete(old);} catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        if(File.Exists(LauncherPath) && SHA256.HashData(File.ReadAllBytes(LauncherPath)).AsSpan().SequenceEqual(SHA256.HashData(bytes)))return;
        string temp=LauncherPath+"."+Guid.NewGuid().ToString("N")+".tmp",aside=LauncherPath+"."+Guid.NewGuid().ToString("N")+".old";
        File.WriteAllBytes(temp,bytes);
        bool moved=File.Exists(LauncherPath);
        if(moved)File.Move(LauncherPath,aside);
        try {File.Move(temp,LauncherPath);}
        catch {if(moved)File.Move(aside,LauncherPath);throw;}
    }

    static string PluginVersion()
    {
        using var manifest=JsonDocument.Parse(Resource("orca-plugin/orca-plugin.json"));
        return manifest.RootElement.Str("version");
    }
    void WritePlugin()
    {
        if(Directory.Exists(PluginFolder))Directory.Delete(PluginFolder,true);
        const string prefix="orca-plugin/";
        foreach(var name in Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n=>n.StartsWith(prefix,StringComparison.Ordinal)))
        {
            var path=Path.Combine(PluginFolder,name[prefix.Length..].Replace('/',Path.DirectorySeparatorChar));
            var text=Encoding.UTF8.GetString(Resource(name));
            if(name.EndsWith("/root.ts",StringComparison.Ordinal))
                text=text.Replace("'RELAYDECK_ORCA_ROOT'",JsonSerializer.Serialize(store.Root));
            OrcaStore.Write(path,text);
        }
    }
    async Task<JsonElement> InstalledPlugin(CancellationToken token)
    {
        var plugins=Result(await Run(token,"plugin","list"),"Orca를 실행한 뒤 다시 시도하세요.").Field("plugins");
        return plugins.ValueKind==JsonValueKind.Array ? plugins.EnumerateArray().FirstOrDefault(p=>p.Str("pluginKey")==PluginKey) : default;
    }
    async Task InstallPlugin(CancellationToken token)
    {
        var current=await InstalledPlugin(token);
        if(current.ValueKind==JsonValueKind.Object)
        {
            if(current.Str("version")==PluginVersion() && current.Str("status") is ("running" or "idle"))return;
            Result(await Run(token,"plugin","uninstall",PluginKey),"이전 Orca 계정 패널을 제거하지 못했습니다.");
        }
        WritePlugin();
        const string failed="Orca에 계정 패널을 설치하지 못했습니다.";
        Result(await Run(token,"plugin","system","on"),failed);
        var reply=await Run(token,"plugin","install",PluginFolder);
        if(!Ok(reply))
        {
            // The person agreed to this access in RelayDeck. The approval covers exactly the files written above.
            var approval=reply.Field("error").Field("data").Str("approvalFingerprint");
            if(reply.Field("error").Str("code")!="approval_required" || approval=="")throw new OrcaException(failed);
            Result(await Run(token,"plugin","install",PluginFolder,"--approve",approval),failed);
        }
    }

    public async Task Connect(Claude claude,IReadOnlyList<AccountRow> rows,CancellationToken token)
    {
        if(!Installed)throw new OrcaException("Orca가 설치되어 있지 않습니다.");
        await gate.WaitAsync(token);
        try
        {
            var command=await CurrentCommand(token);
            if(command!="" && command!=Command)
                throw new OrcaException("Orca에 다른 Claude 실행 명령이 지정되어 있어 바꾸지 않았습니다.\n"+command);
            await UpdateAccounts(claude,rows,token);
            InstallLauncher();
            await InstallPlugin(token);
            // Last, so that Orca never points at something incomplete.
            if(command=="")await SetCommand(Command,token);
        }
        finally {gate.Release();}
    }

    // After a RelayDeck update. A panel the person removed in Orca stays removed.
    public async Task Upgrade(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            InstallLauncher();
            if(await InstalledPlugin(token) is {ValueKind:JsonValueKind.Object} plugin && plugin.Str("version")!=PluginVersion())
                await InstallPlugin(token);
        }
        finally {gate.Release();}
    }

    // Open sessions keep running. The remembered accounts stay, so connecting again restores them.
    public async Task Disconnect(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if(await CurrentCommand(token)==Command)await SetCommand("",token);
            if((await InstalledPlugin(token)).ValueKind==JsonValueKind.Object)
                Result(await Run(token,"plugin","uninstall",PluginKey),"Orca의 계정 패널을 제거하지 못했습니다.");
        }
        finally {gate.Release();}
    }
}
