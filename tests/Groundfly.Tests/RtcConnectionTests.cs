using Groundfly.Core;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Threading.Channels;

static class RtcConnectionTests
{
    const string Offer = "v=0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111\r\nm=video 9 UDP/TLS/RTP/SAVPF 96\r\nm=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\n";
    const string Key = "synthetic-for-local-http-handler";
    static readonly DashScopeOptions Options = new(baseUrl:"https://test-domain.cn-beijing.maas.aliyuncs.com/compatible-mode/v1");
    sealed class Http(HttpStatusCode status, string sdp) : HttpMessageHandler
    {
        internal int Calls;
        internal bool Valid;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;
            Valid = request.Method == HttpMethod.Post &&
                request.RequestUri?.AbsoluteUri=="https://test-domain.cn-beijing.maas.aliyuncs.com/api/v1/webrtc/realtime?model=qwen3.8-omni-flash-realtime" &&
                request.Headers.Authorization?.Scheme=="Bearer" && request.Headers.Authorization.Parameter==Key &&
                request.Content?.Headers.ContentType?.ToString()=="application/sdp" &&
                await request.Content.ReadAsStringAsync(ct)==Offer;
            return new HttpResponseMessage(status){ Content=new StringContent(sdp) };
        }
    }

    class Peer : QwenRtcConnection.IPeer
    {
        readonly Channel<string> replies=Channel.CreateUnbounded<string>();
        internal readonly List<string> Types=[];
        internal bool Closed, Leaked, EncoderStalled;
        internal int Held;
        internal void Report(object value) => replies.Writer.TryWrite(JsonSerializer.Serialize(value));
        internal Peer() => Report(new {type="ready"});
        public Task<string> ReceiveAsync(CancellationToken ct) => replies.Reader.ReadAsync(ct).AsTask();
        public Task SendAsync(string envelope,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Leaked |= envelope.Contains(Key) || envelope.Contains(Options.Endpoint.Host);
            using var doc=JsonDocument.Parse(envelope);
            var message=doc.RootElement;
            string type=message.GetProperty("type").GetString()!;
            Types.Add(type);
            switch (type)
            {
                case "start": Report(new { type="offer",sdp=Offer }); break;
                case "answer":
                    if (message.GetProperty("sdp").GetString()!=Offer) throw new InvalidDataException();
                    Report(new { type="event",json="""{"type":"session.created"}""" });
                    break;
                case "stop": break;
                case "encoded":
                    Report(new {type="ack",id=message.GetProperty("id").GetInt32(),dropped=EncoderStalled});
                    break;
                case "video":
                    if (message.GetProperty("jpeg").GetString()!="/9j/2Q==") throw new InvalidDataException();
                    Held=message.GetProperty("id").GetInt32();
                    break;
                default:
                    if (type=="event" && message.GetProperty("json").GetString()!.Contains("session.update"))
                        Report(new { type="event",json="""{"type":"session.updated"}""" });
                    if (type=="audio" && message.GetProperty("pcm").GetString()!="AAA=") throw new InvalidDataException();
                    if (type=="suspend" && Held!=0) Report(new {type="ack",id=Held,dropped=true});
                    Report(new {type="ack",id=message.GetProperty("id").GetInt32()});
                    break;
            }
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            Closed=true;
            replies.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
    // Exercise the native connection directly. This fake records what the
    // WebView copy would receive, without a renderer, codec or network.
    sealed class PixelPeer : Peer, QwenRtcConnection.IRawPeer
    {
        internal readonly List<(int Id,byte[] Bgrx,int Width,int Height,long Stamp)> Frames=[];
        internal bool HoldAck, BlockCopy, Drop;
        internal TaskCompletionSource? ReleaseCopy;

        public async Task SendPixelsAsync(int id,ReadOnlyMemory<byte> bgrx,int width,int height,long stamp,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Frames.Add((id,bgrx.ToArray(),width,height,stamp));
            if (BlockCopy)
            {
                try { await Task.Delay(Timeout.Infinite,ct); }
                finally { if (ReleaseCopy!=null) await ReleaseCopy.Task; }
            }
            if (HoldAck) Held=id;
            else Report(new {type="ack",id,dropped=Drop});
        }
    }

    static QwenVideoFrame Pixels(long captured) =>
        new(default,captured,5) { Pixels=new QwenPixels(new byte[]{1,2,3,255},1,1) };

    static async Task Ready(QwenRtcConnection rtc,CancellationToken ct)
    {
        await rtc.ReceiveAsync(ct);
        await rtc.SendAsync("""{"type":"session.update"}""",ct);
        await rtc.ReceiveAsync(ct);
    }

    static async Task RawFrames(Action<bool,string> check,CancellationToken ct)
    {
        var peer=new PixelPeer();
        long before=Stopwatch.GetTimestamp();
        await using var rtc=await QwenRtcConnection.OpenAsync(peer,(s,_)=>Task.FromResult(s),ct);
        long after=Stopwatch.GetTimestamp();
        Task Publish() => rtc.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct);
        check(rtc.SupportsPixels && await Throws<InvalidOperationException>(Publish) &&
            await Throws<InvalidOperationException>(()=>rtc.SendAsync("""{"type":"session.update"}""",ct)) &&
            (await rtc.ReceiveAsync(ct)).Contains("session.created") && await Throws<InvalidOperationException>(Publish),
            "a raw peer cannot receive desktop pixels during negotiation or before session configuration");
        peer.Report(new {type="event",json="""{"type":"session.updated"}"""});
        await rtc.ReceiveAsync(ct);
        check(await Throws<InvalidOperationException>(Publish) && peer.Frames.Count==0,
            "an unsolicited configuration notification cannot open a raw media track");
        await rtc.SendAsync("""{"type":"session.update"}""",ct);
        check(await Throws<InvalidOperationException>(Publish) && peer.Frames.Count==0 &&
            (await rtc.ReceiveAsync(ct)).Contains("session.updated"),
            "a queued provider event cannot enable pixels before the controller consumes its acknowledgment");

        var bytes=new byte[]{55, 0,1,2,255, 64,65,66,255, 99};
        long first=Stopwatch.GetTimestamp();
        var frame=Pixels(first) with { Pixels=new QwenPixels(bytes.AsMemory(1,8),2,1) };
        foreach (var invalid in new[]
        {
            frame with { Jpeg=new byte[]{255,216,255,217} },
            frame with { Pixels=new QwenPixels(bytes.AsMemory(1,7),2,1) },
            frame with { Pixels=new QwenPixels(default,0,1) },
            frame with { Pixels=new QwenPixels(default,int.MaxValue,int.MaxValue) },
            frame with { Pixels=new QwenPixels(new byte[2049*4],2049,1) },
            frame with { CaptureStarted=0 },
            frame with { CaptureStarted=long.MaxValue }
        })
            check(await Throws<InvalidOperationException>(()=>rtc.SendVideoAsync(invalid,ct)) && peer.Frames.Count==0,
                "malformed, mixed or out-of-session pixels never reach the raw peer");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        check(await Throws<OperationCanceledException>(()=>rtc.SendVideoAsync(frame,cancelled.Token)) &&
            await Throws<OperationCanceledException>(()=>rtc.SuspendVideoAsync(cancelled.Token)) && peer.Frames.Count==0,
            "a pre-cancelled frame or detach cannot consume the timestamp or silently disable a live track");
        await rtc.SendVideoAsync(frame,ct);
        var sent=peer.Frames.Single();
        check(sent.Id>0 && sent.Width==2 && sent.Height==1 && sent.Bgrx.AsSpan().SequenceEqual(bytes.AsSpan(1,8)) &&
            sent.Stamp>=Stopwatch.GetElapsedTime(after,first).Ticks/10 &&
            sent.Stamp<=Stopwatch.GetElapsedTime(before,first).Ticks/10 && !peer.Types.Contains("video") && !peer.Leaked,
            "a packed BGRX slice carries only the requested pixels, dimensions and capture-relative microseconds");
        await Task.Delay(4,ct);
        long second=Stopwatch.GetTimestamp();
        await rtc.SendVideoAsync(Pixels(second),ct);
        var later=peer.Frames.Last();
        check(later.Id>sent.Id && later.Stamp>sent.Stamp &&
            Math.Abs(later.Stamp-sent.Stamp-Stopwatch.GetElapsedTime(first,second).Ticks/10)<=1 &&
            await Throws<InvalidOperationException>(()=>rtc.SendVideoAsync(Pixels(second),ct)) &&
            await Throws<InvalidOperationException>(()=>rtc.SendVideoAsync(frame,ct)) && peer.Frames.Count==2,
            "timestamps follow capture time across a resize, with duplicate and backwards surfaces rejected locally");
        await Publish();
        check(peer.Frames.Count==3,"rejecting stale input preserves the next valid raw frame");
    }

    static async Task RawLifetime(Action<bool,string> check,CancellationToken ct)
    {
        var audio=new QwenAudioBlock(new byte[2],0);
        foreach (bool copy in new[]{false,true})
        {
            var peer=new PixelPeer { BlockCopy=copy, HoldAck=!copy };
            await using var rtc=await QwenRtcConnection.OpenAsync(peer,(s,_)=>Task.FromResult(s),ct,true);
            await Ready(rtc,ct);
            // Only the adapter gets a suspension request. Leave the caller's
            // token live to verify independent retirement of the video lane.
            var pending=rtc.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct);
            await rtc.SendAudioAsync(audio,ct);
            await rtc.SendAsync("""{"type":"response.cancel"}""",ct);
            await rtc.SilenceAsync(ct);
            peer.Report(new {type="event",json="""{"type":"input_audio_buffer.speech_started"}"""});
            check(!pending.IsCompleted && peer.Frames.Count==1 && peer.Types.TakeLast(3).SequenceEqual(["audio","event","silence"]) &&
                (await rtc.ReceiveAsync(ct)).Contains("speech_started"),
                $"a stalled raw {(copy ? "copy" : "ack")} leaves audio, speaker cut and control events independent");
            await rtc.SuspendVideoAsync(ct);
            await rtc.SuspendVideoAsync(ct);
            check(await Throws<OperationCanceledException>(()=>pending) && !ct.IsCancellationRequested &&
                await Throws<InvalidOperationException>(()=>rtc.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct)),
                "direct suspension cancels a raw frame without publishing another surface");
            await rtc.SendAudioAsync(audio,ct);
            check(peer.Types.Count(t=>t=="suspend")==1 && peer.Types.Count(t=>t=="audio")==2 && peer.Frames.Count==1,
                "audio remains usable after direct video suspension and any matching late dropped acknowledgment");
        }
        var closing=new PixelPeer { HoldAck=true };
        var closed=await QwenRtcConnection.OpenAsync(closing,(s,_)=>Task.FromResult(s),ct);
        await Ready(closed,ct);
        var held=closed.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct);
        await closed.DisposeAsync();
        await closed.DisposeAsync();
        check(await Throws<OperationCanceledException>(()=>held) && closing.Closed && closing.Types.Count(x=>x=="stop")==1 &&
            await Throws<InvalidOperationException>(()=>closed.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct)) &&
            closing.Frames.Count==1,"connection close retires a held raw frame once and forbids later publication");

        // An STA completion can resume the managed write after the pump
        // has already released the controller and its lifetime token.
        var delayed=new PixelPeer { BlockCopy=true, ReleaseCopy=new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var retiring=await QwenRtcConnection.OpenAsync(delayed,(s,_)=>Task.FromResult(s),ct);
        await Ready(retiring,ct);
        var lateCopy=retiring.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct);
        await retiring.DisposeAsync();
        delayed.ReleaseCopy.TrySetResult();
        check(await Throws<OperationCanceledException>(()=>lateCopy) && delayed.Frames.Count==1,
            "a late raw-copy completion retains cancellation after the controller has been disposed");

        var dropped=new PixelPeer { Drop=true };
        await using var failed=await QwenRtcConnection.OpenAsync(dropped,(s,_)=>Task.FromResult(s),ct);
        await Ready(failed,ct);
        check(await Throws<IOException>(()=>failed.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct)) &&
            await Throws<OperationCanceledException>(()=>failed.SendAudioAsync(audio,ct)) && dropped.Frames.Count==1,
            "an unexpected raw drop ends the session without retries or switching to JPEG");
    }

    static async Task<bool> Throws<T>(Func<Task> work) where T:Exception
    {
        try {await work();return false;}
        catch(T){return true;}
    }

    internal static async Task Run(Action<bool,string> check)
    {
        using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var ct=lifetime.Token;
        var encoder=new PixelPeer();
        await using (var session=await QwenRtcConnection.OpenAsync(encoder,(_,_)=>Task.FromResult(Offer),ct))
        {
            check(await Throws<InvalidOperationException>(()=>session.WaitForEncoderAsync(ct)),
                "sender progress needs established tracks");
            await Ready(session,ct);
            await session.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct);
            encoder.EncoderStalled=true;
            bool expired=await session.WaitForEncoderAsync(ct);
            await session.SendAudioAsync(new(new byte[2],0),ct);
            encoder.EncoderStalled=false;
            check(!expired && await session.WaitForEncoderAsync(ct) && encoder.Types.TakeLast(3).SequenceEqual(["encoded","audio","encoded"]),
                "an unconfirmed outbound frame cannot authorize continuation and does not kill the microphone");
        }
        await RawFrames(check,ct);
        await RawLifetime(check,ct);
        check(Options.SupportsRtc && !new DashScopeOptions().SupportsRtc &&
            !new DashScopeOptions(baseUrl:"https://example.ap-southeast-1.maas.aliyuncs.com").SupportsRtc &&
            !new DashScopeOptions(null,DashScopeWire.EarlierModel,Options.BaseUrl).SupportsRtc,
            "RTC uses only the documented dedicated model host and region");
        var supplied=DashScopeOptions.FromConsole("llm-example");
        foreach (var value in new[]{"llm-example","  llm-example.cn-beijing.maas.aliyuncs.com  ",
            "https://llm-example.cn-beijing.maas.aliyuncs.com","https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1"})
            check(DashScopeOptions.FromConsole(value).RtcEndpoint==supplied.RtcEndpoint,
                "API Host, workspace identifier and Base URL bind to the same HTTPS signaling address");
        foreach (var invalid in new[]{"", "sk-do-not-copy", "llm-", "app.invalid", "https://dashscope.aliyuncs.com",
            "llm-test.cn-beijing.maas.aliyuncs.com.attacker.invalid","llm-test.ap-southeast-1.maas.aliyuncs.com",
            "https://attacker.invalid@llm-example.cn-beijing.maas.aliyuncs.com", "http://llm-example.cn-beijing.maas.aliyuncs.com",
            "llm-example.cn-beijing.maas.aliyuncs.com:443","llm-abc\nexample","llm-example?key=private"})
        {
            bool rejected=false;
            try { DashScopeOptions.FromConsole(invalid); }
            catch (ArgumentException) { rejected=true; }
            check(rejected,"invalid console addresses cannot redirect a credential or select another transport");
        }
        foreach (var code in new[]{401,403,402,429,302,500})
        {
            var handler=new Http((HttpStatusCode)code,"must not be logged");
            using var http=new HttpClient(handler);
            var denied=new Peer();
            try
            {
                await using var c=await QwenRtcConnection.OpenAsync(denied,
                    (sdp,t)=>QwenRtcSignaling.ExchangeAsync(Options,Key,sdp,t,http),ct);
                throw new Exception("Unexpected RTC answer");
            }
            catch (InvalidDataException ex)
            {
                check(handler.Valid && handler.Calls==1 && denied.Closed && !denied.Leaked &&
                      denied.Types.SequenceEqual(["start","stop"]) && !ex.Message.Contains("logged") &&
                      !ex.Message.Contains(Key) && ex.Data[nameof(FailureKind)] is FailureKind kind &&
                      kind==(code is 401 or 403 ? FailureKind.Permission :
                          code is 402 or 429 ? FailureKind.BillingOrLimit : FailureKind.Service),
                      $"RTC status {code} closes the peer once before media and exposes no authorization");
            }
        }
        foreach (var bad in new[]{"v=0\r\n", Offer.Replace("video 9","video 0"), Offer.Replace("m=audio","m=unrelated"),
                                  Offer.Replace("video 9","video 0").Replace("m=application","a=bundle-only\r\nm=application"),
                                  Offer.Replace("m=application","m=bogus"), "<html>Service unavailable</html>"})
        {
            using var failed=new HttpClient(new Http(HttpStatusCode.OK,bad));
            check(await Throws<InvalidDataException>(()=>QwenRtcSignaling.ExchangeAsync(Options,Key,Offer,ct,failed)),
                "a partially rejected or invalid RTC answer cannot start a live desktop");
        }
        var peer=new Peer();
        var ok=new Http(HttpStatusCode.OK,Offer);
        using var client=new HttpClient(ok);
        await using (var rtc=await QwenRtcConnection.OpenAsync(peer,
            (sdp,t)=>QwenRtcSignaling.ExchangeAsync(Options,Key,sdp,t,client),ct))
        {
            var block=new QwenAudioBlock(new byte[2],0);
            var frame=new QwenVideoFrame(new byte[]{255,216,255,217},1,3);
            check(ok.Valid && !peer.Leaked && (await rtc.ReceiveAsync(ct)).Contains("session.created") &&
                  await Throws<InvalidOperationException>(()=>rtc.SendAudioAsync(block,ct)) &&
                  await Throws<InvalidOperationException>(()=>rtc.SendVideoAsync(frame,ct)) &&
                  await Throws<InvalidOperationException>(()=>rtc.SendAsync("""{"type":"input_audio_buffer.append"}""",ct)),
                  "RTC negotiation alone does not release media, and append events never go on the data track");
            await rtc.SendAsync("""{"type":"session.update"}""",ct);
            check((await rtc.ReceiveAsync(ct)).Contains("session.updated"),"RTC event may arrive before local send ack");
            using var detach=CancellationTokenSource.CreateLinkedTokenSource(ct);
            check(!rtc.SupportsPixels && await Throws<InvalidOperationException>(()=>
                rtc.SendVideoAsync(Pixels(Stopwatch.GetTimestamp()),ct)) && !peer.Types.Contains("video"),
                "an envelope-only peer rejects raw pixels without an implicit conversion");
            check(await Throws<InvalidOperationException>(()=>rtc.SendAudioAsync(new(new byte[10242],0),ct)),
                "overlong RTC audio blocks cannot reach the peer");
            await rtc.SilenceAsync(ct);
            check(!rtc.Playback && !peer.Types.Contains("silence"),"a muted session cannot activate playback");
            var pending=rtc.SendVideoAsync(frame,detach.Token);
            await rtc.SendAudioAsync(block,ct);
            check(!pending.IsCompleted,"RTC blocked video does not block audio");
            detach.Cancel();
            await rtc.SuspendVideoAsync(ct);
            await rtc.SuspendVideoAsync(ct);
            await rtc.SendAudioAsync(block,ct);
            check(await Throws<OperationCanceledException>(()=>pending) &&
                  await Throws<InvalidOperationException>(()=>rtc.SendVideoAsync(frame,ct)) &&
                  peer.Types.Count(x=>x=="suspend")==1 && peer.Types.Count(x=>x=="audio")==2,
                  "detaching video retires an in-flight frame once while keeping speech active");
        }
        check(peer.Closed && peer.Types[^1]=="stop" && !peer.Leaked,"RTC disposal releases both peer and transport");
        var audible=new Peer();
        await using (var spoken=await QwenRtcConnection.OpenAsync(audible,(s,_)=>Task.FromResult(s),ct,true))
        {
            await spoken.ReceiveAsync(ct);
            await spoken.SendAsync("""{"type":"session.update"}""",ct);
            await spoken.ReceiveAsync(ct);
            await spoken.SilenceAsync(ct);
            check(spoken.Playback && audible.Types[^1]=="silence" && !audible.Leaked,"local playback cut never carries media or credentials");
        }
        foreach (var reason in new[] { "audio_backlog", "audio_writer_stalled" })
        {
            var stalled=new Peer();
            await using var session=await QwenRtcConnection.OpenAsync(stalled,(s,_)=>Task.FromResult(s),ct);
            await session.ReceiveAsync(ct);
            await session.SendAsync("""{"type":"session.update"}""",ct);
            await session.ReceiveAsync(ct);
            var pending=session.SendVideoAsync(new(new byte[]{255,216,255,217},1,1),ct);
            var read=session.ReceiveAsync(ct);
            stalled.Report(new {type="failed",reason,message="private data"});
            check(await Throws<AudioDelayException>(()=>pending) && await Throws<AudioDelayException>(()=>read) &&
                await Throws<AudioDelayException>(()=>session.SendAudioAsync(new(new byte[2],0),ct)) &&
                !stalled.Types.Contains("audio"),
                $"RTC {reason} reaches both media and the event loop without forwarding another sample");
            using var cancel=new CancellationTokenSource();
            cancel.Cancel();
            check(await Throws<OperationCanceledException>(()=>session.SendAudioAsync(new(new byte[2],0),cancel.Token)) &&
                await Throws<OperationCanceledException>(()=>session.ReceiveAsync(cancel.Token)),
                $"explicit cancellation still wins over a simultaneous RTC {reason}");
        }
        var lost=new Peer();
        await using var closed=await QwenRtcConnection.OpenAsync(lost,(s,_)=>Task.FromResult(s),ct);
        await closed.ReceiveAsync(ct);
        await closed.SendAsync("""{"type":"session.update"}""",ct);
        await closed.ReceiveAsync(ct);
        var interrupted=closed.SendVideoAsync(new(new byte[]{255,216,255,217},5,6),ct);
        lost.Report(new {type="failed",reason="disconnect"});
        check(await Throws<OperationCanceledException>(()=>interrupted) &&
            await Throws<ChannelClosedException>(()=>closed.ReceiveAsync(ct)),
            "disconnect unblocks every pending media write and event reader");
    }
}
