using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LayerWatch;

internal static partial class Program
{
    sealed class FinishEdge(Job printing,byte[] jpeg,string fault):ICameraPrinter
    {
        internal volatile bool Finish;
        volatile bool drop;
        internal bool Lost;
        public Task ConfirmIdentity(CancellationToken ct)=>Task.CompletedTask;
        public Task Pause(CancellationToken ct)=>throw new Exception("no printer commands allowed");
        public async Task<Job> Detail(CancellationToken ct)
        {
            if(!Finish)return printing;
            if(fault=="epoch")
            {
                drop=true;
                while(!Volatile.Read(ref Lost))await Task.Delay(10,ct);
            }
            if(fault=="delay")await Task.Delay(4500,ct);
            return printing with {Status="completed",Progress=1};
        }
        public async Task ReadCamera(Action<byte[]> publish,CancellationToken ct)
        {
            for(int i=0;;i++)
            {
                if(drop)throw new IOException("fixture dropout");
                publish([255,216,255,254,0,3,(byte)i,..jpeg.AsSpan(2)]);
                await Task.Delay(300,ct);
            }
        }
    }
    static async Task<bool> FinishBoundary(byte[] photo,string fault)
    {
        var job=print with{Seconds=900,Progress=.98,Layer=35};
        var recorder=new FinishEdge(job,photo,fault);var profile=Guid.NewGuid();var archive=TestArchive();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(16));
        using var vision=new Vision(false);
        var jobId=Guid.Empty;
        WatchSession? session=null;
        session=new WatchSession(recorder,new Settings(AutoPause:false,Clips:false),u=>{
            if(u.Score!=null && !recorder.Finish)
            {
                jobId=session!.ActiveJob;
                archive.Training.Add(Incident.Create("candidate",u.Analysis,DateTimeOffset.Now) with {
                    Profile=profile,JobId=jobId,Origin="stable"},photo,new());
                recorder.Finish=true;
            }
            if(u.Waiting)stop.Cancel();
        },_=>{},s=>{if(s.StartsWith("영상 수신 중단"))Volatile.Write(ref recorder.Lost,true);},store:archive,profile:profile){Armed=true,Automatic=true};
        try{await session.Run(job,vision,stop.Token);}
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        var reason=archive.Reviews.Result(jobId);
        bool promoted=archive.Training.List().Any(i=>i.Label==Archive.Normal);
        Console.WriteLine($"finish={fault} status={reason} promoted={promoted}");
        return jobId!=default && promoted==(fault=="clean") && reason!="완료 미확인";
    }
    static async Task<bool> Latency(byte[] photo,int seconds)
    {
        var profile=Guid.NewGuid();var archive=TestArchive();var image=Frame.Decode(photo);
        var opt=TestOptions(profile) with {Width=image.PixelWidth,Height=image.PixelHeight};
        var budget=new TerraBudget(Path.Combine(archive.Folder,"usage.json"));
        using var handler=new MockAdvisor{DelayMs=seconds*1000};using var http=new HttpClient(handler);
        var client=new TerraClient(opt,budget,()=>"fixture",http);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(31));
        using var model=new Vision(false);
        var printer=new Recorder{Photo=photo};
        var observations=new List<long>();
        long trigger=0,alert=0;
        var watch=new WatchSession(printer,new Settings(Clips:false,Terra:opt,AutoPause:true),u=>{
            long t=Environment.TickCount64;
            if(u.Score!=null && !u.Alert)
            {
                observations.Add(t);
                if(trigger==0 && u.Message.Contains("불량 감지"))trigger=t;
            }
            if(u.Alert){alert=t;stop.Cancel();}
        },_=>{},_=>{},store:archive,profile:profile,terra:client){Armed=true};
        try{await watch.Run(print,model,stop.Token);}
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        int during=observations.Count(x=>x>handler.Started && x<handler.Ended);
        var span=observations.Where(x=>x>=trigger && x<=handler.Ended).Append(handler.Ended).ToArray();
        long max=span.Skip(1).Zip(span,(x,y)=>x-y).DefaultIfEmpty().Max();
        Console.WriteLine($"delay={seconds}s http={handler.Ended-handler.Started}ms samplesDuring={during} maxGap={max}ms triggerToNotice={alert-trigger}ms triggerToCommand={(printer.Sent>0?printer.PausedAt-trigger:0)}ms mockPause={printer.Sent} reservations={budget.Read(DateOnly.FromDateTime(DateTime.Today)).Calls}");
        return trigger!=0 && alert>trigger && handler.Calls==1 && (seconds<=1 || during>=Math.Min(seconds,15)-1) &&
            max<2600 && printer.Sent==(seconds<=15?1:0) &&
            (seconds>15?handler.Ended-handler.Started is >=15000 and <17500:printer.PausedAt>=handler.Ended) &&
            budget.Read(DateOnly.FromDateTime(DateTime.Today)).Calls==1;
    }
    static async Task PendingChanges(byte[] bad,byte[] good,string mode)
    {
        var profile=Guid.NewGuid();var ar=TestArchive();var img=Frame.Decode(bad);
        var opt=TestOptions(profile) with {Width=img.PixelWidth,Height=img.PixelHeight};
        var recorder=new Recorder{Photo=bad,PreflightMs=mode=="preflight"?2700:0};
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var handler=new MockAdvisor{DelayMs=mode=="stale"?10000:2000,StartedSending=()=>{
            if(mode=="stale")recorder.FreezeVideo=true;
            if(mode is "cleared" or "other-job")recorder.Photo=good;
            if(mode=="other-job")recorder.Current=print with {File="next.gcode"};
        }};
        using var wire=new HttpClient(handler);using var net=new Vision(false);
        var client=new TerraClient(opt,new TerraBudget(Path.Combine(ar.Folder,"usage.json")),()=>"fixture",wire);
        bool sawChange=false;
        var watch=new WatchSession(recorder,new Settings(Clips:false,Terra:opt),u=>{
            if(mode=="stale" && u.Message.Contains("영상 멈춤")){sawChange=true;stop.Cancel();}
            if(mode=="other-job" && u.Job?.File=="next.gcode" && !sawChange)
            {
                sawChange=true;stop.CancelAfter(2100);
            }
            if(u.Alert)
            {
                if(mode=="cleared")sawChange=u.Message.Contains("근거 소멸");
                if(mode=="preflight")sawChange=u.Message.Contains("정지 생략");
                stop.Cancel();
            }
        },_=>{},_=>{},store:ar,profile:profile,terra:client){Armed=true};
        try{await watch.Run(print,net,stop.Token);}
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        Console.WriteLine($"pending={mode} observed={sawChange} mockPause={recorder.Sent} requests={handler.Calls}");
        Check(sawChange && recorder.Sent==0 && handler.Calls==1,"invalidated asynchronous vote "+mode);
    }
    static async Task Interlocks(byte[] bad,byte[] good)
    {
        bool safe=true;
        foreach(bool assisted in new[]{false,true})
        foreach(bool recover in new[]{true,false})
        {
            var profile=Guid.NewGuid();var store=TestArchive();
            var img=Frame.Decode(bad);
            var opt=TestOptions(profile) with {Width=img.PixelWidth,Height=img.PixelHeight};
            var recorder=new Recorder{Photo=bad,PreflightMs=850};
            int started=0;bool changed=false;
            recorder.OnPreflight=()=>{started++;if(recover)recorder.Photo=good;};
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            using var model=new Vision(false);using var mock=new MockAdvisor();using var http=new HttpClient(mock);
            var client=new TerraClient(opt,new TerraBudget(Path.Combine(store.Folder,"usage.json")),()=>"fixture",http);
            var watch=new WatchSession(recorder,new Settings(Clips:false,Terra:assisted?opt:null),u=>{
                if(u.Alert){changed=u.Message.Contains("정지 생략");stop.Cancel();}
            },_=>{},_=>{},store:store,profile:profile,terra:assisted?client:null){Armed=true};
            try{await watch.Run(print,model,stop.Token);}catch(OperationCanceledException) when(stop.IsCancellationRequested){}
            Console.WriteLine($"late camera update assisted={assisted} recovered={recover} checks={started} calls={mock.Calls} skipped={changed} mockPause={recorder.Sent}");
            safe&=started==1 && mock.Calls==(assisted?1:0) && changed==recover && recorder.Sent==(recover?0:1);
        }
        var ar=TestArchive();var id=Guid.NewGuid();var job=Guid.NewGuid();var day=DateTimeOffset.Now;
        var settings=new Settings(Stabilize:true);
        using var light=new Vision(false);using var standard=new Vision(true);
        var inspector=new Inspector(settings,light,standard,ar,id);
        var bytes=new[]{bad,Movie.Jpeg(Frame.Decode(bad))};
        foreach(var b in bytes)
        {
            var sample=Incident.Create("manual",null,day) with {Profile=id,JobId=job,Origin="user",Label=Archive.Normal};
            ar.Add(sample,b,settings);
        }
        var photo=Frame.Decode(bad);
        float Score(){
            Reading[] rows=[];
            for(int k=0;k<3;k++)rows=inspector.Check(photo,print with {Seconds=900},Environment.TickCount64);
            return rows.Max(x=>x.Fuse().Risk);
        }
        float before=Score();
        Guid held=Guid.NewGuid();
        ar.Reviews.Mark(held,day,day,ReviewLog.Holdout);
        float after=Score();int remaining=inspector.ExampleCount;
        Console.WriteLine($"reserved day active={remaining} original={before:F4} held={after:F4}");
        bool isolated=remaining==0;
        ar.Reviews.Undo(held);float undo=Score();
        ar.Reviews.Mark(job,day,day,ReviewLog.Exclude);float excluded=Score();
        Console.WriteLine($"restored={undo:F4} excluded={excluded:F4}");
        Check(safe,"both pause modes must check the latest frame after preflight");
        Check(isolated && Math.Abs(before-undo)<.0001 && Math.Abs(after-excluded)<.0001 && after>before,"actual risk reflects holdout and withdrawal");
    }
    static void Rotation()
    {
        var home=TestArchive();var pool=home.Training;
        var profile=Guid.NewGuid();var recent=DateTimeOffset.Now;
        var jobs=Enumerable.Range(0,7).Select(i=>Guid.NewGuid()).ToArray();
        var protectedIds=new List<string>();var newest=new Dictionary<Guid,string>();
        for(int n=0;n<12;n++)
        {
            int i=n<4?n:4+(n-4)%3;
            var work=jobs[i];
            var when=recent.Date.AddHours(12).AddMinutes(n-20).AddDays(i==3?-2:-1);
            var item=Incident.Create("candidate",null,when) with {Origin="stable",Profile=profile,JobId=work};
            var bytes=TestScene(n,107+n).Jpeg;
            if(i>=4)Array.Resize(ref bytes,160000);
            pool.Add(item,bytes,new Settings(LimitMb:4));home.Reviews.Finish(work,ReviewLog.Completed);
            if(i<4)
            {
                home.Reviews.Mark(work,when,when,new[]{Archive.Normal,"출력물 이탈",ReviewLog.Exclude,ReviewLog.Holdout}[i]);
                protectedIds.Add(item.Id);
            }
            else newest[work]=item.Id;
        }
        using var vision=new Vision(false);var engine=new DefectTypes(false);
        void Learn(){for(int n=0;n<16;n++)engine.Learn(home,profile,Region.Default,vision);}
        Learn();Check(engine.Count==10,"full index before pressure");
        var quota=new Settings(LimitMb:1);
        Check(pool.Prune(quota)==5,"rotate five oldest repeats");
        var rows=pool.List();
        Check(rows.Where(x=>x.Automatic).Sum(pool.Bytes)<=524288 && rows.Sum(pool.Bytes)<=1048576,"automatic and total byte caps");
        Check(newest.Values.All(id=>rows.Any(x=>x.Id==id)) && protectedIds.All(id=>rows.Any(x=>x.Id==id && x.Protected)),"job diversity and manual protection");
        Learn();Check(engine.Count==5,"evicted examples removed from live index");
        var fresh=Guid.NewGuid();
        var next=Incident.Create("candidate",null,recent) with {JobId=fresh,Profile=profile,Origin="stable"};
        var frame=TestScene(30,160).Jpeg;Array.Resize(ref frame,160000);
        pool.Add(next,frame,quota);home.Reviews.Finish(fresh,ReviewLog.Completed);
        Check(pool.List().Any(x=>x.Id==next.Id && x.Automatic),"new job admitted");
        Check(pool.Prune(quota with {KeepDays=0})>0 && protectedIds.All(id=>pool.List().Any(x=>x.Id==id)),"expiry protects humans and holdouts");
    }
    static void Audit17(string failure,string healthy)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown,Resources=(ResourceDictionary)Application.LoadComponent(new Uri("/LayerWatch;component/Theme.xaml",UriKind.Relative))};
        var home=new Storage(TestArchive().Folder);
        var saved=TestOptions(Guid.NewGuid());
        var p=new Preferences(new Settings(Terra:saved),new(),null,1,home);
        bool offline=false;
        try{offline=p.ReadAdvisor()==saved;}catch(ArgumentException){}
        p.Close();Console.WriteLine("offline preserved="+offline);
        Rotation();
        bool quota=true;
        var ar=TestArchive();var job=Guid.NewGuid();
        for(int i=0;i<6;i++)
        {
            try
            {
                ar.Training.Add(Incident.Create("stable",null,DateTimeOffset.Now.AddSeconds(i)) with {JobId=job,Origin="stable"},new byte[240000],new Settings(LimitMb:1));
                ar.Reviews.Finish(job,ReviewLog.Completed);
            }
            catch(ArchiveFull){quota=false;break;}
        }
        Console.WriteLine("continuous rotation="+quota);
        var first=File.ReadAllBytes(failure);var second=File.ReadAllBytes(healthy);
        bool boundary=true,timing=true;
        foreach(string fault in new[]{"clean","epoch","delay"})boundary&=Task.Run(()=>FinishBoundary(second,fault)).GetAwaiter().GetResult();
        foreach(int seconds in new[]{1,3,5,10,15,20})timing&=Task.Run(()=>Latency(first,seconds)).GetAwaiter().GetResult();
        foreach(string mode in new[]{"cleared","other-job","preflight","stale"})
            Task.Run(()=>PendingChanges(first,second,mode)).GetAwaiter().GetResult();
        Check(offline,"offline editing");Check(quota,"quota recycling");Check(boundary,"safe completion");Check(timing,"concurrent local detection");
        Console.WriteLine($"PASS {checks} audit groups");
    }
}
