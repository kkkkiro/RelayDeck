using System.Text.Json;

namespace RelayDeck;

// This index stays in memory. The only file passed to Claude Code is the original transcript.
internal sealed record SessionEntry(Guid Id,string Origin,string FileName,string Folder,DateTimeOffset Updated,string Title)
{
    public bool Missing { get; init; }
    public string Caption => Title!="" ? Title :
        (Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder)) is {Length:>0} project ? project : "대화")+" · "+Id.ToString("D")[..8];
}

internal sealed class SessionCatalog
{
    readonly Dictionary<string,(long Size,DateTime Stamp,SessionEntry Entry)> cache=new(StringComparer.OrdinalIgnoreCase);
    static readonly EnumerationOptions Readable=new() {IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};

    public List<SessionEntry> Scan(IEnumerable<Profile> profiles,CancellationToken token=default)
    {
        HashSet<string> seen=new(StringComparer.OrdinalIgnoreCase);
        List<SessionEntry> found=[];
        foreach(var profile in profiles)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var projects=new DirectoryInfo(Path.Combine(profile.Directory,"projects"));
                if(!projects.Exists)continue;
                foreach(var dir in projects.EnumerateDirectories("*",Readable))
                {
                    try
                    {
                        // Only top-level session files, never subagent transcripts or project files.
                        foreach(var file in dir.EnumerateFiles("*.jsonl",Readable))
                        {
                            token.ThrowIfCancellationRequested();
                            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name),"D",out var id) ||
                               id==Guid.Empty || !seen.Add(file.FullName))continue;
                            try
                            {
                                if(file.Length==0)continue;
                                if(!cache.TryGetValue(file.FullName,out var old) || old.Size!=file.Length || old.Stamp!=file.LastWriteTimeUtc)
                                {
                                    old=(file.Length,file.LastWriteTimeUtc,Read(file,profile.Directory,id));
                                    cache[file.FullName]=old;
                                }
                                found.Add(old.Entry);
                            }
                            catch(Exception e) when(Inaccessible(e)) { }
                        }
                    }
                    catch(Exception e) when(Inaccessible(e)) { }
                }
            }
            catch(Exception e) when(Inaccessible(e)) { }
        }
        foreach(var key in cache.Keys.Where(k=>!seen.Contains(k)).ToArray())cache.Remove(key);
        var missing=found.Select(s=>s.Folder).Distinct(StringComparer.OrdinalIgnoreCase).Where(p=>!Directory.Exists(p))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return found.OrderByDescending(s=>s.Updated).Select(s=>missing.Contains(s.Folder) ? s with {Missing=true} : s).ToList();
    }

    static bool Inaccessible(Exception e)=>e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    // Avoid scanning gigabytes of messages. Read metadata near the start and recent title changes at the end.
    internal static SessionEntry Read(FileInfo file,string origin,Guid id)
    {
        using var stream=file.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        const int chunk=32768;
        var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(chunk);
        string folder="",custom="",title="";
        void Inspect(long offset)
        {
            stream.Position=offset;
            int length=stream.ReadAtLeast(buffer.AsSpan(0,chunk),chunk,throwOnEndOfStream:false);
            int start=0;
            while(start<length)
            {
                int end=Array.IndexOf(buffer,(byte)'\n',start,length-start);
                if(end<0)end=length;
                var line=buffer.AsMemory(start,end-start);
                start=end+1;
                if(line.Span.IndexOf("title"u8)<0 && (folder!="" || line.Span.IndexOf("\"cwd\""u8)<0))continue;
                try
                {
                    using var doc=JsonDocument.Parse(line);
                    var row=doc.RootElement;
                    if(folder=="" && LocalFolder(row.Str("cwd")) is {} cwd)folder=cwd;
                    if(row.Str("type")=="custom-title")custom=Clean(row.Str("customTitle"));
                    if(row.Str("type")=="ai-title")title=Clean(row.Str("aiTitle"));
                }
                catch(JsonException) { } // The first or last line may be partial while a session is running.
            }
        }
        try
        {
            Inspect(0);
            if(stream.Length>chunk)Inspect(stream.Length-chunk);
        }
        finally {System.Buffers.ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
        return new(id,origin,file.FullName,folder,file.LastWriteTimeUtc,custom!="" ? custom : title);
    }

    static string Clean(string text)=>new string(text.Take(140).Select(c=>char.IsControl(c)?' ':c).ToArray()).Trim();
    internal static string? LocalFolder(string path)
    {
        if(path.Length<3 || !char.IsAsciiLetter(path[0]) || path[1]!=':' || !Path.IsPathFullyQualified(path))return null;
        try {return Preferences.Normalize(path);}
        catch(Exception e) when(Inaccessible(e)){return null;}
    }
}
