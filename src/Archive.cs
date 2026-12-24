using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LayerWatch;

internal sealed record Incident(string Id,DateTimeOffset Time,string Result,Reading? Scores,string Label="",Guid Profile=default,
    Guid Film=default,int FrameIndex=-1)
{
    public Guid JobId {get;init;}
    public string Origin {get;init;}="legacy";
    public string? Digest {get;init;}
    public string? SourceDigest {get;init;}
    public string? LocalSuggestion {get;init;}
    public bool Disagreement {get;init;}
    public string? TerraSuggestion {get;init;}
    [JsonIgnore] public Guid Work=>JobId!=default?JobId:Film!=default?Film:new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(Id)).AsSpan(0,16));
    [JsonIgnore] public string Disposition {get;init;}="";
    [JsonIgnore] public bool Automatic=>Origin=="stable" && (Disposition=="자동 정상" ||
        Label=="" && (Disposition=="" || Disposition.StartsWith("후보 · ")));
    [JsonIgnore] public bool Protected=>!Automatic && (Label!="" || Disposition.Contains("제외") || Disposition==ReviewLog.Holdout);
    public string SourceProcessing {get;init;}=Frame.Raw;
    public string? AnalysisProcessing {get;init;}
    public static Incident Create(string result,Reading? scores,DateTimeOffset time) =>
        new("LW13_"+time.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N")[..8],time,result,scores);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title=>$"{Time.LocalDateTime:MM.dd  HH:mm:ss}   {(Label.Length==0?"미분류":Label)}";
}

internal sealed class Archive(string root,ReviewLog? reviews=null)
{
    public static Archive Local=>Storage.Default.Records;
    internal string Folder=>root;
    readonly Lazy<ReviewLog> log=new(()=>reviews??new ReviewLog(root));
    public ReviewLog Reviews=>log.Value;
    Archive? samples;
    public Archive Training {get{lock(gate)return samples??=new(Path.Combine(root,"Training"),Reviews);}}
    readonly object gate=new();
    static readonly Regex validName=new(@"\ALW1[123]_\d{8}_\d{6}_\d{3}_[a-f0-9]{8}\z");
    public int Revision {get;private set;}
    public const string Normal="정상 · 오탐";
    public static readonly string[] Tags=["",Normal,"스파게티","첫층 안착 불량","출력물 이탈","기타 불량","압출 부족","들뜸 · 휨","레이어 밀림","실 끌림","필라멘트 뭉침","정상 · 자이로이드","정상 · 그리드","정상 · 서포트"];
    internal static bool IsNormal(string tag)=>tag.StartsWith("정상 · ",StringComparison.Ordinal);
    public string PathOf(Incident item,string ext)
    {
        if(!validName.IsMatch(item.Id) || ext is not (".jpg" or ".json" or ".avi"))throw new InvalidDataException();
        return Path.Combine(root,item.Id+ext);
    }
    static long Size(string path)=>File.Exists(path)?new FileInfo(path).Length:0;
    public long Bytes(Incident item)=>Size(PathOf(item,".jpg"))+Size(PathOf(item,".avi"))+Size(PathOf(item,".json"));
    public List<Incident> List()
    {
        lock(gate)
        {
            List<Incident> list=[];
            if(!Directory.Exists(root))return list;
            foreach(string path in Directory.EnumerateFiles(root,"LW1?_*.json"))
            {
                var name=Path.GetFileNameWithoutExtension(path);
                if(!validName.IsMatch(name) || Size(path)>65536)continue;
                try
                {
                    var item=JsonSerializer.Deserialize<Incident>(File.ReadAllBytes(path));
                    if(item!=null && item.Id==name && item.Result!=null && Tags.Contains(item.Label))list.Add(Reviews.Resolve(item));
                }
                catch(JsonException) { }
            }
            return list.OrderByDescending(i=>i.Time).ToList();
        }
    }

    // Only records with matching application-generated metadata are eligible.
    // Keep human labels, exclusions and held-out originals. Only the automatic pool rotates.
    public int Prune(Settings settings,long reserve=0,string? protect=null,bool automatic=false)
    {
        lock(gate)
        lock(Reviews.SyncRoot) // Serialize retention decisions with manual corrections and holdouts.
        {
            if(Directory.Exists(root) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("감지 폴더가 링크입니다.");
            var rows=List().Select(i=>(Item:i,Size:Bytes(i))).Reverse().ToArray();
            long total=rows.Sum(r=>r.Size),limit=(long)settings.LimitMb*1024*1024;
            long fixedSize=rows.Where(r=>r.Item.Protected || r.Item.Id==protect).Sum(r=>r.Size);
            long autoBytes=rows.Where(r=>r.Item.Automatic).Sum(r=>r.Size)+(automatic?reserve:0);
            if(reserve>0 && (fixedSize+reserve>limit || automatic && reserve>limit/2))throw new ArchiveFull();
            var cutoff=DateTimeOffset.Now.AddDays(-settings.KeepDays);
            int removed=0;
            var newest=rows.Where(r=>r.Item.Automatic).GroupBy(r=>r.Item.Work).Select(g=>g.Last().Item.Id).ToHashSet();
            // Expired first. Under pressure remove redundant samples before the last example of each job.
            foreach(var row in rows.OrderBy(r=>r.Item.Time<cutoff?0:r.Item.Automatic?newest.Contains(r.Item.Id)?2:1:3))
            {
                if(row.Item.Id==protect || row.Item.Protected ||
                    row.Item.Time>=cutoff && total+reserve<=limit && (!row.Item.Automatic || autoBytes<=limit/2))continue;
                if(row.Item.Automatic)autoBytes-=row.Size;
                Revision++;
                foreach(string ext in new[]{".avi",".jpg",".json"}) File.Delete(PathOf(row.Item,ext));
                total-=row.Size;
                removed++;
            }
            if(reserve>0 && total+reserve>limit)throw new ArchiveFull();
            return removed;
        }
    }
    public void Add(Incident item,byte[] jpeg,Settings settings)
    {
        lock(gate)
        {
            Directory.CreateDirectory(root);
            item=item with {Digest=Convert.ToHexString(SHA256.HashData(jpeg))};
            byte[] meta=JsonSerializer.SerializeToUtf8Bytes(item);
            Prune(settings,jpeg.Length+meta.Length,automatic:item.Automatic);
            using(var f=new FileStream(PathOf(item,".json"),FileMode.CreateNew,FileAccess.Write)) f.Write(meta);
            using(var f=new FileStream(PathOf(item,".jpg"),FileMode.CreateNew,FileAccess.Write)) f.Write(jpeg);
            if(item.Label!="" || Reviews.Changes(item.Work).Length>0)Revision++;
        }
    }
    public void AddClip(Incident item,IReadOnlyList<Shot> frames,int w,int h,Settings settings)
    {
        if(frames.Count<2)return;
        lock(gate)
        {
            if(!File.Exists(PathOf(item,".json")))return;
            Prune(settings,4096+frames.Sum(f=>(long)f.Bytes.Length+32),item.Id);
            using var file=new FileStream(PathOf(item,".avi"),FileMode.CreateNew,FileAccess.Write);
            Mjpeg.Write(file,frames,w,h);
        }
    }
    public Incident Label(Incident item,string tag)
    {
        lock(gate)
        {
            if(!Tags.Contains(tag) || !File.Exists(PathOf(item,".jpg")))throw new InvalidDataException();
            if(item.JobId!=default || Reviews.Changes(item.Work).Length>0)
            {
                Reviews.Mark(item.Work,item.Time,item.Time,tag,item.Id);
                return List().Single(i=>i.Id==item.Id);
            }
            var marked=item with {Label=tag,Origin="user"};
            Storage.Replace(PathOf(item,".json"),JsonSerializer.SerializeToUtf8Bytes(marked));
            Revision++;
            return marked;
        }
    }
    public int Export(string file)
    {
        lock(gate)
        {
            var marked=List().Where(i=>i.Label.Length>0 && File.Exists(PathOf(i,".jpg"))).ToArray();
            if(marked.Length==0)return 0;
            using var zip=ZipFile.Open(file,ZipArchiveMode.Create);
            foreach(var i in marked)
            {
                zip.CreateEntryFromFile(PathOf(i,".jpg"),i.Label+"/"+i.Id+".jpg",CompressionLevel.NoCompression);
                using var stream=zip.CreateEntry(i.Label+"/"+i.Id+".json").Open();
                JsonSerializer.Serialize(stream,i with {Origin=i.Disposition==""?i.Origin:i.Disposition});
            }
            return marked.Length;
        }
    }
}
internal sealed class ArchiveFull:IOException { }
