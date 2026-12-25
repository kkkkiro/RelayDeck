using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RelayDeck;

// One section of a prompting page: the situation the page says it answers, and the text it offers for a system prompt.
internal sealed record GuideSection(string Title,string Situation,IReadOnlyList<string> Texts)
{
    // The behaviors GuideDigest counts that this section is about.
    public IReadOnlyList<string> Signals { get; }=OfficialGuide.SignalsOf(Situation);
    // What the page says there in prose, kept for a section that offers no text of its own.
    public string Advice { get; init; }="";
    // The text is Claude's rendering of that advice, not the page's own words.
    public bool Rendered { get; init; }
    // The section is about how a person at the other end is treated, which a subagent does not have.
    public bool ForPeople=>Signals.Count>0 && Signals.All(signal=>signal is "approvalOnly" or "silentTurn");
}

// Anthropic's prompting page for one model, reduced to the parts a guide file can be made of.
// The pages say to add a text only where its behavior is seen, so each section keeps its situation.
internal sealed record OfficialGuide(string Model,string Title,string? Effort,IReadOnlyList<GuideSection> Sections)
{
    // Sections the page links to a counted behavior and gives advice for, without a text to put in a system prompt.
    public IReadOnlyList<GuideSection> Advised { get; init; }=[];
    // The page itself, for reading a person's own instructions against it.
    public string Body { get; init; }="";
    // The model whose page this is, when the model has none of its own and the list of pages names it beside that one.
    public string? From { get; init; }
    const int MaxPage=512*1024,MaxText=4000,MaxAdvice=4000;
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    static readonly Regex Fence=new(@"^(\s*)(`{3,}|~{3,})\s*(\S*)"),Heading=new(@"^(#{1,6})\s+(.+?)\s*#*\s*$"),
        Bullet=new(@"^\s*[*+-]\s+(.+?):\s*\[([^\]]+)\]\([^)\s]+\)\s*$"),
        TableRow=new(@"^\s*\|\s*(.+?)\s*\|\s*\[([^\]]+)\]\([^)\s]+\)[^|]*\|\s*$"),
        Link=new(@"\[([^\]]*)\]\([^)]*\)"),
        DefaultLevel=new(@"`(low|medium|high|xhigh|max)`,? (?:is )?the default",Loose),
        StartLevel=new(@"\bStart (?:at|with) `(low|medium|high|xhigh|max)`",Loose);
    // What a page says you would see, matched to what GuideDigest counts. A page worded
    // another way matches nothing, and its sections are then left for a person to pick.
    // Reading: the count alone can't tell the behavior from what a person set up on purpose, so a text is
    // added for it only when Claude has read the places.
    static readonly (string Signal,Regex Says,bool Reading)[] Behaviors=[
        ("earlyStop",new(@"\b(ends?|stops?) before the work is done\b|\bleaves? work unfinished\b",Loose),false),
        ("approvalOnly",new(@"\basks? for (approvals?|permission)\b|\basks? too many questions\b",Loose),false),
        ("silentTurn",new(@"\blooks? silent\b|\bbefore it (says anything|tells the user)\b",Loose),false),
        ("heavyDelegation",new(@"\b(starts?|spawns?|launch(es)?|uses?) (too many|more|unneeded|unnecessary) (sub-?agents|agents)\b|\bover-?delegat\w*|\bdelegates? (too much|too often|more than)\b",Loose),true)];
    internal static IReadOnlyList<string> SignalsOf(string situation)=>
        Behaviors.Where(b=>b.Says.IsMatch(situation)).Select(b=>b.Signal).ToArray();
    // The behaviors a text is added for on the count alone, and so the ones every text is measured against.
    internal static readonly IReadOnlyList<string> Counted=Behaviors.Where(b=>!b.Reading).Select(b=>b.Signal).ToArray();
    internal static bool NeedsReading(string signal)=>Behaviors.Any(b=>b.Signal==signal && b.Reading);

    // The documentation site serves every page as Markdown under the same address with ".md".
    public static string Address(string id)=>ModelGuides.Page(id)+".md";

    // The page is public, so it is read anonymously over HTTPS. No cookie or credential is sent,
    // the request names RelayDeck as what it is, and nothing about the person or their sessions is in it.
    internal static Func<HttpMessageHandler> Transport=()=>new SocketsHttpHandler {
        UseCookies=false,Credentials=null,PreAuthenticate=false,AllowAutoRedirect=true,MaxAutomaticRedirections=3,
        ConnectTimeout=TimeSpan.FromSeconds(10)
    };
    static bool Trusted(Uri? uri)=>uri is {Scheme:"https",IsDefaultPort:true,UserInfo:""} &&
        uri.Host is "platform.claude.com" or "docs.claude.com" or "docs.anthropic.com";

    // The page as Markdown, or null when there is no prompting page for this model.
    public static Task<string?> Download(string id,CancellationToken token)=>
        ModelGuides.Normalize(id)==id ? Fetch(Address(id),token) : throw new ArgumentException(null,nameof(id));

    // The page that lists every model's page. A model without a page of its own may be named there beside another's.
    internal static string ListAddress=>ModelGuides.Docs[..^"prompting-".Length]+"claude-prompting-best-practices.md";
    public static Task<string?> List(CancellationToken token)=>Fetch(ListAddress,token);
    static readonly Regex Listed=new(@"^\s*\|\s*\[[^\]]*\]\([^)\s]*/prompting-(claude-[a-z0-9-]+)\)([^|]*)\|"),
        Named=new(@"\bClaude\s+([A-Za-z]+)\s+(\d+(?:\.\d+)*)");
    // From the list of pages: the models a row says its page is "also" for, each with the model whose page it is.
    internal static IReadOnlyDictionary<string,string> Shared(string list)
    {
        var shared=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(string line in list.ReplaceLineEndings("\n").Split('\n'))
        {
            if(Listed.Match(line) is not {Success:true} row || row.Groups[2].Value.IndexOf("also",StringComparison.OrdinalIgnoreCase) is not (>=0 and var at))continue;
            foreach(Match name in Named.Matches(row.Groups[2].Value[at..]))
                if(ModelGuides.Normalize("claude-"+name.Groups[1].Value+"-"+name.Groups[2].Value.Replace('.','-')) is {} other && other!=row.Groups[1].Value)
                    shared.TryAdd(other,row.Groups[1].Value);
        }
        return shared;
    }

    static async Task<string?> Fetch(string address,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var client=new HttpClient(Transport(),true) {Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Get,address);
        request.Headers.UserAgent.ParseAdd("RelayDeck/"+(Version.TryParse(AppRelease.Current.Split('-')[0],out var v) ? v.ToString() : "0"));
        request.Headers.Accept.ParseAdd("text/markdown");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false);
        if(!Trusted(response.RequestMessage?.RequestUri))throw new IOException("docs");
        if(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)return null;
        if(response.StatusCode!=HttpStatusCode.OK)throw new IOException("docs");
        if(response.Content.Headers.ContentType?.MediaType is not ("text/markdown" or "text/plain"))throw new InvalidDataException();
        if(response.Content.Headers.ContentLength is {} length && length>MaxPage)throw new InvalidDataException();
        await using var body=await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var output=new MemoryStream();
        byte[] buffer=new byte[32768];
        int n;
        while((n=await body.ReadAsync(buffer,deadline.Token).ConfigureAwait(false))>0)
        {
            if(output.Length+n>MaxPage)throw new InvalidDataException();
            output.Write(buffer,0,n);
        }
        return Encoding.UTF8.GetString(output.ToArray());
    }

    static string Plain(string text)=>Link.Replace(text,"$1").Replace("`","").Replace("*","").Trim();
    // A block the page tells you to put in the system prompt, as it stands. Texts for a user message, a
    // reminder, a summarization prompt or a template with blanks are for a harness, not for a guide file.
    static bool Standing(string lead,string text)=>lead.Contains("system prompt",StringComparison.OrdinalIgnoreCase) &&
        text.Length is >0 and <=MaxText && !text.Contains("{{",StringComparison.Ordinal);

    sealed class Part(string title)
    {
        public readonly string Title=title;
        public readonly List<string> Texts=[];
        public readonly StringBuilder Prose=new();
        public bool Fenced; // has a block of its own, whether or not it is a text for a system prompt
    }

    public static OfficialGuide Parse(string id,string markdown)
    {
        string[] lines=markdown.ReplaceLineEndings("\n").Split('\n');
        int at=0;
        string title="",address="";
        if(lines.Length>0 && lines[0].Trim()=="---")
        {
            for(at=1;at<lines.Length && lines[at].Trim()!="---";at++)
            {
                if(lines[at].StartsWith("title:",StringComparison.OrdinalIgnoreCase))title=lines[at][6..].Trim().Trim('"');
                if(lines[at].StartsWith("url:",StringComparison.OrdinalIgnoreCase))address=lines[at][4..].Trim().Trim('"');
            }
            at++;
        }
        // A page that names another address is not this model's page, whatever the server answered.
        if(!address.EndsWith("/prompting-"+id,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        var situations=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var parts=new List<Part>();
        Part? part=null;
        string paragraph="",lead="";
        for(;at<lines.Length;at++)
        {
            string line=lines[at];
            if(Fence.Match(line) is {Success:true} fence)
            {
                string mark=fence.Groups[2].Value;
                int indent=fence.Groups[1].Length;
                var body=new List<string>();
                for(at++;at<lines.Length;at++)
                {
                    string inner=lines[at].Trim();
                    if(inner.Length>=mark.Length && inner.All(c=>c==mark[0]))break;
                    body.Add(lines[at].Length>=indent && string.IsNullOrWhiteSpace(lines[at][..indent]) ? lines[at][indent..] : lines[at].TrimStart());
                }
                string text=string.Join("\n",body).Trim();
                if(part!=null)part.Fenced=true;
                if(part!=null && fence.Groups[3].Value.Equals("text",StringComparison.OrdinalIgnoreCase) &&
                    Standing(paragraph!="" ? paragraph : lead,text))part.Texts.Add(text);
                paragraph=lead="";
                continue;
            }
            if(Heading.Match(line) is {Success:true} heading)
            {
                paragraph=lead="";
                if(heading.Groups[1].Length<=2)parts.Add(part=new(Plain(heading.Groups[2].Value)));
                continue;
            }
            if(line.Trim()=="")
            {
                if(paragraph!=""){lead=paragraph;paragraph="";}
                continue;
            }
            var row=Bullet.Match(line);
            if(!row.Success)row=TableRow.Match(line);
            if(row.Success)situations.TryAdd(Plain(row.Groups[2].Value),Plain(row.Groups[1].Value).TrimEnd('.',':'));
            paragraph=paragraph=="" ? line.Trim() : paragraph+" "+line.Trim();
            part?.Prose.Append(line).Append('\n');
        }
        string? effort=null;
        if(parts.FirstOrDefault(p=>p.Title.Contains("effort",StringComparison.OrdinalIgnoreCase)) is {} tuning)
        {
            string prose=tuning.Prose.ToString();
            effort=DefaultLevel.Match(prose) is {Success:true} usual ? usual.Groups[1].Value.ToLowerInvariant()
                : StartLevel.Match(prose) is {Success:true} first ? first.Groups[1].Value.ToLowerInvariant() : null;
        }
        string start=string.Join("\n",lines.Skip(lines.Length>0 && lines[0].Trim()=="---" ? Array.FindIndex(lines,1,l=>l.Trim()=="---")+1 : 0)).Trim();
        return new(id,title,effort,parts.Where(p=>p.Texts.Count>0)
            .Select(p=>new GuideSection(p.Title,situations.GetValueOrDefault(p.Title,""),p.Texts)).ToArray())
        {
            // Advice and nothing else: a section whose block is for a user message, or a template, is not advice in prose.
            Advised=parts.Where(p=>p.Texts.Count==0 && !p.Fenced && p.Prose.Length>0 && situations.TryGetValue(p.Title,out var says) && SignalsOf(says).Count>0)
                .DistinctBy(p=>p.Title).Select(p=>{
                    string prose=p.Prose.ToString().Trim();
                    return new GuideSection(p.Title,situations[p.Title],[]) {Advice=prose.Length>MaxAdvice ? prose[..MaxAdvice] : prose};
                }).ToArray(),
            Body=start
        };
    }
}

// A section RelayDeck added by itself: how often its behavior was seen then, and at each look since.
// The pages say to add one text for a behavior that is seen and to measure what it does.
internal sealed class SectionWatch
{
    public string Title { get; set; }="";
    public string Signal { get; set; }="";                    // the behavior it was added for
    public DateTimeOffset Added { get; set; }
    // Per 100 of the main turns a guide could reach in the seven days before, for each behavior a text can be added for.
    public Dictionary<string,double> Rates { get; set; }=[];
    public int Base { get; set; }              // the main turns those rates were out of. 0 in a record from before this was kept
    public List<SectionCheck> Checks { get; set; }=[];
    public string Text { get; set; }="";       // hash of the page's text on trial: another text starts over
    public DateTimeOffset Since { get; set; }  // sessions handed the guide from here on were reading that text
    public DateTimeOffset Next { get; set; }   // no look before this
    // The turns handed this text that a later reading no longer reaches back to, added up since the text went in or
    // since its last look. A model that is used little comes to its look once enough of them have come together.
    public DateTimeOffset Through { get; set; }  // turns that began before this are in the sums, or were read at a look
    public int KeptTurns { get; set; }
    public Dictionary<string,int> Kept { get; set; }=[];         // how often each behavior was counted in them
    // The sessions each showed in, as GuideDigest.SessionKey writes them: only as many as it takes to tell that
    // there were enough.
    public Dictionary<string,List<string>> KeptSessions { get; set; }=[];
}
internal sealed class SectionCheck
{
    public DateTimeOffset At { get; set; }
    public double Rate { get; set; }
    public int Turns { get; set; }
    public bool Better { get; set; }
    public string Rose { get; set; }="";       // another counted behavior that had gone up at this look
}
// A section taken out because its behavior did not go down. It is not added again by itself
// while the page offers the same text for it.
internal sealed class DroppedSection
{
    public string Title { get; set; }="";
    public string Text { get; set; }="";   // hash of the text that was tried
    public DateTimeOffset At { get; set; }
    public bool Fell { get; set; }         // its own behavior had gone down: it went for what rose beside it
    public string Rose { get; set; }="";
}
// What Claude said of a section when it was asked to read before the section was added.
// Kind: confirmed; unconfirmed (the places read did not show the behavior); covered, opposed (the person's own
// instructions already say the same, or the opposite); unclear (Claude answered and the answer could not be used).
internal sealed class SectionVerdict
{
    public string Title { get; set; }="";
    public string Text { get; set; }="";    // what was judged: hash of the section's text, or of its advice when it has no text
    public string Signal { get; set; }="";
    public string Kind { get; set; }="";
    public DateTimeOffset At { get; set; }
    public int Read { get; set; }           // places read
    public int Real { get; set; }           // of them, those that showed the behavior
    public int Sessions { get; set; }       // in this many sessions
    public DateTimeOffset Next { get; set; } // unconfirmed, unclear: not asked again before this
    public string Basis { get; set; }="";   // covered, opposed: the line of theirs that says so, as it read then
    public string File { get; set; }="";    // covered, opposed: where the person's instruction is
    public int Line { get; set; }
    public string Reason { get; set; }="";
    [System.Text.Json.Serialization.JsonIgnore] public bool Fresh { get; set; } // made in this run, and not yet in the record
}
// Claude's one or two sentences for a section whose page gives advice without a text.
internal sealed class Rendering
{
    public string Text { get; set; }="";
    public string Basis { get; set; }="";   // hash of the advice it was made from
    public DateTimeOffset At { get; set; }
}
// What was learned by reading before a run fills a model's file.
internal sealed class Judgement
{
    public readonly Dictionary<string,SectionVerdict> Verdicts=new(StringComparer.Ordinal);
    public readonly Dictionary<string,Rendering> Renderings=new(StringComparer.Ordinal);
    public bool Unanswered; // Claude could not be asked about a section that would have been added, or gave an answer that could not be used
}
// One line of the record of what was put in a guide file or taken out, and on what numbers.
// Kind: added, checked, removed, withdrawn (gone from the page), updated (the text to put in the file changed),
// renewed (the text of a section on trial changed, so its trial starts over), picked and automatic
// (a person's choice), cleared (a person deleted the file), unconfirmed and conflict (Claude read the
// places or the person's instructions, and the section was not added), unclear (its answer could not be used).
internal sealed class GuideChange
{
    public DateTimeOffset At { get; set; }
    public string Kind { get; set; }="";
    public string Section { get; set; }="";
    public string Signal { get; set; }="";
    public int Count { get; set; }
    public int Sessions { get; set; }
    public double? Before { get; set; }
    public double? Rate { get; set; }
    // checked: "better" or ""; removed: the behavior that went up, or ""; added: "read" when Claude read the places
    // (Count of Sessions then being those that showed it, of those read); conflict: "covered" or "opposed"
    public string Note { get; set; }="";
    public int Real { get; set; }   // added after reading, unconfirmed: the places that showed the behavior
    public int Read { get; set; }   // of this many read
    public int Turns { get; set; }  // added: the main turns the count was out of; checked, removed: those the look was on
    public bool Fell { get; set; }  // checked, removed: the section's own behavior had gone down
    public string Rose { get; set; }=""; // checked, removed: another counted behavior that had gone up
}

// What RelayDeck knows about a guide file it filled: which sections are in it and what it last wrote there.
internal sealed class GuideOrigin
{
    public DateTimeOffset? Checked { get; set; }      // when the page was last read
    public string Written { get; set; }="";           // hash of the text RelayDeck last put in the file
    public string Pending { get; set; }="";           // hash of a text it was about to put there when this was saved
    public Dictionary<string,string> Texts { get; set; }=[]; // hash of each section's text as it was put there, by title
    public List<string> Sections { get; set; }=[];    // the page sections that text was made of
    public bool Manual { get; set; }                  // a person picked the sections
    public string? Effort { get; set; }               // the effort level the page starts from
    public string? Page { get; set; }                 // the model whose page was read, when this model has none of its own
    // "missing": no page for the model; "unreachable"; "changed": the page lost its texts; "unwritable": the file could not be saved
    public string Problem { get; set; }="";
    public List<SectionWatch> Watch { get; set; }=[];
    public List<DroppedSection> Dropped { get; set; }=[];
    public DateTimeOffset? LastAdded { get; set; }    // when a section was last added without a person asking
    public List<GuideChange> History { get; set; }=[];
    public List<SectionVerdict> Verdicts { get; set; }=[];           // what Claude last said of a section, one each
    public Dictionary<string,Rendering> Renderings { get; set; }=[]; // by title, for sections that have advice and no text
}
// Removed: a person deleted or emptied the file RelayDeck had filled, so it is not filled again.
// NoRecord: the record of what was filled can't be read, so nothing is touched.
internal enum FillOutcome { Unchanged,Written,Kept,NoPage,Failed,NoTexts,Removed,NoRecord }
// Added, Dropped: sections put in for a behavior that was seen, and taken out because it did not go down.
// Doubted: sections left out in this run because of what Claude read. Unjudged: one was left out because Claude could not be asked.
// Few: the model ran in the period, but too few turns for a behavior of its to count as seen, so no text was looked for.
internal sealed record FillResult(string Model,FillOutcome Outcome,int Sections,int Added=0,int Dropped=0,int Doubted=0,bool Unjudged=false,bool Few=false);
internal enum GuideOwner { Nobody,RelayDeck,Person }

// Fills guide files from the official pages. A file a person wrote or changed is never overwritten
// unless they ask, and a file is only rewritten when its text would change, so sessions aren't given it again.
internal sealed class GuideSources(ModelGuides guides)
{
    // A behavior counts as seen when it turned up this often, in this many separate sessions, in the period read,
    // and the model ran at least this many turns of its own there. All of it among the turns a guide could reach.
    internal const int MinCount=3,MinSessions=2,MinTurns=20;
    // A section added for a behavior is looked at again after this long, once the turns that were handed its text
    // have come to this many since it went in, or since the look before. It stays when the behavior there is at most
    // this share of what it was. After this many looks without that, or one where another counted behavior rose by
    // this factor as well, it is taken out. One whose own behavior fell while another rose is looked at once more,
    // and goes when another has risen again.
    internal static readonly TimeSpan CheckAfter=TimeSpan.FromDays(7);
    internal const int CheckTurns=30,MaxFailed=2;
    internal const double Better=0.7,Worse=1.3;
    // One section for a model in the seven days a run reads, so that no turn is counted towards two of them and what
    // each one does can be told apart. A few hours under that, for the daily run that falls on the seventh day.
    internal static readonly TimeSpan AddEvery=TimeSpan.FromHours(7*24-4);
    // A turn older than this is added to what the record keeps of a section on trial: what was said after it is in by
    // then, and a run that is missed for a few days still finds it.
    internal static readonly TimeSpan Settle=TimeSpan.FromDays(3);
    const int MaxHistory=60;
    static readonly object gate=new();
    string StateFile=>Path.Combine(guides.Folder,"sources.json");
    string RunFile=>Path.Combine(guides.Folder,"state.json");

    // Up to when the last run over every model had read the sessions, and what it said it did. Null when none has
    // gone through, or the file can't be read. The daily run is a day after this, also when RelayDeck was closed in between.
    public (DateTimeOffset At,string Note)? LastRun()
    {
        try
        {
            var file=new FileInfo(RunFile);
            if(!file.Exists || file.Length>64*1024)return null;
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file.FullName));
            return doc.RootElement.ValueKind==JsonValueKind.Object && DateTimeOffset.TryParse(doc.RootElement.Str("lastRun"),
                System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var at)
                ? (at,doc.RootElement.Str("note")) : null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    // Written after every run that went through, also one that changed nothing.
    public void Ran(DateTimeOffset until,string note)
    {
        try { ModelGuides.Put(RunFile,JsonSerializer.Serialize(new {lastRun=until.ToString("o",System.Globalization.CultureInfo.InvariantCulture),note})); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
    }

    // The record, empty when there is none yet. Null when the file is there and can't be read: nothing may then
    // be saved over it, or one typing slip or a moment's lock would lose every model's record.
    public Dictionary<string,GuideOrigin>? Read()
    {
        for(int attempt=0;;attempt++)
        {
            try
            {
                var file=new FileInfo(StateFile);
                if(!file.Exists || file.Length==0)return new(StringComparer.Ordinal);
                if(file.Length>1024*1024 || JsonSerializer.Deserialize<Dictionary<string,GuideOrigin>>(File.ReadAllBytes(file.FullName)) is not {} all)return null;
                foreach(var origin in all.Values.OfType<GuideOrigin>())
                {
                    // A file written by hand, or by a release before these were kept.
                    origin.Sections=(origin.Sections ?? []).OfType<string>().ToList();
                    origin.Watch=(origin.Watch ?? []).Where(w=>w is {Title:not null,Signal:not null,Rates:not null,Checks:not null} && !w.Checks.Contains(null!)).ToList();
                    foreach(var watch in origin.Watch)
                    {
                        watch.Text??="";
                        if(watch.Since==default)watch.Since=watch.Added;
                        if(watch.Next==default)watch.Next=(watch.Checks.Count>0 ? watch.Checks[^1].At : watch.Added)+CheckAfter;
                        foreach(var check in watch.Checks)check.Rose??="";
                        // From before the turns were added up: those up to the last look were read at it.
                        if(watch.Through==default)watch.Through=watch.Checks.Count>0 && watch.Checks[^1].At>watch.Since ? watch.Checks[^1].At : watch.Since;
                        watch.Kept=new((watch.Kept ?? []).Where(k=>k.Value>0),StringComparer.Ordinal);
                        watch.KeptSessions=new(watch.KeptSessions ?? [],StringComparer.Ordinal);
                        if(watch.KeptTurns<0)watch.KeptTurns=0;
                    }
                    origin.Dropped=(origin.Dropped ?? []).Where(d=>d is {Title:not null,Text:not null}).ToList();
                    foreach(var gone in origin.Dropped)gone.Rose??="";
                    origin.History=(origin.History ?? []).Where(c=>c is {Kind:not null,Section:not null,Signal:not null,Note:not null}).ToList();
                    foreach(var change in origin.History)change.Rose??="";
                    origin.Written??="";
                    origin.Pending??="";
                    origin.Texts=new((origin.Texts ?? []).Where(t=>t.Value!=null),StringComparer.Ordinal);
                    origin.Verdicts=(origin.Verdicts ?? []).Where(v=>v is {Title:not null,Text:not null,Signal:not null,Kind:not null,Basis:not null,File:not null,Reason:not null}).ToList();
                    origin.Renderings=new((origin.Renderings ?? []).Where(r=>r.Value is {Text:not null,Basis:not null}),StringComparer.Ordinal);
                    origin.Problem??="";
                }
                return new(all.Where(p=>p.Value!=null && ModelGuides.Normalize(p.Key)==p.Key),StringComparer.Ordinal);
            }
            catch(JsonException) { return null; }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                if(attempt==2)return null;
                Thread.Sleep(60);
            }
        }
    }
    // For showing: an unreadable record shows as none.
    public Dictionary<string,GuideOrigin> Load()=>Read() ?? new(StringComparer.Ordinal);
    void Save(Dictionary<string,GuideOrigin> all)=>
        ModelGuides.Put(StateFile,JsonSerializer.Serialize(all,new JsonSerializerOptions {WriteIndented=true}));

    static bool Seen(ModelDigest digest,string signal)=>
        digest.Signals.TryGetValue(signal,out var seen) && seen.Count>=MinCount && seen.Sessions>=MinSessions;
    static double Rate(ModelDigest digest,string signal)=>digest.Signals.TryGetValue(signal,out var seen) ? seen.Per100 ?? 0 : 0;
    // The behavior of this section that was seen most, or null when none was seen enough. Read from the turns a
    // guide could reach: a text does nothing for a session that never uses a tool.
    // reading: Claude reads the places first, so the behaviors that can't be told by the count alone may count too.
    internal static string? Trigger(ModelDigest? digest,GuideSection section,bool reading=false)=>digest?.Reachable is not {} basis || basis.MainTurns<MinTurns ? null :
        section.Signals.Where(signal=>(reading || !OfficialGuide.NeedsReading(signal)) && Seen(basis,signal))
            .OrderByDescending(signal=>basis.Signals[signal].Count).FirstOrDefault();
    public static bool Observed(ModelDigest? digest,GuideSection section)=>Trigger(digest,section)!=null;

    internal static string TextOf(GuideSection section)=>Hash(string.Join("\n\n",section.Texts));
    // The text was taken out before for doing nothing, under this heading or another.
    public static bool Gone(GuideOrigin origin,GuideSection section)=>origin.Dropped.Any(d=>d.Text==TextOf(section));
    internal static bool Settled(SectionWatch watch)=>watch.Checks.LastOrDefault() is {Better:true,Rose:""};
    // How often turns ended with a question goes to Claude with the unneeded approvals, as something to weigh them by.
    internal static string Support(string signal,ModelDigest digest)=>
        signal=="approvalOnly" && digest.Reachable is {} reached && reached.Signals.GetValueOrDefault("questionEnd") is {} asks
            ? $"{asks.Count} of this model's {reached.MainTurns} main turns in the period ended with a question"+
                $" ({asks.Per100?.ToString("0.#",System.Globalization.CultureInfo.InvariantCulture) ?? "0"} in 100). The desktop app tells a session to end with a "+
                "question when the person has a decision to make, so ending with a question is not the behavior."
            : "";
    // Put before a text that is about a person at the other end. The same file is given to subagents, which have none.
    internal const string ForPeople="When you are working with a person directly, and not running as a subagent:";
    // What goes in the file for these sections, in page order: the page's own texts. A section about a person at
    // the other end goes in whole, with its scope said once before it.
    static IEnumerable<string> Pieces(OfficialGuide page,IReadOnlyCollection<string> titles)=>
        page.Sections.Where(s=>titles.Contains(s.Title)).SelectMany(s=>s.ForPeople ? [ForPeople+"\n"+string.Join("\n\n",s.Texts)] : (IEnumerable<string>)s.Texts);
    // How long a file may get by texts added on their own. A person's own choice may go up to what a hook can carry.
    internal const int Room=6000;
    // Whether these sections' texts all go in a file that is to stay this short.
    static bool Fits(OfficialGuide page,IReadOnlyCollection<string> titles,int limit=Room)
    {
        int length=0;
        foreach(string piece in Pieces(page,titles))
        {
            if(length+piece.Length+2>limit)return false;
            length+=piece.Length+(length>0 ? 2 : 0);
        }
        return true;
    }
    // Whether this section could still be added by itself to the file as it is made up now. For the picker.
    public static bool HasRoom(OfficialGuide page,GuideOrigin origin,string title)=>
        Fits(page,[..origin.Sections.Where(held=>held!=title && page.Sections.Any(s=>s.Title==held)),title]);

    // The page with the sections that have advice and no text of their own, for which Claude's sentences are
    // kept and the advice has not changed since. Those sections are then like any other.
    public static OfficialGuide WithRenderings(OfficialGuide page,GuideOrigin origin)=>page.Advised.Count==0 ? page : page with {
        Sections=[..page.Sections,..page.Advised.Where(s=>page.Sections.All(o=>o.Title!=s.Title) &&
            origin.Renderings.TryGetValue(s.Title,out var put) && put.Basis==Hash(s.Advice))
            .Select(s=>s with {Texts=[origin.Renderings[s.Title].Text],Rendered=true})]};

    // What the picker starts from: the sections the file is made of. What is seen and not in the file yet is told
    // beside its box, and is not ticked for the person: texts go in one at a time.
    public static IReadOnlyList<string> Choose(OfficialGuide page,GuideOrigin origin)=>
        page.Sections.Where(s=>origin.Sections.Contains(s.Title)).Select(s=>s.Title).ToArray();

    static void Log(GuideOrigin origin,GuideChange change)
    {
        origin.History.Add(change);
        if(origin.History.Count>MaxHistory)origin.History.RemoveRange(0,origin.History.Count-MaxHistory);
    }

    // A heading the page renamed, told by the same text under another title: the section goes on under the new one.
    public static void Carry(OfficialGuide page,GuideOrigin origin)
    {
        foreach(string title in origin.Sections.Where(title=>page.Sections.All(s=>s.Title!=title)).ToArray())
        {
            if(!origin.Texts.TryGetValue(title,out var hash) ||
                page.Sections.FirstOrDefault(s=>!origin.Sections.Contains(s.Title) && TextOf(s)==hash) is not {} moved)continue;
            origin.Sections[origin.Sections.IndexOf(title)]=moved.Title;
            foreach(var watch in origin.Watch.Where(w=>w.Title==title))watch.Title=moved.Title;
            origin.Texts.Remove(title);
            origin.Texts[moved.Title]=hash;
        }
    }

    // Keeps each section that is not settled in step with the page and the file. A section that was seen to
    // work only follows the page. theirs: the file held a person's own words until this run.
    // automatic: the person has just gone back to the automatic choice.
    static void Follow(OfficialGuide page,GuideOrigin origin,DateTimeOffset time,bool theirs,bool automatic)
    {
        foreach(var watch in origin.Watch)
        {
            string text=TextOf(page.Sections.First(s=>s.Title==watch.Title));
            bool renewed=watch.Text!="" && watch.Text!=text;
            watch.Text=text;
            if(Settled(watch))continue;
            if(renewed || theirs)
            {
                // The sessions read this text from now on. A text the page changed is another text to try,
                // against what was seen before the first one, and an earlier look says nothing about it.
                if(renewed)
                {
                    watch.Checks.Clear();
                    if(!origin.Manual)Log(origin,new() {At=time,Kind="renewed",Section=watch.Title,Signal=watch.Signal});
                }
                Restart(watch,time);
                continue;
            }
            // A time ahead of what a run could have set comes from a clock that was wrong once.
            if(watch.Since>time)watch.Since=time;
            if(watch.Through>time)watch.Through=time;
            // Nothing is judged on the click that goes back to the automatic choice: it waits a week from there.
            if(automatic || watch.Next>time+CheckAfter)watch.Next=time+CheckAfter;
        }
    }

    // The sessions read this text from here on: what was counted before says nothing about it.
    static void Restart(SectionWatch watch,DateTimeOffset time)
    {
        watch.Since=watch.Through=time;
        watch.Next=time+CheckAfter;
        watch.KeptTurns=0;
        watch.Kept.Clear();
        watch.KeptSessions.Clear();
    }
    // What the turns that were handed a section's text showed since it went in, or since its last look.
    sealed record Shown(int Turns,IReadOnlyDictionary<string,(int Count,int Sessions)> Signals)
    {
        public double Rate(string signal)=>Turns==0 || !Signals.TryGetValue(signal,out var seen) ? 0 : Math.Round(1000d*seen.Count/Turns)/10;
        public bool Seen(string signal)=>Signals.TryGetValue(signal,out var seen) && seen.Count>=MinCount && seen.Sessions>=MinSessions;
    }
    // Up to when a reading goes, for the turns of a watch: the time its sessions were read up to, where it says so.
    static DateTimeOffset ReadUntil(ModelDigest? all,DateTimeOffset time)=>all is {Until:var read} && read!=default && read<time ? read : time;
    // Adds up the turns that were handed a section's text: those the record keeps from the readings before, and those
    // this reading holds. The ones old enough are moved to the record here, each once, by when it began. A turn
    // that began after the sessions were read up to is left for the next reading, which has all of it. One reading
    // numbers its sessions afresh, so the record keeps the short keys of the sessions a behavior showed in.
    static Shown Gather(SectionWatch watch,ModelDigest? all,DateTimeOffset time)
    {
        var until=ReadUntil(all,time);
        if(until-Settle is var old && old>watch.Through)
        {
            if(all?.GuidedSince(watch.Since,watch.Through,old) is {} past)
            {
                watch.KeptTurns+=past.MainTurns;
                foreach(var (name,seen) in past.Signals)
                {
                    watch.Kept[name]=watch.Kept.GetValueOrDefault(name)+seen.Count;
                    if(!watch.KeptSessions.TryGetValue(name,out var held))watch.KeptSessions[name]=held=[];
                    foreach(string key in past.Marked?.GetValueOrDefault(name) ?? [])
                        if(held.Count<MinSessions && !held.Contains(key))held.Add(key);
                }
            }
            watch.Through=old;
        }
        var live=all?.GuidedSince(watch.Since,watch.Through,until<time ? until : DateTimeOffset.MaxValue);
        // In how many sessions: those of the record and of this reading together, and no fewer than this reading counted.
        int Sessions(string name)=>Math.Max(live?.Signals.GetValueOrDefault(name)?.Sessions ?? 0,
            (watch.KeptSessions.GetValueOrDefault(name) ?? []).Union(live?.Marked?.GetValueOrDefault(name) ?? []).Count());
        return new(watch.KeptTurns+(live?.MainTurns ?? 0),watch.Kept.Keys.Concat(live?.Signals.Keys ?? []).Distinct().ToDictionary(name=>name,name=>(
            watch.Kept.GetValueOrDefault(name)+(live?.Signals.GetValueOrDefault(name)?.Count ?? 0),Sessions(name))));
    }

    // Looks again at each section that was added for a behavior. A section whose behavior went down stays for good.
    // One that did nothing twice, or did nothing while another counted behavior rose, is taken out. One whose behavior
    // went down while another rose is looked at once more, and taken out when another has risen then too: a text is
    // not kept at the cost of another behavior, nor thrown out on one look that may be chance. Returns how many went.
    // Only the turns that were handed the guide since the text was put in the file are read for this, added up over
    // the runs since then.
    static int Evaluate(GuideOrigin origin,ModelDigest? all,List<string> sections,DateTimeOffset time)
    {
        int dropped=0;
        foreach(var watch in origin.Watch.ToArray())
        {
            if(Settled(watch))continue;
            var shown=Gather(watch,all,time);
            if(time<watch.Next || shown.Turns<CheckTurns)continue;
            double before=watch.Rates.GetValueOrDefault(watch.Signal),rate=shown.Rate(watch.Signal);
            bool better=rate<=before*Better;
            string rose=OfficialGuide.Counted.FirstOrDefault(other=>other!=watch.Signal && watch.Rates.ContainsKey(other) && shown.Seen(other) &&
                shown.Rate(other)>=Math.Max(watch.Rates[other]*Worse,watch.Rates[other]+1)) ?? "";
            watch.Checks.Add(new() {At=time,Rate=rate,Turns=shown.Turns,Better=better,Rose=rose});
            // The next look is on the turns from here on.
            watch.KeptTurns=0;
            watch.Kept.Clear();
            watch.KeptSessions.Clear();
            if(ReadUntil(all,time) is var read && read>watch.Through)watch.Through=read;
            watch.Next=time+CheckAfter;
            bool drop=rose!="" ? !better || watch.Checks.Count(c=>c.Rose!="")>=MaxFailed : !better && watch.Checks.Count(c=>!c.Better)>=MaxFailed;
            Log(origin,new() {At=time,Kind=drop ? "removed" : "checked",Section=watch.Title,Signal=watch.Signal,Before=before,Rate=rate,
                Note=drop ? rose : better ? "better" : "",Turns=shown.Turns,Fell=better,Rose=rose});
            if(!drop)continue;
            sections.Remove(watch.Title);
            origin.Watch.Remove(watch);
            origin.Dropped.RemoveAll(d=>d.Title==watch.Title || d.Text==watch.Text);
            origin.Dropped.Add(new() {Title=watch.Title,Text=watch.Text,At=time,Fell=better,Rose=rose});
            dropped++;
        }
        return dropped;
    }

    // Whether a section may be added by itself now, as far as the time since the last one goes.
    // A last addition that is still ahead comes from a clock that was wrong once, and does not hold the next one back.
    static bool Due(GuideOrigin origin,DateTimeOffset time)=>!(origin.LastAdded is {} last && last<=time && time-last<AddEvery);
    // The sections that could be added, the one whose behavior is seen most first. sections: what the file is made of now.
    // Advised sections that have no sentences yet are among them only for reading.
    static GuideSection[] Candidates(OfficialGuide page,GuideOrigin origin,ModelDigest? all,IReadOnlyCollection<string> sections,bool reading)=>
        all?.Reachable is not {} digest ? [] :
        page.Sections.Concat(reading ? page.Advised.Where(s=>page.Sections.All(o=>o.Title!=s.Title)) : [])
            .Where(s=>!sections.Contains(s.Title) && !Gone(origin,s) && Trigger(all,s,reading)!=null)
            .OrderByDescending(s=>digest.Signals[Trigger(all,s,reading)!].Count).ThenByDescending(s=>digest.Signals[Trigger(all,s,reading)!].Sessions).ToArray();

    // Adds the section whose behavior is seen most, and no more than that one: what each text does is told apart by
    // adding them one at a time. judged: what Claude said of the sections it read for. Then only a section it confirmed is added.
    // afresh: a person went back to the automatic choice with no text on trial, so the first one need not wait.
    static int Add(OfficialGuide page,GuideOrigin origin,ModelDigest? all,List<string> sections,DateTimeOffset time,Judgement? judged=null,bool afresh=false)
    {
        if(all?.Reachable is not {} digest || (!afresh && !Due(origin,time)))return 0;
        int added=0;
        foreach(var section in Candidates(page,origin,all,sections,judged!=null))
        {
            // An added text keeps the file short. One that does not fit would be on trial without a session ever reading it.
            if(!Fits(page,[..sections,section.Title]))continue;
            SectionVerdict? read=null;
            if(judged!=null && (!judged.Verdicts.TryGetValue(section.Title,out read) || read.Kind!="confirmed" || read.Text!=TextOf(section)))continue;
            string signal=Trigger(all,section,judged!=null)!;
            sections.Add(section.Title);
            origin.Watch.RemoveAll(w=>w.Title==section.Title);
            origin.Dropped.RemoveAll(d=>d.Title==section.Title);
            origin.Watch.Add(new() {Title=section.Title,Signal=signal,Added=time,Text=TextOf(section),Since=time,Through=time,Next=time+CheckAfter,
                Base=digest.MainTurns,Rates=OfficialGuide.Counted.Append(signal).Distinct().ToDictionary(name=>name,name=>Rate(digest,name))});
            Log(origin,new() {At=time,Kind="added",Section=section.Title,Signal=signal,Count=digest.Signals[signal].Count,Turns=digest.MainTurns,
                Sessions=digest.Signals[signal].Sessions,Rate=Rate(digest,signal),Note=read==null ? "" : "read",Real=read?.Real ?? 0,Read=read?.Read ?? 0});
            added++;
            break;
        }
        if(added>0)origin.LastAdded=time;
        return added;
    }

    // The page's own words, in page order. A text that would take the file past the hook limit is left out.
    public static string Compose(OfficialGuide page,IReadOnlyCollection<string> titles)
    {
        var text=new StringBuilder();
        foreach(string piece in Pieces(page,titles))
        {
            if(text.Length+piece.Length+2>ModelGuides.Limit)continue;
            if(text.Length>0)text.Append("\n\n");
            text.Append(piece);
        }
        return text.ToString();
    }

    static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n").Trim())));
    // The file's text, "" when there is none, or null when it can't be read (and so must not be replaced).
    string? Current(string id)
    {
        try
        {
            string path=guides.PathOf(id);
            return File.Exists(path) ? File.ReadAllText(path).Trim('\uFEFF').Trim() : "";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { return null; }
    }
    public GuideOwner Owner(string id,GuideOrigin? origin)=>Current(id) switch {
        "" => GuideOwner.Nobody,
        {} text when origin!=null && (origin.Written==Hash(text) || (origin.Pending!="" && origin.Pending==Hash(text))) => GuideOwner.RelayDeck,
        _ => GuideOwner.Person
    };

    // Puts the chosen sections of the page into the model's guide file.
    // picked: the person's own choice of sections. automatic: go back to choosing by what is seen.
    // replace: the person agreed to lose what they wrote in the file. now: the time of this run, for the checks.
    // judged: what Claude read for this run, when the person has turned that on. Then a section is added only if Claude confirmed it.
    // reading: the person has turned that on, for the click that goes back to the automatic choice, where nothing was read.
    public FillResult Apply(string id,OfficialGuide page,ModelDigest? digest,IReadOnlyCollection<string>? picked=null,
        bool automatic=false,bool replace=false,DateTimeOffset? now=null,Judgement? judged=null,bool reading=false)
    {
        lock(gate)
        {
            var time=now ?? DateTimeOffset.UtcNow;
            if(Read() is not {} all)return new(id,FillOutcome.NoRecord,0);
            var official=page; // as the page has it, before any sentences of Claude's
            GuideOrigin Open(Dictionary<string,GuideOrigin> record)
            {
                if(!record.TryGetValue(id,out var found))record[id]=found=new();
                found.Checked=time;
                found.Effort=page.Effort;
                found.Page=page.From;
                found.Problem="";
                return found;
            }
            var origin=Open(all);
            bool emptied=Emptied(official,origin);
            // Claude's sentences for advice that has no text, new ones first, and only while the advice is what it was made from.
            void Render(GuideOrigin of)
            {
                // What was said of a line of theirs holds while the line reads the same.
                of.Verdicts.RemoveAll(v=>v.Kind is "covered" or "opposed" && !GuideJudge.Stands(v.File,v.Line,v.Basis));
                if(judged!=null)foreach(var (title,put) in judged.Renderings)of.Renderings[title]=put;
                foreach(string title in of.Renderings.Keys.Where(title=>official.Advised.FirstOrDefault(s=>s.Title==title) is not {} advised ||
                    of.Renderings[title].Basis!=Hash(advised.Advice)).ToArray())of.Renderings.Remove(title);
            }
            Render(origin);
            page=WithRenderings(page,origin);
            bool asked=picked!=null || automatic; // from the picker, as opposed to a run over every model
            // A page that offers no text at all, where it offered some before, has more likely
            // been laid out anew than withdrawn everything. The file keeps what it has.
            if(!asked && emptied)
            {
                origin.Problem="changed";
                Save(all);
                return new(id,FillOutcome.NoTexts,origin.Sections.Count);
            }
            string? current=Current(id);
            if(current==null)
            {
                Save(all);
                return new(id,FillOutcome.Kept,origin.Sections.Count);
            }
            // A text that was written without its record following: the file is RelayDeck's own.
            if(origin.Pending!="" && Hash(current)==origin.Pending)origin.Written=origin.Pending;
            origin.Pending="";
            // A person deleted or emptied the file RelayDeck had filled. That is their choice of
            // no text, and it stands until they pick sections again.
            if(!asked && current=="" && origin.Written!="" && origin.Written!=Hash(""))
            {
                origin.Manual=true;
                origin.Sections=[];
                origin.Watch=[];
                origin.Written=Hash("");
                Log(origin,new() {At=time,Kind="cleared"});
                Save(all);
                return new(id,FillOutcome.Removed,0);
            }
            Carry(page,origin);
            var before=origin.Sections.ToList();
            bool wasManual=origin.Manual;
            // The file holds words RelayDeck did not put there, so the sessions were not reading the texts on trial.
            bool theirs=current!="" && origin.Written!=Hash(current);
            List<string> sections;
            int added=0,dropped=0,doubted=0;
            if(picked!=null)
            {
                var mine=page.Sections.Where(s=>picked.Contains(s.Title)).ToArray();
                sections=mine.Select(s=>s.Title).ToList();
                origin.Manual=true;
                origin.Dropped.RemoveAll(d=>sections.Contains(d.Title) || mine.Any(s=>TextOf(s)==d.Text));
                origin.Watch.RemoveAll(w=>!sections.Contains(w.Title));
                Follow(page,origin,time,theirs,false);
            }
            else
            {
                // Going back to the automatic choice keeps what was added that way and lets go of what a person picked.
                sections=(automatic ? before.Where(title=>origin.Watch.Any(w=>w.Title==title)) : before).ToList();
                if(automatic)origin.Manual=false;
                foreach(string title in sections.Where(title=>page.Sections.All(s=>s.Title!=title)).ToArray())
                {
                    sections.Remove(title);
                    Log(origin,new() {At=time,Kind="withdrawn",Section=title});
                }
                origin.Watch.RemoveAll(w=>!sections.Contains(w.Title));
                Follow(page,origin,time,theirs,automatic);
                if(!origin.Manual)
                {
                    // Nothing is judged on the click that returns to the automatic choice, nor over a person's own words.
                    if(!theirs && !automatic)dropped=Evaluate(origin,digest,sections,time);
                    // What Claude said in this run is kept, so that it is not asked the same again tomorrow.
                    if(judged!=null && !automatic)
                        foreach(var verdict in judged.Verdicts.Values.Where(v=>v.Fresh))
                        {
                            origin.Verdicts.RemoveAll(v=>v.Title==verdict.Title);
                            origin.Verdicts.Add(verdict);
                            if(verdict.Kind=="confirmed")continue;
                            // An answer that could not be used is not Claude's doubt: it shows as not asked.
                            if(verdict.Kind!="unclear")doubted++;
                            Log(origin,new() {At=time,Kind=verdict.Kind is "unconfirmed" or "unclear" ? verdict.Kind : "conflict",Section=verdict.Title,Signal=verdict.Signal,
                                Real=verdict.Real,Read=verdict.Read,Note=verdict.Kind is "unconfirmed" or "unclear" ? "" : verdict.Kind});
                        }
                    // The click back to the automatic choice does what a run would: one text, for what is seen most, and
                    // at once when no text added before it is still on trial. Where Claude is to read first, the click
                    // adds none on the count alone, and the next run reads and adds.
                    bool afresh=automatic && origin.Watch.All(Settled);
                    added=automatic && reading ? 0 : Add(page,origin,digest,sections,time,automatic ? null : judged,afresh);
                    // The run that reads need not wait either.
                    if(afresh && reading)origin.LastAdded=null;
                }
            }
            origin.Watch.RemoveAll(w=>!sections.Contains(w.Title));
            var chosen=page.Sections.Where(s=>sections.Contains(s.Title)).Select(s=>s.Title).ToArray();
            string text=Compose(page,chosen);
            bool changed=Hash(current)!=Hash(text);
            // A file that already holds what would be written needs no consent, and taking it as
            // RelayDeck's own mends a record that was not saved after the file was.
            if(changed && theirs && !replace)
            {
                // The file is a person's, so nothing worked out above is kept. The sections on trial wait:
                // the sessions are reading the person's words.
                if(Read() is not {} kept)return new(id,FillOutcome.NoRecord,0);
                origin=Open(kept);
                Render(origin);
                origin.Pending="";
                foreach(var watch in origin.Watch.Where(w=>!Settled(w)))Restart(watch,time);
                Save(kept);
                return new(id,FillOutcome.Kept,origin.Sections.Count);
            }
            bool same=before.Count==chosen.Length && before.All(chosen.Contains);
            if(picked!=null && (changed || !wasManual || !same))Log(origin,new() {At=time,Kind="picked",Count=chosen.Length});
            else if(automatic && (changed || wasManual))Log(origin,new() {At=time,Kind="automatic",Count=chosen.Length});
            else if(changed && !theirs && same)Log(origin,new() {At=time,Kind="updated",Count=chosen.Length});
            origin.Sections=chosen.ToList();
            origin.Texts=new(StringComparer.Ordinal);
            foreach(var section in page.Sections.Where(s=>chosen.Contains(s.Title)))origin.Texts.TryAdd(section.Title,TextOf(section));
            if(changed)
            {
                // The record as it stands first, naming the text about to be written. If the file can't be
                // written, nothing else has changed and the next run starts over. If the save after it fails,
                // the file is still known as RelayDeck's own.
                if(Read() is not {} standing)return new(id,FillOutcome.NoRecord,0);
                if(!standing.TryGetValue(id,out var noted))standing[id]=noted=new();
                // With what the file is known to hold now, which a save that failed after the last write may have left out.
                noted.Written=origin.Written;
                noted.Pending=Hash(text);
                Save(standing);
                ModelGuides.Put(guides.PathOf(id),text=="" ? "" : text.ReplaceLineEndings("\r\n")+"\r\n");
            }
            origin.Written=Hash(text);
            origin.Pending="";
            // A verdict is of no more use once its section is in the file, gone from the page, or another text than was judged.
            origin.Verdicts.RemoveAll(v=>v.Kind=="confirmed" || chosen.Contains(v.Title) || Judged(page,v.Title)!=v.Text);
            Save(all);
            return new(id,changed ? FillOutcome.Written : FillOutcome.Unchanged,chosen.Length,added,dropped,doubted,
                judged is {Unanswered:true} && added==0);
        }
    }

    internal static string AdviceOf(GuideSection section)=>"advice:"+Hash(section.Advice);
    // What a verdict of this section is said of, as the page and the sentences kept for it stand: its text, or its
    // advice while it has none. Null when the page has no such section.
    internal static string? Judged(OfficialGuide full,string title)=>full.Sections.FirstOrDefault(s=>s.Title==title) is {} section ? TextOf(section)
        : full.Advised.FirstOrDefault(s=>s.Title==title) is {} advised ? AdviceOf(advised) : null;
    // The page offers no text of its own, where the file was made of some: more likely laid out anew than emptied.
    // Sentences Claude put for advice are not the page's texts, and say nothing about that.
    static bool Emptied(OfficialGuide official,GuideOrigin origin)=>official.Sections.Count==0 && origin.Sections.Any(title=>!origin.Renderings.ContainsKey(title));
    // Has Claude read, for the sections that would be added, the places their behavior was counted and the person's
    // own instructions. Nothing is changed here: Apply keeps what was said. At most this many sections are asked
    // about in one run, the one seen most first, and the asking stops at the first that is confirmed.
    const int AskMost=2;
    async Task<Judgement> Judge(string id,OfficialGuide page,ModelDigest? digest,DateTimeOffset time,GuideJudge judge,
        IReadOnlyList<InstructionFile> files,CancellationToken token)
    {
        var result=new Judgement();
        if(digest==null || Read() is not {} all)return result;
        var origin=all.GetValueOrDefault(id) ?? new();
        // Where Apply would add nothing anyway, there is nothing to ask: a person's own choice or words, a section
        // added less than a day ago, a file that can't be read or that the person deleted, a page that lost its texts.
        if(origin.Manual || !Due(origin,time) || Owner(id,origin)==GuideOwner.Person || Emptied(page,origin) || Current(id) is not {} current)return result;
        string written=origin.Pending!="" && Hash(current)==origin.Pending ? origin.Pending : origin.Written;
        if(current=="" && written!="" && written!=Hash(""))return result;
        var full=WithRenderings(page,origin);
        Carry(full,origin);
        string[] held=origin.Sections.Where(title=>full.Sections.Any(s=>s.Title==title)).ToArray();
        int asked=0;
        foreach(var section in Candidates(full,origin,digest,held,true))
        {
            // Nothing is asked about a text that has no room in the file.
            if(!Fits(full,[..held,section.Title]))continue;
            string signal=Trigger(digest,section,true)!,text=Judged(full,section.Title)!;
            // What was said before stands while nothing it was said of has changed.
            if(origin.Verdicts.FirstOrDefault(v=>v.Title==section.Title && v.Text==text) is {} standing &&
                (standing.Kind is "unconfirmed" or "unclear" ? time<standing.Next && standing.At<=time
                    : standing.Kind is "covered" or "opposed" && GuideJudge.Stands(standing.File,standing.Line,standing.Basis)))
            {
                result.Verdicts[section.Title]=standing;
                continue;
            }
            if(asked++>=AskMost)break;
            // One of their files could not be read, and it may be the one that speaks of this: nothing is sent for an answer that could not be used.
            if(files.Any(f=>f.Unread))
            {
                result.Unanswered=true;
                break;
            }
            var verdict=new SectionVerdict {Title=section.Title,Text=text,Signal=signal,At=time,Fresh=true};
            // No answer at all: the section waits for the next run. An answer that can't be used would come the same
            // tomorrow, so it is noted, the section waits a week, and the next one is asked about.
            bool Lost(bool answered)
            {
                result.Renderings.Remove(section.Title);
                result.Unanswered=true;
                if(!answered)return true;
                verdict.Kind="unclear";
                verdict.Text=text;
                verdict.Next=time+CheckAfter;
                result.Verdicts[section.Title]=verdict;
                return false;
            }
            var excerpts=(digest.Samples.GetValueOrDefault(signal) ?? []).Select(GuideDigest.Excerpt).OfType<GuideExcerpt>().Take(GuideJudge.ReadMost).ToArray();
            // The places it was counted at can no longer be read: there is nothing to confirm it by.
            if(excerpts.Length==0)
            {
                Lost(true);
                continue;
            }
            if(await judge.Confirm(signal,excerpts,token,Support(signal,digest)).ConfigureAwait(false) is not {} reading)
            {
                if(Lost(judge.Answered))break;
                continue;
            }
            verdict.Read=reading.Read;
            verdict.Real=reading.Real;
            verdict.Sessions=reading.Sessions;
            if(reading.Real<MinCount || reading.Sessions<MinSessions)
            {
                verdict.Kind="unconfirmed";
                verdict.Next=time+CheckAfter;
                result.Verdicts[section.Title]=verdict;
                continue;
            }
            IReadOnlyList<string> texts=section.Texts;
            if(texts.Count==0)
            {
                if(await judge.Render(section.Situation,section.Advice,token).ConfigureAwait(false) is not {} put)
                {
                    if(Lost(judge.Answered))break;
                    continue;
                }
                result.Renderings[section.Title]=new() {Text=put,Basis=Hash(section.Advice),At=time};
                texts=[put];
                verdict.Text=Hash(put);
            }
            if(await judge.Conflict(texts,files,token).ConfigureAwait(false) is not {} clash)
            {
                if(Lost(judge.Answered))break;
                continue;
            }
            result.Verdicts[section.Title]=verdict;
            if(clash.Relation=="none")
            {
                verdict.Kind="confirmed";
                break;
            }
            // Their own instruction comes first. The text is not added, and they are told where it stands.
            result.Renderings.Remove(section.Title);
            verdict.Kind=clash.Relation;
            verdict.Text=text;
            verdict.Basis=clash.Basis;
            verdict.File=clash.File;
            verdict.Line=clash.Line;
            verdict.Reason=clash.Reason;
        }
        return result;
    }

    void Note(string id,string problem)
    {
        lock(gate)
        {
            if(Read() is not {} all)return;
            if(!all.TryGetValue(id,out var origin))all[id]=origin=new();
            origin.Problem=problem;
            try { Save(all); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        }
    }

    // What the list of pages said of models without a page of their own, kept for the length of a run.
    (DateTimeOffset At,IReadOnlyDictionary<string,string> Map)? listed;
    // The model's page, read now. Null when there is none. Throws when the site can't be reached or sent something else.
    public async Task<OfficialGuide?> Page(string id,CancellationToken token)
    {
        if(await OfficialGuide.Download(id,token).ConfigureAwait(false) is {} markdown)return OfficialGuide.Parse(id,markdown);
        // No page of its own. The list of pages says when another model's page is also for this one.
        if(listed is not {} known || DateTimeOffset.UtcNow-known.At>TimeSpan.FromMinutes(10) || DateTimeOffset.UtcNow<known.At)
        {
            if(await OfficialGuide.List(token).ConfigureAwait(false) is not {} list)return null;
            listed=known=(DateTimeOffset.UtcNow,OfficialGuide.Shared(list));
        }
        return known.Map.TryGetValue(id,out var other) && await OfficialGuide.Download(other,token).ConfigureAwait(false) is {} theirs
            ? OfficialGuide.Parse(other,theirs) with {Model=id,From=other} : null;
    }

    // judge, files: Claude reads before a section is added, when the person has turned that on. pages: the pages read in this run.
    public async Task<FillResult> Refresh(string id,ModelDigest? digest,CancellationToken token,DateTimeOffset? now=null,
        GuideJudge? judge=null,IReadOnlyList<InstructionFile>? files=null,Dictionary<string,OfficialGuide>? pages=null)
    {
        OfficialGuide? page;
        if(Read()==null)return new(id,FillOutcome.NoRecord,0);
        try { page=await Page(id,token).ConfigureAwait(false); }
        catch(Exception e) when(!token.IsCancellationRequested && e is HttpRequestException or IOException or InvalidDataException or
            OperationCanceledException or UnauthorizedAccessException or ArgumentException)
        {
            Note(id,"unreachable");
            return new(id,FillOutcome.Failed,0);
        }
        if(page==null)
        {
            Note(id,"missing");
            return new(id,FillOutcome.NoPage,0);
        }
        pages?.TryAdd(id,page);
        Judgement? judged=null;
        // Reading must not stop the rest of the run: without an answer the section waits for the next one.
        if(judge!=null)
            try { judged=await Judge(id,page,digest,now ?? DateTimeOffset.UtcNow,judge,files ?? [],token).ConfigureAwait(false); }
            catch(Exception e) when(!token.IsCancellationRequested && e is not OutOfMemoryException) { judged=new() {Unanswered=true}; }
        try { return Apply(id,page,digest,now:now,judged:judged); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            Note(id,"unwritable");
            return new(id,FillOutcome.Failed,0);
        }
    }

    // How many proposals the last run made that were not there before it.
    public int NewProposals { get; private set; }

    // Every model that had a session of its own in the period, and every file filled before.
    // judge, files: Claude and the person's own instruction files, when the person has turned reading on.
    public async Task<IReadOnlyList<FillResult>> Run(GuideDigest digest,CancellationToken token,DateTimeOffset? now=null,
        GuideJudge? judge=null,IReadOnlyList<InstructionFile>? files=null)
    {
        // What the Agent tool's short model names ran as, so that a subagent is given the guide of its real model.
        try { guides.Learn(digest.Aliases); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        var results=new List<FillResult>();
        var pages=new Dictionary<string,OfficialGuide>(StringComparer.Ordinal);
        foreach(string id in digest.Models.Where(m=>m.MainTurns>0).Select(m=>m.Model).Concat(Load().Keys)
            .Where(id=>ModelGuides.Normalize(id)==id).Distinct(StringComparer.Ordinal).ToArray())
        {
            token.ThrowIfCancellationRequested();
            var model=digest.Models.FirstOrDefault(m=>m.Model==id);
            results.Add(await Refresh(id,model,token,now,judge,files,pages).ConfigureAwait(false) with {Few=model is {MainTurns:>0} and not {Reachable.MainTurns:>=MinTurns}});
        }
        NewProposals=0;
        if(Read() is {} state)
        {
            // A model whose texts the person picks is not looked over for a new one, however much it ran.
            for(int i=0;i<results.Count;i++)
                if(results[i].Few && state.GetValueOrDefault(results[i].Model) is {Manual:true})results[i]=results[i] with {Few=false};
            try { NewProposals=await Propose(digest,state,pages,now ?? DateTimeOffset.UtcNow,judge,files ?? [],token).ConfigureAwait(false); }
            catch(Exception e) when(!token.IsCancellationRequested && e is IOException or UnauthorizedAccessException) { }
        }
        return results;
    }

    // What is put to the person and not changed here: an effort level other than the page's, a refusal or an
    // output limit that keeps coming, an official text their own instructions already cover or oppose, and,
    // when Claude reads, lines of theirs the model's page says no longer suit it. Returns how many are new.
    async Task<int> Propose(GuideDigest digest,Dictionary<string,GuideOrigin> state,IReadOnlyDictionary<string,OfficialGuide> pages,
        DateTimeOffset time,GuideJudge? judge,IReadOnlyList<InstructionFile> files,CancellationToken token)
    {
        var store=new GuideProposals(guides);
        var book=store.Load();
        var before=book.Items.GroupBy(p=>p.Key()).ToDictionary(g=>g.Key,g=>g.First().At);
        var items=new List<GuideProposal>();
        foreach(var model in digest.Models.Where(m=>m.MainTurns>=MinTurns))
        {
            double rows=model.Effort.Values.Sum();
            if(state.GetValueOrDefault(model.Model)?.Effort is {} start && rows>0 &&
                model.Effort.OrderByDescending(e=>e.Value).ThenBy(e=>e.Key,StringComparer.Ordinal).First() is var most && most.Key!=start && most.Value/rows>=0.5)
                items.Add(new() {Model=model.Model,Kind="effort",Used=most.Key,Official=start,Share=Math.Round(100*most.Value/rows)});
            foreach(string kind in new[]{"refusal","maxTokens"})
                if(Seen(model,kind))items.Add(new() {Model=model.Model,Kind=kind,Count=model.Signals[kind].Count,Sessions=model.Signals[kind].Sessions});
        }
        // A text held back for a line of theirs, while that line reads the same and the text is the one that was judged.
        foreach(var (id,origin) in state)
            foreach(var verdict in origin.Verdicts.Where(v=>v.Kind is "covered" or "opposed" && !origin.Sections.Contains(v.Title) &&
                GuideJudge.Stands(v.File,v.Line,v.Basis) && (!pages.TryGetValue(id,out var read) || Judged(WithRenderings(read,origin),v.Title)==v.Text)))
                items.Add(new() {Model=id,Kind="conflict",Section=verdict.Title,File=verdict.File,Line=verdict.Line,Reason=verdict.Reason,Used=verdict.Kind,Basis=verdict.Basis});
        // Their instructions are read against a model's page once, and again only when either has changed. What was
        // said of a line goes once the line reads otherwise, whether or not they are read again. The index of what
        // Claude remembers is not theirs to reword, and changes too often to read a page against.
        var own=files.Where(f=>!f.Memory).ToArray();
        var kept=book.Items.Where(p=>p.Kind=="instruction" && GuideJudge.Stands(p.File,p.Line,p.Basis)).ToArray();
        foreach(var (id,page) in pages)
        {
            var standing=kept.Where(p=>p.Model==id).ToArray();
            string basis=GuideJudge.Basis(own,Hash(page.Body));
            if(judge==null || own.Length==0 || digest.Models.FirstOrDefault(m=>m.Model==id) is not {} ran || ran.MainTurns<MinTurns ||
                book.Reviewed.GetValueOrDefault(id)==basis)
            {
                items.AddRange(standing);
                continue;
            }
            token.ThrowIfCancellationRequested();
            IReadOnlyList<GuideProposal>? found=null;
            try { found=await judge.Review(id,page.Body,own,token).ConfigureAwait(false); }
            catch(Exception e) when(!token.IsCancellationRequested && e is not OutOfMemoryException) { }
            if(found==null)
            {
                items.AddRange(standing);
                continue;
            }
            book.Reviewed[id]=basis;
            items.AddRange(found);
        }
        // A model whose page was not read in this run keeps what was said of the person's lines.
        items.AddRange(kept.Where(p=>!pages.ContainsKey(p.Model)));
        foreach(var item in items)item.At=before.GetValueOrDefault(item.Key(),time);
        int fresh=items.Count(p=>!before.ContainsKey(p.Key()));
        book.Items=items;
        store.Save(book);
        return fresh;
    }
}
