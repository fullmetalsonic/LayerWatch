using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LayerWatch;

internal sealed record Incident(string Id,DateTimeOffset Time,string Result,Reading? Scores,string Label="",Guid Profile=default,
    Guid Film=default,int FrameIndex=-1)
{
    public string SourceProcessing {get;init;}=Frame.Raw;
    public string? AnalysisProcessing {get;init;}
    public static Incident Create(string result,Reading? scores,DateTimeOffset time) =>
        new("LW13_"+time.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N")[..8],time,result,scores);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title=>$"{Time.LocalDateTime:MM.dd  HH:mm:ss}   {(Label.Length==0?"미분류":Label)}";
}

internal sealed class Archive(string root)
{
    public static Archive Local=>Storage.Default.Records;
    internal string Folder=>root;
    readonly Lazy<Archive> samples=new(()=>new(Path.Combine(root,"Training")));
    public Archive Training=>samples.Value;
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
                    if(item!=null && item.Id==name && item.Result!=null && Tags.Contains(item.Label))list.Add(item);
                }
                catch(JsonException) { }
            }
            return list.OrderByDescending(i=>i.Time).ToList();
        }
    }

    // Only records with matching application-generated metadata are eligible.
    // A label protects the entire record even when the limit is exceeded.
    public int Prune(Settings settings,long reserve=0,string? protect=null)
    {
        lock(gate)
        {
            if(Directory.Exists(root) && File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("감지 폴더가 링크입니다.");
            var rows=List().Select(i=>(Item:i,Size:Bytes(i))).Reverse().ToArray();
            long total=rows.Sum(r=>r.Size),limit=(long)settings.LimitMb*1024*1024;
            long fixedSize=rows.Where(r=>r.Item.Label.Length>0 || r.Item.Id==protect).Sum(r=>r.Size);
            if(reserve>0 && fixedSize+reserve>limit)throw new ArchiveFull();
            var cutoff=DateTimeOffset.Now.AddDays(-settings.KeepDays);
            int removed=0;
            foreach(var row in rows)
            {
                if(row.Item.Id==protect || row.Item.Label!="" || (row.Item.Time>=cutoff && total+reserve<=limit))continue;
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
            byte[] meta=JsonSerializer.SerializeToUtf8Bytes(item);
            Prune(settings,jpeg.Length+meta.Length);
            using(var f=new FileStream(PathOf(item,".json"),FileMode.CreateNew,FileAccess.Write)) f.Write(meta);
            using(var f=new FileStream(PathOf(item,".jpg"),FileMode.CreateNew,FileAccess.Write)) f.Write(jpeg);
            if(item.Label!="")Revision++;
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
            var marked=item with {Label=tag};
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
                zip.CreateEntryFromFile(PathOf(i,".json"),i.Label+"/"+i.Id+".json");
            }
            return marked.Length;
        }
    }
}
internal sealed class ArchiveFull:IOException { }
