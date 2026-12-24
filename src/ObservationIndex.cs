using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;

namespace LayerWatch;

// A single user annotation can describe more than one view of the same event.
// This experimental index is deliberately not consulted by Hybrid or Guard.
internal enum Observation { Part, Nozzle, Path }
internal record Target(NozzleWatch.Tip Tip,int Direction,int Width,int Height,int Layer,Region Area);
internal record LocalExample(Observation View,Guid Profile,Guid Work,DateOnly Day,string Source,string Digest,
    string Crop,string Label,string Origin,string Processing,Int32Rect Bounds,float[] Vector);
internal sealed class ObservationIndex
{
    readonly List<LocalExample> entries=[];
    internal IReadOnlyList<LocalExample> Entries=>entries;
    internal void Clear()=>entries.Clear();
    internal static DateOnly Day(Incident i)=>DateOnly.FromDateTime(i.Time.LocalDateTime);
    internal static bool Eligible(Incident i)=>i.Profile!=default && i.Label!="" && Archive.Tags.Contains(i.Label) &&
        i.Scores is not {Occluded:true} and not {OcclusionCheck:not null} &&
        !i.Disposition.Contains("제외") && i.Disposition!=ReviewLog.Holdout &&
        (i.Disposition is "자동 정상" or "사용자 수정" or "사용자 확정" || i.Origin=="user");

    internal static string Hint(string label)=>label switch {
        "필라멘트 뭉침" or "실 끌림"=>"노즐",
        "첫층 안착 불량" or "압출 부족"=>"노즐 아래 경로",
        "출력물 이탈"=>"출력물과 노즐",_=>"출력물"};
    internal static bool Suitable(Observation view,string label,Target? target)=>view switch {
        Observation.Part=>Archive.IsNormal(label) || label is "출력물 이탈" or "스파게티" or "들뜸 · 휨" or "레이어 밀림",
        Observation.Nozzle=>target!=null && (Archive.IsNormal(label) || label is "출력물 이탈" or "필라멘트 뭉침" or "실 끌림"),
        Observation.Path=>target is {Direction:-1 or 1,Layer:>0} && (label=="압출 부족" ||
            target.Layer==1 && (Archive.IsNormal(label) || label=="첫층 안착 불량")),
        _=>false};
    // Map the lower edge of the tracked extrusion back to native pixels.
    // Reject clipped views instead of padding them or following the last known position.
    internal static Int32Rect? Bounds(Target t,Observation view)
    {
        var p=t.Tip;int w=t.Width,h=t.Height;
        if(w is <128 or >1920 || h is <128 or >1920 || t.Area is not {Valid:true} || !p.Inside(t.Area,w,h,0) ||
            p.Width is <9 or >34 || p.Depth is <3 or >15 || p.X is <0 or >=320 || p.Y is <0 or >=240)return null;
        int x=p.X*w/320,y=(p.Y+p.Depth-1)*h/240;
        int size=Math.Max(36,Math.Clamp(p.Width*4,54,104)*w/320);
        if(view==Observation.Path)
        {
            if(t.Direction is not (-1 or 1))return null;
            x-=t.Direction*size/5;
            y+=size/4;
        }
        if(x-size/2<0 || y-size/2<0 || x-size/2+size>w || y-size/2+size>h)return null;
        return new Int32Rect(x-size/2,y-size/2,size,size);
    }
    internal static bool Clear(BitmapSource image,Int32Rect box)
    {
        var pixels=new byte[box.Width*box.Height*3];
        image.CopyPixels(box,pixels,box.Width*3,0);
        int dark=0,bright=0,texture=0;
        for(int j=box.Height/2;j<box.Height;j++)
        for(int i=1;i<box.Width;i++)
        {
            int k=(j*box.Width+i)*3+1;
            if(pixels[k]<30)dark++;
            if(pixels[k]>244)bright++;
            if(Math.Abs(pixels[k]-pixels[k-3])>=8)texture++;
        }
        int n=(box.Width-1)*(box.Height-box.Height/2);
        return dark<n*.55 && bright<n*.35 && texture>=n*.002;
    }
    internal void Add(Incident item,string digest,BitmapSource image,Region box,Vision encoder,string processing,float[] part)
    {
        if(!Eligible(item) || Frame.Meter(image) is <60 or >241)return;
        var target=item.Scores?.Target;
        foreach(var view in Enum.GetValues<Observation>())
        {
            if(!Suitable(view,item.Label,target))continue;
            Int32Rect bounds;
            float[] vector=part;
            if(view==Observation.Part)bounds=box.Pixels(image.PixelWidth,image.PixelHeight);
            else
            {
                if(target==null || target.Area!=box || target.Width!=image.PixelWidth || target.Height!=image.PixelHeight ||
                    Bounds(target,view) is not {} b || !Clear(image,b))continue;
                bounds=b;
            }
            var pixels=new byte[bounds.Width*bounds.Height*3];
            image.CopyPixels(bounds,pixels,bounds.Width*3,0);
            string crop=Convert.ToHexString(SHA256.HashData(pixels));
            if(view!=Observation.Part)
                encoder.Scores(Inspector.CropPixels(image,bounds),false,f=>vector=DefectTypes.Unit(f));
            entries.Add(new(view,item.Profile,item.Work,Day(item),item.Id,item.SourceDigest??digest,crop,item.Label,
                item.Disposition!=""?item.Disposition:item.Origin,processing,bounds,vector));
        }
    }
    // Equal pixels, including an incident and a film copy, never cast two votes.
    internal LocalExample[] Samples()=>entries.GroupBy(e=>(e.Profile,e.View,e.Digest))
        .Where(g=>g.All(e=>e.Label==g.First().Label)).Select(g=>g.First()).GroupBy(e=>(e.Profile,e.View,e.Crop))
        .Where(g=>g.All(e=>e.Label==g.First().Label)).Select(g=>g.First()).ToArray();
    internal void Keep(HashSet<string> ids)=>entries.RemoveAll(e=>!ids.Contains(e.Source));
}
