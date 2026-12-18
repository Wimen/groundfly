using Groundfly.Core;
using System.Collections.Concurrent;

static partial class ConversationTests
{
    static async Task CorrectionAtCommit(Action<bool,string> check, CancellationToken ct)
    {
        foreach (var order in new[] { "after stop", "delayed stop", "same utterance" })
        {
            bool continuation = order == "same utterance";
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var wire = new Script();
            int captured = 0, owner = 0;
            var phases = new ConcurrentQueue<VoicePhase>();
            var actions = new ConcurrentQueue<int>();
            var input = Source(wire, _ => { }) with
            {
                CompleteEditsLocally = true,
                CaptureUtteranceStart = () =>
                {
                    var current = Interlocked.Increment(ref captured);
                    return () => owner = current;
                },
                UtteranceStarted = () => owner = -1,
                Phase = phases.Enqueue
            };
            var run = new QwenTurn(wire).ConverseDesktopAsync(input, (_,_) =>
            {
                actions.Enqueue(owner);
                return Task.FromResult(Outcome.Done);
            }, stop.Token);
            try
            {
                wire.Open();
                wire.Pcm.Writer.TryWrite(Sound);
                wire.Pcm.Writer.TryWrite(Sound);
                await wire.WaitFor("input_audio_buffer.append", 2, ct);
                await wire.WaitFor("input_image_buffer.append", 1, ct);
                wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"first","audio_start_ms":0}""");
                await wire.WaitUntil(() => phases.Contains(VoicePhase.Hearing), ct);
                for (int i = 0; i < 5; i++) wire.Pcm.Writer.TryWrite(Quiet);
                await wire.WaitFor("input_audio_buffer.append", 7, ct);
                if (order == "after stop")
                {
                    wire.Reply("""{"type":"input_audio_buffer.speech_stopped","item_id":"first"}""");
                    await wire.WaitUntil(() => phases.Contains(VoicePhase.Thinking), ct);
                }
                wire.Pcm.Writer.TryWrite(Sound);
                wire.Pcm.Writer.TryWrite(Sound);
                await wire.WaitFor("input_audio_buffer.append", 9, ct);
                if (order != "after stop")
                    wire.Reply(continuation
                        ? """{"type":"input_audio_buffer.speech_stopped","item_id":"first","audio_end_ms":360}"""
                        : """{"type":"input_audio_buffer.speech_stopped","item_id":"first","audio_end_ms":200}""");
                wire.Reply("""{"type":"input_audio_buffer.committed","item_id":"first"}""");
                Proposal(wire, "first");
                if (!continuation)
                {
                    wire.Reply("""{"type":"input_audio_buffer.speech_started","item_id":"next","audio_start_ms":280}""");
                    wire.End("next");
                    Proposal(wire, "next");
                }
                wire.Begin("sentinel");
                await wire.WaitUntil(() => phases.Count(p => p == VoicePhase.Hearing) == (continuation ? 2 : 3), ct);
                check(actions.SequenceEqual([continuation ? 1 : 2]) && wire.Receipts.SequenceEqual(["Done"]) &&
                    !wire.MicClosed, $"a local rise near commit binds only to the intended speech ({order})");
            }
            finally
            {
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
    }

    static async Task BlockedUiPreview(Action<bool,string> check, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var release = new ManualResetEventSlim();
        var painted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wire = new Script();
        var device = new Device();
        int count = 0;
        CancellationToken old = default;
        var input = Source(wire, _ => { }) with
        {
            Audio = device,
            CanSendAudioOffThread = () => true,
            ReadMicrophoneOffThread = true,
            CompleteEditsLocally = true,
            ReplyCompleted = reply =>
            {
                // Simulate a UI thread busy painting a preview. The audio
                // reader and sender are independent of this callback.
                if (reply != QwenReply.Proposal || count != 1) return;
                painted.TrySetResult();
                release.Wait(ct);
            }
        };
        var run = new QwenTurn(wire).ConverseDesktopAsync(input, async (_, token) =>
        {
            if (++count != 1) return Outcome.Done;
            old = token;
            await Task.Delay(Timeout.Infinite, token);
            return Outcome.Stopped;
        }, stop.Token);
        try
        {
            wire.Open();
            device.Push(Quiet);
            await wire.WaitFor("input_image_buffer.append", 1, ct);
            wire.Begin("first");
            wire.End("first");
            Proposal(wire, "first");
            await painted.Task.WaitAsync(ct);
            device.Push(Sound);
            device.Push(Sound);
            await wire.WaitFor("input_audio_buffer.append", 3, ct);
            check(old.IsCancellationRequested && wire.Receipts.IsEmpty,
                "microphone revokes a pending desktop action before a blocked UI reader can process the onset");
            release.Set();
            wire.Begin("second");
            wire.End("second");
            Proposal(wire, "second");
            await wire.WaitFor("conversation.item.create", 2, ct);
            check(count == 2 && device.Closed == 0 && wire.Receipts.SequenceEqual(["Stopped", "Done"]),
                "a worker interruption emits one old receipt and leaves the corrected turn usable");
        }
        finally
        {
            release.Set();
            stop.Cancel();
            try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
