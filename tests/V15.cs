using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Button=System.Windows.Controls.Button;
using System.Windows.Threading;
using LayerWatch;

internal static partial class Program
{
    static Frame ShotAt(long t,int shade=0)
    {
        var image=Stripes(shade);
        return new(Movie.Jpeg(image),image,t);
    }
    static async Task TestFilms()
    {
        var home=new Storage(TestArchive().Folder);
        Directory.CreateDirectory(home.Home);
        var id=Guid.NewGuid();
        var opt=new LapseOptions(true,Destination:home.Home,Key:Guid.NewGuid());
        var library=new FilmLibrary(home.Records,opt);
        var messages=new System.Collections.Concurrent.ConcurrentQueue<string>();
        home.SaveSettings(new(Timelapse:opt,AutoPause:false));
        Check(home.Read().Film==opt && !home.Read().AutoPause,"save custom film path and maintain control setting");
        Check(opt.Folder(home.Records)!=(opt with{Key=Guid.NewGuid()}).Folder(home.Records),"custom folder per printer");
        Check(!new Settings().Film.Enabled,"default monitoring does not start recording without consent");
        var t=new TimeLapse(home.Records,id,opt,messages.Enqueue);
        t.Sample(print,ShotAt(5000),.03f);
        t.Sample(print,ShotAt(6000),.10f);
        t.Sample(print,ShotAt(15000),.20f);
        t.Sample(print,ShotAt(16000),.93f,"불량 감지");
        t.Observe(paused);
        t.Sample(paused,ShotAt(27000),.02f);
        t.Sample(print,ShotAt(35000,24),.10f);
        t.Observe(print with{Status="completed"});
        await t.Complete();
        Console.WriteLine(string.Join(" / ",messages));
        var movie=library.List().Single();
        Check(movie.Frames.Select(m=>m.Ms).SequenceEqual(new long[]{0,10000,11000,30000}) && movie.Frames[2].Event=="불량 감지","timed capture, pause gap, extra marker");
        Check(library.Pending().Length==0 && File.Exists(movie.Video(library.Folder)),"verified output replaces source only on success");
        var candidates=library.Samples(movie);
        Check(candidates.Length==2 && candidates[0].FrameIndex==2 && candidates.All(s=>s.Label=="" && s.Profile==id),"dedup keeps event first and labels nothing");
        Check(library.Classify(movie,1,2,"스파게티",false)==1 && library.Classify(movie,0,3,Archive.Normal,true)==1,"interval classification and unmarked-only normal");
        Check(library.Samples(movie)[0].Label=="스파게티","preserve existing label");
        Check(library.Classify(movie,0,0,Archive.Normal,false)==1 && library.Samples(movie).Length==3,"still extraction beyond candidates");
        Check(home.Records.Training.Export(Path.Combine(home.Home,"labels.zip"))==3,"export reviewed samples only");
        using(var model=new Vision(false))
        {
            var types=new DefectTypes(false);
            for(int i=0;i<4;i++)types.Learn(home.Records,id,Region.Default,model);
            Check(types.Count==3,"supervised samples reach local comparison");
            var other=new DefectTypes(false);
            other.Learn(home.Records,Guid.NewGuid(),Region.Default,model);
            Check(other.Count==0,"training isolated by profile");
        }
        var layers=opt with{Interval=0,Samples=false,Key=Guid.NewGuid()};
        var layerLibrary=new FilmLibrary(home.Records,layers);
        var l=new TimeLapse(home.Records,id,layers,messages.Enqueue);
        l.Sample(print,ShotAt(1000),.01f);
        l.Sample(print,ShotAt(12100),.01f);
        l.Sample(print with{Layer=5},ShotAt(13000),.01f);
        l.Sample(print with{File="new.gcode"},ShotAt(14000),.01f);
        l.Observe(print with{Status="cancel"});
        l.Sample(NetworkPrinter.VideoOnly,ShotAt(20000),.01f);
        l.Sample(NetworkPrinter.VideoOnly,ShotAt(22000),.01f);
        l.Sample(NetworkPrinter.VideoOnly,ShotAt(30000),.01f);
        await l.Complete();
        var films=layerLibrary.List();
        Check(films.Count==3 && films.Sum(f=>f.Frames.Length)==5 && films.All(f=>layerLibrary.Samples(f).Length==0),"layer capture, job boundaries and camera fallback");
        string keep=Path.Combine(library.Folder,"my-recording.mp4");File.WriteAllText(keep,"keep");
        var raw=new Journal(library,id,30,DateTimeOffset.Now);
        raw.Append(new(0,1,.1f,""),[0,1,2]);raw.Close();
        try{await library.ConvertAsync(raw.Path,messages.Enqueue);throw new Exception("unexpected decode success");}
        catch(Exception)when(File.Exists(raw.Path) && library.List().Count==1){}
        Check(File.Exists(raw.Path),"bad input preserved");
        var salvage=new Journal(library,id,30,DateTimeOffset.Now);
        salvage.Append(new(0,1,.1f,""),ShotAt(2000).Jpeg);salvage.Close();
        using(var tail=new FileStream(salvage.Path,FileMode.Append))tail.Write([1,2,3]);
        Check((await library.ConvertAsync(salvage.Path,messages.Enqueue)).Frames.Length==1,"recover interrupted tail");
        library.Prune(11L<<30);
        Check(!library.List().Any() && File.Exists(keep) && File.Exists(raw.Path) && library.Samples(movie).Length==3,"retention protects non-app media, failed conversions and training");
        var absent=new TimeLapse(home.Records,id,opt with{Destination=Path.Combine(home.Home,"not-attached")},messages.Enqueue);
        absent.Sample(print,ShotAt(5000),.01f);await absent.Complete();
        Check(absent.Status.Contains("저장 위치"),"disconnected drive reports error independently");
        var buffer=new VideoBuffer();
        var shot=ShotAt(0);
        for(int i=0;i<=248;i++)buffer.Push(shot with{At=i*250});
        var clip=buffer.Around(shot with{At=31000});
        Check(clip.Length==241 && clip[0].At==1000 && clip[^1].At==61000,"thirty seconds both sides");
        Console.WriteLine("v1.5 films, recovery, labels, classifier and retention passed");
    }

    static void FilmScreens(Action<Window,string> render,byte[] a,byte[] b)
    {
        var home=new Storage(TestArchive().Folder);
        var options=new LapseOptions(true);
        var prefs=new Preferences(new(Timelapse:options),new(),null,3,home);
        render(prefs,"capture");
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var archive=home.Records;
        var library=new FilmLibrary(archive,options);
        var journal=new Journal(library,Guid.NewGuid(),30,DateTimeOffset.Now);
        for(int i=0;i<60;i++)
            journal.Append(new(i*10000,i+1,i is 20 or 26?.92f:i==42?.8f:.12f,i==26?"불량 감지":""),i is 20 or 26?a:b);
        journal.Close();
        library.ConvertAsync(journal.Path,Console.WriteLine).GetAwaiter().GetResult();
        var viewer=new Films(archive,options,"");
        void Pump(Func<bool> ready)
        {
            var loop=new DispatcherFrame();
            var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
            long start=Environment.TickCount64;
            poll.Tick+=(_,_)=>{if(ready() || Environment.TickCount64-start>7000)loop.Continue=false;};
            poll.Start();Dispatcher.PushFrame(loop);poll.Stop();
            Check(ready(),"review UI ready");
        }
        Pump(()=>viewer.Still.Source!=null);
        Check(viewer.Highlights.Items.Count==3,"timeline markers");
        viewer.Highlights.SelectedIndex=1;
        Check(viewer.Seek.Value==26,"jump to alert");
        var original=viewer.Still.Source;
        Pump(()=>viewer.Still.Source!=null && viewer.Still.Source!=original);
        render(viewer,"film");
        viewer.Width=880;viewer.Height=644;
        viewer.From.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        viewer.Seek.Value=32;
        viewer.To.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        viewer.Labels.SelectedIndex=2;
        viewer.SaveTag.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(archive.Training.List().Any(i=>i.Label=="스파게티"),"review UI and time range save");
        viewer.Filter.SelectedIndex=1;
        render(viewer,"film-small");
        viewer.Close();
    }
}
