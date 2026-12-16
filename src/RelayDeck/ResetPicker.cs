using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace RelayDeck;

internal sealed partial class Dialog
{
    internal List<(AccountRow Row,Identity User,CheckBox Box)> ResetChoices {get;}=[];
    internal Button ReadSelected=>accept;
    internal Button LinkSelected {get;}=new(){Content="웹 연결…",Margin=new Thickness(0,0,9,0)};

    // A local list of the actual signed-in Claude identities. A matching address
    // does not imply that the browser or a different account authorized this app.
    internal static (AccountRow[] Selected,bool Connect) PickResets(MainWindow owner,
        AccountRow[] candidates,Func<AccountRow,bool> linked,AccountRow? initial)
    {
        var dialog=new Dialog(owner,"초기화권 계정 선택","선택 조회"){
            Width=Math.Min(552,SystemParameters.WorkArea.Width-20)
        };
        var header=new DockPanel {Margin=new Thickness(0,16,0,5)};
        var all=new CheckBox {Content="전체 선택",VerticalContentAlignment=VerticalAlignment.Center,
            Cursor=System.Windows.Input.Cursors.Hand,Foreground=Ui.Brush("#294FCE")};
        DockPanel.SetDock(all,Dock.Right);
        header.Children.Add(all);
        header.Children.Add(Ui.Text("RelayDeck에 등록된 계정",14,"#3C4F72",true));
        dialog.body.Children.Add(header);
        bool connect=false;
        void Refresh()
        {
            var chosen=dialog.ResetChoices.Where(c=>c.Box.IsChecked==true).ToList();
            all.IsChecked=chosen.Count==0 ? false : chosen.Count==dialog.ResetChoices.Count ? true : null;
            dialog.accept.Content=$"선택 조회  {chosen.Count}개";
            dialog.accept.IsEnabled=chosen.Count>0;
            int missing=chosen.Count(c=>!linked(c.Row));
            dialog.LinkSelected.IsEnabled=missing>0;
            dialog.LinkSelected.Content=missing>0 ? $"웹 연결  {missing}개…" : "웹 연결…";
        }
        foreach(var row in candidates)
        {
            if(row.Who is not {} user)continue;
            bool connected=linked(row);
            var email=Ui.Text(user.Email,13,"#485F85");
            email.ToolTip=user.Email;
            email.Margin=new Thickness(0,3,0,0);
            var identity=new StackPanel{Margin=new Thickness(12,0,10,0)};
            identity.Children.Add(Ui.Text(row.Profile.Label,15,"#18243C",true));
            identity.Children.Add(email);
            var panel=new DockPanel();
            string status=row.Error!=null ? "조회 오류" : row.WebStatus ??
                (row.WebReading!=null ? "웹 확인됨" : row.Grants!=null ? "수량 확인됨" :
                connected ? "웹 연결됨" : "웹 인증 필요");
            var tag=connected || (row.Grants!=null && row.Error==null) ?
                Ui.Tag(status,"#086654","#DCF5EF") : Ui.Tag(status,"#885318","#FFF0D9");
            DockPanel.SetDock(tag,Dock.Right);
            panel.Children.Add(tag);
            panel.Children.Add(identity);
            var box=new CheckBox {Content=panel,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(2,0,0,0),
                Cursor=System.Windows.Input.Cursors.Hand,IsChecked=initial==null || initial==row};
            AutomationProperties.SetName(box,row.Profile.Label+" "+user.Email+" "+status);
            var border=new Border {Child=box,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),
                Padding=new Thickness(15,12,12,12),Margin=new Thickness(0,7,0,0)};
            void Paint()
            {
                border.Background=box.IsChecked==true ? Ui.Brush("#F2F6FF") : Brushes.White;
                border.BorderBrush=Ui.Brush(box.IsChecked==true ? "#ADC4FF" : "#DCE4F0");
            }
            box.Checked+=(_,_)=>{Paint();Refresh();};
            box.Unchecked+=(_,_)=>{Paint();Refresh();};
            Paint();
            dialog.ResetChoices.Add((row,user,box));
            dialog.body.Children.Add(border);
        }
        all.Click+=(_,_)=>{
            bool value=dialog.ResetChoices.Any(c=>c.Box.IsChecked!=true);
            foreach(var c in dialog.ResetChoices)c.Box.IsChecked=value;
            Refresh();
        };
        var info=Info("‘선택 조회’는 기존 로그인만 사용합니다. 초기화권 정보가 없는 계정은 ‘웹 연결’로 전용 창에서 따로 인증할 수 있습니다.");
        info.Margin=new Thickness(0,16,0,0);
        dialog.body.Children.Add(info);
        dialog.bottom.Children.Insert(1,dialog.LinkSelected);
        dialog.LinkSelected.Click+=(_,_)=>{connect=true;dialog.DialogResult=true;};
        dialog.accept.Click+=(_,_)=>dialog.DialogResult=true;
        Refresh();
        if(dialog.ShowDialog()!=true)return ([],false);
        var selected=dialog.ResetChoices.Where(c=>c.Box.IsChecked==true && c.User==c.Row.Who).Select(c=>c.Row).ToArray();
        return (selected,connect);
    }
}
