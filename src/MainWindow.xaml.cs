using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;

namespace LayerWatch;

public partial class MainWindow:Window
{
    readonly Forms.NotifyIcon tray;
    readonly Forms.ContextMenuStrip menu=new();
    readonly List<PrinterView> devices=[];
    internal Connections Claims {get;}=new();
    internal PrinterView? Selected {get;private set;}
    internal bool IsWall=>Overview.Visibility==Visibility.Visible;
    bool selecting,closing,finished;
    int page;
    PrinterView? latestAlert;
    public MainWindow():this(true){}
    internal MainWindow(bool startup)
    {
        InitializeComponent();
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        menu.Items.Add("LayerWatch 열기",null,(_,_)=>Restore());
        menu.Items.Add("종료",null,(_,_)=>Close());
        tray=new Forms.NotifyIcon {
            Icon=System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text="LayerWatch · 감시 꺼짐",ContextMenuStrip=menu
        };
        tray.DoubleClick+=(_,_)=>Restore();
        tray.BalloonTipClicked+=(_,_)=>{Restore();OpenNotice();};
        if(startup)Loaded+=FirstOpen;
        SizeChanged+=(_,_)=>{if(IsWall)PlaceTiles();};
        Closing+=CloseWindow;
    }

    Task<ReleaseResult>? release;
    async Task<ReleaseResult> CheckUpdates()
    {
        var result=await ReleaseCheck.Query();
        Updates.Content=result.Newer?"새 버전":"업데이트";
        Updates.ToolTip=result.Message;
        return result;
    }
    void OpenUpdates(object sender,RoutedEventArgs args)
        =>new UpdateWindow(()=>release=CheckUpdates(),release){Owner=this}.ShowDialog();

    async void FirstOpen(object sender,RoutedEventArgs args)
    {
        Loaded-=FirstOpen;
        tray.Visible=true;
        if(ReleaseCheck.Automatic)release=CheckUpdates();
        var root=Storage.Default;
        try
        {
            foreach(var storage in root.Devices())AddView(storage);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){MessageBox.Show(this,"일부 저장 기기를 열지 못했습니다. Data 폴더를 확인하세요.");}
        if(devices.Count==0)
        {
            var first=AddView(root);
            ShowDetail(first);
            await first.SelectConnection();
            return;
        }
        bool preview=Environment.GetCommandLineArgs().Contains("--preview",StringComparer.OrdinalIgnoreCase);
        var monitoring=devices.Where(d=>d.WillArm && !preview).ToArray();
        if(devices.Count==1 || monitoring.Length==1)ShowDetail(monitoring.FirstOrDefault()??devices[0]);
        else ShowWall();
        foreach(var device in devices)device.StartSaved(preview);
    }

    internal PrinterView AddView(Storage storage)
    {
        int i=1;
        while(Taken($"프린터 {i}",null))i++;
        var view=new PrinterView(this,storage,$"프린터 {i}");
        view.RestoreProfile();
        if(Taken(view.Alias,null))view.Rename($"프린터 {i}");
        devices.Add(view);
        RefreshNames();
        return view;
    }
    internal bool Taken(string name,PrinterView? except)=>devices.Any(v=>v!=except && string.Equals(v.Alias,name,StringComparison.OrdinalIgnoreCase));
    internal void RefreshNames()
    {
        selecting=true;
        Selector.ItemsSource=devices.Select(v=>v.Alias).ToArray();
        Selector.SelectedIndex=Selected==null?-1:devices.IndexOf(Selected);
        selecting=false;
        RefreshCounts();
    }
    internal void RefreshCounts()
    {
        int count=devices.Count;
        SoloName.Visibility=count<=1?Visibility.Visible:Visibility.Collapsed;
        Selector.Visibility=count>1?Visibility.Visible:Visibility.Collapsed;
        SoloName.Text=Selected?.Alias??"";
        SoloName.ToolTip=SoloName.Text;
        int armed=devices.Count(v=>v.Armed && !v.Waiting);
        int waiting=devices.Count(v=>v.Waiting || v.Retrying);
        int unread=devices.Count(v=>v.Unread);
        int printing=devices.Count(v=>v.Last is {Stale:false,Job.Running:true});
        int down=devices.Count(v=>!v.Connected || v.Last?.Stale==true);
        string standby=waiting>0?$"    Auto 대기 {waiting}대":"";
        string summary=$"전체 {count}대    감시 {armed}대{standby}    출력 중 {printing}대    미연결·재시도 {down}대";
        Summary.Text=summary;Summary.ToolTip=summary;
        if(!closing)tray.Text=$"LayerWatch · 감시 {armed}/{count}대{standby} · 새 알림 {unread}대";
        Attention.Visibility=unread>0?Visibility.Visible:Visibility.Collapsed;
        Attention.Content=$"새 알림 {unread}";
        Attention.ToolTip=string.Join("\n",devices.Where(v=>v.Unread).Select(v=>v.Alias+" · "+v.LastAlert));
        All.Visibility=!IsWall && count>1?Visibility.Visible:Visibility.Collapsed;
        SummaryStrip.Visibility=count>1?Visibility.Visible:Visibility.Collapsed;
        LayoutControls.Visibility=IsWall?Visibility.Visible:Visibility.Collapsed;
    }
    internal void Alert(PrinterView view,string message)
    {
        if(closing)return;
        latestAlert=view;
        if(!tray.Visible)return;
        tray.ShowBalloonTip(10000,"LayerWatch · "+view.Alias,message,Forms.ToolTipIcon.Warning);
        System.Media.SystemSounds.Exclamation.Play();
    }
    void OpenNotice()
    {
        var target=latestAlert is {Unread:true}?latestAlert:devices.FirstOrDefault(v=>v.Unread);
        if(target!=null)ShowDetail(target);
    }
    void ShowNotice(object sender,RoutedEventArgs e)=>OpenNotice();
    void Restore(){Show();WindowState=WindowState.Normal;Activate();}
    void Minimize(object sender,RoutedEventArgs e)=>Hide();
    void ChooseDevice(object sender,SelectionChangedEventArgs e)
    {
        int i=Selector.SelectedIndex;
        if(!selecting && i>=0 && i<devices.Count)ShowDetail(devices[i]);
    }
    internal void ShowDetail(PrinterView view)
    {
        if(!devices.Contains(view))return;
        Selected=view;
        Overview.Visibility=WallTitle.Visibility=Visibility.Collapsed;
        DeviceSelector.Visibility=Detail.Visibility=Visibility.Visible;
        Detail.Content=view;
        view.Acknowledge();
        RefreshNames();
    }
    internal void WatchChanged(PrinterView view,bool enabled)
    {
        if(closing || devices.Count<2)return;
        if(enabled && Selected==view && devices.Count(v=>v.Armed)>=2)ShowWall();
        else if(!enabled && IsWall && devices.Count(v=>v.Armed)==1)ShowDetail(devices.Single(v=>v.Armed));
    }
    WallLayout CurrentLayout()=>WallLayout.For(devices.Count,LayoutChoice.SelectedIndex,page,
        ActualWidth>0?ActualWidth:Width,ActualHeight>0?ActualHeight:Height);
    internal void ShowWall()
    {
        if(devices.Count==1){ShowDetail(devices[0]);return;}
        if(Selected!=null)
            page=devices.IndexOf(Selected)/CurrentLayout().Capacity;
        Selected=null;
        Detail.Content=null;
        DeviceSelector.Visibility=Detail.Visibility=Visibility.Collapsed;
        Overview.Visibility=WallTitle.Visibility=Visibility.Visible;
        RefreshCounts();PlaceTiles();
    }
    void WallClick(object sender,RoutedEventArgs e)=>ShowWall();
    void LayoutChanged(object sender,SelectionChangedEventArgs e)
    {
        if(Wall==null || !IsWall)return;
        page=0;PlaceTiles();
    }
    void PrevPage(object sender,RoutedEventArgs e){page--;PlaceTiles();}
    void NextPage(object sender,RoutedEventArgs e){page++;PlaceTiles();}
    internal void PlaceTiles()
    {
        var layout=CurrentLayout();
        page=layout.Page;
        Wall.Children.Clear();
        Wall.Columns=layout.Columns;Wall.Rows=layout.Rows;
        Wall.MinHeight=layout.Rows*222;
        foreach(var view in devices.Skip(page*layout.Capacity).Take(layout.Capacity))Wall.Children.Add(view.Tile);
        PageNumber.Text=$"{page+1} / {layout.Pages}";
        Prev.IsEnabled=page>0;Next.IsEnabled=page+1<layout.Pages;
        PageNumber.Visibility=Prev.Visibility=Next.Visibility=layout.Pages>1?Visibility.Visible:Visibility.Collapsed;
        WallScroll.ScrollToTop();
    }

    async void AddDevice(object sender,RoutedEventArgs e)
    {
        var previous=Selected;
        bool useBlank=devices.Count==1 && !devices[0].Connected && !devices[0].Busy && devices[0].Bound==null && !devices[0].Store.Saved && !devices[0].Configured;
        var view=useBlank?devices[0]:AddView(Storage.Default.NewDevice());
        if(!useBlank)view.ReturningToGrid=true;
        ShowDetail(view);
        if(!await view.SelectConnection() && !useBlank)
        {
            await RemoveView(view);
            if(previous!=null)ShowDetail(previous);
        }
    }
    async void ManageDevice(object sender,RoutedEventArgs e)
    {
        if(Selected is not {} selected)return;
        var dialog=new ManageWindow(this,selected);
        if(dialog.ShowDialog()!=true)return;
        if(dialog.Removed)await RemoveView(selected);
        else RefreshNames();
    }
    internal async Task RemoveView(PrinterView view)
    {
        await view.Shutdown();
        devices.Remove(view);
        if(latestAlert==view)latestAlert=null;
        if(devices.Count==0)AddView(Storage.Default.NewDevice());
        Selected=null;
        RefreshNames();
        ShowWall();
    }
    async void CloseWindow(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        if(finished)return;
        e.Cancel=true;
        if(closing)return;
        int active=devices.Count(v=>v.Armed);
        if(active>0 && MessageBox.Show(this,$"종료하면 {active}대의 감시가 중단됩니다. 프린터 출력은 계속됩니다. 프로그램을 종료할까요?",
            "LayerWatch",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        closing=true;
        IsEnabled=false;
        await Task.Yield();
        await Task.WhenAll(devices.Select(v=>v.Shutdown()));
        tray.Visible=false;tray.Dispose();menu.Dispose();
        finished=true;
        Close();
    }
}
