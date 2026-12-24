using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LayerWatch;
using Frame=LayerWatch.Frame;

internal static partial class Program
{
    static void Desk(string output,string fixture)
    {
        Directory.CreateDirectory(output);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown,Resources=(ResourceDictionary)Application.LoadComponent(new Uri("/LayerWatch;component/Theme.xaml",UriKind.Relative))};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var photo=Movie.Jpeg(new TransformedBitmap(Frame.Decode(File.ReadAllBytes(fixture)),new RotateTransform(-90)));
        using var server=new FleetServer(photo,photo);
        string url=server.Base(0);
        var storage=new Storage(TestArchive().Folder);
        storage.Remember(new(null,"",new ServerProfile(LinkType.OctoPrint,url,"demo",url+"photo"),Guid.NewGuid(),"테스트 프린터"));
        storage.SaveSettings(new Settings(AutoPause:false,Stabilize:true,Clips:false,Timelapse:new(true,5)));
        var shell=new MainWindow(false){Width=1110,Height=835,ShowActivated=false,ShowInTaskbar=false};
        var v=shell.AddView(storage);
        shell.ShowDetail(v);shell.Show();v.StartSaved(false);
        void Wait(Func<bool> done,string name)
        {
            var frame=new DispatcherFrame();var clock=Stopwatch.StartNew();
            var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(80)};
            tick.Tick+=(_,_)=>{if(done() || clock.ElapsedMilliseconds>18000)frame.Continue=false;};
            tick.Start();Dispatcher.PushFrame(frame);tick.Stop();Check(done(),name);
        }
        void Shot(Window w,string name)
        {
            w.UpdateLayout();
            var size=((FrameworkElement)VisualTreeHelper.GetChild(w,0)).RenderSize;
            var canvas=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
            canvas.Render(w);
            var file=new PngBitmapEncoder();file.Frames.Add(BitmapFrame.Create(canvas));
            using var stream=File.Create(Path.Combine(output,name+".png"));file.Save(stream);
        }
        void Click(Button b){Check(b.IsEnabled,"enabled "+b.Name);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        void Dialog<T>(Button b,Action<T> test) where T:Window
        {
            Exception? error=null;
            bool ran=false;
            var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(230)};
            tick.Tick+=(_,_)=>{
                tick.Stop();
                var dialog=app.Windows.OfType<T>().Single();
                try{test(dialog);ran=true;}catch(Exception e){error=e;}finally{dialog.Close();}
            };
            tick.Start();Click(b);tick.Stop();
            if(error!=null)throw new Exception(b.Name,error);
            Check(ran,"dialog "+b.Name);
        }
        // No credential is required to preserve an existing binding. No camera or API starts in these dialogs.
        var offline=new Storage(TestArchive().Folder);
        var saved=TestOptions(Guid.NewGuid());
        var prefs=new Settings(Terra:saved,AutoPause:true);
        offline.SaveSettings(prefs);
        void SaveOffline(Guid profile,string shot,Action<Preferences> edit)
        {
            var p=new Preferences(offline.Read(),new(),null,4,offline,profile:profile){Owner=shell};
            Exception? error=null;
            p.ContentRendered+=(_,_)=>{
                try
                {
                    Check(!p.Secret.IsEnabled && !p.Consent.IsEnabled && p.Consent.IsChecked==true,"saved binding, no preview");
                    if(profile==default && shot=="offline")Shot(p,"saved-binding");
                    edit(p);Shot(p,shot);Click(p.SaveOptions);
                }
                catch(Exception e){error=e;}
                finally{if(p.IsVisible)p.Close();}
            };
            bool? ok=p.ShowDialog();
            if(error!=null)throw error;
            Check(ok==true,"offline save: "+p.Info.Text);
        }
        SaveOffline(default,"offline",p=>{p.Pages.SelectedIndex=1;p.Days.Text="36";});
        Check(offline.Read() is {KeepDays:36,AutoPause:true} && offline.Read().Terra==saved,"offline unrelated edit");
        SaveOffline(saved.Profile,"budget",p=>{p.DayCap.Text="0.16";p.ApiScroll.ScrollToEnd();p.UpdateLayout();});
        var bound=offline.Read();
        Check(bound.Terra?.Daily==.16m && bound.Terra.Binding==saved.Binding,"idle budget change");
        var resumed=new Preferences(bound,new(),TestScene(1).Image,4,offline,profile:saved.Profile);
        Check(resumed.ReadAdvisor()==bound.Terra && resumed.Consent.IsChecked==true,"reconnect same binding");
        resumed.Secret.RaiseEvent(new RoutedEventArgs(PasswordBox.PasswordChangedEvent));
        Check(resumed.Consent.IsChecked==false,"changing credential needs fresh consent");resumed.Close();
        bool Denied(Preferences dialog)
        {
            try{dialog.ReadAdvisor();return false;}catch(ArgumentException){return true;}finally{dialog.Close();}
        }
        var changed=new Preferences(bound,new(),null,4,offline);
        changed.ModelId.Text="unapproved-model";changed.Consent.IsChecked=true;
        Check(Denied(changed),"offline destination cannot change");
        Check(Denied(new Preferences(bound,new(),TestScene(1).Image,4,offline,profile:Guid.NewGuid())),"new printer");
        Check(Denied(new Preferences(bound,new(),Frame.Decode(photo),4,offline,profile:saved.Profile)),"new resolution");
        Check(Denied(new Preferences(bound with {Area=new Region(.1,.1,.6,.6)},new(),null,4,offline)),"offline crop change");
        SaveOffline(default,"local-only",p=>{p.Assist.IsChecked=false;p.Assist.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));});
        Check(offline.Read().Terra is {Enabled:false} && offline.Read().AutoPause,"can disable offline, retain local auto pause");
        var enable=new Preferences(offline.Read(),new(),null,4,offline);
        enable.Assist.IsChecked=true;enable.Consent.IsChecked=true;
        Check(Denied(enable),"cannot enable without live consent");
        Wait(()=>v.Last?.Score!=null && v.Flag.IsEnabled && server.Photos[0]>6,"live view");
        Shot(shell,"live");
        Dialog<ReviewDesk>(v.Flag,d=>{
            Shot(d,"flag");
            Check(d.Photo.Source!=null && d.Kind.SelectedIndex==-1,"live snapshot no default label");
            d.Seek.Value=0;Click(d.From);d.Seek.Value=d.Seek.Maximum;Click(d.To);
            d.Kind.SelectedItem="출력물 이탈";Click(d.Save);
            Check(d.Undo.IsEnabled && storage.Records.Training.List().Any(i=>i.Label=="출력물 이탈"),"live saved "+d.Notice.Text+" undo "+d.Undo.IsEnabled+" labeled "+storage.Records.Training.List().Count(i=>i.Label!=""));
            Shot(d,"review");
            d.Kind.SelectedItem="필라멘트 뭉침";Click(d.Save);
            Check(storage.Records.Training.List().Any(i=>i.Label=="필라멘트 뭉침"),"amend");
            Click(d.Undo);Click(d.Skip);
            Check(storage.Records.Training.List().Any(i=>i.Disposition==ReviewLog.Exclude),"skip preserves original");
            Click(d.Undo);
            d.Filter.SelectedIndex=1;d.Width=862;d.Height=625;d.UpdateLayout();
            Check(d.Scenes.Items.Count>0 && d.Kind.ActualWidth>110,"compact correction");
            Shot(d,"compact");
        });
        Dialog<Preferences>(v.PhoneButton,p=>{
            Check(p.Pages.SelectedIndex==4 && p.Assist.IsChecked==false && p.ReadAdvisor()==null,"default local");
            Shot(p,"settings");
            Check(!p.Recheck.IsChecked.GetValueOrDefault(),"no extra request by default");
            p.Assist.IsChecked=true;p.Assist.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(p.AssistHint.Text.Contains("판단 보류") && p.AssistHint.Text.Contains("통신 오류"),"review decision explained separately from outages");
            Shot(p,"final-review");
            p.Consent.IsChecked=true;p.Provider.SelectedIndex=1;
            Check(p.Consent.IsChecked==false && p.ModelId.Text=="" && p.Endpoint.Text=="","no consent reuse");
            p.Endpoint.Text="http://127.0.0.1:1234/v1/chat/completions";p.ModelId.Text="demo-vision";
            p.Expiry.SelectedDate=DateTime.Today.AddDays(2);
            p.Consent.IsChecked=true;
            bool denied=false;try{p.ReadAdvisor();}catch(ArgumentException e){denied=e.Message.Contains("키");}
            Check(denied && p.UploadPreview.Source!=null,"no key and shows selected crop");
            Shot(p,"compatible");p.ModelId.Text="changed";Check(p.Consent.IsChecked==false,"model change");
            p.Width=550;p.Height=545;Shot(p,"compact-settings");
        });
        server.FirstStatus="Operational";Wait(()=>v.Waiting,"after print");
        Wait(()=>new FilmLibrary(storage.Records,storage.Read().Film).List().Count>0,"MP4 available");
        Dialog<ReviewDesk>(v.ReviewButton,d=>{
            Check(d.Undo.IsEnabled && d.Jobs.Items.Count==1,"reopen print");
            Click(d.Undo);Check(storage.Records.Training.List().All(i=>i.Label==""),"undo after end");
            d.Kind.SelectedItem="첫층 안착 불량";Click(d.Save);
            Check(storage.Records.Training.List().Any(i=>i.Label=="첫층 안착 불량"),"label after end");
            var hold=d.Manage.ContextMenu.Items.OfType<MenuItem>().Last();
            hold.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(storage.Records.Training.List().All(i=>i.Disposition==ReviewLog.Holdout) &&
                storage.Records.Reviews.HeldFrames().Length>0,"entire film reserved including unsampled frames");
            Click(d.Undo);
            Dialog<Films>(d.VideoButton,f=>Check(f.Tasks.Items.Count==1 && f.SaveVideo.IsEnabled,"video reachable"));
        });
        var last=storage.Records.Training.List().First();
        storage.Records.Add(Incident.Create("판정 불일치 · 정지 보류",Pair(.92f,.87f),DateTimeOffset.Now) with {
            Profile=last.Profile,JobId=last.Work,Origin="incident",Disagreement=true,LocalSuggestion="스파게티 의심",TerraSuggestion="정상 추정"},photo,new());
        Dialog<ReviewDesk>(v.ReviewButton,d=>{
            d.Filter.SelectedIndex=5;d.Scenes.SelectedIndex=0;
            Check(d.Scenes.Items.Count==1 && d.Comparison.IsVisible && d.Comparison.Text.Contains("로컬 스파게티 의심") &&
                d.Comparison.Text.Contains("보조 AI 정상 추정"),"side by side opinions remain distinct");
            Shot(d,"disagreement");
        });
        Check(server.Commands==0 && v.AutoPause.IsChecked==false,"no commands, mode retained");
        var finish=v.Shutdown();Wait(()=>finish.IsCompleted,"mock shutdown");
        shell.Close();Wait(()=>!shell.IsVisible,"closed");
    }
}
