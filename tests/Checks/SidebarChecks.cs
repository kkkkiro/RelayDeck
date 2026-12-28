using System.Text.Json;
using System.Text.Json.Nodes;
using RelayDeck;

// Archived and pinned sessions, project order and sections shared between merged Desktop accounts.
internal static class SidebarChecks
{
    static List<DesktopProfile> Accounts(string root)=>DesktopChecks.Setup(root,new[]{"A","B","C"}.Select(n=>
        new Profile(n,Directory.CreateDirectory(Path.Combine(root,n)).FullName)).ToList());
    static FileStream Lock(DesktopProfile p)=>File.Open(Path.Combine(p.Data,"lockfile"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    static JsonObject Json(string path)=>JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
    static bool Set(JsonObject row,string field)=>row[field]?.GetValue<bool>()==true;
    static string CardPath(DesktopProfile p,string id)=>Path.Combine(p.Cards,id+".json");
    static bool Archived(DesktopProfile p,string id)
    {
        bool card=Set(Json(CardPath(p,id)),"isArchived");
        bool listed=Json(Path.Combine(p.Cards,"archived-sessions.idx"))["archived"]!.AsArray().Any(v=>v!.GetValue<string>()==id);
        if(card!=listed)throw new Exception("The archived list differs from the card");
        return card;
    }
    static bool Pinned(DesktopProfile p,string id)=>Set(Json(CardPath(p,id)),"isStarred");
    // The way Desktop saves it: the card and the list of cards to skip at startup.
    static void Archive(DesktopProfile p,string id,long? at,long focused=0)
    {
        var row=Json(CardPath(p,id));
        row["isArchived"]=at!=null;
        row.Remove("archiveSetAtMs");
        if(at!=null)row["archiveSetAtMs"]=at;
        else {row["lastFocusedAt"]=focused;row["autoArchiveExempt"]=true;}
        File.WriteAllText(CardPath(p,id),row.ToJsonString());
        var path=Path.Combine(p.Cards,"archived-sessions.idx");
        var list=Json(path);
        var ids=list["archived"]!.AsArray().Select(v=>v!.GetValue<string>()).Where(v=>v!=id).ToList();
        if(at!=null)ids.Add(id);
        list["archived"]=new JsonArray(ids.Select(v=>(JsonNode)v).ToArray());
        File.WriteAllText(path,list.ToJsonString());
    }
    static void Change(DesktopProfile p,string id,Action<JsonObject> edit)
    {
        var row=Json(CardPath(p,id));
        edit(row);
        File.WriteAllText(CardPath(p,id),row.ToJsonString());
    }
    static string Add(string root,params DesktopProfile[] targets)
    {
        string id="local_"+Guid.NewGuid();
        var card=JsonSerializer.Serialize(new{recordKind="ccd",sessionId=id,cliSessionId=Guid.NewGuid(),cwd=root,createdAt=10,
            title="세션",lastActivityAt=100,completedTurns=3,isArchived=false,permissionMode="acceptEdits",sessionPermissionUpdates=new[]{"local"}});
        foreach(var p in targets)File.WriteAllText(CardPath(p,id),card);
        return id;
    }

    public static void Run(Action<bool,string> check,string root)
    {
        Flags(check,Path.Combine(root,"flags"));
        Members(check,Path.Combine(root,"members"));
        Layout(check,Path.Combine(root,"layout"));
        Retention(check,Path.Combine(root,"retention"));
    }

    static void Flags(Action<bool,string> check,string root)
    {
        var targets=Accounts(root);
        var (a,b,c)=(targets[0],targets[1],targets[2]);
        string index=Path.Combine(root,"DesktopSidebar.json");
        string shared=Add(root,a,b,c),old=Add(root,a,b,c),starred=Add(root,a,b,c);
        Archive(b,old,500);
        Change(a,starred,r=>r["isStarred"]=true);
        Change(c,shared,r=>r["isStarred"]=true);
        var sync=new DesktopSessions(root);
        using(Lock(c))
        {
            check(sync.Sync(targets,false).Pending>0 && !File.Exists(index) && !Archived(a,old),
                "a dry run reports sidebar differences without recording or changing them");
            sync.Sync(targets,includeTranscripts:false);
            check(Archived(a,old) && Archived(b,old) && !Archived(c,old) && Json(CardPath(a,old))["archiveSetAtMs"]!.GetValue<int>()==500,
                "the first merge archives a session everywhere if any account archived it, except in an open window");
            check(!Pinned(a,starred) && Pinned(a,shared) && Pinned(b,shared) && !Archived(a,shared),
                "the first merge takes pins from the account in use");
            check(sync.Sync(targets,includeTranscripts:false).Written==0 && Archived(a,old) && Archived(b,old),
                "the open account's old state is not mistaken for a decision to unarchive");
            Archive(a,shared,600);
            sync.Sync(targets,includeTranscripts:false);
            check(Archived(b,shared) && !Archived(c,shared),"a background poll shares a newly archived session with closed accounts");
        }
        check(new DesktopSessions(root).Sync(targets).Pending==0 && Archived(c,old) && Archived(c,shared) &&
            Json(CardPath(c,old))["sessionPermissionUpdates"]![0]!.GetValue<string>()=="local" &&
            new DesktopSessions(root).Sync(targets,false)==new DesktopSessions.Result(3,3,0,0,0) && sync.Sync(targets).Written==0,
            "closing the window applies everything that was waiting, keeps local permissions and settles");
        Archive(c,old,null,700);
        sync.Sync(targets,includeTranscripts:false);
        var reopened=Json(CardPath(a,old));
        check(targets.All(p=>!Archived(p,old) && Archived(p,shared)) && !reopened.ContainsKey("archiveSetAtMs") &&
            reopened["lastFocusedAt"]!.GetValue<int>()==700 && Set(reopened,"autoArchiveExempt"),
            "unarchiving in one account reopens the session everywhere and keeps it from being archived by inactivity again");
        Change(b,starred,r=>r["isStarred"]=true);
        Change(a,shared,r=>r["isStarred"]=false);
        sync.Sync(targets,includeTranscripts:false);
        check(targets.All(p=>Pinned(p,starred) && !Pinned(p,shared)),"pinning and unpinning follow the account where they changed");

        using(Lock(b))
        {
            Archive(a,old,800);
            sync.Sync(targets,includeTranscripts:false);
            Change(b,old,r=>{r["lastActivityAt"]=900;r["completedTurns"]=4;});
            sync.Sync(targets,includeTranscripts:false);
        }
        sync.Sync(targets);
        check(targets.All(p=>!Archived(p,old) && Json(CardPath(p,old))["completedTurns"]!.GetValue<int>()==4),
            "a conversation continued in a second window after it was archived elsewhere stays visible");

        File.WriteAllText(index,"{");
        Archive(b,starred,1000);
        check(sync.Sync(targets).Errors==0 && targets.All(p=>Archived(p,starred) && !Archived(p,old)),
            "a damaged sidebar record starts over as a first merge without blocking conversations");
        string created=Add(root,b);
        Archive(b,created,1100);
        Change(b,created,r=>r["isStarred"]=true);
        sync.Sync(targets);
        check(targets.All(p=>Archived(p,created) && Pinned(p,created)),"a session copied for the first time arrives archived and pinned");
        Change(b,created,r=>{r["permissionMode"]="plan";r["lastActivityAt"]=1200;});
        sync.Sync(targets);
        check(targets.All(p=>Json(CardPath(p,created))["permissionMode"]!.GetValue<string>()=="plan" && Archived(p,created) && Pinned(p,created)),
            "shared archived and pinned states do not stop an unused copy from following the session mode");
        var card=File.ReadAllText(CardPath(a,created));
        File.WriteAllText(Path.Combine(a.Cards,"archived-sessions.idx"),"""{"v":2,"archived":[]}""");
        Change(b,created,r=>r["isArchived"]=false);
        check(sync.Sync(targets).Errors==1 && File.ReadAllText(CardPath(a,created))==card,
            "an unknown archived list format is reported before the card changes");
    }

    static void Members(Action<bool,string> check,string root)
    {
        var targets=Accounts(root);
        var (a,b,c)=(targets[0],targets[1],targets[2]);
        string first=Add(root,a,b,c),second=Add(root,a,b,c);
        Archive(a,first,500);
        var sync=new DesktopSessions(root);
        sync.Sync([a,b]);
        check(Archived(b,first) && !Archived(c,first),"an account outside the group keeps its own archived sessions");
        Archive(c,second,600);
        sync.Sync(targets);
        check(targets.All(p=>Archived(p,first) && Archived(p,second)),
            "a joining account adds its archived sessions and does not reopen the group's");
        sync.Sync([a,b]);
        Archive(c,first,null,700);
        sync.Sync(targets);
        check(targets.All(p=>Archived(p,first)),"changes made while separate count as a first merge when an account returns");
    }

    static string Settings(DesktopProfile p)=>Path.Combine(p.Data,"claude_desktop_config.json");
    static void Save(DesktopProfile p,string[] order,string section,int age)
    {
        File.WriteAllText(Settings(p),new JsonObject
        {
            ["mcpServers"]=new JsonObject{["private"]=new JsonObject{["env"]=new JsonObject{["TOKEN"]="secret-"+p.Account}}},
            ["preferences"]=new JsonObject
            {
                ["sidebarMode"]="epitaxy",["large"]=1795866820536,
                ["epitaxyPrefs"]=new JsonObject
                {
                    ["code-projects-order."+p.Account]=new JsonArray(order.Select(v=>(JsonNode)v).ToArray()),
                    ["dframe-code-sections"]=new JsonObject
                    {
                        ["other/account"]="untouched",
                        [p.Account+"/"+p.Org]=new JsonObject{["sections"]=new JsonArray(new JsonObject{["id"]="cg-1",["name"]=section})}
                    },
                    ["fastMode"]=false
                }
            }
        }.ToJsonString());
        File.SetLastWriteTimeUtc(Settings(p),DateTime.UtcNow.AddMinutes(-age));
    }
    static JsonObject Saved(DesktopProfile p)=>Json(Settings(p))["preferences"]!["epitaxyPrefs"]!.AsObject();
    static string Order(DesktopProfile p)=>string.Join('|',Saved(p)["code-projects-order."+p.Account]!.AsArray().Select(v=>v!.GetValue<string>()));
    static string Section(DesktopProfile p)=>Saved(p)["dframe-code-sections"]![p.Account+"/"+p.Org]!["sections"]![0]!["name"]!.GetValue<string>();

    static void Layout(Action<bool,string> check,string root)
    {
        var targets=Accounts(root);
        var (a,b,c)=(targets[0],targets[1],targets[2]);
        Add(root,a,b,c);
        const string korean=@"C:\작업\예시 프로젝트";
        Save(a,["one","two"],"A",30);
        Save(b,[korean,"one"],"작업 중",10);
        Save(c,["two"],"C",20);
        var sync=new DesktopSessions(root);
        using(Lock(c))
        {
            // The open account is the one in use even though another file was saved later.
            sync.Sync(targets,false);
            check(sync.Issues.Count(i=>i.Name=="" && i.Pending)==2 && Order(a)=="one|two" && !File.Exists(Path.Combine(root,"DesktopSidebar.json")),
                "a dry run lists the accounts whose sidebar layout would change");
        }
        check(sync.Sync(targets,false)==new DesktopSessions.Result(1,1,0,0,0) && sync.Issues.All(i=>i.Pending),
            "a layout difference never counts as an unfinished conversation sync");
        sync.Sync(targets);
        check(targets.All(p=>Order(p)==korean+"|one" && Section(p)=="작업 중"),
            "project order and sections follow the most recently used account");
        var changed=Json(Settings(a));
        check(changed["mcpServers"]!["private"]!["env"]!["TOKEN"]!.GetValue<string>()=="secret-"+a.Account &&
            changed["preferences"]!["large"]!.GetValue<long>()==1795866820536 && Saved(a)["fastMode"]!.GetValue<bool>()==false &&
            Saved(a)["dframe-code-sections"]!["other/account"]!.GetValue<string>()=="untouched" &&
            !Saved(a).Any(p=>p.Key.EndsWith(b.Account.ToString())) && File.ReadAllText(Settings(a)).Contains("예시 프로젝트"),
            "keep every other Desktop setting and use the target account's own keys");
        var backups=Directory.GetFiles(Path.Combine(root,"DesktopBackups"),"sidebar-layout.json",SearchOption.AllDirectories);
        check(backups.Length==2 && backups.All(f=>!File.ReadAllText(f).Contains("secret")) &&
            backups.Any(f=>File.ReadAllText(f).Contains("two")),"back up only the replaced layout, never the account's other settings");
        check(sync.Sync(targets).Written==0 && new DesktopSessions(root).Sync(targets).Written==0 && sync.Issues.Count==0,"layout sync settles");

        using(Lock(a))
        {
            Save(c,["three"],"C2",0);
            sync.Sync(targets,includeTranscripts:false);
            check(Order(b)=="three" && Section(b)=="C2" && Order(a)==korean+"|one" &&
                sync.Issues.Single() is {Pending:true,Name:""} waiting && waiting.Target==a,"an open account waits for the new layout");
            sync.Sync(targets,includeTranscripts:false);
            check(Order(b)=="three","an open account's old layout does not undo a later change");
        }
        sync.Sync(targets);
        check(Order(a)=="three" && Section(a)=="C2","the closed account catches up");

        File.WriteAllText(Settings(b),"""{"preferences":{}}""");
        sync.Sync(targets);
        check(targets.All(p=>Order(p)=="three" && Section(p)=="C2"),"an account without its own layout receives the shared one and never clears it");
        Save(a,["four"],"A2",0);
        File.WriteAllText(Settings(c)+".journal","{}");
        var before=File.ReadAllText(Settings(c));
        var result=sync.Sync(targets);
        check(result.Errors==0 && result.Pending==0 && result.Shared==1 && File.ReadAllText(Settings(c))==before && Order(b)=="four" &&
            sync.Issues.Single() is {Pending:false} problem && problem.Target==c,
            "unsaved Desktop settings are left alone and reported without stopping an account switch");
        File.Delete(Settings(c)+".journal");
        sync.Sync(targets);
        check(Order(c)=="four" && Section(c)=="A2","the skipped account catches up without replacing the newer layout");
    }

    static void Retention(Action<bool,string> check,string root)
    {
        var account=Accounts(root)[0];
        string Store(int age,string name,string text)
        {
            string path=Path.Combine(root,"DesktopBackups",DateTime.UtcNow.AddDays(-age).ToString("yyyyMMdd-HHmmss")+"-"+
                Guid.NewGuid().ToString("N")[..8],account.Account.ToString("N"),name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,text);
            return path;
        }
        var repo=new DesktopBackups(root);
        string[] names=["archived-sessions.idx","sidebar-layout.json"];
        var expired=names.Select(n=>Store(60,n,"{}")).ToArray();
        var kept=names.Select(n=>Store(40,n,"{}")).Append(Store(60,"notes.json","{}")).ToArray();
        check(repo.List().Count==0 && repo.Prune(30,0)==2 && !expired.Any(File.Exists) && kept.All(File.Exists),
            "archived lists and layouts follow the backup retention, keeping the newest of each and unrelated files");
    }
}
