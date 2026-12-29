using System.Security.Cryptography;
using System.Text;

namespace RelayDeck;

// Identifiers bind an opt-in to a specific profile and login, not just the displayed label.
internal static class RelayPolicy
{
    public const string ContinuePrompt=OrcaStore.ContinuePrompt;

    public static string Key(Profile profile, Identity? user)
    {
        if(user==null || string.IsNullOrWhiteSpace(user.Email))return "";
        var data=Preferences.Normalize(profile.Directory).ToUpperInvariant()+"\n"+
            user.Email.Trim().ToLowerInvariant()+"\n"+user.Organization;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
    }

    public static bool Allowed(Preferences p, Profile profile, Identity? user) =>
        p.AutoSwitch && p.MergeTerminal(profile) && Key(profile,user) is {Length:64} key &&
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
            .Select(x=>(x.Profile,x.Data));
        return Best(options.PreferSoonestReset,model,eligible,now);
    }

    public static Profile? Best(bool soonest,string model,IEnumerable<(Profile Profile, Readout Data)> candidates, DateTimeOffset now)
    {
        var eligible=candidates.Select(x=>(x.Profile,Limits:Availability(x.Data,model,now))).Where(x=>x.Limits.Room>0);
        var ranked=soonest
            ? eligible.OrderBy(x=>x.Limits.NextReset ?? DateTimeOffset.MaxValue).ThenByDescending(x=>x.Limits.Room)
            : eligible.OrderByDescending(x=>x.Limits.Room);
        return ranked.Select(x=>x.Profile).FirstOrDefault();
    }
}
