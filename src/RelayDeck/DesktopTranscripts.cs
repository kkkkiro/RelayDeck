using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelayDeck;

// CLAUDE_CONFIG_DIR also selects projects/. Give a saved Desktop conversation
// another NTFS name, never a second writable copy or a shared settings directory.
internal sealed class DesktopTranscripts
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative
    {
        public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WrittenLow,WrittenHigh;
        public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool CreateHardLinkW(string newName,string existingName,IntPtr security);
    static string Extended(string path)=>path.StartsWith(@"\\") ? path : @"\\?\"+path;
    static FileInfoNative Inspect(string path)
    {
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        using var file=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(!GetFileInformationByHandle(file,out var info) || (info.IndexHigh==0 && info.IndexLow==0) ||
            (info.Attributes & (uint)(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw new IOException();
        return info;
    }
    internal static bool SingleLink(string path)=>Inspect(path).Links==1;
    static (uint,uint,uint) Identity(string path)
    {
        var info=Inspect(path);
        return (info.Volume,info.IndexHigh,info.IndexLow);
    }

    readonly Dictionary<Guid,List<string>> paths=[];
    static string Projects(DesktopProfile p)=>Path.Combine(p.Config,"projects");
    public DesktopTranscripts(IEnumerable<DesktopProfile> accounts,CancellationToken token)
    {
        foreach(var account in accounts)
        {
            var projects=Projects(account);
            if(!DesktopProfile.Plain(account.Config))throw new IOException();
            if(!Directory.Exists(projects))continue;
            if(!DesktopProfile.Plain(projects))throw new IOException();
            foreach(var dir in Directory.EnumerateDirectories(projects))
            {
                token.ThrowIfCancellationRequested();
                if(!DesktopProfile.Plain(dir))continue;
                foreach(var path in Directory.EnumerateFiles(dir,"*.jsonl"))
                {
                    if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"D",out var id))continue;
                    if(!paths.TryGetValue(id,out var entries))paths[id]=entries=[];
                    entries.Add(path);
                }
            }
        }
    }

    // Old/empty cards can have no local transcript. Never invent one, overwrite
    // a distinct history, or choose between ambiguous project directories.
    public sealed record Transcript(string Source,string Project,(uint,uint,uint) FileId);
    public Transcript? Resolve(Guid id,string cwd,bool requireProject=false)
    {
        if(!paths.TryGetValue(id,out var entries))return null;
        static string Project(string path)=>Path.GetFileName(Path.GetDirectoryName(path))!;
        string project=Project(entries[0]);
        if(requireProject || entries.Any(path=>!project.Equals(Project(path),StringComparison.OrdinalIgnoreCase)))
        {
            if(!Path.IsPathFullyQualified(cwd))throw new InvalidDataException();
            project=System.Text.RegularExpressions.Regex.Replace(Preferences.Normalize(cwd),"[^a-zA-Z0-9]","-");
            entries=entries.Where(p=>project.Equals(Project(p),StringComparison.OrdinalIgnoreCase)).ToList();
            if(entries.Count==0 && requireProject)return null;
            if(entries.Count==0)throw new InvalidDataException();
        }
        var original=Identity(entries[0]);
        if(entries.Skip(1).Any(p=>Identity(p)!=original))throw new InvalidDataException();
        return new(entries[0],project,original);
    }
    public static bool Ensure(Transcript transcript,DesktopProfile target,bool apply)
    {
        var (source,project,original)=transcript;
        var projects=Projects(target);
        var dir=Path.Combine(projects,project);
        var path=Path.Combine(dir,Path.GetFileName(source));
        if(File.Exists(path))
        {
            if(!DesktopProfile.Plain(projects) || !DesktopProfile.Plain(dir) || Identity(path)!=original)
                throw new InvalidDataException();
            return true;
        }
        if(!apply || target.Open)return false;
        var sourceDir=Path.GetDirectoryName(source)!;
        if(!target.Matches() || !DesktopProfile.Plain(target.Config) ||
            !DesktopProfile.Plain(sourceDir) || !DesktopProfile.Plain(Path.GetDirectoryName(sourceDir)!) ||
            Identity(source)!=original)throw new IOException();
        Directory.CreateDirectory(projects);
        if(!DesktopProfile.Plain(projects))throw new IOException();
        Directory.CreateDirectory(dir);
        if(!DesktopProfile.Plain(dir) || target.Open || !CreateHardLinkW(Extended(path),Extended(source),IntPtr.Zero) ||
            Identity(path)!=original)throw new IOException();
        return true;
    }
}
