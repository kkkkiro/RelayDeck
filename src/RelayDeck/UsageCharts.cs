using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace RelayDeck;

internal sealed class UsageCharts : Window
{
    const string Sub="#52627C";
    readonly StackPanel charts=new();
    readonly ComboBox accounts=new() { MinWidth=170,Height=34,VerticalContentAlignment=VerticalAlignment.Center,
        Padding=new Thickness(9,0,9,0),Margin=new Thickness(10,0,16,0) };
    readonly RadioButton daily=new() {Content="일간",IsChecked=true};
    readonly RadioButton weekly=new() {Content="주간"};

    public UsageCharts(UsageInsights usage,Window owner,IReadOnlyList<AccountRow> rows,AccountRow? selected)
    {
        if(owner.IsVisible)Owner=owner;
        Icon=owner.Icon;
        Title="한도 사용 기록 · RelayDeck";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(780,SystemParameters.WorkArea.Width-16);
        Height=Math.Min(768,SystemParameters.WorkArea.Height-16);
        MinWidth=Math.Min(600,Width);
        MinHeight=Math.Min(420,Height);
        FontFamily=owner.FontFamily;
        FontSize=14;
        Background=Ui.Brush("#F4F6FA");
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        if(owner.TryFindResource(typeof(Button)) is Style button)Resources[typeof(Button)]=button;
        if(owner.TryFindResource("Mode") is Style mode)daily.Style=weekly.Style=mode;
        var panel=new DockPanel {Margin=new Thickness(24,18,24,18)};
        Content=panel;
        var heading=new DockPanel {Margin=new Thickness(0,0,0,12)};
        DockPanel.SetDock(heading,Dock.Top);
        panel.Children.Add(heading);
        var title=Ui.Text("한도 사용 기록",21,bold:true);
        heading.Children.Add(title);
        var modes=new StackPanel {Orientation=Orientation.Horizontal};
        modes.Children.Add(daily);
        modes.Children.Add(weekly);
        var toggle=new Border {Child=modes,Background=Ui.Brush("#E4EAF6"),CornerRadius=new CornerRadius(8),
            Padding=new Thickness(3)};
        DockPanel.SetDock(toggle,Dock.Right);
        heading.Children.Add(toggle);
        AutomationProperties.SetName(accounts,"기록을 볼 계정");
        heading.Children.Add(accounts);
        foreach(var row in rows)
        {
            int index=accounts.Items.Add(new ComboBoxItem {Content=row.Profile.Label});
            if(row==selected)accounts.SelectedIndex=index;
        }
        if(accounts.SelectedIndex<0 && rows.Count>0)accounts.SelectedIndex=0;

        var bottom=new DockPanel {Margin=new Thickness(0,12,0,0)};
        DockPanel.SetDock(bottom,Dock.Bottom);
        panel.Children.Add(bottom);
        var close=new Button {Content="닫기",IsCancel=true,MinWidth=78,Height=36,Margin=new Thickness(14,0,0,0)};
        DockPanel.SetDock(close,Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(Note("같은 주기에서 1시간 이내에 다시 조회하면 사용률 증가분을 그날에 더합니다. "+
            "초기화·공백 구간은 제외하며, 여러 주기의 합은 100%p를 넘을 수 있습니다. "+
            "막대 높이는 한도별 최댓값 기준입니다."));
        panel.Children.Add(new ScrollViewer {Content=charts,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});

        void Draw()
        {
            charts.Children.Clear();
            if(accounts.SelectedIndex<0)
            {
                charts.Children.Add(Note("계정을 추가한 뒤 한도를 조회하세요."));
                return;
            }
            var row=rows[accounts.SelectedIndex];
            var now=DateTimeOffset.Now;
            bool byWeek=weekly.IsChecked==true;
            charts.Children.Add(Note((byWeek ? "이번 주까지 8주 · 월요일 시작" : "오늘까지 7일")+
                "   ·   PC 현지 날짜   ·   최근 "+UsageInsights.DaysKept+"일 보관   ·   — 비교값 없음"));
            if(usage.SaveFailed)charts.Children.Add(Note("기록을 저장하지 못했습니다. 앱을 닫으면 새 기록이 사라집니다.","#A14916"));
            if(usage.Forecast(row,now) is {} eta)
                charts.Children.Add(Note(eta+"   ·   최근 한 시간의 속도가 계속될 경우","#244FCE"));
            charts.Children.Add(Card(usage,row,new("session","",0,null),now,byWeek,"#345CD6"));
            charts.Children.Add(Card(usage,row,new("week","",0,null),now,byWeek,"#087B68"));
            foreach(var model in row.Limits.Where(w=>w.Key=="model").DistinctBy(w=>w.Name,StringComparer.OrdinalIgnoreCase))
                charts.Children.Add(Card(usage,row,model,now,byWeek,"#7652B3"));
        }
        accounts.SelectionChanged+=(_,_)=>Draw();
        daily.Checked+=(_,_)=>Draw();
        weekly.Checked+=(_,_)=>Draw();
        Draw();
    }

    static TextBlock Note(string text,string color=Sub)
    {
        var t=Ui.Text(text,13,color);
        t.TextWrapping=TextWrapping.Wrap;
        t.LineHeight=20;
        return t;
    }

    static Border Card(UsageInsights usage,AccountRow row,WindowLimit limit,DateTimeOffset now,bool weekly,string ink)
    {
        var bars=usage.Bars(row,limit,now,weekly);
        var body=new StackPanel();
        var header=new DockPanel();
        var total=Ui.Text(bars.Any(b=>b.Used!=null) ? "관측 합계  "+Amount(bars.Sum(b=>b.Used??0))+"%p" :
            bars.Any(b=>b.Samples>0) ? "비교할 조회값이 더 필요합니다" : "조회 기록 없음",13,Sub);
        DockPanel.SetDock(total,Dock.Right);
        header.Children.Add(total);
        header.Children.Add(Ui.Text(UsageInsights.Title(limit),16,ink,true));
        body.Children.Add(header);
        var columns=new UniformGrid {Rows=1,Margin=new Thickness(0,6,0,0)};
        double peak=Math.Max(1,bars.Max(b=>b.Used??0));
        foreach(var bar in bars)
        {
            string number=bar.Used is {} used ? Amount(used) : "—";
            var column=new StackPanel();
            var value=Ui.Text(number,13,bar.Used==null ? Sub : ink,true);
            value.HorizontalAlignment=HorizontalAlignment.Center;
            column.Children.Add(value);
            var plot=new Grid {Height=65,Margin=new Thickness(0,4,0,3)};
            plot.Children.Add(new Border {Background=Ui.Brush("#E7ECF5"),Height=1,VerticalAlignment=VerticalAlignment.Bottom});
            if(bar.Used>0)
                plot.Children.Add(new Border {MaxWidth=38,Background=Ui.Brush(ink),
                    Height=Math.Max(2,65*bar.Used.Value/peak),VerticalAlignment=VerticalAlignment.Bottom,
                    CornerRadius=new CornerRadius(4,4,0,0)});
            column.Children.Add(plot);
            var date=Ui.Text(bar.Start.ToString("M'/'d"),12,Sub,bar==bars[^1]);
            date.HorizontalAlignment=HorizontalAlignment.Center;
            column.Children.Add(date);
            string status=bar.Resets>0 && bar.Gaps>0 ? "초기화·공백" : bar.Resets>0 ? "초기화" :
                bar.Gaps>0 ? "공백" : bar.Samples>0 && bar.Used==null ? "첫 조회" : "";
            var note=Ui.Text(status,11,"#944809");
            note.HorizontalAlignment=HorizontalAlignment.Center;
            note.Height=17;
            column.Children.Add(note);
            string tip=bar.Start.ToString("yyyy-MM-dd")+(weekly ? " 시작 주" : "")+" · "+
                (bar.Used!=null ? number+"%p" : bar.Samples==0 ? "조회 기록 없음" : "비교값 없음")+
                $"\n조회 {bar.Samples}회 · 초기화 {bar.Resets}회 · 비교 불가 구간 {bar.Gaps}개";
            column.ToolTip=tip;
            column.Background=Brushes.Transparent;
            AutomationProperties.SetName(column,tip);
            columns.Children.Add(column);
        }
        body.Children.Add(columns);
        return new Border {Child=body,Background=Brushes.White,BorderBrush=Ui.Brush("#DFE4EC"),BorderThickness=new Thickness(1),
            Padding=new Thickness(16,11,16,8),Margin=new Thickness(0,10,0,0),CornerRadius=new CornerRadius(10)};
    }

    static string Amount(double value)=>value is >0 and <0.1 ? "<0.1" : value.ToString("0.#");
}
