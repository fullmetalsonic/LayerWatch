using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LayerWatch;

internal static partial class Program
{
    static int checks;
    static readonly Job print=new("printing","test.gcode",.2,4,20,50,210,60,210,60);
    static readonly Job paused=print with {Status="pause"};
    static void Check(bool ok,string test)
    {
        if(!ok) throw new Exception("Test failed: "+test);
        checks++;
    }
    sealed class Recorder : ICameraPrinter
    {
        public byte[]? Photo;
        public volatile bool FreezeVideo;
        public async Task ReadCamera(Action<byte[]> publish,CancellationToken ct)
        {
            if(Photo==null) throw new InvalidOperationException();
            // Distinct MJPEG packets carrying the same reference image.
            for(int i=0;;i++)
            {
                if(!FreezeVideo)publish([255,216,255,254,0,3,(byte)i,.. Photo.AsSpan(2)]);
                await Task.Delay(400,ct);
            }
        }
        public int Sent;
        public long PausedAt;
        public int PreflightMs;
        public Action? OnPreflight;
        public int FailReads;
        public bool RejectIdentity,LostAck;
        public Job Current=print,After=paused;
        public Task ConfirmIdentity(CancellationToken ct)
        {
            OnPreflight?.Invoke();
            return RejectIdentity?Task.FromException(new InvalidDataException()):Task.Delay(PreflightMs,ct);
        }
        public Task<Job> Detail(CancellationToken ct)
        {
            if(FailReads>0){FailReads--;throw new IOException("simulated temporary loss");}
            return Task.FromResult(Sent==0?Current:After);
        }
        public Task Pause(CancellationToken ct)
        {
            PausedAt=Environment.TickCount64;Sent++;
            return LostAck?Task.FromException(new IOException()):Task.CompletedTask;
        }
    }
    static Reading Single(float score)=>new(score,score,null,false,false,false);
    static Guard Trigger(Recorder printer,bool auto=true,float score=.85f)
    {
        var g=new Guard(printer,new Settings(AutoPause:auto,Dual:false));
        Check(!g.Sample(print,[Single(score)],1000) && !g.Sample(print,[Single(score)],3000) && g.Sample(print,[Single(score)],5000),"3 distinct high scores");
        return g;
    }
    static Task<Outcome> Act(Guard guard,bool fresh=true,CancellationToken ct=default)=>
        guard.Respond(print,()=>fresh,ct,()=>Task.CompletedTask);
    static async Task Rules()
    {
        var rec=new Recorder();
        var g=new Guard(rec,new Settings(Dual:false));
        foreach(var bad in new[]{print with{Status="heating"},print with{Status="ready"},paused,print with{Progress=0, Layer=20},print with{File=""},print with{Progress=1,Status="completed"},print with{Progress=1.01},print with{Seconds=0}})
            for(int i=1;i<5;i++) Check(!g.Sample(bad,[Single(1f)],i*1000)&&g.Count==0,"non-printing state");
        Check(!g.Sample(print,[Single(.75f)],1000)&&!g.Sample(print,[Single(.75f)],1000)&&g.Count==1,"inclusive, no duplicate");
        Check(!g.Sample(print,[Single(.74f)],3000)&&g.Count==0,"reset on low");
        g.Sample(print,[Single(.95f)],5000);
        Check(!g.Sample(print,[Single(.95f)],11000)&&g.Count==1,"stale");
        g.Sample(print,[Single(.95f)],13000);
        Check(!g.Sample(print with{Seconds=1},[Single(.95f)],15000)&&g.Count==1,"same name different job");
        g.Gap();
        Check(!g.Sample(print,[Single(float.NaN)],17000)&&g.Count==0,"nonfinite");
        Check(!g.Sample(print,[Single(1.2f)],19000)&&g.Count==0,"bad score");
        Check(await Act(g)==Outcome.Ignored && rec.Sent==0,"never act below threshold");
        g=Trigger(rec);
        Check(await Act(g)==Outcome.Paused && rec.Sent==1,"confirmed exactly once");
        Check(await Act(g)==Outcome.Ignored && rec.Sent==1,"no repeat");
        Check(!g.Sample(print,[Single(.8f)],7000) && g.Count==1,"resume starts fresh");
        rec=new(){LostAck=true};
        Check(await Act(Trigger(rec))==Outcome.Paused&&rec.Sent==1,"poll after lost ack");
        rec=new(){After=print};
        g=Trigger(rec);
        Check(await Act(g)==Outcome.Unconfirmed&&rec.Sent==1,"200 alone insufficient");
        g.Gap();
        for(int i=0;i<7;i++)Check(!g.Sample(print,[Single(.99f)],10000+i*2000)&&rec.Sent==1,"no resend after reconnect");
        var finishing=print with {Progress=1,Layer=183,Total=197,Seconds=11695};
        var last=finishing with {Layer=191,Seconds=11842};
        var done=last with {Status="completed",Layer=192,Seconds=11850};
        rec=new(){Current=last,RejectIdentity=true};
        g=new Guard(rec,new Settings(AutoPause:true,Dual:false));
        Check(finishing is {Running:true,PauseAllowed:false,Ended:false,Label:"출력 중"} &&
            !g.Sample(finishing,[Single(.95f)],1000) && !g.Sample(finishing,[Single(.96f)],3000) &&
            g.Sample(last,[Single(.97f)],5000) && g.Count==3,"continue detection through early 100 percent");
        Check(await g.Respond(last,()=>true,default)==Outcome.Alert && rec.Sent==0,"100 percent alert only, no preflight or pause");
        Check(done.Ended && !done.Analyzable && !g.Sample(done,[Single(1)],7000) && g.Count==0,"completion before target layer ends detection");
        foreach(var next in new[]{paused,print with{File="other"},print with{Progress=.01},print with{Seconds=10},print with{Status="cancel"},finishing,done})
        {
            rec=new(){Current=next};
            Check(await Act(Trigger(rec))==Outcome.Changed && rec.Sent==0,"preflight changed");
        }
        rec=new();
        g=Trigger(rec);
        Check(await Act(g,false)==Outcome.Changed && rec.Sent==0 && !g.Latched,"expired frame");
        g=Trigger(rec,false);
        Check(await Act(g)==Outcome.Alert && rec.Sent==0 && !g.Sample(print,[Single(1)],7000) && g.Count==0,"notification only");
        rec.RejectIdentity=true;
        try { await Act(Trigger(rec)); throw new Exception("identity bypass"); } catch(InvalidDataException){}
        Check(rec.Sent==0,"wrong identity");
        rec.RejectIdentity=false;
        try { await Act(Trigger(rec),true,new CancellationToken(true)); throw new Exception("cancel bypass"); }
        catch(OperationCanceledException){}
        Check(rec.Sent==0,"disarmed");
        rec.After=paused with{File="other"};
        Check(await Act(Trigger(rec))==Outcome.Unconfirmed && rec.Sent==1,"different paused job");
    }

    sealed class Chunks(byte[] bytes):MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> b,CancellationToken ct=default)=>base.ReadAsync(b[..1],ct);
    }
    static async Task Protocol()
    {
        var fake=new byte[320];fake[137]=36;fake[142]=34;fake[143]=194;
        "SYNTHETIC"u8.CopyTo(fake.AsSpan(146));
        Check(Device.Parse("192.168.1.10",fake)?.Serial=="SYNTHETIC","discovery");
        Check(Device.Parse("203.0.113.1",fake)==null && Device.Parse("192.168.1.10",fake[..140])==null,"block public/short");
        fake[137]=35;
        Check(Device.Parse("192.168.1.10",fake)==null,"wrong printer");
        foreach(var address in new[]{"localhost","127.0.0.1","[::1]","10.0.0.1:80","10.0.0.1/a","192.168.1.1@host","169.254.1.5"})
            Check(!Device.Local(address),"unsafe address");
        using var d=JsonDocument.Parse("{\"status\":\"printing\",\"printFileName\":\"test.gcode\",\"printDuration\":50,\"printProgress\":0.2,\"rightTemp\":210,\"platTemp\":60}");
        Check(Job.Parse(d.RootElement) is {Running:true, Nozzle:210,Bed:60},"status parser");
        var frames=new List<byte[]>();
        using var chunks=new Chunks([0,255,216,32,255,0,255,217,32,255,216,33,255,217,255,216,0]);
        using var cts=new CancellationTokenSource();
        try { await Printer.ReadFrames(chunks,frames.Add,cts); } catch(EndOfStreamException){}
        Check(frames.Count==2 && frames[0].Length==7 && frames[1][2]==33,"fragmented multipart");
        var p=new Pairing(new Device("192.168.1.10","SYNTHETIC"),"testonly");
        var cipher=Storage.Seal(p);
        Check(!Encoding.ASCII.GetString(cipher).Contains(p.Code) && JsonSerializer.Deserialize<Pairing>(
            ProtectedData.Unprotect(cipher,null,DataProtectionScope.CurrentUser))==p,"DPAPI user");
    }

    static async Task Playback(byte[] bytes)
    {
        await RecoverStatus(bytes);
        var rec=new Recorder{Photo=bytes};
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        using var model=new Vision(false);
        Update? result=null;
        var archive=TestArchive();
        int initial=archive.List().Count;
        var opts=new LapseOptions(true,Destination:Path.GetDirectoryName(archive.Folder)!,Key:Guid.NewGuid());
        var session=new WatchSession(rec,new Settings(Timelapse:opts), u=>{
            if(u.Alert) {result=u;timeout.CancelAfter(10500);}
        },_=>{},_=>{},store:archive){Armed=true};
        try {await session.Run(print,model,timeout.Token);}
        catch(OperationCanceledException) when(timeout.IsCancellationRequested){}
        Check(result?.Job?.Paused==true && result.Count==2 && result.Needed==2 && result.Analysis?.Reason=="동시 고위험 · 2회 연속" && rec.Sent==1,"MJPEG playback to local inference, pause and status confirmation");
        Check(archive.List().Count==initial+1,"saved evidence");
        Check(new FilmLibrary(archive,opts).List().Single().Frames.Any(m=>m.Event=="불량 감지"),"recording does not prevent simulated pause or marker");
        var saved=archive.List()[0];
        Check(File.Exists(archive.PathOf(saved,".jpg")) && saved.Scores is {Light:not null,Standard:not null,Early:true},"dual photo and incident");
        var avi=File.ReadAllBytes(archive.PathOf(saved,".avi"));
        Check(avi.AsSpan().StartsWith("RIFF"u8) && avi.AsSpan().IndexOf("idx1"u8)>0 && BitConverter.ToInt32(avi,48)>=25,"actual before and after frames");
        Console.WriteLine("Playback: two dual high-risk detections, one simulated pause confirmed, one local snapshot");
    }
    static async Task RecoverStatus(byte[] jpeg)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var light=new Vision(false);
        using var std=new Vision(true);
        var inspector=new Inspector(new(),light,std);
        var otherThread=await Task.Factory.StartNew(()=>Frame.Decode(jpeg),TaskCreationOptions.LongRunning);
        var checksAcrossThreads=await Task.Factory.StartNew(()=>inspector.Check(otherThread,print),TaskCreationOptions.LongRunning);
        Check(checksAcrossThreads.Any(x=>x.Focused) && checksAcrossThreads.All(x=>float.IsFinite(x.Risk)),"cross-thread ROI pixels");
        var rec=new Recorder{Photo=jpeg,FailReads=1};
        bool stale=false,restored=false;
        var session=new WatchSession(rec,new Settings(AutoPause:false),u=>{
            if(u.Stale)stale=u.Job==print && u.Count==0 && u.Score==null;
            if(stale && !u.Stale && u.Job==print && u.Analysis!=null){restored=true;timeout.Cancel();}
        },_=>{},_=>{},store:TestArchive()){Armed=true};
        try {await session.Run(print,light,timeout.Token);}
        catch(OperationCanceledException)when(timeout.IsCancellationRequested){}
        Check(stale && restored && rec.Sent==0,"temporary status loss preserves telemetry then recovers");
    }
    static async Task Photo(string path,bool positive)
    {
        var image=Frame.Decode(File.ReadAllBytes(path));
        foreach(bool standard in new[]{false,true})
        {
            using var v=new Vision(standard);
            var score=v.Score(image,true);
            Console.WriteLine($"Image {Path.GetFileName(path)} {(standard?"Standard":"Light")} {score:F6}");
            if(positive)
            {
                Check(score>=.75,"failure photo");
                var rec=new Recorder();
                Check(await Act(Trigger(rec,true,score))==Outcome.Paused&&rec.Sent==1,"real model to simulated pause");
            }
            else if(path.EndsWith("second.jpg")) Check(score<.75,"comparison below threshold");
        }
        using(var light=new Vision(false))
        using(var standard=new Vision(true))
        {
            var inspector=new Inspector(new(),light,standard);
            var reading=inspector.Check(image,print).MaxBy(x=>x.Risk)!;
            Console.WriteLine($"Dual + region {reading.Risk:F6}, zoom selected: {reading.Focused}");
            if(positive)Check(reading.Risk>=.75,"dual positive image");
            else if(path.EndsWith("second.jpg"))Check(reading.Risk<.75,"dual comparison");
        }
        if(positive) await Playback(File.ReadAllBytes(path));
    }
    static string Input()
    {
        var s=new StringBuilder();
        while(true)
        {
            var k=Console.ReadKey(true);
            if(k.Key==ConsoleKey.Enter) return s.ToString();
            if(k.Key==ConsoleKey.Backspace && s.Length>0)s.Length--;
            else if(!char.IsControl(k.KeyChar))s.Append(k.KeyChar);
        }
    }
    // Only the explicit local pairing path contacts a printer. It performs
    // discovery, status and preview reads, never creates or arms a Guard.
    static async Task Pair(string folder)
    {
        var destination=Path.Combine(folder,"Data","printer.dpapi");
        if(File.Exists(destination)||!File.Exists(Path.Combine(folder,"LayerWatch.exe"))) throw new IOException();
        Console.WriteLine("LOCAL ADDRESS THEN ID (masked, one per line)");
        string ip=Input(), id=Input();
        using var source=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct=source.Token;
        var device=await Device.Resolve(ip,ct);
        Console.WriteLine("Device identified");
        using var printer=new Printer(device,id);
        var job=await printer.Detail(ct);
        Console.WriteLine($"Authenticated, {job.Label}, nozzle {job.Nozzle:F1}, bed {job.Bed:F1}, progress {job.Progress:F3}, seconds {job.Seconds}, job present {job.File.Length>0}");
        byte[]? image=null;
        int count=0;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        try { await printer.ReadCamera(jpeg=>{ if(++count>=5) {image=jpeg;stop.Cancel();} },stop.Token); }
        catch(OperationCanceledException) when(image!=null){}
        if(image==null) throw new EndOfStreamException();
        var bitmap=Frame.Decode(image);
        Console.WriteLine($"Camera {bitmap.PixelWidth} x {bitmap.PixelHeight}, {count} frames");
        foreach(bool standard in new[]{false,true})
        {
            using var v=new Vision(standard);
            Console.WriteLine($"{(standard?"Standard":"Light")} live wide {v.Score(bitmap,true):F6} center {v.Score(bitmap,false):F6}");
        }
        await printer.ConfirmIdentity(ct);
        var p=new Pairing(device,id);
        var bytes=Storage.Seal(p);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using(var f=new FileStream(destination,FileMode.CreateNew,FileAccess.Write)) f.Write(bytes);
        Check(JsonSerializer.Deserialize<Pairing>(ProtectedData.Unprotect(File.ReadAllBytes(destination),null,DataProtectionScope.CurrentUser))==p,"saved");
        Console.WriteLine("Local encrypted profile checked. Control requests: 0.");
    }
    [STAThread]
    static int Main(string[] args)
    {
        if(args is ["--audit-heads",var directory]){AuditHeads(directory);return 0;}
        if(args is ["--audit-heads-raw",var raw]){AuditHeads(raw,false);return 0;}
        if(args is ["--extract-heads",var training]){ExtractHeads(training);return 0;}
        if(args is ["--normal-pair",var first,var second]){NormalPair([first,second]);return 0;}
        if(args is ["--pair",var path])
        {
            try {Pair(path).GetAwaiter().GetResult();return 0;}
            catch(Exception ex){Console.WriteLine("Pairing stopped: "+ex.GetType().Name);return 1;}
        }
        if(args.Length>1 && args[0]=="--replay-clips"){ReplayClips(args[1..]).GetAwaiter().GetResult();return 0;}
        if(args.Length>2 && args[0]=="--held-replay"){ReplayClips(args[2..],new Archive(Path.GetFullPath(args[1]))).GetAwaiter().GetResult();return 0;}
        if(args is ["--interlocks",var fault,var normal]){Interlocks(File.ReadAllBytes(fault),File.ReadAllBytes(normal)).GetAwaiter().GetResult();Console.WriteLine($"PASS {checks} interlock checks");return 0;}
        if(args is ["--audit17",var bad,var good]){Audit17(bad,good);return 0;}
        if(args is ["--advisor",var sample,var healthy]){EarlyAuditPlayback(File.ReadAllBytes(healthy)).GetAwaiter().GetResult();AdvisorPlayback(File.ReadAllBytes(sample)).GetAwaiter().GetResult();Console.WriteLine($"PASS {checks} mock stream checks");return 0;}
        if(args is ["--desk",var output,var fixture]){Desk(output,fixture);Console.WriteLine($"PASS {checks} UI checks");return 0;}
        if(args is ["--v17"]){V17().GetAwaiter().GetResult();Console.WriteLine($"PASS {checks} checks");return 0;}
        if(args is ["--v16"]){V16().GetAwaiter().GetResult();return 0;}
        if(args is ["--codec"]){Codec();return 0;}
        if(args is ["--films"]){TestFilms().GetAwaiter().GetResult();return 0;}
        UpdateTests().GetAwaiter().GetResult();
        V11().GetAwaiter().GetResult();
        if(args is ["--screens",var folder,var photo]){Screens(folder,photo);return 0;}
        Rules().GetAwaiter().GetResult();
        V12().GetAwaiter().GetResult();
        V14();V16().GetAwaiter().GetResult();V17().GetAwaiter().GetResult();
        Codec();TestFilms().GetAwaiter().GetResult();
        Patterns();
        if(args.Length==2)Learning(File.ReadAllBytes(args[1]),File.ReadAllBytes(args[0]));
        V13(args.Length>0?File.ReadAllBytes(args[0]):[]).GetAwaiter().GetResult();
        Protocol().GetAwaiter().GetResult();
        foreach(var arg in args) Photo(arg,arg.EndsWith("sample.jpg")).GetAwaiter().GetResult();
        Console.WriteLine($"PASS {checks} checks");
        return 0;
    }
}
