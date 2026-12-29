using System.Diagnostics;
using System.Text.Json;
using RelayDeck;

// The launcher Orca starts instead of Claude Code, and the account list RelayDeck writes for it.
internal static class OrcaChecks
{
    const string Probe="RELAYDECK_ORCA_PROBE";
    sealed record Seen(string[] Args,string? Config,string? Key,string Input,string? Login=null,string? Plugins=null);

    // Stands in for claude.exe.
    public static int? Fake(string[] args)
    {
        if(Environment.GetEnvironmentVariable(Probe) is not {} file)return null;
        File.WriteAllText(file,JsonSerializer.Serialize(new Seen(args,Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"),
            Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY"),Console.IsInputRedirected ? Console.In.ReadToEnd() : "",
            Environment.GetEnvironmentVariable("CLAUDE_SECURESTORAGE_CONFIG_DIR"),Environment.GetEnvironmentVariable("CLAUDE_CODE_PLUGIN_DIRS"))));
        Console.WriteLine("reply");
        if(args.Contains("--hold"))Thread.Sleep(20000);
        return 7;
    }

    // A recursive delete reports an error for a junction, although it never follows one.
    static void Unlink(string home)
    {
        foreach(var link in Directory.GetDirectories(home).Where(d=>File.GetAttributes(d).HasFlag(FileAttributes.ReparsePoint)))Directory.Delete(link);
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
            check(Start(["--resume="+one]).Seen!.Config==b.Home && store.Bound(Guid.Parse(one))=="b","A session whose account was removed continues on another");
            store.Bind(Guid.Parse(one),"a");
            store.Save(state with {Accounts=[]});
            check(Start(["--resume="+one]) is {Code:1,Seen:null},"A session does not start without any account");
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
            string sign=Directory.CreateDirectory(Path.Combine(root,"sign")).FullName;
            AccountRow Row(string label,string folder,string email,string organization)
            {
                var row=new AccountRow(new(label,folder),0);
                row.Update(new(new(email,"max",organization),[new("week","",36,now.AddDays(1)),new("model","Fable",10,now.AddDays(1))]),now);
                return row;
            }
            var rows=new[]{Row("회사",sign,"one@example.com","o1"),Row("개인",Preferences.DefaultConfig,"two@example.com","o2")};
            var claude=new Claude("claude.exe");
            string own=OrcaLink.IdOf(rows[0].Profile);
            var built=OrcaLink.Build(claude,rows,store).Accounts.Where(x=>!x.Hidden).ToArray();
            check(built.Length==2 && built[0] is {Name:"회사",Limits:[{Name:"주간",Left:64,Common:true},{Name:"Fable 주간",Common:false}]} &&
                built[0].Login==sign && built[0].Home==store.HomeOf(own),"An account registered only in RelayDeck is offered, signed in from its own folder");
            check(built[1].Login==null && built[1].Home==Preferences.DefaultConfig,"The default account runs from the default folder");
            store.Save(OrcaLink.Build(claude,rows,store));
            check(OrcaLink.Build(claude,[new AccountRow(rows[0].Profile,0),rows[1]],store).Accounts.Single(x=>x.Id==own) is {Hidden:false,Limits.Count:2},"An account stays offered while it has not been checked");
            check(OrcaLink.Build(claude,[rows[1]],store).Accounts.Single(x=>x.Id==own).Hidden,"An account removed from RelayDeck is kept only for its sessions");

            // One set of skills, settings and conversations
            string shared=Directory.CreateDirectory(Path.Combine(root,"shared")).FullName,home=store.HomeOf("x"),config=Path.Combine(root,"shared.json");
            Directory.CreateDirectory(Path.Combine(shared,"skills","one"));
            File.WriteAllText(Path.Combine(shared,"settings.json"),"{\"a\":1}");
            File.WriteAllText(config,"""{"hasCompletedOnboarding":true,"oauthAccount":{"x":1},"mcpServers":{"m":{"command":"c"}},"projects":{"C:/ok":{"hasTrustDialogAccepted":true,"history":[1]},"C:/no":{}}}""");
            Directory.CreateDirectory(Path.Combine(home,"projects"));
            OrcaHome.Prepare(home,shared,config);
            Directory.CreateDirectory(Path.Combine(home,"projects","p"));
            check(Directory.Exists(Path.Combine(home,"skills","one")) && Directory.Exists(Path.Combine(shared,"projects","p")),"Skills and conversations are shared between accounts");
            using(var made=JsonDocument.Parse(File.ReadAllText(Path.Combine(home,".claude.json"))))
            {
                var j=made.RootElement;
                check(j.GetProperty("hasCompletedOnboarding").GetBoolean() && j.GetProperty("mcpServers").TryGetProperty("m",out _) && !j.TryGetProperty("oauthAccount",out _),
                    "The first-run state and MCP servers carry over without account details");
                check(j.GetProperty("projects").EnumerateObject().Single() is {Name:"C:/ok"} project && project.Value.EnumerateObject().Count()==1,"Only folders already trusted stay trusted");
            }
            string copy=Path.Combine(home,"settings.json");
            File.WriteAllText(copy,"{\"a\":2}");
            OrcaHome.Prepare(home,shared,config);
            check(File.ReadAllText(copy)=="{\"a\":2}","A setting changed in a session is kept");
            File.WriteAllText(Path.Combine(shared,"settings.json"),"{\"a\":3}");
            OrcaHome.Prepare(home,shared,config);
            check(File.ReadAllText(copy)=="{\"a\":3}","A shared setting reaches every account when it changes");
            Unlink(home);
            Directory.Delete(home,true);
            check(Directory.Exists(Path.Combine(shared,"skills","one")),"Deleting an account folder leaves the shared folders alone");

            // Login kept apart, hooks and restart
            link.WriteHooks();
            File.WriteAllText(Path.Combine(sign,".credentials.json"),"");
            var x=new OrcaAccount("x","x",home,[],now,sign);
            store.Save(new(1,Environment.ProcessPath!,null,[x,b],Environment.ProcessPath));
            store.Choice="x";
            var apart=Start(["--session-id",one=Guid.NewGuid().ToString()]).Seen!;
            check(apart.Config==home && apart.Login==sign && apart.Plugins!.Split(';').Contains(store.HooksFolder),"A session signs in from RelayDeck's folder and reports limits");
            Environment.SetEnvironmentVariable("CLAUDE_SECURESTORAGE_CONFIG_DIR",sign);
            check(!claude.Options(new("y",root),root,true).Environment.ContainsKey("CLAUDE_SECURESTORAGE_CONFIG_DIR"),"A limit check never reads the login of the session that asked for it");
            Environment.SetEnvironmentVariable("CLAUDE_SECURESTORAGE_CONFIG_DIR",null);
            var held=new ProcessStartInfo(launcher) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};
            foreach(var arg in new[]{"--resume",one,"--hold"})held.ArgumentList.Add(arg);
            held.Environment[Probe]=seen;
            File.Delete(seen);
            using(var process=Process.Start(held)!)
            {
                process.StandardInput.Close();
                for(int i=0;i<100 && !File.Exists(seen);i++)Thread.Sleep(50);
                new OrcaSwitch(store,new(),(_,_)=>throw new InvalidOperationException()).Move(Guid.Parse(one),process.Id,b,"",link,CancellationToken.None).GetAwaiter().GetResult();
                check(process.WaitForExit(5000) && process.ExitCode==0 && store.Bound(Guid.Parse(one))=="b","A moved chat ends its old process and is remembered on the new account");
            }

            // Deciding
            Profile p1=new("하나",sign),p2=new("둘",Directory.CreateDirectory(Path.Combine(root,"two")).FullName),p3=new("셋",Directory.CreateDirectory(Path.Combine(root,"three")).FullName);
            var options=new Preferences {Profiles=[p1,p2,p3]};
            store.Save(new(1,"c",null,options.Profiles.Select(p=>new OrcaAccount(OrcaLink.IdOf(p),p.Label,p.Directory,[],now)).ToList()));
            var id=Guid.NewGuid();
            store.Bind(id,OrcaLink.IdOf(p1));
            var lines=Path.Combine(Directory.CreateDirectory(Path.Combine(shared,"projects","p")).FullName,id+".jsonl");
            void Record(object value)=>File.AppendAllText(lines,JsonSerializer.Serialize(value)+"\n");
            Record(new {type="assistant",sessionId=id,uuid=Guid.NewGuid(),error="rate_limit",isApiErrorMessage=true});
            var used=new Dictionary<Profile,double>{[p1]=100,[p2]=60,[p3]=20};
            Action checking=()=>{};
            string? Decide()=>new OrcaSwitch(store,options,(p,_)=>{
                checking();
                return Task.FromResult(new Readout(new(p.Label+"@example.com","max",p.Label),[new("week","",used[p],now.AddDays(2))]));
            }) {Shared=shared}.Target(id,"",CancellationToken.None).GetAwaiter().GetResult()?.Name;
            check(Decide()=="셋","A session at its limit moves to the account with the most room");
            used[p1]=95;
            check(Decide()==null,"A temporary throttle does not move a session");
            used[p1]=100;used[p2]=used[p3]=100;
            check(Decide()==null,"A session stays when no account has room");
            used[p3]=20;
            File.WriteAllText(store.ChoiceFile,"{\"next\":\"auto\",\"autoSwitch\":false}");
            check(Decide()==null,"Automatic switching can be turned off");
            store.Choice="auto";
            check(!store.AutoSwitch,"Choosing an account does not turn switching back on");
            File.Delete(store.ChoiceFile);
            checking=()=>{Record(new {type="user",sessionId=id});checking=()=>{};};
            check(Decide()==null,"A new message during the check cancels the move");
        }
        finally
        {
            if(Directory.Exists(root))
            {
                if(Directory.Exists(Path.Combine(root,"orca","homes")))foreach(var folder in Directory.GetDirectories(Path.Combine(root,"orca","homes")))Unlink(folder);
                Directory.Delete(root,true);
            }
        }
    }

    // Stands in for RelayDeck.exe in the live check: the account the session is on has run out, the others have room.
    public static int LiveLimit(string[] args)
    {
        if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ORCA_USER_DATA_PATH")))return 1;
        var own=new OrcaStore(args[1]).Bound(Guid.Parse(args[2]));
        var shared=Path.Combine(args[1],"limit");
        OrcaStore.Write(Path.Combine(shared,"projects","p",args[2]+".jsonl"),
            JsonSerializer.Serialize(new {type="assistant",sessionId=args[2],uuid=Guid.NewGuid(),error="rate_limit",isApiErrorMessage=true})+"\n");
        OrcaSwitch.Run(args,(p,_)=>Task.FromResult(new Readout(new(p.Label+"@example.com","max",p.Label),
            [new("week","",OrcaLink.IdOf(p)==own ? 100 : 50,DateTimeOffset.Now.AddDays(1))])),shared,
            Environment.GetEnvironmentVariable("RELAYDECK_ORCA_CLI")).GetAwaiter().GetResult();
        return 0;
    }

    // orca-live connect|disconnect <data folder> <name=folder>... against the Orca that ORCA_USER_DATA_PATH names.
    public static int Live(string[] args)
    {
        if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ORCA_USER_DATA_PATH")))throw new Exception("Set ORCA_USER_DATA_PATH to a test folder");
        var link=new OrcaLink(args[2]) {Cli=Environment.GetEnvironmentVariable("RELAYDECK_ORCA_CLI")!};
        var profiles=args.Skip(3).Select(v=>v.Split('=',2)).Select(v=>new Profile(v[0],v[1])).ToList();
        if(args[1]=="connect")
        {
            new Preferences {Profiles=profiles}.Save(args[2]);
            var rows=profiles.Select(p=>{
                var row=new AccountRow(p,0);
                row.Update(new(new(p.Label+"@example.com","max",p.Label),[new("week","",40,DateTimeOffset.Now.AddDays(1))]),DateTimeOffset.Now);
                return row;
            }).ToArray();
            link.Connect(Claude.Resolve("")!,rows,CancellationToken.None).GetAwaiter().GetResult();
        }
        else link.Disconnect(CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine(args[1]+" ok");
        return 0;
    }
}
