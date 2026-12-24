using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Frame=LayerWatch.Frame;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LayerWatch;

internal static partial class Program
{
    static Frame TestScene(long at,int level=138)
    {
        var bytes=Enumerable.Repeat((byte)level,320*240*3).ToArray();
        for(int i=0;i<20;i++)Array.Fill(bytes,(byte)70,3*((i+40)*320+40),120);
        var src=BitmapSource.Create(320,240,96,96,PixelFormats.Bgr24,null,bytes,960);src.Freeze();
        return new(Movie.Jpeg(src),src,at){Adjusted=Frame.Stabilize(src)};
    }
    static readonly DateOnly Day=new(2030,3,7);
    static TerraOptions TestOptions(Guid profile)=>new(true,profile,Region.Default,320,240,Until:Day.AddDays(10));
    sealed class MockAdvisor:HttpMessageHandler
    {
        internal int Calls,DelayMs;
        internal Action? StartedSending;
        internal long Started,Ended;
        internal string Mode="pass";
        internal bool Narrow,Shape;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            Calls++;
            Started=Environment.TickCount64;
            StartedSending?.Invoke();
            if(DelayMs>0)
            {
                try{await Task.Delay(DelayMs,ct);}
                finally{Ended=Environment.TickCount64;}
            }
            if(Mode=="timeout")await Task.Delay(Timeout.Infinite,ct);
            if(Mode=="network")throw new HttpRequestException("simulated");
            if(Mode=="401")return new(HttpStatusCode.Unauthorized);
            if(Mode=="403")return new(HttpStatusCode.Forbidden);
            if(Mode=="429")return new(HttpStatusCode.TooManyRequests);
            if(Mode=="html")return new(){Content=new StringContent("<html>")};
            using var doc=JsonDocument.Parse(await r.Content!.ReadAsByteArrayAsync(ct));
            var data=doc.RootElement;
            bool chat=data.TryGetProperty("messages",out _);
            var input=data.GetProperty(chat?"messages":"input")[0].GetProperty("content");
            var format=chat?data.GetProperty("response_format").GetProperty("json_schema"):data.GetProperty("text").GetProperty("format");
            Shape=r.Method==HttpMethod.Post && r.Headers.Authorization?.Scheme=="Bearer" && format.GetProperty("strict").GetBoolean() &&
                (chat?r.RequestUri!.AbsoluteUri=="http://127.0.0.1:1234/v1/chat/completions":
                 r.RequestUri!.AbsoluteUri==TerraOptions.Official && !data.GetProperty("store").GetBoolean()) &&
                !input[0].GetProperty("text").GetString()!.Contains("test.gcode");
            Narrow=input.GetArrayLength()==4 && input.EnumerateArray().Skip(1).All(v=>{
                var img=v.GetProperty("image_url");
                var url=(chat?img.GetProperty("url"):img).GetString()!;
                var crop=Frame.Decode(Convert.FromBase64String(url.Split(',')[1]));
                return crop.PixelWidth==204 && crop.PixelHeight==156;
            });
            string ticket=format.GetProperty("schema").GetProperty("properties").GetProperty("ticket").GetProperty("enum")[0].GetString()!;
            if(Mode=="ticket")ticket="old";
            bool normal=Mode is "disagree" or "limit" or "no-extra" || Mode=="reconfirm" && Calls==1;
            string answer=JsonSerializer.Serialize(new {ticket,visible=Mode is not ("hidden" or "obscured"),verdict=normal?"normal":Mode is "uncertain" or "obscured" or "abstain"?"uncertain":"defect",kind=normal || Mode is "obscured" or "abstain"?"none":"spaghetti"});
            string model=Mode=="model"?"other":data.GetProperty("model").GetString()!;
            object response=chat?new {model,usage=new {prompt_tokens=33,completion_tokens=17},choices=new[]{new {finish_reason="stop",message=new {role="assistant",content=answer}}}}:
                new {model,status="completed",usage=new {input_tokens=288,output_tokens=45},output=new[]{new {type="message",role="assistant",content=new[]{new {type="output_text",text=answer}}}}};
            return new(){Content=new StringContent(JsonSerializer.Serialize(response))};
        }
    }
    static async Task EarlyAuditPlayback(byte[] input)
    {
        var bytes=Movie.Jpeg(new TransformedBitmap(Frame.Decode(input),new RotateTransform(-90)));
        var rec=new Recorder{Photo=bytes};
        var store=TestArchive();var profile=Guid.NewGuid();
        var img=Frame.Decode(bytes);
        var api=TestOptions(profile) with {Width=img.PixelWidth,Height=img.PixelHeight,Audit=.01m};
        var budget=new TerraBudget(Path.Combine(store.Folder,"audit.json"));
        using var handler=new MockAdvisor();using var wire=new HttpClient(handler);
        var client=new TerraClient(api,budget,()=>"fixture",wire);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var model=new Vision(false);
        var session=new WatchSession(rec,new Settings(Clips:false,Terra:api,AutoPause:true,Stabilize:true),
            u=>{if(u.Alert)stop.CancelAfter(2600);},_=>{},_=>{},store:store,profile:profile,terra:client){Armed=true};
        try{await session.Run(print,model,stop.Token);}
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        Check(handler.Calls==1 && rec.Sent==0 && store.List().Single() is {Label:"",Disagreement:true,LocalSuggestion:"저위험",TerraSuggestion:"스파게티 의심"},
            $"early audit is advisory-only · calls {handler.Calls}, {session.AdvisorStatus}");
        Check(budget.Read(DateOnly.FromDateTime(DateTime.Today)) is {Total:.01m,Audit:.01m},"audit uses both budgets");
    }
    static async Task AdvisorPlayback(byte[] photo)
    {
        var img=Frame.Decode(photo);
        foreach(string mode in new[]{"pass","429","ticket","hidden","timeout","optout","reconfirm","disagree","limit","no-extra","abstain","obscured"})
        {
            var store=TestArchive();var profile=Guid.NewGuid();
            var opt=TestOptions(profile) with {Width=img.PixelWidth,Height=img.PixelHeight,Recheck=mode!="no-extra",Daily=mode=="limit"?.01m:.1m};
            var budget=new TerraBudget(Path.Combine(store.Folder,"reservations.json"));
            using var handler=new MockAdvisor{Mode=mode};using var wire=new HttpClient(handler);
            var client=new TerraClient(opt,budget,()=>"fixture",wire,timeoutMs:550);
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(13));
            using var model=new Vision(false);
            var recorder=new Recorder{Photo=photo};
            Update? alert=null;int alerts=0;bool concentrated=false;
            var watch=new WatchSession(recorder,new Settings(Clips:false,Terra:opt,AutoPause:mode!="optout"),
                u=>{
                    if(u.Message.Contains("집중 확인"))concentrated=true;
                    if(u.Alert)
                    {
                        alert=u;alerts++;
                        if(mode is "reconfirm" or "disagree" or "limit" or "no-extra" && alerts==1)stop.CancelAfter(3500);
                        else stop.Cancel();
                    }
                },_=>{},_=>{},store:store,profile:profile,terra:client){Armed=true};
            try{await watch.Run(print,model,stop.Token);}
            catch(OperationCanceledException) when(stop.IsCancellationRequested){}
            int calls=mode=="optout"?0:1;
            Check(handler.Calls==calls && alert!=null && recorder.Sent==(mode=="pass"?1:0),
                $"mock stream {mode} · calls {handler.Calls}, pauses {recorder.Sent}, {watch.AdvisorStatus}, {alert?.Analysis?.Kind}");
            var saved=store.List();
            Check(saved.Count==1 && saved[0].Label=="" && (saved[0].TerraSuggestion==null)==(calls==0),"opinion separate from manual label");
            Check(budget.Read(DateOnly.FromDateTime(DateTime.Today)).Calls==calls,"no spending for an alert-only monitor or score-only followup");
            if(mode is "reconfirm" or "disagree" or "limit" or "no-extra")
            {
                Check(concentrated && saved[^1] is {Disagreement:true,LocalSuggestion:"스파게티 의심",TerraSuggestion:"정상 추정"} && saved[^1].Result.Contains("불일치"),"focus after disagreement");
                Check(!watch.Detector.Rechecking,"a high score alone never starts a second request");
            }
        }
    }
    static async Task NozzleReviewCases()
    {
        var profile=Guid.NewGuid();var work=Guid.NewGuid();var opt=TestOptions(profile);
        var source=new Settings(Terra:opt);
        var first=Pair(.16f,.04f) with {Evidence=Physical.Carried,FollowsHead=true,TrackedTip=new(158,80,24,4,156)};
        foreach(string mode in new[]{"same","transformed","reported-latest","reverse","tracking-bridge","only-tracking",
            "one-strong","weak-after","double-weak","normal-return","new-position","jump-head","outside","unrelated","different-type","no-landmark","head-only",
            "wrong-view","wrong-job","gap","repeat","original-frame","expired","wrong-vote","remote-normal","error","stale","occluded","stopped"})
        {
            var printer=new Recorder();
            var g=new Guard(printer,source);
            long now=Environment.TickCount64,t=now-3500;
            var start=mode=="reverse"?first with {Evidence=Physical.Blob}:first;
            var frames=new[]{TestScene(t-1000,77),TestScene(t,80),TestScene(t+200,89)};
            var req=new TerraCase(Guid.NewGuid(),work,profile,source.Box,frames,12,80,false,false,0);
            g.Sample(print,[start],t-1000,workId:work);
            Check(g.Sample(print,[start],t,workId:work) && g.Current?.Route==Route.Nozzle,"physical alarm "+mode);
            var original=g.Current!;
            var weak=start with {Evidence=Physical.Tracking,FollowsHead=false,TrackedTip=new(156,80,24,4,154)};
            var strong=first with {Evidence=mode is "same" or "reverse"?Physical.Carried:Physical.Blob,TrackedTip=new(151,81,24,6,150)};
            var prior=mode switch {
                "tracking-bridge" or "only-tracking" or "one-strong" or "double-weak"=>weak,
                "new-position"=>strong with {TrackedTip=new(207,81,24,6,206)},
                "jump-head"=>strong with {TrackedTip=new(151,81,24,6,173)},
                "outside"=>strong with {TrackedTip=new(151,59,24,6,150)},
                "normal-return"=>Pair(.02f,.04f),
                "unrelated"=>strong with {Evidence=Physical.Displaced},
                "different-type"=>strong with {Kind="스파게티 의심"},
                "no-landmark"=>strong with {TrackedTip=null},
                "head-only"=>strong with {FollowsHead=false},
                "wrong-view"=>strong with {View=1},
                "occluded"=>strong with {Occluded=true},
                _=>strong};
            var mid=mode is "only-tracking" or "one-strong" or "double-weak"?weak:strong;
            var last=mode is "weak-after" or "only-tracking"?weak:strong;
            var a=TestScene(t+1000,97);var b=TestScene(t+2100,109);var c=TestScene(t+3300,119);
            if(mode=="one-strong")b=a;
            if(mode=="repeat")c=a with {At=c.At};
            if(mode=="original-frame")b=frames[2] with {At=b.At};
            if(mode=="gap")a=a with {At=t+2190};
            bool ok=g.StillSupported(original,[prior],mode=="wrong-job"?Guid.NewGuid():work,a);
            if(mode!="one-strong")ok&=g.StillSupported(original,[mid],work,b);
            ok&=g.StillSupported(original,[last],work,c);
            var answer=new TerraResult(req.Id,work,source.Box,t,0,false,mode=="remote-normal"?"normal":"defect",
                mode switch {"reported-latest" or "reverse"=>"blob","wrong-vote"=>"spaghetti","remote-normal"=>"none",_=>"detachment"},true,"mock")
                {ReceivedAt=mode=="expired"?t+100:mode=="stale"?now:t+2500};
            if(mode=="stopped")printer.Current=paused;
            var outcome=await g.Respond(print,()=>true,default,()=>Task.CompletedTask,req,mode=="error"?null:answer);
            bool expected=mode is "same" or "transformed" or "reported-latest" or "reverse" or "tracking-bridge";
            Check(printer.Sent==(expected?1:0) && (outcome==Outcome.Paused)==expected && (!expected || ok),"nozzle continuity "+mode);
            Check(await g.Respond(print,()=>true,default,()=>Task.CompletedTask,req,answer)==Outcome.Ignored,"a vote can never pause twice "+mode);
        }
    }
    static async Task ReviewPolicy()
    {
        var profile=Guid.NewGuid();var work=Guid.NewGuid();
        var opt=TestOptions(profile) with {Recheck=true};
        var row=Pair(.095f,.08f) with {Evidence=Physical.Carried,FollowsHead=true,TrackedTip=new(151,81,24,6,150)};
        foreach(string mode in new[]{"clear","visible-unsure","bed","score","only-one","repeat","expired","interrupted","lost","wrong-id",
            "wrong-job","wrong-roi","wrong-view","covered","before-answer","mistimed","api-error","timeout","wrong-key","changed","preflight",
            "audit","strong-agree","other-fault","normal","retry-normal","retry-uncertain","retry-agree","retry-gap","retry-replay",
            "retry-position","retry-covered","retry-expired","retry-off","retry-limit"})
        {
            long t=Environment.TickCount64-3100;
            var settings=new Settings(Terra:opt with {Recheck=mode!="retry-off",Daily=mode=="retry-limit"?.01m:.1m});
            var rec=new Recorder();var g=new Guard(rec,settings);
            var ar=TestArchive();var budget=new TerraBudget(Path.Combine(ar.Folder,"res.json"));
            using var mock=new MockAdvisor();using var http=new HttpClient(mock);
            var provider=new TerraClient(settings.Terra!,budget,()=>mode=="wrong-key"?null:"fixture",http,timeoutMs:250);
            var sample=mode switch {
                "score"=>Pair(.98f,.99f),
                "bed"=>row with {Evidence=Physical.Displaced,TrackedTip=null,FollowsHead=false},
                _=>row};
            var req=new TerraCase(Guid.NewGuid(),work,profile,settings.Box,[TestScene(t-900,71),TestScene(t,84),TestScene(t+50,94)],5,86,false,false,0);
            g.Sample(print,[sample],t-900,workId:work);
            Check(g.Sample(print,[sample],t,workId:work),"trigger "+mode);
            var d=g.Current!;
            var a=TestScene(t+900,109);var b=TestScene(t+1700,115);
            if(mode=="repeat")b=a with {At=b.At};
            if(mode=="interrupted")g.Gap();
            if(mode!="only-one")g.StillSupported(d,[sample],work,a);
            g.StillSupported(d,[mode=="covered"?sample with {Occluded=true}:mode=="lost"?Pair(.05f,.05f):sample],work,b);
            mock.Mode=mode switch {"api-error"=>"429","timeout"=>"timeout","visible-unsure"=>"abstain","other-fault"=>"pass",
                _ when mode=="normal" || mode.StartsWith("retry-")=>"disagree",_=>"obscured"};
            var answer=await provider.Ask(req,default) with {ReceivedAt=t+1200};
            Check(answer.VerifiedUncertain==(mock.Mode is "obscured" or "abstain" && mode!="wrong-key"),"only a validated abstention "+mode);
            answer=mode switch {
                "expired"=>answer with {ReceivedAt=t-1},"wrong-id"=>answer with {Id=Guid.NewGuid()},
                "wrong-view"=>answer with {View=1},"wrong-job"=>answer with {Job=Guid.NewGuid()},
                "wrong-roi"=>answer with {Box=new Region(.2,.2,.4,.4)},"audit"=>answer with {Audit=true},
                "before-answer"=>answer with {ReceivedAt=b.At},"mistimed"=>answer with {At=t-100},
                "strong-agree"=>answer with {Verdict="defect",Kind="detachment",Visible=true,VerifiedUncertain=false},_=>answer};
            if(mode=="changed")rec.Current=print with {File="changed"};
            var outcome=await g.Respond(print,()=>mode!="preflight",default,()=>Task.CompletedTask,req,answer);
            bool expected=mode is "clear" or "bed" or "visible-unsure" or "strong-agree";
            Check(rec.Sent==(expected?1:0) && (outcome==Outcome.Paused)==expected,"safe physical decision "+mode);
            if(!mode.StartsWith("retry-") || mode=="retry-off")
            {
                Check(g.Rechecking==(mode=="normal"),"bounded recheck "+mode);
                continue;
            }
            Check(g.Rechecking && !g.NewFrames(req with {Frames=[..req.Frames.Select(f=>f with {At=f.At+2000})]}),"no replay "+mode);
            var first=TestScene(t+1900,141);var second=TestScene(t+2100,145);var third=TestScene(t+2200,152);
            if(mode=="retry-gap")g.Gap();
            if(mode=="retry-replay")first=req.Frames[1] with {At=first.At};
            if(mode=="retry-expired")first=first with {At=first.At+15500};
            var next=mode switch {"retry-position"=>row with {TrackedTip=new(220,80,24,4,220)},
                "retry-covered"=>row with {Occluded=true},_=>row};
            Check(!g.Sample(print,[next],first.At,workId:work,capture:first),"no one-frame retry");
            bool triggered=g.Sample(print,[row],second.At,workId:work,capture:second);
            bool send=mode is "retry-normal" or "retry-uncertain" or "retry-agree" or "retry-limit";
            Check(triggered==send && g.Rechecking==send && rec.Sent==0,"physical retry gate "+mode);
            if(!send)continue;
            var again=req with {Id=Guid.NewGuid(),Frames=[first,second,third]};
            Check(g.NewFrames(again),"all three new frames");
            mock.Mode=mode=="retry-uncertain"?"obscured":"disagree";
            var secondVote=await provider.Ask(again,default) with {ReceivedAt=t+2500};
            if(mode=="retry-agree")secondVote=secondVote with {Verdict="defect",Kind="detachment"};
            Check(mock.Calls==(mode=="retry-limit"?1:2),"bounded cost "+mode);
            Check(g.StillSupported(g.Current!,[row],work,TestScene(t+2400,168)) &&
                g.StillSupported(g.Current!,[row],work,TestScene(t+2850,176)),"continued fresh abnormality "+mode);
            outcome=await g.Respond(print,()=>true,default,()=>Task.CompletedTask,again,secondVote);
            Check(!g.Rechecking && rec.Sent==(mode=="retry-agree"?1:0) &&
                (outcome==Outcome.Paused)==(mode=="retry-agree"),"no third request or ambiguous override "+mode);
        }
    }
    static void HoldoutIsolation()
    {
        var ar=TestArchive();var camera=Guid.NewGuid();var job=Guid.NewGuid();
        var midnight=new DateTimeOffset(DateTime.Today,TimeZoneInfo.Local.GetUtcOffset(DateTime.Today));
        var when=midnight.AddHours(-1);var next=midnight.AddHours(1);
        using var net=new Vision(false);var index=new DefectTypes(false);
        Incident Add(int level,DateTimeOffset at,Guid id,string origin="user",string? source=null,string result="manual")
        {
            var sample=Incident.Create(result,null,at) with {Profile=camera,JobId=id,Origin=origin,Label=Archive.Normal,SourceDigest=source};
            ar.Add(sample,TestScene(level,level).Jpeg,new());
            return ar.List().Single(i=>i.Id==sample.Id);
        }
        int Count()
        {
            for(int i=0;i<12;i++)index.Learn(ar,camera,Region.Default,net);
            return index.Count;
        }
        var first=Add(90,when,job);
        var second=Add(100,next,job);
        var other=Add(110,when,Guid.NewGuid());
        var copy=Add(120,next.AddDays(1),Guid.NewGuid(),source:second.Digest);
        Add(130,next.AddDays(2),Guid.NewGuid(),source:copy.Digest);
        Add(140,next.AddDays(2),Guid.NewGuid(),"legacy");
        Check(Count()==6,"original manual and old confirmed examples supported");
        ar.Reviews.Mark(other.Work,when,when,ReviewLog.Holdout);
        Check(Count()==1,"all samples from a crossing job and copies across two later days are held");
        Check(ar.Reviews.Undo(other.Work) && Count()==6,"rebuild after lifting holdout");
        ar.Reviews.Mark(job,next,next,ReviewLog.Exclude);
        Check(Count()==3,"excluded original cannot vote by film copies");
        ar.Reviews.Undo(job);
        var cancelled=Guid.NewGuid();
        var automatic=Add(150,next,cancelled,"stable");
        Add(160,next,cancelled,"legacy",result:"이번 출력 정상 학습 · 00:01");
        Add(170,next,cancelled,"incident");
        Check(Count()==6,"unverified automatic normals and unconfirmed incidents denied");
        ar.Reviews.Finish(cancelled,ReviewLog.Completed);
        Check(Count()==8,"completion admits only valid automatic normals");
        ar.Reviews.Finish(cancelled,"취소");
        Check(Count()==6,"cancel withdraws both automatic normal formats");
        ar.Reviews.Mark(cancelled,next,next,Archive.Normal,automatic.Id);
        Check(Count()==7,"explicit human correction remains separate from auto-completion");
        ar.Reviews.Undo(cancelled);
        Check(Count()==6,"undo human correction returns incomplete job to hold");
        index.Learn(ar,Guid.Empty,Region.Default,net);
        Check(index.Count==0 && index.Regions.Samples().Length==0,"unknown camera clears both indexes");
    }
    static async Task LastFrameCases()
    {
        foreach(bool assisted in new[]{false,true})
        foreach(string mode in new[]{"persistent","clear","hidden","moved","weak","lost","new-work","reused","new-kind"})
        {
            var rec=new Recorder{PreflightMs=25};var work=Guid.NewGuid();var id=Guid.NewGuid();
            var settings=new Settings(Terra:assisted?TestOptions(id):null);
            var g=new Guard(rec,settings);long t=Environment.TickCount64-1500;
            var tip=new NozzleWatch.Tip(140,85,24,4,137);
            var row=Pair(.14f,.03f) with {Evidence=Physical.Carried,FollowsHead=true,TrackedTip=tip};
            var req=new TerraCase(Guid.NewGuid(),work,id,settings.Box,[TestScene(t-500,96),TestScene(t,100),TestScene(t+50,105)],3,40,false,false,0);
            g.Sample(print,[row],t-500,workId:work);
            Check(g.Sample(print,[row],t,workId:work),"nozzle preflight "+mode);
            var decision=g.Current!;
            var r=new TerraResult(req.Id,work,settings.Box,t,0,false,"uncertain","none",false,"가려서 판단 보류"){ReceivedAt=t+800,VerifiedUncertain=true};
            var recent=TestScene(t+1100,124);
            Check(g.StillSupported(decision,[row],work,TestScene(t+600,116)) && g.StillSupported(decision,[row],work,recent),"initial pair");
            var now=mode switch {
                "clear"=>Pair(.05f,.03f),"hidden"=>row with {Occluded=true},"moved"=>row with {TrackedTip=new(228,85,24,4,225)},
                "lost"=>row with {TrackedTip=null},"weak"=>row with {Evidence=Physical.Tracking},
                "new-kind"=>row with {Kind="압출 부족"},_=>row};
            var image=mode=="reused"?recent with {At=t+1350}:TestScene(t+1350,146);
            var action=g.Respond(print,()=>true,default,()=>Task.CompletedTask,assisted?req:null,assisted?r:null,
                token=>Task.FromResult(g.FinalEvidence(decision,[now],mode=="new-work"?Guid.NewGuid():work,image,assisted?r:null)));
            Check(await g.Respond(print,()=>true,default,()=>Task.CompletedTask)==Outcome.Ignored,"preflight cannot double-dispatch");
            Check(await action==(mode=="persistent"?Outcome.Paused:Outcome.Changed) && rec.Sent==(mode=="persistent"?1:0),"final frame "+mode);
        }
    }
    static void RegionalLearning()
    {
        var ar=TestArchive();var profile=Guid.NewGuid();var job=Guid.NewGuid();
        var box=new Region(.08,.08,.80,.78);var now=DateTimeOffset.Now;
        var tip=new Target(new(64,34,13,3,63),1,320,240,1,box);
        var row=Pair(.10f,.08f) with {Target=tip};
        var frame=TestScene(10,145);
        var incident=Incident.Create("stable",row,now) with {Profile=profile,JobId=job,Origin="stable"};
        ar.Training.Add(incident,frame.Jpeg,new());
        var d=new DefectTypes(true,true);using var v=new Vision(true);
        LocalExample[] Run()
        {
            for(int i=0;i<4;i++)d.Learn(ar,profile,box,v,true,true);
            return d.Regions.Samples();
        }
        Check(Run().Length==0,"no training before completion");
        ar.Reviews.Finish(job,ReviewLog.Completed);
        var first=Run();
        Check(first.Length==3 && first.Select(e=>e.View).Distinct().Count()==3 &&
            first.All(e=>e.Digest==ar.Training.List().Single().Digest && e.Profile==profile && e.Work==job &&
                e.Vector.Length>0 && e.Processing==Frame.Correction),"one source yields three provenance-bound descriptors");
        Check(ar.Training.List().Single().Scores?.Target==tip,"tracked coordinates persisted");
        ar.Reviews.Mark(job,now,now,"필라멘트 뭉침");
        Check(Run() is [{View:Observation.Nozzle,Label:"필라멘트 뭉침"}],"a blob is not a global defect sample");
        ar.Reviews.Mark(job,now,now,"첫층 안착 불량");
        Check(Run() is [{View:Observation.Path}],"one first-layer label selects just the extrusion path");
        ar.Reviews.Mark(job,now,now,"출력물 이탈");
        Check(Run().Select(e=>e.View).SequenceEqual(new[]{Observation.Part,Observation.Nozzle}),"carried and displaced part views");
        ar.Reviews.Mark(job,now,now,ReviewLog.Exclude);
        Check(Run().Length==0 && ar.Reviews.Undo(job) && Run().Length==2,"exclude and restore all sibling views");
        var other=Guid.NewGuid();
        ar.Reviews.Mark(other,now,now,ReviewLog.Holdout);
        Check(Run().Length==0 && ar.Reviews.Undo(other) && Run().Length==2,"holdout day crosses job boundary and undo restores");
        ar.Reviews.Mark(other,now.AddDays(-1),now.AddDays(-1),ReviewLog.Holdout,heldFrames:[first[0].Digest]);
        Check(Run().Length==0 && ar.Reviews.Undo(other) && Run().Length==2,"same source across days never trains twice");
        ar.Add(incident with {Id=Incident.Create("dup",null,now).Id,Label="출력물 이탈",Origin="user",JobId=other},frame.Jpeg,new());
        Check(Run().Length==2,"duplicate crops have just one vote");
        ar.Reviews.Mark(other,now,now,"스파게티");
        Check(!Run().Any(e=>e.View==Observation.Part),"conflicting part votes are removed");
        Check(!ObservationIndex.Suitable(Observation.Path,"첫층 안착 불량",tip with {Layer=2}) &&
            !ObservationIndex.Suitable(Observation.Path,"첫층 안착 불량",tip with {Direction=0}) &&
            !ObservationIndex.Suitable(Observation.Nozzle,"필라멘트 뭉침",null) &&
            !ObservationIndex.Eligible(incident with {Label="출력물 이탈",Origin="user",Scores=row with {Occluded=true}}),
            "wrong layer, uncertain direction, missing tip and covered scenes never qualify");
        Check(ObservationIndex.Bounds(tip with {Width=640,Height=480},Observation.Nozzle)?.Width==
            ObservationIndex.Bounds(tip,Observation.Nozzle)?.Width*2 &&
            ObservationIndex.Bounds(tip with {Tip=new(64,1,15,4,65)},Observation.Path)==null,"normalized coordinates map to native frames");
        d.Learn(ar,Guid.NewGuid(),box,v,true,true);
        Check(d.Regions.Samples().Length==0,"no descriptor reuse across profiles");
    }
    static async Task V17()
    {
        await NozzleReviewCases();
        await ReviewPolicy();
        RegionalLearning();
        HoldoutIsolation();
        await LastFrameCases();
        var home=TestArchive();var profile=Guid.NewGuid();
        var setup=TestOptions(profile);
        var source=new Settings(Terra:setup);
        var job=Guid.NewGuid();long now=Environment.TickCount64;
        var frames=new[]{TestScene(now-1400,130),TestScene(now-400),TestScene(now-40,145)};
        var request=new TerraCase(Guid.NewGuid(),job,profile,source.Box,frames,3,50,true,false,0);
        var budget=new TerraBudget(Path.Combine(home.Folder,"usage.json"));
        using var handler=new MockAdvisor();using var connection=new HttpClient(handler);
        TerraClient Client(TerraOptions opts,bool missing=false)=>new(opts,budget,()=>missing?null:"fixture",connection,()=>new DateTimeOffset(Day.ToDateTime(TimeOnly.MinValue),TimeSpan.Zero),350);
        foreach(string bad in new[]{"http://server.example/v1/chat/completions","https://user@example.org/v1/chat/completions",
            "https://example.org/v1/chat/completions?token=x","file:///v1/chat/completions","https://example.org/path","http://127.0.0.1.evil/v1/chat/completions"})
            Check(!TerraOptions.EndpointValid(WireFormat.Chat,bad),"reject unsafe endpoint");
        var other=setup with {Provider=WireFormat.Chat,Model="demo-vision",Endpoint="http://127.0.0.1:1234/v1/chat/completions"};
        Check(other.Valid && other.Binding!=setup.Binding && (other with {Model="other"}).Binding!=other.Binding,"provider identity separation");
        foreach(var opt in new[]{setup with{Enabled=false},setup with{Profile=Guid.NewGuid()},setup with{Until=Day},
            setup with{PerCall=.001m},setup with{Width=321},setup with{Area=new Region(0,0,1,1)},setup with{Endpoint=other.Endpoint}})
            Check((await Client(opt).Ask(request,default)).Verdict=="uncertain" && handler.Calls==0,"disabled, expired, budget, crop or profile denied");
        Check((await Client(setup,true).Ask(request,default)).Summary=="키 없음" && handler.Calls==0,"missing key");
        Check((await Client(setup).Ask(request with{Audit=true},default)).Verdict=="uncertain" && handler.Calls==0,"audit disabled");
        Check((await Client(setup).Ask(request with{Frames=[]},default)).Verdict=="uncertain","empty sequence");
        Check((await Client(setup).Ask(request with{Frames=[frames[0],frames[1],frames[0] with {At=now}]},default)).Verdict=="uncertain","duplicate sequence");
        Check(Frame.Decode(TerraClient.Crop(frames[1],request.Box,1)).PixelWidth==183,"intersection of trigger tile and consent");
        Check((await Client(setup).Ask(request with{View=999},default)).Verdict=="uncertain" && handler.Calls==0,"out of bounds view");
        var good=await Client(setup).Ask(request,default);
        Check(handler.Shape && handler.Narrow && good.Verdict=="defect","responses strict envelope, 3 interior crops");
        Check((await Client(other).Ask(request,default)).Verdict=="defect" && handler.Shape && handler.Narrow,"chat strict envelope");
        Check(budget.Read(Day) is {Calls:2,Reported:2,InputTokens:321,OutputTokens:62,Total:.02m},"separate provider tokens and reserved dollars");
        var denyBudget=new TerraBudget(Path.Combine(home.Folder,"denied.json"));
        foreach(string mode in new[]{"401","403"})
        {
            using var deny=new HttpClient(new MockAdvisor{Mode=mode});
            var missing=new TerraClient(setup,denyBudget,()=>"fixture",deny,()=>new DateTimeOffset(Day.ToDateTime(TimeOnly.MinValue),TimeSpan.Zero));
            var result=await missing.Ask(request,default);
            Check(result is {Visible:false,Verdict:"uncertain"} && result.Summary.Contains("인증") && denyBudget.Read(Day).Reported==0,"auth failure "+mode);
        }
        foreach(string mode in new[]{"timeout","429","network","html","ticket","model","hidden","uncertain"})
        {
            handler.Mode=mode;
            var error=await Client(setup).Ask(request,default);
            Check(error.Verdict=="uncertain" && !error.Visible && !error.VerifiedUncertain,"fail closed "+mode);
        }
        Check(handler.Calls==10 && budget.Read(Day).Total==.10m,"reserve on failure");
        Check(budget.Admit(setup,Day,false)=="예산 한도","daily cap across calls");
        Check(budget.Admit(setup with {Monthly=.10m},Day.AddDays(1),false)=="예산 한도","monthly cap");
        Check(budget.Admit(setup with {Monthly=.10m,Total=.10m,Until=Day.AddMonths(2)},Day.AddMonths(1),false)=="예산 한도","overall cap");
        Check(budget.Admit(setup with {Audit=.01m},Day.AddDays(1),true)==null &&
            budget.Admit(setup with {Audit=.01m},Day.AddDays(1),true)=="예산 한도","audit sub-budget");
        var d=new Decision(Pair(.97f,.98f),Route.Fast,2,2);
        good=good with {ReceivedAt=now-30};
        Check(!good.Confirms(request,d,now+5000,now-10) && !good.Confirms(request,d with {Count=1},now,now-10),"too late or no local signal");
        Check(!good.Confirms(request,d,now,0) && !good.Confirms(request,d,now,now-31),"missing or pre-response evidence");
        Check(!(good with {ReceivedAt=now+17000}).Confirms(request,d,now+17100,now+17050),"late answer cannot be renewed");
        Check(!good.Confirms(request,d,now+2500,now+2400),"post-reply capture deadline");
        Check(!good.Confirms(request,d with {Reading=d.Reading with {OcclusionCheck=.2f}},now,now-10),"local occlusion");
        Check(!good.Confirms(request,d with {Reading=d.Reading with {Occluded=true}},now,now-10),"uncalibrated occlusion");
        Check(!good.Confirms(request,d with {Reading=d.Reading with {Kind="내 사례 · 출력물 이탈"}},now,now-10),"disagreeing defect type");
        Check((good with {Kind="detachment"}).Confirms(request,d with {Reading=d.Reading with {Kind="내 사례 · 출력물 이탈"}},now,now-10),"same defect type");
        foreach(string mode in new[]{"pass","old","nonce","differentROI","audit","hidden","unsure","late","duplicate","newjob","none","no-local","wrong-type","camera","reused-frame","before-answer","no-renewal","lost-then-back","wrong-view","route-change","covered","gap"})
        {
            var rec=new Recorder();var guard=new Guard(rec,source);
            long t=Environment.TickCount64-(mode=="late"?5000:10);
            var req=request with {Frames=[frames[0] with {At=t-1000},frames[1] with {At=t},frames[2] with {At=t+1}]};
            var a=good with {At=t,ReceivedAt=t+(mode=="before-answer"?9:2)};
            if(mode=="old")a=a with {Job=Guid.NewGuid()};
            if(mode=="nonce")a=a with {Id=Guid.NewGuid()};
            if(mode=="differentROI")a=a with {Box=new Region(.1,.2,.4,.5)};
            if(mode=="hidden")a=a with {Visible=false};
            if(mode=="audit")a=a with {Audit=true};
            if(mode=="unsure")a=a with {Verdict="uncertain"};
            if(mode=="wrong-type")a=a with {Kind="blob"};
            if(mode=="camera")rec.Current=NetworkPrinter.VideoOnly;
            if(mode=="newjob")rec.Current=print with {File="changed"};
            if(mode!="no-local")
            {
                guard.Sample(print,[d.Reading],t-1200,workId:job);
                Check(guard.Sample(print,[d.Reading],t,workId:job),"local streak");
                if(mode!="no-renewal")
                {
                    var next=mode=="reused-frame"?req.Frames[1] with {At=t+5}:TestScene(t+5,160);
                    var support=mode switch {
                        "wrong-view"=>d.Reading with {View=1},"route-change"=>d.Reading with {Standard=.2f},
                        "covered"=>d.Reading with {Occluded=true},"lost-then-back"=>Pair(.02f,.02f),_=>d.Reading};
                    var original=guard.Current!;
                    if(mode=="gap")guard.Gap();
                    bool ok=guard.StillSupported(original,[support],job,next);
                    if(mode=="lost-then-back")Check(!guard.StillSupported(original,[d.Reading],job,TestScene(t+8,166)),"cannot restore rejected request");
                    if(mode is "pass" or "duplicate")Check(ok,"independent local frame after the response");
                }
            }
            Task<Outcome> Respond()=>guard.Respond(print,()=>true,default,()=>Task.CompletedTask,req,mode=="none"?null:a);
            var outcome=await Respond();
            if(mode is "pass" or "duplicate")
                Check(outcome==Outcome.Paused && await Respond()==Outcome.Ignored && rec.Sent==1,"exactly one simulated pause");
            else Check(rec.Sent==0 && outcome!=Outcome.Paused,"no command "+mode);
        }
        // An opt-in second opinion still needs physical continuity. A score alone must never start one.
        foreach(bool interrupted in new[]{false,true})
        {
            var recorder=new Recorder();
            var guard=new Guard(recorder,source with {Terra=setup with {Recheck=true}});
            long t=Environment.TickCount64-50;
            guard.Sample(print,[d.Reading],t-1000,workId:job);
            Check(guard.Sample(print,[d.Reading],t,workId:job),"first fresh trigger");
            var req=request with {Frames=[frames[0] with {At=t-1000},frames[1] with {At=t},frames[2] with {At=t+10}]};
            var normal=good with {At=t,ReceivedAt=t+15,Verdict="normal",Kind="none"};
            Check(guard.StillSupported(guard.Current!,[d.Reading],job,TestScene(t+20,173)),"renewed before comparison");
            Check(await guard.Respond(print,()=>true,default,request:req,answer:normal)==Outcome.Alert &&
                !guard.Rechecking && guard.Disagreed && recorder.Sent==0,"normal blocks a score-only retry");
            if(interrupted)guard.Gap();
            long after=Environment.TickCount64+(interrupted?1000:12000);
            Check(!guard.Sample(print,[d.Reading],after,workId:job) && !guard.Sample(print,[d.Reading],after+1100,workId:job)
                && !guard.Rechecking && recorder.Sent==0,"review expired or interrupted");
        }
        var stable=print with {Seconds=900,Progress=.98,Layer=19};
        var clean=Pair(.04f,.03f);
        foreach(string mode in new[]{"complete","pause","cancel","abandon","unknown","suspicion","gap","occlusion","glare","newtask","covered","low-confidence","moving","learn-off","gather-off","single","motion-off"})
        {
            var ar=TestArchive();var run=new StudyRun(ar,profile,new Settings(AutoLearn:mode!="learn-off",Motion:mode!="motion-off",
                Dual:mode!="single",Timelapse:new(Samples:mode!="gather-off")),_=>{});
            run.Observe(stable with {Progress=0,Seconds=2});var id=run.Id;
            run.Observe(stable);Check(id!=default && run.Id==id,"job begins at first layer");
            for(int i=0;i<6;i++)
            {
                var value=mode switch {"occlusion"=>clean with {OcclusionCheck=.2f},"covered"=>clean with {Occluded=true},
                    "low-confidence"=>clean with {Light=.91f},"moving"=>clean with {Moved=true},_=>clean};
                run.Sample(TestScene(10000+1000*i,mode=="glare"?251:136),[value],value,false);
            }
            Check(ar.Training.List().All(r=>r.Label==""),"no pre-completion training");
            if(mode=="pause")run.Observe(stable with {Status="pause"});
            if(mode=="suspicion")run.Sample(TestScene(17000),[clean],clean,true);
            if(mode=="gap")run.Interrupt("단절");
            if(mode=="newtask")run.Observe(stable with {File="new"});
            if(mode!="abandon")run.Observe(stable with {Status=mode=="cancel"?"cancel":mode=="unknown"?"ready":"completed",Progress=1});
            var rows=ar.Training.List();
            Check(rows.Count(r=>r.Label!="")== (mode=="complete"?1:0),"completion gate "+mode);
            if(mode=="complete")Check(rows.Single() is {Digest.Length:64,SourceProcessing:Frame.Raw,AnalysisProcessing:Frame.Correction,
                Scores.Light:.04f,Origin:"stable"} && rows[0].Work==id,"source, hash, job and raw scores");
        }
        var moment=DateTimeOffset.Now;
        var ar2=TestArchive();
        foreach(int offset in new[]{-30,-10,0,10,30})
            ar2.Training.Add(Incident.Create("stable",clean,moment.AddSeconds(offset)) with {Profile=profile,JobId=job,Origin="stable"},
                TestScene(1000,offset+140).Jpeg,new());
        ar2.Reviews.Finish(job,ReviewLog.Completed);
        using var net=new Vision(false);var index=new DefectTypes(false);
        void Build(){for(int i=0;i<12;i++)index.Learn(ar2,profile,Region.Default,net);}
        Build();Check(index.Count==5,"auto promotion");
        ar2.Reviews.Mark(job,moment,moment,"출력물 이탈");
        Build();Check(index.Count==3 && ar2.Training.List().Count(i=>i.Label==Archive.Normal)==2,"adjacent removal, active index rebuilt");
        ar2.Reviews.Mark(job,moment,moment,Archive.Normal);Build();
        Check(index.Count==5 && ar2.Reviews.Undo(job),"amend to normal releases adjacent frames");
        var reopened=new Archive(ar2.Folder);
        Check(reopened.Training.List().Single(i=>i.Label=="출력물 이탈").Disposition=="사용자 확정","persistent human judgement");
        ar2.Reviews.Mark(job,moment,moment,"필라멘트 뭉침");
        Check(ar2.Training.List().Any(i=>i.Label=="필라멘트 뭉침"),"amend classification");
        Check(ar2.Reviews.Undo(job) && ar2.Reviews.Undo(job),"undo two edits");
        Build();Check(index.Count==5,"normal restored");
        ar2.Add(Incident.Create("duplicate",null,moment) with {Profile=profile,JobId=Guid.NewGuid(),Label=Archive.Normal},TestScene(1,140).Jpeg,new());
        ar2.Reviews.Mark(job,moment,moment,ReviewLog.Holdout);Build();
        Check(index.Count==0,"whole job held out including cross-job duplicate");
        Check(ar2.Reviews.Undo(job),"undo holdout");
        var preserved=TestArchive();
        var oldItem=Incident.Create("old manual",null,moment.AddDays(-50)) with {Label=Archive.Normal,JobId=job};
        preserved.Add(oldItem,frames[0].Jpeg,new());
        preserved.Reviews.Mark(job,oldItem.Time,oldItem.Time,ReviewLog.Exclude);
        Check(preserved.Prune(new Settings(KeepDays:1))==0 && preserved.Reviews.Undo(job) &&
            preserved.List().Single().Label==Archive.Normal,"protect excluded original and rollback");
        var heldOne=ar2.List().Single().Digest!;
        ar2.Reviews.Mark(Guid.NewGuid(),moment.AddDays(-2),moment.AddDays(-2),ReviewLog.Holdout,heldFrames:[heldOne]);
        Build();Check(index.Count==4,"unsampled timelapse frame reserved across jobs");
        var legacy=new Storage(TestArchive().Folder);
        Directory.CreateDirectory(legacy.Home);
        File.WriteAllText(Path.Combine(legacy.Home,"settings.json"),"{\"AutoPause\":true,\"AutoStart\":false}");
        Check(legacy.Read() is {AutoPause:true,AutoStart:false,Terra:null,AutoLearn:true},"legacy local control retained");
        Console.WriteLine("v1.7 local replay, promotion, rollback, isolation, mock Responses + Chat, budgets and command interlock passed");
    }
}
