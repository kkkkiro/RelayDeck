namespace RelayDeck;

internal sealed partial class DesktopSessions
{
    // Only a background sidebar poll can reuse a completed group. Every scan
    // still checks the profiles, enumerates cards and processes deletion markers
    // and membership exclusions before consulting these snapshots.
    sealed record Poll(DesktopProfile[] Targets,(long,DateTime)? OriginsStamp,(long,DateTime)? ModesStamp,
        (long,DateTime)? SidebarStamp,Dictionary<string,Owner> Owners,ModeIndex Modes,SidebarIndex Sidebar,Dictionary<string,Card[]> Completed)
    {
        public bool Matches(List<DesktopProfile> targets,string origins,string modes,string sidebar)=>
            Targets.SequenceEqual(targets) && OriginsStamp==IndexStamp(origins) && ModesStamp==IndexStamp(modes) &&
            SidebarStamp==IndexStamp(sidebar);
    }
    Poll? lastPoll;
    internal int ReusedGroups {get;private set;}

    sealed class Scan
    {
        public readonly Dictionary<string,Dictionary<DesktopProfile,Card>> Groups=new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Excluded=new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Deleted=new(StringComparer.OrdinalIgnoreCase);
    }

    bool ReadGroups(List<DesktopProfile> targets,Scan scan,string? onlyName,CancellationToken token,
        Action<DesktopProfile,string,string> error)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var target in targets)
        {
            try
            {
                if(!target.Ordinary() || !target.Matches())throw new InvalidDataException();
                foreach(var file in new DirectoryInfo(target.Cards).EnumerateFiles())
                {
                    token.ThrowIfCancellationRequested();
                    var name=file.Name;
                    if(name.StartsWith("deleted_",StringComparison.Ordinal))
                    {
                        var removed="local_"+name[8..]+".json";
                        if(onlyName==null || removed.Equals(onlyName,StringComparison.OrdinalIgnoreCase))scan.Deleted.Add(removed);
                        continue;
                    }
                    if(name.StartsWith(HiddenPrefix,StringComparison.Ordinal) && name.EndsWith(".saved",StringComparison.Ordinal))
                        name="local_"+name[HiddenPrefix.Length..^6]+".json";
                    if(!IsCard(name) || onlyName!=null && !name.Equals(onlyName,StringComparison.OrdinalIgnoreCase))continue;
                    try
                    {
                        seen.Add(file.FullName);
                        var card=Read(file,name);
                        if(!scan.Groups.TryGetValue(name,out var rows))scan.Groups[name]=rows=[];
                        if(!rows.TryAdd(target,card))
                        {
                            error(target,name,"숨긴 세션과 표시 중인 세션이 중복됩니다.");
                            scan.Excluded.Add(name);
                        }
                    }
                    catch(Exception e) when(ReadFailure(e))
                    {
                        error(target,name,"세션 파일을 읽을 수 없거나 형식이 올바르지 않습니다.");
                        scan.Excluded.Add(name);
                    }
                }
            }
            // An unreadable profile may have deletion markers. Don't publish a partial scan.
            catch(Exception e) when(ReadFailure(e))
            {
                error(target,"","Desktop 로그인 계정과 조직 또는 세션 폴더 접근 권한을 확인하세요.");
                return false;
            }
        }
        foreach(var path in cache.Keys.Where(k=>!seen.Contains(k)).ToArray())cache.Remove(path);
        return true;
    }
}
