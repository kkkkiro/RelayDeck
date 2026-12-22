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
        InstallChecks(check);
    }

    // A renamed copy of the Checks apphost runs in an isolated folder. No real
    // dashboard, preferences, network, or account is involved in a restart.
    internal static int? Probe(string[] args)
    {
        if(Path.GetFileName(Environment.ProcessPath)!="UpdateProbe.exe")return null;
        if(!File.Exists("scenario"))return 2;
        if(args.Length==0)
        {
            File.WriteAllText("previous","started");
            return 0;
        }
        if(args is not ["--updated",var nonce] || !Guid.TryParseExact(nonce,"N",out var id))return 2;
        File.WriteAllText("candidate","started");
        switch(File.ReadAllText("scenario"))
        {
            case "ready":
                using(var signal=EventWaitHandle.OpenExisting(AppInstaller.StartupSignal(id)))
                    signal.Set();
                SpinWait.SpinUntil(()=>File.Exists("stop"),10000);
                File.WriteAllText("stopped","");
                break;
            case "error":return 1;
            case "timeout":Thread.Sleep(10000);File.WriteAllText("outlived","");break;
            case "bad-backup":File.WriteAllText(Environment.ProcessPath+"."+id.ToString("N")+".bak","unrelated");break;
        }
        return 0;
    }

    static void InstallChecks(Action<bool,string> check)
    {
        if(Path.GetFileName(Environment.ProcessPath)=="UpdateProbe.exe")throw new InvalidOperationException();
        foreach(string scenario in new[]{"exit","error","timeout","ready","bad-backup","blocked","collision",
            "occupied-backup","stale-signal","launch-failed","changed"})
        {
            var dir=Directory.CreateTempSubdirectory("RelayDeck-update-").FullName;
            string PathOf(string name)=>Path.Combine(dir,name);
            var target=PathOf("UpdateProbe.exe");
            var id=Guid.NewGuid();
            var source=PathOf($".RelayDeck-{id:N}.exe");
            var backup=$"{target}.{id:N}.bak";
            var temp=Path.ChangeExtension(source,"new");
            try
            {
                foreach(string path in Directory.EnumerateFiles(AppContext.BaseDirectory))
                    if(Path.GetExtension(path) is ".dll" or ".json")File.Copy(path,PathOf(Path.GetFileName(path)));
                File.Copy(Path.Combine(AppContext.BaseDirectory,"Checks.exe"),source);
                File.Copy(source,target);
                File.AppendAllText(target,"old");
                byte[] previous=File.ReadAllBytes(target);
                File.WriteAllText(PathOf("scenario"),scenario);
                if(scenario=="collision")File.WriteAllText(temp,"unrelated");
                if(scenario=="occupied-backup")File.WriteAllText(backup,"unrelated");
                if(scenario=="launch-failed")File.WriteAllText(source,"invalid executable");
                if(scenario=="changed")File.AppendAllText(target,"changed");
                using var locked=scenario=="blocked" ? File.OpenRead(target) : null;
                using var stale=scenario=="stale-signal" ?
                    new EventWaitHandle(true,EventResetMode.ManualReset,AppInstaller.StartupSignal(id)) : null;
                var result=AppInstaller.ReplaceAndRestart(source,target,id,SHA256.HashData(previous),scenario=="timeout" ? 3000 : 8000);
                bool candidate=File.Exists(PathOf("candidate"));
                bool restored=File.ReadAllBytes(target).SequenceEqual(previous);
                bool Restarted()=>SpinWait.SpinUntil(()=>File.Exists(PathOf("previous")),5000);
                switch(scenario)
                {
                    case "ready":
                        check(result==AppInstaller.InstallResult.Updated && candidate && !restored && File.ReadAllBytes(backup).SequenceEqual(previous) &&
                            !File.Exists(PathOf("previous")),"confirmed startup keeps the new executable and the original backup");
                        break;
                    case "bad-backup":
                        check(result==AppInstaller.InstallResult.Failed && candidate && !restored && File.ReadAllText(backup)=="unrelated" && !File.Exists(PathOf("previous")),
                            "refuse to restore or run an altered backup");
                        break;
                    case "changed":
                        check(result==AppInstaller.InstallResult.Failed && !candidate && !restored && !File.Exists(PathOf("previous")) && !File.Exists(backup),
                            "do not replace or restart a target changed after the parent exited");
                        break;
                    case "collision":
                    case "occupied-backup":
                    case "stale-signal":
                    case "blocked":
                        check(result==AppInstaller.InstallResult.Unchanged && !candidate && restored && Restarted() &&
                            (scenario=="collision" ? File.ReadAllText(temp)=="unrelated" : !File.Exists(temp)) &&
                            (scenario!="occupied-backup" || File.ReadAllText(backup)=="unrelated"),
                            $"preserve other files and relaunch the original on failed replacement ({scenario})");
                        break;
                    default:
                        check(result==AppInstaller.InstallResult.RolledBack && candidate==(scenario!="launch-failed") &&
                            restored && Restarted() && !File.Exists(temp) && !File.Exists(PathOf("outlived")),
                            $"restore and restart the previous version on unconfirmed startup ({scenario})");
                        break;
                }
            }
            finally
            {
                if(scenario=="ready" && File.Exists(PathOf("candidate")))
                {
                    File.WriteAllText(PathOf("stop"),"");
                    SpinWait.SpinUntil(()=>File.Exists(PathOf("stopped")),3000);
                }
                if(!SpinWait.SpinUntil(()=>{
                    try{Directory.Delete(dir,true);return true;}
                    catch(IOException){return false;}
                    catch(UnauthorizedAccessException){return false;}
                },3000))throw new IOException("Could not remove the update test folder.");
            }
        }
    }
}

internal sealed class Fake(Func<HttpRequestMessage,HttpResponseMessage> answer) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)=>
        Task.FromResult(answer(request));
}
