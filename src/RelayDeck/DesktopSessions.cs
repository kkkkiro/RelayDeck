using System.Text.Json;
using System.Text.Json.Nodes;

namespace RelayDeck;

// Desktop stores Code sidebar records separately from the JSONL transcripts.
// A session's mode is distinct from per-account grants, MCP settings and login state.
internal sealed class DesktopSessions(string storageRoot)
{
    internal readonly record struct Result(int Total,int Shared,int Pending,int Errors,int Written,int Conflicts=0);
    // Tie order when several active profiles disagree: prefer the more restrictive mode.
    enum Selection { Plan, Manual, Auto }
    sealed record Card(string File,long Size,DateTime Stamp,Guid Conversation,long Activity,long Turns,long TitleAt,bool Archived,
        long Created,string Cwd,Selection Mode,bool Untouched)
    {
        public (long,long,long) Revision=>(Activity,Turns,TitleAt);
    }
    readonly Dictionary<string,Card> cache=new(StringComparer.OrdinalIgnoreCase);
    static readonly string[] Location=["recordKind","sessionId","cwd","originCwd","worktreePath",
        "worktreeName","sourceBranch","branch","createdAt","model","effort","isArchived","archiveSetAtMs"];
    static readonly string[] Progress=["lastActivityAt","lastTurnEdgeAt","lastFocusedAt","completedTurns",
        "lastAssistantUuid","lastAssistantCliSessionId","latestUserFrameAt"];
    static readonly string[] History=["cliSessionId","priorCliSessionIds","priorCliSessionLeftAt","rewindEdges"];
    static readonly string[] Title=["title","titleSetAtMs","titleSource"];
    static readonly string[] EmptyLists=["remoteMcpServersConfig","sessionPermissionUpdates","alwaysAllowedReasons"];
    static readonly HashSet<string> CopyFields=[..Location,..History,..Progress,..Title,..EmptyLists,"permissionMode","spawnSeed"];

    // Only untouched copies have exclusively our fields and empty account settings.
    // In particular an explicit Manual choice (autoChosenInApp:false) is never a legacy default.
    static bool UntouchedCopy(JsonElement row,string mode)
    {
        return mode is "default" or "auto" or "plan" && row.Field("spawnSeed") is {ValueKind:JsonValueKind.Object} seed &&
            !seed.EnumerateObject().Any() &&
            EmptyLists.All(k=>row.Field(k) is {ValueKind:JsonValueKind.Array} list && list.GetArrayLength()==0) &&
            row.EnumerateObject().All(p=>CopyFields.Contains(p.Name) ||
                (mode!="default" && p.NameEquals("autoChosenInApp") && p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) ||
                (mode=="plan" && p.NameEquals("modeBeforePlan") && row.Str("modeBeforePlan") is "auto" or "default"));
    }
    static long Number(JsonElement obj,string name)=>obj.Field(name) is { ValueKind:JsonValueKind.Number } n &&
        n.TryGetInt64(out long value) ? value : 0;
    static bool Current(Card c)
    {
        var f=new FileInfo(c.File);
        return f.Exists && f.Length==c.Size && f.LastWriteTimeUtc==c.Stamp &&
            !f.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }
    Card Read(FileInfo f,string name)
    {
        if(f.Length is <=0 or >16777216 || f.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        if(cache.TryGetValue(f.FullName,out var old) && old.Size==f.Length && old.Stamp==f.LastWriteTimeUtc)return old;
        using var stream=f.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var json=JsonDocument.Parse(stream);
        var row=json.RootElement;
        if(row.Str("sessionId")!=Path.GetFileNameWithoutExtension(name) || row.Str("recordKind") is not ("" or "ccd") ||
            !Guid.TryParse(row.Str("cliSessionId"),out var id) || id==Guid.Empty)throw new InvalidDataException();
        var mode=row.Str("permissionMode");
        var selection=mode switch {"auto"=>Selection.Auto,"plan"=>Selection.Plan,_=>Selection.Manual};
        return cache[f.FullName]=new(f.FullName,f.Length,f.LastWriteTimeUtc,id,Number(row,"lastActivityAt"),
            Number(row,"completedTurns"),Number(row,"titleSetAtMs"),row.Field("isArchived").ValueKind==JsonValueKind.True,
            Number(row,"createdAt"),row.Str("cwd"),selection,UntouchedCopy(row,mode));
    }
    static bool ReadFailure(Exception ex)=>DesktopProfile.FileError(ex) || ex is InvalidDataException or InvalidOperationException;

    // Only the sidebar filename changes. Keep the exact record (including local
    // permissions) in its own profile and never move or rewrite a transcript.
    const string HiddenPrefix=".relaydeck-merged-";
    static string HiddenName(string name)=>HiddenPrefix+name[6..^5]+".saved";
    static bool Hidden(Card card)=>Path.GetFileName(card.File).StartsWith(HiddenPrefix,StringComparison.Ordinal);
    static bool IsCard(string name)=>name.StartsWith("local_",StringComparison.Ordinal) &&
        name.EndsWith(".json",StringComparison.Ordinal) && Guid.TryParseExact(name[6..^5],"D",out _);

    static Card Rename(DesktopProfile target,string name,Card card,bool hide)
    {
        string path=Path.Combine(target.Cards,hide ? HiddenName(name) : name);
        if(!target.Ordinary() || !target.Matches() || !Current(card) || target.Open ||
            File.Exists(Path.Combine(target.Cards,"deleted_"+name[6..^5])))throw new IOException();
        File.Move(card.File,path); // No replacement, including if Desktop recreated the other name.
        return card with {File=path};
    }

    sealed record Owner(Guid Account,Guid Org);
    string OriginsFile=>Path.Combine(storageRoot,"DesktopSessionOrigins.json");
    Dictionary<string,Owner> Origins()=>File.Exists(OriginsFile) ?
        JsonSerializer.Deserialize<Dictionary<string,Owner>>(File.ReadAllBytes(OriginsFile)) ?? throw new InvalidDataException() : [];

    // Record the sole source before the first copy. Multiple pre-existing records
    // have no reliable creator, even if one has a more recent modification time.
    void RememberOrigins(Dictionary<string,Dictionary<DesktopProfile,Card>> groups,HashSet<string> excluded,
        Dictionary<string,Owner> owners)
    {
        bool changed=false;
        foreach(var (name,rows) in groups)
        {
            if(excluded.Contains(name) || owners.ContainsKey(name))continue;
            var (profile,card)=rows.First();
            if(rows.Values.Any(r=>r.Conversation!=card.Conversation))continue;
            // Remember legacy duplicates even if an account is later removed.
            owners.Add(name,rows.Count==1 && !Hidden(card) ? new(profile.Account,profile.Org) : new(Guid.Empty,Guid.Empty));
            changed=true;
        }
        if(!changed)return;
        Directory.CreateDirectory(storageRoot);
        string temp=OriginsFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(owners));
            File.Move(temp,OriginsFile,true);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }

    public void UseAccount(IEnumerable<DesktopProfile> accounts,DesktopProfile target,CancellationToken token=default)
    {
        var profiles=accounts.ToArray();
        if(!profiles.Contains(target) || target.Open || !target.Matches() || !target.Ordinary())throw new IOException();
        var owners=Origins();
        var self=new Owner(target.Account,target.Org);
        var changes=new List<(string Name,Card Row)>();
        foreach(var file in new DirectoryInfo(target.Cards).EnumerateFiles("local_*.json"))
        {
            token.ThrowIfCancellationRequested();
            string name=file.Name;
            if(!IsCard(name) || File.Exists(Path.Combine(target.Cards,"deleted_"+name[6..^5])))continue;
            if(File.Exists(Path.Combine(target.Cards,HiddenName(name))))throw new InvalidDataException();
            if(owners.TryGetValue(name,out var owner))
            {
                if(owner!=self)changes.Add((name,Read(file,name)));
                continue;
            }
            // Older releases did not record ownership. Only classify a confirmed
            // duplicate, never assign it to an account by list order or activity.
            foreach(var other in profiles)
            {
                if(Preferences.Same(other.Data,target.Data))continue;
                string copy=Path.Combine(other.Cards,name);
                if(!File.Exists(copy))copy=Path.Combine(other.Cards,HiddenName(name));
                if(!File.Exists(copy))continue;
                if(!other.Ordinary() || !other.Matches())throw new IOException();
                var row=Read(file,name);
                if(Read(new FileInfo(copy),name).Conversation!=row.Conversation)continue;
                changes.Add((name,row));
                break;
            }
        }
        foreach(var (name,row) in changes)
        {
            token.ThrowIfCancellationRequested();
            Rename(target,name,row,true);
        }
    }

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
        DesktopProfile? destination=null,bool includeTranscripts=true,DesktopProfile[]? separate=null)
    {
        var targets=accounts.DistinctBy(a=>a.Data,StringComparer.OrdinalIgnoreCase).ToList();
        if(destination!=null && !targets.Contains(destination))throw new InvalidDataException();
        if(targets.Count==0)return default;
        var groups=new Dictionary<string,Dictionary<DesktopProfile,Card>>(StringComparer.OrdinalIgnoreCase);
        var excluded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deleted=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var owners=Origins();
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
                    if(name.StartsWith("deleted_")){deleted.Add("local_"+name[8..]+".json");continue;}
                    if(name.StartsWith(HiddenPrefix,StringComparison.Ordinal) && name.EndsWith(".saved",StringComparison.Ordinal))
                        name="local_"+name[HiddenPrefix.Length..^6]+".json";
                    if(!IsCard(name))continue;
                    try
                    {
                        seen.Add(file.FullName);
                        var card=Read(file,name);
                        if(card.Untouched && owners.TryGetValue(name,out var owner) && owner.Account==target.Account && owner.Org==target.Org)
                            card=card with {Untouched=false};
                        if(!groups.TryGetValue(name,out var rows))groups[name]=rows=[];
                        if(!rows.TryAdd(target,card))throw new InvalidDataException();
                    }
                    catch(Exception e) when(ReadFailure(e)){errors++;excluded.Add(name);}
                }
            }
            // An unreadable profile may have deletion markers. Don't publish a partial scan.
            catch(Exception e) when(ReadFailure(e)){return new(0,0,0,errors+1,0);}
        }
        foreach(var path in cache.Keys.Where(k=>!seen.Contains(k)).ToArray())cache.Remove(path);
        var participants=targets.Select(t=>new Owner(t.Account,t.Org)).ToHashSet();
        // A former member's copy can still be present in every remaining profile.
        // Keep it out of both the sidebar and the source set before resolving history.
        foreach(var (name,rows) in groups)
        {
            if(excluded.Contains(name))continue;
            bool outside=owners.TryGetValue(name,out var owner) && owner.Account!=Guid.Empty
                ? !participants.Contains(owner)
                : separate?.Any(p=>File.Exists(Path.Combine(p.Cards,name)) ||
                    File.Exists(Path.Combine(p.Cards,HiddenName(name))))==true;
            if(!outside)continue;
            excluded.Add(name);
            foreach(var (target,card) in rows)
            {
                token.ThrowIfCancellationRequested();
                if(Hidden(card) || (destination!=null && destination!=target) ||
                    File.Exists(Path.Combine(target.Cards,"deleted_"+name[6..^5])))continue;
                if(!apply || target.Open){pending++;continue;}
                try {Rename(target,name,card,true);written++;}
                catch(Exception e) when(ReadFailure(e)){errors++;}
            }
        }
        // A deletion blocks publishing across accounts. It must not also hide
        // a different profile's own pre-existing record when leaving account mode.
        foreach(var name in deleted)
        {
            if(!excluded.Add(name) || !groups.TryGetValue(name,out var rows))continue;
            foreach(var (target,card) in rows)
            {
                token.ThrowIfCancellationRequested();
                if(!Hidden(card) || (destination!=null && destination!=target) ||
                    File.Exists(Path.Combine(target.Cards,"deleted_"+name[6..^5])))continue;
                if(!apply || target.Open){pending++;continue;}
                try {Rename(target,name,card,false);written++;}
                catch(Exception e) when(ReadFailure(e)){errors++;}
            }
        }
        if(apply && targets.Count>1)RememberOrigins(groups,excluded,owners);
        var transcripts=includeTranscripts && targets.Count>1 ? new DesktopTranscripts(targets,token) : null;
        var backup=Path.Combine(storageRoot,"DesktopBackups",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        foreach(var (name,rows) in groups)
        {
            token.ThrowIfCancellationRequested();
            if(excluded.Contains(name))continue;
            // A copy and its source normally have exactly the same progress.
            var newest=rows.Values.OrderByDescending(r=>r.Revision).ThenBy(r=>r.Untouched).ThenBy(r=>r.Mode).First();
            // Catching up can make two different local choices tie. Don't undo a copy on the verification pass.
            bool agreed=!newest.Untouched && !rows.Values.Any(r=>!r.Untouched && r.Revision==newest.Revision && r.Mode!=newest.Mode);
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
                    if(old!=null && Hidden(old))
                    {
                        if(!apply || target.Open){complete=false;pending++;continue;}
                        var restored=Rename(target,name,old,false);
                        if(old==newest)newest=restored;
                        old=restored;
                        written++;
                    }
                    bool copyMode=old==null || (agreed && old.Untouched && old.Mode!=newest.Mode);
                    if(old?.Revision==newest.Revision && !copyMode)continue;
                    if(!apply || target.Open){complete=false;pending++;continue;}
                    if(targets.Any(p=>File.Exists(Path.Combine(p.Cards,"deleted_"+name[6..^5]))))throw new IOException();
                    Publish(target,name,newest,old,backup,copyMode);
                    written++;
                }
                catch(Exception e) when(ReadFailure(e)){complete=false;errors++;}
            }
            if(complete)shared++;
        }
        return new(groups.Keys.Count(k=>!excluded.Contains(k)),shared,pending,errors,written,conflicts);
    }

    static JsonObject Load(string path)=>JsonNode.Parse(File.ReadAllBytes(path))?.AsObject() ?? throw new InvalidDataException();
    static void Publish(DesktopProfile target,string name,Card source,Card? old,string backupRoot,bool copyMode)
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
            foreach(var field in EmptyLists)row[field]=new JsonArray();
            row["spawnSeed"]=new JsonObject();
        }
        if(copyMode)
        {
            row["permissionMode"]=source.Mode switch {Selection.Auto=>"auto",Selection.Plan=>"plan",_=>"default"};
            row.Remove("autoChosenInApp");
            row.Remove("modeBeforePlan");
            if(source.Mode!=Selection.Manual && incoming["autoChosenInApp"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
                Copy("autoChosenInApp");
            if(source.Mode==Selection.Plan && incoming["modeBeforePlan"] is JsonValue before &&
                before.TryGetValue<string>(out var mode) && mode is "auto" or "default")Copy("modeBeforePlan");
        }
        if(old==null || source.Conversation!=old.Conversation)
        {
            // Carry the rewind evidence with the head so a partially completed sync can resume.
            foreach(var field in History)Copy(field);
            if(old!=null)foreach(var field in Progress)row.Remove(field);
        }
        if(old?.Revision!=source.Revision)
        {
            foreach(var field in Progress)Copy(field);
            if(old==null || source.TitleAt>=old.TitleAt)
                foreach(var field in Title)Copy(field);
        }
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
