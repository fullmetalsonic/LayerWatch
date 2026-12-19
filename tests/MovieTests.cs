using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LayerWatch;

internal static partial class Program
{
    static BitmapSource Stripes(int n)
    {
        const int w=320,h=240;
        var b=new byte[w*h*3];
        for(int i=0;i<w*h;i++)b[i*3+(i<w*h/2?2:0)]=(byte)(n<15?235:80);
        var img=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr24,null,b,w*3);
        img.Freeze();return img;
    }
    static void Codec()
    {
        var folder=TestArchive().Folder;
        Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"색상 확인.mp4");
        Movie.Write(path,320,240,36,30,Stripes);
        foreach(int i in new[]{0,10,15,35})
        {
            var still=Movie.Still(path,320,240,36,30,i);
            var b=new byte[320*240*3];still.CopyPixels(b,320*3,0);
            Console.WriteLine($"mp4 {i}: R={b[2]}, B={b[0]}, bottom B={b[^3]}");
            Check(b[2]>b[0]+35 && b[^3]>b[^1]+35 && (b[2]>150)==(i<15),"MP4 orientation and frame index");
        }
        Movie.Write(Path.Combine(folder,"one.mp4"),320,240,1,30,Stripes);
        Console.WriteLine("H264 round trip passed");
    }
}
