using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace LayerWatch;

public partial class PrinterTile : UserControl
{
    readonly PrinterView view;
    static readonly Brush gray=new SolidColorBrush(Color.FromRgb(232,238,247)),
        blue=new SolidColorBrush(Color.FromRgb(33,85,204)),mint=new SolidColorBrush(Color.FromRgb(219,246,235)),
        orange=new SolidColorBrush(Color.FromRgb(255,233,211));
    internal PrinterTile(PrinterView device)
    {
        view=device;
        InitializeComponent();
    }
    void Open(object sender,RoutedEventArgs e)=>view.OpenDetail();
    async void ToggleClick(object sender,RoutedEventArgs e)
    {
        if(!view.Connected){view.OpenDetail();return;}
        await view.Toggle();
    }
    internal void ShowFrame(Frame? frame)
    {
        Preview.ImageSource=frame?.Preview;
        Empty.Visibility=frame==null?Visibility.Visible:Visibility.Collapsed;
    }
    internal void Sync()
    {
        var u=view.Last;
        bool flag=view.Unread || u?.Warning==true;
        Title.Text=view.Alias;
        Title.ToolTip=view.Alias+" · "+view.TypeName;
        AutomationProperties.SetName(FocusCard,view.Alias+" 상세 보기");
        State.Text=view.Unread?"새 알림":view.LinkState.Text;
        State.Foreground=flag?Brushes.SaddleBrown:view.Armed?Brushes.DarkGreen:Brushes.DarkSlateGray;
        Pill.Background=flag?orange:view.Armed?mint:gray;
        Shell.BorderBrush=flag?Brushes.DarkOrange:gray;
        Mode.Text=view.Mode=="카메라 전용"?view.Mode:view.Mode+"  ·  "+view.TypeName;
        if(view.FilmStatus.Text.Contains("촬영 중"))Mode.Text+="  ·  녹화";
        Mode.ToolTip=Mode.Text+"  "+view.FilmStatus.Text;
        Empty.Text=view.Waiting?"출력 시작 대기":view.Retrying?"자동 연결 대기":view.Connected?"영상 대기":"연결 안 됨";
        JobName.Text=u?.Stale==true?"마지막 수신값 · 재연결 중":u?.Job?.CameraOnly==true?"카메라 영상":u?.Job?.Ended==true?
            u.Job.Label:u?.Job==null?view.Hint.Text:view.JobName.Text;
        JobName.ToolTip=JobName.Text;
        Percent.Text=view.Percent.Text;
        Progress.Value=view.JobBar.Value;
        Reading.Text=u?.Score is {} score?$"위험 {score:P0}  ·  {view.Consecutive.Text}":view.WatchState.Text;
        Reading.ToolTip=view.WatchState.Text+"  "+view.Breakdown.Text+"  "+view.PatternState.Text;
        Warning.Text=view.Unread?view.LastAlert:u?.Message;
        Warning.ToolTip=Warning.Text;
        Notice.Visibility=flag?Visibility.Visible:Visibility.Collapsed;
        Toggle.Content=view.Busy?"연결 처리 중":!view.Connected?"연결 설정":view.Waiting?"대기 해제":view.Armed?"감시 중지":"감시 시작";
        Toggle.ToolTip=view.Automatic && view.Armed?"이 기기의 Auto를 끕니다. 출력은 계속됩니다.":view.Armed?"이 기기의 감시만 끕니다. 출력은 계속됩니다.":view.Mode;
        Toggle.IsEnabled=!view.Busy;
        Toggle.Background=view.Armed || !view.Connected?gray:blue;
        Toggle.Foreground=view.Armed || !view.Connected?Brushes.DarkSlateGray:Brushes.White;
    }
}
