using System;
using System.Windows;

namespace LayerWatch;

public partial class ManageWindow : Window
{
    readonly PrinterView device;
    readonly MainWindow host;
    internal bool Removed {get; private set;}
    internal ManageWindow(MainWindow window,PrinterView printer)
    {
        InitializeComponent();
        Owner=host=window;
        device=printer;
        Alias.Text=printer.Alias;
        Delete.IsEnabled=!printer.Connected && !printer.Busy;
        Info.Text=Delete.IsEnabled?"목록에서 삭제해도 감지 사진과 분류 기록은 폴더에 남습니다.":
            "기기 이름은 카드와 알림에 표시됩니다. 목록에서 삭제하려면 이 기기의 연결을 먼저 해제하세요.";
        Loaded+=(_,_)=>{Alias.Focus();Alias.SelectAll();};
    }
    void Save(object sender,RoutedEventArgs e)
    {
        string name=Alias.Text.Trim();
        if(name=="" || host.Taken(name,device)){Info.Text="다른 기기와 구분할 수 있는 이름을 입력하세요.";return;}
        try {device.Rename(name);DialogResult=true;}
        catch {Info.Text="이름을 저장하지 못했습니다. 폴더 권한을 확인하세요.";}
    }
    void Remove(object sender,RoutedEventArgs e)
    {
        if(device.Connected || device.Busy || MessageBox.Show(this,
            $"‘{device.Alias}’의 저장된 연결과 휴대폰 알림 설정을 지우고 목록에서 삭제할까요? 감지 사진과 분류 기록은 보존됩니다.",
            "기기 삭제",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try
        {
            device.Store.Forget();
            System.IO.File.Delete(device.Store.MobilePath);
            Removed=true;DialogResult=true;
        }
        catch(Exception){Info.Text="연결 정보를 삭제하지 못했습니다. 폴더 권한을 확인하세요.";}
    }
}
