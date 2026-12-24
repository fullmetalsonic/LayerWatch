using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media.Imaging;

namespace LayerWatch;

internal enum Physical { None, Tracking, Carried, Blob, Displaced }

// Find the narrow, high-contrast material below a broader tool head. The
// camera must see both sides of it. Missing evidence never counts as motion.
internal sealed class NozzleWatch
{
    const int W=320,H=240;
    internal readonly record struct Tip(int X,int Y,int Width,int Depth,int Head)
    {
        // Positions are in the same normalized 320×240 image used by Locate.
        internal bool Inside(Region region,int w,int h,int view)
        {
            int x=X*w/W,y=Y*h/H;
            bool Contains(System.Windows.Int32Rect r)=>x>=r.X && x<r.X+r.Width && y>=r.Y && y<r.Y+r.Height;
            return Contains(region.Pixels(w,h)) && (view is -1 or 0 ||
                view>0 && view<=Vision.TileCount(w,h) && Contains(Vision.Tile(w,h,view-1)));
        }
        internal bool Continues(Tip before)=>Math.Abs(Y-before.Y)<=5 && Math.Abs(X-before.X)<=32 &&
            Math.Abs((X-before.X)-(Head-before.Head))<=8;
    }
    readonly Queue<(long At,Tip Tip)> history=new();
    byte[]? previous;
    long last;
    internal Tip? Current {get;private set;}
    internal bool FollowsHead {get;private set;}
    public void Reset(){history.Clear();previous=null;Current=null;last=0;FollowsHead=false;continuous=direction=0;prior=null;}

    static Tip? Locate(byte[] a,Region area)
    {
        var box=area.Pixels(W,H);
        int start=Math.Max(30,box.X),end=Math.Min(W-30,box.X+box.Width);
        int top=Math.Max(20,box.Y),bottom=Math.Min(H-30,box.Y+box.Height);
        int Mean(int at,int count)
        {
            int sum=0;
            for(int i=0;i<count;i++)sum+=a[at+i];
            return sum/count;
        }
        int best=0;
        Tip? result=null;
        for(int y=top;y<bottom;y++)
        {
            int row=y*W;
            for(int x=start;x<end;x++)
            {
                if(a[row+x]>=64 || a[row+x-1]<64)continue;
                int l=x;
                while(x<end && a[row+x]<64)x++;
                int width=x-l,cx=l+width/2;
                if(width is <9 or >34 || cx<48 || cx>=W-48)continue;
                int center=Mean(row+l,width);
                int flank=Math.Min(Mean(row+l-5,5),Mean(row+x,5));
                if(flank<92 || flank-center<55 || center>52)continue;
                // Both edges must stay distinct below the housing. Shadows
                // extending across the plate do not constitute a protrusion.
                int depth=1;
                for(;depth<15;depth++)
                {
                    int line=row+depth*W;
                    if(Mean(line+cx-4,8)>center+20 ||
                        Math.Min(Mean(line+l-7,5),Mean(line+x+2,5))<center+45)break;
                }
                if(depth<3 || Mean(row+W*24+cx-6,12)<center+40)continue;
                int upper=row-7*W;
                if(Mean(upper+cx-15,30)>center+38 || Mean(upper+cx-3,6)>center+32)continue;
                int left=cx,right=cx;
                while(left>cx-46 && a[upper+left]<90)left--;
                while(right<cx+46 && a[upper+right]<90)right++;
                if(right-left<width+13 || right-left>88 || left>l-3 || right<x+3)continue;
                int score=depth*32+flank-center;
                if(score>best){result=new(cx,y,width,depth,(left+right)/2);best=score;}
            }
        }
        return result;
    }

    // Only attach training coordinates to a continuous, unambiguous track.
    // A lost tip breaks this window even if the older motion history is retained.
    int continuous;
    Tip? prior;
    int direction;
    internal Target? TargetFor(BitmapSource input,Region box,int layer)
    {
        if(continuous<3 || Current is not {} tip || !tip.Inside(box,input.PixelWidth,input.PixelHeight,0))return null;
        if(Locate(Gray(input),box) is not {} measured || Math.Abs(measured.X-tip.X)>3 || Math.Abs(measured.Y-tip.Y)>3)return null;
        return new(measured,direction,input.PixelWidth,input.PixelHeight,layer,box);
    }
    static byte[] Gray(BitmapSource image)
    {
        int w=image.PixelWidth,h=image.PixelHeight;
        var pixels=new byte[w*h*3];image.CopyPixels(pixels,w*3,0);
        var gray=new byte[W*H];
        for(int y=0;y<H;y++)
        for(int x=0;x<W;x++)
        {
            int i=((y*h/H)*w+x*w/W)*3;
            gray[y*W+x]=(byte)((pixels[i]+2*pixels[i+1]+pixels[i+2])/4);
        }
        return gray;
    }
    public Physical Check(BitmapSource image,Region area,long at)
    {
        long gap=at-last;
        var result=Track(Gray(image),area,at);
        direction=0;
        if(result!=Physical.None && Current is {} tip)
        {
            if(prior is {} p && gap is >0 and <2600 && tip.Continues(p))
            {
                continuous++;
                if(Math.Abs(tip.X-p.X)>=4 && Math.Sign(tip.X-p.X)==Math.Sign(tip.Head-p.Head))
                    direction=Math.Sign(tip.X-p.X);
            }
            else continuous=1;
            prior=tip;
        }
        else {continuous=0;prior=null;}
        return result;
    }

    internal Physical Track(byte[] gray,Region area,long at)
    {
        FollowsHead=false;
        if(at<=last || at-last>5500)Reset();
        last=at;
        var old=previous;previous=gray;
        var tip=Current=Locate(gray,area);
        while(history.Count>0 && at-history.Peek().At>24000)history.Dequeue();
        if(tip is not {} t)return Physical.None;
        if(history.Count>0)
        {
            var before=history.Last();
            if(at-before.At>5500 || Math.Abs(t.Y-before.Tip.Y)>8 || Math.Abs(t.X-before.Tip.X)>48)
                history.Clear();
        }
        if(old!=null && !Stable(old,gray,t)){history.Clear();return Physical.None;}
        history.Enqueue((at,t));
        if(history.Count<6 || at-history.Peek().At<6000)return Physical.Tracking;
        int shifts=0,turns=0,direction=0,travel=0;
        var origin=history.Peek().Tip;
        int minWidth=t.Width,maxWidth=t.Width,minOffset=t.X-t.Head,maxOffset=minOffset;
        long latestMove=0;
        foreach(var (time,p) in history)
        {
            int dx=p.X-origin.X,dh=p.Head-origin.Head;
            minWidth=Math.Min(minWidth,p.Width);maxWidth=Math.Max(maxWidth,p.Width);
            minOffset=Math.Min(minOffset,p.X-p.Head);maxOffset=Math.Max(maxOffset,p.X-p.Head);
            if(Math.Abs(dx)<6)continue;
            origin=p;
            if(Math.Sign(dh)!=Math.Sign(dx) || Math.Abs(dh)<4 || Math.Abs(dx-dh)>8)continue;
            latestMove=time;shifts++;travel+=Math.Abs(dx);
            if(direction!=0 && direction!=Math.Sign(dx))turns++;
            direction=Math.Sign(dx);
        }
        // A rigid nozzle keeps the same position and width relative to its
        // housing. Demand repeated reversals AND deformation below it.
        if(shifts<4 || turns<2 || travel<36 || at-latestMove>4500)return Physical.Tracking;
        // Co-motion alone can still be a rigid nozzle or its shadow. Expose
        // it for inspection without arming the deformation/pause route.
        FollowsHead=maxWidth-minWidth>=2 || maxOffset-minOffset>=3;
        if(maxWidth-minWidth<4 && maxOffset-minOffset<5)return Physical.Tracking;
        return t.Depth>=6?Physical.Blob:Physical.Carried;
    }
    static bool Stable(byte[] a,byte[] b,Tip t)
    {
        int held=0,edges=0;
        for(int y=H/2;y<H-4;y+=3)
        for(int x=3;x<W-4;x+=3)
        {
            if(Math.Abs(x-t.X)<66 && Math.Abs(y-t.Y)<48)continue;
            int k=y*W+x;
            int dx=a[k+2]-a[k-2],dy=a[k+2*W]-a[k-2*W];
            if(Math.Abs(dx)+Math.Abs(dy)<58)continue;
            edges++;
            if((b[k+2]-b[k-2])*dx+(b[k+2*W]-b[k-2*W])*dy>(dx*dx+dy*dy)*.45)held++;
        }
        return held>=12 && held>=edges*.65;
    }
}
