using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.ML.OnnxRuntime;

namespace LayerWatch;

internal sealed record Frame(byte[] Jpeg, BitmapSource Image, long At)
{
    public static BitmapSource Decode(byte[] bytes)
    {
        using var stream=new MemoryStream(bytes,false);
        var decoder=new JpegBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
        var src=decoder.Frames[0];
        if (src.PixelWidth is <128 or >1920 || src.PixelHeight is <128 or >1920)
            throw new InvalidDataException("지원하지 않는 카메라 해상도입니다.");
        var rgb=new FormatConvertedBitmap(src,PixelFormats.Bgr24,null,0);
        rgb.Freeze();
        return rgb;
    }
}

internal sealed class Vision : IDisposable
{
    // CPU sessions are shared. Each call still owns inputs, outputs and RunOptions.
    sealed class Shared(bool standard)
    {
        internal readonly InferenceSession Session=Load(standard);
        internal int References;
    }
    static readonly Shared?[] cache=new Shared?[2];
    readonly InferenceSession model;
    bool disposed;
    readonly int side, resize;
    readonly string[] outputs = ["prob"];
    readonly string[] withFeatures=["prob","embedding"];
    public bool Standard=>side==224;

    public Vision(bool standard)
    {
        (side,resize) = standard ? (224,256) : (256,293);
        lock(cache)
        {
            var instance=cache[standard?1:0]??=new Shared(standard);
            instance.References++;
            model=instance.Session;
        }
    }
    static InferenceSession Load(bool standard)
    {
        string path=Path.Combine(AppContext.BaseDirectory,"Models",standard?"standard":"light","model.onnx");
        var weights=File.ReadAllBytes(path);
        var digest=standard?"9265F8FDF80FB07302FF03D0ADAA7A3FDB4EDA9C21D0F38546870D1EF395E889"
                           :"068811F1E929406669C514FE4793C54F816BA6EAAFB3F082185D463BAB893A42";
        if (Convert.ToHexString(SHA256.HashData(weights))!=digest)
            throw new InvalidDataException("AI 모델 무결성 검사에 실패했습니다. 원본 ZIP을 다시 풀어 주세요.");
        using var options=new SessionOptions { IntraOpNumThreads=1,InterOpNumThreads=1 };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning","0");
        return new InferenceSession(weights,options);
    }

    // Match the square RGB crop, half-pixel bilinear downsampling and ImageNet
    // normalisation used for PrintGuard v3.1.1. Round after each separable pass.
    static (int Start, double[] Weights)[] Filter(int input, int scaled, int output)
    {
        var terms = new (int,double[])[output];
        double scale=(double)input/scaled, radius=Math.Max(1,scale);
        int pad=(int)Math.Round((scaled-output)/2.0);
        for (int i=0;i<output;i++)
        {
            double center=(i+pad+.5)*scale;
            int start=Math.Max(0,(int)(center-radius+.5));
            int stop=Math.Min(input,(int)(center+radius+.5));
            double[] weights=new double[stop-start];
            double total=0;
            for(int k=start;k<stop;k++) total+=weights[k-start]=Math.Max(0,1-Math.Abs((k+.5-center)/radius));
            for(int k=0;k<weights.Length;k++) weights[k]/=total;
            terms[i]=(start,weights);
        }
        return terms;
    }

    float Square(byte[] pixels,int width,int left,int top,int w,int h,Action<float[]>? features)
    {
        int shorter=Math.Min(w,h);
        var xs=Filter(w,resize*w/shorter,side);
        var ys=Filter(h,resize*h/shorter,side);
        var tmp=new byte[h*side*3];
        for(int y=0;y<h;y++)
        for(int x=0;x<side;x++)
        {
            var (first,weights)=xs[x];
            int source=((top+y)*width+left+first)*3;
            for(int c=0;c<3;c++)
            {
                double sum=0;
                for(int i=0;i<weights.Length;i++) sum+=pixels[source+i*3+2-c]*weights[i];
                tmp[(y*side+x)*3+c]=(byte)(sum+.5);
            }
        }
        float[] input=new float[3*side*side];
        ReadOnlySpan<float> mean=[.485f,.456f,.406f], std=[.229f,.224f,.225f];
        for(int y=0;y<side;y++)
        for(int x=0;x<side;x++)
        {
            var (first,weights)=ys[y];
            for(int c=0;c<3;c++)
            {
                double sum=0;
                for(int i=0;i<weights.Length;i++) sum+=tmp[((first+i)*side+x)*3+c]*weights[i];
                input[(c*side+y)*side+x]=((int)(sum+.5)/255f-mean[c])/std[c];
            }
        }
        using var tensor=OrtValue.CreateTensorValueFromMemory(input,[1,3,side,side]);
        using var opts=new RunOptions();
        using var results=model.Run(opts,model.InputNames,new[]{tensor},features==null?outputs:withFeatures);
        if(features!=null)features(System.Linq.Enumerable.Last(results).GetTensorDataAsSpan<float>().ToArray());
        var value=System.Linq.Enumerable.First(results).GetTensorDataAsSpan<float>()[0];
        if (!float.IsFinite(value) || value<0 || value>1) throw new InvalidDataException("잘못된 모델 출력입니다.");
        return value;
    }

    public float Score(BitmapSource image,bool wide)=>System.Linq.Enumerable.Max(Scores(image,wide));

    public float[] Scores(BitmapSource image,bool wide,Action<float[]>? features=null)
    {
        int w=image.PixelWidth,h=image.PixelHeight;
        var pixels=new byte[w*h*3];
        image.CopyPixels(pixels,w*3,0);
        if (!wide || w==h) return [Square(pixels,w,0,0,w,h,features)];
        int size=Math.Min(w,h);
        int tiles=1+(int)Math.Ceiling((Math.Max(w,h)-size)/(.8*size));
        var scores=new float[tiles];
        for(int i=0;i<tiles;i++)
            scores[i]=Square(pixels,w,(w-size)*i/(tiles-1),(h-size)*i/(tiles-1),size,size,features);
        return scores;
    }
    public void Dispose()
    {
        lock(cache)
        {
            if(disposed)return;
            disposed=true;
            int index=Standard?1:0;
            if(--cache[index]!.References==0)
            {
                cache[index]=null;
                model.Dispose();
            }
        }
    }
}
