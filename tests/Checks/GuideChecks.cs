using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using RelayDeck;

// Model guides: file lookup, hook replies, the loopback receiver and the transcript digest.
// Every transcript and guide here is made up for the check.
internal static partial class GuideChecks
{
    const string Fable="claude-fable-5-2",Opus="claude-opus-5-6",Sonnet="claude-sonnet-5-6",Haiku="claude-haiku-5-5";

    public static void Run(Action<bool,string> check)
    {
        string root=Directory.CreateDirectory(Path.GetFullPath("artifacts/Checks/guides-"+Guid.NewGuid().ToString("N")[..8])).FullName;
        Names(check,root);
        Replies(check,root);
        Subagents(check,root);
        Receiver(check,root);
        Launch(check,root);
        Digest(check,root);
        Desktop(check,root);
        Sources(check,root);
        Watch(check,root);
        Periods(check,root);
        Reading(check,root);
    }

    // Who cancelled a run, who sent a request, and a look made on the turns of several readings added up.
    static void Periods(Action<bool,string> check,string root)
    {
        var until=DateTimeOffset.UtcNow;
        var since=until.AddDays(-7);
        string projects=Path.Combine(root,"periods","projects");
        string Stamp(DateTimeOffset at)=>at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        string Row(object value)=>JsonSerializer.Serialize(value);
        string Asks(DateTimeOffset at,string text,string? entry,string kind="human")=>
            Row(new {type="user",timestamp=Stamp(at),entrypoint=entry,origin=new {kind},message=new {role="user",content=text}});
        string Uses(DateTimeOffset at,string? entry)=>Row(new {type="assistant",timestamp=Stamp(at),entrypoint=entry,
            message=new {model=Fable,stop_reason="tool_use",content=new object[]{new {type="tool_use",id="toolu_1",name="Bash",input=new {}}}}});
        string Ends(DateTimeOffset at,string text,string? entry)=>Row(new {type="assistant",timestamp=Stamp(at),entrypoint=entry,
            message=new {model=Fable,stop_reason="end_turn",content=new object[]{new {type="text",text}}}});
        string Handed(DateTimeOffset at)=>Row(new {type="attachment",timestamp=Stamp(at),attachment=new {type="hook_additional_context",hookEvent="PreToolUse",
            hookName="PreToolUse:Bash",content=new[]{"<model-guide model=\""+Fable+"\">\nA text.\n</model-guide>"}}});
        void Save(string name,params string[] rows)=>File.WriteAllLines(Path.Combine(Directory.CreateDirectory(Path.Combine(projects,"C--work")).FullName,name+".jsonl"),rows);
        // A person's session, handed the guide five days ago: two turns that day, one two days ago, one an hour ago.
        var d5=until.AddDays(-5);
        var d2=until.AddDays(-2);
        var h1=until.AddHours(-1);
        Save("person",
            Asks(d5,"빌드를 고쳐줘 MARK-BUILD","claude-desktop"),Uses(d5.AddSeconds(2),"claude-desktop"),Handed(d5.AddSeconds(3)),Ends(d5.AddSeconds(5),"원인만 찾았습니다.","claude-desktop"),
            Asks(d5.AddMinutes(1),"계속","claude-desktop"),Ends(d5.AddMinutes(2),"고쳤습니다.","claude-desktop"),
            Asks(d2,"문서도 고쳐줘","claude-desktop"),Ends(d2.AddSeconds(5),"고쳤습니다.","claude-desktop"),
            Asks(h1,"검사를 추가해줘","claude-desktop"),Uses(h1.AddSeconds(2),"claude-desktop"),
            Asks(h1.AddSeconds(4),"[Request interrupted by user]","claude-desktop"));
        // A session another program started and cancelled, whose request no person typed.
        Save("program",
            Asks(d2,"Run the nightly check MARK-NIGHTLY","sdk-cli","task-notification"),Uses(d2.AddSeconds(2),"sdk-cli"),Ends(d2.AddSeconds(5),"Half of it is done.","sdk-cli"),
            Asks(d2.AddMinutes(1),"continue","sdk-cli"),Uses(d2.AddMinutes(2),"sdk-cli"),
            Asks(d2.AddMinutes(3),"[Request interrupted by user]","sdk-cli"));
        var digest=GuideDigest.Scan([projects],since,until);
        var fable=digest.Models.Single();
        check(fable.Signals["interrupted"] is {Count:2,Sessions:2} && fable.Signals["interruptedByProgram"] is {Count:1,Sessions:1} &&
            GuideDigest.Names.Contains("interruptedByProgram") && !GuideDigest.MainOnly("interruptedByProgram") &&
            Dialog.DigestLines(fable,null).Any(line=>line.Contains("사용자 중단 ") && line.Contains("그중 다른 프로그램이 시작한 세션(sdk-cli) ")),
            "an interruption in a session another program started is counted apart, since it is mostly that program cancelling its own run");
        var excerpts=fable.Samples["earlyStop"].Select(GuideDigest.Excerpt).OfType<GuideExcerpt>().ToArray();
        check(excerpts.Length==2 && excerpts.Single(e=>e.Asked.Contains("MARK-BUILD")) is {Sent:"typed",Entry:"claude-desktop"} &&
            excerpts.Single(e=>e.Asked.Contains("MARK-NIGHTLY")) is {Sent:"other",Entry:"sdk-cli"},
            "an excerpt says whether a person typed the request and how the session was started");
        var put=new List<string>();
        var judge=new GuideJudge((_,question,_,_)=>{put.Add(question);return Task.FromResult<JsonElement?>(null);});
        judge.Confirm("earlyStop",excerpts,CancellationToken.None).GetAwaiter().GetResult();
        judge.Confirm("approvalOnly",excerpts,CancellationToken.None,"4 of this model's 24 main turns in the period ended with a question").GetAwaiter().GetResult();
        check(put.Count==2 && put[0].Contains("\"request_sent_by\":\"another session, program or task\",\"session_started_from\":\"sdk-cli\"") &&
            put[0].Contains("\"request_sent_by\":\"a person, typed\",\"session_started_from\":\"claude-desktop\"") && put[0].Contains("sdk-cli means") &&
            !put[0].Contains("A figure that goes with this") &&
            put[1].Contains("A figure that goes with this, which is not an excerpt and proves nothing by itself: 4 of this model's 24 main turns in the period ended with a question"),
            "Claude is told who sent each request and how its session was started, and is given a figure to weigh the approvals by only where there is one");
        // The turns that were handed the guide, by when they began.
        var early=fable.GuidedSince(DateTimeOffset.MinValue,DateTimeOffset.MinValue,until.AddDays(-3));
        var late=fable.GuidedSince(DateTimeOffset.MinValue,until.AddDays(-3),DateTimeOffset.MaxValue);
        check(fable.Guided is {MainTurns:4,Sessions:1} whole && whole.Signals["earlyStop"].Count==1 && fable.Until==until &&
            early is {MainTurns:2} && early.Signals["earlyStop"] is {Count:1,Sessions:1,Per100:50} && late is {MainTurns:2} && !late.Signals.ContainsKey("earlyStop") &&
            early.Marked?["earlyStop"] is [{Length:8} key] && key==GuideDigest.SessionKey("person.jsonl") && key!=GuideDigest.SessionKey("program.jsonl") && late.Marked is {Count:0} &&
            fable.GuidedSince(until.AddDays(-4))==null && fable.GuidedSince(DateTimeOffset.MinValue,until,DateTimeOffset.MaxValue)==null,
            "the turns that were handed a guide can be read by when they began, so that a later reading does not count one again, and their sessions by a short key that is the same at every reading");

        var day0=new DateTimeOffset(2026,11,1,9,0,0,TimeSpan.Zero);
        DateTimeOffset Day(double days)=>day0.AddDays(days);
        var list=OfficialGuide.Parse(Fable,ListPage());
        const string Finish="Finish the task";
        (ModelGuides Guides,GuideSources Sources) Fresh(string name)
        {
            var guides=new ModelGuides(Path.Combine(root,"periods-"+name));
            return (guides,new GuideSources(guides));
        }
        // A model that is used little: ten turns a day at most are within reach, the older ones only in the record.
        // made: the turns by the day they began, each with how many were stopped early, in one session a day.
        ModelDigest Sliced(double today,params (double Day,int Turns,int Stops)[] made)=>Seen(Fable,40) with {Until=Day(today),
            Given=(from,began,before)=>from>Day(0) ? null : made.Where(m=>Day(m.Day)>=began && Day(m.Day)<before).ToArray() is {Length:>0} within
                ? Seen(Fable,within.Sum(m=>m.Turns),within.Where(m=>m.Stops>0).Select(m=>("earlyStop",within.Sum(x=>x.Stops),within.Count(x=>x.Stops>0))).Take(1).ToArray())
                    with {Marked=new Dictionary<string,IReadOnlyList<string>> {["earlyStop"]=within.Where(m=>m.Stops>0).Select(m=>"s"+m.Day).ToArray()}} : null};
        var (slow,rare)=Fresh("rare");
        rare.Apply(Fable,list,Seen(Fable,40,("earlyStop",8,3)),now:Day(0));
        // Twelve turns a week: no seven days ever hold thirty of them.
        bool waiting=true;
        for(int day=1;day<=14;day++)
        {
            var seen=Enumerable.Range(0,day+1).Where(d=>d>day-7 && d%2==1).Select(d=>((double)d,3,d==1 ? 1 : 0)).ToArray();
            waiting&=rare.Apply(Fable,list,Sliced(day,seen),now:Day(day)).Dropped==0 && rare.Load()[Fable].Watch[0].Checks.Count==0;
        }
        var gathered=rare.Load()[Fable].Watch[0];
        // The odd days 1 to 9 are in the record by day 14: five days of three turns. The days up to 19 bring them to thirty.
        bool kept=gathered is {KeptTurns:15} && gathered.Kept["earlyStop"]==1 && gathered.KeptSessions["earlyStop"] is ["s1"] && gathered.Through==Day(11);
        for(int day=15;day<=18;day++)
        {
            var seen=Enumerable.Range(0,day+1).Where(d=>d>day-7 && d%2==1).Select(d=>((double)d,3,0)).ToArray();
            waiting&=rare.Apply(Fable,list,Sliced(day,seen),now:Day(day)).Dropped==0 && rare.Load()[Fable].Watch[0].Checks.Count==0;
        }
        var reached=rare.Apply(Fable,list,Sliced(19,Enumerable.Range(13,7).Where(d=>d%2==1).Select(d=>((double)d,3,0)).ToArray()),now:Day(19));
        var summed=rare.Load()[Fable].Watch[0];
        check(waiting && kept && reached is {Outcome:FillOutcome.Unchanged,Dropped:0} && summed.Checks is [{Turns:30,Rate:3.3,Better:true,Rose:""}] &&
            summed is {KeptTurns:0,Kept.Count:0} && summed.Through==Day(19) && rare.Load()[Fable].History[^1] is {Kind:"checked",Turns:30,Fell:true,Rose:""} &&
            Dialog.ChangeLines(rare.Load())[0].EndsWith("효과 확인 · Finish the task · 일찍 멈춤 메인 턴 100개당 20 → 3.3 · 줄어서 유지"),
            "a model used too little to have thirty guided turns in any seven days is looked at once its turns have come to thirty over the weeks, each turn counted once");

        // Another behavior that showed on three days, in a session of its own each day, is seen to have risen though no
        // one reading held more than one of those sessions. A turn that began while the sessions were being read is
        // left out of that look and counted in the next.
        ModelDigest Days(double today,params (double Day,int Turns,string? Mark)[] made)=>Seen(Fable,40) with {Until=Day(today),
            Given=(from,began,before)=>from>Day(0) ? null : made.Where(m=>m.Day>today-7 && Day(m.Day)>=began && Day(m.Day)<before).ToArray() is {Length:>0} within
                ? Seen(Fable,within.Sum(m=>m.Turns),within.Where(m=>m.Mark!=null).GroupBy(m=>m.Mark!).Select(g=>(g.Key,g.Count(),g.Count())).ToArray())
                    with {Marked=within.Where(m=>m.Mark!=null).GroupBy(m=>m.Mark!).ToDictionary(g=>g.Key,g=>(IReadOnlyList<string>)g.Select(m=>"s"+m.Day).ToArray())} : null};
        var (_,spread)=Fresh("spread");
        spread.Apply(Fable,list,Seen(Fable,40,("earlyStop",8,3)),now:Day(0));
        var quiet=Enumerable.Range(1,8).Select(d=>((double)d,4,d is 1 or 3 or 5 ? "silentTurn" : null)).Append((9.0003,4,null)).ToArray();
        for(int day=1;day<=9;day++)spread.Apply(Fable,list,Days(day,quiet),now:Day(day).AddMinutes(1));
        var risen=spread.Load()[Fable].Watch[0];
        bool looked=risen.Checks is [{Better:true,Rose:"silentTurn",Turns:32}] && !GuideSources.Settled(risen) && risen.Through==Day(9) && risen.KeptTurns==0;
        spread.Apply(Fable,list,Days(13,quiet),now:Day(13).AddMinutes(1));
        check(looked && spread.Load()[Fable].Watch[0] is {KeptTurns:4,Checks.Count:1} later && later.Through==Day(10),
            "sessions are told apart across readings, so a behavior that rose in a different session each day is seen; a turn that began after the sessions were read is counted once, in the next look");

        // A record from before the turns were added up starts from its last look, and from the text's start when there was none.
        var (aged,older)=Fresh("older");
        older.Apply(Fable,list,Seen(Fable,40,("earlyStop",8,3)),now:Day(0));
        string ledger=Path.Combine(aged.Folder,"sources.json");
        {
            var node=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ledger))!;
            var watch=node[Fable]!["Watch"]![0]!.AsObject();
            foreach(string gone in new[]{"Through","KeptTurns","Kept","KeptSessions","Base"})watch.Remove(gone);
            watch["Checks"]=new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject {["At"]=Day(7),["Rate"]=19,["Turns"]=40,["Better"]=false});
            watch["Next"]=Day(14);
            File.WriteAllText(ledger,node.ToJsonString());
        }
        var read=older.Load()[Fable].Watch[0];
        check(read is {KeptTurns:0,Base:0,Kept.Count:0,KeptSessions.Count:0} && read.Through==Day(7) && read.Checks is [{Rose:"",Better:false}],
            "a record written before the turns were added up loads, and counts from its last look on");

        // Another counted behavior rising: with the section's own behavior unchanged it goes at that look. With its own
        // behavior down it is looked at once more, and goes when another has risen then too.
        var first=Seen(Fable,100,("earlyStop",20,5),("silentTurn",2,2));
        ModelDigest After(int stops,int silent)=>Seen(Fable,100,("earlyStop",stops,5),("silentTurn",silent,4));
        var (side,effect)=Fresh("side");
        effect.Apply(Fable,list,first,now:Day(0));
        var once=effect.Apply(Fable,list,After(5,9),picked:null,now:Day(7));
        var onTrial=effect.Load()[Fable];
        string day7=Day(7).LocalDateTime.ToString("M'/'d"),day14=Day(14).LocalDateTime.ToString("M'/'d");
        bool held=once is {Dropped:0} && side.Read(Fable)!.Contains("MARK-FINISH") && onTrial.Watch.Single(w=>w.Title==Finish) is {Checks:[{Better:true,Rose:"silentTurn",Rate:5}]} trial &&
            trial.Next==Day(14) && !GuideSources.Settled(trial) && onTrial.History.Last(c=>c.Section==Finish) is {Kind:"checked",Fell:true,Rose:"silentTurn",Note:"better"} &&
            Dialog.WatchLine(onTrial,list.Sections[0]).EndsWith($" · {day7} 확인 5 · 줄었지만 말 없는 긴 작업이(가) 늘어 {day14} 이후 한 번 더 확인합니다.") &&
            Dialog.ChangeLines(effect.Load()).Any(l=>l.EndsWith("효과 확인 · Finish the task · 일찍 멈춤 메인 턴 100개당 20 → 5 · 줄었지만 말 없는 긴 작업이(가) 늘어 한 번 더 확인"));
        var again=effect.Apply(Fable,list,After(5,9),now:Day(14));
        var out2=effect.Load()[Fable];
        check(held && again is {Dropped:1} && !side.Read(Fable)!.Contains("MARK-FINISH") && out2.Dropped.Single() is {Title:Finish,Fell:true,Rose:"silentTurn"} &&
            out2.History.Last(c=>c.Section==Finish) is {Kind:"removed",Fell:true,Rose:"silentTurn",Note:"silentTurn",Turns:100} &&
            Dialog.ChangeLines(effect.Load()).Any(l=>l.EndsWith("뺌 · Finish the task · 일찍 멈춤 메인 턴 100개당 20 → 5 · 줄었지만 확인 두 번에서 다른 대상 행동이 늘어남(말 없는 긴 작업)")) &&
            Dialog.WatchLine(out2,list.Sections[0])==$"이 행동은 줄었지만 확인 두 번에서 다른 대상 행동이 늘어 {day14}에 뺐습니다. 자동으로는 다시 넣지 않으며, 직접 고르면 넣습니다." &&
            Dialog.GuideState(side,Fable,out2).Contains(" · 효과 확인에서 뺀 문구 1개"),
            "a section whose behavior went down while another counted behavior rose is looked at once more, and is taken out when another has risen then too");
        var (calm,passing)=Fresh("passing");
        passing.Apply(Fable,list,first,now:Day(0));
        passing.Apply(Fable,list,After(5,9),now:Day(7));
        var calmer=passing.Apply(Fable,list,After(5,2),now:Day(14));
        check(calmer is {Dropped:0} && calm.Read(Fable)!.Contains("MARK-FINISH") && passing.Load()[Fable].Watch.Single(w=>w.Title==Finish) is {Checks.Count:2} stays &&
            GuideSources.Settled(stays) && Dialog.WatchLine(passing.Load()[Fable],list.Sections[0]).EndsWith(" 확인 5 · 줄어서 유지합니다."),
            "when the other behavior is back down at the second look, the section stays for good");

        // The click back to the automatic choice.
        var two=Seen(Fable,40,("earlyStop",9,4),("silentTurn",5,3));
        var (clicked,clicker)=Fresh("click");
        clicker.Apply(Fable,list,null,picked:["Keep people informed"],now:Day(0));
        var unread=clicker.Apply(Fable,list,two,automatic:true,reading:true,now:Day(1));
        bool none=unread is {Outcome:FillOutcome.Written,Sections:0,Added:0} && clicked.Read(Fable)==null && clicker.Load()[Fable] is {Manual:false,Watch.Count:0,LastAdded:null};
        var counted=clicker.Apply(Fable,list,two,automatic:true,now:Day(1));
        check(none && counted is {Outcome:FillOutcome.Written,Sections:1,Added:1} && clicked.Read(Fable)!.Contains("MARK-FINISH") && !clicked.Read(Fable)!.Contains("MARK-UPDATES") &&
            clicker.Apply(Fable,list,two,automatic:true,now:Day(2)) is {Outcome:FillOutcome.Unchanged,Sections:1,Added:0} &&
            GuideSources.Choose(list,clicker.Load()[Fable]).SequenceEqual([Finish]) && GuideSources.Choose(list,new()).Count==0,
            "going back to the automatic choice adds one text for what is seen most and no more, none on the count alone where Claude is to read first, and the picker ticks only what the file is made of");

        // The run's own record: up to when it read, and what it said.
        var (ran,runner)=Fresh("ran");
        bool nothing=runner.LastRun()==null;
        Directory.CreateDirectory(ran.Folder);
        runner.Ran(Day(3),"12/25 09:05 확인 · 모델 1개 · 바뀐 것 없음 1");
        var last=runner.LastRun();
        File.WriteAllText(Path.Combine(ran.Folder,"state.json"),"{ not json");
        check(nothing && last?.Note=="12/25 09:05 확인 · 모델 1개 · 바뀐 것 없음 1" && last.Value.At==Day(3) && runner.LastRun()==null &&
            runner.Read() is {Count:0},"the time a run read up to is kept with what it said, also when it changed nothing, and a file that can't be read counts as none");
        check(Dialog.FillSummary([new(Fable,FillOutcome.Unchanged,0,Few:true),new(Opus,FillOutcome.NoPage,0,Few:true),new(Sonnet,FillOutcome.Written,1,Added:1),
                new(Haiku,FillOutcome.Kept,0,Few:true),new("claude-old-1-0",FillOutcome.Removed,0,Few:true)],
                new DateTimeOffset(2026,12,25,9,5,0,DateTimeOffset.Now.Offset))==
            "12/25 09:05 확인 · 모델 5개 · 파일을 채우거나 고침 1 · 넣은 문구 1 · 바뀐 것 없음 1 · 직접 쓴 파일이라 그대로 둠 1 · 지운 파일이라 다시 채우지 않음 1 · 공식 페이지 없음 1 · "+
            "도구를 쓴 메인 턴이 20개가 안 돼 새 문구를 찾지 않은 모델 1",
            "a run's summary names the models it passed over and why: no page, or too few turns to look for a behavior; one passed over for another reason is named once, by that reason");
    }

    static void Names(Action<bool,string> check,string root)
    {
        check(ModelGuides.Normalize("us.anthropic.claude-opus-5-6-v1:0")==Opus && ModelGuides.Normalize("claude-fable-5-2[1m]")==Fable &&
            ModelGuides.Normalize("claude-haiku-5-5-20261001")==Haiku && ModelGuides.Normalize("claude-sonnet-5-6@20260101")==Sonnet &&
            ModelGuides.Normalize("  Claude-Opus-5-6 ")==Opus && ModelGuides.Normalize("global.anthropic.claude-fable-5-2-v2")==Fable,
            "model IDs lose the provider prefix, version, date and context suffix");
        check(new[]{"","opus","gpt-5","claude-","claude-../x","claude-a/b",@"claude-a\b","claude-opus 5","claude-a.md",
            "claude-opus\n-5-6","claude-"+new string('a',200)}.All(name=>ModelGuides.Normalize(name)==null) && ModelGuides.Normalize(null)==null,
            "anything that is not a plain Claude model ID never becomes a file name");
        var guides=new ModelGuides(Path.Combine(root,"names"));
        check(guides.Resolve("opus")==Opus && guides.Resolve(" HAIKU ")==Haiku && guides.Resolve("fable")==Fable &&
            guides.Resolve("sonnet")==Sonnet && guides.Resolve("claude-opus-5-5")=="claude-opus-5-5" && guides.Resolve("turbo")==null,
            "short model names resolve to the current models and unknown names resolve to nothing");
        Directory.CreateDirectory(guides.Folder);
        File.WriteAllText(Path.Combine(guides.Folder,"aliases.json"),"""{"opus":"claude-opus-5-5","fast":"us.anthropic.claude-haiku-5-5-v1:0","bad":7}""");
        check(guides.Resolve("opus")=="claude-opus-5-5" && guides.Resolve("fast")==Haiku && guides.Resolve("sonnet")==Sonnet &&
            guides.Resolve("bad")==null,"aliases.json overrides and extends the built-in names");
        File.WriteAllText(Path.Combine(guides.Folder,"aliases.json"),"{ broken");
        check(guides.Resolve("opus")==Opus,"an unreadable aliases.json falls back to the built-in names");
        check(ModelGuides.Supports("2.1.345") && ModelGuides.Supports("2.1.356") && ModelGuides.Supports("3.0.0") &&
            !ModelGuides.Supports("2.1.344") && !ModelGuides.Supports("2.1.310") && !ModelGuides.Supports("") && !ModelGuides.Supports(null),
            "guide hooks need a CLI that reports the model to PreToolUse");
        check(ModelGuides.Page(Fable)=="https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/prompting-claude-fable-5-2",
            "official page address for a model");
    }

    static JsonElement Call(string session,string model,string tool="Bash",object? input=null,string agent="",string cwd="",string transcript="")=>
        JsonSerializer.SerializeToElement(new {session_id=session,transcript_path=transcript,cwd,hook_event_name="PreToolUse",model,
            tool_name=tool,tool_input=input ?? new {command="private command text"},tool_use_id="toolu_1",agent_id=agent});
    static JsonElement Fields(GuideReply reply)
    {
        using var doc=JsonDocument.Parse(reply.Json);
        return doc.RootElement.Field("hookSpecificOutput").Clone();
    }
    static void Write(ModelGuides guides,string id,string text,int age=0)
    {
        Directory.CreateDirectory(guides.Folder);
        File.WriteAllText(guides.PathOf(id),text);
        File.SetLastWriteTimeUtc(guides.PathOf(id),new DateTime(2026,12,1,0,0,0,DateTimeKind.Utc).AddSeconds(age));
    }

    static void Replies(Action<bool,string> check,string root)
    {
        var guides=new ModelGuides(Path.Combine(root,"replies"));
        check(guides.Reply(Call("s0",Fable)).Json=="{}" && guides.Read(Fable)==null,"a model without a guide file gets nothing");
        Write(guides,Fable,"\uFEFF  Marker FABLE-GUIDE-1.\n");
        Write(guides,Opus,"Marker OPUS-GUIDE-1.");
        Write(guides,Sonnet," \r\n\t ");
        var first=guides.Reply(Call("s1","claude-fable-5-2[1m]"));
        var fields=Fields(first);
        string context=fields.Str("additionalContext");
        check(first.Context && !first.Prompt && fields.Str("hookEventName")=="PreToolUse" &&
            context.StartsWith("<model-guide model=\""+Fable+"\">\n") && context.EndsWith("\nMarker FABLE-GUIDE-1.\n</model-guide>") &&
            context.Contains("The user's own instructions take precedence") && fields.Field("updatedInput").ValueKind==JsonValueKind.Undefined &&
            !first.Json.Contains("private command text"),
            "the first tool call of a session receives its model's guide and nothing from the tool input comes back");
        check(guides.Reply(Call("s1",Fable)).Json=="{}" && guides.Reply(Call("s1",Fable,"Read")).Json=="{}","later tool calls receive nothing");
        check(guides.Reply(Call("s2",Fable,agent:"agent-7")).Json=="{}" && guides.Reply(Call("s2",Fable)).Context,
            "a tool call inside a subagent is ignored and does not count as the session's first");
        check(guides.Reply(Call("s3",Sonnet)).Json=="{}" && guides.Reply(Call("s3","gpt-5")).Json=="{}" && guides.Reply(Call("",Fable)).Json=="{}",
            "an empty guide, an unknown model or a missing session ID adds nothing");

        var switched=guides.Reply(Call("s1",Opus));
        check(switched.Context && Fields(switched).Str("additionalContext") is var changed && changed.Contains("Marker OPUS-GUIDE-1.") &&
            changed.Contains("The session's model changed to this one") && guides.Reply(Call("s1",Opus)).Json=="{}",
            "a model switch gives the new model's guide once and says the earlier block no longer applies");
        guides.Reply(Call("s4",Fable));
        Write(guides,Fable,"Marker FABLE-GUIDE-2.",1);
        var edited=guides.Reply(Call("s4",Fable));
        check(edited.Context && Fields(edited).Str("additionalContext") is var replaced && replaced.Contains("FABLE-GUIDE-2") &&
            replaced.Contains("This replaces the earlier model-guide block") && guides.Reply(Call("s4",Fable)).Json=="{}",
            "an edited guide file reaches a running session once");
        int given=0;
        for(int i=2;i<14;i++)
        {
            Write(guides,Fable,"Marker FABLE-GUIDE-"+i+".",i);
            if(guides.Reply(Call("s5",Fable)).Context)given++;
        }
        check(given==ModelGuides.MaxPerSession && ModelGuides.MaxPerSession==8 && guides.Reply(Call("s5",Opus)).Json=="{}",
            "a session is never given a guide more than eight times");

        guides.Reply(Call("s6",Fable));
        JsonElement Compact(string session,string agent="")=>JsonSerializer.SerializeToElement(
            new {session_id=session,hook_event_name="PreCompact",trigger="auto",agent_id=agent});
        bool quiet=guides.Reply(Compact("s6","agent-7")).Json=="{}" && guides.Reply(Call("s6",Fable)).Json=="{}";
        var again=guides.Reply(Compact("s6"));
        var after=guides.Reply(Call("s6",Fable));
        check(quiet && again.Json=="{}" && after.Context && !Fields(after).Str("additionalContext").Contains("replaces the earlier") &&
            guides.Reply(Call("s6",Fable)).Json=="{}","after a compaction of the main session the guide is given again as new");
        JsonElement End(string session,string reason,string agent="")=>JsonSerializer.SerializeToElement(
            new {session_id=session,hook_event_name="SessionEnd",reason,agent_id=agent});
        guides.Reply(Call("s7",Fable));
        bool kept=guides.Reply(End("s7","logout")).Json=="{}" && guides.Reply(Call("s7",Fable)).Json=="{}" &&
            guides.Reply(End("s7","clear","agent-2")).Json=="{}" && guides.Reply(Call("s7",Fable)).Json=="{}";
        check(kept && guides.Reply(End("s7","clear")).Json=="{}" && guides.Reply(Call("s7",Fable)).Context && guides.Reply(Call("s7",Fable)).Json=="{}",
            "after /clear the guide is given again, and no other way a session ends brings it back");

        Write(guides,Haiku,new string('가',ModelGuides.Limit-1)+"\U0001F600"+new string('§',500));
        string cut=Fields(guides.Reply(Call("s7",Haiku))).Str("additionalContext");
        check(cut.Length<10000 && cut.Contains("[cut: the guide file is longer than the hook limit]") && !cut.Contains('§') &&
            !cut.Any(char.IsSurrogate),"a long guide is cut below the hook limit without splitting a character");
        check(guides.Reply(JsonSerializer.SerializeToElement("text")).Json=="{}" && guides.Reply(default).Json=="{}" &&
            guides.Reply(JsonSerializer.SerializeToElement(new {hook_event_name="Stop",session_id="s8",model=Fable})).Json=="{}" &&
            guides.Reply(JsonSerializer.SerializeToElement(new {hook_event_name="PreToolUse",session_id=5,model=new[]{1},tool_name="Agent",tool_input="x"})).Json=="{}",
            "unexpected input always answers with an empty object");
        check(guides.Known().SequenceEqual([Fable,Opus,Sonnet,Haiku]) && guides.Known(["claude-test-9","../x"]).Last()=="claude-test-9",
            "the guide window lists the usual models and any other model seen");
    }

    static void Subagents(Action<bool,string> check,string root)
    {
        var guides=new ModelGuides(Path.Combine(root,"agents"));
        Write(guides,Fable,"Marker FABLE-SUB.");
        Write(guides,Haiku,"Marker HAIKU-SUB.");
        Write(guides,Sonnet,"Marker SONNET-SUB.");
        string work=Directory.CreateDirectory(Path.Combine(root,"agents","repo","src")).FullName;
        string repo=Path.GetDirectoryName(work)!;
        Directory.CreateDirectory(Path.Combine(repo,".git"));
        string config=Path.Combine(root,"agents","account");
        string transcript=Path.Combine(config,"projects","C--repo",Guid.NewGuid()+".jsonl");
        void Agent(string folder,string name,string front)
        {
            Directory.CreateDirectory(Path.Combine(folder,"agents"));
            File.WriteAllText(Path.Combine(folder,"agents",name+".md"),"---\nname: "+name+"\n"+front+"\n---\nBody\nmodel: opus\n");
        }
        Agent(Path.Combine(repo,".claude"),"reviewer","model: \"sonnet\"  # fast");
        Agent(config,"reviewer","model: haiku");
        Agent(config,"planner","model: inherit");
        Agent(config,"helper","model: claude-haiku-5-5");
        Agent(config,"plain","description: no model line");
        Agent(Path.Combine(root,"agents",".claude"),"outside","model: haiku");
        GuideReply Spawn(string session,object input)=>guides.Reply(Call(session,Fable,"Agent",input,cwd:work,transcript:transcript));
        string? Added(GuideReply reply)=>reply.Prompt ? Fields(reply).Field("updatedInput").Str("prompt") : null;

        var named=Spawn("a1",new {description="Look",prompt="Find the file.",subagent_type="general-purpose",model="haiku",run_in_background=true});
        var input=Fields(named).Field("updatedInput");
        check(named.Context && named.Prompt && input.Str("prompt").StartsWith("Find the file.\n\n<model-guide model=\""+Haiku+"\">") &&
            input.Str("prompt").EndsWith("Marker HAIKU-SUB.\n</model-guide>") && input.Str("description")=="Look" &&
            input.Str("subagent_type")=="general-purpose" && input.Str("model")=="haiku" &&
            input.Field("run_in_background").ValueKind==JsonValueKind.True && input.EnumerateObject().Count()==5 &&
            Fields(named).Str("additionalContext").Contains("FABLE-SUB"),
            "an Agent call gets the subagent model's guide appended to its prompt with every other field unchanged");
        var later=Spawn("a1",new {prompt="Second task."});
        check(!later.Context && Added(later)?.EndsWith("Marker FABLE-SUB.\n</model-guide>")==true &&
            Added(Spawn("a1",new {prompt="Third",subagent_type="general-purpose"}))?.Contains("FABLE-SUB")==true,
            "a subagent without a model of its own inherits the session's model");
        check(Added(Spawn("a1",new {prompt="x",subagent_type="reviewer"}))?.Contains("SONNET-SUB")==true &&
            Added(Spawn("a1",new {prompt="x",subagent_type="planner"}))?.Contains("FABLE-SUB")==true &&
            Added(Spawn("a1",new {prompt="x",subagent_type="helper"}))?.Contains("HAIKU-SUB")==true,
            "an agent file names the model, and the project's file wins over the account's");
        check(Added(Spawn("a1",new {prompt="x",subagent_type="plain"}))==null && Added(Spawn("a1",new {prompt="x",subagent_type="missing"}))==null &&
            Added(Spawn("a1",new {prompt="x",subagent_type="plugin:reviewer"}))==null && Added(Spawn("a1",new {prompt="x",subagent_type=@"..\reviewer"}))==null &&
            Added(Spawn("a1",new {prompt="x",subagent_type="outside"}))==null && Added(Spawn("a1",new {prompt="x",model="opus"}))==null &&
            Added(Spawn("a1",new {prompt="x",model="turbo"}))==null && Added(Spawn("a1",new {description="no prompt"}))==null,
            "a subagent whose model cannot be told, or has no guide, keeps its prompt");
        var nested=guides.Reply(Call("a1",Sonnet,"Agent",new {prompt="nested",model="haiku"},agent:"agent-1"));
        var heir=guides.Reply(Call("a1",Haiku,"Agent",new {prompt="nested again"},agent:"agent-1"));
        check(Added(Spawn("a1",new {prompt="Already has <model-guide model=\"x\"> inside",model="haiku"}))==null &&
            guides.Reply(Call("a1",Fable,"Task",new {prompt="other tool",model="haiku"})).Json=="{}",
            "a prompt is not given a guide twice, and only Agent calls are rewritten");
        check(!nested.Context && Added(nested)?.StartsWith("nested\n\n<model-guide model=\""+Haiku+"\">")==true && Added(nested)!.EndsWith("Marker HAIKU-SUB.\n</model-guide>") &&
            Fields(nested).Field("additionalContext").ValueKind==JsonValueKind.Undefined &&
            !heir.Context && Added(heir)?.EndsWith("Marker HAIKU-SUB.\n</model-guide>")==true &&
            guides.Reply(Call("a9",Fable,agent:"agent-1")).Json=="{}" && guides.Reply(Call("a9",Fable)).Context,
            "a subagent's own subagent is given the guide of its model, and a tool call inside a subagent neither gets the session's guide nor uses it up");
    }

    static void Receiver(Action<bool,string> check,string root)
    {
        var guides=new ModelGuides(Path.Combine(root,"http"));
        Write(guides,Fable,"Marker HTTP-GUIDE. 한글도 그대로.");
        bool on=true;
        string url;
        using var client=new HttpClient {Timeout=TimeSpan.FromSeconds(10)};
        (HttpStatusCode Status,string Body,string? Type) Send(string address,string? body,HttpMethod? method=null)
        {
            using var request=new HttpRequestMessage(method ?? HttpMethod.Post,address);
            if(body!=null)request.Content=new StringContent(body,Encoding.UTF8,"application/json");
            using var response=client.Send(request);
            using var reader=new StreamReader(response.Content.ReadAsStream(),Encoding.UTF8);
            return (response.StatusCode,reader.ReadToEnd(),response.Content.Headers.ContentType?.MediaType);
        }
        using(var server=GuideServer.Start(guides,()=>on))
        {
            url=server.Url;
            var address=new Uri(url);
            using(var another=GuideServer.Start(guides))
                check(address.Host=="127.0.0.1" && address.Scheme=="http" && address.Segments is [_,var token,"hook"] && token.Length==49 &&
                    url!=another.Url && !another.Url.Contains(token),"the receiver listens on loopback behind a random path token for each start");
            string hook=Call("h1",Fable,"Write",new {file_path="C:\\x",content=new string('z',300000)}).GetRawText();
            var reply=Send(url,hook);
            using var parsed=JsonDocument.Parse(reply.Body);
            check(reply.Status==HttpStatusCode.OK && reply.Type=="application/json" &&
                parsed.RootElement.Field("hookSpecificOutput").Str("additionalContext").Contains("Marker HTTP-GUIDE. 한글도 그대로.") &&
                Send(url,hook) is {Status:HttpStatusCode.OK,Body:"{}"},"a hook posted over HTTP gets the guide once, then an empty object");
            string port=address.Authority;
            var wrong=Send($"http://{port}/{new string('0',48)}/hook",Call("h2",Fable).GetRawText());
            var other=Send(url+"/extra",Call("h2",Fable).GetRawText());
            var get=Send(url,null,HttpMethod.Get);
            check(wrong.Status!=HttpStatusCode.OK && !wrong.Body.Contains("model-guide") && other.Status==HttpStatusCode.NotFound && other.Body=="" &&
                get.Status==HttpStatusCode.MethodNotAllowed && get.Body=="" && server.Served==(2,1,0),
                "a wrong token, another path or another method is refused and reads no guide");
            check(Send(url,"{ not json") is {Status:HttpStatusCode.OK,Body:"{}"} && Send(url,"[1,2]") is {Status:HttpStatusCode.OK,Body:"{}"} &&
                Send(url,"") is {Status:HttpStatusCode.OK,Body:"{}"},"a body that is not a hook input still answers 200 with an empty object");
            var spawn=Send(url,Call("h1",Fable,"Agent",new {prompt="Go",model="claude-fable-5-2"}).GetRawText());
            using var rewritten=JsonDocument.Parse(spawn.Body);
            check(rewritten.RootElement.Field("hookSpecificOutput").Field("updatedInput").Str("prompt").StartsWith("Go\n\n<model-guide ") &&
                server.Served==(6,1,1),"the receiver counts what it gave without keeping any of it");
            on=false;
            check(Send(url,Call("h3",Fable).GetRawText()) is {Status:HttpStatusCode.OK,Body:"{}"},"turning the setting off stops guides for running sessions");
            on=true;
            check(Send(url,Call("h3",Fable).GetRawText()).Body.Contains("HTTP-GUIDE"),"turning it back on resumes them");
        }
        var watch=System.Diagnostics.Stopwatch.StartNew();
        bool refused=false;
        try { Send(url,"{}"); } catch(HttpRequestException) { refused=true; }
        check(refused && watch.ElapsedMilliseconds<5000,"after the dashboard closes the address refuses connections at once");
    }

    static void Launch(Action<bool,string> check,string root)
    {
        const string url="http://127.0.0.1:50123/0123abcd/hook";
        using var only=JsonDocument.Parse(ModelGuides.Settings(url));
        var hooks=only.RootElement.Field("hooks");
        var tool=hooks.Field("PreToolUse")[0];
        var compact=hooks.Field("PreCompact")[0];
        var cleared=hooks.Field("SessionEnd")[0];
        check(hooks.EnumerateObject().Select(p=>p.Name).SequenceEqual(["PreToolUse","PreCompact","SessionEnd"]) && tool.Str("matcher")=="*" &&
            cleared.Str("matcher")=="clear" && cleared.Field("hooks").GetArrayLength()==1 && cleared.Field("hooks")[0].Str("type")=="http" &&
            cleared.Field("hooks")[0].Str("url")==url && cleared.Field("hooks")[0].Field("timeout").GetInt32()==3 &&
            tool.Field("hooks").GetArrayLength()==1 && tool.Field("hooks")[0].Str("type")=="http" && tool.Field("hooks")[0].Str("url")==url &&
            tool.Field("hooks")[0].Field("timeout").GetInt32()==3 && compact.Field("matcher").ValueKind==JsonValueKind.Undefined &&
            compact.Field("hooks")[0].Str("url")==url && compact.Field("hooks")[0].Str("type")=="http",
            "guide-only launch settings hold the three HTTP hooks with a short timeout, the one for a session's end only for /clear");
        var channel=Guid.NewGuid();
        const string exe=@"C:\Program Files\RelayDeck\RelayDeck.exe";
        string plain=RelaySignal.Settings(channel,exe);
        using var merged=JsonDocument.Parse(RelaySignal.Settings(channel,exe,url));
        using var relay=JsonDocument.Parse(plain);
        var both=merged.RootElement.Field("hooks");
        string[] events=["SessionStart","UserPromptSubmit","PostModelSwitch","Stop","StopFailure"];
        check(relay.RootElement.Field("hooks").EnumerateObject().Select(p=>p.Name).SequenceEqual(events) && !plain.Contains("http") &&
            both.EnumerateObject().Select(p=>p.Name).SequenceEqual([..events,"PreToolUse","PreCompact","SessionEnd"]) &&
            both.Field("SessionEnd").GetRawText()==hooks.Field("SessionEnd").GetRawText() &&
            events.All(name=>both.Field(name).GetRawText()==relay.RootElement.Field("hooks").Field(name).GetRawText() &&
                both.Field(name)[0].Field("hooks")[0].Str("command")==exe &&
                both.Field(name)[0].Field("hooks")[0].Field("args")[1].GetString()==channel.ToString("N")) &&
            both.Field("PreToolUse").GetRawText()==hooks.Field("PreToolUse").GetRawText() &&
            both.Field("PreCompact").GetRawText()==hooks.Field("PreCompact").GetRawText(),
            "one --settings value carries the relay command hooks unchanged together with the guide hooks");
        string store=Path.Combine(root,"settings");
        bool fresh=Preferences.Load(store).ApplyModelGuides || JsonSerializer.Deserialize<Preferences>("{}")!.ApplyModelGuides ||
            Preferences.Load(store).FillModelGuides || JsonSerializer.Deserialize<Preferences>("{}")!.FillModelGuides;
        new Preferences {ApplyModelGuides=true}.Save(store);
        bool applyOnly=Preferences.Load(store) is {ApplyModelGuides:true,FillModelGuides:false};
        new Preferences {ApplyModelGuides=true,FillModelGuides=true}.Save(store);
        check(!fresh && applyOnly && Preferences.Load(store) is {ApplyModelGuides:true,FillModelGuides:true},
            "model guides and the automatic fill start off, each stays on once enabled, and one does not turn on the other");
    }

    static void Digest(Action<bool,string> check,string root)
    {
        var until=DateTimeOffset.UtcNow;
        var since=until.AddDays(-7);
        string a=Path.Combine(root,"digest","A","projects"),b=Path.Combine(root,"digest","B","projects");
        var session=Guid.NewGuid();
        int tick=0;
        string At(bool old=false)=>(old ? since.AddDays(-1) : since.AddHours(1)).AddSeconds(tick++).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        string Row(object value)=>JsonSerializer.Serialize(value);
        string User(string text,bool human=true,bool old=false)=>human
            ? Row(new {type="user",timestamp=At(old),origin=new {kind="human"},message=new {role="user",content=text}})
            : Row(new {type="user",timestamp=At(old),message=new {role="user",content=new object[]{new {type="text",text}}}});
        string Says(string model,string? text,string? stop,string? effort=null,object[]? uses=null,bool old=false,bool error=false)
        {
            var content=new List<object>();
            if(text!=null)content.Add(new {type="text",text});
            content.AddRange(uses ?? []);
            return Row(new {type="assistant",timestamp=At(old),effort,isApiErrorMessage=error,message=new {model,stop_reason=stop,content}});
        }
        object Use(string name,string id="toolu_0",object? input=null)=>new {type="tool_use",id,name,input=input ?? new {}};
        var rows=new List<string>
        {
            Row(new {type="mode",mode="default"}),
            User("예전 요청",old:true),
            Says(Fable,"예전 응답입니다.","end_turn",old:true),
            // A guide handed over before the period. Its turns count from then, for whoever asks from that far back.
            Row(new {type="attachment",timestamp=At(old:true),attachment=new {type="hook_additional_context",hookEvent="PreToolUse",hookName="PreToolUse:Bash",
                content=new[]{"<model-guide model=\"claude-fable-5-2\">\nAn earlier text.\n</model-guide>"}}}),
            Row(new {type="user",timestamp=At(),isMeta=true,message=new {role="user",content="meta"}}),
            User("<system-reminder>not typed</system-reminder>",human:false),
            User("작업해줘"),
            Says("claude-fable-5-2[1m]","끝났습니다.","end_turn","high"),
            User("계속"),
            Says(Fable,"다음 단계로 **진행할까요?**","end_turn","high"),
            User("네"),
        };
        for(int i=0;i<30;i++)rows.Add(Says(Fable,null,"tool_use","xhigh",[Use("Bash")]));
        rows.Add(Says(Fable,"완료했습니다.","end_turn","xhigh"));
        rows.Add(User("다음 작업 부탁"));
        rows.Add(Says(Fable,"나눠서 맡깁니다.","tool_use",uses:[Use("Agent","toolu_a1",new {model="OPUS",prompt="p"}),Use("Agent","toolu_a2"),
            Use("Agent","toolu_a3"),Use("Agent","toolu_a4"),Use("Agent","toolu_a5",new {model="claude-haiku-5-5"})]));
        // What RelayDeck's hook added to this conversation in its fourth turn, as Claude Code records it.
        rows.Add(Row(new {type="attachment",timestamp=At(),attachment=new {type="hook_additional_context",hookEvent="PreToolUse",hookName="PreToolUse:Agent",
            content=new[]{"<model-guide model=\"claude-fable-5-2\">\nStanding adjustments.\n</model-guide>"}}}));
        rows.Add(Row(new {type="user",timestamp=At(),message=new {role="user",content=new object[]{new {type="tool_result",tool_use_id="toolu_a1",content="[Request interrupted by user] quoted in a result"}}}}));
        rows.Add(Says(Fable,"끝.","end_turn"));
        rows.Add(User("[Request interrupted by user]",human:false));
        rows.Add(Says(Fable,"길게 쓰다가","max_tokens"));
        rows.Add(Says(Fable,null,"refusal"));
        rows.Add(Says(Fable,"API Error","end_turn",error:true));
        rows.Add(Row(new {type="system",timestamp=At(),subtype="model_refusal_fallback",originalModel="claude-fable-5-2"}));
        rows.Add("{ broken line");
        string main=Path.Combine(Directory.CreateDirectory(Path.Combine(a,"C--work")).FullName,session+".jsonl");
        File.WriteAllLines(main,rows);
        // The same conversation reached through a second account, as a Desktop hard link would look.
        File.Copy(main,Path.Combine(Directory.CreateDirectory(Path.Combine(b,"C--work")).FullName,session+".jsonl"));
        var agents=Directory.CreateDirectory(Path.Combine(a,"C--work",session.ToString(),"subagents"));
        File.WriteAllLines(Path.Combine(agents.FullName,"agent-1.jsonl"),[User("Do the part",human:false),Says(Opus,"Is this enough?","end_turn","low")]);
        File.WriteAllText(Path.Combine(agents.FullName,"agent-1.meta.json"),Row(new {agentType="general-purpose",model="claude-opus-5-6[1m]",toolUseId="toolu_a1"}));
        var results=Directory.CreateDirectory(Path.Combine(a,"C--work",session.ToString(),"tool-results"));
        File.WriteAllLines(Path.Combine(results.FullName,"saved.jsonl"),[Says(Sonnet,"not a transcript","end_turn")]);
        string stale=Path.Combine(a,"C--work",Guid.NewGuid()+".jsonl");
        File.WriteAllLines(stale,[User("old file"),Says(Sonnet,"old file","end_turn")]);
        File.SetLastWriteTimeUtc(stale,since.UtcDateTime.AddDays(-3));
        string second=Path.Combine(Directory.CreateDirectory(Path.Combine(b,"C--other")).FullName,Guid.NewGuid()+".jsonl");
        // This session only talks about the tag: in a message, in another hook's text, and in a row of another kind.
        File.WriteAllText(second,"{\"type\":\"user\",\"big\":\""+new string('q',8_100_000)+"\"}\n"+User("hello <model-guide model=\"claude-haiku-5-5\"> quoted")+"\r\n"+
            Says(Haiku,"hi","end_turn","medium")+"\n"+
            Row(new {type="attachment",timestamp=At(),attachment=new {type="hook_additional_context",content=new[]{"A note on <model-guide model=\"claude-haiku-5-5\"> blocks."}}})+"\n"+
            Row(new {type="attachment",timestamp=At(),attachment=new {type="hook_success",content=new[]{"<model-guide model=\"claude-haiku-5-5\">\nNot from a hook's context."}}}));

        var digest=GuideDigest.Scan([a,b,Path.Combine(root,"digest","missing"),a],since,until);
        var fable=digest.Models.FirstOrDefault(m=>m.Model==Fable);
        check(digest.Transcripts==3 && digest.Models.Select(m=>m.Model).SequenceEqual([Fable,Haiku,Opus]) && fable is {Sessions:1,SubagentRuns:0},
            "each conversation is read once across accounts, without old files or saved tool results");
        check(fable is {Turns:5,MainTurns:5,TypedTurns:5,Rows:37} && fable.Effort.Count==2 && fable.Effort["high"]==2 && fable.Effort["xhigh"]==31,
            "turns, assistant rows and the effort mix per model inside the period");
        GuideSignal? Signal(string name)=>fable!.Signals.GetValueOrDefault(name);
        check(Signal("earlyStop") is {Count:1,Sessions:1,Per100:20} && Signal("approvalOnly") is {Count:1,Per100:20} &&
            Signal("questionEnd") is {Count:1,Per100:20} && Signal("silentTurn") is {Count:1,Per100:20} &&
            Signal("heavyDelegation") is {Count:1,Per100:20},"main-session signals per 100 main turns");
        check(Signal("interrupted") is {Count:1,Per100:20} && Signal("maxTokens") is {Count:1,Per100:20} &&
            Signal("refusal") is {Count:2,Sessions:1,Per100:40} && fable!.Signals.Count==8,"interruptions, refusals and output limits per 100 turns");
        var opus=digest.Models.Single(m=>m.Model==Opus);
        var haiku=digest.Models.Single(m=>m.Model==Haiku);
        check(opus is {Sessions:0,SubagentRuns:1,Turns:1,MainTurns:0,Rows:1} && opus.Signals.Count==0 && opus.Effort["low"]==1 &&
            haiku is {Sessions:1,Turns:1,MainTurns:1,TypedTurns:1} && haiku.Signals.Count==0,
            "a subagent's transcript counts as a run, not as something the person saw, and an oversized row is skipped");
        check(digest.Aliases.Count==1 && digest.Aliases["opus"].Single() is {Key:Opus,Value:1},
            "what a short subagent model name actually ran as");
        var lines=Dialog.DigestLines(fable!).ToArray();
        check(lines[0]=="세션 1 · 서브에이전트 실행 0 · 턴 5 (메인 5, 직접 입력 5)" && lines[1]=="effort  xhigh 93.9% · high 6.1%" &&
            lines[2]=="메인 턴 100개당  질문으로 끝남 20 (1회) · 승인만 요청 20 (1회) · 일찍 멈춤 20 (1회) · 말 없는 긴 작업 20 (1회) · 과한 위임 20 (1회)" &&
            lines[3]=="전체 턴 100개당  사용자 중단 20 (1회) · 거절 40 (2회) · 출력 한도 20 (1회)" && lines.Length==5 &&
            Dialog.DigestLines(opus).Last()=="관찰된 신호 없음","the seven-day summary shown in the guide window");
        // The first two turns used no tool. The third did, and the guide was handed over in the fourth.
        check(fable!.Reachable is {Sessions:1,MainTurns:3,Signals.Count:2} could && could.Signals["silentTurn"] is {Count:1,Sessions:1,Per100:33.3} &&
            could.Signals["heavyDelegation"] is {Count:1,Per100:33.3} && haiku.Reachable==null && opus.Reachable==null,
            "the turns a guide could reach are those that end after the session has used a tool, with their own counts");
        check(fable.GuidedSince(since) is {Sessions:1,MainTurns:2,Signals.Count:1} given && given.Signals["heavyDelegation"] is {Count:1,Sessions:1,Per100:50} &&
            fable.Guided is {Sessions:1,MainTurns:5,Signals.Count:5} && fable.GuidedSince(until)==null && haiku.Guided==null && opus.Guided==null &&
            lines[4]=="가이드를 받은 세션 1 · 받은 뒤 메인 턴 5 · 그 100개당  질문으로 끝남 20 (1회) · 승인만 요청 20 (1회) · 일찍 멈춤 20 (1회) · 말 없는 긴 작업 20 (1회) · 과한 위임 20 (1회)",
            "a turn counts as given the guide from the hook's own row before it, by when that was, and not for text that mentions the tag");
        var none=GuideDigest.Scan([a,b],until.AddMinutes(5),until.AddMinutes(6));
        using var stop=new CancellationTokenSource();
        stop.Cancel();
        bool cancelled=false;
        try { GuideDigest.Scan([a,b],since,until,stop.Token); } catch(OperationCanceledException) { cancelled=true; }
        check(none.Models.Count==0 && none.Transcripts==0 && cancelled,"an empty period reads nothing and a closed window stops the scan");
    }

    // Manual end-to-end helper: keeps the real receiver up so an actual Claude Code session can be pointed at it.
    static void Desktop(Action<bool,string> check,string root)
    {
        string plugin=Path.Combine(root,"desktop","GuidePlugin");
        var guides=new ModelGuides(Path.Combine(root,"desktop"));
        Write(guides,Fable,"Marker DESKTOP-GUIDE.");
        string first;
        using(var server=GuideServer.Start(guides))
        {
            first=server.Url;
            ModelGuides.WritePlugin(plugin,first);
            using var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(plugin,".claude-plugin","plugin.json")));
            using var hooks=JsonDocument.Parse(File.ReadAllText(Path.Combine(plugin,"hooks","hooks.json")));
            var events=hooks.RootElement.Field("hooks");
            var tool=events.Field("PreToolUse")[0];
            check(manifest.RootElement.Str("name")=="relaydeck-model-guides" && events.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(["PreCompact","PreToolUse","SessionEnd"]) &&
                tool.Str("matcher")=="*" && tool.Field("hooks")[0].Str("type")=="http" && tool.Field("hooks")[0].Str("url")==first &&
                events.Field("PreCompact")[0].Field("hooks")[0].Str("url")==first && ModelGuides.PluginUrl(plugin)==first,
                "the Desktop plugin folder carries the same hooks and remembers the receiver address");
            var stamp=File.GetLastWriteTimeUtc(Path.Combine(plugin,"hooks","hooks.json"));
            ModelGuides.WritePlugin(plugin,first);
            using var second=GuideServer.Start(guides,last:first);
            check(File.GetLastWriteTimeUtc(Path.Combine(plugin,"hooks","hooks.json"))==stamp && second.Url!=first && GuideServer.Own(second.Url),
                "an unchanged plugin folder is not rewritten, and a taken address is replaced by a new one");
        }
        using(var again=GuideServer.Start(guides,last:first))
        {
            using var client=new HttpClient();
            string answer=client.PostAsync(first,new StringContent(Call("desktop-1",Fable).GetRawText(),Encoding.UTF8,"application/json"))
                .GetAwaiter().GetResult().Content.ReadAsStringAsync().GetAwaiter().GetResult();
            check(again.Url==first && answer.Contains("DESKTOP-GUIDE"),"after a restart the receiver answers on the address sessions already hold");
        }
        using(var fresh=GuideServer.Start(guides,last:"http://example.com:8080/"+new string('a',48)+"/hook"))
            check(fresh.Url.StartsWith("http://127.0.0.1:",StringComparison.Ordinal) && !GuideServer.Own("http://127.0.0.1:80/short/hook") &&
                !GuideServer.Own("http://127.0.0.1:5000/"+new string('a',48)+"/hook/extra") && !GuideServer.Own(null),
                "only a loopback address of the receiver's own shape is reused");
        File.WriteAllText(Path.Combine(plugin,"hooks","hooks.json"),File.ReadAllText(Path.Combine(plugin,"hooks","hooks.json")).Replace("127.0.0.1","10.0.0.9"));
        bool foreign=ModelGuides.PluginUrl(plugin)==null;
        File.WriteAllText(Path.Combine(plugin,"hooks","hooks.json"),"{ broken");
        check(foreign && ModelGuides.PluginUrl(plugin)==null && ModelGuides.PluginUrl(Path.Combine(root,"desktop","none"))==null,
            "a plugin folder that was changed or is unreadable gives no address");
        char sep=Path.PathSeparator;
        check(ModelGuides.PluginFolders(null,plugin,true)==plugin && ModelGuides.PluginFolders(@"C:\other"+sep+plugin.ToUpperInvariant(),plugin,true)==@"C:\other"+sep+plugin &&
            ModelGuides.PluginFolders(plugin,plugin,false)==null && ModelGuides.PluginFolders(@"C:\other"+sep+plugin,plugin,false)==@"C:\other" &&
            ModelGuides.PluginFolders("",plugin,false)==null,"the plugin folder is added once to the folders already named and taken out when the feature is off");
        var profile=new DesktopProfile(Path.Combine(root,"desktop","config"),Path.Combine(root,"desktop","data"),false,Guid.Empty,Guid.Empty);
        string? before=Environment.GetEnvironmentVariable(ModelGuides.PluginVariable);
        try
        {
            Environment.SetEnvironmentVariable(ModelGuides.PluginVariable,@"C:\mine"+sep+plugin);
            var on=profile.LaunchOptions("desktop.exe",(plugin,true));
            var off=profile.LaunchOptions("desktop.exe",(plugin,false));
            var untouched=profile.LaunchOptions("desktop.exe");
            Environment.SetEnvironmentVariable(ModelGuides.PluginVariable,null);
            var only=profile.LaunchOptions("desktop.exe",(plugin,true));
            var none=profile.LaunchOptions("desktop.exe",(plugin,false));
            check(on.Environment[ModelGuides.PluginVariable]==@"C:\mine"+sep+plugin && off.Environment[ModelGuides.PluginVariable]==@"C:\mine" &&
                untouched.Environment[ModelGuides.PluginVariable]==@"C:\mine"+sep+plugin && only.Environment[ModelGuides.PluginVariable]==plugin &&
                !none.Environment.ContainsKey(ModelGuides.PluginVariable) && on.Environment["CLAUDE_CONFIG_DIR"]==profile.Config &&
                on.ArgumentList.SequenceEqual(["--user-data-dir="+profile.Data]),
                "Desktop starts with the guide plugin folder in its environment only while the feature is on");
        }
        finally { Environment.SetEnvironmentVariable(ModelGuides.PluginVariable,before); }
    }

    const string Docs="https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/prompting-";
    // Made-up pages in the two layouts the documentation uses: a list of situations and a table of them.
    static string ListPage(string finish="Keep going until the work is done. MARK-FINISH")=>$$"""
        ---
        title: Prompting Claude Sample
        url: {{Docs}}{{Fable}}
        ---

        Start with the section that matches what you observe:

        * A turn ends before the work is done: [Finish the task](https://example.test/page#finish)
        * Long agentic turns look silent: [Keep people informed](https://example.test/page#informed)
        * Requests return `stop_reason: "refusal"`: [Refusals](https://example.test/page#refusals)

        ## Calibrate effort

        Start at `high`, the default for this model. `low` suits quick work.

        ## Finish the task

        If you see these stops, add text like this to your system prompt:

        ```text wrap
        # Finishing
        {{finish}}
        ```

        The text raised output tokens in testing.

        ## Keep people informed

        ### Change your harness

        Append this reminder after the tool results as a system message:

        ```text wrap
        MARK-REMINDER Say what you are doing.
        ```

        ### Say it up front

        You can also add this text to your
        system prompt:

        ```text wrap
        MARK-UPDATES Say in a line what you are about to do.
        ```

        ## Own the code

        If you want the structure improved, say that the code is its own:

        ```text wrap
        MARK-OWNER You own this code.
        ```

        ## Search dates

        Put the date in the system prompt:

        ```text wrap
        The current date is [[current_date]].
        ```

        ## After a stop

        Send this note in a `user` message:

        ```text
        MARK-USER The reply above was stopped.
        ```

        ## Refusals

        Nothing to add to the system prompt here.
        """.Replace("        ","").Replace("[[","{{").Replace("]]","}}");
    static string TablePage(string id=Opus)=>$$"""
        ---
        title: "Prompting Claude Table"
        url: {{Docs}}{{id}}
        ---

        ## Where to start

        | Your situation | Pattern |
        | ----- | ----- |
        | An agent asks for permission too often or leaves work unfinished out of caution. | [Fewer check-ins](https://example.test/t#a) |
        | A coding agent calls tools before it tells the user its plan. | [Progress updates](https://example.test/t#b) |
        | Replies go over a word limit. | [Word limits](https://example.test/t#c) |
        | A research agent searches for too long or stops too early. | [Research](https://example.test/t#d) (in another guide) |

        ## Calibrate effort

        Start with `output_config.effort` set to `medium`, the default. Try `max` last.

        ## Fewer check-ins

        If you see unnecessary check-ins, try adding the text to the end of your system prompt:

        ```text wrap
        MARK-CHECKINS Finish what the user asked.
        ```

        ## Progress updates

        To get the plan first, add this text to your system prompt:

        ```text wrap
        MARK-PROGRESS Tell the user your plan.
        ```

        ## Word limits

        Add this text to your system prompt only if your limit is strict:

        ```text wrap
        MARK-WORDS Aim under the limit.
        ```

        ## Research

        Test this text as an addition to a long system prompt:

        ~~~text
        MARK-RESEARCH Run only a few searches.
        ~~~
        """.Replace("        ","");
    // What goes in a file for the section about keeping a person informed: its scope is said first, since subagents read the file too.
    const string Updates=GuideSources.ForPeople+"\nMARK-UPDATES Say in a line what you are about to do.";
    static string Plain(string? text)=>(text ?? "").ReplaceLineEndings("\n");
    // Every turn here could be reached by a guide and was given it, whenever that is asked from, unless a check says otherwise with "with {Reachable=…,Given=…}".
    // Turns that were handed the guide and are still within reach of the reading: none has been moved to the record's sums yet.
    static Func<DateTimeOffset,DateTimeOffset,DateTimeOffset,ModelDigest?> Live(Func<DateTimeOffset,ModelDigest?> handed)=>
        (from,_,before)=>before==DateTimeOffset.MaxValue ? handed(from) : null;
    static ModelDigest Seen(string model,int mainTurns=40,params (string Signal,int Count,int Sessions)[] signals)
    {
        var all=new ModelDigest(model,5,0,mainTurns,mainTurns,mainTurns,mainTurns*3,new Dictionary<string,int> {["medium"]=mainTurns},
            signals.ToDictionary(s=>s.Signal,s=>new GuideSignal(s.Count,s.Sessions,100d*s.Count/Math.Max(1,mainTurns))));
        return all with {Reachable=all,Given=Live(_=>all)};
    }

    static void Sources(Action<bool,string> check,string root)
    {
        var list=OfficialGuide.Parse(Fable,ListPage());
        check(list.Title=="Prompting Claude Sample" && list.Effort=="high" && list.Sections.Select(s=>s.Title).SequenceEqual(["Finish the task","Keep people informed"]) &&
            list.Sections[0].Texts.SequenceEqual(["# Finishing\nKeep going until the work is done. MARK-FINISH"]) &&
            list.Sections[1].Texts.SequenceEqual(["MARK-UPDATES Say in a line what you are about to do."]),
            "a page gives only the texts it says to put in the system prompt: no reminder, user note, template or conditional line");
        check(list.Sections[0].Situation=="A turn ends before the work is done" && list.Sections[0].Signals.SequenceEqual(["earlyStop"]) &&
            list.Sections[1].Signals.SequenceEqual(["silentTurn"]),"each section keeps the situation the page lists for it, matched to a counted behavior");
        var table=OfficialGuide.Parse(Opus,TablePage());
        check(table.Title=="Prompting Claude Table" && table.Effort=="medium" &&
            table.Sections.Select(s=>s.Title).SequenceEqual(["Fewer check-ins","Progress updates","Word limits","Research"]) &&
            table.Sections[0].Signals.Order().SequenceEqual(["approvalOnly","earlyStop"]) && table.Sections[1].Signals.SequenceEqual(["silentTurn"]) &&
            table.Sections[2].Signals.Count==0 && table.Sections[3].Signals.Count==0 && table.Sections[3].Texts[0]=="MARK-RESEARCH Run only a few searches.",
            "a table of situations reads the same way, and a situation RelayDeck does not count matches nothing");
        bool Rejects(Func<object?> action)
        {
            try { action(); return false; }
            catch(InvalidDataException) { return true; }
        }
        check(Rejects(()=>OfficialGuide.Parse(Opus,ListPage())) && Rejects(()=>OfficialGuide.Parse(Fable,"# No front matter\n")) &&
            OfficialGuide.Parse(Haiku,TablePage(Haiku).Replace("`medium`, the default","a level you test")).Effort==null,
            "a page for another model is refused, and a page that names no starting effort gives none");

        var original=OfficialGuide.Transport;
        try
        {
            var seen=new List<HttpRequestMessage>();
            Func<HttpRequestMessage,HttpResponseMessage> serve=_=>new(HttpStatusCode.NotFound);
            OfficialGuide.Transport=()=>new Fake(request=>{
                seen.Add(request);
                var answer=serve(request);
                answer.RequestMessage??=request;
                return answer;
            });
            HttpResponseMessage Markdown(string text,string type="text/markdown")
            {
                var content=new ByteArrayContent(Encoding.UTF8.GetBytes(text));
                content.Headers.ContentType=new(type) {CharSet="utf-8"};
                return new(HttpStatusCode.OK) {Content=content};
            }
            string? Get(string id)=>OfficialGuide.Download(id,CancellationToken.None).GetAwaiter().GetResult();
            bool Fails<T>(Func<object?> action) where T:Exception
            {
                try { action(); return false; }
                catch(T) { return true; }
            }
            serve=_=>Markdown(ListPage());
            check(Get(Fable)==ListPage() && seen.Count==1 && seen[0].Method==HttpMethod.Get && seen[0].RequestUri!.AbsoluteUri==Docs+Fable+".md" &&
                seen[0].Headers.Authorization==null && !seen[0].Headers.Contains("Cookie") && seen[0].Content==null &&
                seen[0].Headers.UserAgent.ToString().StartsWith("RelayDeck/",StringComparison.Ordinal) && OfficialGuide.Address(Fable)==Docs+Fable+".md",
                "the official page is read with one anonymous HTTPS request that names RelayDeck and carries nothing else");
            serve=_=>new(HttpStatusCode.NotFound);
            bool missing=Get("claude-none-9-9")==null;
            serve=_=>Markdown("<html>sign in</html>","text/html");
            bool html=Fails<InvalidDataException>(()=>Get(Fable));
            serve=_=>Markdown(new string('x',600*1024));
            bool large=Fails<InvalidDataException>(()=>Get(Fable));
            serve=_=>new(HttpStatusCode.ServiceUnavailable);
            bool down=Fails<IOException>(()=>Get(Fable));
            serve=_=>{var moved=Markdown(ListPage());moved.RequestMessage=new(HttpMethod.Get,"https://example.com/elsewhere.md");return moved;};
            bool elsewhere=Fails<IOException>(()=>Get(Fable));
            int asked=seen.Count;
            check(missing && html && large && down && elsewhere && Fails<ArgumentException>(()=>Get("../secret")) && Fails<ArgumentException>(()=>Get("opus")) && seen.Count==asked,
                "no page, another host, a web page, an oversized answer and a server error are told apart, and only a plain model ID is asked for");

            var guides=new ModelGuides(Path.Combine(root,"sources"));
            var sources=new GuideSources(guides);
            string file=guides.PathOf(Fable);
            check(sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",2,2),("silentTurn",9,1))).Outcome==FillOutcome.Unchanged && !File.Exists(file) &&
                sources.Owner(Fable,sources.Load()[Fable])==GuideOwner.Nobody && sources.Load()[Fable].Effort=="high",
                "a behavior seen too few times or in one session adds nothing, and no file is made");
            var filled=sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",3,2)),now:DateTimeOffset.UtcNow.AddDays(-8));
            var origin=sources.Load()[Fable];
            check(filled is {Outcome:FillOutcome.Written,Sections:1} && guides.Read(Fable)=="# Finishing\nKeep going until the work is done. MARK-FINISH" && File.ReadAllText(file).Contains("# Finishing\r\nKeep") &&
                origin.Sections.SequenceEqual(["Finish the task"]) && !origin.Manual && origin.Checked!=null && sources.Owner(Fable,origin)==GuideOwner.RelayDeck,
                "a behavior seen in the sessions puts that section's official text in the model's file");
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddHours(-3));
            var stamp=File.GetLastWriteTimeUtc(file);
            check(sources.Apply(Fable,list,Seen(Fable)).Outcome==FillOutcome.Unchanged && File.GetLastWriteTimeUtc(file)==stamp &&
                sources.Load()[Fable].Sections.Count==1,"a text stays after its behavior stops showing, and an unchanged file is not rewritten");
            check(sources.Apply(Fable,list,Seen(Fable,40,("silentTurn",4,3))) is {Outcome:FillOutcome.Written,Sections:2} &&
                Plain(guides.Read(Fable))=="# Finishing\nKeep going until the work is done. MARK-FINISH\n\n"+Updates,
                "a newly seen behavior adds its section in page order");
            check(sources.Apply(Fable,OfficialGuide.Parse(Fable,ListPage("Carry on to the end. MARK-REVISED")),Seen(Fable)).Outcome==FillOutcome.Written &&
                guides.Read(Fable)!.Contains("MARK-REVISED") && !guides.Read(Fable)!.Contains("MARK-FINISH"),"a text the page changed is replaced in a file RelayDeck filled");
            File.AppendAllText(file,"My own line. MARK-MINE\r\n");
            check(sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9))).Outcome==FillOutcome.Kept && guides.Read(Fable)!.Contains("MARK-MINE") &&
                guides.Read(Fable)!.Contains("MARK-REVISED") && sources.Owner(Fable,sources.Load()[Fable])==GuideOwner.Person &&
                sources.Apply(Fable,list,null,picked:["Keep people informed"]).Outcome==FillOutcome.Kept && guides.Read(Fable)!.Contains("MARK-MINE"),
                "a file a person changed is left alone, by the automatic fill and by a choice of sections alike");
            check(sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9)),picked:["Keep people informed"],replace:true) is {Outcome:FillOutcome.Written,Sections:1} &&
                Plain(guides.Read(Fable))==Updates && sources.Load()[Fable].Manual &&
                sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9))).Outcome==FillOutcome.Unchanged && !guides.Read(Fable)!.Contains("MARK-FINISH"),
                "with the person's consent their sections replace the file, and what is seen later no longer adds to them");
            check(sources.Apply(Fable,list,null,picked:[]) is {Outcome:FillOutcome.Written,Sections:0} && guides.Read(Fable)==null &&
                sources.Owner(Fable,sources.Load()[Fable])==GuideOwner.Nobody &&
                sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",3,2)),automatic:true) is {Outcome:FillOutcome.Written,Sections:1} &&
                guides.Read(Fable)!.Contains("MARK-FINISH") && !sources.Load()[Fable].Manual,
                "choosing nothing empties the file, and going back to automatic fills it from what is seen");
            var bare=new OfficialGuide(Fable,"Sample","high",[]);
            check(sources.Apply(Fable,bare,Seen(Fable)) is {Outcome:FillOutcome.NoTexts,Sections:1} && guides.Read(Fable)!.Contains("MARK-FINISH") &&
                sources.Load()[Fable] is {Problem:"changed",Sections.Count:1} &&
                Dialog.GuideState(guides,Fable,sources.Load()[Fable]).EndsWith(" · 공식 문구 1개 (자동) · 공식 페이지에서 문구를 찾지 못해 그대로 둠") &&
                sources.Apply(Fable,list,Seen(Fable)).Outcome==FillOutcome.Unchanged && sources.Load()[Fable].Problem=="",
                "a page that no longer offers any text leaves a filled file as it is, and says so");
            Write(guides,Sonnet,"Written by hand before any fill. MARK-HAND");
            check(sources.Apply(Sonnet,OfficialGuide.Parse(Sonnet,TablePage(Sonnet)),Seen(Sonnet,40,("approvalOnly",5,3))).Outcome==FillOutcome.Kept &&
                guides.Read(Sonnet)=="Written by hand before any fill. MARK-HAND","a guide written by hand before the first fill is never replaced");
            var big=new OfficialGuide(Haiku,"Big","medium",[new("One","",[new string('a',4000),new string('b',4000)]),
                new("Two","",[new string('c',4000),"MARK-SHORT"])]);
            string composed=GuideSources.Compose(big,["One","Two"]);
            check(composed.Length<=ModelGuides.Limit && composed.Contains("aaaa") && composed.Contains("bbbb") && !composed.Contains("cccc") && composed.EndsWith("MARK-SHORT") &&
                GuideSources.Compose(big,["Two"]).StartsWith("cccc") && GuideSources.Compose(big,[])=="",
                "a file never grows past the hook limit: a text that does not fit is left out and shorter ones still go in");
            // Texts added by themselves keep the file short. A person's own choice may fill what a hook can carry.
            var wide=new OfficialGuide(Haiku,"Wide","medium",[new("Stops","Claude stops before the work is done.",[new string('s',3500)+" MARK-STOPS"]),
                new("Asks","Claude asks for approval before each step.",[new string('q',3500)+" MARK-ASKS"])]);
            var roomy=new ModelGuides(Path.Combine(root,"roomy"));
            var room=new GuideSources(roomy);
            var both=Seen(Haiku,40,("earlyStop",9,4),("approvalOnly",5,3));
            var opened=DateTimeOffset.Parse("2026-12-01T00:00:00Z");
            check(room.Apply(Haiku,wide,both,now:opened) is {Outcome:FillOutcome.Written,Sections:1} && roomy.Read(Haiku)!.Contains("MARK-STOPS") &&
                room.Apply(Haiku,wide,both,now:opened.AddDays(2)).Outcome==FillOutcome.Unchanged && !roomy.Read(Haiku)!.Contains("MARK-ASKS") &&
                !GuideSources.HasRoom(wide,room.Load()[Haiku],"Asks") && GuideSources.HasRoom(wide,room.Load()[Haiku],"Stops") &&
                room.Apply(Haiku,wide,both,automatic:true,now:opened.AddDays(2)).Outcome==FillOutcome.Unchanged && roomy.Read(Haiku)!.Length<=GuideSources.Room &&
                room.Apply(Haiku,wide,both,picked:["Stops","Asks"],now:opened.AddDays(2)) is {Outcome:FillOutcome.Written,Sections:2} &&
                roomy.Read(Haiku) is {Length:>GuideSources.Room and <=ModelGuides.Limit} picked && picked.Contains("MARK-ASKS") && GuideSources.Room==6000,
                "a text is not added by itself once the file would pass 6,000 characters, and a person can still pick it up to the hook limit");
            // Line breaks count once, as they are sent, though the file stores each as two characters.
            var lines=new OfficialGuide(Haiku,"Lines","medium",[new("Many lines","",[string.Join("\n",Enumerable.Repeat("0123456789",800))+"\nMARK-LAST-LINE"])]);
            var tall=new ModelGuides(Path.Combine(root,"tall"));
            var taller=new GuideSources(tall);
            check(taller.Apply(Haiku,lines,null,picked:["Many lines"]).Outcome==FillOutcome.Written && new FileInfo(tall.PathOf(Haiku)).Length>ModelGuides.Limit &&
                tall.Read(Haiku) is {Length:<=ModelGuides.Limit} whole && whole.EndsWith("MARK-LAST-LINE") && !whole.Contains("[cut") &&
                !Dialog.GuideState(tall,Haiku,taller.Load()[Haiku]).Contains("파일이 더 깁니다"),
                "a filled file with many lines is given whole: its line breaks are counted once, the way they are sent");
            check(ModelGuides.Normalize("claude-"+new string('a',300))==null && ModelGuides.Normalize(new string(' ',5000)+Fable)==null &&
                ModelGuides.Normalize(" "+Fable+"[1m] ")==Fable,"a model name of unreasonable length is not looked at");

            // A person deletes a file RelayDeck filled, or empties it.
            var gone=new ModelGuides(Path.Combine(root,"gone"));
            var remover=new GuideSources(gone);
            var often=Seen(Fable,40,("earlyStop",9,9),("silentTurn",9,9));
            remover.Apply(Fable,list,often,now:DateTimeOffset.UtcNow.AddDays(-8));
            bool first=remover.Apply(Fable,list,often) is {Outcome:FillOutcome.Written,Sections:2,Added:1};
            File.Delete(gone.PathOf(Fable));
            var after=remover.Apply(Fable,list,often);
            check(first && after is {Outcome:FillOutcome.Removed,Sections:0} && !File.Exists(gone.PathOf(Fable)) &&
                remover.Load()[Fable] is {Manual:true,Sections.Count:0} && remover.Apply(Fable,list,often).Outcome==FillOutcome.Unchanged && !File.Exists(gone.PathOf(Fable)) &&
                Dialog.GuideState(gone,Fable,remover.Load()[Fable])=="파일 없음 · 넣지 않음 · 고른 문구 없음" &&
                Dialog.FillSummary([after],new DateTimeOffset(2026,12,25,9,5,0,DateTimeOffset.Now.Offset))=="12/25 09:05 확인 · 모델 1개 · 지운 파일이라 다시 채우지 않음 1",
                "a filled file a person deleted is not filled again, and the window says why");
            check(remover.Apply(Fable,list,often,picked:["Keep people informed"]) is {Outcome:FillOutcome.Written,Sections:1} && gone.Read(Fable)!.Contains("MARK-UPDATES") &&
                remover.Apply(Fable,list,often,automatic:true) is {Outcome:FillOutcome.Written,Sections:1,Added:1} && !remover.Load()[Fable].Manual &&
                gone.Read(Fable)!.Contains("MARK-FINISH") && !gone.Read(Fable)!.Contains("MARK-UPDATES") &&
                remover.Apply(Fable,list,often,automatic:true) is {Outcome:FillOutcome.Unchanged,Sections:1,Added:0},
                "picking sections, or going back to automatic, fills a deleted file again: the automatic choice with one text, and no second while that one is on trial");
            File.WriteAllText(gone.PathOf(Fable),"  \r\n");
            check(remover.Apply(Fable,list,often).Outcome==FillOutcome.Removed && remover.Apply(Fable,list,often).Outcome==FillOutcome.Unchanged &&
                gone.Read(Fable)==null,"emptying a filled file counts the same as deleting it");

            // The file was written but its record was not: the next run takes the file as its own again.
            var torn=new ModelGuides(Path.Combine(root,"torn"));
            var mender=new GuideSources(torn);
            mender.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9),("silentTurn",9,9)),now:DateTimeOffset.UtcNow.AddDays(-9));
            string record=Path.Combine(torn.Folder,"sources.json"),before=File.ReadAllText(record);
            mender.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9),("silentTurn",9,9)),now:DateTimeOffset.UtcNow.AddDays(-1));
            File.WriteAllText(record,before);
            var stale=mender.Load()[Fable];
            bool lost=mender.Owner(Fable,stale)==GuideOwner.Person && stale.Sections.Count==1;
            File.SetLastWriteTimeUtc(torn.PathOf(Fable),DateTime.UtcNow.AddHours(-3));
            var kept=File.GetLastWriteTimeUtc(torn.PathOf(Fable));
            check(lost && mender.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9),("silentTurn",9,9))) is {Outcome:FillOutcome.Unchanged,Sections:2} &&
                File.GetLastWriteTimeUtc(torn.PathOf(Fable))==kept && mender.Owner(Fable,mender.Load()[Fable])==GuideOwner.RelayDeck &&
                mender.Apply(Fable,OfficialGuide.Parse(Fable,ListPage("Carry on. MARK-MENDED")),Seen(Fable)).Outcome==FillOutcome.Written && torn.Read(Fable)!.Contains("MARK-MENDED"),
                "a file that already holds what would be written is taken as RelayDeck's own again, without rewriting it");
            check(!Directory.EnumerateFiles(torn.Folder,"*.tmp").Any() && !Directory.EnumerateFiles(gone.Folder,"*.tmp").Any(),"no temporary file is left beside the guides");

            var run=new ModelGuides(Path.Combine(root,"run"));
            var runner=new GuideSources(run);
            seen.Clear();
            serve=request=>request.RequestUri!.AbsolutePath.EndsWith(Fable+".md") ? Markdown(ListPage())
                : request.RequestUri.AbsolutePath.EndsWith(Opus+".md") ? Markdown(TablePage())
                : request.RequestUri.AbsolutePath.EndsWith(Sonnet+".md") ? new(HttpStatusCode.BadGateway) : new(HttpStatusCode.NotFound);
            var digest=new GuideDigest(DateTimeOffset.UtcNow.AddDays(-7),DateTimeOffset.UtcNow,3,100,[
                Seen(Fable,40,("earlyStop",4,2)),Seen(Opus,30,("silentTurn",3,3),("approvalOnly",1,1)),Seen(Sonnet,20,("earlyStop",5,5)),
                Seen(Haiku,0,("earlyStop",9,9)),Seen("claude-old-1-0",25,("earlyStop",9,9))],new Dictionary<string,IReadOnlyDictionary<string,int>>());
            var results=runner.Run(digest,CancellationToken.None).GetAwaiter().GetResult().ToDictionary(r=>r.Model,r=>r.Outcome);
            var state=runner.Load();
            check(results.Count==4 && results[Fable]==FillOutcome.Written && results[Opus]==FillOutcome.Written && results[Sonnet]==FillOutcome.Failed &&
                results["claude-old-1-0"]==FillOutcome.NoPage && !results.ContainsKey(Haiku) && seen.Count==5 &&
                seen.Count(r=>r.RequestUri!.AbsoluteUri==OfficialGuide.ListAddress)==1 &&
                run.Read(Fable)!.Contains("MARK-FINISH") && Plain(run.Read(Opus))==GuideSources.ForPeople+"\nMARK-PROGRESS Tell the user your plan." && run.Read(Sonnet)==null && run.Read(Haiku)==null &&
                state[Sonnet].Problem=="unreachable" && state["claude-old-1-0"].Problem=="missing" && state[Opus].Effort=="medium" && state[Fable].Problem=="",
                "one run fills every model that had sessions of its own; a model without a page or with a failed download is noted and the rest go on");
            // Too few turns is said of a model that ran in the period and is filled by itself: not of one the person
            // picks for, nor of one that did not run at all.
            var sparse=new GuideSources(new ModelGuides(Path.Combine(root,"sparse")));
            sparse.Run(digest,CancellationToken.None).GetAwaiter().GetResult();
            sparse.Apply(Opus,OfficialGuide.Parse(Opus,TablePage()),null,picked:[]);
            GuideDigest Period(params ModelDigest[] models)=>new(DateTimeOffset.UtcNow.AddDays(-7),DateTimeOffset.UtcNow,3,100,models,new Dictionary<string,IReadOnlyDictionary<string,int>>());
            var thin=sparse.Run(Period(Seen(Fable,5),Seen(Opus,5)),CancellationToken.None).GetAwaiter().GetResult().ToDictionary(r=>r.Model);
            var idle=sparse.Run(Period(Seen(Opus,45)),CancellationToken.None).GetAwaiter().GetResult().ToDictionary(r=>r.Model);
            check(thin[Fable] is {Few:true,Outcome:FillOutcome.Unchanged} && thin[Opus] is {Few:false} && sparse.Load()[Opus].Manual &&
                idle[Fable] is {Few:false,Outcome:FillOutcome.Unchanged} && idle[Opus] is {Few:false},
                "a run marks as too few turns only a model that ran in the period and is filled by itself");
            check(Dialog.FillSummary(results.Select(r=>new FillResult(r.Key,r.Value,0)).ToArray(),new DateTimeOffset(2026,12,25,9,5,0,DateTimeOffset.Now.Offset))==
                "12/25 09:05 확인 · 모델 4개 · 파일을 채우거나 고침 2 · 공식 페이지 없음 1 · 가져오거나 쓰지 못함 1" &&
                Dialog.GuideState(run,Fable,state[Fable]).EndsWith(" · 공식 문구 1개 (자동)") &&
                Dialog.GuideState(run,Sonnet,state[Sonnet])=="파일 없음 · 넣지 않음 · 공식 가이드를 가져오지 못함" &&
                Dialog.GuideState(run,"claude-old-1-0",state["claude-old-1-0"])=="파일 없음 · 넣지 않음 · 공식 페이지 없음" &&
                Dialog.GuideState(run,Haiku)=="파일 없음 · 넣지 않음" &&
                Dialog.DigestLines(Seen(Fable),"high").Contains("effort  medium 100%  |  공식 가이드 시작값 high") &&
                Dialog.DigestLines(Seen(Fable)).Contains("effort  medium 100%"),
                "the guide window says where each file's words came from and shows the page's starting effort beside what sessions ran at");
            // The page was read but the file could not be saved. That is told apart from a failed download.
            var locked=new ModelGuides(Path.Combine(root,"locked"));
            var writer=new GuideSources(locked);
            writer.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9)));
            File.SetAttributes(locked.PathOf(Fable),FileAttributes.ReadOnly);
            try
            {
                serve=_=>Markdown(ListPage("Carry on. MARK-LOCKED"));
                var refused=writer.Refresh(Fable,Seen(Fable),CancellationToken.None).GetAwaiter().GetResult();
                check(refused.Outcome==FillOutcome.Failed && writer.Load()[Fable].Problem=="unwritable" && locked.Read(Fable)!.Contains("MARK-FINISH") &&
                    Dialog.GuideState(locked,Fable,writer.Load()[Fable]).EndsWith(" · 공식 문구 1개 (자동) · 가이드 파일을 쓰지 못함") &&
                    !Directory.EnumerateFiles(locked.Folder,"*.tmp").Any(),"a guide file that cannot be saved is reported as that, and keeps its text");
            }
            finally { File.SetAttributes(locked.PathOf(Fable),FileAttributes.Normal); }
            check(writer.Refresh(Fable,Seen(Fable),CancellationToken.None).GetAwaiter().GetResult().Outcome==FillOutcome.Written &&
                locked.Read(Fable)!.Contains("MARK-LOCKED") && writer.Load()[Fable].Problem=="","once the file can be saved again the next run fills it");
            serve=_=>new(HttpStatusCode.BadGateway);
            var later=runner.Run(new(digest.Since,digest.Until,0,0,[],digest.Aliases),CancellationToken.None).GetAwaiter().GetResult();
            check(later.Count==4 && later.All(r=>r.Outcome==FillOutcome.Failed) && run.Read(Fable)!.Contains("MARK-FINISH") && run.Read(Opus)!.Contains("MARK-PROGRESS") &&
                runner.Load()[Fable].Sections.Count==1 && runner.Load()[Fable].Problem=="unreachable",
                "when the site cannot be reached the files stay as they were and are tried again next time");
            File.WriteAllText(Path.Combine(run.Folder,"sources.json"),"{ broken");
            check(runner.Load().Count==0 && runner.Owner(Fable,null)==GuideOwner.Person,"with its record lost RelayDeck treats every file as a person's");
        }
        finally { OfficialGuide.Transport=original; }
    }

    // The watch over what was filled: one section at a time, a look at what it did a week later, and a record of each change.
    static void Watch(Action<bool,string> check,string root)
    {
        var list=OfficialGuide.Parse(Fable,ListPage());
        var day0=new DateTimeOffset(2026,11,1,9,0,0,TimeSpan.Zero);
        DateTimeOffset Day(double days)=>day0.AddDays(days);
        const string Finish="Finish the task",Informed="Keep people informed";
        (ModelGuides Guides,GuideSources Sources) Fresh(string name)
        {
            var guides=new ModelGuides(Path.Combine(root,"watch-"+name));
            return (guides,new GuideSources(guides));
        }

        // One at a time, the most seen first.
        var (one,single)=Fresh("one");
        var both=Seen(Fable,40,("earlyStop",4,2),("silentTurn",8,3));
        var first=single.Apply(Fable,list,both,now:Day(0));
        var started=single.Load()[Fable];
        check(first is {Outcome:FillOutcome.Written,Sections:1,Added:1,Dropped:0} && Plain(one.Read(Fable))==Updates &&
            started.Watch is [{Title:Informed,Signal:"silentTurn",Checks.Count:0}] && started.Watch[0].Added==Day(0) && started.LastAdded==Day(0) &&
            started.Watch[0].Rates["silentTurn"]==20 && started.Watch[0].Rates["earlyStop"]==10 && started.Watch[0].Rates["approvalOnly"]==0 &&
            started.Watch[0].Base==40 && started.History[^1] is {Kind:"added",Turns:40,Count:8,Sessions:3},
            "of two behaviors seen, only the section for the one seen most is added, with what every counted behavior measured then and out of how many turns");
        check(single.Apply(Fable,list,both,now:Day(0.5)) is {Outcome:FillOutcome.Unchanged,Sections:1,Added:0} &&
            single.Apply(Fable,list,both,now:Day(1)) is {Outcome:FillOutcome.Unchanged,Sections:1,Added:0} &&
            single.Apply(Fable,list,both,now:Day(6.5)) is {Outcome:FillOutcome.Unchanged,Sections:1,Added:0} &&
            single.Apply(Fable,list,both,now:Day(7)) is {Outcome:FillOutcome.Written,Sections:2,Added:1} && one.Read(Fable)!.StartsWith("# Finishing") &&
            single.Load()[Fable].Watch.Select(w=>w.Title).SequenceEqual([Informed,Finish]) && single.Load()[Fable].LastAdded==Day(7),
            "the next section waits for the run a week later, so that no turn counts towards two of them and what each one does can be told apart");
        var (few,sparse)=Fresh("few");
        check(sparse.Apply(Fable,list,Seen(Fable,19,("earlyStop",9,9)),now:Day(0)) is {Outcome:FillOutcome.Unchanged,Added:0} && few.Read(Fable)==null &&
            sparse.Apply(Fable,list,Seen(Fable,20,("earlyStop",9,9)),now:Day(0)) is {Outcome:FillOutcome.Written,Added:1},
            "a model with fewer than twenty turns of its own in the period is not judged on them");

        // A week later the behavior is looked at again.
        var (went,better)=Fresh("better");
        better.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        bool early=better.Apply(Fable,list,Seen(Fable,40,("earlyStop",1,1)),now:Day(6.9)).Dropped==0 && better.Load()[Fable].Watch[0].Checks.Count==0;
        bool thin=better.Apply(Fable,list,Seen(Fable,29),now:Day(7)).Dropped==0 && better.Load()[Fable].Watch[0].Checks.Count==0;
        var looked=better.Apply(Fable,list,Seen(Fable,100,("earlyStop",7,4)),now:Day(7));
        var settled=better.Load()[Fable];
        check(early && thin && looked is {Outcome:FillOutcome.Unchanged,Sections:1,Dropped:0} &&
            settled.Watch[0].Checks is [{Rate:7,Turns:100,Better:true}] && settled.Watch[0].Checks[0].At==Day(7) && went.Read(Fable)!.Contains("MARK-FINISH"),
            "seven days on, with thirty turns to go by, a behavior down to seven tenths of what it was keeps its section");
        check(better.Apply(Fable,list,Seen(Fable,100,("earlyStop",30,9)),now:Day(30)) is {Outcome:FillOutcome.Unchanged,Dropped:0} &&
            better.Load()[Fable].Watch[0].Checks.Count==1 && went.Read(Fable)!.Contains("MARK-FINISH"),
            "a section that was seen to work is settled and is not looked at again");

        // What a text does is read only from the sessions that were given the guide.
        var (unseen,blind)=Fresh("unseen");
        blind.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        var apart=Seen(Fable,100,("earlyStop",9,5));
        bool never=blind.Apply(Fable,list,apart with {Given=null},now:Day(7)).Dropped==0 && blind.Load()[Fable].Watch[0].Checks.Count==0;
        bool hardly=blind.Apply(Fable,list,apart with {Given=Live(_=>Seen(Fable,29,("earlyStop",9,5)))},now:Day(8)).Dropped==0 &&
            blind.Load()[Fable].Watch[0].Checks.Count==0;
        // Handed over before the text was in the file: those sessions were reading something else.
        bool earlier=blind.Apply(Fable,list,apart with {Given=Live(from=>from<Day(0) ? Seen(Fable,50,("earlyStop",9,5)) : null)},now:Day(8.5)).Dropped==0 &&
            blind.Load()[Fable].Watch[0] is {Checks.Count:0} unjudged && unjudged.Since==Day(0);
        var judged=blind.Apply(Fable,list,apart with {Given=Live(from=>from<=Day(0) ? Seen(Fable,50,("earlyStop",2,2)) : null)},now:Day(9));
        check(never && hardly && earlier && judged.Dropped==0 && blind.Load()[Fable].Watch[0].Checks is [{Rate:4,Turns:50,Better:true}] && unseen.Read(Fable)!.Contains("MARK-FINISH"),
            "a section is not judged while no turn, or too few, were handed the guide since its text was put in the file, and then only on those turns");

        // A section is added on what is seen among the turns a guide could reach, and measured against that.
        var (reach,reached)=Fresh("reach");
        var chats=Seen(Fable,100,("silentTurn",10,5));   // every turn: half of them in sessions that never used a tool
        var tools=Seen(Fable,50,("silentTurn",10,5));    // the turns a guide could reach
        bool unreachable=reached.Apply(Fable,list,chats with {Reachable=null},now:Day(0)) is {Added:0} &&
            reached.Apply(Fable,list,chats with {Reachable=Seen(Fable,19,("silentTurn",10,5))},now:Day(0)) is {Added:0} && reach.Read(Fable)==null;
        var begun=reached.Apply(Fable,list,chats with {Reachable=tools},now:Day(0));
        var basis=reached.Load()[Fable];
        var held=reached.Apply(Fable,list,chats with {Reachable=tools,Given=Live(_=>Seen(Fable,100,("silentTurn",13,5)))},now:Day(7));
        check(unreachable && begun is {Added:1} && basis.Watch[0].Rates["silentTurn"]==20 && basis.History[0] is {Kind:"added",Count:10,Sessions:5,Rate:20} &&
            held.Dropped==0 && reached.Load()[Fable].Watch[0].Checks is [{Rate:13,Better:true}],
            "a behavior seen only where no tool is used adds nothing, and a section is measured against the turns a guide could reach: 20 in 100 here, not the 10 of every turn");

        var (flat,same)=Fresh("same");
        same.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        var once=same.Apply(Fable,list,Seen(Fable,100,("earlyStop",8,5)),now:Day(7));
        bool waits=once is {Outcome:FillOutcome.Unchanged,Dropped:0} && same.Load()[Fable].Watch[0].Checks is [{Better:false,Rate:8}] &&
            same.Apply(Fable,list,Seen(Fable,100,("earlyStop",8,5)),now:Day(13)).Dropped==0 && same.Load()[Fable].Watch[0].Checks.Count==1;
        var twice=same.Apply(Fable,list,Seen(Fable,100,("earlyStop",9,5)),now:Day(14));
        var after=same.Load()[Fable];
        check(waits && twice is {Outcome:FillOutcome.Written,Sections:0,Dropped:1,Added:0} && flat.Read(Fable)==null && after.Sections.Count==0 &&
            after.Watch.Count==0 && after.Dropped is [{Title:Finish}] && after.Dropped[0].At==Day(14) && !after.Manual,
            "a behavior that did not go down by three tenths is looked at once more a week later, and then the section is taken out");
        check(same.Apply(Fable,list,Seen(Fable,100,("earlyStop",30,9)),now:Day(20)) is {Outcome:FillOutcome.Unchanged,Added:0} && flat.Read(Fable)==null &&
            !GuideSources.Choose(list,after).Contains(Finish) &&
            Dialog.GuideState(flat,Fable,after)=="비어 있음 · 넣지 않음 · 넣을 공식 문구 없음 · 효과 확인에서 뺀 문구 1개" &&
            Dialog.WatchLine(after,list.Sections[0])=="효과가 확인되지 않아 "+Day(14).LocalDateTime.ToString("M'/'d")+"에 뺐습니다. 자동으로는 다시 넣지 않으며, 직접 고르면 넣습니다." &&
            Dialog.WatchLine(after,list.Sections[1])=="",
            "a section taken out for doing nothing is not added again by itself, and the windows say so");
        var revised=OfficialGuide.Parse(Fable,ListPage("Carry on to the end. MARK-REVISED"));
        check(same.Apply(Fable,revised,Seen(Fable,100,("earlyStop",30,9)),now:Day(21)) is {Outcome:FillOutcome.Written,Added:1} && flat.Read(Fable)!.Contains("MARK-REVISED") &&
            same.Load()[Fable] is {Dropped.Count:0,Watch.Count:1},"when the page offers a new text for that behavior, it is tried again");

        // A section that was seen to work is not on trial again when the page rewords it.
        var reworded=better.Apply(Fable,revised,Seen(Fable,100,("earlyStop",30,9)),now:Day(40));
        var stillSettled=better.Load()[Fable];
        check(reworded is {Outcome:FillOutcome.Written,Sections:1,Dropped:0} && went.Read(Fable)!.Contains("MARK-REVISED") &&
            stillSettled.Watch is [{Checks.Count:1}] && stillSettled.Watch[0].Text==GuideSources.TextOf(revised.Sections[0]) &&
            stillSettled.History.All(c=>c.Kind!="renewed") && better.Apply(Fable,revised,Seen(Fable,100,("earlyStop",30,9)),now:Day(60)).Dropped==0 &&
            better.Load()[Fable].Watch[0].Checks.Count==1,"a settled section follows the page's wording without being judged again");

        // A heading the page renamed keeps its section, picked or on trial.
        var relabeled=new OfficialGuide(Fable,list.Title,list.Effort,[new GuideSection("See it through",list.Sections[0].Situation,list.Sections[0].Texts),list.Sections[1]]);
        var (moved,mover)=Fresh("moved");
        mover.Apply(Fable,list,null,picked:[Finish,Informed],now:Day(0));
        var shown2=mover.Load()[Fable];
        GuideSources.Carry(relabeled,shown2);
        bool listed=GuideSources.Choose(relabeled,shown2).SequenceEqual(["See it through",Informed]) && mover.Load()[Fable].Sections.Contains(Finish);
        var (pickMoved,repicker)=Fresh("moved-picked");
        repicker.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        bool pickedOn=repicker.Apply(Fable,relabeled,null,picked:["See it through"],now:Day(1)) is {Outcome:FillOutcome.Unchanged,Sections:1} &&
            repicker.Load()[Fable] is {Manual:true,Watch:[{Title:"See it through"}]} carriedOn && carriedOn.Watch[0].Added==Day(0) && pickMoved.Read(Fable)!.Contains("MARK-FINISH");
        // Two sections under one heading are no reason to stop.
        var twins=new OfficialGuide(Fable,list.Title,list.Effort,[list.Sections[0],list.Sections[0],list.Sections[1]]);
        var (doubled,doubler)=Fresh("doubled");
        bool twin=doubler.Apply(Fable,twins,Seen(Fable,40,("earlyStop",4,2)),now:Day(0)) is {Outcome:FillOutcome.Written,Added:1} && doubled.Read(Fable)!.Contains("MARK-FINISH");
        var carried2=mover.Apply(Fable,relabeled,Seen(Fable,40),now:Day(1));
        var (trialMoved,trier)=Fresh("moved-trial");
        trier.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        var renamedRun=trier.Apply(Fable,relabeled,Seen(Fable,40,("earlyStop",4,2)),now:Day(3));
        var onTrial=trier.Load()[Fable];
        trier.Apply(Fable,relabeled,Seen(Fable,100,("earlyStop",9,5)),now:Day(7));
        check(listed && pickedOn && twin && carried2 is {Outcome:FillOutcome.Unchanged,Sections:2} && mover.Load()[Fable] is {Manual:true} kept2 && kept2.Sections.SequenceEqual(["See it through",Informed]) &&
            kept2.History.All(c=>c.Kind!="withdrawn") && moved.Read(Fable)!.Contains("MARK-FINISH") &&
            renamedRun is {Outcome:FillOutcome.Unchanged,Sections:1,Added:0} && onTrial.Sections.SequenceEqual(["See it through"]) &&
            onTrial.Watch is [{Title:"See it through",Checks.Count:0}] && onTrial.Watch[0].Added==Day(0) && onTrial.Watch[0].Next==Day(7) &&
            trier.Load()[Fable].Watch is [{Title:"See it through",Checks:[{Better:false}]}] && trialMoved.Read(Fable)!.Contains("MARK-FINISH"),
            "when the page gives a text another heading, a picked section stays, in the picker too, and a section on trial goes on with its dates");

        // Doing nothing while another counted behavior rises ends the trial at the first look.
        var (rose,worse)=Fresh("worse");
        worse.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        var ended=worse.Apply(Fable,list,Seen(Fable,100,("earlyStop",9,5),("silentTurn",3,2)),now:Day(7));
        var noted=worse.Load()[Fable];
        check(ended is {Outcome:FillOutcome.Written,Dropped:1,Sections:1,Added:1} && noted.Dropped is [{Title:Finish}] && noted.Sections.SequenceEqual([Informed]) &&
            !rose.Read(Fable)!.Contains("MARK-FINISH") && noted.History.Select(c=>c.Kind).SequenceEqual(["added","removed","added"]) &&
            noted.History[1] is {Section:Finish,Signal:"earlyStop",Before:10,Rate:9,Note:"silentTurn"},
            "a section that did nothing while another counted behavior rose is taken out at the first look, and the other behavior's section is added");
        var (calm,quiet)=Fresh("quiet");
        quiet.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2),("silentTurn",3,2)),now:Day(0));
        check(quiet.Load()[Fable].Watch[0].Title==Finish && quiet.Apply(Fable,list,Seen(Fable,100,("earlyStop",9,5),("silentTurn",8,2)),now:Day(7)).Dropped==0 &&
            calm.Read(Fable)!.Contains("MARK-FINISH"),"another behavior that was already there and rose by less than three tenths does not count against the section");

        // A person's own choice is never judged, and the page can take a section away.
        var (hand,manual)=Fresh("manual");
        manual.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),picked:[Finish,Informed],now:Day(0));
        check(manual.Apply(Fable,list,Seen(Fable,100,("earlyStop",30,9),("silentTurn",30,9)),now:Day(30)) is {Outcome:FillOutcome.Unchanged,Sections:2,Dropped:0} &&
            manual.Load()[Fable] is {Manual:true,Watch.Count:0,Dropped.Count:0},"sections a person picked are not looked at and not taken out");
        var (ownHand,owner)=Fresh("owned");
        owner.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        owner.Apply(Fable,list,null,picked:[Finish],now:Day(1));
        bool taken=owner.Load()[Fable] is {Manual:true,Watch:[{Title:Finish}]};
        check(taken && owner.Apply(Fable,list,Seen(Fable,100,("earlyStop",30,9),("silentTurn",30,9)),now:Day(30)) is {Outcome:FillOutcome.Unchanged,Sections:1,Dropped:0,Added:0} &&
            owner.Load()[Fable] is {Manual:true,Dropped.Count:0,Watch:[{Checks.Count:0}]} && ownHand.Read(Fable)!.Contains("MARK-FINISH") &&
            Dialog.WatchLine(owner.Load()[Fable],list.Sections[0]).EndsWith(" · 직접 고른 상태라 효과를 확인하지 않습니다."),
            "a section that was added by itself and then picked by a person is theirs: it is not looked at, however the numbers go");
        var (mixed,chooser)=Fresh("mixed");
        chooser.Apply(Fable,list,Seen(Fable,40,("silentTurn",4,2)),now:Day(0));
        chooser.Apply(Fable,list,null,picked:[Finish,Informed],now:Day(1));
        bool kept=chooser.Load()[Fable] is {Manual:true,Sections.Count:2,Watch:[{Title:Informed}]};
        var back=chooser.Apply(Fable,list,Seen(Fable,40),automatic:true,now:Day(2));
        check(kept && back is {Outcome:FillOutcome.Written,Sections:1} && Plain(mixed.Read(Fable))==Updates &&
            chooser.Load()[Fable] is {Manual:false,Watch:[{Title:Informed}]} && chooser.Load()[Fable].Watch[0].Added==Day(0),
            "going back to automatic keeps the section that was added that way and lets go of the one a person picked");
        var shorter=new OfficialGuide(Fable,list.Title,list.Effort,[list.Sections[0]]);
        chooser.Apply(Fable,list,null,picked:[Finish,Informed],now:Day(3));
        check(chooser.Apply(Fable,shorter,Seen(Fable,40),now:Day(4)) is {Outcome:FillOutcome.Written,Sections:1} && mixed.Read(Fable)!.Contains("MARK-FINISH") &&
            !mixed.Read(Fable)!.Contains("MARK-UPDATES") && chooser.Load()[Fable].History[^1] is {Kind:"withdrawn",Section:Informed} &&
            chooser.Load()[Fable].Watch.Count==0,"a section the page no longer offers leaves the file, and the record says why");
        var (dropped,again)=Fresh("again");
        again.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        again.Apply(Fable,list,Seen(Fable,100,("earlyStop",9,5)),now:Day(7));
        again.Apply(Fable,list,Seen(Fable,100,("earlyStop",9,5)),now:Day(14));
        check(again.Load()[Fable].Dropped.Count==1 && again.Apply(Fable,list,null,picked:[Finish],now:Day(15)) is {Outcome:FillOutcome.Written,Sections:1} &&
            again.Load()[Fable] is {Manual:true,Dropped.Count:0} && dropped.Read(Fable)!.Contains("MARK-FINISH"),
            "a person can put back a section that was taken out, and it is then theirs");

        // The record of changes, as the window shows it.
        var log=worse.Load();
        var lines=Dialog.ChangeLines(log);
        string At(double days)=>Day(days).LocalDateTime.ToString("M'/'d HH:mm")+" · "+Fable+" · ";
        check(lines.Count==3 && lines.Count(l=>l==At(7)+"넣음 · Keep people informed · 말 없는 긴 작업 3회(세션 2개), 메인 턴 100개당 3")==1 &&
            lines.Contains(At(7)+"뺌 · Finish the task · 일찍 멈춤 메인 턴 100개당 10 → 9 · 줄지 않았고 말 없는 긴 작업이(가) 늘어남") &&
            lines[^1]==At(0)+"넣음 · Finish the task · 일찍 멈춤 4회(세션 2개), 메인 턴 100개당 10",
            "the record lists what was put in and taken out with its numbers, newest first");
        var told=Dialog.ChangeLines(same.Load());
        check(told.Contains(At(7)+"효과 확인 · Finish the task · 일찍 멈춤 메인 턴 100개당 10 → 8 · 줄지 않아 한 번 더 확인") &&
            told.Contains(At(14)+"뺌 · Finish the task · 일찍 멈춤 메인 턴 100개당 10 → 9 · 두 번 확인해도 줄지 않음") &&
            Dialog.ChangeLines(better.Load()).Contains(At(7)+"효과 확인 · Finish the task · 일찍 멈춤 메인 턴 100개당 10 → 7 · 줄어서 유지") &&
            Dialog.ChangeLines(chooser.Load()).Contains(At(1)+"직접 고름 · 문구 2개") && Dialog.ChangeLines(chooser.Load()).Contains(At(2)+"자동 선택으로 되돌림 · 문구 1개") &&
            Dialog.ChangeLines(chooser.Load()).Contains(At(4)+"뺌 · Keep people informed · 공식 페이지에서 없어진 문구") &&
            Dialog.ChangeLines(same.Load()).Contains(At(21)+"넣음 · Finish the task · 일찍 멈춤 30회(세션 9개), 메인 턴 100개당 30"),
            "each kind of change reads as one line: a look that kept or doubted a section, a removal, a person's choice");
        string watching=Dialog.WatchLine(started,list.Sections[1]);
        string doubted=Dialog.WatchLine(Fresh("doubt") is var (_,doubter) && doubter.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0)).Added==1 &&
            doubter.Apply(Fable,list,Seen(Fable,100,("earlyStop",8,5)),now:Day(7)).Dropped==0 ? doubter.Load()[Fable] : new(),list.Sections[0]);
        check(watching=="자동으로 넣음 "+Day(0).LocalDateTime.ToString("M'/'d")+" · 그때 말 없는 긴 작업 메인 턴 100개당 20 · "+Day(7).LocalDateTime.ToString("M'/'d")+
                " 이후, 가이드를 받은 뒤의 메인 턴이 30개 이상 쌓이면 효과를 확인합니다." &&
            doubted.EndsWith(" · "+Day(7).LocalDateTime.ToString("M'/'d")+" 확인 8 · 줄지 않아 "+Day(14).LocalDateTime.ToString("M'/'d")+" 이후 한 번 더 확인합니다.") &&
            Dialog.WatchLine(settled,list.Sections[0]).EndsWith(" 확인 7 · 줄어서 유지합니다.") &&
            Dialog.WatchLine(same.Load()[Fable],revised.Sections[0]).Contains("자동으로 넣음") && Dialog.WatchLine(started,list.Sections[0])=="",
            "the picker says how each section that was added by itself has done");
        var (cleared,eraser)=Fresh("cleared");
        eraser.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        eraser.Apply(Fable,revised,Seen(Fable,40),now:Day(1));
        File.Delete(cleared.PathOf(Fable));
        eraser.Apply(Fable,revised,Seen(Fable,40,("earlyStop",4,2)),now:Day(2));
        check(Dialog.ChangeLines(eraser.Load()).SequenceEqual([At(2)+"파일을 지워 다시 채우지 않음",At(1)+"고침 · 파일에 넣는 문구가 바뀜",
            At(1)+"효과 확인을 다시 시작 · Finish the task · 공식 문구가 바뀜",
            At(0)+"넣음 · Finish the task · 일찍 멈춤 4회(세션 2개), 메인 턴 100개당 10"]) && eraser.Load()[Fable].Watch.Count==0,
            "a text the page changed and a file a person deleted are in the record too");
        var (longer,scribe)=Fresh("long");
        for(int n=0;n<70;n++)scribe.Apply(Fable,list,null,picked:n%2==0 ? [Finish] : [Informed],now:Day(n));
        check(scribe.Load()[Fable].History.Count==60 && scribe.Load()[Fable].History[0].At==Day(10) && longer.Read(Fable)!.Contains("MARK-UPDATES"),
            "the record keeps the last sixty changes of a model");
        check(Dialog.FillSummary([first,twice,ended],new DateTimeOffset(2026,12,25,9,5,0,DateTimeOffset.Now.Offset))==
            "12/25 09:05 확인 · 모델 3개 · 파일을 채우거나 고침 3 · 넣은 문구 2 · 효과 확인에서 뺀 문구 2","a run's summary counts the sections put in and taken out");
        // The daily run is not watched, so it says what it changed.
        var unwatched=new Dictionary<string,GuideOrigin> {[Opus]=new() {History=[new() {At=Day(3),Kind="checked",Section="Reduce check-ins",Signal="approvalOnly",Before=10,Rate=12},
            new() {At=Day(10),Kind="removed",Section="Reduce check-ins",Signal="approvalOnly",Before=10,Rate=12}]}};
        check(Dialog.FillNews(eraser.Load(),Day(0),2)==Fable+" · 넣음 · Finish the task · 일찍 멈춤 4회(세션 2개), 메인 턴 100개당 10\n새 제안 2개 · 설정 → 모델 가이드 열기 → 제안" &&
            Dialog.FillNews(eraser.Load(),Day(1),0)==null && Dialog.FillNews(eraser.Load(),Day(1),1)=="새 제안 1개 · 설정 → 모델 가이드 열기 → 제안" &&
            Dialog.FillNews(unwatched,Day(3),0)==Opus+" · 뺌 · Reduce check-ins · 승인만 요청 메인 턴 100개당 10 → 12 · 두 번 확인해도 줄지 않음" && Dialog.FillNews(unwatched,Day(11),0)==null,
            "what a run added or took out by itself is said with the numbers of that day, and a run that changed nothing says nothing");

        // While the file holds a person's own words, and on the click that goes back to the automatic choice, nothing is judged.
        var bad=Seen(Fable,100,("earlyStop",30,9));
        var (edited,editor)=Fresh("edited");
        editor.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        Write(edited,Fable,"My own words. MARK-MINE");
        var stayed=editor.Apply(Fable,list,bad,now:Day(2));
        var waiting=editor.Load()[Fable].Watch[0];
        bool mine=edited.Read(Fable)=="My own words. MARK-MINE";
        var replaced=editor.Apply(Fable,list,bad,automatic:true,replace:true,now:Day(30));
        var restarted=editor.Load()[Fable];
        var looking=editor.Apply(Fable,list,bad,now:Day(37));
        var (clicked,clicker)=Fresh("clicked");
        clicker.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        var click=clicker.Apply(Fable,list,bad,automatic:true,now:Day(10));
        check(stayed is {Outcome:FillOutcome.Kept,Dropped:0} && waiting.Checks.Count==0 && waiting.Next==Day(9) && waiting.Since==Day(2) && mine &&
            replaced is {Outcome:FillOutcome.Written,Sections:1,Dropped:0} && edited.Read(Fable)!.Contains("MARK-FINISH") && restarted.Dropped.Count==0 &&
            restarted.Watch is [{Checks.Count:0}] && restarted.Watch[0].Next==Day(37) && restarted.Watch[0].Since==Day(30) && restarted.Watch[0].Added==Day(0) &&
            looking.Dropped==0 && editor.Load()[Fable].Watch[0].Checks is [{Better:false}] &&
            click is {Outcome:FillOutcome.Unchanged,Sections:1,Dropped:0} && clicker.Load()[Fable].Watch is [{Checks.Count:0}] && clicker.Load()[Fable].Watch[0].Next==Day(17) &&
            clicker.Load()[Fable].Watch[0].Since==Day(0) && clicked.Read(Fable)!.Contains("MARK-FINISH") &&
            Dialog.WatchLine(restarted,list.Sections[0],theirs:true).EndsWith(" · 직접 고친 파일이라 효과 확인을 멈췄습니다. 공식 문구로 되돌리면 그때부터 다시 셉니다."),
            "a section waits while the file is a person's own, and is not judged on the click that replaces it or goes back to automatic: its week starts then");

        // A text the page changed while a person had picked the section starts clean when they go back to automatic.
        var (repicked,picker2)=Fresh("picked-renewed");
        picker2.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        picker2.Apply(Fable,list,bad,now:Day(7));
        picker2.Apply(Fable,list,null,picked:[Finish],now:Day(8));
        bool failedOnce=picker2.Load()[Fable] is {Manual:true,Watch:[{Checks:[{Better:false}]}]};
        picker2.Apply(Fable,revised,bad,now:Day(9));
        var returned=picker2.Apply(Fable,revised,bad,automatic:true,now:Day(10));
        var clean=picker2.Load()[Fable];
        check(failedOnce && returned is {Outcome:FillOutcome.Unchanged,Sections:1,Dropped:0} && clean is {Manual:false,Watch:[{Checks.Count:0}]} &&
            clean.Watch[0].Since==Day(9) && clean.Watch[0].Next==Day(17) && clean.History.All(c=>c.Kind!="renewed") && repicked.Read(Fable)!.Contains("MARK-REVISED"),
            "an earlier text's failed look does not count against a text the page changed while the section was a person's pick");

        // A text the page changed during its trial is another text: the trial starts over, and what is taken out is the text that was tried.
        var (anew,renewer)=Fresh("renewed");
        renewer.Apply(Fable,list,Seen(Fable,40,("earlyStop",4,2)),now:Day(0));
        renewer.Apply(Fable,list,bad,now:Day(7));
        var turned=renewer.Apply(Fable,revised,bad,now:Day(14));
        var trial=renewer.Load()[Fable];
        bool again2=turned is {Outcome:FillOutcome.Written,Dropped:0,Sections:1} && anew.Read(Fable)!.Contains("MARK-REVISED") && trial.Dropped.Count==0 &&
            trial.Watch is [{Checks.Count:0}] && trial.Watch[0].Next==Day(21) && trial.Watch[0].Since==Day(14) && trial.Watch[0].Added==Day(0) && trial.Watch[0].Rates["earlyStop"]==10 &&
            Dialog.ChangeLines(renewer.Load()).Contains(At(14)+"효과 확인을 다시 시작 · Finish the task · 공식 문구가 바뀜");
        renewer.Apply(Fable,revised,bad,now:Day(21));
        var ended2=renewer.Apply(Fable,revised,bad,now:Day(28));
        var out2=renewer.Load()[Fable];
        var renamed=new OfficialGuide(Fable,revised.Title,revised.Effort,[new GuideSection("See it through",revised.Sections[0].Situation,revised.Sections[0].Texts),revised.Sections[1]]);
        check(again2 && ended2 is {Dropped:1,Sections:0} && GuideSources.Gone(out2,revised.Sections[0]) && !GuideSources.Gone(out2,list.Sections[0]) &&
            GuideSources.Gone(out2,renamed.Sections[0]) && renewer.Apply(Fable,renamed,bad,now:Day(30)) is {Added:0,Sections:0} &&
            Dialog.WatchLine(out2,renamed.Sections[0]).StartsWith("효과가 확인되지 않아 "),
            "a text changed during its trial starts over against the first numbers, and a text that was taken out stays out under another heading");

        // A text that does not fit in the file is not put on trial.
        string filler=new string('x',3000);
        var large=new OfficialGuide(Fable,list.Title,list.Effort,[new GuideSection(Finish,list.Sections[0].Situation,[filler+"1",filler+"2",filler+"3"]),list.Sections[1]]);
        var (roomy,packer)=Fresh("large");
        check(packer.Apply(Fable,large,Seen(Fable,40,("earlyStop",9,4),("silentTurn",4,2)),now:Day(0)) is {Outcome:FillOutcome.Written,Sections:1,Added:1} &&
            packer.Load()[Fable] is {Watch:[{Title:Informed}],History:[{Kind:"added",Section:Informed}]} &&
            Plain(roomy.Read(Fable))==Updates,
            "a section whose text would not fit in the file is passed over for the next one seen");

        // A clock that was ahead once does not hold anything back.
        var (ahead,future)=Fresh("ahead");
        future.Apply(Fable,list,both,now:Day(400));
        var real=future.Apply(Fable,list,both,now:Day(1));
        bool caught=real is {Added:1,Sections:2} && future.Load()[Fable].Watch.All(w=>w.Next==Day(8) && w.Since==Day(1) && w.Checks.Count==0);
        future.Apply(Fable,list,both,now:Day(8));
        check(caught && future.Load()[Fable].Watch.All(w=>w.Checks.Count==1) && ahead.Read(Fable)!.Contains("MARK-FINISH"),
            "a run made while the clock was a year ahead does not put off the next section or the next look");

        // A record that can't be read is left as it is, with everything it describes.
        var (lost,broken)=Fresh("broken");
        var seenMore=Seen(Fable,40,("earlyStop",4,2),("silentTurn",9,4));
        broken.Apply(Fable,list,seenMore,now:Day(0));
        string ledger=Path.Combine(lost.Folder,"sources.json"),good=File.ReadAllText(ledger),body=File.ReadAllText(lost.PathOf(Fable));
        File.WriteAllText(ledger,good[..^3]);
        var refused=broken.Apply(Fable,list,seenMore,now:Day(2));
        var unpicked=broken.Apply(Fable,list,null,picked:[Informed],now:Day(2));
        bool fetched=false;
        var before=OfficialGuide.Transport;
        FillResult skipped;
        try
        {
            OfficialGuide.Transport=()=>new Fake(request=>{fetched=true;return new(HttpStatusCode.NotFound) {RequestMessage=request};});
            skipped=broken.Run(new(Day(-5),Day(2),1,1,[seenMore],new Dictionary<string,IReadOnlyDictionary<string,int>>()),CancellationToken.None,Day(2)).GetAwaiter().GetResult().Single();
        }
        finally { OfficialGuide.Transport=before; }
        bool untouched=File.ReadAllText(ledger)==good[..^3] && File.ReadAllText(lost.PathOf(Fable))==body && broken.Read()==null && broken.Load().Count==0 && !fetched;
        File.WriteAllText(ledger,"");
        bool blank=broken.Read() is {Count:0};
        File.WriteAllText(ledger,good);
        check(refused is {Outcome:FillOutcome.NoRecord,Sections:0} && unpicked.Outcome==FillOutcome.NoRecord && skipped.Outcome==FillOutcome.NoRecord && untouched && blank &&
            broken.Apply(Fable,list,seenMore,now:Day(7)) is {Outcome:FillOutcome.Written,Added:1,Sections:2} &&
            Dialog.FillSummary([refused],new DateTimeOffset(2026,12,25,9,5,0,DateTimeOffset.Now.Offset))=="12/25 09:05 확인 · 모델 1개 · 채우기 기록을 읽지 못해 건너뜀 1",
            "a record that can't be read stops the fill without a request to the site, and neither it nor a guide file is written over; an empty one is no record");

        // The record names a text before the file is written, so a failure between the two mends itself.
        var (stuck,writer)=Fresh("pending");
        writer.Apply(Fable,list,seenMore,now:Day(0));
        var guard=new FileInfo(stuck.PathOf(Fable)) {IsReadOnly=true};
        bool failed=false;
        try { writer.Apply(Fable,list,seenMore,now:Day(7)); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { failed=true; }
        // Nothing but the name of the text that was not written has changed: no section on trial that no session read.
        var half=writer.Load()[Fable];
        bool known=half is {Sections.Count:1,Watch.Count:1,History.Count:1} && half.Pending!="" && half.Pending!=half.Written && half.LastAdded==Day(0) &&
            writer.Owner(Fable,half)==GuideOwner.RelayDeck && !stuck.Read(Fable)!.Contains("MARK-FINISH");
        guard.IsReadOnly=false;
        bool mended=writer.Apply(Fable,list,seenMore,now:Day(7.1)) is {Outcome:FillOutcome.Written,Sections:2,Added:1} && stuck.Read(Fable)!.Contains("MARK-FINISH") &&
            writer.Load()[Fable] is {Pending:"",Watch.Count:2} && writer.Load()[Fable].Watch[1].Added==Day(7.1);
        var late=writer.Load();
        string put=late[Fable].Written;
        late[Fable].Pending=put;
        late[Fable].Written="0000";
        File.WriteAllText(Path.Combine(stuck.Folder,"sources.json"),JsonSerializer.Serialize(late));
        // The write after that fails too: the file is still known by what it holds.
        guard.IsReadOnly=true;
        bool twiceFailed=false;
        try { writer.Apply(Fable,revised,Seen(Fable,40),now:Day(7.5)); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { twiceFailed=true; }
        guard.IsReadOnly=false;
        bool stillOurs=twiceFailed && writer.Load()[Fable].Written==put && writer.Load()[Fable].Pending!="" && writer.Owner(Fable,writer.Load()[Fable])==GuideOwner.RelayDeck;
        check(failed && known && mended && stillOurs && writer.Owner(Fable,writer.Load()[Fable])==GuideOwner.RelayDeck &&
            writer.Apply(Fable,list,Seen(Fable,40),now:Day(8)) is {Outcome:FillOutcome.Unchanged,Sections:2} && writer.Load()[Fable] is {Pending:""} && writer.Load()[Fable].Written==put,
            "a file that could not be written leaves the record as it was for the next run to start over, and one written without its record following is still RelayDeck's own");

        // A record written before these were kept, or damaged by hand, still loads.
        var (old,reader)=Fresh("old");
        Directory.CreateDirectory(old.Folder);
        Write(old,Fable,"# Finishing\nKeep going until the work is done. MARK-FINISH");
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("# Finishing\nKeep going until the work is done. MARK-FINISH")));
        File.WriteAllText(Path.Combine(old.Folder,"sources.json"),
            "{\""+Fable+"\":{\"Checked\":\"2026-12-25T00:00:00+00:00\",\"Written\":\""+hash+"\",\"Sections\":[\"Finish the task\"],\"Manual\":false,\"Effort\":\"high\",\"Problem\":\"\"},"+
            "\""+Opus+"\":{\"Sections\":null,\"Watch\":[null,{\"Title\":\"x\",\"Signal\":\"earlyStop\",\"Rates\":null}],\"Dropped\":null,\"History\":[null],\"Written\":null,\"Problem\":null}}");
        var read=reader.Load();
        bool loaded=read[Fable] is {Watch.Count:0,Dropped.Count:0,History.Count:0,Sections.Count:1} && reader.Owner(Fable,read[Fable])==GuideOwner.RelayDeck &&
            read[Opus] is {Sections.Count:0,Watch.Count:0,Dropped.Count:0,History.Count:0,Written:"",Problem:""} &&
            Dialog.WatchLine(read[Fable],list.Sections[0]).StartsWith("넣을 때의 수치가 없어 효과를 확인하지 않습니다.") && Dialog.WatchLine(read[Fable],list.Sections[1])=="" &&
            reader.Apply(Fable,list,Seen(Fable,100,("earlyStop",30,9)),now:Day(40)) is {Outcome:FillOutcome.Unchanged,Sections:1,Dropped:0} &&
            reader.Apply(Fable,list,Seen(Fable,100,("silentTurn",30,9)),now:Day(41)) is {Outcome:FillOutcome.Written,Sections:2,Added:1};
        // Going back to the automatic choice lets go of the text that has no numbers, like a person's pick. A text is on
        // trial here, so it is the run a week after that one which puts it back, with the numbers of that day.
        var afresh=reader.Apply(Fable,list,Seen(Fable,100,("earlyStop",30,9)),automatic:true,now:Day(42));
        bool let=afresh is {Outcome:FillOutcome.Written,Sections:1,Added:0} && !old.Read(Fable)!.Contains("MARK-FINISH") && old.Read(Fable)!.Contains("MARK-UPDATES");
        var regained=reader.Apply(Fable,list,Seen(Fable,100,("earlyStop",30,9)),now:Day(48));
        check(loaded && let && regained is {Outcome:FillOutcome.Written,Sections:2,Added:1,Dropped:0} && reader.Load()[Fable].Watch.SingleOrDefault(w=>w.Title==Finish) is {} trialed &&
            trialed.Added==Day(48) && trialed.Rates["earlyStop"]==30 && trialed.Base==100 && Dialog.WatchLine(reader.Load()[Fable],list.Sections[0]).StartsWith("자동으로 넣음 "),
            "a record from the release before, or one with gaps, loads: a section it already had stays and is not judged, new ones are watched, and the automatic choice starts it afresh");

        // What the Agent tool's short names ran as.
        var (named,_)=Fresh("names");
        Directory.CreateDirectory(named.Folder);
        IReadOnlyDictionary<string,IReadOnlyDictionary<string,int>> Ran(params (string Alias,string Model,int Runs)[] seen)=>
            seen.GroupBy(x=>x.Alias).ToDictionary(g=>g.Key,g=>(IReadOnlyDictionary<string,int>)g.ToDictionary(x=>x.Model,x=>x.Runs));
        bool little=!named.Learn(Ran(("opus","claude-opus-5-7",2))) && named.Resolve("opus")==Opus;
        bool split=!named.Learn(Ran(("opus","claude-opus-5-7",3),("opus",Opus,2))) && named.Resolve("opus")==Opus;
        bool other=!named.Learn(Ran(("inherit","claude-opus-5-7",9),("opus","not a model",9))) && named.Resolve("inherit")==null;
        bool learned=named.Learn(Ran(("opus","claude-opus-5-7",4),("opus",Opus,2),("haiku",Haiku,5))) && named.Resolve("opus")=="claude-opus-5-7" &&
            named.Resolve("haiku")==Haiku && File.ReadAllText(Path.Combine(named.Folder,"aliases.seen.json")).Contains("\"opus\": \"claude-opus-5-7\"") &&
            !File.Exists(Path.Combine(named.Folder,"aliases.json"));
        check(little && split && other && learned && !named.Learn(Ran(("opus","claude-opus-5-7",4))) && named.Resolve("opus")=="claude-opus-5-7" &&
            !named.Learn(Ran(("sonnet",Sonnet,1))) && named.Resolve("opus")=="claude-opus-5-7",
            "a short model name is taken to mean the model most subagents ran on, once that was three runs and two in three of them");
        File.WriteAllText(Path.Combine(named.Folder,"aliases.json"),"{\"opus\":\"claude-opus-5-5\"}");
        bool theirs=named.Resolve("opus")=="claude-opus-5-5";
        File.Delete(Path.Combine(named.Folder,"aliases.json"));
        File.WriteAllText(Path.Combine(named.Folder,"aliases.seen.json"),"{\"opus\":\"claude-opus-5-7\",\"fast\":\"claude-haiku-5-5\",\"haiku\":\"../x\"}");
        check(theirs && named.Resolve("opus")=="claude-opus-5-7" && named.Resolve("fast")==null && named.Resolve("haiku")==Haiku &&
            named.Learn(Ran(("opus",Opus,6))) && named.Resolve("opus")==Opus && !File.ReadAllText(Path.Combine(named.Folder,"aliases.seen.json")).Contains("opus"),
            "a person's aliases.json comes first, the learned file takes only the known short names, and a name that runs as usual again is forgotten");
        string seenFile=Path.Combine(named.Folder,"aliases.seen.json");
        File.WriteAllText(seenFile,"{\"haiku\":\"claude-haiku-5-7\"}");
        bool held2;
        using(new FileStream(seenFile,FileMode.Open,FileAccess.Read,FileShare.None))
            held2=!named.Learn(Ran(("sonnet","claude-sonnet-5-7",9)));
        bool intact=File.ReadAllText(seenFile)=="{\"haiku\":\"claude-haiku-5-7\"}" && named.Resolve("haiku")=="claude-haiku-5-7" && named.Resolve("sonnet")==Sonnet;
        File.WriteAllText(seenFile,"{ \"opus\": ");
        check(held2 && intact && named.Resolve("opus")==Opus && named.Learn(Ran(("sonnet","claude-sonnet-5-7",9))) && named.Resolve("sonnet")=="claude-sonnet-5-7" &&
            File.ReadAllText(seenFile).Contains("\"sonnet\": \"claude-sonnet-5-7\""),
            "a learned-names file that is in use just now is not written over, and a damaged one is written anew");
        var original=OfficialGuide.Transport;
        try
        {
            OfficialGuide.Transport=()=>new Fake(request=>new(HttpStatusCode.NotFound) {RequestMessage=request});
            var (taught,teacher)=Fresh("taught");
            teacher.Run(new(Day(-7),Day(0),1,1,[],Ran(("sonnet","claude-sonnet-5-7",3))),CancellationToken.None,Day(0)).GetAwaiter().GetResult();
            check(taught.Resolve("sonnet")=="claude-sonnet-5-7","a fill run takes in the short names it saw");
        }
        finally { OfficialGuide.Transport=original; }

        // Desktop: a folder that cannot be named in the list, and a Desktop that a sign-in link opens.
        string odd=Path.Combine(root,"watch;odd","GuidePlugin"),plain=Path.Combine(root,"watch-link","GuidePlugin");
        check(!ModelGuides.PluginNameable(odd) && ModelGuides.PluginNameable(plain) && ModelGuides.PluginFolders(null,odd,true)==null &&
            ModelGuides.PluginFolders(@"C:\other",odd,true)==@"C:\other","a plugin folder with the list separator in its path is not put in the list");
        string linkRoot=Path.Combine(root,"watch-link");
        Directory.CreateDirectory(linkRoot);
        bool none=DesktopLinks.Guides(linkRoot)==(plain,false);
        var prefs=Preferences.Load(linkRoot);
        prefs.ApplyModelGuides=true;
        prefs.Save(linkRoot);
        bool unwritten=DesktopLinks.Guides(linkRoot)==(plain,false);
        ModelGuides.WritePlugin(plain,"http://127.0.0.1:45678/"+new string('a',48)+"/hook");
        var on=DesktopLinks.Guides(linkRoot);
        prefs.ApplyModelGuides=false;
        prefs.Save(linkRoot);
        var off=DesktopLinks.Guides(linkRoot);
        File.WriteAllText(Path.Combine(linkRoot,"dashboard.json"),"{ broken");
        var profile=new DesktopProfile("",Path.Combine(linkRoot,"data"),false,Guid.Empty,Guid.Empty);
        const string link="claude://claude.ai/magic-link#token";
        var opened=DesktopLinks.Options("Claude.exe",profile,link,on);
        var usual=DesktopLinks.Options("Claude.exe",profile,link);
        string inherited=Environment.GetEnvironmentVariable(ModelGuides.PluginVariable) ?? "";
        // A dashboard that itself was started with the folder in the variable hands it on unless told to take it out.
        var carried=new System.Diagnostics.ProcessStartInfo("Claude.exe");
        carried.Environment[ModelGuides.PluginVariable]=@"C:\other;"+plain;
        ModelGuides.SetPlugin(carried,off);
        check(none && unwritten && on==(plain,true) && off==(plain,false) && DesktopLinks.Guides(linkRoot)==null &&
            opened.Environment[ModelGuides.PluginVariable]==ModelGuides.PluginFolders(inherited,plain,true) &&
            opened.ArgumentList.SequenceEqual(["--user-data-dir="+profile.Data,"--",link]) &&
            (usual.Environment.TryGetValue(ModelGuides.PluginVariable,out var left) ? left ?? "" : "")==inherited &&
            carried.Environment[ModelGuides.PluginVariable]==@"C:\other",
            "a Desktop opened by a sign-in link is given the plugin folder when the feature is on and the folder is written, and has it taken out when the feature is off");
    }

    // Optional desktop check (relay-smoke guides): the guide window, a fill and the section picker, driven as a
    // person would. The official pages are the made-up ones above, so nothing is asked of the network.
    // reading: with "Claude reads before a text is added" turned on, and a stand-in that answers for Claude.
    // daily: the run nobody asked for, with no window open, and what it says afterwards.
    public static int Window(System.Windows.Application app,Preferences opts,string root,string report,bool reading=false,bool daily=false)
    {
        opts.Executable="";
        opts.ApplyModelGuides=true;
        opts.FillModelGuides=daily;
        opts.JudgeModelGuides=reading;
        var notes=new List<string>();
        // The folder the sessions worked in, with instructions of its own, and the account's own instructions.
        string work=Directory.CreateDirectory(Path.Combine(root,"work")).FullName;
        File.WriteAllText(Path.Combine(work,"CLAUDE.md"),"# 프로젝트 지시\n테스트를 먼저 돌린다.\n");
        File.WriteAllText(Path.Combine(opts.Profiles[0].Directory,"CLAUDE.md"),"# 내 지시\n항상 한국어로 답한다.\nCRITICAL: 반드시 모든 파일을 끝까지 읽어라.\n");
        var put=new List<(string System,string Question,string Schema)>();
        GuideJudge.Stand=!reading ? null : (system,question,schema,_)=>{
            lock(put)put.Add((system,question,schema));
            return Task.FromResult(schema.Contains("\"verdicts\"") ? AllReal(question)
                : schema.Contains("\"relation\"") ? Json("""{"relation":"none"}""")
                : schema.Contains("\"proposals\"") ? Json("""{"proposals":[{"file":"account1/CLAUDE.md","line":3,"reason":"이 모델은 강조한 지시에 과하게 반응한다고 가이드가 말합니다.","instead":"필요한 파일을 끝까지 읽는다."}]}""")
                : null);
        };
        int tick=0;
        string At()=>DateTimeOffset.UtcNow.AddHours(-2).AddSeconds(tick++).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        string User(string text)=>JsonSerializer.Serialize(new {type="user",timestamp=At(),origin=new {kind="human"},message=new {role="user",content=text}});
        string Says(string model,string text,string effort)=>JsonSerializer.Serialize(new {type="assistant",timestamp=At(),effort,cwd=work,
            message=new {model,stop_reason="end_turn",content=new object[]{new {type="text",text}}}});
        string Reads(string model)=>JsonSerializer.Serialize(new {type="assistant",timestamp=At(),effort="medium",cwd=work,
            message=new {model,stop_reason="tool_use",content=new object[]{new {type="tool_use",id="toolu_1",name="Read",input=new {}}}}});
        string Handed(string model)=>JsonSerializer.Serialize(new {type="attachment",timestamp=At(),attachment=new {type="hook_additional_context",
            hookEvent="PreToolUse",hookName="PreToolUse:Read",content=new[]{"<model-guide model=\""+model+"\">\nStanding adjustments.\n</model-guide>"}}});
        // Fable stopped early twice in each of two sessions of ten turns that used a tool from the start, and the
        // first of them was handed a guide there. Opus has one session with nothing to see.
        string projects=Directory.CreateDirectory(Path.Combine(opts.Profiles[0].Directory,"projects","C--work")).FullName;
        for(int i=0;i<2;i++)
            File.WriteAllLines(Path.Combine(projects,Guid.NewGuid()+".jsonl"),[User("작업해줘"),Reads(Fable),..(i==0 ? new[]{Handed(Fable)} : []),Says(Fable,"끝났습니다.","medium"),
                User("계속"),Says(Fable,"더 했습니다.","medium"),User("계속"),Says(Fable,"모두 끝났습니다.","medium"),
                ..Enumerable.Range(1,7).SelectMany(n=>new[]{User($"{n}번 파일도 같은 방식으로 고쳐줘"),Says(Fable,$"{n}번 파일을 고쳤습니다.","medium")})]);
        File.WriteAllLines(Path.Combine(projects,Guid.NewGuid()+".jsonl"),[User("정리해줘"),Says(Opus,"정리했습니다.","high")]);
        var asked=new List<string>();
        var original=OfficialGuide.Transport;
        OfficialGuide.Transport=()=>new Fake(request=>{
            string address=request.RequestUri!.AbsoluteUri;
            lock(asked)asked.Add(request.Method+" "+address);
            string? page=address==Docs+Fable+".md" ? ListPage() : address==Docs+Opus+".md" ? TablePage() : null;
            var answer=new HttpResponseMessage(page==null ? HttpStatusCode.NotFound : HttpStatusCode.OK) {RequestMessage=request};
            if(page!=null)
            {
                answer.Content=new ByteArrayContent(Encoding.UTF8.GetBytes(page));
                answer.Content.Headers.ContentType=new("text/markdown") {CharSet="utf-8"};
            }
            return answer;
        });
        var window=new MainWindow(opts,true,root){ShowInTaskbar=false,ShowActivated=false,Opacity=0,PostNotification=daily ? notes.Add : null};
        var guides=window.Guides;
        var click=new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
        async Task Wait(Func<bool> done,string what)
        {
            for(int i=0;i<200;i++){if(done())return;await Task.Delay(100);}
            throw new TimeoutException(what);
        }
        Dialog? Open(string title)=>app.Windows.OfType<Dialog>().FirstOrDefault(w=>w.Title==title && w.IsLoaded);
        string[] Texts(System.Windows.DependencyObject from)=>RelaySmoke.Find<System.Windows.Controls.TextBlock>(from).Select(t=>t.Text).ToArray();
        System.Windows.Controls.Button Named(System.Windows.DependencyObject from,string label)=>
            RelaySmoke.Find<System.Windows.Controls.Button>(from).First(b=>b.Content as string==label);
        void Capture(Dialog dialog,string name)
        {
            dialog.UpdateLayout();
            var panel=(System.Windows.FrameworkElement)System.Windows.Media.VisualTreeHelper.GetChild(dialog,0);
            var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(panel);
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var stream=File.Create(Path.Combine(root,name));
            png.Save(stream);
        }
        // The picker for one model's row: runs the steps while the picker is open and returns once it has closed.
        async Task Pick(Dialog guide,string model,Func<Dialog,Task> steps)
        {
            var row=RelaySmoke.Find<System.Windows.Controls.DockPanel>(guide).Single(p=>Texts(p).Contains(model));
            async Task Drive()
            {
                await Wait(()=>Open("공식 문구 고르기")!=null,"picker");
                var picker=Open("공식 문구 고르기")!;
                picker.Opacity=0;
                // A failed step must not leave the modal picker open, or the click that opened it never returns.
                try
                {
                    await steps(picker);
                    await Wait(()=>Open("공식 문구 고르기")==null,"picker to close");
                }
                catch(Exception) when(Open("공식 문구 고르기")!=null) { picker.DialogResult=false; throw; }
            }
            var driving=Drive();
            Named(row,"문구 고르기").RaiseEvent(click);
            await driving;
        }
        string State(Dialog guide,string model)=>Texts(RelaySmoke.Find<System.Windows.Controls.DockPanel>(guide).Single(p=>Texts(p).Contains(model)))[1];
        window.Loaded+=async (_,_)=>{
            try
            {
                if(daily)
                {
                    // RelayDeck was closed and opened again an hour after a run: that run is not repeated a minute after the
                    // start, and what it found is still shown.
                    const string earlier="12/24 20:00 확인 · 모델 2개 · 바뀐 것 없음 2",few=" · 도구를 쓴 메인 턴이 20개가 안 돼 새 문구를 찾지 않은 모델 1";
                    var kept=new GuideSources(guides);
                    var began=DateTimeOffset.Now;
                    kept.Ran(began.AddHours(-1),earlier);
                    await window.FillGuidesWhenDue(began.AddMinutes(2));
                    if(asked.Count!=0 || notes.Count!=0 || window.GuideFillStatus()!=earlier)
                        throw new Exception("a run made an hour before the start was repeated: "+window.GuideFillStatus()+" / asked "+asked.Count);
                    // A day after that run it is time. It puts in the text for what is seen and makes one proposal, and says both.
                    await window.FillGuidesWhenDue(began.AddHours(23).AddMinutes(5));
                    string said="모델 가이드\n"+Fable+" · 넣음 · Finish the task · 일찍 멈춤 4회(세션 2개), 메인 턴 100개당 20\n새 제안 1개 · 설정 → 모델 가이드 열기 → 제안";
                    if(!notes.SequenceEqual([said]) || guides.Read(Fable)?.Contains("MARK-FINISH")!=true ||
                        !window.GuideFillStatus().EndsWith("모델 2개 · 파일을 채우거나 고침 1 · 넣은 문구 1 · 바뀐 것 없음 1"+few+" · 새 제안 1") ||
                        kept.LastRun() is not {} first || first.At<began || first.Note!=window.GuideFillStatus())
                        throw new Exception("what the daily run said: "+string.Join(" / ",notes)+" / "+window.GuideFillStatus());
                    // Before a day has passed it does not run again. The next day's run changes nothing and says nothing,
                    // and the time it read up to is kept all the same.
                    await window.FillGuidesWhenDue(began.AddHours(46));
                    int early=asked.Count;
                    await window.FillGuidesWhenDue(began.AddHours(48));
                    if(notes.Count!=1 || early!=2 || asked.Count<=early || !window.GuideFillStatus().EndsWith("모델 2개 · 바뀐 것 없음 2"+few) || put.Count!=0 ||
                        kept.LastRun() is not {} second || second.At<first.At || second.Note!=window.GuideFillStatus())
                        throw new Exception("a daily run that changed nothing: "+string.Join(" / ",notes)+" / "+window.GuideFillStatus()+" / asked "+early+", "+asked.Count);
                    File.WriteAllText(report,"The daily run with no window open, and the notification of what it changed\nPASS\n");
                    app.Shutdown(0);
                    return;
                }
                async Task Drive()
                {
                    await Wait(()=>Open("모델 가이드")!=null,"guide window");
                    var guide=Open("모델 가이드")!;
                    guide.Opacity=0;
                    try { await Steps(guide); }
                    catch(Exception) when(Open("모델 가이드")!=null) { guide.DialogResult=false; throw; }
                }
                async Task Steps(Dialog guide)
                {
                    await Wait(()=>Texts(guide).Contains("effort  medium 100%"),"seven-day analysis");
                    if(!Texts(guide).Contains("가이드를 받은 세션 1 · 받은 뒤 메인 턴 10 · 그 100개당  일찍 멈춤 20 (2회)"))
                        throw new Exception("the turns that were handed a guide: "+string.Join(" / ",Texts(guide).Where(t=>t.Contains("세션"))));
                    if(!Texts(guide).Any(t=>t.StartsWith("켜짐 · ")) || State(guide,Fable)!="파일 없음 · 넣지 않음" ||
                        !Texts(guide).Contains("자동 채우기 꺼짐 · 이 버튼을 누를 때만 공식 가이드를 가져옵니다.") || asked.Count!=0)
                        throw new Exception("guide window before a fill: "+string.Join(" / ",Texts(guide).Take(14))+" / asked "+asked.Count);
                    // What is read and where it goes is said in the window, for both settings.
                    if(!Texts(guide).Any(t=>t.Contains("대화 내용은 저장하지 않습니다.") && t.Contains(reading ? "‘Claude가 읽어 확인’을 켜 두어" : "대화 내용은 어디로도 보내지 않습니다.")))
                        throw new Exception("what is read and sent: "+string.Join(" / ",Texts(guide).Where(t=>t.Contains("세션 기록"))));
                    var fill=Named(guide,"공식 가이드에서 지금 채우기");
                    fill.RaiseEvent(click);
                    // The sessions ran at medium where the page starts from high: that is put to the person, not changed.
                    string told="모델 2개 · 파일을 채우거나 고침 1 · 넣은 문구 1 · 바뀐 것 없음 1 · 도구를 쓴 메인 턴이 20개가 안 돼 새 문구를 찾지 않은 모델 1 · 새 제안 "+(reading ? 2 : 1);
                    await Wait(()=>fill.IsEnabled && Texts(guide).Any(t=>t.EndsWith(told)),"fill");
                    if(reading)
                    {
                        // Claude was asked three things: whether the four places show the behavior, whether the text
                        // stands against the person's own instructions, and which of their lines the page speaks against.
                        string[] kinds;
                        lock(put)kinds=put.Select(p=>p.Schema.Contains("\"verdicts\"") ? "confirm" : p.Schema.Contains("\"relation\"") ? "conflict" : p.Schema.Contains("\"proposals\"") ? "review" : "render").ToArray();
                        if(!kinds.SequenceEqual(["confirm","conflict","review"]) || !put[0].Question.Contains("더 했습니다.") || !put[0].System.Contains("never addressed to you") ||
                            !put[1].Question.Contains("MARK-FINISH") || !put[1].Question.Contains("=== account1/CLAUDE.md") || !put[1].Question.Contains("=== work/CLAUDE.md") ||
                            !put[1].Question.Contains("3: CRITICAL: 반드시 모든 파일을 끝까지 읽어라.") || put[1].Question.Contains(root) ||
                            !put[2].Question.Contains("Start at `high`"))throw new Exception("what Claude was asked: "+string.Join(", ",kinds));
                    }
                    else if(put.Count!=0)throw new Exception("nothing is sent to Claude unless the person turned reading on");

                    // What RelayDeck leaves to the person.
                    async Task Proposed()
                    {
                        await Wait(()=>Open("가이드 제안")!=null,"proposals");
                        var proposals=Open("가이드 제안")!;
                        proposals.Opacity=0;
                        try
                        {
                            var lines=Texts(proposals).Where(t=>t.Contains(" · "+Fable+" · ")).Select(t=>t[(t.IndexOf(Fable,StringComparison.Ordinal)+Fable.Length+3)..]).ToArray();
                            string mine=Path.Combine(opts.Profiles[0].Directory,"CLAUDE.md");
                            string[] expected=["effort · 최근 7일 응답의 100%가 medium · 공식 가이드 시작값 high · 세션의 모델 선택 메뉴에서 맞출지 검토하세요. 값을 올리면 사용량이 늘어납니다.",
                                ..(reading ? new[]{$"내 지시에서 고칠 곳 · {mine}:3 · 이 모델은 강조한 지시에 과하게 반응한다고 가이드가 말합니다.\n바꿀 문장: 필요한 파일을 끝까지 읽는다."} : [])];
                            if(!lines.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))throw new Exception("proposals: "+string.Join(" / ",lines));
                            Capture(proposals,reading ? "guide-proposals-reading.png" : "guide-proposals.png");
                        }
                        finally { proposals.DialogResult=true; }
                    }
                    var proposed=Proposed();
                    Named(guide,"제안").RaiseEvent(click);
                    await proposed;
                    if(guides.Read(Fable)?.Contains("MARK-FINISH")!=true || guides.Read(Fable)!.Contains("MARK-UPDATES") || guides.Read(Opus)!=null ||
                        !State(guide,Fable).EndsWith(" · 공식 문구 1개 (자동)") || State(guide,Opus)!="파일 없음 · 넣지 않음 · 자동으로 넣은 문구 없음" ||
                        !Texts(guide).Contains("effort  medium 100%  |  공식 가이드 시작값 high") || !Texts(guide).Contains("effort  high 100%  |  공식 가이드 시작값 medium") ||
                        !asked.Order().SequenceEqual(["GET "+Docs+Fable+".md","GET "+Docs+Opus+".md"]))
                        throw new Exception("fill from the official pages: "+string.Join(" / ",asked));
                    Capture(guide,reading ? "model-guides-reading.png" : "model-guides.png");

                    await Pick(guide,Fable,async picker=>{
                        // The consent box is in the picker from the start, hidden.
                        await Wait(()=>RelaySmoke.Find<System.Windows.Controls.CheckBox>(picker).Any(b=>b.IsVisible),"official texts in the picker");
                        var boxes=RelaySmoke.Find<System.Windows.Controls.CheckBox>(picker).Where(b=>b.IsVisible).ToArray();
                        var shown=Texts(picker);
                        if(!boxes.Select(b=>b.Content as string).SequenceEqual(["Finish the task","Keep people informed"]) ||
                            boxes[0].IsChecked!=true || boxes[1].IsChecked!=false ||
                            !shown.Any(t=>t.StartsWith("A turn ends before the work is done\n최근 7일, 도구를 쓴 세션 · 일찍 멈춤 4회(세션 2개)") &&
                                t.Contains("\n자동으로 넣음 ") && t.Contains(" · 그때 일찍 멈춤 메인 턴 100개당 20 · ") &&
                                t.EndsWith(" 이후, 가이드를 받은 뒤의 메인 턴이 30개 이상 쌓이면 효과를 확인합니다.")) ||
                            !shown.Any(t=>t.StartsWith("Long agentic turns look silent\n최근 7일, 도구를 쓴 세션 · 말 없는 긴 작업 0회")) ||
                            !shown.Any(t=>t.Contains("시작점으로 드는 effort는 high")) ||
                            !RelaySmoke.Find<System.Windows.Controls.TextBox>(picker).Select(t=>t.Text).SequenceEqual([
                                "# Finishing\nKeep going until the work is done. MARK-FINISH","MARK-UPDATES Say in a line what you are about to do."]))
                            throw new Exception("picker contents: "+string.Join(" / ",shown));
                        Capture(picker,"guide-picker.png");
                        boxes[0].IsChecked=false;
                        boxes[1].IsChecked=true;
                        Named(picker,"적용").RaiseEvent(click);
                    });
                    if(Plain(guides.Read(Fable))!=Updates || !State(guide,Fable).EndsWith(" · 공식 문구 1개 (직접 고름)"))
                        throw new Exception("a picked section must replace the file: "+State(guide,Fable));

                    File.AppendAllText(guides.PathOf(Fable),"My own line. MARK-MINE\r\n");
                    await Pick(guide,Fable,async picker=>{
                        await Wait(()=>Named(picker,"자동 선택으로").IsEnabled,"official texts in the picker");
                        var automatic=Named(picker,"자동 선택으로");
                        var agree=RelaySmoke.Find<System.Windows.Controls.CheckBox>(picker).Single(b=>b.Content as string=="직접 쓴 내용을 지우고 공식 문구로 바꿉니다");
                        if(agree.IsVisible)throw new Exception("the consent box shows only after the warning");
                        // Two presses in a row, as a double click would be, must not count as consent.
                        automatic.RaiseEvent(click);
                        automatic.RaiseEvent(click);
                        Named(picker,"적용").RaiseEvent(click);
                        await Task.Delay(300);
                        if(Open("공식 문구 고르기")==null || !Texts(picker).Any(t=>t.StartsWith("직접 쓰거나 고친 가이드 파일입니다.")) || !agree.IsVisible ||
                            guides.Read(Fable)?.Contains("MARK-MINE")!=true)throw new Exception("a hand-edited file needs the consent box, not a second press");
                        Capture(picker,"guide-consent.png");
                        agree.IsChecked=true;
                        automatic.RaiseEvent(click);
                    });
                    if(reading)
                    {
                        // Where Claude is to read first, the click adds nothing on the count: the file waits, empty, for the next run.
                        if(guides.Read(Fable)!=null || !State(guide,Fable).EndsWith(" · 자동으로 넣은 문구 없음"))
                            throw new Exception("back to the automatic choice with reading on: "+State(guide,Fable));
                        if(put.Count!=3)throw new Exception("the picker asks nothing of Claude: "+put.Count);
                        fill.RaiseEvent(click);
                        await Wait(()=>fill.IsEnabled && guides.Read(Fable)?.Contains("MARK-FINISH")==true,"the run that reads after the click");
                    }
                    if(guides.Read(Fable)?.Contains("MARK-FINISH")!=true || guides.Read(Fable)!.Contains("MARK-MINE") || guides.Read(Fable)!.Contains("MARK-UPDATES") ||
                        !State(guide,Fable).EndsWith(" · 공식 문구 1개 (자동)"))throw new Exception("back to the automatic choice: "+State(guide,Fable));

                    await Pick(guide,Haiku,async picker=>{
                        await Wait(()=>Texts(picker).Contains("이 모델의 공식 프롬프트 가이드 페이지가 없습니다."),"a model without a page");
                        if(Named(picker,"적용").IsEnabled || Named(picker,"자동 선택으로").IsEnabled || guides.Read(Haiku)!=null)
                            throw new Exception("nothing can be applied for a model without a page");
                        picker.DialogResult=false;
                    });

                    // The record of what was put in and taken out, newest first.
                    async Task Read()
                    {
                        await Wait(()=>Open("가이드 변경 기록")!=null,"change record");
                        var record=Open("가이드 변경 기록")!;
                        record.Opacity=0;
                        try
                        {
                            var lines=Texts(record).Where(t=>t.Contains(" · "+Fable+" · ")).Select(t=>t[(t.IndexOf(Fable,StringComparison.Ordinal)+Fable.Length+3)..]).ToArray();
                            // Only the run over every model reads first. With reading off the click puts in what is counted;
                            // with reading on it puts in nothing, and the run after it reads and adds.
                            const string put="넣음 · Finish the task · 일찍 멈춤 4회(세션 2개), 메인 턴 100개당 20",read=" · Claude가 읽은 4곳 중 4곳에서 확인";
                            if(!lines.SequenceEqual(reading ? [put+read,"자동 선택으로 되돌림 · 문구 0개","직접 고름 · 문구 1개",put+read,ModelGuides.Page(Fable)]
                                : ["자동 선택으로 되돌림 · 문구 1개",put,"직접 고름 · 문구 1개",put,ModelGuides.Page(Fable)]) ||
                                !Texts(record).Contains($"출처 · {Fable} · {ModelGuides.Page(Fable)}"))
                                throw new Exception("change record: "+string.Join(" / ",lines));
                            Capture(record,reading ? "guide-changes-reading.png" : "guide-changes.png");
                        }
                        finally { record.DialogResult=true; }
                    }
                    var recorded=Read();
                    Named(guide,"변경 기록").RaiseEvent(click);
                    await recorded;
                    Named(guide,"닫기").RaiseEvent(click);
                }
                var driving=Drive();
                Dialog.ShowModelGuides(window,window,true);
                await driving;
                // The run after the click asked twice more, of the one text: whether its places show the behavior, and whether it stands against the person's instructions.
                if(reading && put.Count!=5)throw new Exception("the run after the click reads for the one text: "+put.Count);
                File.WriteAllText(report,(reading ? "With reading by Claude turned on (a stand-in answers): " : "")+
                    "Guide window, fill from official pages, proposals, section picker with what each added section did, consent before replacing a hand-edited file, change record\nPASS\n");
                app.Shutdown(0);
            }
            catch(Exception e){File.WriteAllText(report,e.ToString());app.Shutdown(1);}
            finally { OfficialGuide.Transport=original;GuideJudge.Stand=null; }
        };
        return app.Run(window);
    }

    // By hand, against the real documentation site: reads the transcripts under the given projects folders,
    // fills guide files under <folder>\ModelGuides and prints what was chosen. Numbers and section titles only.
    // A first argument of "+N" runs as if N days from now, to see the checks that come a week after a section is added.
    public static int Fill(string folder,string[] projects)
    {
        DateTimeOffset? now=null;
        if(projects is [['+',..var days],..var rest] && double.TryParse(days,System.Globalization.CultureInfo.InvariantCulture,out double ahead))
        {
            now=DateTimeOffset.UtcNow.AddDays(ahead);
            projects=rest;
        }
        var guides=new ModelGuides(Path.GetFullPath(folder));
        var sources=new GuideSources(guides);
        var until=DateTimeOffset.Now;
        var digest=GuideDigest.Scan(projects,until.AddDays(-7),until,CancellationToken.None);
        Console.WriteLine($"Transcripts {digest.Transcripts}, {digest.Bytes/1048576d:N0} MB, models {digest.Models.Count}");
        var results=sources.Run(digest,CancellationToken.None,now).GetAwaiter().GetResult();
        var state=sources.Load();
        foreach(var result in results)
        {
            var model=digest.Models.FirstOrDefault(m=>m.Model==result.Model);
            Console.WriteLine($"{result.Model}: {result.Outcome}, sections {result.Sections} (added {result.Added}, dropped {result.Dropped}), effort {state[result.Model].Effort ?? "-"}, "+
                $"main turns {model?.MainTurns ?? 0}, file {(guides.Read(result.Model)?.Length ?? 0)} chars");
            if(model?.Guided is {} given)
                Console.WriteLine($"   given the guide: sessions {given.Sessions}, main turns {given.MainTurns}"+
                    string.Concat(given.Signals.OrderBy(s=>s.Key,StringComparer.Ordinal).Select(s=>$", {s.Key} {s.Value.Count} ({s.Value.Per100:0.#} per 100)")));
            if(result.Outcome is FillOutcome.NoPage or FillOutcome.Failed)continue;
            var page=sources.Page(result.Model,CancellationToken.None).GetAwaiter().GetResult()!;
            foreach(var section in page.Sections)
                Console.WriteLine($"   {(state[result.Model].Sections.Contains(section.Title) ? "[x]" : "[ ]")} {section.Title} | texts {section.Texts.Count} ({section.Texts.Sum(t=>t.Length)} chars) | "+
                    (section.Signals.Count==0 ? "no counted behavior" : string.Join(", ",section.Signals.Select(s=>
                        s+" "+(model?.Signals.GetValueOrDefault(s) is {} seen ? $"{seen.Count} in {seen.Sessions} sessions, {seen.Per100:0.#} per 100" : "0")))));
        }
        Console.WriteLine("Change record, newest first:");
        foreach(string line in Dialog.ChangeLines(state))Console.WriteLine("   "+line);
        Console.WriteLine("Learned short names: "+(File.Exists(Path.Combine(guides.Folder,"aliases.seen.json")) ? File.ReadAllText(Path.Combine(guides.Folder,"aliases.seen.json")).ReplaceLineEndings(" ") : "none"));
        return 0;
    }

    public static int Live(string folder)
    {
        string root=Path.GetFullPath(folder);
        var guides=new ModelGuides(root);
        Directory.CreateDirectory(guides.Folder);
        // The same steps the dashboard takes: the last address is tried first and the plugin folder is written for Desktop.
        string plugin=Path.Combine(root,"GuidePlugin");
        using var server=GuideServer.Start(guides,last:ModelGuides.PluginUrl(plugin));
        ModelGuides.WritePlugin(plugin,server.Url);
        File.WriteAllText(Path.Combine(root,"settings.json"),ModelGuides.Settings(server.Url));
        File.WriteAllText(Path.Combine(root,"relay-settings.json"),RelaySignal.Settings(Guid.NewGuid(),Environment.ProcessPath!,server.Url));
        string stop=Path.Combine(root,"stop");
        File.Delete(stop);
        File.WriteAllText(Path.Combine(root,"ready"),"");
        Console.WriteLine("Receiver ready. Guides in "+guides.Folder);
        for(int i=0;i<3000 && !File.Exists(stop);i++)Thread.Sleep(200);
        File.Delete(Path.Combine(root,"ready"));
        var (requests,contexts,prompts)=server.Served;
        Console.WriteLine($"Hook requests {requests}, session guides {contexts}, subagent prompts {prompts}");
        return 0;
    }
}
