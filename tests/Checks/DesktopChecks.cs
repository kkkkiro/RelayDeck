using System.Text.Json;
using RelayDeck;

internal static class DesktopChecks
{
    public static int Audit()
    {
        var settings=Preferences.Load(Preferences.Root);
        var profiles=DesktopProfile.Find(settings.Profiles);
        var cli=Claude.Resolve(settings.Executable);
        Console.WriteLine($"Desktop matches {profiles.Count}/{settings.Profiles.Count}, open {profiles.Count(p=>p.Open)}");
        if(profiles.Count!=settings.Profiles.Count || profiles.Count==0)return 1;
        int owners=DesktopExit.Count(profiles.ToArray(),profiles[0].LaunchOptions().FileName);
        Console.WriteLine("Verified Desktop lock owners: "+owners);
        foreach(var profile in profiles)
        {
            var options=profile.LaunchOptions();
            if(!File.Exists(options.FileName) || options.ArgumentList.Count!=(profile.Default?0:1))return 2;
            if(cli!=null)
            {
                var selected=settings.Profiles.Single(p=>Preferences.Same(p.Directory,profile.Config));
                var user=cli.Check(selected,CancellationToken.None).GetAwaiter().GetResult().User;
                if(user==null || !profile.Matches(user.Email) ||
                    (Guid.TryParse(user.Organization,out var org) && org!=profile.Org))return 4;
            }
            Console.WriteLine("Code tab records: "+Directory.EnumerateFiles(profile.Cards,"local_*.json").Count());
        }
        var result=new DesktopSessions(Preferences.Root).Sync(profiles,false);
        Console.WriteLine("Read-only check: "+result);
        return result.Errors==0 ? 0 : 3;
    }
    public static List<DesktopProfile> Setup(string root,List<Profile> profiles)
    {
        string home=Path.Combine(root,"Desktop");
        string others=Path.Combine(root,"DesktopProfiles");
        for(int i=0;i<profiles.Count;i++)
        {
            var p=profiles[i];
            Guid account=Guid.NewGuid(),org=Guid.NewGuid();
            var data=i==0 ? home : Path.Combine(others,"account"+(i+1));
            var sessions=Directory.CreateDirectory(Path.Combine(data,"claude-code-sessions",account.ToString(),org.ToString()));
            File.WriteAllText(Path.Combine(data,"config.json"),JsonSerializer.Serialize(new{lastKnownAccountUuid=account,lastActiveOrgUuid=org}));
            File.WriteAllText(Path.Combine(p.Directory,".claude.json"),JsonSerializer.Serialize(new{oauthAccount=new{
                accountUuid=account,organizationUuid=org,emailAddress=p.Label+"@example.org"}}));
            File.WriteAllText(Path.Combine(sessions.FullName,"archived-sessions.idx"),"""{"v":1,"archived":[]}""");
        }
        return DesktopProfile.Find(profiles,home,others);
    }
    public static void Run(Action<bool,string> check)
    {
        var root=Directory.CreateDirectory(Path.GetFullPath("artifacts/Checks/Desktop "+Guid.NewGuid().ToString("N")[..8])).FullName;
        var profiles=new[]{"A","B","C"}.Select(n=>new Profile(n,Directory.CreateDirectory(Path.Combine(root,n)).FullName)).ToList();
        var targets=Setup(root,profiles);
        var a=targets[0];var b=targets[1];var c=targets[2];
        check(targets.Count==3 && a.Default && !b.Default && b.Matches("b@example.org") && !b.Matches("A@example.org"),
            "match the Desktop account and organization, never guess based on labels");
        check(!a.LaunchOptions("desktop.exe").ArgumentList.Any() &&
            b.LaunchOptions("desktop.exe").ArgumentList.SequenceEqual(new[]{"--user-data-dir="+b.Data}),
            "launch the exact Desktop profile without a CLI or a folder argument");
        var sync=new DesktopSessions(root);
        Guid id=Guid.NewGuid(),cli=Guid.NewGuid();
        string PathFor(DesktopProfile d)=>Path.Combine(d.Cards,$"local_{id}.json");
        string Card(int time,Guid conversation)=>JsonSerializer.Serialize(new{recordKind="ccd",sessionId="local_"+id,
            cliSessionId=conversation,cwd=root,title="sample",lastActivityAt=time,completedTurns=time,isArchived=true,
            sessionPermissionUpdates=new[]{"local only"},permissionMode="acceptEdits",remoteMcpServersConfig=new[]{"private"}});
        File.WriteAllText(PathFor(b),Card(1,cli));
        check(sync.Sync(targets,false)==new DesktopSessions.Result(1,0,2,0,0) && !File.Exists(PathFor(c)),"read-only Desktop dry run");
        using(var locked=File.Open(Path.Combine(a.Data,"lockfile"),FileMode.Create,FileAccess.ReadWrite,FileShare.None))
        {
            check(sync.Sync(targets)==new DesktopSessions.Result(1,0,1,0,1) && !File.Exists(PathFor(a)) &&
                File.Exists(PathFor(c)), "defer writes to Desktop windows that are open");
        }
        check(sync.Sync(targets)==new DesktopSessions.Result(1,1,0,0,1) &&
            File.ReadAllText(Path.Combine(a.Cards,"archived-sessions.idx")).Contains(id.ToString()),"catch up when Desktop exits including archived sessions");
        var initial=File.ReadAllText(PathFor(a));
        check(initial.Contains(cli.ToString()) && !initial.Contains("private") && !initial.Contains("local only") &&
            !initial.Contains("acceptEdits"),"share conversation identity without permissions or remote connectors");
        File.WriteAllText(PathFor(c),Card(20,cli));
        check(sync.Sync(targets).Written==2 && File.ReadAllText(PathFor(b)).Contains("local only") &&
            Directory.EnumerateFiles(Path.Combine(root,"DesktopBackups"),"local_*",SearchOption.AllDirectories).Count()==2,
            "preserve target profile settings and back up changed records");
        check(sync.Sync(targets).Written==0,"idempotent Desktop sync");
        File.WriteAllText(PathFor(c),Card(50,Guid.NewGuid()));
        check(sync.Sync(targets).Errors==1,"block conflicting transcript IDs");
        File.WriteAllText(Path.Combine(a.Cards,"deleted_"+id),"1");
        check(sync.Sync(targets).Total==0 && File.Exists(PathFor(b)),"never resurrect or propagate a deletion");
        File.WriteAllText(Path.Combine(c.Data,"config.json"),"{}");
        check(sync.Sync(targets).Errors>0 && !c.Matches(),"logged-out or replaced account cannot participate");
    }
}
