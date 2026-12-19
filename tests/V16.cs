using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LayerWatch;

internal static partial class Program
{
    static async Task V16()
    {
        Check(DefectTypes.Spread(157).Order().SequenceEqual(Enumerable.Range(0,157)) &&
            DefectTypes.Spread(157).Take(4).Contains(156),"cover the end of long prints");
        Check(DefectTypes.Spread(0).Count()==0 && DefectTypes.Spread(1).Single()==0,"empty and single photo");
        var low=Pair(.04f,.09f);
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
            detector.Reset();Check(detector.Current==null,"forget tip");
        }
        Console.WriteLine("v1.6 physical tracking, low-score control, alert-only and stale preflight passed");
    }

    // Replay only local, app-produced MJPEG. No saved credentials, learned
    // examples, device discovery or physical printer transport are used.
    static async Task ReplayClips(string[] paths)
    {
        using var light=new Vision(false);using var standard=new Vision(true);
        int index=0;
        foreach(var path in paths)
        {
            if(new FileInfo(path).Length is <224 or >36*1024*1024)throw new InvalidDataException();
            var data=File.ReadAllBytes(path);
            int pos=data.AsSpan().IndexOf("movi"u8)+4,us=BitConverter.ToInt32(data,32);
            if(pos<4 || us is <10000 or >2000000 || !data.AsSpan().StartsWith("RIFF"u8))throw new InvalidDataException();
            var job=print with{Seconds=180,Layer=12};
            var rec=new Recorder{Current=job,After=job with{Status="pause"}};
            var settings=new Settings();var inspector=new Inspector(settings,light,standard);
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
