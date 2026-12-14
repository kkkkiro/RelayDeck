using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace RelayDeck;

// Keep each account's real config directory. Only projects/<project>/<session-id>.jsonl
// gets additional NTFS names. The original name and contents are never replaced.
internal sealed class TranscriptLinks(string root)
{
    internal sealed record Link(string Source,string Alias,string Identity);
    internal readonly record struct Result(int Sessions,int Links,int Skipped);
    readonly string manifest=Path.Combine(root,"session-links.json");
    static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
    static readonly EnumerationOptions Options=new() {IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint};
    static bool FileError(Exception e)=>e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative
    {
        public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WrittenLow,WrittenHigh;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool CreateHardLinkW(string newName,string existingName,IntPtr security);
    static string Extended(string path)=>path.StartsWith(@"\\",StringComparison.Ordinal) ? path : @"\\?\"+path;

    internal static string Identity(string path)
    {
        using var file=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(!GetFileInformationByHandle(file,out var info) || (info.IndexLow==0 && info.IndexHigh==0) ||
            (info.Attributes & (uint)(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
            throw new IOException("세션 파일의 식별자를 확인할 수 없습니다.");
        return $"{info.Volume:X8}-{info.IndexHigh:X8}{info.IndexLow:X8}";
    }
    internal static bool SameFile(string a,string b)
    {
        if(Preferences.Same(a,b))return true;
        try {return Identity(a)==Identity(b);}
        catch(Exception e) when(FileError(e)){return false;}
    }

    static bool Plain(string path)=>!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    static bool SessionName(string file)=>Path.GetExtension(file).Equals(".jsonl",StringComparison.OrdinalIgnoreCase) &&
        Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"D",out var id) && id!=Guid.Empty;
    static string ProjectRoot(string file)=>Path.GetDirectoryName(Path.GetDirectoryName(file))!;
    static string Relative(string file)=>Path.Combine(Path.GetFileName(Path.GetDirectoryName(file))!,Path.GetFileName(file));
    static bool Valid(string file)=>Path.IsPathFullyQualified(file) && SessionName(file) &&
        Paths.Equals(Path.GetFileName(ProjectRoot(file)),"projects") && Paths.Equals(Path.GetFullPath(file),file);
    static bool Ordinary(string file)=>Plain(ProjectRoot(file)) && Plain(Path.GetDirectoryName(file)!) && Plain(file);

    void Save(IEnumerable<Link> links)
    {
        Directory.CreateDirectory(root);
        string temp=manifest+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,JsonSerializer.Serialize(links));
            File.Move(temp,manifest,true);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }

    // A shared link is removed only if the original still exists and both names
    // still refer to the exact file we linked. Replacements and orphaned data survive.
    public Result Sync(IEnumerable<Profile> profiles,bool enabled,bool verify=true)
    {
        var roots=profiles.Select(p=>Path.GetFullPath(Path.Combine(p.Directory,"projects"))).Distinct(Paths).ToArray();
        var active=new HashSet<string>(enabled ? roots : [],Paths);
        var owned=File.Exists(manifest) ? JsonSerializer.Deserialize<List<Link>>(File.ReadAllText(manifest)) ??
            throw new InvalidDataException() : [];
        if(owned.Any(l=>l==null || !Valid(l.Source) || !Valid(l.Alias) || Paths.Equals(l.Source,l.Alias) ||
            !Paths.Equals(Relative(l.Source),Relative(l.Alias))))throw new InvalidDataException();
        var keep=new Dictionary<string,Link>(Paths);
        int skipped=0;
        foreach(var link in owned)
        {
            try
            {
                if(!File.Exists(link.Alias))continue;
                if(active.Contains(ProjectRoot(link.Source)) && active.Contains(ProjectRoot(link.Alias)))
                {keep[link.Alias]=link;continue;}
                if(!Ordinary(link.Source) || !Ordinary(link.Alias) || Identity(link.Source)!=link.Identity ||
                   Identity(link.Alias)!=link.Identity) {skipped++;continue;}
                File.Delete(link.Alias);
            }
            catch(Exception e) when(FileError(e)){keep[link.Alias]=link;skipped++;}
        }
        if(keep.Count!=owned.Count)Save(keep.Values);
        if(!enabled || roots.Length<2)return new(0,keep.Count,skipped);

        // Group by project directory AND file name. Identical IDs in two projects are distinct.
        var sources=new Dictionary<string,string>(Paths);
        var present=new HashSet<string>(Paths);
        var usable=new List<string>();
        foreach(var path in roots)
        {
            try
            {
                if(!Directory.Exists(Path.GetDirectoryName(path))) {skipped++;continue;}
                if(Directory.Exists(path))
                {
                    if(!Plain(path)){skipped++;continue;}
                    foreach(var dir in Directory.EnumerateDirectories(path,"*",Options))
                    {
                        foreach(var file in Directory.EnumerateFiles(dir,"*.jsonl",Options))
                        {
                            if(!SessionName(file))continue;
                            present.Add(file);
                            if(!keep.ContainsKey(file))sources.TryAdd(Relative(file),file);
                        }
                    }
                }
                usable.Add(path);
            }
            catch(Exception e) when(FileError(e)){skipped++;}
        }
        var pending=new List<Link>();
        int complete=0;
        foreach(var (relative,source) in sources)
        {
            string? id=null;
            bool ok=usable.Count==roots.Length;
            foreach(var path in usable)
            {
                string target=Path.Combine(path,relative);
                if(Paths.Equals(target,source))continue;
                try
                {
                    if(present.Contains(target))
                    {
                        if(!verify && keep.TryGetValue(target,out var link) && Paths.Equals(link.Source,source))continue;
                        if(!SameFile(source,target)){skipped++;ok=false;}
                        continue;
                    }
                    id??=Identity(source);
                    pending.Add(new(source,target,id));
                }
                catch(Exception e) when(FileError(e)){skipped++;ok=false;}
            }
            if(ok)complete++;
        }
        if(pending.Count==0)return new(complete,keep.Count,skipped);

        // Journal before adding names. An interrupted sync can be retried or reversed on the next start.
        Save(keep.Values.Concat(pending));
        var failed=new HashSet<string>(Paths);
        foreach(var link in pending)
        {
            try
            {
                var project=Path.GetDirectoryName(link.Alias)!;
                Directory.CreateDirectory(ProjectRoot(link.Alias));
                if(!Plain(ProjectRoot(link.Alias)))throw new IOException();
                Directory.CreateDirectory(project);
                if(!Plain(project) || !Ordinary(link.Source))throw new IOException();
                if(!CreateHardLinkW(Extended(link.Alias),Extended(link.Source),IntPtr.Zero))throw new IOException();
                if(Identity(link.Alias)!=link.Identity)throw new IOException();
                keep[link.Alias]=link;
            }
            catch(Exception e) when(FileError(e)){skipped++;failed.Add(link.Source);}
        }
        if(failed.Count!=0)Save(keep.Values);
        return new(Math.Max(0,complete-failed.Count),keep.Count,skipped);
    }
}
