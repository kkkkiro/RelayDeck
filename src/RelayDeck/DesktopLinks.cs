using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace RelayDeck;

// Windows opens claude:// links without --user-data-dir, so a browser sign-in always
// reaches the default Desktop profile. When the user picks RelayDeck for these links,
// hand each one to the profile whose window is in use. Links may carry sign-in codes:
// never log, store or display them.
internal static class DesktopLinks
{
    internal const string Command="--desktop-link";
    internal const string ProgId="RelayDeck.ClaudeLink";
    const string AppName="RelayDeck";
    const string Capabilities=@"Software\RelayDeck\Capabilities";
    const int MaxLength=16384;

    internal static bool IsLink(string value)=>
        value.Length is >0 and <=MaxLength && !value.Any(c=>char.IsControl(c) || char.IsWhiteSpace(c) || c=='"') &&
        value.StartsWith("claude:",StringComparison.OrdinalIgnoreCase) &&
        Uri.TryCreate(value,UriKind.Absolute,out var uri) && uri.Scheme=="claude";

    // Handles the short-lived process that Windows starts for a link.
    internal static bool ForwardIfRequested(string[] args)
    {
        if(args.Length==0 || args[0]!=Command)return false;
        if(args is not [_,var link] || !IsLink(link))return true;
        try
        {
            var app=DesktopProfile.ApplicationPath();
            var target=Target(app);
            if(target==null)
            {
                Tell("Claude Desktop이 여러 개 열려 있어 링크를 보낼 창을 정할 수 없습니다. 사용할 Claude 창을 화면에 띄운 뒤 다시 시도하세요.");
                return true;
            }
            using var process=Process.Start(Options(app,target,link,Guides(Preferences.Root))) ?? throw new IOException();
        }
        catch(Exception)
        {
            Tell("링크를 Claude Desktop에 전달하지 못했습니다. Claude Desktop 설치와 실행 상태를 확인하세요.");
        }
        return true;
    }
    // Null means that several windows are open and none of them is identifiable.
    internal static DesktopProfile? Target(string app)
    {
        var profiles=Candidates();
        var open=profiles.Select(p=>(Profile:p,Pids:DesktopExit.Activity.CommandOwners(p,app).Select(i=>i.Pid).ToArray()))
            // The packaged default profile may keep its lock elsewhere, so trust a lock alone only for account folders.
            .Where(x=>x.Pids.Length>0 || (!x.Profile.Default && x.Profile.LockState==DesktopProfile.ProfileLock.Held)).ToArray();
        return open.Length==0 ? profiles[0] : Select(open,VisibleOwners());
    }
    static void Tell(string message)=>MessageBox.Show(message,AppName,MessageBoxButton.OK,MessageBoxImage.Warning);

    // Expired logins must still be reachable, so do not require a matching account here.
    static DesktopProfile[] Candidates()=>DesktopProfile.Directories()
        .Select((dir,i)=>new DesktopProfile("",dir,i==0,Guid.Empty,Guid.Empty)).ToArray();

    // The sign-in starts in a Claude window, which stays the topmost Claude window behind the browser.
    internal static DesktopProfile? Select((DesktopProfile Profile,int[] Pids)[] open,IEnumerable<int> windows)
    {
        if(open.Length==1)return open[0].Profile;
        foreach(int pid in windows)
            foreach(var item in open)
                if(item.Pids.Contains(pid))return item.Profile;
        return null;
    }

    // When a link opens a Desktop that was not running, its Code sessions get the model guides as well.
    // This process is not the dashboard: it reads whether the feature is on and names the plugin folder the
    // dashboard wrote. The hooks answer once the dashboard runs, and do nothing until then.
    internal static (string Folder,bool Use)? Guides(string root)
    {
        try
        {
            string plugin=Path.Combine(root,"GuidePlugin");
            // Off: the folder is taken out of a value this process inherited, as the dashboard's own launch does.
            return (plugin,Preferences.Load(root).ApplyModelGuides && ModelGuides.PluginUrl(plugin)!=null);
        }
        catch(Exception) { return null; }
    }

    internal static ProcessStartInfo Options(string app,DesktopProfile profile,string link,(string Folder,bool Use)? guides=null)
    {
        if(!IsLink(link))throw new InvalidDataException();
        var start=new ProcessStartInfo(app){UseShellExecute=false};
        ModelGuides.SetPlugin(start,guides);
        if(!profile.Default)start.ArgumentList.Add("--user-data-dir="+profile.Data);
        // Same separator as Claude's own registration: a link can never become a switch.
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(link);
        return start;
    }

    delegate bool WindowVisitor(IntPtr window,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visit,IntPtr state);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    static List<int> VisibleOwners()
    {
        var result=new List<int>(); // EnumWindows walks from the top of the Z order.
        EnumWindows((window,_)=>
        {
            if(IsWindowVisible(window) && GetWindowThreadProcessId(window,out int pid)!=0)result.Add(pid);
            return true;
        },IntPtr.Zero);
        return result;
    }

    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)]
    static extern int AssocQueryString(int flags,int kind,string association,string? extra,StringBuilder? output,ref uint length);
    internal static bool Connected
    {
        get
        {
            const int isProtocol=0x1000,progId=20;
            uint length=512;
            var output=new StringBuilder((int)length);
            return AssocQueryString(isProtocol,progId,"claude",null,output,ref length)==0 &&
                output.ToString().Equals(ProgId,StringComparison.OrdinalIgnoreCase);
        }
    }

    // This only offers RelayDeck as a choice. Windows lets nobody but the user pick the default.
    internal static void Register(string executable,RegistryKey? hive=null)
    {
        hive??=Registry.CurrentUser;
        using(var type=hive.CreateSubKey(@"Software\Classes\"+ProgId))
        {
            type.SetValue("","RelayDeck Claude 링크");
            type.SetValue("URL Protocol","");
            using var icon=type.CreateSubKey("DefaultIcon");
            icon.SetValue("",$"\"{executable}\",0");
            using var command=type.CreateSubKey(@"shell\open\command");
            command.SetValue("",$"\"{executable}\" {Command} \"%1\"");
        }
        using(var info=hive.CreateSubKey(Capabilities))
        {
            info.SetValue("ApplicationName",AppName);
            info.SetValue("ApplicationDescription","Claude 로그인 링크를 사용 중인 계정의 창으로 전달합니다.");
            using var links=info.CreateSubKey("UrlAssociations");
            links.SetValue("claude",ProgId);
        }
        using var apps=hive.CreateSubKey(@"Software\RegisteredApplications");
        apps.SetValue(AppName,Capabilities);
    }

    // Keep a chosen registration working after the executable has been moved.
    internal static void Refresh()
    {
        try
        {
            using var existing=Registry.CurrentUser.OpenSubKey(@"Software\Classes\"+ProgId);
            if(existing!=null && Environment.ProcessPath is {} exe)Register(exe);
        }
        catch(Exception ex) when(DesktopProfile.FileError(ex)) { }
    }

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int change,uint flags,IntPtr first,IntPtr second);
    internal static void Connect()
    {
        Register(Environment.ProcessPath ?? throw new IOException());
        SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero); // SHCNE_ASSOCCHANGED
        using var page=Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser="+AppName){UseShellExecute=true});
    }
}
