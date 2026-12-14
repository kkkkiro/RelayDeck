using System.Security.Cryptography;
using System.Text;

namespace RelayDeck;

// Identifiers bind an opt-in to a specific profile and login, not just the displayed label.
internal static class RelayPolicy
{
    public const string ContinuePrompt =
        "방금 사용 한도로 중단된 작업을 같은 세션에서 이어서 진행하세요. 직전 요청과 현재 파일, 실행 결과를 확인해 " +
        "이미 끝낸 일은 반복하지 마세요. 실행 결과가 불분명한 결제, 게시, 삭제 등 되돌리기 어려운 작업은 " +
        "재시도하지 말고 사용자에게 확인하세요. 남은 요청이 없다면 중단하고 알려주세요.";

    public static string Key(Profile profile, Identity? user)
    {
        if(user==null || string.IsNullOrWhiteSpace(user.Email))return "";
        var data=Preferences.Normalize(profile.Directory).ToUpperInvariant()+"\n"+
            user.Email.Trim().ToLowerInvariant()+"\n"+user.Organization;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
    }

    public static bool Allowed(Preferences p, Profile profile, Identity? user) =>
        p.TerminalMode && p.AutoSwitch && p.Share && Key(profile,user) is {Length:64} key &&
        p.SwitchAccounts.Contains(key) && p.Profiles.Contains(profile);

    static bool Common(WindowLimit window) => window.Key is "session" or "week";
    static bool Model(WindowLimit w, string model) => w.Key=="model" && w.Name.Length>0 &&
        model.Contains(w.Name,StringComparison.OrdinalIgnoreCase);

    // Require an actual failed turn AND fresh confirmation. A 429 by itself can also mean a temporary throttle.
    public static bool Exhausted(Readout r,string model,DateTimeOffset now) =>
        r.Error==null && r.User!=null && r.Limits.Any(w=>
            (Common(w) || Model(w,model)) && !w.Expired(now) && w.Left<=0);

    public static (double Room, DateTimeOffset? NextReset) Availability(Readout r,string model,DateTimeOffset now)
    {
        if(r.Error!=null || r.User==null || !r.Limits.Any(Common))return default;
        var windows=r.Limits.Where(w=>Common(w) || Model(w,model) || (model=="" && w.Key=="model")).ToList();
        if(windows.Any(w=>w.Left<=0 || w.Expired(now)))return default;
        // Unknown models still require headroom, but only confirmed applicable resets affect priority.
        var next=windows.Where(w=>Common(w) || Model(w,model)).Min(w=>w.Resets);
        return (windows.Min(w=>w.Left),next);
    }

    public static Profile? Choose(Preferences options, Identity owner, string model,
        IReadOnlySet<string> tried, IEnumerable<(Profile Profile, Readout Data)> candidates, DateTimeOffset now)
    {
        var eligible=candidates.Where(x=>x.Data.User is {} user &&
                !user.Email.Equals(owner.Email,StringComparison.OrdinalIgnoreCase) &&
                !tried.Contains(user.Email) && Allowed(options,x.Profile,user))
            .Select(x=>(x.Profile,Limits:Availability(x.Data,model,now)))
            .Where(x=>x.Limits.Room>0);
        var ranked=options.PreferSoonestReset
            ? eligible.OrderBy(x=>x.Limits.NextReset ?? DateTimeOffset.MaxValue).ThenByDescending(x=>x.Limits.Room)
            : eligible.OrderByDescending(x=>x.Limits.Room);
        return ranked.Select(x=>x.Profile).FirstOrDefault();
    }
}
