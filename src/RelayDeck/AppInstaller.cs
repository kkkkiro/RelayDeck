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
        if(!Preferences.Same(self,Staged(self,id)))return;
        try
        {
            using var parent=Process.GetProcessById(parentId);
            var target=parent.MainModule?.FileName;
            if(target==null || !Preferences.Same(self,Staged(target,id)) || Preferences.Same(self,target) ||
                FileVersionInfo.GetVersionInfo(target).ProductName!="RelayDeck" ||
                File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))return;
            using var ready=EventWaitHandle.OpenExisting(Signal(id));
            ready.Set();
            if(!parent.WaitForExit(20000))return;
            ReplaceAndRestart(self,target,id);
        }
        catch(Exception)
        {
            MessageBox.Show("업데이트를 완료하지 못했습니다. 기존 RelayDeck 실행 파일 또는 같은 폴더의 백업을 확인하세요.",
                "RelayDeck",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }

    internal static void ReplaceAndRestart(string source,string target,Guid id)
    {
        var temp=Path.ChangeExtension(source,"new");
        var backup=target+"."+id.ToString("N")+".bak";
        File.Copy(source,temp);
        try
        {
            File.Replace(temp,target,backup);
            try
            {
                using var next=Start(target,"--updated",id.ToString("N"));
                if(next.WaitForExit(2500) && next.ExitCode!=0)throw new IOException();
            }
            catch
            {
                File.Replace(backup,target,null);
                using var previous=Start(target);
                throw;
            }
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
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
