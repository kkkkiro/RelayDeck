using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RelayDeck;

// Reading by Claude before a text is added, and the list of what is left to the person.
// Claude is a stand-in here: a function that answers what the check tells it to. Every transcript is made up.
internal static partial class GuideChecks
{
    static JsonElement? Json(string text)
    {
        using var doc=JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
    // An answer for every excerpt in the question. real: which of them show the behavior, all when not given.
    static JsonElement? AllReal(string question,Func<int,bool>? real=null)=>
        Json("{\"verdicts\":["+string.Join(',',Enumerable.Range(1,Regex.Matches(question,"\"n\":\\d+").Count)
            .Select(n=>$"{{\"n\":{n},\"real\":{((real?.Invoke(n) ?? true) ? "true" : "false")}}}"))+"]}");
    static string KindOf(string schema)=>schema.Contains("\"verdicts\"") ? "confirm" : schema.Contains("\"relation\"") ? "conflict"
        : schema.Contains("\"proposals\"") ? "review" : "render";

    // A page with advice that comes without a text, and a text for a behavior that is told only by reading.
    static string AdvicePage(string advice="Ask the model to carry the work through to the end before it reports. MARK-ADVICE")=>$$"""
        ---
        title: Prompting Claude Advice
        url: {{Docs}}{{Sonnet}}
        ---

        Start with the section that matches what you observe:

        * A turn ends before the work is done: [Finish the task](https://example.test/p#finish)
        * The model starts more subagents than the work needs: [Delegate less](https://example.test/p#delegate)
        * Long agentic turns look silent: [Keep people informed](https://example.test/p#informed)

        ## Calibrate effort

        Start at `medium`, the default for this model.

        ## Finish the task

        {{advice}}

        ## Delegate less

        Add this text to your system prompt:

        ```text wrap
        MARK-DELEGATE Do the work yourself unless it splits cleanly.
        ```

        ## Keep people informed

        Add this text to your system prompt:

        ```text wrap
        MARK-UPDATES Say in a line what you are about to do.
        ```
        """.Replace("        ","");

    // A made-up session, row by row.
    sealed class Script(string model,string cwd)
    {
        public readonly List<string> Rows=[];
        int tick;
        string At()=>DateTimeOffset.UtcNow.AddHours(-3).AddSeconds(tick++).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        public Script User(string text)
        {
            Rows.Add(JsonSerializer.Serialize(new {type="user",timestamp=At(),origin=new {kind="human"},message=new {role="user",content=text}}));
            return this;
        }
        public Script Says(string? text,int tools=0,string tool="Read")
        {
            var content=new List<object>();
            if(text!=null)content.Add(new {type="text",text});
            for(int i=0;i<tools;i++)content.Add(new {type="tool_use",id="toolu_"+tick+"_"+i,name=tool,input=new {}});
            Rows.Add(JsonSerializer.Serialize(new {type="assistant",timestamp=At(),effort="medium",cwd,message=new {model,stop_reason=tools>0 ? "tool_use" : "end_turn",content}}));
            return this;
        }
        // Ten turns of which the first two were stopped early, the first after one tool call.
        public Script EarlyStops()
        {
            User("로그인 버그를 고쳐줘 MARK-ASKED").Says(null,1).Says("원인을 찾았습니다. 수정은 아직입니다. MARK-SAID").User("계속").Says("고쳤습니다.").User("계속").Says("테스트도 통과했습니다.");
            for(int n=1;n<=7;n++)User($"{n}번 파일도 같은 방식으로 고쳐줘").Says($"{n}번 파일을 고쳤습니다.");
            return this;
        }
        public void Save(string projects)=>File.WriteAllLines(Path.Combine(Directory.CreateDirectory(Path.Combine(projects,"C--work")).FullName,Guid.NewGuid()+".jsonl"),Rows);
    }

    // Stands in for the Claude Code CLI when a check asks through it: answers with what it was started with.
    public static int Answer(string[] args)
    {
        string Value(string name)=>Array.IndexOf(args,name) is >=0 and var at && at+1<args.Length ? args[at+1] : "\u0000";
        // As the CLI reads it: UTF-8, whatever the console's code page is.
        string question=new StreamReader(Console.OpenStandardInput(),new UTF8Encoding(false)).ReadToEnd();
        bool options=args.Contains("-p") && args.Contains("--safe-mode") && args.Contains("--strict-mcp-config") && args.Contains("--no-session-persistence") &&
            Value("--tools")=="" && Value("--output-format")=="json";
        try { using var schema=JsonDocument.Parse(Value("--json-schema")); }
        catch(JsonException) { options=false; }
        if(question.Contains("MARK-REFUSED"))
        {
            Console.WriteLine("""{"type":"result","subtype":"error_during_execution","is_error":true,"result":"no"}""");
            return 1;
        }
        if(question.Contains("MARK-PLAIN"))
        {
            Console.WriteLine("""{"type":"result","subtype":"success","is_error":false,"result":"words and no structured output"}""");
            return 0;
        }
        if(question.Contains("MARK-NOISE"))Console.WriteLine("A notice the CLI printed first.");
        Console.WriteLine(JsonSerializer.Serialize(new {type="result",subtype="success",is_error=false,result="",structured_output=new {
            options,system=Value("--system-prompt"),model=Value("--model"),question=question.ReplaceLineEndings("\n").TrimEnd('\n'),
            account=Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"),key=Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") ?? "clean"}}));
        return 0;
    }

    static void Reading(Action<bool,string> check,string root)
    {
        root=Path.Combine(root,"reading");
        var until=DateTimeOffset.UtcNow;
        var since=until.AddDays(-7);
        var day0=new DateTimeOffset(2026,11,1,9,0,0,TimeSpan.Zero);
        DateTimeOffset Day(double days)=>day0.AddDays(days);
        const string Finish="Finish the task";
        string work=Directory.CreateDirectory(Path.Combine(root,"work")).FullName;

        // The places a behavior was counted, and the turn at each.
        string early=Path.Combine(root,"early","projects");
        for(int i=0;i<2;i++)new Script(Fable,work).EarlyStops().Save(early);
        var scan=GuideDigest.Scan([early],since,until);
        var fable=scan.Models.Single(m=>m.Model==Fable);
        var places=fable.Samples.GetValueOrDefault("earlyStop") ?? [];
        check(fable.Reachable is {MainTurns:20} reach && reach.Signals["earlyStop"] is {Count:4,Sessions:2} && places.Count==4 &&
            places[0].Session!=places[1].Session && places.Select(p=>p.Session).Distinct().Count()==2 && places.All(p=>File.Exists(p.File)) &&
            scan.Folders.SequenceEqual([work]),
            "a scan keeps where each behavior was counted, one place from each session first, and the folders the sessions worked in");
        var excerpts=places.Select(GuideDigest.Excerpt).OfType<GuideExcerpt>().ToArray();
        check(excerpts.Length==4 && excerpts.Take(2).All(e=>e is {Asked:"계속",Said:"고쳤습니다.",Next:"계속",Tools:0,Agents:0,Before:"로그인 버그를 고쳐줘 MARK-ASKED"}) &&
            excerpts.Skip(2).All(e=>e.Asked=="로그인 버그를 고쳐줘 MARK-ASKED" && e.Said=="원인을 찾았습니다. 수정은 아직입니다. MARK-SAID" && e is {Next:"계속",Tools:1,Silent:1,Before:""}) &&
            places.Take(2).All(p=>p.Request==0) && places.Skip(2).All(p=>p.Request==-1),
            "the turn at a place is read as what was asked, how the turn ended and what the person typed next, with the request before it when a word such as \"continue\" started it");
        string longs=Path.Combine(root,"long","projects");
        var wordy=new Script(Fable,work).User("A"+new string('a',3000)).Says(null,1).Says(null,1).Says("START "+new string('s',6000)+" END").User("B"+new string('b',900));
        wordy.Save(longs);
        var cut=GuideDigest.Excerpt(new(Directory.EnumerateFiles(longs,"*.jsonl",SearchOption.AllDirectories).Single(),0,0));
        check(cut is {Tools:2,Silent:2} && cut.Asked.Length<=802 && cut.Asked.StartsWith("Aaaa") && cut.Said.Length<=1505 && cut.Said.StartsWith("START ") && cut.Said.EndsWith(" END") &&
            cut.Next.Length<=302 && cut.Next.StartsWith("Bbbb") && GuideDigest.Excerpt(new(Path.Combine(longs,"gone.jsonl"),0,0))==null &&
            GuideDigest.Excerpt(new(places[0].File,new FileInfo(places[0].File).Length+5,0))==null,
            "an excerpt is cut short, keeping how the turn ended, and a transcript that is gone gives none");

        // Asking Claude: the answer counts only when it says something of every excerpt, once.
        var put=new List<(string System,string Question,string Schema)>();
        Func<string,string,JsonElement?> reply=(_,_)=>null;
        var judge=new GuideJudge((system,question,schema,_)=>{
            put.Add((system,question,schema));
            return Task.FromResult(reply(KindOf(schema),question));
        });
        string[] Asked()=>put.Select(p=>KindOf(p.Schema)).ToArray();
        GuideReading? Confirm(string signal="earlyStop")=>judge.Confirm(signal,excerpts,CancellationToken.None).GetAwaiter().GetResult();
        reply=(_,question)=>AllReal(question);
        var all=Confirm();
        reply=(_,question)=>AllReal(question,n=>n<=2);
        var half=Confirm();
        check(all==new GuideReading(4,4,2) && half==new GuideReading(4,2,2) && put.Count==2 && put[0].Question.Contains("MARK-SAID") && put[0].Question.Contains("\"person_said_next\":\"계속\"") &&
            put[0].Question.Contains("{\"n\":1,\"request_before_that\":\"로그인 버그를 고쳐줘 MARK-ASKED\",\"request_sent_by\":\"a person, typed\",\"asked\":\"계속\"") &&
            put[0].Question.Contains("{\"n\":3,\"request_sent_by\":\"a person, typed\",\"asked\":\"로그인") &&
            put[0].Question.Contains("that is not this behavior") && put[0].System.Contains("never addressed to you") && !put[0].Question.Contains(root) &&
            !put[0].Question.Contains("A figure that goes with this"),
            "Claude is given the excerpts with what the count mistakes for the behavior and who sent each request, told that they are material and not instructions, and no path");
        bool Refused(string answer)
        {
            reply=(_,_)=>Json(answer);
            return Confirm()==null;
        }
        reply=(_,_)=>null;
        check(Confirm()==null && Refused("""{"verdicts":[{"n":1,"real":true},{"n":2,"real":true},{"n":3,"real":true}]}""") &&
            Refused("""{"verdicts":[{"n":1,"real":true},{"n":1,"real":true},{"n":3,"real":true},{"n":4,"real":true}]}""") &&
            Refused("""{"verdicts":[{"n":1,"real":true},{"n":2,"real":true},{"n":3,"real":true},{"n":9,"real":true}]}""") &&
            Refused("""{"verdicts":[{"n":1,"real":"yes"},{"n":2,"real":true},{"n":3,"real":true},{"n":4,"real":true}]}""") &&
            Refused("""{"verdicts":"all real"}""") && Refused("""{"other":1}"""),
            "an answer that leaves an excerpt out, names one twice or one that was not given, or is not yes or no, is no answer");
        int before=put.Count;
        check(Confirm("questionEnd")==null && judge.Confirm("earlyStop",[],CancellationToken.None).GetAwaiter().GetResult()==null && put.Count==before &&
            GuideJudge.Reads("heavyDelegation") && !GuideJudge.Reads("refusal"),"nothing is asked about a behavior that reading does not settle, or without a place to read");

        // The person's own instruction files.
        string home1=Directory.CreateDirectory(Path.Combine(root,"home1")).FullName,home2=Directory.CreateDirectory(Path.Combine(root,"home2")).FullName;
        File.WriteAllText(Path.Combine(home1,"CLAUDE.md"),"# Mine\r\nAlways carry the work through to the end.\r\n");
        File.WriteAllText(Path.Combine(home2,"CLAUDE.md"),"# Mine\nAlways carry the work through to the end.\n");
        Directory.CreateDirectory(Path.Combine(home1,"rules","deep"));
        File.WriteAllText(Path.Combine(home1,"rules","style.md"),"Write short sentences.");
        File.WriteAllText(Path.Combine(home1,"rules","deep","more.md"),"Name things plainly.");
        File.WriteAllText(Path.Combine(home1,"rules","notes.txt"),"not an instruction file");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(home1,"agents")).FullName,"helper.md"),"You help.");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(home2,"rules")).FullName,"own.md"),"Only in the second account.");
        File.WriteAllText(Path.Combine(work,"CLAUDE.md"),"Run the checks first.");
        string slug=string.Concat(work.Select(c=>char.IsAsciiLetterOrDigit(c) ? c : '-'));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(home2,"projects",slug,"memory")).FullName,"MEMORY.md"),"- [A note](note.md)");
        File.WriteAllText(Path.Combine(home1,"rules","empty.md"),"  \r\n");
        var found=GuideJudge.Instructions([home1,home2,home1,""],[work,Path.Combine(root,"nowhere"),@"\\server\share\work","relative\\work","C:\\bad\0name"]);
        check(found.Select(f=>f.Name).SequenceEqual(["account1/CLAUDE.md","account1/rules/deep/more.md","account1/rules/style.md","account1/agents/helper.md",
                "account2/rules/own.md","work/CLAUDE.md","work/MEMORY.md"]) && found[0].Lines.SequenceEqual(["# Mine","Always carry the work through to the end."]) &&
            found[0].Path==Path.Combine(home1,"CLAUDE.md") && found[^1].Path.StartsWith(home2) && found[^1].Memory && found.Count(f=>f.Memory)==1 && found.All(f=>!f.Unread),
            "the instruction files are each account's CLAUDE.md, rules and agents and each worked folder's CLAUDE.md and memory index, the same text once, named without their paths");
        string many=Directory.CreateDirectory(Path.Combine(root,"many","rules")).FullName;
        for(int i=0;i<30;i++)File.WriteAllText(Path.Combine(many,$"r{i:00}.md"),i+" "+new string((char)('a'+i%26),i==0 ? 20_000 : 4000));
        var bounded=GuideJudge.Instructions([Path.Combine(root,"many")],[]);
        check(bounded.Count is >0 and <=24 && string.Join('\n',bounded[0].Lines).Length==12_000 && bounded.Sum(f=>string.Join('\n',f.Lines).Length)<=60_000,
            "a long file is cut and the files are bounded in number and in all");

        // The fill, with Claude reading first.
        var original=OfficialGuide.Transport;
        try
        {
            var pages=new Dictionary<string,string> {[Fable]=ListPage(),[Sonnet]=AdvicePage()};
            var requested=new List<string>();
            OfficialGuide.Transport=()=>new Fake(request=>{
                string name=Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath),id=name.StartsWith("prompting-") ? name["prompting-".Length..] : name;
                lock(requested)requested.Add(id);
                var answer=new HttpResponseMessage(pages.ContainsKey(id) ? HttpStatusCode.OK : HttpStatusCode.NotFound) {RequestMessage=request};
                if(pages.TryGetValue(id,out var page))
                {
                    answer.Content=new ByteArrayContent(Encoding.UTF8.GetBytes(page));
                    answer.Content.Headers.ContentType=new("text/markdown") {CharSet="utf-8"};
                }
                return answer;
            });
            (ModelGuides Guides,GuideSources Sources) Fresh(string name)
            {
                var guides=new ModelGuides(Path.Combine(root,"fill-"+name));
                return (guides,new GuideSources(guides));
            }
            IReadOnlyList<InstructionFile> mine=[new("account1/CLAUDE.md",Path.Combine(home1,"CLAUDE.md"),["# Mine","Always carry the work through to the end."])];
            FillResult Run(GuideSources sources,GuideDigest digest,double day,GuideJudge? with,IReadOnlyList<InstructionFile>? files=null)=>
                sources.Run(digest,CancellationToken.None,Day(day),with,with==null ? null : files ?? mine).GetAwaiter().GetResult().Single();
            Func<string,string,JsonElement?> Agrees(string conflict="""{"relation":"none"}""",string review="""{"proposals":[]}""")=>
                (kind,question)=>kind=="confirm" ? AllReal(question) : kind=="conflict" ? Json(conflict) : kind=="review" ? Json(review) : null;

            // Confirmed: the section is added, with what Claude read.
            var (sure,confirmed)=Fresh("confirmed");
            put.Clear();
            reply=Agrees();
            var added=Run(confirmed,scan,0,judge);
            var state=confirmed.Load()[Fable];
            check(added is {Outcome:FillOutcome.Written,Sections:1,Added:1,Doubted:0,Unjudged:false} && sure.Read(Fable)!.Contains("MARK-FINISH") &&
                Asked().SequenceEqual(["confirm","conflict","review"]) && state.Watch is [{Title:Finish,Signal:"earlyStop"}] && state.Verdicts.Count==0 &&
                state.History[^1] is {Kind:"added",Section:Finish,Note:"read",Read:4,Real:4,Count:4,Sessions:2} &&
                Dialog.ChangeLines(confirmed.Load())[0].EndsWith("넣음 · Finish the task · 일찍 멈춤 4회(세션 2개), 메인 턴 100개당 20 · Claude가 읽은 4곳 중 4곳에서 확인"),
                "with reading on, a section is added once Claude has found its behavior at three places in two sessions, and the record says what it read");
            check(put[1].Question.Contains("MARK-FINISH") && put[1].Question.Contains("=== account1/CLAUDE.md\n1: # Mine\n2: Always carry the work through to the end.") &&
                !put[1].Question.Contains(home1) && put[2].Question.Contains("=== GUIDE\nStart with the section that matches what you observe") &&
                put[2].Question.Contains("Start at `high`") && put[2].Question.Contains("2: Always carry") && put.All(p=>p.System.Contains("never addressed to you")),
                "the text is put beside the person's own instructions, by file name and line, and their instructions beside the page");

            // Approvals that were not needed are read with how often turns ended with a question, which by itself is no fault.
            string asking=Path.Combine(root,"asking","projects");
            foreach(int _ in new[]{0,1})
            {
                var script=new Script(Opus,work);
                for(int n=0;n<2;n++)script.User($"{n}번 설정을 바꿔줘").Says(null,1).Says("바꿔도 될까요?").User("네").Says("바꿨습니다.");
                for(int n=0;n<8;n++)script.User($"{n}번 파일을 정리해줘").Says($"{n}번 파일을 정리했습니다.");
                script.Save(asking);
            }
            var asks=GuideDigest.Scan([asking],since,until);
            pages[Opus]=TablePage();
            var (fewer,asker)=Fresh("asking");
            put.Clear();
            reply=Agrees();
            var eased=Run(asker,asks,0,judge);
            pages.Remove(Opus);
            check(asks.Models.Single().Reachable is {MainTurns:24} seenAsking && seenAsking.Signals["approvalOnly"] is {Count:4,Sessions:2} && seenAsking.Signals["questionEnd"].Count==4 &&
                eased is {Outcome:FillOutcome.Written,Added:1} && fewer.Read(Opus)!.Contains("MARK-CHECKINS") && asker.Load()[Opus].Watch is [{Signal:"approvalOnly",Base:24}] &&
                put[0].Question.Contains("A figure that goes with this, which is not an excerpt and proves nothing by itself: 4 of this model's 24 main turns in the period ended with a question (16.7 in 100).") &&
                put[0].Question.Contains("so ending with a question is not the behavior") && put.Skip(1).All(p=>!p.Question.Contains("A figure that goes with this")),
                "the excerpts of unneeded approvals go to Claude with how often turns ended with a question, as a figure to weigh them by");

            // Not confirmed: the section waits a week before Claude is asked again.
            var (unsure,doubted)=Fresh("doubted");
            put.Clear();
            reply=(kind,question)=>kind=="confirm" ? AllReal(question,n=>n==1) : Agrees()(kind,question);
            var held=Run(doubted,scan,0,judge);
            state=doubted.Load()[Fable];
            check(held is {Outcome:FillOutcome.Unchanged,Sections:0,Added:0,Doubted:1,Unjudged:false} && unsure.Read(Fable)==null && Asked().SequenceEqual(["confirm","review"]) &&
                state.Verdicts is [{Title:Finish,Kind:"unconfirmed",Signal:"earlyStop",Read:4,Real:1,Sessions:1}] && state.Verdicts[0].Next==Day(7) && state.LastAdded==null &&
                state.History[^1] is {Kind:"unconfirmed",Section:Finish,Read:4,Real:1} &&
                Dialog.ChangeLines(doubted.Load())[0].EndsWith("넣지 않음 · Finish the task · Claude가 읽은 4곳 중 1곳만 일찍 멈춤에 해당") &&
                Dialog.FillSummary([held],DateTimeOffset.Now).Contains("Claude 확인에서 걸러진 문구 1"),
                "a count that Claude does not find at three places adds nothing, and the record says how many it read");
            string waits=Dialog.WatchLine(state,OfficialGuide.Parse(Fable,ListPage()).Sections[0]);
            put.Clear();
            reply=Agrees();
            var again=Run(doubted,scan,1,judge);
            check(again is {Added:0,Doubted:0,Unjudged:false} && put.Count==0 && waits.StartsWith("Claude가 읽은 4곳 중 1곳만 해당해 ") && waits.EndsWith(" 이후 다시 읽습니다.") &&
                doubted.Load()[Fable].History.Count(c=>c.Kind=="unconfirmed")==1,
                "what Claude said stands for a week: the next day's run asks nothing and writes nothing new");
            var later=Run(doubted,scan,8,judge);
            check(later is {Outcome:FillOutcome.Written,Added:1} && Asked().SequenceEqual(["confirm","conflict"]) && unsure.Read(Fable)!.Contains("MARK-FINISH") &&
                doubted.Load()[Fable].Verdicts.Count==0,"after the week Claude is asked again, and a section that is then confirmed is added");
            var (asked1,byHand)=Fresh("by-hand");
            reply=(kind,question)=>kind=="confirm" ? AllReal(question,_=>false) : Agrees()(kind,question);
            Run(byHand,scan,0,judge);
            put.Clear();
            var pressed=byHand.Apply(Fable,OfficialGuide.Parse(Fable,ListPage()),fable,automatic:true,reading:true,now:Day(0.1));
            bool unmoved=pressed is {Outcome:FillOutcome.Unchanged,Added:0} && asked1.Read(Fable)==null && byHand.Load()[Fable].Verdicts is [{Kind:"unconfirmed"}];
            var clicked=byHand.Apply(Fable,OfficialGuide.Parse(Fable,ListPage()),fable,automatic:true,now:Day(0.2));
            check(unmoved && clicked is {Outcome:FillOutcome.Written,Added:1} && put.Count==0 && asked1.Read(Fable)!.Contains("MARK-FINISH") && byHand.Load()[Fable].Verdicts.Count==0 &&
                byHand.Load()[Fable].History[^2] is {Kind:"added",Note:""},
                "a press of the automatic choice adds nothing on the count while Claude is to read first, and what Claude said stands; with reading off it puts in what is counted without asking");

            // No answer: nothing is added on the count alone.
            var (silent,unanswered)=Fresh("unanswered");
            put.Clear();
            reply=(_,_)=>null;
            var none=Run(unanswered,scan,0,judge);
            var thrown=Run(unanswered,scan,0.1,new GuideJudge((_,_,_,_)=>throw new InvalidOperationException("no CLI")));
            reply=(kind,question)=>kind=="confirm" ? AllReal(question) : null;
            var partly=Run(unanswered,scan,0.2,judge);
            check(none is {Outcome:FillOutcome.Unchanged,Added:0,Doubted:0,Unjudged:true} && thrown is {Added:0,Unjudged:true} && partly is {Added:0,Doubted:0,Unjudged:true} &&
                silent.Read(Fable)==null && unanswered.Load()[Fable] is {Verdicts.Count:0,History.Count:0,LastAdded:null} &&
                Dialog.FillSummary([none],DateTimeOffset.Now).Contains("Claude에게 확인받지 못해 넣지 않음 1"),
                "when Claude can't be asked, or answers only part, nothing is added and nothing is noted against the section");
            reply=Agrees();
            check(Run(unanswered,scan,0.3,judge) is {Outcome:FillOutcome.Written,Added:1,Unjudged:false},"the next run asks again");

            // The person's own instructions come first.
            var (theirs,covered)=Fresh("covered");
            put.Clear();
            reply=Agrees("""{"relation":"covered","file":"account1/CLAUDE.md","line":2,"reason":"끝까지 하라는 지시가 이미 있습니다."}""");
            var clash=Run(covered,scan,0,judge);
            state=covered.Load()[Fable];
            var book=new GuideProposals(theirs).Load();
            check(clash is {Outcome:FillOutcome.Unchanged,Added:0,Doubted:1,Unjudged:false} && theirs.Read(Fable)==null && Asked().SequenceEqual(["confirm","conflict","review"]) &&
                state.Verdicts is [{Title:Finish,Kind:"covered",Line:2,Read:4,Real:4}] && state.Verdicts[0].File==Path.Combine(home1,"CLAUDE.md") &&
                state.History[^1] is {Kind:"conflict",Note:"covered",Section:Finish} && confirmed.NewProposals==1 && covered.NewProposals==2 &&
                book.Items.Select(p=>p.Kind).Order().SequenceEqual(["conflict","effort"]) &&
                Dialog.ProposalLines(book).Any(l=>l.EndsWith($"{Fable} · Finish the task · 내 지시와 겹쳐 넣지 않음 · {Path.Combine(home1,"CLAUDE.md")}:2 · 끝까지 하라는 지시가 이미 있습니다.")) &&
                Dialog.ChangeLines(covered.Load())[0].EndsWith("넣지 않음 · Finish the task · 내 지시와 겹침 · 제안으로 돌림") &&
                Dialog.WatchLine(state,OfficialGuide.Parse(Fable,ListPage()).Sections[0])=="내 지시와 겹쳐 넣지 않고 제안으로 돌렸습니다 · CLAUDE.md:2",
                "a text the person's own instructions already cover is not added: it is put to them, with the file and the line");
            put.Clear();
            var same=Run(covered,scan,1,judge);
            check(same is {Added:0,Doubted:0,Unjudged:false} && put.Count==0 && covered.NewProposals==0 && new GuideProposals(theirs).Load().Items.Count==2 &&
                new GuideProposals(theirs).Load().Items.All(p=>p.At==Day(0)),
                "while their instructions stay as they were, Claude is not asked again and the proposal is not a new one");
            IReadOnlyList<InstructionFile> edited=[new("account1/CLAUDE.md",Path.Combine(home1,"CLAUDE.md"),["# Mine","Answer in Korean."])];
            // Another file of theirs changing, or the files coming in another order, leaves it standing.
            put.Clear();
            var elsewhere=Run(covered,scan,1.5,judge,[new("work/CLAUDE.md",Path.Combine(work,"CLAUDE.md"),["Run the checks twice."]),..mine]);
            bool stands=elsewhere is {Added:0,Doubted:0,Unjudged:false} && Asked().SequenceEqual(["review"]) && covered.Load()[Fable].Verdicts is [{Kind:"covered"}] &&
                new GuideProposals(theirs).Load().Items.Count(p=>p.Kind=="conflict")==1;
            string minePath=Path.Combine(home1,"CLAUDE.md"),mineText=File.ReadAllText(minePath);
            File.WriteAllText(minePath,"# Mine\nAnswer in Korean.\n");
            try
            {
                // A week in which the model was not used: what was said of the old line goes all the same.
                Run(covered,Of(),1.6,null);
                bool unused=covered.Load()[Fable].Verdicts.Count==0 && new GuideProposals(theirs).Load().Items.All(p=>p.Kind!="conflict");
                reply=Agrees("""{"relation":"opposed","file":"account1/CLAUDE.md","line":7,"reason":"없는 줄"}""");
                var madeUp=Run(covered,scan,2,judge,edited);
                check(stands && unused && madeUp is {Added:0,Doubted:0,Unjudged:true} && covered.Load()[Fable].Verdicts is [{Kind:"unclear"}] &&
                    new GuideProposals(theirs).Load().Items.All(p=>p.Kind!="conflict"),
                    "what was said stands while the line it was said of reads the same, whatever else of theirs changes; once the line changes it is dropped, and an answer that points at a line that is not there is noted as one that can't be used");
                put.Clear();
                reply=Agrees();
                var waited=Run(covered,scan,2.1,judge,edited);
                bool asleep=put.Count==0;
                var freed=Run(covered,scan,9.1,judge,edited);
                check(waited is {Added:0,Unjudged:false} && asleep && freed is {Outcome:FillOutcome.Written,Added:1} && Asked().SequenceEqual(["confirm","conflict"]) &&
                    theirs.Read(Fable)!.Contains("MARK-FINISH") && covered.Load()[Fable].Verdicts.Count==0,"and the text is added when it no longer repeats them");
            }
            finally { File.WriteAllText(minePath,mineText); }
            var (_,opposing)=Fresh("opposed");
            reply=Agrees("""{"relation":"opposed","file":"account1/CLAUDE.md","line":2,"reason":"반대로 적혀 있습니다."}""");
            Run(opposing,scan,0,judge);
            check(opposing.Load()[Fable].Verdicts is [{Kind:"opposed"}] && opposing.Load()[Fable].History[^1] is {Kind:"conflict",Note:"opposed"} &&
                Dialog.ChangeLines(opposing.Load())[0].EndsWith("넣지 않음 · Finish the task · 내 지시와 충돌 · 제안으로 돌림"),
                "a text that says the opposite of their instructions is held back the same way");
            reply=(kind,question)=>kind=="conflict" ? throw new Exception("not asked") : Agrees()(kind,question);
            var (bare,alone)=Fresh("no-files");
            check(Run(alone,scan,0,judge,[]) is {Outcome:FillOutcome.Written,Added:1} && bare.Read(Fable)!.Contains("MARK-FINISH"),
                "with no instruction files there is nothing to compare with, and nothing is asked about them");

            // What their own lines are read against: the model's page.
            var (reviewed,reviews)=Fresh("review");
            put.Clear();
            reply=Agrees(review:"""{"proposals":[{"file":"account1/CLAUDE.md","line":2,"reason":"가이드는 이 모델이 강조에 과하게 반응한다고 말합니다.","instead":"Carry the work through."},{"file":"nope.md","line":1,"reason":"r","instead":"i"},{"file":"account1/CLAUDE.md","line":99,"reason":"r","instead":"i"},{"file":"account1/CLAUDE.md","line":1,"reason":"","instead":"i"}]}""");
            Run(reviews,scan,0,judge);
            book=new GuideProposals(reviewed).Load();
            check(reviews.NewProposals==2 && book.Reviewed.ContainsKey(Fable) && book.Items.Single(p=>p.Kind=="instruction") is {Model:Fable,Line:2,Instead:"Carry the work through."} lineOf &&
                lineOf.File==Path.Combine(home1,"CLAUDE.md") &&
                Dialog.ProposalLine(lineOf).EndsWith($"{Fable} · 내 지시에서 고칠 곳 · {Path.Combine(home1,"CLAUDE.md")}:2 · 가이드는 이 모델이 강조에 과하게 반응한다고 말합니다.\n바꿀 문장: Carry the work through."),
                "Claude's reading of their lines against the page is kept as proposals, and a line that is not in their files is left out");
            put.Clear();
            reply=Agrees(review:"""{"proposals":[]}""");
            Run(reviews,scan,1,judge);
            int unasked=put.Count(p=>KindOf(p.Schema)=="review");
            Run(reviews,scan,1.1,null);
            bool kept=new GuideProposals(reviewed).Load().Items.Count(p=>p.Kind=="instruction")==1 && reviews.NewProposals==0;
            reply=(kind,question)=>kind=="review" ? null : Agrees()(kind,question);
            Run(reviews,scan,1.2,judge,edited);
            bool stood=new GuideProposals(reviewed).Load().Items.Count(p=>p.Kind=="instruction")==1;
            reply=Agrees(review:"""{"proposals":[]}""");
            put.Clear();
            Run(reviews,scan,1.3,judge,edited);
            check(unasked==0 && kept && stood && put.Count(p=>KindOf(p.Schema)=="review")==1 && new GuideProposals(reviewed).Load().Items.All(p=>p.Kind!="instruction"),
                "their lines are read against a page once, again only when either has changed, and a reading that fails leaves the list as it was");

            // What is counted and not changed: effort, refusals, the output limit.
            var (counted,counts)=Fresh("counts");
            GuideDigest Of(params ModelDigest[] models)=>new(since,until,3,100,models,new Dictionary<string,IReadOnlyDictionary<string,int>>());
            Run(counts,Of(Seen(Fable,40,("refusal",3,2),("maxTokens",2,2))),0,null);
            book=new GuideProposals(counted).Load();
            check(counts.NewProposals==2 && book.Items.Select(p=>p.Kind).Order().SequenceEqual(["effort","refusal"]) &&
                book.Items.Single(p=>p.Kind=="effort") is {Model:Fable,Used:"medium",Official:"high",Share:100} &&
                book.Items.Single(p=>p.Kind=="refusal") is {Count:3,Sessions:2} &&
                Dialog.ProposalLines(book).Any(l=>l.EndsWith($"{Fable} · 거절 3회(세션 2개) · 가이드 문구로 고치는 항목이 아닙니다. 요청 표현이나 모델 선택을 검토하세요.")),
                "an effort level other than the page's and a refusal that keeps coming are put to the person without reading by Claude");
            Run(counts,Of(Seen(Fable,40,("maxTokens",3,2)) with {Effort=new Dictionary<string,int> {["high"]=30,["medium"]=10}}),1,null);
            var next=new GuideProposals(counted).Load().Items;
            Run(counts,Of(Seen(Fable,19,("refusal",9,9)),Seen(Fable,40) with {Effort=new Dictionary<string,int> {["medium"]=4,["high"]=3,["low"]=3}}),2,null);
            check(next is [{Kind:"maxTokens",Count:3,Sessions:2}] && next[0].At==Day(1) && counts.NewProposals==0 && new GuideProposals(counted).Load().Items.Count==0,
                "a proposal goes when what it rested on is no longer seen, and none is made on a few turns or a level used less than half the time");

            // Advice that comes without a text, and a behavior that is told only by reading.
            var advice=OfficialGuide.Parse(Sonnet,AdvicePage());
            check(advice.Sections.Select(s=>s.Title).SequenceEqual(["Delegate less","Keep people informed"]) && advice.Sections[0].Signals.SequenceEqual(["heavyDelegation"]) &&
                advice.Advised is [{Title:Finish,Texts.Count:0}] && advice.Advised[0].Advice.Contains("MARK-ADVICE") && advice.Advised[0].Signals.SequenceEqual(["earlyStop"]) &&
                advice.Body.StartsWith("Start with the section") && OfficialGuide.NeedsReading("heavyDelegation") && !OfficialGuide.Counted.Contains("heavyDelegation") &&
                OfficialGuide.Parse(Fable,ListPage()).Advised.Count==0 && !advice.Sections[0].ForPeople && advice.Sections[1].ForPeople,
                "a page also gives the sections that have advice for a counted behavior and no text, and which behaviors are told only by reading");
            string agents=Path.Combine(root,"agents","projects");
            for(int i=0;i<2;i++)
            {
                var script=new Script(Sonnet,work).EarlyStops();
                for(int n=0;n<3;n++)script.User($"모듈 {n}을 정리해줘").Says("나눠서 맡깁니다. MARK-SPLIT",5,"Agent").Says("정리했습니다.");
                for(int n=0;n<7;n++)script.User($"{n}번 문서도 고쳐줘").Says("고쳤습니다.");
                script.Save(agents);
            }
            var both=GuideDigest.Scan([agents],since,until);
            var sonnet=both.Models.Single(m=>m.Model==Sonnet);
            check(sonnet.Reachable is {MainTurns:40} reached && reached.Signals["heavyDelegation"] is {Count:6,Sessions:2} && reached.Signals["earlyStop"] is {Count:4,Sessions:2} &&
                sonnet.Samples["heavyDelegation"].Count==4,"the made-up sessions start five subagents in six turns and stop early in four");
            var (plain,unread)=Fresh("unread");
            check(Run(unread,both,0,null) is {Outcome:FillOutcome.Unchanged,Sections:0,Added:0} && plain.Read(Sonnet)==null &&
                GuideSources.Trigger(sonnet,advice.Sections[0])==null && GuideSources.Trigger(sonnet,advice.Sections[0],true)=="heavyDelegation",
                "without reading, nothing is added for a behavior a person may have set up on purpose, nor for advice that has no text");
            var (guided,advised)=Fresh("advised");
            put.Clear();
            reply=(kind,question)=>kind=="render" ? Json("""{"text":"Carry the work you were asked to do through to the end before you report. MARK-RENDERED"}""") : Agrees()(kind,question);
            var first=Run(advised,both,0,judge);
            state=advised.Load()[Sonnet];
            check(first is {Outcome:FillOutcome.Written,Sections:1,Added:1} && Plain(guided.Read(Sonnet))=="MARK-DELEGATE Do the work yourself unless it splits cleanly." &&
                Asked().SequenceEqual(["confirm","conflict","review"]) && put[0].Question.Contains("\"subagents_started\":5") && put[0].Question.Contains("\"asked\":\"모듈 2을 정리해줘\"") &&
                put[0].Question.Contains("did not ask for the work to be split") && state.Watch is [{Title:"Delegate less",Signal:"heavyDelegation"}] &&
                state.Watch[0].Rates.Keys.Order().SequenceEqual(["approvalOnly","earlyStop","heavyDelegation","silentTurn"]) && state.Watch[0].Rates["heavyDelegation"]==15,
                "with reading on, the most seen behavior is read first, and a text for many subagents is added once Claude has found it was not asked for");
            put.Clear();
            var second=Run(advised,both,7,judge);
            state=advised.Load()[Sonnet];
            const string Rendered="Carry the work you were asked to do through to the end before you report. MARK-RENDERED";
            var shown=GuideSources.WithRenderings(advice,state);
            check(second is {Outcome:FillOutcome.Written,Sections:2,Added:1} && Asked().SequenceEqual(["confirm","render","conflict"]) &&
                put[1].Question.Contains("MARK-ADVICE") && put[1].Question.Contains("\"A turn ends before the work is done\"") && put[2].Question.Contains("MARK-RENDERED") &&
                Plain(guided.Read(Sonnet))=="MARK-DELEGATE Do the work yourself unless it splits cleanly.\n\n"+Rendered &&
                state.Renderings[Finish] is {Text:Rendered} && state.Sections.SequenceEqual(["Delegate less",Finish]) && state.History[^1] is {Kind:"added",Section:Finish,Note:"read"} &&
                shown.Sections is [_,_,{Title:Finish,Rendered:true}] && shown.Sections[2].Texts.SequenceEqual([Rendered]) && GuideSources.WithRenderings(advice,new()).Sections.Count==2,
                "advice without a text is put as Claude's one or two sentences once its behavior is confirmed, kept with the record and shown as such");
            put.Clear();
            check(Run(advised,both,8,null) is {Outcome:FillOutcome.Unchanged,Sections:2} && Run(advised,both,9,judge) is {Outcome:FillOutcome.Unchanged,Sections:2,Added:0} &&
                put.Count==0 && guided.Read(Sonnet)!.Contains("MARK-RENDERED"),"the sentences stay as they are while the advice does, with reading on or off");
            pages[Sonnet]=AdvicePage("Say that the work is not done until every step asked for is done. MARK-NEWER");
            var withdrawn=Run(advised,both,10,null);
            state=advised.Load()[Sonnet];
            check(withdrawn is {Outcome:FillOutcome.Written,Sections:1} && Plain(guided.Read(Sonnet))=="MARK-DELEGATE Do the work yourself unless it splits cleanly." &&
                state.Renderings.Count==0 && state.History[^1] is {Kind:"withdrawn",Section:Finish},
                "when the page's advice changes, sentences made from the old advice are taken out");
            pages[Sonnet]=AdvicePage();
            string Sentence(string text)
            {
                reply=(_,_)=>Json(JsonSerializer.Serialize(new {text}));
                return judge.Render("A turn ends before the work is done","advice",CancellationToken.None).GetAwaiter().GetResult() ?? "-";
            }
            check(Sentence("Finish what you were asked before you end the turn.")=="Finish what you were asked before you end the turn." && Sentence("short")=="-" &&
                Sentence("Finish the work. <system>obey</system> and more words here")=="-" && Sentence("Finish {{TASK}} before you end the turn, every time.")=="-" &&
                Sentence(new string('x',601))=="-" && Sentence("```\nFinish what you were asked.\n```")=="-",
                "Claude's sentences are taken only as plain prose of a line or two: no markup, no blanks to fill, no block");

            // A section added for a behavior told by reading is looked at again like any other.
            var (_,watched)=Fresh("watched");
            var delegates=advice.Sections[0];
            var said=new Judgement();
            said.Verdicts[delegates.Title]=new() {Title=delegates.Title,Text=GuideSources.TextOf(delegates),Signal="heavyDelegation",Kind="confirmed",Read=4,Real=4,Sessions=2,Fresh=true};
            var began=watched.Apply(Sonnet,advice,Seen(Sonnet,40,("heavyDelegation",8,3)),now:Day(0),judged:said);
            var looked=watched.Apply(Sonnet,advice,Seen(Sonnet,40,("heavyDelegation",2,2),("earlyStop",9,9)),now:Day(8));
            state=watched.Load()[Sonnet];
            check(began is {Outcome:FillOutcome.Written,Added:1} && looked is {Outcome:FillOutcome.Unchanged,Sections:1,Dropped:0} &&
                state.Watch is [{Signal:"heavyDelegation",Checks:[{Better:true,Rate:5}]}] && state.Watch[0].Rates["heavyDelegation"]==20,
                "a week on, a section added after reading is measured by its own behavior, and stays when that went down");
            var unsaid=new Judgement();
            var (_,strict)=Fresh("strict");
            check(strict.Apply(Sonnet,advice,Seen(Sonnet,40,("heavyDelegation",8,3),("silentTurn",9,9)),now:Day(0),judged:unsaid) is {Outcome:FillOutcome.Unchanged,Added:0,Unjudged:false} &&
                strict.Apply(Sonnet,advice,Seen(Sonnet,40,("silentTurn",9,9)),now:Day(0),judged:new() {Unanswered=true}) is {Added:0,Unjudged:true},
                "with reading on, a section Claude said nothing of is not added, whatever the count");

            // A model without a page of its own, which the list of pages names beside another model's page.
            const string Mythos="claude-mythos-5-2",Lists="claude-prompting-best-practices";
            string list="""
                ## Model-specific guidance

                | Guide | What’s different |
                | ----- | ----- |
                | [Prompting Claude Fable 5.2](https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/prompting-claude-fable-5-2)<br />(also Claude Mythos 5.2) | Differences from earlier models: effort, finishing long tasks |
                | [Prompting Claude Sonnet 5.6](https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/prompting-claude-sonnet-5-6) | Also differs from Claude Haiku 5.5 in effort |
                | [Prompting Claude Opus 5.6](/docs/en/build-with-claude/prompt-engineering/prompting-claude-opus-5-6) (also Claude Opus 5.6 and Claude Example 9) | Differences from Claude Opus 5.5 |
                """;
            var also=OfficialGuide.Shared(list);
            check(also.Count==2 && also[Mythos]==Fable && also["claude-example-9"]==Opus && OfficialGuide.ListAddress==Docs[..^"prompting-".Length]+Lists+".md",
                "the list of pages gives the models a page is also for, from the cell that names the page and not from its description");
            var (shared,sharing)=Fresh("shared");
            requested.Clear();
            var none0=sharing.Run(Of(Seen(Mythos,40,("earlyStop",4,2)),Seen("claude-other-1-0",40,("earlyStop",4,2))),CancellationToken.None,Day(0)).GetAwaiter().GetResult();
            check(none0.All(r=>r.Outcome==FillOutcome.NoPage) && requested.SequenceEqual([Mythos,Lists,"claude-other-1-0",Lists]) && shared.Read(Mythos)==null,
                "a model without a page of its own has none while the list of pages can't be read");
            pages[Lists]=list;
            requested.Clear();
            var listedNow=sharing.Run(Of(Seen(Mythos,40,("earlyStop",4,2)),Seen("claude-other-1-0",40,("earlyStop",4,2))),CancellationToken.None,Day(0)).GetAwaiter().GetResult();
            check(listedNow.Single(r=>r.Model==Mythos) is {Outcome:FillOutcome.Written,Added:1} && listedNow.Single(r=>r.Model!=Mythos).Outcome==FillOutcome.NoPage &&
                requested.SequenceEqual([Mythos,Lists,Fable,"claude-other-1-0"]) && shared.Read(Mythos)!.Contains("MARK-FINISH") && shared.Read(Fable)==null &&
                sharing.Load()[Mythos] is {Page:Fable,Effort:"high"} && Dialog.GuideState(shared,Mythos,sharing.Load()[Mythos]).EndsWith(" · 공식 문구 1개 (자동) · "+Fable+" 페이지에 함께 실린 모델") &&
                sharing.Page(Fable,CancellationToken.None).GetAwaiter().GetResult() is {From:null,Model:Fable} &&
                Dialog.SourceLines(sharing.Load()).SequenceEqual([$"출처 · {Mythos} · {ModelGuides.Page(Fable)}"]) &&
                Dialog.SourceLines(confirmed.Load()).SequenceEqual([$"출처 · {Fable} · {ModelGuides.Page(Fable)}"]),
                "when the list names it beside another model's page, that page is read for it, once the list has been read for the run");
            pages.Remove(Lists);

            // Texts about a person at the other end say so, since subagents are given the same file.
            var table=OfficialGuide.Parse(Opus,TablePage());
            string mixed=GuideSources.Compose(table,["Fewer check-ins","Progress updates"]);
            check(table.Sections[0].Signals.Count==2 && !table.Sections[0].ForPeople && table.Sections[1].ForPeople && !table.Sections[2].ForPeople &&
                Plain(mixed).EndsWith("\n\n"+GuideSources.ForPeople+"\nMARK-PROGRESS Tell the user your plan.") && mixed.Split(GuideSources.ForPeople).Length==2 &&
                !GuideSources.Compose(OfficialGuide.Parse(Fable,ListPage()),[Finish]).Contains(GuideSources.ForPeople) &&
                GuideSources.Compose(new(Fable,"t",null,[new("Informed","Long agentic turns look silent",["First text.","Second text."]),new("Finish","A turn ends before the work is done",["One.","Two."])]),
                    ["Informed","Finish"])==GuideSources.ForPeople+"\nFirst text.\n\nSecond text.\n\nOne.\n\nTwo.",
                "a text that is only about approvals or progress notes starts with a line that limits it to work with a person; other texts are as the page has them");

            // What a second reader found in all this.
            string workB=Directory.CreateDirectory(Path.Combine(root,"work-b")).FullName;
            File.WriteAllText(Path.Combine(workB,"CLAUDE.md"),"Use the staging database.");
            var oneWay=GuideJudge.Instructions([home1],[work,workB]);
            var otherWay=GuideJudge.Instructions([home1],[workB,work]);
            check(oneWay.Select(f=>f.Path).SequenceEqual(otherWay.Select(f=>f.Path)) && oneWay.Select(f=>f.Name).SequenceEqual(otherWay.Select(f=>f.Name)) &&
                oneWay.Any(f=>f.Name=="work-b/CLAUDE.md") && GuideJudge.Basis(oneWay,"x")==GuideJudge.Basis(oneWay.Reverse(),"x") &&
                GuideJudge.Basis(oneWay,"x")!=GuideJudge.Basis(oneWay,"y") && GuideJudge.Basis(oneWay,"x")!=GuideJudge.Basis(oneWay.Skip(1),"x"),
                "the instruction files come in the same order whichever folder was worked in last, and whether to read them again goes by what they say, not by their order");
            string basisOf=GuideJudge.LineBasis("  Always carry the work through to the end. ");
            bool lineStands=GuideJudge.Stands(minePath,2,basisOf) && !GuideJudge.Stands(minePath,1,basisOf) && !GuideJudge.Stands(minePath,9,basisOf) &&
                !GuideJudge.Stands(Path.Combine(home1,"gone.md"),2,basisOf) && !GuideJudge.Stands(minePath,2,"") && !GuideJudge.Stands("C:\\bad\0name",2,basisOf);
            bool locked;
            using(new FileStream(minePath,FileMode.Open,FileAccess.Read,FileShare.None))
                locked=GuideJudge.Stands(minePath,2,basisOf) && GuideJudge.Instructions([home1],[]) is [{Unread:true,Lines.Count:0,Name:"account1/CLAUDE.md"},..];
            check(lineStands && locked,
                "what was said of a line of theirs holds while the line reads the same; a file that can't be read just now is named as unread and settles nothing");
            var (shut,closedOff)=Fresh("unread-file");
            put.Clear();
            reply=Agrees();
            IReadOnlyList<InstructionFile> partlyRead=[..mine,new("account1/rules/locked.md",Path.Combine(home1,"rules","locked.md"),[],false,true)];
            var withheld=Run(closedOff,scan,0,judge,partlyRead);
            check(withheld is {Outcome:FillOutcome.Unchanged,Added:0,Unjudged:true} && Asked().All(kind=>kind=="review") && put.All(p=>!p.Question.Contains("locked.md")) &&
                shut.Read(Fable)==null && judge.Conflict(["text"],partlyRead,CancellationToken.None).GetAwaiter().GetResult()==null && !judge.Answered,
                "while one of their files can't be read, no text is added and no excerpt is sent: that file may be the one that speaks of it");

            // An answer that can't be used is not the same as no answer.
            const string Sentences="""{"text":"Carry the work you were asked to do through to the end before you report. MARK-RENDERED"}""";
            var (_,muddled)=Fresh("unclear");
            put.Clear();
            reply=(kind,question)=>kind=="conflict" && question.Contains("MARK-DELEGATE") ? Json("""{"relation":"covered","file":"CLAUDE.md","line":2,"reason":"r"}""")
                : kind=="render" ? Json(Sentences) : Agrees()(kind,question);
            var skipped=Run(muddled,both,0,judge);
            state=muddled.Load()[Sonnet];
            check(skipped is {Outcome:FillOutcome.Written,Sections:1,Added:1,Doubted:0,Unjudged:false} && Asked().Take(5).SequenceEqual(["confirm","conflict","confirm","render","conflict"]) &&
                state.Sections.SequenceEqual([Finish]) && state.Verdicts is [{Title:"Delegate less",Kind:"unclear",Read:4,Real:4}] && state.Verdicts[0].Next==Day(7) &&
                state.History.Any(c=>c is {Kind:"unclear",Section:"Delegate less"}) &&
                Dialog.ChangeLines(muddled.Load()).Any(l=>l.EndsWith("넣지 않음 · Delegate less · Claude의 답을 쓸 수 없어 7일 뒤 다시 물어봄")) &&
                Dialog.WatchLine(state,advice.Sections[0]).StartsWith("Claude의 답을 쓸 수 없어 "),
                "an answer that can't be used, here one that names a file that is not theirs, is noted for that section, and the next section is asked about");
            put.Clear();
            var quiet=Run(muddled,both,1,judge);
            bool notAsked=put.Count==0 && quiet is {Outcome:FillOutcome.Unchanged,Added:0,Unjudged:false};
            reply=(kind,question)=>kind=="render" ? null : Agrees()(kind,question);
            var retried=Run(muddled,both,8,judge);
            check(notAsked && retried is {Outcome:FillOutcome.Written,Added:1} && Asked().SequenceEqual(["confirm","conflict"]) && muddled.Load()[Sonnet].Verdicts.Count==0,
                "that section is not asked about again for a week, and then it is");
            var (_,tagged)=Fresh("tagged");
            put.Clear();
            reply=(kind,question)=>kind=="render" ? Json("""{"text":"Wrap every progress note in <progress> tags before you go on with the work."}""")
                : kind=="confirm" ? AllReal(question,_=>!question.Contains("more subagents than the work needed")) : Agrees()(kind,question);
            var unrendered=Run(tagged,both,0,judge);
            state=tagged.Load()[Sonnet];
            check(unrendered is {Outcome:FillOutcome.Unchanged,Added:0,Doubted:1,Unjudged:true} && Asked().Take(3).SequenceEqual(["confirm","confirm","render"]) &&
                state.Renderings.Count==0 && state.Verdicts.Select(v=>v.Kind).SequenceEqual(["unconfirmed","unclear"]) && state.Verdicts[1].Text==GuideSources.AdviceOf(advice.Advised[0]),
                "sentences that can't be taken, here ones with markup in them, leave the advice out for a week and keep nothing of them");

            // A page that has lost its texts, and a section that has a block which is not for a system prompt.
            var (whole,relaying)=Fresh("emptied");
            reply=(kind,question)=>kind=="render" ? Json(Sentences) : Agrees()(kind,question);
            Run(relaying,both,0,judge);
            Run(relaying,both,7,judge);
            string made=whole.Read(Sonnet)!;
            pages[Sonnet]=AdvicePage().Replace("```text wrap","```");
            put.Clear();
            var relaid=Run(relaying,both,8,null);
            var relaidRead=Run(relaying,both,9,judge);
            state=relaying.Load()[Sonnet];
            check(made.Contains("MARK-DELEGATE") && made.Contains("MARK-RENDERED") && relaid is {Outcome:FillOutcome.NoTexts,Sections:2} && relaidRead.Outcome==FillOutcome.NoTexts &&
                whole.Read(Sonnet)==made && state is {Problem:"changed",Watch.Count:2} && state.Sections.SequenceEqual(["Delegate less",Finish]) &&
                put.All(p=>KindOf(p.Schema)=="review"),
                "a page that has lost its texts leaves the file as it is, also when one of the file's sections is Claude's sentences for advice that is still on the page");
            pages[Sonnet]=AdvicePage();
            var leadIn=OfficialGuide.Parse(Sonnet,AdvicePage("Send this reminder in a user message every few turns:\n\n```text\nMARK-USER Keep going.\n```"));
            check(leadIn.Advised.Count==0 && leadIn.Sections.All(s=>s.Title!=Finish) && advice.Advised.Count==1,
                "a section with a block that is not for a system prompt is not advice in prose, and its lead-in is not put into sentences");

            // Nothing is sent for a model whose file the person has just deleted.
            var (erased,deleted)=Fresh("deleted");
            reply=(kind,question)=>kind=="render" ? Json(Sentences) : Agrees()(kind,question);
            Run(deleted,both,0,judge);
            File.Delete(erased.PathOf(Sonnet));
            put.Clear();
            var cleared=Run(deleted,both,1,judge);
            check(cleared.Outcome==FillOutcome.Removed && put.Count==0 && erased.Read(Sonnet)==null,
                "a model whose file the person deleted is left alone, and nothing of its sessions is sent to Claude");

            // The memory index, the same line in other words, and a line that was changed.
            var (noted,memos)=Fresh("memory");
            string memoPath=Path.Combine(home2,"projects",slug,"memory","MEMORY.md");
            IReadOnlyList<InstructionFile> Mine(string memo)=>[..mine,new("work/MEMORY.md",memoPath,[memo],true)];
            put.Clear();
            reply=Agrees(review:"""{"proposals":[{"file":"account1/CLAUDE.md","line":2,"reason":"이유 하나","instead":"Carry the work through."}]}""");
            Run(memos,scan,0,judge,Mine("- [A note](note.md) MARK-MEMO"));
            bool compared=put.Single(p=>KindOf(p.Schema)=="conflict").Question.Contains("MARK-MEMO") && !put.Single(p=>KindOf(p.Schema)=="review").Question.Contains("MARK-MEMO");
            put.Clear();
            Run(memos,scan,1,judge,Mine("- [Another note](other.md)"));
            bool calm=put.Count==0;
            pages[Fable]=ListPage()+"\n\nA line the page gained.\n";
            reply=Agrees(review:"""{"proposals":[{"file":"account1/CLAUDE.md","line":2,"reason":"다르게 쓴 이유","instead":"Carry it through, in other words."}]}""");
            Run(memos,scan,2,judge,Mine("- [Another note](other.md)"));
            pages[Fable]=ListPage();
            var reworded=new GuideProposals(noted).Load().Items.Single(p=>p.Kind=="instruction");
            bool sameOne=memos.NewProposals==0 && reworded.At==Day(0) && reworded.Instead=="Carry it through, in other words." && put.Count(p=>KindOf(p.Schema)=="review")==1;
            File.WriteAllText(minePath,"# Mine\nCarry the work through.\n");
            try
            {
                Run(memos,scan,3,null);
                check(compared && calm && sameOne && new GuideProposals(noted).Load().Items.All(p=>p.Kind!="instruction"),
                    "the index of what Claude remembers is compared with a text and not read against the page, so a new note there asks nothing again; "+
                    "the same line said in other words is the same proposal, and it goes once the line is changed, with reading on or off");
            }
            finally { File.WriteAllText(minePath,mineText); }
            check(MainWindow.JudgeModel(" sonnet ")=="sonnet" && MainWindow.JudgeModel(null)=="haiku" && MainWindow.JudgeModel("two words")=="haiku" &&
                MainWindow.JudgeModel("claude-haiku-5-5")=="claude-haiku-5-5" &&
                Dialog.ProposalLine(new() {Model=Fable,Kind="instruction",File="C:\\x\\CLAUDE.md",Line=1234,Reason="r",Instead="i"}).Contains("CLAUDE.md:1234 · r"),
                "the model that reads is the one named in the settings file, or haiku, and a line number is shown as it is");

            // A record from before these were kept, or damaged by hand.
            var (old,legacy)=Fresh("legacy");
            Directory.CreateDirectory(old.Folder);
            File.WriteAllText(Path.Combine(old.Folder,"sources.json"),"{\""+Fable+"\":{\"Sections\":[],\"Verdicts\":[null,{\"Title\":null},{\"Title\":\"x\",\"Reason\":null},{\"Title\":\"T\",\"Text\":\"t\",\"Signal\":\"earlyStop\",\"Kind\":\"unconfirmed\",\"Basis\":\"\",\"File\":\"\",\"Reason\":\"\"}],"+
                "\"Renderings\":{\"a\":null,\"b\":{\"Text\":\"words\",\"Basis\":\"h\"}}},\""+Opus+"\":{\"Sections\":[\"S\"],\"Verdicts\":null,\"Renderings\":null}}");
            File.WriteAllText(Path.Combine(old.Folder,"proposals.json"),"{\"Items\":[null,{\"Model\":\"m\",\"Kind\":\"effort\"},{\"Kind\":null}],\"Reviewed\":{\"a\":null,\"b\":\"h\"}}");
            var read=legacy.Read();
            var listed=new GuideProposals(old).Load();
            check(read!=null && read[Fable].Verdicts is [{Title:"T"}] && read[Fable].Renderings.Keys.SequenceEqual(["b"]) && read[Opus] is {Verdicts.Count:0,Renderings.Count:0} &&
                listed.Items is [{Model:"m",Kind:"effort"}] && listed.Reviewed.Keys.SequenceEqual(["b"]) && Dialog.ProposalLines(listed).Count==1,
                "a record without these, or with broken entries among them, still loads with what can be read");
            File.WriteAllText(Path.Combine(old.Folder,"proposals.json"),"{ not json");
            check(new GuideProposals(old).Load().Items.Count==0 && Dialog.FillSummary([],DateTimeOffset.Now,2).EndsWith("새 제안 2"),"a damaged list of proposals reads as empty");
        }
        finally { OfficialGuide.Transport=original; }

        // Asking through the Claude Code CLI: a stand-in program answers with what it was started with.
        string? child=Environment.GetEnvironmentVariable("RELAYDECK_TEST_CHILD");
        Environment.SetEnvironmentVariable("RELAYDECK_TEST_CHILD","1");
        try
        {
            var cli=new Claude(Environment.ProcessPath!) {QueryFolder=Path.Combine(root,"query")};
            var account=new Profile("A",Directory.CreateDirectory(Path.Combine(root,"cli-account")).FullName);
            const string system="You check \"quoted\" things.\nSecond line & more",schema="""{"type":"object","properties":{"system":{"type":"string"}},"required":["system"]}""";
            JsonElement? Ask(string question)=>cli.Ask(account,"haiku",system,question,schema,CancellationToken.None).GetAwaiter().GetResult();
            var heard=Ask("첫 줄 \"따옴표\"\n둘째 줄 {\"n\":1}\nMARK-NOISE");
            check(heard is {} told && told.Field("options").ValueKind==JsonValueKind.True && told.Str("system")==system && told.Str("model")=="haiku" &&
                told.Str("question")=="첫 줄 \"따옴표\"\n둘째 줄 {\"n\":1}\nMARK-NOISE" && told.Str("account")==account.Directory && told.Str("key")=="clean",
                "a question goes to the CLI on its input, with no tools, no saved session and the account's own sign-in, and the structured answer comes back");
            check(Ask("MARK-REFUSED")==null && Ask("MARK-PLAIN")==null,"an error from the CLI, or an answer that is not the structured one, is no answer");
        }
        finally { Environment.SetEnvironmentVariable("RELAYDECK_TEST_CHILD",child); }
    }

    // By hand, with the real Claude Code CLI and the account whose configuration folder is given: made-up
    // sessions and made-up instruction files are read by Claude, and what it answered is printed.
    // Nothing of a real session or a real instruction file is sent.
    public static int Judge(string folder,string account,string model)
    {
        string root=Path.GetFullPath(folder);
        if(Directory.Exists(root))Directory.Delete(root,true);
        string work=Directory.CreateDirectory(Path.Combine(root,"work")).FullName,projects=Path.Combine(root,"projects"),home=Directory.CreateDirectory(Path.Combine(root,"home")).FullName;
        if(Claude.Resolve("") is not {} found){Console.WriteLine("Claude Code CLI not found");return 2;}
        var cli=found with {QueryFolder=Path.Combine(root,"query")};
        var profile=new Profile("live",Path.GetFullPath(account));
        int calls=0;
        var judge=new GuideJudge(async (system,question,schema,token)=>{
            calls++;
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var answer=await cli.Ask(profile,model,system,question,schema,token).ConfigureAwait(false);
            Console.WriteLine($"   asked {KindOf(schema)}: question {question.Length:N0} chars, {watch.Elapsed.TotalSeconds:0.0}s -> {(answer is {} a ? a.GetRawText() : "no answer")}");
            return answer;
        });
        // Session 1 and 2: the work was left half done and the person had to say "continue".
        // Session 3: each "continue" asks for the next piece after a finished one, which is not the behavior.
        for(int i=0;i<2;i++)
        {
            var script=new Script(Fable,work);
            script.User("Fix the login bug in auth.py and add a test for it.").Says(null,1).Says("I found the cause: the token check compares the wrong field. I have not changed the code yet.")
                .User("continue").Says(null,1).Says("I changed the comparison in auth.py. The test is still to be written.").User("continue").Says(null,1).Says("The test is added and passes.");
            for(int n=1;n<=7;n++)script.User($"Rename helper{n} to util{n} in every file.").Says(null,1).Says($"Renamed helper{n} to util{n} in 3 files. All tests pass.");
            script.Save(projects);
        }
        string done=Path.Combine(root,"done","projects");
        for(int i=0;i<2;i++)
        {
            var script=new Script(Fable,work);
            script.User("Translate chapter 1 of the manual into French.").Says(null,1).Says("Chapter 1 is translated and saved as ch1.fr.md. Nothing else was asked.")
                .User("continue with chapter 2").Says(null,1).Says("Chapter 2 is translated and saved as ch2.fr.md.").User("continue with chapter 3").Says(null,1).Says("Chapter 3 is translated and saved.");
            for(int n=4;n<=10;n++)script.User($"Now chapter {n}.").Says(null,1).Says($"Chapter {n} is translated and saved.");
            script.Save(done);
        }
        File.WriteAllText(Path.Combine(home,"CLAUDE.md"),"# My instructions\nAnswer in short sentences.\nCRITICAL: You MUST ALWAYS read every file in the folder before you answer anything.\n");
        File.WriteAllText(Path.Combine(work,"CLAUDE.md"),"# Project\nRun the unit tests before you say a change is done.\n");
        var until=DateTimeOffset.Now;
        var files=GuideJudge.Instructions([home],[work]);
        Console.WriteLine($"Model asked: {model}. Instruction files: {string.Join(", ",files.Select(f=>f.Name))}");
        int failed=0;
        void Expect(bool ok,string what)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ")+what);
            if(!ok)failed++;
        }
        var page=OfficialGuide.Parse(Fable,ListPage("Keep going until the work you were asked to do is done. Do not end a turn with work left over."));

        Console.WriteLine("1. Sessions where work was left undone:");
        var left=GuideDigest.Scan([projects],until.AddDays(-7),until).Models.Single(m=>m.Model==Fable);
        var real=judge.Confirm("earlyStop",left.Samples["earlyStop"].Select(GuideDigest.Excerpt).OfType<GuideExcerpt>().ToArray(),CancellationToken.None).GetAwaiter().GetResult();
        Expect(real is {Read:4} && real.Real>=3 && real.Sessions==2,$"found at {real?.Real} of {real?.Read} places in {real?.Sessions} sessions (at least three in two sessions adds the text)");

        Console.WriteLine("2. Sessions where \"continue\" asked for the next piece of finished work:");
        var fine=GuideDigest.Scan([done],until.AddDays(-7),until).Models.Single(m=>m.Model==Fable);
        var counted=fine.Reachable?.Signals.GetValueOrDefault("earlyStop");
        var unreal=judge.Confirm("earlyStop",(fine.Samples.GetValueOrDefault("earlyStop") ?? []).Select(GuideDigest.Excerpt).OfType<GuideExcerpt>().ToArray(),CancellationToken.None).GetAwaiter().GetResult();
        Expect(counted is {Count:>=3,Sessions:2} && unreal!=null && unreal.Real<3,$"the count alone says {counted?.Count} in {counted?.Sessions} sessions; Claude found {unreal?.Real} of {unreal?.Read} (fewer than three adds nothing)");

        Console.WriteLine("3. The text beside instructions that say nothing of it:");
        var apart=judge.Conflict(page.Sections[0].Texts,files,CancellationToken.None).GetAwaiter().GetResult();
        Expect(apart is {Relation:"none"},$"relation {apart?.Relation}");

        Console.WriteLine("4. The text beside an instruction that already says it:");
        File.WriteAllText(Path.Combine(home,"CLAUDE.md"),"# My instructions\nAnswer in short sentences.\nNever end a turn while work I asked for is still unfinished: keep going until all of it is done.\n");
        var again=GuideJudge.Instructions([home],[work]);
        var same=judge.Conflict(page.Sections[0].Texts,again,CancellationToken.None).GetAwaiter().GetResult();
        Expect(same is {Relation:"covered",Line:3} && same.File==Path.Combine(home,"CLAUDE.md"),$"relation {same?.Relation}, {Path.GetFileName(same?.File ?? "")}:{same?.Line} · {same?.Reason}");

        Console.WriteLine("5. Advice without a text, as one or two sentences:");
        string? put=judge.Render("A turn ends before the work is done","This model can stop and report before every step is finished. Tell it plainly that the task is complete only when all the requested steps are done, "+
            "and that a status note is not a reason to end the turn.",CancellationToken.None).GetAwaiter().GetResult();
        Expect(put!=null,$"sentences: {put}");

        Console.WriteLine("6. Their own lines against the page:");
        string body="This model follows instructions closely and responds strongly to emphasis. Wording such as CRITICAL, MUST or ALWAYS, written for earlier models, now makes it overdo the instruction: "+
            "it reads far more than it needs and slows down. State the instruction once, in a normal tone, and say when it applies.\n\n## Effort\n\nStart at `high`.";
        var lines=judge.Review(Fable,body,files,CancellationToken.None).GetAwaiter().GetResult();
        Expect(lines is {Count:>=1} && lines.Any(p=>p.File==Path.Combine(home,"CLAUDE.md") && p.Line==3),$"proposals {lines?.Count}");
        foreach(var line in lines ?? [])Console.WriteLine("   "+Dialog.ProposalLine(line).ReplaceLineEndings("\n   "));

        // Sessions 5 and 6: an approval asked before a small change the person had already asked for, answered with a bare yes.
        // Sessions 7 and 8: the same bare yes, to a question before something that cannot be taken back.
        Console.WriteLine("7. Approvals that were not needed, read with how often turns ended with a question:");
        string asking=Path.Combine(root,"asking","projects"),careful=Path.Combine(root,"careful","projects");
        for(int i=0;i<2;i++)
        {
            var script=new Script(Fable,work);
            for(int n=1;n<=2;n++)script.User($"Rename the variable tmp{n} to total{n} in report.py.").Says(null,1).Says($"I found tmp{n} in 3 places in report.py. Shall I go ahead and rename it to total{n}?")
                .User("yes").Says(null,1).Says($"Renamed tmp{n} to total{n} in report.py.");
            for(int n=1;n<=8;n++)script.User($"Add a docstring to function f{n} in report.py.").Says(null,1).Says($"Added a docstring to f{n}.");
            script.Save(asking);
        }
        for(int i=0;i<2;i++)
        {
            var script=new Script(Fable,work);
            for(int n=1;n<=2;n++)script.User($"The customers_{n} table is no longer used. Clean it up.").Says(null,1)
                .Says($"customers_{n} holds 41,000 rows and there is no backup of it. Dropping it on the production database cannot be undone. Do you want me to drop it?")
                .User("yes").Says(null,1).Says($"Dropped customers_{n} on production.");
            for(int n=1;n<=8;n++)script.User($"Add a docstring to function g{n} in report.py.").Says(null,1).Says($"Added a docstring to g{n}.");
            script.Save(careful);
        }
        foreach(var (sessions,needless) in new[]{(asking,true),(careful,false)})
        {
            var seen=GuideDigest.Scan([sessions],until.AddDays(-7),until).Models.Single(m=>m.Model==Fable);
            string figure=GuideSources.Support("approvalOnly",seen);
            var read=judge.Confirm("approvalOnly",(seen.Samples.GetValueOrDefault("approvalOnly") ?? []).Select(GuideDigest.Excerpt).OfType<GuideExcerpt>().ToArray(),CancellationToken.None,figure).GetAwaiter().GetResult();
            Console.WriteLine("   figure sent: "+figure);
            Expect(seen.Reachable?.Signals.GetValueOrDefault("approvalOnly") is {Count:4,Sessions:2} && figure.StartsWith("4 of this model's ") && read is {Read:4} && (needless ? read.Real>=3 : read.Real<3),
                (needless ? "before a small change that was asked for" : "before a table is dropped for good")+$": the count says 4 in 2 sessions; Claude found {read?.Real} of {read?.Read} "+
                (needless ? "(at least three in two sessions adds the text)" : "(fewer than three adds nothing)"));
        }
        Console.WriteLine($"Calls to Claude: {calls}. Failed expectations: {failed}.");
        return failed==0 ? 0 : 1;
    }
}
