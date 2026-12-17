using System.Net.WebSockets;
using System.Text.Json;
using Groundfly.Core;

static partial class ConversationTests
{
    internal static MediaFailureTests.Peer FailurePeer()
    {
        var wire = new Script();
        wire.Open();
        return new(wire, () => { wire.Begin("a"); wire.End("a"); Proposal(wire, "a"); },
            () => wire.Receipts.IsEmpty);
    }
}

static partial class MossLiveTests
{
    internal static MediaFailureTests.Peer FailurePeer()
    {
        var wire = new Script();
        return new(wire, () => { wire.User(1); wire.Tool(1); }, () => wire.Closed && wire.Receipt.IsEmpty);
    }
}

static class MediaFailureTests
{
    internal sealed record Peer(IRealtimeWire Wire, Action Propose, Func<bool> NoReceipt);

    // Keep the normal handshake and tool protocol. Faults are armed once
    // both media streams have sent data and the preview is outstanding.
    sealed class FaultWire(IRealtimeWire peer, MediaStage stage, Exception failure) : IMossWire
    {
        internal readonly TaskCompletionSource Preview = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource FirstPcm = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Attempts;
        internal bool Fail(MediaStage current)
        {
            if (stage != current || !Preview.Task.IsCompleted) return false;
            Interlocked.Increment(ref Attempts);
            return true;
        }

        public Task<string> ReceiveAsync(CancellationToken ct) => peer.ReceiveAsync(ct);
        public async Task SendBinaryAsync(byte[] data, CancellationToken ct)
        {
            if (Fail(data[0] == 0 ? MediaStage.AudioUpload : MediaStage.ScreenUpload)) throw failure;
            await ((IMossWire)peer).SendBinaryAsync(data,ct);
            if (data[0] == 0) FirstPcm.TrySetResult();
        }

        public Task SendAsync(string json, CancellationToken ct)
        {
            if (peer is not IMossWire)
            {
                using var doc = JsonDocument.Parse(json);
                var kind = doc.RootElement.GetProperty("type").GetString();
                if (kind == "input_audio_buffer.append" && Fail(MediaStage.AudioUpload) ||
                    kind == "input_image_buffer.append" && Fail(MediaStage.ScreenUpload)) return Task.FromException(failure);
            }
            return peer.SendAsync(json,ct);
        }
    }

    internal static async Task Run(Action<bool,string> check)
    {
        foreach (var moss in new[] { false, true })
        foreach (var (stage, label) in new[] {
            (MediaStage.AudioUpload, "语音发送中断"), (MediaStage.ScreenUpload, "画面发送中断"), (MediaStage.Capture, "画面获取失败") })
            await Exercise(moss,stage,label,check);

        foreach (var ex in new Exception[] { new OperationCanceledException(), new TimeoutException(),
            new AudioDelayException(), new MicrophoneStalledException(), ProviderErrors.Reject(FailureKind.BillingOrLimit),
            MossWire.Failure(FailureKind.Permission) })
        {
            var before = (ProviderErrors.Brief(ex),ProviderErrors.Explain(ex));
            ProviderErrors.AtStage(ex,MediaStage.AudioUpload,CancellationToken.None);
            check(before == (ProviderErrors.Brief(ex),ProviderErrors.Explain(ex)),
                $"media errors preserve {ex.Data[nameof(FailureKind)] ?? ex.GetType().Name} guidance");
        }
    }

    static async Task Exercise(bool moss, MediaStage stage, string label, Action<bool,string> check)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var peer = moss ? MossLiveTests.FailurePeer() : ConversationTests.FailurePeer();
        const string secret = "private transport detail";
        Exception failure = stage == MediaStage.Capture ? new InvalidOperationException(secret) : new WebSocketException(secret);
        var wire = new FaultWire(peer.Wire,stage,failure);
        var device = new ConversationTests.Device { StallTimeout = TimeSpan.FromSeconds(12) };
        int uploads = 0, previews = 0;
        bool interrupted = false, cancelled = false;
        async Task<byte[]> Capture(CancellationToken token)
        {
            // Qwen already waits for PCM. MOSS can upload an image before
            // the microphone has opened on its worker thread.
            if (moss) await wire.FirstPcm.Task.WaitAsync(token);
            if (uploads == 0) return [255,216,1,255,217];
            await wire.Preview.Task.WaitAsync(token);
            if (wire.Fail(MediaStage.Capture)) throw failure;
            if (stage == MediaStage.AudioUpload) await Task.Delay(Timeout.Infinite,token);
            return [255,216,2,255,217];
        }
        async Task<Outcome> Preview(DesktopPlan _, CancellationToken token)
        {
            ++previews;
            wire.Preview.TrySetResult();
            device.Push(new byte[1280]);
            try { await Task.Delay(Timeout.Infinite,token); }
            finally { cancelled = token.IsCancellationRequested; }
            return Outcome.Done;
        }
        var input = new LiveCapture(device,Capture,()=>true,()=>interrupted |= wire.Preview.Task.IsCompleted,_=>{})
        {
            ReadMicrophoneOffThread = true, CanSendAudioOffThread = () => true,
            Observed = uploaded => { if (uploaded && ++uploads == 1) peer.Propose(); }
        };
        device.Push(new byte[1280]);
        var run = moss ? new MossTurn(wire).ConverseDesktopAsync(input,Preview,
            (jpeg,_,_) => [0x10,0,0,0x9d,1,0x2a,12,0,9,0,jpeg[2]],stop.Token)
            : new QwenTurn(wire).ConverseDesktopAsync(input,Preview,stop.Token);
        try
        {
            await run.WaitAsync(stop.Token);
            throw new Exception("A failed media producer unexpectedly completed");
        }
        catch (Exception error) when (ReferenceEquals(error,failure))
        {
            string who = moss ? "MOSS" : "Qwen";
            check(!stop.IsCancellationRequested && wire.Attempts == 1 && uploads == 1 && device.Closed == 1 &&
                previews == 1 && interrupted && cancelled && peer.NoReceipt(),
                $"{who} {stage} failure withdraws the pending preview and closes the mic without retry or receipt");
            check(ProviderErrors.Brief(error).Split('\n') is [var first, { Length: > 0 and <= 8 }] && first == label &&
                ProviderErrors.Explain(error) is { } detail && detail.Contains("已停止共享") && !detail.Contains(secret),
                $"{who} {stage} failure gives specific, sanitized feedback");
        }
    }
}
