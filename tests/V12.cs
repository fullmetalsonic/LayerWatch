using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LayerWatch;

internal static partial class Program
{
    static Reading Pair(float light,float standard,int view=0)=>new(Math.Max(light,standard),light,standard,view<0,false,false,view);
    static async Task V12()
    {
        var cfg=new Settings();
        foreach(var item in new[]{
            (Pair(.85f,.01f),5,Route.Light),
            (Pair(.02f,.85f),5,Route.Standard),
            (Pair(.75f,.75f),3,Route.Together),
            (Pair(.90f,.90f),2,Route.Fast)})
        {
            var rec=new Recorder();
            var guard=new Guard(rec,cfg);
            var (reading,frames,route)=item;
            for(int i=1;i<=frames;i++)
                Check(guard.Sample(print,[reading],1000*i)==(i==frames),"exact route time");
            Check(guard.Current?.Route==route && guard.Count==frames,"correct route");
            Check(await Act(guard)==Outcome.Paused && rec.Sent==1 && await Act(guard)==Outcome.Ignored,"single pause per route");
        }
        var printer=new Recorder();
        var g=new Guard(printer,cfg);
        for(int i=1;i<=10;i++)
            Check(!g.Sample(print,[i%2==0?Pair(.97f,.1f):Pair(.1f,.96f)],i*1000),"no alternating OR");
        for(int i=11;i<=20;i++)
            Check(!g.Sample(print,[Pair(.8499f,.74f)],i*1000),"focus alone cannot pause");
        for(int i=21;i<=25;i++)
            Check(g.Sample(print,[Pair(.91f,.15f,1),Pair(.12f,.94f,2)],i*1000)==(i==25),"no cross-tile fast route");
        Check(printer.Sent==0,"sampling never sends commands");
        g=new Guard(printer,cfg);
        for(int i=1;i<=3;i++)
            Check(g.Sample(print,[Pair(.99f,.01f),Pair(.77f,.76f,-1)],1000*i)==(i==3),"even secondary view can trigger");
        g=new Guard(printer,cfg);
        Check(!g.Sample(print,[Pair(.92f,.93f)],1000) && !g.Sample(print,[Pair(.93f,.98f)],1000),"duplicate frame");
        Check(!g.Sample(print,[Pair(.99f,float.NaN)],2000) && g.Count==0,"invalid data");
        Check(!g.Sample(print,[Pair(.98f,.97f),Pair(.97f,.97f)],3000),"duplicate view");
        g.Sample(print,[Pair(.96f,.93f)],4000);
        Check(!g.Sample(print,[Pair(.96f,.91f)],10500) && g.Count==1,"stale pair reset");
        Check(!g.Sample(print with {File="new"},[Pair(.96f,.91f)],11500),"new job reset");
        g=new Guard(printer,cfg with {AutoPause=false});
        g.Sample(print,[Pair(.95f,.96f)],1000);
        Check(g.Sample(print,[Pair(.91f,.90f)],2000) && await Act(g)==Outcome.Alert && printer.Sent==0,"alert-only fast route");
        g=new Guard(printer,cfg with {Threshold=95});
        for(int i=1;i<=6;i++)Check(!g.Sample(print,[Pair(.92f,.94f)],i*1000),"user threshold respected");

        var same=Pair(.95f,.10f);
        byte[] key=Enumerable.Repeat((byte)80,432).ToArray();
        var changed=key.ToArray();Array.Fill(changed,(byte)190,0,30);
        Guard Reviewed(bool review=true)
        {
            var trial=new Guard(printer,cfg);
            trial.Observe(paused,1000);
            trial.Protection.Confirm("latest",paused,[same],key);
            Check(!trial.Protection.Mark("old",true),"unrelated tag ignored");
            if(review)Check(trial.Protection.Mark("latest",true),"marked latest");
            trial.Observe(paused,99000);
            Check(trial.Protection.Remaining(99000)==0,"waiting is not running");
            trial.Observe(print,100000);
            return trial;
        }
        g=Reviewed();
        Check(g.Protection.Remaining(100000)==60,"timer starts at resume");
        for(int i=0;i<60;i++)
            Check(!g.Sample(print,[same],100000+i*1000,key) && g.Count==0 && g.Suppressed,"repeat suppressed without charging");
        Check(!g.Protection.Mark("latest",true),"cannot extend");
        for(int i=0;i<5;i++)
            Check(g.Sample(print,[same],160000+i*1000,key)==(i==4),"full fresh streak after 60 seconds");
        g=Reviewed();
        for(int i=0;i<5;i++)Check(g.Sample(print,[same],101000+i*1000,changed)==(i==4),"changed scene protected normally");
        g=Reviewed();
        Check(!g.Sample(print,[Pair(.94f,.96f)],101000,key)&&g.Sample(print,[Pair(.94f,.96f)],102000,key),"new dual alarm overrides single waiver");
        g=Reviewed();
        for(int i=0;i<5;i++)Check(g.Sample(print,[same,Pair(.04f,.92f,-1)],101000+i*1000,key)==(i==4),"other region remains armed");
        g=Reviewed(false);
        Check(g.Protection.Remaining(101000)==0 && !g.Protection.Mark("latest",true),"late label not retroactive");
        g=Reviewed();
        Check(g.Protection.Mark("latest",false) && g.Protection.Remaining(102000)==0,"relabel cancels waiver");
        foreach(var next in new[]{print with{Seconds=2},print with{File="other"},print with{Progress=.01},print with{Status="cancel"},paused})
        {
            g=Reviewed();
            g.Observe(next,102000);
            Check(g.Protection.Remaining(103000)==0,"waiver cannot transfer");
        }
        Console.WriteLine("v1.2: all hybrid rules, mixed detections, job binding and 60-second false-positive protection passed");
    }
}
