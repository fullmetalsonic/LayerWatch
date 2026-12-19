using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace LayerWatch;

internal enum LinkType { FlashForge, OctoPrint, Moonraker, Camera }
internal record ServerProfile(LinkType Type,string Server,string ApiKey,string Camera,string User="",string Password="")
{
    public string Name=>Type switch { LinkType.OctoPrint=>"OctoPrint",LinkType.Moonraker=>"Klipper / Moonraker",_=>"네트워크 카메라" };
    public bool ViewOnly=>Type==LinkType.Camera;
    internal static Uri Address(string url,bool server)
    {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme is not ("http" or "https") ||
           uri.UserInfo!="" || uri.Fragment!="" || (server && uri.Query!="") || url.Contains('\\') ||
           !(Device.Local(uri.Host) || uri.Host is "127.0.0.1" or "localhost" ||
             (uri.HostNameType==UriHostNameType.Dns && (!uri.Host.Contains('.') ||
              uri.Host.EndsWith(".local") || uri.Host.EndsWith(".lan")))))
            throw new InvalidDataException(server?"서버의 내부 HTTP(S) 기본 주소를 입력하세요. 웹 화면의 #, 쿼리, 계정 정보는 제외하세요.":
                "내부 HTTP(S) 카메라 주소를 입력하세요. 계정은 아래에 따로 입력하고 RTSP는 MJPEG로 변환하세요.");
        return server?new Uri(uri.AbsoluteUri.TrimEnd('/')+"/"):uri;
    }
    public Uri? Endpoint=>ViewOnly?null:Address(Server,true);
    public Uri Video=>Camera=="" && Endpoint is {} root?new(root,"webcam/?action=stream"):Address(Camera,false);
    public void Validate()
    {
        if(Type is not (LinkType.OctoPrint or LinkType.Moonraker or LinkType.Camera) ||
           (ViewOnly && (Server!="" || ApiKey!="")) || ApiKey.Any(c=>c<33 || c>126) ||
           User.Contains(':') || (User=="" && Password!=""))
            throw new InvalidDataException("연결 방식, API 키 또는 카메라 계정 입력을 확인하세요.");
        _=Endpoint;_=Video;
    }
}

internal sealed class NetworkPrinter : IConnectedPrinter
{
    readonly ServerProfile config;
    readonly HttpClient client;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,IPAddress> targets=new();
    public NetworkPrinter(ServerProfile profile,HttpMessageHandler? handler=null)
    {
        profile.Validate();
        config=profile;
        client=new(handler??new SocketsHttpHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=false,
            ConnectCallback=Connect,ConnectTimeout=TimeSpan.FromSeconds(3),MaxResponseHeadersLength=24})
            {Timeout=Timeout.InfiniteTimeSpan,MaxResponseContentBufferSize=256*1024};
    }
    async ValueTask<Stream> Connect(SocketsHttpConnectionContext context,CancellationToken ct)
    {
        var endpoint=context.DnsEndPoint;
        // Check DNS results, then connect directly to the same LAN address for the session.
        if(!targets.TryGetValue(endpoint.Host,out var ip))
        {
            var answers=await Dns.GetHostAddressesAsync(endpoint.Host,AddressFamily.InterNetwork,ct);
            var address=answers.FirstOrDefault(a=>Device.Local(a.ToString()) ||
                (endpoint.Host is "localhost" or "127.0.0.1" && a.Equals(IPAddress.Loopback)));
            if(address==null)throw new IOException("내부 주소가 아닙니다.");
            ip=targets.GetOrAdd(endpoint.Host,address);
        }
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try{await socket.ConnectAsync(ip,endpoint.Port,ct);return new NetworkStream(socket,true);}
        catch{socket.Dispose();throw;}
    }
    internal string? ConnectedIP(string host)=>targets.TryGetValue(host,out var ip)?ip.ToString():null;
    public void Dispose()=>client.Dispose();

    static void Check(HttpResponseMessage response,bool video)
    {
        if(response.IsSuccessStatusCode)return;
        if(!video && (int)response.StatusCode>=500)throw new IOException("프린터 서버가 일시적으로 응답하지 않습니다.");
        if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidDataException(video?"카메라 접근 거부 · 사용자 이름과 암호를 확인하세요.":
                "서버 접근 거부 · API 키와 상태 조회 권한을 확인하세요.");
        throw new InvalidDataException((video?"카메라 응답 오류":"제어 API 응답 오류")+$" ({(int)response.StatusCode}) · 주소와 포트를 확인하세요.");
    }
    async Task<JsonElement> Api(string path,CancellationToken ct,object? body=null)
    {
        if(config.Endpoint is not {} root)throw new InvalidOperationException("카메라 전용");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(4000);
        using var request=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,new Uri(root,path));
        if(body!=null)request.Content=JsonContent.Create(body);
        if(config.ApiKey!="")request.Headers.Add("X-Api-Key",config.ApiKey);
        using var response=await client.SendAsync(request,timeout.Token);
        Check(response,false);
        if(response.StatusCode==HttpStatusCode.NoContent && body!=null)return default;
        using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
        var result=json.RootElement;
        if(result.ValueKind!=JsonValueKind.Object || result.TryGetProperty("error",out _))
            throw new InvalidDataException("서버가 요청을 거부했습니다. 연결 방식과 권한을 확인하세요.");
        return result.Clone();
    }
    static JsonElement At(JsonElement obj,string key)=>obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(key,out var v)?v:default;
    static string Str(JsonElement obj,string key)=>At(obj,key) is {ValueKind:JsonValueKind.String} e?e.GetString()?.Trim()??"":"";
    static double Num(JsonElement obj,string key,double missing=0)=>At(obj,key) is {ValueKind:JsonValueKind.Number} e &&
        e.TryGetDouble(out var n) && double.IsFinite(n)?n:missing;
    static double Temp(JsonElement obj,string key,string field)=>Num(At(obj,key),field,double.NaN);

    public async Task ConfirmIdentity(CancellationToken ct)
    {
        if(config.ViewOnly)return;
        if(config.Type==LinkType.OctoPrint)
        {
            var v=await Api("api/version",ct);
            if(Str(v,"server")!="" && Str(v,"text").Contains("OctoPrint",StringComparison.OrdinalIgnoreCase))return;
        }
        else
        {
            var info=At(await Api("server/info",ct),"result");
            if(Str(info,"moonraker_version")!="" && At(info,"klippy_connected").ValueKind==JsonValueKind.True)return;
        }
        throw new InvalidDataException("서버 종류 또는 프린터 연결 상태가 맞지 않습니다. 제어 서버의 주소를 확인하세요.");
    }

    public static readonly Job VideoOnly=new("camera","",0,0,0,0,double.NaN,double.NaN,0,0,false);
    public async Task<Job> Detail(CancellationToken ct)
    {
        if(config.ViewOnly)return VideoOnly;
        if(config.Type==LinkType.OctoPrint)
        {
            JsonElement temps=default;
            // Temperature permission can be narrower than job permission.
            try {temps=At(await Api("api/printer?exclude=state,sd",ct),"temperature");}
            catch(Exception e) when(!ct.IsCancellationRequested && e is InvalidDataException or HttpRequestException or OperationCanceledException or JsonException){}
            var data=await Api("api/job",ct);
            var file=At(At(data,"job"),"file");
            var progress=At(data,"progress");
            string status=Str(data,"state").ToLowerInvariant() switch {
                "operational"=>"ready","printing"=>"printing","paused"=>"pause","pausing"=>"pausing","resuming"=>"resuming",
                "cancelling"=>"canceling","starting"=>"busy","finishing"=>"busy",
                _=>throw new InvalidDataException("OctoPrint에서 프린터가 온라인인지 확인하세요.")};
            return new(status,Str(file,"path") is {Length:>0} path?path:Str(file,"name"),Num(progress,"completion")/100,
                0,0,(int)Num(progress,"printTime"),Temp(temps,"tool0","actual"),Temp(temps,"bed","actual"),
                Temp(temps,"tool0","target"),Temp(temps,"bed","target"));
        }
        var data2=await Api("printer/objects/query?print_stats&virtual_sdcard&extruder&heater_bed&pause_resume",ct);
        var state=At(At(data2,"result"),"status");
        var stats=At(state,"print_stats");
        var detail=At(stats,"info");
        var paused=At(At(state,"pause_resume"),"is_paused");
        string mode=Str(stats,"state") switch {
            "printing" when paused.ValueKind==JsonValueKind.True=>"pause",
            "printing"=>"printing","standby"=>"ready","complete"=>"completed","cancelled"=>"cancel","paused"=>"pause","error"=>"error",
            _=>throw new InvalidDataException("Moonraker에서 Klipper의 print_stats와 연결 상태를 확인하세요.")};
        return new(mode,Str(stats,"filename"),Num(At(state,"virtual_sdcard"),"progress"),(int)Num(detail,"current_layer"),
            (int)Num(detail,"total_layer"),(int)Num(stats,"print_duration"),Temp(state,"extruder","temperature"),
            Temp(state,"heater_bed","temperature"),Temp(state,"extruder","target"),Temp(state,"heater_bed","target"),
            CanPause:paused.ValueKind==JsonValueKind.False);
    }
    public async Task Pause(CancellationToken ct)
    {
        if(config.ViewOnly)throw new InvalidOperationException("카메라는 프린터를 제어하지 않습니다.");
        if(config.Type==LinkType.OctoPrint)
            await Api("api/job",ct,new {command="pause",action="pause"});
        else if(Str(await Api("printer/print/pause",ct,new {}),"result")!="ok")
            throw new IOException("일시정지 응답 미확인");
    }

    public async Task ReadCamera(Action<byte[]> publish,CancellationToken ct)
    {
        while(true)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(6000);
            using var request=new HttpRequestMessage(HttpMethod.Get,config.Video);
            request.Headers.CacheControl=new CacheControlHeaderValue{NoCache=true};
            if(config.User!="")request.Headers.Authorization=new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(config.User+":"+config.Password)));
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token);
            Check(response,true);
            string? type=response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
            using var stream=await response.Content.ReadAsStreamAsync(deadline.Token);
            if(type?.StartsWith("multipart/")==true)await Printer.ReadFrames(stream,publish,deadline);
            if(type!="image/jpeg")throw new InvalidDataException("카메라 영상 대신 다른 응답을 받았습니다. MJPEG 또는 JPEG 직접 주소를 확인하세요.");
            using var buffer=new MemoryStream();
            byte[] chunk=new byte[16384];
            int n;
            while((n=await stream.ReadAsync(chunk,deadline.Token))>0)
            {
                if(buffer.Length+n>2_000_000)throw new InvalidDataException("JPEG 한 장은 2 MB 이하여야 합니다.");
                buffer.Write(chunk,0,n);
            }
            publish(buffer.ToArray());
            await Task.Delay(1000,ct);
        }
    }
    public async Task<BitmapSource> Preview(CancellationToken ct)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        BitmapSource? still=null;
        try {await ReadCamera(bytes=>{still=Frame.Decode(bytes);stop.Cancel();},stop.Token);}
        catch(OperationCanceledException) when(still!=null && !ct.IsCancellationRequested){}
        return still??throw new InvalidDataException("카메라 영상을 읽지 못했습니다.");
    }
}
