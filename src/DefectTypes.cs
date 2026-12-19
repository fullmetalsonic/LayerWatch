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
    readonly Dictionary<string,(string Label,float[] Vector,string Digest)> examples=new();
    Queue<(Archive Store,Incident Item)> pending=new();
    int trainingRevision=-1;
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

    // Take turns across jobs and across time instead of using only the
    // tail of the last job. Stored examples stay available for relabelling.
    internal static IEnumerable<int> Spread(int count)
    {
        if(count==0)yield break;
        yield return 0;
        if(count==1)yield break;
        yield return count-1;
        var ranges=new Queue<(int L,int R)>();
        ranges.Enqueue((0,count-1));
        while(ranges.TryDequeue(out var r))
        {
            if(r.R-r.L<2)continue;
            int m=(r.L+r.R)/2;
            yield return m;
            ranges.Enqueue((r.L,m));ranges.Enqueue((m,r.R));
        }
    }
    static IEnumerable<(Archive Store,Incident Item)> Balanced(IEnumerable<(Archive Store,Incident Item)> group)
    {
        var jobs=group.OrderByDescending(r=>r.Item.Time).GroupBy(r=>r.Item.Film)
            .Take(24).Select(g=>g.ToArray()).ToArray();
        return jobs.SelectMany(job=>Spread(job.Length).Take(24).Select((index,pass)=>(pass,row:job[index])))
            .OrderBy(x=>x.pass).Take(24).Select(x=>x.row);
    }

    // Incremental, supervised nearest-neighbour learning. Images never leave
    // the archive and changing a label invalidates the corresponding votes.
    internal void Learn(Archive archive,Guid profile,Region box,Vision vision)
    {
        if(profile==Guid.Empty)return;
        if(revision!=archive.Revision || trainingRevision!=archive.Training.Revision)
        {
            revision=archive.Revision;
            trainingRevision=archive.Training.Revision;
            var labels=new[]{archive,archive.Training}.SelectMany(a=>a.List().Select(i=>(Store:a,Item:i)))
                .Where(r=>r.Item.Profile==profile && r.Item.Label!="")
                .GroupBy(r=>r.Item.Label).SelectMany(g=>Balanced(g).Select((row,i)=>(row,i)))
                .OrderBy(e=>e.i).Select(e=>e.row).ToArray();
            foreach(var key in examples.Keys.ToArray())
                if(!labels.Any(r=>r.Item.Id==key && r.Item.Label==examples[key].Label))examples.Remove(key);
            pending=new(labels.Where(r=>!examples.ContainsKey(r.Item.Id)));
        }
        if(!pending.TryDequeue(out var entry))return;
        var item=entry.Item;
        var path=entry.Store.PathOf(item,".jpg");
        if(new FileInfo(path).Length>2_000_000)return;
        var bytes=File.ReadAllBytes(path);
        string digest=Convert.ToHexString(SHA256.HashData(bytes));
        var image=Frame.Decode(bytes);
        vision.Scores(Inspector.Crop(image,box),false,x=>examples[item.Id]=(item.Label,Unit(x),digest));
    }

    internal string? Local(float[] x,bool underHead=false)
    {
        // A photo can exist in both the incident and the film archive.
        // Count identical files once and discard conflicting votes.
        var unique=examples.Values.GroupBy(r=>r.Digest)
            .Where(g=>g.All(v=>v.Label==g.First().Label)).Select(g=>g.First()).ToArray();
        string Group(string tag)=>Archive.IsNormal(tag)?Archive.Normal:
            underHead && tag is ("출력물 이탈" or "필라멘트 뭉침")?"이탈·뭉침":tag;
        var scores=unique.GroupBy(r=>Group(r.Label))
            .Select(g=>new {Tag=g.Key,Values=g.Select(v=>Dot(v.Vector,x)).OrderDescending().Take(2).ToArray()})
            .OrderByDescending(p=>p.Values.Average()).ToArray();
        if(!scores.Any(s=>s.Tag==Archive.Normal && s.Values.Length>=2))return null;
        if(scores.Length==1)return scores[0].Values[1]>=.965f?"내 정상 사례 유사":null;
        var top=scores[0];
        if(top.Values.Length!=2 || top.Values[1]<.94f)return null;
        float gap=top.Values.Average()-scores[1].Values.Average();
        // Under a visible nozzle, two physically related diagnoses often
        // split the vote. Use a relative distance margin for the joint hint.
        if(gap<.015f && !(top.Tag=="이탈·뭉침" && gap>=.002f &&
            1-top.Values.Average()<.65f*(1-scores[1].Values.Average())))return null;
        return top.Tag==Archive.Normal?"내 정상 사례 유사":"내 사례 · "+top.Tag;
    }

    public string? Classify(float[] embedding,bool early,bool underHead=false)
    {
        var x=Unit(embedding);
        var label=Local(x,underHead);
        if(label?.StartsWith("내 사례")==true)return label;
        if(head.centres.Max(c=>Dot(x,c))<head.cutoff)return label;
        var scores=head.weights.Select((w,i)=>(index:i,score:Dot(x,w)+w[^1])).OrderByDescending(k=>k.score).ToArray();
        if(scores[0].score-scores[1].score<.2)return label;
        return scores[0].index switch {
            1=>"스파게티 의심",2=>"압출 부족 의심",3 when early=>"첫층 확인 필요",_=>label
        };
    }
}
