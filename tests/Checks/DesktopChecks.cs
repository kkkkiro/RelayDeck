using System.Text.Json;
using System.Text.Json.Nodes;
using RelayDeck;

internal static class DesktopChecks
{
    public static int AuditSessions()
    {
        var settings=Preferences.Load(Preferences.Root);
        var profiles=DesktopProfile.Find(settings.Profiles);
        if(profiles.Count!=settings.Profiles.Count || profiles.Count==0)return 1;
        var result=new DesktopSessions(Preferences.Root).Sync(profiles,false);
        Console.WriteLine($"Read-only: {profiles.Count} profiles, {profiles.Count(p=>p.Open)} open. {result}");
        return result.Errors==0 ? 0 : 3;
    }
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
    // Two profiles still point at the transcript before Desktop rewound the third.
    internal static (string File,Guid Parent,Guid Child) Rewind(List<DesktopProfile> targets,string root)
    {
        var id="local_"+Guid.NewGuid();
        var parent=Guid.NewGuid();
        var child=Guid.NewGuid();
        foreach(var profile in targets.Take(2))
            File.WriteAllText(Path.Combine(profile.Cards,id+".json"),JsonSerializer.Serialize(new {
                recordKind="ccd",sessionId=id,cliSessionId=parent,cwd=root,createdAt=10,lastActivityAt=101,
                completedTurns=12,lastAssistantCliSessionId=parent,permissionMode="default",title="original"
            }));
        File.WriteAllText(Path.Combine(targets[2].Cards,id+".json"),JsonSerializer.Serialize(new {
            recordKind="ccd",sessionId=id,cliSessionId=child,cwd=root,createdAt=10,lastActivityAt=200,
            completedTurns=5,lastAssistantCliSessionId=child,permissionMode="acceptEdits",title="continued",
            priorCliSessionIds=new[]{parent},priorCliSessionLeftAt=new Dictionary<Guid,long>{{parent,110}},
            rewindEdges=new[]{new{id=Guid.NewGuid(),parent,child,at=100,forkPoint=Guid.NewGuid(),cwd=root}},
            spawnSeed=new{localOnly=true}
        }));
        return (id+".json",parent,child);
    }

    static void CheckRewind(Action<bool,string> check,string root,List<DesktopProfile> targets)
    {
        var sync=new DesktopSessions(root);
        var (file,parent,child)=Rewind(targets,root);
        string PathFor(int index)=>Path.Combine(targets[index].Cards,file);
        var original=File.ReadAllText(PathFor(0));
        var latest=File.ReadAllText(PathFor(2));
        check(sync.Sync(targets,false)==new DesktopSessions.Result(1,0,2,0,0) && File.ReadAllText(PathFor(0))==original,
            "a verified Desktop rewind should be pending on two profiles, not an unrelated transcript conflict");
        using(var locked=File.Open(Path.Combine(targets[1].Data,"lockfile"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            check(sync.Sync(targets)==new DesktopSessions.Result(1,0,1,0,1) && File.ReadAllText(PathFor(1))==original,
                "defer a verified rewind on an open profile");
        check(sync.Sync(targets)==new DesktopSessions.Result(1,1,0,0,1) &&
              new DesktopSessions(root).Sync(targets,false)==new DesktopSessions.Result(1,1,0,0,0),
              "re-read after a partial rewind and confirm all three profiles converge");
        using var json=JsonDocument.Parse(File.ReadAllText(PathFor(1)));
        var row=json.RootElement;
        check(row.GetProperty("cliSessionId").GetGuid()==child && row.GetProperty("lastAssistantCliSessionId").GetGuid()==child &&
              row.GetProperty("priorCliSessionIds")[0].GetGuid()==parent && row.GetProperty("rewindEdges")[0].GetProperty("parent").GetGuid()==parent &&
              row.GetProperty("priorCliSessionLeftAt").GetProperty(parent.ToString()).GetInt64()==110 &&
              row.GetProperty("permissionMode").GetString()=="default" && !row.TryGetProperty("spawnSeed",out _) &&
              File.ReadAllText(PathFor(2))==latest && Directory.EnumerateFiles(Path.Combine(root,"DesktopBackups"),file,SearchOption.AllDirectories)
                  .Count(p=>File.ReadAllText(p)==original)==2,"rewind keeps history, target permissions, backups and the source record");
        File.WriteAllText(PathFor(0),original);
        File.WriteAllText(PathFor(1),original);
        foreach(var field in new[]{"parent","rewindEdges","priorCliSessionIds","createdAt","cwd","priorCliSessionLeftAt","cycle","sibling"})
        {
            var invalid=JsonNode.Parse(latest)!.AsObject();
            if(field=="parent")invalid["rewindEdges"]![0]!["parent"]=Guid.NewGuid();
            else if(field=="createdAt")invalid[field]=11;
            else if(field=="cwd")invalid[field]=Path.Combine(root,"other-project");
            else if(field=="priorCliSessionLeftAt")invalid[field]![parent.ToString()]=90;
            else if(field=="cycle")invalid["rewindEdges"]!.AsArray().Add(new JsonObject{["parent"]=child,["child"]=parent});
            else if(field=="sibling")
            {
                var common=Guid.NewGuid();
                invalid["rewindEdges"]![0]!["parent"]=common;
                invalid["rewindEdges"]!.AsArray().Add(new JsonObject{["parent"]=common,["child"]=parent});
            }
            else invalid.Remove(field);
            File.WriteAllText(PathFor(2),invalid.ToJsonString());
            var result=new DesktopSessions(root).Sync(targets);
            check(result.Errors==1 && result.Conflicts==1 && result.Written==0 && File.ReadAllText(PathFor(0))==original &&
                File.ReadAllText(PathFor(1))==original,"preserve unverified or independently updated transcripts for "+field);
        }
        var chain=JsonNode.Parse(latest)!.AsObject();
        var next=Guid.NewGuid();
        chain["cliSessionId"]=next;
        chain["lastAssistantCliSessionId"]=next;
        chain["priorCliSessionIds"]!.AsArray().Add(child);
        chain["priorCliSessionLeftAt"]![child.ToString()]=160;
        chain["rewindEdges"]!.AsArray().Add(new JsonObject{["parent"]=child,["child"]=next});
        File.WriteAllText(PathFor(2),chain.ToJsonString());
        check(sync.Sync(targets)==new DesktopSessions.Result(1,1,0,0,2) &&
            JsonNode.Parse(File.ReadAllText(PathFor(0)))!["cliSessionId"]!.GetValue<Guid>()==next &&
            sync.Sync(targets)==new DesktopSessions.Result(1,1,0,0,0),"follow multiple rewinds once without rewriting the same records");
    }
    public static void Run(Action<bool,string> check)
    {
        var root=Directory.CreateDirectory(Path.GetFullPath("artifacts/Checks/Desktop "+Guid.NewGuid().ToString("N")[..8])).FullName;
        var profiles=new[]{"A","B","C"}.Select(n=>new Profile(n,Directory.CreateDirectory(Path.Combine(root,n)).FullName)).ToList();
        var targets=Setup(root,profiles);
        var a=targets[0];var b=targets[1];var c=targets[2];
        const string main="\"C:\\Program Files\\Claude\\Claude.exe\"";
        var second=main+" \"--user-data-dir="+b.Data+"\"";
        check(DesktopExit.Activity.MatchesCommand(a,main) && !DesktopExit.Activity.MatchesCommand(b,main) &&
            DesktopExit.Activity.MatchesCommand(b,second) && !DesktopExit.Activity.MatchesCommand(a,second),
            "distinguish the default Desktop from an explicit account directory with spaces");
        check(!DesktopExit.Activity.MatchesCommand(b,second+" --type=renderer") &&
            !DesktopExit.Activity.MatchesCommand(a,main+" --type=utility") &&
            !DesktopExit.Activity.MatchesCommand(b,second+" --user-data-dir=C:\\other") &&
            !DesktopExit.Activity.MatchesCommand(a,""),"never count a child, ambiguous command or unreadable app as a Desktop");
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
        CheckRewind(check,root,targets);
        File.WriteAllText(Path.Combine(c.Data,"config.json"),"{}");
        check(sync.Sync(targets).Errors>0 && !c.Matches(),"logged-out or replaced account cannot participate");
    }
}
