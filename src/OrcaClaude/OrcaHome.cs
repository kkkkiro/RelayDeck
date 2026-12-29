using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace RelayDeck;

// The folder an account runs from in Orca. Skills, history and settings are the ones in ~/.claude. The login stays in
// the account's RelayDeck folder: Claude Code reads and renews it there, and nothing here opens it.
internal static class OrcaHome
{
    static readonly string[] Folders=["agents","commands","file-history","hooks","output-styles","paste-cache","plans","plugins",
        "projects","rules","session-env","shell-snapshots","skills","tasks","todos","workflows"];
    static readonly string[] Files=["settings.json","CLAUDE.md","keybindings.json"];
    internal static string Shared=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".claude");

    public static bool IsShared(string folder)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(Shared,StringComparison.OrdinalIgnoreCase);

    // Claude Code writes beside the default folder, or inside it when that folder is named explicitly, as RelayDeck does.
    public static void Prepare(string home)=>Prepare(home,Shared,Shared+".json",Path.Combine(Shared,".claude.json"));
    internal static void Prepare(string home,string shared,params string[] configs)
    {
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(Path.Combine(shared,"projects"));
        foreach(var name in Folders)
        {
            string source=Path.Combine(shared,name),link=Path.Combine(home,name);
            if(!Directory.Exists(source))continue;
            if(Directory.Exists(link))
            {
                // Claude Code may have made an empty folder before the shared one existed.
                if(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint) || Directory.EnumerateFileSystemEntries(link).Any())continue;
                Directory.Delete(link);
            }
            Junction.Create(link,source);
        }
        foreach(var name in Files)Follow(Path.Combine(shared,name),Path.Combine(home,name));
        Settings(home,configs);
        Trust(home,configs);
    }
    static JsonObject? Parse(string path)
    {
        try {return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    // A folder the person already trusted on one account is not asked about again on the next, or a session that moves
    // by itself would stop at that question. A folder trusted nowhere is still asked about.
    static void Trust(string home,string[] configs)
    {
        static bool Trusted(JsonNode? project)=>project is JsonObject p && p["hasTrustDialogAccepted"] is JsonValue v && v.TryGetValue(out bool yes) && yes;
        string target=Path.Combine(home,".claude.json");
        if(Parse(target) is not {} own)return;
        var projects=own["projects"] as JsonObject ?? [];
        bool changed=false;
        foreach(var file in Directory.GetDirectories(Path.GetDirectoryName(home)!).Select(d=>Path.Combine(d,".claude.json")).Concat(configs))
        {
            if(file.Equals(target,StringComparison.OrdinalIgnoreCase) || Parse(file)?["projects"] is not JsonObject others)continue;
            foreach(var (folder,project) in others)
            {
                if(!Trusted(project) || Trusted(projects[folder]))continue;
                if(projects[folder] is not JsonObject entry)projects[folder]=entry=[];
                entry["hasTrustDialogAccepted"]=true;
                changed=true;
            }
        }
        if(!changed)return;
        if(projects.Parent==null)own["projects"]=projects;
        OrcaStore.Write(target,own.ToJsonString(new JsonSerializerOptions {WriteIndented=true}));
    }

    static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    static string Read(string path){try {return File.ReadAllText(path);} catch(IOException){return "";}}
    // Copies the shared file again only after it changes, so a change made inside a session is not undone at every start.
    static void Follow(string source,string target)
    {
        if(!File.Exists(source))return;
        var data=File.ReadAllBytes(source);
        string mark=target+".relaydeck",hash=Hash(data);
        if(File.Exists(target) && Read(mark)==hash)return;
        OrcaStore.Write(target,Encoding.UTF8.GetString(data));
        OrcaStore.Write(mark,hash);
    }
    // Only the finished first-run screens and the person's MCP servers. Account details are not carried over.
    static void Settings(string home,string[] configs)
    {
        string target=Path.Combine(home,".claude.json"),mark=target+".relaydeck";
        var shared=configs.Select(Parse).OfType<JsonObject>().ToArray();
        JsonNode? First(string key)=>shared.Select(c=>c[key]).FirstOrDefault(v=>v is not null and not JsonObject {Count:0});
        var servers=First("mcpServers");
        string hash=Hash(Encoding.UTF8.GetBytes(servers?.ToJsonString() ?? ""));
        bool exists=File.Exists(target);
        if(exists && Read(mark)==hash)return;
        JsonObject own=[];
        if(exists)
        {
            if(Parse(target) is not {} current)return; // Claude Code repairs its own file.
            own=current;
        }
        else foreach(var key in new[]{"hasCompletedOnboarding","lastOnboardingVersion","theme"})
            if(First(key) is {} value)own[key]=value.DeepClone();
        own.Remove("mcpServers");
        if(servers!=null)own["mcpServers"]=servers.DeepClone();
        OrcaStore.Write(target,own.ToJsonString(new JsonSerializerOptions {WriteIndented=true}));
        OrcaStore.Write(mark,hash);
    }
}

// Unlike a symbolic link, a junction needs no administrator rights.
internal static class Junction
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,nint security,uint mode,uint flags,nint template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int size,nint output,int outputSize,out int returned,nint overlapped);

    public static void Create(string link,string target)
    {
        target=Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        byte[] real=Encoding.Unicode.GetBytes(@"\??\"+target),shown=Encoding.Unicode.GetBytes(target);
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer);
        writer.Write(0xA0000003u);
        writer.Write((ushort)(8+real.Length+2+shown.Length+2));
        writer.Write((ushort)0);
        writer.Write((ushort)0);writer.Write((ushort)real.Length);
        writer.Write((ushort)(real.Length+2));writer.Write((ushort)shown.Length);
        writer.Write(real);writer.Write((ushort)0);
        writer.Write(shown);writer.Write((ushort)0);
        var data=buffer.ToArray();
        Directory.CreateDirectory(link);
        try
        {
            using var file=CreateFileW(link,0x40000000,7,0,3,0x02200000,0);
            if(file.IsInvalid || !DeviceIoControl(file,0x900A4,data,data.Length,0,0,out _,0))
                throw new IOException("공유 폴더를 연결할 수 없습니다: "+link,new Win32Exception(Marshal.GetLastWin32Error()));
        }
        catch {Directory.Delete(link);throw;}
    }
}
