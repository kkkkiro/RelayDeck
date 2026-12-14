using System.Windows;

namespace RelayDeck;

public partial class MainWindow
{
    readonly Dictionary<Guid,RelayWatch> watches=[];
    readonly SemaphoreSlim transfers=new(1);
    string relayMessage="";

    bool InTransfer(Conversation s) => watches.TryGetValue(s.Id,out var watch) && watch.Pending;
    bool Active(RelayWatch w) => watches.GetValueOrDefault(w.Session.Id)==w &&
        settings.Conversations.Contains(w.Session) && RelayPolicy.Allowed(settings,w.Profile,w.User) &&
        accounts.Any(r=>r.Profile==w.Profile && r.Who==w.User && !r.SigningIn);

    void UpdateRelay()
    {
        LaunchLabel.Text=settings.TerminalMode ? "자동 전환" : "Claude Desktop";
        if(!settings.TerminalMode)
        {
            RelayPanel.Visibility=Visibility.Visible;
            CancelRelay.Visibility=Visibility.Collapsed;
            RelayText.Text="앱에 로그인된 계정으로 열립니다. 계정별 실행과 자동 전환은 설정에서 터미널을 선택하면 사용할 수 있습니다.";
            return;
        }
        RelayPanel.Visibility=settings.AutoSwitch ? Visibility.Visible : Visibility.Collapsed;
        if(!settings.AutoSwitch)return;
        CancelRelay.Visibility=watches.Values.Any(w=>w.Pending) ? Visibility.Visible : Visibility.Collapsed;
        int count=accounts.Where(a=>RelayPolicy.Allowed(settings,a.Profile,a.Who))
            .Select(a=>a.Who!.Email).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var current=settings.Current();
        var watch=current==null ? null : watches.GetValueOrDefault(current.Id);
        string priority=Ui.SwitchPriority(settings.PreferSoonestReset);
        RelayText.Text=!settings.Share ? "모든 세션 공유를 켜면 자동 전환을 사용할 수 있습니다." :
            Outside(current)!=null ? "외부에서 열린 대화입니다. 해당 창을 닫고 이곳에서 이어가면 자동 전환을 사용할 수 있습니다." :
            relayMessage!="" ? relayMessage :
            count<2 ? "설정에서 로그인한 계정을 2개 이상 선택하세요." :
            watch!=null && Active(watch) ? watch.Confirmed
                ? $"{watch.Profile.Label} · 한도 오류 감지 중  ·  참여 계정 {count}개  ·  {priority}"
                : "Claude Code 연결 대기 중 · 터미널의 초기 안내와 훅 설정을 확인하세요." :
            current?.Pid>0 ? "현재 창은 자동 전환 대상이 아닙니다. 선택한 계정에서 다시 실행하세요." :
            $"참여 계정 {count}개 · {priority}으로 계정을 선택해 같은 대화를 이어갑니다.";
    }
    void Disarm(Guid id)
    {
        if(watches.Remove(id,out var w))w.Dispose();
    }
    void DisarmAll()
    {
        foreach(var id in watches.Keys.ToArray())Disarm(id);
    }
    void CancelTransfers()
    {
        foreach(var w in watches.Values.ToArray())w.Cancel();
    }
    void CancelRelayClick(object sender,RoutedEventArgs e)
    {
        CancelTransfers();
        relayMessage="자동 전환을 취소했습니다. 다음 한도 오류부터 다시 확인합니다.";
        UpdateRelay();
    }

    void StartShared(Conversation s,Profile profile,Identity user,string[] args,HashSet<string>? tried)
    {
        if(!settings.TerminalMode)throw new InvalidOperationException("터미널 실행이 꺼져 있습니다.");
        Disarm(s.Id);
        relayMessage="";
        if(!RelayPolicy.Allowed(settings,profile,user))
        {
            if(tried!=null)throw new InvalidOperationException();
            using var process=cli!.Open(profile,s.Folder,args);
            s.Track(process,profile);
            return;
        }

        var w=new RelayWatch(s,profile,user,tried);
        watches.Add(s.Id,w);
        try
        {
            _=w.Listen(signal=>Receive(w,signal),()=>{
                if(watches.GetValueOrDefault(s.Id)!=w)return;
                Disarm(s.Id);
                relayMessage="자동 전환 연결이 끊어졌습니다. 터미널에서 수동으로 이어가세요.";
                UpdateRelay();
            });
            if(!w.Listening || Environment.ProcessPath is not {} exe)
                throw new InvalidOperationException("자동 전환을 준비할 수 없습니다. 설정에서 자동 전환을 끄고 다시 실행하세요.");
            args=[..args,"--settings",RelaySignal.Settings(w.Channel,exe)];
            if(tried!=null)args=[..args,RelayPolicy.ContinuePrompt];
            w.Child=cli!.Open(profile,s.Folder,args);
            s.Track(w.Child,profile);
        }
        catch { Disarm(s.Id);throw; }
    }

    void Receive(RelayWatch w,RelaySignal evt)
    {
        if(watches.GetValueOrDefault(w.Session.Id)!=w)return;
        if(evt.Session!=w.Session.Id)
        {
            Disarm(w.Session.Id);
            relayMessage="세션 ID가 바뀌었습니다. 새 대화를 다시 연결하세요.";
            UpdateRelay();
            return;
        }
        if(evt.Model!="")w.Model=evt.Model;
        w.Confirmed=true;
        if(evt.Kind=="limit")
        {
            if(!w.InTurn || w.Pending || !Active(w) || w.Child is not {HasExited:false} ||
                (evt.Prompt!="" && w.Prompt!="" && evt.Prompt!=w.Prompt))return;
            w.InTurn=false;
            _=Transfer(w);
            return;
        }
        if(w.Pending)relayMessage="세션 상태가 바뀌어 자동 전환을 취소했습니다.";
        w.Cancel();
        if(evt.Kind=="prompt")
        {
            w.Prompt=evt.Prompt;
            w.InTurn=true;
            if(!watches.Values.Any(other=>other!=w && other.Pending))relayMessage="";
        }
        if(evt.Kind is "done" or "other" or "start")
        {
            w.InTurn=false;
            if(evt.Kind=="done")
            {
                w.Tried.Clear();
                w.Tried.Add(w.User.Email);
            }
        }
        UpdateRelay();
    }

    async Task<(Profile Profile,Readout Data)> RefreshForSwitch(Claude client,Profile p,CancellationToken ct)
    {
        await slots.WaitAsync(ct);
        try
        {
            var data=await client.Fetch(p,ct);
            ct.ThrowIfCancellationRequested();
            if(accounts.FirstOrDefault(r=>r.Profile==p) is {Busy:false,SigningIn:false} row)
            {
                row.Update(data,Now);
                Repaint();
            }
            return (p,data);
        }
        finally {slots.Release();}
    }

    // All state changes run on the UI dispatcher. Only one session at a time can request a console exit.
    async Task Transfer(RelayWatch w)
    {
        var s=w.Session;
        var client=cli!;
        var child=w.Child!;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(120));
        using var attempt=CancellationTokenSource.CreateLinkedTokenSource(w.Lifetime.Token,closed.Token,deadline.Token);
        var ct=attempt.Token;
        w.Attempt=attempt;
        w.Pending=true;
        bool acquired=false;
        void Status(string message)
        {
            relayMessage=message;
            UpdateRelay();
        }
        void Validate()
        {
            ct.ThrowIfCancellationRequested();
            if(cli!=client || !Active(w) || s.Pid!=child.Id || s.RunningProfile!=w.Profile.Directory)
                throw new OperationCanceledException();
        }
        try
        {
            await transfers.WaitAsync(ct);
            acquired=true;
            Validate();
            Status($"{w.Profile.Label} · 사용 한도와 중단된 요청을 확인하고 있습니다.");
            await Task.Delay(1000,ct);
            if(child.HasExited || LimitFailure.Latest(s,w.Prompt) is not {} failure)
            { Status("중단된 한도 오류를 확인할 수 없어 기존 세션을 유지합니다.");return; }
            var model=failure.Model!="" ? failure.Model : w.Model;
            var source=await RefreshForSwitch(client,w.Profile,ct);
            Validate();
            if(source.Data.User!=w.User || !RelayPolicy.Exhausted(source.Data,model,Now))
            { Status("한도 소진이 확인되지 않아 전환하지 않았습니다.");return; }

            var eligible=accounts.Where(r=>!r.SigningIn && RelayPolicy.Allowed(settings,r.Profile,r.Who) &&
                !w.Tried.Contains(r.Who!.Email)).Select(r=>r.Profile).ToList();
            var results=await Task.WhenAll(eligible.Select(p=>RefreshForSwitch(client,p,ct)));
            Validate();
            var target=RelayPolicy.Choose(settings,w.User,model,w.Tried,results,Now);
            if(target==null)
            { Status("전환할 계정이 없습니다. 참여 계정의 로그인과 남은 한도를 확인하세요.");return; }
            var data=results.First(x=>x.Profile==target).Data;
            var next=data.User!;
            async Task CheckTarget()
            {
                var auth=await client.Check(target,ct);
                Validate();
                if(auth.User!=next || !RelayPolicy.Allowed(settings,target,next) ||
                    !accounts.Any(r=>r.Profile==target && r.Who==next && !r.SigningIn) ||
                    !RelayPolicy.Exhausted(source.Data,model,Now) || RelayPolicy.Availability(data,model,Now).Room<=0 ||
                    !Directory.Exists(s.Folder) || LimitFailure.Latest(s,w.Prompt)?.Message!=failure.Message)
                    throw new OperationCanceledException();
            }
            for(int i=5;i>0;i--)
            {
                Status($"{w.Profile.Label} → {target.Label}  ·  {i}초 후 이전 터미널을 닫습니다. 입력 중이면 전환을 취소하세요.");
                await Task.Delay(1000,ct);
            }
            var current=await client.Check(w.Profile,ct);
            Validate();
            if(current.User!=w.User)throw new OperationCanceledException();
            await CheckTarget();
            if(child.HasExited) {Status("기존 터미널이 먼저 종료되어 자동 전환을 취소했습니다.");return;}
            bool sent=TerminalExit.Request(child,s.StartUtc);
            Status(sent ? "기존 터미널이 종료되기를 기다립니다." :
                "자동 종료를 요청하지 못했습니다. 30초 안에 기존 터미널에서 /exit를 입력하면 이어갑니다.");
            await child.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(sent ? 10 : 30),ct);
            await CheckTarget();
            var args=s.Arguments(false);
            StartShared(s,target,next,args,w.Tried);
            Save();
            Status($"{w.Profile.Label} → {target.Label}  ·  같은 세션을 열었습니다. 터미널의 확인 요청을 살펴보세요.");
            Sessions();
        }
        catch(TimeoutException) { Status("기존 터미널에서 /exit로 종료한 뒤 원하는 계정에서 ‘이어서’를 누르세요."); }
        catch(OperationCanceledException)
        {
            if(!closed.IsCancellationRequested && settings.TerminalMode && settings.AutoSwitch && !ct.IsCancellationRequested)
                Status("계정이나 세션 상태가 바뀌어 자동 전환을 중단했습니다.");
            else if(!closed.IsCancellationRequested && deadline.IsCancellationRequested)
                Status("한도 확인 시간이 초과되었습니다. 기존 세션을 확인하세요.");
        }
        catch(Exception) { Status("자동 전환을 완료하지 못했습니다. 기존 세션을 확인한 뒤 수동으로 이어가세요."); }
        finally
        {
            w.Pending=false;
            w.Attempt=null;
            if(acquired)transfers.Release();
            if(!closed.IsCancellationRequested){CheckSessions();UpdateRelay();}
        }
    }
}
