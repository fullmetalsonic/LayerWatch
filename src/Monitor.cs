using System;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;

namespace LayerWatch;

internal record Settings(bool Standard=false, bool Wide=true, bool AutoPause=true, int Threshold=75, int Required=3,
    bool Dual=true,bool Early=true,bool Focus=true,bool Motion=true,bool Clips=true,bool AutoStart=true,Region? Area=null,
    int KeepDays=30,int LimitMb=1024,bool Pattern=true,LapseOptions? Timelapse=null,bool Stabilize=false)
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
    bool fired;
    long nextAlert;
    readonly Hybrid hybrid=new(settings);
    public RepeatProtection Protection {get;}=new(settings);
    public Decision? Current {get;private set;}
    public int Count=>Current?.Count??0;
    public bool Latched=>fired;
    public bool Suppressed {get;private set;}
    public void Gap() { hybrid.Clear();Current=null;lastAt=0;Suppressed=false; }

    public void Observe(Job job,long now)
    {
        Protection.Observe(job,now);
        if(job.Ended || job.Paused || (previous is { } p && p.File!=job.File && job.Running))
        { fired=false; nextAlert=0; }
        if(!job.Analyzable || previous is not { Analyzable:true } prior || !job.Continues(prior)) Gap();
        previous=job;
    }

    public bool Sample(Job job,Reading[] views,long at,byte[]? fingerprint=null)
    {
        Observe(job,at);
        if(!job.Analyzable || fired || at<nextAlert || views.Length==0 ||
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
        fired=true;
        return true;
    }

    public async Task<Outcome> Respond(Job trigger, Func<bool> fresh,CancellationToken ct,Func<Task>? wait=null)
    {
        if(!fired || !trigger.Analyzable || Current?.Triggered!=true) return Outcome.Ignored;
        if(!trigger.PauseAllowed || !settings.AutoPause)
        {
            nextAlert=lastAt+60000;
            fired=false;
            Gap();
            return Outcome.Alert;
        }
        Gap();
        // No command has been attempted yet. A failed preflight can safely
        // start a new sequence from zero when the connection recovers.
        fired=false;
        await printer.ConfirmIdentity(ct);
        var check=await printer.Detail(ct);
        if(!check.PauseAllowed || !check.Continues(trigger) || !fresh()) { Observe(check,Environment.TickCount64); return Outcome.Changed; }
        ct.ThrowIfCancellationRequested();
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
    Action<string> note,Func<Mobile>? notifications=null,Archive? store=null,Guid profile=default,Func<string>? alias=null)
{
    Frame? latest;
    public Guard Detector {get;}=new(printer,settings);
    int epoch;
    public volatile bool Armed,Automatic;
    public volatile bool LearnCurrent;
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
    async Task Act(Guard guard,Job job,Decision decision,Reading[] views,Frame frame,int seen,CancellationToken ct)
    {
        var reading=decision.Reading with {Reason=decision.Reason};
        note($"불량 의심 · {decision.Reason} · {reading.Detail} · {reading.Signals}");
        var time=DateTimeOffset.Now;
        var captured=Collect(frame,ct);
        Outcome result;
        try
        {
            result=await guard.Respond(job,()=>Armed && Fresh(frame) && seen==Volatile.Read(ref epoch) && Fresh(Volatile.Read(ref latest)),ct);
        }
        catch(Exception) when(!ct.IsCancellationRequested){result=Outcome.Unconfirmed;}
        string message=result switch {
            Outcome.Alert=>"불량 의심 · 알림 전용",
            Outcome.Paused=>"자동 일시정지 확인",
            Outcome.Changed=>"작업 또는 영상 변경 · 정지 생략",
            _=>"일시정지 미확인 · 프린터를 확인하세요"
        };
        if(result==Outcome.Paused)job=job with {Status="pause"};
        if(decision.Route is Route.Nozzle or Route.Displaced) message+=" · "+decision.Name;
        var item=Incident.Create(message,reading,time) with {Profile=profile,AnalysisProcessing=frame.AnalysisProcessing};
        sending=Notify($"{message} · {decision.Reason} · 위험 지수 {reading.Risk:P0}",frame,ct);
        try
        {
            archive.Add(item,frame.Jpeg,settings);
            if(result==Outcome.Paused)
            {
                guard.Protection.Confirm(item.Id,job,views,RepeatProtection.Fingerprint(frame.Preview));
                note("오탐이면 감지 기록에서 ‘정상 · 오탐’을 저장한 후 직접 재개하세요.");
            }
            if(settings.Clips)saving=Task.WhenAll(saving,SaveClip(item,frame,captured));
        }
        catch(ArchiveFull){note("보관 한도 도달 · 새 감지 기록을 저장하지 못했습니다. 보호 자료와 한도를 확인하세요.");}
        catch(Exception){note("감지 기록 저장 실패 · 폴더 및 디스크 공간을 확인하세요.");}
        update(new(job,message,reading.Risk,decision.Count,true,true,reading,decision.Required));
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
        int learned=0;
        long previousSample=0,lastIdentity=Now;
        Job? job=first,prior=null;
        Job? learningJob=null;
        long validAt=Now;
        void Reset(){guard.Gap();inspector.Reset();advice.Reset();}
        try
        {
            while(!ct.IsCancellationRequested)
            {
                long tick=Now;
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
                    if(LearnCurrent && Armed)
                    {
                        if(!job.Running || settings.AutoPause || Automatic || (learningJob!=null && !job.Continues(learningJob)))LearnCurrent=false;
                        else learningJob=job;
                    }
                    bool feedbackPending=guard.Protection.Marked;
                    guard.Observe(job,Now);
                    if(feedbackPending && guard.Protection.Remaining(Now)>0)
                        note("출력 재개 확인 · 동일 오탐에 한해 60초 동안 재정지 유예");
                    if(Armed)
                    {
                        Lapse?.Observe(job);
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
                    if(seen!=Volatile.Read(ref epoch)){Reset();seen=Volatile.Read(ref epoch);}
                    if(idle)
                    {
                        update(new(job,"Auto 대기 · 다음 출력 시 감시",Waiting:true));
                    }
                    else if(!Fresh(frame))
                    {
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
                            "오탐 등록 완료 · 직접 재개하면 같은 장면을 60초 유예합니다.":"오탐이면 감지 기록에서 ‘정상 · 오탐’을 저장한 후 직접 재개하세요.";
                        update(new(job,job.Paused?"일시정지 · 판정 대기":job.Ended?"대기 중 · 출력 시 자동 감시":job.Status=="error"?"프린터 오류 · 확인 필요":"출력 진행 확인 중",Warning:job.Status=="error",Protection:info));
                    }
                    else if(guard.Latched)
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
                                Reset();
                                update(new(job,"분석 지연 · 새 영상과 상태 대기",Warning:true));
                                job=null;
                                continue;
                            }
                            if(frame!.At-previousSample>5500)inspector.Reset();
                            views=inspector.Check(frame.Image,job,frame.At,frame.Adjusted);
                        }
                        finally {pace.Record(Now-queued);AnalysisPace.Slots.Release();}
                        if(inspector.ExampleCount!=learned)
                        {
                            learned=inspector.ExampleCount;
                            note($"이 기기에서 학습한 사례 {learned}장 반영");
                        }
                        if(analysisFailed){note("영상 분석 복구");analysisFailed=false;}
                        previousSample=frame.At;
                        if(!Fresh(frame) || seen!=Volatile.Read(ref epoch) || !Armed)
                        {
                            Reset();
                            update(new(job,"새 영상 대기 중"));
                        }
                        else
                        {
                            int remaining=guard.Protection.Remaining(Now);
                            var key=remaining>0?RepeatProtection.Fingerprint(frame.Preview):null;
                            bool triggered=!earlyOnly && guard.Sample(job,views,frame.At,key);
                            var current=guard.Current;
                            var reading=current?.Reading??views.Select(v=>v.Fuse()).MaxBy(v=>v.Risk)!;
                            bool suspect=views.Any(v=>v.Risk>=settings.Threshold/100f || v.Moved || v.Evidence!=Physical.None || v.Pattern==Texture.Growing);
                            bool checkType=reading.Kind!=null && reading.Kind!="내 정상 사례 유사";
                            interval=pace.Interval(reading.Early || suspect || checkType);
                            string msg=earlyOnly?"진행률 0% · 관찰만":triggered?current!.Name+" · 불량 감지":guard.Count>0?current!.Name+" · 확인 중":
                                guard.Suppressed?"동일 오탐 · 정지 유예":reading.KnownConflict?"정상 사례 유사 · 단독 정지 보류":reading.ShiftHeld?"위치 변화 지속":reading.Moved?"이동 의심 · 재확인 중":
                                reading.Pattern==Texture.Growing?"엉킴 재확인 중":
                                checkType?"불량 유형 재확인 중":suspect?"집중 관찰 중":reading.Early?"초반 집중 감시":"정상 감시 중";
                            string? protection=remaining>0?$"같은 장면의 재정지 유예 {remaining}초 · 다른 이상은 계속 판정합니다.":null;
                            bool warning=reading.Risk>=settings.Threshold/100f || reading.FollowsHead || reading.ShiftHeld;
                            update(new(job,msg,reading.Risk,guard.Count,warning,false,reading,current?.Required??settings.Required,Protection:protection,PeriodMs:interval));
                            string? advisory=triggered?null:advice.Observe(reading,frame.At);
                            string marker=triggered?(current!.Route is Route.Nozzle or Route.Displaced?
                                "불량 감지 · "+current.Name:"불량 감지"):advisory??"";
                            bool learn=LearnCurrent && learningJob!=null && job.Running && !settings.AutoPause && !Automatic &&
                                !triggered && views.Any(v=>v.KnownConflict || v.Kind=="내 정상 사례 유사") && views.All(v=>!v.Moved && v.OcclusionCheck==null && v.Evidence==Physical.None &&
                                    v.Pattern!=Texture.Growing && (v.KnownConflict || v.Risk<settings.Threshold/100f));
                            Lapse?.Sample(job,frame,reading.Risk,marker,learn,reading);
                            if(triggered)await Act(guard,job,current!,views,frame,seen,ct);
                            else if(advisory is {} movement)
                            {
                                update(new(job,movement,reading.Risk,guard.Count,true,true,reading,current?.Required??settings.Required));
                                try
                                {
                                    var incident=Incident.Create(movement,reading,DateTimeOffset.Now) with {Profile=profile,AnalysisProcessing=frame.AnalysisProcessing};
                                    archive.Add(incident,frame.Jpeg,settings);
                                    if(settings.Clips && saving.IsCompleted)saving=SaveClip(incident,frame,Collect(frame,ct));
                                }
                                catch(Exception){note("감지 기록 저장 실패 · 보조 판정 사진을 저장하지 못했습니다.");}
                                if(sending.IsCompleted)sending=Notify(movement,frame,ct);
                            }
                        }
                    }
                }
                catch(Exception ex) when(!ct.IsCancellationRequested)
                {
                    Reset();
                    if(!analysisFailed)note($"영상 분석 오류 · {ex.GetType().Name} · 정지 판정 보류");
                    analysisFailed=true;
                    update(new(job,"영상 분석 재시도 · 제어 보류",Warning:true));
                }
                job=null;
                await Task.Delay((int)Math.Max(100,interval-(Now-tick)),ct);
            }
        }
        finally
        {
            await SetCamera(false);
            await Task.WhenAll(saving,sending,Lapse?.Complete()??Task.CompletedTask);
        }
    }
}
