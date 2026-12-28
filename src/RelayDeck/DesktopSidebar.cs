using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RelayDeck;

internal sealed partial class DesktopSessions
{
    // The state every joined account should show. The wait lists name accounts whose own card still has the
    // opposite value, usually because Desktop is open, so an old value is never mistaken for a new choice.
    sealed record CardView(bool Archived,bool Pinned,string ArchiveWaits="",string PinWaits="");
    // Seen has a hash of the last value read from or written to each account, empty if it had none.
    sealed record SharedLayout(JsonNode Value,Dictionary<string,string> Seen);

    // Account, organization and session IDs plus project folders and section names. No titles or conversation text.
    sealed record SidebarIndex(int Version,HashSet<string> Members,Dictionary<string,CardView> Cards,
        Dictionary<string,SharedLayout> Layouts)
    {
        [JsonIgnore] public bool Changed {get;private set;}
        internal static string Key(DesktopProfile p)=>$"{p.Account:N}/{p.Org:N}";
        static string Id(string name)=>name[6..^5].ToLowerInvariant();
        static bool Waiting(string waits,DesktopProfile p)=>waits.Contains(Key(p),StringComparison.Ordinal);
        bool Chosen(DesktopProfile p,string waits)=>Members.Contains(Key(p)) && !Waiting(waits,p);

        public CardView View(string name,Dictionary<DesktopProfile,Card> rows,DesktopProfile[] recent)
        {
            if(!Cards.TryGetValue(Id(name),out var last))
                return new(rows.Values.Any(c=>c.Archived) && !UsedSince(rows.Values),rows[recent.First(rows.ContainsKey)].Pinned);
            // An account that just joined can add its archived sessions, but cannot reopen anyone else's.
            bool archived=rows.Any(r=>r.Value.Archived!=last.Archived && (Chosen(r.Key,last.ArchiveWaits) ||
                r.Value.Archived && !Waiting(last.ArchiveWaits,r.Key))) ? !last.Archived : last.Archived;
            bool pinned=rows.Any(r=>r.Value.Pinned!=last.Pinned && Chosen(r.Key,last.PinWaits)) ? !last.Pinned : last.Pinned;
            return new(archived && !UsedSince(rows.Values),pinned);
        }
        // Two open windows: a conversation continued after the other account archived it must not disappear.
        static bool UsedSince(IEnumerable<Card> rows)
        {
            var archived=rows.Where(c=>c.Archived).ToArray();
            return archived.Length>0 && rows.Any(c=>!c.Archived &&
                c.Activity>archived.Max(a=>Math.Max(a.ArchivedAt,a.Activity)));
        }
        public void Record(string name,CardView view,Dictionary<DesktopProfile,CardView> current)
        {
            string Waits(Func<CardView,bool> value)=>string.Join(',',current.Where(r=>value(r.Value)!=value(view))
                .Select(r=>Key(r.Key)).Order(StringComparer.Ordinal));
            var entry=new CardView(view.Archived,view.Pinned,Waits(v=>v.Archived),Waits(v=>v.Pinned));
            if(Cards.TryGetValue(Id(name),out var old) && old==entry)return;
            Cards[Id(name)]=entry;
            Changed=true;
        }
        public void Remember(string field,JsonNode value,Dictionary<string,string> seen)
        {
            if(Layouts.TryGetValue(field,out var old) && Hash(old.Value)==Hash(value) &&
                old.Seen.Count==seen.Count && !old.Seen.Except(seen).Any())return;
            Layouts[field]=new(value.DeepClone(),seen);
            Changed=true;
        }
        // After a complete pass. A session skipped while an account was joining starts over next time.
        public void Finish(IEnumerable<DesktopProfile> targets,IEnumerable<string> present,IEnumerable<string> settled)
        {
            var members=targets.Select(Key).ToHashSet(StringComparer.Ordinal);
            var keep=(members.IsSubsetOf(Members) ? present : settled).Select(Id).ToHashSet(StringComparer.Ordinal);
            foreach(var id in Cards.Keys.Where(k=>!keep.Contains(k)).ToArray()){Cards.Remove(id);Changed=true;}
            if(members.SetEquals(Members))return;
            Members.Clear();
            Members.UnionWith(members);
            Changed=true;
        }
        public void Saved()=>Changed=false;
    }

    string SidebarFile=>Path.Combine(storageRoot,"DesktopSidebar.json");
    SidebarIndex Sidebar()
    {
        if(IndexStamp(SidebarFile)==null)return new(1,[],[],[]);
        try
        {
            var index=JsonSerializer.Deserialize<SidebarIndex>(File.ReadAllBytes(SidebarFile));
            if(index is {Version:1,Members:not null,Cards:not null,Layouts:not null} && index.Cards.Values.All(c=>c is
                {ArchiveWaits:not null,PinWaits:not null}) && index.Layouts.Values.All(l=>l is {Value:not null,Seen:not null}))
                return index;
        }
        catch(JsonException) { }
        // Unlike ownership this only orders the list, so a damaged file starts over as a first merge.
        return new(1,[],[],[]);
    }

    static string LayoutPath(DesktopProfile p)=>Path.Combine(p.Data,"claude_desktop_config.json");
    // The open account first, then the one whose settings Desktop saved last.
    static DesktopProfile[] Recent(IEnumerable<DesktopProfile> targets)
    {
        static DateTime Saved(DesktopProfile p)
        {
            try {return File.GetLastWriteTimeUtc(LayoutPath(p));}
            catch(Exception e) when(DesktopProfile.FileError(e)){return DateTime.MinValue;}
        }
        return targets.Select(p=>(Profile:p,p.Open,At:Saved(p))).OrderByDescending(p=>p.Open).ThenByDescending(p=>p.At)
            .Select(p=>p.Profile).ToArray();
    }

    static bool Flag(JsonObject row,string field)=>row[field] is JsonValue value && value.TryGetValue(out bool set) && set;
    static void ApplyView(JsonObject row,CardView view,Dictionary<DesktopProfile,Card> rows)
    {
        if(Flag(row,"isStarred")!=view.Pinned)row["isStarred"]=view.Pinned;
        if(Flag(row,"isArchived")==view.Archived)return;
        row["isArchived"]=view.Archived;
        row.Remove("archiveSetAtMs");
        if(view.Archived)
        {
            long at=rows.Values.Where(c=>c.Archived).Select(c=>c.ArchivedAt).DefaultIfEmpty().Max();
            if(at>0)row["archiveSetAtMs"]=at;
        }
        else if(rows.Values.Where(c=>!c.Archived).MaxBy(c=>c.FocusedAt) is {} source)
        {
            var incoming=Load(source.File);
            foreach(var field in ArchiveHold)
                if(incoming[field] is {} value)row[field]=value.DeepClone();
        }
    }

    // Desktop skips the cards listed here at startup, so the list has to change together with the card.
    // It goes first: a card that could not be saved afterwards still differs and is retried.
    const string ArchiveIndex="archived-sessions.idx";
    static void ListArchived(DesktopProfile target,string name,bool archived,string backup)
    {
        var path=Path.Combine(target.Cards,ArchiveIndex);
        if(!File.Exists(path))return;
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        var info=Load(path);
        if(info["v"]?.GetValue<int>()!=1 || info["archived"] is not JsonArray list)throw new InvalidDataException();
        var ids=list.Select(v=>v!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var key=Path.GetFileNameWithoutExtension(name);
        if(!(archived ? ids.Add(key) : ids.Remove(key)))return;
        info["archived"]=new JsonArray(ids.Order(StringComparer.Ordinal).Select(id=>(JsonNode)JsonValue.Create(id)!).ToArray());
        Write(target,ArchiveIndex,info,true,backup);
    }

    // Project order and sections are Desktop settings, not session records. Everything else in that file,
    // including MCP servers, stays with its account and is never copied or backed up elsewhere.
    internal const string LayoutBackup="sidebar-layout.json";
    const string OrderField="code-projects-order",SectionField="dframe-code-sections";
    static readonly string[] LayoutFields=[OrderField,SectionField];
    static readonly JsonSerializerOptions LayoutFormat=new(){WriteIndented=true,Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    sealed record LayoutCard(long Size,DateTime Stamp,JsonNode?[] Values);
    readonly Dictionary<string,LayoutCard> layoutCache=new(StringComparer.OrdinalIgnoreCase);
    static string Hash(JsonNode value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToJsonString())))[..32];
    static string OrderKey(DesktopProfile p)=>$"{OrderField}.{p.Account:D}";
    static string SectionKey(DesktopProfile p)=>$"{p.Account:D}/{p.Org:D}";

    LayoutCard? ReadLayout(DesktopProfile p)
    {
        var f=new FileInfo(LayoutPath(p));
        if(!f.Exists)return null;
        // A leftover journal has changes Desktop has not applied to this file yet.
        if(f.Length is <=0 or >16777216 || f.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            File.Exists(f.FullName+".journal"))throw new InvalidDataException();
        if(layoutCache.TryGetValue(f.FullName,out var old) && old.Size==f.Length && old.Stamp==f.LastWriteTimeUtc)return old;
        using var stream=f.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(JsonNode.Parse(stream) is not JsonObject root || root["preferences"] is not JsonObject preferences)return null;
        var saved=preferences["epitaxyPrefs"] as JsonObject;
        return layoutCache[f.FullName]=new(f.Length,f.LastWriteTimeUtc,
        [
            saved?[OrderKey(p)] is JsonArray {Count:>0} order && order.All(v=>v?.GetValueKind()==JsonValueKind.String) ? order : null,
            saved?[SectionField] is JsonObject all && all[SectionKey(p)] is JsonObject view && view["sections"] is JsonArray {Count:>0} ? view : null
        ]);
    }

    // A failure here leaves the old order in place and is listed in session management.
    // It must not stop an account whose conversations are in sync from opening.
    int SyncLayout(List<DesktopProfile> targets,DesktopProfile[] recent,SidebarIndex index,bool apply,
        DesktopProfile? destination,string backup,Action<DesktopProfile,string,bool> issue)
    {
        var files=new Dictionary<DesktopProfile,LayoutCard>();
        foreach(var p in targets)
        {
            try {if(ReadLayout(p) is {} file)files[p]=file;}
            catch(Exception e) when(ReadFailure(e)){issue(p,"사이드바 구성을 읽을 수 없어 맞추지 않았습니다.",false);}
        }
        var agreed=new JsonNode?[LayoutFields.Length];
        var updates=new Dictionary<DesktopProfile,JsonNode?[]>();
        var waiting=new HashSet<DesktopProfile>();
        for(int i=0;i<LayoutFields.Length;i++)
        {
            index.Layouts.TryGetValue(LayoutFields[i],out var last);
            // Follow the account that changed its own value since the last pass, the most recently used one if
            // several did. A new account's defaults are not a change.
            var source=recent.FirstOrDefault(p=>files.TryGetValue(p,out var file) && file.Values[i] is {} value &&
                (last==null || last.Seen.TryGetValue(SidebarIndex.Key(p),out var seen) && seen!="" && seen!=Hash(value)));
            if((agreed[i]=source==null ? last?.Value : files[source].Values[i]) is not {} next)continue;
            foreach(var (p,file) in files)
            {
                if(destination!=null && p!=destination || file.Values[i] is {} value && Hash(value)==Hash(next))continue;
                if(!apply || p.Open){waiting.Add(p);continue;}
                if(!updates.TryGetValue(p,out var values))updates[p]=values=new JsonNode?[LayoutFields.Length];
                values[i]=next;
            }
        }
        foreach(var p in waiting)issue(p,p.Open ? "Desktop 종료 후 사이드바 구성을 맞춥니다." : "사이드바 구성을 맞춥니다.",true);
        int written=0;
        foreach(var (p,values) in updates.ToArray())
        {
            try {PublishLayout(p,files[p],values,backup);written++;}
            catch(Exception e) when(ReadFailure(e))
            {
                updates.Remove(p);
                issue(p,"사이드바 구성을 저장할 수 없습니다. 접근 권한을 확인한 뒤 다시 시도하세요.",false);
            }
        }
        if(!apply)return 0;
        for(int i=0;i<LayoutFields.Length;i++)
        {
            if(agreed[i] is not {} value)continue;
            var seen=new Dictionary<string,string>();
            foreach(var p in targets)
            {
                string key=SidebarIndex.Key(p);
                if(files.TryGetValue(p,out var file))
                    seen[key]=(updates.GetValueOrDefault(p)?[i] ?? file.Values[i]) is {} current ? Hash(current) : "";
                else if(index.Layouts.TryGetValue(LayoutFields[i],out var last) && last.Seen.TryGetValue(key,out var before))seen[key]=before;
            }
            index.Remember(LayoutFields[i],value,seen);
        }
        return written;
    }

    static void PublishLayout(DesktopProfile target,LayoutCard old,JsonNode?[] values,string backupRoot)
    {
        var path=LayoutPath(target);
        var root=Load(path);
        var preferences=root["preferences"]!.AsObject();
        var saved=(preferences["epitaxyPrefs"]??=new JsonObject()).AsObject();
        var previous=new JsonObject();
        if(values[0] is {} order)
        {
            previous[OrderKey(target)]=saved[OrderKey(target)]?.DeepClone();
            saved[OrderKey(target)]=order.DeepClone();
        }
        if(values[1] is {} sections)
        {
            var all=(saved[SectionField]??=new JsonObject()).AsObject();
            previous[SectionField]=new JsonObject{[SectionKey(target)]=all[SectionKey(target)]?.DeepClone()};
            all[SectionKey(target)]=sections.DeepClone();
        }
        void Verify()
        {
            if(target.Open || new FileInfo(path) is not {Exists:true} f || f.Length!=old.Size || f.LastWriteTimeUtc!=old.Stamp ||
                !target.Matches() || !target.Ordinary())throw new IOException();
        }
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Verify();
            string backup=Directory.CreateDirectory(Path.Combine(backupRoot,target.Account.ToString("N"))).FullName;
            using(var file=new FileStream(Path.Combine(backup,LayoutBackup),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(file,previous,LayoutFormat);
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(file,root,LayoutFormat);
            Verify();
            File.Replace(temp,path,null);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
