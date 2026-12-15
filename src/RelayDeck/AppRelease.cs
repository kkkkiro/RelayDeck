using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RelayDeck;

internal sealed record AppRelease(string Version,string Notes,long Asset,int Size,string Digest)
{
    internal const string Repository="kkkkiro/RelayDeck";
    internal const string Page="https://github.com/"+Repository+"/releases/latest";
    static readonly Regex Tag=new(@"\Av([0-9]+)\.([0-9]+)\.([0-9]+)(?:-desktop\.([0-9]+))?\z",
        RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
    internal static string Current=>FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductVersion!.Split('+')[0];
    static System.Version Order(string tag)
    {
        var match=Tag.Match(tag);
        if(!match.Success || tag.Length>64)throw new InvalidDataException();
        int Part(int index)=>int.TryParse(match.Groups[index].Value,out var value) ? value : throw new InvalidDataException();
        return new(Part(1),Part(2),Part(3),match.Groups[4].Success ? Part(4) : 0);
    }

    internal static AppRelease? Parse(string json,string current)
    {
        using var doc=JsonDocument.Parse(json);
        var release=doc.RootElement;
        if(release.Field("draft").ValueKind!=JsonValueKind.False || release.Field("prerelease").ValueKind!=JsonValueKind.False)return null;
        var tag=release.Str("tag_name");
        if(Order(tag)<=Order("v"+current))return null;
        var files=release.GetProperty("assets").EnumerateArray().Where(a=>a.Str("name")=="RelayDeck.exe").ToArray();
        if(files.Length!=1 || files[0].Str("state")!="uploaded")throw new InvalidDataException();
        var f=files[0];
        string hash=f.Str("digest");
        if(hash.Length!=71 || !hash.StartsWith("sha256:",StringComparison.Ordinal) || !hash[7..].All(Uri.IsHexDigit) ||
            !f.GetProperty("id").TryGetInt64(out long id) || id<=0 ||
            !f.GetProperty("size").TryGetInt32(out int size) || size is <=0 or >32*1024*1024)throw new InvalidDataException();
        return new(tag[1..],release.Str("body").Trim(),id,size,hash[7..]);
    }

    internal bool Matches(byte[] bytes)=>bytes.Length==Size &&
        Digest.Equals(Convert.ToHexString(SHA256.HashData(bytes)),StringComparison.OrdinalIgnoreCase);

    // Use the user's authenticated GitHub CLI. Never read a token into RelayDeck
    // or look for an executable in the project or download directory.
    static string GitHubCli()
    {
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] paths=[Path.Combine(programFiles,"GitHub CLI","gh.exe"),
            Path.Combine(local,"Microsoft","WinGet","Links","gh.exe"),
            Path.Combine(local,"Programs","GitHub CLI","gh.exe")];
        return paths.FirstOrDefault(p=>Path.IsPathFullyQualified(p) && File.Exists(p)) ??
            throw new FileNotFoundException("GitHub CLI");
    }

    static async Task<byte[]> Get(long? asset,int max,CancellationToken token)
    {
        var cli=GitHubCli();
        string path="repos/"+Repository+"/releases/"+(asset.HasValue ? "assets/"+asset.Value : "latest");
        var start=new ProcessStartInfo(cli) {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(cli)!,
            RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,
            ArgumentList={"api","--hostname","github.com",path,"-H","Accept: "+
                (asset.HasValue ? "application/octet-stream" : "application/vnd.github+json")}
        };
        start.Environment["GH_PROMPT_DISABLED"]="1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"]="1";
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(asset.HasValue ? 90 : 15));
        using var gh=Process.Start(start)??throw new IOException();
        try
        {
            gh.StandardInput.Close();
            var errors=gh.StandardError.BaseStream.CopyToAsync(Stream.Null,deadline.Token);
            using var output=new MemoryStream();
            byte[] buffer=new byte[32768];
            int n;
            while((n=await gh.StandardOutput.BaseStream.ReadAsync(buffer,deadline.Token))>0)
            {
                if(output.Length+n>max)throw new InvalidDataException();
                output.Write(buffer,0,n);
            }
            await gh.WaitForExitAsync(deadline.Token);
            await errors;
            if(gh.ExitCode!=0)throw new IOException("GitHub");
            return output.ToArray();
        }
        finally
        {
            try {if(!gh.HasExited)gh.Kill();}catch(InvalidOperationException){}
        }
    }
    internal static async Task<AppRelease?> Latest(string current,CancellationToken token)=>
        Parse(Encoding.UTF8.GetString(await Get(null,1024*1024,token)),current);

    internal async Task<byte[]> Download(CancellationToken token)
    {
        var bytes=await Get(Asset,Size,token);
        if(!Matches(bytes))throw new InvalidDataException();
        return bytes;
    }
}
