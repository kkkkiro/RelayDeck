using System.Text.Json;

namespace RelayDeck;

// Metadata is read only for the optional attachment dialog. Sharing does not parse messages.
internal sealed record SessionEntry(Guid Id,string Folder,string Title)
{
    public string Caption => Title!="" ? Title :
        (Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder)) is {Length:>0} project ? project : "대화")+" · "+Id.ToString("D")[..8];
}

internal static class SessionCatalog
{
    static bool Inaccessible(Exception e)=>e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    // Avoid scanning gigabytes of messages. Read metadata near the start and recent title changes at the end.
    internal static SessionEntry Read(FileInfo file,Guid id)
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
        return new(id,folder,custom!="" ? custom : title);
    }

    static string Clean(string text)=>new string(text.Take(140).Select(c=>char.IsControl(c)?' ':c).ToArray()).Trim();
    internal static string? LocalFolder(string path)
    {
        if(path.Length<3 || !char.IsAsciiLetter(path[0]) || path[1]!=':' || !Path.IsPathFullyQualified(path))return null;
        try {return Preferences.Normalize(path);}
        catch(Exception e) when(Inaccessible(e)){return null;}
    }
}
