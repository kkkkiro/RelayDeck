using RelayDeck;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

internal static class LibrarySmoke
{
    internal static int Run(Application app,Preferences options,string root,string log,string mode)
    {
        options.Folder="";
        options.AutoSwitch=false;
        string work=Directory.CreateDirectory(Path.Combine(root,"프로젝트 공백 (01)")).FullName;
        string Write(int profile,string folder,string title)
        {
            var dir=Directory.CreateDirectory(Path.Combine(options.Profiles[profile].Directory,"projects","sample-"+Guid.NewGuid()));
            string file=Path.Combine(dir.FullName,Guid.NewGuid()+".jsonl");
            File.WriteAllLines(file,[JsonSerializer.Serialize(new {type="user",cwd=folder}),
                JsonSerializer.Serialize(new {type="custom-title",customTitle=title})]);
            return file;
        }
        string source=Write(0,work,"주문 내역 검색 속도 개선");
        string missing=Write(1,Path.Combine(root,"no-folder"),"지난 프로젝트");
        string live=Write(2,root,"실행 중 대화");
        string marker=Path.Combine(Directory.CreateDirectory(Path.Combine(options.Profiles[2].Directory,"sessions")).FullName,
            Environment.ProcessId+".json");
        using var self=Process.GetCurrentProcess();
        File.WriteAllText(marker,JsonSerializer.Serialize(new {pid=self.Id,procStart=self.StartTime.ToFileTimeUtc().ToString(),
            sessionId=Path.GetFileNameWithoutExtension(live),kind="interactive",entrypoint="claude-desktop"}));
        var window=new MainWindow(options,false,root){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        window.LibraryPanel.Opacity=0;
        async Task Wait(Func<bool> condition,string message)
        {
            for(int i=0;i<90;i++){if(condition())return;await Task.Delay(100);}
            throw new Exception(message);
        }
        async Task Pick(string query,string file,bool click=false)
        {
            window.LibraryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>window.Library.IsOpen && window.SessionList.Items.Count==3,"no shared list");
            window.Query.Text=query;
            await Wait(()=>window.SessionList.Items.Count==1,"search did not filter sessions");
            if(click)
            {
                window.SessionList.UpdateLayout();
                var row=window.SessionList.ItemContainerGenerator.ContainerFromIndex(0);
                window.SessionList.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
                    {RoutedEvent=UIElement.PreviewMouseLeftButtonUpEvent,Source=row});
            }
            else window.Query.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window.Query)!,0,Key.Enter)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent});
            if(window.Library.IsOpen || options.Current()?.FileName!=file)throw new Exception("incorrect search selection");
        }
        window.Loaded+=async (_,_)=>{
            try
            {
                var rows=window.Rows.Children.Cast<AccountRow>().ToArray();
                await Wait(()=>window.LibraryCount.Text=="3" && rows.All(r=>r.Who!=null && !r.Busy) &&
                    rows[2].Activity.Total==1,"library or CLI did not load");
                if(options.Conversations.Count!=0 || options.Folder!="")throw new Exception("discovery changed selection");
                if(mode=="recovery")await Pick("지난 프로젝트",missing,true);
                else if(mode=="library")
                {
                    await Pick("실행 중 대화",live);
                    if(!rows[2].OwnsSession || rows.Any(r=>r.Run.IsEnabled))throw new Exception("active desktop session not locked");
                    File.Delete(marker);
                    await Wait(()=>rows[1].Run.IsEnabled,"closing desktop session did not unlock");
                    await Pick("지난 프로젝트",missing);
                    if(!window.Folder.Text.Contains("원래 폴더 없음") || !options.Folder.StartsWith(Path.Combine(root,"Recovered")))
                        throw new Exception("missing project did not get a separate workspace");
                    await Pick("주문",source,true);
                    if(options.Folder!=work || !rows[1].Resume || !rows[1].Run.IsEnabled || Preferences.Load(root).Current()?.FileName!=source)
                        throw new Exception("wrong working folder or source");
                    window.NewSession.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(options.Current()!=null)throw new Exception("new chat did not clear selection");
                    await Pick("주문",source);
                }
                rows[1].Run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var command=Path.Combine(root,"command");
                await Wait(()=>File.Exists(command),"Claude Code did not start");
                await Task.Delay(200);
                var actual=File.ReadAllLines(command);
                var current=options.Current() ?? throw new Exception("missing shared conversation");
                string[] expected=mode switch {
                    "library"=>["B",work,"--resume",source],
                    "recovery"=>["B",Path.Combine(root,"Recovered",current.Id.ToString("D")),"--resume",missing],
                    _=>["B",Path.Combine(root,"Workspace"),"--session-id",current.Id.ToString("D")]
                };
                if(!actual.SequenceEqual(expected) || !rows[1].OwnsSession)throw new Exception("wrong CLI, profile, file or project");
                File.WriteAllText(log,"Folder-free launch and profile checks\nPASS\n");
                app.Shutdown(0);
            }
            catch(Exception error){File.WriteAllText(log,error.ToString());app.Shutdown(1);}
            finally {File.WriteAllText(Path.Combine(root,"finished"),"");}
        };
        return app.Run(window);
    }
}
