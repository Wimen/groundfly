using System.Collections.Concurrent;
using Groundfly.Core;

static partial class MossLiveTests
{
    static async Task InitialFocus(Action<bool,string> check)
    {
        foreach (string timing in new[] { "delayed start", "transcript first", "early F8", "F8 during capture",
            "F8 without focus callback", "two onsets", "expired", "no response" })
        {
            using var session = new CancellationTokenSource(6000);
            using var release = new ManualResetEventSlim(timing != "F8 during capture");
            var wire = new Script();
            var device = new ConversationTests.Device { StallTimeout = TimeSpan.FromSeconds(8) };
            var captured = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var origins = new ConcurrentQueue<int>();
            int foreground = 1, blocks = 0, writes = 0;
            var input = wire.Input with
            {
                Audio = device, ReadMicrophoneOffThread = true, CanSendAudioOffThread = () => true,
                CaptureUtteranceStart = () =>
                {
                    var original = Volatile.Read(ref foreground);
                    captured.TrySetResult();
                    release.Wait(session.Token);
                    return () => origins.Enqueue(original);
                },
                UtteranceStarted = () => origins.Enqueue(Volatile.Read(ref foreground)),
                Level = _ => Interlocked.Increment(ref blocks)
            };
            bool withoutFocus = timing == "F8 without focus callback";
            if (withoutFocus) input = input with { CaptureUtteranceStart = null };
            var worker = wire.Run(session.Token, (_,_) =>
            {
                // Model DesktopVoice's check that the original foreground
                // is still present without accessing any real windows.
                if (origins.Last() != Volatile.Read(ref foreground)) return Task.FromResult(Outcome.Stopped);
                ++writes;
                return Task.FromResult(Outcome.Done);
            }, source:input);
            try
            {
                await wire.Ready();
                void Sound()
                {
                    device.Push(SpeechOnsetTests.Background);
                    device.Push(SpeechOnsetTests.Background);
                }
                Sound();
                if (!withoutFocus) await captured.Task.WaitAsync(session.Token);
                if (timing != "F8 during capture") await Until(() => Volatile.Read(ref blocks) == 2);
                Volatile.Write(ref foreground, 2);
                if (timing is "early F8" or "F8 during capture" || withoutFocus)
                {
                    wire.Skips.Writer.TryWrite(true);
                    await Until(() => wire.Phases.Contains(VoicePhase.Interrupted));
                    release.Set();
                    await Until(() => Volatile.Read(ref blocks) == 2);
                }
                if (timing == "two onsets")
                {
                    for (int i=0; i<7; ++i) device.Push(new byte[1280]);
                    Sound();
                    await Until(() => Volatile.Read(ref blocks) == 11);
                }
                if (timing == "expired")
                {
                    device.Push(new byte[51200]); // 1.6 s of silence, without a wall-clock delay.
                    await Until(() => Volatile.Read(ref blocks) == 3);
                }
                if (timing == "no response")
                    wire.Emit("input.completed",new { turn="u1", outcome="no_response" });
                else if (timing == "transcript first")
                {
                    wire.Emit("input.transcript.done",new { turn="u1", text="Title edit" });
                    wire.Emit("input.completed",new { turn="u1", outcome="response", run_id="run1" });
                    wire.Emit("response.created",new { kind="speech", run_id="run1" });
                }
                else wire.User(1);
                Ticket(wire,1,"run1",args:Edit);
                await Until(() => wire.Trace.Contains("receipt confirmed") || wire.Trace.Contains("unbound proposal ignored"));
                bool bound = timing is "delayed start" or "transcript first";
                check(writes == 0 && (bound
                    ? origins.SequenceEqual([1]) && wire.Receipt.Single().Contains("Stopped")
                    : origins.IsEmpty && wire.Turns == 0 && wire.Receipt.IsEmpty),
                    $"MOSS first local speech cannot move to a new foreground ({timing})");
                wire.User(2);
                Ticket(wire,2,"run2",args:Edit);
                await Until(() => wire.Receipt.Any(r => r.StartsWith("c2 ",StringComparison.Ordinal)));
                check(writes == 1 && origins.Last() == 2 && origins.Count == (bound ? 2 : 1) &&
                    wire.Receipt.Last().Contains("Done"), $"MOSS consumes focus once and permits a fresh turn ({timing})");
            }
            finally { release.Set(); await End(session,worker); }
        }
    }
}
