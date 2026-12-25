using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RelayDeck;

internal static class Program
{
    const string SampleLogin="https://claude.com/cai/oauth/authorize?client_id=example&state=test%20only";
    static int count;
    static void Assert(bool condition, string label)
    {
        if(!condition) throw new Exception(label);
        Console.WriteLine("ok  "+label);
        count++;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (UpdateChecks.Probe(args) is int result) return result;
            if(args is [_] && BrowserLogin.ForwardIfRequested(args))return 0;
            if(args is ["--relay-event",var nonce])
            {
                RelaySignal.Forward(nonce,Console.OpenStandardInput()).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["relay-smoke",var mode])return RelaySmoke.Run(mode);
            if(args is ["reset-web"])return ResetWebChecks.Browser(Assert);
            if(Environment.GetEnvironmentVariable("RELAYDECK_EXPECTED_CONFIG")!=null)return DesktopChecks.ProbeChild(args);
            if(Environment.GetEnvironmentVariable("RELAYDECK_SMOKE_ROOT") is {} testRoot)
                return RelaySmoke.MockCli(testRoot,args);
            if (Environment.GetEnvironmentVariable("RELAYDECK_TEST_CHILD")=="1")
            {
                if(args is ["--new-window",SampleLogin])
                {
                    var reports=Environment.GetEnvironmentVariable("RELAYDECK_BROWSER_REPORTS")!;
                    File.WriteAllText(Path.Combine(reports,"regular"),"started");
                    return 0;
                }
                if(args.Length>0 && args[0].StartsWith("--user-data-dir="))
                {
                    var reports=Environment.GetEnvironmentVariable("RELAYDECK_BROWSER_REPORTS")!;
                    if(args[0]!="--user-data-dir="+Environment.CurrentDirectory || args.Last()!=SampleLogin ||
                       !args.Contains("--incognito") || !args.Contains("--new-window"))return 4;
                    File.WriteAllText("scratch","test");
                    File.WriteAllText(Path.Combine(reports,Guid.NewGuid().ToString("N")),Environment.CurrentDirectory);
                    return 0;
                }
                var folder=Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")!;
                var stamp=Path.Combine(folder,"probe.txt");
                if(args.SequenceEqual(new[]{"auth","status"}))
                {
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { loggedIn=true, authMethod="claude.ai",configDirectory=folder,subscriptionType="pro",email="check@example.com" }));
                }
                else if(args is ["auth","login"])
                {
                    var browser=Environment.GetEnvironmentVariable("BROWSER");
                    if(browser!=Environment.ProcessPath || !Guid.TryParse(Environment.GetEnvironmentVariable(BrowserLogin.Channel),out _))return 2;
                    File.WriteAllLines(stamp,[Environment.CurrentDirectory,string.Join(' ',args),Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")??"clean"]);
                    var address=File.Exists(Path.Combine(folder,"invalid")) ? "https://example.com/oauth/authorize?test" : SampleLogin;
                    var start=new System.Diagnostics.ProcessStartInfo(browser!){UseShellExecute=false,CreateNoWindow=true,ArgumentList={address}};
                    using var callback=System.Diagnostics.Process.Start(start)!;
                    if(!callback.WaitForExit(5000))return 3;
                    Thread.Sleep(300);
                }
                else if(args.Contains("--json-schema"))return GuideChecks.Answer(args);
                else if(args.Contains("-p"))
                {
                    var request=Console.ReadLine() ?? "";
                    if(request.Contains("get_usage") && request.Contains("control_request") && !request.Contains("prompt") && args.Contains("--safe-mode") && args.Contains("--no-session-persistence"))
                        Console.WriteLine("""{"type":"control_response","response":{"request_id":"dashboard","subtype":"success","response":{"rate_limits_available":true,"rate_limits":{"limits":[{"kind":"session","percent":42,"resets_at":"2030-01-01T03:25:00Z"}]}}}}""");
                }
                else File.WriteAllLines(stamp,[Environment.CurrentDirectory,string.Join(' ',args),Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")??"clean"]);
                return 0;
            }
            if (args.FirstOrDefault()=="live") { Live().GetAwaiter().GetResult();return 0; }
            if(args is ["link-audit"])
            {
                var target=DesktopLinks.Target(DesktopProfile.ApplicationPath());
                Console.WriteLine($"Link target {(target==null ? "ambiguous" : Path.GetFileName(target.Data))}, connected {DesktopLinks.Connected}");
                return 0;
            }
            if(args is ["desktop-audit"])return DesktopChecks.Audit();
            if(args is ["desktop-account-audit"])return DesktopChecks.AuditAccounts();
            if(args is ["desktop-sessions-audit"])return DesktopChecks.AuditSessions();
            if(args is ["release-audit"])
            {
                var release=AppRelease.Latest("0.0.0",CancellationToken.None).GetAwaiter().GetResult()!;
                var verified=release.Download(CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine($"Verified GitHub release {release.Version}, {verified.Length} bytes");
                return 0;
            }
            if (args is ["activity"])
            {
                var prefs=Preferences.Load(Preferences.Root);
                var profiles=prefs.Profiles;
                var mapped=DesktopProfile.Find(profiles,requireCards:false);
                Console.WriteLine($"Matched {mapped.Count}, locked {mapped.Count(d=>d.Open)}");
                var detector=new DesktopExit.Activity();
                var live=detector.Scan(mapped,null);
                var active=profiles.Select((p,i)=>live.Contains(p.Directory) ? i+1 : 0).Where(i=>i>0);
                Console.WriteLine($"Registered {profiles.Count}, Desktop open {live.Count}, rows {string.Join(',',active)}");
                var terminals=SessionActivity.TerminalOwners(prefs,SessionActivity.Scan(profiles.ToArray(),live).Terminals);
                var rows=profiles.Select((p,i)=>terminals.Contains(p.Directory) ? i+1 : 0).Where(i=>i>0).ToArray();
                Console.WriteLine($"Terminal accounts {rows.Length}, rows {string.Join(',',rows)}");
                if(mapped.Count(d=>d.Open)!=live.Count)return 2;
                // Read-only preflight: a visible account must also have a unique
                // shutdown target, even when the lock is attributed to System.
                var ready=DesktopExit.Count(mapped.ToArray(),DesktopProfile.ApplicationPath());
                Console.WriteLine($"Verified switch targets: {ready}");
                if(ready!=live.Count)return 4;
                // A switch clears the PID cache. Repeat the Windows lookup on
                // worker threads while keeping the user's real Desktop open.
                for(int i=0;i<3;i++)
                {
                    detector.Scan([],null);
                    var next=Task.Run(()=>detector.Scan(DesktopProfile.Find(profiles,requireCards:false),null))
                        .GetAwaiter().GetResult();
                    Console.WriteLine($"Fresh Desktop scan {i+1}: {next.Count} active");
                    if(!live.SetEquals(next))return 3;
                }
                return 0;
            }
            if(args is ["operations"]) { OperationsChecks.Run(Assert);return 0; }
            if(args is ["guides"]) { GuideChecks.Run(Assert);Console.WriteLine(count+" checks passed.");return 0; }
            if(args is ["guide-live",var guideRoot])return GuideChecks.Live(guideRoot);
            if(args is ["guide-fill",var fillRoot,..var projects])return GuideChecks.Fill(fillRoot,projects);
            if(args is ["guide-judge",var judgeRoot,var account,..var asModel])return GuideChecks.Judge(judgeRoot,account,asModel.FirstOrDefault() ?? "haiku");
            Evaluate();
            OperationsChecks.Run(Assert);
            UsageChecks.Run(Assert);
            ResetWebChecks.Run(Assert);
            UpdateChecks.Run(Assert);
            ActivityChecks();
            DesktopChecks.Run(Assert);
            LoginChecks();
            LinkChecks();
            WebChecks();
            RelayChecks();
            GuideChecks.Run(Assert);
            LaunchTest().GetAwaiter().GetResult();
            if(args.FirstOrDefault()!="core") Render();
            Console.WriteLine(count+" checks passed.");
            return 0;
        }
        catch(Exception e) {Console.WriteLine(e);return 1;}
    }
    static async Task LaunchTest()
    {
        var root=Path.GetFullPath("artifacts/Checks/실행 테스트 & 01/"+Guid.NewGuid().ToString("N")[..8]);
        var a=new Profile("a",Path.Combine(root,"A"));
        var b=new Profile("b",Path.Combine(root,"B"));
        var work=Path.Combine(root,"프로젝트 (dev) & 폴더");
        foreach(var p in new[]{a.Directory,b.Directory,work}) Directory.CreateDirectory(p);
        var cli=new Claude(Environment.ProcessPath!){QueryFolder=Path.Combine(root,"query")};
        string stampA=Path.Combine(a.Directory,"probe.txt"),stampB=Path.Combine(b.Directory,"probe.txt");
        if(File.Exists(stampA))File.Delete(stampA);
        if(File.Exists(stampB))File.Delete(stampB);
        var oldKey=Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        try
        {
            Environment.SetEnvironmentVariable("RELAYDECK_TEST_CHILD","1");
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY","dummy");
            var result=await cli.Fetch(a,CancellationToken.None);
            Assert(result.Limits.Count==1 && result.Limits[0].Left==58,"read-only structured CLI transport");
            string? url=null;
            int failures=0;
            var previousBrowser=Environment.GetEnvironmentVariable("BROWSER");
            await cli.Login(a,address=>url=address,()=>failures++,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(8));
            Assert(url==SampleLogin && failures==0,"CLI callback forwards exact authorization URL through current-user pipe");
            Assert(File.ReadAllLines(stampA).SequenceEqual(new[]{cli.QueryFolder,"auth login","clean"}),"CLI login process on A");
            cli.Options(a,work,false).Environment.TryGetValue("BROWSER",out var sessionBrowser);
            Assert(Environment.GetEnvironmentVariable("BROWSER")==previousBrowser && sessionBrowser==previousBrowser &&
                !cli.Options(b,work,true).Environment.ContainsKey(BrowserLogin.Channel),"browser override scoped to login child only");
            File.WriteAllText(Path.Combine(b.Directory,"invalid"),"");
            url=null;
            await cli.Login(b,address=>url=address,()=>failures++,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(8));
            Assert(failures==1 && url==null,"unexpected login destination cannot trigger a browser");
            File.Delete(stampB);
            var reports=Directory.CreateDirectory(Path.Combine(root,"browser-reports"));
            Environment.SetEnvironmentVariable("RELAYDECK_BROWSER_REPORTS",reports.FullName);
            var regularWindow=new LoginBrowser(Environment.ProcessPath!,false,LoginMode.Regular);
            var stamp=Path.Combine(reports.FullName,"regular");
            await cli.Login(a,regularWindow.Open,()=>failures++,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(8));
            for(int i=0;i<50 && !File.Exists(stamp);i++)await Task.Delay(100);
            Assert(failures==1 && File.Exists(stamp),"regular sign-in opens the original CLI URL in the browser's normal window");
            File.Delete(stamp);
            var privateWindow=regularWindow with {Mode=LoginMode.Private};
            for(int i=0;i<2;i++)
                await cli.Login(a,privateWindow.Open,()=>failures++,CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(8));
            for(int i=0;i<50 && reports.GetFiles().Length!=2;i++)await Task.Delay(100);
            await Task.Delay(150);
            var paths=reports.GetFiles().Select(f=>File.ReadAllText(f.FullName)).ToArray();
            Assert(failures==1 && paths.Length==2 && paths.Distinct().Count()==2 &&
                paths.All(path=>Path.GetFileName(path).StartsWith("RelayDeck-Login-")),"two login attempts start independent temporary browser profiles");
            for(int i=0;i<50 && paths.Any(Directory.Exists);i++)await Task.Delay(100);
            Assert(!paths.Any(Directory.Exists) && File.Exists(stampA),"clean up only the private browser profiles after exit");
            using var normalLaunch=cli.Open(b,work);
            for(int i=0; i<60 && !File.Exists(stampB);i++) await Task.Delay(100);
            await Task.Delay(100);
            Assert(File.ReadAllLines(stampB).SequenceEqual(new[]{work,"","clean"}),"launch B in correct working directory");
            Assert(File.ReadAllLines(stampA)[1]=="auth login" && Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")=="dummy","profiles and caller environment isolated");
            var session=new Conversation {Origin=a.Directory,Folder=work};
            using var first=cli.Open(a,work,session.Arguments(true));
            await first.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert(File.ReadAllLines(stampA)[1]=="--session-id "+session.Id,"fresh ID passed to A");
            var encoded=System.Text.RegularExpressions.Regex.Replace(work,"[^a-zA-Z0-9]","-");
            var projects=Directory.CreateDirectory(Path.Combine(a.Directory,"projects",encoded));
            var transcript=Path.Combine(projects.FullName,session.Id+".jsonl");
            File.WriteAllText(transcript,"{\"type\":\"mode\"}\n");
            Assert(!Conversation.HasMessages(transcript),"ignore launch without conversation");
            File.AppendAllText(transcript,"{\"type\":\"user\",\"message\":{\"role\":\"user\",\"content\":\"mock\"}}\n");
            Assert(session.Locate() && session.FileName==transcript && Conversation.HasMessages(transcript),"find saved conversation in account A");
            Assert(Conversation.Recent(a.Directory,work).Any(file=>file.FullName==transcript),"existing-session picker");
            var opts=new Preferences {Folder=work,Conversations=[session],Profiles=[a,b]};
            opts.Selected[work]=session.Id;
            session.Track(System.Diagnostics.Process.GetCurrentProcess(),a);
            opts.Save(root);
            var reload=Preferences.Load(root);
            Assert(reload.Current()?.Running()==true,"running process lock persists across restart");
            var migratedRoot=Path.Combine(root,"new-app");
            var migrated=Preferences.Open(migratedRoot,root);
            Assert(migrated.Current()?.Id==session.Id && migrated.Profiles.SequenceEqual(opts.Profiles)
                && migrated.Current()?.FileName==transcript,"upgrade preserves account paths and session history links");
            Assert(Directory.EnumerateFileSystemEntries(migratedRoot).Single()==Path.Combine(migratedRoot,"dashboard.json"),
                "upgrade copies dashboard metadata only");
            migrated.Share=false;
            migrated.Save(migratedRoot);
            Assert(!Preferences.Open(migratedRoot,root).Share && Preferences.Load(root).Share,
                "upgrade keeps old settings intact and never replaces new settings");
            bool busy=false;
            try {reload.Current()!.Arguments(false);} catch(InvalidOperationException){busy=true;}
            Assert(busy,"concurrent writes blocked");
            session.Pid=0;
            opts.Share=false;
            Assert(opts.Current()==null,"independent mode");
            var accountFile=new FileInfo(transcript);
            Assert(Conversation.AccountOnly(opts,a,accountFile),"the original account can resume its own history after leaving sharing");
            opts.SetMerge(a,true,false);
            opts.SetMerge(b,true,true);
            Assert(opts.Current()==null && !opts.CanShare(session) && opts.MergeTerminal(b),
                "removing the source hides its conversation even when another account is still sharing");
            Assert(!Conversation.InProjects(b,transcript),"an excluded profile's file cannot be attached through a different account");
            opts.SetMerge(a,true,true);
            var local=new Preferences{Profiles=[a,b],Folder=work,Share=false};
            Assert(Conversation.AccountOnly(local,a,accountFile) && !Conversation.AccountOnly(local,b,accountFile),
                "only the selected profile can resume its own transcript");
            local.Folder=root;
            Assert(!Conversation.AccountOnly(local,a,accountFile),"cannot resume an account session from another project");
            local.Folder=work;
            var inUse=new RunningTerminal {ResumedId=session.Id};
            inUse.Track(System.Diagnostics.Process.GetCurrentProcess(),a);
            local.Independent.Add(inUse);
            Assert(!Conversation.AccountOnly(local,a,accountFile),"prevent resuming a running account session twice");
            opts.Share=true;
            opts.Folder=Path.Combine(work,"other");
            Assert(opts.Current()==null,"project isolation");
            opts.Folder=work;
            Assert(opts.Current()?.Id==session.Id,"restore project session");
            using var second=cli.Open(b,work,session.Arguments(false));
            await second.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert(File.ReadAllLines(stampB)[1]=="--resume "+transcript,"account B receives exact A transcript path");
            Assert(File.ReadAllLines(transcript).Length==2,"launcher leaves history intact");
            session.FileName=Path.Combine(b.Directory,session.Id+".jsonl");
            bool missing=false;
            try {session.Arguments(false);} catch(FileNotFoundException){missing=true;}
            Assert(missing,"missing original cannot fall back to an unrelated session");
        }
        finally
        {
            Environment.SetEnvironmentVariable("RELAYDECK_TEST_CHILD",null);
            Environment.SetEnvironmentVariable("RELAYDECK_BROWSER_REPORTS",null);
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY",oldKey);
        }
    }
    static async Task Live()
    {
        var c=Claude.Resolve("") ?? throw new Exception("No CLI");
        var token=CancellationToken.None;
        string version=await c.Version(token);
        Console.WriteLine("CLI "+version);
        Assert(!string.IsNullOrEmpty(version),"resolve CLI");
        var p=new Profile("default",Preferences.DefaultConfig);
        var r=await c.Fetch(p, token);
        Assert(r.User!=null && r.User.Email.Length>0,"existing subscription login");
        if(r.Error!=null) Console.WriteLine(r.Error);
        Assert(r.Limits.Count>0,"structured usage response");
        foreach(var limit in r.Limits)
        {
            Assert(limit.Left>=0 && limit.Left<=100,limit.Key+" percentage");
            Assert(limit.Resets is not null, limit.Key+" timestamp");
        }
        Assert((await c.Check(p,token)).User==r.User,"pre-launch identity check");
        var empty=Path.GetFullPath("artifacts/Checks/unconnected");
        Directory.CreateDirectory(empty);
        var test=await c.Check(new("isolated",empty),token);
        Assert(test.User==null && test.LoginNeeded,"separate profile is not silently logged in");
        Console.WriteLine("No names, email addresses, usage values or credentials logged.");
    }
    static List<WindowLimit> Read(string limits) => UsageLimits.Parse("noise\n{invalid\n"+"""{"type":"control_response","response":{"request_id":"dashboard","subtype":"success","response":{"rate_limits_available":true,"rate_limits":"""+limits+"}}}\n");
    static void Evaluate()
    {
        var q=Read("""{"limits":[{"kind":"session","percent":31,"resets_at":"2026-12-15T00:15:00+09:00"},{"kind":"weekly_all","percent":100,"resets_at":"2026-12-17T11:30:00Z"},{"kind":"weekly_scoped","scope":{"model":{"display_name":"Fable"}},"percent":7,"resets_at":"2026-12-18T06:00:00Z"}],"five_hour":{"utilization":31},"seven_day":{"utilization":100},"model_scoped":[{"display_name":"Fable","utilization":7}]}""");
        Assert(q.Count==3 && q[0].Left==69 && q[1].Left==0 && q[2].Left==93,"correct remaining percentages and no duplicates");
        Assert(q[0].Resets?.UtcDateTime.Hour==15 && q[0].Resets?.UtcDateTime.Day==14,"offset to UTC");
        Assert(q[0].Expired(q[0].Resets!.Value),"expired at reset");
        Assert(q[0].TimeLeft(q[0].Resets!.Value.AddMinutes(-2))=="2분 후","countdown");
        q=Read("""{"five_hour":null,"seven_day":{"utilization":0.5,"resets_at":1800000000},"model_scoped":[{"display_name":"Fable","utilization":35,"resets_at":1800000000000}]}""");
        Assert(q.Count==2 && q[0].Key=="week" && q[0].Left==99.5 && q[0].Resets==q[1].Resets,"missing 5h, fractional percent, unix times");
        Assert(Read("""{"seven_day":{"utilization":null},"five_hour":{"utilization":"oops"}}""").Count==0,"bad data is not 100%");
        Assert(Read("""{"seven_day":{"utilization":174}}""").Single().Left==0,"overage");
        Assert(UsageLimits.Parse("bad response").Count==0,"unknown CLI reply");
        List<ResetGrant>? Passes(string json)
        {
            UsageLimits.Parse("""{"type":"control_response","response":{"request_id":"dashboard","subtype":"success","response":{"rate_limits":{"cedar_ember":"""+json+"}}}}",out var grants);
            return grants;
        }
        Assert(Passes("null")==null && Passes("""{"eligible":false}""")==null,"missing reset inventory is unknown");
        Assert(Passes("""{"grants":[]}""")?.Count==0,"explicitly empty inventory is known");
        Assert(Passes("""{"grants":[{"resets_left":1,"ends_at":"?"}]}""")==null,"invalid expiry is unknown");
        Assert(Passes("""{"grants":[{"resets_left":-1}]}""")==null,"invalid count is unknown");
        var at=DateTimeOffset.Parse("2026-12-16T00:00:00Z");
        var inventory=Passes("""{"eligible":true,"grants":[{"resets_left":2,"ends_at":"2026-12-19T02:00:00Z"},{"resets_left":1,"ends_at":"2026-12-16T13:45:00+09:00"},{"resets_left":3,"ends_at":"2026-12-15T23:00:00Z"},{"resets_left":0,"ends_at":"2026-12-16T01:00:00Z"}]}""")!;
        Assert(ResetGrant.Summary(inventory,at)==(3,at.AddMinutes(285)),"total unexpired resets, earliest expiration across time zones");
        Assert(ResetGrant.Summary(inventory,at.AddMinutes(285))==(2,at.AddDays(3).AddHours(2)),"expire locally at the boundary");
        Assert(ResetGrant.Summary(inventory,at.AddDays(6))==(0,null),"no countdown after last expiration");
        var limited=Passes("""{"eligible":true,"grants":[{"resets_left":4,"paused":true},{"resets_left":2,"starts_at":"2026-12-17T00:00:00Z"},{"resets_left":1,"usable_now":false,"use_requires_limit":true}]}""")!;
        Assert(ResetGrant.Summary(limited,at)==(1,null),"ignore paused and future grants but count unused resets that require a limit");
        Assert(ResetGrant.Summary(limited,at.AddDays(1))==(3,null),"grant becomes visible at start time");
        Assert(Passes("""{"eligible":false,"grants":[{"resets_left":2}]}""")==null,"ineligible grant data is unavailable");
        var period=new WindowLimit("week","",35,at.AddDays(4));
        List<ResetGrant>? ReadInventory(string block,WindowLimit expected)
        {
            using var response=System.Text.Json.JsonDocument.Parse(
                """{"seven_day":{"utilization":35,"resets_at":"2026-12-20T00:00:00Z"},"cedar_ember":"""+block+"}");
            return UsageLimits.ReadInventory(response.RootElement,[expected]);
        }
        const string both="""
            {"eligible":true,"grants":[
              {"type":"full","clears":["five_hour","seven_day"],"resets_left":1,"ends_at":"2026-12-17T01:00:00Z"},
              {"type":"full","gives_back_weekly":true,"resets_left":2,"ends_at":"2027-03-09T07:59:00Z"},
              {"type":"full","gives_back_weekly":true,"resets_left":1,"ends_at":"2026-12-18T00:00:00Z"}
            ]}
            """;
        var result=ReadInventory(both,period);
        Assert(result is [{Kind:"전체",Count:1},{Kind:"Fable",Count:2},{Kind:"Fable",Count:1}] &&
               ResetGrant.Summary(result.Where(g=>g.Kind=="Fable"),at)==(3,at.AddDays(2)),
            "read a standalone reset response and use the earliest expiry within a kind");
        Assert(ReadInventory(both,period with {Resets=at.AddDays(1)})==null &&
               ReadInventory("null",period)==null &&
               ReadInventory("""{"eligible":false,"grants":[]}""",period)==null &&
               ReadInventory("""{"eligible":true,"grants":[]}""",period)?.Count==0,
            "an unmatched weekly window and a missing or ineligible response must never mean zero");
        Assert(ReadInventory("""{"eligible":true,"grants":[{"paused":"true","resets_left":1}]}""",period)==null &&
               ReadInventory("""{"eligible":true,"grants":[{"resets_left":4,"resets_total":2}]}""",period)==null &&
               ReadInventory("""{"eligible":true,"grants":[{"resets_left":0,"resets_total":1}]}""",period)?.Count==0,
            "reject malformed or impossible totals without discarding a confirmed exhausted inventory");
        var perProfile=new[]{both,"""{"eligible":true,"grants":[]}""","""{"eligible":true,"grants":[{"type":"5-hour","resets_left":4}]}"""};
        var samples=Task.WhenAll(perProfile.Select(block=>Task.Run(()=>ReadInventory(block,period)))).GetAwaiter().GetResult();
        Assert(samples[0]?.Count==3 && samples[1]?.Count==0 && samples[2] is [{Kind:"5시간",Count:4}],
            "simultaneous independent responses keep each account's own quantities and kinds");
        var screen=DesktopResets.Parse([
            "제한 초기화","3개 사용 가능","Fable 초기화 · 2","Fable 초기화 · 2","모두 2027년 3월 9일 오후 4:59 GMT+9에 만료",
            "무료로 초기화 Fable 초기화 · 2","주간 초기화","만료일: 2027년 3월 8일 오전 9:00 GMT+9",
            "무료로 초기화 주간 초기화","사용 크레딧"]);
        Assert(screen is [{Kind:"Fable",Count:2,Estimated:false},{Kind:"주간",Count:1}] &&
            screen[0].Ends==new DateTimeOffset(2027,3,9,7,59,0,TimeSpan.Zero),
            "read a mixed Desktop reset section once per card with the displayed time zone");
        var single=DesktopResets.Parse(["제한 초기화","Fable 초기화","만료일: 2027년 3월 9일 오후 4:59 GMT+9","무료로 초기화 Fable 초기화"]);
        Assert(single is [{Kind:"Fable",Count:1,Estimated:true}],"mark an unnumbered single card as estimated");
        Assert(DesktopResets.Parse(["사용량","12월 22일 오후 2:00에 초기화"])==null &&
            DesktopResets.Parse(["제한 초기화","2개 사용 가능","Fable 초기화","무료로 초기화 Fable 초기화"])==null &&
            DesktopResets.Parse(["제한 초기화","Fable 초기화"])==null,
            "never infer inventory from weekly limits, a mismatched total or a loading screen");
        var p=new Profile("가 나",Path.GetFullPath(@"artifacts\A & B\1"));
        var c=new Claude(@"C:\Program Files\cli\claude.exe");
        var opt=c.Options(p,@"C:\Test & Folder (1)",false);
        Assert(opt.FileName==c.Exe && opt.Environment["CLAUDE_CONFIG_DIR"]==p.Directory && !opt.UseShellExecute && opt.ArgumentList.Count==0 &&
            opt.WorkingDirectory==@"C:\Test & Folder (1)" && !opt.CreateNoWindow && !opt.RedirectStandardInput,"isolated direct launch with spaces and shell symbols");
        var second=c.Options(new Profile("B",Path.GetFullPath("artifacts/B")),Path.GetFullPath("artifacts"),false,"auth","login");
        Assert(second.Environment["CLAUDE_CONFIG_DIR"]!=opt.Environment["CLAUDE_CONFIG_DIR"] && second.ArgumentList.SequenceEqual(new[]{"auth","login"}),"login command");
        var pref=new Preferences {Profiles=[p],Folder=opt.WorkingDirectory,Interval=15,ShowRemainingTime=false};
        var root=Path.GetFullPath("artifacts/Checks/settings");
        pref.Save(root); pref.Save(root);
        var again=Preferences.Load(root);
        Assert(again.Folder==pref.Folder && again.Profiles.Single()==p && again.Interval==15,"atomic roundtrip");
        Assert(!again.ShowRemainingTime,"calendar mode survives restart");
        var legacy=System.Text.Json.JsonSerializer.Deserialize<Preferences>("{}")!;
        Assert(legacy.ShowRemainingTime,"countdown defaults on for older settings");
        Assert(!legacy.ShowUsed && !again.ShowUsed,"older settings keep showing what is left");
        pref.ShowUsed=true;
        pref.Save(root);
        Assert(Preferences.Load(root).ShowUsed,"the used display survives restart");
        pref.ShowUsed=false;
        pref.Save(root);
        Assert(!legacy.PreferSoonestReset,"existing settings keep remaining percentage priority");
        var local=new DateTimeOffset(2026,12,14,23,45,0,TimeSpan.FromHours(9));
        var deadline=new WindowLimit("model","Fable",35,local.AddDays(4).AddHours(3).ToUniversalTime());
        Assert(deadline.ResetText(local,true)=="4일 3시간 남음","multi-day countdown across time zones");
        Assert(deadline.ResetText(local.AddHours(1),true)=="4일 2시간 남음","local tick without fetching usage");
        Assert(deadline.ResetText(local,false).EndsWith(" 초기화"),"calendar mode displays reset timestamp");
        string Remaining(TimeSpan? delta) => (deadline with {Resets=local+delta}).ResetText(local,true);
        Assert(Remaining(TimeSpan.FromDays(1))=="1일 남음","one full day");
        Assert(Remaining(TimeSpan.FromMinutes(230))=="3시간 50분 남음","hours and minutes across midnight");
        Assert(Remaining(TimeSpan.FromMinutes(42))=="42분 남음","minutes");
        Assert(Remaining(TimeSpan.FromSeconds(59))=="1분 미만 남음","less than a minute");
        Assert(Remaining(TimeSpan.Zero)=="초기화 시각 지남" && Remaining(TimeSpan.FromSeconds(-2))=="초기화 시각 지남","no negative countdown");
        Assert(Remaining(null)=="초기화 시각 미제공","missing time is not a countdown");
        Assert(Preferences.Same(p.Directory+"\\",p.Directory.ToUpperInvariant()),"canonical profile paths");
    }
    static void LoginChecks()
    {
        Assert(BrowserLogin.IsLoginUrl(SampleLogin) && BrowserLogin.IsLoginUrl("https://claude.ai/oauth/authorize?test=1"),"subscription login destinations");
        Assert(new[]{"http://claude.ai/oauth/authorize?x","https://claude.ai.invalid/oauth/authorize?x",
            "https://claude.ai:404/oauth/authorize?x","https://example.com@claude.ai/oauth/authorize?x",
            "https://claude.ai/unrelated?x","--new-window","file:///C:/invalid",SampleLogin+"\n--arg"}
            .All(url=>!BrowserLogin.IsLoginUrl(url)),"reject non-login URLs, credentials, invalid schemes, ports and arguments");
        foreach(bool edge in new[]{false,true})
        {
            var browser=new LoginBrowser(edge ? "msedge.exe" : "chrome.exe",edge,LoginMode.Private);
            var regular=(browser with {Mode=LoginMode.Regular}).Options(SampleLogin);
            Assert(!regular.UseShellExecute && regular.ArgumentList.SequenceEqual(new[]{"--new-window",SampleLogin}) &&
                !regular.Environment.ContainsKey(BrowserLogin.Channel) && !regular.Environment.ContainsKey("CLAUDE_CONFIG_DIR"),
                browser.Exe+" regular login keeps the browser profile without private flags");
            string dir=Path.GetFullPath(@"artifacts\로그인 & 테스트\profile");
            var start=browser.Options(SampleLogin,dir);
            Assert(!start.UseShellExecute && start.ArgumentList.Contains(edge ? "--inprivate" : "--incognito") &&
                start.ArgumentList.Contains("--new-window") && start.ArgumentList.Last()==SampleLogin &&
                start.ArgumentList.Contains("--user-data-dir="+dir) && !start.Environment.ContainsKey("CLAUDE_CONFIG_DIR"),
                browser.Exe+" private window with separate data directory and single URL argument");
        }
    }
    static void WebChecks()
    {
        const string data=@"C:\Test Data";
        var folder=WebAccount.Folder(data,"User@Example.com");
        Assert(folder!=null && folder==WebAccount.Folder(data," user@example.com ") && folder!=WebAccount.Folder(data,"other@example.com") &&
            folder.StartsWith(data+@"\WebProfiles\") && !folder.Contains("example",StringComparison.OrdinalIgnoreCase) && WebAccount.Folder(data,"")==null,
            "one stable web window per account, without exposing its email");
        var start=WebAccount.Options(new("chrome.exe",false,LoginMode.Regular),folder!);
        Assert(!start.UseShellExecute && start.ArgumentList.Contains("--user-data-dir="+folder) && start.ArgumentList.Last()=="--app="+WebAccount.Page &&
            !start.ArgumentList.Any(x=>x.StartsWith("--profile-directory")) &&
            !start.Environment.ContainsKey("CLAUDE_CONFIG_DIR") && !start.Environment.ContainsKey(BrowserLogin.Channel),
            "keep the account's web window apart from the regular browser profiles");
        string root=Directory.CreateDirectory(Path.GetFullPath("artifacts/Checks/Web "+Guid.NewGuid().ToString("N")[..8])).FullName;
        bool fresh=Preferences.Load(root).MatchWeb;
        new Preferences {MatchWeb=false}.Save(root);
        Assert(fresh && !Preferences.Load(root).MatchWeb,"web matching starts on and stays off once disabled");
    }
    static void LinkChecks()
    {
        const string link="claude://login/callback?code=test%20only&state=1";
        Assert(DesktopLinks.IsLink(link) && new[]{"","https://claude.ai/","--user-data-dir=C:\\x","claude://a b","claude://a\"b","claude://a\nb",
            "claude://"+new string('a',20000)}.All(x=>!DesktopLinks.IsLink(x)),"accept only single, bounded claude links");
        var main=new DesktopProfile("",@"C:\Test\Claude",true,Guid.Empty,Guid.Empty);
        var other=new DesktopProfile("",@"C:\Test Profiles\account3",false,Guid.Empty,Guid.Empty);
        Assert(DesktopLinks.Options("Claude.exe",other,link).ArgumentList.SequenceEqual(new[]{"--user-data-dir="+other.Data,"--",link}) &&
            DesktopLinks.Options("Claude.exe",main,link).ArgumentList.SequenceEqual(new[]{"--",link}),
            "send a login link to the exact Desktop profile, after the switch separator");
        Assert(DesktopLinks.Select([(other,[])],[])==other && DesktopLinks.Select([(main,[10]),(other,[20])],[5,20,10])==other &&
            DesktopLinks.Select([(main,[10]),(other,[20])],[10,20])==main && DesktopLinks.Select([(main,[10]),(other,[20])],[5])==null,
            "choose the only or topmost Claude window and never guess");
        Assert(!DesktopLinks.ForwardIfRequested([]) && !DesktopLinks.ForwardIfRequested(["--updated","x"]) &&
            DesktopLinks.ForwardIfRequested([DesktopLinks.Command,"https://example.com"]) && DesktopLinks.ForwardIfRequested([DesktopLinks.Command]),
            "consume an invalid link without opening Claude or the dashboard");
        string scratch=@"Software\RelayDeck-Checks-"+Guid.NewGuid().ToString("N");
        using(var hive=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(scratch))
        {
            try
            {
                DesktopLinks.Register(@"C:\Test App\RelayDeck.exe",hive);
                object? Value(string path,string name){using var key=hive.OpenSubKey(path);return key?.GetValue(name);}
                Assert((string?)Value(@"Software\Classes\"+DesktopLinks.ProgId+@"\shell\open\command","")=="\"C:\\Test App\\RelayDeck.exe\" --desktop-link \"%1\"" &&
                    (string?)Value((string)Value(@"Software\RegisteredApplications","RelayDeck")!+@"\UrlAssociations","claude")==DesktopLinks.ProgId &&
                    Value(@"Software\Classes\claude","")==null,"offer RelayDeck for links without replacing Claude's own registration");
            }
            finally {Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(scratch);}
        }
    }
    static void RelayChecks()
    {
        var now=DateTimeOffset.Now;
        var dir=Directory.CreateDirectory(Path.GetFullPath("artifacts/Checks/policy")).FullName;
        var a=new Profile("A",Path.Combine(dir,"a"));
        var b=new Profile("B",Path.Combine(dir,"b"));
        var c=new Profile("C",Path.Combine(dir,"c"));
        var owner=new Identity("a@example.com","max","one");
        var second=owner with {Email="b@example.com"};
        var third=owner with {Email="c@example.com"};
        var p=new Preferences {Profiles=[a,b,c]};
        Assert(!p.AutoSwitch && p.SwitchAccounts.Count==0,"auto switch defaults off");
        p.SwitchAccounts=[RelayPolicy.Key(a,owner),RelayPolicy.Key(b,second),RelayPolicy.Key(c,third)];
        Assert(!RelayPolicy.Allowed(p,a,owner),"disabled switch overrides opt-ins");
        p.AutoSwitch=true;
        p.Save(dir);
        p=Preferences.Load(dir);
        Assert(RelayPolicy.Allowed(p,b,second) && !File.ReadAllText(Path.Combine(dir,"dashboard.json")).Contains("@example.com"),"participation persists without emails");
        Assert(!RelayPolicy.Allowed(p,a,second) && !RelayPolicy.Allowed(p,a,owner with {Organization="two"}),"login and organization change require opt-in");
        p.Share=false;
        Assert(!RelayPolicy.Allowed(p,a,owner),"independent sessions never switch");
        p.Share=true;
        WindowLimit Limit(double used)=>new("session","",used,now.AddHours(2));
        var model=new WindowLimit("model","Opus",100,now.AddDays(2));
        Readout report=new(owner,[Limit(25),model]);
        Assert(RelayPolicy.Exhausted(report,"claude-opus-5-5",now) && !RelayPolicy.Exhausted(report,"sonnet",now),"matching model required for scoped limit");
        Assert(!RelayPolicy.Exhausted(report with {Limits=[Limit(100)]},"",now.AddHours(3)) &&
            !RelayPolicy.Exhausted(report with {Error="unavailable"},"opus",now),"expired or failed query is not proof of exhaustion");
        Assert(RelayPolicy.Exhausted(report with {Limits=[Limit(100)]},"",now),"session exhausted");
        var tried=new HashSet<string>(StringComparer.OrdinalIgnoreCase){owner.Email};
        var bData=new Readout(second,[Limit(20),new("week","",68,now.AddMinutes(20))]);
        var cData=new Readout(third,[Limit(50)]);
        Profile? Pick(string activeModel="opus")=>RelayPolicy.Choose(p,owner,activeModel,tried,[(a,new(owner,[Limit(0)])),(b,bData),(c,cData)],now);
        Assert(Pick()==c,"highest minimum remaining across applicable windows");
        p.SetMerge(c,true,false);
        Assert(Pick()==b && p.MergeDesktop(c) && !RelayPolicy.Allowed(p,c,third),
            "exclude an independent terminal from auto-switch even when it has more room and a prior opt-in");
        p.SetMerge(c,true,true);
        p.PreferSoonestReset=true;
        p.Save(dir);
        p=Preferences.Load(dir);
        Assert(p.PreferSoonestReset && Pick()==b,"soonest reset survives restart and can prioritize weekly reset");
        var soon=now.AddMinutes(10).ToOffset(TimeSpan.FromHours(-5));
        bData=bData with {Limits=[Limit(80) with {Resets=soon}]};
        Assert(Pick()==b,"compare actual session reset instants across time zones");
        bData=bData with {Limits=[Limit(80),model with {Used=10,Resets=soon}]};
        Assert(Pick()==b && Pick("sonnet")==c && Pick("")==c,"only the applicable model can give earlier reset priority");
        bData=bData with {Limits=[Limit(80)]};
        Assert(Pick()==c,"equal reset times favor higher remaining percentage");
        cData=cData with {Limits=[Limit(10) with {Resets=null}]};
        Assert(Pick()==b,"known reset outranks missing time even with less capacity");
        bData=bData with {Limits=[Limit(80) with {Resets=null}]};
        Assert(Pick()==c,"missing times on all eligible accounts fall back to remaining percentage");
        bData=bData with {Limits=[Limit(80) with {Resets=null},new("week","",80,soon)]};
        cData=cData with {Limits=[Limit(50)]};
        Assert(Pick()==b,"missing session time still permits a known weekly reset");
        bData=bData with {Limits=[Limit(5) with {Resets=now}]};
        Assert(Pick()==c,"elapsed reset cannot be selected");
        bData=bData with {Limits=[Limit(100) with {Resets=soon}]};
        Assert(Pick()==c,"imminent reset does not override exhaustion");
        bData=bData with {Limits=[Limit(20)]};
        tried.Add(third.Email.ToUpperInvariant());
        Assert(Pick()==b,"no switching back to tried accounts");
        bData=bData with {Limits=[Limit(10),model]};
        Assert(Pick()==null,"exhausted target excluded");
        bData=bData with {Limits=[Limit(10)],Error="offline"};
        Assert(Pick()==null,"stale display cannot trigger a switch");
        bData=bData with {Error=null};
        p.SwitchAccounts.Remove(RelayPolicy.Key(b,second));
        Assert(Pick()==null,"unselected account excluded");
        var s=new Conversation();
        RelaySignal? Parse(string error,string agent="")=>RelaySignal.Parse(System.Text.Json.JsonSerializer.SerializeToElement(
            new {session_id=s.Id,agent_id=agent,hook_event_name="StopFailure",error,prompt="private text"}));
        Assert(Parse("rate_limit") is {Kind:"limit",Prompt:""} && Parse("overloaded")?.Kind=="other" &&
            Parse("rate_limit","child")==null,"only main rate limit events without prompt contents");
        s.FileName=Path.Combine(dir,s.Id+".jsonl");
        var id=Guid.NewGuid();
        string Record(object value)=>System.Text.Json.JsonSerializer.Serialize(value)+"\n";
        File.WriteAllText(s.FileName,Record(new {type="api-request",sessionId=s.Id,@params=new {model="claude-opus-5-5"}})+
            Record(new {type="assistant",sessionId=s.Id,uuid=id,error="rate_limit",isApiErrorMessage=true}));
        Assert(LimitFailure.Latest(s)==new LimitFailure(id,"claude-opus-5-5"),"matching interrupted message and model");
        File.AppendAllText(s.FileName,Record(new {type="api-request",sessionId=s.Id,@params=new {model="sonnet"}}));
        Assert(LimitFailure.Latest(s)==new LimitFailure(id,"sonnet"),"late interactive API metadata preserves the failure");
        File.AppendAllText(s.FileName,Record(new {type="user",sessionId=s.Id,promptId="new"})+
            Record(new {type="assistant",sessionId=s.Id,uuid=id,error="rate_limit",isApiErrorMessage=true}));
        Assert(LimitFailure.Latest(s,"old")==null && LimitFailure.Latest(s,"new")!=null,"ignore delayed failure from old prompt");
        File.AppendAllText(s.FileName,Record(new {type="user",sessionId=s.Id}));
        Assert(LimitFailure.Latest(s)==null,"new user input invalidates old failure");
        File.AppendAllText(s.FileName,Record(new {type="assistant",sessionId=s.Id,uuid=id,error="rate_limit",isApiErrorMessage=true,apiErrorIsTransient=true}));
        Assert(LimitFailure.Latest(s)==null,"transient error is not a switch");
    }
    static void ActivityChecks()
    {
        var root=Path.GetFullPath("artifacts/Checks/activity "+Guid.NewGuid().ToString("N")[..8]);
        var a=new Profile("A",Path.Combine(root,"A"));
        var b=new Profile("B",Path.Combine(root,"B"));
        var folder=Directory.CreateDirectory(Path.Combine(a.Directory,"sessions")).FullName;
        using var proc=System.Diagnostics.Process.GetCurrentProcess();
        var file=Path.Combine(folder,proc.Id+".json");
        var birth=proc.StartTime.ToFileTimeUtc();
        void Marker(string kind,long start,int pid,string entrypoint="claude-desktop",string? parentSessionId=null)=>
            File.WriteAllText(file,System.Text.Json.JsonSerializer.Serialize(
                new {pid,kind,procStart=start.ToString(),entrypoint,status="working",parentSessionId}));
        File.WriteAllText(file,"{");
        Assert(SessionActivity.Discover([a,b]).Count==0,"skip incomplete and missing session metadata");
        Marker("sdk",birth,proc.Id);
        Assert(SessionActivity.Discover([a]).Count==0,"non-interactive query is not a terminal");
        Marker("interactive",birth+1,proc.Id);
        Assert(SessionActivity.Discover([a]).Count==0,"ignore stale metadata after PID reuse");
        Marker("interactive",birth,proc.Id+1);
        Assert(SessionActivity.Discover([a]).Count==0,"marker file and process id must match");
        Marker("interactive",birth,proc.Id);
        var found=SessionActivity.Discover([a,b]);
        Assert(found.Count==1 && found.Single().Desktop && found.Single().Working,
            "retain the Desktop work warning before shutdown");
        var s=new Conversation {Origin=b.Directory,Folder=root};
        s.Track(proc,a);
        var options=new Preferences {Profiles=[a,b],Conversations=[s]};
        HashSet<string> External()=>SessionActivity.TerminalOwners(new(),SessionActivity.Scan([a,b],[]).Terminals);
        Assert(External().Count==0,"Desktop markers cannot light up terminal rows");
        foreach(var entry in new[]{"sdk-cli","claude-vscode","unknown"})
        {
            Marker("interactive",birth,proc.Id,entry);
            Assert(External().Count==0,entry+" is not an interactive CLI");
        }
        Marker("interactive",birth,proc.Id,"cli","parent");
        Assert(External().Count==0,"child sessions are not standalone terminals");
        Marker("interactive",birth,proc.Id,"cli");
        Assert(External().SetEquals([a.Directory]),"live interactive CLI counts even when launched separately");
        Assert(SessionActivity.TerminalOwners(options,[]).SetEquals([a.Directory]),"a running unselected conversation is included");
        Assert(s.Running() && s.RunningProfile==a.Directory,"track the shared terminal separately");
        var apps=new DesktopExit.Activity();
        Assert(apps.Scan([],null).Count==0,"a marker and tracked terminal cannot assert Desktop ownership");
        s.Track(proc,b);
        Assert(SessionActivity.TerminalOwners(options,SessionActivity.Scan([a,b],[]).Terminals).SetEquals([b.Directory]),
            "current terminal account takes precedence over an old marker");
        Assert(s.Running() && s.RunningProfile==b.Directory,"terminal transfer takes precedence over old metadata");
        s.StartUtc++;
        Assert(!s.Running(),"expired tracked session is inactive");
        Assert(SessionActivity.TerminalOwners(options,[]).Count==0,"PID reuse cannot create a running badge");
        s.StartUtc=0;
        Assert(SessionActivity.TerminalOwners(options,[]).Count==0,"unverified birth time cannot create a running badge");
        var independent=new RunningTerminal();
        independent.Track(proc,a);
        options.Independent.Add(independent);
        options.Share=false;
        options.Save(root);
        var read=Preferences.Load(root);
        Assert(read.Independent.Single().Running() && read.Current()==null && read.Conversations.Count==1,
            "independent terminal survives dashboard restart without becoming a shared conversation");
        File.Delete(file);
        Assert(SessionActivity.Discover([a]).Count==0,"external session disappears when marker is removed");
    }
    static void Render()
    {
        var app=new Application();
        var t=new DateTimeOffset(2026,12,14,14,25,35,TimeSpan.FromHours(9));
        WindowLimit Five(int left, int hours,int minutes)=>new("session","",100-left,t.AddHours(hours).AddMinutes(minutes));
        WindowLimit Week(int left,int days,int hours)=>new("week","",100-left,t.AddDays(days).AddHours(hours));
        WindowLimit Model(string name,int left,int days,int hours)=>new("model",name,100-left,t.AddDays(days).AddHours(hours));
        Readout[] rows=[
            new(new("studio@example.com","max","A"),[Five(84,3,20),Week(62,4,3),Model("Fable",40,4,3)],Grants:[new(2,t.AddDays(30),Kind:"전체"),new(1,t.AddDays(6).AddHours(8),Kind:"Fable")]),
            new(new("personal@example.com","pro","B"),[Five(18,0,42),Week(37,2,4)],Grants:[]),
            new(new("dev@example.com","max","C"),[Week(91,5,7),Model("Fable",77,5,7)],Grants:[new(1,t.AddHours(7).AddMinutes(23),Kind:"5시간")]),
            new(new("lab@example.com","team","D"),[Five(0,1,12),Week(8,1,4),Model("Sonnet",25,1,4)]),
            new(null,[],"로그인이 필요합니다.",true)];
        string[] labels=["스튜디오","개인 작업","개발 팀","연구실","새 계정"];
        void Draw(string file,int number,int width,int height)
        {
            var settings=new Preferences {Folder=@"C:\Projects\Workspace",ShowRemainingTime=file!="calendar",
                TerminalMode=file is "calendar" or "terminal" or "account-terminal",Share=!file.StartsWith("account-")};
            for(int i=0;i<number;i++)settings.Profiles.Add(new(labels[i],@"C:\Profile"+i));
            if(file is "preview" or "terminal")
                foreach(int i in new[]{1,3})settings.SetMerge(settings.Profiles[i],settings.TerminalMode,false);
            if(file is "preview" or "calendar" or "terminal")
            {
                settings.AutoSwitch=file=="terminal";
                settings.PreferSoonestReset=file=="terminal";
                foreach(var p in settings.Profiles.Take(3))settings.SwitchAccounts.Add(RelayPolicy.Key(p,rows[settings.Profiles.IndexOf(p)].User));
                var s=new Conversation {Origin=settings.Profiles[0].Directory,Folder=settings.Folder,
                    Created=t.AddMinutes(-75),Id=Guid.Parse("7e4dc621-4629-447e-ad0a-172f0f74d96a")};
                if(file=="terminal")
                {
                    using var proc=System.Diagnostics.Process.GetCurrentProcess();
                    s.Track(proc,settings.Profiles[0]);
                }
                settings.Conversations.Add(s);
                if(file!="preview")settings.Selected[settings.Folder]=s.Id;
            }
            var win=new MainWindow(settings,true);
            win.Preview(rows[..number],t,file is "preview" or "terminal" ? settings.Profiles[2].Directory : null);
            if(file=="preview")
                Assert(win.Rows.Children.Cast<AccountRow>().Single(r=>r.Recommended).Profile==settings.Profiles[2] &&
                    win.UsageHistory.IsEnabled && win.SessionManager.Visibility==Visibility.Visible,
                    "a single eligible recommended account and direct access to usage and session management");
            Assert(win.Rows.Children.Cast<AccountRow>().All(r=>r.MergeSessions.IsChecked==settings.Merges(r.Profile,settings.TerminalMode)
                && r.AccountSessions.IsChecked!=r.MergeSessions.IsChecked) &&
                (win.ConnectSession.Visibility==Visibility.Visible)==(settings.TerminalMode && settings.Profiles.Any(settings.MergeTerminal)),
                file+" exposes each account's selected session mode");
            if(file=="terminal")
            {
                var owner=(AccountRow)win.Rows.Children[2];
                var origin=(AccountRow)win.Rows.Children[0];
                var local=(AccountRow)win.Rows.Children[1];
                Assert(!local.Resume && local.Run.IsEnabled && !local.SessionBusy,
                    "a busy shared session leaves the independent account free to open a new terminal");
                Assert(!Labels(owner).Contains("● 실행 중") && !owner.Run.IsEnabled &&
                    !win.RunningLabel.Text.Contains(owner.Profile.Label),"hide the Desktop owner in terminal mode");
                Assert(origin.OwnsSession && Labels(origin).Contains("● 실행 중") && !origin.Run.IsEnabled &&
                    win.RunningLabel.Text=="● 실행 중   "+origin.Profile.Label,"active terminal highlighted in the table and header");
            }
            if(file=="calendar")Assert(win.RunningLabel.Text=="" && win.Rows.Children.Cast<AccountRow>().All(r=>!r.RunningInMode),
                "selecting a previous session does not imply it is running");
            if(file=="narrow")
            {
                var item=(AccountRow)win.Rows.Children[1];
                item.RunningInMode=true;
                item.Paint(t,true);
                Assert(Labels(item).Contains("● 실행 중") && item.Run.IsEnabled,"open Desktop retains the launch action");
            }
            var content=(Grid)win.Content;
            content.Background=win.Background;
            content.Measure(new Size(width,height));
            content.Arrange(new Rect(0,0,width,height));
            content.UpdateLayout();
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(content);
            var enc=new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create("artifacts/render/"+file+".png");
            enc.Save(stream);
            Assert(stream.Length>4000,file+" off-screen UI");
        }
        Draw("preview",4,1120,788);
        Draw("terminal",4,1120,872);
        Draw("account-desktop",4,920,788);
        Draw("account-terminal",4,920,860);
        Draw("calendar",4,1120,830);
        Draw("narrow",5,906,958);
        Draw("empty",0,1000,472);
        Draw("one",1,1120,494);
        var row=new AccountRow(new("A",@"C:\a"),0);
        row.Update(rows[0],t);
        static IEnumerable<string> Labels(DependencyObject root)
        {
            if(root is TextBlock block) yield return block.Text;
            foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                foreach(var label in Labels(child)) yield return label;
        }
        row.Paint(t,true);
        string[] labelsNow=Labels(row).ToArray();
        Assert(labelsNow.Contains("총 3장") && labelsNow.Contains("6일 8시간 남음") && labelsNow.Contains("30일 남음"),
            "total and each kind's earliest expiration on account row");
        Assert(labelsNow.Contains("3시간 20분 남음") && labelsNow.Count(s=>s=="4일 3시간 남음")==2,
            "countdown visible for all three windows");
        Assert(labelsNow.Contains("Fable") && !labelsNow.Any(s=>s.EndsWith(" 후") || s.EndsWith(" 초기화")),
            "no duplicate countdown or date and model label preserved");
        row.Paint(t,false);
        Assert(Labels(row).Any(s=>s.EndsWith(" 만료")),"absolute expiry follows the same setting");
        Assert(Labels(row).Count(s=>s.EndsWith(" 초기화"))==3,"all three labels return to calendar mode");
        using var mixed=System.Text.Json.JsonDocument.Parse("""
            {"grants":[
              {"resets_left":2,"type":"full","clears":["five_hour","seven_day","seven_day_overage_included"],"ends_at":"2026-12-19T14:25:35+09:00"},
              {"resets_left":1,"type":"full","gives_back_weekly":true,"clears":["five_hour","seven_day_overage_included"],"ends_at":"2026-12-15T14:25:35+09:00"},
              {"resets_left":3,"clears":["seven_day_overage_included"],"ends_at":"2026-12-17T14:25:35+09:00"},
              {"resets_left":1,"clears":["five_hour"]},{"resets_left":2,"clears":["seven_day"]},
              {"resets_left":1,"type":"unknown"},{"resets_left":7,"type":"weekly","paused":true}
            ]}
            """);
        var typed=new AccountRow(new("typed",@"C:\typed"),0);
        typed.Update(rows[0] with {Limits=[],Grants=UsageLimits.ReadGrants(mixed.RootElement)},t);
        typed.Paint(t,true);
        var groups=Labels(typed).ToArray();
        Assert(groups.Contains("Fable") && groups.Contains("4장") && groups.Contains("1일 남음") &&
               groups.Contains("전체") && groups.Contains("5일 남음") && groups.Contains("5시간") &&
               groups.Contains("주간") && groups.Contains("종류 미상") && groups.Contains("총 10장"),
            "distinct reset types, one count per grant, independent earliest expiry and unknown fallback");
        typed.Paint(t.AddDays(1),false);
        Assert(Labels(typed).Contains("3장") && Labels(typed).Contains("총 9장") &&
            Labels(typed).Count(x=>x.EndsWith(" 만료"))==2,"expiration changes only the affected group in calendar mode");
        typed.Update(rows[0] with {Grants=[new(1,t.AddDays(1),Kind:"Fable",Estimated:true)],DesktopReading=t},t);
        typed.Update(rows[0] with {Grants=null},t.AddMinutes(5));
        typed.Paint(t.AddMinutes(5),true);
        Assert(Labels(typed).Any(s=>s.Contains("추정")) && Labels(typed).Any(s=>s.Contains("14:25")),
            "a missing refresh keeps the original Desktop observation time and estimate");
        typed.Update(rows[0] with {Grants=null,Limits=rows[0].Limits.Select(x=>x with {Used=0}).ToList()},t.AddMinutes(6));
        Assert(typed.Grants==null,"a usage drop invalidates the previous screen even when the billing week stays the same");
        typed.Update(rows[0] with {Grants=[new(1,t.AddDays(1),Kind:"Fable")],DesktopReading=t},t);
        typed.WebStatus=ResetWeb.Reconnect;
        typed.Update(rows[0] with {Grants=null},t.AddMinutes(6));
        Assert(typed.Grants==null,"expired web login cannot revive an earlier Desktop value");
        typed.Update(rows[0] with {Grants=[new(1,t.AddDays(1),Kind:"Fable")],DesktopReading=t},t);
        typed.Update(rows[1] with {Grants=null},t.AddMinutes(6));
        Assert(typed.Grants==null,"never show another login's Desktop card");
        var gauge=new AccountRow(new("gauge",@"C:\gauge"),0);
        gauge.Update(new(rows[0].User,[new("week","",22,t.AddDays(2)),new("model","Fable",99.5,t.AddDays(2))]),t);
        gauge.Paint(t,true);
        Assert(Labels(gauge).Contains("78%") && Labels(gauge).Contains("<1%") && !Labels(gauge).Contains("22%"),
            "limits show what is left by default");
        gauge.Paint(t,true,true);
        Assert(Labels(gauge).Contains("22%") && Labels(gauge).Contains(">99%") && !Labels(gauge).Contains("78%"),
            "the used display shows the same limits as consumed, matching Claude's own screen");
        ResetGrant[] web=[new(2,t.AddDays(1),Kind:"전체")];
        void Seen(){typed.WebStatus=null;typed.Update(rows[0] with {Grants=web.ToList(),WebReading=t},t);}
        Seen();
        typed.WebStatus=ResetWeb.Mismatch;
        typed.Update(rows[0] with {Grants=null,Limits=rows[0].Limits.Select(x=>x with {Resets=x.Resets?.AddSeconds(1)}).ToList()},t.AddMinutes(6));
        typed.Paint(t.AddMinutes(6),true);
        Assert(typed.Grants is [{Count:2,Kind:"전체"}] && typed.WebReading==t && Labels(typed).Contains(ResetWeb.Mismatch) &&
            Labels(typed).Any(x=>x.StartsWith("이전 값 ")),"an unusable web refresh keeps the last web reading, marked as earlier, with the reason");
        Seen();
        typed.WebStatus=ResetWeb.Unavailable;
        typed.Update(rows[0] with {Grants=null,Limits=rows[0].Limits.Select(x=>x with {Used=0}).ToList()},t.AddMinutes(6));
        Assert(typed.Grants==null && typed.WebReading==null,"a usage drop discards the earlier web reading");
        Seen();
        typed.WebStatus=ResetWeb.Unavailable;
        typed.Update(rows[0] with {Grants=null,Limits=rows[0].Limits.Select(x=>x with {Resets=x.Resets?.AddDays(7)}).ToList()},t.AddMinutes(6));
        Assert(typed.Grants==null,"a new period discards the earlier web reading");
        Seen();
        typed.WebStatus=ResetWeb.Reconnect;
        typed.Update(rows[0] with {Grants=null},t.AddMinutes(6));
        Assert(typed.Grants==null,"an expired web login discards the earlier web reading");
        Seen();
        typed.Update(rows[0] with {Grants=null},t.AddMinutes(6));
        Assert(typed.Grants==null,"without a web attempt the earlier web reading is not kept");
        Seen();
        var lower=rows[0] with {Grants=null,Limits=rows[0].Limits.Select(x=>x with {Used=0}).ToList()};
        Assert(typed.Preview(lower,t.AddMinutes(6)) && typed.Limits.All(x=>x.Used==0) && typed.Checked==t.AddMinutes(6) &&
            typed.Grants is [{Count:2}],"limits appear before the reset lookup finishes and leave the reset reading alone");
        typed.WebStatus=ResetWeb.Unavailable;
        typed.Update(lower,t.AddMinutes(6));
        Assert(typed.Grants==null,"an early limit display cannot hide a usage drop from the reset reading");
        Assert(!typed.Preview(rows[1],t) && !typed.Preview(rows[0] with {Error="offline"},t) && !typed.Preview(rows[0] with {Limits=[]},t),
            "another login, a failure or an empty answer is never shown early");
        typed.WebStatus=ResetWeb.Withheld;
        typed.Paint(t.AddMinutes(6),true);
        Assert(Labels(typed).Contains(ResetWeb.Withheld) && !Labels(typed).Contains("0장"),"a withheld list is never shown as zero");
        row.Update(rows[0] with { Error="offline",Limits=[]},t.AddMinutes(5));
        Assert(row.Limits.Count==3 && row.Checked==t,"same identity failure retains timestamp");
        row.Update(rows[1] with { Error="offline",Limits=[],Grants=null},t.AddMinutes(10));
        Assert(row.Limits.Count==0 && row.Checked==null && row.Grants==null,"identity change invalidates old snapshot and reset grants");
        row.Update(rows[4],t);
        row.Paint(t,true);
        Assert(row.NeedsLogin && row.Run.IsEnabled,"login accessible");
        app.Shutdown();
    }
}
