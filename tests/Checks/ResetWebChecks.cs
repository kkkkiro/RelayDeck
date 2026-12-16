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
        check(!ResetWeb.IsLinked(false,null) && ResetWeb.IsLinked(true,null) &&
            !ResetWeb.IsLinked(true,ResetWeb.Reconnect) && ResetWeb.IsLinked(true,ResetWeb.Unavailable),
            "only new or expired logins need user action, a transient error keeps the link");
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
        string Why(string gr,List<WindowLimit>? limits=null)
        {
            ResetWeb.Decode(Encoding.UTF8.GetBytes(Body(gr)),limits??Windows,out string reason);
            return reason;
        }
        const string empty="""{"eligible":true,"grants":[]}""";
        ResetWeb.Decode("not json"u8.ToArray(),Windows,out string broken);
        check(Why(empty)=="ok" && Why("""{"eligible":false,"ineligible_reason":"surface","grants":[]}""")=="ineligible:surface" &&
            Why("""{"eligible":false,"ineligible_reason":"<b>x y</b>"}""")=="ineligible:bxyb" && Why("null")=="no-inventory" &&
            Why(empty,[])=="no-week-cli" && Why(empty,[new("week","",34,Period.AddMinutes(-5))])=="week-skew:300" &&
            Why(empty,[new("week","",34,Period.AddMilliseconds(-478))])=="ok" && Why(empty,[new("week","",34,Period.AddMilliseconds(388))])=="ok" &&
            Why("""{"eligible":true}""")=="grants-format" && broken=="json",
            "each unusable web response names its cause without echoing page text");
        check(ResetWeb.StatusFor("ineligible:surface")==ResetWeb.Withheld && ResetWeb.StatusFor("no-inventory")==ResetWeb.Withheld &&
            ResetWeb.StatusFor("week-skew:3")==ResetWeb.Mismatch && ResetWeb.StatusFor("no-week-web")==ResetWeb.Mismatch &&
            ResetWeb.StatusFor("grants-format")==ResetWeb.Malformed && ResetWeb.StatusFor("json")==ResetWeb.Malformed &&
            new[]{ResetWeb.Withheld,ResetWeb.Mismatch,ResetWeb.Malformed}.All(x=>ResetWeb.IsLinked(true,x)),
            "withheld, mismatched and malformed are distinct from a failed request and keep the link");
    }

    internal static int Batch(Application app,Preferences settings,string root,string report)
    {
        var requests=new Dictionary<string,int>();
        var setupOrder=new List<string>();
        bool failB=false;
        void Local(CoreWebView2 web,Identity who)
        {
            string name=who.Email[..1];
            if(app.Windows.OfType<Window>().Any(w=>w.IsVisible && w.Title.EndsWith(who.Email)))setupOrder.Add(name);
            web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
            web.WebResourceRequested+=(_,e)=>{
                bool page=e.Request.Uri==ResetWeb.Page;
                bool usage=e.Request.Uri==Url(who) && e.Request.Method=="GET";
                string mime=page ? "text/html" : "application/json";
                if(usage)requests[name]=requests.GetValueOrDefault(name)+1;
                var body=page ? "<!doctype html><script>fetch('"+Url(who)+"').then(r=>r.json())</script>" :
                    usage ? Body(JsonSerializer.Serialize(new {eligible=true,grants=new[]{
                        new {type=name switch {"A"=>"full","B"=>"fable",_=>"weekly"},
                            resets_left=(name[0]-'A')*10+requests[name],ends_at=Period}
                    }})) : "";
                var status=page||usage ? (usage && failB && name=="B" ? 401 : 200) : 404;
                e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(body)),
                    status,"Test","Content-Type: "+mime+"\r\nContent-Length: "+Encoding.UTF8.GetByteCount(body)+"\r\nCache-Control: no-store\r\n");
            };
        }
        settings.TerminalMode=false;
        var window=new MainWindow(settings,false,root){ShowInTaskbar=false,ShowActivated=false,Opacity=0,TestResetPage=Local};
        window.Loaded+=async (_,_)=>{
            try
            {
                var rows=window.Rows.Children.Cast<AccountRow>().ToArray();
                async Task Ready()
                {
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(50));
                    while(!window.ConnectAllResets.IsEnabled || rows.Any(r=>r.Who==null || r.Busy))
                        await Task.Delay(100,timeout.Token);
                }
                void Start(bool lookupOnly=false,bool onlyB=false)
                {
                    window.Dispatcher.BeginInvoke(new Action(()=>{
                        var dlg=app.Windows.OfType<Dialog>().Single();
                        try
                        {
                            var items=dlg.ResetChoices;
                            if(items.Count!=3 || !items.Select(c=>c.User.Email).SequenceEqual(rows.Select(r=>r.Who!.Email)))
                                throw new Exception("account picker identity mismatch");
                            if(onlyB)foreach(var entry in items)entry.Box.IsChecked=entry.User.Email=="B@example.org";
                            var b=lookupOnly?dlg.ReadSelected:dlg.LinkSelected;
                            if(!b.IsEnabled)throw new Exception("expected action disabled");
                            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        }
                        catch{dlg.DialogResult=false;throw;}
                    }),System.Windows.Threading.DispatcherPriority.Loaded);
                    window.ConnectAllResets.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                }
                await Ready();
                if(!window.ConnectAllResets.Content.ToString()!.EndsWith("0/3"))throw new Exception("expected 0/3");
                var checkedBefore=rows.Select(r=>r.Checked).ToArray();
                Start(true,true);
                await Ready();
                if(rows[0].Checked!=checkedBefore[0] || rows[2].Checked!=checkedBefore[2] ||
                   rows[1].Checked==checkedBefore[1] || setupOrder.Count>0 || requests.Count>0)
                    throw new Exception("selected query must only check B and never open a sign-in");
                Start();
                await Ready();
                if(!setupOrder.SequenceEqual(["A","B","C"]) || !window.ConnectAllResets.Content.ToString()!.EndsWith("3/3") ||
                   !rows.Select(r=>r.Grants?.Single().Count).SequenceEqual(new int?[]{2,12,22}) ||
                   rows.Any(r=>r.WebReading==null) || Preferences.Load(root).ResetWebProfiles.Count!=3 ||
                   !rows.Select(r=>r.Grants!.Single().Kind).SequenceEqual(["전체","Fable","주간"]))
                    throw new Exception("initial setup and automatic follow-up did not match "+
                        string.Join(",",setupOrder)+" "+window.ConnectAllResets.Content+" "+
                        string.Join(",",rows.Select(r=>r.WebReading==null ? r.WebStatus : r.Grants?.Single().Count.ToString())));
                failB=true;
                Start(true);
                await Ready();
                if(rows[1].Grants!=null || rows[1].WebStatus!=ResetWeb.Reconnect || rows[1].WebReading!=null ||
                    !rows.Select(r=>r.Grants?.Single().Count).SequenceEqual(new int?[]{3,null,23}) ||
                    !window.ConnectAllResets.Content.ToString()!.EndsWith("2/3"))
                    throw new Exception("an expired login must affect only its own row");
                failB=false;
                Start();
                await Ready();
                if(!setupOrder.SequenceEqual(["A","B","C","B"]) || !rows.Select(r=>r.Grants?.Single().Count)
                    .SequenceEqual(new int?[]{4,15,24}))throw new Exception("re-auth should only touch B and refresh all three");
                File.WriteAllText(report,"PASS connection order A/B/C, separate readings, automatic recheck, isolated expiry and reconnect B");
                app.Shutdown(0);
            }
            catch(Exception ex){File.WriteAllText(report,ex.ToString());app.Shutdown(1);}
        };
        return app.Run(window);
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
        async Task Refused()
        {
            var who=Person with {Organization=Guid.NewGuid().ToString(),Email="refused@example.invalid"};
            var key=ResetWeb.Key(new("example",root),who)!;
            Directory.CreateDirectory(Path.Combine(root,"ResetBrowser",key));
            void Local(CoreWebView2 web)
            {
                web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                web.WebResourceRequested+=(_,e)=>{
                    bool page=e.Request.Uri==ResetWeb.Page;
                    bool usage=e.Request.Uri==Url(who) && e.Request.Method=="GET";
                    var body=page ? "<!doctype html><script>fetch('"+Url(who)+"').then(r=>r.json())</script>" :
                        usage ? Body("""{"eligible":false,"ineligible_reason":"surface"}""") : "";
                    e.Response=web.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(body)),
                        page||usage ? 200 : 404,"Test","Content-Type: "+(page ? "text/html" : "application/json")+
                        "\r\nContent-Length: "+Encoding.UTF8.GetByteCount(body)+"\r\nCache-Control: no-store\r\n");
                };
            }
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var read=await ResetWeb.Read(root,key,who,Windows,CancellationToken.None,configure:Local);
            string log=Path.Combine(root,"ResetBrowser","reset-web.log");
            string text=File.Exists(log) ? File.ReadAllText(log) : "";
            check(read.Grants==null && read.Status==ResetWeb.Withheld && clock.Elapsed<TimeSpan.FromSeconds(15) &&
                text.Contains(key[..8]+" [응답] 사용 불가 ineligible:surface") && text.Contains(key[..8]+" [종료] 사용 불가 ineligible:surface") && !text.Contains("example.invalid"),
                $"a withheld list ends early as its own status and is logged without the email (status={read.Status}, {clock.Elapsed.TotalSeconds:0.0}s)");
            await ResetWeb.Forget(root,key);
        }
        app.Startup+=async (_,_)=>{
            try
            {
                await Task.WhenAll(Read(1),Read(2),Read(3),Refused());
                check(app.Windows.Count==0,"no browser window left open");
                app.Shutdown(0);
            }
            catch(Exception ex){Console.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
    }
}
