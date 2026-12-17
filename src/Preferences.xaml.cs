using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LayerWatch;
public partial class Preferences:Window
{
    internal Settings Options {get;private set;}
    internal Mobile Channels {get;private set;}
    Region box;
    Point? start;
    readonly double aspect;
    readonly CancellationTokenSource stop=new();

    readonly Storage storage;
    internal Preferences(Settings s,Mobile mobile,ImageSource? frame,int tab,Storage? device=null)
    {
        storage=device??Storage.Default;
        InitializeComponent();
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-10);
        Closed+=(_,_)=>stop.Cancel();
        Options=s;Channels=mobile;
        Auto.IsChecked=s.AutoStart;Early.IsChecked=s.Early;Motion.IsChecked=s.Motion;Pattern.IsChecked=s.Pattern;FocusArea.IsChecked=s.Focus;
        Clips.IsChecked=s.Clips;Days.Text=s.KeepDays.ToString();Limit.Text=s.LimitMb.ToString();
        box=s.Box;Camera.Source=frame;
        aspect=frame!=null?frame.Width/frame.Height:4d/3;
        NoPreview.Visibility=frame==null?Visibility.Visible:Visibility.Collapsed;
        Fill(mobile);
        try
        {
            var all=storage.Records.List();
            Usage.Text=$"사용 {all.Sum(storage.Records.Bytes)/1048576d:0.0} MB   /   {s.LimitMb} MB     ·     전체 {all.Count}건   ·   보호 {all.Count(i=>i.Label.Length>0)}건";
        }
        catch { Usage.Text="보관 폴더를 읽을 수 없습니다."; }
        Pages.SelectedIndex=tab;
    }
    void ResizePreview(object sender,SizeChangedEventArgs e)
    {
        if(aspect<=0)return;
        double width=Math.Min(BoxSurface.ActualWidth,BoxSurface.ActualHeight*aspect);
        Surface.Width=Camera.Width=width;Surface.Height=Camera.Height=width/aspect;
        Draw(box);
    }
    void Draw(Region r)
    {
        Canvas.SetLeft(SelectionBox,r.X*Surface.Width);Canvas.SetTop(SelectionBox,r.Y*Surface.Height);
        SelectionBox.Width=r.W*Surface.Width;SelectionBox.Height=r.H*Surface.Height;
        AreaNote.Text=$"가로 {r.W:P0}  ·  세로 {r.H:P0}     각 방향 15% 이상 선택하세요.";
    }
    void ResetArea(object sender,RoutedEventArgs e){box=Region.Default;Draw(box);}
    Point Position(MouseEventArgs e)
    {
        var p=e.GetPosition(Surface);
        return new(Math.Clamp(p.X/Surface.Width,0,1),Math.Clamp(p.Y/Surface.Height,0,1));
    }
    void DragStart(object sender,MouseButtonEventArgs e){start=Position(e);Surface.CaptureMouse();}
    Region Dragged(Point a,Point b)=>new(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Abs(a.X-b.X),Math.Abs(a.Y-b.Y));
    void DragMoveArea(object sender,MouseEventArgs e)
    {
        if(start is {} p && e.LeftButton==MouseButtonState.Pressed)Draw(Dragged(p,Position(e)));
    }
    void DragEnd(object sender,MouseButtonEventArgs e)
    {
        if(start is {} p)
        {
            var region=Dragged(p,Position(e));
            if(region.Valid)box=region;
            Draw(box);Surface.ReleaseMouseCapture();start=null;
        }
    }
    void Fill(Mobile m)
    {
        Telegram.IsChecked=m.Telegram;BotToken.Password=m.Token;Chat.Text=m.Chat;Ntfy.IsChecked=m.Ntfy;
        Server.Text=m.Server;Topic.Password=m.Topic;Access.Password=m.Access;Attach.IsChecked=m.Photo;
    }
    Mobile ReadMobile()=>new(Telegram.IsChecked==true,BotToken.Password.Trim(),Chat.Text.Trim(),Ntfy.IsChecked==true,
        Server.Text.Trim(),Topic.Password.Trim(),Access.Password.Trim(),Attach.IsChecked==true);
    void ClearMobile(object sender,RoutedEventArgs e){Fill(new());Info.Text="저장하면 알림 설정과 입력 정보를 지웁니다.";}
    async void TestMobile(object sender,RoutedEventArgs e)
    {
        var m=ReadMobile();
        if(!m.Telegram && !m.Ntfy){Info.Text="시험할 알림 서비스를 선택하세요.";return;}
        Try.IsEnabled=false;
        Info.Text="전송 중…";
        try {Info.Text=string.Join(" · ",await m.Send("시험 알림입니다.",null,stop.Token));}
        catch {Info.Text="전송에 실패했습니다. 설정을 확인하세요.";}
        finally {Try.IsEnabled=true;}
    }
    void Save(object sender,RoutedEventArgs e)
    {
        var m=ReadMobile();
        if(m.Error() is {} error){Pages.SelectedIndex=2;Info.Text=error;return;}
        if(!int.TryParse(Days.Text,out int days)||days is <1 or >365 ||
           !int.TryParse(Limit.Text,out int limit)||limit is <100 or >51200)
        { Pages.SelectedIndex=1;Info.Text="보관 기간과 전체 한도 범위를 확인하세요.";return; }
        if((days<Options.KeepDays || limit<Options.LimitMb) && MessageBox.Show(this,
            "줄어든 한도에 따라 오래된 미분류 기록이 바로 삭제될 수 있습니다. 적용할까요?",
            "저장 한도 변경",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var changed=Options with {Early=Early.IsChecked==true,Motion=Motion.IsChecked==true,Area=box==Region.Default?null:box,
            Pattern=Pattern.IsChecked==true,AutoStart=Auto.IsChecked==true,Clips=Clips.IsChecked==true,Focus=FocusArea.IsChecked==true,KeepDays=days,LimitMb=limit};
        try
        {
            storage.SaveSettings(changed);
            if(m!=Channels)storage.SaveMobile(m);
            Channels=m;Options=changed;
            DialogResult=true;
        }
        catch {Info.Text="설정 파일을 저장할 수 없습니다. 쓰기 권한을 확인하세요.";}
    }
}
