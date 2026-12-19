using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LayerWatch;

internal static partial class Program
{
    static Archive TestArchive()=>new(Path.Combine(AppContext.BaseDirectory,"Fixtures",Guid.NewGuid().ToString("N")));

    sealed class MockPush:HttpMessageHandler
    {
        public int Calls;
        public bool WithPhoto,Reject;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Calls++;
            var address=req.RequestUri!;
            Check(address.Scheme=="https","HTTPS only");
            var bytes=await req.Content!.ReadAsByteArrayAsync(token);
            Check(!Encoding.UTF8.GetString(bytes).Contains("test.gcode"),"no job metadata");
            if(Reject)return new(HttpStatusCode.Unauthorized);
            if(address.Host=="api.telegram.org")
            {
                Check(req.Method==HttpMethod.Post && address.AbsolutePath.EndsWith(WithPhoto?"sendPhoto":"sendMessage"),"telegram endpoint");
                Check(Encoding.UTF8.GetString(bytes).Contains("detection.jpg")==WithPhoto,"photo opt-in");
                return new(HttpStatusCode.OK){Content=new StringContent("{\"ok\":true}")};
            }
            Check(address.Host=="ntfy.sh" && address.AbsolutePath=="/fixture-test" && req.Method==HttpMethod.Put,"ntfy destination");
            Check(req.Headers.Authorization?.Scheme=="Bearer","ntfy auth");
            Check(req.Headers.Contains("X-Filename")==WithPhoto,"ntfy opt in");
            if(WithPhoto)Check(req.Headers.Contains("X-Message") && bytes.Length==4,"ntfy caption");
            return new(HttpStatusCode.OK){Content=new StringContent("{\"event\":\"message\",\"topic\":\"fixture-test\"}")};
        }
    }

    static async Task V11()
    {
        var s=JsonSerializer.Deserialize<Settings>("{\"Standard\":false,\"Wide\":true,\"AutoPause\":true,\"Threshold\":75,\"Required\":3}")!;
        Check(s.Dual && s.Clips && s.Motion && s.AutoStart && s.Early && s.Focus && s.KeepDays==30 && s.LimitMb==1024,"migrate settings");
        Check(Region.Default.Valid && !new Region(.8,.3,.5,.4).Valid && !new Region(0,0,.14,.8).Valid,"ROI bounds");
        Check(s.Initial(print) && !s.Initial(print with {Seconds=121}) && s.Initial(print with {Seconds=160,Layer=1}),"first layer window");
        Check((print with{Progress=0}).Starting && !(print with{Progress=0}).Running,"zero percent observe only");
        Check(s.Threshold==75 && s.Required==3 && s.SoloLevel==85 && s.SoloRequired==5 && s.FastLevel==90,"hybrid defaults");
        byte[] before=new byte[80*60],after=new byte[80*60];
        var random=new Random(1);
        for(int y=14;y<38;y++)for(int x=22;x<46;x++)before[y*80+x]=after[y*80+x+4]=(byte)random.Next(30,240);
        Check(Movement.Shifted(before,after),"block translation");
        Check(!Movement.Shifted(before,before)&&!Movement.Shifted(before,before.Select(b=>(byte)(b+10)).ToArray()),"still or exposure change");
        var mock=new MockPush();
        var cfg=new Mobile(true,"987654321:"+new string('a',32),"987654321",true,"https://ntfy.sh","fixture-test","example");
        using var transport=new HttpClient(mock);
        var jpeg=new byte[]{255,216,255,217};
        Check((await new Mobile().Send("인쇄",jpeg,default,transport)).Length==0 && mock.Calls==0,"mobile off by default");
        Check((await cfg.Send("감지 결과",jpeg,default,transport)).Count(t=>t.Contains("접수 완료"))==2,"both providers text");
        mock.WithPhoto=true;
        Check((await (cfg with{Photo=true}).Send("감지 결과",jpeg,default,transport)).Count(t=>t.Contains("접수 완료"))==2 && mock.Calls==4,"both providers images");
        mock.Reject=true;
        Check((await cfg.Send("감지 결과",null,default,transport)).All(t=>t.Contains("401") && !t.Contains(cfg.Token)),"redact failed sends");
        Check((cfg with{Token="a/b"}).Error()!=null && (cfg with{Server="http://host"}).Error()!=null &&
            (cfg with{Topic="x/z"}).Error()!=null && (cfg with{Server="https://user@host"}).Error()!=null,"validate recipients");
        var vault=Storage.Seal(cfg);
        Check(!Encoding.ASCII.GetString(vault).Contains(cfg.Token),"encrypted credentials");
        var archive=TestArchive();
        var normal=Incident.Create("example",null,DateTimeOffset.Now);
        var expired=Incident.Create("example",null,DateTimeOffset.Now.AddDays(-40));
        var marked=Incident.Create("example",null,DateTimeOffset.Now.AddDays(-33));
        var testSettings=s with {KeepDays=100,LimitMb=1};
        archive.Add(expired,jpeg,testSettings);
        archive.Add(marked,jpeg,testSettings);
        archive.Label(marked,"스파게티");
        archive.Add(normal,jpeg,testSettings);
        string folder=Path.GetDirectoryName(archive.PathOf(normal,".json"))!;
        File.WriteAllBytes(Path.Combine(folder,"external.jpg"),jpeg);
        archive.AddClip(expired,new Shot[]{new(1000,jpeg),new(1250,jpeg)},128,128,testSettings);
        Check(archive.Prune(s)==1 && !File.Exists(archive.PathOf(expired,".avi")) && File.Exists(archive.PathOf(marked,".jpg")) &&
           File.Exists(Path.Combine(folder,"external.jpg")),"age, labels, unrelated files, grouped removal");
        string zip=Path.Combine(folder,"test.zip");
        Check(archive.Export(zip)==1,"label export");
        using(var z=ZipFile.OpenRead(zip))Check(z.Entries.Count==2 && z.Entries.All(i=>i.FullName.StartsWith("스파게티/")),"export marked only");
        var newest=Incident.Create("example",null,DateTimeOffset.Now.AddMinutes(1));
        archive.Add(newest,new byte[750000],testSettings);
        archive.Add(Incident.Create("example",null,DateTimeOffset.Now.AddMinutes(2)),new byte[500000],testSettings);
        Check(!File.Exists(archive.PathOf(newest,".jpg")) && File.Exists(archive.PathOf(marked,".jpg")),"size eviction protected");
        var active=archive.List().First();
        archive.Label(active,"첫층 안착 불량");
        try {archive.Add(Incident.Create("full",null,DateTimeOffset.Now),new byte[700000],testSettings);throw new Exception("cap bypass");}
        catch(ArchiveFull){}
        Check(archive.List().Count==2,"protected quota");
        archive.Label(marked,"");
        Check(archive.Prune(s)==1,"remove after unprotect");
        Console.WriteLine("v1.1: detection, motion, notifications (mock HTTP), privacy, retention and export passed");
    }

    static void Screens(string folder,string image)
    {
        var app=new Application{Resources=(ResourceDictionary)Application.LoadComponent(new Uri("/LayerWatch;component/Theme.xaml",UriKind.Relative))};
        var bytes=File.ReadAllBytes(image);
        var frame=Frame.Decode(bytes);
        void Render(Window w,string name)
        {
            var inner=(FrameworkElement)w.Content;
            w.Content=null;
            var holder=new System.Windows.Controls.ContentControl{
                Content=inner,FontFamily=w.FontFamily,FontSize=w.FontSize,Foreground=w.Foreground,
                HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch
            };
            var surface=new System.Windows.Controls.Border{Background=w.Background,Child=holder};
            surface.Measure(new Size(w.Width-16,w.Height-38));surface.Arrange(new Rect(0,0,w.Width-16,w.Height-38));surface.UpdateLayout();
            var bitmap=new RenderTargetBitmap((int)w.Width,(int)w.Height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(surface);
            holder.Content=null;w.Content=inner;
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(folder,name+".png"));encoder.Save(file);
        }
        var prefs=new Preferences(new(),new(),frame,0);
        var update=System.Threading.Tasks.Task.FromResult(new ReleaseResult("1.5.0","새 버전이 있습니다. 릴리스 페이지에서 내려받으세요.",true));
        Render(new UpdateWindow(()=>update,update),"updates");
        var comparisonFile=Path.Combine(Path.GetDirectoryName(image)!,"second.jpg");
        if(File.Exists(comparisonFile))FilmScreens(Render,bytes,File.ReadAllBytes(comparisonFile));
        Render(prefs,"settings");
        prefs.Pages.SelectedIndex=1;Render(prefs,"storage");
        prefs.Pages.SelectedIndex=2;Render(prefs,"phone");
        var archive=TestArchive();
        var incident=Incident.Create("모의 일시정지 확인",new Reading(.99f,.98f,.99f,false,false,true,0,"동시 고위험 · 2회 연속"),DateTimeOffset.Now);
        archive.Add(incident,bytes,new());
        archive.AddClip(incident,Enumerable.Range(0,81).Select(i=>new Shot(250*i,bytes)).ToArray(),256,256,new());
        var grace=new RepeatProtection(new());
        grace.Confirm(incident.Id,paused,[incident.Scores!],new byte[432]);
        var viewer=new Records(archive,grace);
        Render(viewer,"review");
        Check(viewer.Play.IsEnabled && viewer.Seek.Maximum==80,"built-in playback");
        viewer.Seek.Value=45;
        Check(viewer.Still.Source!=null && viewer.Length.Text.Contains("11.3"),"seek and decode");
        viewer.TagList.SelectedIndex=1;
        viewer.SaveRating.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(grace.Marked && archive.List().Single().Label==Archive.Normal,"normal label arms live session");
        Render(viewer,"marked");
        var shell=new MainWindow();
        var window=shell.AddView(new Storage(Path.Combine(AppContext.BaseDirectory,"Fixtures",Guid.NewGuid().ToString("N"))));
        shell.ShowDetail(window);
        Render(shell,"main");
        var picker=new ConnectionWindow();
        foreach(int i in new[]{0,1,2,3})
        {
            picker.Mode.SelectedIndex=i;
            Check(picker.CameraFields.IsVisible==false || i!=0,"FlashForge hides third-party credentials");
            Check(picker.ServerFields.Visibility==(i is 1 or 2?Visibility.Visible:Visibility.Collapsed),"only API hosts show server fields");
            Check(picker.CameraFields.Visibility==(i==0?Visibility.Collapsed:Visibility.Visible),"direct camera choices");
            Render(picker,"connection"+i);
        }
        window.ShowUpdate(new(NetworkPrinter.VideoOnly,"정상 감시 중",.12f,0,false,false,Pair(.12f,.1f) with {Pattern=Texture.Repeating},3));
        Check(window.JobName.Text.Contains("카메라 전용") && window.Nozzle.Text.Contains("—") && window.Percent.Text=="—","camera mode without fictitious telemetry");
        window.ShowUpdate(new(print,"Standard 지속 · 확인 중",.89f,5,true,false,Pair(.03f,.89f) with {Pattern=Texture.Repeating},8));
        Render(shell,"pattern");
        window.ShowUpdate(new(print,"상태 재확인 중 · 3초 전 정보",Warning:true,Stale:true));
        Check(window.Percent.Text=="20%" && window.Nozzle.Text.Contains("210") && window.JobName.Text==print.File && window.StaleNotice.Visibility==Visibility.Visible,"cached values and stale badge");
        Render(shell,"stale");
        window.ShowUpdate(new(print,"동시 고위험 · 확인 중",.95f,1,true,false,incident.Scores,2,Protection:"같은 장면의 재정지 유예 42초 · 다른 이상은 계속 판정합니다."));
        Check(window.Consecutive.Text=="1 / 2회" && window.StaleNotice.Visibility==Visibility.Collapsed,"live counters");
        Render(shell,"active");
        string comparison=Path.Combine(Path.GetDirectoryName(image)!,"second.jpg");
        if(File.Exists(comparison))FleetScreens(comparison,bytes,Render);
        Console.WriteLine("WPF screens rendered");
    }
}
