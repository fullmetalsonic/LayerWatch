using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Collections.Generic;
using System.Windows.Media.Imaging;

namespace LayerWatch;

// The classification head and user examples can describe an image, never veto or authorize a pause.
internal sealed class DefectTypes
{
    sealed record Head(float[][] centres,float[][] weights,float cutoff);
    readonly Head head;
    readonly Dictionary<string,(string Label,float[] Vector)> examples=new();
    Queue<Incident> pending=new();
    int revision=-1;
    internal int Count=>examples.Count;
    public DefectTypes(bool standard)
    {
        string path=Path.Combine(AppContext.BaseDirectory,"Models",standard?"standard":"light","close.json");
        byte[] data=File.ReadAllBytes(path);
        if(Convert.ToHexString(SHA256.HashData(data))!=(standard?
            "23839A391E6AE4A379764EF036304CD13DAA0CE39A839755E3A54CA9A5B60768":
            "97D944A1C9EDCF5C539D9A7DEE0110281777D259356CD4D90156976A4BBAF4EE"))
            throw new InvalidDataException("유형 분류기 무결성 검사 실패 · 원본 Models 폴더를 확인하세요.");
        head=JsonSerializer.Deserialize<Head>(data)!;
    }
    static float Dot(float[] x,float[] y)
    {
        float sum=0;
        for(int i=0;i<x.Length;i++)sum+=x[i]*y[i];
        return sum;
    }
    internal static float[] Unit(float[] v)
    {
        float norm=MathF.Sqrt(Dot(v,v));
        if(!float.IsFinite(norm) || norm<=1e-8f)throw new InvalidDataException("영상 특징을 읽지 못했습니다.");
        for(int i=0;i<v.Length;i++)v[i]/=norm;
        return v;
    }

    // Incremental, supervised nearest-neighbour learning. Images never leave
    // the archive and changing a label invalidates the corresponding votes.
    internal void Learn(Archive archive,Guid profile,Region box,Vision vision)
    {
        if(profile==Guid.Empty)return;
        if(revision!=archive.Revision)
        {
            revision=archive.Revision;
            var labels=archive.List().Where(i=>i.Profile==profile && i.Label!="")
                .GroupBy(i=>i.Label).SelectMany(g=>g.Take(24)).ToArray();
            foreach(var key in examples.Keys.ToArray())
                if(!labels.Any(r=>r.Id==key && r.Label==examples[key].Label))examples.Remove(key);
            pending=new(labels.Where(i=>!examples.ContainsKey(i.Id)));
        }
        if(!pending.TryDequeue(out var item))return;
        var path=archive.PathOf(item,".jpg");
        if(new FileInfo(path).Length>2_000_000)return;
        var image=Frame.Decode(File.ReadAllBytes(path));
        vision.Scores(Inspector.Crop(image,box),false,x=>examples[item.Id]=(item.Label,Unit(x)));
    }

    internal string? Local(float[] x)
    {
        var scores=examples.Values.GroupBy(r=>r.Label)
            .Select(g=>new {Tag=g.Key,Values=g.Select(v=>Dot(v.Vector,x)).OrderDescending().Take(2).ToArray()})
            .OrderByDescending(p=>p.Values.Average()).ToArray();
        if(!scores.Any(s=>s.Tag==Archive.Normal && s.Values.Length>=2))return null;
        if(scores.Length==1)return scores[0].Values[1]>=.965f?"내 정상 사례 유사":null;
        var top=scores[0];
        if(top.Values.Length!=2 || top.Values[1]<.94f || top.Values.Average()-scores[1].Values.Average()<.015f)return null;
        return top.Tag==Archive.Normal?"내 정상 사례 유사":"내 사례 · "+top.Tag;
    }

    public string? Classify(float[] embedding,bool early)
    {
        var x=Unit(embedding);
        var label=Local(x);
        if(label?.StartsWith("내 사례")==true)return label;
        if(head.centres.Max(c=>Dot(x,c))<head.cutoff)return label;
        var scores=head.weights.Select((w,i)=>(index:i,score:Dot(x,w)+w[^1])).OrderByDescending(k=>k.score).ToArray();
        if(scores[0].score-scores[1].score<.2)return label;
        return scores[0].index switch {
            1=>"스파게티 의심",2=>"압출 부족 의심",3 when early=>"첫층 확인 필요",_=>label
        };
    }
}
