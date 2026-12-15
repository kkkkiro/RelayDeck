using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using static System.Windows.Automation.AutomationElement;

namespace RelayDeck;

// Read only the already-open Usage panel. Never switch tabs or press a reset button.
internal static class DesktopResets
{
    static readonly Regex Card=new(@"^(Fable|전체|5시간|주간)(?: 한도)? 초기화(?: · ([0-9]+))?$",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex Total=new(@"^([0-9]+)개 사용 가능$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static readonly Regex Expiry=new(@"^(?:모두 |만료일: )(.+) GMT([+-]\d{1,2})(?::(\d{2}))?(?:에 만료)?$",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    internal static List<ResetGrant>? Parse(IEnumerable<string> names)
    {
        var lines=names.SkipWhile(n=>n!="제한 초기화").Skip(1).TakeWhile(n=>n!="사용 크레딧").ToArray();
        int? total=null;
        var grants=new List<ResetGrant>();
        string? title=null;
        DateTimeOffset? end=null;
        foreach(var line in lines)
        {
            var count=Total.Match(line);
            if(count.Success)
            {
                if(total!=null || !int.TryParse(count.Groups[1].Value,out int value))return null;
                total=value;
                continue;
            }
            if(Card.IsMatch(line))
            {
                // Multi-use cards expose the same name on both title and expander.
                if(line==title)continue;
                if(title!=null)return null;
                title=line;
                continue;
            }
            if(line.StartsWith("무료로 초기화",StringComparison.Ordinal))
            {
                if(title==null || line!="무료로 초기화 "+title)return null;
                var match=Card.Match(title);
                int quantity=1;
                bool single=!match.Groups[2].Success;
                if(!single && (!int.TryParse(match.Groups[2].Value,out quantity) || quantity<1))return null;
                grants.Add(new(quantity,end,Kind:match.Groups[1].Value,Estimated:single && total==null));
                title=null;
                end=null;
                continue;
            }
            if(title==null || !line.Contains("만료"))continue;
            var date=Expiry.Match(line);
            if(end!=null || !date.Success)return null;
            string offset=date.Groups[2].Value;
            string time=date.Groups[1].Value+" "+offset[0]+offset[1..].PadLeft(2,'0')+":"+
                (date.Groups[3].Success ? date.Groups[3].Value : "00");
            if(!DateTimeOffset.TryParseExact(time,"yyyy년 M월 d일 tt h:mm zzz",
                CultureInfo.GetCultureInfo("ko-KR"),DateTimeStyles.None,out var parsed))return null;
            end=parsed;
        }
        if(title!=null || (total!=null && grants.Sum(g=>(long)g.Count)!=total))return null;
        return grants.Count!=0 || total==0 ? grants : null;
    }

    static Readout Read(Profile profile,Readout data)
    {
        if(data.User is not {} user || user.Email.Length==0 || !Guid.TryParse(user.Organization,out var org) ||
            data.Limits.FirstOrDefault(l=>l.Key=="week") is not {} week)return data;
        var desktop=DesktopProfile.Find([profile],requireCards:false).SingleOrDefault();
        if(desktop==null || desktop.Org!=org || !desktop.Open || !desktop.Matches(user.Email))return data;
        var owner=DesktopExit.OwnerFor(desktop,DesktopProfile.ApplicationPath());
        using var app=Process.GetProcessById(owner.Pid);
        if(app.StartTime.ToFileTimeUtc()!=owner.StartTime || app.MainWindowHandle==0)return data;
        var panel=FromHandle(app.MainWindowHandle).FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(ControlTypeProperty,ControlType.Window),new PropertyCondition(NameProperty,"설정")));
        if(panel==null || panel.FindFirst(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(ControlTypeProperty,ControlType.Text),new PropertyCondition(NameProperty,"제한 초기화")))==null)
            return data;
        var names=panel.FindAll(TreeScope.Descendants,new OrCondition(
            new PropertyCondition(ControlTypeProperty,ControlType.Text),
            new PropertyCondition(ControlTypeProperty,ControlType.Button)))
            .Cast<AutomationElement>().Select(el=>el.Current.Name).ToArray();
        if(!names.Contains("사용량") || !names.TakeWhile(n=>n!="제한 초기화")
                .Contains(week.Used.ToString("0.#",CultureInfo.InvariantCulture)+"%"))return data;
        var grants=Parse(names);
        if(grants==null || app.HasExited || !desktop.Open || !desktop.Matches(user.Email))return data;
        return data with {Grants=grants,DesktopReading=DateTimeOffset.Now};
    }

    internal static async Task<Readout> Supplement(Profile profile,Readout data,CancellationToken token)
    {
        if(data.Grants!=null || data.Error!=null || data.User==null)return data;
        try
        {
            return await Task.Run(()=>Read(profile,data),token).WaitAsync(TimeSpan.FromSeconds(6),token);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){throw;}
        catch(Exception){return data;} // A missing or closed panel must not interrupt normal usage queries.
    }
}
