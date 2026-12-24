using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LayerWatch;

public partial class ReviewDesk:Window
{
    sealed record PointRow(Incident Sample,Archive? Store,Film? Movie=null,byte[]? Live=null)
    {
        public bool Fault=>Sample.Label!="" && !Archive.IsNormal(Sample.Label);
        public string Title=>$"{Sample.Time.LocalDateTime:HH:mm:ss}   "+(Fault?Sample.Label:Sample.Disposition!=""?Sample.Disposition:
            Sample.Label!=""?Sample.Label:Sample.Disagreement?"판정 불일치":Sample.TerraSuggestion!=null?"보조 AI · 미확인":Sample.Origin=="stable"?"후보":"미확인");
    }
    sealed record Work(Guid Id,DateTimeOffset Start)
    {
        public string Title=>Start.LocalDateTime.ToString("yyyy.MM.dd  HH:mm:ss");
    }
    readonly Archive archive;
    readonly FilmLibrary library;
    readonly LapseOptions policy;
    readonly RepeatProtection? protection;
    readonly List<PointRow> live=[];
    List<Film> films=[];
    List<PointRow> files=[];
    List<PointRow> points=[];
    int? start,end;
    int token;
    int Index=>(int)Seek.Value;
    Guid WorkId=>(Jobs.SelectedItem as Work)?.Id??default;
    internal bool SettingsRequested;
    internal ReviewDesk(Archive records,LapseOptions options,RepeatProtection? repeat=null,
        IEnumerable<(Incident Sample,byte[] Bytes)>? recent=null)
    {
        archive=records;policy=options;library=new(records,options);protection=repeat;
        InitializeComponent();Height=Math.Min(Height,SystemParameters.WorkArea.Height-12);
        if(recent!=null)foreach(var row in recent)live.Add(new(row.Sample,null,null,row.Bytes));
        Kind.ItemsSource=Archive.Tags.Where(t=>t!="" && !Archive.IsNormal(t)).Concat(Archive.Tags.Where(Archive.IsNormal));
        Filter.SelectedIndex=0;
        var focus=live.LastOrDefault()?.Sample;
        if(focus==null && protection?.PendingId is {} pending)focus=archive.List().FirstOrDefault(i=>i.Id==pending);
        Reload(focus?.Work,focus?.Time);
        Notice.Text=live.Count>0?"불량 종류를 선택하고 저장하세요. 앞선 구간도 타임라인에서 지정할 수 있습니다.":
            "불량만 표시하세요. 정상 완료가 확인되면 안정된 장면을 로컬 사례로 사용합니다.";
        Closed+=(_,_)=>token++;
    }
    void Reload(Guid? job=null,DateTimeOffset? focus=null)
    {
        try
        {
            files=new[]{archive,archive.Training}.SelectMany(a=>a.List().Select(i=>new PointRow(i,a))).ToList();
            try{films=library.List();}catch{films=[];Notice.Text="영상 저장 위치를 확인하세요. 남아 있는 사진을 표시합니다.";}
            var groups=files.Concat(live).Select(x=>new Work(x.Sample.Work,x.Sample.Time))
                .Concat(films.Select(f=>new Work(Job(f),f.Start))).GroupBy(x=>x.Id)
                .Select(g=>g.MinBy(x=>x.Start)!).OrderByDescending(w=>w.Start).ToArray();
            Counts.Text=$"작업 {groups.Length}개   ·   자동 정상 {files.Count(r=>r.Sample.Disposition=="자동 정상")}장   ·   저장한 불량 {files.Count(r=>r.Fault)}장";
            Jobs.SelectedIndex=-1;
            Jobs.ItemsSource=groups;
            Jobs.SelectedItem=groups.FirstOrDefault(x=>x.Id==job)??groups.FirstOrDefault();
            if(groups.Length==0)ChooseJob(null!,null!);
            if(focus!=null && points.Count>0)
                Seek.Value=points.FindIndex(p=>p.Sample.Time==focus) is int n && n>=0?n:points.Count-1;
        }
        catch{Editor.IsEnabled=false;Notice.Text="검토 기록을 읽지 못했습니다. 원본과 저장 위치를 확인하세요.";}
    }
    static Guid Job(Film f)=>f.Frames.FirstOrDefault(m=>m.JobId!=default)?.JobId??f.Id;
    void ChooseJob(object sender,SelectionChangedEventArgs e)
    {
        start=end=null;Kind.SelectedIndex=-1;
        var id=WorkId;
        var log=archive.Reviews;
        var rows=files.Where(x=>x.Sample.Work==id).ToList();
        var ids=rows.Select(r=>r.Sample.Id).ToHashSet();
        rows.AddRange(live.Where(x=>x.Sample.Work==id && !ids.Contains(x.Sample.Id))
            .Select(x=>x with {Sample=log.Resolve(x.Sample)}));
        var saved=rows.Select(x=>(x.Sample.Film,x.Sample.FrameIndex)).ToHashSet();
        foreach(var f in films.Where(f=>Job(f)==id))
        for(int i=0;i<f.Frames.Length;i++)
        {
            if(saved.Contains((f.Id,i)))continue;
            var m=f.Frames[i];
            var item=Incident.Create(m.Event!=""?m.Event:"타임랩스",
                new(m.Score,m.Light,m.Standard,false,false,false,m.View??0){Target=m.Target},f.Start.AddMilliseconds(m.Ms))
                with {Profile=f.Profile,JobId=id,Film=f.Id,FrameIndex=i,Origin="film",SourceProcessing=m.SourceProcessing,SourceDigest=m.Digest,Digest=m.Digest,AnalysisProcessing=m.AnalysisProcessing};
            rows.Add(new(log.Resolve(item),null,f));
        }
        points=rows.OrderBy(x=>x.Sample.Time).ToList();
        Editor.IsEnabled=Seek.IsEnabled=points.Count>0;
        Seek.Maximum=Math.Max(0,points.Count-1);
        Seek.Value=points.Count==0?0:points.Count-1;
        Summary.Text=points.Count==0?"저장한 작업 없음":$"{points.Count:N0}장 · {log.Result(id)}\n로컬 사례 {rows.Count(r=>r.Store!=null && r.Sample.Label!="")}장";
        Undo.IsEnabled=log.Changes(id).Length>0;
        Populate();ShowFrame();Draw(null!,null!);
    }
    void Populate()
    {
        bool Main(PointRow p)=>p.Fault || p.Sample.Scores?.Risk>=.75 || p.Sample.Origin is "incident" or "manual" or "legacy" or "live";
        var chosen=points.Where(r=>Filter.SelectedIndex switch {
            1=>r.Fault,2=>r.Sample.Label=="" && r.Sample.Disposition=="",3=>r.Sample.Disposition.Contains("제외") || r.Sample.Disposition==ReviewLog.Holdout,
            4=>true,5=>r.Sample.Disagreement,_=>Main(r)}).ToArray();
        if(chosen.Length==0 && Filter.SelectedIndex==0)
            chosen=points.Where(x=>x.Store!=null || x.Live!=null).TakeLast(24).ToArray();
        Scenes.ItemsSource=chosen;
    }
    void FilterChanged(object sender,SelectionChangedEventArgs e)=>Populate();
    void Jump(object sender,SelectionChangedEventArgs e){if(Scenes.SelectedItem is PointRow p)Seek.Value=points.IndexOf(p);}
    void Scrub(object sender,RoutedPropertyChangedEventArgs<double> e)=>ShowFrame();
    async void ShowFrame()
    {
        int revision=++token;
        Photo.Source=null;Empty.Text="";Comparison.Visibility=Visibility.Collapsed;
        if(Index>=points.Count)
        {
            Stamp.Text="아직 저장된 장면이 없습니다";Source.Text=Evidence.Text="";
            Empty.Text="감시 중 ‘불량 표시’를 누르거나\n완료된 작업을 선택하세요.";return;
        }
        var row=points[Index];var i=row.Sample;
        Stamp.Text=$"{i.Time.LocalDateTime:HH:mm:ss}   ·   {Index+1:N0} / {points.Count:N0}장";
        Source.Text=i.Disposition!=""?i.Disposition:i.Label!=""?i.Label:"미확인";
        Evidence.Text=(i.Scores is {} r?$"위험 {r.Risk:P1}   ·   {r.Detail}   ·   ":"")+
            (i.Label!=""?i.Label:i.Result);
        if(i.TerraSuggestion!=null)
        {
            Comparison.Text=(i.Disagreement?"판정 불일치   ·   ":"")+$"로컬 {i.LocalSuggestion??"확인 필요"}    /    보조 AI {i.TerraSuggestion}";
            Comparison.Visibility=Visibility.Visible;
        }
        Evidence.ToolTip=$"{i.AnalysisProcessing??"이전 버전"}   ·   {i.Origin}   ·   {i.Digest}";
        Period.Text=start==null?"현재 장면":end==null?$"{points[start.Value].Sample.Time.LocalDateTime:HH:mm:ss} 시작 · 끝을 지정하세요":
            $"{points[start.Value].Sample.Time.LocalDateTime:HH:mm:ss} – {points[end.Value].Sample.Time.LocalDateTime:HH:mm:ss}";
        try
        {
            if(row.Movie is {} movie)
            {
                await Task.Delay(100);
                if(revision!=token)return;
                var img=await Task.Run(()=>movie.Still(library.Folder,i.FrameIndex));
                if(revision==token)Photo.Source=img;
            }
            else Photo.Source=Frame.Decode(row.Live??File.ReadAllBytes(row.Store!.PathOf(i,".jpg")));
        }
        catch{if(revision==token)Empty.Text="원본을 열 수 없습니다.";}
    }
    void Draw(object sender,SizeChangedEventArgs e)
    {
        Marks.Children.Clear();
        if(points.Count==0 || Marks.ActualWidth<1)return;
        foreach(var g in points.Select((r,k)=>(r,k)).Where(x=>x.r.Fault || x.r.Sample.Scores?.Risk>=.75)
            .GroupBy(x=>(int)(x.k*(Marks.ActualWidth-5)/Math.Max(1,points.Count-1))))
        {
            var dot=new Rectangle{Height=7,Width=5,Fill=g.Any(x=>x.r.Fault)?Brushes.Firebrick:Brushes.Orange};
            Canvas.SetLeft(dot,g.Key);Marks.Children.Add(dot);
        }
    }
    void KindChanged(object sender,SelectionChangedEventArgs e)
    {
        Prompt.Visibility=Kind.SelectedIndex<0?Visibility.Visible:Visibility.Collapsed;
        Save.Content=Kind.SelectedItem is string t && Archive.IsNormal(t)?"정상 저장":"불량 저장";
    }
    void SetFrom(object sender,RoutedEventArgs e){start=Index;end=null;ShowFrame();}
    void SetTo(object sender,RoutedEventArgs e){start??=0;end=Index;if(start>end)(start,end)=(end,start);ShowFrame();}
    void ClearRange(object sender,RoutedEventArgs e){start=end=null;ShowFrame();}
    void Confirm(object sender,RoutedEventArgs e)
    {
        if(Kind.SelectedItem is not string kind){Kind.IsDropDownOpen=true;Notice.Text="종류를 선택해 주세요.";return;}
        Apply(kind);
    }
    void Exclude(object sender,RoutedEventArgs e)=>Apply(ReviewLog.Exclude);
    void ReserveJob(object sender,RoutedEventArgs e)=>Apply(ReviewLog.Holdout);
    void Apply(string label)
    {
        if(points.Count==0)return;
        if(start!=null && end==null){Notice.Text="구간의 끝을 선택하세요.";return;}
        var id=WorkId;
        if(archive.Reviews.Changes(id).Any(e=>e.Label==ReviewLog.Holdout)){Notice.Text="검증 전용 작업입니다. 되돌리기로 먼저 분리를 해제하세요.";return;}
        var range=points.GetRange(start??Index,(end??Index)-(start??Index)+1);
        try
        {
            if(label!=ReviewLog.Holdout && label!=ReviewLog.Exclude)
            {
                foreach(var k in DefectTypes.Spread(range.Count).Take(3))
                {
                    var row=range[k];
                    if(row.Store!=null)continue;
                    var i=row.Sample;
                    var bytes=row.Live??Movie.Jpeg(row.Movie!.Still(library.Folder,i.FrameIndex));
                    archive.Training.Add(i with {Label="",Origin="manual"},bytes,policy.Quota);
                }
            }
            var held=label==ReviewLog.Holdout?films.Where(f=>Job(f)==id).SelectMany(f=>f.Frames)
                .Select(m=>m.Digest).OfType<string>().Distinct().ToArray():null;
            archive.Reviews.Mark(id,range[0].Sample.Time,range[^1].Sample.Time,label,heldFrames:held,
                heldDays:held==null?null:points.Select(p=>ObservationIndex.Day(p.Sample)).Distinct().ToArray());
            foreach(var row in range)protection?.Mark(row.Sample.Id,Archive.IsNormal(label));
            Reload(id,range[^1].Sample.Time);
            bool missing=range.All(r=>r.Sample.Scores?.Target==null);
            Notice.Text=label switch {ReviewLog.Holdout=>"이 작업과 같은 날짜의 사례를 학습에서 분리했습니다.",ReviewLog.Exclude=>"원본을 보존하고 학습에서 제외했습니다.",
                _ when Archive.IsNormal(label)=>"정상으로 수정했습니다. 불량 인접 장면은 학습에서 제외합니다.",
                "필라멘트 뭉침" or "실 끌림" or "압출 부족" or "첫층 안착 불량" when missing=>
                    $"{label} 저장 · 노즐 위치 미확인으로 부위별 학습은 보류합니다.",
                _=>$"{label} 저장 · {ObservationIndex.Hint(label)} 영역을 자동 선별합니다. 앞뒤 15초 정상 제외"};
        }
        catch{Notice.Text="저장하지 못했습니다. 원본과 학습 자료 한도를 확인하세요.";}
    }
    void Revert(object sender,RoutedEventArgs e)
    {
        var id=WorkId;var time=points[Index].Sample.Time;
        try
        {
            if(archive.Reviews.Undo(id))
            {
                Reload(id,time);
                foreach(var r in points)protection?.Mark(r.Sample.Id,Archive.IsNormal(r.Sample.Label));
                Notice.Text="이 작업의 마지막 변경을 되돌렸습니다.";
            }
        }
        catch{Notice.Text="기록을 되돌리지 못했습니다.";}
    }
    void Video(object sender,RoutedEventArgs e)
    {
        var viewer=new Films(archive,policy,""){Owner=this};
        if(viewer.Tasks.Items.Cast<Film>().FirstOrDefault(f=>Job(f)==WorkId) is {} film)viewer.Tasks.SelectedItem=film;
        viewer.ShowDialog();if(viewer.SettingsRequested)Policy(sender,e);else Reload(WorkId);
    }
    void More(object sender,RoutedEventArgs e){var b=(Button)sender;b.ContextMenu.PlacementTarget=b;b.ContextMenu.IsOpen=true;}
    void Incidents(object sender,RoutedEventArgs e){new Records(archive,protection){Owner=this}.ShowDialog();Reload(WorkId);}
    void Training(object sender,RoutedEventArgs e){new Records(archive.Training){Owner=this}.ShowDialog();Reload(WorkId);}
    void Policy(object sender,RoutedEventArgs e){SettingsRequested=true;Close();}
}
