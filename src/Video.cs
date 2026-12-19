using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LayerWatch;

internal record Shot(long At,byte[] Bytes);
internal sealed class VideoBuffer
{
    readonly Queue<Shot> frames=new();
    int bytes,width,height;
    public void Clear()
    {
        lock(frames){frames.Clear();bytes=0;}
    }
    public void Push(Frame frame)
    {
        lock(frames)
        {
            if(width!=frame.Image.PixelWidth || height!=frame.Image.PixelHeight)
            {
                Clear();width=frame.Image.PixelWidth;height=frame.Image.PixelHeight;
            }
            frames.Enqueue(new(frame.At,frame.Jpeg));bytes+=frame.Jpeg.Length;
            while(frames.Count>0 && frame.At-frames.Peek().At>62000)bytes-=frames.Dequeue().Bytes.Length;
            // Thin the whole window, retaining both ends for high resolution cameras.
            if(bytes>32*1024*1024)
            {
                int count=frames.Count;
                for(int i=0;i<count;i++)
                {
                    var shot=frames.Dequeue();
                    if(i%2==0 || i==count-1)frames.Enqueue(shot);
                    else bytes-=shot.Bytes.Length;
                }
            }
        }
    }
    public Shot[] Around(Frame trigger)
    {
        lock(frames)
        {
            if(width!=trigger.Image.PixelWidth || height!=trigger.Image.PixelHeight)return [];
            return frames.Where(s=>Math.Abs(s.At-trigger.At)<=30000).ToArray();
        }
    }
}

internal static class Mjpeg
{
    // AVI 1.0, one keyframe per camera JPEG. Preserve the actual average frame rate.
    public static void Write(Stream output,IReadOnlyList<Shot> frames,int width,int height)
    {
        using var w=new BinaryWriter(output,Encoding.ASCII,true);
        int count=frames.Count,largest=frames.Max(f=>f.Bytes.Length);
        int us=(int)Math.Clamp((frames[^1].At-frames[0].At)*1000/Math.Max(1,count-1),10000,2000000);
        void Code(string id)=>w.Write(Encoding.ASCII.GetBytes(id));
        void Numbers(params int[] values){foreach(int i in values)w.Write(i);}
        long Start(string id)
        {
            Code(id);long start=output.Position;w.Write(0);return start;
        }
        void End(long sizePos)
        {
            long after=output.Position;
            output.Position=sizePos;
            w.Write(checked((int)(after-sizePos-4)));
            output.Position=after;
            if((after&1)!=0)w.Write((byte)0);
        }
        long riff=Start("RIFF");Code("AVI ");
        long header=Start("LIST");Code("hdrl");
        long main=Start("avih");
        Numbers(us,(int)(largest*1000000L/us),0,16,count,0,1,largest,width,height,0,0,0,0);End(main);
        long list=Start("LIST");Code("strl");
        long stream=Start("strh");Code("vids");Code("MJPG");
        Numbers(0,0,0,us,1000000,0,count,largest,-1,0,0);
        w.Write((short)width);w.Write((short)height);End(stream);
        long format=Start("strf");
        Numbers(40,width,height);w.Write((short)1);w.Write((short)24);Code("MJPG");
        Numbers(width*height*3,0,0,0,0);
        End(format);End(list);End(header);
        long video=Start("LIST");long origin=output.Position;Code("movi");
        var offsets=new List<int>();
        foreach(var frame in frames)
        {
            offsets.Add((int)(output.Position-origin));
            long data=Start("00dc");w.Write(frame.Bytes);End(data);
        }
        End(video);
        long index=Start("idx1");
        for(int i=0;i<count;i++){Code("00dc");Numbers(16,offsets[i],frames[i].Bytes.Length);}
        End(index);End(riff);
    }
}
