using System.Globalization;

namespace RelayDeck;

// The log format cannot carry account names, session identifiers, URLs or exception text.
internal static class DiagnosticsLog
{
    const int MaxSize=128*1024;
    static readonly object Gate=new();
    static bool Allowed(string area,string code)=>
        area is "desktop" or "usage" or "update" or "backup" or "settings" or "tray" or "terminal" or "orca" &&
        code is "conflict" or "failed" or "rollback" or "recovered" or "check-failed" or "blocked"
            or "restore" or "undo" or "pruned" or "retry" or "launch-failed" or "unavailable" or "switched" or "switch-none" or "switch-failed";

    static bool Safe(string file)
    {
        try
        {
            return !File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint) &&
                new FileInfo(file).Length<=MaxSize+128 && DesktopTranscripts.SingleLink(file);
        }
        catch(FileNotFoundException){return true;}
    }

    internal static void Record(string root,string area,string code)
    {
        if(!Allowed(area,code))return;
        try
        {
            lock(Gate)
            {
                Directory.CreateDirectory(root);
                var path=Path.Combine(root,"diagnostics.log");
                if(!DesktopProfile.Plain(root) || !Safe(path))return;
                if(File.Exists(path) && new FileInfo(path).Length>=MaxSize)
                    File.Move(path,path+".previous",true);
                string stamp=DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture);
                File.AppendAllText(path,$"{stamp} {area} {code}\n");
            }
        }
        catch(Exception e) when(DesktopProfile.FileError(e)) { }
    }

    internal static string Read(string root)
    {
        lock(Gate)
        {
            if(!DesktopProfile.Plain(root))return "";
            var path=Path.Combine(root,"diagnostics.log");
            var lines=new List<string>();
            foreach(string file in new[]{path+".previous",path})
            {
                if(!File.Exists(file) || !Safe(file))continue;
                foreach(string line in File.ReadLines(file))
                {
                    if(line.Split(' ') is [var stamp,var area,var code] && Allowed(area,code) &&
                        DateTime.TryParseExact(stamp,"yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal,out _))lines.Add(line);
                }
            }
            return string.Join(Environment.NewLine,lines.TakeLast(250).Reverse());
        }
    }
}
