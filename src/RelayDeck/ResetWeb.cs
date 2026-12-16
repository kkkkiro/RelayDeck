using Microsoft.Web.WebView2.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace RelayDeck;

// Each opt-in connection is an independent browser profile. Only the official page
// makes authenticated requests. Never read cookies, headers, login fields or tokens.
internal static class ResetWeb
{
    internal const string Page="https://claude.ai/settings/usage";
    internal const string Reconnect="웹 다시 연결";
    internal const string Unavailable="웹 조회 불가";
    internal static bool IsLinked(bool saved,string? status)=>saved && status!=Reconnect;

    internal static string? Key(Profile p,Identity? who)
    {
        if(who==null || who.Plan.ToLowerInvariant() is not ("max" or "pro" or "ultra" or "free") ||
           string.IsNullOrWhiteSpace(who.Email) || !Guid.TryParse(who.Organization,out var org) || org==Guid.Empty)return null;
        var value=Preferences.Normalize(p.Directory).ToUpperInvariant()+"\n"+who.Email.ToLowerInvariant()+"\n"+org.ToString("D");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    static bool Secure(Uri uri)=>uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo.Length==0;

    internal static bool LoginPopup(bool setup,bool userInitiated,string source,string destination)
    {
        if(!setup || !userInitiated || !Uri.TryCreate(source,UriKind.Absolute,out var page) ||
           !Secure(page) || page.Host!="claude.ai")return false;
        // Some sign-in buttons open a blank window synchronously, then navigate it.
        if(destination is "" or "about:blank")return true;
        return Uri.TryCreate(destination,UriKind.Absolute,out var target) && Secure(target) &&
            target.Host is "claude.ai" or "accounts.google.com" or "appleid.apple.com" or "account.apple.com";
    }

    internal static bool IsUsage(string address,Identity who)=>TryOrganization(address,out var org) &&
        Guid.TryParse(who.Organization,out var expected) && org==expected;

    static bool TryOrganization(string address,out Guid organization)
    {
        organization=Guid.Empty;
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri) || !Secure(uri) || uri.Host!="claude.ai" ||
           uri.AbsolutePath.Length>128)return false;
        return uri.AbsolutePath.TrimEnd('/').Split('/') is ["","api" or "edge-api","organizations",var org,"usage"] &&
            Guid.TryParseExact(org,"D",out organization) && organization!=Guid.Empty;
    }

    internal const string Withheld="웹 정보 없음";
    internal const string Mismatch="웹 주기 불일치";
    internal const string Malformed="웹 형식 오류";

    internal static List<ResetGrant>? Decode(byte[] bytes,List<WindowLimit> limits)=>Decode(bytes,limits,out _);
    internal static List<ResetGrant>? Decode(byte[] bytes,List<WindowLimit> limits,out string reason)
    {
        try
        {
            using var doc=JsonDocument.Parse(bytes);
            return UsageLimits.ReadInventory(doc.RootElement,limits,out reason);
        }
        catch(JsonException){reason="json";return null;}
    }

    // A response that arrived but cannot be used is not a failed request.
    internal static string StatusFor(string reason)=>
        reason.StartsWith("ineligible:",StringComparison.Ordinal) || reason=="no-inventory" ? Withheld :
        reason.StartsWith("week-skew:",StringComparison.Ordinal) || reason is "no-week-cli" or "no-week-web" ? Mismatch :
        Malformed;

    // Diagnostics only: stages, reasons and exception types. Never cookies, page content or the email.
    static readonly object LogGate=new();
    static void Log(string root,string key,string text)
    {
        try
        {
            lock(LogGate)
            {
                string dir=Path.Combine(root,"ResetBrowser");
                Directory.CreateDirectory(dir);
                string file=Path.Combine(dir,"reset-web.log");
                if(File.Exists(file) && new FileInfo(file).Length>256*1024)File.Delete(file);
                File.AppendAllText(file,
                    $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {key[..Math.Min(8,key.Length)]} {text}\n");
            }
        }
        catch(Exception){ }
    }

    static string Folder(string root,string key)
    {
        if(key.Length!=64 || !key.All(Uri.IsHexDigit))throw new ArgumentException();
        return Path.Combine(root,"ResetBrowser",key);
    }

    internal static async Task Forget(string root,string key)
    {
        string path=Folder(root,key);
        if(!Directory.Exists(path))return;
        var env=await CoreWebView2Environment.CreateAsync(null,path);
        using var host=new HwndSource(new HwndSourceParameters("RelayDeck logout"){WindowStyle=0});
        var controller=await env.CreateCoreWebView2ControllerAsync(host.Handle);
        try { await controller.CoreWebView2.Profile.ClearBrowsingDataAsync(); }
        finally { controller.Close(); }
    }

    // No visible browser is created during refresh. A visible login is possible
    // only from the account's explicit connection action.
    internal static async Task<(List<ResetGrant>? Grants,string? Status)> Read(
        string root,string key,Identity who,List<WindowLimit> limits,CancellationToken token,Window? owner=null,
        Action<CoreWebView2>? configure=null,string? progress=null)
    {
        bool setup=owner!=null;
        using var end=CancellationTokenSource.CreateLinkedTokenSource(token);
        end.CancelAfter(setup ? TimeSpan.FromMinutes(8) : TimeSpan.FromSeconds(20));
        var result=new TaskCompletionSource<(List<ResetGrant>?,string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window=new Window {
            Title="초기화권 자동 조회 연결  ·  "+who.Email,Width=960,Height=Math.Min(838,SystemParameters.WorkArea.Height-8),
            MinWidth=675,MinHeight=450,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ShowInTaskbar=setup,Owner=owner,Background=Brushes.White
        };
        var header=new StackPanel {VerticalAlignment=VerticalAlignment.Top,Background=Ui.Brush("#EFF4FF")};
        var line=new DockPanel {Margin=new Thickness(16,12,16,7)};
        header.Children.Add(line);
        Button ActionButton(string text)
        {
            var b=new Button{Content=text,FontSize=13,Height=34,Padding=new Thickness(11,2,11,2),
                Foreground=Ui.Brush("#214390"),
                Background=Brushes.White,
                BorderBrush=Ui.Brush("#C9D7ED"),Margin=new Thickness(8,0,0,0)};
            DockPanel.SetDock(b,Dock.Right);
            line.Children.Add(b);
            return b;
        }
        var retry=ActionButton("다시 확인");
        var copy=ActionButton("주소 복사");
        if(progress!=null)
        {
            var label=Ui.Tag(progress,"#244FCE","#DBE6FF");
            label.Margin=new Thickness(0,0,8,0);
            line.Children.Add(label);
        }
        var email=Ui.Text(who.Email,14,"#18243C",true);
        email.ToolTip=who.Email;
        line.Children.Add(email);
        var note=Ui.Text("위 계정으로 Claude에 로그인하세요. 이 전용 창은 일반 Chrome과 로그인을 공유하지 않습니다.\n연결이 끝나면 이 계정의 초기화권을 백그라운드에서 확인합니다.",13);
        note.Margin=new Thickness(16,0,16,12);
        note.TextWrapping=TextWrapping.Wrap;
        note.TextTrimming=TextTrimming.None;
        header.Children.Add(note);
        copy.Click+=(_,_)=>{
            try {Clipboard.SetText(who.Email);copy.Content="복사 완료";}
            catch(Exception){note.Text="주소를 복사할 수 없습니다. 위 이메일 주소를 직접 입력하세요.";}
        };
        var client=new Grid();
        client.Children.Add(header);
        window.Content=client;
        bool closed=false;
        CoreWebView2Controller? controller=null;
        void Resize()
        {
            if(controller==null || closed)return;
            var dpi=VisualTreeHelper.GetDpi(window);
            var top=setup ? (int)Math.Ceiling(header.ActualHeight*dpi.DpiScaleY) : 0;
            int width=setup ? (int)(header.ActualWidth*dpi.DpiScaleX) : 1080;
            int height=setup ? (int)(client.ActualHeight*dpi.DpiScaleY) : 760;
            controller.Bounds=new System.Drawing.Rectangle(0,top,Math.Max(width,1),Math.Max(1,height-top));
        }
        window.Closed+=(_,_)=>{closed=true;end.Cancel();};
        client.SizeChanged+=(_,_)=>Resize();
        header.SizeChanged+=(_,_)=>Resize();
        window.SizeChanged+=(_,_)=>Resize();
        void Problem(string text,string status)
        {
            if(closed || end.IsCancellationRequested)return;
            if(setup)note.Text=text;
            else result.TrySetResult((null,status));
        }
        string stage="프로필 열기";
        string? unusable=null;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        string Elapsed()=>(clock.ElapsedMilliseconds/1000.0).ToString("0.0",System.Globalization.CultureInfo.InvariantCulture)+"s";
        // Another copy of the usage response may still arrive, so wait briefly before giving up.
        async Task Settle()
        {
            try {await Task.Delay(TimeSpan.FromSeconds(4),end.Token);}
            catch(OperationCanceledException){return;}
            if(result.TrySetResult((null,StatusFor(unusable??""))))Log(root,key,"[종료] 사용 불가 "+unusable+" "+Elapsed());
        }
        try
        {
            var folder=Folder(root,key);
            if(!setup && !Directory.Exists(folder))return (null,Reconnect);
            if(setup){window.Show();window.UpdateLayout();}
            var hwnd=new WindowInteropHelper(window).EnsureHandle();
            stage="브라우저 환경 만들기";
            var env=await CoreWebView2Environment.CreateAsync(null,folder).WaitAsync(end.Token);
            stage="브라우저 창 만들기";
            var pending=env.CreateCoreWebView2ControllerAsync(hwnd);
            try {controller=await pending.WaitAsync(end.Token);}
            catch(OperationCanceledException)
            {
                try { (await pending).Close(); } catch { }
                throw;
            }
            var browser=controller.CoreWebView2;
            configure?.Invoke(browser);
            browser.Settings.AreDevToolsEnabled=false;
            browser.Settings.IsPasswordAutosaveEnabled=false;
            browser.Settings.IsGeneralAutofillEnabled=false;
            browser.Settings.AreHostObjectsAllowed=false;
            browser.Settings.IsWebMessageEnabled=false;
            browser.Settings.AreDefaultContextMenusEnabled=false;
            browser.Settings.AreDefaultScriptDialogsEnabled=setup;
            // Preserve the page's native window.opener and its isolated profile.
            // RelayDeck does not create OAuth URLs or access the provider window.
            browser.NewWindowRequested+=(_,e)=>{
                e.Handled=!LoginPopup(setup,e.IsUserInitiated,browser.Source,e.Uri);
                if(setup && !e.Handled)
                    note.Text="인증 창에서 로그인을 완료하세요. 창이 닫히면 자동으로 확인합니다.\nGoogle에서 이 브라우저를 허용하지 않으면 아래에서 이메일로 계속하세요.";
                else if(setup && e.IsUserInitiated)
                    note.Text="이 창에서 열 수 없는 링크입니다. 이메일로 계속하기를 선택하세요.";
            };
            browser.DownloadStarting+=(_,e)=>e.Cancel=true;
            browser.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
            browser.NavigationStarting+=(_,e)=>{
                if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri) || !Secure(uri) ||
                    !(uri.Host=="claude.ai" || (setup && uri.Host is "accounts.google.com" or "login.microsoftonline.com")))
                {
                    e.Cancel=true;
                    Problem("이 창에서 지원하지 않는 로그인입니다. 이메일 인증을 사용하세요.",Reconnect);
                }
                else if(!setup && uri.AbsolutePath.StartsWith("/login",StringComparison.Ordinal))
                    Problem("",Reconnect);
            };
            browser.WebResourceResponseReceived+=async (sender,e)=>{
                if(closed || end.IsCancellationRequested || result.Task.IsCompleted)return;
                try
                {
                    if(e.Request.Method!="GET")return;
                    if(!IsUsage(e.Request.Uri,who))
                    {
                        if(TryOrganization(e.Request.Uri,out _))
                            Problem("다른 계정 또는 조직입니다. "+who.Email+" 개인 계정으로 전환하세요.",Reconnect);
                        return;
                    }
                    int status=e.Response.StatusCode;
                    if(status is 401 or 403){Problem("로그인을 확인하고 ‘사용량 다시 확인’을 누르세요.",Reconnect);return;}
                    if(status!=200)return;
                    stage="사용량 응답 본문 읽기";
                    using var stream=await e.Response.GetContentAsync().WaitAsync(end.Token);
                    if(stream==null || closed || end.IsCancellationRequested)return;
                    const int max=512*1024;
                    using var buffer=new MemoryStream();
                    byte[] chunk=new byte[8192];
                    int count;
                    // WebView2 delivers a COM stream on its UI apartment.
                    while((count=stream.Read(chunk,0,chunk.Length))>0)
                    {
                        if(buffer.Length+count>max){Log(root,key,"[응답] 크기 초과 "+Elapsed());return;}
                        buffer.Write(chunk,0,count);
                    }
                    var grants=Decode(buffer.ToArray(),limits,out string reason);
                    stage="사용량 응답 해석 완료";
                    if(end.IsCancellationRequested || result.Task.IsCompleted)return;
                    if(grants!=null){result.TrySetResult((grants,null));return;}
                    // Every load first receives a copy without the list. Only that alone is worth a line, at the end.
                    if(reason!="no-inventory")Log(root,key,"[응답] 사용 불가 "+reason+" "+Elapsed());
                    if(setup)note.Text="초기화권 목록을 확인하지 못했습니다. 계정과 주간 한도를 확인하세요.";
                    else
                    {
                        // The page first receives a copy without the list. A later, more specific cause wins.
                        bool first=unusable==null;
                        if(first || reason!="no-inventory")unusable=reason;
                        if(first)_=Settle();
                    }
                }
                catch(Exception ex)
                {
                    // Cancellation after the result is known is ordinary cleanup, not a failure.
                    if(!end.IsCancellationRequested)Log(root,key,"[응답 본문] "+ex.GetType().Name+" "+Elapsed());
                }
            };
            browser.NavigationCompleted+=(_,e)=>{
                if(!setup || closed || !e.IsSuccess)return;
                if(Uri.TryCreate(browser.Source,UriKind.Absolute,out var uri) && uri.Host=="claude.ai" &&
                    uri.AbsolutePath is "/" or "/new" or "/chats")browser.Navigate(Page);
            };
            retry.Click+=(_,_)=>browser.Navigate(Page);
            Resize();
            controller.IsVisible=setup;
            stage="사용량 페이지 응답 대기";
            browser.Navigate(Page);
            return await result.Task.WaitAsync(end.Token);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(OperationCanceledException)
        {
            if(!closed)Log(root,key,"[시간 초과] 단계="+stage+" 마지막 응답="+(unusable??"없음")+" "+Elapsed());
            return (null,closed ? null : Unavailable);
        }
        catch(Exception ex){Log(root,key,"[예외] 단계="+stage+" "+ex.GetType().Name+" "+Elapsed());return (null,Unavailable);}
        finally
        {
            end.Cancel();
            try{controller?.Close();}catch { }
            if(!closed)window.Close();
        }
    }
}
