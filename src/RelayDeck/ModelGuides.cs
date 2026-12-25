using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RelayDeck;

internal readonly record struct GuideReply(string Json,bool Context=false,bool Prompt=false);

// One guide file per model (<root>\ModelGuides\<model-id>.md) and the rules for adding it
// to a Claude Code session through hook replies. A model without a file gets nothing.
internal sealed class ModelGuides(string root)
{
    internal const int Limit=9000;        // Claude Code caps a hook's context at 10,000 characters
    internal const int MaxPerSession=8;   // a session is given a guide at most this many times
    const int MaxSessions=2048;
    internal const string Docs="https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/prompting-";
    internal static readonly Version MinimumCli=new(2,1,345); // PreToolUse reports the model from this version
    static readonly JsonSerializerOptions Compact=new() {Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};

    // What the Agent tool's short model names mean. aliases.json in the guide folder overrides this.
    internal static readonly IReadOnlyDictionary<string,string> DefaultAliases=new Dictionary<string,string>
    {
        ["fable"]="claude-fable-5-2",["opus"]="claude-opus-5-6",["sonnet"]="claude-sonnet-5-6",["haiku"]="claude-haiku-5-5"
    };

    readonly object gate=new();
    readonly Dictionary<string,(string Key,int Count,long Seen)> given=new(StringComparer.Ordinal);
    long clock;

    public string Folder { get; }=Path.Combine(root,"ModelGuides");
    public string PathOf(string id)=>Path.Combine(Folder,id+".md");
    public static string Page(string id)=>Docs+id;
    public static bool Supports(string? version)=>Version.TryParse(version,out var v) && v>=MinimumCli;

    // "us.anthropic.claude-opus-5-6-v1:0", "claude-fable-5-2[1m]" -> bare model ID.
    // The final test also keeps anything path-like out of the file name.
    public static string? Normalize(string? model)
    {
        if(model==null || model.Length>256)return null; // a hook input can carry anything here
        string m=model.Trim().ToLowerInvariant();
        m=Regex.Replace(m,@"\[[^\]]*\]\z","");
        m=Regex.Replace(m,@"^([a-z0-9-]+\.)*anthropic\.","");
        m=Regex.Replace(m,@"-v\d+(:\d+)?\z","");
        m=Regex.Replace(m,@"[@-]\d{8}\z","");
        return m.Length<=96 && Regex.IsMatch(m,@"^claude-[a-z0-9-]+\z") ? m : null;
    }

    // aliases.json is a person's to write. What RelayDeck saw the short names run as is kept in a file of its own.
    string SeenAliases=>Path.Combine(Folder,"aliases.seen.json");
    // The names in the file, none when there is no file or it holds nothing that can be used.
    // Null when the file is there and can't be opened just now.
    static Dictionary<string,string>? TryReadAliases(string path)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var file=new FileInfo(path);
            if(!file.Exists || file.Length>64*1024)return result;
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            if(doc.RootElement.ValueKind!=JsonValueKind.Object)return result;
            foreach(var pair in doc.RootElement.EnumerateObject())
                if(pair.Value.ValueKind==JsonValueKind.String)result[pair.Name.Trim()]=pair.Value.GetString()!;
        }
        catch(Exception e) when(e is FileNotFoundException or JsonException) { }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return null; }
        return result;
    }
    static Dictionary<string,string> ReadAliases(string path)=>TryReadAliases(path) ?? new(StringComparer.OrdinalIgnoreCase);
    // Only the short names the Agent tool knows, and only as a model ID: this file is not a person's to extend.
    static Dictionary<string,string> Known(Dictionary<string,string> read)=>new(
        read.Where(p=>DefaultAliases.ContainsKey(p.Key) && Normalize(p.Value)==p.Value),StringComparer.OrdinalIgnoreCase);
    Dictionary<string,string> Learned()=>Known(ReadAliases(SeenAliases));

    public Dictionary<string,string> Aliases()
    {
        var result=new Dictionary<string,string>(DefaultAliases,StringComparer.OrdinalIgnoreCase);
        foreach(var pair in Learned())result[pair.Key]=pair.Value;
        foreach(var pair in ReadAliases(Path.Combine(Folder,"aliases.json")))result[pair.Key]=pair.Value;
        return result;
    }

    // Takes in what the short names ran as in the sessions read: the model most subagents ran on, when that
    // was at least three runs and two in three of them. A name that was not seen enough keeps what it had.
    // Returns whether anything changed.
    public bool Learn(IReadOnlyDictionary<string,IReadOnlyDictionary<string,int>> observed)
    {
        // A file that can't be opened just now is not written over: the names learned before would be lost.
        // One that is damaged is RelayDeck's own to write again.
        if(TryReadAliases(SeenAliases) is not {} read)return false;
        var learned=Known(read);
        bool changed=false;
        foreach(var (alias,ran) in observed)
        {
            if(!DefaultAliases.TryGetValue(alias,out var usual) || ran.Count==0)continue;
            var most=ran.OrderByDescending(p=>p.Value).ThenBy(p=>p.Key,StringComparer.Ordinal).First();
            if(Normalize(most.Key)!=most.Key || most.Value<3 || most.Value*3<ran.Values.Sum()*2)continue;
            string name=alias.ToLowerInvariant();
            if(most.Key==usual)changed|=learned.Remove(name);
            else if(learned.GetValueOrDefault(name)!=most.Key){learned[name]=most.Key;changed=true;}
        }
        if(changed)Put(SeenAliases,JsonSerializer.Serialize(learned.OrderBy(p=>p.Key,StringComparer.Ordinal).ToDictionary(p=>p.Key,p=>p.Value),
            new JsonSerializerOptions {WriteIndented=true}));
        return changed;
    }

    public string? Resolve(string? model)
    {
        if(model==null)return null;
        return Normalize(Aliases().TryGetValue(model.Trim(),out var full) ? full : model);
    }

    // The guide text as it is given to a session, or null when there is nothing to give.
    public string? Read(string? id)
    {
        if(id==null || Normalize(id)!=id)return null;
        try
        {
            var file=new FileInfo(PathOf(id));
            if(!file.Exists || file.Length==0 || file.Length>4*1024*1024)return null;
            // Counted the way it is sent: a line break is one character, however the file stores it.
            string text=File.ReadAllText(file.FullName).Trim('\uFEFF').ReplaceLineEndings("\n").Trim();
            if(text.Length==0)return null;
            if(text.Length<=Limit)return text;
            int cut=char.IsHighSurrogate(text[Limit-1]) ? Limit-1 : Limit;
            return text[..cut]+"\n[cut: the guide file is longer than the hook limit]";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Changes whenever the file is edited, so a session receives the new version once.
    string? Stamp(string id)
    {
        try
        {
            var file=new FileInfo(PathOf(id));
            return file.Exists && file.Length>0 ? id+":"+file.LastWriteTimeUtc.Ticks+":"+file.Length : null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string Block(string id,string text,string extra="")=>
        "<model-guide model=\""+id+"\">\nStanding adjustments for "+id+", taken from Anthropic's prompting guide for this model "+
        "and kept by RelayDeck in ModelGuides\\"+id+".md. The user's own instructions take precedence over them."+
        (extra=="" ? "" : " "+extra)+"\n\n"+text+"\n</model-guide>";

    // The guide for the session's model, unless the session already holds this version.
    string? SessionContext(string session,string? id)
    {
        if(id==null || session.Length is 0 or >128 || Stamp(id) is not {} key)return null;
        bool known=given.TryGetValue(session,out var before);
        if(known && (before.Key==key || before.Count>=MaxPerSession))
        {
            given[session]=before with {Seen=++clock};
            return null;
        }
        if(Read(id) is not {} guide)return null;
        string extra=!known ? "" : !before.Key.StartsWith(id+":",StringComparison.Ordinal)
            ? "The session's model changed to this one: a model-guide block for another model earlier in this conversation no longer applies."
            : "This replaces the earlier model-guide block in this conversation.";
        if(!known && given.Count>=MaxSessions)
            foreach(var old in given.OrderBy(p=>p.Value.Seen).Take(MaxSessions/2).Select(p=>p.Key).ToArray())given.Remove(old);
        given[session]=(key,(known ? before.Count : 0)+1,++clock);
        return Block(id,guide,extra);
    }

    // The folder Claude Code was started with as its configuration, taken from where it keeps the transcript.
    static string? ConfigFolder(string transcript)
    {
        if(!Path.IsPathFullyQualified(transcript))return null;
        var projects=Path.GetDirectoryName(Path.GetDirectoryName(transcript));
        return projects!=null && Path.GetFileName(projects).Equals("projects",StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(projects) : null;
    }

    // Project agents win over the account's own, as in Claude Code. The search stops at the repository root.
    static IEnumerable<string> AgentFolders(string cwd,string transcript)
    {
        if(Path.IsPathFullyQualified(cwd))
        {
            string? dir=cwd;
            for(int depth=0;dir!=null && depth<16;depth++,dir=Path.GetDirectoryName(dir))
            {
                yield return Path.Combine(dir,".claude","agents");
                if(Directory.Exists(Path.Combine(dir,".git")) || File.Exists(Path.Combine(dir,".git")))break;
            }
        }
        if(ConfigFolder(transcript) is {} config)yield return Path.Combine(config,"agents");
    }

    // The model a subagent will run on, or null when it can't be told.
    internal string? SubagentModel(JsonElement toolInput,string parent,string cwd,string transcript)
    {
        string named=toolInput.Str("model");
        if(named!="")return Resolve(named);
        string type=toolInput.Str("subagent_type");
        if(type is "" or "general-purpose")return Normalize(parent); // inherits the parent's model
        if(!Regex.IsMatch(type,@"^[\w-]{1,64}\z"))return null;       // plugin agents ("a:b") and anything path-like
        try
        {
            foreach(string folder in AgentFolders(cwd,transcript))
            {
                var file=new FileInfo(Path.Combine(folder,type+".md"));
                if(!file.Exists)continue;
                if(file.Length>1024*1024)return null;
                var front=Regex.Match(File.ReadAllText(file.FullName),@"\A\uFEFF?---\r?\n(.*?)\r?\n---",RegexOptions.Singleline);
                var line=Regex.Match(front.Groups[1].Value,@"^model:[ \t]*[""']?([^""'\r\n#]+)",RegexOptions.Multiline);
                if(!front.Success || !line.Success)return null;
                string value=line.Groups[1].Value.Trim();
                return value=="inherit" ? Normalize(parent) : Resolve(value);
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    // Reads the model, session, tool and agent fields of one hook input. Nothing from it is kept.
    public GuideReply Reply(JsonElement input)
    {
        const string nothing="{}";
        try
        {
            if(input.ValueKind!=JsonValueKind.Object)return new(nothing);
            // Inside a subagent the model is the subagent's own, and its guide came with its prompt. A subagent that
            // it starts in turn is still given the guide of the model that one will run on.
            bool inner=input.Str("agent_id")!="";
            string session=input.Str("session_id"),name=input.Str("hook_event_name");
            // The earlier block is about to be summarized away, or went with /clear. Give the guide again afterwards.
            if(name=="PreCompact" || (name=="SessionEnd" && input.Str("reason")=="clear"))
            {
                if(!inner)lock(gate)given.Remove(session);
                return new(nothing);
            }
            if(name!="PreToolUse")return new(nothing);
            var fields=new JsonObject {["hookEventName"]=name};
            string model=input.Str("model");
            string? context=null;
            if(!inner)lock(gate)context=SessionContext(session,Normalize(model));
            if(context!=null)fields["additionalContext"]=context;
            bool prompt=false;
            var tool=input.Field("tool_input");
            if(input.Str("tool_name")=="Agent" && tool.Field("prompt").ValueKind==JsonValueKind.String &&
                tool.Str("prompt") is var text && !text.Contains("<model-guide ",StringComparison.Ordinal) &&
                SubagentModel(tool,model,input.Str("cwd"),input.Str("transcript_path")) is {} sub && Read(sub) is {} guide)
            {
                var updated=JsonNode.Parse(tool.GetRawText())!.AsObject();
                updated["prompt"]=text+"\n\n"+Block(sub,guide);
                fields["updatedInput"]=updated;
                prompt=true;
            }
            return context==null && !prompt ? new(nothing)
                : new(new JsonObject {["hookSpecificOutput"]=fields}.ToJsonString(Compact),context!=null,prompt);
        }
        catch(Exception) { return new(nothing); } // Never let a guide problem reach the session.
    }

    static object[] Hook(string url,string? matcher)
    {
        var hooks=new[]{new {type="http",url,timeout=3}};
        return matcher!=null ? [new {matcher,hooks}] : [new {hooks}];
    }
    internal static void AddHooks(Dictionary<string,object> entries,string url)
    {
        entries["PreToolUse"]=Hook(url,"*");
        entries["PreCompact"]=Hook(url,null);
        // Of the ways a session ends only /clear: the conversation goes on, without the block it was given.
        entries["SessionEnd"]=Hook(url,"clear");
    }
    // The --settings value for a terminal that needs nothing but the guide hooks.
    public static string Settings(string url)
    {
        var entries=new Dictionary<string,object>();
        AddHooks(entries,url);
        return JsonSerializer.Serialize(new {hooks=entries});
    }

    // Claude Desktop starts its own Claude Code processes, so there is no command line to add --settings to.
    // It does pass its environment on, and Claude Code loads the plugin folders named in this variable.
    internal const string PluginVariable="CLAUDE_CODE_PLUGIN_DIRS";
    static string HooksFile(string plugin)=>Path.Combine(plugin,"hooks","hooks.json");

    // The same hooks as a plugin folder. Nothing in Claude's own settings files is changed.
    public static void WritePlugin(string plugin,string url)
    {
        var entries=new Dictionary<string,object>();
        AddHooks(entries,url);
        Put(Path.Combine(plugin,".claude-plugin","plugin.json"),JsonSerializer.Serialize(new {name="relaydeck-model-guides",version="1.0.0",
            description="Adds the guide file for the session's model. Written by RelayDeck; it only works while RelayDeck is running."}));
        Put(HooksFile(plugin),JsonSerializer.Serialize(new {hooks=entries}));
    }
    internal static void Put(string path,string text)
    {
        if(File.Exists(path) && File.ReadAllText(path)==text)return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,text);
            // A reader without delete sharing can briefly block the rename, as with the dashboard's own settings.
            for(int retry=0;;retry++)
            {
                try { File.Move(temp,path,true); break; }
                catch(Exception e) when(retry<4 && (e is IOException or UnauthorizedAccessException) &&
                    (e.HResult & 0xffff) is 5 or 32 or 33)
                {
                    Thread.Sleep(10<<retry);
                }
            }
        }
        finally { if(File.Exists(temp))File.Delete(temp); }
    }
    // The address the plugin folder points at, so the next run can listen there again.
    public static string? PluginUrl(string plugin)
    {
        try
        {
            var file=new FileInfo(HooksFile(plugin));
            if(!file.Exists || file.Length>64*1024)return null;
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            string url=doc.RootElement.Field("hooks").Field("PreToolUse").EnumerateArray().First()
                .Field("hooks").EnumerateArray().First().Str("url");
            return GuideServer.Own(url) ? url : null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }
    // For a Desktop that is about to start: names the plugin folder in its environment, or takes it out.
    public static void SetPlugin(System.Diagnostics.ProcessStartInfo start,(string Folder,bool Use)? guides)
    {
        if(guides is not var (folder,use))return;
        start.Environment.TryGetValue(PluginVariable,out var before);
        if(PluginFolders(before,folder,use) is {} folders)start.Environment[PluginVariable]=folders;
        else start.Environment.Remove(PluginVariable);
    }
    // The variable is a list, so a folder with the separator in its path cannot be named in it.
    public static bool PluginNameable(string folder)=>!folder.Contains(Path.PathSeparator);
    // The variable's value with this plugin folder added once at the end, or taken out. Null when nothing is left.
    public static string? PluginFolders(string? current,string folder,bool add)
    {
        var folders=(current ?? "").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Where(f=>!f.Equals(folder,StringComparison.OrdinalIgnoreCase)).ToList();
        if(add && PluginNameable(folder))folders.Add(folder);
        return folders.Count==0 ? null : string.Join(Path.PathSeparator,folders);
    }

    // Files a person would look at in the guide window: the usual models, plus every guide already written.
    public IReadOnlyList<string> Known(IEnumerable<string>? seen=null)
    {
        var ids=new List<string>(DefaultAliases.Values);
        try
        {
            if(Directory.Exists(Folder))
                ids.AddRange(Directory.EnumerateFiles(Folder,"claude-*.md").Select(Path.GetFileNameWithoutExtension)
                    .OfType<string>().Where(name=>Normalize(name)==name));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        if(seen!=null)ids.AddRange(seen.Where(id=>Normalize(id)==id));
        return ids.Distinct(StringComparer.Ordinal).ToList();
    }
}
