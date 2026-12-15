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
    }
}
