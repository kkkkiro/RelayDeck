using System.Diagnostics;
using System.Net.Http;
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

    // The repository is public, so releases are read anonymously over HTTPS. No token, cookie or
    // stored credential is sent, and the request names RelayDeck as what it is.
    internal static Func<HttpMessageHandler> Transport=()=>new SocketsHttpHandler {
        UseCookies=false,Credentials=null,PreAuthenticate=false,AllowAutoRedirect=true,MaxAutomaticRedirections=5,
        ConnectTimeout=TimeSpan.FromSeconds(10)
    };

    static bool Trusted(Uri? uri)=>uri is {Scheme:"https",IsDefaultPort:true,UserInfo:""} &&
        (uri.Host is "api.github.com" or "github.com" || uri.Host.EndsWith(".githubusercontent.com",StringComparison.Ordinal));

    static async Task<byte[]> Get(long? asset,int max,CancellationToken token)
    {
        string path="repos/"+Repository+"/releases/"+(asset.HasValue ? "assets/"+asset.Value : "latest");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(asset.HasValue ? 90 : 15));
        using var client=new HttpClient(Transport(),true) {Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://api.github.com/"+path);
        request.Headers.UserAgent.ParseAdd("RelayDeck/"+(System.Version.TryParse(Current.Split('-')[0],out var v) ? v.ToString() : "0"));
        request.Headers.Accept.ParseAdd(asset.HasValue ? "application/octet-stream" : "application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version","2022-11-28");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
        // A release file is served from GitHub's own storage host after a redirect.
        if(!Trusted(response.RequestMessage?.RequestUri))throw new IOException("GitHub");
        if(response.StatusCode!=System.Net.HttpStatusCode.OK)throw new IOException("GitHub");
        if(response.Content.Headers.ContentLength is {} length && length>max)throw new InvalidDataException();
        await using var body=await response.Content.ReadAsStreamAsync(deadline.Token);
        using var output=new MemoryStream();
        byte[] buffer=new byte[32768];
        int n;
        while((n=await body.ReadAsync(buffer,deadline.Token))>0)
        {
            if(output.Length+n>max)throw new InvalidDataException();
            output.Write(buffer,0,n);
        }
        return output.ToArray();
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
