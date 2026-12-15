using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace RelayDeck;

// The guide and the small inline hints describe the same dashboard actions.
internal sealed record HelpEntry(string Label,string Explanation);
internal static class ScreenHelp
{
    internal static readonly Dictionary<string,HelpEntry> Topics=new()
    {
        ["Share"]=new("세션 공유","켜 두면 Claude Desktop의 Code 탭에 저장된 대화를 다른 계정에서 이어갈 수 있습니다. 일반 채팅과 Cowork는 제외됩니다."),
        ["Launch"]=new("실행 · 새 창","기존 Desktop 창을 닫고 선택한 계정으로 엽니다. 진행 중인 작업과 입력을 먼저 저장하세요."),
        ["Keep"]=new("기존 창 유지하고 열기","계정의 ••• 메뉴에서 선택하세요. 기존 창을 열어 둔 채 저장된 세션을 새 창에 반영합니다. 같은 대화를 동시에 편집하지 마세요."),
        ["Add"]=new("계정 추가","일반 창은 Claude 웹에 로그인한 계정으로 연결됩니다. 다른 계정을 추가할 때는 시크릿 창도 쓸 수 있습니다."),
        ["Account"]=new("계정 · 실행 중","선택한 모드에서 실행 중인 계정만 초록색으로 표시합니다. Desktop 창과 터미널은 따로 확인합니다. 주황색은 별도 작업에 대한 안내입니다."),
        ["Five"]=new("5시간","현재 5시간 구간에 남은 한도입니다. 정보 없음은 조회 결과에 이 항목이 빠졌다는 뜻입니다."),
        ["Week"]=new("주간 전체","모든 모델을 합친 주간 잔여율입니다. 막대에 마우스를 올리면 정확한 초기화 시각을 볼 수 있습니다."),
        ["Model"]=new("모델별 주간","Fable 등 표시된 모델에 남은 주간 한도입니다. 주간 전체와 모델별 잔여량을 함께 확인하세요."),
        ["Reset"]=new("초기화권","종류별 수량과 가장 가까운 만료를 표시합니다. 정보가 없으면 Claude Desktop에서 설정 → 사용량을 열고 RelayDeck을 새로고침하세요. Desktop 옆 시각은 마지막으로 읽은 때입니다. 초기화권은 사용하지 않습니다."),
        ["Refresh"]=new("새로고침 · 설정","F5로 모든 계정을 다시 조회합니다. 톱니바퀴에서 조회 간격과 초기화 시간 표시 방식을 바꿀 수 있습니다."),
        ["Folder"]=new("작업 폴더","터미널을 시작할 프로젝트 폴더입니다. Desktop의 Code 탭을 열 때는 선택할 필요가 없습니다."),
        ["TerminalShare"]=new("세션 공유","선택한 작업 폴더에서 터미널 대화를 계정 간에 이어갑니다. 끄면 계정마다 독립된 새 대화를 시작합니다."),
        ["TerminalLaunch"]=new("실행 · 이어서","선택한 계정으로 Claude Code 터미널을 엽니다. 대화를 바꾸려면 기존 터미널에서 /exit로 종료하세요."),
        ["Connect"]=new("기존 세션 연결","터미널에서 저장한 대화를 선택합니다. 연결하면 실행 버튼이 ‘이어서’로 바뀝니다. Desktop 세션 공유에는 필요 없습니다."),
        ["Switch"]=new("자동 전환","설정에서 선택한 계정으로 한도 소진 시 터미널 대화를 이어갑니다. Desktop의 열린 창은 자동으로 바뀌지 않습니다.")
    };
}

public sealed class Hint : Control
{
    public string Topic
    {
        get;
        set
        {
            field=value;
            var entry=ScreenHelp.Topics[value];
            AutomationProperties.SetName(this,entry.Label+" 설명");
            AutomationProperties.SetHelpText(this,entry.Explanation);
            var text=Ui.Text(entry.Label+"\n"+entry.Explanation,13,"#223553");
            text.MaxWidth=288;
            text.TextWrapping=TextWrapping.Wrap;
            text.TextTrimming=TextTrimming.None;
            text.LineHeight=20;
            ToolTip=new ToolTip{Content=text,Background=Brushes.White,BorderBrush=Ui.Brush("#B6C7E2"),
                Padding=new Thickness(13,9,13,10),Placement=PlacementMode.Bottom,VerticalOffset=3};
        }
    }="";
}

internal sealed partial class Dialog
{
    public static void ShowGuide(MainWindow owner)
    {
        var guide=new Dialog(owner,"RelayDeck 화면 사용법","닫기")
        {Width=Math.Min(660,SystemParameters.WorkArea.Width-24)};
        guide.bottom.Children.RemoveAt(0);
        guide.accept.IsCancel=true;
        guide.accept.Click+=(_,_)=>guide.DialogResult=true;
        guide.problem.Visibility=Visibility.Collapsed;
        guide.bottom.Margin=new Thickness(0,18,0,0);
        var intro=Ui.Text("상단에서 Desktop 또는 터미널을 선택한 뒤 계정의 ‘실행’을 누르세요.\n모드만 바꾸면 열린 창은 유지됩니다. 세션 공유 설정은 모드별로 저장됩니다.",14,"#20459D",true);
        intro.TextWrapping=TextWrapping.Wrap;
        intro.LineHeight=23;
        guide.body.Children.Add(new Border {Background=Ui.Brush("#EEF4FF"),CornerRadius=new CornerRadius(8),
            Padding=new Thickness(14,10,14,11),Margin=new Thickness(0,14,0,0),Child=intro});
        void Section(string heading,params string[] topics)
        {
            var title=Ui.Text(heading,16,"#1B3765",true);
            title.Margin=new Thickness(0,18,0,7);
            guide.body.Children.Add(title);
            foreach(string topic in topics)
            {
                var entry=ScreenHelp.Topics[topic];
                var row=new DockPanel{Margin=new Thickness(0,5,10,5)};
                var caption=Ui.Text(entry.Label,13,"#243656",true);
                caption.VerticalAlignment=VerticalAlignment.Top;
                caption.Width=148;
                caption.LineHeight=20;
                caption.TextWrapping=TextWrapping.Wrap;
                row.Children.Add(caption);
                var text=Info(entry.Explanation);
                text.Margin=new Thickness(0);
                text.TextTrimming=TextTrimming.None;
                row.Children.Add(text);
                guide.body.Children.Add(row);
            }
        }
        Section("Claude Desktop","Share","Launch","Keep");
        Section("계정과 잔여 한도","Add","Account","Five","Week","Model","Reset","Refresh");
        Section("터미널 전용 기능","Folder","TerminalShare","TerminalLaunch","Connect","Switch");
        guide.ShowDialog();
    }
}

public partial class MainWindow
{
    void HelpClick(object sender,RoutedEventArgs e)=>Dialog.ShowGuide(this);
}
