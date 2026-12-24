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
    internal Preferences(Settings s,Mobile mobile,ImageSource? frame,int tab,Storage? device=null,bool cameraOnly=false,Guid profile=default)
    {
        storage=device??Storage.Default;
        InitializeComponent();
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-10);
        Closed+=(_,_)=>stop.Cancel();
        Options=s;Channels=mobile;
        LoadFilm(s.Film);
        if(!cameraOnly)
        {
            Auto.Visibility=Visibility.Collapsed;
            AutoHint.Margin=new Thickness(0,4,0,11);
            AutoHint.Text="상세 화면의 Auto를 켜면 출력에 맞춰 감시를 시작하고 완료·취소 시 대기합니다. 저장한 기기는 다음 실행에도 적용됩니다.";
        }
        Auto.IsChecked=s.AutoStart;Early.IsChecked=s.Early;Motion.IsChecked=s.Motion;Pattern.IsChecked=s.Pattern;FocusArea.IsChecked=s.Focus;
        Stabilize.IsChecked=s.Stabilize;
        Clips.IsChecked=s.Clips;Days.Text=s.KeepDays.ToString();Limit.Text=s.LimitMb.ToString();
        box=s.Box;Camera.Source=frame;
        aspect=frame!=null?frame.Width/frame.Height:4d/3;
        NoPreview.Visibility=frame==null?Visibility.Visible:Visibility.Collapsed;
        Fill(mobile);
        try
        {
            var all=storage.Records.List();
            Usage.Text=$"사용 {all.Sum(storage.Records.Bytes)/1048576d:0.0} MB   /   {s.LimitMb} MB     ·     전체 {all.Count}건   ·   보호 {all.Count(i=>i.Protected)}건";
        }
        catch { Usage.Text="보관 폴더를 읽을 수 없습니다."; }
        LearnStable.IsChecked=s.AutoLearn;
        InitAdvisor(s.Terra,profile);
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
    void ResetArea(object sender,RoutedEventArgs e){box=Region.Default;Draw(box);UpdateConsent();}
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
            UpdateConsent();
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
    static readonly int[] periods=[5,10,30,60,0],rates=[15,24,30,60];
    string destination="";
    Guid folderKey;
    void LoadFilm(LapseOptions f)
    {
        FilmPeriod.ItemsSource=periods.Select(i=>i==0?"레이어마다":i+"초");
        FilmRate.ItemsSource=rates.Select(i=>i+" fps");
        FilmPeriod.SelectedIndex=Array.IndexOf(periods,f.Interval);
        FilmRate.SelectedIndex=Array.IndexOf(rates,f.Fps);
        FilmEnabled.IsChecked=f.Enabled;Gather.IsChecked=f.Samples;
        FilmDays.Text=f.Days.ToString();FilmLimit.Text=f.LimitGB.ToString();StudyLimit.Text=f.TrainingMB.ToString();
        folderKey=f.Key==Guid.Empty?Guid.NewGuid():f.Key;
        SetFolder(f.Destination);
        try
        {
            var samples=storage.Records.Training;
            var rows=samples.List();
            TrainingUsage.Text=$"사용 {rows.Sum(samples.Bytes)/1048576d:0.0} MB    ·    후보 {rows.Count}장    ·    분류 완료 {rows.Count(i=>i.Label!="")}장";
        }
        catch{TrainingUsage.Text="학습 자료를 읽을 수 없습니다.";}
    }
    void SetFolder(string dir)
    {
        destination=dir;
        FilmPath.Text=dir==""?new LapseOptions().Folder(storage.Records):dir;
        FilmPath.ToolTip=FilmPath.Text;
        PathInfo.Text=dir==""?"기기별 기본 폴더입니다. 저장 위치를 바꿔도 기존 파일은 이동하지 않습니다.":
            $"선택한 폴더 안의 LayerWatch-{folderKey.ToString("N")[..12]}에 저장합니다. 이전 폴더의 영상은 옮기거나 정리하지 않습니다.";
    }
    void ResetFolder(object sender,RoutedEventArgs e)=>SetFolder("");
    void PickFolder(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="타임랩스 저장 위치 선택",Multiselect=false};
        if(dialog.ShowDialog(this)==true)SetFolder(dialog.FolderName);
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
        if(FilmPeriod.SelectedIndex<0 || FilmRate.SelectedIndex<0 || !int.TryParse(FilmDays.Text,out int age) ||
            !int.TryParse(FilmLimit.Text,out int gb) || !int.TryParse(StudyLimit.Text,out int mb))
        { Pages.SelectedIndex=3;Info.Text="촬영 간격과 보관 한도를 확인하세요.";return; }
        var film=new LapseOptions(FilmEnabled.IsChecked==true,periods[FilmPeriod.SelectedIndex],rates[FilmRate.SelectedIndex],
            age,gb,mb,Gather.IsChecked==true,destination,destination==""?Options.Film.Key:folderKey);
        if(!film.Valid){Pages.SelectedIndex=3;Info.Text="영상 기간과 용량, 학습 한도 범위를 확인하세요.";return;}
        if((age<Options.Film.Days || gb<Options.Film.LimitGB || mb<Options.Film.TrainingMB) &&
            MessageBox.Show(this,"한도를 줄이면 오래된 영상과 미분류 후보가 정리됩니다. 적용할까요?","저장 한도 변경",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        if(film.Enabled && film!=Options.Film)
        {
            try
            {
                string dir=new FilmLibrary(storage.Records,film).Prepare();
                using var probe=new System.IO.FileStream(System.IO.Path.Combine(dir,Guid.NewGuid()+".tmp"),System.IO.FileMode.CreateNew,
                    System.IO.FileAccess.Write,System.IO.FileShare.None,1,System.IO.FileOptions.DeleteOnClose);
            }
            catch{Pages.SelectedIndex=3;Info.Text="쓸 수 있는 로컬 또는 외장 드라이브 폴더를 선택하세요.";return;}
        }
        var changed=Options with {Timelapse=film==Options.Film?Options.Timelapse:film,Early=Early.IsChecked==true,Motion=Motion.IsChecked==true,Area=box==Region.Default?null:box,
            Pattern=Pattern.IsChecked==true,Stabilize=Stabilize.IsChecked==true,AutoStart=Auto.IsChecked==true,Clips=Clips.IsChecked==true,Focus=FocusArea.IsChecked==true,KeepDays=days,LimitMb=limit};
        try
        {
            var api=ReadAdvisor();
            if(api is {Enabled:true} && Secret.Password.Length>0)TerraVault.Save(storage,api,Secret.Password.Trim());
            changed=changed with {AutoLearn=LearnStable.IsChecked==true,Terra=api};
            storage.SaveSettings(changed);
            if(m!=Channels)storage.SaveMobile(m);
            Channels=m;Options=changed;
            DialogResult=true;
        }
        catch(ArgumentException problem){Pages.SelectedIndex=4;Info.Text=problem.Message;}
        catch {Info.Text="설정 파일을 저장할 수 없습니다. 쓰기 권한을 확인하세요.";}
    }
}
