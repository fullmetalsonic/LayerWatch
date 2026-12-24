using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace LayerWatch;

internal sealed record Moment(long Ms,int Layer,float Score,string Event)
{
    public Guid JobId {get;init;}
    public string? Digest {get;init;}
    public Target? Target {get;init;}
    public string SourceProcessing {get;init;}=Frame.Raw;
    public string? AnalysisProcessing {get;init;}
    public float? Light {get;init;}
    public float? Standard {get;init;}
    public int? View {get;init;}
    public string? Signal {get;init;}
    public string Clock=>TimeSpan.FromMilliseconds(Ms).ToString(Ms>=86400000?@"d\.hh\:mm\:ss":@"hh\:mm\:ss");
}
internal sealed record Film(Guid Id,Guid Profile,DateTimeOffset Start,int Fps,int Width,int Height,Moment[] Frames)
{
    public string Title=>$"{Start.LocalDateTime:MM.dd  HH:mm:ss}    ·    {Frames.Length:N0}장";
    public string Name=>"LW15_"+Id.ToString("N");
    public string Video(string dir)=>Path.Combine(dir,Name+".mp4");
    public BitmapSource Still(string dir,int index)=>Movie.Still(Video(dir),Width,Height,Frames.Length,Fps,index);
}
internal sealed class FilmLibrary(Archive archive,LapseOptions options)
{
    static readonly SemaphoreSlim Encoder=new(1);
    static readonly object cleanup=new();
    public string Folder=>options.Folder(archive);
    public Archive Training=>archive.Training;
    internal Archive Records=>archive;
    public string Prepare()
    {
        if(!options.Valid)throw new InvalidDataException();
        var dir=Folder;
        Directory.CreateDirectory(dir);
        if(File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        return dir;
    }
    static bool Owned(string path)=>Path.GetFileNameWithoutExtension(path) is {Length:37} s &&
        s.StartsWith("LW15_",StringComparison.Ordinal) && Guid.TryParseExact(s[5..],"N",out _);
    static IEnumerable<string> Files(string dir,string ext)=>Directory.Exists(dir)?
        Directory.EnumerateFiles(dir,"LW15_*"+ext).Where(p=>Owned(p) && Path.GetExtension(p)==ext &&
            !File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)):[];
    public string[] Pending()=>Files(Folder,".lwj").ToArray();
    public List<Film> List()
    {
        string dir=Folder;
        var items=new List<Film>();
        foreach(var file in Files(dir,".json"))
        {
            if(new FileInfo(file).Length>32*1024*1024)continue;
            try
            {
                var film=JsonSerializer.Deserialize<Film>(File.ReadAllBytes(file));
                if(film!=null && film.Name==Path.GetFileNameWithoutExtension(file) && film.Frames is {Length:>0} &&
                    film.Frames.All(m=>m!=null && m.Ms>=0 && m.Event!=null) && film.Fps is 15 or 24 or 30 or 60 &&
                    File.Exists(film.Video(dir)))items.Add(film);
            }
            catch(JsonException){}
            catch(FileNotFoundException){}
        }
        return items.OrderByDescending(i=>i.Start).ToList();
    }
    public long Prune(long extra=0)
    {
        lock(cleanup)
        {
            string dir=Folder;
            long limit=(long)options.LimitGB<<30;
            if(!Directory.Exists(dir))return limit;
            if(File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
            long used=new[]{".json",".mp4",".lwj"}.SelectMany(ext=>Files(dir,ext)).Sum(f=>new FileInfo(f).Length);
            var cutoff=DateTimeOffset.Now.AddDays(-options.Days);
            foreach(var item in List().OrderBy(i=>i.Start))
            {
                if(item.Start>=cutoff && used+extra<=limit)break;
                string movie=item.Video(dir),index=Path.ChangeExtension(movie,".json");
                if(File.Exists(Path.ChangeExtension(movie,".lwj")) || File.GetAttributes(movie).HasFlag(FileAttributes.ReparsePoint))continue;
                long bytes=new FileInfo(index).Length+new FileInfo(movie).Length;
                try{File.Delete(movie);File.Delete(index);used-=bytes;}
                catch(IOException){}
            }
            return limit-used;
        }
    }
    public async Task<Film> ConvertAsync(string path,Action<string> note)
    {
        await Encoder.WaitAsync().ConfigureAwait(false);
        try{return await Task.Run(()=>ConvertJournal(path,note)).ConfigureAwait(false);}
        finally{Encoder.Release();}
    }
    Film ConvertJournal(string path,Action<string> note)
    {
        var dir=Prepare();
        if(!Owned(path) || Path.GetDirectoryName(path)!=dir || Path.GetExtension(path)!=".lwj" ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException();
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
        using var reader=new BinaryReader(file);
        if(reader.ReadInt32()!=Journal.Magic)throw new InvalidDataException();
        var id=new Guid(reader.ReadBytes(16));
        var profile=new Guid(reader.ReadBytes(16));
        var date=DateTimeOffset.FromUnixTimeMilliseconds(reader.ReadInt64());
        int fps=reader.ReadInt32();
        var frames=new List<Moment>();
        var offsets=new List<long>();
        while(file.Position<file.Length)
        {
            if(file.Length-file.Position<4)break;
            int size=reader.ReadInt32();
            if(size is <1 or >4096 || frames.Count>=250000)throw new InvalidDataException();
            if(file.Length-file.Position<size+4)break;
            var m=JsonSerializer.Deserialize<Moment>(reader.ReadBytes(size))??throw new InvalidDataException();
            int n=reader.ReadInt32();
            if(n is <1 or >2000000)throw new InvalidDataException();
            if(file.Length-file.Position<n)break;
            offsets.Add(file.Position-4);frames.Add(m);file.Seek(n,SeekOrigin.Current);
        }
        byte[] Jpeg(int i){file.Position=offsets[i];return reader.ReadBytes(reader.ReadInt32());}
        if(offsets.Count==0 || fps is not (15 or 24 or 30 or 60))throw new InvalidDataException();
        var first=Frame.Decode(Jpeg(0));
        var film=new Film(id,profile,date,fps,first.PixelWidth&~1,first.PixelHeight&~1,frames.ToArray());
        if(Path.GetFileNameWithoutExtension(path)!=film.Name)throw new InvalidDataException();
        string output=film.Video(dir),index=Path.ChangeExtension(path,".json");
        string work=Path.Combine(dir,"LW15_"+Guid.NewGuid().ToString("N")+".mp4");
        if(File.Exists(output)||File.Exists(index))throw new IOException("같은 작업의 영상이 이미 있습니다.");
        try
        {
            Movie.Write(work,film.Width,film.Height,frames.Count,fps,i=>Frame.Decode(Jpeg(i)));
            var meta=JsonSerializer.SerializeToUtf8Bytes(film);
            if(Prune(meta.Length-file.Length)+file.Length<meta.Length)throw new ArchiveFull();
            if(options.Samples)
            {
                try{Gather(film,Jpeg);}
                catch(Exception){note("학습 후보 일부 저장 실패 · 학습 한도와 저장 공간을 확인하세요.");}
            }
            File.Move(work,output);
            try{Storage.Replace(index,meta);}
            catch{File.Move(output,work);throw;}
        }
        finally{if(File.Exists(work))File.Delete(work);}
        file.Close();
        File.Delete(path);
        return film;
    }
    internal static bool Similar(byte[] a,byte[] b)
    {
        int diff=0,changed=0;
        for(int i=0;i<a.Length;i++)
        {
            int d=Math.Abs(a[i]-b[i]);diff+=d;
            if(d>20)changed++;
        }
        return diff<=a.Length*3 && changed<=a.Length/50;
    }
    void Gather(Film film,Func<int,byte[]> jpeg)
    {
        byte[] Key(int index,byte[] bytes)
        {
            var point=film.Frames[index];
            return RepeatProtection.Fingerprint(Frame.Prepare(Frame.Decode(bytes),
                point.AnalysisProcessing==Frame.Correction,point.SourceProcessing));
        }
        var existing=Training.List().Where(x=>x.Film==film.Id).Select(x=>x.FrameIndex).ToHashSet();
        var keys=existing.Where(i=>i>=0 && i<film.Frames.Length).Take(48)
            .Select(i=>Key(i,jpeg(i))).ToList();
        if(keys.Count>=48)return;
        var frames=film.Frames;
        var order=Enumerable.Range(0,frames.Length);
        var priority=order.Where(i=>frames[i].Event!="" || frames[i].Score>=.75f)
            .OrderByDescending(i=>frames[i].Event!="").ThenByDescending(i=>frames[i].Score).Take(24);
        foreach(int i in priority.Concat(DefectTypes.Spread(frames.Length).Take(180)).Distinct())
        {
            if(existing.Contains(i))continue;
            var bytes=jpeg(i);
            var key=Key(i,bytes);
            if(keys.Any(x=>Similar(x,key)))continue;
            Add(film,i,bytes,"");
            keys.Add(key);
            if(keys.Count>=48)break;
        }
    }
    Incident Add(Film film,int index,byte[] bytes,string label)
    {
        var point=film.Frames[index];
        string reason=point.Event!=""?point.Event:point.Score>=.75?"고득점 검토":"출력 과정";
        var score=new Reading(point.Score,point.Light,point.Standard,false,false,false,point.View??0){Target=point.Target};
        var item=Incident.Create($"타임랩스 · {point.Clock} · {reason} · {(point.View.HasValue?"위험":"AI")} {point.Score:P0}",score,film.Start.AddMilliseconds(point.Ms))
            with {Film=film.Id,JobId=point.JobId,SourceDigest=point.Digest,FrameIndex=index,Profile=film.Profile,Label=label,Origin=label==""?"film":"user",
                SourceProcessing=point.SourceProcessing,AnalysisProcessing=point.AnalysisProcessing};
        Training.Add(item,bytes,options.Quota);
        return item;
    }
    public Incident[] Samples(Film film)=>Training.List().Where(x=>x.Film==film.Id && x.Profile==film.Profile &&
        x.FrameIndex>=0 && x.FrameIndex<film.Frames.Length).OrderBy(x=>x.FrameIndex).ToArray();
    public int Classify(Film film,int start,int end,string label,bool unmarkedOnly)
    {
        if(!Archive.Tags.Contains(label) || start<0 || start>end || end>=film.Frames.Length)throw new ArgumentException();
        var candidates=Samples(film).Where(x=>x.FrameIndex>=start && x.FrameIndex<=end).ToArray();
        if(candidates.Length==0 && !unmarkedOnly && label!="")
        {
            Add(film,start,Movie.Jpeg(film.Still(Folder,start)),label);return 1;
        }
        int count=0;
        foreach(var item in candidates)
        {
            if((unmarkedOnly && item.Label!="") || item.Label==label)continue;
            Training.Label(item,label);count++;
        }
        return count;
    }
}

internal sealed class Journal
{
    public const int Magic=0x15314D4C;
    readonly BinaryWriter writer;
    public readonly string Path;
    public Guid Id {get;}=Guid.NewGuid();
    long free;
    readonly FilmLibrary library;
    public int Count {get;private set;}
    public Journal(FilmLibrary library,Guid profile,int fps,DateTimeOffset time)
    {
        this.library=library;
        Path=System.IO.Path.Combine(library.Prepare(),"LW15_"+Id.ToString("N")+".lwj");
        free=library.Prune(4096);
        if(free<4096)throw new ArchiveFull();
        writer=new(new FileStream(Path,FileMode.CreateNew,FileAccess.Write,FileShare.Read));
        try{writer.Write(Magic);writer.Write(Id.ToByteArray());writer.Write(profile.ToByteArray());writer.Write(time.ToUnixTimeMilliseconds());writer.Write(fps);free-=48;}
        catch{writer.Dispose();throw;}
    }
    public void Append(Moment moment,byte[] jpeg)
    {
        byte[] meta=JsonSerializer.SerializeToUtf8Bytes(moment);
        long size=meta.Length+jpeg.Length+8;
        if(free<size)free=library.Prune(size);
        if(free<size || Count>=250000)throw new ArchiveFull();
        writer.Write(meta.Length);writer.Write(meta);writer.Write(jpeg.Length);writer.Write(jpeg);writer.Flush();
        free-=size;Count++;
    }
    public void Close()=>writer.Dispose();
}
