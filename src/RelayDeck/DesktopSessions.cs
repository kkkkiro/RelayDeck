using System.Text.Json;
using System.Text.Json.Nodes;

namespace RelayDeck;

// Desktop stores Code sidebar records separately from the JSONL transcripts.
// Never copy login state, permissions, MCP settings, or scheduled tasks.
internal sealed class DesktopSessions(string storageRoot)
{
    internal readonly record struct Result(int Total,int Shared,int Pending,int Errors,int Written,int Conflicts=0);
    sealed record Card(string File,long Size,DateTime Stamp,Guid Conversation,long Activity,long Turns,long TitleAt,bool Archived,
        long Created,string Cwd);
    readonly Dictionary<string,Card> cache=new(StringComparer.OrdinalIgnoreCase);
    static readonly string[] Location=["recordKind","sessionId","cwd","originCwd","worktreePath",
        "worktreeName","sourceBranch","branch","createdAt","model","effort","isArchived","archiveSetAtMs"];
    static readonly string[] Progress=["lastActivityAt","lastTurnEdgeAt","lastFocusedAt","completedTurns",
        "lastAssistantUuid","lastAssistantCliSessionId","latestUserFrameAt"];
    static long Number(JsonElement obj,string name)=>obj.Field(name) is { ValueKind:JsonValueKind.Number } n &&
        n.TryGetInt64(out long value) ? value : 0;
    static bool Current(Card c)
    {
        var f=new FileInfo(c.File);
        return f.Exists && f.Length==c.Size && f.LastWriteTimeUtc==c.Stamp &&
            !f.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }
    Card Read(FileInfo f)
    {
        if(f.Length is <=0 or >16777216 || f.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        if(cache.TryGetValue(f.FullName,out var old) && old.Size==f.Length && old.Stamp==f.LastWriteTimeUtc)return old;
        using var stream=f.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var json=JsonDocument.Parse(stream);
        var row=json.RootElement;
        if(row.Str("sessionId")!=Path.GetFileNameWithoutExtension(f.Name) || row.Str("recordKind") is not ("" or "ccd") ||
            !Guid.TryParse(row.Str("cliSessionId"),out var id) || id==Guid.Empty)throw new InvalidDataException();
        return cache[f.FullName]=new(f.FullName,f.Length,f.LastWriteTimeUtc,id,Number(row,"lastActivityAt"),
            Number(row,"completedTurns"),Number(row,"titleSetAtMs"),row.Field("isArchived").ValueKind==JsonValueKind.True,
            Number(row,"createdAt"),row.Str("cwd"));
    }
    static bool ReadFailure(Exception ex)=>DesktopProfile.FileError(ex) || ex is InvalidDataException or InvalidOperationException;

    // A rewind keeps the Desktop session ID but moves the active transcript to a new ID.
    // Only follow the chain ending at the current transcript. A prior ID alone could be a sibling branch.
    static bool VerifiedRewind(Card source,IEnumerable<Card> copies)
    {
        if(source.Created<=0 || string.IsNullOrWhiteSpace(source.Cwd) || !Current(source))return false;
        using var doc=JsonDocument.Parse(File.ReadAllBytes(source.File));
        var row=doc.RootElement;
        var prior=row.Field("priorCliSessionIds");
        var edges=row.Field("rewindEdges");
        var left=row.Field("priorCliSessionLeftAt");
        if(prior.ValueKind!=JsonValueKind.Array || edges.ValueKind!=JsonValueKind.Array ||
           left.ValueKind!=JsonValueKind.Object || !Guid.TryParse(row.Str("cliSessionId"),out var head) ||
           head!=source.Conversation)return false;
        var ids=new HashSet<Guid>();
        foreach(var item in prior.EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.String || !item.TryGetGuid(out var id) || id==Guid.Empty)return false;
            ids.Add(id);
        }
        var parents=new Dictionary<Guid,Guid>();
        foreach(var edge in edges.EnumerateArray())
        {
            if(!Guid.TryParse(edge.Str("parent"),out var parent) || parent==Guid.Empty ||
               !Guid.TryParse(edge.Str("child"),out var child) || child==Guid.Empty ||
               !parents.TryAdd(child,parent))return false;
        }
        var ancestors=new HashSet<Guid>();
        while(parents.TryGetValue(head,out var previous))
        {
            if(!ancestors.Add(previous))return false;
            head=previous;
        }
        foreach(var old in copies)
        {
            if(old.Conversation==source.Conversation)continue;
            long leftAt=Number(left,old.Conversation.ToString("D"));
            if(!ancestors.Contains(old.Conversation) || !ids.Contains(old.Conversation) ||
                old.Created!=source.Created || !string.Equals(old.Cwd,source.Cwd,StringComparison.OrdinalIgnoreCase) ||
                old.Activity<=0 || old.Activity>=source.Activity || old.Activity>leftAt || leftAt>source.Activity)return false;
        }
        return Current(source);
    }

    public Result Sync(IEnumerable<DesktopProfile> accounts,bool apply=true,CancellationToken token=default,
        DesktopProfile? destination=null,bool includeTranscripts=true)
    {
        var targets=accounts.DistinctBy(a=>a.Data,StringComparer.OrdinalIgnoreCase).ToList();
        if(destination!=null && !targets.Contains(destination))throw new InvalidDataException();
        if(targets.Count==0)return default;
        var groups=new Dictionary<string,Dictionary<DesktopProfile,Card>>(StringComparer.OrdinalIgnoreCase);
        var excluded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int errors=0,shared=0,pending=0,written=0,conflicts=0;
        foreach(var target in targets)
        {
            try
            {
                if(!target.Ordinary() || !target.Matches())throw new InvalidDataException();
                foreach(var file in new DirectoryInfo(target.Cards).EnumerateFiles())
                {
                    token.ThrowIfCancellationRequested();
                    var name=file.Name;
                    if(name.StartsWith("deleted_")){excluded.Add("local_"+name[8..]+".json");continue;}
                    if(!name.StartsWith("local_") || !name.EndsWith(".json") ||
                       !Guid.TryParseExact(Path.GetFileNameWithoutExtension(name)[6..],"D",out _))continue;
                    try
                    {
                        seen.Add(file.FullName);
                        var card=Read(file);
                        if(!groups.TryGetValue(name,out var rows))groups[name]=rows=[];
                        rows[target]=card;
                    }
                    catch(Exception e) when(ReadFailure(e)){errors++;excluded.Add(name);}
                }
            }
            // An unreadable profile may have deletion markers. Don't publish a partial scan.
            catch(Exception e) when(ReadFailure(e)){return new(0,0,0,errors+1,0);}
        }
        foreach(var path in cache.Keys.Where(k=>!seen.Contains(k)).ToArray())cache.Remove(path);
        var transcripts=includeTranscripts && targets.Count>1 ? new DesktopTranscripts(targets,token) : null;
        var backup=Path.Combine(storageRoot,"DesktopBackups",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        foreach(var (name,rows) in groups)
        {
            token.ThrowIfCancellationRequested();
            if(excluded.Contains(name))continue;
            var newest=rows.Values.OrderByDescending(r=>r.Activity).ThenByDescending(r=>r.Turns).ThenByDescending(r=>r.TitleAt).First();
            if(rows.Values.Any(r=>r.Conversation!=newest.Conversation))
            {
                try
                {
                    if(!VerifiedRewind(newest,rows.Values)){errors++;conflicts++;continue;}
                }
                catch(Exception e) when(ReadFailure(e)){errors++;continue;}
            }
            DesktopTranscripts.Transcript? transcript;
            try {transcript=transcripts?.Resolve(newest.Conversation,newest.Cwd);}
            catch(Exception e) when(ReadFailure(e)){errors++;conflicts++;continue;}
            bool complete=true;
            foreach(var target in targets)
            {
                // Read all sources and deletion markers, but only publish and verify the requested destination.
                if(destination!=null && target!=destination)continue;
                rows.TryGetValue(target,out var old);
                try
                {
                    if(transcript!=null && !DesktopTranscripts.Ensure(transcript,target,apply))
                    {complete=false;pending++;continue;}
                    if(old!=null && (old.Activity,old.Turns,old.TitleAt)==(newest.Activity,newest.Turns,newest.TitleAt))continue;
                    if(!apply || target.Open){complete=false;pending++;continue;}
                    if(targets.Any(p=>File.Exists(Path.Combine(p.Cards,"deleted_"+name[6..^5]))))throw new IOException();
                    Publish(target,name,newest,old,backup);
                    written++;
                }
                catch(Exception e) when(ReadFailure(e)){complete=false;errors++;}
            }
            if(complete)shared++;
        }
        return new(groups.Keys.Count(k=>!excluded.Contains(k)),shared,pending,errors,written,conflicts);
    }

    static JsonObject Load(string path)=>JsonNode.Parse(File.ReadAllBytes(path))?.AsObject() ?? throw new InvalidDataException();
    static void Publish(DesktopProfile target,string name,Card source,Card? old,string backupRoot)
    {
        if(!Current(source) || old!=null && !Current(old))throw new IOException();
        var incoming=Load(source.File);
        var row=old==null ? new JsonObject() : Load(old.File);
        void Copy(string field)
        {
            if(incoming.TryGetPropertyValue(field,out var value))row[field]=value?.DeepClone();
        }
        if(old==null)
        {
            foreach(var field in Location)Copy(field);
            row["permissionMode"]="default";
            row["remoteMcpServersConfig"]=new JsonArray();
            row["sessionPermissionUpdates"]=new JsonArray();
            row["alwaysAllowedReasons"]=new JsonArray();
            row["spawnSeed"]=new JsonObject();
        }
        if(old==null || source.Conversation!=old.Conversation)
        {
            // Carry the rewind evidence with the head so a partially completed sync can resume.
            foreach(var field in new[]{"cliSessionId","priorCliSessionIds","priorCliSessionLeftAt","rewindEdges"})Copy(field);
            if(old!=null)foreach(var field in Progress)row.Remove(field);
        }
        foreach(var field in Progress)Copy(field);
        if(old==null || source.TitleAt>=old.TitleAt)
            foreach(var field in new[]{"title","titleSetAtMs","titleSource"})Copy(field);
        if(!Current(source) || old!=null && !Current(old) || !target.Matches() || !target.Ordinary() ||
            File.Exists(Path.Combine(target.Cards,"deleted_"+name[6..^5])))throw new IOException();
        string backup=Path.Combine(backupRoot,target.Account.ToString("N"));
        Write(target,name,row,old!=null,backup);
        if(old==null && source.Archived)
        {
            const string index="archived-sessions.idx";
            var path=Path.Combine(target.Cards,index);
            if(!File.Exists(path))return;
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
            var info=Load(path);
            if(info["v"]?.GetValue<int>()!=1 || info["archived"] is not JsonArray archived)throw new InvalidDataException();
            var key=Path.GetFileNameWithoutExtension(name);
            if(!archived.Any(v=>v?.GetValue<string>()==key))
            {
                archived.Add(key);
                Write(target,index,info,true,backup);
            }
        }
    }
    static void Write(DesktopProfile target,string name,JsonObject row,bool replace,string backup)
    {
        var path=Path.Combine(target.Cards,name);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            if(target.Open)throw new IOException();
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(file,row);
            if(target.Open)throw new IOException();
            if(replace)
            {
                Directory.CreateDirectory(backup);
                var saved=Path.Combine(backup,name);
                if(File.Exists(saved))saved+="."+Guid.NewGuid().ToString("N");
                File.Replace(temp,path,saved);
            }
            else File.Move(temp,path);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
