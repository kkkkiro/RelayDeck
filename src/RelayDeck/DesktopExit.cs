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
    internal struct Instance(int pid,long started)
    {
        public int Pid=pid;
        public FileTime Created=new(){dwHighDateTime=(int)(started>>32),dwLowDateTime=(int)started};
        public readonly long StartTime=>((long)Created.dwHighDateTime<<32)|(uint)Created.dwLowDateTime;
    }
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
    static Instance[] Registered(uint handle)
    {
        var owners=new Owner[16];
        uint count=(uint)owners.Length,reason=0;
        int code=RmGetList(handle,out var needed,ref count,owners,ref reason);
        if(code==234 && needed>owners.Length && needed<=1024) // ERROR_MORE_DATA
        {
            owners=new Owner[needed];
            count=needed;
            code=RmGetList(handle,out _,ref count,owners,ref reason);
        }
        if(code!=0 || count==0)throw Unverified();
        return owners.Take((int)count).Select(o=>o.App).ToArray();
    }

    // A packaged Desktop may have its lock attributed to System (PID 4).
    // Never accept System itself, an empty lookup, or conflicting identities.
    internal static Instance SelectOwner(Instance[] locks,Instance[] candidates)
    {
        if(locks is not [var owner] || candidates is not [var main] || main.Pid<=4 ||
           main.StartTime<=0 || (owner.Pid!=4 && !main.Equals(owner)))throw Unverified();
        return main;
    }

    internal static Instance OwnerFor(DesktopProfile profile,string executable)
    {
        if(profile.LockState!=DesktopProfile.ProfileLock.Held)throw Unverified();
        Instance[] locks;
        uint handle=Start();
        try
        {
            if(RmRegisterResources(handle,1,[Path.Combine(profile.Data,"lockfile")],0,null,0,IntPtr.Zero)!=0)throw Unverified();
            locks=Registered(handle);
        }
        finally {RmEndSession(handle);}
        var candidates=Path.GetFileName(executable).Equals("Claude.exe",StringComparison.OrdinalIgnoreCase)
            ? Activity.CommandOwners(profile,executable) : locks;
        var app=SelectOwner(locks,candidates);
        using var self=Process.GetCurrentProcess();
        using var p=Process.GetProcessById(app.Pid);
        if(p.Id==self.Id || p.SessionId!=self.SessionId || p.StartTime.ToFileTimeUtc()!=app.StartTime ||
            p.MainModule?.FileName is not {} path || !Preferences.Same(path,executable) || p.HasExited ||
            profile.LockState!=DesktopProfile.ProfileLock.Held)throw Unverified();
        return app;
    }

    internal static int Count(DesktopProfile[] profiles,string executable)=>
        Prepare(profiles,executable,shutdown:false,force:false,CancellationToken.None).Length;

    // A profile may own dozens of worker processes, or none. Verify the app that
    // owns its lock and cache that PID/start-time pair only while it stays live.
    internal sealed class Activity
    {
        Dictionary<DesktopProfile,Instance> verified=[];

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
                    if(arg.StartsWith("--type=",StringComparison.OrdinalIgnoreCase) || arg.Equals("--type",StringComparison.OrdinalIgnoreCase))return false;
                    if(!arg.StartsWith("--user-data-dir",StringComparison.OrdinalIgnoreCase))continue;
                    if(data!=null || !arg.StartsWith(flag,StringComparison.OrdinalIgnoreCase))return false;
                    data=arg[flag.Length..];
                }
                return data==null ? profile.Default :
                    Path.IsPathFullyQualified(data) && Preferences.Same(data,profile.Data);
            }
            finally {LocalFree(args);}
        }

        internal static Instance[] CommandOwners(DesktopProfile profile,string exe)
        {
            var type=Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if(type==null)return [];
            using var self=Process.GetCurrentProcess();
            var matches=new List<Instance>();
            dynamic locator=Activator.CreateInstance(type)!;
            dynamic service=locator.ConnectServer(".",@"root\cimv2");
            long snapshot=DateTime.UtcNow.ToFileTimeUtc();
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
                    if(start<=snapshot)matches.Add(new(proc.Id,start));
                }
                catch(Exception ex) when(ScanError(ex))
                {
                    // An inaccessible or already exited child must not hide the main process.
                }
            }
            return matches.ToArray();
        }

        static bool ScanError(Exception ex)=>DesktopProfile.FileError(ex) || ex is InvalidOperationException or
            System.ComponentModel.Win32Exception or COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

        internal HashSet<string> Scan(IEnumerable<DesktopProfile> profiles,string? executable)
        {
            Dictionary<DesktopProfile,Instance> next=[];
            HashSet<string> active=new(StringComparer.OrdinalIgnoreCase);
            foreach(var profile in profiles.DistinctBy(p=>p.Data,StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if(profile.LockState!=DesktopProfile.ProfileLock.Held)continue;
                    if(!verified.TryGetValue(profile,out var owner) || !Alive(owner))
                        owner=OwnerFor(profile,executable??DesktopProfile.ApplicationPath());
                    next[profile]=owner;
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
            return !process.HasExited && process.StartTime.ToFileTimeUtc()==app.StartTime;
        }
        catch(ArgumentException){return false;}
        catch(InvalidOperationException){return false;}
    }

    static Instance[] Prepare(DesktopProfile[] profiles,string executable,bool shutdown,bool force,CancellationToken token)
    {
        var open=profiles.Where(d=>d.Open).ToArray();
        if(open.Length==0)return [];
        var apps=open.Select(d=>OwnerFor(d,executable)).ToArray();
        if(apps.Select(a=>a.Pid).Distinct().Count()!=open.Length)throw Unverified();
        token.ThrowIfCancellationRequested();
        // Bind shutdown to validated PID + process creation time. Never close a process by name.
        uint handle=Start();
        try
        {
            if(RmRegisterResources(handle,0,null,(uint)apps.Length,apps,0,IntPtr.Zero)!=0)throw Unverified();
            var registered=Registered(handle);
            if(registered.Length!=apps.Length || !apps.ToHashSet().SetEquals(registered) ||
                !profiles.Where(d=>d.Open).SequenceEqual(open) ||
                open.Any(d=>d.LockState!=DesktopProfile.ProfileLock.Held || !d.Matches() || !d.Ordinary()) ||
                !apps.All(Alive))throw Unverified();
            token.ThrowIfCancellationRequested();
            if(shutdown)RmShutdown(handle,force ? 1u : 0u,IntPtr.Zero);
            return apps;
        }
        finally {RmEndSession(handle);}
    }

    public static void Close(DesktopProfile[] profiles,string executable,bool force,CancellationToken token)
    {
        var apps=Prepare(profiles,executable,shutdown:true,force,token);
        if(apps.Length==0)return;
        for(int i=0;i<50 && (profiles.Any(d=>d.Open) || apps.Any(Alive));i++)
        {
            token.ThrowIfCancellationRequested();
            Thread.Sleep(100);
        }
        if(!profiles.Any(d=>d.Open) && apps.Any(Alive))throw Unverified();
    }
}
