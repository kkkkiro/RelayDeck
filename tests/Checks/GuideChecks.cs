using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using RelayDeck;

// Model guides: file lookup, hook replies, the loopback receiver and the transcript digest.
// Every transcript and guide here is made up for the check.
internal static class GuideChecks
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
        check(Added(Spawn("a1",new {prompt="Already has <model-guide model=\"x\"> inside",model="haiku"}))==null &&
            guides.Reply(Call("a1",Fable,"Agent",new {prompt="nested",model="haiku"},agent:"agent-1")).Json=="{}" &&
            guides.Reply(Call("a1",Fable,"Task",new {prompt="other tool",model="haiku"})).Json=="{}",
            "a prompt is not given a guide twice, and only the main session's Agent calls are rewritten");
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
        check(hooks.EnumerateObject().Select(p=>p.Name).SequenceEqual(["PreToolUse","PreCompact"]) && tool.Str("matcher")=="*" &&
            tool.Field("hooks").GetArrayLength()==1 && tool.Field("hooks")[0].Str("type")=="http" && tool.Field("hooks")[0].Str("url")==url &&
            tool.Field("hooks")[0].Field("timeout").GetInt32()==3 && compact.Field("matcher").ValueKind==JsonValueKind.Undefined &&
            compact.Field("hooks")[0].Str("url")==url && compact.Field("hooks")[0].Str("type")=="http",
            "guide-only launch settings hold the two HTTP hooks with a short timeout");
        var channel=Guid.NewGuid();
        const string exe=@"C:\Program Files\RelayDeck\RelayDeck.exe";
        string plain=RelaySignal.Settings(channel,exe);
        using var merged=JsonDocument.Parse(RelaySignal.Settings(channel,exe,url));
        using var relay=JsonDocument.Parse(plain);
        var both=merged.RootElement.Field("hooks");
        string[] events=["SessionStart","UserPromptSubmit","PostModelSwitch","Stop","StopFailure"];
        check(relay.RootElement.Field("hooks").EnumerateObject().Select(p=>p.Name).SequenceEqual(events) && !plain.Contains("http") &&
            both.EnumerateObject().Select(p=>p.Name).SequenceEqual([..events,"PreToolUse","PreCompact"]) &&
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
        File.WriteAllText(second,"{\"type\":\"user\",\"big\":\""+new string('q',8_100_000)+"\"}\n"+User("hello")+"\r\n"+Says(Haiku,"hi","end_turn","medium"));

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
            lines[3]=="전체 턴 100개당  사용자 중단 20 (1회) · 거절 40 (2회) · 출력 한도 20 (1회)" && lines.Length==4 &&
            Dialog.DigestLines(opus).Last()=="관찰된 신호 없음","the seven-day summary shown in the guide window");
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
            check(manifest.RootElement.Str("name")=="relaydeck-model-guides" && events.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(["PreCompact","PreToolUse"]) &&
                tool.Str("matcher")=="*" && tool.Field("hooks")[0].Str("type")=="http" && tool.Field("hooks")[0].Str("url")==first &&
                events.Field("PreCompact")[0].Field("hooks")[0].Str("url")==first && ModelGuides.PluginUrl(plugin)==first,
                "the Desktop plugin folder carries the same two hooks and remembers the receiver address");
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
    static ModelDigest Seen(string model,int mainTurns=40,params (string Signal,int Count,int Sessions)[] signals)=>
        new(model,5,0,mainTurns,mainTurns,mainTurns,mainTurns*3,new Dictionary<string,int> {["medium"]=mainTurns},
            signals.ToDictionary(s=>s.Signal,s=>new GuideSignal(s.Count,s.Sessions,100d*s.Count/Math.Max(1,mainTurns))));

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
            var filled=sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",3,2)));
            var origin=sources.Load()[Fable];
            check(filled is {Outcome:FillOutcome.Written,Sections:1} && guides.Read(Fable)=="# Finishing\nKeep going until the work is done. MARK-FINISH" && File.ReadAllText(file).Contains("# Finishing\r\nKeep") &&
                origin.Sections.SequenceEqual(["Finish the task"]) && !origin.Manual && origin.Checked!=null && sources.Owner(Fable,origin)==GuideOwner.RelayDeck,
                "a behavior seen in the sessions puts that section's official text in the model's file");
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddHours(-3));
            var stamp=File.GetLastWriteTimeUtc(file);
            check(sources.Apply(Fable,list,Seen(Fable)).Outcome==FillOutcome.Unchanged && File.GetLastWriteTimeUtc(file)==stamp &&
                sources.Load()[Fable].Sections.Count==1,"a text stays after its behavior stops showing, and an unchanged file is not rewritten");
            check(sources.Apply(Fable,list,Seen(Fable,40,("silentTurn",4,3))) is {Outcome:FillOutcome.Written,Sections:2} &&
                guides.Read(Fable)!.ReplaceLineEndings("\n")=="# Finishing\nKeep going until the work is done. MARK-FINISH\n\nMARK-UPDATES Say in a line what you are about to do.",
                "a newly seen behavior adds its section in page order");
            check(sources.Apply(Fable,OfficialGuide.Parse(Fable,ListPage("Carry on to the end. MARK-REVISED")),Seen(Fable)).Outcome==FillOutcome.Written &&
                guides.Read(Fable)!.Contains("MARK-REVISED") && !guides.Read(Fable)!.Contains("MARK-FINISH"),"a text the page changed is replaced in a file RelayDeck filled");
            File.AppendAllText(file,"My own line. MARK-MINE\r\n");
            check(sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9))).Outcome==FillOutcome.Kept && guides.Read(Fable)!.Contains("MARK-MINE") &&
                guides.Read(Fable)!.Contains("MARK-REVISED") && sources.Owner(Fable,sources.Load()[Fable])==GuideOwner.Person &&
                sources.Apply(Fable,list,null,picked:["Keep people informed"]).Outcome==FillOutcome.Kept && guides.Read(Fable)!.Contains("MARK-MINE"),
                "a file a person changed is left alone, by the automatic fill and by a choice of sections alike");
            check(sources.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9)),picked:["Keep people informed"],replace:true) is {Outcome:FillOutcome.Written,Sections:1} &&
                guides.Read(Fable)=="MARK-UPDATES Say in a line what you are about to do." && sources.Load()[Fable].Manual &&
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
            bool first=remover.Apply(Fable,list,often) is {Outcome:FillOutcome.Written,Sections:2};
            File.Delete(gone.PathOf(Fable));
            var after=remover.Apply(Fable,list,often);
            check(first && after is {Outcome:FillOutcome.Removed,Sections:0} && !File.Exists(gone.PathOf(Fable)) &&
                remover.Load()[Fable] is {Manual:true,Sections.Count:0} && remover.Apply(Fable,list,often).Outcome==FillOutcome.Unchanged && !File.Exists(gone.PathOf(Fable)) &&
                Dialog.GuideState(gone,Fable,remover.Load()[Fable])=="파일 없음 · 넣지 않음 · 고른 문구 없음" &&
                Dialog.FillSummary([after],new DateTimeOffset(2026,12,25,9,5,0,DateTimeOffset.Now.Offset))=="12/25 09:05 확인 · 모델 1개 · 지운 파일이라 다시 채우지 않음 1",
                "a filled file a person deleted is not filled again, and the window says why");
            check(remover.Apply(Fable,list,often,picked:["Keep people informed"]) is {Outcome:FillOutcome.Written,Sections:1} && gone.Read(Fable)!.Contains("MARK-UPDATES") &&
                remover.Apply(Fable,list,often,automatic:true) is {Outcome:FillOutcome.Written,Sections:2} && !remover.Load()[Fable].Manual,
                "picking sections, or going back to automatic, fills a deleted file again");
            File.WriteAllText(gone.PathOf(Fable),"  \r\n");
            check(remover.Apply(Fable,list,often).Outcome==FillOutcome.Removed && remover.Apply(Fable,list,often).Outcome==FillOutcome.Unchanged &&
                gone.Read(Fable)==null,"emptying a filled file counts the same as deleting it");

            // The file was written but its record was not: the next run takes the file as its own again.
            var torn=new ModelGuides(Path.Combine(root,"torn"));
            var mender=new GuideSources(torn);
            mender.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9)));
            string record=Path.Combine(torn.Folder,"sources.json"),before=File.ReadAllText(record);
            mender.Apply(Fable,list,Seen(Fable,40,("earlyStop",9,9),("silentTurn",9,9)));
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
                results["claude-old-1-0"]==FillOutcome.NoPage && !results.ContainsKey(Haiku) && seen.Count==4 &&
                run.Read(Fable)!.Contains("MARK-FINISH") && run.Read(Opus)=="MARK-PROGRESS Tell the user your plan." && run.Read(Sonnet)==null && run.Read(Haiku)==null &&
                state[Sonnet].Problem=="unreachable" && state["claude-old-1-0"].Problem=="missing" && state[Opus].Effort=="medium" && state[Fable].Problem=="",
                "one run fills every model that had sessions of its own; a model without a page or with a failed download is noted and the rest go on");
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

    // Optional desktop check (relay-smoke guides): the guide window, a fill and the section picker, driven as a
    // person would. The official pages are the made-up ones above, so nothing is asked of the network.
    public static int Window(System.Windows.Application app,Preferences opts,string root,string report)
    {
        opts.Executable="";
        opts.ApplyModelGuides=true;
        int tick=0;
        string At()=>DateTimeOffset.UtcNow.AddHours(-2).AddSeconds(tick++).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        string User(string text)=>JsonSerializer.Serialize(new {type="user",timestamp=At(),origin=new {kind="human"},message=new {role="user",content=text}});
        string Says(string model,string text,string effort)=>JsonSerializer.Serialize(new {type="assistant",timestamp=At(),effort,
            message=new {model,stop_reason="end_turn",content=new object[]{new {type="text",text}}}});
        // Fable stopped early twice in each of two sessions. Opus has one session with nothing to see.
        string projects=Directory.CreateDirectory(Path.Combine(opts.Profiles[0].Directory,"projects","C--work")).FullName;
        for(int i=0;i<2;i++)
            File.WriteAllLines(Path.Combine(projects,Guid.NewGuid()+".jsonl"),[User("작업해줘"),Says(Fable,"끝났습니다.","medium"),
                User("계속"),Says(Fable,"더 했습니다.","medium"),User("계속"),Says(Fable,"모두 끝났습니다.","medium")]);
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
        var window=new MainWindow(opts,true,root){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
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
                    if(!Texts(guide).Any(t=>t.StartsWith("켜짐 · ")) || State(guide,Fable)!="파일 없음 · 넣지 않음" ||
                        !Texts(guide).Contains("자동 채우기 꺼짐 · 이 버튼을 누를 때만 공식 가이드를 가져옵니다.") || asked.Count!=0)
                        throw new Exception("guide window before a fill: "+string.Join(" / ",Texts(guide).Take(14))+" / asked "+asked.Count);
                    var fill=Named(guide,"공식 가이드에서 지금 채우기");
                    fill.RaiseEvent(click);
                    await Wait(()=>fill.IsEnabled && Texts(guide).Any(t=>t.EndsWith("모델 2개 · 파일을 채우거나 고침 1 · 바뀐 것 없음 1")),"fill");
                    if(guides.Read(Fable)?.Contains("MARK-FINISH")!=true || guides.Read(Fable)!.Contains("MARK-UPDATES") || guides.Read(Opus)!=null ||
                        !State(guide,Fable).EndsWith(" · 공식 문구 1개 (자동)") || State(guide,Opus)!="파일 없음 · 넣지 않음 · 관찰된 행동에 맞는 공식 문구 없음" ||
                        !Texts(guide).Contains("effort  medium 100%  |  공식 가이드 시작값 high") || !Texts(guide).Contains("effort  high 100%  |  공식 가이드 시작값 medium") ||
                        !asked.Order().SequenceEqual(["GET "+Docs+Fable+".md","GET "+Docs+Opus+".md"]))
                        throw new Exception("fill from the official pages: "+string.Join(" / ",asked));
                    Capture(guide,"model-guides.png");

                    await Pick(guide,Fable,async picker=>{
                        // The consent box is in the picker from the start, hidden.
                        await Wait(()=>RelaySmoke.Find<System.Windows.Controls.CheckBox>(picker).Any(b=>b.IsVisible),"official texts in the picker");
                        var boxes=RelaySmoke.Find<System.Windows.Controls.CheckBox>(picker).Where(b=>b.IsVisible).ToArray();
                        var shown=Texts(picker);
                        if(!boxes.Select(b=>b.Content as string).SequenceEqual(["Finish the task","Keep people informed"]) ||
                            boxes[0].IsChecked!=true || boxes[1].IsChecked!=false ||
                            !shown.Any(t=>t.StartsWith("A turn ends before the work is done\n최근 7일 · 일찍 멈춤 4회(세션 2개)")) ||
                            !shown.Any(t=>t.StartsWith("Long agentic turns look silent\n최근 7일 · 말 없는 긴 작업 0회")) ||
                            !shown.Any(t=>t.Contains("시작점으로 드는 effort는 high")) ||
                            !RelaySmoke.Find<System.Windows.Controls.TextBox>(picker).Select(t=>t.Text).SequenceEqual([
                                "# Finishing\nKeep going until the work is done. MARK-FINISH","MARK-UPDATES Say in a line what you are about to do."]))
                            throw new Exception("picker contents: "+string.Join(" / ",shown));
                        Capture(picker,"guide-picker.png");
                        boxes[0].IsChecked=false;
                        boxes[1].IsChecked=true;
                        Named(picker,"적용").RaiseEvent(click);
                    });
                    if(guides.Read(Fable)!="MARK-UPDATES Say in a line what you are about to do." || !State(guide,Fable).EndsWith(" · 공식 문구 1개 (직접 고름)"))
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
                    if(guides.Read(Fable)?.Contains("MARK-FINISH")!=true || guides.Read(Fable)!.Contains("MARK-MINE") || guides.Read(Fable)!.Contains("MARK-UPDATES") ||
                        !State(guide,Fable).EndsWith(" · 공식 문구 1개 (자동)"))throw new Exception("back to the automatic choice: "+State(guide,Fable));

                    await Pick(guide,Haiku,async picker=>{
                        await Wait(()=>Texts(picker).Contains("이 모델의 공식 프롬프트 가이드 페이지가 없습니다."),"a model without a page");
                        if(Named(picker,"적용").IsEnabled || Named(picker,"자동 선택으로").IsEnabled || guides.Read(Haiku)!=null)
                            throw new Exception("nothing can be applied for a model without a page");
                        picker.DialogResult=false;
                    });
                    Named(guide,"닫기").RaiseEvent(click);
                }
                var driving=Drive();
                Dialog.ShowModelGuides(window,window,true);
                await driving;
                File.WriteAllText(report,"Guide window, fill from official pages, section picker, consent before replacing a hand-edited file\nPASS\n");
                app.Shutdown(0);
            }
            catch(Exception e){File.WriteAllText(report,e.ToString());app.Shutdown(1);}
            finally { OfficialGuide.Transport=original; }
        };
        return app.Run(window);
    }

    // By hand, against the real documentation site: reads the transcripts under the given projects folders,
    // fills guide files under <folder>\ModelGuides and prints what was chosen. Numbers and section titles only.
    public static int Fill(string folder,string[] projects)
    {
        var guides=new ModelGuides(Path.GetFullPath(folder));
        var sources=new GuideSources(guides);
        var until=DateTimeOffset.Now;
        var digest=GuideDigest.Scan(projects,until.AddDays(-7),until,CancellationToken.None);
        Console.WriteLine($"Transcripts {digest.Transcripts}, {digest.Bytes/1048576d:N0} MB, models {digest.Models.Count}");
        var results=sources.Run(digest,CancellationToken.None).GetAwaiter().GetResult();
        var state=sources.Load();
        foreach(var result in results)
        {
            var model=digest.Models.FirstOrDefault(m=>m.Model==result.Model);
            Console.WriteLine($"{result.Model}: {result.Outcome}, sections {result.Sections}, effort {state[result.Model].Effort ?? "-"}, main turns {model?.MainTurns ?? 0}, "+
                $"file {(guides.Read(result.Model)?.Length ?? 0)} chars");
            if(result.Outcome is FillOutcome.NoPage or FillOutcome.Failed)continue;
            var page=sources.Page(result.Model,CancellationToken.None).GetAwaiter().GetResult()!;
            foreach(var section in page.Sections)
                Console.WriteLine($"   {(state[result.Model].Sections.Contains(section.Title) ? "[x]" : "[ ]")} {section.Title} | texts {section.Texts.Count} ({section.Texts.Sum(t=>t.Length)} chars) | "+
                    (section.Signals.Count==0 ? "no counted behavior" : string.Join(", ",section.Signals.Select(s=>
                        s+" "+(model?.Signals.GetValueOrDefault(s) is {} seen ? $"{seen.Count} in {seen.Sessions} sessions" : "0")))));
        }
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
