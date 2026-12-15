using System.Diagnostics;
using System.Text.Json;

namespace RelayDeck;

internal static class SessionActivity
{
    internal readonly record struct Detected(int Pid,bool Desktop,bool Working,bool Sdk,bool Terminal);

    // A marker identifies a config folder, not the account billed by the service.
    public static (Dictionary<int,string> Terminals,string OtherSdk) Scan(Profile[] profiles,HashSet<string> open)
    {
        var terminals=new Dictionary<int,string>();
        List<string> other=[];
        foreach(var profile in profiles)
        {
            var markers=Discover([profile]);
            if(open.Count!=0 && !open.Contains(profile.Directory) && markers.Any(m=>m.Sdk && m.Working))
                other.Add(profile.Label);
            foreach(var m in markers)
            {
                // Conflicting folders or a non-CLI marker for this PID cannot establish a terminal owner.
                if(!m.Terminal || !terminals.TryAdd(m.Pid,profile.Directory))terminals[m.Pid]="";
            }
        }
        return (terminals,string.Join(", ",other));
    }

    internal static HashSet<string> TerminalOwners(Preferences settings,Dictionary<int,string> markers)
    {
        var owners=new Dictionary<int,string>(markers);
        // The active account of a resumed session may differ from the creator of the transcript.
        foreach(var terminal in settings.Conversations.Concat<RunningTerminal>(settings.Independent))
        {
            if(terminal.Pid<=0 || string.IsNullOrEmpty(terminal.RunningProfile))continue;
            if(terminal.Running(requireVerifiedStart:true))owners[terminal.Pid]=terminal.RunningProfile;
        }
        return owners.Values.Where(folder=>folder.Length!=0).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // Markers help warn before shutdown. Their directory does not identify a Desktop account.
    public static List<Detected> Discover(IEnumerable<Profile> profiles)
    {
        List<Detected> found=[];
        foreach(var profile in profiles)
        {
            try
            {
                var dir=new DirectoryInfo(Path.Combine(profile.Directory,"sessions"));
                if(!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                foreach(var file in dir.EnumerateFiles("*.json"))
                {
                    if(!int.TryParse(Path.GetFileNameWithoutExtension(file.Name),out int pid) || pid<=0)continue;
                    if(ReadMarker(file,pid) is {} session)found.Add(session);
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return found;
    }

    static Detected? ReadMarker(FileInfo file,int pid)
    {
        try
        {
            if(file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length is <=0 or >65536)return null;
            using var input=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var doc=JsonDocument.Parse(input);
            var item=doc.RootElement;
            // Claude Code on Windows records the process creation time as a decimal FILETIME.
            // Ignore stale PID files, non-interactive SDK/usage requests and unknown formats.
            if(item.Str("kind")!="interactive" || item.Field("pid") is not {ValueKind:JsonValueKind.Number} number ||
               !number.TryGetInt32(out int id) || id!=pid || !long.TryParse(item.Str("procStart"),out long start))return null;
            using var process=Process.GetProcessById(pid);
            if(process.HasExited || process.StartTime.ToFileTimeUtc()!=start)return null;
            string entry=item.Str("entrypoint");
            bool terminal=entry=="cli" && item.Str("parentSessionId")=="" && item.Str("agentId")=="" &&
                item.Field("isSidechain").ValueKind!=JsonValueKind.True;
            return new(pid,entry=="claude-desktop",item.Str("status") is "busy" or "working" or "running" or "waiting",
                entry=="sdk-cli",terminal);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
}
