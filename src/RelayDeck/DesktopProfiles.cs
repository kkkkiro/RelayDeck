using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace RelayDeck;

// Desktop's Code sidebar belongs to a Desktop user-data directory and an account/organization pair.
// The terminal's CLAUDE_CONFIG_DIR is not a Desktop user-data directory.
internal sealed record DesktopProfile(string Config,string Data,bool Default,Guid Account,Guid Org)
{
    public string Cards=>Path.Combine(Data,"claude-code-sessions",Account.ToString("D"),Org.ToString("D"));
    public static bool FileError(Exception ex)=>ex is IOException or UnauthorizedAccessException or
        JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException;
    static (Guid,Guid) Identity(string file,bool desktop,string? email=null)
    {
        try
        {
            using var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var doc=JsonDocument.Parse(stream);
            var row=desktop ? doc.RootElement : doc.RootElement.Field("oauthAccount");
            if(email is {Length:>0} && !row.Str("emailAddress").Equals(email,StringComparison.OrdinalIgnoreCase))return default;
            if(Guid.TryParse(row.Str(desktop?"lastKnownAccountUuid":"accountUuid"),out var account) &&
               Guid.TryParse(row.Str(desktop?"lastActiveOrgUuid":"organizationUuid"),out var org) &&
               account!=Guid.Empty && org!=Guid.Empty)return (account,org);
        }
        catch(Exception ex) when(FileError(ex)) { }
        return default;
    }
    static string AccountFile(string config)
    {
        var file=Path.Combine(config,".claude.json");
        return File.Exists(file) || !Preferences.Same(config,Preferences.DefaultConfig) ? file :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".claude.json");
    }
    public bool Matches(string? email=null)=>Identity(AccountFile(Config),false,email)==(Account,Org) &&
        Identity(Path.Combine(Data,"config.json"),true)==(Account,Org);
    // Unknown access must still prevent writes, but is not proof of a running app.
    internal enum ProfileLock { Free, Held, Unknown }
    public bool Open=>LockState!=ProfileLock.Free;
    internal ProfileLock LockState
    {
        get
        {
            try
            {
                using var file=File.Open(Path.Combine(Data,"lockfile"),FileMode.Open,FileAccess.Read,FileShare.None);
                return ProfileLock.Free;
            }
            catch(FileNotFoundException){return ProfileLock.Free;}
            catch(DirectoryNotFoundException){return ProfileLock.Free;}
            catch(IOException ex) when(ex.HResult==unchecked((int)0x80070020)){return ProfileLock.Held;}
            catch(Exception ex) when(FileError(ex)){return ProfileLock.Unknown;}
        }
    }
    internal static bool Plain(string dir)=>Directory.Exists(dir) && !File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint);
    public bool Ordinary()=>Plain(Data) && Plain(Path.Combine(Data,"claude-code-sessions")) &&
        Plain(Path.GetDirectoryName(Cards)!) && Plain(Cards);

    // The default profile always comes first.
    internal static List<string> Directories(string? home=null,string? others=null)
    {
        home??=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Claude");
        others??=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"ClaudeProfiles");
        var dirs=new List<string>{home};
        try
        {
            if(Plain(others))dirs.AddRange(Directory.EnumerateDirectories(others,"account*",
                new EnumerationOptions{AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true}));
        }
        catch(Exception ex) when(FileError(ex)) { }
        return dirs;
    }

    public static List<DesktopProfile> Find(IEnumerable<Profile> profiles,string? home=null,string? others=null,bool requireCards=true)
    {
        var dirs=Directories(home,others);
        List<DesktopProfile> result=[];
        var locations=dirs.ToLookup(dir=>Identity(Path.Combine(dir,"config.json"),true));
        foreach(var profile in profiles)
        {
            var id=Identity(AccountFile(profile.Directory),false);
            if(id==default)continue;
            var matches=locations[id].ToArray();
            if(matches.Length!=1)continue; // Never guess using a label, account order or email prefix.
            var d=new DesktopProfile(profile.Directory,matches[0],matches[0]==dirs[0],id.Item1,id.Item2);
            try { if(requireCards ? d.Ordinary() : Plain(d.Data))result.Add(d); }
            catch(Exception ex) when(FileError(ex)) { }
        }
        return result;
    }

    internal static string ApplicationPath()
    {
        using var packages=Registry.CurrentUser.OpenSubKey(
            @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
        if(packages!=null)
        {
            var apps=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");
            foreach(var name in packages.GetSubKeyNames().Where(n=>n.StartsWith("Claude_") && n.EndsWith("__pzs8sxrjxfjjc"))
                .OrderByDescending(n=>Version.TryParse(n.Split('_')[1],out var v)?v:null))
            {
                var path=Path.Combine(apps,name,"app","Claude.exe");
                if(File.Exists(path))return path;
            }
        }
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach(var dir in new[]{Path.Combine(local,"AnthropicClaude"),Path.Combine(local,"Programs","Claude")})
        {
            var app=Path.Combine(dir,"Claude.exe");
            if(File.Exists(app))return app;
        }
        throw new FileNotFoundException("Claude Desktop 설치를 확인하세요.");
    }
    // guides: the model-guide plugin folder for the Code sessions this Desktop will start, and whether to use it.
    internal ProcessStartInfo LaunchOptions(string? app=null,(string Folder,bool Use)? guides=null)
    {
        var start=new ProcessStartInfo(app??ApplicationPath()){UseShellExecute=false};
        if(!Default)start.ArgumentList.Add("--user-data-dir="+Data);
        Claude.SetAccount(start,Config);
        if(guides is var (folder,use))
        {
            start.Environment.TryGetValue(ModelGuides.PluginVariable,out var before);
            if(ModelGuides.PluginFolders(before,folder,use) is {} folders)start.Environment[ModelGuides.PluginVariable]=folders;
            else start.Environment.Remove(ModelGuides.PluginVariable);
        }
        // Claude Code's optional subprocess scrub strips CLAUDE_CONFIG_DIR as
        // well as secrets. Don't turn a user's security setting off to launch.
        if(start.Environment.TryGetValue("CLAUDE_CODE_SUBPROCESS_ENV_SCRUB",out var scrub) &&
            scrub?.ToLowerInvariant() is "1" or "true" or "yes" or "on")
            throw new InvalidOperationException("CLAUDE_CODE_SUBPROCESS_ENV_SCRUB 설정으로 하위 작업에 계정 폴더를 전달할 수 없어 실행을 중단했습니다.");
        return start;
    }
    public void Launch(string email,string? testExecutable=null,(string Folder,bool Use)? guides=null)
    {
        if(!Matches(email) || !Ordinary())throw new InvalidOperationException("Desktop 로그인 계정이 바뀌었습니다. 계정을 다시 확인하세요.");
        var options=LaunchOptions(testExecutable,guides);
        if(testExecutable!=null)options.CreateNoWindow=true;
        using var app=Process.Start(options) ?? throw new IOException();
    }
}
