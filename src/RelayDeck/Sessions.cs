using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RelayDeck;

internal class RunningTerminal
{
    public int Pid { get; set; }
    public long StartUtc { get; set; }
    public string RunningProfile { get; set; } = "";

    public void Track(Process proc, Profile profile)
    {
        Pid=proc.Id;
        try {StartUtc=proc.StartTime.ToUniversalTime().Ticks;} catch {StartUtc=0;}
        RunningProfile=profile.Directory;
    }
    public bool Running()
    {
        if(Pid<=0) return false;
        try
        {
            using var p=Process.GetProcessById(Pid);
            return !p.HasExited && (StartUtc==0 || p.StartTime.ToUniversalTime().Ticks==StartUtc);
        }
        catch(ArgumentException){return false;}
        catch(InvalidOperationException){return false;}
        catch(System.ComponentModel.Win32Exception){return true;}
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
        if(create && FileName.Length==0 && !Running())return ["--session-id",Id.ToString("D")];
        ValidateResume();
        return ["--resume",FileName];
    }
    void ValidateResume()
    {
        if(Running())throw new InvalidOperationException("이 세션을 실행 중인 터미널에서 /exit로 종료해 주세요.");
        if(!Locate())throw new FileNotFoundException("원본 세션 파일을 찾을 수 없습니다. 다른 세션을 선택하거나 새 대화를 시작하세요.");
        if(!HasMessages(FileName))throw new InvalidDataException("이어갈 메시지가 없습니다. 새 공유 대화를 선택하세요.");
    }
    public void ValidateDesktopResume(Profile profile)
    {
        ValidateResume();
        // Desktop accepts only an ID, so never let an unrelated file with that ID win.
        var files=Find(profile.Directory,Id).Take(2).ToArray();
        if(files.Length!=1 || !TranscriptLinks.SameFile(files[0],FileName))
            throw new InvalidOperationException("선택한 계정에서 같은 세션을 확인할 수 없습니다. 원본 계정에서 열거나 세션 공유 상태를 확인하세요.");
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
    public static List<FileInfo> Recent(string config,string folder)
    {
        if(!Directory.Exists(folder))
        {
            var projects=new DirectoryInfo(Path.Combine(config,"projects"));
            if(!projects.Exists)return [];
            return projects.EnumerateDirectories("*",Readable).SelectMany(d=>d.EnumerateFiles("*.jsonl",Readable))
                .Where(f=>f.Length>0 && Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name),"D",out _))
                .OrderByDescending(f=>f.LastWriteTimeUtc).Take(40).ToList();
        }
        var project=Regex.Replace(Preferences.Normalize(folder),"[^a-zA-Z0-9]","-");
        if(project.Length>200)return [];
        var dir=Path.Combine(config,"projects",project);
        if(!Directory.Exists(dir))return [];
        return new DirectoryInfo(dir).EnumerateFiles("*.jsonl",Readable)
            .Where(f=>f.Length>0 && Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name),"D",out _))
            .OrderByDescending(f=>f.LastWriteTimeUtc).Take(40).ToList();
    }
}
