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
