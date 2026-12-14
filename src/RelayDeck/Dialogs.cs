using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RelayDeck;

internal sealed partial class Dialog : Window
{
    readonly StackPanel body = new();
    readonly TextBlock problem = Ui.Text("",13,"#AC362F");
    readonly Button accept = new() { MinWidth=96, IsDefault=true };
    readonly StackPanel bottom = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    public Dialog(MainWindow owner, string title, string confirm)
    {
        Owner=owner;
        Title=title;
        Icon=owner.Icon;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SizeToContent=SizeToContent.Height;
        Width=Math.Min(500,SystemParameters.WorkArea.Width-20);
        ResizeMode=ResizeMode.NoResize;
        Background=Brushes.White;
        FontFamily=owner.FontFamily;
        FontSize=14;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        Resources[typeof(Button)]=owner.FindResource(typeof(Button));
        var outer = new StackPanel {Margin=new Thickness(26,23,26,24)};
        outer.Children.Add(Ui.Text(title,21,bold:true));
        outer.Children.Add(new ScrollViewer {
            Content=body, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            MaxHeight=Math.Max(160,SystemParameters.WorkArea.Height-208),
            Focusable=false
        });
        problem.TextWrapping=TextWrapping.Wrap;
        problem.Margin=new Thickness(0,10,0,10);
        outer.Children.Add(problem);
        var cancel=new Button { IsCancel=true, Content="취소", Margin=new Thickness(0,0,9,0) };
        bottom.Children.Add(cancel);
        accept.Content=confirm;
        accept.Style=(Style)owner.FindResource("Primary");
        bottom.Children.Add(accept);
        outer.Children.Add(bottom);
        Content=outer;
    }

    static TextBlock Info(string s)
    {
        var t=Ui.Text(s,13,"#52627C");
        t.Margin=new Thickness(0,8,0,0);
        t.TextWrapping=TextWrapping.Wrap;
        t.LineHeight=20;
        return t;
    }
    static TextBox Input(string s) => new() { Text=s,Padding=new Thickness(8,6,8,6),BorderBrush=Ui.Brush("#BBC6D7"),
        Foreground=Ui.Brush("#18243C"),Height=36,VerticalContentAlignment=VerticalAlignment.Center };
    static TextBlock Caption(string s)
    {
        var c=Ui.Text(s,13,bold:true);
        c.Margin=new Thickness(0,18,0,8);
        return c;
    }

    public static string? Browse(Window owner, string path, string title)
    {
        var dlg = new OpenFolderDialog { Title=title, Multiselect=false };
        if (Directory.Exists(path)) dlg.InitialDirectory=path;
        return dlg.ShowDialog(owner)==true ? dlg.FolderName : null;
    }

    public static Profile? Edit(MainWindow owner, Preferences pref, Profile? old, out LoginMode? loginMode)
    {
        var d = new Dialog(owner, old==null ? "계정 추가" : "계정 이름 변경",old==null ? "추가 후 로그인" : "저장");
        var label=Input(old?.Label ?? "");
        label.MaxLength=36;
        d.body.Children.Add(Caption("계정 이름"));
        d.body.Children.Add(label);
        d.body.Children.Add(Info("목록에서 구분하기 쉬운 이름을 입력하세요. 예) 개인, 회사"));
        var link=new CheckBox { Content="기존 Claude Code 설정 폴더 연결 (선택)",Margin=new Thickness(0,20,0,0), IsChecked=false };
        var path=Input(old?.Directory ?? Preferences.DefaultConfig);
        var privateWindow=new RadioButton {Content="시크릿 창",GroupName="LoginWindow",
            VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0)};
        if(old==null)
        {
            var row=new DockPanel {Margin=new Thickness(0,10,0,0),Visibility=Visibility.Collapsed};
            var browse=new Button {Content="찾기", Margin=new Thickness(8,0,0,0)};
            DockPanel.SetDock(browse,Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(path);
            var login=new StackPanel();
            login.Children.Add(Caption("로그인 창"));
            var modes=new System.Windows.Controls.Primitives.UniformGrid {Rows=1,Columns=2};
            var regular=new RadioButton {Content="일반 창 (Chrome 우선)",GroupName="LoginWindow",IsChecked=true,
                VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0)};
            modes.Children.Add(regular);
            modes.Children.Add(privateWindow);
            login.Children.Add(modes);
            var note=Info("");
            void DescribeLogin() => note.Text=privateWindow.IsChecked==true
                ? "기존 로그인과 분리된 창에서 새로 로그인합니다. 이번에만 시크릿 창을 사용합니다."
                : "‘Google로 계속하기’를 눌러 Gmail 계정을 선택하세요. Claude에 이미 로그인되어 있으면 기존 계정으로 바로 연결될 수 있습니다.";
            regular.Checked+=(_,_)=>DescribeLogin();
            privateWindow.Checked+=(_,_)=>DescribeLogin();
            DescribeLogin();
            login.Children.Add(note);
            d.body.Children.Add(login);
            d.body.Children.Add(link);
            d.body.Children.Add(row);
            var pathNote=Info("계정이 로그인된 .claude 등의 설정 폴더를 선택하세요. 프로젝트의 .claude 폴더는 계정용이 아닙니다.");
            pathNote.Visibility=Visibility.Collapsed;
            d.body.Children.Add(pathNote);
            link.Checked+=(_,_)=>{
                login.Visibility=Visibility.Collapsed;
                row.Visibility=pathNote.Visibility=Visibility.Visible;
                d.accept.Content="연결";
            };
            link.Unchecked+=(_,_)=>{
                login.Visibility=Visibility.Visible;
                row.Visibility=pathNote.Visibility=Visibility.Collapsed;
                d.accept.Content="추가 후 로그인";
            };
            browse.Click+=(_,_)=>{
                var dir=Browse(d,path.Text,"기존 Claude Code 계정 설정 폴더 선택");
                if(dir!=null) path.Text=dir;
            };
        }
        else
        {
            d.body.Children.Add(Caption("설정 폴더"));
            path.IsReadOnly=true;
            d.body.Children.Add(path);
            d.body.Children.Add(Info("이름을 바꿔도 로그인 정보와 대화 기록은 유지됩니다."));
        }
        Profile? result=null;
        d.Loaded+=(_,_)=>{label.Focus();label.SelectAll();};
        d.accept.Click+=(_,_)=>{
            try
            {
                string name=label.Text.Trim();
                if(name=="" || name.Any(char.IsControl)) {d.problem.Text="계정 이름을 입력하세요."; return;}
                if(pref.Profiles.Any(p=>p!=old && string.Equals(name,p.Label,StringComparison.OrdinalIgnoreCase)))
                    {d.problem.Text="이미 사용 중인 계정 이름입니다.";return;}
                if(old!=null)
                {
                    result=old with {Label=name};
                    d.DialogResult=true;
                    return;
                }
                string dir=link.IsChecked==true ? path.Text.Trim().Trim('"') : owner.NewProfileDirectory();
                if(link.IsChecked==true && (!Path.IsPathFullyQualified(dir) || !Directory.Exists(dir)))
                    {d.problem.Text="기존 설정 폴더의 전체 경로를 선택하세요.";return;}
                dir=Preferences.Normalize(dir);
                if(pref.Profiles.Any(p=>Preferences.Same(p.Directory,dir)))
                    {d.problem.Text="이미 연결된 설정 폴더입니다.";return;}
                if(link.IsChecked!=true) Directory.CreateDirectory(dir);
                result=new(name,dir);
                d.DialogResult=true;
            }
            catch { d.problem.Text="설정 경로와 폴더 접근 권한을 확인하세요."; }
        };
        bool accepted=d.ShowDialog()==true;
        loginMode=accepted && old==null && link.IsChecked!=true
            ? (privateWindow.IsChecked==true ? LoginMode.Private : LoginMode.Regular) : null;
        return accepted ? result : null;
    }

    public static bool Configure(MainWindow owner, Preferences current, Claude? detected, IEnumerable<AccountRow> accounts)
    {
        var d = new Dialog(owner,"대시보드 설정","적용");
        d.body.Children.Add(Caption("실행 방식"));
        var launches=new System.Windows.Controls.Primitives.UniformGrid {Rows=1,Columns=2};
        RadioButton LaunchMode(string title,bool selected) => new() {
            Content=title,GroupName="LaunchMode",IsChecked=selected,
            VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0)
        };
        var desktop=LaunchMode("Claude Desktop",!current.TerminalMode);
        var terminal=LaunchMode("터미널",current.TerminalMode);
        launches.Children.Add(desktop);
        launches.Children.Add(terminal);
        d.body.Children.Add(launches);
        var launchHint=Info("");
        d.body.Children.Add(launchHint);
        d.body.Children.Add(Caption("한도 초기화 표시"));
        var modes=new System.Windows.Controls.Primitives.UniformGrid {Rows=1,Columns=2};
        RadioButton Option(string title,string sample,bool selected)
        {
            var choice=new RadioButton { Content=title, GroupName="ResetDisplay", IsChecked=selected,
                VerticalContentAlignment=VerticalAlignment.Center, Padding=new Thickness(5,0,0,0) };
            var cell=new StackPanel();
            cell.Children.Add(choice);
            var example=Ui.Text(sample,12,"#52627C");
            example.Margin=new Thickness(21,3,0,0);
            cell.Children.Add(example);
            modes.Children.Add(cell);
            return choice;
        }
        var remaining=Option("남은 시간","4일 3시간 남음",current.ShowRemainingTime);
        Option("날짜와 시각","12/18 (금) 17:25 초기화",!current.ShowRemainingTime);
        d.body.Children.Add(modes);
        d.body.Children.Add(Caption("자동 새로고침"));
        var selector = new ComboBox {Height=35, Padding=new Thickness(9,6,9,6)};
        int[] options = [0,5,10,15,30];
        foreach (int n in options) selector.Items.Add(n==0?"사용 안 함":n+"분마다");
        selector.SelectedIndex=Array.IndexOf(options,current.Interval);
        d.body.Children.Add(selector);
        d.body.Children.Add(Caption("공유 세션"));
        var auto=new CheckBox { Content="한도 소진 시 다른 계정으로 자동 전환",IsChecked=current.AutoSwitch,
            VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0) };
        d.body.Children.Add(auto);
        var panel=new StackPanel();
        panel.Children.Add(Caption("전환 우선순위"));
        var priorities=new System.Windows.Controls.Primitives.UniformGrid {Rows=1,Columns=2};
        RadioButton Priority(bool soonest) => new() {
            Content=Ui.SwitchPriority(soonest),GroupName="SwitchPriority",IsChecked=current.PreferSoonestReset==soonest,
            VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0)
        };
        var byRemaining=Priority(false);
        var byReset=Priority(true);
        priorities.Children.Add(byRemaining);
        priorities.Children.Add(byReset);
        panel.Children.Add(priorities);
        var hint=Info("");
        void DescribePriority() => hint.Text=byReset.IsChecked==true
            ? "5시간·주간·사용 모델 한도 중 가장 먼저 초기화되는 시각을 비교합니다. 시각이 같으면 잔여율이 높은 계정을 선택합니다."
            : "계정마다 5시간·주간·사용 모델 한도 중 가장 낮은 잔여율을 비교해 여유가 가장 큰 계정을 선택합니다.";
        byRemaining.Checked+=(_,_)=>DescribePriority();
        byReset.Checked+=(_,_)=>DescribePriority();
        DescribePriority();
        panel.Children.Add(hint);
        panel.Children.Add(Caption("참여 계정"));
        panel.Children.Add(Info("이전 대화와 도구 결과가 다음 계정에 전달되고, 작업 재개 요청이 자동으로 전송됩니다. 공유가 허용된 계정만 선택하세요."));
        var choices=new List<(CheckBox Box,string Key,string Login)>();
        foreach(var account in accounts)
        {
            var key=RelayPolicy.Key(account.Profile,account.Who);
            var pick=new CheckBox {
                Content=Ui.Text(account.Profile.Label+"   "+(account.Who?.Email??"로그인 필요"),13),
                IsChecked=key!="" && current.SwitchAccounts.Contains(key),
                IsEnabled=key!="", Padding=new Thickness(5,0,0,0), Margin=new Thickness(0,7,0,0),
                VerticalContentAlignment=VerticalAlignment.Center
            };
            panel.Children.Add(pick);
            choices.Add((pick,key,account.Who?.Email??""));
        }
        var summary=Info("");
        panel.Children.Add(summary);
        void UpdateChoices()
        {
            bool useTerminal=terminal.IsChecked==true;
            launchHint.Text=useTerminal ? "선택한 계정으로 Claude Code 터미널을 엽니다." :
                "선택한 계정의 Desktop 창을 엽니다. Code 탭의 전체 세션 목록은 작업 폴더와 관계없이 공유합니다.";
            auto.IsEnabled=useTerminal;
            auto.Content=useTerminal ? "한도 소진 시 다른 계정으로 자동 전환" : "한도 소진 시 자동 전환 (Desktop에서는 중지됨)";
            panel.Visibility=useTerminal && auto.IsChecked==true ? Visibility.Visible : Visibility.Collapsed;
            int n=choices.Where(x=>x.Box.IsChecked==true).Select(x=>x.Login).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            summary.Text=n<2 ? "서로 다른 로그인 계정을 2개 이상 선택해야 전환할 수 있습니다." :
                "계정 "+n+"개 선택 · 적용 후 공유 세션을 실행하고 대시보드를 열어 두세요.";
        }
        foreach(var choice in choices)choice.Box.Click+=(_,_)=>UpdateChoices();
        desktop.Checked+=(_,_)=>UpdateChoices();
        terminal.Checked+=(_,_)=>UpdateChoices();
        auto.Click+=(_,_)=>UpdateChoices();
        UpdateChoices();
        d.body.Children.Add(panel);
        d.body.Children.Add(Caption("Claude Code 실행 파일"));
        var row=new DockPanel();
        var find=new Button {Content="찾기",Margin=new Thickness(8,0,0,0)};
        DockPanel.SetDock(find,Dock.Right);
        row.Children.Add(find);
        var path=Input(current.Executable);
        row.Children.Add(path);
        d.body.Children.Add(row);
        d.body.Children.Add(Info("비워 두면 자동으로 찾습니다. 직접 지정할 때는 공식 claude.exe를 선택하세요."));
        var value=Input(detected?.Script ?? detected?.Exe ?? "실행 파일을 찾지 못했습니다.");
        value.IsReadOnly=true;
        d.body.Children.Add(Caption("현재 감지한 경로"));
        d.body.Children.Add(value);
        find.Click+=(_,_)=>{
            var dlg=new OpenFileDialog {Title="Claude Code 실행 파일",Filter="Claude Code (claude.exe)|claude.exe|실행 파일 (*.exe)|*.exe"};
            if(dlg.ShowDialog(d)==true) path.Text=dlg.FileName;
        };
        d.accept.Click+=(_,_)=>{
            string custom=path.Text.Trim().Trim('"');
            if(custom!="" && (Claude.Resolve(custom)==null || !Path.GetFileName(custom).Equals("claude.exe",StringComparison.OrdinalIgnoreCase)))
            {d.problem.Text="설치된 claude.exe 파일의 전체 경로를 확인하세요.";return;}
            current.Interval=options[selector.SelectedIndex];
            current.ShowRemainingTime=remaining.IsChecked==true;
            current.TerminalMode=terminal.IsChecked==true;
            current.AutoSwitch=auto.IsChecked==true;
            current.PreferSoonestReset=byReset.IsChecked==true;
            if(current.TerminalMode && current.AutoSwitch)
                current.SwitchAccounts=choices.Where(x=>x.Box.IsChecked==true && x.Key.Length!=0).Select(x=>x.Key).ToHashSet();
            current.Executable=custom;
            d.DialogResult=true;
        };
        return d.ShowDialog()==true;
    }
}
