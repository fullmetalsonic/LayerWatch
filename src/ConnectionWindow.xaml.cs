using System;
using System.IO;
using System.Threading;
using System.Windows;

namespace LayerWatch;

public partial class ConnectionWindow : Window
{
    readonly CancellationTokenSource stop=new();
    ServerProfile? tested;
    internal ServerProfile? Selected {get;private set;}
    readonly Func<string,bool>? checkName;
    LinkType Type=>(LinkType)Mode.SelectedIndex;
    internal ConnectionWindow(ServerProfile? saved=null,string alias="프린터 1",Func<string,bool>? isTaken=null)
    {
        InitializeComponent();
        Alias.Text=alias;
        checkName=isTaken;
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-10);
        Mode.SelectionChanged+=(_,_)=>ChangeMode();
        Mode.SelectedIndex=(int)(saved?.Type??LinkType.FlashForge);
        if(saved!=null)
        {
            Endpoint.Text=saved.Server;Key.Password=saved.ApiKey;
            CameraUrl.Text=saved.Camera;User.Text=saved.User;Secret.Password=saved.Password;
        }
        Endpoint.TextChanged+=(_,_)=>{Key.Clear();if(CameraUrl.Text=="")Secret.Clear();Invalidate();};
        CameraUrl.TextChanged+=(_,_)=>{Secret.Clear();Invalidate();};
        User.TextChanged+=(_,_)=>{Secret.Clear();Invalidate();};
        Key.PasswordChanged+=(_,_)=>Invalidate();
        Secret.PasswordChanged+=(_,_)=>Invalidate();
        Closed+=(_,_)=>stop.Cancel();
    }
    void Invalidate()
    {
        Preview.Source=null;tested=null;
        Apply.Content=Type==LinkType.FlashForge?"자동 찾기":"연결 시험";
        Status.Text=Type==LinkType.Camera?"카메라 영상 확인":"서버와 카메라를 따로 확인합니다.";
        NextStep.Text="연결 시험 후 영상이 올바른 프린터인지 확인하세요.";
    }
    void ChangeMode()
    {
        bool flash=Type==LinkType.FlashForge,only=Type==LinkType.Camera,octo=Type==LinkType.OctoPrint;
        Endpoint.Clear();Key.Clear();CameraUrl.Clear();Secret.Clear();User.Clear();
        ServerFields.Visibility=only || flash?Visibility.Collapsed:Visibility.Visible;
        CameraFields.Visibility=ResultPanel.Visibility=flash?Visibility.Collapsed:Visibility.Visible;
        Help.Text=Type switch {
            LinkType.FlashForge=>"1. PC와 프린터를 같은 내부 네트워크에 연결하세요.\n2. 본체 설정 → 네트워크 → 네트워크 모드에서 프린터 ID 8자리를 확인하세요. LAN Only는 꺼 둬도 됩니다.\n3. 아래 ‘자동 찾기’를 누르고 메인 화면에서 IP를 선택한 뒤 ID를 입력하세요. 검색되지 않으면 내부 IPv4 주소를 직접 입력하세요.\n4. ‘연결 확인’에서 영상을 확인하고 ‘감시 시작’을 누르세요.",
            LinkType.OctoPrint=>"OctoPrint에서 먼저 프린터를 연결하세요. 사용자 설정의 Application Keys에서 앱 키를 확인하세요. 상태 조회와 자동 일시정지에는 각각 해당 권한이 필요합니다.",
            LinkType.Moonraker=>"Klipper에 연결된 Moonraker의 기본 주소를 입력하세요. 신뢰된 PC라면 키를 비워 두고, 인증이 필요한 서버는 관리자가 제공한 API 키를 입력하세요.",
            _=>"프린터 제어 없이 카메라 영상만 분석합니다. 출력 시작과 완료를 알 수 없으니 감시를 직접 켜고 끄세요. 자동 일시정지는 사용할 수 없습니다."
        };
        Example.Text=octo?"예  http://octopi.local/   ·   /api/job은 붙이지 마세요.":"예  http://printer.local:7125/   ·   Mainsail 화면 대신 API 기본 주소";
        KeyTitle.Text=octo?"OctoPrint 앱 키":"Moonraker API 키  ·  인증이 필요할 때만";
        CameraHelp.Text=only?"웹 관리 화면이 아닌 영상 직접 주소가 필요합니다. RTSP 단독 주소는 지원하지 않습니다.":
            octo?"비우면 서버의 webcam/?action=stream 경로를 시험합니다.":"예  http://printer.local/webcam/?action=stream  ·  7125와 카메라 포트는 다를 수 있습니다.";
        Invalidate();
        Height=Math.Min(flash?458:only?614:790,SystemParameters.WorkArea.Height-10);
        if(IsLoaded && Owner!=null)Top=Math.Max(SystemParameters.WorkArea.Top,Owner.Top+(Owner.ActualHeight-Height)/2);
    }
    async void Accept(object sender,RoutedEventArgs e)
    {
        if(Alias.Text.Trim()=="" || checkName?.Invoke(Alias.Text.Trim())==true)
        {
            MessageBox.Show(this,"목록에서 구분할 수 있는 다른 기기 이름을 입력하세요.","기기 이름");
            Alias.Focus();Alias.SelectAll();return;
        }
        if(Type==LinkType.FlashForge){DialogResult=true;return;}
        var profile=new ServerProfile(Type,Endpoint.Text.Trim(),Key.Password.Trim(),CameraUrl.Text.Trim(),User.Text.Trim(),Secret.Password);
        if(tested==profile){Selected=profile;DialogResult=true;return;}
        Fields.IsEnabled=Apply.IsEnabled=false;
        bool video=profile.ViewOnly;
        try
        {
            using var device=new NetworkPrinter(profile);
            Status.Text=video?"카메라 확인 중":"서버와 상태 조회 확인 중";
            NextStep.Text="";
            await device.ConfirmIdentity(stop.Token);
            var job=await device.Detail(stop.Token);
            video=true;
            Status.Text=profile.ViewOnly?"카메라 확인 중":"상태 조회 성공 · 카메라 확인 중";
            var frame=await device.Preview(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            Preview.Source=frame;
            Status.Text=$"{job.Label}  ·  영상 {frame.PixelWidth} × {frame.PixelHeight}";
            NextStep.Text=profile.ViewOnly?"알림 전용입니다. 적용 후 ‘감시 시작’을 누르세요.":
                "영상과 제어 대상이 같은 프린터인지 확인하세요. 실제 정지 권한은 시험하지 않습니다.";
            tested=profile;
            Apply.Content="적용";
        }
        catch(Exception ex) when(!stop.IsCancellationRequested)
        {
            Status.Text=ex is InvalidDataException?ex.Message:video?"카메라 연결 실패 · 직접 영상 주소와 해상도를 확인하세요.":
                "서버 확인 실패 · API 주소와 프린터 연결을 확인하세요.";
            NextStep.Text=video?"JPEG 한 장 2 MB 이하, 가로·세로 각각 128~1920 px":"같은 내부망과 포트, 인증 방식, 서버 종류를 확인하세요.";
        }
        catch(Exception) when(stop.IsCancellationRequested){}
        finally {Fields.IsEnabled=Apply.IsEnabled=true;}
    }
}
