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
        var reminder=Ui.Text("",14,"#2448A6",bold:true);
        if(old==null)
        {
            reminder.TextWrapping=TextWrapping.Wrap;
            reminder.TextTrimming=TextTrimming.None;
            d.body.Children.Add(new Border {
                Background=Ui.Brush("#EEF4FF"), CornerRadius=new CornerRadius(8),
                Margin=new Thickness(0,14,0,0), Padding=new Thickness(12,10,12,10),
                Child=reminder
            });
        }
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
            void DescribeLogin()
            {
                if(link.IsChecked==true)
                {
                    reminder.Text="기존 설정 폴더를 연결할 때는 웹 로그인이 필요 없습니다.";
                    return;
                }
                if(privateWindow.IsChecked==true)
                {
                    reminder.Text="‘추가 후 로그인’을 누른 뒤 시크릿 창에서 로그인해 주세요.";
                    note.Text="‘Google로 계속하기’를 누르면 Gmail 계정을 선택할 수 있습니다.\n일반 창의 로그인 상태는 유지됩니다.";
                }
                else
                {
                    reminder.Text="등록할 계정으로 Claude 웹(claude.ai)에 먼저 로그인해 주세요.";
                    note.Text="일반 창에서는 Claude 웹에 로그인된 계정이 연동됩니다.\n다른 계정이 로그인되어 있다면 ‘시크릿 창’을 선택하세요.";
                }
            }
            regular.Checked+=(_,_)=>DescribeLogin();
            privateWindow.Checked+=(_,_)=>DescribeLogin();
            DescribeLogin();
            login.Children.Add(note);
            d.body.Children.Add(login);
            d.body.Children.Add(link);
            d.body.Children.Add(row);
            var pathNote=Info("등록할 계정으로 로그인한 Claude Code 설정 폴더를 선택하세요. 프로젝트의 .claude 폴더는 계정용이 아닙니다.");
            pathNote.Visibility=Visibility.Collapsed;
            d.body.Children.Add(pathNote);
            link.Checked+=(_,_)=>{
                DescribeLogin();
                login.Visibility=Visibility.Collapsed;
                row.Visibility=pathNote.Visibility=Visibility.Visible;
                d.accept.Content="연결";
            };
            link.Unchecked+=(_,_)=>{
                DescribeLogin();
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
        d.body.Children.Add(Caption("한도 초기화 표시"));
        var modes=new System.Windows.Controls.Primitives.UniformGrid {Rows=1,Columns=2};
        string group="ResetDisplay";
        RadioButton Option(string title,string sample,bool selected)
        {
            var choice=new RadioButton { Content=title, GroupName=group, IsChecked=selected,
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
        d.body.Children.Add(Info("초기화권은 종류별로 수량과 가장 가까운 만료를 같은 방식으로 표시합니다."));
        d.body.Children.Add(Caption("한도 숫자 표시"));
        modes=new System.Windows.Controls.Primitives.UniformGrid {Rows=1,Columns=2};
        group="LimitNumber";
        Option("남은 비율","78% · 많을수록 여유",!current.ShowUsed);
        var used=Option("사용한 비율","22% · Claude 화면과 같은 방향",current.ShowUsed);
        d.body.Children.Add(modes);
        d.body.Children.Add(Caption("자동 새로고침"));
        var selector = new ComboBox {Height=35, Padding=new Thickness(9,6,9,6)};
        int[] options = [0,5,10,15,30];
        foreach (int n in options) selector.Items.Add(n==0?"사용 안 함":n+"분마다");
        selector.SelectedIndex=Array.IndexOf(options,current.Interval);
        d.body.Children.Add(selector);
        bool allowRelay=current.TerminalMode && current.Profiles.Any(current.MergeTerminal);
        var relayGroup=new StackPanel {Visibility=allowRelay ? Visibility.Visible : Visibility.Collapsed};
        d.body.Children.Add(relayGroup);
        relayGroup.Children.Add(Caption("터미널 공유 세션"));
        var auto=new CheckBox { Content="한도 소진 시 다른 계정으로 자동 전환",IsChecked=current.AutoSwitch,
            VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0) };
        relayGroup.Children.Add(auto);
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
        panel.Children.Add(Info("‘합치기’를 선택한 계정만 표시됩니다. 이전 대화와 도구 결과가 다음 계정에 전달되고, 작업 재개 요청이 자동으로 전송됩니다."));
        var choices=new List<(CheckBox Box,string Key,string Login)>();
        foreach(var account in accounts.Where(a=>current.MergeTerminal(a.Profile)))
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
            panel.Visibility=auto.IsChecked==true ? Visibility.Visible : Visibility.Collapsed;
            int n=choices.Where(x=>x.Box.IsChecked==true).Select(x=>x.Login).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            summary.Text=n<2 ? "서로 다른 로그인 계정을 2개 이상 선택해야 전환할 수 있습니다." :
                "계정 "+n+"개 선택 · 적용 후 공유 세션을 실행하고 대시보드를 열어 두세요.";
        }
        foreach(var choice in choices)choice.Box.Click+=(_,_)=>UpdateChoices();
        auto.Click+=(_,_)=>UpdateChoices();
        UpdateChoices();
        relayGroup.Children.Add(panel);
        d.body.Children.Add(Caption("모델 가이드"));
        var guide=new CheckBox { Content="사용 중인 모델의 가이드를 Claude Code 세션에 자동 적용",IsChecked=current.ApplyModelGuides,
            VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0) };
        d.body.Children.Add(guide);
        d.body.Children.Add(Info("모델마다 가이드 파일을 두면 RelayDeck에서 여는 Desktop의 Code 세션과 터미널 세션, 그 서브에이전트에 해당 모델의 가이드를 덧붙입니다. "+
            "파일이 없는 모델에는 아무것도 넣지 않습니다. 적용한 뒤 RelayDeck에서 여는 Desktop과 터미널부터 해당하며, "+
            $"터미널은 Claude Code {ModelGuides.MinimumCli} 이상이 필요합니다."));
        var guideFill=new CheckBox { Content="공식 가이드에서 가이드 파일을 자동으로 채우기",IsChecked=current.FillModelGuides,
            Margin=new Thickness(0,12,0,0),VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0) };
        d.body.Children.Add(guideFill);
        d.body.Children.Add(Info("하루에 한 번 Anthropic 문서 사이트에서 모델별 프롬프트 가이드를 가져와, 최근 7일 세션에서 실제로 관찰된 행동에 해당하는 "+
            "공식 문구만 모델마다 7일에 하나씩 파일에 넣습니다. 직접 쓰거나 고친 파일은 바꾸지 않습니다. 요청에는 모델 ID와 RelayDeck 버전만 들어갑니다."));
        var guideJudge=new CheckBox { Content="문구를 넣기 전에 Claude가 읽어 확인",IsChecked=current.JudgeModelGuides,
            Margin=new Thickness(0,12,0,0),VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(5,0,0,0) };
        d.body.Children.Add(guideJudge);
        d.body.Children.Add(Info("횟수만으로 넣지 않고, 그 행동이 세어진 대화의 짧은 발췌(요청, 마지막 응답, 다음 입력)를 Claude가 읽어 실제로 그 행동인지 확인한 뒤에 넣습니다. "+
            "내 지시 파일(CLAUDE.md, rules, agents, 메모리 색인)과 겹치거나 충돌하는 문구는 넣지 않고 제안으로 돌리며, 공식 가이드에 비추어 내 지시에서 고칠 곳도 제안합니다. "+
            "읽을 내용은 이 PC의 Claude Code로, 로그인된 계정 하나(화면의 위에서부터 첫 계정, 그 계정이 답하지 않으면 그다음 계정)를 통해 Claude("+
            MainWindow.JudgeModel(current.GuideJudgeModel)+")에게 보내며 그 계정의 사용량을 조금 씁니다. 등록한 모든 계정의 세션 발췌와 지시 파일이 그 계정으로 보내집니다. "+
            "RelayDeck은 발췌를 저장하지 않고 판단 결과의 숫자와 제안만 남깁니다."));
        void GuideChoices()
        {
            guideFill.IsEnabled=guide.IsChecked==true;
            guideJudge.IsEnabled=guide.IsChecked==true;
        }
        guide.Click+=(_,_)=>GuideChoices();
        GuideChoices();
        var guideFiles=new Button {Content="모델 가이드 열기",Margin=new Thickness(0,12,0,0),HorizontalAlignment=HorizontalAlignment.Left};
        guideFiles.Click+=(_,_)=>ShowModelGuides(owner,d,guide.IsChecked==true);
        d.body.Children.Add(guideFiles);
        d.body.Children.Add(Caption("Windows 알림 및 백그라운드 실행"));
        CheckBox Toggle(string text,bool enabled)
        {
            var box=new CheckBox {Content=text,IsChecked=enabled,Margin=new Thickness(0,4,0,5),
                Padding=new Thickness(5,0,0,0),VerticalContentAlignment=VerticalAlignment.Center};
            d.body.Children.Add(box);
            return box;
        }
        var notify=Toggle("잔여 한도가 20%, 10%, 5%에 도달하면 알림",current.LimitNotifications);
        var tray=Toggle("창을 닫아도 작업 표시줄 알림 영역에서 계속 실행",current.KeepInTray);
        d.body.Children.Add(Info("트레이 아이콘을 누르면 창이 다시 열립니다. 완전히 종료하려면 아이콘을 우클릭하고 ‘종료’를 선택하세요."));
        d.body.Children.Add(Caption("웹 계정 및 Claude 로그인 링크"));
        var web=Toggle("Desktop을 열 때 같은 계정의 Claude 웹 창도 열기",current.MatchWeb);
        d.body.Children.Add(Info("계정마다 따로 로그인하는 전용 창입니다. 처음 한 번만 로그인하면 됩니다. 평소 쓰는 Chrome과 Edge에는 영향을 주지 않습니다."));
        var link=new Button {Content="Windows 기본 앱 설정 열기",Margin=new Thickness(0,12,0,0),HorizontalAlignment=HorizontalAlignment.Left};
        var linkState=Info("");
        void DescribeLink() => linkState.Text=DesktopLinks.Connected
            ? "연결됨 · 브라우저에서 로그인하면 사용 중인 계정의 Claude 창으로 전달합니다."
            : "연결 안 됨 · 로그인하면 기본 Claude 창이 열릴 수 있습니다. 설정을 열고 CLAUDE 항목에서 RelayDeck을 선택하세요.";
        DescribeLink();
        d.Activated+=(_,_)=>DescribeLink();
        link.Click+=(_,_)=>{
            try {DesktopLinks.Connect();}
            catch(Exception){d.problem.Text="Windows 기본 앱 설정을 열지 못했습니다.";}
        };
        d.body.Children.Add(link);
        d.body.Children.Add(linkState);
        d.body.Children.Add(Caption("Desktop 세션 백업 자동 정리"));
        var limits=new System.Windows.Controls.Primitives.UniformGrid {Columns=2,Rows=1};
        ComboBox Limit(string label,int[] values,int selected,string unit)
        {
            var list=new ComboBox {Height=35,Padding=new Thickness(8,5,8,5),Margin=new Thickness(0,0,6,0)};
            System.Windows.Automation.AutomationProperties.SetName(list,label);
            foreach(int n in values)list.Items.Add(n==0 ? label+" 제한 없음" : $"{label} {n:N0}{unit}");
            list.SelectedIndex=Math.Max(0,Array.IndexOf(values,selected));
            limits.Children.Add(list);
            return list;
        }
        var days=Limit("기간",Preferences.DayOptions,current.BackupDays,"일");
        var size=Limit("용량",Preferences.SizeOptions,current.BackupMiB," MiB");
        d.body.Children.Add(limits);
        d.body.Children.Add(Info("제한을 설정하면 오래된 백업부터 자동 삭제합니다. 계정별로 각 세션의 최신 백업을 남기므로 설정한 용량을 초과할 수 있습니다."));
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
            current.KeepInTray=tray.IsChecked==true;
            current.LimitNotifications=notify.IsChecked==true;
            current.MatchWeb=web.IsChecked==true;
            current.BackupDays=Preferences.DayOptions[days.SelectedIndex];
            current.BackupMiB=Preferences.SizeOptions[size.SelectedIndex];
            current.ShowRemainingTime=remaining.IsChecked==true;
            current.ShowUsed=used.IsChecked==true;
            current.AutoSwitch=auto.IsChecked==true;
            current.PreferSoonestReset=byReset.IsChecked==true;
            current.ApplyModelGuides=guide.IsChecked==true;
            current.FillModelGuides=guideFill.IsChecked==true;
            current.JudgeModelGuides=guideJudge.IsChecked==true;
            if(allowRelay && current.AutoSwitch)
                foreach(var choice in choices.Where(x=>x.Key.Length!=0))
                {
                    if(choice.Box.IsChecked==true)current.SwitchAccounts.Add(choice.Key);
                    else current.SwitchAccounts.Remove(choice.Key);
                }
            current.Executable=custom;
            d.DialogResult=true;
        };
        return d.ShowDialog()==true;
    }
}
