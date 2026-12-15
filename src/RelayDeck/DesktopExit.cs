using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FileTime=System.Runtime.InteropServices.ComTypes.FILETIME;

namespace RelayDeck;

// A Desktop window may live in the notification area after its X button is pressed.
// Ask Windows for the owners of these specific profiles' lock files, including hidden windows.
internal static class DesktopExit
{
    [StructLayout(LayoutKind.Sequential)]
    struct Instance { public int Pid; public FileTime Created; }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Owner
    {
        public Instance App;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string Service;
        public uint Type,Status,Session,Restartable;
    }
    [DllImport("rstrtmgr",CharSet=CharSet.Unicode)] static extern int RmStartSession(out uint handle,int flags,StringBuilder key);
    [DllImport("rstrtmgr",CharSet=CharSet.Unicode)] static extern int RmRegisterResources(uint handle,uint fileCount,
        string[]? files,uint appCount,Instance[]? apps,uint serviceCount,IntPtr services);
    [DllImport("rstrtmgr",CharSet=CharSet.Unicode)] static extern int RmGetList(uint handle,out uint needed,
        ref uint count,[In,Out] Owner[] items,ref uint reason);
    [DllImport("rstrtmgr")] static extern int RmShutdown(uint handle,uint flags,IntPtr progress);
    [DllImport("rstrtmgr")] static extern int RmEndSession(uint handle);

    static InvalidOperationException Unverified()=>new("기존 Desktop을 안전하게 확인할 수 없어 전환을 중단했습니다. 트레이에서 종료한 뒤 다시 실행하세요.");
    static uint Start()
    {
        if(RmStartSession(out var handle,0,new StringBuilder(33))!=0)throw Unverified();
        return handle;
    }
    static Instance[] Owners(DesktopProfile[] profiles,string executable)
    {
        var files=profiles.Where(d=>d.Open).Select(d=>Path.Combine(d.Data,"lockfile")).ToArray();
        if(files.Length==0)return [];
        uint handle=Start();
        try
        {
            if(RmRegisterResources(handle,(uint)files.Length,files,0,null,0,IntPtr.Zero)!=0)throw Unverified();
            var owners=new Owner[Math.Max(16,files.Length*2)];
            uint count=(uint)owners.Length,reason=0;
            if(RmGetList(handle,out _,ref count,owners,ref reason)!=0 || count==0)throw Unverified();
            var result=owners.Take((int)count).Select(o=>o.App).DistinctBy(a=>a.Pid).ToArray();
            using var self=Process.GetCurrentProcess();
            foreach(var app in result)
            {
                using var p=Process.GetProcessById(app.Pid);
                long started=((long)app.Created.dwHighDateTime<<32)|(uint)app.Created.dwLowDateTime;
                if(p.Id==self.Id || p.SessionId!=self.SessionId || p.StartTime.ToFileTimeUtc()!=started ||
                    p.MainModule?.FileName is not {} path || !Preferences.Same(path,executable))throw Unverified();
            }
            return result;
        }
        finally {RmEndSession(handle);}
    }
    internal static int Count(DesktopProfile[] profiles,string executable)=>Owners(profiles,executable).Length;

    // A profile may own dozens of worker processes, or none. Verify the app that
    // owns its lock and cache that PID/start-time pair only while it stays live.
    internal sealed class Activity
    {
        Dictionary<DesktopProfile,Instance[]> verified=[];

        [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr CommandLineToArgvW(string command,out int count);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);

        internal static bool MatchesCommand(DesktopProfile profile,string command)
        {
            if(string.IsNullOrWhiteSpace(command))return false;
            var args=CommandLineToArgvW(command,out int count);
            if(args==IntPtr.Zero)return false;
            try
            {
                const string flag="--user-data-dir=";
                string? data=null;
                for(int i=1;i<count;i++)
                {
                    var arg=Marshal.PtrToStringUni(Marshal.ReadIntPtr(args,i*IntPtr.Size)) ?? "";
                    if(arg.StartsWith("--type=",StringComparison.OrdinalIgnoreCase) || arg=="--type")return false;
                    if(!arg.StartsWith("--user-data-dir",StringComparison.OrdinalIgnoreCase))continue;
                    if(data!=null || !arg.StartsWith(flag,StringComparison.OrdinalIgnoreCase))return false;
                    data=arg[flag.Length..];
                }
                return data==null ? profile.Default :
                    Path.IsPathFullyQualified(data) && Preferences.Same(data,profile.Data);
            }
            finally {LocalFree(args);}
        }

        // On some Windows installations Restart Manager reports only System for
        // the lock. This fallback is for the indicator only, never for shutdown.
        static Instance[] DisplayOwners(DesktopProfile profile,string exe)
        {
            try {return Owners([profile],exe);}
            catch(Exception e) when(e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                if(!Path.GetFileName(exe).Equals("Claude.exe",StringComparison.OrdinalIgnoreCase))return [];
            }
            var type=Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if(type==null)return [];
            using var self=Process.GetCurrentProcess();
            dynamic locator=Activator.CreateInstance(type)!;
            dynamic service=locator.ConnectServer(".",@"root\cimv2");
            dynamic list=service.ExecQuery("SELECT ProcessId,CommandLine,ExecutablePath FROM Win32_Process "+
                $"WHERE Name='Claude.exe' AND SessionId={self.SessionId}");
            foreach(dynamic candidate in list)
            {
                try
                {
                    // Resolve by name on the current WMI object. Cached dynamic
                    // property dispatch can fail when the next query returns a new object.
                    dynamic properties=candidate.Properties_;
                    if((string?)properties.Item("ExecutablePath").Value is not {} path || !Preferences.Same(path,exe) ||
                        (string?)properties.Item("CommandLine").Value is not {} args || !MatchesCommand(profile,args))continue;
                    using var proc=Process.GetProcessById((int)properties.Item("ProcessId").Value);
                    if(proc.SessionId!=self.SessionId || proc.MainModule?.FileName is not {} image ||
                        !Preferences.Same(image,exe) || proc.HasExited)continue;
                    long start=proc.StartTime.ToFileTimeUtc();
                    return [new Instance {Pid=proc.Id,Created=new FileTime{dwHighDateTime=(int)(start>>32),dwLowDateTime=(int)start}}];
                }
                catch(Exception ex) when(ScanError(ex))
                {
                    // An inaccessible or already exited child must not hide the main process.
                }
            }
            return [];
        }

        static bool ScanError(Exception ex)=>DesktopProfile.FileError(ex) || ex is InvalidOperationException or
            System.ComponentModel.Win32Exception or COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

        internal HashSet<string> Scan(IEnumerable<DesktopProfile> profiles,string? executable)
        {
            Dictionary<DesktopProfile,Instance[]> next=[];
            HashSet<string> active=new(StringComparer.OrdinalIgnoreCase);
            foreach(var profile in profiles.DistinctBy(p=>p.Data,StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if(!profile.Open)continue;
                    if(!verified.TryGetValue(profile,out var owners) || !owners.Any(Alive))
                        owners=DisplayOwners(profile,executable??DesktopProfile.ApplicationPath());
                    if(owners.Length==0 || !profile.Open)continue;
                    next[profile]=owners;
                    active.Add(profile.Config);
                }
                catch(Exception ex) when(ScanError(ex))
                {
                    // Missing or inaccessible ownership is never evidence of a running account.
                }
            }
            verified=next;
            return active;
        }
    }

    static bool Alive(Instance app)
    {
        try
        {
            using var process=Process.GetProcessById(app.Pid);
            long started=((long)app.Created.dwHighDateTime<<32)|(uint)app.Created.dwLowDateTime;
            return !process.HasExited && process.StartTime.ToFileTimeUtc()==started;
        }
        catch(ArgumentException){return false;}
        catch(InvalidOperationException){return false;}
    }

    public static void Close(DesktopProfile[] profiles,string executable,bool force,CancellationToken token)
    {
        var apps=Owners(profiles,executable);
        if(apps.Length==0)return;
        token.ThrowIfCancellationRequested();
        // Bind shutdown to validated PID + process creation time. Never close a process by name.
        uint handle=Start();
        try
        {
            if(RmRegisterResources(handle,0,null,(uint)apps.Length,apps,0,IntPtr.Zero)!=0)throw Unverified();
            token.ThrowIfCancellationRequested();
            RmShutdown(handle,force ? 1u : 0u,IntPtr.Zero);
        }
        finally {RmEndSession(handle);}
        for(int i=0;i<50 && (profiles.Any(d=>d.Open) || apps.Any(Alive));i++)
        {
            token.ThrowIfCancellationRequested();
            Thread.Sleep(100);
        }
        if(!profiles.Any(d=>d.Open) && apps.Any(Alive))throw Unverified();
    }
}
