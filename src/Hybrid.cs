using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Imaging;

namespace LayerWatch;

internal enum Route { None, Light, Standard, Together, Fast, Selected, Nozzle, Displaced }
internal record Decision(Reading Reading,Route Route,int Count,int Required)
{
    public bool Triggered=>Count>=Required && Route!=Route.None;
    public string Name=>Route switch
    {
        Route.Light=>"Light 지속",Route.Standard=>"Standard 지속",Route.Together=>"동시 감지",
        Route.Nozzle=>Reading.Evidence==Physical.Blob?"노즐 뭉침":"노즐 동반 이탈",Route.Displaced=>"베드 이탈",
        Route.Fast=>"동시 고위험",Route.Selected=>"단일 모델",_=>"집중 관찰"
    };
    public string Reason=>$"{Name} · {Count}회 연속";
    internal bool BetterThan(Decision? other)
    {
        if(other==null)return true;
        if(Triggered!=other.Triggered)return Triggered;
        int compare=Count*other.Required-other.Count*Required;
        if(compare!=0)return compare>0;
        if(Route!=other.Route)return Route>other.Route;
        return Reading.Risk>other.Reading.Risk;
    }
}

internal sealed class Hybrid(Settings settings)
{
    // A tile can contribute once to each rule per camera frame. Activity in
    // another tile, or the other network, never completes this tile's streak.
    sealed class Counters
    {
        public int Light,Standard,Both,Fast,Selected,Nozzle,Displaced,Growth,Support;
        public bool ReviewLight,ReviewStandard;
    }
    readonly Dictionary<int,Counters> streaks=new();
    public void Clear()=>streaks.Clear();
    public Decision? Next(Reading[] views,Func<Reading,bool> suppress)
    {
        Decision? best=null;
        foreach(var key in streaks.Keys)
            if(!views.Any(r=>r.View==key))streaks.Remove(key);
        foreach(var view in views)
        {
            if(!streaks.TryGetValue(view.View,out var c))streaks[view.View]=c=new();
            var current=new Decision(view.Fuse(),Route.None,0,settings.Required);
            void Track(ref int counter,bool high,int target,Route route)
            {
                counter=high?counter+1:0;
                if(counter==0)return;
                var candidate=new Decision(view.Fuse(route,counter,target),route,counter,target);
                if(candidate.BetterThan(current))current=candidate;
            }
            if(settings.Motion)
            {
                Track(ref c.Nozzle,view.Evidence is Physical.Carried or Physical.Blob,2,Route.Nozzle);
                Track(ref c.Displaced,view.Evidence==Physical.Displaced,2,Route.Displaced);
            }
            if(suppress(view))streaks.Remove(view.View);
            else if(settings.Dual)
            {
                float low=Math.Min(view.Light!.Value,view.Standard!.Value);
                int solo=settings.SoloRequired;
                if(settings.Pattern && view.Pattern==Texture.Repeating && !view.Moved && !view.Early)
                    solo+=3;
                c.Growth=view.Pattern==Texture.Growing?c.Growth+1:0;
                c.Support=low>=.25f?c.Support+1:0;
                bool allowSolo=!view.KnownConflict || c.Growth>=3;
                void Solo(ref int count,ref bool review,float? score,Route route)
                {
                    bool high=score>=settings.SoloLevel/100f;
                    // A single subthreshold spike in the other network must
                    // not turn previously disputed frames into a pause.
                    review=high && c.Support<2 && low<settings.Threshold/100f && c.Growth<3 &&
                        !view.ShiftHeld && view.Evidence<Physical.Carried &&
                        (review || view.NearNormal || view.KnownConflict);
                    // At most one extra confirmation window per disputed streak.
                    int target=review?Math.Max(solo,settings.SoloRequired*2):solo;
                    Track(ref count,allowSolo && high,target,route);
                }
                Solo(ref c.Light,ref c.ReviewLight,view.Light,Route.Light);
                Solo(ref c.Standard,ref c.ReviewStandard,view.Standard,Route.Standard);
                Track(ref c.Both,low>=settings.Threshold/100f,settings.Required,Route.Together);
                Track(ref c.Fast,low>=settings.FastLevel/100f,2,Route.Fast);
            }
            else Track(ref c.Selected,view.Risk>=settings.Threshold/100f,settings.Required,Route.Selected);
            if(current.BetterThan(best))best=current;
        }
        return best;
    }
}

// A resume waiver only exists in this live session. Neither old records nor
// unconfirmed pause requests can arm it. No print name or fingerprint is stored on disk.
internal sealed class RepeatProtection(Settings settings)
{
    readonly object gate=new();
    string? id;
    Job? reference;
    Reading[] views=[];
    byte[] scene=[];
    bool accepted;
    long until;
    public string? PendingId { get {lock(gate)return until==0?id:null;} }
    public bool Marked {get {lock(gate)return accepted && until==0;}}
    public int Remaining(long now){lock(gate)return (int)Math.Max(0,(until-now+999)/1000);}

    public void Confirm(string incident,Job job,Reading[] readings,byte[] fingerprint)
    {
        lock(gate)
        {
            id=incident;reference=job;views=readings;scene=fingerprint;
            accepted=false;until=0;
        }
    }
    public bool Mark(string incident,bool normal)
    {
        lock(gate)
        {
            if(incident!=id)return false;
            if(until!=0 && normal)return false;
            accepted=normal;
            if(!normal && until!=0)Clear();
            return true;
        }
    }
    public void Clear()
    {
        lock(gate){id=null;reference=null;views=[];scene=[];accepted=false;until=0;}
    }
    public void Observe(Job job,long now)
    {
        lock(gate)
        {
            if(reference==null)return;
            if(job.Ended || !job.Continues(reference) || (until!=0 && (now>=until || !job.Running)))
            {Clear();return;}
            reference=job;
            if(job.Running && until==0)
            {
                if(!accepted){Clear();return;}
                until=now+60000;
            }
            else if(!job.Running && !job.Paused && job.Status is not ("heating" or "busy" or "resuming")) Clear();
        }
    }
    public bool Same(Reading now,byte[]? fingerprint,long at)
    {
        lock(gate)
        {
            if(now.Evidence>=Physical.Carried || now.Moved || now.Pattern==Texture.Growing || until==0 || at>=until || fingerprint==null)return false;
            var old=views.FirstOrDefault(r=>r.View==now.View);
            if(old==null || !Similar(scene,fingerprint))return false;
            int Mask(Reading r)
            {
                float threshold=settings.Threshold/100f;
                return (r.Light>=threshold?1:0)|(r.Standard>=threshold?2:0);
            }
            if(Mask(now)==0 || Mask(now)!=Mask(old))return false;
            bool Fast(Reading r)=>r.Light>=settings.FastLevel/100f && r.Standard>=settings.FastLevel/100f;
            return !Fast(now) || Fast(old);
        }
    }

    // Coarse luminance comparison tolerates isolated nozzle motion. A change
    // over several neighbouring cells or throughout the view invalidates a match.
    public static byte[] Fingerprint(BitmapSource image)
    {
        int w=image.PixelWidth,h=image.PixelHeight;
        var bgr=new byte[w*h*3];
        image.CopyPixels(bgr,w*3,0);
        var key=new byte[24*18];
        for(int y=0;y<18;y++)
        for(int x=0;x<24;x++)
        {
            int sum=0;
            for(int j=0;j<4;j++)
            for(int i=0;i<4;i++)
            {
                int offset=(((y*8+j*2+1)*h/144)*w+(x*8+i*2+1)*w/192)*3;
                sum+=bgr[offset]+2*bgr[offset+1]+bgr[offset+2];
            }
            key[y*24+x]=(byte)(sum/64);
        }
        return key;
    }
    internal static bool Similar(byte[] a,byte[] b)
    {
        if(a.Length!=432 || b.Length!=432)return false;
        int diff=0,large=0;
        for(int i=0;i<a.Length;i++)
        {
            int d=Math.Abs(a[i]-b[i]);diff+=d;
            if(d>28 && ++large>12)return false;
        }
        return diff<=a.Length*7;
    }
}
