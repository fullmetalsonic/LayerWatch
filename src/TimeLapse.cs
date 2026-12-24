using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace LayerWatch;

internal sealed class TimeLapse
{
    readonly LapseOptions options;
    readonly FilmLibrary library;
    readonly Guid profile;
    readonly Action<string> note;
    readonly Channel<(int Run,Moment Point,byte[] Jpeg,DateTimeOffset Date,int Allowance)> input=
        Channel.CreateBounded<(int,Moment,byte[],DateTimeOffset,int)>(new BoundedChannelOptions(12){SingleReader=true,SingleWriter=true});
    readonly Task worker;
    Job? job;
    int run,layer;
    double firstProgress;
    internal static int SampleAllowance(double start,double progress)=>
        start>=1?2:Math.Clamp(2+(int)(23*(progress-start)/(1-start)),2,24);
    long start,last,regular,peak;
    bool congested,above;
    volatile bool paused;
    internal Guid JobId {get;set;}
    public string Status {get=>paused?"촬영 일시정지":field;private set;}="촬영 대기";
    public TimeLapse(Archive archive,Guid profile,LapseOptions options,Action<string> note)
    {
        this.options=options;this.profile=profile;this.note=note;
        library=new(archive,options);
        worker=Task.Run(Write);
    }
    public void Observe(Job current)
    {
        if(job==null)return;
        paused=current.Paused;
        if(current.Ended || (current.Status=="printing" && !current.Continues(job)))
        {
            job=null;
            if(!input.Writer.TryWrite((run,new(0,0,0,""),[],default,0)))note("저장 지연 · 다음 촬영 시 영상을 분리합니다.");
        }
    }
    public void Sample(Job current,Frame frame,float score,string alert="",bool learn=false,Reading? reading=null)
    {
        if(!(current.Analyzable || current.Starting))return;
        Observe(current);
        bool first=job==null;
        if(first)
        {
            start=frame.At;last=regular=peak=-1;layer=-1;above=false;run++;
            firstProgress=current.Progress;
            if(options.Interval==0 && current.Layer<=0)note("레이어 정보 없음 · 정보가 들어올 때까지 10초 간격으로 촬영합니다.");
        }
        job=current;
        bool byLayer=options.Interval==0 && current.Layer>0;
        bool due=first || (byLayer?layer!=current.Layer:frame.At-regular>=(options.Interval==0?10:options.Interval)*1000);
        bool high=score>=.75f;
        bool highlight=alert!="" || (high && (!above || frame.At-peak>=30000));
        above=high;
        if(frame.At<=last || (!due && !highlight))return;
        var point=new Moment(frame.At-start,current.Layer,score,alert) {
            JobId=JobId,Digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(frame.Jpeg)),
            Target=reading?.Target,Light=reading?.Light,Standard=reading?.Standard,View=reading?.View,Signal=reading?.Signals,
            AnalysisProcessing=frame.AnalysisProcessing};
        int allowance=learn && options.Samples && current.Running && run==1?SampleAllowance(firstProgress,current.Progress):0;
        if(!input.Writer.TryWrite((run,point,frame.Jpeg,DateTimeOffset.Now,allowance)))
        {
            if(!congested)note("타임랩스 저장 지연 · 일부 장면을 건너뜁니다.");
            congested=true;return;
        }
        congested=false;last=frame.At;
        if(due){regular=last;layer=current.Layer;}
        if(high)peak=last;
    }
    public async Task Complete()
    {
        input.Writer.TryComplete();
        await worker;
    }
    async Task Write()
    {
        Journal? journal=null;
        int active=-1;
        var jobs=new List<Task>();
        var learned=new List<byte[]>();
        long nextSample=0;
        async Task Finish(string path,int number)
        {
            try
            {
                var film=await library.ConvertAsync(path,note);
                if(number==run && job==null)Status="MP4 저장 완료";
                note($"타임랩스 MP4 저장 완료 · {film.Frames.Length:N0}장");
            }
            catch(Exception ex)
            {
                if(number==run)Status="변환 보류 · 원본 보존";
                note("타임랩스 변환 보류 · 원본 보존 · "+ex.GetType().Name);
            }
        }
        void Close()
        {
            if(journal==null)return;
            var old=journal;journal=null;
            try
            {
                old.Close();
                if(old.Count==0)return;
                Status="MP4 변환 중";
                jobs.RemoveAll(t=>t.IsCompleted);
                jobs.Add(Finish(old.Path,active));
            }
            catch(Exception){Status="저장 위치 확인";note("타임랩스 저장 중단 · 저장 장치를 확인하세요.");}
        }
        await foreach(var item in input.Reader.ReadAllAsync())
        {
            if(active!=item.Run || item.Jpeg.Length==0)Close();
            if(item.Jpeg.Length==0)continue;
            try
            {
                if(active!=item.Run)
                {
                    active=item.Run;
                    journal=new(library,profile,options.Fps,item.Date);
                }
                if(journal==null)continue;
                journal.Append(item.Point,item.Jpeg);
                if(learned.Count<item.Allowance && item.Point.Ms>=nextSample)
                {
                    nextSample=item.Point.Ms+60000;
                    try
                    {
                        var key=RepeatProtection.Fingerprint(Frame.Prepare(Frame.Decode(item.Jpeg),
                            item.Point.AnalysisProcessing==Frame.Correction,item.Point.SourceProcessing));
                        if(!learned.Any(old=>FilmLibrary.Similar(old,key)))
                        {
                            var sample=Incident.Create($"이번 출력 정상 학습 · {item.Point.Clock} · 위험 {item.Point.Score:P0}",null,item.Date)
                                with {Profile=profile,Film=journal.Id,FrameIndex=journal.Count-1,Label=Archive.Normal,Origin="legacy-auto",
                                    SourceProcessing=item.Point.SourceProcessing,AnalysisProcessing=item.Point.AnalysisProcessing};
                            library.Training.Add(sample,item.Jpeg,options.Quota);
                            learned.Add(key);
                            note($"이번 출력 정상 학습 · {learned.Count}장 저장");
                        }
                    }
                    catch(Exception){note("정상 사례 저장 실패 · 타임랩스 촬영은 계속합니다.");}
                }
                Status=$"촬영 중 · {journal.Count:N0}장";
                if(journal.Count==1)note("타임랩스 촬영 시작");
            }
            catch(Exception ex)
            {
                Close();
                Status=ex is ArchiveFull?"촬영 한도 도달":"저장 위치 확인";
                note("타임랩스 "+Status+" · AI 감시는 계속합니다.");
            }
        }
        Close();
        await Task.WhenAll(jobs);
    }
}
