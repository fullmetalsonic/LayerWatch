using System;
using System.Collections.Generic;
using System.Windows.Media.Imaging;

namespace LayerWatch;

internal enum Texture { Pending, Unknown, Repeating, Growing }

// Spatial autocorrelation of signed edges, followed by temporal checks.
// One grid per frame. Each inference crop votes only on its own cells.
internal sealed class PatternScan
{
    const int W=48,H=36;
    readonly record struct Edge(int X,int Y)
    {
        public int Power=>X*X+Y*Y;
        public int Dot(Edge other)=>X*other.X+Y*other.Y;
    }
    readonly record struct Cell(int X,int Y,int Dx,int Dy,int Stable,bool Added,bool Growth,bool Changed);
    readonly List<Cell> cells=[];
    Edge[]? previous;
    bool[]? newEdges;
    readonly Queue<Edge[]> recent=new();
    int width,height,frames;
    public void Reset(){previous=null;newEdges=null;recent.Clear();frames=0;cells.Clear();}

    public void Push(BitmapSource image)
    {
        int w=image.PixelWidth,h=image.PixelHeight;
        double ratio=Math.Min(1,512.0/Math.Max(w,h));
        int sw=(int)(w*ratio),sh=(int)(h*ratio);
        if(sw!=width || sh!=height)Reset();
        width=sw;height=sh;
        var pixels=new byte[w*h*3];
        image.CopyPixels(pixels,w*3,0);
        var gray=new byte[sw*sh];
        for(int y=0;y<sh;y++)
        for(int x=0;x<sw;x++)
        {
            int i=((y*h/sh)*w+x*w/sw)*3;
            int Value(int j)=>pixels[j]+2*pixels[j+1]+pixels[j+2];
            gray[y*sw+x]=(byte)(ratio>.75?Value(i)/4:
                (Value(i)+Value(i+3)+Value(i+w*3)+Value(i+w*3+3))/16);
        }
        var edges=new Edge[gray.Length];
        for(int y=1;y<sh-1;y++)
        for(int i=y*sw+1;i<(y+1)*sw-1;i++)
        {
            int gx=gray[i+1]-gray[i-1],gy=gray[i+sw]-gray[i-sw];
            if(gx*gx+gy*gy>=18*18)edges[i]=new(Math.Clamp(gx,-64,64),Math.Clamp(gy,-64,64));
        }
        var additions=new bool[edges.Length];
        if(previous!=null)
            for(int i=0;i<edges.Length;i++)
            {
                var e=edges[i];var p=previous[i];
                additions[i]=e.Power>=900 && (p.Power==0 || 2*e.Dot(p)<Math.Min(e.Power,p.Power));
            }
        int n=0;
        for(int y=1;y+H<sh;y+=H/2)
        for(int x=1;x+W<sw;x+=W/2)
        {
            var old=previous==null?default:cells[n];
            var next=Measure(edges,additions,x,y,old);
            if(previous==null)cells.Add(next);else cells[n]=next;
            n++;
        }
        // A print head may temporarily hide texture and reveal it in stages.
        // Reappearing edges already seen at this position are not new filament.
        if(previous!=null)
        {
            recent.Enqueue(previous);
            if(recent.Count>4)recent.Dequeue();
        }
        previous=edges;newEdges=additions;
        frames++;
    }

    Cell Measure(Edge[] edges,bool[] additions,int left,int top,Cell old)
    {
        int count=0,added=0,lost=0,priorAdded=0,retained=0,xx=0,yy=0,xy=0,ax=0,ay=0,axy=0;
        for(int y=top;y<top+H;y++)
        for(int i=y*width+left;i<y*width+left+W;i++)
        {
            var e=edges[i];
            if(e.Power!=0){count++;xx+=e.X*e.X;yy+=e.Y*e.Y;xy+=e.X*e.Y;}
            if(previous==null)continue;
            var p=previous[i];
            if(newEdges![i])
            {
                priorAdded++;
                if(e.Power>0 && e.Dot(p)>.5*Math.Min(e.Power,p.Power))retained++;
            }
            if(additions[i] && !PreviouslyVisible(i,e))
            {added++;ax+=e.X*e.X;ay+=e.Y*e.Y;axy+=e.X*e.Y;}
            if(p.Power>=900 && e.Power==0)lost++;
        }
        // A single rail or a uniform field has no independent second direction.
        static bool Varied(double x,double y,double xy)=>x*y-xy*xy>.045*(x+y)*(x+y);
        int dx=0,dy=0;
        if(count>W*H/12 && Varied(xx,yy,xy))
            (dx,dy)=Pitch(edges,top*width+left);
        bool changed=added+lost>Math.Max(75,count/4);
        bool match=dx!=0 && old.Dx!=0 && Math.Abs(dx-old.Dx)<=1 && Math.Abs(dy-old.Dy)<=1 && !changed;
        int stable=dx==0?0:match?old.Stable+1:1;
        // New strokes must accumulate, not just replace old edges when the head passes.
        bool growing=added>=32 && added>lost*1.25+12 && Varied(ax,ay,axy) && (dx==0 || changed);
        // Hybrid counts consecutive observations. Only newly retained edges
        // may contribute a vote, never a replay of an earlier observation.
        bool growth=growing && old.Added && retained>=.58*priorAdded;
        return new(left+W/2,top+H/2,dx,dy,stable,growing,growth,changed || growing);
    }

    bool PreviouslyVisible(int i,Edge edge)
    {
        foreach(var prior in recent)
        {
            var p=prior[i];
            if(p.Power>=324 && edge.Dot(p)>.6*Math.Min(edge.Power,p.Power))return true;
        }
        return false;
    }

    (int,int) Pitch(Edge[] edges,int start)
    {
        // Require two repeats with an intervening trough. Test sloping periods
        // as the camera often looks down on the build plate at an angle.
        double Correlation(int dx,int dy)
        {
            int dot=0,power=0,shift=dy*width+dx;
            for(int y=Math.Max(0,-dy);y<H-Math.Max(0,dy);y+=2)
            for(int x=0;x<W-dx;x+=2)
            {
                int i=start+y*width+x;
                var a=edges[i];var b=edges[i+shift];
                dot+=a.Dot(b);power+=a.Power+b.Power;
            }
            return power>20000?2.0*dot/power:0;
        }
        double best=.53;
        (int,int) period=default;
        for(int dx=4;dx<=20;dx++)
        for(int dy=-dx/3;dy<=dx/3;dy++)
        {
            double score=Correlation(dx,dy);
            if(score<=best || Correlation(dx/2,dy/2)>.22 || Correlation(2*dx,2*dy)<.32)continue;
            best=score;period=(dx,dy);
        }
        return period;
    }

    public Texture For(Region source,Region focus,int index,int tiles)
    {
        double w=source.W*width,h=source.H*height,side=Math.Min(w,h);
        double offset=tiles==1?.5:(double)index/(tiles-1);
        double cx=source.X*width+(w-side)*offset+side/2,cy=source.Y*height+(h-side)*offset+side/2;
        int stable=0,changes=0;
        foreach(var cell in cells)
        {
            if(Math.Abs(cell.X-cx)>side*.4375 || Math.Abs(cell.Y-cy)>side*.4375)continue;
            if(cell.Growth)return Texture.Growing;
            if(cell.Changed && cell.X>=focus.X*width && cell.X<=(focus.X+focus.W)*width &&
                cell.Y>=focus.Y*height && cell.Y<=(focus.Y+focus.H)*height)changes++;
            if(cell.Stable>=3 && cell.X>=focus.X*width && cell.X<=(focus.X+focus.W)*width &&
                cell.Y>=focus.Y*height && cell.Y<=(focus.Y+focus.H)*height)stable++;
        }
        if(frames<3)return Texture.Pending;
        return stable>=2 && changes==0?Texture.Repeating:Texture.Unknown;
    }
}
