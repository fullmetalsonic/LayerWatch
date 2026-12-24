using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LayerWatch;

internal static partial class Program
{
    static BitmapSource Surface(int pitch,int strands=0,int lighting=0,bool rails=false)
    {
        const int n=256;
        var pixels=new byte[n*n*3];
        var random=new Random(13+lighting);
        for(int y=0;y<n;y++)
        for(int x=0;x<n;x++)
        {
            double a=2*Math.PI*(x+.12*y)/pitch,b=2*Math.PI*y/(pitch*.7),z=.64;
            double gyroid=Math.Sin(a)*Math.Cos(b)+Math.Sin(b)*Math.Cos(z)+Math.Sin(z)*Math.Cos(a);
            double value=rails?Math.Sin(2*Math.PI*x/pitch):gyroid;
            byte color=(byte)((Math.Abs(value)<.3?175:35)+lighting+random.Next(7));
            for(int c=0;c<3;c++)pixels[(y*n+x)*3+c]=color;
        }
        var lines=new Random(17);
        for(int s=0;s<strands;s++)
        {
            int x=lines.Next(88,154),y=lines.Next(98,156);
            double angle=lines.NextDouble()*6;
            for(int i=0;i<58;i++)
            {
                angle+=lines.NextDouble()-.46;
                x+=(int)Math.Round(Math.Cos(angle));y+=(int)Math.Round(Math.Sin(angle));
                for(int j=0;j<2;j++)for(int k=0;k<2;k++)
                for(int c=0;c<3;c++)pixels[((y+j)*n+x+k)*3+c]=250;
            }
        }
        return BitmapSource.Create(n,n,96,96,PixelFormats.Bgr24,null,pixels,n*3);
    }

    static void Patterns()
    {
        var scan=new PatternScan();
        Texture Read(BitmapSource image)
        {
            scan.Push(image);
            return scan.For(new(0,0,1,1),Region.Default,0,1);
        }
        foreach(int pitch in new[]{8,12,16,19})
        {
            scan.Reset();
            Check(Read(Surface(pitch))==Texture.Pending,"pattern warmup");
            Read(Surface(pitch,lighting:4));
            var state=Read(Surface(pitch,lighting:8));
            Check(state==Texture.Repeating,$"gyroid pitch {pitch} under exposure change: {state}");
            Check(Read(Surface(pitch,10))!=Texture.Repeating,"growth cancels repeat on first change");
            state=Read(Surface(pitch,22));
            Check(state==Texture.Growing,$"strands over gyroid {pitch}: {state}");
            Check(Read(Surface(pitch,22))!=Texture.Growing,"unchanged strands cannot vote for fresh growth");
        }
        scan.Reset();
        for(int i=0;i<4;i++)Check(Read(Surface(12,rails:true))!=Texture.Repeating,"parallel rails rejected");
        scan.Reset();
        for(int n=0;n<9;n++)
        {
            var scene=Surface(16,lighting:n);
            var pixels=new byte[256*256*3];
            scene.CopyPixels(pixels,256*3,0);
            for(int y=88;y<123;y++)for(int x=20+n*20;x<54+n*20;x++)
                for(int c=0;c<3;c++)pixels[(y*256+x)*3+c]=216;
            Check(Read(BitmapSource.Create(256,256,96,96,PixelFormats.Bgr24,null,pixels,256*3))!=Texture.Growing,"passing solid head is not accumulating strands");
        }
        var plain=BitmapSource.Create(160,160,96,96,PixelFormats.Bgr24,null,new byte[160*160*3],480);
        for(int i=0;i<4;i++)Check(Read(plain)!=Texture.Repeating,"blank rejected");
        var model=new Hybrid(new());
        var solo=Pair(.93f,.03f) with {Pattern=Texture.Repeating};
        foreach(var (sample,needed) in new[]{
            (solo,8),(solo with {Moved=true},5),(solo with {Early=true},5),(solo with {Pattern=Texture.Growing},5),
            (Pair(.8f,.8f) with {Pattern=Texture.Repeating},3),(Pair(.91f,.97f) with {Pattern=Texture.Repeating},2)})
        {
            model.Clear();
            for(int i=1;i<=needed;i++)
                Check(model.Next([sample],_=>false)!.Triggered==(i==needed),"timing under pattern evidence");
        }
        var shift=new Movement();
        var a=new byte[4800];var b=new byte[4800];
        var rand=new Random(131);
        for(int y=14;y<38;y++)for(int x=22;x<46;x++)a[y*80+x]=b[y*80+x+9]=(byte)rand.Next(25,220);
        Check(!shift.Track(a) && shift.Track(b) && !shift.Persistent && shift.Track(b) && shift.Persistent,"displacement persists after translation");
        shift.Reset();shift.Track(a);shift.Track(b);shift.Track(a);
        Check(!shift.Persistent,"transient translation is not a persistent movement");
        var safety=new Guard(new Recorder(),new());
        for(int i=1;i<=12;i++)Check(!safety.Sample(print,[Pair(.05f,.05f) with{Moved=true,ShiftHeld=true,Pattern=Texture.Growing,Kind="스파게티 의심"}],i*1000),"signals cannot control");
        Console.WriteLine("v1.3: gyroid vs accumulating strands, exposure, rails, blank surfaces, motion and decision boundaries passed");
    }

    sealed class LanMock(byte[] jpeg):HttpMessageHandler
    {
        public bool Moon,MissingPermission,Denied,Multipart,Paused;
        public int Commands,Reads;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            var address=r.RequestUri!;
            if(address.Host=="cam.local")
            {
                Check(!r.Headers.Contains("X-Api-Key") && r.Headers.Authorization?.Scheme=="Basic","camera credential boundary");
                Check(r.Method==HttpMethod.Get,"GET video only");
                var c=new ByteArrayContent(Multipart?[..Encoding.ASCII.GetBytes("--frame\r\n\r\n"),..jpeg]:jpeg);
                c.Headers.ContentType=new(Multipart?"multipart/x-mixed-replace":"image/jpeg");
                return new(HttpStatusCode.OK){Content=c};
            }
            Check(address.Host=="printer.local" && address.AbsolutePath.StartsWith("/prefix/") &&
                r.Headers.Authorization==null && r.Headers.GetValues("X-Api-Key").Single()=="fake-key","key only to configured API base");
            if(Denied)return new(HttpStatusCode.Forbidden);
            string path=address.AbsolutePath[8..];
            if(r.Method==HttpMethod.Post)
            {
                string body=await r.Content!.ReadAsStringAsync(ct);
                Check(!Paused,"no extra requests");
                Check(Moon?path=="printer/print/pause" && body=="{}":
                    path=="api/job" && body=="{\"command\":\"pause\",\"action\":\"pause\"}","explicit pause, never toggle");
                Paused=true;Commands++;
                return Moon?Json("{\"result\":\"ok\"}"):new(HttpStatusCode.NoContent);
            }
            Reads++;
            if(!Moon)
            {
                if(path=="api/version")return Json("{\"server\":\"2.0.0\",\"text\":\"OctoPrint 2.0.0\"}");
                if(path=="api/printer")return Json("{\"temperature\":{\"tool0\":{\"actual\":206},\"bed\":{\"actual\":55}}}");
                Check(path=="api/job","octo job query");
                return Json("{\"job\":{\"file\":{\"path\":\"part/a.gcode\"}},\"progress\":{\"completion\":0.5,\"printTime\":145},\"state\":\""+(Paused?"Paused":"Printing")+"\"}");
            }
            if(path=="server/info")return Json("{\"result\":{\"moonraker_version\":\"v0.9\",\"klippy_connected\":true}}");
            Check(path=="printer/objects/query" && address.Query.Contains("print_stats"),"moon query");
            return Json("{\"result\":{\"status\":{\"print_stats\":{\"state\":\""+(Paused?"paused":"printing")+"\",\"filename\":\"part/a.gcode\",\"print_duration\":145,\"info\":{\"current_layer\":2}},\"virtual_sdcard\":{\"progress\":0.005},\"extruder\":{\"temperature\":206}"+(MissingPermission?"":",\"pause_resume\":{\"is_paused\":false}")+"}}}");
        }
        static HttpResponseMessage Json(string body)=>new(HttpStatusCode.OK){Content=new StringContent(body)};
    }

    static BitmapSource TrainingFrame(string directory,JsonElement row)
    {
        string hash=row.GetProperty("sha").GetString()!;
        Check(hash.Length==64 && hash.All(Uri.IsHexDigit),"photo id");
        byte[] bytes=File.ReadAllBytes(Path.Combine(directory,"frames",hash+".png"));
        Check(Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,StringComparison.OrdinalIgnoreCase),"verified source photo");
        using var stream=new MemoryStream(bytes);
        var frame=new PngBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
        // The pinned SKZ manifest contains original, digest-verified PNGs.
        if(row.TryGetProperty("sourceProcessing",out var source) && source.GetString()!=Frame.Raw)
            throw new InvalidDataException("학습용 원본을 확인하세요.");
        return new FormatConvertedBitmap(frame,PixelFormats.Bgr24,null,0);
    }
    static BitmapSource TrainingCrop(BitmapSource rgb,JsonElement row,double scale)
    {
        var b=row.GetProperty("boxes").EnumerateArray().Select(z=>z.EnumerateArray().Select(k=>k.GetDouble()).ToArray()).MaxBy(z=>z[2]*z[3])!;
        int w=rgb.PixelWidth,h=rgb.PixelHeight;
        int side=Math.Min(Math.Min(w,h),(int)Math.Max(w*.15,scale*Math.Max(b[2]*w,b[3]*h)));
        int x=Math.Clamp((int)Math.Round(b[0]*w-side*.5),0,w-side),y=Math.Clamp((int)Math.Round(b[1]*h-side*.5),0,h-side);
        return new CroppedBitmap(rgb,new System.Windows.Int32Rect(x,y,side,side));
    }
    static void ExtractHeads(string directory)
    {
        var manifest=File.ReadAllBytes(Path.Combine(directory,"frames.json"));
        using var data=JsonDocument.Parse(manifest);
        var rows=data.RootElement.EnumerateArray().GroupBy(r=>r.GetProperty("sha").GetString()).ToArray();
        Check(rows.Length==370 && rows.All(g=>g.Select(r=>r.GetProperty("test").GetBoolean()).Distinct().Count()==1),"separate pictures");
        using var light=new Vision(false);
        using var standard=new Vision(true);
        var path=Path.Combine(directory,"features-"+Frame.Correction);
        using(var output=new BinaryWriter(File.Create(path+".bin")))
        {
            void Save(float[] values){foreach(float v in values)output.Write(v);}
            foreach(var group in rows)
            {
                var row=group.Last();
                var rgb=Frame.Prepare(TrainingFrame(directory,row),true);
                foreach(double scale in new[]{1.45,2.1})
                {
                    var patch=TrainingCrop(rgb,row,scale);
                    light.Scores(patch,false,Save);
                    standard.Scores(patch,false,Save);
                }
            }
        }
        File.WriteAllBytes(path+".json",JsonSerializer.SerializeToUtf8Bytes(new {
            pipeline=Frame.Correction,manifest=Convert.ToHexString(SHA256.HashData(manifest)),
            features=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path+".bin")))}));
        Console.WriteLine($"{Frame.Correction} extracted {rows.Length} unique images at two scales");
    }
    static void AuditHeads(string directory,bool stabilize=true)
    {
        using var data=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory,"frames.json")));
        var rows=data.RootElement.EnumerateArray().Where(x=>x.GetProperty("test").GetBoolean()).DistinctBy(x=>x.GetProperty("sha").GetString()).ToArray();
        Check(rows.Length==78,"independent profiles");
        using var standard=new Vision(true);
        var classifier=new DefectTypes(true,stabilize);
        int[,] totals=new int[4,4];
        foreach(var row in rows)
        {
            var input=TrainingCrop(Frame.Prepare(TrainingFrame(directory,row),stabilize),row,1.45);
            string? hint=null;
            standard.Scores(input,false,values=>hint=classifier.Classify(values,true));
            int label=Array.IndexOf(new[]{0,3,5,7},row.GetProperty("label").GetInt32());
            int prediction=hint switch {"스파게티 의심"=>1,"압출 부족 의심"=>2,"첫층 확인 필요"=>3,_=>0};
            totals[label,prediction]++;
        }
        Console.WriteLine("WPF Standard, annotation-guided crop. Rows and columns: no type, spaghetti, underextrusion, first layer.");
        for(int i=0;i<4;i++)Console.WriteLine(string.Join(" ",Enumerable.Range(0,4).Select(j=>totals[i,j])));
    }

    static void NormalPair(string[] files)
    {
        // User-confirmed normal samples. No disk writes or printer connection.
        var raw=files.Select(File.ReadAllBytes).ToArray();
        var images=raw.Select(Frame.Decode).ToArray();
        using var lite=new Vision(false);
        using var std=new Vision(true);
        var inspector=new Inspector(new(AutoPause:false,Stabilize:true),lite,std);

        var emb=images.Select(i=>{
            float[] x=[];
            std.Scores(Inspector.Crop(Frame.Prepare(i,true),Region.Default),false,f=>x=DefectTypes.Unit(f));
            return x;
        }).ToArray();
        Console.WriteLine($"Normal reference similarity {emb[0].Zip(emb[1],(u,v)=>u*v).Sum():F4}");
        var guard=new Guard(new Recorder(),new(AutoPause:false));
        for(int i=0;i<images.Length;i++)
        {
            var readings=inspector.Check(images[i],print with {Seconds=500});
            Console.WriteLine($"Normal {i+1} -> peak {readings.Max(r=>r.Risk):F3}, hint: {readings.First().Kind??"none"}");
            Check(readings.All(r=>r.Pattern!=Texture.Growing) && !guard.Sample(print,readings,(i+1)*1000),"normal sample");
        }
    }

    static void Learning(byte[] reference,byte[] failure)
    {
        using var model=new Vision(true);
        var engine=new DefectTypes(true);
        var id=Guid.NewGuid();
        var archive=TestArchive();
        Incident Save(string name,byte[] image,Guid profile)
        {
            var row=Incident.Create("model test",null,DateTimeOffset.Now) with {Profile=profile};
            archive.Add(row,image,new());
            return archive.Label(row,name);
        }
        float[] Embed(byte[] b)
        {
            float[] result=[];
            model.Scores(Inspector.Crop(Frame.Decode(b),Region.Default),false,f=>result=DefectTypes.Unit(f));
            return result;
        }
        var good=Embed(reference);var bad=Embed(failure);
        Save(Archive.Normal,reference,id);
        var duplicate=Save(Archive.Normal,reference,id);
        for(int i=0;i<2;i++)engine.Learn(archive,id,Region.Default,model);
        Check(engine.Local(good)==null,"a duplicate must not supply the second vote");
        archive.Label(duplicate,"");
        Save(Archive.Normal,Movie.Jpeg(Frame.Decode(reference)),id);
        Save("출력물 이탈",failure,Guid.NewGuid());
        Save("",failure,id);
        for(int i=0;i<4;i++)engine.Learn(archive,id,Region.Default,model);
        Check(engine.Count==2 && engine.Local(good)=="내 정상 사례 유사","2 confirmed normal samples, ignore other camera and unlabelled");
        var views=new DefectTypes(true);
        for(int i=0;i<2;i++)views.Learn(archive,id,Region.Default,model,true);
        var regions=new System.Collections.Generic.List<float[]>();
        model.Scores(Frame.Decode(reference),true,f=>regions.Add(DefectTypes.Unit(f)));
        for(int i=0;i<regions.Count;i++)
        {
            Check(views.Local(regions[i],false,i,regions.Count)=="내 정상 사례 유사","match learned tile");
            Check(views.Local(regions[i],false,i,regions.Count+1)==null,"ignore incompatible tiling");
        }
        var saved=Save("출력물 이탈",failure,id);
        Save("출력물 이탈",Movie.Jpeg(Frame.Decode(failure)),id);
        for(int i=0;i<3;i++)engine.Learn(archive,id,Region.Default,model);
        Check(engine.Count==4 && engine.Local(bad)=="내 사례 · 출력물 이탈","per-class nearest neighbours");
        archive.Label(saved,"");
        engine.Learn(archive,id,Region.Default,model);
        Check(engine.Count==3 && engine.Local(bad)==null,"forget immediately when unlabelled");
        var corrected=Incident.Create("corrected",null,DateTimeOffset.Now) with{
            Profile=id,Label=Archive.Normal,SourceProcessing=Frame.Correction,AnalysisProcessing=Frame.Correction};
        archive.Add(corrected,Movie.Jpeg(Frame.Prepare(Frame.Decode(reference),true)),new());
        archive.Add(corrected with {Id=Incident.Create("other",null,DateTimeOffset.Now).Id,SourceProcessing="unknown"},failure,new());
        for(int i=0;i<6;i++)engine.Learn(archive,id,Region.Default,model,stabilize:true);
        Check(engine.Count==4,"only raw and matching sources in corrected mode");
        float[] adjusted=[];
        model.Scores(Inspector.Crop(Frame.Prepare(Frame.Decode(reference),true),Region.Default),false,f=>adjusted=DefectTypes.Unit(f));
        Check(engine.Local(adjusted)=="내 정상 사례 유사","past examples use the live full-frame meter before cropping");
        engine.Learn(archive,id,Region.Default,model);
        Check(engine.Count==1,"switch clears stale feature space");
        for(int i=0;i<5;i++)engine.Learn(archive,id,Region.Default,model);
        Check(engine.Count==3 && engine.Local(good)=="내 정상 사례 유사","raw mode excludes adjusted originals");
        var hint=Pair(.1f,.2f) with {Kind="압출 부족 의심"};
        var a=new Advisory();
        Check(a.Observe(hint,1000)==null && a.Observe(hint,2000)==null && a.Observe(hint,3000)!=null &&
            a.Observe(hint,4000)==null,"advisory cadence and cooldown");
        Check(a.Observe(hint with {ShiftHeld=true},5000)!=null,"movement independent of advisory cooldown");
        Console.WriteLine("v1.3: user examples, isolation, relabel and advisory-only alerts passed");
    }

    static async Task SnapshotServer(byte[] jpeg)
    {
        using var deadline=new CancellationTokenSource(8000);
        using var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);
        listener.Start();
        var endpoint=(IPEndPoint)listener.LocalEndpoint;
        var serve=Task.Run(async ()=>{
            using var c=await listener.AcceptTcpClientAsync(deadline.Token);
            using var conn=c.GetStream();
            using var input=new StreamReader(conn,Encoding.ASCII,leaveOpen:true);
            Check(await input.ReadLineAsync(deadline.Token)=="GET /view.jpg HTTP/1.1","real loopback GET");
            while(await input.ReadLineAsync(deadline.Token) is {Length:>0} line)
                Check(!line.StartsWith("X-Api-Key",StringComparison.OrdinalIgnoreCase),"no API key in camera request");
            await conn.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {jpeg.Length}\r\nContent-Type: image/jpeg\r\nConnection: close\r\n\r\n"),deadline.Token);
            await conn.WriteAsync(jpeg,deadline.Token);
        });
        using var printer=new NetworkPrinter(new(LinkType.Camera,"","",$"http://127.0.0.1:{endpoint.Port}/view.jpg"));
        var image=await printer.Preview(deadline.Token);
        await serve;
        Check(image.PixelWidth>0 && image.IsFrozen,"LAN transport, bounded decode, frozen preview");
    }

    static async Task V13(byte[] jpeg)
    {
        if(jpeg.Length>0)await SnapshotServer(jpeg);
        foreach(string bad in new[]{"rtsp://cam.local/","https://public.example/video","http://key@camera.local","http://8.8.8.8","http://10.0.0.1/#admin"})
        {
            try {ServerProfile.Address(bad,false);Check(false,"unsafe URI accepted");}
            catch(InvalidDataException){Check(true,"reject unsafe target");}
        }
        var cfg=new ServerProfile(LinkType.OctoPrint,"http://printer.local/prefix","fake-key","http://cam.local/a.jpg","viewer","camera-test");
        var vault=Storage.Seal(new Pairing(null,"",cfg));
        Check(!Encoding.UTF8.GetString(vault).Contains("fake-key") && JsonSerializer.Deserialize<Pairing>(ProtectedData.Unprotect(vault,null,DataProtectionScope.CurrentUser))!.Server==cfg,"DPAPI network credentials");
        Check(JsonSerializer.Deserialize<Settings>("{\"AutoPause\":false}") is {Pattern:true,AutoPause:false},"old preferences pattern on");
        foreach(var type in new[]{LinkType.OctoPrint,LinkType.Moonraker,LinkType.Camera})
        {
            bool only=type==LinkType.Camera;
            var mock=new LanMock(jpeg){Moon=type==LinkType.Moonraker,Multipart=type==LinkType.OctoPrint};
            using var client=new NetworkPrinter(cfg with {Type=type,Server=only?"":cfg.Server,ApiKey=only?"":cfg.ApiKey},mock);
            await client.ConfirmIdentity(default);
            var job=await client.Detail(default);
            Check(only?job.CameraOnly && !job.Running:job.Running && job.Progress==.005 && job.Nozzle==206 && job.File=="part/a.gcode","state/progress parsing");
            if(jpeg.Length>0)Check((await client.Preview(default)).PixelWidth>=128,"live camera probe MJPEG/snapshot");
            Check(mock.Commands==0 && (!only || mock.Reads==0),"connection test read only");
            var g=new Guard(client,new());
            Check(!g.Sample(job,[Pair(.93f,.94f)],1000) && g.Sample(job,[Pair(.93f,.94f)],2000),"risk streak");
            var result=await g.Respond(job,()=>true,default,()=>Task.CompletedTask);
            Check(only?result==Outcome.Alert && mock.Commands==0:result==Outcome.Paused && mock.Commands==1,"mode-specific guard outcome");
            if(only)
            {
                try {await client.Pause(default);Check(false,"camera must refuse pause");}
                catch(InvalidOperationException){Check(mock.Commands==0,"camera has no commands");}
                continue;
            }
            if(mock.Moon)
            {
                mock.MissingPermission=true;mock.Paused=false;
                var noPause=await client.Detail(default);
                Check(!noPause.CanPause,"missing pause_resume cannot control");
            }
            mock.Denied=true;
            try {await client.ConfirmIdentity(default);Check(false,"access must fail");}
            catch(InvalidDataException ex){Check(!ex.Message.Contains("fake-key") && ex.Message.Contains("API"),"redact credentials");}
        }
        Console.WriteLine("v1.3: simulated OctoPrint, Klipper/Moonraker, camera-only, DPAPI and command isolation passed");
    }
}
