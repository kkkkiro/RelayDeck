using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelayDeck;

internal sealed partial class DesktopSessions
{
    // These are the only permission-related values that can be copied.
    readonly record struct ModeSettings(Selection Value,bool? AutoChosen,bool? WasAuto)
    {
        public static ModeSettings From(JsonElement row,string mode)
        {
            if(mode is not ("auto" or "plan"))return new(Selection.Manual,null,null);
            bool? chosen=row.Field("autoChosenInApp").ValueKind switch
            {
                JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null
            };
            if(mode=="auto")return new(Selection.Auto,chosen,null);
            return new(Selection.Plan,chosen,row.Str("modeBeforePlan") switch {"auto"=>true,"default"=>false,_=>null});
        }
    }

    // No titles, paths, conversation text, grants or credentials in this file.
    // A null entry means the user took over the copy, even if they later return
    // to the same mode. The originating account never follows its own copies.
    sealed record AppliedMode(Guid Conversation,long Activity,long Turns,long TitleAt,ModeSettings Mode);
    sealed record ModeIndex(int Version,Dictionary<string,AppliedMode?> Entries)
    {
        [JsonIgnore] public bool Changed {get;private set;}
        internal static string Key(DesktopProfile p,string name)=>$"{p.Account:N}/{p.Org:N}/{name[6..^5].ToLowerInvariant()}";
        public void Protect(DesktopProfile p,string name,bool trackedOnly=false)
        {
            if(trackedOnly && Entries.Count==0)return;
            string key=Key(p,name);
            if(Entries.TryGetValue(key,out var previous) ? previous==null : trackedOnly)return;
            Entries[key]=null;
            Changed=true;
        }
        bool Follows(DesktopProfile p,string name,Card card)
        {
            if(!Entries.TryGetValue(Key(p,name),out var previous))
                return card.Mode.Value==Selection.Manual; // legacy hard-coded default
            return previous!=null && previous.Conversation==card.Conversation && previous.Mode==card.Mode &&
                (previous.Activity,previous.Turns,previous.TitleAt)==card.Revision;
        }
        public (Card Newest,bool Agreed) Source(string name,Dictionary<DesktopProfile,Card> rows,Owner? owner)
        {
            foreach(var (profile,card) in rows)
            {
                if(!card.Untouched)continue;
                bool original=owner!=null && owner.Account==profile.Account && owner.Org==profile.Org;
                if(original || !Follows(profile,name,card))rows[profile]=card with {Untouched=false};
            }
            // A copy and its source normally have exactly the same progress.
            var newest=rows.Values.OrderByDescending(r=>r.Revision).ThenBy(r=>r.Untouched).ThenBy(r=>r.Mode.Value)
                .ThenBy(r=>r.Mode.WasAuto).ThenBy(r=>r.Mode.AutoChosen).First();
            // Catching up can make different local choices tie. Don't undo a copy on the verification pass.
            bool agreed=!newest.Untouched && !rows.Values.Any(r=>!r.Untouched && r.Revision==newest.Revision && r.Mode!=newest.Mode);
            return (newest,agreed);
        }
        public void Record(DesktopProfile p,string name,Card source,Card? old,bool copyMode)
        {
            Entries[Key(p,name)]=new(source.Conversation,source.Activity,source.Turns,
                Math.Max(source.TitleAt,old?.TitleAt??0),copyMode ? source.Mode : old!.Mode);
            Changed=true;
        }
        public void Saved()=>Changed=false;
    }

    string ModesFile=>Path.Combine(storageRoot,"DesktopSessionModes.json");
    ModeIndex Modes()
    {
        if(IndexStamp(ModesFile)==null)return new(1,[]);
        var index=JsonSerializer.Deserialize<ModeIndex>(File.ReadAllBytes(ModesFile));
        return index is {Version:1,Entries:not null} ? index : throw new InvalidDataException();
    }

    // A backup restore is a local choice. Undo must also restore the previous
    // tracking state, without rolling back changes to any other account or session.
    public Action ProtectMode(DesktopProfile target,string name)
    {
        if(!IsCard(name))throw new InvalidDataException();
        var modes=Modes();
        var key=ModeIndex.Key(target,name);
        bool existed=modes.Entries.TryGetValue(key,out var prior);
        modes.Protect(target,name);
        if(!modes.Changed)return static ()=>{};
        SaveIndex(ModesFile,modes);
        lastPoll=null;
        return ()=>{
            var current=Modes();
            if(!current.Entries.TryGetValue(key,out var active) || active!=null)throw new InvalidDataException();
            if(existed)current.Entries[key]=prior;
            else current.Entries.Remove(key);
            SaveIndex(ModesFile,current);
            lastPoll=null;
        };
    }

    static (long Length,DateTime Written)? IndexStamp(string path)
    {
        try
        {
            var file=new FileInfo(path);
            var length=file.Length;
            if(file.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
            return (length,file.LastWriteTimeUtc);
        }
        catch(FileNotFoundException) when(!Directory.Exists(path)){return null;}
        catch(DirectoryNotFoundException){return null;}
    }

    void SaveIndex<T>(string path,T index)
    {
        Directory.CreateDirectory(storageRoot);
        if(!DesktopProfile.Plain(storageRoot))throw new IOException();
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(file,index);
            File.Move(temp,path,true);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }
}
