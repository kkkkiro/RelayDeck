using System.Text.Json;
using System.Text.Json.Nodes;
using RelayDeck;

internal static class OperationsChecks
{
    public static void Run(Action<bool,string> check)
    {
        string root=Directory.CreateDirectory(Path.GetFullPath("artifacts/Checks/operations-"+Guid.NewGuid().ToString("N")[..8])).FullName;
        string settings=Path.Combine(root,"dashboard.json");
        File.WriteAllText(settings,"""{"KeepInTray":true,"LimitNotifications":true,"BackupDays":30,"BackupMiB":512}""");
        Preferences.Load(root).Save(root);
        var saved=JsonNode.Parse(File.ReadAllBytes(settings))!;
        check(saved["KeepInTray"]?.GetValue<bool>()==true && saved["LimitNotifications"]?.GetValue<bool>()==true &&
            saved["BackupDays"]?.GetValue<int>()==30 && saved["BackupMiB"]?.GetValue<int>()==512,
            "tray, notifications and backup preferences persist together");
        File.WriteAllText(settings,"""{"BackupDays":-1,"BackupMiB":1}""");
        Preferences.Load(root).Save(root);
        saved=JsonNode.Parse(File.ReadAllBytes(settings))!;
        check(saved["KeepInTray"]?.GetValue<bool>()==false && saved["LimitNotifications"]?.GetValue<bool>()==false &&
            saved["BackupDays"]?.GetValue<int>()==0 && saved["BackupMiB"]?.GetValue<int>()==0,
            "legacy preferences and malformed limits never opt in to background operation or pruning");
        CheckLockedSettings(check,root,settings);
        check(DashboardTray.HideOnClose(true,true,false,false) && !DashboardTray.HideOnClose(false,true,false,false) &&
            !DashboardTray.HideOnClose(true,false,false,false) && !DashboardTray.HideOnClose(true,true,true,false) &&
            !DashboardTray.HideOnClose(true,true,false,true),"tray close is opt-in and never intercepts quit, unavailable tray or update");
        DiagnosticsLog.Record(root,"desktop","conflict");
        DiagnosticsLog.Record(root,"account@example.com","secret");
        DiagnosticsLog.Record(root,"desktop","account@example.com");
        var log=DiagnosticsLog.Read(root);
        check(log.Contains("conflict") && !log.Contains("secret") && !log.Contains("@") && !log.Contains(root),
            "diagnostics accept only event codes with no account, paths or free text");
        string path=Path.Combine(root,"diagnostics.log");
        File.AppendAllText(path,"2026-10-12T12:10:00Z desktop secret@example.com\n");
        check(!DiagnosticsLog.Read(root).Contains('@'),"diagnostics viewer never echoes unknown entries");
        File.WriteAllText(path,new string('x',128*1024));
        DiagnosticsLog.Record(root,"settings","failed");
        check(File.Exists(path+".previous") && DiagnosticsLog.Read(root).Contains("settings failed") &&
            new FileInfo(path).Length<128,"rotate the diagnostic log at 128 KiB and preserve the new event");
        Backups(check,root);
    }

    static void CheckLockedSettings(Action<bool,string> check,string root,string settings)
    {
        var prefs=Preferences.Load(root);
        prefs.BackupDays=90;
        using(var reader=File.Open(settings,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var release=new Thread(()=>{Thread.Sleep(40);reader.Dispose();});
            release.Start();
            try {prefs.Save(root);}
            finally {release.Join();}
        }
        check(Preferences.Load(root).BackupDays==90,"save preferences after a short Windows reader lock");
        var before=File.ReadAllBytes(settings);
        bool refused=false;
        using(var reader=File.Open(settings,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            prefs.BackupDays=7;
            try {prefs.Save(root);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){refused=true;}
        }
        check(refused && File.ReadAllBytes(settings).SequenceEqual(before) &&
            !Directory.EnumerateFiles(root,"dashboard.json.*.tmp").Any(),
            "a persistent lock reports failure, preserves saved preferences and leaves no temporary file");
    }

    static void Backups(Action<bool,string> check,string root)
    {
        var profiles=new[]{"A","B"}.Select(n=>new Profile(n,Directory.CreateDirectory(Path.Combine(root,n)).FullName)).ToList();
        var targets=DesktopChecks.Setup(root,profiles);
        var account=targets[0];
        var other=targets[1];
        var repo=new DesktopBackups(root);
        string id="local_"+Guid.NewGuid(),name=id+".json";
        var cli=Guid.NewGuid();
        string Card(string mode,string title,string grant)=>JsonSerializer.Serialize(new{recordKind="ccd",sessionId=id,cliSessionId=cli,
            cwd=root,createdAt=11,completedTurns=mode=="auto"?2:7,permissionMode=mode,autoChosenInApp=mode=="auto",
            title,model="test",sessionPermissionUpdates=new[]{grant}});
        string Store(int age,string content)
        {
            var batch=DateTime.UtcNow.AddDays(-age).ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8];
            string path=Path.Combine(root,"DesktopBackups",batch,account.Account.ToString("N"),name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,content);
            return path;
        }
        string old=Store(60,Card("auto","old","old-only"));
        string middle=Store(12,Card("default","middle","old-only"));
        string latest=Store(2,Card("auto","latest","old-only"));
        string manual=Path.Combine(root,"DesktopBackups","restore-manual",account.Account.ToString("N"),name);
        Directory.CreateDirectory(Path.GetDirectoryName(manual)!);
        File.Copy(old,manual);
        var entries=repo.List();
        check(entries.Count==3 && DesktopBackups.Expired(entries,0,0,DateTime.UtcNow).Count==0 &&
            DesktopBackups.Expired(entries,30,0,DateTime.UtcNow).Single().File==old,
            "opt-in retention uses batch date and excludes manual archives");
        check(DesktopBackups.Expired(entries,0,1,DateTime.UtcNow).Count==2,
            "size pruning keeps each session's latest backup even below its size");
        var current=Card("default","current","local-only");
        string live=Path.Combine(account.Cards,name);
        File.WriteAllText(live,current);
        var pick=entries.Single(b=>b.File==latest);
        bool Refused(Action action)
        {
            try {action();return false;}
            catch(Exception e) when(e is IOException or InvalidDataException or InvalidOperationException){return true;}
        }
        using(var locked=File.Open(Path.Combine(account.Data,"lockfile"),FileMode.Create,FileAccess.ReadWrite,FileShare.None))
            check(Refused(()=>repo.Restore(account,pick)) && File.ReadAllText(live)==current,"never restore an open profile");
        check(Refused(()=>repo.Restore(other,pick)) && !File.Exists(Path.Combine(other.Cards,name)),
            "never restore a backup into another account");
        var deletion=Path.Combine(account.Cards,"deleted_"+id[6..]);
        File.WriteAllText(deletion,"deleted");
        check(Refused(()=>repo.Restore(account,pick)),"never restore a session marked deleted");
        File.Delete(deletion);
        var undo=repo.Restore(account,pick);
        var restored=JsonNode.Parse(File.ReadAllBytes(live))!;
        check(restored["title"]!.GetValue<string>()=="latest" && restored["permissionMode"]!.GetValue<string>()=="auto" &&
            restored["completedTurns"]!.GetValue<int>()==7 && restored["sessionPermissionUpdates"]![0]!.GetValue<string>()=="local-only",
            "restore selected sidebar metadata without rolling back turns or reviving old tool grants");
        repo.Undo(undo);
        check(File.ReadAllText(live)==current,"undo restores the exact previous record");
        undo=repo.Restore(account,pick);
        File.WriteAllText(live,current);
        check(Refused(()=>repo.Undo(undo)) && File.ReadAllText(live)==current,"never undo over a subsequent Desktop edit");
        check(repo.Prune(30,0)==1 && !File.Exists(old) && File.Exists(middle) && File.Exists(latest) && File.Exists(manual),
            "retention removes only recognized expired backups");
        var corrupt=Store(-1,"{");
        check(repo.Prune(7,0)==0 && File.Exists(middle),"a damaged newest backup cannot displace a usable one");
        File.Delete(corrupt);
        check(repo.Prune(7,0,preserve:middle)==0 && File.Exists(middle),"retention protects the active undo file");
        File.Delete(live);
        check(Refused(()=>repo.Restore(account,pick)) && !File.Exists(live),"missing card without creator evidence stays missing");
        File.WriteAllText(Path.Combine(root,"DesktopSessionOrigins.json"),JsonSerializer.Serialize(new Dictionary<string,object>
            {[name]=new {account.Account,account.Org}}));
        check(Refused(()=>repo.Restore(account,pick)) && !File.Exists(live),"missing card requires a local transcript");
        var project=Directory.CreateDirectory(Path.Combine(account.Config,"projects","test"));
        var history=Path.Combine(project.FullName,cli+".jsonl");
        File.WriteAllText(history,"existing transcript");
        undo=repo.Restore(account,pick);
        check(!File.ReadAllText(live).Contains("old-only") && File.ReadAllText(history)=="existing transcript",
            "recreate only the original account's missing card with empty grants");
        repo.Undo(undo);
        check(!File.Exists(live) && File.ReadAllText(history)=="existing transcript","undo missing-card restore archives only the recovered card");

        var source=JsonNode.Parse(Card("default","source","local"))!;
        source["titleSetAtMs"]=500;
        File.WriteAllText(live,source.ToJsonString());
        var sync=new DesktopSessions(root);
        var copied=Path.Combine(other.Cards,name);
        check(sync.Sync(targets,includeTranscripts:false).Written==1,"produce a tracked copy for backup testing");
        var export=Directory.CreateDirectory(Path.Combine(root,"DesktopBackups","20250101-000000-aaaaaaaa",other.Account.ToString("N")));
        var archive=JsonNode.Parse(Card("auto","old","unused"))!;
        archive["titleSetAtMs"]=200;
        File.WriteAllText(Path.Combine(export.FullName,name),archive.ToJsonString());
        var choice=repo.List().Single(e=>e.Account==other.Account);
        undo=repo.Restore(other,choice);
        check(sync.Sync(targets,includeTranscripts:false).Written==0 && File.ReadAllText(copied).Contains("auto") &&
            JsonNode.Parse(File.ReadAllText(copied))!["title"]!.GetValue<string>()=="old",
            "an explicit restore of mode and older title is protected from the next sync");
        repo.Undo(undo);
        var modified=JsonNode.Parse(File.ReadAllText(live))!;
        modified["permissionMode"]="auto";
        modified["autoChosenInApp"]=true;
        File.WriteAllText(live,modified.ToJsonString());
        check(sync.Sync(targets,includeTranscripts:false).Written==1 && File.ReadAllText(copied).Contains("\"auto\""),
            "undo restores the prior mode tracking for an unused copy");
    }
}
