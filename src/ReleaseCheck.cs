using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LayerWatch;

internal record ReleaseResult(string Latest,string Message,bool Newer=false);

public static class ReleaseCheck
{
    internal const string Page="https://github.com/fullmetalsonic/LayerWatch/releases/latest";
    const string Endpoint="https://api.github.com/repos/fullmetalsonic/LayerWatch/releases/latest";
    internal static readonly Version Current=new(typeof(ReleaseCheck).Assembly.GetName().Version!.ToString(3));
    public static string Caption=>"LayerWatch  "+Current;
    static readonly HttpClient Client=new(new HttpClientHandler {UseCookies=false,AllowAutoRedirect=false})
        {Timeout=TimeSpan.FromSeconds(6),MaxResponseContentBufferSize=128*1024};
    static string OptOut=>Path.Combine(Storage.Default.Home,"skip-update-check");
    internal static bool Automatic
    {
        get=>!File.Exists(OptOut);
        set
        {
            if(value){if(File.Exists(OptOut))File.Delete(OptOut);}
            else Storage.Replace(OptOut,[]);
        }
    }

    internal static async Task<ReleaseResult> Query(HttpClient? http=null)
    {
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,Endpoint);
            request.Headers.UserAgent.ParseAdd("LayerWatch");
            using var response=await (http??Client).SendAsync(request).ConfigureAwait(false);
            if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return new("—","GitHub 요청이 제한됐습니다. 잠시 후 다시 확인하세요.");
            if(response.StatusCode==HttpStatusCode.NotFound)return new("—","공개된 정식 릴리스를 찾을 수 없습니다.");
            response.EnsureSuccessStatusCode();
            using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
            var root=doc.RootElement;
            if(root.ValueKind==JsonValueKind.Object && root.TryGetProperty("draft",out var draft) && draft.ValueKind==JsonValueKind.False &&
               root.TryGetProperty("prerelease",out var pre) && pre.ValueKind==JsonValueKind.False &&
               root.TryGetProperty("tag_name",out var tag) && tag.ValueKind==JsonValueKind.String)
            {
                var match=Regex.Match(tag.GetString()!,@"\Av?((?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2})(?:\+[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?\z",RegexOptions.NonBacktracking);
                if(match.Success && Version.TryParse(match.Groups[1].Value,out var latest))
                    return new(latest.ToString(),latest>Current?"새 버전이 있습니다. 릴리스 페이지에서 내려받으세요.":
                        latest==Current?"최신 정식 버전입니다.":"현재 버전이 최신 정식 릴리스보다 높습니다.",latest>Current);
            }
            return new("—","정식 버전 정보를 확인할 수 없습니다.");
        }
        catch(JsonException){return new("—","버전 정보를 읽을 수 없습니다.");}
        catch(OperationCanceledException){return new("—","응답 시간이 초과됐습니다. 나중에 다시 확인하세요.");}
        catch(HttpRequestException){return new("—","GitHub에 연결하지 못했습니다. 네트워크를 확인하세요.");}
    }
}
