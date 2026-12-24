using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;

namespace LayerWatch;

// Original labels and pixels stay on disk. Each change is a single atomic range edit.
internal sealed record Correction(Guid Job,long From,long To,string Label,string? Item=null,string[]? HeldFrames=null,DateOnly[]? HeldDays=null);
internal sealed record ReviewState(Dictionary<Guid,string> Results,List<Correction> Edits);
internal sealed class ReviewLog(string folder)
{
    readonly object gate=new();
    internal object SyncRoot=>gate;
    ReviewState? saved;
    string PathName=>Path.Combine(folder,"review-v1.json");
    ReviewState State=>saved??=File.Exists(PathName)?
        JsonSerializer.Deserialize<ReviewState>(File.ReadAllBytes(PathName))??throw new InvalidDataException():
        new(new(),new());
    internal int Revision {get;private set;}
    internal const string Completed="완료",Exclude="학습 제외",Holdout="검증 전용";
    void Write(ReviewState next)
    {
        Storage.Replace(PathName,JsonSerializer.SerializeToUtf8Bytes(next));
        saved=next;Revision++;
    }
    internal string Result(Guid job){lock(gate)return State.Results.GetValueOrDefault(job,"완료 미확인");}
    internal void Finish(Guid job,string reason)
    {
        lock(gate)
        {
            var results=new Dictionary<Guid,string>(State.Results){[job]=reason};
            Write(State with {Results=results});
        }
    }
    internal void Mark(Guid job,DateTimeOffset start,DateTimeOffset end,string label,string? item=null,string[]? heldFrames=null,DateOnly[]? heldDays=null)
    {
        if(job==default || start>end || (label is not (Exclude or Holdout) && !Archive.Tags.Contains(label)))throw new ArgumentException();
        lock(gate)
        {
            var edit=new Correction(job,start.ToUnixTimeMilliseconds(),end.ToUnixTimeMilliseconds(),label,item,label==Holdout?heldFrames:null,label==Holdout?heldDays??[DateOnly.FromDateTime(start.LocalDateTime)]:null);
            Write(State with {Edits=[..State.Edits,edit]});
        }
    }
    internal bool Undo(Guid job)
    {
        lock(gate)
        {
            int i=State.Edits.FindLastIndex(e=>e.Job==job);
            if(i<0)return false;
            var edits=State.Edits.ToList();edits.RemoveAt(i);
            Write(State with {Edits=edits});return true;
        }
    }
    internal DateOnly[] HeldDays(){lock(gate)return State.Edits.Where(e=>e.Label==Holdout)
        .SelectMany(e=>e.HeldDays??[DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(e.From).LocalDateTime)]).ToArray();}
    internal string[] HeldFrames(){lock(gate)return State.Edits.Where(e=>e.Label==Holdout).SelectMany(e=>e.HeldFrames??[]).ToArray();}
    internal Correction[] Changes(Guid job){lock(gate)return State.Edits.Where(x=>x.Job==job).ToArray();}
    internal Incident Resolve(Incident i)
    {
        lock(gate)
        {
            var edits=State.Edits;
            long time=i.Time.ToUnixTimeMilliseconds();
            bool match(Correction e)=>e.Job==i.Work && (e.Item==null?e.From<=time && e.To>=time:e.Item==i.Id);
            if(edits.Any(e=>e.Job==i.Work && e.Label==Holdout))
                return i with {Label="",Disposition=Holdout};
            var chosen=edits.LastOrDefault(match);
            if(chosen!=null && chosen.Label!=Exclude && chosen.Label!="" && !Archive.IsNormal(chosen.Label))
                return i with {Label=chosen.Label,Disposition="사용자 확정"};
            if(chosen?.Label==Exclude)return i with {Label="",Disposition=Exclude};
            if(chosen!=null)i=i with {Label=chosen.Label,Disposition="사용자 수정"};
            if(i.Label=="" && chosen==null && i.Origin=="stable")
            {
                string status=Result(i.Work);
                i=status==Completed?i with {Label=Archive.Normal,Disposition="자동 정상"}:
                    i with {Disposition="후보 · "+status};
            }
            if(Archive.IsNormal(i.Label) && edits.Where(e=>e.Job==i.Work && time>=e.From-15000 && time<=e.To+15000)
                .Reverse().DistinctBy(e=>(e.From,e.To,e.Item)).Any(e=>Archive.Tags.Contains(e.Label) &&
                    e.Label!="" && !Archive.IsNormal(e.Label)))
                return i with {Label="",Disposition="불량 인접 · 15초 제외"};
            return i;
        }
    }
}

internal sealed class StudyRun(Archive archive,Guid profile,Settings settings,Action<string> note)
{
    internal Guid Id {get;private set;}
    Job? prior;
    int stable,count,level;
    long previous,next;
    string? blocked;
    readonly List<byte[]> keys=[];
    internal string Status {get;private set;}="출력 대기";
    internal void Interrupt(string reason)
    {
        if(Id!=default){blocked??=reason;Status=blocked+" · 자동 학습 보류";}
        stable=0;
    }
    internal void Observe(Job job)
    {
        bool printing=job.Analyzable || job.Starting;
        if(prior!=null && (job.Ended || (printing && !job.Continues(prior))))
        {
            var result=blocked??(job.Status=="completed" && job.File==prior.File && job.Seconds>=prior.Seconds &&
                prior.Progress>=.95 && job.Progress>=.95?ReviewLog.Completed:job.Status=="cancel"?"취소":"완료 미확인");
            if(profile!=default)
            {
                try{archive.Reviews.Finish(Id,result);}
                catch{result="저장 실패";}
                Status=result==ReviewLog.Completed?$"출력 완료 · 안정 구간 {count}장 선별":$"{result} · 자동 학습 보류";
                note(Status);
            }
            prior=null;Id=default;keys.Clear();blocked=null;stable=count=level=0;next=previous=0;
        }
        if(printing || job.Paused)
        {
            if(prior==null)
            {
                Id=Guid.NewGuid();
                Status=!settings.AutoLearn || !settings.Film.Samples?"자동 학습 꺼짐":
                    !settings.Dual || !settings.Motion?"복합 감시·이동 추적 필요 · 학습 보류":"안정 구간 확인 중";
            }
            prior=job;
            if(job.Paused)Interrupt("일시정지");
            if(job.CameraOnly)Status="카메라 전용 · 완료 확인 불가";
        }
        else if(prior!=null)Interrupt("상태 미확인");
    }
    internal void Sample(Frame frame,Reading[] views,Reading selected,bool alarm)
    {
        if(Id==default || prior?.CameraOnly==true || profile==default || !settings.Motion || !settings.Dual || !settings.AutoLearn || !settings.Film.Samples)return;
        if(alarm)Interrupt("이상 신호");
        if(blocked!=null){Status=blocked+" · 자동 학습 보류";return;}
        int light=Frame.Meter(frame.Image);
        bool valid=views.Length>0 && views.All(v=>v.Risk is >=0 and <.40f && v.Light is >=0 and <.45f &&
            v.Standard is >=0 and <.45f && !v.Early && !v.Moved && !v.ShiftHeld && !v.FollowsHead && !v.KnownConflict &&
            !v.Occluded && v.OcclusionCheck==null && v.Pattern is not (Texture.Growing or Texture.Pending) && v.Evidence<Physical.Carried &&
            (v.Kind==null || v.Kind=="내 정상 사례 유사"));
        if(!valid || light is <60 or >241 || (level>0 && Math.Abs(light-level)>25) || frame.At-previous is <=0 or >5500)stable=0;
        level=light;previous=frame.At;
        if(!valid || light is <60 or >241 || ++stable<4 || frame.At<next || count>=24)return;
        next=frame.At+60000;
        var key=RepeatProtection.Fingerprint(frame.Preview);
        if(keys.Any(x=>FilmLibrary.Similar(x,key)))return;
        var sample=Incident.Create("안정 구간",selected,DateTimeOffset.Now) with {
            Profile=profile,JobId=Id,Origin="stable",AnalysisProcessing=frame.AnalysisProcessing};
        try
        {
            archive.Training.Add(sample,frame.Jpeg,settings.Film.Quota);
            keys.Add(key);Status=$"정상 후보 {++count}장 · 완료 후 반영";
        }
        catch{Interrupt("저장 한도 확인");note("학습 후보를 저장할 수 없습니다. 감시는 계속합니다.");}
    }
}
