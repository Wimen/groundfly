using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

// The peer is an embedded, isolated browser with no key and no desktop
// permissions. Only this native side receives the already authorized inputs.
// An ack means the local peer accepted a block, never that Qwen saw a frame.
public sealed class QwenRtcConnection : IQwenLiveConnection, IQwenSpokenConnection, IAsyncDisposable
{
    public interface IPeer : IAsyncDisposable
    {
        Task SendAsync(string envelope, CancellationToken ct);
        Task<string> ReceiveAsync(CancellationToken ct);
    }

    // Optional native, read-only shared memory. One tightly packed BGRX
    // image per acknowledgement, with a monotonic local capture time in µs.
    public interface IRawPeer : IPeer
    {
        Task SendPixelsAsync(int id,ReadOnlyMemory<byte> bgrx,int width,int height,long stamp,CancellationToken ct);
    }

    readonly IPeer peer;
    readonly CancellationTokenSource life;
    readonly Channel<string> events = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        { SingleReader = true, SingleWriter = true });
    readonly ConcurrentDictionary<int,TaskCompletionSource<bool>> writes = [];
    static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 8 };
    Task? pump;
    const int Created=1, Configuring=2, Ready=3;
    int id, phase, disposed;
    volatile bool audioBacklog;
    readonly Lock videoGate=new();
    readonly CancellationTokenSource videoEnd=new();
    Task? suspension;
    long lastStamp=-1;
    readonly long origin=Stopwatch.GetTimestamp();
    public bool SupportsPixels => peer is IRawPeer;
    public bool Playback { get; private init; }
    public string QwenModel => DashScopeWire.DefaultModel;

    QwenRtcConnection(IPeer peer, CancellationToken ct) => (this.peer,life) =
        (peer,CancellationTokenSource.CreateLinkedTokenSource(ct));

    // Takes ownership even on failed negotiation. The offer/answer and key
    // live in this call only; the running session never retains credentials.
    public static Task<QwenRtcConnection> OpenAsync(IPeer peer, DashScopeOptions options, string key, CancellationToken ct, bool playback=false) =>
        OpenAsync(peer,(sdp,token)=>QwenRtcSignaling.ExchangeAsync(options,key,sdp,token),ct,playback);

    internal static async Task<QwenRtcConnection> OpenAsync(IPeer peer,
        Func<string,CancellationToken,Task<string>> exchange, CancellationToken ct, bool playback=false)
    {
        var connection = new QwenRtcConnection(peer,ct) { Playback=playback };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        try
        {
            using (var init = Parse(await peer.ReceiveAsync(token).ConfigureAwait(false)))
                if (Str(init.RootElement,"type") != "ready") throw new InvalidDataException("RTC peer did not initialize");
            await peer.SendAsync(JsonSerializer.Serialize(new { type="start", playback }),token).ConfigureAwait(false);
            using var offer = Parse(await peer.ReceiveAsync(token).ConfigureAwait(false));
            if (Str(offer.RootElement,"type") != "offer" || Str(offer.RootElement,"sdp") is not { } sdp)
                throw new InvalidDataException("RTC offer unavailable");
            var answer = await exchange(sdp,token).ConfigureAwait(false);
            await peer.SendAsync(JsonSerializer.Serialize(new { type="answer",sdp=answer }),token).ConfigureAwait(false);
            connection.pump = connection.PumpAsync();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            if (timeout.IsCancellationRequested && !ct.IsCancellationRequested) throw new TimeoutException("RTC negotiation timeout");
            throw;
        }
    }

    static JsonDocument Parse(string value)
    {
        if (value.Length is 0 or > 2_097_152) throw new InvalidDataException("Invalid RTC message size");
        return JsonDocument.Parse(value,Strict);
    }

    // A single reader routes correlated peer acknowledgments independently
    // of provider events. A slow event consumer cannot stall capture silently.
    async Task PumpAsync()
    {
        Exception? fault = null;
        var token = life.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var doc = Parse(await peer.ReceiveAsync(token).ConfigureAwait(false));
                var e = doc.RootElement;
                switch (Str(e,"type"))
                {
                    case "ack":
                        int seq = e.GetProperty("id").GetInt32();
                        if (!writes.TryRemove(seq,out var tcs)) throw new InvalidDataException("Unexpected RTC acknowledgement");
                        tcs.TrySetResult(!e.TryGetProperty("dropped",out var drop) || drop.ValueKind==JsonValueKind.False);
                        break;
                    case "event":
                        if (Str(e,"json") is not { Length:>0 and <=1_048_576 } json || !events.Writer.TryWrite(json))
                            throw new InvalidDataException("Invalid RTC event or queue full");
                        break;
                    case "failed" when Str(e,"reason") is "audio_backlog" or "audio_writer_stalled":
                        // A local writer deadline can terminate either half of
                        // the peer first. Preserve only this known category.
                        audioBacklog=true;
                        return;
                    default:
                        throw new IOException("RTC peer stopped");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { fault=new IOException("RTC connection interrupted"); }
        finally
        {
            events.Writer.TryComplete(fault);
            life.Cancel();
            foreach (var entry in writes)
                if (writes.TryRemove(entry.Key,out var blocked)) blocked.TrySetCanceled(token);
        }
    }

    public async Task<string> ReceiveAsync(CancellationToken token)
    {
        string json;
        try { json = await events.Reader.ReadAsync(token).ConfigureAwait(false); }
        catch (ChannelClosedException) when (audioBacklog && !token.IsCancellationRequested)
        {
            throw new AudioDelayException();
        }
        if (audioBacklog && !token.IsCancellationRequested) throw new AudioDelayException();
        life.Token.ThrowIfCancellationRequested();
        using var packet = JsonDocument.Parse(json,new JsonDocumentOptions { AllowDuplicateProperties=false });
        // An unsolicited or out-of-order update cannot authorize capture.
        // Subsequent task tool updates keep the existing audio track alive.
        switch (Str(packet.RootElement,"type"))
        {
            case "session.created": Interlocked.CompareExchange(ref phase,Created,0); break;
            case "session.updated": Interlocked.CompareExchange(ref phase,Ready,Configuring); break;
        }
        return json;
    }

    public Task SendAsync(string json,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var packet=JsonDocument.Parse(json,new JsonDocumentOptions { AllowDuplicateProperties=false });
        var type=Str(packet.RootElement,"type");
        if (type is not ("session.update" or "response.create" or "response.cancel" or "conversation.item.create"))
            throw new InvalidOperationException("Invalid RTC control event");
        if (type=="session.update" && Interlocked.CompareExchange(ref phase,Configuring,Created)==0)
            throw new InvalidOperationException("RTC session is not created");
        return PostAsync(n=>JsonSerializer.Serialize(new { type="event",id=n,json }),token);
    }

    public Task SendAudioAsync(QwenAudioBlock block,CancellationToken ct)
    {
        if (Volatile.Read(ref phase)!=Ready || block.Pcm16.Length is <2 or >10240 || block.Pcm16.Length%2!=0)
            throw new InvalidOperationException("RTC audio is not ready");
        return PostAsync(n=>JsonSerializer.Serialize(new {type="audio",id=n,pcm=Convert.ToBase64String(block.Pcm16.Span)}),ct);
    }

    public Task SendVideoAsync(QwenVideoFrame frame,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Volatile.Read(ref phase)!=Ready || videoEnd.IsCancellationRequested || Volatile.Read(ref disposed)!=0)
            throw new InvalidOperationException("RTC video is not ready");
        if (frame.Pixels is { } pixels)
        {
            if (!pixels.Valid || !frame.Jpeg.IsEmpty || peer is not IRawPeer raw ||
                frame.CaptureStarted<origin || frame.CaptureStarted>Stopwatch.GetTimestamp())
                throw new InvalidOperationException("Invalid RTC video surface");
            long stamp=Stopwatch.GetElapsedTime(origin,frame.CaptureStarted).Ticks/10;
            // The browser requires strictly increasing microsecond timestamps.
            // Reject a stale sample before it can retire the entire peer.
            lock (videoGate)
            {
                if (stamp<=lastStamp) throw new InvalidOperationException("Out-of-order RTC video surface");
                lastStamp=stamp;
            }
            return WriteAsync((n,token)=>raw.SendPixelsAsync(n,pixels.Bgrx,pixels.Width,pixels.Height,stamp,token),ct,true);
        }
        if (frame.Jpeg.Length is <4 or >194560) throw new InvalidOperationException("Invalid RTC video image");
        return PostAsync(n=>JsonSerializer.Serialize(new {type="video",id=n,jpeg=Convert.ToBase64String(frame.Jpeg.Span)}),ct,true);
    }

    // An accepted VideoFrame is still in the local track generator. Ask
    // the native peer for outbound encoder and RTP progress. It is not a
    // server receipt and cannot identify what the model has attended to.
    internal Task<bool> WaitForEncoderAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref phase)!=Ready || videoEnd.IsCancellationRequested || Volatile.Read(ref disposed)!=0)
            throw new InvalidOperationException("RTC video is not ready");
        return WriteAsync((n,token)=>peer.SendAsync(JsonSerializer.Serialize(new {type="encoded",id=n}),token),
            ct,video:true,allowDrop:true);
    }

    public Task SilenceAsync(CancellationToken ct) =>
        Playback && !life.IsCancellationRequested
            ? PostAsync(n=>JsonSerializer.Serialize(new {type="silence",id=n}),ct)
            : Task.CompletedTask;

    public Task SuspendVideoAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (videoGate)
        {
            if (life.IsCancellationRequested) return Task.CompletedTask;
            return suspension ??= SuspendAsync(ct);
        }
    }

    async Task SuspendAsync(CancellationToken ct)
    {
        // Stop both a queued native copy and an outstanding renderer ack.
        // The caller does not have to cancel the entire microphone session.
        var cancelled=videoEnd.CancelAsync();
        try { await PostAsync(n=>JsonSerializer.Serialize(new {type="suspend",id=n,paused=true}),ct).ConfigureAwait(false); }
        finally { await cancelled.ConfigureAwait(false); }
    }

    Task PostAsync(Func<int,string> envelope,CancellationToken ct,bool video=false) =>
        WriteAsync((n,token)=>peer.SendAsync(envelope(n),token),ct,video);

    async Task<bool> WriteAsync(Func<int,CancellationToken,Task> send,CancellationToken ct,bool video,bool allowDrop=false)
    {
        var detached = video ? videoEnd.Token : default;
        using var stop = video ? CancellationTokenSource.CreateLinkedTokenSource(life.Token,ct,detached)
            : CancellationTokenSource.CreateLinkedTokenSource(life.Token,ct);
        stop.CancelAfter(TimeSpan.FromSeconds(4));
        if (audioBacklog && !ct.IsCancellationRequested && !detached.IsCancellationRequested)
            throw new AudioDelayException();
        stop.Token.ThrowIfCancellationRequested();
        var seq=Interlocked.Increment(ref id);
        var pending=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!writes.TryAdd(seq,pending)) throw new InvalidOperationException("RTC sequence collision");
        try
        {
            await send(seq,stop.Token).ConfigureAwait(false);
            bool accepted=await pending.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            if (video)
            {
                ct.ThrowIfCancellationRequested();
                detached.ThrowIfCancellationRequested();
            }
            if (!accepted && !allowDrop) throw new IOException("RTC media dropped");
            return accepted;
        }
        catch (OperationCanceledException) when (video && (ct.IsCancellationRequested || detached.IsCancellationRequested))
        {
            // A late ack for a frame being detached is consumed by the pump.
            throw;
        }
        catch (OperationCanceledException) when (audioBacklog && !ct.IsCancellationRequested)
        {
            writes.TryRemove(seq,out _);
            throw new AudioDelayException();
        }
        catch
        {
            writes.TryRemove(seq,out _);
            // An STA copy completion can resume after DisposeAsync. Preserve
            // the original cancellation or peer fault on this late path.
            try { life.Cancel(); }
            catch (ObjectDisposedException) when (Volatile.Read(ref disposed)!=0) { }
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed,1)!=0) return;
        life.Cancel();
        try
        {
            if (pump!=null) await pump.ConfigureAwait(false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try { await peer.SendAsync("""{"type":"stop"}""",timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false); }
            catch (Exception) { /* Disposing the isolated controller also releases the peer. */ }
        }
        finally
        {
            await peer.DisposeAsync().ConfigureAwait(false);
            videoEnd.Dispose();
            life.Dispose();
        }
    }
}
