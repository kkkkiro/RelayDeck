using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using RelayDeck;

internal static class UsageChecks
{
    public static void Run(Action<bool,string> check)
    {
        var root=Directory.CreateTempSubdirectory("relay-usage-").FullName;
        try
        {
            var now=new DateTimeOffset(new DateTime(2026,11,15,22,0,0,DateTimeKind.Local));
            var end=now.AddHours(4);
            var next=end.AddHours(5);
            var profile=new Profile("Private Label",Path.Combine(root,"private-directory"));
            var who=new Identity("private@example.org","pro","private-org");
            var row=new AccountRow(profile,0);
            var usage=new UsageInsights(root);
            WindowLimit Session(double used,DateTimeOffset? reset)=>new("session","",used,reset);
            WindowLimit Week(double used)=>new("week","",used,now.AddDays(5));
            string? Read(DateTimeOffset at,params WindowLimit[] limits)
            {
                row.Update(new(who,[..limits]),at);
                return usage.Record(row,at);
            }

            check(Read(now,Session(78,end),Week(10))==null && usage.Forecast(row,now)==null,
                "usage: first reading is a baseline, not consumption or a forecast");
            var at=now.AddMinutes(10);
            var alert=Read(at,Session(80,end),Week(10));
            check(alert?.Contains("5시간")==true && alert.Contains("20%") && !alert.Contains(profile.Label)
                && usage.Record(row,at)==null,"usage: 20% alert is anonymous and idempotent");
            var linked=new AccountRow(profile with {Directory=Path.Combine(root,"second")},1);
            linked.Update(new(who,[Session(80,end)]),at);
            check(usage.Record(linked,at)==null && usage.Bars(row,Week(10),at,false)[^1].Used==0,
                "usage: duplicated login shares warning state, unchanged use is a measured zero");
            check(usage.Forecast(row,at)?.Contains(LimitTime.Calendar(at.AddMinutes(100),at))==true,
                "usage: ETA follows measured pace in the active period");
            usage=new UsageInsights(root);
            check(Read(now.AddMinutes(11),Session(81,end.AddSeconds(1)))==null,
                "usage: persisted warning survives restart and subminute reset drift");
            check(Read(now.AddMinutes(20),Session(90,end))?.Contains("10%")==true &&
                Read(now.AddMinutes(21),Session(91,end))==null &&
                Read(now.AddMinutes(25),Session(95,end))?.Contains("5%")==true,
                "usage: 10% and 5% warn once each");
            check(Read(now.AddMinutes(26),Session(94,end))==null &&
                Read(now.AddMinutes(27),Session(95,end))==null,
                "usage: reporting fluctuations do not re-arm the same warning");
            check(Read(now.AddMinutes(30),Session(1,next))==null && usage.Forecast(row,now.AddMinutes(30))==null,
                "usage: a new reset invalidates the previous pace");
            check(Read(now.AddMinutes(40),Session(2,next))==null &&
                usage.Forecast(row,now.AddMinutes(40))?.Contains("초기화")==true,
                "usage: reset precedes projected exhaustion");
            var both=Read(now.AddMinutes(50),Session(96,next),Week(89));
            check(both?.Contains("4%")==true && both.Contains("주간") && !both.Contains('\n') &&
                Read(now.AddMinutes(51),Session(96,next),Week(89))==null,
                "usage: re-arm on next period, combine simultaneous and skipped warnings");
            Read(now.AddHours(2),Session(97,next),new WindowLimit("model","custom-name",20,next));
            check(usage.Forecast(row,now.AddHours(2))==null,
                "usage: missing hour breaks trend");
            Read(now.AddHours(2.5),Session(99,next),new WindowLimit("model","custom-name",31,next));
            var daily=usage.Bars(row,Session(99,next),now.AddHours(2.5),false);
            var weekly=usage.Bars(row,Session(99,next),now.AddHours(2.5),true);
            check(daily[^3].Used==null && daily[^2].Resets>0 && daily[^1].Gaps==1 &&
                daily[^1].Used==2 && weekly[^1].Used==2 && weekly[^2].Used==daily[^2].Used &&
                weekly[^1].Start.DayOfWeek==DayOfWeek.Monday,
                "usage: local dates, Monday weeks, reset, missing and observed consumption stay distinct");
            check(usage.Bars(row,row.Limits.Last(),now.AddHours(2.5),false)[^1].Used==11,
                "usage: model deltas are tracked separately from common limits");
            ChartChecks(usage,row,check);
            check(usage.Forecast(row,now.AddHours(3))==null &&
                usage.Recommend([row],now.AddHours(3))==null,
                "usage: stale readings have no recommendation or ETA");
            string json=File.ReadAllText(Path.Combine(root,"usage.json"));
            check(new[]{profile.Label,"private-directory",who.Email,who.Organization,"custom-name"}
                .All(s=>!json.Contains(s,StringComparison.OrdinalIgnoreCase)),
                "usage: no account, directory or model strings on disk");
            row.Update(new(who with {Email="replacement@example.org"},[Session(99,next)]),now.AddHours(2.5));
            check(usage.Bars(row,row.Limits[0],now.AddHours(2.5),false).All(b=>b.Used==null) &&
                usage.Record(row,now.AddHours(2.5))!=null,"usage: login changes isolate history and warnings");
            row.Update(new(who,[Session(30,end),Week(15)]),now);
            var other=new AccountRow(profile with {Label="Other"},1);
            void Alternate(params WindowLimit[] limits)=>other.Update(new(who with {Email="other@example.org"},[..limits]),now);
            Alternate(Session(30,now.AddHours(1)));
            check(usage.Recommend([row,other],now)==other,"usage: earlier reset wins equal room");
            Alternate(Session(10,now.AddHours(1)),Week(60));
            check(usage.Recommend([other,row],now)==row,"usage: lower common headroom limits a recommendation");
            Alternate(Week(10));
            check(usage.Recommend([row,other],now)==other,"usage: accounts without a five-hour cap remain eligible");
            Alternate(Session(0,now));
            check(usage.Recommend([other],now)==null && usage.Record(other,now)==null,"usage: expired periods rejected");
            Alternate(Session(0,null));
            check(usage.Recommend([other],now)==null,"usage: missing reset does not rank as immediately available");
            Alternate(new WindowLimit("model","Sonnet",90,end));
            check(usage.Recommend([other],now)==null &&
                usage.Record(other,now)?.Contains("Sonnet")==true,"usage: model alerts do not imply account-wide availability");
            Alternate(new WindowLimit("model","모델별",85,end),new WindowLimit("model","모델별",99,end));
            check(usage.Record(other,now)==null,"usage: ambiguous anonymous model windows are not merged");
            Alternate(Week(100));
            check(usage.Recommend([other],now)==null,"usage: exhausted accounts excluded");
            Alternate(Session(100,end),Week(10));
            usage.Record(other,now);
            other.Update(new(other.Who,[Session(100,end),Week(80)]),now.AddMinutes(10));
            usage.Record(other,now.AddMinutes(10));
            check(usage.Forecast(other,now.AddMinutes(10))==null,
                "usage: don't predict future exhaustion on already exhausted accounts");
            row.Update(new(who,[],"temporary failure"),now.AddMinutes(1));
            check(usage.Record(row,now.AddMinutes(1))==null && usage.Recommend([row],now.AddMinutes(1))==null,
                "usage: do not reuse readings retained after a failed refresh");
            var later=now.AddDays(61);
            Read(later,Session(10,later.AddHours(1)));
            check(!File.ReadAllText(Path.Combine(root,"usage.json")).Contains("2026-11-15"),
                "usage: purge expired account and day data when recording");
            File.WriteAllText(Path.Combine(root,"usage.json"),"invalid");
            usage=new UsageInsights(root);
            check(Read(later,Session(80,later.AddHours(1)))!=null,"usage: corrupt cache is recoverable");
            usage=new UsageInsights(Path.Combine(root,"usage.json"));
            check(Read(later,Session(80,later.AddHours(1)))!=null &&
                Read(later.AddMinutes(5),Session(80,later.AddHours(1)))==null,
                "usage: read-only storage preserves in-memory alert suppression");
        }
        finally { Directory.Delete(root,true); }
    }

    static void ChartChecks(UsageInsights usage,AccountRow row,Action<bool,string> check)
    {
        var other=new AccountRow(row.Profile,1);
        var owner=new Window();
        var dialog=new UsageCharts(usage,owner,[other,row],row);
        var panel=(FrameworkElement)dialog.Content;
        IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T item)yield return item;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        int[] Columns()
        {
            panel.Measure(new Size(600,620));
            panel.Arrange(new Rect(0,0,600,620));
            panel.UpdateLayout();
            return Find<UniformGrid>(panel).Select(g=>g.Children.Count).ToArray();
        }
        check(Columns().SequenceEqual([7,7,7]),"usage: selected account displays daily session, week and model charts");
        Find<RadioButton>(panel).Single(b=>Equals(b.Content,"주간")).IsChecked=true;
        check(Columns().SequenceEqual([8,8,8]),"usage: weekly view redraws eight buckets per limit");
        Find<ComboBox>(panel).Single().SelectedIndex=0;
        check(Columns().SequenceEqual([8,8]) && Find<TextBlock>(panel).Any(t=>t.Text=="조회 기록 없음"),
            "usage: choosing an empty account clears the previous model graph and shows missing data");
        dialog.Close();
        owner.Close();
    }
}
