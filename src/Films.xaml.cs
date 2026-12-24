using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LayerWatch;

public partial class Films:Window
{
    readonly FilmLibrary library;
    readonly LapseOptions settings;
    readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromMilliseconds(45)};
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(90)};
    Film? film;
    Incident[] samples=[];
    int[] jumps=[];
    int? start,end;
    int revision;
    bool reading;
    string dir="";
    public bool SettingsRequested {get;private set;}
    int Index=>(int)Seek.Value;
    internal Films(Archive archive,LapseOptions options,string status)
    {
        library=new(archive,options);settings=options;
        InitializeComponent();
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-10);
        Labels.ItemsSource=Archive.Tags.Select(t=>t==""?"미분류":t);
        Filter.SelectedIndex=0;
        clock.Tick+=(_,_)=>{
            if(film!=null)Seek.Value=Math.Min(Seek.Maximum,Math.Round(Player.Position.TotalSeconds*film.Fps));
        };
        debounce.Tick+=(_,_)=>LoadStill();
        Closed+=(_,_)=>{revision++;film=null;clock.Stop();debounce.Stop();Player.Close();};
        Reload();
        if(Info.Text=="")Info.Text=status;
    }
    void Reload()
    {
        Guid? selected=film?.Id;
        try
        {
            dir=library.Folder;
            Location.Text=dir;Location.ToolTip=dir;
            var list=library.List();
            Count.Text=$"완성 영상  {list.Count}개";
            Recover.Visibility=library.Pending().Length>0?Visibility.Visible:Visibility.Collapsed;
            Tasks.ItemsSource=list;
            Tasks.SelectedItem=list.Find(f=>f.Id==selected)??list.FirstOrDefault();
            if(list.Count==0)SelectFilm(null!,null!);
        }
        catch{Info.Text="저장 위치에 접근할 수 없습니다. 촬영 설정에서 폴더를 확인하세요.";}
    }
    void Refresh(object sender,RoutedEventArgs e){Info.Text="";Reload();}
    void SelectFilm(object sender,SelectionChangedEventArgs e)
    {
        Pause();Player.Close();revision++;debounce.Stop();Still.Source=null;
        start=end=null;
        film=Tasks.SelectedItem as Film;
        Seek.Value=0;
        Seek.Maximum=Math.Max(0,(film?.Frames.Length??1)-1);
        Empty.Visibility=film==null?Visibility.Visible:Visibility.Collapsed;
        Play.IsEnabled=Seek.IsEnabled=From.IsEnabled=To.IsEnabled=SaveVideo.IsEnabled=SaveTag.IsEnabled=Labels.IsEnabled=film!=null;
        Empty.Text=settings.Enabled?"감시한 작업이 끝나면 여기에 영상이 표시됩니다.\n촬영 중에는 상세 화면에서 저장 장수를 확인하세요.":"촬영 설정에서 자동 촬영을 켜세요.\n감시 중인 출력부터 타임랩스를 만듭니다.";
        Heading.Text=film==null?"완성된 영상이 없습니다":$"{film.Start.LocalDateTime:yyyy.MM.dd  HH:mm:ss}   ·   촬영 {film.Frames[^1].Clock}";
        if(film!=null)Player.Source=new Uri(film.Video(dir));
        Filter.SelectedIndex=0;
        Recount();ShowPoint();Draw();LoadStill();
    }
    void Recount()
    {
        try{samples=film==null?[]:library.Samples(film);}
        catch{samples=[];Info.Text="학습 자료를 읽을 수 없습니다.";}
        AllNormal.IsEnabled=samples.Any(s=>s.Label=="");
        Summary.Text=film==null?$"MP4 · H.264    /    {settings.Fps} fps    /    {settings.Days}일 · {settings.LimitGB} GB":
            $"정지 후보 {film.Frames.Count(m=>m.Event.StartsWith("불량 감지"))}건   ·   최고 {(film.Frames.Any(m=>m.View!=null)?"위험 지수":"AI 원점수")} {film.Frames.Max(m=>m.Score):P0}   ·   학습 후보 {samples.Length}장 중 {samples.Count(s=>s.Label!="")}장 분류   ·   {film.Fps} fps";
        Populate();
    }
    void ChangeFilter(object sender,SelectionChangedEventArgs e)=>Populate();
    void Populate()
    {
        Highlights.ItemsSource=null;jumps=[];
        if(film==null)return;
        bool training=Filter.SelectedIndex==1;
        jumps=training?samples.Select(s=>s.FrameIndex).ToArray():
            Enumerable.Range(0,film.Frames.Length).Where(i=>film.Frames[i].Event!="" || film.Frames[i].Score>=.75f).ToArray();
        Highlights.ItemsSource=jumps.Select((i,n)=>{
            var m=film.Frames[i];
            string kind=training?(samples[n].Label==""?"미분류":samples[n].Label):m.Event!=""?"감지":"고득점";
            return $"{m.Clock}   {kind}   {m.Score:P0}";
        }).ToArray();
    }
    void Jump(object sender,SelectionChangedEventArgs e)
    {
        int i=Highlights.SelectedIndex;
        if(i<0 || i>=jumps.Length)return;
        Pause();Seek.Value=jumps[i];ShowPoint();LoadStill();
    }
    void ResizeMarkers(object sender,SizeChangedEventArgs e)=>Draw();
    void Draw()
    {
        Marks.Children.Clear();
        if(film==null || Marks.ActualWidth<1)return;
        var marks=Enumerable.Range(0,film.Frames.Length).Where(i=>film.Frames[i].Event!="" || film.Frames[i].Score>=.75f)
            .GroupBy(i=>(int)(i*(Marks.ActualWidth-6)/Math.Max(1,Seek.Maximum)));
        foreach(var group in marks)
        {
            bool red=group.Any(i=>film.Frames[i].Event!="");
            var dot=new Ellipse{Width=7,Height=7,Fill=red?Brushes.Firebrick:Brushes.DarkOrange};
            Canvas.SetLeft(dot,group.Key);Marks.Children.Add(dot);
        }
    }
    void ShowPoint()
    {
        if(film==null){Range.Text="장면 분류";PositionText.Text="";return;}
        var m=film.Frames[Index];
        var sample=samples.FirstOrDefault(s=>s.FrameIndex==Index);
        string raw=(m.Light.HasValue?$"   L {m.Light:P0}":"")+(m.Standard.HasValue?$"   S {m.Standard:P0}":"");
        PositionText.Text=$"{m.Clock}  ·  {Index+1:N0} / {film.Frames.Length:N0}장  ·  {(m.Layer>0?m.Layer+"층":"레이어 —")}  ·  {(m.View.HasValue?"위험":"AI")} {m.Score:P0}{raw}   {m.Event}";
        PositionText.ToolTip=PositionText.Text+"  "+m.Signal;
        if(start==null)Labels.SelectedIndex=sample==null?0:Array.IndexOf(Archive.Tags,sample.Label);
        Range.Text=start==null?"현재 장면  ·  "+(sample?.Label is {Length:>0} label?label:"미분류"):
            end==null?$"시작 {film.Frames[start.Value].Clock}  ·  끝점을 지정하세요":
            $"{film.Frames[start.Value].Clock} ~ {film.Frames[end.Value].Clock}  ·  후보 {samples.Count(s=>s.FrameIndex>=start && s.FrameIndex<=end)}장";
    }
    async void LoadStill()
    {
        debounce.Stop();
        if(film==null || reading || clock.IsEnabled)return;
        reading=true;
        while(film is {} f && !clock.IsEnabled)
        {
            int i=Index,token=revision;
            try
            {
                var image=await Task.Run(()=>f.Still(dir,i));
                if(token==revision && Index==i && !clock.IsEnabled){Still.Source=image;Still.Visibility=Visibility.Visible;break;}
            }
            catch{if(token==revision){Info.Text="해당 장면을 읽을 수 없습니다.";break;}}
        }
        reading=false;
    }
    void Scrub(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(film==null)return;
        ShowPoint();
        if(clock.IsEnabled && Math.Abs(Player.Position.TotalSeconds*film.Fps-Index)>1)Player.Position=TimeSpan.FromSeconds((double)Index/film.Fps);
        if(!clock.IsEnabled){Still.Source=null;debounce.Stop();debounce.Start();}
    }
    void Pause(){clock.Stop();Player.Pause();Play.Content="재생";}
    void Toggle(object sender,RoutedEventArgs e)
    {
        if(film==null)return;
        if(clock.IsEnabled){Pause();LoadStill();return;}
        if(Seek.Value==Seek.Maximum)Seek.Value=0;
        Still.Visibility=Visibility.Collapsed;
        Player.Position=TimeSpan.FromSeconds((double)Index/film.Fps);
        Player.Play();clock.Start();Play.Content="일시정지";
    }
    void Ended(object sender,RoutedEventArgs e){Pause();Seek.Value=Seek.Maximum;LoadStill();}
    void Failed(object sender,ExceptionRoutedEventArgs e){Pause();Info.Text="재생에 실패했습니다. 슬라이더로 장면을 확인하세요.";LoadStill();}
    void StartRange(object sender,RoutedEventArgs e){Pause();start=Index;end=null;ShowPoint();}
    void EndRange(object sender,RoutedEventArgs e){Pause();start??=0;end=Index;if(start>end)(start,end)=(end,start);ShowPoint();}
    void ClearRange(object sender,RoutedEventArgs e){Pause();start=end=null;ShowPoint();}
    void Label(object sender,RoutedEventArgs e)
    {
        if(film==null || Labels.SelectedIndex<0)return;
        if(start!=null && end==null){Info.Text="끝점을 지정하거나 현재 장면을 선택하세요.";return;}
        Save(start??Index,end??Index,Archive.Tags[Labels.SelectedIndex],false);
    }
    void MarkAll(object sender,RoutedEventArgs e)
    {
        if(film==null)return;
        Pause();
        if(MessageBox.Show(this,"전체 영상을 검토했나요? 아직 분류하지 않은 후보만 정상으로 저장합니다. 기존 분류는 유지됩니다.",
            "정상 사례 저장",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            Save(0,film.Frames.Length-1,Archive.Normal,true);
    }
    void Save(int a,int b,string label,bool all)
    {
        Pause();
        if(film==null)return;
        if(a!=b && !all && samples.Any(s=>s.FrameIndex>=a && s.FrameIndex<=b && s.Label!="" && s.Label!=label) &&
            MessageBox.Show(this,"이 구간에 이미 분류한 사진이 있습니다. 분류를 변경할까요?","구간 분류",MessageBoxButton.YesNo,
                MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try
        {
            int count=library.Classify(film,a,b,label,all);
            Info.Text=count==0?"변경할 후보가 없습니다.":$"{count}장 분류 저장 · 학습 자료 관리에서 검토하고 ZIP으로 내보낼 수 있습니다.";
        }
        catch{Info.Text="일부 분류를 저장하지 못했습니다. 학습 한도와 파일 상태를 확인하세요.";}
        start=end=null;Recount();ShowPoint();
    }
    void Study(object sender,RoutedEventArgs e)
    {
        Pause();new Records(library.Training){Owner=this,Title="타임랩스 학습 자료"}.ShowDialog();Recount();ShowPoint();
    }
    void OpenFolder(object sender,RoutedEventArgs e)
    {
        try{Process.Start(new ProcessStartInfo(library.Prepare()){UseShellExecute=true});}
        catch{Info.Text="저장 폴더를 열 수 없습니다.";}
    }
    void SaveCopy(object sender,RoutedEventArgs e)
    {
        if(film==null)return;
        var dialog=new SaveFileDialog{FileName=$"LayerWatch_{film.Start.LocalDateTime:yyyyMMdd_HHmmss}.mp4",Filter="MP4 영상|*.mp4"};
        if(dialog.ShowDialog(this)!=true)return;
        try{File.Copy(film.Video(dir),dialog.FileName,false);Info.Text="영상 복사본을 저장했습니다.";}
        catch{Info.Text="기존 파일과 겹치지 않는 새 이름과 저장 위치를 선택하세요.";}
    }
    void Configure(object sender,RoutedEventArgs e){SettingsRequested=true;Close();}
    async void Resume(object sender,RoutedEventArgs e)
    {
        Recover.IsEnabled=false;
        try
        {
            int ok=0,failed=0;
            foreach(string path in library.Pending())
            {
                try{await library.ConvertAsync(path,_=>{});ok++;}
                catch{failed++;}
            }
            Reload();Info.Text=$"복구 완료 {ok}건 · 촬영 중이거나 변환할 수 없는 원본 {failed}건 보존";
        }
        catch{Info.Text="저장 장치에 접근할 수 없습니다.";}
        finally{Recover.IsEnabled=true;}
    }
}
