using System;
using System.Windows.Threading;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;

namespace LayerWatch;

public partial class PrinterView:UserControl
{
    readonly MainWindow host;
    bool learnCurrent=Environment.GetCommandLineArgs().Contains("--learn-current",StringComparer.OrdinalIgnoreCase);
    internal readonly Storage Store;
    internal readonly PrinterTile Tile;
    internal string Alias {get;private set;}
    internal string TypeName=>server?.Name??"AD5M Pro";
    internal void OpenDetail()=>host.ShowDetail(this);
    internal bool Configured=>server!=null || Address.Text!="" || Pin.Password.Length!=0;
    internal bool Connected=>connection!=null;
    internal bool Armed=>session?.Armed==true;
    internal bool Automatic=>AutoWatch.IsChecked==true;
    internal bool Waiting=>Automatic && Armed && Last?.Waiting==true;
    internal bool Retrying=>retry.IsEnabled;
    internal bool Busy=>!Action.IsEnabled;
    internal bool ReturningToGrid;
    internal bool WillArm=>bound!=null && preferences.AutoStart;
    internal bool Unread {get;private set;}
    internal Update? Last {get;private set;}
    internal string? LastAlert {get;private set;}
    internal string Mode=>server?.ViewOnly==true?"카메라 전용":(current??Selection()).AutoPause && Last?.Job is not ({CanPause:false} or {Running:true,Progress:1})?((current??Selection()).Terra?.Enabled==true?"자동 정지 · 보조 AI 검토":"자동 정지"):"알림 전용";
    internal Frame? Latest=>shown;
    internal Pairing? Bound=>bound;
    readonly CancellationTokenSource lifetime=new();
    CancellationTokenSource? connection;
    WatchSession? session;
    Settings? current;
    Pairing? bound;
    ServerProfile? server;
    Task? run;
    bool closing;
    Settings preferences=new();
    volatile Mobile mobile=new();
    Frame? shown;
    readonly DispatcherTimer retry=new(){Interval=TimeSpan.FromSeconds(15)};
    readonly DispatcherTimer cleanup=new(){Interval=TimeSpan.FromHours(1)};
    static readonly Brush blue=Brushes.RoyalBlue, good=Brushes.SeaGreen, warn=Brushes.DarkOrange;

    internal PrinterView(MainWindow window,Storage storage,string name)
    {
        host=window;Store=storage;Alias=name;
        InitializeComponent();
        Tile=new PrinterTile(this);
        Threshold.ValueChanged+=(_,_)=>Labels();
        Required.ValueChanged+=(_,_)=>Labels();
        AutoPause.Click+=(_,_)=>{Labels();Refresh();};
        Model.SelectionChanged+=(_,_)=>Labels();
        Remember.Unchecked+=(_,_)=>{
            if(!Store.Saved)return;
            try { Store.Forget(); Note("이 PC에 저장한 연결 정보를 삭제했습니다."); }
            catch { Remember.IsChecked=true; Hint.Text="저장 정보를 지울 수 없습니다. 폴더 쓰기 권한을 확인하세요."; }
        };
        retry.Tick+=(_,_)=>RetrySaved();
        cleanup.Tick+=(_,_)=>CleanArchive();
        Labels();
        Refresh();
    }
    internal async Task Shutdown()
    {
        closing=true;
        cleanup.Stop();retry.Stop();
        if(session!=null)session.Armed=false;
        lifetime.Cancel();
        if(run!=null)await run;
    }
    internal void RestoreProfile()
    {
        try
        {
            var s=preferences=Store.Read();
            Model.SelectedIndex=s.Dual?0:s.Standard?2:1;
            Wide.IsChecked=s.Wide;
            AutoPause.IsChecked=s.AutoPause && Store.Saved;
            Threshold.Value=s.Threshold;
            Required.Value=s.Required;
        }
        catch { Note("설정을 읽지 못해 기본값을 적용했습니다."); }
        Labels();
        try { mobile=Store.LoadMobile(); }
        catch { Note("휴대폰 설정 복호화 실패 · 외부 알림 꺼짐"); }
        CleanArchive();
        cleanup.Start();
        try { bound=Store.Load(); }
        catch { Remember.IsChecked=true; Hint.Text="이 계정에서 저장 정보를 열 수 없습니다. 저장을 해제하고 다시 입력하세요.";return; }
        if(bound!=null)
        {
            server=bound.Server;
            Address.Text=bound.Device?.Address??"";
            Pin.Password=bound.Code;
            ProtocolControls();
            Remember.IsChecked=true;
            Note("이 Windows 계정의 연결 정보를 불러왔습니다.");
            if(!string.IsNullOrWhiteSpace(bound.Alias))Alias=bound.Alias;
        }
        Refresh();
    }
    internal void StartSaved(bool preview)
    {
        if(bound==null)return;
        AutoWatch.IsChecked=!preview && preferences.AutoStart && server?.ViewOnly!=true;
        _=Begin(preferences.AutoStart && !preview);
    }
    internal void Rename(string alias)
    {
        if(bound!=null)
        {
            var saved=bound with {Alias=alias};
            if(Store.Saved)Store.Remember(saved);
            bound=saved;
        }
        Alias=alias;Refresh();
    }
    internal void Acknowledge(){Unread=false;Refresh();}
    internal void Refresh()
    {
        ModeBadge.Text=(Connected?TypeName+"   ·   ":"")+Mode+(Last?.PeriodMs>0?$"   ·   분석 주기 {Last.PeriodMs/1000d:0.##}초":"");
        var opts=current??Selection();
        LearnState.Text=session?.Learning??(opts.AutoLearn && opts.Film.Samples?"안정 구간은 완료 확인 후 학습":"자동 학습 꺼짐");
        AssistState.Text=opts.Terra?.Enabled==true?(session?.AdvisorStatus??"보조 AI 대기"):"로컬 판정";
        Flag.IsEnabled=shown!=null || session?.Recent().Length>0;
        FilmStatus.Text=preferences.Film.Enabled?"타임랩스  "+(session?.Lapse?.Status??"대기"):"";
        Tile.Sync();
        host.RefreshCounts();
    }

    async void ChooseConnection(object sender,RoutedEventArgs e)=>await SelectConnection();
    internal async Task<bool> SelectConnection()
    {
        if(connection!=null)return false;
        var picker=new ConnectionWindow(server,Alias,s=>host.Taken(s,this)){Owner=host};
        if(picker.ShowDialog()!=true)return false;
        if(Automatic)SetAuto(false);
        Alias=picker.Alias.Text.Trim();
        host.RefreshNames();
        server=picker.Selected;
        AutoPause.IsChecked=false;
        if(bound?.Server!=server)
        {
            Address.Text="";Pin.Clear();
            preferences=preferences with {Area=null};
        }
        ProtocolControls();
        if(server==null)await Search();
        else
        {
            Hint.Text="영상 시험 완료 · 저장 여부를 선택하고 ‘연결 확인’ 또는 ‘감시 시작’을 누르세요.";
            Note(server.Name+" 선택 · 자동 일시정지 꺼짐");
        }
        Refresh();
        return true;
    }
    internal void ProtocolControls()
    {
        bool flash=server==null;
        Choose.Content="연결 방식  ·  "+(server?.Name??"AD5M Pro");
        AddressTitle.Visibility=Address.Visibility=PinTitle.Visibility=Pin.Visibility=SearchButton.Visibility=
            flash?Visibility.Visible:Visibility.Collapsed;
        ServerPanel.Visibility=flash?Visibility.Collapsed:Visibility.Visible;
        ServerTitle.Text=server?.Name??"";
        ServerNote.Text=server?.ViewOnly==true?"영상 분석과 알림만 지원합니다. 감시 시작과 종료는 직접 해 주세요.":
            "상태 조회와 영상 분석 · 연결을 해제하면 왼쪽 위에서 설정을 변경할 수 있습니다.";
        AutoWatch.IsEnabled=AutoPause.IsEnabled=server?.ViewOnly!=true;
        AutoWatch.ToolTip=AutoWatch.IsEnabled?"출력 중에만 감시합니다. 끄면 미리보기로 돌아갑니다.":"카메라만 연결하면 출력 시작·완료를 확인할 수 없습니다.";
        if(!AutoWatch.IsEnabled)AutoWatch.IsChecked=false;
        if(!AutoPause.IsEnabled)AutoPause.IsChecked=false;
        Labels();
    }
    void Labels()
    {
        var s=Selection();
        LevelTitle.Text=s.Dual?"동시 감지 기준":"감지 기준";
        CountTitle.Text=s.Dual?"동시 연속 감지":"연속 감지";
        RuleHint.Text=s.Dual?$"한 모델 {s.SoloLevel}% × {s.SoloRequired}회   ·   동시 {s.FastLevel}% × 2회":"단일 모델 · 위의 기준과 횟수를 사용합니다.";
        if(session==null)Breakdown.Text=s.ModelName+"  ·  분석 대기";
        ThresholdLabel.Text=$"{Threshold.Value:0}%";
        RequiredLabel.Text=$"{Required.Value:0}회";
        Consecutive.Text=$"0 / {Required.Value:0}회";
        OptionHint.Text=s.Terra?.Enabled==true?(s.AutoPause?"보조 AI 정상 시 보류 · 판단 보류 시 이탈·뭉침 지속 확인":"로컬 알림 전용 · 정지 검토는 요청하지 않습니다."):s.AutoPause?(s.Motion?"AI 저점수에서도 이탈·뭉침 추적 시 정지 가능":"일반 2초 · 집중 1초 · 재개는 직접 해 주세요."):"감지 시 알림과 사진만 남기고 출력은 계속합니다.";
    }
    Settings Selection()=>preferences with {
        Standard=Model.SelectedIndex==2,Dual=Model.SelectedIndex==0,Wide=Wide.IsChecked==true,
        AutoPause=server?.ViewOnly!=true && AutoPause.IsChecked==true,Threshold=(int)Threshold.Value,Required=(int)Required.Value
    };
    async void CleanFilms()
    {
        var film=preferences.Film;
        try
        {
            await Task.Run(()=>{
                Store.Records.Training.Prune(film.Quota);
                if(film.Enabled || film.Destination=="" || Directory.Exists(film.Destination))new FilmLibrary(Store.Records,film).Prune();
            });
        }
        catch{if(!closing)Note("타임랩스 보관 한도 또는 저장 위치를 확인하세요.");}
    }
    void CleanArchive()
    {
        CleanFilms();
        try
        {
            int count=Store.Records.Prune(preferences);
            if(count>0)Note($"오래된 미분류 기록 {count}건 자동 정리");
            if(Store.Records.List().Sum(Store.Records.Bytes)>=(long)preferences.LimitMb*1024*1024)
                Note("저장 한도 도달 · 감시 설정에서 보호 자료와 한도를 확인하세요.");
        }
        catch {Note("자동 정리 실패 · 저장 폴더를 확인하세요.");}
    }
    async void AdvisorClick(object sender,RoutedEventArgs e)=>await Configure(4);
    async void ReviewClick(object sender,RoutedEventArgs e)=>await Review(false);
    async void FlagClick(object sender,RoutedEventArgs e)=>await Review(true);
    internal ReviewDesk OpenReview(bool flag)
    {
        var snapshots=session?.Recent()??[];
        if(flag && shown is {} f && Environment.TickCount64-f.At is >=0 and <4200 &&
            (snapshots.Length==0 || session?.ActiveJob!=default && (DateTimeOffset.Now-snapshots[^1].Sample.Time).TotalSeconds>2.5 &&
                !snapshots[^1].Bytes.AsSpan().SequenceEqual(f.Jpeg)))
            snapshots=[..snapshots,(Incident.Create("현재 장면",null,DateTimeOffset.Now) with {
                JobId=session?.ActiveJob??default,Profile=bound?.Profile??default,Origin="live",AnalysisProcessing=f.AnalysisProcessing},f.Jpeg)];
        return new ReviewDesk(Store.Records,preferences.Film,session?.Detector.Protection,flag?snapshots:null);
    }
    async Task Review(bool flag)
    {
        try
        {
            var window=OpenReview(flag);window.Owner=host;
            window.ShowDialog();
            if(window.SettingsRequested && !closing && !Busy)await Configure(3);
        }
        catch{Note("검토 화면을 열 수 없습니다. 저장 위치를 확인하세요.");}
    }
    async void SettingsClick(object sender,RoutedEventArgs e)=>await Configure(0);
    async Task Configure(int tab)
    {
        var dialog=new Preferences(Selection(),mobile,shown?.Image,tab,Store,server?.ViewOnly==true,session!=null?bound?.Profile??default:default){Owner=host,Title=Alias+"  ·  설정"};
        if(dialog.ShowDialog()!=true)return;
        preferences=dialog.Options;
        Labels();Refresh();
        mobile=dialog.Channels;
        CleanArchive();
        Note("설정 저장 · 휴대폰 알림 "+(mobile.Telegram||mobile.Ntfy?"사용":"꺼짐"));
        if(session!=null && current!=preferences)
        {
            bool wasArmed=session.Armed;
            Stop();
            if(run!=null)await run;
            if(!closing)await Begin(wasArmed);
        }
    }
    void SaveExample(object sender,RoutedEventArgs e)
    {
        if(shown==null || Environment.TickCount64-shown.At>4200){Note("실시간 영상 수신 후 다시 시도하세요.");return;}
        try
        {
            Store.Records.Add(Incident.Create("직접 저장한 사례",null,DateTimeOffset.Now) with {Profile=bound?.Profile??default,JobId=session?.ActiveJob??default,Origin="manual",AnalysisProcessing=shown.AnalysisProcessing},shown.Jpeg,preferences);
            Note("사진 저장 완료 · 검토·학습에서 확인하세요.");
        }
        catch(ArchiveFull){Alert("저장 한도에 도달했습니다. 보호 자료와 한도를 확인하세요.");}
        catch {Note("사례 사진을 저장할 수 없습니다.");}
    }
    void Note(string message)
    {
        History.Items.Insert(0,$"{DateTime.Now:HH:mm:ss}     {message}");
        if(History.Items.Count>100) History.Items.RemoveAt(100);
        History.ScrollIntoView(History.Items[0]);
    }
    void Alert(string message)
    {
        Note(message);
        Unread=true;LastAlert=message;
        host.Alert(this,message);
        Refresh();
    }
    void Badge(string msg,Brush brush)
    {
        LinkState.Text=msg; StatusDot.Fill=brush;
        Refresh();
    }
    void Controls(bool connected,bool busy=false)
    {
        Choose.IsEnabled=Address.IsEnabled=Pin.IsEnabled=Remember.IsEnabled=SearchButton.IsEnabled=!connected && !busy;
        ConnectButton.IsEnabled=Action.IsEnabled=!busy;
        OptionsButton.IsEnabled=PhoneButton.IsEnabled=!busy;
        AutoWatch.IsEnabled=!busy && server?.ViewOnly!=true;
        bool active=session?.Armed==true;
        Options.IsEnabled=!active && !busy;
        ConnectButton.Content=connected?"연결 해제":"연결 확인";
        Credentials.Visibility=connected && !busy?Visibility.Collapsed:Visibility.Visible;
        Choose.Visibility=connected?Visibility.Collapsed:Visibility.Visible;
        Action.Content=busy?"처리 중":active?(Waiting?"대기 해제":Automatic?"감시 중지 · Auto 끄기":"감시 중지"):Retrying?"다시 연결":"감시 시작";
        Action.ToolTip=Automatic && active?"Auto를 끄고 미리보기로 돌아갑니다. 프린터는 계속 출력합니다.":"이 기기의 수동 감시를 시작하거나 중지합니다.";
        Action.Background=active && !Waiting?new SolidColorBrush(Color.FromRgb(159,53,44)):(Brush)FindResource("Blue");
        Refresh();
    }
    internal void Display(Frame? frame)
    {
        bool live=frame!=null;
        shown=frame;
        Tile.ShowFrame(frame);
        SampleButton.IsEnabled=live;
        Flag.IsEnabled=live || session?.Recent().Length>0;
        Preview.ImageSource=frame?.Preview;
        IdleScreen.Visibility=live?Visibility.Collapsed:Visibility.Visible;
        CamTag.Text=!live?"카메라 대기":frame?.Adjusted!=null?"실시간 영상 · 밝기 보정":"실시간 영상";
        CamDot.Fill=live?Brushes.Turquoise:Brushes.LightSlateGray;
        if(!live && Waiting)
        {
            CamTag.Text="Auto 대기";
            IdleTitle.Text="다음 출력을 기다리고 있습니다";
            IdleText.Text="출력이 시작되면 카메라와 AI 감시가 자동으로 켜집니다.";
            return;
        }
        IdleTitle.Text=connection==null?"프린터 또는 카메라를 연결해 주세요":"영상 수신 대기 중";
        IdleText.Text=connection==null?"연결하면 이곳에 카메라 영상이 표시됩니다.":"카메라와 네트워크 상태를 확인합니다.";
    }
    internal void ShowUpdate(Update u)
    {
        bool wasWaiting=Waiting;
        bool wasFinishing=Last?.Job is {Running:true,Progress:1};
        Last=u;
        var j=u.Job;
        if(session!=null && (wasWaiting!=Waiting || (!Armed && !Options.IsEnabled && !Busy)))
        {
            Controls(true);
            if(!Armed)host.WatchChanged(this,false);
            if(shown==null)Display(null);
        }
        JobName.Text=j?.CameraOnly==true?"카메라 전용 · 작업 정보 미지원":j==null?"연결된 출력 작업 없음":j.File.Length>0 && !j.Ended?j.File:"진행 중인 출력 없음";
        JobName.ToolTip=JobName.Text;
        JobBar.Value=j==null || j.Ended?0:Math.Clamp(j.Progress*100,0,100);
        Percent.Text=j!=null && !j.Ended && j.File.Length>0?$"{JobBar.Value:0.#}%":"—";
        StaleNotice.Visibility=u.Stale?Visibility.Visible:Visibility.Collapsed;
        StaleNotice.Text=u.Stale?"마지막 수신값 · "+u.Message+" · 자동 정지 보류":"";
        ProtectionInfo.Visibility=u.Protection==null?Visibility.Collapsed:Visibility.Visible;
        ProtectionInfo.Text=u.Protection??"";
        PrinterState.Text=u.Stale?"상태 재확인 중":j?.Label ?? (connection==null?"연결 전":"상태 확인 중");
        Nozzle.Text=j!=null && double.IsFinite(j.Nozzle)?$"노즐  {j.Nozzle:0} °C":"노즐  —";
        Bed.Text=j!=null && double.IsFinite(j.Bed)?$"베드  {j.Bed:0} °C":"베드  —";
        WatchState.Text=u.Message;
        if(Waiting)Hint.Text="Auto · 프린터 상태만 확인합니다. 출력을 시작하면 감시를 재개합니다.";
        else if((wasWaiting || wasFinishing) && Armed)Hint.Text=WatchHint();
        else if(!Armed && session!=null && j?.Ended==true)Hint.Text="미리보기 · 다음 작업도 자동으로 감시하려면 Auto를 켜세요.";
        if(session?.Armed==true && j is {Running:true,Progress:1})
            Hint.Text="진행률 100% · 프린터가 출력 완료를 알릴 때까지 알림 전용으로 감시합니다.";
        else if(session?.Armed==true && server?.Type==LinkType.Moonraker && current?.AutoPause==true && j?.Running==true)
            Hint.Text=j.CanPause?WatchHint():
                "일시정지 기능을 확인할 수 없어 알림 전용으로 감시합니다. Klipper의 pause_resume 설정을 확인하세요.";
        if(session!=null)
        {
            LearnState.Text=session.Learning;
            AssistState.Text=session.AdvisorStatus;
        }
        Breakdown.Text=u.Analysis?.Detail??((current??Selection()).ModelName+"  ·  분석 대기");
        PatternState.Text=u.Analysis?.Signals??"";
        if(u.Analysis is {Pattern:Texture.Repeating,Early:false,Moved:false} && (current??Selection()).Dual)
            PatternState.Text+=" · 단독 감지 +3회";
        PatternState.Visibility=PatternState.Text==""?Visibility.Collapsed:Visibility.Visible;
        Score.Text=u.Score.HasValue?$"{u.Score*100:0.#}%":"—";
        ScoreBar.Value=(u.Score??0)*100;
        Score.Foreground=ScoreBar.Foreground=u.Analysis?.KnownConflict==true && u.Count==0?Brushes.SlateGray:
            u.Warning?Brushes.DarkOrange:(Brush)FindResource("Blue");
        Consecutive.Text=$"{u.Count} / {(u.Needed>0?u.Needed:(int)Required.Value)}회";
        if(session!=null)
        {
            if(Waiting)Badge("Auto 대기",blue);
            else if(u.Warning) Badge(u.Stale || j==null?"재연결 중":"상태 확인",warn);
            else if(session.Armed) Badge(j?.Analyzable==true?"감시 중":"감시 대기",good);
            else Badge("미리보기",blue);
        }
        if(u.Alert) Alert(u.Message);
        else if(session==null)Refresh();
    }

    async void FindPrinter(object sender,RoutedEventArgs args)=>await Search();
    async Task Search()
    {
        Controls(false,true);
        Badge("검색 중",blue);
        try
        {
            string typed=Address.Text;
            var devices=await Device.Find(null,lifetime.Token);
            Address.ItemsSource=devices.Select(d=>d.Address).ToArray();
            Address.Text=devices.FirstOrDefault(d=>d.Serial==bound?.Device?.Serial)?.Address ??
                (devices.Length==1 && bound==null?devices[0].Address:typed);
            if(devices.Length==0) Hint.Text="자동 검색 응답이 없습니다. 본체의 IP 주소와 프린터 ID를 입력하세요. LAN Only는 꺼 둬도 됩니다.";
            else if(devices.Length>1) Hint.Text="프린터 IP 주소 목록에서 사용할 AD5M Pro를 선택하세요.";
            else Hint.Text="AD5M Pro를 찾았습니다. 본체 설정 → 네트워크 → 네트워크 모드에서 프린터 ID를 확인하세요.";
        }
        catch { Hint.Text="자동 검색을 사용할 수 없습니다. 프린터의 IP 주소를 직접 입력하세요."; }
        finally { if(!closing) { Controls(false);Badge("연결 전",Brushes.SlateGray); } }
    }

    void Stop()
    {
        if(session!=null)session.Armed=false;
        Controls(true,true);
        connection?.Cancel();
    }
    bool MatchesSaved()=>bound!=null && (server!=null?server==bound.Server:
        bound.Device?.Address==Address.Text.Trim() && bound.Code==Pin.Password.Trim());
    internal void RetrySaved()
    {
        retry.Stop();
        if(closing || Connected || !Automatic)return;
        if(!MatchesSaved())
        {
            SetAuto(false);
            Hint.Text="연결 정보가 변경되었습니다. 연결 확인 후 Auto를 켜세요.";
            Controls(false);
            return;
        }
        _=Begin(true);
    }
    void SetAuto(bool on)
    {
        retry.Stop();
        AutoWatch.IsChecked=on;
        preferences=preferences with {AutoStart=on};
        if(current!=null)current=current with {AutoStart=on};
        if(bound!=null && (!on || MatchesSaved()))
        {
            try{Store.SaveSettings(Selection());}
            catch{Note("Auto 설정 저장 실패 · 이 실행에만 적용합니다.");}
        }
    }
    async void ChangeAuto(object sender,RoutedEventArgs args)
    {
        if(closing || Busy || server?.ViewOnly==true)return;
        if(Automatic && server==null && (!Device.Local(Address.Text.Trim()) || Pin.Password.Trim().Length!=8))
        {
            AutoWatch.IsChecked=false;
            Hint.Text="프린터 주소와 ID를 입력한 다음 Auto를 켜세요.";
            return;
        }
        SetAuto(Automatic);
        if(Automatic)
        {
            if(Armed && session!=null)
            {
                session.Automatic=true;
                Note("Auto 켜짐 · 현재 감시를 유지하고 다음 출력에도 적용합니다.");
                Controls(true);Refresh();
            }
            else await Toggle();
        }
        else if(Armed)await Toggle();
        else if(!Connected)
        {
            Controls(false);Badge("연결 전",Brushes.SlateGray);
            Hint.Text="Auto 꺼짐 · 자동 연결 대기를 해제했습니다.";
        }
    }
    async void ConnectClick(object sender,RoutedEventArgs e)
    {
        if(Automatic)SetAuto(false);
        if(connection!=null) {Stop();return;}
        await Begin(false);
    }
    async void ToggleWatch(object sender,RoutedEventArgs e)=>await Toggle();
    internal async Task Toggle()
    {
        if(Busy || closing)return;
        if(session?.Armed==true)
        {
            if(Automatic)SetAuto(false);
            Stop();
            host.WatchChanged(this,false);
            if(run!=null)await run;
            if(!closing)await Begin(false);
            return;
        }
        ReturningToGrid=true;
        if(session!=null && Selection()==current) { Arm();return; }
        if(connection!=null) {Stop(); if(run!=null) await run;}
        if(!closing) await Begin(true);
    }
    string WatchHint()=>current?.Terra?.Enabled==true?
        (current.AutoPause?"보조 AI가 정상이면 정지하지 않습니다. 판단을 보류하면 새 영상에서 이탈·뭉침이 계속 확인될 때만 멈춥니다. 통신 오류 시 알림만 보냅니다.":"로컬 알림 전용입니다. 보조 AI에 정지 검토를 요청하지 않습니다."):current?.AutoPause==true?"감시 중에는 출력 불량이 연속 감지되면 한 번 일시정지합니다. 재개는 프린터 또는 앱에서 해 주세요.":"알림 전용으로 감시 중입니다. 출력은 자동으로 멈추지 않습니다.";
    void Arm()
    {
        if(session==null || current==null)return;
        session.Automatic=Automatic;
        bool requested=learnCurrent && Store==Storage.Default && !Automatic && !current.AutoPause &&
            current.Film.Enabled && current.Film.Samples && Last?.Job?.Running==true;
        learnCurrent=false;
        session.Armed=true;
        Hint.Text=requested && current.AutoLearn?"알림 전용 · 안정된 장면은 완료 확인 후 학습합니다.":WatchHint();
        Note(current.AutoPause?"감시 시작 · 자동 일시정지 사용":"감시 시작 · 알림 전용");
        WatchState.Text="다음 판정 대기 중";
        Badge("감시 대기",good);
        Controls(true);
        if(ReturningToGrid)
        {
            ReturningToGrid=false;
            host.WatchChanged(this,true);
        }
    }
    Task Begin(bool arm)=>run=Connect(arm);
    async Task Connect(bool arm)
    {
        retry.Stop();
        string address=Address.Text.Trim(),code=Pin.Password.Trim();
        if(server==null && !Device.Local(address)) { Hint.Text="프린터 본체에 표시된 내부 IPv4 주소를 입력하세요.";Address.Focus();return; }
        if(server==null && (code.Length!=8 || !code.All(char.IsAsciiLetterOrDigit))) { Hint.Text="본체 설정 → 네트워크 → 네트워크 모드에 표시된 프린터 ID 8자리를 입력하세요.";Pin.Focus();return; }
        using var source=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        connection=source;
        bool resolving=true,again=false;
        if(bound==null && server?.ViewOnly!=true)preferences=preferences with {AutoStart=Automatic};
        current=preferences=Selection();
        var settings=current;
        var ct=source.Token;
        void Ui(System.Action action)
        {
            if(!ct.IsCancellationRequested)
                Dispatcher.InvokeAsync(()=>{if(!closing && connection==source && !ct.IsCancellationRequested)action();});
        }
        try
        {
            Controls(false,true);
            Badge("연결 중",blue);
            Hint.Text="프린터와 로컬 AI를 확인하고 있습니다.";
            var device=server==null?await Device.Resolve(address,ct):null;
            resolving=false;
            if(device!=null && bound?.Device!=null && code==bound.Code && bound.Device.Serial!=device.Serial)
                throw new InvalidDataException("저장한 프린터와 다른 장치입니다. IP를 확인하고 해당 장치의 ID를 입력하세요.");
            using IConnectedPrinter printer=server==null?new Printer(device!,code):new NetworkPrinter(server);
            if(server!=null)await printer.ConfirmIdentity(ct);
            var first=await printer.Detail(ct);
            if(!host.Claims.Acquire(this,device,server,printer as NetworkPrinter))
                throw new InvalidDataException("이 프린터 또는 카메라는 이미 연결되어 있습니다. 전체 보기에서 해당 기기를 선택하세요.");
            using var model=await Task.Run(()=>new Vision(settings.Standard),ct);
            ct.ThrowIfCancellationRequested();
            bool same=bound!=null && (device!=null?bound.Device?.Serial==device.Serial:
                bound.Server?.Type==server!.Type && bound.Server.Server==server.Server && bound.Server.Camera==server.Camera);
            if(!same && bound!=null && settings.AutoPause)
            {
                AutoPause.IsChecked=false;
                current=preferences=settings=settings with {AutoPause=false};
                Labels();
                Note("기기가 변경되어 알림 전용으로 전환했습니다.");
            }
            var candidate=new Pairing(device,device==null?"":code,server,same && bound!.Profile!=default?bound.Profile:Guid.NewGuid(),Alias);
            try
            {
                if(Remember.IsChecked==true)
                {
                    var saved=Store.Load();
                    if(saved!=null && !same && saved!=candidate && MessageBox.Show(host,
                        "선택한 기기의 저장 정보를 바꿀까요? 별도 기기를 등록하려면 ‘기기 추가’를 사용하세요.",
                        "연결 정보 저장",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                    {Hint.Text="저장된 연결을 유지했습니다.";return;}
                    if(saved!=candidate)Store.Remember(candidate);
                }
                Store.SaveSettings(settings);
            }
            catch { Note("연결 정보 또는 설정을 저장하지 못했습니다. 폴더 쓰기 권한을 확인하세요."); }
            bound=candidate;
            Frame? pending=null;
            int scheduled=0;
            void ShowLatest(Frame? frame)
            {
                Volatile.Write(ref pending,frame);
                if(Interlocked.Exchange(ref scheduled,1)!=0)return;
                Ui(()=>{Interlocked.Exchange(ref scheduled,0);Display(Volatile.Read(ref pending));});
            }
            session=new WatchSession(printer,settings,u=>Ui(()=>ShowUpdate(u)),ShowLatest,m=>Ui(()=>{
                if(m.StartsWith("보관 한도 도달") || m.StartsWith("감지 기록 저장 실패")) Alert(m);
                else Note(m);
            }),()=>mobile,Store.Records,bound.Profile,()=>Alias,settings.Terra is {Enabled:true} opt?
                new TerraClient(opt,TerraBudget.Shared,()=>TerraVault.Read(Store,opt)):null);
            var watcher=session;
            Controls(true);
            Badge("미리보기",blue);
            Hint.Text=server?.ViewOnly==true?"카메라 전용 · 감시를 시작하면 영상이 계속 분석됩니다.":"연결 확인 완료 · 감시 시작을 누르면 출력 중에만 AI가 불량을 판정합니다.";
            Note($"프린터 연결 완료 · {settings.ModelName} 모델");
            if(arm) Arm();
            await Task.Run(()=>watcher.Run(first,model,ct),ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { Hint.Text="연결을 해제했습니다. 프린터의 출력 상태는 유지됩니다.";Note("연결 해제 · 감시 꺼짐"); }
        catch(Exception ex)
        {
            string msg=ex is InvalidDataException || ex is UnauthorizedAccessException && ex.Message.StartsWith("프린터 ID")?ex.Message:
                ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or FileNotFoundException or DllNotFoundException?
                "AI 실행 파일과 Models 폴더를 확인하세요.":"연결이 중단되었습니다. 전원과 같은 네트워크의 기기 주소를 확인하세요.";
            again=arm && Automatic && !ct.IsCancellationRequested && MatchesSaved() &&
                (resolving || ex is System.Net.Http.HttpRequestException or IOException or OperationCanceledException or System.Net.Sockets.SocketException);
            if(Automatic && !again && !ct.IsCancellationRequested)SetAuto(false);
            Hint.Text=again?"Auto · 프린터 연결 대기 중입니다. 15초 후 다시 확인합니다.":msg;
            if(session?.Armed==true) Alert("감시 중단 · "+msg); else Note(msg);
        }
        finally
        {
            host.Claims.Release(this);
            connection=null;session=null;current=null;
            if(!closing)
            {
                Display(null);ShowUpdate(new(null,"감시 꺼짐"));
                if(again)retry.Start();
                Controls(false);Badge(again?"Auto 연결 대기":"연결 전",again?blue:Brushes.SlateGray);
            }
        }
    }
}
