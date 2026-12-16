using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;

namespace RelayDeck;

// Only the auth login child has BROWSER set to this executable. The short-lived
// callback passes one URL to the requesting dashboard and never starts a second UI.
internal static class BrowserLogin
{
    internal const string Channel="RELAYDECK_LOGIN_CHANNEL";
    const int MaxLength=16384;
    static string Pipe(Guid id)=>"RelayDeck-Login-"+id.ToString("N");

    internal static bool IsLoginUrl(string value) =>
        value.Length is >0 and <=MaxLength && !value.Any(c=>char.IsControl(c) || char.IsWhiteSpace(c) || c is '"' or '\\') &&
        Uri.TryCreate(value,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.IsDefaultPort &&
        uri.UserInfo=="" && uri.Host is "claude.com" or "claude.ai" or "platform.claude.com" or "console.anthropic.com" &&
        uri.AbsolutePath is "/cai/oauth/authorize" or "/oauth/authorize" && uri.Query.Length>1;

    internal static bool ForwardIfRequested(string[] args)
    {
        if(!Guid.TryParseExact(Environment.GetEnvironmentVariable(Channel),"N",out var id))return false;
        try
        {
            using var client=new NamedPipeClientStream(".",Pipe(id),PipeDirection.Out,PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            if(args is [var address] && IsLoginUrl(address))client.Write(Encoding.UTF8.GetBytes(address));
        }
        catch(IOException) { }
        catch(TimeoutException) { }
        catch(UnauthorizedAccessException) { }
        return true;
    }

    static async Task<string> Receive(NamedPipeServerStream pipe,CancellationToken token)
    {
        await pipe.WaitForConnectionAsync(token);
        using var reader=new StreamReader(pipe,Encoding.UTF8,false,1024,leaveOpen:true);
        var buffer=new char[MaxLength+1];
        int n=await reader.ReadBlockAsync(buffer.AsMemory(),token);
        string url=new(buffer,0,n);
        return IsLoginUrl(url) ? url : throw new InvalidDataException();
    }

    public static async Task Run(ProcessStartInfo start,Action<string> open,Action failed,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var channel=Guid.NewGuid();
        start.Environment["BROWSER"]=Environment.ProcessPath ?? throw new IOException();
        start.Environment[Channel]=channel.ToString("N");
        using var pipe=new NamedPipeServerStream(Pipe(channel),PipeDirection.In,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var login=Process.Start(start) ?? throw new IOException();
        var exit=login.WaitForExitAsync(token);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var callback=Receive(pipe,timeout.Token);
        try
        {
            if(await Task.WhenAny(callback,exit)==callback)
            {
                var url=await callback;
                token.ThrowIfCancellationRequested();
                if(!login.HasExited)open(url);
            }
        }
        catch(Exception) when(!token.IsCancellationRequested)
        {
            // Keep the official login terminal available for manual sign-in.
            failed();
        }
        finally { timeout.Cancel(); }
        await exit;
    }
}

internal enum LoginMode { Regular, Private }

internal sealed record LoginBrowser(string Exe,bool Edge,LoginMode Mode)
{
    static bool ModeBlocked(string policy,string name,LoginMode mode)
    {
        foreach(string hive in new[]{"HKEY_LOCAL_MACHINE","HKEY_CURRENT_USER"})
            if(Registry.GetValue(hive+@"\SOFTWARE\Policies\"+policy,name,null) is int setting &&
                (mode==LoginMode.Private ? setting==1 : setting==2))return true;
        return false;
    }

    internal static LoginBrowser? Resolve(LoginMode mode)
    {
        foreach(bool edge in new[]{false,true})
        {
            if(edge ? ModeBlocked(@"Microsoft\Edge","InPrivateModeAvailability",mode)
                    : ModeBlocked(@"Google\Chrome","IncognitoModeAvailability",mode))continue;
            string relative=edge ? @"Microsoft\Edge\Application\msedge.exe" : @"Google\Chrome\Application\chrome.exe";
            foreach(var folder in new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.LocalApplicationData})
            {
                string root=Environment.GetFolderPath(folder);
                if(!Path.IsPathFullyQualified(root))continue;
                string path=Path.Combine(root,relative);
                if(File.Exists(path))return new(path,edge,mode);
            }
        }
        return null;
    }

    // Gmail is selected by the user in regular Chrome. No mailbox identifier,
    // redirect supplied by a page, or authentication material is passed here.
    internal ProcessStartInfo GmailOptions()
    {
        if(Edge || Mode!=LoginMode.Regular)throw new InvalidOperationException();
        var start=new ProcessStartInfo(Exe){UseShellExecute=false};
        start.ArgumentList.Add("https://accounts.google.com/AccountChooser?service=mail&continue=https%3A%2F%2Fmail.google.com%2Fmail%2F");
        start.Environment.Remove(BrowserLogin.Channel);
        Claude.SetAccount(start,null);
        return start;
    }

    internal static void ChooseGmail()
    {
        var chrome=Resolve(LoginMode.Regular)??throw new FileNotFoundException();
        using var process=Process.Start(chrome.GmailOptions())??throw new IOException();
    }

    internal ProcessStartInfo Options(string url,string? directory=null)
    {
        if(!BrowserLogin.IsLoginUrl(url))throw new InvalidDataException();
        var start=new ProcessStartInfo(Exe){UseShellExecute=false};
        // A normal window uses the browser's existing profile. Only an explicit
        // private login gets a disposable profile, separate from other private windows.
        if(Mode==LoginMode.Private)
        {
            if(directory==null || !Path.IsPathFullyQualified(directory))throw new InvalidDataException();
            start.WorkingDirectory=directory;
            start.ArgumentList.Add("--user-data-dir="+directory);
            start.ArgumentList.Add(Edge ? "--inprivate" : "--incognito");
            start.ArgumentList.Add("--no-first-run");
            start.ArgumentList.Add("--no-default-browser-check");
            start.ArgumentList.Add("--disable-background-mode");
        }
        start.ArgumentList.Add("--new-window");
        start.ArgumentList.Add(url);
        start.Environment.Remove(BrowserLogin.Channel);
        start.Environment.Remove("CLAUDE_CONFIG_DIR");
        return start;
    }

    public void Open(string url)
    {
        if(Mode==LoginMode.Regular)
        {
            using var browser=Process.Start(Options(url)) ?? throw new IOException();
            return;
        }
        var temp=Directory.CreateTempSubdirectory("RelayDeck-Login-");
        try
        {
            var process=Process.Start(Options(url,temp.FullName)) ?? throw new IOException();
            _=Cleanup(process,temp);
        }
        catch
        {
            _=Cleanup(null,temp);
            throw;
        }
    }

    // Only clean this launch's randomly created scratch directory after its browser exits.
    static async Task Cleanup(Process? browser,DirectoryInfo temp)
    {
        if(browser!=null)
        {
            using(browser)
            {
                try {await browser.WaitForExitAsync().ConfigureAwait(false);}
                catch {return;}
            }
        }
        for(int retry=0;retry<5;retry++)
        {
            await Task.Delay(500).ConfigureAwait(false);
            try
            {
                temp.Refresh();
                if(!temp.Exists || temp.LinkTarget!=null)return;
                temp.Delete(recursive:true);
                return;
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }
    }
}
