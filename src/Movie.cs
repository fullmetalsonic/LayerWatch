using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LayerWatch;

internal static class Movie
{
    delegate int Fill(int index,IntPtr dest,int capacity);
    [DllImport("LayerWatch.Video.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    static extern int Encode(string path,int width,int height,int count,int fps,Fill provider);
    [DllImport("LayerWatch.Video.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    static extern int ReadMovie(string path,int width,int height,int count,int fps,int index,[Out] byte[]? pixels,int size);

    public static void Write(string path,int w,int h,int count,int fps,Func<int,BitmapSource> frame)
    {
        Exception? error=null;
        int stride=w*4;
        byte[] pixels=new byte[stride*h],line=new byte[stride];
        int hr=Encode(path,w,h,count,fps,(i,dest,size)=>{
            try
            {
                var src=frame(i);
                if(src.PixelWidth!=w || src.PixelHeight!=h)
                    src=new TransformedBitmap(src,new ScaleTransform((double)w/src.PixelWidth,(double)h/src.PixelHeight));
                new FormatConvertedBitmap(src,PixelFormats.Bgr32,null,0).CopyPixels(new Int32Rect(0,0,w,h),pixels,stride,0);
                // Media Foundation RGB32 is bottom-up.
                for(int y=0;y<h/2;y++)
                {
                    int a=y*stride,b=(h-1-y)*stride;
                    Buffer.BlockCopy(pixels,a,line,0,stride);
                    Buffer.BlockCopy(pixels,b,pixels,a,stride);
                    Buffer.BlockCopy(line,0,pixels,b,stride);
                }
                Marshal.Copy(pixels,0,dest,size);
                return 1;
            }
            catch(Exception ex){error=ex;return 0;}
        });
        if(error!=null)throw new InvalidDataException("원본을 읽지 못했습니다.",error);
        Marshal.ThrowExceptionForHR(hr);
        Marshal.ThrowExceptionForHR(ReadMovie(path,w,h,count,fps,-1,null,0));
    }
    public static BitmapSource Still(string path,int w,int h,int count,int fps,int index)
    {
        if(w is <128 or >1920 || h is <128 or >1920 || index<0 || index>=count)throw new InvalidDataException();
        var bytes=new byte[w*h*4];
        Marshal.ThrowExceptionForHR(ReadMovie(path,w,h,count,fps,index,bytes,bytes.Length));
        var image=new FormatConvertedBitmap(BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,bytes,w*4),PixelFormats.Bgr24,null,0);
        image.Freeze();return image;
    }
    public static byte[] Jpeg(BitmapSource image)
    {
        using var stream=new MemoryStream();
        var encoder=new JpegBitmapEncoder{QualityLevel=90};
        encoder.Frames.Add(BitmapFrame.Create(image));encoder.Save(stream);
        return stream.ToArray();
    }
}
