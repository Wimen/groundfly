using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Groundfly.Core;

// This is a distinct protocol, including binary media. It cannot be
// substituted for a DashScope socket by changing a host or a model string.
public interface IMossWire : IRealtimeWire
{
    Task SendBinaryAsync(byte[] bytes, CancellationToken ct);
}

public sealed class MossWire : IMossWire, IDisposable
{
    public const string Model = "moss-live-1.1";
    public static Uri Endpoint { get; } = new("wss://api.mosi.cn/v1/realtime?model=" + Model);
    readonly ClientWebSocket socket = new();
    readonly HttpMessageInvoker http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
    int disposed;
    public long AudioReceived { get; private set; }

    public async Task ConnectAsync(string key, CancellationToken ct)
    {
        if (!DashScopeOptions.UsableKey(key)) throw new ArgumentException("Invalid MOSS credential");
        socket.Options.CollectHttpResponseDetails = true;
        socket.Options.SetRequestHeader("Authorization","Bearer " + key);
        try { await socket.ConnectAsync(Endpoint,http,ct); }
        catch (WebSocketException)
        {
            throw Failure((int?)socket.HttpStatusCode switch
            {
                402 or 429 => FailureKind.BillingOrLimit,
                401 or 403 => FailureKind.Permission,
                _ => FailureKind.Service
            });
        }
    }

    public Task SendAsync(string json, CancellationToken ct) => socket.SendAsync(
        new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, ct);

    public Task SendBinaryAsync(byte[] bytes, CancellationToken ct) => socket.SendAsync(
        new ArraySegment<byte>(bytes), WebSocketMessageType.Binary, true, ct);

    public async Task<string> ReceiveAsync(CancellationToken ct)
    {
        var chunk = new byte[16_384];
        using var data = new MemoryStream();
        int bytes = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(chunk),ct);
            if (result.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException();
            bytes += result.Count;
            if (bytes > 1_048_576) throw new InvalidDataException("MOSS message exceeds client limit");
            if (result.MessageType == WebSocketMessageType.Binary)
            {
                // Server-side playback acknowledgements. Groundfly renders the
                // result on screen and never loops model audio back into a mic.
                AudioReceived += result.Count;
                if (result.EndOfMessage) bytes = 0;
                continue;
            }
            data.Write(chunk,0,result.Count);
            if (result.EndOfMessage) return Encoding.UTF8.GetString(data.GetBuffer(),0,(int)data.Length);
        }
    }

    internal static InvalidDataException Failure(FailureKind kind)
    {
        var error = ProviderErrors.Reject(kind);
        error.Data["Provider"] = "MOSS";
        return error;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed,1) != 0) return;
        socket.Dispose();
        http.Dispose();
    }
}
