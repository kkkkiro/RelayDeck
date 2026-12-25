using System.Text.Json;
using System.Text.RegularExpressions;

namespace RelayDeck;

internal sealed record GuideSignal(int Count,int Sessions,double? Per100);
// A place to read for a behavior: where its turn begins in a transcript.
// Request: where the request before the turn is, when the turn itself was started by a word such as "continue". -1 when it was not.
internal sealed record GuideSample(string File,long Offset,int Session,long Request=-1);
// What was said around one counted behavior, cut short: the request, how the turn ended, and what the person said next.
// Sent: "typed" when a person typed the request, "other" when another session, program or task sent it.
// Entry: how the session was started, as its record names it (sdk-cli: by another program).
internal sealed record GuideExcerpt(int Session,string Asked,string Said,string Next,int Tools,int Agents,int Silent,string Before="",string Sent="",string Entry="");
internal sealed record ModelDigest(string Model,int Sessions,int SubagentRuns,int Turns,int MainTurns,int TypedTurns,int Rows,
    IReadOnlyDictionary<string,int> Effort,IReadOnlyDictionary<string,GuideSignal> Signals)
{
    // The main turns a guide could reach, with their main-session behaviors: those that ended after their session had
    // used a tool, since a guide is handed over at a tool call. Null when there were none. A text is added for what
    // is seen here, so that it is measured against the same kind of turn afterwards.
    public ModelDigest? Reachable { get; init; }
    // The main turns that ended after this model's guide was handed to their session at or after a time, which
    // may be before the period. Null when there were none. What a guide text does can only be read from the turns
    // that were handed it: the others never saw it. The second and third times narrow them to the turns that began
    // from one time up to another, for whoever adds up the turns of several readings without counting one twice.
    public Func<DateTimeOffset,DateTimeOffset,DateTimeOffset,ModelDigest?>? Given { get; init; }
    public ModelDigest? GuidedSince(DateTimeOffset from)=>Given?.Invoke(from,DateTimeOffset.MinValue,DateTimeOffset.MaxValue);
    public ModelDigest? GuidedSince(DateTimeOffset from,DateTimeOffset began,DateTimeOffset before)=>Given?.Invoke(from,began,before);
    public ModelDigest? Guided=>GuidedSince(DateTimeOffset.MinValue);
    // Up to when the sessions were read.
    public DateTimeOffset Until { get; init; }
    // On what Given hands out: the sessions each behavior showed in, as short keys that say nothing of what the
    // sessions were. One reading numbers its sessions afresh, so this is what tells them apart across readings.
    public IReadOnlyDictionary<string,IReadOnlyList<string>>? Marked { get; init; }
    // Where each main-session behavior was counted among the turns a guide could reach: the newest sessions
    // first, at most two places a session. See GuideDigest for what these may be used for.
    public IReadOnlyDictionary<string,IReadOnlyList<GuideSample>> Samples { get; init; }=new Dictionary<string,IReadOnlyList<GuideSample>>();
}

// How each model's sessions behaved over a period, read from the Claude Code transcripts on this PC.
// The counts are heuristics that say where to look, and they are numbers only: no text, path or session ID.
// The places to read (Samples, Folders) and what Excerpt returns do carry paths and words. They are held in
// memory for one run and used only when a person has turned on reading by Claude before a text is added.
internal sealed record GuideDigest(DateTimeOffset Since,DateTimeOffset Until,int Transcripts,long Bytes,
    IReadOnlyList<ModelDigest> Models,IReadOnlyDictionary<string,IReadOnlyDictionary<string,int>> Aliases)
{
    // The folders the main sessions of the period worked in, newest first.
    public IReadOnlyList<string> Folders { get; init; }=[];
    const int MaxLine=8_000_000; // longer rows are tool output or request bodies
    const int MaxSamples=12,MaxFolders=12;
    // interruptedByProgram: those of the interruptions that came in a session another program started (sdk-cli),
    // where it is mostly that program cancelling its own run and not a person stopping Claude.
    internal static readonly string[] Names=["earlyStop","approvalOnly","questionEnd","silentTurn","heavyDelegation",
        "interrupted","interruptedByProgram","refusal","maxTokens"];
    // These describe what the person at the keyboard saw, so a subagent's own transcript doesn't count toward them.
    internal static bool MainOnly(string signal)=>signal is "earlyStop" or "approvalOnly" or "questionEnd" or "silentTurn" or "heavyDelegation";

    static readonly Regex Continue=new(@"^(계속|이어서|마저|진행|ㄱㄱ|고고|continue|go on|keep going|carry on|proceed|resume|next)",RegexOptions.IgnoreCase);
    static readonly Regex Yes=new(@"^(네|넵|예|응|ㅇㅇ|ㅇㅋ|어|그래|좋아|해|해줘|진행|진행해|진행해줘|승인|확인|ok|okay|yes|y|sure|do it|go|go ahead|proceed)[\s.!~]*\z",RegexOptions.IgnoreCase);
    static readonly Regex Asks=new(@"[?？]\s*\z");
    static readonly Regex Markup=new(@"[*_)\]]+\z");
    static readonly Regex Tagged=new(@"^\s*<");
    // How a hook reply from RelayDeck begins in a transcript. Text that only mentions the tag does not start with it.
    static readonly Regex Given=new(@"\A<model-guide model=""(claude-[a-z0-9-]+)"">");

    sealed class Tally
    {
        public readonly HashSet<string> Sessions=[],SubagentRuns=[];
        public int Rows,Turns,MainTurns,TypedTurns;
        public readonly Dictionary<string,int> Effort=[];
        public readonly Dictionary<string,(int Count,HashSet<string> Sessions)> Signals=Names.ToDictionary(n=>n,_=>(0,new HashSet<string>()));
        // The same for the main turns a guide could reach. Those that were given this model's guide are kept one
        // by one, with when it was handed over and when they began.
        public readonly Part Reachable=new();
        public readonly List<Turn> Guided=[];
        // The last two places each session showed a behavior, by behavior and session.
        public readonly Dictionary<string,Dictionary<int,List<(long Offset,long Request)>>> Places=[];
        public void Place(string name,int session,long offset,long request)
        {
            if(!Places.TryGetValue(name,out var sessions))Places[name]=sessions=[];
            if(!sessions.TryGetValue(session,out var offsets))sessions[session]=offsets=[];
            offsets.Add((offset,request));
            if(offsets.Count>2)offsets.RemoveAt(0);
        }
    }
    // Sessions are told apart by their place in the scan, which says nothing of what they were.
    sealed class Part
    {
        public readonly HashSet<int> Sessions=[];
        public int Turns;
        public readonly Dictionary<string,(int Count,HashSet<int> Sessions)> Signals=Names.Where(MainOnly).ToDictionary(n=>n,_=>(0,new HashSet<int>()));
        public void Turn(int session){Turns++;Sessions.Add(session);}
        public void Signal(string name,int session)
        {
            var (count,sessions)=Signals[name];
            sessions.Add(session);
            Signals[name]=(count+1,sessions);
        }
        public static Part Of(IEnumerable<Turn> turns)
        {
            var part=new Part();
            foreach(var turn in turns)
            {
                part.Turn(turn.Session);
                if(turn.Marks!=null)foreach(string name in turn.Marks)part.Signal(name,turn.Session);
            }
            return part;
        }
        public static ModelDigest? Digest(string model,IEnumerable<Part> parts,Func<int,string>? key=null)
        {
            var all=new Part();
            foreach(var part in parts)
            {
                all.Turns+=part.Turns;
                all.Sessions.UnionWith(part.Sessions);
                foreach(var (name,seen) in part.Signals)
                {
                    all.Signals[name].Sessions.UnionWith(seen.Sessions);
                    all.Signals[name]=(all.Signals[name].Count+seen.Count,all.Signals[name].Sessions);
                }
            }
            return all.Turns==0 ? null : new(model,all.Sessions.Count,0,all.Turns,all.Turns,0,0,new Dictionary<string,int>(),
                all.Signals.Where(s=>s.Value.Count>0).ToDictionary(s=>s.Key,s=>new GuideSignal(s.Value.Count,s.Value.Sessions.Count,Math.Round(1000d*s.Value.Count/all.Turns)/10)))
                {Marked=key==null ? null : all.Signals.Where(s=>s.Value.Count>0).ToDictionary(s=>s.Key,s=>(IReadOnlyList<string>)s.Value.Sessions.Select(key).Distinct().ToArray())};
        }
    }
    sealed class Turn
    {
        public bool Typed,Ended,AskedUser,Asks;
        public bool Reached;          // it ended after the session had used a tool
        public DateTimeOffset? Given; // it ended after the model's guide was handed over at this time
        public string Began="";       // the time on the row it began with, as the transcript writes it
        public int Session;
        public List<string>? Marks;   // the behaviors counted for it, kept when it was handed a guide
        public string? Model;
        public int Rows,Agents,Silent,MaxSilent;
        public string Final="";
        public long Start;            // where the turn begins in its transcript
        public long Request=-1;       // where the request before it is, when a word such as "continue" started it
    }

    // Splits a transcript into lines without ever holding one that is longer than MaxLine.
    sealed class LineReader(Stream stream)
    {
        byte[] buffer=new byte[1<<16];
        int start,end;
        bool skipping,done;
        long origin=stream.Position; // where the start of the buffer is in the stream
        public long At { get; private set; } // where the line last returned begins
        public bool Next(out ReadOnlyMemory<byte> line)
        {
            while(true)
            {
                int at=buffer.AsSpan(start,end-start).IndexOf((byte)'\n');
                if(at>=0)
                {
                    line=buffer.AsMemory(start,at);
                    long began=origin+start;
                    start+=at+1;
                    if(skipping || at>MaxLine){skipping=false;continue;}
                    At=began;
                    return true;
                }
                if(done)
                {
                    line=buffer.AsMemory(start,end-start);
                    bool last=!skipping && end>start;
                    At=origin+start;
                    start=end;
                    return last;
                }
                if(skipping || end-start>=MaxLine){skipping=true;origin+=end;start=end=0;}
                if(start>0){Buffer.BlockCopy(buffer,start,buffer,0,end-start);origin+=start;end-=start;start=0;}
                if(end==buffer.Length)Array.Resize(ref buffer,buffer.Length*2);
                int read=stream.Read(buffer,end,buffer.Length-end);
                if(read==0)done=true;
                end+=read;
            }
        }
    }

    static bool On(JsonElement node,string key)=>node.Field(key).ValueKind==JsonValueKind.True;
    static string Text(JsonElement content)=>content.ValueKind switch
    {
        JsonValueKind.String=>content.GetString()??"",
        JsonValueKind.Array=>string.Join('\n',content.EnumerateArray().Where(b=>b.Str("type")=="text").Select(b=>b.Str("text"))),
        _=>""
    };

    // A message that starts a turn: typed by a person, or sent by another session or a task.
    static string? Prompt(JsonElement row)
    {
        var message=row.Field("message");
        if(message.ValueKind!=JsonValueKind.Object || On(row,"isMeta") || On(row,"isCompactSummary") || On(row,"isVisibleInTranscriptOnly"))return null;
        var content=message.Field("content");
        if(content.ValueKind==JsonValueKind.Array && content.EnumerateArray().Any(b=>b.Str("type")=="tool_result"))return null;
        string kind=row.Field("origin").Str("kind");
        if(kind=="human")return "typed";
        if(kind!="")return "other";
        string text=Text(content);
        return text.Trim().Length==0 || Tagged.IsMatch(text) || row.Str("promptSource")=="system" ? null : "typed";
    }

    static IEnumerable<FileInfo> Walk(DirectoryInfo folder)
    {
        FileSystemInfo[] entries;
        try { entries=folder.GetFileSystemInfos(); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { yield break; }
        foreach(var entry in entries)
        {
            if(entry.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
            if(entry is DirectoryInfo dir)
            {
                if(dir.Name!="tool-results")foreach(var file in Walk(dir))yield return file;
            }
            else if(entry is FileInfo file && file.Name.EndsWith(".jsonl",StringComparison.Ordinal))yield return file;
        }
    }

    // A time as the transcripts write it, so that the two compare as text.
    static string Stamp(DateTimeOffset time)=>time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
    // A session's record file by a few characters that are the same at every reading and cannot be turned back into its name.
    internal static string SessionKey(string file)=>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file)))[..8];
    public static GuideDigest Scan(IEnumerable<string> projectFolders,DateTimeOffset since,DateTimeOffset until,CancellationToken token=default)
    {
        string sinceText=Stamp(since);
        // A transcript shared between accounts through a hard link is the same session. Read it once.
        var chosen=new Dictionary<string,FileInfo>(StringComparer.OrdinalIgnoreCase);
        foreach(string root in projectFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(!Directory.Exists(root))continue;
            foreach(var file in Walk(new DirectoryInfo(root)))
            {
                token.ThrowIfCancellationRequested();
                if(file.LastWriteTimeUtc<since.UtcDateTime)continue;
                string rel=Path.GetRelativePath(root,file.FullName).Replace('\\','/');
                if(!chosen.TryGetValue(rel,out var other) || (file.LastWriteTimeUtc,file.Length).CompareTo((other.LastWriteTimeUtc,other.Length))>0)
                    chosen[rel]=file;
            }
        }

        var models=new Dictionary<string,Tally>();
        Tally Of(string id)=>models.TryGetValue(id,out var m) ? m : models[id]=new();
        var aliasByCall=new Dictionary<string,string>();  // Agent call id -> the short model name it asked for
        var modelByCall=new Dictionary<string,string>();  // Agent call id -> the model the subagent ran on
        long bytes=0;
        int read=0,place=0;
        var files=new List<FileInfo>();                     // by the session's place in the scan
        var folders=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
        foreach(var (rel,file) in chosen)
        {
            token.ThrowIfCancellationRequested();
            bool sub=rel.Contains("/subagents/");
            int session=place++;
            files.Add(file);
            string where="";                                  // the folder the session last worked in
            bool tooled=false;                                // the session has used a tool, so a guide could have been handed to it
            var given=new Dictionary<string,DateTimeOffset>(); // when each model's guide was last handed to this session
            // of: the turn the behavior belongs to, for the behaviors of a main session.
            void Signal(string model,string name,Turn? of=null)
            {
                if(sub && MainOnly(name))return;
                var tally=Of(model);
                var (count,sessions)=tally.Signals[name];
                sessions.Add(rel);
                tally.Signals[name]=(count+1,sessions);
                if(of is {Reached:true})
                {
                    tally.Reachable.Signal(name,session);
                    tally.Place(name,session,of.Start,of.Request);
                }
                if(of is {Given:not null})(of.Marks??=[]).Add(name);
            }
            try
            {
                if(sub)
                {
                    try
                    {
                        using var meta=JsonDocument.Parse(File.ReadAllBytes(file.FullName[..^".jsonl".Length]+".meta.json"));
                        if(ModelGuides.Normalize(meta.RootElement.Str("model")) is {} ran && meta.RootElement.Str("toolUseId") is {Length:>0} call)
                            modelByCall[call]=ran;
                    }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
                }
                using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1<<16,FileOptions.SequentialScan);
                read++;
                bytes+=stream.Length;
                Turn? turn=null,prev=null;
                string clock="";
                long request=-1; // the last prompt that asked for something, and not only for more of the same
                void Close()
                {
                    if(turn is not {Model:not null,Rows:>0}){turn=null;return;}
                    var m=Of(turn.Model);
                    m.Turns++;
                    if(!sub)
                    {
                        m.MainTurns++;
                        if(turn.Reached=tooled)m.Reachable.Turn(session);
                        if(given.TryGetValue(turn.Model,out var when))
                        {
                            turn.Given=when;
                            turn.Session=session;
                            m.Guided.Add(turn);
                        }
                    }
                    if(turn.Typed)m.TypedTurns++;
                    if(turn.Ended)
                    {
                        string last=turn.Final.Trim().Split('\n')[^1];
                        turn.Asks=turn.AskedUser || Asks.IsMatch(Markup.Replace(last,""));
                        if(turn.Asks)Signal(turn.Model,"questionEnd",turn);
                    }
                    if(turn.MaxSilent>=30)Signal(turn.Model,"silentTurn",turn);
                    if(turn.Agents>=5)Signal(turn.Model,"heavyDelegation",turn);
                    // Only its last words were needed, and a turn that was handed a guide is kept to the end of the scan.
                    turn.Final="";
                    prev=turn;
                    turn=null;
                }
                var lines=new LineReader(stream);
                for(int n=0;lines.Next(out var line);n++)
                {
                    if((n&255)==0)token.ThrowIfCancellationRequested();
                    var span=line.Span;
                    bool call=span[..Math.Min(span.Length,400)].IndexOf("\"type\":\"call-started\""u8)>=0;
                    bool hook=!sub && span.IndexOf("hook_additional_context"u8)>=0 && span.IndexOf("model-guide model="u8)>=0;
                    if(!call && !hook && span.IndexOf("\"type\":\"assistant\""u8)<0 && span.IndexOf("\"type\":\"user\""u8)<0 &&
                        span.IndexOf("\"type\":\"system\""u8)<0)continue;
                    JsonDocument doc;
                    try { doc=JsonDocument.Parse(line); } catch(JsonException) { continue; }
                    using(doc)
                    {
                        var o=doc.RootElement;
                        if(o.ValueKind!=JsonValueKind.Object)continue;
                        string type=o.Str("type"),at=o.Str("timestamp");
                        bool fresh=at=="" || string.CompareOrdinal(at,sinceText)>=0;
                        // A row without a time is taken to be of the time of the row before it.
                        if(at!="")clock=at;
                        if(type=="call-started")
                        {
                            if(o.Str("name")=="Agent" && o.Field("input").Str("model") is {Length:>0} asked && o.Str("toolUseId") is {Length:>0} id)
                                aliasByCall[id]=asked.ToLowerInvariant();
                            continue;
                        }
                        if(type=="attachment")
                        {
                            // What a hook added to the conversation. RelayDeck's reply starts with the guide block for a model.
                            // Its time is kept, also from before the period: whoever asks knows since when the text they mean was in the file.
                            var added=o.Field("attachment");
                            if(hook && added.Str("type")=="hook_additional_context" && added.Field("content") is {ValueKind:JsonValueKind.Array} parts &&
                                DateTimeOffset.TryParse(at,System.Globalization.CultureInfo.InvariantCulture,
                                    System.Globalization.DateTimeStyles.AssumeUniversal|System.Globalization.DateTimeStyles.AdjustToUniversal,out var handed))
                                foreach(var part in parts.EnumerateArray())
                                    if(part.ValueKind==JsonValueKind.String && Given.Match(part.GetString()!) is {Success:true} guide &&
                                        ModelGuides.Normalize(guide.Groups[1].Value) is {} got)given[got]=handed;
                            continue;
                        }
                        if(type=="system")
                        {
                            if(fresh && o.Str("subtype")=="model_refusal_fallback" && ModelGuides.Normalize(o.Str("originalModel")) is {} refused)
                                Signal(refused,"refusal");
                            continue;
                        }
                        if(type=="user")
                        {
                            string? kind=Prompt(o);
                            string said=Text(o.Field("message").Field("content"));
                            if(fresh && turn?.Model!=null && said.Contains("[Request interrupted by user",StringComparison.Ordinal))
                            {
                                Signal(turn.Model,"interrupted");
                                if(o.Str("entrypoint")=="sdk-cli")Signal(turn.Model,"interruptedByProgram");
                            }
                            if(kind==null)continue;
                            Close();
                            said=said.Trim();
                            if(fresh && prev is {Ended:true,Model:not null} && kind=="typed")
                            {
                                if(prev.Asks && said.Length<=25 && Yes.IsMatch(said))Signal(prev.Model,"approvalOnly",prev);
                                else if(!prev.Asks && said.Length<=40 && Continue.IsMatch(said))Signal(prev.Model,"earlyStop",prev);
                            }
                            prev=null;
                            bool brief=kind=="typed" && ((said.Length<=25 && Yes.IsMatch(said)) || (said.Length<=40 && Continue.IsMatch(said)));
                            turn=fresh ? new Turn {Typed=kind=="typed",Start=lines.At,Request=brief ? request : -1,Began=clock} : null;
                            if(!brief)request=lines.At;
                            continue;
                        }
                        if(type!="assistant")continue;
                        var msg=o.Field("message");
                        if(msg.ValueKind!=JsonValueKind.Object || On(o,"isApiErrorMessage"))continue;
                        var blocks=msg.Field("content").ValueKind==JsonValueKind.Array ? msg.Field("content").EnumerateArray().ToArray() : [];
                        var uses=blocks.Where(b=>b.Str("type")=="tool_use").ToArray();
                        foreach(var use in uses)
                            if(use.Str("name")=="Agent" && use.Field("input").Str("model") is {Length:>0} asked && use.Str("id") is {Length:>0} id)
                                aliasByCall[id]=asked.ToLowerInvariant();
                        if(uses.Length>0)tooled=true;
                        if(!fresh || ModelGuides.Normalize(msg.Str("model")) is not {} model)continue;
                        var tally=Of(model);
                        tally.Rows++;
                        (sub ? tally.SubagentRuns : tally.Sessions).Add(rel);
                        if(o.Str("effort") is {Length:>0} effort)tally.Effort[effort]=tally.Effort.GetValueOrDefault(effort)+1;
                        if(!sub && o.Str("cwd") is {Length:>0} cwd)where=cwd;
                        string stop=msg.Str("stop_reason");
                        if(stop=="max_tokens")Signal(model,"maxTokens");
                        if(stop=="refusal")Signal(model,"refusal");
                        turn??=new Turn {Start=lines.At,Began=clock};
                        turn.Model=model;
                        turn.Rows++;
                        string text=Text(msg.Field("content"));
                        bool spoke=text.Trim().Length>0;
                        if(spoke){turn.Silent=0;turn.Final=text;}
                        if(uses.Length>0)
                        {
                            turn.Agents+=uses.Count(b=>b.Str("name")=="Agent");
                            if(uses.Any(b=>b.Str("name")=="AskUserQuestion"))turn.AskedUser=true;
                            if(!spoke && ++turn.Silent>turn.MaxSilent)turn.MaxSilent=turn.Silent;
                        }
                        if(stop=="end_turn")turn.Ended=true;
                    }
                }
                Close();
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
            if(where!="" && (!folders.TryGetValue(where,out var known) || known<file.LastWriteTimeUtc))folders[where]=file.LastWriteTimeUtc;
        }

        var aliases=new Dictionary<string,Dictionary<string,int>>();
        foreach(var (id,alias) in aliasByCall)
        {
            if(alias.StartsWith("claude-",StringComparison.Ordinal) || !modelByCall.TryGetValue(id,out var ran))continue;
            if(!aliases.TryGetValue(alias,out var seen))aliases[alias]=seen=[];
            seen[ran]=seen.GetValueOrDefault(ran)+1;
        }
        var result=models.OrderByDescending(p=>p.Value.Rows).ThenBy(p=>p.Key,StringComparer.Ordinal).Select(p=>{
            var m=p.Value;
            var signals=m.Signals.Where(s=>s.Value.Count>0).ToDictionary(s=>s.Key,s=>{
                int turns=MainOnly(s.Key) ? m.MainTurns : m.Turns;
                return new GuideSignal(s.Value.Count,s.Value.Sessions.Count,turns==0 ? null : Math.Round(1000d*s.Value.Count/turns)/10);
            });
            // One place from each session, the newest sessions first, then a second from each.
            var samples=m.Places.ToDictionary(s=>s.Key,s=>{
                var newest=s.Value.OrderByDescending(x=>files[x.Key].LastWriteTimeUtc).ThenBy(x=>x.Key).ToArray();
                return (IReadOnlyList<GuideSample>)newest.Select(x=>(x.Key,At:x.Value[^1]))
                    .Concat(newest.Where(x=>x.Value.Count>1).Select(x=>(x.Key,At:x.Value[0])))
                    .Take(MaxSamples).Select(x=>new GuideSample(files[x.Key].FullName,x.At.Offset,x.Key,x.At.Request)).ToArray();
            });
            return new ModelDigest(p.Key,m.Sessions.Count,m.SubagentRuns.Count,m.Turns,m.MainTurns,m.TypedTurns,m.Rows,m.Effort,signals)
            {
                Reachable=Part.Digest(p.Key,[m.Reachable]),
                Given=m.Guided.Count==0 ? null : (from,began,before)=>{
                    string first=began==DateTimeOffset.MinValue ? "" : Stamp(began),end=before==DateTimeOffset.MaxValue ? "" : Stamp(before);
                    return Part.Digest(p.Key,[Part.Of(m.Guided.Where(t=>t.Given>=from && string.CompareOrdinal(t.Began,first)>=0 &&
                        (end=="" || string.CompareOrdinal(t.Began,end)<0)))],session=>SessionKey(files[session].Name));
                },
                Until=until,
                Samples=samples
            };
        }).ToList();
        return new(since,until,read,bytes,result,
            aliases.ToDictionary(p=>p.Key,p=>(IReadOnlyDictionary<string,int>)p.Value))
            {Folders=folders.OrderByDescending(f=>f.Value).ThenBy(f=>f.Key,StringComparer.OrdinalIgnoreCase).Take(MaxFolders).Select(f=>f.Key).ToArray()};
    }

    static readonly Regex Spaces=new(@"\s+");
    static string Clip(string text,int limit)
    {
        text=Spaces.Replace(text," ").Trim();
        return text.Length>limit ? text[..limit]+" …" : text;
    }
    // The start and, at more length, the end: how a turn ends is what the behaviors are told by.
    static string Ends(string text,int limit)
    {
        text=Spaces.Replace(text," ").Trim();
        return text.Length>limit ? text[..(limit/3)]+" … "+text[^(limit*2/3)..] : text;
    }

    // The turn that begins at the place, cut short. Null when the transcript can't be read there any more.
    public static GuideExcerpt? Excerpt(GuideSample sample)
    {
        try
        {
            using var stream=new FileStream(sample.File,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1<<16,FileOptions.SequentialScan);
            if(sample.Offset<0 || sample.Offset>=stream.Length)return null;
            string asked="",said="",next="",before="",sent="",entry="";
            // What had been asked for, when this turn was started by a word such as "continue".
            if(sample.Request>=0 && sample.Request<sample.Offset)
            {
                stream.Seek(sample.Request,SeekOrigin.Begin);
                if(new LineReader(stream).Next(out var first))
                    try
                    {
                        using var row=JsonDocument.Parse(first);
                        if(row.RootElement.ValueKind==JsonValueKind.Object && row.RootElement.Str("type")=="user" && Prompt(row.RootElement)!=null)
                            before=Text(row.RootElement.Field("message").Field("content"));
                    }
                    catch(JsonException) { }
            }
            stream.Seek(sample.Offset,SeekOrigin.Begin);
            var lines=new LineReader(stream);
            int tools=0,agents=0,silent=0,run=0,rows=0;
            for(int n=0;n<20000 && lines.Next(out var line);n++)
            {
                var span=line.Span;
                if(span.IndexOf("\"type\":\"assistant\""u8)<0 && span.IndexOf("\"type\":\"user\""u8)<0)continue;
                JsonDocument doc;
                try { doc=JsonDocument.Parse(line); } catch(JsonException) { continue; }
                using(doc)
                {
                    var o=doc.RootElement;
                    if(o.ValueKind!=JsonValueKind.Object)continue;
                    if(entry=="" && o.Str("entrypoint") is {Length:>0 and <=40} how)entry=how;
                    if(o.Str("type")=="user")
                    {
                        if(Prompt(o) is not {} kind)continue;
                        string words=Text(o.Field("message").Field("content"));
                        if(rows==0 && n==0){asked=words;sent=kind;continue;}
                        next=words;
                        break;
                    }
                    if(o.Str("type")!="assistant")continue;
                    var msg=o.Field("message");
                    if(msg.ValueKind!=JsonValueKind.Object || On(o,"isApiErrorMessage"))continue;
                    rows++;
                    var uses=msg.Field("content").ValueKind==JsonValueKind.Array
                        ? msg.Field("content").EnumerateArray().Where(b=>b.Str("type")=="tool_use").ToArray() : [];
                    string text=Text(msg.Field("content"));
                    bool spoke=text.Trim().Length>0;
                    if(spoke){run=0;said=text;}
                    tools+=uses.Length;
                    agents+=uses.Count(b=>b.Str("name")=="Agent");
                    if(uses.Length>0 && !spoke && ++run>silent)silent=run;
                }
            }
            return rows==0 ? null : new(sample.Session,Clip(asked,800),Ends(said,1500),Clip(next,300),tools,agents,silent,Clip(before,600),sent,
                System.Text.RegularExpressions.Regex.IsMatch(entry,@"\A[\w.-]+\z") ? entry : "");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return null; }
    }
}
