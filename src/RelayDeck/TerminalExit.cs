using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelayDeck;

// Request the documented interactive exit in an otherwise private Claude console.
// Never type a command, send input to a focused window, or force-terminate a process.
internal static class TerminalExit
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList([Out] uint[] ids,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,EntryPoint="CreateFileW",ExactSpelling=true)]
    static extern SafeFileHandle OpenInput(string path,uint access,uint share,nint security,uint disposition,uint flags,nint template);
    [DllImport("kernel32.dll")] static extern bool GetNumberOfConsoleInputEvents(SafeFileHandle input,out uint count);
    [DllImport("kernel32.dll",EntryPoint="WriteConsoleInputW",ExactSpelling=true)]
    static extern bool WriteKeys(SafeFileHandle input,[In] KeyEvent[] events,uint count,out uint written);
    [StructLayout(LayoutKind.Explicit,Size=20)]
    struct KeyEvent
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(4)] public int Down;
        [FieldOffset(8)] public ushort Repeat;
        [FieldOffset(10)] public ushort Code;
        [FieldOffset(12)] public ushort Scan;
        [FieldOffset(14)] public ushort Character;
        [FieldOffset(16)] public uint Modifiers;
    }

    internal static bool PrivateConsole(uint pid)
    {
        uint[] ids=new uint[3];
        return GetConsoleProcessList(ids,3)==2 && ids.Contains((uint)Environment.ProcessId) && ids.Contains(pid);
    }

    public static bool Request(Process child,long startUtc)
    {
        uint pid=(uint)child.Id;
        if(startUtc==0 || child.HasExited || child.StartTime.ToUniversalTime().Ticks!=startUtc || !AttachConsole(pid))
            return false;
        try
        {
            if(!PrivateConsole(pid) || child.HasExited)return false;
            using var input=OpenInput("CONIN$",0xc0000000,3,0,3,0,0);
            if(input.IsInvalid || !GetNumberOfConsoleInputEvents(input,out var pending) || pending!=0)return false;
            var down=new KeyEvent { Type=1,Down=1,Repeat=1,Code=0x44,Scan=0x20,Character=4,Modifiers=8 };
            var up=down; up.Down=0;
            KeyEvent[] keys=[down,up,down,up];
            return PrivateConsole(pid) && !child.HasExited && WriteKeys(input,keys,4,out uint written) && written==4;
        }
        finally {FreeConsole();}
    }
}
