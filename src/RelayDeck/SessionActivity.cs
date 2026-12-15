using System.Diagnostics;
using System.Text.Json;

namespace RelayDeck;

internal static class SessionActivity
{
    internal readonly record struct Detected(bool Desktop,bool Working,bool Sdk);

    // A marker identifies a config folder, not the account billed by the service.
    public static string OtherSdkFolders(Profile[] profiles,HashSet<string> open)
    {
        if(open.Count==0)return "";
        return string.Join(", ",profiles.Where(p=>!open.Contains(p.Directory) &&
            Discover([p]).Any(s=>s.Sdk && s.Working)).Select(p=>p.Label));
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
            bool desktop=item.Str("entrypoint")=="claude-desktop";
            return new(desktop,item.Str("status") is "busy" or "working" or "running" or "waiting",
                item.Str("entrypoint")=="sdk-cli");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
}
