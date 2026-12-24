using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace LayerWatch;

public partial class Preferences
{
    Guid advisorProfile;
    bool editing,retained;
    void InitAdvisor(TerraOptions? saved,Guid profile)
    {
        advisorProfile=profile;
        var o=saved??new();
        Recheck.IsChecked=o.Recheck;
        Assist.IsChecked=o.Enabled;Provider.SelectedIndex=(int)o.Provider;
        ModelId.Text=o.Model;Endpoint.Text=o.Endpoint;
        string Money(decimal value)=>value.ToString("0.00####",CultureInfo.InvariantCulture);
        Reserved.Text=Money(o.Reservation);CallCap.Text=Money(o.PerCall);DayCap.Text=Money(o.Daily);
        MonthCap.Text=Money(o.Monthly);TotalCap.Text=Money(o.Total);AuditCap.Text=Money(o.Audit);
        if(o.Until!=default)Expiry.SelectedDate=o.Until.ToDateTime(TimeOnly.MinValue);
        try
        {
            var u=TerraBudget.Shared.Read(DateOnly.FromDateTime(DateTime.Today));
            Spending.Text=$"예약액   오늘 {u.Day:0.00}   ·   이번 달 {u.Month:0.00}   ·   누적 {u.Total:0.00}   ·   초반 {u.Audit:0.00}   ({u.Calls}회)" +
                $"\n제공자 보고 누적 {u.Reported}/{u.Calls}회   ·   입력 {u.InputTokens:N0} / 출력 {u.OutputTokens:N0} 토큰";
        }
        catch {Spending.Text="예산 기록 확인 필요 · API 호출 보류";}
        editing=true;
        ModelId.TextChanged+=(_,_)=>UpdateConsent();
        Endpoint.TextChanged+=(_,_)=>UpdateConsent();
        UpdateConsent();
        retained=o.Enabled && o.Profile!=default && o.Binding==Target().Binding;
        Consent.IsChecked=retained;
        Secret.PasswordChanged+=(_,_)=>{retained=false;Consent.IsChecked=false;};
        if(retained && !TerraVault.Present(storage,o))KeyState.Text="저장한 키 없음 · 다시 입력하기 전까지 보조 AI 호출 보류";
        if(retained && !Live)
        {
            Destination.Text=$"저장한 전송 범위 유지 · {o.Width}×{o.Height} 화면\n"+o.Endpoint+" · "+o.Model;
            AssistHint.Text="카메라 대기 중 · 기존 연결은 유지됩니다. 예산 변경과 끄기가 가능합니다. 전송 대상·키 변경은 실시간 영상이 필요합니다.";
        }
    }
    bool Live=>Camera.Source!=null && advisorProfile!=default;
    TerraOptions Target()=>new(Assist.IsChecked==true,advisorProfile!=default?advisorProfile:Options.Terra?.Profile??default,box,
        (Camera.Source as BitmapSource)?.PixelWidth??Options.Terra?.Width??0,(Camera.Source as BitmapSource)?.PixelHeight??Options.Terra?.Height??0,
        Provider:(WireFormat)Provider.SelectedIndex,Endpoint:Endpoint.Text.Trim(),Model:ModelId.Text.Trim());
    void ChooseProvider(object sender,SelectionChangedEventArgs e)
    {
        if(!editing)return;
        bool open=Provider.SelectedIndex==0;
        Endpoint.Text=open?TerraOptions.Official:"";
        ModelId.Text=open?TerraOptions.DefaultModel:"";
        UpdateConsent();
    }
    void UpdateConsent(object? sender=null,RoutedEventArgs? args=null)
    {
        if(!editing)return;
        retained=false;Consent.IsChecked=false;Secret.Clear();
        Secret.IsEnabled=Consent.IsEnabled=Provider.IsEnabled=ModelId.IsEnabled=Endpoint.IsEnabled=Live;
        var target=Target();
        bool open=target.Provider==WireFormat.Responses;
        Endpoint.IsReadOnly=open;
        AssistHint.Text=target.Enabled?"로컬 자동 정지 직전에만 확인합니다. 정상으로 보이면 정지하지 않습니다. 판단 보류 시 새 사진 2장에서 이탈·뭉침이 지속될 때만 정지합니다. 통신 오류 시 알림만 보냅니다.":
            "로컬 전용 · 보조 AI로 사진을 보내지 않습니다. 자동 일시정지는 기존 로컬 판정에 따릅니다.";
        KeyState.Text=TerraVault.Present(storage,target)?"이 기기·주소·모델·영역에 저장된 키 있음 · 변경할 때만 입력":"API 키 · 현재 Windows 사용자로 암호화";
        WireHint.Text=open?"OpenAI Responses · 이미지와 구조화된 출력을 지원하는 모델을 사용하세요.":
            "HTTPS 또는 이 PC의 루프백 주소만 허용합니다. /v1/chat/completions, Bearer, 이미지, JSON Schema 지원이 필요합니다.";
        UploadPreview.Source=Camera.Source is BitmapSource img && box.Valid && box.W*box.H<=.85?
            new CroppedBitmap(img,box.Pixels(img.PixelWidth,img.PixelHeight)):null;
        Destination.Text=UploadPreview.Source==null?"연결 후 내부 영역을 선택하세요.":target.Endpoint+" · "+target.Model;
    }
    internal TerraOptions? ReadAdvisor()
    {
        if(Assist.IsChecked!=true)return Options.Terra is {} old?old with {Enabled=false}:null;
        decimal Money(TextBox field)=>decimal.TryParse(field.Text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var d)?d:-1;
        var o=Target() with {Recheck=Recheck.IsChecked==true,Until=DateOnly.FromDateTime(Expiry.SelectedDate??DateTime.MinValue),Reservation=Money(Reserved),
            PerCall=Money(CallCap),Daily=Money(DayCap),Monthly=Money(MonthCap),Total=Money(TotalCap),Audit=Money(AuditCap)};
        bool keep=retained && Options.Terra is {Enabled:true} prior && o.Binding==prior.Binding && Secret.Password.Length==0;
        if(keep && Consent.IsChecked==true && o==Options.Terra)return o;
        if(o.Profile==default || (!keep && (!Live || UploadPreview.Source==null)) || Consent.IsChecked!=true)
            throw new ArgumentException("연결된 기기와 전송 영역을 확인하고 동의해 주세요.");
        if(!o.Valid || o.Reservation>o.PerCall || o.Until<=DateOnly.FromDateTime(DateTime.Today))
            throw new ArgumentException("주소·모델·기한과 예산 순서를 확인하세요. 차감액은 최소 0.01 USD입니다.");
        if(!keep && string.IsNullOrWhiteSpace(Secret.Password) && !TerraVault.Present(storage,o))
            throw new ArgumentException("선택한 연결 전용 API 키를 입력하세요.");
        return o;
    }
}
