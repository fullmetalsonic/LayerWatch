using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LayerWatch;

internal sealed record Device(string Address, string Serial)
{
    public static bool Local(string ip) => IPAddress.TryParse(ip, out var a) && a.ToString() == ip &&
        a.GetAddressBytes() is [10,_,_,_] or [192,168,_,_] or [172,>=16 and <=31,_,_];

    internal static Device? Parse(string ip, byte[] data)
    {
        if (!Local(ip) || data.Length < 274 ||
            BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(136)) != 36 ||
            BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(142)) != 8898) return null;
        var serial = Encoding.ASCII.GetString(data, 146, 128).Split('\0')[0];
        return Regex.IsMatch(serial, @"\A[A-Za-z0-9_-]{6,64}\z") ? new(ip, serial) : null;
    }

    public static async Task<Device[]> Find(string? address, CancellationToken token)
    {
        if (address != null && !Local(address)) throw new InvalidDataException("프린터의 사설 IPv4 주소를 입력하세요.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(address == null ? 2000 : 1500);
        var ct = limit.Token;
        var results = new Dictionary<string,Device>();
        using var client = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        var destinations = new HashSet<string>();
        if (address != null) destinations.Add(address);
        else
        {
            destinations.Add("255.255.255.255");
            foreach (var net in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up &&
                         n.GetIPProperties().GatewayAddresses.Count > 0))
            foreach (var ip in net.GetIPProperties().UnicastAddresses.Where(x => Local(x.Address.ToString()) && x.PrefixLength is >= 16 and <= 30))
            {
                var bytes = ip.Address.GetAddressBytes();
                var mask = ip.IPv4Mask.GetAddressBytes();
                for (int i=0; i<4; i++) bytes[i] |= (byte)~mask[i];
                destinations.Add(new IPAddress(bytes).ToString());
            }
        }
        try
        {
            foreach (var target in destinations)
                try { await client.SendAsync("FIND"u8.ToArray(), new IPEndPoint(IPAddress.Parse(target),48899), ct); }
                catch (SocketException) when (address == null) { }
            while (true)
            {
                var r = await client.ReceiveAsync(ct);
                var ip = r.RemoteEndPoint.Address.ToString();
                if (address != null && ip != address) continue;
                if (Parse(ip,r.Buffer) is not Device device) continue;
                results[ip] = device;
                if (address != null) break;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        return results.Values.ToArray();
    }

    public static async Task<Device> Resolve(string address, CancellationToken ct) =>
        (await Find(address,ct)).FirstOrDefault() ?? throw new InvalidDataException("AD5M Pro를 찾지 못했습니다. IP와 네트워크를 확인하세요.");
}

internal sealed record Job(string Status, string File, double Progress, int Layer, int Total, int Seconds,
                           double Nozzle, double Bed, double NozzleTarget, double BedTarget,bool CanPause=true)
{
    public bool CameraOnly=>Status=="camera";
    public bool Analyzable=>Running || CameraOnly;
    public bool Starting => Status == "printing" && File.Length > 0 && Progress==0 && Seconds>0;
    // Some firmware reports 100% minutes before it reports completion.
    public bool Running => Status == "printing" && File.Length > 0 && Progress is > 0 and <= 1 && Seconds > 0;
    public bool PauseAllowed => Running && Progress < 1 && CanPause;
    public bool Paused => Status is "pause" or "paused";
    public bool Ended => Status is "ready" or "completed" or "cancel";
    public bool Continues(Job prior) => File == prior.File && Seconds >= prior.Seconds && Progress + .0001 >= prior.Progress;
    public string Label => Status switch {
        "camera"=>"카메라 전용", "ready" => "대기 중", "printing" => Running ? "출력 중" : "출력 준비 중", "heating" => "예열 중",
        "pause" or "paused" => "일시정지", "pausing" => "정지하는 중", "completed" => "출력 완료",
        "cancel" => "출력 취소됨", "canceling" => "취소 중", "busy" => "작업 준비 중", "error" => "프린터 오류",
        _ => "상태 확인 중"
    };

    internal static Job Parse(JsonElement d)
    {
        string Text(string key) => d.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String ? v.GetString() ?? "" : "";
        double Number(string key) => d.TryGetProperty(key,out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetDouble(out var n) && double.IsFinite(n) ? n : 0;
        return new(Text("status"),Text("printFileName").Trim(),Number("printProgress"),
            (int)Number("printLayer"),(int)Number("targetPrintLayer"),(int)Number("printDuration"),
            Number("rightTemp"), Number("platTemp"),Number("rightTargetTemp"),Number("platTargetTemp"));
    }
}

internal interface IPrinter
{
    Task<Job> Detail(CancellationToken ct);
    Task Pause(CancellationToken ct);
    Task ConfirmIdentity(CancellationToken ct);
}

internal interface ICameraPrinter : IPrinter
{
    Task ReadCamera(Action<byte[]> publish, CancellationToken ct);
}

internal interface IConnectedPrinter : ICameraPrinter,IDisposable { }

internal sealed class Printer(Device device, string pin) : IConnectedPrinter
{
    static HttpClient Client() => new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false,
        UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3), MaxResponseHeadersLength = 24 })
        { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 256 * 1024 };
    readonly HttpClient client = Client();
    public async Task ConfirmIdentity(CancellationToken ct)
    {
        if (await Device.Resolve(device.Address,ct) != device)
            throw new InvalidDataException("기기 정보가 바뀌었습니다. 프린터를 다시 연결하세요.");
    }
    async Task<JsonElement> Post(string path, object body, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        using var response = await client.PostAsJsonAsync($"http://{device.Address}:8898/{path}",body,deadline.Token);
        if (response.StatusCode != HttpStatusCode.OK) throw new IOException("프린터가 요청을 받지 못했습니다.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token));
        var root = json.RootElement;
        if (!root.TryGetProperty("code",out var code) || !code.TryGetInt32(out int result)) throw new InvalidDataException("프린터 응답을 확인할 수 없습니다.");
        if (result == 1) throw new UnauthorizedAccessException("프린터 ID가 올바르지 않습니다. 본체의 8자리를 확인하세요.");
        if (result == -2) throw new InvalidDataException("현재 펌웨어에서 로컬 제어를 거부했습니다. 네트워크 모드는 유지하세요.");
        if (result != 0) throw new InvalidDataException($"프린터가 요청을 거부했습니다. 오류 {result}");
        return root.Clone();
    }
    public async Task<Job> Detail(CancellationToken ct)
    {
        var root = await Post("detail",new {serialNumber=device.Serial,checkCode=pin},ct);
        var job = Job.Parse(root.GetProperty("detail"));
        if (string.IsNullOrEmpty(job.Status)) throw new InvalidDataException("출력 상태가 비어 있습니다.");
        return job;
    }
    public async Task Pause(CancellationToken ct)
    {
        await Post("control",new {serialNumber=device.Serial,checkCode=pin,
            payload=new {cmd="jobCtl_cmd",args=new {jobID="",action="pause"}}},ct);
    }

    public async Task ReadCamera(Action<byte[]> publish, CancellationToken ct)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(6000);
        using var response=await client.GetAsync($"http://{device.Address}:8080/?action=stream", HttpCompletionOption.ResponseHeadersRead,deadline.Token);
        if(response.StatusCode!=HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType?.StartsWith("multipart/",StringComparison.OrdinalIgnoreCase)!=true)
            throw new IOException("카메라가 준비되지 않았습니다.");
        using var stream=await response.Content.ReadAsStreamAsync(deadline.Token);
        await ReadFrames(stream,publish,deadline);
    }

    internal static async Task ReadFrames(Stream stream, Action<byte[]> publish, CancellationTokenSource deadline)
    {
        byte[] buffer=new byte[16384];
        using var jpg=new MemoryStream(100000);
        int prev=-1;
        while(true)
        {
            int length=await stream.ReadAsync(buffer,deadline.Token);
            if(length==0)throw new EndOfStreamException();
            for(int i=0;i<length;i++)
            {
                int b=buffer[i];
                if(jpg.Length==0)
                {
                    if(prev==255 && b==216) { jpg.WriteByte(255);jpg.WriteByte(216); }
                }
                else
                {
                    jpg.WriteByte((byte)b);
                    if(jpg.Length>2_000_000) throw new InvalidDataException("카메라 프레임이 너무 큽니다.");
                    if(prev==255 && b==217)
                    {
                        deadline.CancelAfter(6000);
                        publish(jpg.ToArray());
                        jpg.SetLength(0);
                    }
                }
                prev=b;
            }
        }
    }
    public void Dispose() => client.Dispose();
}
