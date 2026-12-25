using System.Windows;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace RelayDeck;

internal sealed class DashboardTray : IDisposable
{
    internal const string Signal=@"Local\RelayDeck_ShowDashboard_96382C0C";
    readonly EventWaitHandle activate;
    readonly RegisteredWaitHandle listener;
    readonly Forms.NotifyIcon icon;
    readonly Forms.ContextMenuStrip menu;
    readonly System.Drawing.Icon image;

    public DashboardTray(Dispatcher dispatcher,Action show,Action refresh,Action quit,string signal=Signal)
    {
        image=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone();
        menu=new Forms.ContextMenuStrip();
        menu.Items.Add("RelayDeck 열기",null,(_,_)=>show());
        menu.Items.Add("한도 새로고침",null,(_,_)=>refresh());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("종료",null,(_,_)=>quit());
        icon=new Forms.NotifyIcon { Text="RelayDeck",Icon=image,ContextMenuStrip=menu };
        icon.MouseClick+=(_,e)=>{if(e.Button==Forms.MouseButtons.Left)show();};
        icon.BalloonTipClicked+=(_,_)=>show();
        activate=new(false,EventResetMode.AutoReset,signal);
        listener=ThreadPool.RegisterWaitForSingleObject(activate,(_,_)=>dispatcher.BeginInvoke(show),null,Timeout.Infinite,false);
        icon.Visible=true;
    }

    public static bool TryShowExisting(string signal=Signal)
    {
        try
        {
            if(!EventWaitHandle.TryOpenExisting(signal,out var handle))return false;
            using(handle)return handle.Set();
        }
        catch(UnauthorizedAccessException){return false;}
    }

    public static bool HideOnClose(bool optedIn,bool available,bool exiting,bool updating)=>
        optedIn && available && !exiting && !updating;

    public void Notify(string message,string title="RelayDeck · 한도 알림",bool warning=true)=>icon.ShowBalloonTip(8000,title,
        message.Length>240 ? message[..239]+"…" : message,warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        listener.Unregister(null);
        activate.Dispose();
        icon.Visible=false;
        icon.Dispose();
        menu.Dispose();
        image.Dispose();
    }
}

public partial class MainWindow
{
    DashboardTray? tray;
    internal string? TraySignal {get;init;}
    internal Action<string>? PostNotification {get;init;}
    bool exiting;
    readonly List<string> notifications=[];
    readonly DispatcherTimer notifyDelay=new() { Interval=TimeSpan.FromSeconds(2) };

    void ConfigureTray()
    {
        if((testRoot!=null && TraySignal==null) || !sessionClock.IsEnabled)return;
        if(!settings.LimitNotifications){notifyDelay.Stop();notifications.Clear();}
        if(!settings.KeepInTray && !settings.LimitNotifications)
        {
            tray?.Dispose();
            tray=null;
            return;
        }
        if(tray!=null)return;
        try
        {
            tray=new DashboardTray(Dispatcher,ShowDashboard,async ()=>{
                if(Refresh.IsEnabled && !installing && !closed.IsCancellationRequested && IsEnabled)await RefreshAll();
            },()=>{
                if(!IsEnabled || installing || OwnedWindows.Count>0){ShowDashboard();return;}
                exiting=true;
                Close();
            },TraySignal??DashboardTray.Signal);
        }
        catch(Exception)
        {
            DiagnosticsLog.Record(storageRoot,"tray","unavailable");
            Warn("알림 영역 아이콘을 만들 수 없어 창을 닫으면 앱이 종료됩니다.");
        }
    }

    void ShowDashboard()
    {
        if(closed.IsCancellationRequested)return;
        if(!IsVisible)Show();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        (OwnedWindows.OfType<Window>().LastOrDefault(w=>w.IsVisible)??this).Activate();
    }

    void StartTray()
    {
        ConfigureTray();
        void EndSession(object? sender,SessionEndingCancelEventArgs args)=>exiting=true;
        Application.Current.SessionEnding+=EndSession;
        Closing+=(_,e)=>{
            if(!DashboardTray.HideOnClose(settings.KeepInTray,tray!=null,exiting,installing))return;
            e.Cancel=true;
            Hide();
        };
        Closed+=(_,_)=>{
            Application.Current.SessionEnding-=EndSession;
            notifyDelay.Stop();
            tray?.Dispose();
            tray=null;
        };
        notifyDelay.Tick+=(_,_)=>{
            notifyDelay.Stop();
            if(settings.LimitNotifications && notifications.Count>0)
            {
                try
                {
                    var message=string.Join("\n",notifications);
                    if(PostNotification!=null)PostNotification(message);
                    else tray?.Notify(message);
                }
                catch(Exception){DiagnosticsLog.Record(storageRoot,"tray","failed");}
            }
            notifications.Clear();
        };
    }

    void RecordUsage(AccountRow row)
    {
        if(closed.IsCancellationRequested || !accounts.Contains(row))return;
        if(row.Error!=null)DiagnosticsLog.Record(storageRoot,"usage","failed");
        var message=insights.Record(row,Now);
        if(message==null || !settings.LimitNotifications || tray==null)return;
        string label=row.Profile.Label;
        if(label.Contains('@'))label="계정 "+(accounts.IndexOf(row)+1);
        notifications.Add(label+" · "+message);
        notifyDelay.Start();
    }
}
