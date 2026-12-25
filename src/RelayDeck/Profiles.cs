using System.Globalization;
using System.Text.Json;

namespace RelayDeck;

internal sealed record Profile(string Label, string Directory);
internal sealed class Preferences
{
    public string Folder { get; set; } = "";
    public string Executable { get; set; } = "";
    public int Interval { get; set; } = 5;
    public bool ShowRemainingTime { get; set; } = true;
    public bool ShowUsed { get; set; }
    public bool KeepInTray { get; set; }
    public bool LoginLinkAsked { get; set; }
    public bool MatchWeb { get; set; } = true;
    public bool LimitNotifications { get; set; }
    public int BackupDays { get; set; }
    public int BackupMiB { get; set; }
    internal static readonly int[] DayOptions=[0,7,30,90,180,365];
    internal static readonly int[] SizeOptions=[0,128,256,512,1024,2048];
    public bool TerminalMode { get; set; }
    public bool? DesktopShare { get; set; }
    public bool AutoSwitch { get; set; }
    public bool PreferSoonestReset { get; set; }
    public bool ApplyModelGuides { get; set; }
    public bool FillModelGuides { get; set; }
    // Before a text is added by itself, Claude reads short excerpts of the sessions and the person's own instruction files.
    public bool JudgeModelGuides { get; set; }
    public string GuideJudgeModel { get; set; } = "haiku";
    public HashSet<string> SwitchAccounts { get; set; } = [];
    public List<Profile> Profiles { get; set; } = [];
    public HashSet<string> ResetWebProfiles { get; set; } = [];
    public bool Share { get; set; } = true;
    // A missing list inherits the old dashboard switch until the first row is changed.
    public HashSet<string>? DesktopMembers { get; set; }
    public HashSet<string>? TerminalMembers { get; set; }
    public bool MergeDesktop(Profile p)=>DesktopMembers?.Contains(Normalize(p.Directory)) ?? DesktopShare ?? Share;
    public bool MergeTerminal(Profile p)=>TerminalMembers?.Contains(Normalize(p.Directory)) ?? Share;
    public bool Merges(Profile p,bool terminal)=>terminal ? MergeTerminal(p) : MergeDesktop(p);
    public void SetMerge(Profile profile,bool terminal,bool merge)
    {
        HashSet<string> Members()=>Profiles.Where(p=>Merges(p,terminal)).Select(p=>Normalize(p.Directory))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var members=terminal ? (TerminalMembers??=Members()) : (DesktopMembers??=Members());
        string path=Normalize(profile.Directory);
        if(merge)members.Add(path);
        else members.Remove(path);
    }
    public bool CanShare(Conversation s)=>Profiles.Any(p=>MergeTerminal(p) && Same(p.Directory,s.Origin) &&
        (s.FileName=="" || CanShareFile(p,s.FileName)));
    public bool CanShareFile(Profile source,string file)
    {
        if(!MergeTerminal(source) || !Conversation.InProjects(source,file))return false;
        // Desktop hard links may leave a second path to the same conversation in
        // an opted-out profile. Do not offer that transcript through an alias.
        var project=Path.GetFileName(Path.GetDirectoryName(file))!;
        return !Profiles.Any(p=>!MergeTerminal(p) &&
            File.Exists(Path.Combine(p.Directory,"projects",project,Path.GetFileName(file))));
    }
    public List<Conversation> Conversations { get; set; } = [];
    public List<RunningTerminal> Independent { get; set; } = [];
    public Dictionary<string,Guid> Selected { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Conversation? Current()
    {
        if (Folder.Length==0 || !Selected.TryGetValue(Folder,out var id)) return null;
        return Conversations.FirstOrDefault(s=>s.Id==id && Same(s.Folder,Folder) && CanShare(s));
    }
    public static string DefaultConfig => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RelayDeck");
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    public static bool Same(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    // Import only dashboard metadata once. The CLI keeps its existing login and transcript paths.
    public static Preferences Open(string root, string previousRoot)
    {
        if (File.Exists(Path.Combine(root, "dashboard.json")) ||
            !File.Exists(Path.Combine(previousRoot, "dashboard.json"))) return Load(root);

        var previous = Load(previousRoot);
        previous.Save(root);
        return previous;
    }

    public static Preferences Load(string root)
    {
        string file = Path.Combine(root, "dashboard.json");
        if (!File.Exists(file))
        {
            var defaults = new Preferences();
            if (Directory.Exists(DefaultConfig)) defaults.Profiles.Add(new Profile("기본 계정", DefaultConfig));
            return defaults;
        }
        var result = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file)) ?? throw new InvalidDataException();
        result.ResetWebProfiles ??= [];
        if (result.Profiles == null || result.Folder == null || result.Executable == null ||
            result.Profiles.Any(p => p == null || string.IsNullOrWhiteSpace(p.Label) ||
                string.IsNullOrWhiteSpace(p.Directory) || !Path.IsPathFullyQualified(p.Directory)))
            throw new InvalidDataException();
        if (result.Interval is not (0 or 5 or 10 or 15 or 30)) result.Interval = 5;
        if (!DayOptions.Contains(result.BackupDays)) result.BackupDays = 0;
        if (!SizeOptions.Contains(result.BackupMiB)) result.BackupMiB = 0;
        result.Selected=new(result.Selected??[],StringComparer.OrdinalIgnoreCase);
        if(result.DesktopMembers!=null)result.DesktopMembers=new(result.DesktopMembers,StringComparer.OrdinalIgnoreCase);
        if(result.TerminalMembers!=null)result.TerminalMembers=new(result.TerminalMembers,StringComparer.OrdinalIgnoreCase);
        result.Conversations??=[];
        result.Independent??=[];
        result.Independent.RemoveAll(s=>s==null || s.Pid<=0 || s.StartUtc<=0 || !Path.IsPathFullyQualified(s.RunningProfile??""));
        result.SwitchAccounts??=[];
        result.Conversations.RemoveAll(s=>s==null || s.Id==Guid.Empty || !Path.IsPathFullyQualified(s.Folder??"") ||
            !Path.IsPathFullyQualified(s.Origin??"") || s.FileName==null);
        return result;
    }

    public void Save(string root)
    {
        Directory.CreateDirectory(root);
        string file = Path.Combine(root, "dashboard.json");
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            // A Windows reader without delete sharing can briefly block the atomic
            // rename with ACCESS_DENIED. Reuse the same complete file for at most
            // 150 ms, then propagate the original failure to the dashboard.
            for(int retry=0;;retry++)
            {
                try {File.Move(temp,file,true);break;}
                catch(Exception e) when(retry<4 && (e is IOException or UnauthorizedAccessException) &&
                    (e.HResult & 0xffff) is 5 or 32 or 33)
                {
                    Thread.Sleep(10 << retry);
                }
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

internal sealed record WindowLimit(string Key, string Name, double Used, DateTimeOffset? Resets)
{
    public double Left => Math.Clamp(100 - Used, 0, 100);
    public bool Expired(DateTimeOffset now) => Resets is { } at && at <= now;
    static string Text(double value) => value is > 0 and < 1 ? "<1%" : value is > 99 and < 100 ? ">99%" :
        value.ToString("0.#", CultureInfo.InvariantCulture) + "%";
    public string Percent => Text(Left);
    public string UsedPercent => Text(100 - Left);
    public string TimeLeft(DateTimeOffset now, bool remaining = false) =>
        Resets is {} at ? LimitTime.Duration(at,now,remaining) : "";
    public string ResetText(DateTimeOffset now, bool showRemaining)
    {
        if (Resets == null) return "초기화 시각 미제공";
        if (Expired(now)) return "초기화 시각 지남";
        return showRemaining ? TimeLeft(now,remaining:true) : LimitTime.Calendar(Resets.Value,now)+" 초기화";
    }
}

internal static class LimitTime
{
    public static string Duration(DateTimeOffset at,DateTimeOffset now,bool remaining)
    {
        var d = at - now;
        if (d <= TimeSpan.Zero) return "재확인 필요";
        if (d.TotalMinutes < 1) return remaining ? "1분 미만 남음" : "1분 이내";
        string duration = d.Days > 0 ? d.Days + "일" + (d.Hours == 0 ? "" : " " + d.Hours + "시간")
            : d.Hours > 0 ? d.Hours + "시간" + (d.Minutes == 0 ? "" : " " + d.Minutes + "분")
            : d.Minutes + "분";
        return duration + (remaining ? " 남음" : " 후");
    }
    public static string Calendar(DateTimeOffset at,DateTimeOffset now)
    {
        var t = at.LocalDateTime;
        var days = (t.Date - now.LocalDateTime.Date).Days;
        var day = days == 0 ? "오늘" : days == 1 ? "내일" : t.ToString("M'/'d (ddd)", CultureInfo.GetCultureInfo("ko-KR"));
        return day + " " + t.ToString("HH:mm");
    }
}

internal readonly record struct ResetGrant(int Count,DateTimeOffset? Ends,DateTimeOffset? Starts=null,
    string Kind="종류 미상",bool Estimated=false)
{
    public bool Current(DateTimeOffset now)=>Count>0 && (Starts==null || Starts<=now) && (Ends==null || Ends>now);
    public static string KindOf(JsonElement grant)
    {
        var clears=grant.Field("clears");
        var windows=clears.ValueKind==JsonValueKind.Array
            ? clears.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()).ToHashSet()
            : [];
        var type=grant.Str("type").Trim().ToLowerInvariant().Replace('-','_');
        bool weekly=windows.Contains("seven_day"), session=windows.Contains("five_hour");
        // Fable grants can also be tagged "full" and replenish the session limit.
        if(grant.Field("gives_back_weekly").ValueKind==JsonValueKind.True ||
           type=="fable" || (!weekly && (windows.Contains("seven_day_overage_included") ||
           windows.Contains("seven_day_fable") || grant.Str("label").Contains("Fable",StringComparison.OrdinalIgnoreCase))))
            return "Fable";
        if(type=="full" || (weekly && session))return "전체";
        if(weekly || type is "weekly" or "seven_day")return "주간";
        if(session || type is "five_hour" or "5_hour" or "session" or "5h")return "5시간";
        return "종류 미상";
    }
    public static (long Count, DateTimeOffset? Earliest) Summary(IEnumerable<ResetGrant> grants, DateTimeOffset now)
    {
        var active=grants.Where(g=>g.Current(now)).ToArray();
        return (active.Sum(g=>(long)g.Count),active.Min(g=>g.Ends));
    }
}

internal sealed record Identity(string Email, string Plan, string Organization)
{
    public string Label => Plan.ToLowerInvariant() switch
    {
        "max" => "Max", "ultra" => "Ultra", "team" => "Team", "pro" => "Pro",
        "enterprise" => "Enterprise", "free" => "Free", _ => "Claude"
    };
}

internal static class UsageLimits
{
    public static JsonElement Field(this JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var v) ? v : default;
    public static string Str(this JsonElement node, string key)
    {
        var value = node.Field(key);
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    }
    static double? Number(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Number && node.TryGetDouble(out double val) && double.IsFinite(val)) return val;
        if (node.ValueKind == JsonValueKind.String && double.TryParse(node.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out val) && double.IsFinite(val)) return val;
        return null;
    }
    static DateTimeOffset? Timestamp(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(node.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var time)) return time;
        if (Number(node) is double n && n > 0 && n < 253402300800000)
            return n > 253402300799 ? DateTimeOffset.FromUnixTimeMilliseconds((long)n) : DateTimeOffset.FromUnixTimeSeconds((long)n);
        return null;
    }

    internal static List<ResetGrant>? ReadGrants(JsonElement source)
    {
        var rows=source.Field("grants");
        if(rows.ValueKind!=JsonValueKind.Array || source.Field("eligible").ValueKind==JsonValueKind.False)return null;
        var result=new List<ResetGrant>();
        foreach(var row in rows.EnumerateArray())
        {
            var paused=row.Field("paused").ValueKind;
            if(paused==JsonValueKind.True)continue;
            if(paused is not (JsonValueKind.False or JsonValueKind.Undefined))return null;
            if(Number(row.Field("resets_left")) is not {} count || count<0 || count>int.MaxValue || count!=Math.Truncate(count))return null;
            var total=row.Field("resets_total");
            if(total.ValueKind!=JsonValueKind.Undefined &&
                (Number(total) is not {} max || max<count || max!=Math.Truncate(max)))return null;
            if(count==0)continue;
            var ends=row.Field("ends_at");
            var starts=row.Field("starts_at");
            var until=Timestamp(ends);
            var from=Timestamp(starts);
            if((ends.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && until==null) ||
               (starts.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && from==null))return null;
            result.Add(new((int)count,until,from,ResetGrant.KindOf(row)));
        }
        return result;
    }

    // A separate snapshot must correspond to the same usage period as the
    // signed-in CLI. It cannot replace the ordinary limit or login information.
    internal static List<ResetGrant>? ReadInventory(JsonElement snapshot,IEnumerable<WindowLimit> current)=>
        ReadInventory(snapshot,current,out _);

    // The reason is for diagnostics and for telling "withheld" apart from "failed". It holds no account data.
    internal static List<ResetGrant>? ReadInventory(JsonElement snapshot,IEnumerable<WindowLimit> current,out string reason)
    {
        var inventory=snapshot.Field("cedar_ember");
        if(inventory.ValueKind!=JsonValueKind.Object){reason="no-inventory";return null;}
        if(inventory.Field("eligible").ValueKind!=JsonValueKind.True)
        {
            string why=new(inventory.Str("ineligible_reason").Where(c=>char.IsAsciiLetterOrDigit(c) || c=='_').Take(32).ToArray());
            reason="ineligible:"+(why=="" ? "unspecified" : why);
            return null;
        }
        if(current.FirstOrDefault(l=>l.Key=="week")?.Resets is not {} expected){reason="no-week-cli";return null;}
        if(ReadLimits(snapshot).FirstOrDefault(l=>l.Key=="week")?.Resets is not {} actual){reason="no-week-web";return null;}
        // The same period is reported with sub-second differences (measured up to 0.5 s) by the two
        // endpoints. A different period is days away, so one minute cannot confuse them.
        if((actual-expected).Duration()>TimeSpan.FromMinutes(1))
        {
            reason="week-skew:"+(actual-expected).TotalSeconds.ToString("0.###",CultureInfo.InvariantCulture);
            return null;
        }
        var grants=ReadGrants(inventory);
        reason=grants==null ? "grants-format" : "ok";
        return grants;
    }

    public static List<WindowLimit> Parse(string response)=>Parse(response,out _);
    public static List<WindowLimit> Parse(string response,out List<ResetGrant>? grants)
    {
        grants=null;
        foreach (var line in response.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.TrimStart().StartsWith('{')) continue;
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); } catch (JsonException) { continue; }
            using (doc)
            {
                var msg = doc.RootElement;
                var envelope = msg.Field("response");
                if (msg.Str("type") != "control_response" || envelope.Str("request_id") != "dashboard" || envelope.Str("subtype") != "success") continue;
                var payload = envelope.Field("response");
                if (payload.Field("rate_limits_available").ValueKind == JsonValueKind.False) return [];
                var limits=payload.Field("rate_limits");
                grants=ReadGrants(limits.Field("cedar_ember"));
                return ReadLimits(limits);
            }
        }
        return [];
    }

    private static List<WindowLimit> ReadLimits(JsonElement data)
    {
        var result = new List<WindowLimit>();
        void Add(string key, string name, JsonElement part, bool fromList = false)
        {
            if (part.ValueKind != JsonValueKind.Object || part.Field("is_active").ValueKind == JsonValueKind.False) return;
            var percent = Number(part.Field("percent")) ?? Number(part.Field("utilization")) ?? Number(part.Field("used_percentage"));
            if (percent == null || percent < 0) return;
            var reset = Timestamp(part.Field("resets_at"));
            if (key == "model" && string.IsNullOrWhiteSpace(name)) name = "모델별";
            var index = result.FindIndex(w => w.Key == key && w.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var value = new WindowLimit(key, name, Math.Min(percent.Value, 100), reset);
            if (index < 0) result.Add(value);
            else if (result[index].Resets == null && reset != null) result[index] = result[index] with { Resets = reset };
            else if (fromList && result[index].Name == "모델별" && value != result[index]) result.Add(value);
        }
        var limits = data.Field("limits");
        if (limits.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in limits.EnumerateArray())
            {
                var kind = v.Str("kind");
                if (kind == "session") Add("session", "", v);
                if (kind == "weekly_all") Add("week", "", v);
                if (kind == "weekly_scoped")
                {
                    var scope = v.Field("scope");
                    string name = scope.Field("model").Str("display_name");
                    string surface = scope.Field("surface").Str("display_name");
                    if (surface != "") name += (name == "" ? "" : " / ") + surface;
                    Add("model", name, v, true);
                }
            }
        }
        Add("session", "", data.Field("five_hour"));
        Add("week", "", data.Field("seven_day"));
        var models = data.Field("model_scoped");
        if (models.ValueKind == JsonValueKind.Array && !result.Any(v => v.Key == "model"))
            foreach (var v in models.EnumerateArray()) Add("model", v.Str("display_name"), v);
        foreach (var model in new [] { "Opus", "Sonnet", "Cowork", "Fable" })
            Add("model", model, data.Field("seven_day_" + model.ToLowerInvariant()));
        return result;
    }
}
