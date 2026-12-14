using System.Diagnostics;
using System.Text.Json;

namespace RelayDeck;

internal readonly record struct SessionActivity(int Total, int Desktop)
{
    internal readonly record struct Detected(int Pid, string RunningProfile, bool Desktop,bool Working=false);

    // External sessions are for display only. Never attach, resume or send input to these processes.
    public static List<Detected> Discover(IEnumerable<Profile> profiles,List<DesktopProfile>? desktops=null)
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
                    if(ReadMarker(file,pid,profile.Directory,desktops) is {} session)found.Add(session);
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return found;
    }

    static Detected? ReadMarker(FileInfo file,int pid,string directory,List<DesktopProfile>? desktops)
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
            bool desktop=item.Str("entrypoint")=="claude-desktop";
            if(desktop && desktops is {Count:>0} && process.MainModule?.FileName is {} path)
            {
                var owner=desktops.FirstOrDefault(d=>path.StartsWith(Path.Combine(d.Data,"claude-code")+Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase));
                if(owner!=null)directory=owner.Config;
            }
            return new(pid,directory,desktop,item.Str("status") is "busy" or "working" or "running" or "waiting");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    public static Dictionary<string,SessionActivity> Count(Preferences settings,IEnumerable<Detected> discovered)
    {
        var counts=new Dictionary<string,SessionActivity>(StringComparer.OrdinalIgnoreCase);
        HashSet<int> seen=[];
        void Add(int pid,string directory,bool desktop)
        {
            if(string.IsNullOrEmpty(directory) || !seen.Add(pid))return;
            var old=counts.GetValueOrDefault(directory);
            counts[directory]=new(old.Total+1,old.Desktop+(desktop?1:0));
        }
        // A resumed conversation can be running under a different profile from its original owner.
        foreach(var terminal in settings.Independent.Concat(settings.Conversations))
            if(terminal.Running())Add(terminal.Pid,terminal.RunningProfile,false);
        foreach(var external in discovered)Add(external.Pid,external.RunningProfile,external.Desktop);
        return counts;
    }
}
