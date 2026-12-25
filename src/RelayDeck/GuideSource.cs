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
}

// Anthropic's prompting page for one model, reduced to the parts a guide file can be made of.
// The pages say to add a text only where its behavior is seen, so each section keeps its situation.
internal sealed record OfficialGuide(string Model,string Title,string? Effort,IReadOnlyList<GuideSection> Sections)
{
    const int MaxPage=512*1024,MaxText=4000;
    const RegexOptions Loose=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    static readonly Regex Fence=new(@"^(\s*)(`{3,}|~{3,})\s*(\S*)"),Heading=new(@"^(#{1,6})\s+(.+?)\s*#*\s*$"),
        Bullet=new(@"^\s*[*+-]\s+(.+?):\s*\[([^\]]+)\]\([^)\s]+\)\s*$"),
        TableRow=new(@"^\s*\|\s*(.+?)\s*\|\s*\[([^\]]+)\]\([^)\s]+\)[^|]*\|\s*$"),
        Link=new(@"\[([^\]]*)\]\([^)]*\)"),
        DefaultLevel=new(@"`(low|medium|high|xhigh|max)`,? (?:is )?the default",Loose),
        StartLevel=new(@"\bStart (?:at|with) `(low|medium|high|xhigh|max)`",Loose);
    // What a page says you would see, matched to what GuideDigest counts. A page worded
    // another way matches nothing, and its sections are then left for a person to pick.
    static readonly (string Signal,Regex Says)[] Behaviors=[
        ("earlyStop",new(@"\b(ends?|stops?) before the work is done\b|\bleaves? work unfinished\b",Loose)),
        ("approvalOnly",new(@"\basks? for (approvals?|permission)\b|\basks? too many questions\b",Loose)),
        ("silentTurn",new(@"\blooks? silent\b|\bbefore it (says anything|tells the user)\b",Loose))];
    internal static IReadOnlyList<string> SignalsOf(string situation)=>
        Behaviors.Where(b=>b.Says.IsMatch(situation)).Select(b=>b.Signal).ToArray();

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
    public static async Task<string?> Download(string id,CancellationToken token)
    {
        if(ModelGuides.Normalize(id)!=id)throw new ArgumentException(null,nameof(id));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var client=new HttpClient(Transport(),true) {Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Get,Address(id));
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
        return new(id,title,effort,parts.Where(p=>p.Texts.Count>0)
            .Select(p=>new GuideSection(p.Title,situations.GetValueOrDefault(p.Title,""),p.Texts)).ToArray());
    }
}

// What RelayDeck knows about a guide file it filled: which sections are in it and what it last wrote there.
internal sealed class GuideOrigin
{
    public DateTimeOffset? Checked { get; set; }      // when the page was last read
    public string Written { get; set; }="";           // hash of the text RelayDeck last put in the file
    public List<string> Sections { get; set; }=[];    // the page sections that text was made of
    public bool Manual { get; set; }                  // a person picked the sections
    public string? Effort { get; set; }               // the effort level the page starts from
    // "missing": no page for the model; "unreachable"; "changed": the page lost its texts; "unwritable": the file could not be saved
    public string Problem { get; set; }="";
}
// Removed: a person deleted or emptied the file RelayDeck had filled, so it is not filled again.
internal enum FillOutcome { Unchanged,Written,Kept,NoPage,Failed,NoTexts,Removed }
internal sealed record FillResult(string Model,FillOutcome Outcome,int Sections);
internal enum GuideOwner { Nobody,RelayDeck,Person }

// Fills guide files from the official pages. A file a person wrote or changed is never overwritten
// unless they ask, and a file is only rewritten when its text would change, so sessions aren't given it again.
internal sealed class GuideSources(ModelGuides guides)
{
    // A behavior counts as seen when it turned up this often, in this many separate sessions, in the period read.
    internal const int MinCount=3,MinSessions=2;
    static readonly object gate=new();
    string StateFile=>Path.Combine(guides.Folder,"sources.json");

    public Dictionary<string,GuideOrigin> Load()
    {
        try
        {
            var file=new FileInfo(StateFile);
            if(file.Exists && file.Length<=1024*1024 &&
                JsonSerializer.Deserialize<Dictionary<string,GuideOrigin>>(File.ReadAllBytes(file.FullName)) is {} all)
                return new(all.Where(p=>p.Value!=null && ModelGuides.Normalize(p.Key)==p.Key),StringComparer.Ordinal);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
        return new(StringComparer.Ordinal);
    }
    void Save(Dictionary<string,GuideOrigin> all)=>
        ModelGuides.Put(StateFile,JsonSerializer.Serialize(all,new JsonSerializerOptions {WriteIndented=true}));

    public static bool Observed(ModelDigest? digest,GuideSection section)=>section.Signals.Any(signal=>
        digest!=null && digest.Signals.TryGetValue(signal,out var seen) && seen.Count>=MinCount && seen.Sessions>=MinSessions);

    // A section stays once it is in the file, so a text isn't taken out again because it worked.
    // Unless a person picked the sections, one is added when its behavior is seen.
    public static IReadOnlyList<string> Choose(OfficialGuide page,GuideOrigin origin,ModelDigest? digest)=>
        page.Sections.Where(s=>origin.Sections.Contains(s.Title) || (!origin.Manual && Observed(digest,s))).Select(s=>s.Title).ToArray();

    // The page's own words, in page order. A text that would take the file past the hook limit is left out.
    public static string Compose(OfficialGuide page,IReadOnlyCollection<string> titles)
    {
        var text=new StringBuilder();
        foreach(string piece in page.Sections.Where(s=>titles.Contains(s.Title)).SelectMany(s=>s.Texts))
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
        {} text when origin!=null && origin.Written==Hash(text) => GuideOwner.RelayDeck,
        _ => GuideOwner.Person
    };

    // Puts the chosen sections of the page into the model's guide file.
    // picked: the person's own choice of sections. automatic: go back to choosing by what is seen.
    // replace: the person agreed to lose what they wrote in the file.
    public FillResult Apply(string id,OfficialGuide page,ModelDigest? digest,IReadOnlyCollection<string>? picked=null,
        bool automatic=false,bool replace=false)
    {
        lock(gate)
        {
            var all=Load();
            if(!all.TryGetValue(id,out var origin))all[id]=origin=new();
            origin.Checked=DateTimeOffset.UtcNow;
            origin.Effort=page.Effort;
            origin.Problem="";
            bool asked=picked!=null || automatic; // from the picker, as opposed to a run over every model
            // A page that offers no text at all, where it offered some before, has more likely
            // been laid out anew than withdrawn everything. The file keeps what it has.
            if(!asked && page.Sections.Count==0 && origin.Sections.Count>0)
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
            // A person deleted or emptied the file RelayDeck had filled. That is their choice of
            // no text, and it stands until they pick sections again.
            if(!asked && current=="" && origin.Written!="" && origin.Written!=Hash(""))
            {
                origin.Manual=true;
                origin.Sections=[];
                origin.Written=Hash("");
                Save(all);
                return new(id,FillOutcome.Removed,0);
            }
            var choice=new GuideOrigin {Manual=picked!=null || (!automatic && origin.Manual),
                Sections=picked?.ToList() ?? (automatic ? new List<string>() : origin.Sections)};
            var chosen=Choose(page,choice,digest);
            string text=Compose(page,chosen);
            bool changed=Hash(current)!=Hash(text);
            // A file that already holds what would be written needs no consent, and taking it as
            // RelayDeck's own mends a record that was not saved after the file was.
            if(changed && current!="" && origin.Written!=Hash(current) && !replace)
            {
                Save(all);
                return new(id,FillOutcome.Kept,origin.Sections.Count);
            }
            if(changed)ModelGuides.Put(guides.PathOf(id),text=="" ? "" : text.ReplaceLineEndings("\r\n")+"\r\n");
            origin.Manual=choice.Manual;
            origin.Sections=chosen.ToList();
            origin.Written=Hash(text);
            Save(all);
            return new(id,changed ? FillOutcome.Written : FillOutcome.Unchanged,chosen.Count);
        }
    }

    void Note(string id,string problem)
    {
        lock(gate)
        {
            var all=Load();
            if(!all.TryGetValue(id,out var origin))all[id]=origin=new();
            origin.Problem=problem;
            try { Save(all); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        }
    }

    // The model's page, read now. Null when there is none. Throws when the site can't be reached or sent something else.
    public async Task<OfficialGuide?> Page(string id,CancellationToken token)=>
        await OfficialGuide.Download(id,token).ConfigureAwait(false) is {} markdown ? OfficialGuide.Parse(id,markdown) : null;

    public async Task<FillResult> Refresh(string id,ModelDigest? digest,CancellationToken token)
    {
        OfficialGuide? page;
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
        try { return Apply(id,page,digest); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {
            Note(id,"unwritable");
            return new(id,FillOutcome.Failed,0);
        }
    }

    // Every model that had a session of its own in the period, and every file filled before.
    public async Task<IReadOnlyList<FillResult>> Run(GuideDigest digest,CancellationToken token)
    {
        var results=new List<FillResult>();
        foreach(string id in digest.Models.Where(m=>m.MainTurns>0).Select(m=>m.Model).Concat(Load().Keys)
            .Where(id=>ModelGuides.Normalize(id)==id).Distinct(StringComparer.Ordinal).ToArray())
        {
            token.ThrowIfCancellationRequested();
            results.Add(await Refresh(id,digest.Models.FirstOrDefault(m=>m.Model==id),token).ConfigureAwait(false));
        }
        return results;
    }
}
