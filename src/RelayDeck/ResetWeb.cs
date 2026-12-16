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

    internal static List<ResetGrant>? Decode(byte[] bytes,List<WindowLimit> limits)
    {
        try
        {
            using var doc=JsonDocument.Parse(bytes);
            return UsageLimits.ReadInventory(doc.RootElement,limits);
        }
        catch(JsonException){return null;}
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
        Button ActionButton(string text,bool primary=false)
        {
            var b=new Button{Content=text,FontSize=13,Height=34,Padding=new Thickness(11,2,11,2),
                Foreground=primary ? Brushes.White : Ui.Brush("#214390"),
                Background=primary ? Ui.Brush("#294FCE") : Brushes.White,
                BorderBrush=primary ? Ui.Brush("#294FCE") : Ui.Brush("#C9D7ED"),Margin=new Thickness(8,0,0,0)};
            DockPanel.SetDock(b,Dock.Right);
            line.Children.Add(b);
            return b;
        }
        var retry=ActionButton("다시 확인");
        var gmail=ActionButton("Chrome에서 Gmail 선택",true);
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
        var note=Ui.Text("① 아래에 위 주소를 입력하고 ‘이메일로 계속하기’를 누르세요.\n② ‘Chrome에서 Gmail 선택’에서 같은 계정으로 Claude 메일을 열고, 인증 코드가 나오면 이 창에 입력하세요.",13);
        note.Margin=new Thickness(16,0,16,12);
        note.TextWrapping=TextWrapping.Wrap;
        note.TextTrimming=TextTrimming.None;
        header.Children.Add(note);
        copy.Click+=(_,_)=>{
            try {Clipboard.SetText(who.Email);copy.Content="복사 완료";}
            catch(Exception){note.Text="주소를 복사할 수 없습니다. 위 이메일 주소를 직접 입력하세요.";}
        };
        gmail.ToolTip="일반 Chrome에서 인증 메일을 받을 계정을 고릅니다. RelayDeck은 메일이나 인증 코드를 읽지 않습니다.";
        gmail.Click+=(_,_)=>{
            try {LoginBrowser.ChooseGmail();}
            catch(Exception){note.Text="일반 Chrome을 열지 못했습니다. 평소 쓰는 Chrome의 Gmail에서 인증 메일을 확인하세요.";}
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
        try
        {
            var folder=Folder(root,key);
            if(!setup && !Directory.Exists(folder))return (null,Reconnect);
            if(setup){window.Show();window.UpdateLayout();}
            var hwnd=new WindowInteropHelper(window).EnsureHandle();
            var env=await CoreWebView2Environment.CreateAsync(null,folder).WaitAsync(end.Token);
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
                    using var stream=await e.Response.GetContentAsync().WaitAsync(end.Token);
                    if(stream==null || closed || end.IsCancellationRequested)return;
                    const int max=512*1024;
                    using var buffer=new MemoryStream();
                    byte[] chunk=new byte[8192];
                    int count;
                    // WebView2 delivers a COM stream on its UI apartment.
                    while((count=stream.Read(chunk,0,chunk.Length))>0)
                    {
                        if(buffer.Length+count>max)return;
                        buffer.Write(chunk,0,count);
                    }
                    var grants=Decode(buffer.ToArray(),limits);
                    if(grants!=null && !end.IsCancellationRequested)result.TrySetResult((grants,null));
                    else if(setup)note.Text="초기화권 목록을 확인하지 못했습니다. 계정과 주간 한도를 확인하세요.";
                }
                catch(Exception){ /* Navigation cancelled, browser closed or incomplete response. */ }
            };
            browser.NavigationCompleted+=(_,e)=>{
                if(!setup || closed || !e.IsSuccess)return;
                if(Uri.TryCreate(browser.Source,UriKind.Absolute,out var uri) && uri.Host=="claude.ai" &&
                    uri.AbsolutePath is "/" or "/new" or "/chats")browser.Navigate(Page);
            };
            retry.Click+=(_,_)=>browser.Navigate(Page);
            Resize();
            controller.IsVisible=setup;
            browser.Navigate(Page);
            return await result.Task.WaitAsync(end.Token);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(OperationCanceledException){return (null,closed ? null : Unavailable);}
        catch(Exception){return (null,Unavailable);}
        finally
        {
            end.Cancel();
            try{controller?.Close();}catch { }
            if(!closed)window.Close();
        }
    }
}
