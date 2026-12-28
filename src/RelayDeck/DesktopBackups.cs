using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RelayDeck;

// Only the timestamped account/card layout written by DesktopSessions is managed.
// In particular, manual exports, deletion markers and JSONL transcripts are never pruned.
internal sealed class DesktopBackups(string root)
{
    internal sealed record Entry(string File,Guid Account,string Name,DateTime When,long Bytes,DateTime Stamp);
    internal sealed record Receipt(DesktopProfile Target,string Name,string? Previous,byte[]? PreviousHash,byte[] AppliedHash,
        Action RestoreTracking);
    internal sealed record Preview(string Title,string Mode,string Model);
    string DirectoryName=>Path.Combine(root,"DesktopBackups");
    static bool ValidName(string name)=>name.StartsWith("local_",StringComparison.Ordinal) &&
        name.EndsWith(".json",StringComparison.Ordinal) && Guid.TryParseExact(name[6..^5],"D",out var id) && id!=Guid.Empty;
    static bool Batch(string name,out DateTime when)
    {
        when=default;
        return name.Length==24 && name[15]=='-' && name[16..].All(Uri.IsHexDigit) &&
            DateTime.TryParseExact(name[..15],"yyyyMMdd-HHmmss",CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out when);
    }

    // Saved next to the cards whenever the archived list or the sidebar layout changes. These follow the same
    // retention as the cards, but are not offered for restore.
    static readonly string[] Extras=["archived-sessions.idx",DesktopSessions.LayoutBackup];

    public List<Entry> List(CancellationToken ct=default)=>Entries(ValidName,ct);
    List<Entry> Entries(Func<string,bool> include,CancellationToken ct)
    {
        var result=new List<Entry>();
        if(!DesktopProfile.Plain(root) || !DesktopProfile.Plain(DirectoryName))return result;
        foreach(var batch in new DirectoryInfo(DirectoryName).EnumerateDirectories())
        {
            ct.ThrowIfCancellationRequested();
            if(!Batch(batch.Name,out var when) || batch.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
            foreach(var dir in batch.EnumerateDirectories())
            {
                if(!Guid.TryParseExact(dir.Name,"N",out var account) || account==Guid.Empty ||
                    dir.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                foreach(var f in dir.EnumerateFiles())
                {
                    if(!include(f.Name) || f.Attributes.HasFlag(FileAttributes.ReparsePoint) || f.Length is <=0 or >16777216)continue;
                    result.Add(new(f.FullName,account,f.Name,when,f.Length,f.LastWriteTimeUtc));
                }
            }
        }
        return result.OrderByDescending(b=>b.When).ThenByDescending(b=>b.Stamp).ToList();
    }

    internal static List<Entry> Expired(IEnumerable<Entry> entries,int days,long maxBytes,DateTime now)
    {
        if(days<=0 && maxBytes<=0)return [];
        var newest=new HashSet<(Guid,string)>();
        var copies=new List<Entry>();
        long total=0;
        foreach(var e in entries.OrderByDescending(x=>x.When).ThenByDescending(x=>x.Stamp))
        {
            total+=e.Bytes;
            if(!newest.Add((e.Account,e.Name)))copies.Add(e);
        }
        var expired=new List<Entry>();
        for(int i=copies.Count-1;i>=0;i--)
        {
            var e=copies[i];
            if((days>0 && e.When<now.AddDays(-days)) || (maxBytes>0 && total>maxBytes))
            {
                expired.Add(e);
                total-=e.Bytes;
            }
        }
        return expired;
    }

    void Verify(Entry entry)
    {
        string account=Path.GetDirectoryName(entry.File)!;
        string batch=Path.GetDirectoryName(account)!;
        if(!ValidName(entry.Name) && !Extras.Contains(entry.Name) || !Batch(Path.GetFileName(batch),out var when) || when!=entry.When ||
            !Preferences.Same(entry.File,Path.Combine(DirectoryName,Path.GetFileName(batch),entry.Account.ToString("N"),entry.Name)) ||
            !DesktopProfile.Plain(root) || !DesktopProfile.Plain(DirectoryName) ||
            !DesktopProfile.Plain(batch) || !DesktopProfile.Plain(account) ||
            new FileInfo(entry.File) is not {Exists:true} f || f.Length!=entry.Bytes || f.LastWriteTimeUtc!=entry.Stamp ||
            !DesktopTranscripts.SingleLink(entry.File))throw new InvalidDataException();
    }

    public int Prune(int days,int mib,CancellationToken ct=default,string? preserve=null)
    {
        if(!Preferences.DayOptions.Contains(days) || !Preferences.SizeOptions.Contains(mib) || (days==0 && mib==0))return 0;
        int count=0;
        var entries=Entries(name=>ValidName(name) || Extras.Contains(name),ct);
        void Check(Entry entry)
        {
            Verify(entry);
            if(ValidName(entry.Name))Mode(Parse(Read(entry.File),entry.Name));
            else if(JsonNode.Parse(Read(entry.File)) is not JsonObject)throw new InvalidDataException();
        }
        var newest=entries.DistinctBy(e=>(e.Account,e.Name)).ToDictionary(e=>(e.Account,e.Name));
        var checkedNewest=new HashSet<Entry>();
        foreach(var entry in Expired(entries,days,mib*1024L*1024,DateTime.UtcNow))
        {
            ct.ThrowIfCancellationRequested();
            if(entry.File==preserve)continue;
            // A damaged newest file must never be the only remaining restore point.
            var keep=newest[(entry.Account,entry.Name)];
            try
            {
                if(!checkedNewest.Contains(keep)){Check(keep);checkedNewest.Add(keep);}
                Verify(keep);
                Verify(entry);
                if(ValidName(entry.Name))Parse(Read(entry.File),entry.Name);
            }
            catch(Exception e) when(DesktopProfile.FileError(e) || e is InvalidDataException or InvalidOperationException or FormatException)
            {DiagnosticsLog.Record(root,"backup","blocked");continue;}
            File.Delete(entry.File);
            count++;
            // Non-recursive only. A concurrent write or any unrecognized file keeps its directory.
            var account=Path.GetDirectoryName(entry.File)!;
            try { Directory.Delete(account);Directory.Delete(Path.GetDirectoryName(account)!); }
            catch(IOException) { }
        }
        if(count>0)DiagnosticsLog.Record(root,"backup","pruned");
        return count;
    }

    static byte[] Read(string file)
    {
        if(new FileInfo(file) is not {Exists:true,Length:>0 and <=16777216} ||
            !DesktopTranscripts.SingleLink(file))throw new InvalidDataException();
        return File.ReadAllBytes(file);
    }
    static JsonObject Parse(byte[] bytes,string name)
    {
        var row=JsonNode.Parse(bytes)?.AsObject() ?? throw new InvalidDataException();
        if(row["sessionId"]?.GetValue<string>()+".json"!=name ||
            row["recordKind"]?.GetValue<string>() is not (null or "" or "ccd") ||
            !Guid.TryParse(row["cliSessionId"]?.GetValue<string>(),out var id) || id==Guid.Empty)
            throw new InvalidDataException();
        return row;
    }
    static string Mode(JsonObject row)=>row["permissionMode"]?.GetValue<string>() switch
        {"auto"=>"auto","plan"=>"plan","default"=>"default",_=>throw new InvalidDataException()};
    public Preview Describe(Entry entry)
    {
        Verify(entry);
        var row=Parse(Read(entry.File),entry.Name);
        return new(row["title"]?.GetValue<string>()??"제목 없음",
            Mode(row) switch {"auto"=>"자동","plan"=>"계획",_=>"수동"},row["model"]?.GetValue<string>()??"");
    }

    static void Available(DesktopProfile profile,string name)
    {
        if(!ValidName(name) || profile.Open || !profile.Ordinary() || !profile.Matches() ||
            File.Exists(Path.Combine(profile.Cards,"deleted_"+name[6..^5])) ||
            File.Exists(Path.Combine(profile.Cards,".relaydeck-merged-"+name[6..^5]+".saved")))
            throw new InvalidOperationException();
    }

    // Recover a missing sidebar card only for its recorded creator and an existing local transcript.
    JsonObject Missing(DesktopProfile profile,string name,JsonObject saved)
    {
        var owners=JsonNode.Parse(Read(Path.Combine(root,"DesktopSessionOrigins.json")))!;
        var owner=owners[name];
        var cwd=saved["cwd"]?.GetValue<string>();
        if(owner?["Account"]?.GetValue<Guid>()!=profile.Account || owner["Org"]?.GetValue<Guid>()!=profile.Org ||
            string.IsNullOrWhiteSpace(cwd) || !Path.IsPathFullyQualified(cwd) ||
            new DesktopTranscripts([profile],default).Resolve(saved["cliSessionId"]!.GetValue<Guid>(),cwd)==null)
            throw new InvalidDataException();
        var row=new JsonObject();
        foreach(string field in new[]{"recordKind","sessionId","cliSessionId","createdAt","cwd","originCwd",
            "worktreePath","worktreeName","branch","sourceBranch","titleSetAtMs","lastActivityAt","completedTurns","lastAssistantUuid",
            "lastAssistantCliSessionId","latestUserFrameAt","lastTurnEdgeAt","lastFocusedAt"})
            if(saved[field] is JsonValue value)row[field]=value.DeepClone();
        row["remoteMcpServersConfig"]=new JsonArray();
        row["sessionPermissionUpdates"]=new JsonArray();
        row["alwaysAllowedReasons"]=new JsonArray();
        row["spawnSeed"]=new JsonObject();
        return row;
    }

    string NewBackup(DesktopProfile target,string name)
    {
        if(!DesktopProfile.Plain(DirectoryName))throw new IOException();
        var batch=DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..8];
        string group=Path.Combine(DirectoryName,batch);
        if(Directory.Exists(group))throw new IOException();
        string dir=Directory.CreateDirectory(Path.Combine(group,target.Account.ToString("N"))).FullName;
        return Path.Combine(dir,name);
    }

    // Exchange only the exact record we inspected. A restore never carries grants or rolls back messages.
    Receipt Replace(DesktopProfile target,string name,byte[]? before,byte[] after,bool protect=true)
    {
        string file=Path.Combine(target.Cards,name);
        var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var writer=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))writer.Write(after);
            string? previous=before==null ? null : NewBackup(target,name);
            Available(target,name);
            if(before!=null && !Read(file).AsSpan().SequenceEqual(before))throw new IOException();
            Action revert=protect ? new DesktopSessions(root).ProtectMode(target,name) : static ()=>{};
            try
            {
                Available(target,name);
                if(before==null)File.Move(temp,file);
                else File.Replace(temp,file,previous);
            }
            catch {revert();throw;}
            return new(target,name,previous,before==null ? null : SHA256.HashData(before),SHA256.HashData(after),revert);
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }

    public Receipt Restore(DesktopProfile target,Entry entry)
    {
        if(target.Account!=entry.Account)throw new InvalidDataException();
        Verify(entry);
        string name=entry.Name;
        Available(target,name);
        var saved=Parse(Read(entry.File),name);
        string file=Path.Combine(target.Cards,name);
        byte[]? before=File.Exists(file) ? Read(file) : null;
        var row=before==null ? Missing(target,name,saved) : Parse(before,name);
        foreach(string key in new[]{"cliSessionId","cwd","createdAt"})
            if(!JsonNode.DeepEquals(row[key],saved[key]))throw new InvalidDataException();
        var mode=Mode(saved);
        row["permissionMode"]=mode;
        row.Remove("autoChosenInApp");
        row.Remove("modeBeforePlan");
        if(saved["autoChosenInApp"] is JsonValue chosen && chosen.TryGetValue<bool>(out bool flag))
            row["autoChosenInApp"]=flag;
        if(mode=="plan" && saved["modeBeforePlan"]?.GetValue<string>() is "default" or "auto")
            row["modeBeforePlan"]=saved["modeBeforePlan"]!.DeepClone();
        // Keep the live revision so the next poll cannot immediately replace a recovered title.
        foreach(var key in new[]{"title","titleSource","model","effort"})
            if(saved[key] is JsonValue value)row[key]=value.DeepClone();
        var receipt=Replace(target,name,before,JsonSerializer.SerializeToUtf8Bytes(row));
        DiagnosticsLog.Record(root,"backup","restore");
        return receipt;
    }

    public void Undo(Receipt receipt)
    {
        var (target,name,previous,hash,applied,restoreTracking)=receipt;
        Available(target,name);
        string file=Path.Combine(target.Cards,name);
        var current=Read(file);
        if(!SHA256.HashData(current).AsSpan().SequenceEqual(applied))throw new InvalidOperationException();
        var prior=previous==null ? null : Read(previous);
        if(prior!=null && !SHA256.HashData(prior).AsSpan().SequenceEqual(hash))throw new InvalidDataException();
        restoreTracking();
        try
        {
            if(prior==null)
            {
                var archive=NewBackup(target,name);
                Available(target,name);
                if(!Read(file).AsSpan().SequenceEqual(current))throw new IOException();
                File.Move(file,archive);
            }
            else Replace(target,name,current,prior,protect:false);
        }
        catch
        {
            new DesktopSessions(root).ProtectMode(target,name);
            throw;
        }
        DiagnosticsLog.Record(root,"backup","undo");
    }
}
