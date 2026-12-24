using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LayerWatch;

internal static partial class Program
{
    static async Task V16()
    {
        var original=ShotAt(1000).Image;
        byte[] Pixels(System.Windows.Media.Imaging.BitmapSource img)
        {
            var bytes=new byte[img.PixelWidth*img.PixelHeight*3];
            img.CopyPixels(bytes,img.PixelWidth*3,0);
            return bytes;
        }
        var before=Pixels(original);
        var fixedImage=Frame.Stabilize(original);
        Check(fixedImage.PixelWidth==original.PixelWidth && fixedImage.PixelHeight==original.PixelHeight &&
            before.SequenceEqual(Pixels(original)),"brightness correction leaves the source intact");
        int Meter(byte level)
        {
            var gray=System.Windows.Media.Imaging.BitmapSource.Create(160,120,96,96,System.Windows.Media.PixelFormats.Bgr24,null,
                Enumerable.Repeat(level,160*120*3).ToArray(),480);
            return Pixels(Frame.Stabilize(gray))[0];
        }
        Check(Meter(0)==0 && Meter(174)==174 && Math.Abs(Meter(220)-Meter(155))<3,"exposure normalization under changing input");
        var dark=System.Windows.Media.Imaging.BitmapSource.Create(160,120,96,96,System.Windows.Media.PixelFormats.Bgr24,null,
            Enumerable.Repeat((byte)80,160*120*3).ToArray(),480);
        var once=Frame.Prepare(dark,true);
        Check(Pixels(once)[0]==96 && Pixels(Frame.Stabilize(once))[0]!=96 &&
            ReferenceEquals(once,Frame.Prepare(once,true,Frame.Correction)) &&
            ReferenceEquals(once,Frame.Prepare(dark,true,Frame.Raw,once)) &&
            ReferenceEquals(dark,Frame.Prepare(dark,false,Frame.Raw,once)),"meter at most once, including cached preview");
        foreach(var source in new[]{Frame.Correction,"unknown"})
        {
            bool rejected=false;
            try{Frame.Prepare(dark,source=="unknown",source);}
            catch(InvalidDataException){rejected=true;}
            Check(rejected,"do not mix incompatible preprocessing");
        }
        Check(DefectTypes.Spread(157).Order().SequenceEqual(Enumerable.Range(0,157)) &&
            DefectTypes.Spread(157).Take(4).Contains(156),"cover the end of long prints");
        Check(DefectTypes.Spread(0).Count()==0 && DefectTypes.Spread(1).Single()==0,"empty and single photo");
        Check(TimeLapse.SampleAllowance(.2,.2)==2 && TimeLapse.SampleAllowance(.2,.6)==13 &&
            TimeLapse.SampleAllowance(.2,.99)==24 && TimeLapse.SampleAllowance(.98,.98)==2,
            "reserve normal samples throughout the remaining job");
        var low=Pair(.04f,.09f);
        Check(Pair(0,0).Fuse().Risk==0 && Pair(1,1).Fuse().Risk==1 &&
            Pair(.02f,.96f).Fuse().Risk==Pair(.96f,.02f).Fuse().Risk,"dual agreement scale and symmetry");
        var riskTest=new Guard(new Recorder(),new(AutoPause:false));
        var mismatch=Pair(.96f,.04f,2);
        Check((mismatch with {NormalSupport=0}).Fuse().Risk==.96f &&
            (mismatch with {NormalSupport=0,OcclusionCheck=.01f,Kind="스파게티 의심"}).Fuse(Route.Light,1,5).Risk==.96f,
            "a new camera or an out-of-distribution defect retains the raw high score");
        Check(DefectTypes.NormalWeight(.94f,.94f)==1 && DefectTypes.NormalWeight(.85f,.94f)==0 &&
            Math.Abs(DefectTypes.NormalWeight(.91f,.94f)-.5f)<.001f,"continuous normal support without a cliff");
        var weak=(mismatch with {NormalSupport=.5f}).Fuse();
        Check(weak.Risk>mismatch.Fuse().Risk && weak.Risk<mismatch.Risk && !weak.KnownConflict,
            "partial support never becomes an automatic normal label");
        float prev=0;
        for(int i=1;i<=5;i++)
        {
            Check(riskTest.Sample(print,[mismatch],i*1000)==(i==5),"sustained solo keeps the original delay");
            var result=riskTest.Current!.Reading;
            Check(result.Risk>prev && result.Light==.96f && result.Standard==.04f &&
                (i!=1 || result.Risk<.3f) && (i!=5 || result.Risk==.96f),"raw values and temporal risk");
            prev=result.Risk;
        }
        var kin=low with {Evidence=Physical.Tracking,FollowsHead=true};
        var kinematic=new Guard(new Recorder(),new());
        var advisory=new Advisory();
        for(int i=1;i<=6;i++)
        {
            Check(!kinematic.Sample(print,[kin],i*1000) && kinematic.Current!.Reading.Risk==.5f,
                "unconfirmed co-motion raises only an advisory");
            Check((advisory.Observe(kin,i*1000)!=null)==(i==2),"co-motion must persist and obey cooldown");
        }
        Check(!kinematic.Sample(print,[kin with {Evidence=Physical.Carried}],7000) &&
            kinematic.Sample(print,[kin with {Evidence=Physical.Blob}],8000) &&
            kinematic.Current!.Reading.Risk==1 && kinematic.Current.Reading.Light==.04f,
            "physical confirmation reflected in risk even with weak networks");
        foreach(var solo in new[]{Pair(.9015f,.0361f,2),Pair(.12f,.94f,2)})
        {
            var familiar=solo with {KnownConflict=true};
            var rec=new Recorder();
            var guard=new Guard(rec,new());
            for(int i=1;i<=12;i++)
                Check(!guard.Sample(print,[familiar],1000*i) && guard.Count==0,"known disagreement cannot charge a solo pause");
            Check(await Act(guard)==Outcome.Ignored && rec.Sent==0,"no command on known disagreement");
            for(int i=1;i<=5;i++)
                Check(guard.Sample(print,[familiar,solo with {View=1}],12000+i*1000)==(i==5),"a different tile remains armed");
            Check(await Act(guard)==Outcome.Paused && rec.Sent==1,"other view can request pause");
            guard=new Guard(new Recorder(),new());
            for(int i=1;i<=7;i++)
                Check(guard.Sample(print,[familiar with {Pattern=Texture.Growing}],1000*i)==(i==7),"sustained new strands restore solo route");
            guard=new Guard(new Recorder(),new());
            Check(!guard.Sample(print,[familiar],1000) && !guard.Sample(print,[Pair(.95f,.92f,2)],2000)
                && guard.Sample(print,[Pair(.95f,.92f,2)],3000),"consensus overrides normal examples");
            guard=new Guard(new Recorder(),new());
            var carried=familiar with {Evidence=Physical.Carried};
            Check(!guard.Sample(print,[carried],1000) && guard.Sample(print,[carried],2000)
                && guard.Current!.Route==Route.Nozzle,"physical path independent of personal examples");
            var partial=solo with {NearNormal=true};
            guard=new Guard(new Recorder(),new());
            Check(!guard.Sample(print,[familiar],1000) && guard.Count==0,"a full normal match does not count");
            for(int i=1;i<=10;i++)
                Check(guard.Sample(print,[solo],(i+1)*1000)==(i==10),"occlusion during the same high streak gives a bounded review");
            guard=new Guard(new Recorder(),new());
            Check(!guard.Sample(print,[familiar],1000) && !guard.Sample(print,[low with {View=2}],2000),"low reading ends review");
            for(int i=1;i<=5;i++)
                Check(guard.Sample(print,[solo],(i+2)*1000)==(i==5),"a fresh unknown streak keeps the original threshold");
            guard=new Guard(new Recorder(),new());
            for(int i=1;i<=10;i++)
                Check(guard.Sample(print,[i==2?partial:i==4?solo with {Evidence=Physical.Tracking}:solo],i*1000)==(i==10),"one extra window per partial match");
            foreach(var stronger in new[]{solo with {ShiftHeld=true}, Pair(.96f,.76f,2), Pair(.78f,.92f,2)})
            {
                guard=new Guard(new Recorder(),new());
                for(int i=1;i<=5;i++)
                    Check(guard.Sample(print,[i==5?stronger:partial],i*1000)==(i==5 &&
                        (stronger.Light>.85f)==(solo.Light>.85f)),"unblock when evidence changes without mixing models");
            }
            var rising=solo.Light>.85f?Pair(.96f,.32f,2):Pair(.31f,.92f,2);
            guard=new Guard(new Recorder(),new());
            for(int i=1;i<=8;i++)
            {
                bool supported=i is 5 or 7 or 8;
                Check(guard.Sample(print,[supported?rising:partial],i*1000)==(i==8),
                    "one moderate spike cannot end review, two consecutive rises can");
            }
            guard=new Guard(new Recorder(),new());
            for(int i=1;i<=5;i++)
                Check(guard.Sample(print,[i<3?partial:partial with {Pattern=Texture.Growing}],i*1000)==(i==5),
                    "fresh sustained growth ends partial review");
            guard=new Guard(new Recorder(),new());
            for(int i=1;i<=5;i++)
                Check(guard.Sample(print,[partial,solo with {View=1}],i*1000)==(i==5),"partial review is tile-local");
            guard=new Guard(new Recorder(),new());
            Check(!guard.Sample(print,[partial],1000) && !guard.Sample(print,[carried],2000) &&
                guard.Sample(print,[carried],3000) && guard.Current!.Route==Route.Nozzle,"physical detection bypasses extra review");
        }
        foreach(var e in new[]{Physical.Carried,Physical.Blob,Physical.Displaced})
        {
            var strong=low with {Evidence=e};
            foreach(var off in new[]{false,true})
            {
                var rec=new Recorder();
                var g=new Guard(rec,new(Motion:!off));
                Check(!g.Sample(print,[strong],1000)&&!g.Sample(print,[strong],1000),"one frame cannot confirm motion");
                Check(!g.Sample(print,[strong],7000)&&!g.Sample(print,[low],8000),"drop evidence at gap or loss");
                Check(!g.Sample(print,[strong],9000)&&g.Sample(print,[strong],10000)!=off,"motion flag and final confirmation");
                Check(await Act(g)==(off?Outcome.Ignored:Outcome.Paused) && rec.Sent==(off?0:1),"one physical pause or disabled");
                Check(await Act(g)==Outcome.Ignored,"no second physical command");
            }
            foreach(var mode in new[]{"notify","camera","stale","switch","unsupported"})
            {
                var rec=new Recorder();var g=new Guard(rec,new(AutoPause:mode!="notify"));
                var j=mode=="camera"?NetworkPrinter.VideoOnly:print with {CanPause=mode!="unsupported"};
                if(mode=="switch")rec.Current=print with {File="different"};
                g.Sample(j,[strong],1000);
                Check(g.Sample(j,[strong],2000),"physical trigger can alert");
                var r=await g.Respond(j,()=>mode!="stale",default,()=>Task.CompletedTask);
                Check(r is Outcome.Changed or Outcome.Alert && rec.Sent==0,"preflight blocks "+mode);
            }
        }
        var mixed=new Guard(new Recorder(),new());
        Check(!mixed.Sample(print,[low with{Evidence=Physical.Carried}],1000) &&
            !mixed.Sample(print,[low with{Evidence=Physical.Displaced}],2000) &&
            !mixed.Sample(print,[low with{Evidence=Physical.Blob}],3000),"bed and nozzle do not combine");
        var idle=new Guard(new Recorder(),new());
        for(int i=1;i<15;i++)Check(!idle.Sample(print,[low with {Kind="내 사례 · 이탈·뭉침",Evidence=Physical.Tracking,ShiftHeld=true}],i*1000),"no pause from hints");
        byte[] Part(int dx,bool anchors)
        {
            var pixels=Enumerable.Repeat((byte)185,80*60).ToArray();
            var rng=new Random(991);
            if(anchors)for(int y=0;y<60;y++)pixels[y*80+3]=10;
            for(int y=18;y<39;y++)for(int x=20;x<43;x++)pixels[y*80+x+dx]=(byte)rng.Next(18,169);
            return pixels;
        }
        var tracker=new Movement();
        var bed=Enumerable.Repeat((byte)170,80*60).ToArray();
        var shadow=(byte[])bed.Clone();
        for(int y=3;y<13;y++)Array.Fill(shadow,(byte)32,y*80+30,20);
        tracker.Track(bed);
        tracker.Track(Enumerable.Repeat((byte)35,80*60).ToArray());
        Check(!tracker.Occluded,"global exposure jump is not a passing head");
        tracker.Track(bed);tracker.Track(shadow);
        Check(tracker.Occluded,"local broad shadow on a lit surface");
        tracker.Track(shadow);
        Check(!tracker.Occluded,"stationary dark part clears the temporal mask");
        tracker.Reset();
        var covered=Pair(.92f,.96f) with {OcclusionCheck=.03f};
        var visible=new Guard(new Recorder(),new());
        Check(!visible.Sample(print,[covered],1000) && visible.Current!.Reading.Risk<.75f &&
            visible.Sample(print,[covered],2000) && visible.Current!.Reading.Risk>=.9f,
            "focus disagreement cannot delay two strong confirmations");
        var close=Pair(.83f,.81f,-1) with {SurroundingRisk=.09f};
        var closeGuard=new Guard(new Recorder(),new());
        Check(!closeGuard.Sample(print,[close],1000) && closeGuard.Current!.Reading.Risk<.75f &&
            !closeGuard.Sample(print,[close],2000) && closeGuard.Sample(print,[close],3000) &&
            closeGuard.Current!.Reading.Risk>=.8f,"a familiar background cannot veto a persistent close-up");
        Check((close with {ShiftHeld=true}).Fuse().Risk>.8f &&
            (close with {Evidence=Physical.Blob}).Fuse().Risk>.8f,"physical signals bypass cross-view correction");
        foreach(bool fixedBed in new[]{false,true})
        {
            tracker.Reset();
            for(int i=0;i<6;i++)tracker.Track(Part(0,fixedBed));
            tracker.Track(Part(8,fixedBed));tracker.Track(Part(8,fixedBed));
            Check(!tracker.Displaced,"brief displacement remains advisory");
            tracker.Track(Part(8,fixedBed));tracker.Track(Part(8,fixedBed));
            Check(tracker.Displaced==fixedBed,"only a registered shift of a previously stable part");
            tracker.Reset();Check(!tracker.Displaced,"motion reset");
        }
        static byte[] Shape(int x,int width,bool anchors=true)
        {
            var g=Enumerable.Repeat((byte)180,320*240).ToArray();
            for(int y=42;y<100;y++)Array.Fill(g,(byte)26,y*320+x-32,64);
            for(int y=100;y<109;y++)Array.Fill(g,(byte)26,y*320+x-width/2,width);
            if(anchors)for(int y=155;y<200;y++)Array.Fill(g,(byte)36,y*320+34,14);
            return g;
        }
        foreach(var mode in new[]{"deform","rigid","pan","gap","blank"})
        {
            var detector=new NozzleWatch();Physical latest=Physical.None;
            for(int i=0;i<10;i++)
            {
                var p=Shape(142+i%2*18,mode=="rigid"?16:16+6*(i%3),mode!="pan");
                latest=detector.Track(mode=="blank"?new byte[320*240]:p,Region.Default,10000+i*(mode=="gap"?6000:1000));
            }
            Check((latest==Physical.Blob)==(mode=="deform"),"nozzle sequence "+mode);
            Check(detector.FollowsHead==(mode=="deform"),"rigid housing, pan and stale tracking cannot raise movement advisory");
            detector.Reset();Check(detector.Current==null,"forget tip");
        }
        Console.WriteLine("v1.6 physical tracking, low-score control, alert-only and stale preflight passed");
    }

    // Replay only local, app-produced MJPEG. No saved credentials, learned
    // examples, device discovery or physical printer transport are used.
    static async Task ReplayClips(string[] paths,Archive? prior=null)
    {
        using var light=new Vision(false);using var standard=new Vision(true);
        int index=0;
        var existing=prior==null?Array.Empty<(Archive Store,Incident Item)>():new[]{prior,prior.Training}
            .SelectMany(a=>a.List().Where(i=>i.Label!="").Select(i=>(Store:a,Item:i))).ToArray();
        var hashes=existing.Select(x=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(x.Store.PathOf(x.Item,".jpg"))))).ToHashSet();
        var profile=existing.GroupBy(x=>x.Item.Profile).OrderByDescending(g=>g.Count()).FirstOrDefault()?.Key??default;
        if(prior!=null)Check(profile!=default && existing.Length>0,"frozen archive");
        foreach(var path in paths)
        {
            if(new FileInfo(path).Length is <224 or >36*1024*1024)throw new InvalidDataException();
            var data=File.ReadAllBytes(path);
            int pos=data.AsSpan().IndexOf("movi"u8)+4,us=BitConverter.ToInt32(data,32);
            if(pos<4 || us is <10000 or >2000000 || !data.AsSpan().StartsWith("RIFF"u8))throw new InvalidDataException();
            var job=print with{Seconds=180,Layer=12};
            var rec=new Recorder{Current=job,After=job with{Status="pause"}};
            var settings=new Settings(Stabilize:true);var inspector=new Inspector(settings,light,standard,prior,profile);
            if(prior!=null)
            {
                var key=Path.GetFileName(path).Substring(5,8);
                Check(!existing.Any(x=>x.Item.Time.LocalDateTime.ToString("yyyyMMdd")==key),"whole recording day held out");
                var types=(DefectTypes)typeof(Inspector).GetField("types",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(inspector)!;
                for(int i=0;i<existing.Length;i++)types.Learn(prior,profile,settings.Box,standard,settings.Wide,true);
                Check(types.Count>1,"personal features initialized");
                Console.WriteLine($"holdout examples={types.Count}");
            }
            var guard=new Guard(rec,settings);var pace=new AnalysisPace();
            int n=0,seen=0;long due=0;float max=0;
            string reason="none";
            while(pos+8<=data.Length && data.AsSpan(pos,4).SequenceEqual("00dc"u8))
            {
                int len=BitConverter.ToInt32(data,pos+4);
                if(len is <4 or >2000000 || len>data.Length-pos-8 || n>=256)throw new InvalidDataException();
                long at=10000+(long)n++*us/1000;
                if(at>=due)
                {
                    if(prior!=null)Check(!hashes.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data.AsSpan(pos+8,len)))),"same frame leaked into evaluation");
                    var img=Frame.Decode(data.AsSpan(pos+8,len).ToArray());
                    var views=inspector.Check(img,job,at);seen++;
                    var peak=views.Max(r=>r.Risk);max=Math.Max(max,peak);
                    if(guard.Sample(job,views,at))
                    {
                        reason=$"{guard.Current!.Name} t={(at-10000)/1000.0:F1}s peak={peak:P1}";
                        Check(await guard.Respond(job,()=>true,default,()=>Task.CompletedTask)==Outcome.Paused && rec.Sent==1,"replay through pause acknowledgement");
                        break;
                    }
                    due=at+pace.Interval(views.Any(r=>r.Risk>=.75f||r.Moved||r.Evidence!=Physical.None||r.Pattern==Texture.Growing||r.Kind!=null));
                }
                pos+=8+len+len%2;
            }
            Check(seen>1,"clip decoded");
            Console.WriteLine($"clip {++index} samples={seen} highest={max:P1} mockPause={rec.Sent} reason={reason}");
        }
    }
}
