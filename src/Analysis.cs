using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;

namespace LayerWatch;

internal record Region(double X,double Y,double W,double H)
{
    public static readonly Region Default=new(.18,.26,.64,.65);
    public bool Valid=>X>=0 && Y>=0 && W>=.15 && H>=.15 && X+W<=1.000001 && Y+H<=1.000001;
    public Int32Rect Pixels(int w,int h)
    {
        int x=(int)(w*X),y=(int)(h*Y);
        return new(x,y,Math.Min(w-x,(int)(w*W)),Math.Min(h-y,(int)(h*H)));
    }
}

internal record Reading(float Risk,float? Light,float? Standard,bool Focused,bool Moved,bool Early,int View=0,string? Reason=null,Texture? Pattern=null,bool ShiftHeld=false,string? Kind=null,Physical Evidence=Physical.None)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Signals=>string.Join(" · ",System.Linq.Enumerable.Where(new[]{
        Evidence switch { Physical.Carried=>"노즐과 동반 이동",Physical.Blob=>"노즐 아래 뭉침",Physical.Displaced=>"출력물 위치 이탈",Physical.Tracking=>"노즐 아래 추적 중",_=>ShiftHeld?"위치 변화 지속":Moved?"이동 의심":""},
        Pattern switch {Texture.Repeating=>"규칙 반복",Texture.Growing=>"불규칙 선 증가",Texture.Pending=>"패턴 확인 중",Texture.Unknown=>"반복 미확인",_=>""},
        Kind??""},t=>t.Length!=0));
    [System.Text.Json.Serialization.JsonIgnore]
    public string Detail => string.Join("   ",new[]{
        Light.HasValue?$"L {Light*100:0}%":"",
        Standard.HasValue?$"S {Standard*100:0}%":"",
        Focused?"확대":View>0?$"영역 {View}":"기본",Early?"초반":""}).Trim();
}

internal sealed class Inspector(Settings options,Vision primary,Vision? secondary,Archive? archive=null,Guid profile=default)
{
    readonly Movement tracker=new();
    readonly NozzleWatch nozzle=new();
    readonly PatternScan patterns=new();
    readonly Vision descriptor=secondary?.Standard==true?secondary:primary;
    readonly DefectTypes types=new(secondary?.Standard==true || primary.Standard);
    internal static BitmapSource Crop(BitmapSource image,Region box)
    {
        var area=box.Pixels(image.PixelWidth,image.PixelHeight);
        int stride=area.Width*3;
        var data=new byte[stride*area.Height];
        image.CopyPixels(area,data,stride,0);
        return BitmapSource.Create(area.Width,area.Height,96,96,System.Windows.Media.PixelFormats.Bgr24,null,data,stride);
    }
    public int ExampleCount=>types.Count;
    public void Reset(){tracker.Reset();patterns.Reset();nozzle.Reset();}

    void Evaluate(BitmapSource image,bool zoom,bool early,List<Reading> output)
    {
        bool wide=options.Wide && !zoom;
        string? hint=null;
        void Describe(float[] x)=>hint=types.Classify(x,early,nozzle.Current!=null);
        var a=primary.Scores(image,wide,zoom && primary==descriptor?Describe:null);
        var b=secondary?.Scores(image,wide,zoom && secondary==descriptor?Describe:null);
        if(hint!=null)
            for(int i=0;i<output.Count;i++)output[i]=output[i] with {Kind=hint};
        for(int i=0;i<a.Length;i++)
        {
            float? other=b?[i];
            int view=zoom?-1:a.Length==1?0:i+1;
            output.Add(new(Math.Max(a[i],other??0),options.Standard?other:a[i],
                options.Standard?a[i]:other,zoom,false,early,view,Pattern:options.Pattern?
                patterns.For(zoom?options.Box:new(0,0,1,1),options.Box,i,a.Length):null,Kind:hint));
        }
    }

    public Reading[] Check(BitmapSource image,Job job,long at=0)
    {
        bool early=options.Initial(job);
        var views=new List<Reading>();
        if(options.Pattern)patterns.Push(image);
        var evidence=options.Motion && job.Analyzable?
            nozzle.Check(image,options.Box,at==0?Environment.TickCount64:at):Physical.None;
        Evaluate(image,false,early,views);
        if(options.Focus || options.Motion)
        {
            // CroppedBitmap.Freeze recursively touches the camera thread's JPEG
            // decoder. Keep this worker's ROI independent of the WPF source chain.
            var region=Crop(image,options.Box);
            if(options.Focus)
            {
                if(archive!=null)
                {
                    try {types.Learn(archive,profile,options.Box,descriptor);}
                    catch(Exception e) when(e is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or FormatException or NotSupportedException){}
                }
                Evaluate(region,true,early,views);
            }
            if(options.Motion && job.Analyzable)
            {
                bool moved=tracker.Check(region);
                if(tracker.Displaced)evidence=Physical.Displaced;
                for(int i=0;i<views.Count;i++)views[i]=views[i] with {
                    Moved=moved,ShiftHeld=tracker.Persistent,Evidence=evidence};
            }
            else if(!job.Analyzable)Reset();
        }
        // A growing tangle on an adjacent crop has priority over a benign
        // texture. Never present a normal match alongside a physical warning.
        bool growth=views.Exists(v=>v.Pattern==Texture.Growing);
        bool risk=growth || views.Exists(v=>v.Moved || v.Evidence>=Physical.Carried || v.Risk>=options.Threshold/100f);
        for(int i=0;i<views.Count;i++)
        {
            var v=views[i];
            if(risk && v.Kind=="내 정상 사례 유사")v=v with {Kind=null};
            if(growth && v.Pattern==Texture.Repeating)v=v with {Pattern=Texture.Unknown};
            views[i]=v;
        }
        return views.ToArray();
    }
}

// Look for textured blocks translating together. An exposure jump,
// a moving tool head or camera vibration must never request a pause on its own.
internal sealed class Movement
{
    const int W=80,H=60;
    byte[]? last,baseline;
    (int x,int y)? candidate;
    public bool Persistent {get;private set;}
    readonly Queue<byte[]> recent=new();
    byte[]? reference;
    (int x,int y) translation;
    int holds;
    public bool Displaced=>holds>=3;
    public void Reset(){last=baseline=reference=null;candidate=null;Persistent=false;recent.Clear();holds=0;}
    public bool Check(BitmapSource region)
    {
        int w=region.PixelWidth,h=region.PixelHeight;
        var pixels=new byte[w*h*3];
        region.CopyPixels(pixels,w*3,0);
        var gray=new byte[W*H];
        for(int y=0;y<H;y++)
        for(int x=0;x<W;x++)
        {
            int i=((y*h/H)*w+x*w/W)*3;
            gray[y*W+x]=(byte)((pixels[i]+2*pixels[i+1]+pixels[i+2])/4);
        }
        return Track(gray);
    }
    internal bool Track(byte[] gray)
    {
        if(reference!=null)
        {
            if(Registered(reference,gray,translation))holds++;
            else {reference=null;holds=0;}
        }
        if(recent.Count==5)
        {
            var anchor=recent.Dequeue();
            if(reference==null && last!=null && Find(last,gray) is {} delta &&
                Registered(anchor,gray,delta) && recent.All(f=>Unchanged(anchor,f)))
            {
                reference=anchor;translation=delta;holds=1;
            }
        }
        recent.Enqueue(gray);
        var prev=last;
        last=gray;
        Persistent=false;
        if(prev==null)return false;
        if(baseline!=null && candidate is {} first && Find(baseline,gray) is {} again &&
            Math.Abs(again.x-first.x)<=1 && Math.Abs(again.y-first.y)<=1)
        {
            Persistent=true;
            baseline=null;candidate=null;
            return true;
        }
        candidate=Find(prev,gray);
        baseline=candidate!=null?prev:null;
        return candidate!=null;
    }
    // A free part can slide without following the nozzle. Require a stable
    // before-view, a translated textured patch, an exposed old footprint and
    // stationary landmarks around it. A global pan must fail registration.
    static bool Unchanged(byte[] a,byte[] b)
    {
        int changed=0;
        for(int i=0;i<a.Length;i++)if(Math.Abs(a[i]-b[i])>24)changed++;
        return changed<a.Length/50;
    }
    static bool Registered(byte[] a,byte[] b,(int x,int y) d)
    {
        if(Math.Abs(d.x)+Math.Abs(d.y)<4)return false;
        int shift=d.y*W+d.x;
        int moved=0,still=0,cleared=0,filled=0,other=0;
        int left=W,right=0,top=H,bottom=0;
        for(int y=2;y<H-2;y++)
        for(int x=2;x<W-2;x++)
        {
            int i=y*W+x;
            bool edge=Math.Abs(a[i]-a[i-1])+Math.Abs(a[i]-a[i-W])>52;
            int diff=Math.Abs(a[i]-b[i]);
            if(diff<32)continue;
            bool source=x+d.x>=0 && x+d.x<W && y+d.y>=0 && y+d.y<H && Math.Abs(a[i]-b[i+shift])<14;
            bool dest=x-d.x>=0 && x-d.x<W && y-d.y>=0 && y-d.y<H && Math.Abs(b[i]-a[i-shift])<14;
            if(!source && !dest)other++;
            if(source && edge)
            {
                moved++;left=Math.Min(x,left);right=Math.Max(x,right);top=Math.Min(y,top);bottom=Math.Max(y,bottom);
            }
            if(source && Math.Abs(b[i]-b[i-1])+Math.Abs(b[i]-b[i-W])<12)cleared++;
            if(dest && Math.Abs(a[i]-a[i-1])+Math.Abs(a[i]-a[i-W])<12)filled++;
        }
        if(moved<45 || other>100 || cleared<32 || filled<32 ||
           right-left<7 || bottom-top<6 || right-left>=W*.68 || bottom-top>=H*.7 || top<=5)return false;
        // Count only landmarks outside both the old and the new footprint.
        for(int y=2;y<H-2;y++)
        for(int x=2;x<W-2;x++)
        {
            if(x>=left+Math.Min(0,d.x)-2 && x<=right+Math.Max(0,d.x)+2 &&
               y>=top+Math.Min(0,d.y)-2 && y<=bottom+Math.Max(0,d.y)+2)continue;
            int i=y*W+x;
            if(Math.Abs(a[i]-a[i-1])+Math.Abs(a[i]-a[i-W])>52 && Math.Abs(a[i]-b[i])<14 &&
               Math.Abs(a[i-1]-b[i-1])<14 && Math.Abs(a[i-W]-b[i-W])<14)still++;
        }
        return still>=40;
    }
    internal static bool Shifted(byte[] prev,byte[] now)=>Find(prev,now)!=null;
    static (int x,int y)? Find(byte[] prev,byte[] now)
    {
        int changed=0,offset=0;
        for(int i=0;i<prev.Length;i++)offset+=now[i]-prev[i];
        offset/=prev.Length;
        for(int i=0;i<prev.Length;i++) if(Math.Abs(now[i]-prev[i]-offset)>22)changed++;
        if(changed<70 || changed>prev.Length*.55 || Math.Abs(offset)>30)return null;
        var votes=new int[25,25];
        for(int y=6;y<=H-14;y+=8)
        for(int x=6;x<=W-14;x+=8)
        {
            int center=y*W+x,min=255,max=0;
            int Difference(int shift)
            {
                int sum=0;
                for(int j=0;j<8;j++)
                for(int k=0;k<8;k++)
                {
                    int i=center+j*W+k;
                    int v=prev[i];
                    if(shift==0){min=Math.Min(min,v);max=Math.Max(max,v);}
                    sum+=Math.Abs(now[i+shift]-v-offset);
                }
                return sum;
            }
            int baseline=Difference(0);
            if(max-min<42 || baseline<64*14)continue;
            int bx=0,by=0,best=baseline;
            for(int dy=Math.Max(-12,-y);dy<=Math.Min(12,H-8-y);dy++)
            for(int dx=Math.Max(-12,-x);dx<=Math.Min(12,W-8-x);dx++)
            {
                if(dx==0 && dy==0)continue;
                int cost=Difference(dy*W+dx);
                if(cost<best){best=cost;bx=dx;by=dy;}
            }
            if(best>baseline*.48 || best>64*19 || Math.Abs(bx)+Math.Abs(by)<2)continue;
            if(++votes[by+12,bx+12]>=3)return (bx,by);
        }
        return null;
    }
}
