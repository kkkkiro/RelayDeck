using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace RelayDeck;

internal sealed partial class Dialog
{
    static readonly (string Key,string Label)[] SignalLabels=[
        ("questionEnd","질문으로 끝남"),("approvalOnly","승인만 요청"),("earlyStop","일찍 멈춤"),
        ("silentTurn","말 없는 긴 작업"),("heavyDelegation","과한 위임"),
        ("interrupted","사용자 중단"),("refusal","거절"),("maxTokens","출력 한도")];

    internal static string GuideState(ModelGuides guides,string id,GuideOrigin? origin=null)
    {
        try
        {
            // Where the words in the file came from, when RelayDeck has read the official page for this model.
            string source=origin==null ? "" : origin.Problem=="missing" ? " · 공식 페이지 없음"
                : new GuideSources(guides).Owner(id,origin) switch {
                    GuideOwner.RelayDeck => $" · 공식 문구 {origin.Sections.Count:N0}개 ({(origin.Manual ? "직접 고름" : "자동")})",
                    GuideOwner.Person => " · 직접 쓴 파일이라 자동으로 바꾸지 않음",
                    _ => origin.Manual ? " · 고른 문구 없음" : origin.Problem=="" ? " · 관찰된 행동에 맞는 공식 문구 없음" : ""
                }+(origin.Problem=="unreachable" ? " · 공식 가이드를 가져오지 못함"
                    : origin.Problem=="unwritable" ? " · 가이드 파일을 쓰지 못함"
                    : origin.Problem=="changed" ? " · 공식 페이지에서 문구를 찾지 못해 그대로 둠" : "");
            var file=new FileInfo(guides.PathOf(id));
            if(!file.Exists)return "파일 없음 · 넣지 않음"+source;
            if(guides.Read(id) is not {} text)return "비어 있음 · 넣지 않음"+source;
            string edited=file.LastWriteTime.ToString("M'/'d HH:mm")+" 수정";
            return (text.Length>ModelGuides.Limit ? $"앞 {ModelGuides.Limit:N0}자만 적용 · 파일이 더 깁니다 · {edited}" : $"{text.Length:N0}자 · {edited}")+source;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return "확인할 수 없음"; }
    }

    internal static string FillSummary(IReadOnlyList<FillResult> results,DateTimeOffset at)
    {
        int Count(FillOutcome outcome)=>results.Count(r=>r.Outcome==outcome);
        var parts=new List<string> {at.LocalDateTime.ToString("M'/'d HH:mm")+" 확인",$"모델 {results.Count:N0}개"};
        if(Count(FillOutcome.Written)>0)parts.Add($"파일을 채우거나 고침 {Count(FillOutcome.Written):N0}");
        if(Count(FillOutcome.Unchanged)>0)parts.Add($"바뀐 것 없음 {Count(FillOutcome.Unchanged):N0}");
        if(Count(FillOutcome.Kept)>0)parts.Add($"직접 쓴 파일이라 그대로 둠 {Count(FillOutcome.Kept):N0}");
        if(Count(FillOutcome.Removed)>0)parts.Add($"지운 파일이라 다시 채우지 않음 {Count(FillOutcome.Removed):N0}");
        if(Count(FillOutcome.NoPage)>0)parts.Add($"공식 페이지 없음 {Count(FillOutcome.NoPage):N0}");
        if(Count(FillOutcome.NoTexts)>0)parts.Add($"페이지에서 문구를 찾지 못함 {Count(FillOutcome.NoTexts):N0}");
        if(Count(FillOutcome.Failed)>0)parts.Add($"가져오거나 쓰지 못함 {Count(FillOutcome.Failed):N0}");
        return string.Join(" · ",parts);
    }

    // The sections of a model's official page that offer text for the system prompt, for a person to pick from.
    // scan: the seven-day reading of the sessions, null when it failed. The list is drawn without its
    // numbers when it is still running, and once more when they are in.
    static void ShowGuidePicker(MainWindow owner,Window parent,string id,Task<GuideDigest?> scan)
    {
        var sources=new GuideSources(owner.Guides);
        var d=new Dialog(owner,"공식 문구 고르기","적용") {Width=Math.Min(680,SystemParameters.WorkArea.Width-24)};
        if(parent.IsVisible)d.Owner=parent;
        d.body.Children.Add(Info(id+"의 공식 프롬프트 가이드가 시스템 프롬프트에 넣으라고 안내하는 문구입니다. 공식 가이드는 해당 행동이 실제로 보일 때만 "+
            "하나씩 넣으라고 권합니다. 고른 항목의 문구가 이 모델의 가이드 파일이 됩니다."));
        var list=new StackPanel();
        list.Children.Add(Info("공식 가이드를 가져오는 중…"));
        d.body.Children.Add(list);
        var automatic=new Button {Content="자동 선택으로",Margin=new Thickness(0,0,9,0),IsEnabled=false,
            ToolTip="고른 것을 지우고, 최근 7일 세션에서 관찰된 행동에 맞는 항목만 넣습니다."};
        d.bottom.Children.Insert(0,automatic);
        d.accept.IsEnabled=false;
        // Shown only when the file holds a person's own words. A second press of the same button
        // could be a double click, so the answer to the warning is a control of its own.
        var agree=new CheckBox {Content="직접 쓴 내용을 지우고 공식 문구로 바꿉니다",Visibility=Visibility.Collapsed,Margin=new Thickness(0,0,0,12),
            Padding=new Thickness(5,0,0,0),VerticalContentAlignment=VerticalAlignment.Center};
        var outer=(StackPanel)d.Content;
        outer.Children.Insert(outer.Children.IndexOf(d.bottom),agree);
        OfficialGuide? page=null;
        ModelDigest? digest=null;
        string uncounted="세션 기록을 읽는 중이라 최근 7일 관찰 횟수는 아직 없습니다."; // "" once the numbers are in
        var boxes=new List<(CheckBox Box,string Title)>();
        var touched=new HashSet<string>(StringComparer.Ordinal);
        var cancel=new CancellationTokenSource();
        var token=cancel.Token;
        d.Closed+=(_,_)=>cancel.Cancel();
        void Counted()
        {
            var all=scan.IsCompletedSuccessfully ? scan.Result : null;
            digest=all?.Models.FirstOrDefault(m=>m.Model==id);
            uncounted=all==null ? "세션 기록을 읽지 못해 최근 7일 관찰 횟수가 없습니다. 자동 선택은 쓸 수 없습니다." : "";
            automatic.IsEnabled=all!=null; // without the numbers nothing counts as seen, and the file would be emptied
        }
        // Boxes a person has set keep their value when the list is drawn again with the numbers.
        void Draw()
        {
            var mine=boxes.Where(b=>touched.Contains(b.Title)).ToDictionary(b=>b.Title,b=>b.Box.IsChecked==true,StringComparer.Ordinal);
            list.Children.Clear();
            boxes.Clear();
            var chosen=GuideSources.Choose(page!,sources.Load().GetValueOrDefault(id) ?? new(),digest);
            if(page!.Effort!=null)
                list.Children.Add(Info($"이 가이드가 시작점으로 드는 effort는 {page.Effort}입니다. effort는 RelayDeck이 바꾸지 않으며 세션에서 직접 고릅니다."));
            foreach(var section in page.Sections)
            {
                var box=new CheckBox {Content=section.Title,IsChecked=mine.TryGetValue(section.Title,out bool set) ? set : chosen.Contains(section.Title),
                    FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,16,0,0),Padding=new Thickness(5,0,0,0),VerticalContentAlignment=VerticalAlignment.Center};
                box.Checked+=(_,_)=>touched.Add(section.Title);
                box.Unchecked+=(_,_)=>touched.Add(section.Title);
                list.Children.Add(box);
                boxes.Add((box,section.Title));
                string seen=section.Signals.Count==0 ? "RelayDeck이 세는 행동과 연결되지 않아 자동으로는 넣지 않습니다."
                    : uncounted!="" ? uncounted
                    : "최근 7일 · "+string.Join(" · ",section.Signals.Select(signal=>SignalLabels.First(l=>l.Key==signal).Label+" "+
                        (digest!=null && digest.Signals.TryGetValue(signal,out var count) ? $"{count.Count:N0}회(세션 {count.Sessions:N0}개)" : "0회")))+
                        $" · {GuideSources.MinCount}회 이상, 세션 {GuideSources.MinSessions}개 이상이면 자동으로 넣습니다.";
                list.Children.Add(Info((section.Situation=="" ? "" : section.Situation+"\n")+seen));
                foreach(string text in section.Texts)
                    list.Children.Add(new TextBox {Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MaxHeight=92,Margin=new Thickness(0,7,0,0),
                        Padding=new Thickness(8,6,8,6),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,BorderBrush=Ui.Brush("#D5DCE8"),
                        Background=Ui.Brush("#F6F8FB"),Foreground=Ui.Brush("#18243C"),FontSize=12.5});
            }
        }
        d.Loaded+=async (_,_)=>{
            try { page=await Task.Run(()=>sources.Page(id,token),token); }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { return; }
            catch(Exception)
            {
                list.Children.Clear();
                list.Children.Add(Info("공식 가이드를 가져오지 못했습니다. 네트워크 연결을 확인한 뒤 다시 열어 주세요."));
                return;
            }
            list.Children.Clear();
            if(page==null){list.Children.Add(Info("이 모델의 공식 프롬프트 가이드 페이지가 없습니다."));return;}
            if(page.Sections.Count==0){list.Children.Add(Info("이 페이지에는 시스템 프롬프트에 넣으라고 안내하는 문구가 없습니다."));return;}
            bool ready=scan.IsCompleted;
            if(ready)Counted();
            Draw();
            d.accept.IsEnabled=true;
            // The list arrives after the dialog was centered at its short height.
            _=d.Dispatcher.BeginInvoke(()=>{
                var area=SystemParameters.WorkArea;
                if(d.Top+d.ActualHeight>area.Bottom)d.Top=Math.Max(area.Top,area.Bottom-d.ActualHeight);
            },System.Windows.Threading.DispatcherPriority.Loaded);
            if(ready)return;
            await scan;
            if(token.IsCancellationRequested)return;
            Counted();
            Draw();
        };
        void Apply(bool auto)
        {
            if(page==null || (auto && !automatic.IsEnabled))return;
            bool theirs=sources.Owner(id,sources.Load().GetValueOrDefault(id))==GuideOwner.Person;
            if(theirs && agree.IsChecked!=true)
            {
                agree.Visibility=Visibility.Visible;
                d.problem.Text="직접 쓰거나 고친 가이드 파일입니다. 아래 항목을 선택한 뒤 다시 누르면 그 내용을 지우고 공식 문구로 바꿉니다.";
                return;
            }
            try
            {
                var result=sources.Apply(id,page,digest,auto ? null : boxes.Where(b=>b.Box.IsChecked==true).Select(b=>b.Title).ToArray(),
                    automatic:auto,replace:theirs);
                if(result.Outcome==FillOutcome.Kept)
                {
                    d.problem.Text="가이드 파일을 바꾸지 못했습니다. 다른 프로그램에서 열려 있는지 확인한 뒤 다시 눌러 주세요.";
                    return;
                }
                d.DialogResult=true;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { d.problem.Text="가이드 파일을 쓰지 못했습니다. 폴더 접근 권한을 확인하세요."; }
        }
        d.accept.Click+=(_,_)=>Apply(false);
        automatic.Click+=(_,_)=>Apply(true);
        d.ShowDialog();
    }

    // guideEffort: the level the model's official page starts from, shown beside what the sessions ran at.
    internal static IEnumerable<string> DigestLines(ModelDigest m,string? guideEffort=null)
    {
        yield return $"세션 {m.Sessions:N0} · 서브에이전트 실행 {m.SubagentRuns:N0} · 턴 {m.Turns:N0} (메인 {m.MainTurns:N0}, 직접 입력 {m.TypedTurns:N0})";
        double rows=m.Effort.Values.Sum();
        string official=guideEffort==null ? "" : $"공식 가이드 시작값 {guideEffort}";
        if(rows>0)
            yield return "effort  "+string.Join(" · ",m.Effort.OrderByDescending(e=>e.Value).ThenBy(e=>e.Key,StringComparer.Ordinal)
                .Select(e=>$"{e.Key} {100*e.Value/rows:0.#}%"))+(official=="" ? "" : "  |  "+official);
        else if(official!="")yield return "effort  "+official;
        foreach(bool main in new[]{true,false})
        {
            var parts=SignalLabels.Where(s=>GuideDigest.MainOnly(s.Key)==main && m.Signals.ContainsKey(s.Key))
                .Select(s=>$"{s.Label} {(m.Signals[s.Key].Per100 is {} rate ? rate.ToString("0.#") : "—")} ({m.Signals[s.Key].Count:N0}회)").ToArray();
            if(parts.Length>0)yield return (main ? "메인 턴 100개당  " : "전체 턴 100개당  ")+string.Join(" · ",parts);
        }
        if(m.Signals.Count==0)yield return "관찰된 신호 없음";
    }

    public static void ShowModelGuides(MainWindow owner,Window parent,bool enabled)
    {
        var guides=owner.Guides;
        var d=new Dialog(owner,"모델 가이드","닫기") {Width=Math.Min(680,SystemParameters.WorkArea.Width-24)};
        if(parent.IsVisible)d.Owner=parent;
        d.bottom.Children.RemoveAt(0);
        d.accept.IsCancel=true;
        d.accept.Click+=(_,_)=>d.DialogResult=true;
        d.body.Children.Add(Info("RelayDeck에서 연 Desktop의 Code 세션과 터미널 세션이 처음 도구를 쓸 때, 사용 중인 모델의 가이드 파일을 대화에 덧붙입니다. "+
            "서브에이전트에는 그 모델의 가이드를 요청 끝에 붙입니다. 파일이 없거나 비어 있는 모델에는 아무것도 넣지 않습니다."));
        var status=Info(owner.GuideStatus(enabled));
        status.Foreground=Ui.Brush("#20459D");
        d.body.Children.Add(status);

        d.body.Children.Add(Caption("가이드 파일"));
        var place=new DockPanel();
        var open=new Button {Content="폴더 열기",Margin=new Thickness(8,0,0,0)};
        DockPanel.SetDock(open,Dock.Right);
        place.Children.Add(open);
        var folder=Input(guides.Folder);
        folder.IsReadOnly=true;
        place.Children.Add(folder);
        d.body.Children.Add(place);
        d.body.Children.Add(Info("파일 이름은 ‘모델 ID.md’입니다. 공식 가이드에서 채우거나 ‘문구 고르기’로 고르고, 직접 써도 됩니다. 본문은 "+
            $"{ModelGuides.Limit:N0}자까지 적용되고, 고친 내용은 실행 중인 세션에도 다음 도구 호출 때 한 번 더 전달됩니다."));
        void Launch(Func<ProcessStartInfo> start,string failure)
        {
            try { using var started=Process.Start(start()); d.problem.Text=""; }
            catch(Exception) { d.problem.Text=failure; }
        }
        open.Click+=(_,_)=>Launch(()=>{
            Directory.CreateDirectory(guides.Folder);
            return new(guides.Folder){UseShellExecute=true};
        },"가이드 폴더를 열지 못했습니다. 폴더 접근 권한을 확인하세요.");

        var fill=new Button {Content="공식 가이드에서 지금 채우기",Margin=new Thickness(0,12,0,0),HorizontalAlignment=HorizontalAlignment.Left,
            ToolTip="최근 7일 세션에서 관찰된 행동에 맞는 공식 문구를 모델별 파일에 넣습니다. 직접 쓴 파일은 바꾸지 않습니다."};
        d.body.Children.Add(fill);
        var filled=Info(owner.GuideFillStatus());
        d.body.Children.Add(filled);
        var files=new StackPanel {Margin=new Thickness(0,6,0,0)};
        d.body.Children.Add(files);
        IReadOnlyList<string> seen=[];
        GuideDigest? latest=null;
        var scanned=new TaskCompletionSource<GuideDigest?>(); // null when the sessions could not be read
        void Files()
        {
            files.Children.Clear();
            var origins=new GuideSources(guides).Load();
            foreach(string id in guides.Known(seen.Concat(origins.Keys)))
            {
                var row=new DockPanel {Margin=new Thickness(0,5,0,5)};
                var page=new Button {Content="공식 페이지",Height=31,Padding=new Thickness(11,0,11,0),Margin=new Thickness(7,0,0,0),
                    ToolTip=ModelGuides.Page(id)};
                var pick=new Button {Content="문구 고르기",Height=31,Padding=new Thickness(11,0,11,0),Margin=new Thickness(7,0,0,0),
                    ToolTip="공식 가이드의 문구 가운데 이 모델의 파일에 넣을 것을 고릅니다."};
                var edit=new Button {Content=File.Exists(guides.PathOf(id)) ? "편집" : "만들기",Height=31,MinWidth=64,
                    Padding=new Thickness(11,0,11,0),ToolTip="메모장에서 "+id+".md를 엽니다."};
                DockPanel.SetDock(page,Dock.Right);
                DockPanel.SetDock(pick,Dock.Right);
                DockPanel.SetDock(edit,Dock.Right);
                row.Children.Add(page);
                row.Children.Add(pick);
                row.Children.Add(edit);
                var label=new StackPanel {VerticalAlignment=VerticalAlignment.Center};
                label.Children.Add(Ui.Text(id,14,"#1B3765",true));
                var state=Ui.Text(GuideState(guides,id,origins.GetValueOrDefault(id)),12,"#52627C");
                state.TextWrapping=TextWrapping.Wrap;
                label.Children.Add(state);
                row.Children.Add(label);
                files.Children.Add(row);
                page.Click+=(_,_)=>Launch(()=>new(ModelGuides.Page(id)){UseShellExecute=true},ModelGuides.Page(id));
                pick.Click+=(_,_)=>{
                    ShowGuidePicker(owner,d,id,scanned.Task);
                    Files();
                };
                edit.Click+=(_,_)=>{
                    Launch(()=>{
                        Directory.CreateDirectory(guides.Folder);
                        string path=guides.PathOf(id);
                        if(!File.Exists(path))File.WriteAllText(path,"");
                        return new("notepad.exe"){UseShellExecute=false,ArgumentList={path}};
                    },"가이드 파일을 열지 못했습니다. 폴더 접근 권한을 확인하세요.");
                    Files();
                };
            }
        }
        Files();
        d.Activated+=(_,_)=>{
            Files();
            status.Text=owner.GuideStatus(enabled);
            if(fill.IsEnabled)filled.Text=owner.GuideFillStatus();
        };

        d.body.Children.Add(Caption("최근 7일 분석"));
        d.body.Children.Add(Info("등록한 계정의 세션 기록을 이 PC에서 읽어 모델별로 셉니다. 숫자만 계산하며 대화 내용은 저장하거나 보내지 않습니다."));
        var analysis=new StackPanel();
        analysis.Children.Add(Info("세션 기록을 읽는 중…"));
        d.body.Children.Add(analysis);
        var cancel=new CancellationTokenSource();
        var token=cancel.Token;
        d.Closed+=(_,_)=>cancel.Cancel();
        fill.Click+=async (_,_)=>{
            fill.IsEnabled=false;
            filled.Text=latest==null ? "세션 기록을 읽고 공식 가이드를 가져오는 중…" : "공식 가이드를 가져오는 중…";
            try { await owner.FillGuides(latest,token); }
            catch(Exception) { }
            if(token.IsCancellationRequested)return;
            filled.Text=owner.GuideFillStatus();
            fill.IsEnabled=true;
            Files();
            if(latest!=null)Analysis(latest);
        };
        // Drawn again after a fill, which is when the pages' starting effort becomes known.
        void Analysis(GuideDigest digest)
        {
            analysis.Children.Clear();
            analysis.Children.Add(Info($"{digest.Since.LocalDateTime:M'/'d HH:mm} ~ {digest.Until.LocalDateTime:M'/'d HH:mm} · "+
                $"기록 {digest.Transcripts:N0}개 · {digest.Bytes/1048576d:N0} MB"));
            if(digest.Models.Count==0)analysis.Children.Add(Info("이 기간에 읽을 세션 기록이 없습니다."));
            var origins=new GuideSources(guides).Load();
            foreach(var model in digest.Models)
            {
                var title=Ui.Text(model.Model,14,"#1B3765",true);
                title.Margin=new Thickness(0,14,0,0);
                analysis.Children.Add(title);
                foreach(string line in DigestLines(model,origins.GetValueOrDefault(model.Model)?.Effort))
                {
                    var text=Info(line);
                    text.Margin=new Thickness(0,3,0,0);
                    text.TextTrimming=TextTrimming.None;
                    analysis.Children.Add(text);
                }
            }
            var aliases=guides.Aliases();
            foreach(var (alias,ran) in digest.Aliases)
            {
                string most=ran.OrderByDescending(p=>p.Value).First().Key;
                if(ModelGuides.Normalize(aliases.GetValueOrDefault(alias))==most)continue;
                analysis.Children.Add(Info($"서브에이전트 모델 이름 ‘{alias}’는 이 PC에서 {most}로 실행됐습니다. "+
                    $"가이드 폴더의 aliases.json에 {{\"{alias}\":\"{most}\"}}를 적으면 그 모델의 가이드를 붙입니다."));
            }
            if(digest.Models.Any(m=>origins.GetValueOrDefault(m.Model)?.Effort!=null))
                analysis.Children.Add(Info("effort는 RelayDeck이 바꾸지 않습니다. Desktop은 세션마다 모델 선택 메뉴에서 고른 값을 쓰므로, "+
                    "공식 가이드의 시작값과 다르면 그 메뉴에서 맞추세요. 값을 올리면 사용량이 늘어납니다."));
            if(digest.Models.Count!=0)
                analysis.Children.Add(Info("신호는 살펴볼 곳을 알려 주는 추정치입니다. 일찍 멈춤은 응답이 끝난 뒤 ‘계속’ 같은 짧은 입력이 이어진 턴, "+
                    "승인만 요청은 질문으로 끝난 뒤 ‘네’ 같은 짧은 답만 받은 턴, 말 없는 긴 작업은 설명 없이 도구 호출이 30번 넘게 이어진 턴, "+
                    "과한 위임은 서브에이전트를 5개 이상 띄운 턴입니다. 자동 채우기는 같은 행동이 세션 2개 이상에서 3번 이상 보일 때만 그 문구를 넣습니다."));
        }
        // A fill the dashboard started on its own may be under way. The window shows its result when it ends.
        async void FollowFill()
        {
            try { await owner.GuideFillRun; }
            catch(Exception) { }
            if(token.IsCancellationRequested || !fill.IsEnabled)return;
            filled.Text=owner.GuideFillStatus();
            Files();
            if(latest!=null)Analysis(latest);
        }
        d.Loaded+=async (_,_)=>{
            FollowFill();
            try
            {
                var roots=owner.GuideProjects();
                var until=DateTimeOffset.Now;
                var digest=await Task.Run(()=>GuideDigest.Scan(roots,until.AddDays(-7),until,token),token);
                if(token.IsCancellationRequested)return;
                latest=digest;
                seen=digest.Models.Select(m=>m.Model).ToArray();
                Files();
                Analysis(digest);
            }
            catch(OperationCanceledException) { }
            catch(Exception)
            {
                analysis.Children.Clear();
                analysis.Children.Add(Info("세션 기록을 읽지 못했습니다. 계정 설정 폴더의 접근 권한을 확인하세요."));
            }
            finally { scanned.TrySetResult(latest); }
        };
        d.ShowDialog();
    }
}

public partial class MainWindow
{
    ModelGuides? guides;
    GuideServer? guideServer;
    string cliVersion="";
    internal ModelGuides Guides=>guides??=new(storageRoot);
    internal string[] GuideProjects()=>settings.Profiles.Select(p=>Path.Combine(p.Directory,"projects")).ToArray();

    string GuidePluginFolder=>Path.Combine(storageRoot,"GuidePlugin");

    void PrepareGuides()
    {
        try { Directory.CreateDirectory(Guides.Folder); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        GuideAddress();
    }

    // Where sessions send their hook input while the feature is on, or null. The address is kept in the
    // plugin folder so that sessions opened before a restart of the dashboard still reach it.
    string? GuideAddress()
    {
        if(!settings.ApplyModelGuides)return null;
        try
        {
            guideServer??=GuideServer.Start(Guides,()=>settings.ApplyModelGuides,ModelGuides.PluginUrl(GuidePluginFolder));
            ModelGuides.WritePlugin(GuidePluginFolder,guideServer.Url);
            return guideServer.Url;
        }
        catch(Exception) { DiagnosticsLog.Record(storageRoot,"guide","unavailable"); return null; }
    }

    // The hook address for a terminal that is about to open, or null when it opens without guide hooks.
    // An older CLI refuses to start interactively with hook settings it does not know.
    string? GuideHook()=>settings.ApplyModelGuides && ModelGuides.Supports(cliVersion) ? GuideAddress() : null;
    string[] WithGuide(string[] args)=>GuideHook() is {} url ? [..args,"--settings",ModelGuides.Settings(url)] : args;
    // For a Desktop that is about to open: its Code sessions load the hooks from the plugin folder.
    (string Folder,bool Use) GuidePlugin()=>(GuidePluginFolder,GuideAddress()!=null);

    DateTimeOffset nextGuideFill=DateTimeOffset.Now.AddMinutes(1);
    Task<IReadOnlyList<FillResult>>? guideFill;
    bool fillingGuides=>guideFill is {IsCompleted:false};
    string guideFillNote="";

    // Reads the last seven days of sessions on this PC and the official pages, and fills the guide files.
    // A run that is already under way is joined, so whoever asked sees it end.
    internal Task<IReadOnlyList<FillResult>> FillGuides(GuideDigest? digest,CancellationToken token)=>
        guideFill is {IsCompleted:false} running ? running : guideFill=RunGuideFill(digest,token);
    internal Task GuideFillRun=>guideFill ?? Task.CompletedTask;

    async Task<IReadOnlyList<FillResult>> RunGuideFill(GuideDigest? digest,CancellationToken token)
    {
        try
        {
            var roots=GuideProjects();
            var sources=new GuideSources(Guides);
            var until=DateTimeOffset.Now;
            var results=await Task.Run(async ()=>{
                Directory.CreateDirectory(Guides.Folder);
                return await sources.Run(digest ?? GuideDigest.Scan(roots,until.AddDays(-7),until,token),token);
            },token);
            guideFillNote=Dialog.FillSummary(results,DateTimeOffset.Now);
            return results;
        }
        catch(Exception e) when(!token.IsCancellationRequested && e is not OperationCanceledException)
        {
            guideFillNote=DateTimeOffset.Now.LocalDateTime.ToString("M'/'d HH:mm")+" · 채우지 못했습니다. 가이드 폴더와 계정 설정 폴더의 접근 권한을 확인하세요.";
            DiagnosticsLog.Record(storageRoot,"guide","failed");
            throw;
        }
    }
    internal string GuideFillStatus()=>fillingGuides ? "세션 기록을 읽고 공식 가이드를 가져오는 중…" : guideFillNote!="" ? guideFillNote
        : settings.ApplyModelGuides && settings.FillModelGuides ? "자동 채우기 켜짐 · 실행 1분 뒤와 그 뒤 하루에 한 번 확인합니다."
        : "자동 채우기 꺼짐 · 이 버튼을 누를 때만 공식 가이드를 가져옵니다.";

    // Once a day while the dashboard is open. A failed run waits an hour.
    async void FillGuidesWhenDue(DateTimeOffset now)
    {
        if(!settings.ApplyModelGuides || !settings.FillModelGuides || fillingGuides || now<nextGuideFill)return;
        nextGuideFill=now.AddHours(24);
        try
        {
            if((await FillGuides(null,closed.Token)).Any(r=>r.Outcome==FillOutcome.Failed))nextGuideFill=now.AddHours(1);
        }
        catch(Exception) { nextGuideFill=now.AddHours(1); }
    }

    internal string GuideStatus(bool enabled)
    {
        if(!enabled)return "꺼짐 · 설정에서 켜고 ‘적용’을 누르면 그 뒤에 RelayDeck에서 여는 Desktop과 터미널부터 적용됩니다.";
        string terminal=cli!=null && !ModelGuides.Supports(cliVersion) ? $" 터미널은 Claude Code {ModelGuides.MinimumCli} 이상에서만 적용됩니다." : "";
        if(guideServer==null)return "켜짐 · ‘적용’을 누른 뒤 RelayDeck에서 여는 Desktop과 터미널부터 적용됩니다."+terminal;
        var (requests,contexts,prompts)=guideServer.Served;
        return $"켜짐 · 이번 실행에서 훅 요청 {requests:N0}건 · 세션 적용 {contexts:N0}회 · 서브에이전트 적용 {prompts:N0}회."+
            (requests==0 ? " 이미 열려 있는 Desktop은 RelayDeck에서 다시 열어야 적용됩니다." : "")+terminal;
    }
}
