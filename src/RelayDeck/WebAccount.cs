using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace RelayDeck;

// Each account gets its own claude.ai window with a separate browser data directory.
// The user's regular browser profiles, and where it opens outside links, stay untouched.
// The user signs in to each window once. Never read or copy cookies.
internal static class WebAccount
{
    internal const string Page="https://claude.ai/";
    static readonly Dictionary<string,Process> windows=new(StringComparer.OrdinalIgnoreCase);

    // The email itself must not appear in a folder name or on a command line.
    internal static string? Folder(string root,string? email)=>string.IsNullOrWhiteSpace(email) ? null :
        Path.Combine(root,"WebProfiles",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())))[..16]);

    internal static bool Exists(string folder)=>File.Exists(Path.Combine(folder,"Local State"));

    internal static ProcessStartInfo Options(LoginBrowser browser,string folder)
    {
        if(!Path.IsPathFullyQualified(folder))throw new InvalidDataException();
        var start=new ProcessStartInfo(browser.Exe){UseShellExecute=false,ArgumentList={"--user-data-dir="+folder,
            "--no-first-run","--no-default-browser-check","--disable-background-mode","--app="+Page}};
        start.Environment.Remove(BrowserLogin.Channel);
        start.Environment.Remove("CLAUDE_CONFIG_DIR");
        return start;
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window,int command);

    // Reuse the window opened earlier instead of adding another one on every switch.
    internal static void Open(LoginBrowser browser,string folder)
    {
        if(windows.Remove(folder,out var existing))
        {
            existing.Refresh();
            if(!existing.HasExited && existing.MainWindowHandle is var window && window!=IntPtr.Zero)
            {
                windows[folder]=existing;
                if(IsIconic(window))ShowWindow(window,9); // SW_RESTORE
                SetForegroundWindow(window);
                return;
            }
            existing.Dispose();
        }
        Directory.CreateDirectory(folder);
        windows[folder]=Process.Start(Options(browser,folder)) ?? throw new IOException();
    }
}
