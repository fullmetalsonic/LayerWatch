using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LayerWatch;

internal static partial class Program
{
    sealed class ReleaseServer(Func<HttpResponseMessage> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            Check(r.Method==HttpMethod.Get && r.RequestUri?.AbsoluteUri=="https://api.github.com/repos/fullmetalsonic/LayerWatch/releases/latest"
                && r.Headers.Authorization==null && r.Content==null && r.Headers.UserAgent.ToString()=="LayerWatch","anonymous version request");
            return Task.FromResult(respond());
        }
    }
    static async Task UpdateTests()
    {
        async Task<ReleaseResult> Query(Func<HttpResponseMessage> respond)
        {
            using var client=new HttpClient(new ReleaseServer(respond));
            return await ReleaseCheck.Query(client);
        }
        Task<ReleaseResult> Tag(string name,bool prerelease=false,bool draft=false)=>
            Query(()=>new(){Content=new StringContent(JsonSerializer.Serialize(new{tag_name=name,prerelease,draft}))});
        var v=ReleaseCheck.Current;
        Check((await Tag("v"+v)).Message=="최신 정식 버전입니다.","same stable");
        Check(!(await Tag(v+"+win.1")).Newer,"build ignored");
        Check((await Tag($"v{v.Major}.{v.Minor+10}.0")).Newer,"numeric comparison");
        Check((await Tag("0.1.0")).Message.Contains("높습니다"),"older stable");
        Check((await Tag("9.0.0",true)).Latest=="—" && (await Tag("9.0.0",draft:true)).Latest=="—","skip non-public releases");
        foreach(var tag in new[]{"v9.0.0-beta.1","v9.1","9.01.1","12345678","v9.1.0+","9.0.0.0","9.0.0\n"})
            Check((await Tag(tag)).Latest=="—","invalid or non-stable tag");
        foreach(var status in new[]{403,404,429,500})
            Check((await Query(()=>new((HttpStatusCode)status))).Latest=="—","HTTP failure");
        Check((await Query(()=>throw new HttpRequestException())).Latest=="—","offline");
        Check((await Query(()=>throw new TaskCanceledException())).Latest=="—","timeout");
        Check((await Query(()=>new(){Content=new StringContent("{")})).Latest=="—","invalid JSON");
    }
}
