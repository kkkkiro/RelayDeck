using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace RelayDeck;

internal sealed class UsageInsights(string root)
{
    internal const int DaysKept=60;
    static readonly TimeSpan Freshness=TimeSpan.FromMinutes(15), Trend=TimeSpan.FromHours(1);
    readonly string file=Path.Combine(root,"usage.json");
    Dictionary<string,Track>? history;
    internal bool SaveFailed { get; private set; }

    internal sealed record Bar(DateOnly Start,double? Used=null,int Samples=0,int Resets=0,int Gaps=0);
    sealed record Point(DateTimeOffset At,double Used);
    sealed class Track
    {
        public List<Bar> Days {get;set;}=[];
        public List<Point> Recent {get;set;}=[];
        public DateTimeOffset? Reset {get;set;}
        public int Warned {get;set;}=100;
    }

    // Key by login + organization so two profiles for the same account share one alert state.
    // Never persist the window's display name, account label, path, or CLI response.
    static string Key(Identity who,WindowLimit limit)
    {
        string input=who.Email.Trim().ToLowerInvariant()+"\n"+who.Organization+"\n"+
            limit.Key+"\n"+limit.Name.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    Dictionary<string,Track> History => history??=Load();
    Dictionary<string,Track> Load()
    {
        try
        {
            if(!File.Exists(file))return [];
            using var stream=File.OpenRead(file);
            if(stream.Length>4*1024*1024)return [];
            var data=JsonSerializer.Deserialize<Dictionary<string,Track>>(stream);
            if(data==null || data.Count>256 || data.Any(pair=>pair.Key.Length!=64 || !pair.Key.All(char.IsAsciiHexDigit)
                || pair.Value is not {Recent.Count:>0 and <=62,Days.Count:>0 and <=DaysKept} track
                || track.Days.Any(d=>d==null || d.Used<0 || d.Used is {} n && !double.IsFinite(n))
                || track.Recent.Any(p=>p==null || p.Used is <0 or >100 || !double.IsFinite(p.Used))))return [];
            return data;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
        {
            DiagnosticsLog.Record(root,"usage","failed");
            return [];
        }
    }

    // Small, bounded snapshots make alerts durable before the caller posts them, even on immediate exit.
    void Save(DateTimeOffset now)
    {
        var cutoff=DateOnly.FromDateTime(now.LocalDateTime).AddDays(1-DaysKept);
        foreach(var (key,track) in History.ToArray())
        {
            track.Days.RemoveAll(d=>d.Start<cutoff);
            if(track.Days.Count==0)History.Remove(key);
        }
        if(History.Count>256)
            foreach(var pair in History.OrderByDescending(p=>p.Value.Recent[^1].At).Skip(256).ToArray())
                History.Remove(pair.Key);
        string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Directory.CreateDirectory(root);
            try
            {
                using(var stream=File.Open(temp,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(stream,History);
                File.Move(temp,file,true);
                SaveFailed=false;
            }
            finally { if(File.Exists(temp))File.Delete(temp); }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            if(!SaveFailed)DiagnosticsLog.Record(root,"usage","failed");
            SaveFailed=true;
        }
    }

    static bool Fresh(AccountRow row,DateTimeOffset now) =>
        row.Error==null && !row.NoCli && !row.NeedsLogin && !row.SigningIn &&
        !string.IsNullOrWhiteSpace(row.Who?.Email) && row.Checked is {} at && at<=now && now-at<=Freshness;

    internal static string Title(WindowLimit limit)=>limit.Key switch {
        "session"=>"5시간", "week"=>"주간", _=>limit.Name.ReplaceLineEndings(" ").Trim()+" 주간" };

    // Mild counter corrections interrupt the trend, but do not re-arm the same threshold.
    public string? Record(AccountRow row,DateTimeOffset now)
    {
        if(!Fresh(row,now))return null;
        var at=row.Checked!.Value;
        var today=DateOnly.FromDateTime(at.LocalDateTime);
        var alerts=new List<string>();
        bool changed=false;
        foreach(var window in row.Limits.Where(w=>w.Key is "session" or "week" or "model")
            .GroupBy(w=>Key(row.Who!,w)))
        {
            // Some CLI versions return several unnamed scoped windows. They cannot be matched across polls.
            var limit=window.First();
            if(window.Count()!=1 || limit.Expired(now) || !(limit.Used is >=0 and <=100))continue;
            if(!History.TryGetValue(window.Key,out var track))History[window.Key]=track=new();
            var previous=track.Recent.LastOrDefault();
            if(previous!=null && at<=previous.At)continue;
            changed=true;
            bool reset=previous!=null && (track.Reset<=at ||
                (track.Reset is {} old && limit.Resets is {} end && (old-end).Duration()>TimeSpan.FromMinutes(2)) ||
                (previous.Used>0 && limit.Used==0));
            bool gap=previous!=null && !reset && (at-previous.At>Trend || previous.Used>limit.Used ||
                track.Reset==null || limit.Resets==null);
            if(reset)track.Warned=100;
            if(reset || gap)track.Recent.Clear();
            track.Reset=limit.Resets;
            var day=track.Days.Find(d=>d.Start==today)??new Bar(today);
            track.Days.Remove(day);
            double? used=day.Used;
            if(previous!=null && !reset && !gap)used=(used??0)+(limit.Used-previous.Used);
            track.Days.Add(day with {Used=used,Samples=day.Samples+1,
                Resets=day.Resets+(reset?1:0),Gaps=day.Gaps+(gap?1:0)});
            track.Recent.RemoveAll(p=>at-p.At>Trend || at.ToUnixTimeSeconds()/60==p.At.ToUnixTimeSeconds()/60);
            track.Recent.Add(new(at,limit.Used));

            int level=limit.Left switch { <=5=>5, <=10=>10, <=20=>20, _=>100 };
            if(level>=track.Warned)continue;
            track.Warned=level;
            alerts.Add(Title(limit)+" 잔여 "+limit.Percent);
        }
        if(changed)Save(now);
        return alerts.Count==0 ? null : string.Join(" · ",alerts);
    }

    public AccountRow? Recommend(IEnumerable<AccountRow> rows,DateTimeOffset now)
    {
        var candidates=new List<(AccountRow Row,double Left,DateTimeOffset? Reset)>();
        foreach(var row in rows)
        {
            if(row.Busy || !Fresh(row,now))continue;
            var common=row.Limits.Where(w=>w.Key is "session" or "week").ToArray();
            if(common.Length==0 || common.Any(w=>w.Resets==null || w.Expired(now) || !(w.Used is >=0 and <100)))continue;
            double left=common.Min(w=>w.Left);
            candidates.Add((row,left,common.Where(w=>w.Left==left).Min(w=>w.Resets)));
        }
        return candidates.OrderByDescending(c=>c.Left).ThenBy(c=>c.Reset).Select(c=>c.Row).FirstOrDefault();
    }

    public string? Forecast(AccountRow row,DateTimeOffset now)
    {
        if(!Fresh(row,now))return null;
        DateTimeOffset? earliest=null;
        string? result=null;
        foreach(var limit in row.Limits.Where(w=>w.Key is "session" or "week"))
        {
            if(limit.Expired(now) || limit.Left<=0)return null;
            if(limit.Resets is not {} end || !History.TryGetValue(Key(row.Who!,limit),out var track) ||
                track.Recent.Count<2 || track.Reset!=end)continue;
            var last=track.Recent[^1];
            var first=track.Recent[0];
            if(last.At!=row.Checked || last.Used!=limit.Used || last.At-first.At<TimeSpan.FromMinutes(5) ||
                last.Used<=first.Used)continue;
            double minutes=(last.At-first.At).TotalMinutes*limit.Left/(last.Used-first.Used);
            if(minutes>=(end-last.At).TotalMinutes)
            {
                result??=Title(limit)+" · 소진 전 초기화 예상";
                continue;
            }
            var eta=last.At.AddMinutes(minutes);
            if(earliest<=eta)continue;
            earliest=eta;
            result=Title(limit)+" · "+(eta<=now ? "소진 예상 시각 지남 · 재조회 필요" :
                LimitTime.Calendar(eta,now)+" 소진 예상");
        }
        return result;
    }

    internal Bar[] Bars(AccountRow row,WindowLimit limit,DateTimeOffset now,bool weekly)
    {
        var today=DateOnly.FromDateTime(now.LocalDateTime);
        int width=weekly ? 7 : 1;
        var start=weekly ? today.AddDays(-((int)today.DayOfWeek+6)%7) : today;
        var bars=Enumerable.Range(0,weekly?8:7).Select(i=>new Bar(start.AddDays((i-(weekly?7:6))*width))).ToArray();
        if(row.Who==null || !History.TryGetValue(Key(row.Who,limit),out var track))return bars;
        foreach(var day in track.Days)
        {
            if(day.Start<bars[0].Start || day.Start>today)continue;
            int index=(day.Start.DayNumber-bars[0].Start.DayNumber)/width;
            var bar=bars[index];
            bars[index]=bar with {Used=day.Used is {} n ? (bar.Used??0)+n : bar.Used,
                Samples=bar.Samples+day.Samples,Resets=bar.Resets+day.Resets,Gaps=bar.Gaps+day.Gaps};
        }
        return bars;
    }

    public void Show(Window owner,IReadOnlyList<AccountRow> rows,AccountRow? selected=null) =>
        new UsageCharts(this,owner,rows,selected).ShowDialog();
}
