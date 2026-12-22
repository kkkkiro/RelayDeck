using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;

namespace RelayDeck;

// The verified new executable performs the replacement only after the old
// process releases its file and dashboard mutex. No shell scripts or elevation.
internal static class AppInstaller
{
    static string Staged(string path,Guid id)=>Path.Combine(Path.GetDirectoryName(path)!, $".RelayDeck-{id:N}.exe");
    static string Signal(Guid id)=>@"Local\RelayDeckUpdate-"+id.ToString("N");
    internal static string StartupSignal(Guid id)=>@"Local\RelayDeckStarted-"+id.ToString("N");
    static Process Start(string path,params string[] args)
    {
        var options=new ProcessStartInfo(path){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)!};
        foreach(string arg in args)options.ArgumentList.Add(arg);
        return Process.Start(options)??throw new IOException();
    }

    internal static void Stage(AppRelease release,byte[] bytes)
    {
        if(!release.Matches(bytes))throw new InvalidDataException();
        var id=Guid.NewGuid();
        var path=Staged(Environment.ProcessPath!,id);
        using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id));
        using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))file.Write(bytes);
        try
        {
            using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            var info=FileVersionInfo.GetVersionInfo(path);
            if(info.ProductName!="RelayDeck" || info.ProductVersion?.Split('+')[0]!=release.Version ||
                !Convert.ToHexString(SHA256.HashData(file)).Equals(release.Digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            using var helper=Start(path,"--install-update",id.ToString("N"),Environment.ProcessId.ToString());
            if(!ready.WaitOne(12000))throw new IOException();
        }
        catch
        {
            try {File.Delete(path);}catch(IOException){}
            throw;
        }
    }

    internal static void Install(Guid id,int parentId)
    {
        var self=Environment.ProcessPath!;
        if(parentId<=0 || parentId==Environment.ProcessId || !Preferences.Same(self,Staged(self,id)))return;
        bool accepted=false;
        InstallResult result;
        try
        {
            using var parent=Process.GetProcessById(parentId);
            using var current=Process.GetCurrentProcess();
            if(parent.SessionId!=current.SessionId || parent.StartTime>current.StartTime)return;
            var target=parent.MainModule?.FileName;
            if(target==null || !Preferences.Same(self,Staged(target,id)) || Preferences.Same(self,target) ||
                FileVersionInfo.GetVersionInfo(target).ProductName!="RelayDeck" ||
                File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))return;
            using var ready=EventWaitHandle.OpenExisting(Signal(id));
            byte[] original=Digest(target);
            ready.Set();
            accepted=true;
            result=parent.WaitForExit(20000) ? ReplaceAndRestart(self,target,id,original) : InstallResult.ParentRunning;
        }
        catch(Exception)
        {
            if(!accepted)return; // Stage reports a failed handshake to the still-running dashboard.
            result=InstallResult.Failed;
        }
        if(result==InstallResult.Updated)return;
        DiagnosticsLog.Record(Preferences.Root,"update",result switch {
            InstallResult.RolledBack=>"rollback",InstallResult.Unchanged=>"recovered",_=>"failed"
        });
        string message=result switch {
            InstallResult.ParentRunning=>"기존 RelayDeck이 종료되지 않아 업데이트를 취소했습니다. 앱을 종료한 뒤 다시 시도하세요.",
            InstallResult.RolledBack=>"새 버전의 시작을 확인하지 못해 이전 버전으로 복구하고 다시 실행했습니다.",
            InstallResult.Unchanged=>"업데이트 파일을 교체하지 못해 기존 버전을 다시 실행했습니다. 실행 파일 폴더의 쓰기 권한을 확인하세요.",
            InstallResult.RestartFailed=>"기존 버전을 유지했지만 다시 실행하지 못했습니다. RelayDeck을 직접 열어 주세요.",
            _=>"업데이트를 완료하지 못했습니다. RelayDeck 실행 파일과 같은 폴더의 .bak 백업을 확인하세요."
        };
        MessageBox.Show(message,"RelayDeck",MessageBoxButton.OK,MessageBoxImage.Warning);
    }

    internal enum InstallResult { Updated, ParentRunning, RolledBack, Unchanged, RestartFailed, Failed }

    static byte[] Digest(string path)
    {
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        using var stream=File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    static Process StartVerified(string path,byte[] expected,params string[] args)
    {
        // Keep the verified executable read-locked until Process.Start has opened it.
        using var file=File.OpenRead(path);
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
            !SHA256.HashData(file).SequenceEqual(expected))throw new InvalidDataException();
        return Start(path,args);
    }

    static bool Missing(string path)
    {
        try {File.GetAttributes(path);return false;}
        catch(FileNotFoundException){return true;}
    }

    static bool Restore(string target,string backup,byte[] original,byte[]? replacement)
    {
        for(int attempt=0;;attempt++)
        {
            try
            {
                byte[]? current=Missing(target) ? null : Digest(target);
                if(current!=null && current.SequenceEqual(original))return false;
                if(replacement==null || (current!=null && !current.SequenceEqual(replacement)) ||
                    !Digest(backup).SequenceEqual(original))throw new InvalidDataException();
                if(current==null)File.Move(backup,target);
                else File.Replace(backup,target,null);
                return true;
            }
            // Windows may release an executable lock just after the process exits.
            catch(IOException e) when(attempt<10 && (e.HResult&0xffff) is 32 or 33){Thread.Sleep(100);}
        }
    }

    internal static InstallResult ReplaceAndRestart(string source,string target,Guid id,byte[] original,int timeoutMs=30000)
    {
        if(!Preferences.Same(source,Staged(target,id)) || Preferences.Same(source,target))return InstallResult.Failed;
        var temp=Path.ChangeExtension(source,"new");
        var backup=target+"."+id.ToString("N")+".bak";
        bool copied=false,attempted=false;
        byte[]? candidate=null;
        try
        {
            using var started=new EventWaitHandle(false,EventResetMode.ManualReset,StartupSignal(id),out bool fresh);
            if(!fresh || !Missing(backup))throw new IOException();
            candidate=Digest(source);
            File.Copy(source,temp);
            copied=true;
            if(!Digest(temp).SequenceEqual(candidate) || !Digest(target).SequenceEqual(original))
                throw new InvalidDataException();
            attempted=true;
            File.Replace(temp,target,backup);
            copied=false;
            if(!Digest(backup).SequenceEqual(original))return InstallResult.Failed;
            using var next=StartVerified(target,candidate,"--updated",id.ToString("N"));
            try
            {
                var timer=Stopwatch.StartNew();
                while(!next.HasExited && timer.ElapsedMilliseconds<timeoutMs)
                    if(started.WaitOne(100) && !next.HasExited)return InstallResult.Updated;
                // Only the handle from our own launch. Never reopen a PID,
                // stop another dashboard, or terminate descendants.
                if(!next.HasExited)next.Kill();
                if(!next.WaitForExit(5000))return InstallResult.Failed;
            }
            catch(Exception){if(!next.HasExited)return InstallResult.Failed;}
        }
        catch(Exception) { /* A partial replacement can leave either path in place. Inspect both below. */ }
        finally
        {
            if(copied)
                try {if(Digest(temp).SequenceEqual(candidate!))File.Delete(temp);}
                catch(Exception){}
        }

        bool restored;
        try {restored=Restore(target,backup,original,attempted ? candidate : null);}
        catch(Exception){return InstallResult.Failed;}
        try
        {
            using var previous=StartVerified(target,original);
            return restored ? InstallResult.RolledBack : InstallResult.Unchanged;
        }
        catch(InvalidDataException){return InstallResult.Failed;}
        catch(Exception){return InstallResult.RestartFailed;}
    }

    internal static async Task Cleanup(Guid id)
    {
        var self=Environment.ProcessPath!;
        var helper=Staged(self,id);
        if(Preferences.Same(self,helper))return;
        for(int i=0;i<10;i++)
        {
            await Task.Delay(1000);
            try
            {
                if(!File.Exists(helper) || File.GetAttributes(helper).HasFlag(FileAttributes.ReparsePoint))return;
                using(var current=File.OpenRead(self))
                using(var other=File.OpenRead(helper))
                    if(!SHA256.HashData(current).SequenceEqual(SHA256.HashData(other)))return;
                File.Delete(helper);
                return;
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
    }
}
