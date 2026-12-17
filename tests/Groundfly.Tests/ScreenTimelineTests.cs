using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Groundfly.Core;

static class ScreenTimelineTests
{
    internal static async Task Run(Action<bool,string> check)
    {
        long now = Stopwatch.Frequency;
        var timeline = new ScreenTimeline(() => now);
        byte[] pixels = [7,8];
        var first = timeline.Observe(4, now, pixels)!;
        check(timeline.Latest == null && timeline.Bind(4) == null, "a local sample alone cannot bind an action");
        first.Publish(++now, true);
        var stamp = timeline.Bind(4)!;
        check(stamp == new ScreenStamp(1, 4, now - 1, now, now - 1) && timeline.Latest == stamp &&
            timeline.IsCurrent(stamp with { }, 4) && !timeline.IsCurrent(stamp, 5) &&
            !timeline.SameImage(stamp with { Sent = now + 1 }, 4),
            "screen evidence uses the matching write, revision and capture ticks");

        now += 3 * Stopwatch.Frequency;
        check(timeline.Bind(4) == null && !timeline.IsCurrent(stamp, 4) && timeline.SameImage(stamp, 4),
            "stale evidence is still comparable but cannot authorize a new operation");
        pixels[0] = 1;
        timeline.Observe(4, now, [7,8]);
        check(timeline.Bind(4) == stamp with { VerifiedAt = now } && timeline.IsCurrent(stamp, 4) &&
            timeline.Latest == stamp, "a deduplicated identical sample refreshes only the local observation time");
        var changed = timeline.Observe(4, ++now, pixels)!;
        check(timeline.Latest == stamp && timeline.Bind(4) == null && !timeline.IsCurrent(stamp, 4) &&
            !timeline.SameImage(stamp, 4), "a changed unsent image invalidates the previous view immediately");
        changed.Publish(++now, true);
        var other = timeline.Latest!;
        timeline.Observe(4, ++now, [7,8])!.Publish(++now, true);
        var restored = timeline.Latest!;
        first.Publish(++now, true);
        check(restored.Sequence == 3 && timeline.Latest == restored && timeline.SameImage(stamp, 4) &&
            !timeline.SameImage(other, 4) && timeline.Observe(4, stamp.CaptureStarted, pixels) == null,
            "old samples and completions cannot replace newer writes or erase earlier digests");
        timeline.Observe(5, ++now, [7,8]);
        check(timeline.Bind(5) == null && timeline.Bind(4) == null && !timeline.SameImage(stamp, 5) &&
            timeline.Observe(4, ++now, [7,8]) == null,
            "an identical image in a new revision requires its own successful write");
        var slow = timeline.Observe(5, ++now, [7,8])!;
        now += 3 * Stopwatch.Frequency;
        slow.Publish(now, true);
        check(timeline.Bind(5) == null, "a delayed upload cannot refresh the original capture time");
        var pending = timeline.Observe(5, ++now, [7,8])!;
        timeline.Observe(5, ++now, [9,8]);
        timeline.Observe(5, ++now, [7,8]);
        pending.Publish(++now, true);
        check(timeline.Bind(5) == null && timeline.Latest?.CaptureStarted == pending.Started,
            "a transient local change during a write revokes the write even if identical pixels return");
        timeline.Observe(5, ++now, [7,8])!.Publish(++now, true);
        var fresh = timeline.Bind(5)!;
        timeline.Observe(5, ++now, [7,8])!.Publish(++now, true);
        check(timeline.IsCurrent(fresh, 5) && timeline.Latest?.Sequence == fresh.Sequence + 1,
            "a later identical keyframe keeps an earlier operation current in the same revision");

        await Exercise(false, check);
        await Exercise(true, check);
    }

    // Keep the normal scripted provider handshake, controlling only when
    // each image write may finish. No frame diagnostics are registered.
    sealed class DelayedWire(IRealtimeWire peer) : IMossWire
    {
        internal readonly Channel<TaskCompletionSource> Writing = Channel.CreateUnbounded<TaskCompletionSource>();
        Task Hold(CancellationToken ct)
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Writing.Writer.TryWrite(release);
            return release.Task.WaitAsync(ct);
        }

        public Task<string> ReceiveAsync(CancellationToken ct) => peer.ReceiveAsync(ct);
        public async Task SendBinaryAsync(byte[] data, CancellationToken ct)
        {
            if (data[0] == 6) await Hold(ct);
            await ((IMossWire)peer).SendBinaryAsync(data, ct);
        }

        public async Task SendAsync(string json, CancellationToken ct)
        {
            if (peer is not IMossWire)
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.GetProperty("type").GetString() == "input_image_buffer.append") await Hold(ct);
            }
            await peer.SendAsync(json, ct);
        }
    }

    static async Task Exercise(bool moss, Action<bool,string> check)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = stop.Token;
        var name = moss ? "MOSS" : "Qwen";
        var wire = new DelayedWire((moss ? MossLiveTests.FailurePeer() : ConversationTests.FailurePeer()).Wire);
        var mic = Channel.CreateUnbounded<byte[]>();
        mic.Writer.TryWrite(new byte[1280]);
        var timeline = new ScreenTimeline();
        var delivered = Channel.CreateUnbounded<(ScreenStamp? Latest, ScreenStamp? Bound, ScreenStamp? Old)>();
        long revision = 1;
        int sent = 0;
        var input = new LiveCapture(mic.Reader.ReadAllAsync(),
            _ => Task.FromResult<byte[]>([255,216,(byte)(sent < 2 ? 1 : 2),255,217]), () => true, () => {}, _ => {})
        {
            Timeline = timeline,
            ScreenRevision = () => Interlocked.Read(ref revision),
            Observed = uploaded =>
            {
                if (!uploaded) return;
                ++sent;
                delivered.Writer.TryWrite((timeline.Latest, timeline.Bind(3), timeline.Bind(1)));
            }
        };
        var run = moss ? new MossTurn(wire).ConverseDesktopAsync(input, (_,_) => Task.FromResult(Outcome.Done),
            (jpeg,_,_) => [0x10,0,0,0x9d,1,0x2a,12,0,9,0,jpeg[2]], ct)
            : new QwenTurn(wire).ConverseDesktopAsync(input, (_,_) => Task.FromResult(Outcome.Done), ct);
        try
        {
            var first = await wire.Writing.Reader.ReadAsync(ct);
            check(timeline.Latest == null && timeline.Bind(1) == null, $"{name} waits for the actual socket write");
            Interlocked.Add(ref revision, 2); // Switch away and back to identical pixels during the upload.
            var release = Stopwatch.GetTimestamp();
            first.SetResult();
            var old = await delivered.Reader.ReadAsync(ct);
            check(old.Latest is { Sequence: 1, Revision: 1 } stale && stale.CaptureStarted <= release &&
                stale.Sent >= release && old.Bound == null && old.Old == null,
                $"{name} records a revoked in-flight write for audit without binding it to either revision");
            (await wire.Writing.Reader.ReadAsync(ct)).SetResult();
            var current = await delivered.Reader.ReadAsync(ct);
            check(current.Latest is { Sequence: 2, Revision: 3 } && current.Bound == current.Latest && current.Old == null,
                $"{name} publishes fresh evidence synchronously on a replacement write");
            await wire.Writing.Reader.ReadAsync(ct);
            check(timeline.Latest == current.Latest && !timeline.SameImage(current.Bound!, 3) && timeline.Bind(3) == null,
                $"{name} observes a changed image before its socket write finishes");
        }
        finally
        {
            stop.Cancel();
            try { await run; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
        check(sent == 2 && timeline.Latest?.Sequence == 2, $"{name} never publishes a cancelled socket write");
    }
}
