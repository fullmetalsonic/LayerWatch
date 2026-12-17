using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LayerWatch;

internal sealed record Mobile(bool Telegram=false,string Token="",string Chat="",bool Ntfy=false,
    string Server="https://ntfy.sh",string Topic="",string Access="",bool Photo=false)
{
    static readonly HttpClient client=new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,UseProxy=false,ConnectTimeout=TimeSpan.FromSeconds(5)
    }) {Timeout=TimeSpan.FromSeconds(12),MaxResponseContentBufferSize=128*1024};
    public string? Error()
    {
        if(Telegram && (!Regex.IsMatch(Token,@"\A[0-9]{5,18}:[A-Za-z0-9_-]{20,120}\z") ||
            !Regex.IsMatch(Chat,@"\A(-?[0-9]{1,20}|@[A-Za-z][A-Za-z0-9_]{4,31})\z")))
            return "텔레그램 봇 토큰과 채팅 ID를 확인하세요.";
        if(Ntfy && (!Uri.TryCreate(Server,UriKind.Absolute,out var u) || u.Scheme!="https" ||
            u.AbsolutePath!="/" || u.UserInfo!="" || u.Query!="" || u.Fragment!="" || u.IsLoopback))
            return "ntfy 서버 주소는 경로 없이 https://로 입력하세요.";
        if(Ntfy && (!Regex.IsMatch(Topic,@"\A[A-Za-z0-9_-]{1,64}\z") || !Regex.IsMatch(Access,@"\A[A-Za-z0-9._~-]{0,256}\z")))
            return "ntfy 주제와 액세스 토큰을 확인하세요.";
        return null;
    }

    HttpRequestMessage Request(bool telegram,string message,byte[]? picture)
    {
        ByteArrayContent Image()
        {
            var image=new ByteArrayContent(picture!);
            image.Headers.ContentType=new MediaTypeHeaderValue("image/jpeg");
            return image;
        }
        if(telegram)
        {
            var form=new MultipartFormDataContent();
            form.Add(new StringContent(Chat),"chat_id");
            form.Add(new StringContent(message,Encoding.UTF8),picture==null?"text":"caption");
            if(picture!=null)form.Add(Image(),"photo","detection.jpg");
            string method=picture==null?"sendMessage":"sendPhoto";
            return new(HttpMethod.Post,$"https://api.telegram.org/bot{Token}/{method}"){Content=form};
        }
        var request=new HttpRequestMessage(HttpMethod.Put,Server.TrimEnd('/')+"/"+Topic);
        if(Access.Length>0)request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",Access);
        request.Headers.Add("X-Title","LayerWatch");
        if(picture==null)request.Content=new StringContent(message,Encoding.UTF8);
        else
        {
            request.Content=Image();
            request.Headers.Add("X-Filename","detection.jpg");
            request.Headers.Add("X-Message","=?UTF-8?B?"+Convert.ToBase64String(Encoding.UTF8.GetBytes(message))+"?=");
        }
        return request;
    }

    public async Task<string[]> Send(string message,byte[]? picture,CancellationToken ct,HttpClient? transport=null)
    {
        if(Error() is {} error)return [error];
        async Task<string> Deliver(bool telegram)
        {
            var name=telegram?"텔레그램":"ntfy";
            try
            {
                using var req=Request(telegram,"LayerWatch · "+message,Photo?picture:null);
                using var response=await (transport??client).SendAsync(req,ct).ConfigureAwait(false);
                if(!response.IsSuccessStatusCode)return $"{name} 전송 실패 · HTTP {(int)response.StatusCode}";
                using var doc=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
                var root=doc.RootElement;
                bool ok=telegram?root.GetProperty("ok").GetBoolean():
                    root.GetProperty("event").GetString()=="message" && root.GetProperty("topic").GetString()==Topic;
                if(ok)return name+" 서버 접수 완료";
            }
            catch(Exception){ /* Network exceptions may contain tokens and private topics. */ }
            return name+" 전송 미확인 · 연결과 설정을 확인하세요.";
        }
        var work=new List<Task<string>>();
        if(Telegram)work.Add(Deliver(true));
        if(Ntfy)work.Add(Deliver(false));
        return await Task.WhenAll(work).ConfigureAwait(false);
    }
    public override string ToString()=>"LayerWatch mobile settings";
}
