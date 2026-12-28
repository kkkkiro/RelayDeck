using System.Text.Json;
using System.Text.Json.Nodes;

namespace RelayDeck;

// Desktop stores Code sidebar records separately from the JSONL transcripts.
// A session's mode is distinct from per-account grants, MCP settings and login state.
internal sealed partial class DesktopSessions(string storageRoot)
{
    internal readonly record struct Result(int Total,int Shared,int Pending,int Errors,int Written,int Conflicts=0);
    internal sealed record Issue(DesktopProfile Target,string Name,string Reason,bool Pending);
    public IReadOnlyList<Issue> Issues {get;private set;}=[];
    // Tie order when several active profiles disagree: prefer the more restrictive mode.
    enum Selection { Plan, Manual, Auto }
    sealed record Card(string File,long Size,DateTime Stamp,Guid Conversation,long Activity,long Turns,long TitleAt,bool Archived,
        long Created,string Cwd,ModeSettings Mode,bool Untouched,bool Pinned,long ArchivedAt,long FocusedAt)
    {
        public (long,long,long) Revision=>(Activity,Turns,TitleAt);
    }
    readonly Dictionary<string,Card> cache=new(StringComparer.OrdinalIgnoreCase);
    static readonly string[] Workspace=["cwd","originCwd","worktreePath","worktreeName","sourceBranch","branch"];
    static readonly string[] Location=["recordKind","sessionId",..Workspace,"createdAt","model","effort","isArchived","archiveSetAtMs"];
    static readonly string[] Progress=["lastActivityAt","lastTurnEdgeAt","lastFocusedAt","completedTurns",
        "lastAssistantUuid","lastAssistantCliSessionId","latestUserFrameAt"];
    static readonly string[] History=["cliSessionId","priorCliSessionIds","priorCliSessionLeftAt","rewindEdges","clearHistory"];
    static readonly string[] LocalTurnState=["turnOpenAt","lastTurnCutShort","cliSessionIdsLeftSinceAnswer",
        "outsideTextSinceAnswer","interruptedAwaitingPerson","postTurnSummary","postTurnSummaryFor"];
    static readonly string[] Title=["title","titleSetAtMs","titleSource"];
    static readonly string[] EmptyLists=["remoteMcpServersConfig","sessionPermissionUpdates","alwaysAllowedReasons"];
    // Unarchiving also carries what keeps Desktop's inactivity timer from archiving the copy again.
    static readonly string[] ArchiveHold=["lastFocusedAt","autoArchiveExempt","autoArchiveHold"];
    static readonly HashSet<string> CopyFields=[..Location,..History,..Progress,..Title,..EmptyLists,..ArchiveHold,"isStarred",
        "permissionMode","spawnSeed"];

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
        return cache[f.FullName]=new(f.FullName,f.Length,f.LastWriteTimeUtc,id,Number(row,"lastActivityAt"),
            Number(row,"completedTurns"),Number(row,"titleSetAtMs"),row.Field("isArchived").ValueKind==JsonValueKind.True,
            Number(row,"createdAt"),row.Str("cwd"),ModeSettings.From(row,mode),UntouchedCopy(row,mode),
            row.Field("isStarred").ValueKind==JsonValueKind.True,Number(row,"archiveSetAtMs"),Number(row,"lastFocusedAt"));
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
    Dictionary<string,Owner> Origins()
    {
        if(IndexStamp(OriginsFile)==null)return new(StringComparer.OrdinalIgnoreCase);
        var owners=JsonSerializer.Deserialize<Dictionary<string,Owner>>(File.ReadAllBytes(OriginsFile));
        if(owners==null || owners.Any(p=>!IsCard(p.Key) || p.Value==null ||
            (p.Value.Account==Guid.Empty)!=(p.Value.Org==Guid.Empty)))throw new InvalidDataException();
        return new(owners,StringComparer.OrdinalIgnoreCase);
    }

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
        if(changed)SaveIndex(OriginsFile,owners);
    }

    public void UseAccount(IEnumerable<DesktopProfile> accounts,DesktopProfile target,CancellationToken token=default,bool apply=true)
    {
        cache.Clear();
        lastPoll=null;
        var profiles=accounts.ToArray();
        if(!profiles.Contains(target) || (apply && target.Open) || !target.Matches() || !target.Ordinary())throw new IOException();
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
        if(!apply)return;
        foreach(var (name,row) in changes)
        {
            token.ThrowIfCancellationRequested();
            Rename(target,name,row,true);
        }
    }

    // clearHistory links history entries by their own IDs, not by transcript ID.
    // Follow only explicit rewinds from current. A normal clear or a sibling in left
    // does not establish a connection to the active transcript.
    static bool ClearRewinds(JsonElement history,Card source,JsonElement leftAt,HashSet<Guid> prior,
        HashSet<Guid> ancestors)
    {
        var current=history.Field("current");
        var left=history.Field("left");
        if(left.ValueKind!=JsonValueKind.Array || !Guid.TryParse(current.Str("id"),out var active) ||
            active==Guid.Empty)return false;
        var entries=new Dictionary<Guid,JsonElement>();
        foreach(var entry in left.EnumerateArray())
            if(!Guid.TryParse(entry.Str("id"),out var id) || id==Guid.Empty || id==active ||
                !entries.TryAdd(id,entry))return false;
        if(current.Field("cliSessionId").ValueKind!=JsonValueKind.Undefined &&
            (!Guid.TryParse(current.Str("cliSessionId"),out var head) || head!=source.Conversation))return false;
        long until=source.Activity;
        while(current.Field("byRewind").ValueKind==JsonValueKind.True)
        {
            long at=Number(current,"clearedAt");
            if(!Guid.TryParse(current.Str("parent"),out var key) || !entries.Remove(key,out var previous) ||
                !Guid.TryParse(previous.Str("cliSessionId"),out var parent) || !prior.Contains(parent) ||
                !string.Equals(previous.Str("folder"),source.Cwd,StringComparison.OrdinalIgnoreCase) ||
                at<source.Created || at>until || at!=Number(leftAt,parent.ToString("D")) ||
                parent==source.Conversation || !ancestors.Add(parent))return false;
            current=previous;
            until=at;
        }
        return ancestors.Count>0;
    }

    // A rewind can leave two active conversations under the same Desktop session.
    // Turn counts, title changes and filesystem timestamps cannot order different conversations.
    static bool HasLatestConversation(Card source,IEnumerable<Card> copies)=>
        source.Created>0 && !string.IsNullOrWhiteSpace(source.Cwd) &&
        copies.All(c=>c.Created==source.Created &&
            (c.Conversation==source.Conversation || c.Activity>0 && c.Activity<source.Activity));

    static bool SameFolder(Card a,Card b)=>string.Equals(a.Cwd,b.Cwd,StringComparison.OrdinalIgnoreCase);

    // Desktop can move a scratch session into a project immediately before rewinding.
    // Only relocate unused copies, never a card with its own grants or local edits.
    static bool VerifiedScratchMove(JsonElement row,Card source,IEnumerable<Card> copies)
    {
        var scratch=row.Field("scratchLeft");
        var moves=row.Field("cwdMoves");
        var edges=row.Field("rewindEdges");
        if(scratch.ValueKind!=JsonValueKind.Array || moves.ValueKind!=JsonValueKind.Array || moves.GetArrayLength()==0 ||
            edges.ValueKind!=JsonValueKind.Array)return false;
        var move=moves[moves.GetArrayLength()-1];
        long at=Number(move,"at");
        if(at<source.Created || at>source.Activity ||
            !move.Str("directory").Equals(source.Cwd,StringComparison.OrdinalIgnoreCase))return false;
        foreach(var old in copies)
        {
            if(SameFolder(old,source))continue;
            if(!old.Untouched || old.Conversation==source.Conversation || !Path.IsPathFullyQualified(old.Cwd) ||
                !scratch.EnumerateArray().Any(s=>s.ValueKind==JsonValueKind.String &&
                    string.Equals(s.GetString(),old.Cwd,StringComparison.OrdinalIgnoreCase)))return false;
        }
        foreach(var edge in edges.EnumerateArray())
        {
            if(!Guid.TryParse(edge.Str("child"),out var child) || child!=source.Conversation)continue;
            long rewind=Number(edge,"at");
            return edge.Str("cwd").Equals(source.Cwd,StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(edge.Str("parent"),out var parent) && rewind>=at &&
                rewind<=Number(row.Field("priorCliSessionLeftAt"),parent.ToString("D")) && rewind<=source.Activity;
        }
        return false;
    }

    static bool VerifiedRewind(Card source,IEnumerable<Card> copies,bool moved)
    {
        if(!Current(source))return false;
        using var doc=JsonDocument.Parse(File.ReadAllBytes(source.File));
        var row=doc.RootElement;
        var prior=row.Field("priorCliSessionIds");
        var edges=row.Field("rewindEdges");
        var left=row.Field("priorCliSessionLeftAt");
        if(prior.ValueKind!=JsonValueKind.Array || edges.ValueKind is not (JsonValueKind.Array or JsonValueKind.Undefined) ||
           left.ValueKind!=JsonValueKind.Object || !Guid.TryParse(row.Str("cliSessionId"),out var head) ||
           head!=source.Conversation)return false;
        if(moved && !VerifiedScratchMove(row,source,copies))return false;
        var ids=new HashSet<Guid>();
        foreach(var item in prior.EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.String || !item.TryGetGuid(out var id) || id==Guid.Empty)return false;
            ids.Add(id);
        }
        var ancestors=new HashSet<Guid>();
        if(edges.ValueKind==JsonValueKind.Array && edges.GetArrayLength()>0)
        {
            var parents=new Dictionary<Guid,Guid>();
            foreach(var edge in edges.EnumerateArray())
            {
                if(!Guid.TryParse(edge.Str("parent"),out var parent) || parent==Guid.Empty ||
                   !Guid.TryParse(edge.Str("child"),out var child) || child==Guid.Empty ||
                   !parents.TryAdd(child,parent))return false;
            }
            while(parents.TryGetValue(head,out var previous))
            {
                if(!ancestors.Add(previous))return false;
                head=previous;
            }
        }
        else if(!ClearRewinds(row.Field("clearHistory"),source,left,ids,ancestors))return false;
        foreach(var old in copies)
        {
            if(old.Conversation==source.Conversation)continue;
            long leftAt=Number(left,old.Conversation.ToString("D"));
            if(!ancestors.Contains(old.Conversation) || !ids.Contains(old.Conversation) ||
                old.Activity>leftAt || leftAt>source.Activity)return false;
        }
        return Current(source);
    }

    public Result Sync(IEnumerable<DesktopProfile> accounts,bool apply=true,CancellationToken token=default,
        DesktopProfile? destination=null,bool includeTranscripts=true,DesktopProfile[]? separate=null,string? onlyName=null,
        Action<DesktopProfile,string>? verified=null)
    {
        var issues=new List<Issue>();
        Issues=issues.AsReadOnly();
        ReusedGroups=0;
        var targets=accounts.DistinctBy(a=>a.Data,StringComparer.OrdinalIgnoreCase).ToList();
        if(destination!=null && !targets.Contains(destination) || onlyName!=null && !IsCard(onlyName))
            throw new InvalidDataException();
        if(targets.Count==0)return default;
        bool polling=apply && !includeTranscripts && destination==null && onlyName==null && verified==null;
        var previous=polling ? lastPoll : null;
        lastPoll=null;
        if(!polling)cache.Clear();
        var completed=polling ? new Dictionary<string,Card[]>(StringComparer.OrdinalIgnoreCase) : null;
        int errors=0,shared=0,pending=0,written=0,conflicts=0;

        void Error(DesktopProfile target,string name,string reason)
        {
            issues.Add(new(target,name,reason,false));
            errors++;
        }
        void Wait(DesktopProfile target,string name,string operation)
        {
            var reason=target.LockState switch
            {
                DesktopProfile.ProfileLock.Held=>"Desktop 종료 후 "+operation,
                DesktopProfile.ProfileLock.Unknown=>"Desktop 잠금 상태를 확인할 수 없어 대기 중입니다.",
                _=>operation
            };
            issues.Add(new(target,name,reason,true));
            pending++;
        }
        Dictionary<string,Owner> owners;
        ModeIndex modes;
        SidebarIndex sidebar;
        try
        {
            if(previous!=null && !previous.Matches(targets,OriginsFile,ModesFile,SidebarFile))previous=null;
            owners=previous?.Owners??Origins();
            modes=previous?.Modes??Modes();
            sidebar=previous?.Sidebar??Sidebar();
        }
        catch(Exception e) when(ReadFailure(e))
        {
            Error(destination??targets[0],"","세션 소유권 또는 모드 기록을 읽을 수 없습니다.");
            return new(0,0,0,errors,0);
        }
        var scan=new Scan();
        if(!ReadGroups(targets,scan,onlyName,token,Error))return new(0,0,0,errors,0);
        var groups=scan.Groups;
        var excluded=scan.Excluded;
        var participants=targets.Select(t=>new Owner(t.Account,t.Org)).ToHashSet();
        // A former member's copy can still be present in every remaining profile.
        // A deletion blocks sharing, but must not strand a different profile's own card.
        foreach(var (name,rows) in groups)
        {
            if(excluded.Contains(name))continue;
            bool outside=owners.TryGetValue(name,out var owner) && owner.Account!=Guid.Empty
                ? !participants.Contains(owner)
                : separate?.Any(p=>File.Exists(Path.Combine(p.Cards,name)) ||
                    File.Exists(Path.Combine(p.Cards,HiddenName(name))))==true;
            if(!outside && !scan.Deleted.Contains(name))continue;
            excluded.Add(name);
            foreach(var (target,card) in rows)
            {
                token.ThrowIfCancellationRequested();
                if(Hidden(card)==outside || (destination!=null && destination!=target) ||
                    File.Exists(Path.Combine(target.Cards,"deleted_"+name[6..^5])))continue;
                if(!apply || target.Open){Wait(target,name,outside ? "세션을 숨깁니다." : "세션을 다시 표시합니다.");continue;}
                try {Rename(target,name,card,outside);written++;}
                catch(Exception e) when(ReadFailure(e)){Error(target,name,"세션 표시 상태를 변경할 수 없습니다.");}
            }
        }
        try
        {
            if(apply && targets.Count>1)RememberOrigins(groups,excluded,owners);
        }
        catch(Exception e) when(ReadFailure(e))
        {
            Error(destination??targets[0],"","세션 소유권 기록을 저장할 수 없습니다.");
            return new(0,0,pending,errors,written);
        }
        DesktopTranscripts? transcripts=null;
        if(includeTranscripts && targets.Count>1)
        {
            try {transcripts=new(targets,token);}
            catch(Exception e) when(ReadFailure(e))
            {
                const string reason="대화 기록 폴더를 읽을 수 없습니다. 접근 권한을 확인하세요.";
                int before=errors;
                foreach(var target in targets)
                {
                    try {_=new DesktopTranscripts([target],token);}
                    catch(Exception ex) when(ReadFailure(ex)){Error(target,"",reason);}
                }
                if(errors==before)Error(destination??targets[0],"",reason);
                return new(0,0,pending,errors,written);
            }
        }
        var backup=Path.Combine(storageRoot,"DesktopBackups",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        int total=groups.Keys.Count(k=>!excluded.Contains(k));
        var recent=Recent(targets);
        var settled=new List<string>();
        try
        {
            foreach(var (name,rows) in groups)
            {
                token.ThrowIfCancellationRequested();
                if(excluded.Contains(name))continue;
                if(previous!=null && previous.Completed.TryGetValue(name,out var snapshot) &&
                    rows.Values.SequenceEqual(snapshot,ReferenceEqualityComparer.Instance))
                {
                    completed![name]=snapshot;
                    settled.Add(name);
                    ReusedGroups++;
                    shared++;
                    continue;
                }
                var raw=polling && rows.Count==targets.Count ? rows.Values.ToArray() : null;
                owners.TryGetValue(name,out var owner);
                var (newest,agreed)=modes.Source(name,rows,owner);
                void Conflict(string reason)
                {
                    foreach(var profile in rows.Keys)issues.Add(new(profile,name,reason,false));
                    errors++;
                    conflicts++;
                }
                bool diverged=rows.Values.Any(r=>r.Conversation!=newest.Conversation);
                bool moved=diverged && rows.Values.Any(r=>!SameFolder(r,newest));
                if(diverged && !HasLatestConversation(newest,rows.Values))
                {
                    Conflict("대화 기록 충돌로 같은 세션인지 또는 어느 대화가 최신인지 확인할 수 없습니다.");
                    continue;
                }
                DesktopTranscripts.Transcript? transcript;
                try
                {
                    // Even a sidebar poll must verify that the winning branch exists before
                    // replacing a different conversation. Index the projects at most once per scan.
                    if(diverged)transcripts??=new(targets,token);
                    transcript=includeTranscripts || diverged ? transcripts?.Resolve(newest.Conversation,newest.Cwd,requireProject:moved) : null;
                }
                catch(Exception e) when(ReadFailure(e))
                {
                    Conflict("대화 기록 충돌 또는 접근 오류로 동일한 기록인지 확인할 수 없습니다.");
                    continue;
                }
                if(moved && transcript==null)
                {
                    Conflict("이동한 작업 폴더에서 최신 대화 파일을 찾을 수 없습니다.");
                    continue;
                }
                if(diverged && (transcript==null || moved))
                {
                    try
                    {
                        if(!VerifiedRewind(newest,rows.Values,moved))
                        {
                            Conflict(moved ? "작업 폴더가 다릅니다. 임시 폴더에서 이동한 뒤 되감은 세션의 미사용 복사본인지 확인할 수 없습니다."
                                : "최신 대화 파일을 찾을 수 없고 되감기 전후의 연결도 확인할 수 없습니다.");
                            continue;
                        }
                    }
                    catch(Exception e) when(ReadFailure(e))
                    {
                        Error(rows.First(pair=>pair.Value==newest).Key,name,"되감기 기록을 읽을 수 없습니다.");
                        continue;
                    }
                }
                bool complete=true;
                int before=written;
                var view=sidebar.View(name,rows,recent);
                var shown=rows.ToDictionary(r=>r.Key,r=>new CardView(r.Value.Archived,r.Value.Pinned));
                foreach(var target in targets)
                {
                    // Read all sources and deletion markers, but only publish and verify the requested destination.
                    if(destination!=null && target!=destination)continue;
                    rows.TryGetValue(target,out var old);
                    if(apply && old is {Untouched:false})modes.Protect(target,name,trackedOnly:true);
                    string failure="대화 기록 파일을 연결할 수 없습니다. 저장 위치와 접근 권한을 확인하세요.";
                    try
                    {
                        if(includeTranscripts && transcript!=null && !DesktopTranscripts.Ensure(transcript,target,apply))
                        {complete=false;Wait(target,name,"대화 기록을 연결합니다.");continue;}
                        if(old!=null && Hidden(old))
                        {
                            if(!apply || target.Open){complete=false;Wait(target,name,"세션을 다시 표시합니다.");continue;}
                            failure="숨긴 세션을 다시 표시할 수 없습니다.";
                            var restored=Rename(target,name,old,false);
                            if(old==newest)newest=restored;
                            rows[target]=old=restored;
                            written++;
                        }
                        bool copyMode=old==null || (agreed && old.Untouched && old.Mode!=newest.Mode);
                        bool stale=old?.Revision!=newest.Revision || copyMode;
                        if(!stale && shown[target]==view){verified?.Invoke(target,name);continue;}
                        if(!apply || target.Open)
                        {complete=false;Wait(target,name,stale ? "세션 목록을 동기화합니다." : "보관과 고정 상태를 맞춥니다.");continue;}
                        failure="세션 파일이 변경되었거나 저장할 수 없습니다. 접근 권한을 확인한 뒤 다시 시도하세요.";
                        if(targets.Any(p=>File.Exists(Path.Combine(p.Cards,"deleted_"+name[6..^5]))))throw new IOException();
                        Publish(target,name,newest,old,backup,copyMode,view,rows);
                        shown[target]=view;
                        // The source card can itself receive a new archived or pinned state before the others copy it.
                        if(old==newest)newest=Read(new FileInfo(newest.File),name) with {Untouched=newest.Untouched};
                        if(stale && (old==null || old.Untouched))modes.Record(target,name,newest,old,copyMode);
                        written++;
                    }
                    catch(Exception e) when(ReadFailure(e)){complete=false;Error(target,name,failure);}
                }
                if(apply)sidebar.Record(name,view,shown);
                settled.Add(name);
                if(!complete)continue;
                shared++;
                if(raw!=null && written==before)completed![name]=raw;
            }
            if(onlyName==null)
            {
                written+=SyncLayout(targets,recent,sidebar,apply,destination,backup,
                    (target,reason,wait)=>issues.Add(new(target,"",reason,wait)));
                if(apply)sidebar.Finish(targets,groups.Keys,settled);
            }
        }
        finally
        {
            if(apply && modes.Changed)
            {
                try {SaveIndex(ModesFile,modes);modes.Saved();}
                catch(Exception e) when(ReadFailure(e)){Error(destination??targets[0],"","세션 모드 기록을 저장할 수 없습니다.");}
            }
            if(apply && sidebar.Changed)
            {
                try {SaveIndex(SidebarFile,sidebar);sidebar.Saved();}
                catch(Exception e) when(ReadFailure(e)){Error(destination??targets[0],"","보관과 고정 기록을 저장할 수 없습니다.");}
            }
        }
        if(polling && !modes.Changed && !sidebar.Changed)
        {
            try {lastPoll=new(targets.ToArray(),IndexStamp(OriginsFile),IndexStamp(ModesFile),IndexStamp(SidebarFile),
                owners,modes,sidebar,completed!);}
            catch(Exception e) when(ReadFailure(e)){lastPoll=null;}
        }
        return new(total,shared,pending,errors,written,conflicts);
    }

    static JsonObject Load(string path)=>JsonNode.Parse(File.ReadAllBytes(path))?.AsObject() ?? throw new InvalidDataException();
    static JsonObject SharedHistory(JsonObject history)
    {
        // Transfer the links and sidebar labels, never arbitrary per-profile state.
        static JsonObject Entry(JsonObject entry)
        {
            var copy=new JsonObject();
            foreach(var (key,value) in entry)
                if(value is JsonValue && key is "id" or "parent" or "byRewind" or "clearedAt" or
                    "cliSessionId" or "title" or "folder" or "boxAfterAnswer")copy[key]=value.DeepClone();
            return copy;
        }
        var result=new JsonObject();
        if(history["current"] is JsonObject current)result["current"]=Entry(current);
        if(history["left"] is JsonArray left)result["left"]=new JsonArray(left.OfType<JsonObject>().Select(Entry).ToArray());
        return result;
    }
    static void Publish(DesktopProfile target,string name,Card source,Card? old,string backupRoot,bool copyMode,
        CardView view,Dictionary<DesktopProfile,Card> rows)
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
            row["permissionMode"]=source.Mode.Value switch {Selection.Auto=>"auto",Selection.Plan=>"plan",_=>"default"};
            row.Remove("autoChosenInApp");
            row.Remove("modeBeforePlan");
            if(source.Mode.AutoChosen is bool chosen)row["autoChosenInApp"]=chosen;
            if(source.Mode.WasAuto is bool auto)row["modeBeforePlan"]=auto ? "auto" : "default";
        }
        if(old==null || source.Conversation!=old.Conversation)
        {
            // Carry the rewind evidence with the head so a partially completed sync can resume.
            foreach(var field in History)
            {
                row.Remove(field);
                if(field!="clearHistory")Copy(field);
                else if(incoming[field] is JsonObject history)row[field]=SharedHistory(history);
            }
            if(old!=null)
            {
                if(!SameFolder(source,old))
                    foreach(var field in Workspace){row.Remove(field);Copy(field);}
                foreach(var field in Progress)row.Remove(field);
                // An interrupted turn or summary from the replaced conversation is no longer applicable.
                foreach(var field in LocalTurnState)row.Remove(field);
            }
        }
        if(old?.Revision!=source.Revision)
        {
            foreach(var field in Progress)Copy(field);
            if(old==null || source.TitleAt>=old.TitleAt)
                foreach(var field in Title)Copy(field);
        }
        ApplyView(row,view,rows);
        if(!Current(source) || old!=null && !Current(old) || !target.Matches() || !target.Ordinary() ||
            File.Exists(Path.Combine(target.Cards,"deleted_"+name[6..^5])))throw new IOException();
        string backup=Path.Combine(backupRoot,target.Account.ToString("N"));
        if((old?.Archived??false)!=view.Archived)ListArchived(target,name,view.Archived,backup);
        Write(target,name,row,old!=null,backup);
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
                string? saved=Path.Combine(backup,name);
                // One pass can archive many sessions. The first copy of the list is the state before all of them.
                if(File.Exists(saved))saved=name==ArchiveIndex ? null : saved+"."+Guid.NewGuid().ToString("N");
                File.Replace(temp,path,saved);
            }
            else File.Move(temp,path);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
