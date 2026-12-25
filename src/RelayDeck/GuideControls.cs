using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace RelayDeck;

internal sealed partial class Dialog
{
    static readonly (string Key,string Label)[] SignalLabels=[
        ("questionEnd","질문으로 끝남"),("approvalOnly","승인만 요청"),("earlyStop","일찍 멈춤"),
        ("silentTurn","말 없는 긴 작업"),("heavyDelegation","과한 위임"),
        ("interrupted","사용자 중단"),("interruptedByProgram","그중 다른 프로그램이 시작한 세션(sdk-cli)"),("refusal","거절"),("maxTokens","출력 한도")];

    internal static string GuideState(ModelGuides guides,string id,GuideOrigin? origin=null)
    {
        try
        {
            // Where the words in the file came from, when RelayDeck has read the official page for this model.
            string source=origin==null ? "" : origin.Problem=="missing" ? " · 공식 페이지 없음"
                : new GuideSources(guides).Owner(id,origin) switch {
                    GuideOwner.RelayDeck => $" · 공식 문구 {origin.Sections.Count:N0}개 ({(origin.Manual ? "직접 고름" : "자동")})"+
                        (origin.Page is {} shared ? $" · {shared} 페이지에 함께 실린 모델" : ""),
                    GuideOwner.Person => " · 직접 쓴 파일이라 자동으로 바꾸지 않음",
                    _ => origin.Manual ? " · 고른 문구 없음" : origin.Problem!="" ? "" : origin.Dropped.Count>0 ? " · 넣을 공식 문구 없음"
                        : " · 자동으로 넣은 문구 없음"
                }+(!origin.Manual && origin.Dropped.Count>0 ? $" · 효과 확인에서 뺀 문구 {origin.Dropped.Count:N0}개" : "")
                +(origin.Problem=="unreachable" ? " · 공식 가이드를 가져오지 못함"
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

    // proposals: how many things the run put to the person that were not there before.
    internal static string FillSummary(IReadOnlyList<FillResult> results,DateTimeOffset at,int proposals=0)
    {
        int Count(FillOutcome outcome)=>results.Count(r=>r.Outcome==outcome);
        var parts=new List<string> {at.LocalDateTime.ToString("M'/'d HH:mm")+" 확인",$"모델 {results.Count:N0}개"};
        if(Count(FillOutcome.Written)>0)parts.Add($"파일을 채우거나 고침 {Count(FillOutcome.Written):N0}");
        if(results.Sum(r=>r.Added)>0)parts.Add($"넣은 문구 {results.Sum(r=>r.Added):N0}");
        if(results.Sum(r=>r.Dropped)>0)parts.Add($"효과 확인에서 뺀 문구 {results.Sum(r=>r.Dropped):N0}");
        if(results.Sum(r=>r.Doubted)>0)parts.Add($"Claude 확인에서 걸러진 문구 {results.Sum(r=>r.Doubted):N0}");
        if(results.Count(r=>r.Unjudged)>0)parts.Add($"Claude에게 확인받지 못해 넣지 않음 {results.Count(r=>r.Unjudged):N0}");
        if(Count(FillOutcome.Unchanged)>0)parts.Add($"바뀐 것 없음 {Count(FillOutcome.Unchanged):N0}");
        if(Count(FillOutcome.Kept)>0)parts.Add($"직접 쓴 파일이라 그대로 둠 {Count(FillOutcome.Kept):N0}");
        if(Count(FillOutcome.Removed)>0)parts.Add($"지운 파일이라 다시 채우지 않음 {Count(FillOutcome.Removed):N0}");
        if(Count(FillOutcome.NoPage)>0)parts.Add($"공식 페이지 없음 {Count(FillOutcome.NoPage):N0}");
        if(Count(FillOutcome.NoTexts)>0)parts.Add($"페이지에서 문구를 찾지 못함 {Count(FillOutcome.NoTexts):N0}");
        if(Count(FillOutcome.Failed)>0)parts.Add($"가져오거나 쓰지 못함 {Count(FillOutcome.Failed):N0}");
        if(Count(FillOutcome.NoRecord)>0)parts.Add($"채우기 기록을 읽지 못해 건너뜀 {Count(FillOutcome.NoRecord):N0}");
        // The models that were passed over for a new text, with why. One that was passed over for another reason is counted above.
        if(results.Count(r=>r.Few && r.Outcome is FillOutcome.Unchanged or FillOutcome.Written) is >0 and var few)
            parts.Add($"도구를 쓴 메인 턴이 {GuideSources.MinTurns}개가 안 돼 새 문구를 찾지 않은 모델 {few:N0}");
        if(proposals>0)parts.Add($"새 제안 {proposals:N0}");
        return string.Join(" · ",parts);
    }
    // What a run changed by itself, for the person who was not there to see it: each text it added or took out, with
    // the numbers of that day, and how many proposals are new. Null when it changed nothing.
    internal static string? FillNews(IReadOnlyDictionary<string,GuideOrigin> origins,DateTimeOffset since,int proposals)
    {
        var lines=origins.OrderBy(o=>o.Key,StringComparer.Ordinal).SelectMany(o=>o.Value.History.Where(c=>c.At>=since && c.Kind is "added" or "removed" or "withdrawn")
            .Select(c=>ChangeLine(o.Key,c))).Select(line=>line[(line.IndexOf(" · ",StringComparison.Ordinal)+3)..]).ToList();
        if(proposals>0)lines.Add($"새 제안 {proposals:N0}개 · 설정 → 모델 가이드 열기 → 제안");
        return lines.Count==0 ? null : string.Join("\n",lines);
    }

    static string SignalLabel(string signal)=>SignalLabels.FirstOrDefault(l=>l.Key==signal).Label ?? signal;
    static string Day(DateTimeOffset at)=>at.LocalDateTime.ToString("M'/'d");

    // One line of the record of what was put in a guide file or taken out, and on what numbers.
    internal static string ChangeLine(string id,GuideChange c)
    {
        string head=c.At.LocalDateTime.ToString("M'/'d HH:mm")+" · "+id+" · ";
        string moved=$"{SignalLabel(c.Signal)} 메인 턴 100개당 {c.Before ?? 0:0.#} → {c.Rate ?? 0:0.#}";
        return head+c.Kind switch {
            "added" => $"넣음 · {c.Section} · {SignalLabel(c.Signal)} {c.Count:N0}회(세션 {c.Sessions:N0}개), 메인 턴 100개당 {c.Rate ?? 0:0.#}"+
                (c.Note=="read" ? $" · Claude가 읽은 {c.Read:N0}곳 중 {c.Real:N0}곳에서 확인" : ""),
            "unconfirmed" => $"넣지 않음 · {c.Section} · Claude가 읽은 {c.Read:N0}곳 중 {c.Real:N0}곳만 {SignalLabel(c.Signal)}에 해당",
            "conflict" => $"넣지 않음 · {c.Section} · 내 지시와 "+(c.Note=="opposed" ? "충돌" : "겹침")+" · 제안으로 돌림",
            "unclear" => $"넣지 않음 · {c.Section} · Claude의 답을 쓸 수 없어 7일 뒤 다시 물어봄",
            "checked" => $"효과 확인 · {c.Section} · {moved} · "+(c.Rose!="" && (c.Fell || c.Note=="better") ? $"줄었지만 {SignalLabel(c.Rose)}이(가) 늘어 한 번 더 확인"
                : c.Fell || c.Note=="better" ? "줄어서 유지" : "줄지 않아 한 번 더 확인"),
            "removed" => $"뺌 · {c.Section} · {moved} · "+(c.Note=="" ? "두 번 확인해도 줄지 않음"
                : c.Fell ? $"줄었지만 확인 두 번에서 다른 대상 행동이 늘어남({SignalLabel(c.Note)})" : $"줄지 않았고 {SignalLabel(c.Note)}이(가) 늘어남"),
            "withdrawn" => $"뺌 · {c.Section} · 공식 페이지에서 없어진 문구",
            "updated" => "고침 · 파일에 넣는 문구가 바뀜",
            "renewed" => $"효과 확인을 다시 시작 · {c.Section} · 공식 문구가 바뀜",
            "picked" => $"직접 고름 · 문구 {c.Count:N0}개",
            "automatic" => $"자동 선택으로 되돌림 · 문구 {c.Count:N0}개",
            "cleared" => "파일을 지워 다시 채우지 않음",
            _ => c.Kind
        };
    }
    // Every model's record, newest first.
    internal static IReadOnlyList<string> ChangeLines(IReadOnlyDictionary<string,GuideOrigin> origins)=>
        origins.SelectMany(o=>o.Value.History.AsEnumerable().Reverse().Select(c=>(o.Key,Change:c))).OrderByDescending(x=>x.Change.At)
            .Select(x=>ChangeLine(x.Key,x.Change)).ToArray();

    // How a section that RelayDeck added or took out by itself has done, for the picker. "" for any other section.
    // theirs: the file holds a person's own words just now, so nothing is being judged.
    internal static string WatchLine(GuideOrigin origin,GuideSection section,bool theirs=false)
    {
        if(origin.Watch.FirstOrDefault(w=>w.Title==section.Title) is {} watch)
        {
            string was=$"자동으로 넣음 {Day(watch.Added)} · 그때 {SignalLabel(watch.Signal)} 메인 턴 100개당 {watch.Rates.GetValueOrDefault(watch.Signal):0.#}";
            var last=watch.Checks.LastOrDefault();
            if(last is {Better:true,Rose:""})return was+$" · {Day(last.At)} 확인 {last.Rate:0.#} · 줄어서 유지합니다.";
            // A person's own choice of sections is never judged.
            if(origin.Manual)return was+" · 직접 고른 상태라 효과를 확인하지 않습니다.";
            if(theirs)return was+" · 직접 고친 파일이라 효과 확인을 멈췄습니다. 공식 문구로 되돌리면 그때부터 다시 셉니다.";
            return last==null ? was+$" · {Day(watch.Next)} 이후, 가이드를 받은 뒤의 메인 턴이 {GuideSources.CheckTurns}개 이상 쌓이면 효과를 확인합니다."
                : last.Better ? was+$" · {Day(last.At)} 확인 {last.Rate:0.#} · 줄었지만 {SignalLabel(last.Rose)}이(가) 늘어 {Day(watch.Next)} 이후 한 번 더 확인합니다."
                : was+$" · {Day(last.At)} 확인 {last.Rate:0.#} · 줄지 않아 {Day(watch.Next)} 이후 한 번 더 확인합니다.";
        }
        // What Claude said when it was asked before the section was added.
        // Nothing of it for a person's own choice of sections, which Claude is not asked about.
        if(!origin.Manual && origin.Verdicts.FirstOrDefault(v=>v.Title==section.Title && !origin.Sections.Contains(v.Title)) is {} verdict)
            return verdict.Kind switch {
                "unconfirmed" => $"Claude가 읽은 {verdict.Read:N0}곳 중 {verdict.Real:N0}곳만 해당해 {Day(verdict.At)}에 넣지 않았습니다. ‘Claude가 읽어 확인’을 켜 둔 동안에는 {Day(verdict.Next)} 이후 다시 읽습니다.",
                "unclear" => $"Claude의 답을 쓸 수 없어 {Day(verdict.At)}에 넣지 않았습니다. ‘Claude가 읽어 확인’을 켜 둔 동안에는 {Day(verdict.Next)} 이후 다시 묻습니다.",
                "covered" or "opposed" => $"내 지시와 {(verdict.Kind=="opposed" ? "충돌해" : "겹쳐")} 넣지 않고 제안으로 돌렸습니다 · {Path.GetFileName(verdict.File)}:{verdict.Line}",
                _ => ""
            };
        // Put in by a release that did not keep the numbers of that day, so there is nothing to compare with.
        if(!origin.Manual && origin.Sections.Contains(section.Title))
            return "넣을 때의 수치가 없어 효과를 확인하지 않습니다. ‘자동 선택으로’를 누르면 이 문구를 빼고 자동 채우기에 맡깁니다. 그 행동이 계속 관찰되면 자동 채우기가 다시 넣고 그때부터 확인합니다.";
        return origin.Dropped.FirstOrDefault(d=>d.Text==GuideSources.TextOf(section)) is not {} dropped ? ""
            : dropped.Fell ? $"이 행동은 줄었지만 확인 두 번에서 다른 대상 행동이 늘어 {Day(dropped.At)}에 뺐습니다. 자동으로는 다시 넣지 않으며, 직접 고르면 넣습니다."
            : $"효과가 확인되지 않아 {Day(dropped.At)}에 뺐습니다. 자동으로는 다시 넣지 않으며, 직접 고르면 넣습니다.";
    }

    // Where each model's texts in the record were taken from.
    internal static IReadOnlyList<string> SourceLines(IReadOnlyDictionary<string,GuideOrigin> origins)=>
        origins.Where(o=>o.Value.History.Count>0).OrderBy(o=>o.Key,StringComparer.Ordinal)
            .Select(o=>$"출처 · {o.Key} · {ModelGuides.Page(o.Value.Page ?? o.Key)}").ToArray();

    static void ShowGuideChanges(MainWindow owner,Window parent)
    {
        var d=new Dialog(owner,"가이드 변경 기록","닫기") {Width=Math.Min(680,SystemParameters.WorkArea.Width-24)};
        if(parent.IsVisible)d.Owner=parent;
        d.bottom.Children.RemoveAt(0);
        d.accept.IsCancel=true;
        d.accept.Click+=(_,_)=>d.DialogResult=true;
        d.body.Children.Add(Info("RelayDeck이 가이드 파일에 공식 문구를 넣거나 뺀 내역과 그때의 수치입니다. 모델마다 최근 60건까지 남기며, "+
            "문구 제목과 횟수만 적고 대화 내용은 적지 않습니다."));
        var origins=new GuideSources(owner.Guides).Load();
        var lines=ChangeLines(origins);
        if(lines.Count==0)d.body.Children.Add(Info("아직 기록이 없습니다."));
        foreach(string line in lines.Concat(SourceLines(origins)))
        {
            var text=Info(line);
            text.Margin=new Thickness(0,7,0,0);
            text.TextTrimming=TextTrimming.None;
            d.body.Children.Add(text);
        }
        d.ShowDialog();
    }

    // One thing RelayDeck leaves to the person, with what it rests on.
    internal static string ProposalLine(GuideProposal p)
    {
        string where=p.File=="" ? "" : $"{p.File}:{p.Line}";
        return p.At.LocalDateTime.ToString("M'/'d")+" · "+p.Model+" · "+p.Kind switch {
            "effort" => $"effort · 최근 7일 응답의 {p.Share:0}%가 {p.Used} · 공식 가이드 시작값 {p.Official} · 세션의 모델 선택 메뉴에서 맞출지 검토하세요. 값을 올리면 사용량이 늘어납니다.",
            "refusal" => $"거절 {p.Count:N0}회(세션 {p.Sessions:N0}개) · 가이드 문구로 고치는 항목이 아닙니다. 요청 표현이나 모델 선택을 검토하세요.",
            "maxTokens" => $"출력 한도에 걸린 응답 {p.Count:N0}회(세션 {p.Sessions:N0}개) · 가이드 문구로 고치는 항목이 아닙니다. 한 번에 요청하는 분량을 검토하세요.",
            "conflict" => $"{p.Section} · 내 지시와 {(p.Used=="opposed" ? "충돌해" : "겹쳐")} 넣지 않음 · {where}"+(p.Reason=="" ? "" : " · "+p.Reason),
            "instruction" => $"내 지시에서 고칠 곳 · {where} · {p.Reason}\n바꿀 문장: {p.Instead}",
            _ => p.Kind
        };
    }
    internal static IReadOnlyList<string> ProposalLines(ProposalBook book)=>
        book.Items.OrderByDescending(p=>p.At).ThenBy(p=>p.Model,StringComparer.Ordinal).ThenBy(p=>p.Kind,StringComparer.Ordinal).Select(ProposalLine).ToArray();

    static void ShowGuideProposals(MainWindow owner,Window parent)
    {
        var d=new Dialog(owner,"가이드 제안","닫기") {Width=Math.Min(680,SystemParameters.WorkArea.Width-24)};
        if(parent.IsVisible)d.Owner=parent;
        d.bottom.Children.RemoveAt(0);
        d.accept.IsCancel=true;
        d.accept.Click+=(_,_)=>d.DialogResult=true;
        d.body.Children.Add(Info("RelayDeck이 자동으로 바꾸지 않고 알려만 주는 항목입니다. effort는 사용량이 달라지고, 내 지시 파일은 내가 쓴 것이어서 직접 정합니다. "+
            "채우기를 할 때마다 다시 확인해, 근거가 없어졌거나 가리킨 줄이 바뀐 항목은 뺍니다. 내 지시 파일에 대한 항목은 ‘Claude가 읽어 확인’을 켠 경우에만 생깁니다."));
        var lines=ProposalLines(new GuideProposals(owner.Guides).Load());
        if(lines.Count==0)d.body.Children.Add(Info("지금은 제안이 없습니다."));
        foreach(string line in lines)
        {
            var text=Info(line);
            text.Margin=new Thickness(0,9,0,0);
            text.TextTrimming=TextTrimming.None;
            d.body.Children.Add(text);
        }
        d.ShowDialog();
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
            ToolTip="직접 고른 것을 지우고 자동 채우기에 맡깁니다. 자동 채우기는 최근 7일 세션에서 가장 많이 관찰된 행동의 문구를 모델마다 7일에 하나씩 넣고, "+
                "넣은 뒤 효과를 확인해 줄지 않으면 뺍니다."+(owner.GuideReading ? " ‘Claude가 읽어 확인’을 켜 둔 동안에는 여기서 바로 넣지 않고, 다음 채우기에서 Claude가 읽은 뒤에 넣습니다." : "")};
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
            var origin=sources.Load().GetValueOrDefault(id) ?? new();
            bool own=sources.Owner(id,origin)==GuideOwner.Person;
            // With the sections for which Claude's sentences stand in for a text the page does not give.
            var shown=GuideSources.WithRenderings(page!,origin);
            GuideSources.Carry(shown,origin);
            var chosen=GuideSources.Choose(shown,origin);
            if(page!.Effort!=null)
                list.Children.Add(Info($"이 가이드가 시작점으로 드는 effort는 {page.Effort}입니다. effort는 RelayDeck이 바꾸지 않으며 세션에서 직접 고릅니다."));
            foreach(var section in shown.Sections)
            {
                var box=new CheckBox {Content=section.Title,IsChecked=mine.TryGetValue(section.Title,out bool set) ? set : chosen.Contains(section.Title),
                    FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,16,0,0),Padding=new Thickness(5,0,0,0),VerticalContentAlignment=VerticalAlignment.Center};
                box.Checked+=(_,_)=>touched.Add(section.Title);
                box.Unchecked+=(_,_)=>touched.Add(section.Title);
                list.Children.Add(box);
                boxes.Add((box,section.Title));
                string seen=section.Signals.Count==0 ? "RelayDeck이 세는 행동과 연결되지 않아 자동으로는 넣지 않습니다."
                    : uncounted!="" ? uncounted
                    : "최근 7일, 도구를 쓴 세션 · "+string.Join(" · ",section.Signals.Select(signal=>SignalLabels.First(l=>l.Key==signal).Label+" "+
                        (digest?.Reachable is {} basis && basis.Signals.TryGetValue(signal,out var count) ? $"{count.Count:N0}회(세션 {count.Sessions:N0}개)" : "0회")))+
                        $" · 그 메인 턴이 {GuideSources.MinTurns}개 이상이고 {GuideSources.MinCount}회 이상, 세션 {GuideSources.MinSessions}개 이상이면 "+
                        (owner.GuideReading ? "Claude가 그 대화를 읽어 확인한 뒤에 자동으로 넣습니다."
                            : section.Signals.All(OfficialGuide.NeedsReading) ? "Claude 확인을 켠 경우에만 자동으로 넣습니다." : "자동으로 넣습니다.");
                // Said only where it changes what happens: a section that would be added but for the length.
                if(section.Signals.Count>0 && uncounted=="" && !origin.Manual && !origin.Sections.Contains(section.Title) && !GuideSources.HasRoom(shown,origin,section.Title))
                    seen+=$"\n다만 지금은 자동으로 넣지 않습니다. 자동으로 넣는 문구는 파일이 {GuideSources.Room:N0}자를 넘지 않을 때까지만 넣습니다. 여기서 직접 고르면 {ModelGuides.Limit:N0}자까지 들어갑니다.";
                string watched=WatchLine(origin,section,own);
                string kind=(section.Rendered ? "\n공식 페이지에 예시 문구가 없어, 그 조언을 Claude가 한두 문장으로 옮긴 문구입니다." : "")+
                    (section.ForPeople ? "\n사용자와 직접 대화하는 세션에만 해당해, 파일에는 그 범위를 밝히는 한 줄을 앞에 붙입니다." : "");
                list.Children.Add(Info((section.Situation=="" ? "" : section.Situation+"\n")+seen+(watched=="" ? "" : "\n"+watched)+kind));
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
            if(GuideSources.WithRenderings(page,sources.Load().GetValueOrDefault(id) ?? new()).Sections.Count==0)
            {
                list.Children.Add(Info("이 페이지에는 시스템 프롬프트에 넣으라고 안내하는 문구가 없습니다."));
                return;
            }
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
            // Without the record every file looks like a person's own, and nothing would be changed anyway.
            if(sources.Read() is not {} record)
            {
                d.problem.Text=RecordProblem;
                return;
            }
            bool theirs=sources.Owner(id,record.GetValueOrDefault(id))==GuideOwner.Person;
            if(theirs && agree.IsChecked!=true)
            {
                agree.Visibility=Visibility.Visible;
                d.problem.Text="직접 쓰거나 고친 가이드 파일입니다. 아래 항목을 선택한 뒤 다시 누르면 그 내용을 지우고 공식 문구로 바꿉니다.";
                return;
            }
            try
            {
                var result=sources.Apply(id,page,digest,auto ? null : boxes.Where(b=>b.Box.IsChecked==true).Select(b=>b.Title).ToArray(),
                    automatic:auto,replace:theirs,reading:owner.GuideReading);
                if(result.Outcome==FillOutcome.Kept)
                {
                    d.problem.Text="가이드 파일을 바꾸지 못했습니다. 다른 프로그램에서 열려 있는지 확인한 뒤 다시 눌러 주세요.";
                    return;
                }
                if(result.Outcome==FillOutcome.NoRecord)
                {
                    d.problem.Text=RecordProblem;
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

    const string RecordProblem="채우기 기록 파일(sources.json)을 읽을 수 없어 가이드 파일을 바꾸지 않았습니다. 가이드 폴더에서 이 파일을 고치거나 지워 주세요. "+
        "지우면 지금 있는 가이드 파일은 직접 쓴 파일로 보고 바꾸지 않습니다.";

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
        // Read from the transcripts themselves, so it also tells whether Desktop sessions are being reached.
        if(m.Guided is {} given)
        {
            var parts=SignalLabels.Where(s=>given.Signals.ContainsKey(s.Key))
                .Select(s=>$"{s.Label} {(given.Signals[s.Key].Per100 is {} rate ? rate.ToString("0.#") : "—")} ({given.Signals[s.Key].Count:N0}회)").ToArray();
            yield return $"가이드를 받은 세션 {given.Sessions:N0} · 받은 뒤 메인 턴 {given.MainTurns:N0}"+(parts.Length==0 ? "" : " · 그 100개당  "+string.Join(" · ",parts));
        }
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
            ToolTip="최근 7일 세션에서 관찰된 행동에 맞는 공식 문구를 모델별 파일에 넣습니다. 모델마다 한 번에 하나씩 넣고, 7일 뒤 그 행동이 줄었는지 확인해 "+
                "줄지 않으면 뺍니다. 직접 쓴 파일은 바꾸지 않습니다."+
                (owner.GuideReading ? " ‘Claude가 읽어 확인’을 켜 두어, 넣기 전에 Claude가 대화 발췌와 내 지시 파일을 읽습니다." : "")};
        var changes=new Button {Content="변경 기록",Margin=new Thickness(9,12,0,0),ToolTip="가이드 파일에 넣거나 뺀 문구와 그때의 수치를 봅니다."};
        var proposed=new Button {Content="제안",Margin=new Thickness(9,12,0,0),
            ToolTip="자동으로 바꾸지 않고 알려만 주는 항목을 봅니다: effort 차이, 반복되는 거절, 내 지시와 겹치거나 충돌해 넣지 않은 문구, 내 지시에서 고칠 곳."};
        var actions=new StackPanel {Orientation=Orientation.Horizontal};
        actions.Children.Add(fill);
        actions.Children.Add(changes);
        actions.Children.Add(proposed);
        d.body.Children.Add(actions);
        changes.Click+=(_,_)=>ShowGuideChanges(owner,d);
        proposed.Click+=(_,_)=>ShowGuideProposals(owner,d);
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
            var record=new GuideSources(guides).Read();
            if(record==null)
            {
                var warning=Info(RecordProblem);
                warning.Foreground=Ui.Brush("#AC362F");
                files.Children.Add(warning);
            }
            var origins=record ?? new(StringComparer.Ordinal);
            foreach(string id in guides.Known(seen.Concat(origins.Keys)))
            {
                var row=new DockPanel {Margin=new Thickness(0,5,0,5)};
                // A model without a page of its own opens the page that was read for it.
                string address=ModelGuides.Page(origins.GetValueOrDefault(id)?.Page ?? id);
                var page=new Button {Content="공식 페이지",Height=31,Padding=new Thickness(11,0,11,0),Margin=new Thickness(7,0,0,0),
                    ToolTip=address};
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
                page.Click+=(_,_)=>Launch(()=>new(address){UseShellExecute=true},address);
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
        d.body.Children.Add(Info("등록한 계정의 세션 기록을 이 PC에서 읽어 모델별로 셉니다. 숫자만 계산하며 대화 내용은 저장하지 않습니다. "+
            (owner.GuideReading ? "‘Claude가 읽어 확인’을 켜 두어, 문구를 넣기 전에 그 행동이 세어진 대화의 짧은 발췌와 내 지시 파일을 이 PC의 Claude Code로 Claude에게 보냅니다."
                : "대화 내용은 어디로도 보내지 않습니다. 설정에서 ‘Claude가 읽어 확인’을 켠 경우에만 짧은 발췌를 Claude에게 보냅니다.")));
        var analysis=new StackPanel();
        analysis.Children.Add(Info("세션 기록을 읽는 중…"));
        d.body.Children.Add(analysis);
        var cancel=new CancellationTokenSource();
        var token=cancel.Token;
        d.Closed+=(_,_)=>cancel.Cancel();
        fill.Click+=async (_,_)=>{
            fill.IsEnabled=false;
            filled.Text=(latest==null ? "세션 기록을 읽고 공식 가이드를 가져오는 중…" : "공식 가이드를 가져오는 중…")+
                (owner.GuideReading ? " Claude가 읽는 동안 몇 분 걸릴 수 있습니다. 창을 닫아도 계속됩니다." : "");
            // Not on this window's token: closing the window does not stop a fill that was asked for.
            try { await owner.FillGuidesNow(latest); }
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
                string most=ran.OrderByDescending(p=>p.Value).ThenBy(p=>p.Key,StringComparer.Ordinal).First().Key;
                bool used=ModelGuides.Normalize(aliases.GetValueOrDefault(alias))==most;
                if(used && ModelGuides.DefaultAliases.GetValueOrDefault(alias)==most)continue;
                analysis.Children.Add(Info(used ? $"서브에이전트 모델 이름 ‘{alias}’는 이 PC에서 {most}로 실행되어, 그 모델의 가이드를 붙입니다."
                    : $"서브에이전트 모델 이름 ‘{alias}’는 이 PC에서 {most}로 실행됐습니다. 세 번 이상, 실행의 3분의 2 이상에서 같은 모델이면 다음 채우기 때 "+
                        $"자동으로 반영합니다. 바로 쓰려면 가이드 폴더의 aliases.json에 {{\"{alias}\":\"{most}\"}}를 적으세요. 이 파일에 적은 값이 우선합니다."));
            }
            if(digest.Models.Any(m=>origins.GetValueOrDefault(m.Model)?.Effort!=null))
                analysis.Children.Add(Info("effort는 RelayDeck이 바꾸지 않습니다. Desktop은 세션마다 모델 선택 메뉴에서 고른 값을 쓰므로, "+
                    "공식 가이드의 시작값과 다르면 그 메뉴에서 맞추세요. 값을 올리면 사용량이 늘어납니다."));
            if(digest.Models.Count!=0)
                analysis.Children.Add(Info("신호는 살펴볼 곳을 알려 주는 추정치입니다. 일찍 멈춤은 응답이 끝난 뒤 ‘계속’ 같은 짧은 입력이 이어진 턴, "+
                    "승인만 요청은 질문으로 끝난 뒤 ‘네’ 같은 짧은 답만 받은 턴, 말 없는 긴 작업은 설명 없이 도구 호출이 30번 이상 이어진 턴, "+
                    "과한 위임은 서브에이전트를 5개 이상 띄운 턴입니다. 가이드는 세션이 도구를 쓸 때 전달되므로, 자동 채우기는 도구를 쓴 세션의 메인 턴만 봅니다. "+
                    "그 턴이 20개 이상인 모델에서 같은 행동이 세션 2개 이상, 3번 이상 보일 때 그 문구를 모델마다 7일에 하나씩 넣습니다. 넣은 지 7일 뒤, "+
                    "가이드를 받은 뒤의 턴에서 그 행동이 30% 이상 줄지 않았으면 7일 뒤 한 번 더 확인하고, 그래도 줄지 않으면 뺍니다. "+
                    "줄지 않은 채 다른 대상 행동이 늘었으면 그 확인에서 바로 빼고, 줄었더라도 다른 대상 행동이 늘었으면 한 번 더 확인해 그때도 늘어 있으면 뺍니다. "+
                    "가이드를 받은 뒤의 메인 턴은 여러 날에 걸쳐 더하며, 30개가 쌓일 때까지 확인을 미룹니다. "+
                    "사용자 중단 가운데 다른 프로그램이 시작한 세션(sdk-cli)의 것은 대개 그 프로그램이 실행을 취소한 것입니다."+
                    (owner.GuideReading ? " ‘Claude가 읽어 확인’을 켜 둔 동안에는 횟수만으로 넣지 않고, Claude가 읽은 곳 가운데 세션 2개 이상의 3곳 이상에서 "+
                        "실제로 그 행동이라고 확인한 경우에만 넣습니다." : "")));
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
                // The names subagents were asked for and the models they ran on are known now. Used while the feature is on.
                if(enabled)
                    try { guides.Learn(digest.Aliases); }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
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
    // Claude Code reads the folders for Desktop from a list, which cannot name a path with the separator in it.
    string GuidePluginNote=>ModelGuides.PluginNameable(GuidePluginFolder) ? "" : " RelayDeck 저장 폴더 경로에 ‘;’이 있어 Desktop에는 적용되지 않습니다.";

    DateTimeOffset nextGuideFill=DateTimeOffset.Now.AddMinutes(1);
    Task<IReadOnlyList<FillResult>>? guideFill;
    bool fillingGuides=>guideFill is {IsCompleted:false};
    string guideFillNote="";
    bool guideFillPlanned;
    string? guideFillNews; // what the last run changed by itself, until the daily run has said it

    // Reads the last seven days of sessions on this PC and the official pages, and fills the guide files.
    // A run that is already under way is joined, so whoever asked sees it end.
    internal Task<IReadOnlyList<FillResult>> FillGuides(GuideDigest? digest,CancellationToken token)=>
        guideFill is {IsCompleted:false} running ? running : guideFill=RunGuideFill(digest,token);
    internal Task GuideFillRun=>guideFill ?? Task.CompletedTask;

    internal bool GuideReading=>settings.JudgeModelGuides;
    static readonly System.Text.RegularExpressions.Regex ModelName=new(@"\A[A-Za-z0-9][A-Za-z0-9.\-\[\]]{0,63}\z");
    // The model that reads: the one named in the settings file, or haiku when none or no model name is there.
    internal static string JudgeModel(string? named)=>ModelName.IsMatch((named ?? "").Trim()) ? named!.Trim() : "haiku";
    // A fill that goes on when the window it was started from is closed. With reading on it takes minutes.
    internal Task<IReadOnlyList<FillResult>> FillGuidesNow(GuideDigest? digest)=>FillGuides(digest,closed.Token);
    // Claude, asked through the Claude Code of an account that is signed in. Null when the person has not turned
    // reading on. Without an account to ask through, it answers nothing and no section is added on a count alone.
    GuideJudge? GuideReader()
    {
        if(!settings.JudgeModelGuides)return null;
        if(GuideJudge.Stand is {} stand)return new(stand);
        var claude=cli;
        var signed=accounts.Where(a=>a.Who!=null && a.Error==null && !a.NeedsLogin).Select(a=>a.Profile).Take(2).ToArray();
        // Before any account has been looked at, the first ones not yet looked at are tried as they are: one that is
        // not signed in gives no answer. An account known to need a sign-in or to have failed is not asked through.
        if(signed.Length==0)signed=accounts.Where(a=>a.Who==null && a.Error==null && !a.NeedsLogin).Select(a=>a.Profile).Take(2).ToArray();
        string model=JudgeModel(settings.GuideJudgeModel);
        string root=storageRoot;
        return new(async (system,question,schema,token)=>{
            if(claude!=null)
                foreach(var profile in signed)
                {
                    try { if(await claude.Ask(profile,model,system,question,schema,token).ConfigureAwait(false) is {} answer)return answer; }
                    catch(Exception e) when(!token.IsCancellationRequested && e is not OutOfMemoryException) { }
                }
            // Why a section was not added shows nowhere else. Nothing of the question is recorded.
            if(!token.IsCancellationRequested)DiagnosticsLog.Record(root,"guide","unavailable");
            return null;
        });
    }

    async Task<IReadOnlyList<FillResult>> RunGuideFill(GuideDigest? digest,CancellationToken token)
    {
        try
        {
            var roots=GuideProjects();
            var sources=new GuideSources(Guides);
            var until=DateTimeOffset.Now;
            var began=DateTimeOffset.UtcNow;
            string? news=null;
            var reader=GuideReader();
            string[] homes=settings.Profiles.Select(p=>p.Directory).ToArray();
            // Before the sessions are read: without the record nothing would be filled, and the run comes back every hour.
            if(sources.Read()==null)
            {
                guideFillNote=until.LocalDateTime.ToString("M'/'d HH:mm")+" · 채우기 기록 파일(sources.json)을 읽을 수 없어 채우지 않았습니다.";
                return [new("",FillOutcome.NoRecord,0)];
            }
            var results=await Task.Run(async ()=>{
                Directory.CreateDirectory(Guides.Folder);
                var scan=digest ?? GuideDigest.Scan(roots,until.AddDays(-7),until,token);
                var done=await sources.Run(scan,token,judge:reader,files:reader==null ? null : GuideJudge.Instructions(homes,scan.Folders));
                if(sources.Read() is {} record)news=Dialog.FillNews(record,began,sources.NewProposals);
                return done;
            },token);
            guideFillNews=news;
            guideFillNote=Dialog.FillSummary(results,DateTimeOffset.Now,sources.NewProposals);
            // Kept for the next start: a run that did not go through is tried again and leaves the time as it was.
            if(!results.Any(r=>r.Outcome is FillOutcome.Failed or FillOutcome.NoRecord))sources.Ran(until,guideFillNote);
            return results;
        }
        catch(Exception e) when(!token.IsCancellationRequested && e is not OperationCanceledException)
        {
            guideFillNote=DateTimeOffset.Now.LocalDateTime.ToString("M'/'d HH:mm")+" · 채우지 못했습니다. 가이드 폴더와 계정 설정 폴더의 접근 권한을 확인하세요.";
            DiagnosticsLog.Record(storageRoot,"guide","failed");
            throw;
        }
    }
    internal string GuideFillStatus()=>fillingGuides ? "세션 기록을 읽고 공식 가이드를 가져오는 중…"+(settings.JudgeModelGuides ? " Claude가 읽는 동안 몇 분 걸릴 수 있습니다." : "")
        : guideFillNote!="" ? guideFillNote
        : settings.ApplyModelGuides && settings.FillModelGuides ? "자동 채우기 켜짐 · 하루에 한 번 확인합니다. RelayDeck을 다시 켜도 마지막 확인에서 하루 뒤에 확인합니다."
        : "자동 채우기 꺼짐 · 이 버튼을 누를 때만 공식 가이드를 가져옵니다.";

    // Once a day while the dashboard is open. A failed run waits an hour. Nobody is watching this run, so what it
    // changed is said in a notification, where the person keeps the notification area icon.
    internal async Task FillGuidesWhenDue(DateTimeOffset now)
    {
        if(!guideFillPlanned)
        {
            // The first time after a start: a run that went through less than a day ago is not repeated, and what it
            // found is shown until the next one. A time ahead of the clock was written when the clock was wrong.
            guideFillPlanned=true;
            if(new GuideSources(Guides).LastRun() is {} last && last.At<=DateTimeOffset.Now)
            {
                if(guideFillNote=="")guideFillNote=last.Note;
                if(last.At.AddHours(24)>nextGuideFill)nextGuideFill=last.At.AddHours(24);
            }
        }
        if(!settings.ApplyModelGuides || !settings.FillModelGuides || fillingGuides || now<nextGuideFill)return;
        nextGuideFill=now.AddHours(24);
        try
        {
            if((await FillGuides(null,closed.Token)).Any(r=>r.Outcome is FillOutcome.Failed or FillOutcome.NoRecord))nextGuideFill=now.AddHours(1);
        }
        catch(Exception) { nextGuideFill=now.AddHours(1);return; }
        if(guideFillNews is not {} news)return;
        guideFillNews=null;
        try
        {
            if(PostNotification!=null)PostNotification("모델 가이드\n"+news);
            else tray?.Notify(news,"RelayDeck · 모델 가이드",false);
        }
        catch(Exception){DiagnosticsLog.Record(storageRoot,"tray","failed");}
    }

    internal string GuideStatus(bool enabled)
    {
        if(!enabled)return "꺼짐 · 설정에서 켜고 ‘적용’을 누르면 그 뒤에 RelayDeck에서 여는 Desktop과 터미널부터 적용됩니다.";
        string terminal=cli!=null && !ModelGuides.Supports(cliVersion) ? $" 터미널은 Claude Code {ModelGuides.MinimumCli} 이상에서만 적용됩니다." : "";
        if(guideServer==null)return "켜짐 · ‘적용’을 누른 뒤 RelayDeck에서 여는 Desktop과 터미널부터 적용됩니다."+terminal+GuidePluginNote;
        var (requests,contexts,prompts)=guideServer.Served;
        return $"켜짐 · 이번 실행에서 훅 요청 {requests:N0}건 · 세션 적용 {contexts:N0}회 · 서브에이전트 적용 {prompts:N0}회."+
            (requests==0 ? " 이미 열려 있는 Desktop은 RelayDeck에서 다시 열어야 적용됩니다." : "")+terminal+GuidePluginNote;
    }
}
