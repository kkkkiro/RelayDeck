using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RelayDeck;

internal class RunningTerminal
{
    public int Pid { get; set; }
    public long StartUtc { get; set; }
    public string RunningProfile { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public Guid ResumedId { get; set; }

    public void Track(Process proc, Profile profile)
    {
        Pid=proc.Id;
        try {StartUtc=proc.StartTime.ToUniversalTime().Ticks;} catch {StartUtc=0;}
        RunningProfile=profile.Directory;
    }
    public bool Running(bool requireVerifiedStart=false)
    {
        if(Pid<=0 || (requireVerifiedStart && StartUtc<=0)) return false;
        try
        {
            using var p=Process.GetProcessById(Pid);
            return !p.HasExited && (StartUtc==0 || p.StartTime.ToUniversalTime().Ticks==StartUtc);
        }
        catch(ArgumentException){return false;}
        catch(InvalidOperationException){return false;}
        // Retain the duplicate launch guard on access errors, but never display an unverified PID.
        catch(System.ComponentModel.Win32Exception){return !requireVerifiedStart;}
    }
}

// The dashboard remembers where a transcript lives. Only Claude Code writes the transcript.
internal sealed class Conversation : RunningTerminal
{
    public string Folder { get; set; } = "";
    public string Origin { get; set; } = "";
    public string FileName { get; set; } = "";
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Short => Id.ToString("D")[..8];

    public bool Locate()
    {
        if(FileName.Length==0)
        {
            var paths=Find(Origin,Id).Take(2).ToList();
            if(paths.Count==1)FileName=paths[0];
        }
        return FileName.Length>0 && Path.IsPathFullyQualified(FileName) &&
            string.Equals(Path.GetFileName(FileName),Id.ToString("D")+".jsonl",StringComparison.OrdinalIgnoreCase) &&
            File.Exists(FileName);
    }
    public string[] Arguments(bool create)
    {
        if(Running())throw new InvalidOperationException("이 세션을 실행 중인 터미널에서 /exit로 종료해 주세요.");
        if(create && FileName.Length==0)return ["--session-id",Id.ToString("D")];
        if(!Locate())throw new FileNotFoundException("원본 세션 파일을 찾을 수 없습니다. 다른 세션을 선택하거나 새 대화를 시작하세요.");
        if(!HasMessages(FileName))throw new InvalidDataException("이어갈 메시지가 없습니다. 새 대화를 시작하세요.");
        return ["--resume",FileName];
    }
    public static bool HasMessages(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        using var reader=new StreamReader(stream);
        while(reader.ReadLine() is { } line)
        {
            if(!line.Contains("\"user\"",StringComparison.Ordinal) && !line.Contains("\"assistant\"",StringComparison.Ordinal))continue;
            try
            {
                using var item=JsonDocument.Parse(line);
                if(item.RootElement.Str("type") is "user" or "assistant")return true;
            }
            catch(JsonException){ }
        }
        return false;
    }

    static readonly EnumerationOptions Readable = new() { IgnoreInaccessible=true,RecurseSubdirectories=false,AttributesToSkip=FileAttributes.ReparsePoint };
    public static IEnumerable<string> Find(string config, Guid id)
    {
        var projects=Path.Combine(config,"projects");
        if(!Directory.Exists(projects))yield break;
        foreach(var dir in Directory.EnumerateDirectories(projects,"*",Readable))
        {
            var candidate=Path.Combine(dir,id.ToString("D")+".jsonl");
            if(File.Exists(candidate))yield return candidate;
        }
    }
    static string? ProjectFolder(string config,string folder)
    {
        var project=Regex.Replace(Preferences.Normalize(folder),"[^a-zA-Z0-9]","-");
        return project.Length>200 ? null : Path.Combine(config,"projects",project);
    }
    public static List<FileInfo> Recent(string config,string folder,Func<FileInfo,bool>? eligible=null)
    {
        var dir=ProjectFolder(config,folder);
        if(dir==null || !Directory.Exists(dir))return [];
        return new DirectoryInfo(dir).EnumerateFiles("*.jsonl",Readable)
            .Where(f=>f.Length>0 && Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name),"D",out _))
            .OrderByDescending(f=>f.LastWriteTimeUtc).Where(f=>eligible==null || eligible(f)).Take(40).ToList();
    }

    // Selecting a different account in the attach dialog cannot authorize an
    // arbitrary transcript outside the selected profile's project directory.
    internal static bool InProjects(Profile profile,string path)
    {
        if(!Path.IsPathFullyQualified(path))return false;
        try
        {
            var dir=Path.GetDirectoryName(Path.GetFullPath(path));
            return dir!=null && Path.GetDirectoryName(dir) is {} parent &&
                Preferences.Same(parent,Path.Combine(profile.Directory,"projects")) &&
                (!File.Exists(path) || (DesktopProfile.Plain(profile.Directory) && DesktopProfile.Plain(parent) &&
                    DesktopProfile.Plain(dir) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)));
        }
        catch(Exception e) when(DesktopProfile.FileError(e)){return false;}
    }

    // A Desktop hard link can look like an ordinary local transcript in projects/.
    // Restrict both the picker and the final launch to this account's own files.
    internal static bool AccountOnly(Preferences settings,Profile profile,FileInfo file)
    {
        if(settings.MergeTerminal(profile) || !settings.Profiles.Contains(profile) ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name),"D",out var id) ||
            settings.Conversations.Any(c=>c.Id==id && (c.Running() || !Preferences.Same(c.Origin,profile.Directory))) ||
            settings.Independent.Any(t=>t.ResumedId==id && t.Running()) ||
            ProjectFolder(profile.Directory,settings.Folder) is not {} dir ||
            !Preferences.Same(file.FullName,Path.Combine(dir,id+".jsonl")))return false;
        try
        {
            return DesktopProfile.Plain(profile.Directory) && DesktopProfile.Plain(Path.GetDirectoryName(dir)!) &&
                DesktopProfile.Plain(dir) && DesktopTranscripts.SingleLink(file.FullName);
        }
        catch(Exception e) when(DesktopProfile.FileError(e)){return false;}
    }
}
