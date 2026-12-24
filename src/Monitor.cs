using System;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;

namespace LayerWatch;

internal record Settings(bool Standard=false, bool Wide=true, bool AutoPause=true, int Threshold=75, int Required=3,
    bool Dual=true,bool Early=true,bool Focus=true,bool Motion=true,bool Clips=true,bool AutoStart=true,Region? Area=null,
    int KeepDays=30,int LimitMb=1024,bool Pattern=true,LapseOptions? Timelapse=null,bool Stabilize=false,bool AutoLearn=true,TerraOptions? Terra=null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public LapseOptions Film=>Timelapse??new();
    [System.Text.Json.Serialization.JsonIgnore]
    public Region Box=>Area is { Valid:true } r?r:Region.Default;
    [System.Text.Json.Serialization.JsonIgnore]
    public string ModelName=>Dual?"Light + Standard":Standard?"Standard":"Light";
    [System.Text.Json.Serialization.JsonIgnore] public int SoloLevel=>Math.Max(85,Threshold);
    [System.Text.Json.Serialization.JsonIgnore] public int FastLevel=>Math.Max(90,Threshold);
    [System.Text.Json.Serialization.JsonIgnore] public int SoloRequired=>Math.Max(5,Required);
    public bool Initial(Job j)=>Early && !j.CameraOnly && (j.Layer==1 || j.Seconds<=120);
}
internal record Update(Job? Job,string Message,float? Score=null,int Count=0,bool Warning=false,bool Alert=false,Reading? Analysis=null,int Needed=0,bool Stale=false,string? Protection=null,int PeriodMs=0,bool Waiting=false);
internal enum Outcome { Ignored, Alert, Paused, Unconfirmed, Changed }

internal sealed class Guard(IPrinter printer,Settings settings)
{
    Job? previous;
    long lastAt;
    Frame? support;
    bool revoked;
    // A carried part can grow into a blob and change apparent size as the head turns.
    // Keep nozzle and bed displacement evidence separate from classifier scores.
    sealed class PhysicalReview
    {
        NozzleWatch.Tip? previous;
        readonly System.Collections.Generic.HashSet<string> seen=new();
        bool bridged;
        Frame? priorStrong,strong;
        internal Reading? Latest {get;private set;}
        internal bool Ready=>priorStrong!=null && strong!=null;
        internal string[] Used(TerraCase request)=>[..seen,..request.Frames.Select(Hash)];
        internal bool Follow(Reading first,Reading row,Frame frame,Region area,long gap)
        {
            if(gap is <=0 or >=TerraResult.LocalMs || !seen.Add(Hash(frame)))return false;
            // The bed tracker registers the entire selected area against one fixed reference.
            // A classifier tile alone does not localize a shift inside that tile.
            if(first.Evidence==Physical.Displaced)
            {
                if(row.Evidence!=Physical.Displaced || row.View is not (-1 or 0) ||
                    row.Kind?.Replace("내 사례 · ","") is not (null or "출력물 이탈" or "이탈·뭉침"))return false;
                priorStrong=strong;strong=frame;Latest=row;return true;
            }
            var anchor=previous??first.TrackedTip;
            int w=frame.Image.PixelWidth,h=frame.Image.PixelHeight;
            if(!first.FollowsHead || row.Kind?.Replace("내 사례 · ","") is not (null or "출력물 이탈" or "필라멘트 뭉침" or "이탈·뭉침") ||
                anchor is not {} before || row.TrackedTip is not {} tip ||
                !before.Inside(area,w,h,row.View) || !tip.Inside(area,w,h,row.View) ||
                !tip.Continues(before))return false;
            previous=tip;
            if(row.Evidence==Physical.Tracking && !bridged)
            {
                // A single geometric match may keep the review open. It contributes no vote.
                bridged=true;priorStrong=strong=null;Latest=null;
                return true;
            }
            if(row.Evidence is not (Physical.Carried or Physical.Blob) || !row.FollowsHead)return false;
            priorStrong=strong;strong=frame;Latest=row;
            return true;
        }
        internal bool Independent(TerraCase c)=>priorStrong is {} earlier && earlier.At>c.Frames[2].At &&
            !c.Frames.Any(f=>f.Jpeg.AsSpan().SequenceEqual(earlier.Jpeg));
    }
    PhysicalReview? physical;
    internal bool AwaitingPair=>(Current?.Route==Route.Nozzle || Current?.Route==Route.Displaced && Current.Reading.View is -1 or 0) && physical?.Ready!=true;
    internal string? LatestNozzle=>physical?.Latest?.Evidence switch {
        Physical.Carried=>"detachment", Physical.Blob=>"blob",_=>null};
    Guid work;
    bool fired,preflighting;
    long nextAlert;
    // Keep the original alert cooldown. Allow at most one independent streak inside it.
    sealed record Followup(long After,long Until,Reading Last,string[] Digests,PhysicalReview Track)
    {
        internal long Previous=After;
    }
    Followup? retry;
    internal bool Disagreed {get;private set;}
    internal bool Rechecking=>retry!=null;
    internal bool PhysicalOnly {get;private set;}
    static string Hash(Frame frame)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(frame.Jpeg));
    internal bool NewFrames(TerraCase c)
    {
        var r=retry;
        return r==null || (c.View==r.Last.View && c.Frames[0].At>r.After && c.Frames[2].At<r.Until &&
            !c.Frames.Any(f=>r.Digests.Contains(Hash(f))));
    }
    internal void AbandonOpinion(){fired=false;Gap();}
    internal bool StillSupported(Decision original,Reading[] views,Guid id,Frame frame)
    {
        long prior=support?.At??lastAt;
        var row=views.FirstOrDefault(v=>v.View==original.Reading.View);
        if(!revoked && fired && Current==original && work==id && frame.At-prior is >0 and <4200 &&
            frame.At-lastAt<TerraResult.ReviewMs+TerraResult.LocalMs &&
            row!=null && !row.Occluded && row.OcclusionCheck==null &&
            (support==null || !support.Jpeg.AsSpan().SequenceEqual(frame.Jpeg)))
        {
            bool consistent;
            if(original.Route==Route.Nozzle || original.Route==Route.Displaced && row.View is -1 or 0)
                consistent=(physical??=new()).Follow(original.Reading,row,frame,settings.Box,frame.At-prior);
            else
            {
                var check=hybrid.Next([row],_=>false);
                consistent=check?.Triggered==true && check.Route==original.Route && TerraResult.LocalKind(check)==TerraResult.LocalKind(original);
            }
            if(consistent)
            {support=frame;return true;}
        }
        revoked=true;
        return false;
    }
    internal bool FinalEvidence(Decision decision,Reading[] rows,Guid id,Frame frame,TerraResult? answer)
    {
        if(!StillSupported(decision,rows,id,frame))return false;
        if(decision.Route!=Route.Nozzle)return true;
        return LatestNozzle!=null && (answer is not {Verdict:"defect"} ||
            answer.Kind==TerraResult.LocalKind(decision) || answer.Kind==LatestNozzle);
    }
    readonly Hybrid hybrid=new(settings);
    public RepeatProtection Protection {get;}=new(settings);
    public Decision? Current {get;private set;}
    public int Count=>Current?.Count??0;
    public bool Latched=>fired;
    public bool Suppressed {get;private set;}
    public void Gap() { physical=null;support=null;revoked=false;retry=null;hybrid.Clear();Current=null;lastAt=0;Suppressed=false; }

    public void Observe(Job job,long now)
    {
        Protection.Observe(job,now);
        if(job.Ended || job.Paused || (previous is { } p && p.File!=job.File && job.Running))
        { fired=false; nextAlert=0; }
        if(!job.Analyzable || previous is not { Analyzable:true } prior || !job.Continues(prior)) Gap();
        previous=job;
    }

    public bool Sample(Job job,Reading[] views,long at,byte[]? fingerprint=null,Guid workId=default,Frame? capture=null)
    {
        if(work!=workId){Gap();work=workId;nextAlert=0;}
        Observe(job,at);
        if(retry!=null && at>=retry.Until)Gap();
        if(retry!=null)
        {
            if(at<=retry.After)return false;
            views=views.Where(v=>v.View==retry.Last.View).ToArray();
            if(capture==null || capture.At!=at || views.Length!=1 || views[0].Occluded || views[0].OcclusionCheck!=null ||
               retry.Digests.Contains(Hash(capture)) || views[0].Evidence<Physical.Carried ||
               !retry.Track.Follow(retry.Last,views[0],capture,settings.Box,at-retry.Previous))
            {Gap();return false;}
            retry.Previous=at;
        }
        if(!job.Analyzable || fired || (at<nextAlert && retry==null) || views.Length==0 ||
            views.Select(v=>v.View).Distinct().Count()!=views.Length ||
            views.Any(v=>v.Risk is <0 or >1 || !float.IsFinite(v.Risk) ||
                (settings.Dual && (v.Light==null || v.Standard==null)) ||
                (v.Light is float a && (!float.IsFinite(a) || a<0 || a>1)) ||
                (v.Standard is float b && (!float.IsFinite(b) || b<0 || b>1))))
        {
            Gap();return false;
        }
        if(lastAt!=0 && at-lastAt>5500)Gap();
        if(at<=lastAt)return false;
        lastAt=at;
        Suppressed=false;
        Current=hybrid.Next(views,v=>{
            if(!Protection.Same(v,fingerprint,at))return false;
            Suppressed=true;
            return true;
        });
        if(Current?.Triggered!=true)return false;
        if(retry!=null && (Current.Route is not (Route.Nozzle or Route.Displaced) || !retry.Track.Ready))
        {Gap();return false;}
        fired=true;
        return true;
    }

    public async Task<Outcome> Respond(Job trigger, Func<bool> fresh,CancellationToken ct,Func<Task>? wait=null,TerraCase? request=null,TerraResult? answer=null,
        Func<CancellationToken,Task<bool>>? verifyLatest=null)
    {
        if(preflighting || !fired || !trigger.Analyzable || Current?.Triggered!=true) return Outcome.Ignored;
        var opt=settings.Terra;
        long comparedAt=Environment.TickCount64;
        var latest=support;
        long verifiedAt=latest?.At??0;
        bool paired=request is {Frames.Length:3} && physical is {Ready:true} && physical.Independent(request);
        bool relevant=!revoked && latest!=null && opt is {Enabled:true,Valid:true} && opt.Until>DateOnly.FromDateTime(DateTime.Today) &&
            request!=null && answer!=null && request.Job==work && request.Frames.Length==3 && request.Frames[1].At==lastAt &&
            request.Profile==opt.Profile && request.Box==settings.Box && opt.Allows(request.Profile,request.Box,request.Frames[1]) &&
            opt.Allows(request.Profile,request.Box,latest) && verifiedAt>request.Frames[2].At &&
            !request.Frames.Any(f=>f.Jpeg.AsSpan().SequenceEqual(latest.Jpeg)) &&
            (Current.Route!=Route.Nozzle || paired) &&
            NewFrames(request) && answer.Relevant(request,Current,comparedAt,verifiedAt);
        bool comparable=relevant && answer!.Comparable(request!,Current,comparedAt,verifiedAt);
        // A validated abstention is neutral. Never treat errors as an abstention,
        // or overrule a clear normal vote with an inconclusive follow-up.
        PhysicalOnly=relevant && retry==null && paired && Current.Route is Route.Nozzle or Route.Displaced &&
            answer is {VerifiedUncertain:true,Verdict:"uncertain",Kind:"none"};
        bool confirmed=PhysicalOnly || comparable && (answer!.Confirms(request!,Current,comparedAt,verifiedAt) ||
            Current.Route==Route.Nozzle && answer.Verdict=="defect" && answer.Kind==LatestNozzle);
        Disagreed=comparable && !confirmed;
        if(!trigger.PauseAllowed || !settings.AutoPause || (opt?.Enabled==true && !confirmed))
        {
            bool initial=retry==null && lastAt>=nextAlert;
            if(initial)nextAlert=lastAt+60000;
            fired=false;
            var review=physical;
            Gap();
            if(initial && Disagreed && answer?.Verdict=="normal" && paired && review?.Latest is {} anchor && opt?.Recheck==true &&
                settings.AutoPause && trigger.PauseAllowed && fresh())
            {
                retry=new(verifiedAt,comparedAt+12000,anchor,review.Used(request!),new());
            }
            return Outcome.Alert;
        }
        // Keep the active evidence until the last frame has been rechecked.
        Job check;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        if(confirmed)limit.CancelAfter(TerraResult.PreflightMs);
        preflighting=true;
        try
        {
            await printer.ConfirmIdentity(limit.Token).WaitAsync(limit.Token);
            check=await printer.Detail(limit.Token).WaitAsync(limit.Token);
            if(!fired || Current?.Triggered!=true || !check.PauseAllowed || !check.Continues(trigger) || !fresh() ||
                verifyLatest!=null && !await verifyLatest(limit.Token) ||
                (settings.Terra is {Enabled:true} active && (active.Until<=DateOnly.FromDateTime(DateTime.Today) ||
                    limit.IsCancellationRequested || !answer!.CurrentAt(Environment.TickCount64,verifiedAt))))
            {Observe(check,Environment.TickCount64);return Outcome.Changed;}
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested && limit.IsCancellationRequested){return Outcome.Changed;}
        finally {preflighting=false;fired=false;Gap();}
        ct.ThrowIfCancellationRequested();
        if(!fresh())return Outcome.Changed;
        fired=true;
        // A lost HTTP response does not prove the command failed. Never resend it.
        try { await printer.Pause(ct); }
        catch(Exception) when(!ct.IsCancellationRequested) { }
        for(int i=0; i<20; i++)
        {
            await (wait?.Invoke() ?? Task.Delay(1000,ct));
            try
            {
                var now=await printer.Detail(ct);
                if(now.File!=trigger.File || now.Ended) return Outcome.Unconfirmed;
                if(now.Paused && now.Continues(trigger)) { Observe(now,Environment.TickCount64);return Outcome.Paused; }
            }
            catch(Exception) when(!ct.IsCancellationRequested) { }
        }
        return Outcome.Unconfirmed;
    }
}

internal sealed class Advisory
{
    string? candidate;
    int count;
    long last;
    readonly System.Collections.Generic.Dictionary<string,long> next=new();
    public void Reset(){candidate=null;count=0;last=0;}
    public string? Observe(Reading r,long at)
    {
        bool following=r.FollowsHead && r.Evidence==Physical.Tracking;
        string? signal=following?"노즐 아래 동반 이동 · 출력물 부착 상태를 확인하세요.":
            r.ShiftHeld?"출력물 위치 변화 지속 · 베드 이탈 여부를 확인하세요.":
            r.KnownConflict?"정상 사례 유사 · 단독 고점 확인 필요":
            r.Kind is {} type && type!="내 정상 사례 유사"?type+" · 확대 영역을 확인하세요.":null;
        count=signal!=null && signal==candidate && at>last && at-last<=5500?count+1:1;
        last=at;candidate=signal;
        if(signal==null || (following?count<2:!r.ShiftHeld && count<3) ||
            (next.TryGetValue(signal,out var until) && at<until))return null;
        next[signal]=at+(r.KnownConflict?600000:60000);
        return signal;
    }
}

internal sealed class AnalysisPace
{
    // Backpressure covers both queue delay and computation. Never relax the
    // camera freshness or evidence-continuity limits to accommodate load.
    internal static readonly SemaphoreSlim Slots=new(Math.Max(1,Environment.ProcessorCount/2));
    double average;
    public void Record(long elapsed)=>average=average==0?elapsed:average*.75+elapsed*.25;
    public int Interval(bool focus)
    {
        int target=focus?1000:2000;
        return Math.Clamp((int)Math.Ceiling(average*1.3/250)*250,target,target*2);
    }
}

internal sealed class WatchSession(ICameraPrinter printer,Settings settings,Action<Update> update,Action<Frame?> display,
    Action<string> note,Func<Mobile>? notifications=null,Archive? store=null,Guid profile=default,Func<string>? alias=null,IImageAdvisor? terra=null)
{
    Frame? latest,preceding;
    readonly StudyRun study=new(store??Archive.Local,profile,settings,note);
    internal string Learning=>study.Status;
    string advisorStatus=settings.Terra?.Enabled==true?"보조 AI 대기":"로컬 판정";
    internal string AdvisorStatus
    {
        get=>advisorStatus+(Focused?(Detector.Rechecking?" · 새 근거 재확인":" · 로컬 집중 확인"):"");
        private set=>advisorStatus=value;
    }
    internal Guid ActiveJob {get;private set;}
    Guid audited;
    long focusUntil;
    internal bool Focused=>Now<focusUntil;
    readonly System.Collections.Generic.Queue<(Incident Sample,byte[] Bytes)> recent=new();
    internal (Incident Sample,byte[] Bytes)[] Recent(){lock(recent)return recent.ToArray();}
    void Remember(Frame frame,Reading reading)
    {
        if(study.Id==default)return;
        lock(recent)
        {
            var mark=Incident.Create("감시 장면",reading,DateTimeOffset.Now) with {
                JobId=study.Id,Profile=profile,Origin="live",AnalysisProcessing=frame.AnalysisProcessing};
            recent.Enqueue((mark,frame.Jpeg));
            while(recent.Count>24 || recent.Count>1 && recent.Sum(x=>x.Bytes.Length)>12_000_000)recent.Dequeue();
        }
    }
    public Guard Detector {get;}=new(printer,settings);
    int epoch;
    public volatile bool Armed,Automatic;
    readonly VideoBuffer video=new();
    readonly Archive archive=store??Archive.Local;
    public TimeLapse? Lapse {get;private set;}
    volatile bool recording;
    Task saving=Task.CompletedTask, sending=Task.CompletedTask;
    static long Now=>Environment.TickCount64;
    static bool Fresh(Frame? f)=>f!=null && Now-f.At is >=0 and <4200;

    async Task Camera(CancellationToken ct)
    {
        bool failing=false;
        while(!ct.IsCancellationRequested)
        {
            try
            {
                long decoded=0;
                await printer.ReadCamera(jpeg=>{
                    long now=Now;
                    if(now-decoded<245)return;
                    var prev=Volatile.Read(ref latest);
                    if(prev!=null && jpeg.AsSpan().SequenceEqual(prev.Jpeg))
                    {
                        if(!Fresh(prev))throw new System.IO.IOException("영상이 멈췄습니다.");
                        return;
                    }
                    var frame=new Frame(jpeg,Frame.Decode(jpeg),now);
                    if(settings.Stabilize)frame=frame with {Adjusted=Frame.Prepare(frame.Image,true)};
                    decoded=now;
                    if(recording && Armed)video.Push(frame);
                    Volatile.Write(ref latest,frame);
                    display(frame);
                    if(failing){note("카메라 연결 복구");failing=false;}
                },ct);
            }
            catch(Exception) when(!ct.IsCancellationRequested)
            {
                Interlocked.Increment(ref epoch);
                Volatile.Write(ref latest,null);
                display(null);
                if(!failing)note("영상 수신 중단 · 자동으로 다시 연결합니다.");
                failing=true;
                await Task.Delay(2800,ct);
            }
        }
    }

    async Task<Shot[]> Collect(Frame trigger,CancellationToken ct)
    {
        if(!settings.Clips)return [];
        try {await Task.Delay((int)Math.Clamp(trigger.At+30000-Now,0,30000),ct);}
        catch(OperationCanceledException){}
        return video.Around(trigger);
    }

    async Task SaveClip(Incident item,Frame frame,Task<Shot[]> captured)
    {
        try
        {
            var frames=await captured;
            if(frames.Length<2){note("영상 길이 부족 · 감지 사진만 저장했습니다.");return;}
            archive.AddClip(item,frames,frame.Image.PixelWidth,frame.Image.PixelHeight,settings);
            note($"감지 영상 저장 · {(frames[^1].At-frames[0].At)/1000.0:0.#}초");
        }
        catch(ArchiveFull){note("보관 한도 도달 · 사진만 저장했습니다. 보호 자료와 한도를 확인하세요.");}
        catch(Exception){note("감지 영상 저장 실패 · 저장 공간을 확인하세요.");}
    }
    async Task Notify(string message,Frame frame,CancellationToken ct)
    {
        try
        {
            if(notifications==null)return;
            string text=alias==null?message:$"[{alias()}] {message}";
            foreach(string result in await notifications().Send(text,frame.Jpeg,ct))note(result);
        }
        catch(Exception){note("휴대폰 알림 전송 실패");}
    }
    sealed record Opinion(string Summary,TerraCase? Request=null,TerraResult? Answer=null);
    sealed record Pending(Guid Id,Job Job,Frame Frame,Reading Reading,Decision? Trigger,Reading[] Views,int Epoch,
        DateTimeOffset Time,CancellationTokenSource Stop,Task<Opinion> Result)
    {
        public bool Supported=true;
    }
    // Only the monitor loop owns the guard. The background task returns data and never calls a printer.
    readonly SemaphoreSlim adviserSlot=new(1,1);
    async Task<Opinion> Consult(Guid id,Job job,Reading reading,Frame? before,Frame frame,bool audit,int seen,CancellationToken ct)
    {
        if(terra==null || id==default || before==null || reading.Occluded || reading.OcclusionCheck!=null)
            return new("보조 AI · 가림 또는 연속 장면 부족");
        if(!adviserSlot.Wait(0))return new("보조 AI · 이전 요청 종료 대기");
        try
        {
            while(Now-frame.At<950 && Volatile.Read(ref latest)?.At<=frame.At && Armed)await Task.Delay(45,ct);
            var after=Volatile.Read(ref latest);
            if(!Armed || seen!=Volatile.Read(ref epoch) || after==null || after.At<=frame.At || !Fresh(frame))
                return new("보조 AI · 새 영상 대기");
            var req=new TerraCase(Guid.NewGuid(),id,profile,settings.Box,[before,frame,after],job.Layer,job.Total,settings.Initial(job),audit,reading.View);
            if(!Detector.NewFrames(req))return new("보조 AI · 새 장면 부족");
            ct.ThrowIfCancellationRequested();
            var answer=(await terra.Ask(req,ct)) with {ReceivedAt=Now};
            if(ct.IsCancellationRequested || !Armed || seen!=Volatile.Read(ref epoch) || answer.ReceivedAt-frame.At is <0 or >=TerraResult.ReviewMs || answer.Id!=req.Id ||
                answer.Job!=id || answer.At!=frame.At || answer.Box!=req.Box || answer.View!=req.View || answer.Audit!=audit)
                return new("보조 AI · 만료된 응답 제외");
            return new((audit?"첫층 점검 · ":"보조 AI · ")+answer.Summary,req,answer);
        }
        catch(OperationCanceledException){return new("보조 AI · 응답 시간 초과");}
        catch(Exception){return new("보조 AI · 연결 오류");}
        finally{adviserSlot.Release();}
    }

    async Task<long> Act(Inspector inspector,Frame examined,Guard guard,Job job,Decision decision,Reading[] views,Frame frame,int seen,CancellationToken ct,
        Opinion? opinion=null,bool supported=true,DateTimeOffset? detected=null)
    {
        var reading=decision.Reading with {Reason=decision.Reason};
        note($"불량 의심 · {decision.Reason} · {reading.Detail} · {reading.Signals}");
        var time=detected??DateTimeOffset.Now;
        var captured=Collect(frame,ct);
        var reply=opinion??new Opinion("보조 AI 미요청 · 알림 전용");
        string? local=null;
        if(settings.Terra?.Enabled==true)
        {
            AdvisorStatus=reply.Summary+(supported?"":" · 로컬 근거 소멸");
            local=(TerraResult.LocalKind(decision) is {} kind?TerraClient.Display(kind):decision.Name)+" 의심";
            if(supported && guard.LatestNozzle is {} latestKind && latestKind!=TerraResult.LocalKind(decision))
                local+=" → "+TerraClient.Display(latestKind)+" 지속";
            if(supported && guard.AwaitingPair)advisorStatus+=" · 연속 근거 부족";
            AdvisorStatus=$"로컬 {local} · "+advisorStatus;
            note(AdvisorStatus);
        }
        bool verified=false;
        bool Ready()
        {
            var live=Volatile.Read(ref latest);
            return Armed && seen==Volatile.Read(ref epoch) && Fresh(live) && (!verified || ReferenceEquals(live,examined)) &&
                (reply.Request==null?Fresh(frame):study.Id==reply.Request.Job && settings.Terra!.Allows(profile,settings.Box,live!));
        }
        async Task<bool> VerifyLatest(CancellationToken token)
        {
            // An identity/status request can take several camera intervals. Catch up
            // within the existing deadlines, never actuate on an unscored newer image.
            for(int n=0;n<3 && !ReferenceEquals(examined,Volatile.Read(ref latest));n++)
            {
                await AnalysisPace.Slots.WaitAsync(token);
                try
                {
                    var newest=Volatile.Read(ref latest);
                    if(newest==null || !Ready() || newest.At<=examined.At ||
                        newest.Image.PixelWidth!=examined.Image.PixelWidth || newest.Image.PixelHeight!=examined.Image.PixelHeight ||
                        newest.Jpeg.AsSpan().SequenceEqual(examined.Jpeg))return false;
                    var rows=inspector.Check(newest.Image,job,newest.At,newest.Adjusted);
                    examined=newest;
                    if(!guard.FinalEvidence(decision,rows,study.Id,newest,reply.Answer))return false;
                }
                finally {AnalysisPace.Slots.Release();}
            }
            verified=true;
            return !token.IsCancellationRequested && Ready();
        }
        Outcome result;
        try
        {
            result=await guard.Respond(job,Ready,ct,request:reply.Request,answer:supported?reply.Answer:null,verifyLatest:VerifyLatest);
        }
        catch(Exception) when(!ct.IsCancellationRequested){result=Outcome.Unconfirmed;}
        if(guard.PhysicalOnly && result==Outcome.Paused)AdvisorStatus+=" · 이탈·뭉침 지속으로 정지";
        if(guard.Disagreed && !Focused)focusUntil=Now+12000;
        string message=result switch {
            Outcome.Alert=>guard.Disagreed?"판정 불일치 · 정지 보류":"불량 의심 · 알림 전용"+(settings.Terra?.Enabled==true?" · "+AdvisorStatus:""),
            Outcome.Paused=>guard.PhysicalOnly?"자동 일시정지 확인 · 보조 판단 보류, 이탈·뭉침 지속":"자동 일시정지 확인",
            Outcome.Changed=>"작업 또는 영상 변경 · 정지 생략",
            _=>"일시정지 미확인 · 프린터를 확인하세요"
        };
        if(!guard.Disagreed)focusUntil=0;
        if(result==Outcome.Alert && settings.Terra?.Enabled==true)advisorStatus+=" · 알림만";
        if(result==Outcome.Paused)job=job with {Status="pause"};
        if(decision.Route is Route.Nozzle or Route.Displaced) message+=" · "+decision.Name;
        var item=Incident.Create(message,reading,time) with {Profile=profile,JobId=study.Id,Origin="incident",LocalSuggestion=local,Disagreement=guard.Disagreed,TerraSuggestion=opinion==null?null:reply.Answer?.Summary??reply.Summary,AnalysisProcessing=frame.AnalysisProcessing};
        var details=guard.Disagreed?" · "+AdvisorStatus:"";
        sending=Task.WhenAll(sending,Notify($"{message}{details} · {decision.Reason} · 위험 지수 {reading.Risk:P0}",frame,ct));
        try
        {
            archive.Add(item,frame.Jpeg,settings);
            if(result==Outcome.Paused)
            {
                guard.Protection.Confirm(item.Id,job,views,RepeatProtection.Fingerprint(frame.Preview));
                note("오탐이면 검토·학습에서 ‘정상 · 오탐’을 저장한 후 직접 재개하세요.");
            }
            if(settings.Clips)saving=Task.WhenAll(saving,SaveClip(item,frame,captured));
        }
        catch(ArchiveFull){note("보관 한도 도달 · 새 감지 기록을 저장하지 못했습니다. 보호 자료와 한도를 확인하세요.");}
        catch(Exception){note("감지 기록 저장 실패 · 폴더 및 디스크 공간을 확인하세요.");}
        update(new(job,message,reading.Risk,decision.Count,true,true,reading,decision.Required));
        return examined.At;
    }

    public async Task Run(Job first,Vision model,CancellationToken ct)
    {
        using var second=settings.Dual?new Vision(!settings.Standard):null;
        var inspector=new Inspector(settings,model,second,archive,profile);
        var pace=new AnalysisPace();
        CancellationTokenSource? cameraStop=null;
        Task camera=Task.CompletedTask;
        async Task SetCamera(bool needed)
        {
            if(needed==(cameraStop!=null))return;
            if(needed)
            {
                cameraStop=CancellationTokenSource.CreateLinkedTokenSource(ct);
                camera=Camera(cameraStop.Token);
                return;
            }
            cameraStop!.Cancel();
            try {await camera;}catch(OperationCanceledException){}
            finally {cameraStop.Dispose();cameraStop=null;}
            Volatile.Write(ref latest,null);
            display(null);
        }
        if(settings.Film.Enabled)Lapse=new(archive,profile,settings.Film,note);
        bool hadJob=false,waiting=false;
        var guard=Detector;
        bool lost=false,previewed=false,analysisFailed=false;
        int seen=0;
        string lastState="";
        var advice=new Advisory();
        int learned=0,regional=0;
        long previousSample=0,lastIdentity=Now;
        Job? job=first,prior=null;
        long validAt=Now;
        Pending? pending=null;
        void Withdraw()
        {
            if(pending is not {} p)return;
            pending=null;p.Stop.Cancel();p.Stop.Dispose();
            if(p.Trigger!=null)guard.AbandonOpinion();
            AdvisorStatus="보조 AI · 상태 변경으로 검토 취소 · 정지 보류";
            if(p.Trigger!=null && Armed && !ct.IsCancellationRequested)note(AdvisorStatus);
        }
        void Reset(){Withdraw();focusUntil=0;guard.Gap();inspector.Reset();advice.Reset();preceding=null;}
        void Request(Job current,Frame frame,Reading reading,Decision? trigger,Reading[] views)
        {
            var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter((int)Math.Clamp(TerraResult.ReviewMs-(Now-frame.At),1,TerraResult.ReviewMs));
            AdvisorStatus=trigger==null?"첫층 점검 중 · 로컬 감시 계속":"로컬 불량 의심 · 보조 AI 확인 중";
            var task=Consult(study.Id,current,reading,preceding,frame,trigger==null,seen,stop.Token);
            pending=new(study.Id,current,frame,reading,trigger,views,seen,DateTimeOffset.Now,stop,task);
        }
        try
        {
            while(!ct.IsCancellationRequested)
            {
                long tick=Now,priorStatusAt=validAt;
                int interval=2000;
                try
                {
                    if(lost || Now-lastIdentity>45000)
                    {
                        await printer.ConfirmIdentity(ct);
                        lastIdentity=Now;
                    }
                    job??=await printer.Detail(ct);
                    validAt=Now;
                    if(lost){note("프린터 상태 다시 확인됨");lost=false;}
                }
                catch(Exception ex) when(!ct.IsCancellationRequested)
                {
                    Reset();
                    study.Interrupt("상태 확인 중단");
                    if(!lost)note($"상태 조회 실패 · {ex.GetType().Name} · 제어 보류");
                    lost=true;
                    update(new(prior,$"상태 재확인 중 · {(Now-validAt)/1000}초 전 정보",Warning:true,Stale:true));
                    job=null;
                    await Task.Delay(2400,ct);
                    continue;
                }
                try
                {
                    if(lastState!=job.Label){lastState=job.Label;note("프린터 · "+lastState);}
                    bool earlyOnly=job.Starting && settings.Initial(job);
                    bool eligible=job.Analyzable || earlyOnly;
                    if(prior!=null && (!eligible || !job.Continues(prior)))
                    {
                        Reset();
                        if(saving.IsCompleted || (eligible && !job.Continues(prior)))video.Clear();
                    }
                    prior=job;
                    bool feedbackPending=guard.Protection.Marked;
                    guard.Observe(job,Now);
                    if(feedbackPending && guard.Protection.Remaining(Now)>0)
                        note("출력 재개 확인 · 동일 오탐에 한해 60초 동안 재정지 유예");
                    if(Armed)
                    {
                        // An end status and a camera failure can land in the same poll.
                        if(seen!=Volatile.Read(ref epoch))study.Interrupt("영상 중단");
                        if(previousSample>0 && (Now-priorStatusAt>5500 || Now-tick>=4200 || Now-previousSample>5500))
                            study.Interrupt("분석 지연");
                        if(job.Ended && (previousSample==0 || !Fresh(Volatile.Read(ref latest))))study.Interrupt("완료 직전 영상 미확인");
                        study.Observe(job);
                        if(study.Id!=ActiveJob){ActiveJob=study.Id;preceding=null;focusUntil=0;AdvisorStatus=settings.Terra?.Enabled==true?"보조 AI 대기":"로컬 판정";if(ActiveJob!=default)lock(recent)recent.Clear();}
                        if(Lapse!=null){Lapse.JobId=study.Id;Lapse.Observe(job);}
                        if(!job.CameraOnly && (job.Starting || job.Running || job.Paused))
                        {
                            if(!hadJob && Automatic)note("Auto · 출력 확인, 감시 시작");
                            hadJob=true;
                        }
                        else if(hadJob && job.Ended)
                        {
                            hadJob=false;
                            if(!Automatic)Armed=false;
                            note(Automatic?"Auto · 감시 종료, 다음 출력 대기":"이번 작업 감시 종료 · 미리보기");
                        }
                    }
                    bool active=Armed;
                    bool idle=active && Automatic && job.Ended;
                    recording=settings.Clips && active && (eligible || !saving.IsCompleted);
                    if(waiting!=idle)
                    {
                        waiting=idle;Reset();previousSample=0;
                        if(!idle)Volatile.Write(ref latest,null);
                    }
                    await SetCamera(!idle || !saving.IsCompleted);
                    var frame=Volatile.Read(ref latest);
                    if(seen!=Volatile.Read(ref epoch)){study.Interrupt("영상 중단");Reset();seen=Volatile.Read(ref epoch);}
                    if(idle)
                    {
                        update(new(job,"Auto 대기 · 다음 출력 시 감시",Waiting:true));
                    }
                    else if(!Fresh(frame))
                    {
                        if(frame!=null)study.Interrupt("영상 멈춤");
                        Reset();
                        update(new(job,frame==null?"카메라 연결 중":"영상 멈춤 · 판정 보류",Warning:true));
                    }
                    else if(!active)
                    {
                        Reset();
                        if(!previewed)
                        {
                            await AnalysisPace.Slots.WaitAsync(ct);
                            try {_=inspector.Check(frame!.Image,job,frame.At,frame.Adjusted);}
                            finally {AnalysisPace.Slots.Release();}
                            inspector.Reset();previewed=true;note("로컬 AI와 카메라 확인 완료");
                        }
                        update(new(job,"미리보기 · 감시 꺼짐"));
                    }
                    else if(!eligible)
                    {
                        if(job.Starting)Lapse?.Sample(job,frame!,0);
                        string? info=guard.Protection.PendingId==null?null:guard.Protection.Marked?
                            "오탐 등록 완료 · 직접 재개하면 같은 장면을 60초 유예합니다.":"오탐이면 검토·학습에서 ‘정상 · 오탐’을 저장한 후 직접 재개하세요.";
                        update(new(job,job.Paused?"일시정지 · 판정 대기":job.Ended?"대기 중 · 출력 시 자동 감시":job.Status=="error"?"프린터 오류 · 확인 필요":"출력 진행 확인 중",Warning:job.Status=="error",Protection:info));
                    }
                    else if(guard.Latched && pending?.Trigger==null)
                    {
                        Lapse?.Sample(job,frame!,0);
                        update(new(job,"정지 미확인 · 직접 확인 필요",Warning:true));
                    }
                    else if(frame!.At!=previousSample)
                    {
                        long queued=Now;
                        await AnalysisPace.Slots.WaitAsync(ct);
                        Reading[] views;
                        try
                        {
                            frame=Volatile.Read(ref latest);
                            if(!Fresh(frame) || !Armed || Now-validAt>4200 || seen!=Volatile.Read(ref epoch))
                            {
                                study.Interrupt("분석 지연");Reset();
                                update(new(job,"분석 지연 · 새 영상과 상태 대기",Warning:true));
                                job=null;
                                continue;
                            }
                            if(frame!.At-previousSample>5500)inspector.Reset();
                            views=inspector.Check(frame.Image,job,frame.At,frame.Adjusted);
                        }
                        finally {pace.Record(Now-queued);AnalysisPace.Slots.Release();}
                        if(inspector.ExampleCount!=learned || inspector.Regions.Entries.Count!=regional)
                        {
                            learned=inspector.ExampleCount;
                            note($"이 기기에서 학습한 사례 {learned}장 반영");
                            var samples=inspector.Regions.Samples();
                            bool changed=regional!=inspector.Regions.Entries.Count;
                            regional=inspector.Regions.Entries.Count;
                            if(changed)
                                note($"부위별 학습 준비 · 출력물 {samples.Count(e=>e.View==Observation.Part)} · 노즐 {samples.Count(e=>e.View==Observation.Nozzle)} · 경로 {samples.Count(e=>e.View==Observation.Path)} · 정지 판정 미사용");
                        }
                        if(analysisFailed){note("영상 분석 복구");analysisFailed=false;}
                        previousSample=frame.At;
                        if(!Fresh(frame) || seen!=Volatile.Read(ref epoch) || !Armed)
                        {
                            study.Interrupt("분석 지연");Reset();
                            update(new(job,"새 영상 대기 중"));
                        }
                        else
                        {
                            int remaining=guard.Protection.Remaining(Now);
                            var key=remaining>0?RepeatProtection.Fingerprint(frame.Preview):null;
                            bool checking=pending?.Trigger!=null;
                            if(pending is {Trigger:{} original} activeCheck)
                                activeCheck.Supported&=settings.Terra!.Allows(profile,settings.Box,frame) &&
                                    guard.StillSupported(original,views,study.Id,frame);
                            bool triggered=!earlyOnly && !checking && guard.Sample(job,views,frame.At,key,study.Id,frame);
                            var current=checking?null:guard.Current;
                            var reading=current?.Reading??views.Select(v=>v.Fuse()).MaxBy(v=>v.Risk)!;
                            bool suspect=views.Any(v=>v.Risk>=settings.Threshold/100f || v.Moved || v.Evidence!=Physical.None || v.Pattern==Texture.Growing);
                            bool checkType=reading.Kind!=null && reading.Kind!="내 정상 사례 유사";
                            interval=pace.Interval(reading.Early || suspect || checkType || Focused || pending!=null);
                            string msg=checking?"보조 판정 대기 · 로컬 분석 중":Focused && !triggered?"판정 불일치 · 집중 확인 중":earlyOnly?"진행률 0% · 관찰만":triggered?current!.Name+" · 불량 감지":guard.Count>0?current!.Name+" · 확인 중":
                                guard.Suppressed?"동일 오탐 · 정지 유예":reading.KnownConflict?"정상 사례 유사 · 단독 정지 보류":reading.ShiftHeld?"위치 변화 지속":reading.Moved?"이동 의심 · 재확인 중":
                                reading.Pattern==Texture.Growing?"엉킴 재확인 중":
                                checkType?"불량 유형 재확인 중":suspect?"집중 관찰 중":reading.Early?"초반 집중 감시":"정상 감시 중";
                            string? protection=remaining>0?$"같은 장면의 재정지 유예 {remaining}초 · 다른 이상은 계속 판정합니다.":null;
                            bool warning=reading.Risk>=settings.Threshold/100f || reading.FollowsHead || reading.ShiftHeld;
                            update(new(job,msg,reading.Risk,guard.Count,warning,false,reading,current?.Required??settings.Required,Protection:protection,PeriodMs:interval));
                            string? advisory=triggered || checking?null:advice.Observe(reading,frame.At);
                            string marker=triggered?(current!.Route is Route.Nozzle or Route.Displaced?
                                "불량 감지 · "+current.Name:"불량 감지"):advisory??"";
                            Remember(frame,reading);
                            if(!earlyOnly)study.Sample(frame,views,reading,triggered || advisory!=null);
                            // In the app only the completion-gated path can promote a normal.
                            Lapse?.Sample(job,frame,reading.Risk,marker,false,reading);
                            string? earlySuggestion=null;
                            var evidence=frame;var evaluated=reading;var stamp=DateTimeOffset.Now;
                            if(pending is {} p && (!p.Supported || p.Result.IsCompleted || p.Stop.IsCancellationRequested) &&
                                // A response can arrive while this image is being scored. Wait for the next capture.
                                (!p.Supported || !p.Result.IsCompletedSuccessfully || p.Result.Result.Answer is not {} vote || !(vote.Visible || vote.VerifiedUncertain) ||
                                    frame.At>vote.ReceivedAt && (p.Trigger==null || !guard.AwaitingPair) || Now-vote.ReceivedAt>=TerraResult.LocalMs))
                            {
                                bool same=p.Id==study.Id && p.Epoch==seen && job.Continues(p.Job) && job.Analyzable &&
                                    seen==Volatile.Read(ref epoch) && Fresh(frame) && p.Supported;
                                pending=null;
                                if(!p.Result.IsCompleted)p.Stop.Cancel();
                                var reply=same && p.Result.IsCompleted?await p.Result:new Opinion("보조 AI · 유효한 응답 없음");
                                p.Stop.Dispose();
                                if(p.Trigger!=null)
                                {
                                    previousSample=await Act(inspector,frame,guard,job,p.Trigger,p.Views,p.Frame,p.Epoch,ct,reply,same && p.Supported,p.Time);
                                }
                                else
                                {
                                    AdvisorStatus=reply.Summary;
                                    note(AdvisorStatus);
                                    if(reply.Answer is {Verdict:"defect",Visible:true,Audit:true} earlyVote && earlyVote.CurrentAt(Now,frame.At))
                                    {
                                        focusUntil=frame.At+12000;
                                        earlySuggestion=reply.Answer.Summary;
                                        AdvisorStatus="로컬 저위험 · "+advisorStatus;
                                        study.Interrupt("초반 점검 의심");
                                        advisory=AdvisorStatus+" · 알림 전용";
                                        evidence=p.Frame;evaluated=p.Reading;stamp=p.Time;
                                    }
                                }
                            }
                            if(triggered)
                            {
                                // A low-risk audit is never a vote for a later high-risk trigger.
                                Withdraw();
                                if(settings.Terra?.Enabled==true && settings.AutoPause && job.PauseAllowed)Request(job,frame,reading,current!,views);
                                else previousSample=await Act(inspector,frame,guard,job,current!,views,frame,seen,ct);
                            }
                            else if(!checking && pending==null && !earlyOnly && settings.Terra is {Enabled:true,Audit:>0} && settings.Initial(job) &&
                                job.Running && preceding!=null && study.Id!=audited && reading.Risk<.4f && !reading.Moved && advisory==null &&
                                !reading.Occluded && reading.OcclusionCheck==null && views.All(v=>v.Risk<.4f && v.Evidence<Physical.Carried))
                            {
                                audited=study.Id;
                                Request(job,frame,reading,null,views);
                            }
                            if(advisory is {} movement)
                            {
                                update(new(job,movement,evaluated.Risk,guard.Count,true,true,evaluated,current?.Required??settings.Required));
                                try
                                {
                                    var incident=Incident.Create(movement,evaluated,stamp) with {Profile=profile,JobId=study.Id,Origin="incident",LocalSuggestion=earlySuggestion!=null?"저위험":null,Disagreement=earlySuggestion!=null,TerraSuggestion=earlySuggestion,AnalysisProcessing=evidence.AnalysisProcessing};
                                    archive.Add(incident,evidence.Jpeg,settings);
                                    if(settings.Clips && saving.IsCompleted)saving=SaveClip(incident,evidence,Collect(evidence,ct));
                                }
                                catch(Exception){note("감지 기록 저장 실패 · 보조 판정 사진을 저장하지 못했습니다.");}
                                if(sending.IsCompleted)sending=Notify(movement,evidence,ct);
                            }
                            preceding=triggered || reading.Occluded || reading.OcclusionCheck!=null?null:frame;
                        }
                    }
                }
                catch(Exception ex) when(!ct.IsCancellationRequested)
                {
                    Reset();
                    study.Interrupt("분석 중단");
                    if(!analysisFailed)note($"영상 분석 오류 · {ex.GetType().Name} · 정지 판정 보류");
                    analysisFailed=true;
                    update(new(job,"영상 분석 재시도 · 제어 보류",Warning:true));
                }
                job=null;
                var delay=Task.Delay((int)Math.Max(100,interval-(Now-tick)),ct);
                if(pending!=null && !pending.Result.IsCompleted)await Task.WhenAny(delay,pending.Result);
                else if(pending!=null)await Task.Delay(100,ct);
                else await delay;
            }
        }
        finally
        {
            Withdraw();
            await SetCamera(false);
            await Task.WhenAll(saving,sending,Lapse?.Complete()??Task.CompletedTask);
        }
    }
}
