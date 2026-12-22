using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using RelayDeck;

internal static class DesktopChecks
{
    static readonly string[] Overrides=["ANTHROPIC_API_KEY","ANTHROPIC_AUTH_TOKEN","ANTHROPIC_BASE_URL",
        "ANTHROPIC_CUSTOM_HEADERS","CLAUDE_CODE_OAUTH_TOKEN","CLAUDE_CODE_OAUTH_REFRESH_TOKEN",
        "CLAUDE_CODE_USE_BEDROCK","CLAUDE_CODE_USE_MANTLE","CLAUDE_CODE_USE_ANTHROPIC_GOOGLE_CLOUD",
        "CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR",
        "CLAUDE_CODE_SESSION_ACCESS_TOKEN","CLAUDE_CODE_PROJECT_DIR_NAME"];

    // The second process represents an SDK invoked without an explicit configuration.
    public static int ProbeChild(string[] args)
    {
        if(Environment.GetEnvironmentVariable("RELAYDECK_LIVE_AUTH")=="1")
        {
            var settings=Preferences.Load(Preferences.Root);
            string expected=Environment.GetEnvironmentVariable("RELAYDECK_EXPECTED_CONFIG")!;
            var desktop=DesktopProfile.Find(settings.Profiles).Single(p=>Preferences.Same(p.Config,expected));
            var cli=Claude.Resolve(settings.Executable)!;
            // Deliberately inherit the launch environment as an ordinary grandchild.
            // Calling Claude.Options here would mask a bad Desktop environment.
            var start=new ProcessStartInfo(cli.Exe){UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=cli.QueryFolder,RedirectStandardOutput=true,RedirectStandardError=true};
            if(cli.Script!=null)start.ArgumentList.Add(cli.Script);
            start.ArgumentList.Add("auth");
            start.ArgumentList.Add("status");
            using var proc=Process.Start(start)!;
            var output=proc.StandardOutput.ReadToEndAsync();
            var errors=proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
            if(!proc.WaitForExit(20000)){proc.Kill(true);return 13;}
            if(proc.ExitCode!=0)return 14;
            using var status=JsonDocument.Parse(output.GetAwaiter().GetResult());
            var row=status.RootElement;
            return row.Str("authMethod")=="claude.ai" && row.Str("email")!="" && desktop.Matches(row.Str("email")) &&
                Guid.TryParse(row.Str("orgId"),out var org) && org==desktop.Org &&
                Preferences.Same(expected,Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")!) &&
                (row.Str("configDirectory")=="" || Preferences.Same(expected,row.Str("configDirectory"))) ? 0 : 15;
        }
        if(args is ["--probe-child"])
        {
            var config=Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            return config==Environment.GetEnvironmentVariable("RELAYDECK_EXPECTED_CONFIG") &&
                Overrides.All(key=>Environment.GetEnvironmentVariable(key)==null) ? 0 : 11;
        }
        using var child=Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {UseShellExecute=false,CreateNoWindow=true,ArgumentList={"--probe-child"}})!;
        return child.WaitForExit(8000) ? child.ExitCode : 12;
    }

    public static int AuditAccounts()
    {
        var settings=Preferences.Load(Preferences.Root);
        var profiles=DesktopProfile.Find(settings.Profiles);
        if(profiles.Count!=settings.Profiles.Count || profiles.Count==0)return 1;
        foreach(var profile in profiles)
        {
            var start=profile.LaunchOptions(Environment.ProcessPath);
            start.CreateNoWindow=true;
            start.Environment["RELAYDECK_EXPECTED_CONFIG"]=profile.Config;
            start.Environment["RELAYDECK_LIVE_AUTH"]="1";
            using var probe=Process.Start(start)!;
            if(!probe.WaitForExit(25000))return 2;
            Console.WriteLine($"Row {profiles.IndexOf(profile)+1}: inherited CLI account/organization match = {probe.ExitCode==0}");
            if(probe.ExitCode!=0)return probe.ExitCode;
        }
        return 0;
    }

    static void CheckEnvironment(Action<bool,string> check,List<DesktopProfile> targets)
    {
        const string scrub="CLAUDE_CODE_SUBPROCESS_ENV_SCRUB";
        var old=Overrides.Append("CLAUDE_CONFIG_DIR").Append(scrub).ToDictionary(key=>key,Environment.GetEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(scrub,"1");
            bool refused=false;
            try {targets[1].LaunchOptions(Environment.ProcessPath);}
            catch(InvalidOperationException){refused=true;}
            check(refused && Environment.GetEnvironmentVariable(scrub)=="1",
                "refuse unsafe Desktop inheritance without disabling the user's environment scrub");
            Environment.SetEnvironmentVariable(scrub,null);
            foreach(var key in Overrides)Environment.SetEnvironmentVariable(key,"dummy");
            Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR",targets[2].Config);
            var launches=targets.Take(2).Select(d=>{
                var info=d.LaunchOptions(Environment.ProcessPath);
                info.CreateNoWindow=true;
                info.Environment["RELAYDECK_EXPECTED_CONFIG"]=d.Config;
                return Process.Start(info)!;
            }).ToArray();
            try
            {
                var exits=launches.Select(p=>p.WaitForExit(12000) ? p.ExitCode : -1).ToArray();
                check(exits.SequenceEqual(new[]{0,0}),
                    "default and custom Desktop children must inherit only their own account, exits "+string.Join(',',exits));
            }
            finally {foreach(var proc in launches)proc.Dispose();}
            check(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")==targets[2].Config &&
                Overrides.All(key=>Environment.GetEnvironmentVariable(key)=="dummy"),"Desktop launches leave the parent environment intact");
        }
        finally {foreach(var (key,value) in old)Environment.SetEnvironmentVariable(key,value);}
    }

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
    static void CheckTranscripts(Action<bool,string> check,string root,List<DesktopProfile> targets,Guid id)
    {
        var a=targets[0];var b=targets[1];var c=targets[2];
        var sync=new DesktopSessions(root);
        string Dir(DesktopProfile p)=>Path.Combine(p.Config,"projects",
            System.Text.RegularExpressions.Regex.Replace(root,"[^a-zA-Z0-9]","-"));
        string Transcript(DesktopProfile p)=>Path.Combine(Dir(p),id+".jsonl");
        Directory.CreateDirectory(Dir(a));
        File.WriteAllText(Transcript(a),"first turn\n");
        var unrelated=Guid.NewGuid()+".jsonl";
        File.WriteAllText(Path.Combine(Dir(a),unrelated),"terminal only");
        File.WriteAllText(Path.Combine(Dir(a),"settings.json"),"do not share");
        var pending=sync.Sync(targets,false,destination:b);
        check(pending.Pending==1 && !File.Exists(Transcript(b)),"dry run detects missing history even with up-to-date Desktop cards");
        using(var locked=File.Open(Path.Combine(b.Data,"lockfile"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            check(sync.Sync(targets,destination:b).Pending==1 && !File.Exists(Transcript(b)),"never add history to an open Desktop target");
        using(var locked=File.Open(Path.Combine(a.Data,"lockfile"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            check(sync.Sync(targets,destination:b).Shared==1 && File.Exists(Transcript(b)) && !File.Exists(Transcript(c)) &&
                !File.Exists(Path.Combine(Dir(b),unrelated)) && !File.Exists(Path.Combine(Dir(b),"settings.json")),
                "share only the saved Code transcript with the selected closed account");
        File.AppendAllText(Transcript(b),"second turn\n");
        check(File.ReadAllText(Transcript(a))=="first turn\nsecond turn\n" && sync.Sync(targets).Shared==1 &&
            File.ReadAllText(Transcript(c))==File.ReadAllText(Transcript(a)) && sync.Sync(targets,false).Pending==0,
            "each account keeps the same transcript through subsequent switches");
        var own=new Profile("B",b.Config);
        var settings=new Preferences{Profiles=[own],Folder=root,Share=false};
        check(!Conversation.AccountOnly(settings,own,new FileInfo(Transcript(b))),
            "an existing Desktop hard link must not appear in the account-only terminal picker");
        var sender=new Profile("A",a.Config);
        settings.Profiles.Add(sender);
        settings.SetMerge(sender,true,true);
        check(!settings.CanShareFile(sender,Transcript(a)),
            "an excluded account's Desktop history cannot be reattached through another profile's project directory");
        settings.SetMerge(own,true,true);
        check(settings.CanShareFile(sender,Transcript(a)),"the attachment becomes available once both profiles join");
        var other=Directory.CreateDirectory(Path.Combine(a.Config,"projects","other-project"));
        File.WriteAllText(Path.Combine(other.FullName,id+".jsonl"),"unrelated project");
        check(sync.Sync(targets).Shared==1 && !Directory.Exists(Path.Combine(b.Config,"projects","other-project")),
            "use the Desktop working directory when another project has the same transcript ID");
        File.Delete(Transcript(c));
        File.WriteAllText(Transcript(c),"different history");
        check(sync.Sync(targets).Errors>0 && File.ReadAllText(Transcript(c))=="different history" &&
            File.ReadAllText(Transcript(a))=="first turn\nsecond turn\n","refuse divergent transcript files without overwriting either");
    }
    static void CheckPermissionModes(Action<bool,string> check,string root)
    {
        var profiles=new[]{"A","B","C"}.Select(n=>new Profile(n,Directory.CreateDirectory(Path.Combine(root,n)).FullName)).ToList();
        var targets=Setup(root,profiles);
        var a=targets[0];var b=targets[1];var c=targets[2];
        var sync=new DesktopSessions(root);
        string id="local_"+Guid.NewGuid();
        string PathFor(DesktopProfile p)=>Path.Combine(p.Cards,id+".json");
        JsonObject Read(DesktopProfile p)=>JsonNode.Parse(File.ReadAllBytes(PathFor(p)))!.AsObject();
        var original=JsonSerializer.Serialize(new{recordKind="ccd",sessionId=id,cliSessionId=Guid.NewGuid(),cwd=root,
            lastActivityAt=10,completedTurns=2,permissionMode="auto",autoChosenInApp=true,
            sessionPermissionUpdates=new[]{"grant"},alwaysAllowedReasons=new[]{"reason"},
            remoteMcpServersConfig=new[]{"connector"},spawnSeed=new{localOnly=true}});
        File.WriteAllText(PathFor(c),original);
        check(sync.Sync(targets,destination:b).Written==1 && !File.Exists(PathFor(a)) &&
            Read(b)["permissionMode"]!.GetValue<string>()=="auto" && Read(b)["autoChosenInApp"]!.GetValue<bool>(),
            "copy the Desktop Auto selection to a new destination");
        var copy=Read(b);
        check(copy["sessionPermissionUpdates"]!.AsArray().Count==0 && copy["alwaysAllowedReasons"]!.AsArray().Count==0 &&
            copy["remoteMcpServersConfig"]!.AsArray().Count==0 && copy["spawnSeed"]!.AsObject().Count==0 &&
            File.ReadAllText(PathFor(c))==original,"Auto does not carry approvals, connectors or spawn settings");

        // Older RelayDeck versions wrote the same progress with a hard-coded manual mode.
        copy["permissionMode"]="default";
        copy.Remove("autoChosenInApp");
        copy["lastFocusedAt"]=42;
        string legacy=copy.ToJsonString();
        File.WriteAllText(PathFor(a),legacy);
        File.WriteAllText(PathFor(b),legacy);
        sync=new DesktopSessions(Path.Combine(root,"legacy"));
        check(sync.Sync(targets,false)==new DesktopSessions.Result(1,0,2,0,0) && File.ReadAllText(PathFor(a))==legacy,
            "detect old manual copies even when listed before the Auto source with identical progress");
        using(var locked=File.Open(Path.Combine(a.Data,"lockfile"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            check(sync.Sync(targets)==new DesktopSessions.Result(1,0,1,0,1) && File.ReadAllText(PathFor(a))==legacy &&
                Read(b)["permissionMode"]!.GetValue<string>()=="auto","repair only closed Desktop copies");
        check(sync.Sync(targets,destination:a).Written==1 && Read(a)["autoChosenInApp"]!.GetValue<bool>() &&
            Read(a)["lastFocusedAt"]!.GetValue<int>()==42 && sync.Sync(targets).Written==0 &&
            File.ReadAllText(PathFor(c))==original &&
            Directory.EnumerateFiles(Path.Combine(root,"legacy","DesktopBackups"),id+".json",SearchOption.AllDirectories)
                .Count(path=>File.ReadAllText(path)==legacy)==2,"back up and repair only the mode once, leaving the source untouched");

        copy["autoChosenInApp"]=false;
        File.WriteAllText(PathFor(a),copy.ToJsonString());
        copy.Remove("autoChosenInApp");
        copy["sessionPermissionUpdates"]=new JsonArray("target grant");
        File.WriteAllText(PathFor(b),copy.ToJsonString());
        var newer=Read(c);
        newer["lastActivityAt"]=20;
        File.WriteAllText(PathFor(c),newer.ToJsonString());
        check(sync.Sync(targets).Written==2 && Read(a)["permissionMode"]!.GetValue<string>()=="default" &&
            !Read(a)["autoChosenInApp"]!.GetValue<bool>() && Read(b)["permissionMode"]!.GetValue<string>()=="default" &&
            Read(b)["sessionPermissionUpdates"]![0]!.GetValue<string>()=="target grant",
            "keep explicit Manual selections and local grants when syncing newer progress");
        File.WriteAllText(PathFor(b),legacy);
        check(sync.Sync([c,a,b],destination:b).Written==1 && Read(b)["permissionMode"]!.GetValue<string>()=="default" &&
            sync.Sync([a,c,b]).Written==0,"conflicting current choices cannot promote a third account to Auto by list order");
        newer["lastActivityAt"]=30;
        File.WriteAllText(PathFor(c),newer.ToJsonString());
        check(sync.Sync(targets).Written==2 && Read(b)["permissionMode"]!.GetValue<string>()=="auto" &&
            sync.Sync(targets,false).Pending==0,"a manual profile catching up cannot undo the newest Auto copy at launch verification");

        id="local_"+Guid.NewGuid();
        var plan=JsonSerializer.Serialize(new{sessionId=id,cliSessionId=Guid.NewGuid(),cwd=root,
            permissionMode="plan",modeBeforePlan="auto",autoChosenInApp=true});
        File.WriteAllText(PathFor(a),plan);
        check(sync.Sync(targets).Written==2 && Read(b)["permissionMode"]!.GetValue<string>()=="plan" &&
            Read(b)["modeBeforePlan"]!.GetValue<string>()=="auto" && Read(b)["autoChosenInApp"]!.GetValue<bool>(),
            "keep Plan and its previous Auto selection instead of switching to Manual");
        var source=Read(a);
        source["permissionMode"]="auto";
        source.Remove("modeBeforePlan");
        File.WriteAllText(PathFor(a),source.ToJsonString());
        check(sync.Sync([b,c,a]).Written==2 && Read(b)["permissionMode"]!.GetValue<string>()=="auto" &&
            !Read(b).ContainsKey("modeBeforePlan"),"untouched copies follow the source out of Plan without another turn");
        source["permissionMode"]="default";
        source["autoChosenInApp"]=false;
        File.WriteAllText(PathFor(a),source.ToJsonString());
        check(sync.Sync([b,c,a]).Written==2 && Read(b)["permissionMode"]!.GetValue<string>()=="default" &&
            !Read(b).ContainsKey("autoChosenInApp") && sync.Sync(targets).Written==0,
            "turning Auto off also clears the Auto flag on untouched copies");
        foreach(var mode in new[]{"default","bypassPermissions","unknown"})
        {
            id="local_"+Guid.NewGuid();
            File.WriteAllText(PathFor(a),JsonSerializer.Serialize(new{sessionId=id,cliSessionId=Guid.NewGuid(),cwd=root,
                permissionMode=mode,autoChosenInApp=true,modeBeforePlan="auto"}));
            check(sync.Sync(targets).Written==2 && Read(b)["permissionMode"]!.GetValue<string>()=="default" &&
                !Read(b).ContainsKey("autoChosenInApp") && !Read(b).ContainsKey("modeBeforePlan"),
                "do not inherit Auto from stray metadata or enable unsafe modes for "+mode);
        }
    }
    static void CheckSessionModes(Action<bool,string> check,string root)
    {
        var profiles=new[]{"A","B","C"}.Select(n=>new Profile(n,Directory.CreateDirectory(Path.Combine(root,n)).FullName)).ToList();
        var targets=Setup(root,profiles);
        var a=targets[0];var b=targets[1];var c=targets[2];
        string Add(DesktopProfile profile)
        {
            string name="local_"+Guid.NewGuid();
            File.WriteAllText(Path.Combine(profile.Cards,name+".json"),JsonSerializer.Serialize(
                new{sessionId=name,cliSessionId=Guid.NewGuid(),cwd=root,createdAt=1,lastActivityAt=11}));
            return name+".json";
        }
        string first=Add(a),second=Add(b),legacy=Add(c);
        File.Copy(Path.Combine(c.Cards,legacy),Path.Combine(a.Cards,legacy));
        var sync=new DesktopSessions(root);
        check(sync.Sync(targets,false).Pending==5 && !File.Exists(Path.Combine(root,"DesktopSessionOrigins.json")),
            "a dry run must not initialize session ownership");
        check(sync.Sync(targets).Shared==3,"merge the two accounts' own histories and the older shared history");
        var all=targets.SelectMany(p=>Directory.GetFiles(p.Cards,"local_*.json")).ToDictionary(f=>f,File.ReadAllText);
        using(var locked=File.Open(Path.Combine(b.Data,"lockfile"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
        {
            bool blocked=false;
            try {sync.UseAccount(targets,b);}catch(IOException){blocked=true;}
            check(blocked && all.Keys.All(File.Exists),"an open profile cannot change its session view");
        }
        foreach(var profile in targets)
        {
            new DesktopSessions(root).UseAccount(targets,profile);
            new DesktopSessions(root).UseAccount(targets,profile);
        }
        check(Directory.GetFiles(a.Cards,"local_*.json").Single()==Path.Combine(a.Cards,first) &&
              Directory.GetFiles(b.Cards,"local_*.json").Single()==Path.Combine(b.Cards,second) &&
              Directory.GetFiles(c.Cards,"local_*.json").Length==0,
              "keep each creator's own sessions, never guess a creator for legacy merged copies");
        check(new DesktopSessions(root).Sync(targets,false).Pending==7 && !File.Exists(Path.Combine(a.Cards,legacy)),
            "checking the merged view does not restore a hidden sidebar card");
        using(var locked=File.Open(Path.Combine(b.Data,"lockfile"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            check(sync.Sync(targets).Pending==2 && !File.Exists(Path.Combine(b.Cards,legacy)),
                "restoring a merged view waits for the open profile");
        check(new DesktopSessions(root).Sync(targets).Shared==3 && all.All(pair=>File.ReadAllText(pair.Key)==pair.Value) &&
              sync.Sync(targets).Written==0,"merge again after restart without changing any original records");
        var local=Add(b);
        var subset=sync.Sync([a,c],separate:[b]);
        check(subset.Errors==0 && subset.Shared==1 && !File.Exists(Path.Combine(c.Cards,second)) &&
            !File.Exists(Path.Combine(a.Cards,second)) && !File.Exists(Path.Combine(c.Cards,legacy)) &&
            !File.Exists(Path.Combine(a.Cards,local)) && File.Exists(Path.Combine(b.Cards,local)) &&
            File.Exists(Path.Combine(b.Cards,first)) && File.Exists(Path.Combine(c.Cards,first)),
            "A and C share only their own sessions, leaving B's files untouched and hiding its previously imported copies");
        sync.UseAccount(targets,b);
        check(File.Exists(Path.Combine(b.Cards,second)) && !File.Exists(Path.Combine(b.Cards,first)) &&
            sync.Sync([a,c],false,separate:[b]).Pending==0,"B's own view and the A/C group remain separate across repeated checks");
        File.Delete(Path.Combine(b.Cards,local));
        check(sync.Sync(targets).Shared==3 && all.All(pair=>File.ReadAllText(pair.Key)==pair.Value),
            "rejoining B restores the three-account group");
        sync.UseAccount(targets,c);
        sync.UseAccount(targets,b);
        var marker=Path.Combine(b.Cards,"deleted_"+legacy[6..^5]);
        File.WriteAllText(marker,"1");
        check(sync.Sync(targets).Total==2 && !File.Exists(Path.Combine(b.Cards,legacy)) &&
            File.ReadAllText(Path.Combine(c.Cards,legacy))==all[Path.Combine(c.Cards,legacy)],
            "a deletion marker blocks its own restoration without stranding another account's card");
        File.Delete(marker);
        sync.UseAccount(targets,c);
        File.WriteAllText(Path.Combine(c.Cards,first),all[Path.Combine(c.Cards,first)]);
        check(sync.Sync(targets).Errors==1 && File.ReadAllText(Path.Combine(c.Cards,first))==all[Path.Combine(c.Cards,first)],
            "never overwrite a recreated card while restoring a hidden one");
    }
    static void CheckSwitchOwners(Action<bool,string> check)
    {
        var system=new DesktopExit.Instance(4,1);
        var main=new DesktopExit.Instance(800,40);
        var other=new DesktopExit.Instance(900,50);
        bool Rejected(DesktopExit.Instance[] locks,DesktopExit.Instance[] matches)
        {
            try { DesktopExit.SelectOwner(locks,matches);return false; }
            catch(InvalidOperationException){return true;}
        }
        check(DesktopExit.SelectOwner([system],[main]).Equals(main),
            "a System-only file lock resolves to the single matching Desktop application");
        check(Rejected([system],[]) && Rejected([system],[main,other]) && Rejected([system],[system]),
            "never substitute System, a missing app or an ambiguous app for a Desktop owner");
        check(Rejected([],[main]) && Rejected([system,other],[main]) && Rejected([other],[main]) &&
              Rejected([main],[new DesktopExit.Instance(800,41)]),
            "reject an unverified lock, conflicting owners and a reused process ID");
        check(DesktopExit.SelectOwner([main],[main]).Equals(main),"a confirmed Desktop lock keeps its original owner");
    }
    public static void Run(Action<bool,string> check)
    {
        var root=Directory.CreateDirectory(Path.GetFullPath("artifacts/Checks/Desktop "+Guid.NewGuid().ToString("N")[..8])).FullName;
        var profiles=new[]{"A","B","C"}.Select(n=>new Profile(n,Directory.CreateDirectory(Path.Combine(root,n)).FullName)).ToList();
        var targets=Setup(root,profiles);
        CheckEnvironment(check,targets);
        CheckSwitchOwners(check);
        CheckPermissionModes(check,Path.Combine(root,"permissions"));
        CheckSessionModes(check,Path.Combine(root,"modes"));
        var a=targets[0];var b=targets[1];var c=targets[2];
        const string main="\"C:\\Program Files\\Claude\\Claude.exe\"";
        var second=main+" \"--user-data-dir="+b.Data+"\"";
        check(DesktopExit.Activity.MatchesCommand(a,main) && !DesktopExit.Activity.MatchesCommand(b,main) &&
            DesktopExit.Activity.MatchesCommand(b,second) && !DesktopExit.Activity.MatchesCommand(a,second),
            "distinguish the default Desktop from an explicit account directory with spaces");
        check(!DesktopExit.Activity.MatchesCommand(b,second+" --type=renderer") &&
            !DesktopExit.Activity.MatchesCommand(a,main+" --type=utility") &&
            !DesktopExit.Activity.MatchesCommand(a,main+" --TYPE renderer") &&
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
        var inaccessible=Directory.CreateDirectory(Path.Combine(a.Data,"lockfile"));
        check(a.Open && a.LockState==DesktopProfile.ProfileLock.Unknown &&
            new DesktopExit.Activity().Scan([a],Environment.ProcessPath).Count==0,
            "an inaccessible lock blocks writes but cannot identify a running Desktop");
        inaccessible.Delete();
        using(var locked=File.Open(Path.Combine(a.Data,"lockfile"),FileMode.Create,FileAccess.ReadWrite,FileShare.None))
        {
            check(a.LockState==DesktopProfile.ProfileLock.Held,"real sharing violation confirms the profile is locked");
            check(sync.Sync(targets)==new DesktopSessions.Result(1,0,1,0,1) && !File.Exists(PathFor(a)) &&
                File.Exists(PathFor(c)), "defer writes to Desktop windows that are open");
        }
        check(a.LockState==DesktopProfile.ProfileLock.Free,"an unlocked file left behind is not a running Desktop");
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
        CheckTranscripts(check,root,targets,cli);
        File.WriteAllText(PathFor(c),Card(50,Guid.NewGuid()));
        check(sync.Sync(targets).Errors==1,"block conflicting transcript IDs");
        File.WriteAllText(Path.Combine(a.Cards,"deleted_"+id),"1");
        check(sync.Sync(targets).Total==0 && File.Exists(PathFor(b)),"never resurrect or propagate a deletion");
        CheckRewind(check,root,targets);
        File.WriteAllText(Path.Combine(c.Data,"config.json"),"{}");
        check(sync.Sync(targets).Errors>0 && !c.Matches(),"logged-out or replaced account cannot participate");
    }
}
