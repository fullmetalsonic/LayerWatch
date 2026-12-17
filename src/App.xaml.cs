using System;
using System.Threading;
using System.Windows;

namespace LayerWatch;
public partial class App:Application
{
    Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        instance=new Mutex(true,@"Local\LayerWatch_AD5MPro",out var first);
        if(!first)
        {
            MessageBox.Show("이미 실행 중입니다. 작업 표시줄의 알림 영역에서 LayerWatch를 열어 주세요.","LayerWatch");
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
