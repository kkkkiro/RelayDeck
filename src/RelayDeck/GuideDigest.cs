using System.Text.Json;
using System.Text.RegularExpressions;

namespace RelayDeck;

internal sealed record GuideSignal(int Count,int Sessions,double? Per100);
internal sealed record ModelDigest(string Model,int Sessions,int SubagentRuns,int Turns,int MainTurns,int TypedTurns,int Rows,
    IReadOnlyDictionary<string,int> Effort,IReadOnlyDictionary<string,GuideSignal> Signals);

// How each model's sessions behaved over a period, read from the Claude Code transcripts on this PC.
// The counts are heuristics that say where to look. Only numbers leave this class: no text, path or session ID.
internal sealed record GuideDigest(DateTimeOffset Since,DateTimeOffset Until,int Transcripts,long Bytes,
    IReadOnlyList<ModelDigest> Models,IReadOnlyDictionary<string,IReadOnlyDictionary<string,int>> Aliases)
{
    const int MaxLine=8_000_000; // longer rows are tool output or request bodies
    internal static readonly string[] Names=["earlyStop","approvalOnly","questionEnd","silentTurn","heavyDelegation",
        "interrupted","refusal","maxTokens"];
    // These describe what the person at the keyboard saw, so a subagent's own transcript doesn't count toward them.
    internal static bool MainOnly(string signal)=>signal is "earlyStop" or "approvalOnly" or "questionEnd" or "silentTurn" or "heavyDelegation";

    static readonly Regex Continue=new(@"^(계속|이어서|마저|진행|ㄱㄱ|고고|continue|go on|keep going|carry on|proceed|resume|next)",RegexOptions.IgnoreCase);
    static readonly Regex Yes=new(@"^(네|넵|예|응|ㅇㅇ|ㅇㅋ|어|그래|좋아|해|해줘|진행|진행해|진행해줘|승인|확인|ok|okay|yes|y|sure|do it|go|go ahead|proceed)[\s.!~]*\z",RegexOptions.IgnoreCase);
    static readonly Regex Asks=new(@"[?？]\s*\z");
    static readonly Regex Markup=new(@"[*_)\]]+\z");
    static readonly Regex Tagged=new(@"^\s*<");

    sealed class Tally
    {
        public readonly HashSet<string> Sessions=[],SubagentRuns=[];
        public int Rows,Turns,MainTurns,TypedTurns;
        public readonly Dictionary<string,int> Effort=[];
        public readonly Dictionary<string,(int Count,HashSet<string> Sessions)> Signals=Names.ToDictionary(n=>n,_=>(0,new HashSet<string>()));
    }
    sealed class Turn
    {
        public bool Typed,Ended,AskedUser,Asks;
        public string? Model;
        public int Rows,Agents,Silent,MaxSilent;
        public string Final="";
    }

    // Splits a transcript into lines without ever holding one that is longer than MaxLine.
    sealed class LineReader(Stream stream)
    {
        byte[] buffer=new byte[1<<16];
        int start,end;
        bool skipping,done;
        public bool Next(out ReadOnlyMemory<byte> line)
        {
            while(true)
            {
                int at=buffer.AsSpan(start,end-start).IndexOf((byte)'\n');
                if(at>=0)
                {
                    line=buffer.AsMemory(start,at);
                    start+=at+1;
                    if(skipping || at>MaxLine){skipping=false;continue;}
                    return true;
                }
                if(done)
                {
                    line=buffer.AsMemory(start,end-start);
                    bool last=!skipping && end>start;
                    start=end;
                    return last;
                }
                if(skipping || end-start>=MaxLine){skipping=true;start=end=0;}
                if(start>0){Buffer.BlockCopy(buffer,start,buffer,0,end-start);end-=start;start=0;}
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

    public static GuideDigest Scan(IEnumerable<string> projectFolders,DateTimeOffset since,DateTimeOffset until,CancellationToken token=default)
    {
        string sinceText=since.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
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
        int read=0;
        foreach(var (rel,file) in chosen)
        {
            token.ThrowIfCancellationRequested();
            bool sub=rel.Contains("/subagents/");
            void Signal(string model,string name)
            {
                if(sub && MainOnly(name))return;
                var tally=Of(model);
                var (count,sessions)=tally.Signals[name];
                sessions.Add(rel);
                tally.Signals[name]=(count+1,sessions);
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
                void Close()
                {
                    if(turn is not {Model:not null,Rows:>0}){turn=null;return;}
                    var m=Of(turn.Model);
                    m.Turns++;
                    if(!sub)m.MainTurns++;
                    if(turn.Typed)m.TypedTurns++;
                    if(turn.Ended)
                    {
                        string last=turn.Final.Trim().Split('\n')[^1];
                        turn.Asks=turn.AskedUser || Asks.IsMatch(Markup.Replace(last,""));
                        if(turn.Asks)Signal(turn.Model,"questionEnd");
                    }
                    if(turn.MaxSilent>=30)Signal(turn.Model,"silentTurn");
                    if(turn.Agents>=5)Signal(turn.Model,"heavyDelegation");
                    prev=turn;
                    turn=null;
                }
                var lines=new LineReader(stream);
                for(int n=0;lines.Next(out var line);n++)
                {
                    if((n&255)==0)token.ThrowIfCancellationRequested();
                    var span=line.Span;
                    bool call=span[..Math.Min(span.Length,400)].IndexOf("\"type\":\"call-started\""u8)>=0;
                    if(!call && span.IndexOf("\"type\":\"assistant\""u8)<0 && span.IndexOf("\"type\":\"user\""u8)<0 &&
                        span.IndexOf("\"type\":\"system\""u8)<0)continue;
                    JsonDocument doc;
                    try { doc=JsonDocument.Parse(line); } catch(JsonException) { continue; }
                    using(doc)
                    {
                        var o=doc.RootElement;
                        if(o.ValueKind!=JsonValueKind.Object)continue;
                        string type=o.Str("type"),at=o.Str("timestamp");
                        bool fresh=at=="" || string.CompareOrdinal(at,sinceText)>=0;
                        if(type=="call-started")
                        {
                            if(o.Str("name")=="Agent" && o.Field("input").Str("model") is {Length:>0} asked && o.Str("toolUseId") is {Length:>0} id)
                                aliasByCall[id]=asked.ToLowerInvariant();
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
                                Signal(turn.Model,"interrupted");
                            if(kind==null)continue;
                            Close();
                            if(fresh && prev is {Ended:true,Model:not null} && kind=="typed")
                            {
                                said=said.Trim();
                                if(prev.Asks && said.Length<=25 && Yes.IsMatch(said))Signal(prev.Model,"approvalOnly");
                                else if(!prev.Asks && said.Length<=40 && Continue.IsMatch(said))Signal(prev.Model,"earlyStop");
                            }
                            prev=null;
                            turn=fresh ? new Turn {Typed=kind=="typed"} : null;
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
                        if(!fresh || ModelGuides.Normalize(msg.Str("model")) is not {} model)continue;
                        var tally=Of(model);
                        tally.Rows++;
                        (sub ? tally.SubagentRuns : tally.Sessions).Add(rel);
                        if(o.Str("effort") is {Length:>0} effort)tally.Effort[effort]=tally.Effort.GetValueOrDefault(effort)+1;
                        string stop=msg.Str("stop_reason");
                        if(stop=="max_tokens")Signal(model,"maxTokens");
                        if(stop=="refusal")Signal(model,"refusal");
                        turn??=new Turn();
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
            return new ModelDigest(p.Key,m.Sessions.Count,m.SubagentRuns.Count,m.Turns,m.MainTurns,m.TypedTurns,m.Rows,m.Effort,signals);
        }).ToList();
        return new(since,until,read,bytes,result,
            aliases.ToDictionary(p=>p.Key,p=>(IReadOnlyDictionary<string,int>)p.Value));
    }
}
