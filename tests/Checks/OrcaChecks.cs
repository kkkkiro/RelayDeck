using System.Diagnostics;
using System.Text.Json;
using RelayDeck;

// The launcher Orca starts instead of Claude Code, and the account list RelayDeck writes for it.
internal static class OrcaChecks
{
    const string Probe="RELAYDECK_ORCA_PROBE";
    sealed record Seen(string[] Args,string? Config,string? Key,string Input);

    // Stands in for claude.exe.
    public static int? Fake(string[] args)
    {
        if(Environment.GetEnvironmentVariable(Probe) is not {} file)return null;
        File.WriteAllText(file,JsonSerializer.Serialize(new Seen(args,Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"),
            Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"),Console.IsInputRedirected ? Console.In.ReadToEnd() : "")));
        Console.WriteLine("reply");
        if(args.Contains("--hold"))Thread.Sleep(20000);
        return 7;
    }

    public static void Run(Action<bool,string> check)
    {
        string root=Path.Combine(Path.GetTempPath(),"RelayDeck orca "+Guid.NewGuid().ToString("N"));
        try
        {
            var link=new OrcaLink(root);
            var store=link.Store;
            var now=DateTimeOffset.Now;
            OrcaAccount Account(string id,double? left,DateTimeOffset? reset=null,bool ready=true)
            {
                var home=Directory.CreateDirectory(Path.Combine(root,"home",id)).FullName;
                if(ready)File.WriteAllText(Path.Combine(home,".credentials.json"),"");
                return new(id,id,home,left is {} n ? [new("주간",n,reset ?? now.AddDays(3)),new("Fable 주간",0,now.AddDays(3),false)] : [],now);
            }
            var a=Account("a",20);
            var b=Account("b",70);
            var state=new OrcaState(1,Environment.ProcessPath!,null,[a,b]);

            // Choosing
            check(OrcaStore.Pick(state,"auto",now)==b,"Orca auto picks the account with the most room, ignoring model limits");
            check(OrcaStore.Pick(state,"a",now)==a,"Orca uses a chosen account even with less room");
            var renewed=Account("a",0,now.AddMinutes(-1));
            check(OrcaStore.Pick(state with {Accounts=[renewed,b]},"auto",now)==renewed,"Orca auto counts a limit that has reset as full");
            check(OrcaStore.Pick(state with {Accounts=[Account("u",null),a]},"auto",now)==a,"Orca auto prefers known room over unknown limits");
            check(OrcaStore.Pick(state with {Accounts=[Account("u",null),Account("z",0)]},"auto",now)!.Id=="u","Orca auto prefers unknown limits over none left");
            check(OrcaStore.Pick(state with {Accounts=[a,Account("out",99,null,false)]},"out",now)==a,"Orca skips an account that is signed out");
            check(store.Choice=="auto","Orca starts on automatic choice");

            // Saving
            check(store.Save(state) && !store.Save(state),"The Orca account list is written only when it changes");
            check(store.Load() is {} loaded && loaded.Accounts.Count==2 && loaded.Accounts[1].Limits[0].Left==70,"The Orca account list reads back");

            // Launcher
            link.InstallLauncher();
            string launcher=link.LauncherPath,seen=Path.Combine(root,"seen.json");
            (int Code,Seen? Seen,string Output) Start(string[] args,string? config=null)
            {
                File.Delete(seen);
                var start=new ProcessStartInfo(launcher) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                    RedirectStandardOutput=true,RedirectStandardError=true};
                foreach(var arg in args)start.ArgumentList.Add(arg);
                start.Environment[Probe]=seen;
                start.Environment["ANTHROPIC_API_KEY"]="inherited";
                start.Environment.Remove("CLAUDE_CONFIG_DIR");
                if(config!=null)start.Environment["CLAUDE_CONFIG_DIR"]=config;
                using var process=Process.Start(start)!;
                process.StandardInput.Write("hello");
                process.StandardInput.Close();
                var output=process.StandardOutput.ReadToEnd();
                if(!process.WaitForExit(15000))throw new Exception("The launcher did not exit");
                return (process.ExitCode,File.Exists(seen) ? JsonSerializer.Deserialize<Seen>(File.ReadAllText(seen)) : null,output);
            }
            string one=Guid.NewGuid().ToString(),two=Guid.NewGuid().ToString(),fork=Guid.NewGuid().ToString(),old=Guid.NewGuid().ToString();
            store.Choice="a";
            string[] first=["--session-id="+one,"--append-system-prompt","두 단어 \"따옴표\" \\",""];
            var run=Start(first);
            check(run is {Code:7,Seen:{Input:"hello",Key:null}} && run.Output.Trim()=="reply" && run.Seen.Args.SequenceEqual(first) && run.Seen.Config==a.Home,
                "The Orca launcher passes arguments, input, output and exit code through on the chosen account");
            store.Choice="b";
            check(Start(["--session-id",two]).Seen!.Config==b.Home,"A second Orca session uses another account");
            check(Start(["--resume="+one]).Seen!.Config==a.Home,"A resumed Orca session keeps its account");
            check(Start(["--resume",one,"--fork-session","--session-id",fork]).Seen!.Config==a.Home && store.Bound(Guid.Parse(fork))=="a","A forked Orca session stays on its source account");
            check(Start(["--resume",old],a.Home).Seen!.Config==a.Home && store.Bound(Guid.Parse(old))=="a","A session from before the connection keeps the account Orca gave it");
            var probe=Start(["--version"],a.Home);
            check(probe.Seen is {Key:"inherited"} && probe.Seen.Config==a.Home && probe.Seen.Args.SequenceEqual(["--version"]),"A version check passes through untouched");
            check(Start(["mcp","list"]).Seen!.Args.SequenceEqual(["mcp","list"]),"A Claude Code command passes through untouched");
            check(Directory.GetFiles(Path.Combine(root,"orca","sessions")).Length==4,"Only conversations are remembered");

            store.Save(state with {Accounts=[b]});
            store.Choice="auto";
            check(Start(["--resume="+one]) is {Code:1,Seen:null},"A session is not moved to another account by itself");
            store.Save(state with {Accounts=[a with {Hidden=true},b]});
            store.Choice="a";
            check(Start(["--resume="+one]).Seen!.Config==a.Home,"A session continues on an account that is no longer offered");
            check(Start(["--session-id",Guid.NewGuid().ToString()]).Seen!.Config==b.Home,"A new session never uses an account that is no longer offered");

            // Ending only the launcher ends Claude Code too, and an update can replace a launcher in use.
            var hold=new ProcessStartInfo(launcher) {UseShellExecute=false,CreateNoWindow=true,ArgumentList={"--hold","--version"}};
            File.Delete(seen);
            hold.Environment[Probe]=seen;
            using(var process=Process.Start(hold)!)
            {
                for(int i=0;i<100 && !File.Exists(seen);i++)Thread.Sleep(50);
                Thread.Sleep(200);
                File.AppendAllText(Path.Combine(root,"note"),"");
                var aside=launcher+".x.old";
                File.Move(launcher,aside);
                link.InstallLauncher();
                check(File.Exists(launcher) && !process.HasExited,"The launcher can be replaced while a session runs");
                var children=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Environment.ProcessPath!)).Where(p=>p.Id!=Environment.ProcessId).ToArray();
                process.Kill();
                process.WaitForExit();
                check(children.Length>0 && children.All(p=>p.WaitForExit(3000)),"Claude Code ends with its launcher");
            }

            // Accounts
            using var doc=JsonDocument.Parse($$"""
                {"accounts":[{"id":"m1","email":"One@example.com","managedAuthRuntime":"host","organizationUuid":"o1","home":{{JsonSerializer.Serialize(a.Home)}}},
                {"id":"w","email":"wsl@example.com","managedAuthRuntime":"wsl","organizationUuid":"o2","home":"/home/x"}],
                "systemDefaultHome":{{JsonSerializer.Serialize(b.Home)}},"systemDefaultEmail":"two@example.com","systemDefaultOrganizationUuid":"o3"}
                """);
            var logins=OrcaLink.ReadLogins(doc.RootElement);
            check(logins.Select(l=>l.Id).SequenceEqual(["m1","system"]),"Orca accounts on this computer are listed, with its own sign-in");
            AccountRow Row(string label,string email,string organization)
            {
                var row=new AccountRow(new(label,a.Home),0);
                row.Update(new(new(email,"max",organization),[new("week","",36,now.AddDays(1)),new("model","Fable",10,now.AddDays(1))]),now);
                return row;
            }
            var rows=new[]{Row("회사","one@example.com","o1"),Row("개인","two@example.com","other")};
            var claude=new Claude("claude.exe");
            string own=OrcaLink.IdOf(rows[1].Profile);
            var built=OrcaLink.Build(claude,logins,rows,null);
            check(built.Accounts[0] is {Id:"m1",Name:"회사",Limits:[{Name:"주간",Left:64,Common:true},{Name:"Fable 주간",Common:false}]},"An account in both uses Orca's folder with RelayDeck's name and limits");
            check(built.Accounts[1].Id==own && built.Accounts[1] is {Name:"개인",Limits.Count:2} && built.Accounts[1].Home==rows[1].Profile.Directory,
                "An account registered only in RelayDeck is offered from its own folder");
            check(built.Accounts[2] is {Id:"system",Name:"two@example.com",Limits.Count:0},"The same address in another organization is a different account");
            check(OrcaLink.Build(claude,[],rows,null).Accounts.Count==2,"No sign-in in Orca is needed");
            var unchecked1=new AccountRow(rows[1].Profile,0);
            check(OrcaLink.Build(claude,logins,[rows[0],unchecked1],built).Accounts.Single(x=>x.Id==own) is {Hidden:false,Limits.Count:2},"An account stays offered while it has not been checked");
            check(OrcaLink.Build(claude,logins,[rows[0]],built).Accounts.Single(x=>x.Id==own).Hidden,"An account removed from RelayDeck is kept only for its sessions");
        }
        finally {if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    // orca-live connect|disconnect <data folder> <id=home>... against the Orca that ORCA_USER_DATA_PATH names.
    public static int Live(string[] args)
    {
        var logins=args.Skip(3).Select(v=>v.Split('=',2)).Select(v=>new OrcaLink.Login(v[0],v[0]+"@example.com","",v[1])).ToList();
        if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ORCA_USER_DATA_PATH")))throw new Exception("Set ORCA_USER_DATA_PATH to a test folder");
        var link=new OrcaLink(args[2]) {TestLogins=logins,Cli=Environment.GetEnvironmentVariable("RELAYDECK_ORCA_CLI")!};
        if(args[1]=="connect")link.Connect(Claude.Resolve("")!,[],CancellationToken.None).GetAwaiter().GetResult();
        else link.Disconnect(CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine(args[1]+" ok");
        return 0;
    }
}
