using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace RelayDeck;

// Orca runs this in place of claude.exe. It decides which account a session uses, remembers that, and then
// becomes a transparent parent: arguments, console and pipes go to the real Claude Code unchanged.
internal static class Program
{
    static readonly HashSet<string> Commands=new(StringComparer.Ordinal) {
        "accept-program","agents","attach","auth","auto-mode","config","doctor","gateway","import","install","logs","mcp",
        "plugin","plugins","purge","remote-control","respawn","rm","setup-token","stop","kill","ultrareview","update","upgrade"};
    // These start no new interactive conversation, or let the person pick one inside Claude Code.
    static readonly HashSet<string> Passive=new(StringComparer.Ordinal) {
        "-p","--print","-v","--version","-h","--help","-c","--continue","-r","--resume","--from-pr","--no-session-persistence"};
    // An inherited credential would win over the account folder.
    static readonly string[] Credentials=["ANTHROPIC_API_KEY","ANTHROPIC_AUTH_TOKEN","CLAUDE_CODE_OAUTH_TOKEN",
        "CLAUDE_CODE_OAUTH_REFRESH_TOKEN","CLAUDE_CODE_OAUTH_SCOPES","CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR",
        "CLAUDE_CODE_API_KEY_FILE_DESCRIPTOR","ANTHROPIC_API_KEY_FILE_DESCRIPTOR"];

    static int Main(string[] args)
    {
        if(args is ["--relaydeck-limit"])return LimitReached();
        if(args is ["--relaydeck-session"])return SessionReplaced();
        // <root>\bin\relaydeck-claude.exe
        var store=new OrcaStore(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!);
        if(store.Load() is not {} state)
        {
            Console.Error.WriteLine("RelayDeck 계정 목록을 읽을 수 없습니다. RelayDeck 설정에서 Orca를 다시 연결하세요.");
            return 1;
        }
        OrcaAccount? account;
        Guid? added;
        try {(account,added)=Choose(store,state,args,Console.IsInputRedirected);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Never continue on an unknown account.
            Console.Error.WriteLine("세션 계정을 확인할 수 없어 실행하지 않았습니다. "+e.Message);
            return 1;
        }
        string[] arguments=added is {} fresh ? ["--session-id",fresh.ToString("D"),..args] : args;
        Console.CancelKeyPress+=(_,e)=>e.Cancel=true; // Claude Code handles Ctrl+C itself.
        using var restart=new EventWaitHandle(false,EventResetMode.AutoReset,OrcaStore.RestartSignal(Environment.ProcessId));
        bool terminal=!Console.IsInputRedirected;
        while(true)
        {
            var start=new ProcessStartInfo(state.Claude) {UseShellExecute=false};
            if(state.Script!=null)start.ArgumentList.Add(state.Script);
            foreach(var arg in arguments)start.ArgumentList.Add(arg);
            try {if(account!=null)SetAccount(start,store,account);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("계정 폴더를 준비할 수 없어 실행하지 않았습니다. "+e.Message);
                return 1;
            }
            int code;
            bool moving;
            var console=terminal ? new ConsoleModes() : null;
            using(var job=new ChildJob())
            {
                try
                {
                    using var claude=Process.Start(start)!;
                    job.Add(claude);
                    using var ended=new ManualResetEvent(false) {SafeWaitHandle=new(claude.Handle,false)};
                    moving=WaitHandle.WaitAny([ended,restart])==1;
                    if(moving)claude.Kill();
                    claude.WaitForExit();
                    code=claude.ExitCode;
                }
                catch(Win32Exception)
                {
                    Console.Error.WriteLine("Claude Code를 실행할 수 없습니다. RelayDeck을 열어 경로를 다시 확인하세요: "+state.Claude);
                    return 1;
                }
            }
            // In a chat, Orca starts the session again itself when the next message arrives.
            if(!moving || !terminal)return moving ? 0 : code;
            console!.Restore();
            if(store.Load() is not {} latest || store.TakeMove(Environment.ProcessId) is not {} session || store.Bound(session) is not {} next ||
                latest.Accounts.FirstOrDefault(a=>a.Id==next) is not {} moved)return 1;
            state=latest;
            account=moved;
            arguments=[..Resumed(arguments),"--resume",session.ToString("D"),OrcaStore.ContinuePrompt];
        }
    }

    static void SetAccount(ProcessStartInfo start,OrcaStore store,OrcaAccount account)
    {
        foreach(var key in Credentials)start.Environment.Remove(key);
        // Claude Code keeps the settings of the default folder beside it, and only finds them when no folder is named.
        if(OrcaHome.IsShared(account.Home))start.Environment.Remove("CLAUDE_CONFIG_DIR");
        else start.Environment["CLAUDE_CONFIG_DIR"]=account.Home;
        start.Environment.Remove("CLAUDE_SECURESTORAGE_CONFIG_DIR");
        if(account.Login!=null)
        {
            OrcaHome.Prepare(account.Home);
            start.Environment["CLAUDE_SECURESTORAGE_CONFIG_DIR"]=account.Login;
        }
        AddStatusHooks(start,account.Home);
        if(File.Exists(Path.Combine(store.HooksFolder,"hooks","hooks.json")))AddPlugin(start,store.HooksFolder);
        start.Environment[LauncherKey]=Environment.ProcessId.ToString();
        start.Environment[AccountKey]=account.Id;
    }

    const string LauncherKey="RELAYDECK_ORCA_LAUNCHER",AccountKey="RELAYDECK_ORCA_ACCOUNT";
    static OrcaStore OwnStore()=>new(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!);
    // The conversation a hook reports, bound to the account it runs on. Null for subagents.
    static (Guid Session,Func<string,string> Text)? Reported(OrcaStore store)
    {
        var data=JsonDocument.Parse(Console.In.ReadToEnd()).RootElement;
        string Text(string key)=>data.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String ? v.GetString()! : "";
        if(Text("agent_id")!="" || !Guid.TryParse(Text("session_id"),out var session) ||
            Environment.GetEnvironmentVariable(AccountKey) is not {Length:>0} account)return null;
        if(store.Bound(session)==null)store.Bind(session,account);
        return (session,Text);
    }
    // /clear, and continuing a copy of a conversation, give it a new ID in the same process.
    static int SessionReplaced()
    {
        try {Reported(OwnStore());}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
        return 0;
    }
    // Claude Code runs this when a turn fails. RelayDeck then checks the limit and moves the session. The shell starts it,
    // so that it holds none of this process's pipes and Claude Code does not wait for it.
    static int LimitReached()
    {
        try
        {
            var store=OwnStore();
            if(Reported(store) is not {} turn || turn.Text("error")!="rate_limit" || !store.AutoSwitch ||
                store.Load()?.App is not {} app || !File.Exists(app) ||
                !int.TryParse(Environment.GetEnvironmentVariable(LauncherKey),out var launcher))return 0;
            var start=new ProcessStartInfo(app) {UseShellExecute=true,WindowStyle=ProcessWindowStyle.Hidden};
            foreach(var arg in new[]{"--orca-limit",store.Root,turn.Session.ToString("D"),launcher.ToString(),turn.Text("model"),
                Environment.GetEnvironmentVariable("ORCA_AGENT_SESSION_ID") ?? ""})start.ArgumentList.Add(arg);
            Process.Start(start)?.Dispose();
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or Win32Exception or InvalidOperationException) { }
        return 0;
    }

    static readonly HashSet<string> Switches=new(StringComparer.Ordinal) {"--dangerously-skip-permissions","--verbose","--ide","--chrome",
        "--no-chrome","--allow-dangerously-skip-permissions","--strict-mcp-config","--disable-slash-commands","--fork-session"};
    // The same options, without the session and the first prompt.
    internal static List<string> Resumed(string[] args)
    {
        var kept=new List<string>();
        int end=Array.IndexOf(args,"--");
        var options=end<0 ? args : args[..end];
        for(int i=0;i<options.Length;i++)
        {
            string arg=options[i];
            if(arg=="--fork-session" || arg.StartsWith("--session-id=",StringComparison.Ordinal) || arg.StartsWith("--resume=",StringComparison.Ordinal))continue;
            if(arg is "--session-id" or "--resume" or "-r"){i++;continue;}
            bool value=i>0 && options[i-1].StartsWith('-') && !options[i-1].Contains('=') && !Switches.Contains(options[i-1]);
            if(end<0 && i==options.Length-1 && !arg.StartsWith('-') && !value)continue;
            kept.Add(arg);
        }
        return kept;
    }

    // Orca installs its status hooks in its own account folders. For any other folder its shell passes them as a
    // plugin, but only when the command is called claude, so do the same here.
    static void AddStatusHooks(ProcessStartInfo start,string home)
    {
        if(Environment.GetEnvironmentVariable("ORCA_CLAUDE_HOOK_PLUGIN_DIR") is not {Length:>0} plugin ||
            !File.Exists(Path.Combine(plugin,"hooks","hooks.json")))return;
        try {if(File.ReadAllText(Path.Combine(home,"settings.json")).Contains("orca",StringComparison.OrdinalIgnoreCase))return;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        AddPlugin(start,plugin);
    }
    static void AddPlugin(ProcessStartInfo start,string plugin)
    {
        const string key="CLAUDE_CODE_PLUGIN_DIRS";
        start.Environment.TryGetValue(key,out var current);
        var folders=(current ?? "").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries);
        if(!folders.Contains(plugin))start.Environment[key]=string.Join(Path.PathSeparator,[..folders,plugin]);
    }

    internal static (OrcaAccount? Account,Guid? Added) Choose(OrcaStore store,OrcaState state,string[] args,bool piped)
    {
        if(args.Length>0 && Commands.Contains(args[0]))return default;
        Guid? resume=null,session=null;
        bool passive=false;
        for(int i=0;i<args.Length && args[i]!="--";i++)
        {
            int eq=args[i].StartsWith("--",StringComparison.Ordinal) ? args[i].IndexOf('=') : -1;
            string name=eq<0 ? args[i] : args[i][..eq];
            string value=eq>=0 ? args[i][(eq+1)..] : i+1<args.Length ? args[i+1] : "";
            passive|=Passive.Contains(name);
            if(name is "--resume" or "-r" && Guid.TryParse(value,out var old))resume=old;
            if(name=="--session-id" && Guid.TryParse(value,out var given))session=given;
        }
        // All accounts share the conversations, so another one can continue a session whose account was removed.
        OrcaAccount Find(string bound)=>state.Accounts.FirstOrDefault(a=>a.Id==bound) ?? OrcaStore.Pick(state,store.Choice,DateTimeOffset.Now) ??
            throw new InvalidOperationException("로그인된 계정이 없습니다. RelayDeck에서 계정을 확인하세요.");
        if((session ?? resume) is {} id)
        {
            if(store.Bound(id) is {} own)
            {
                var kept=Find(own);
                if(kept.Id!=own)store.Bind(id,kept.Id);
                return (kept,null);
            }
            OrcaAccount? account;
            if(resume is {} source)
            {
                // A fork stays with its source. A session from before the connection stays where Orca opened it.
                account=store.Bound(source) is {} parent ? Find(parent) : Inherited(state);
                if(account==null)return default;
            }
            else account=OrcaStore.Pick(state,store.Choice,DateTimeOffset.Now);
            if(account!=null)store.Bind(id,account.Id);
            return (account,null);
        }
        if(passive || piped)return default;
        // A terminal launch has no ID yet. Add one, so that resuming it later finds the same account.
        var picked=OrcaStore.Pick(state,store.Choice,DateTimeOffset.Now);
        if(picked==null)return default;
        var added=Guid.NewGuid();
        store.Bind(added,picked.Id);
        return (picked,added);
    }

    static OrcaAccount? Inherited(OrcaState state)
    {
        string home=Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is {Length:>0} set ? set :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".claude");
        static string Full(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return state.Accounts.FirstOrDefault(a=>Full(a.Home).Equals(Full(home),StringComparison.OrdinalIgnoreCase));
    }
}

// If Orca ends only this process, Claude Code must not keep running unseen. Programs that Claude Code starts are
// left out of the job, so its background agents still outlive the session.
internal sealed class ChildJob : IDisposable
{
    const uint KillOnClose=0x2000,SilentBreakaway=0x1000;
    [StructLayout(LayoutKind.Sequential)] struct Basic
    {
        public long ProcessTime,JobTime;public uint Flags;public nuint MinSet,MaxSet;public uint Active;
        public nuint Affinity;public uint Priority,Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] struct Extended
    {
        public Basic Basic;public ulong R1,R2,R3,R4,R5,R6;public nuint ProcessMemory,JobMemory,PeakProcess,PeakJob;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern nint CreateJobObjectW(nint security,string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(nint job,int kind,ref Extended info,int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(nint job,nint process);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    nint job=CreateJobObjectW(0,null);
    public ChildJob()
    {
        var info=new Extended {Basic=new Basic {Flags=KillOnClose|SilentBreakaway}};
        if(job!=0 && !SetInformationJobObject(job,9,ref info,Marshal.SizeOf<Extended>()))Dispose();
    }
    public void Add(Process process){if(job!=0)AssignProcessToJobObject(job,process.Handle);}
    public void Dispose(){if(job!=0)CloseHandle(job);job=0;}
}

// Claude Code changes the terminal while it runs and cannot put it back when it is ended.
internal sealed class ConsoleModes
{
    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int which);
    [DllImport("kernel32.dll")] static extern bool GetConsoleMode(nint handle,out uint mode);
    [DllImport("kernel32.dll")] static extern bool SetConsoleMode(nint handle,uint mode);
    readonly (nint Handle,uint Mode)[] saved=new[]{-10,-11}.Select(GetStdHandle)
        .Select(h=>GetConsoleMode(h,out var mode) ? (h,mode) : default).Where(m=>m.Item1!=0).ToArray();
    public void Restore()
    {
        Console.Write("\e[?1049l\e[?25h\e[?2004l\e[?1000l\e[?1002l\e[?1003l\e[?1006l\e[?1004l\e[0m\e[2J\e[H");
        foreach(var (handle,mode) in saved)SetConsoleMode(handle,mode);
    }
}
