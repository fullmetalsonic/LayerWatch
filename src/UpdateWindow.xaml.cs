using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace LayerWatch;

public partial class UpdateWindow:Window
{
    readonly Func<Task<ReleaseResult>> query;
    internal UpdateWindow(Func<Task<ReleaseResult>> query,Task<ReleaseResult>? previous)
    {
        InitializeComponent();
        this.query=query;
        Installed.Text="현재 버전    "+ReleaseCheck.Current;
        Auto.IsChecked=ReleaseCheck.Automatic;
        Latest.Text="최신 버전    —";
        Status.Text="아직 확인하지 않았습니다.";
        if(previous!=null)Display(previous);
    }
    async void Display(Task<ReleaseResult> check)
    {
        CheckNow.IsEnabled=false;
        Status.Text="최신 정식 릴리스를 확인하고 있습니다…";
        var result=await check;
        Latest.Text="최신 버전    "+result.Latest;
        Status.Text=result.Message;
        CheckNow.IsEnabled=true;
    }
    void Refresh(object sender,RoutedEventArgs e)=>Display(query());
    void Toggle(object sender,RoutedEventArgs e)
    {
        try{ReleaseCheck.Automatic=Auto.IsChecked==true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            Auto.IsChecked=ReleaseCheck.Automatic;
            MessageBox.Show(this,"Data 폴더에 설정을 저장하지 못했습니다.");
        }
    }
    void Visit(object sender,RoutedEventArgs e)
    {
        try{Process.Start(new ProcessStartInfo(ReleaseCheck.Page){UseShellExecute=true});}
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {MessageBox.Show(this,"기본 브라우저를 열지 못했습니다.\n"+ReleaseCheck.Page);}
    }
}
