using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using RelayDeck;

internal static class UpdateChecks
{
    internal static void Run(Action<bool,string> check)
    {
        byte[] bytes=[42,10,21];
        var digest="sha256:"+Convert.ToHexStringLower(SHA256.HashData(bytes));
        string Release(string tag,bool preview=false,string? hash=null)=>JsonSerializer.Serialize(new {
            tag_name=tag,draft=false,prerelease=preview,body="release notes",
            assets=new[]{new{id=54,name="RelayDeck.exe",state="uploaded",size=bytes.Length,digest=hash??digest}}
        });
        const string installed="1.7.0-desktop.9";
        var release=AppRelease.Parse(Release("v1.7.0-desktop.10"),installed);
        check(release!=null && release.Version=="1.7.0-desktop.10" && release.Notes=="release notes",
            "numeric Desktop release ordering and release notes");
        check(AppRelease.Parse(Release("v1.7.0-desktop.9"),installed)==null &&
            AppRelease.Parse(Release("v1.6.9-desktop.99"),installed)==null &&
            AppRelease.Parse(Release("v1.7.0"),installed)==null &&
            AppRelease.Parse(Release("v1.8.0"),installed)!=null,"never downgrade or reinstall the running build");
        check(AppRelease.Parse(Release("v1.8.0",true),installed)==null,"ignore preview builds");
        bool Rejected(string json)
        {
            try{AppRelease.Parse(json,installed);return false;}
            catch(InvalidDataException){return true;}
        }
        check(Rejected(Release("v1.8.0/other")) && Rejected(Release("v1.8.0",hash:"")) &&
            Rejected(Release("v1.8.0").Replace("RelayDeck.exe","other.exe")),"reject unexpected targets or missing release integrity data");
        check(release!.Matches(bytes) && !release.Matches([42,10,22]) && !release.Matches([42]),"reject corrupted or truncated updates");
        var original=AppRelease.Transport;
        try
        {
            var seen=new List<HttpRequestMessage>();
            string final="https://release-assets.githubusercontent.com/file";
            var status=System.Net.HttpStatusCode.OK;
            byte[] served=bytes;
            AppRelease.Transport=()=>new Fake(request=>{
                seen.Add(request);
                bool file=request.RequestUri!.AbsolutePath.Contains("/assets/");
                var answer=new HttpResponseMessage(status){Content=new ByteArrayContent(
                    file ? served : System.Text.Encoding.UTF8.GetBytes(Release("v9.0.0")))};
                // Stand in for the redirect that the real handler follows.
                answer.RequestMessage=file ? new HttpRequestMessage(HttpMethod.Get,final) : request;
                return answer;
            });
            var latest=AppRelease.Latest(installed,CancellationToken.None).GetAwaiter().GetResult()!;
            var file=latest.Download(CancellationToken.None).GetAwaiter().GetResult();
            check(latest.Version=="9.0.0" && file.SequenceEqual(bytes) && seen.Count==2 &&
                seen[0].RequestUri!.AbsoluteUri=="https://api.github.com/repos/kkkkiro/RelayDeck/releases/latest" &&
                seen[1].RequestUri!.AbsoluteUri=="https://api.github.com/repos/kkkkiro/RelayDeck/releases/assets/54" &&
                seen[1].Headers.Accept.ToString()=="application/octet-stream" &&
                seen.All(r=>r.Headers.Authorization==null && !r.Headers.Contains("Cookie") &&
                    r.Headers.UserAgent.ToString().StartsWith("RelayDeck/",StringComparison.Ordinal)),
                "update check and download use anonymous HTTPS requests that name RelayDeck");
            bool Fails<T>(Func<object?> action) where T:Exception
            {
                try{action();return false;}
                catch(T){return true;}
            }
            object? Again()=>latest.Download(CancellationToken.None).GetAwaiter().GetResult();
            final="https://downloads.example.org/file";
            bool foreign=Fails<IOException>(Again);
            final="http://release-assets.githubusercontent.com/file";
            bool plain=Fails<IOException>(Again);
            final="https://release-assets.githubusercontent.com/file";
            status=System.Net.HttpStatusCode.Forbidden;
            bool limited=Fails<IOException>(Again);
            status=System.Net.HttpStatusCode.OK;
            served=[42,10,22];
            bool altered=Fails<InvalidDataException>(Again);
            served=new byte[bytes.Length+1];
            bool longer=Fails<InvalidDataException>(Again);
            check(foreign && plain && limited && altered && longer,
                "reject a download from another host, without TLS, refused, altered or longer than announced");
        }
        finally {AppRelease.Transport=original;}
    }
}

internal sealed class Fake(Func<HttpRequestMessage,HttpResponseMessage> answer) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>
        Task.FromResult(answer(request));
}
