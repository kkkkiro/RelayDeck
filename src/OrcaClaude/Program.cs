using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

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
        var start=new ProcessStartInfo(state.Claude) {UseShellExecute=false};
        if(state.Script!=null)start.ArgumentList.Add(state.Script);
        if(added is {} id){start.ArgumentList.Add("--session-id");start.ArgumentList.Add(id.ToString("D"));}
        foreach(var arg in args)start.ArgumentList.Add(arg);
        if(account!=null)
        {
            foreach(var key in Credentials)start.Environment.Remove(key);
            start.Environment["CLAUDE_CONFIG_DIR"]=account.Home;
            AddStatusHooks(start,account.Home);
        }
        Console.CancelKeyPress+=(_,e)=>e.Cancel=true; // Claude Code handles Ctrl+C itself.
        using var job=new ChildJob();
        try
        {
            using var claude=Process.Start(start)!;
            job.Add(claude);
            claude.WaitForExit();
            return claude.ExitCode;
        }
        catch(Win32Exception)
        {
            Console.Error.WriteLine("Claude Code를 실행할 수 없습니다. RelayDeck을 열어 경로를 다시 확인하세요: "+state.Claude);
            return 1;
        }
    }

    // Orca installs its status hooks in its own account folders. For any other folder its shell passes them as a
    // plugin, but only when the command is called claude, so do the same here.
    static void AddStatusHooks(ProcessStartInfo start,string home)
    {
        const string key="CLAUDE_CODE_PLUGIN_DIRS";
        if(Environment.GetEnvironmentVariable("ORCA_CLAUDE_HOOK_PLUGIN_DIR") is not {Length:>0} plugin ||
            !File.Exists(Path.Combine(plugin,"hooks","hooks.json")))return;
        try {if(File.ReadAllText(Path.Combine(home,"settings.json")).Contains("orca",StringComparison.OrdinalIgnoreCase))return;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        var folders=(Environment.GetEnvironmentVariable(key) ?? "").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries);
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
        // The conversation is stored in that account's folder, so no other account can take it over.
        OrcaAccount Find(string bound)=>state.Accounts.FirstOrDefault(a=>a.Id==bound) ??
            throw new InvalidOperationException("이 세션에서 쓰던 계정 폴더가 없습니다. 새 세션을 여세요.");
        if((session ?? resume) is {} id)
        {
            if(store.Bound(id) is {} own)return (Find(own),null);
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
