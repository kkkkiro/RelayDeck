using RelayDeck;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

internal static class ResetWebChecks
{
    internal static readonly DateTimeOffset Period=DateTimeOffset.Parse("2031-01-03T00:00:00Z");
    internal static readonly Identity Person=new("test@example.invalid","max","aca93a43-cabe-4a80-9bbc-45afd8485b6e");
    internal static readonly List<WindowLimit> Windows=[new("week","",34,Period)];
    internal static string Url(Identity who)=>$"https://claude.ai/api/organizations/{who.Organization}/usage?cedar_ember=1";
    internal static string Body(string inventory)=>JsonSerializer.Serialize(new {
        seven_day=new {utilization=34,resets_at=Period},cedar_ember=JsonSerializer.Deserialize<JsonElement>(inventory)
    });
    internal static void Run(Action<bool,string> check)
    {
        var profile=new Profile("A",Path.GetFullPath("artifacts/Checks/A"));
        string path=ResetWeb.Key(profile,Person)!;
        check(path.Length==64 && path.All(Uri.IsHexDigit) && path==ResetWeb.Key(profile with {Label="new"},Person) &&
            path!=ResetWeb.Key(profile,Person with {Email="next@example.invalid"}) &&
            path!=ResetWeb.Key(profile with {Directory=Path.GetFullPath("artifacts/Checks/B")},Person) &&
            path!=ResetWeb.Key(profile,Person with {Organization=Guid.NewGuid().ToString()}) &&
            ResetWeb.Key(profile,Person with {Organization=""})==null && ResetWeb.Key(profile,Person with {Plan="team"})==null,
            "separate personal web profiles, independent of label, without exposing the email in paths");
        string url=Url(Person);
        const string login="https://claude.ai/login";
        const string provider="https://accounts.google.com/o/oauth2/auth";
        check(ResetWeb.LoginPopup(true,true,login,"about:blank") &&
            ResetWeb.LoginPopup(true,true,login,"") && ResetWeb.LoginPopup(true,true,login,provider) &&
            ResetWeb.LoginPopup(true,true,login,"https://claude.ai/api/auth/google"),
            "interactive Claude login can open the provider or its initial blank window");
        check(!ResetWeb.LoginPopup(false,true,login,provider) && !ResetWeb.LoginPopup(true,false,login,provider) &&
            !ResetWeb.LoginPopup(true,true,"https://claude.ai.example.org/login",provider) &&
            !ResetWeb.LoginPopup(true,true,login,"http://accounts.google.com/") &&
            !ResetWeb.LoginPopup(true,true,login,"https://accounts.google.com.invalid/") &&
            !ResetWeb.LoginPopup(true,true,login,"javascript:alert(1)"),
            "block unsolicited popup, untrusted scheme or host, and all background popups");
        check(ResetWeb.IsUsage(url,Person) && ResetWeb.IsUsage(url.Replace("/api/","/edge-api/"),Person) &&
            !ResetWeb.IsUsage(url.Replace("claude.ai","claude.ai.invalid"),Person) &&
            !ResetWeb.IsUsage(url.Replace("https","http"),Person) &&
            !ResetWeb.IsUsage(url.Replace("usage","reset_rate_limits"),Person) &&
            !ResetWeb.IsUsage(url.Replace("claude.ai","claude.ai:8443"),Person) &&
            !ResetWeb.IsUsage(url,Person with {Organization=Guid.NewGuid().ToString()}),
            "accept only the personal organization usage response at the Claude HTTPS origin");
        List<ResetGrant>? Parse(string gr)=>ResetWeb.Decode(Encoding.UTF8.GetBytes(Body(gr)),Windows);
        var rows=new[] {
            """{"eligible":true,"grants":[{"type":"full","resets_left":2,"ends_at":"2031-01-10T08:00:00Z"}]}""",
            """{"eligible":true,"grants":[{"gives_back_weekly":true,"resets_left":3},{"type":"weekly","resets_left":1}]}""",
            """{"eligible":true,"grants":[]}"""
        }.AsParallel().AsOrdered().Select(Parse).ToList();
        check(rows[0] is [{Kind:"전체",Count:2}] && rows[1] is [{Kind:"Fable",Count:3},{Kind:"주간",Count:1}] &&
              rows[2] is [],"three isolated web readings, typed quantities and a confirmed zero");
        check(Parse("""{"eligible":false,"ineligible_reason":"surface","grants":[]}""")==null &&
            Parse("null")==null && Parse("""{"eligible":true}""")==null &&
            ResetWeb.Decode("not json"u8.ToArray(),Windows)==null &&
            ResetWeb.Decode(Encoding.UTF8.GetBytes(Body("""{"eligible":true,"grants":[]}""")),
                [new("week","",34,Period.AddDays(1))])==null,
            "missing, restricted, malformed or mismatched web results stay unknown");
    }

    // Standalone Windows smoke test. Use new browser directories and handle
    // every resource locally. There are no user logins or live requests.
    internal static int Browser(Action<bool,string> check)
    {
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var root=Path.GetFullPath("artifacts/Checks/browser-"+Guid.NewGuid().ToString("N"));
        async Task Read(int n)
        {
            var who=Person with {Organization=Guid.NewGuid().ToString(),Email=$"test{n}@example.invalid"};
            var key=ResetWeb.Key(new("example",root),who)!;
            Directory.CreateDirectory(Path.Combine(root,"ResetBrowser",key));
            int calls=0;
            void Local(CoreWebView2 web)
            {
                web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                web.WebResourceRequested+=(_,e)=>{
                    bool page=e.Request.Uri==ResetWeb.Page;
                    bool usage=e.Request.Uri==Url(who) && e.Request.Method=="GET";
                    string mime=page ? "text/html" : "application/json";
                    var body=page ? "<!doctype html><script>fetch('"+Url(who)+"').then(r=>r.json()).then(j=>document.title='received')</script>" :
                        usage ? Body(JsonSerializer.Serialize(new {eligible=true,grants=new[]{
                            new {type=n switch {1=>"full",2=>"fable",_=>"weekly"},resets_left=n,ends_at=Period}
                        }})) : "";
                    if(usage)calls++;
                    e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(body)),
                        page||usage ? 200 : 404,"Test","Content-Type: "+mime+"\r\nContent-Length: "+Encoding.UTF8.GetByteCount(body)+"\r\nCache-Control: no-store\r\n");
                };
            }
            var read=await ResetWeb.Read(root,key,who,Windows,CancellationToken.None,configure:Local);
            check(calls==1 && read.Grants is [{Count:var count,Kind:var kind,Ends:var end}] &&
                count==n && kind==new[]{"전체","Fable","주간"}[n-1] && end==Period,
                $"browser {n} received its own response, count, type and expiry (calls={calls}, status={read.Status})");
            await ResetWeb.Forget(root,key);
        }
        app.Startup+=async (_,_)=>{
            try
            {
                await Task.WhenAll(Read(1),Read(2),Read(3));
                check(app.Windows.Count==0,"no browser window left open");
                app.Shutdown(0);
            }
            catch(Exception ex){Console.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
    }
}
