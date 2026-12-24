using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Collections.Generic;
using System.Windows.Media.Imaging;

namespace LayerWatch;

// Personal examples can qualify a disputed solo score, never initiate a pause.
internal sealed class DefectTypes
{
    sealed record Head(float[][] centres,float[][] weights,float cutoff,string pipeline=Frame.Raw);
    readonly Head head;
    readonly Dictionary<string,(string Label,float[] Vector,string Digest,float[][] Tiles)> examples=new();
    Queue<(Archive Store,Incident Item)> pending=new();
    int reviewRevision=-1;
    int trainingRevision=-1;
    int revision=-1;
    (Guid Profile,Region Area,bool? Wide,bool Stabilize,bool Standard)? inputs;
    internal int Count=>examples.Count;
    internal ObservationIndex Regions {get;}=new();
    readonly HashSet<string> eligible=new();
    public DefectTypes(bool standard,bool stabilize=false)
    {
        string file=stabilize?$"close-{Frame.Correction}.json":"close.json";
        string path=Path.Combine(AppContext.BaseDirectory,"Models",standard?"standard":"light",file);
        byte[] data=File.ReadAllBytes(path);
        string expected=(standard,stabilize) switch {
            (true,true)=>"774D700988C5BD6EFE06029A538E441297BF7CE2F29D512ADC02FF1EF1776F69",
            (false,true)=>"47406D55664BC2A13D9C120086490BA1A6472F0C625B929D72949E8B68A0C900",
            (true,false)=>"23839A391E6AE4A379764EF036304CD13DAA0CE39A839755E3A54CA9A5B60768",
            _=>"97D944A1C9EDCF5C539D9A7DEE0110281777D259356CD4D90156976A4BBAF4EE"};
        if(Convert.ToHexString(SHA256.HashData(data))!=expected)
            throw new InvalidDataException("유형 분류기 무결성 검사 실패 · 원본 Models 폴더를 확인하세요.");
        head=JsonSerializer.Deserialize<Head>(data)!;
        if(head.pipeline!=(stabilize?Frame.Correction:Frame.Raw))throw new InvalidDataException("유형 분류기와 밝기 보정 버전이 다릅니다.");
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
        var jobs=group.OrderByDescending(r=>r.Item.Time).GroupBy(r=>r.Item.JobId==default?r.Item.Film:r.Item.JobId)
            .Take(24).Select(g=>g.ToArray()).ToArray();
        return jobs.SelectMany(job=>Spread(job.Length).Take(24).Select((index,pass)=>(pass,row:job[index])))
            .OrderBy(x=>x.pass).Take(24).Select(x=>x.row);
    }

    // Incremental, supervised nearest-neighbour learning. Images never leave
    // the archive and changing a label invalidates the corresponding votes.
    static string Digest(Archive store,Incident item)=>item.Digest??
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(store.PathOf(item,".jpg"))));
    internal void Invalidate()
    {
        examples.Clear();Regions.Clear();eligible.Clear();pending.Clear();inputs=null;revision=-1;
    }
    internal void Learn(Archive archive,Guid profile,Region box,Vision vision,bool? wide=null,bool stabilize=false)
    {
        if(profile==Guid.Empty){Invalidate();return;}
        var current=(profile,box,wide,stabilize,vision.Standard);
        if(inputs!=current)
        {
            Invalidate();inputs=current;
        }
        if(revision!=archive.Revision || trainingRevision!=archive.Training.Revision || reviewRevision!=archive.Reviews.Revision)
        {
            var version=(archive.Revision,archive.Training.Revision,archive.Reviews.Revision);
            var all=new[]{archive,archive.Training}.SelectMany(a=>a.List().Select(i=>(Store:a,Item:i)))
                .Where(r=>r.Item.Profile==profile).ToArray();
            // Reserve before balancing. An incident can be a raw JPEG in one archive
            // and a re-encoded film frame with the same source hash in the other.
            var days=archive.Reviews.HeldDays().Concat(all.Where(r=>r.Item.Disposition==ReviewLog.Holdout)
                .Select(r=>ObservationIndex.Day(r.Item))).ToHashSet();
            var blocked=all.Where(r=>days.Contains(ObservationIndex.Day(r.Item)) || r.Item.Disposition==ReviewLog.Holdout)
                .Select(r=>r.Item.Work).ToHashSet();
            var held=archive.Reviews.HeldFrames().ToHashSet();
            foreach(var r in all.Where(r=>blocked.Contains(r.Item.Work) || r.Item.Disposition.Contains("제외")))
            {
                held.Add(Digest(r.Store,r.Item));
                if(r.Item.SourceDigest!=null)held.Add(r.Item.SourceDigest);
            }
            if(held.Count>0)
            {
                var copies=all.Where(r=>r.Item.SourceDigest!=null)
                    .Select(r=>(File:Digest(r.Store,r.Item),Original:r.Item.SourceDigest!)).ToArray();
                int previous;
                do
                {
                    previous=held.Count;
                    foreach(var pair in copies)
                        if(held.Contains(pair.File) || held.Contains(pair.Original)){held.Add(pair.File);held.Add(pair.Original);}
                }while(previous!=held.Count);
            }
            bool Allowed(Incident item)
            {
                if(item.Label=="" || blocked.Contains(item.Work) || item.Disposition.Contains("제외"))return false;
                if(item.Disposition is "사용자 수정" or "사용자 확정" || item.Origin=="user")return true;
                if(item.Origin is "stable" or "legacy-auto" || item.Origin=="legacy" && item.Result.StartsWith("이번 출력 정상 학습 · ",StringComparison.Ordinal))
                    return Archive.IsNormal(item.Label) && archive.Reviews.Result(item.Work)==ReviewLog.Completed;
                // Older directly labelled records predate Origin and completion logs.
                return item.Origin=="legacy";
            }
            var labels=all.Where(r=>Allowed(r.Item) && (held.Count==0 || !held.Contains(Digest(r.Store,r.Item))) &&
                    (r.Item.SourceProcessing==Frame.Raw || stabilize && r.Item.SourceProcessing==Frame.Correction))
                .GroupBy(r=>r.Item.Label).SelectMany(g=>Balanced(g).Select((row,i)=>(row,i)))
                .OrderBy(e=>e.i).Select(e=>e.row).ToArray();
            foreach(var key in examples.Keys.ToArray())
                if(!labels.Any(r=>r.Item.Id==key && r.Item.Label==examples[key].Label))examples.Remove(key);
            var next=labels.Where(r=>ObservationIndex.Eligible(r.Item) &&
                    (!Archive.IsNormal(r.Item.Label) || archive.Reviews.Result(r.Item.Work)==ReviewLog.Completed))
                .Select(r=>r.Item.Id).ToHashSet();
            foreach(var key in next.Except(eligible))examples.Remove(key);
            eligible.Clear();eligible.UnionWith(next);
            Regions.Keep(examples.Keys.Where(eligible.Contains).ToHashSet());
            pending=new(labels.Where(r=>!examples.ContainsKey(r.Item.Id)));
            (revision,trainingRevision,reviewRevision)=version;
        }
        if(!pending.TryDequeue(out var entry))return;
        var item=entry.Item;
        var path=entry.Store.PathOf(item,".jpg");
        if(new FileInfo(path).Length>2_000_000)return;
        var bytes=File.ReadAllBytes(path);
        string digest=Convert.ToHexString(SHA256.HashData(bytes));
        if(item.Digest!=null && item.Digest!=digest)return;
        var image=Frame.Prepare(Frame.Decode(bytes),stabilize,item.SourceProcessing);
        var tiles=new List<float[]>();
        if(wide.HasValue)vision.Scores(image,wide.Value,x=>tiles.Add(Unit(x)));
        vision.Scores(Inspector.Crop(image,box),false,x=>examples[item.Id]=(item.Label,Unit(x),item.SourceDigest??digest,tiles.ToArray()));
        if(eligible.Contains(item.Id))
            Regions.Add(item,digest,image,box,vision,stabilize?Frame.Correction:Frame.Raw,examples[item.Id].Vector);
    }

    internal string? Local(float[] x,bool underHead=false,int tile=-1,int tileCount=0)
        =>Local(x,underHead,tile,tileCount,out _,out _);

    // Only the two closest independent normal examples qualify. Fade the
    // score correction to zero at twice the strong-match cosine distance.
    internal static float NormalWeight(float second,float cutoff)=>
        Math.Clamp(2-(1-second)/(1-cutoff),0,1);

    internal string? Local(float[] x,bool underHead,int tile,int tileCount,out bool nearNormal,out float weight)
    {
        nearNormal=false;weight=0;
        // A photo can exist in both the incident and the film archive.
        // Count identical files once and discard conflicting votes.
        var unique=examples.Values.GroupBy(r=>r.Digest)
            .Where(g=>g.All(v=>v.Label==g.First().Label)).Select(g=>g.First())
            .Where(v=>tile<0 || v.Tiles.Length==tileCount).ToArray();
        string Group(string tag)=>Archive.IsNormal(tag)?Archive.Normal:
            underHead && tag is ("출력물 이탈" or "필라멘트 뭉침")?"이탈·뭉침":tag;
        var scores=unique.GroupBy(r=>Group(r.Label))
            .Select(g=>new {Tag=g.Key,Values=g.Select(v=>Dot(tile<0?v.Vector:v.Tiles[tile],x)).OrderDescending().Take(2).ToArray()})
            .OrderByDescending(p=>p.Values.Average()).ToArray();
        if(!scores.Any(s=>s.Tag==Archive.Normal && s.Values.Length>=2))return null;
        if(scores.Length==1)
        {
            weight=NormalWeight(scores[0].Values[1],.965f);
            return scores[0].Values[1]>=.965f?"내 정상 사례 유사":null;
        }
        var top=scores[0];
        if(top.Values.Length!=2)return null;
        float gap=top.Values.Average()-scores[1].Values.Average();
        if(top.Tag==Archive.Normal && gap>=.015f)weight=NormalWeight(top.Values[1],.94f);
        if(top.Values[1]<.94f)
        {
            // A partially obscured tile can lose its second strong match.
            // This weaker vote buys time only. It cannot label a training image.
            nearNormal=tile>=0 && top.Tag==Archive.Normal && top.Values[0]>=.94f &&
                top.Values[1]>=.92f && gap>=.04f;
            return null;
        }
        // Under a visible nozzle, two physically related diagnoses often
        // split the vote. Use a relative distance margin for the joint hint.
        if(gap<.015f && !(top.Tag=="이탈·뭉침" && gap>=.002f &&
            1-top.Values.Average()<.65f*(1-scores[1].Values.Average())))return null;
        return top.Tag==Archive.Normal?"내 정상 사례 유사":"내 사례 · "+top.Tag;
    }

    public string? Classify(float[] embedding,bool early,bool underHead=false)
        =>Classify(embedding,early,underHead,out _);

    internal string? Classify(float[] embedding,bool early,bool underHead,out float weight)
    {
        var x=Unit(embedding);
        var label=Local(x,underHead,-1,0,out _,out weight);
        if(label?.StartsWith("내 사례")==true)return label;
        if(head.centres.Max(c=>Dot(x,c))<head.cutoff)return label;
        var scores=head.weights.Select((w,i)=>(index:i,score:Dot(x,w)+w[^1])).OrderByDescending(k=>k.score).ToArray();
        if(scores[0].score-scores[1].score<.2)return label;
        return scores[0].index switch {
            1=>"스파게티 의심",2=>"압출 부족 의심",3 when early=>"첫층 확인 필요",_=>label
        };
    }
}
