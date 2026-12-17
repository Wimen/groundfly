using System.IO;
using System.Runtime.CompilerServices;
using Groundfly.Windows;

static class PushSpeechTests
{
    // All samples and recognition events are synthetic. Never open a physical
    // device, even on runners with an installed Mandarin SAPI engine.
    sealed class Fixture : PushSpeech.IDictation
    {
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Started, Stopped, Decoded, Disposed;
        internal int Bytes = 10_240;
        internal string? Failure;
        internal bool Complete = true;
        public void Dispose() => Disposed = true;

        internal async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken ct)
        {
            Started = true;
            try
            {
                if (Failure == "device") throw new IOException("private device");
                yield return Enumerable.Repeat((byte)7,Bytes).ToArray();
                Listening.TrySetResult();
                await Task.Delay(Timeout.Infinite,ct);
            }
            finally { Stopped = true; }
        }

        public Task<bool> ReadAsync(Stream pcm,PushSpeech.Transcript result,CancellationToken ct)
        {
            Decoded = true;
            Check(Stopped && pcm.Position == 0 && pcm.Length == Bytes + 16_000 && pcm.ReadByte() == 7,
                "dictation started without a stopped, bounded PCM stream");
            if (Failure == "decode") throw new InvalidOperationException("private dictation");
            result.Add("请帮我往下翻一页。",.91f);
            return Task.FromResult(Complete);
        }

        internal Task<string?> Listen(CancellationToken ct=default,int limit=8000) =>
            PushSpeech.ListenAsync(Release.Task,ct,()=>this,Audio,limit);

        internal async Task<string?> Speak()
        {
            var task = Listen();
            await Listening.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Release.TrySetResult();
            return await task;
        }
    }

    static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("F9 test failure / " + reason);
    }

    static async Task Failure(Task<string?> task)
    {
        try { await task; }
        catch (PushSpeechException e)
        {
            Check(!e.Message.Contains("private") && e.InnerException == null && e.Message.Contains("键入"),
                "error must be fixed text with a keyboard fallback");
            return;
        }
        throw new InvalidOperationException("Expected a friendly local speech error");
    }

    internal static Task Run() => Task.Run(async () =>
    {
        Check(PushSpeech.Compatible("zh-CN","MS-2052-80-DESK") &&
            !PushSpeech.Compatible("en-US","MS-1033-80-DESK") &&
            !PushSpeech.Compatible("zh-TW","MS-2052-80-DESK") &&
            !PushSpeech.Compatible("zh-CN","third-party"),"local language selection");
        var absent = new Fixture();
        await Failure(PushSpeech.ListenAsync(absent.Release.Task,default,()=>null,absent.Audio));
        await Failure(PushSpeech.ListenAsync(absent.Release.Task,default,
            ()=>throw new InvalidOperationException("private installed engine"),absent.Audio));
        Check(!absent.Started,"microphone used without a compatible recognizer");
        var released = new Fixture();
        Check(await PushSpeech.ListenAsync(released.Release.Task,default,
            ()=>{ released.Release.TrySetResult(); return released; },released.Audio) == null &&
            !released.Started && released.Disposed,"late engine startup opened the microphone");
        Console.WriteLine("PASS / F9 simulated engine absence and early release never start audio");

        var normal = new Fixture();
        Check(await normal.Speak()=="请帮我往下翻一页。" && normal.Decoded && normal.Disposed,
            "held key did not preserve one final utterance");
        Check(await new Fixture { Complete = false }.Speak()==null,"incomplete recognition");
        var shortClip = new Fixture { Bytes=1280 };
        Check(await shortClip.Speak()==null && !shortClip.Decoded,"short capture");
        var full = new Fixture { Bytes=256_000 };
        Check(await full.Listen()==null && full.Stopped && !full.Decoded,"eight-second sample cap");
        var timeout = new Fixture();
        Check(await timeout.Listen(limit:100).WaitAsync(TimeSpan.FromSeconds(3))==null &&
            timeout.Stopped && !timeout.Decoded,"hold timer");
        using var stop = new CancellationTokenSource();
        var cancelled = new Fixture();
        var task = cancelled.Listen(stop.Token);
        await cancelled.Listening.Task.WaitAsync(TimeSpan.FromSeconds(2));
        stop.Cancel();
        try { await task; throw new InvalidOperationException("Expected cancellation"); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check(cancelled.Stopped && cancelled.Disposed && !cancelled.Decoded,"cancelled audio");
        var device = new Fixture { Failure="device" };
        await Failure(device.Listen());
        var failed = new Fixture { Failure="decode" };
        await Failure(failed.Speak());
        Check(device.Disposed && failed.Disposed,"error cleanup");
        Console.WriteLine("PASS / F9 synthetic PCM release, time and sample limits, cancellation and redacted errors");

        static string? Final(string text,float confidence=.94f)
        {
            var t = new PushSpeech.Transcript();
            t.Add(text,confidence);
            return t.Final(true);
        }
        foreach (var value in new[]{"再往下一点","换成上面那个","给预览画个箭头，标注先核对。",
            "把第二个标注改成红色","把便签移到右上角","取消标注","第二个改成「先核对」"})
            Check(Final(value,.80f)==value,"valid single request");
        foreach (var confidence in new[]{float.NaN,float.PositiveInfinity,-.1f,.79f,1.1f})
            Check(Final("向下翻",confidence)==null,"confidence threshold");
        foreach (var text in new[]{"","  ","向下翻。向上翻","向下翻，向上翻","向下翻……不，先别动",
            "向 下 翻 不 对","向下翻改为向上翻","向下翻撤销","向下翻\n","向下翻\u202e",new string('字',129)})
            Check(Final(text)==null,"ambiguous or malformed speech");
        var several = new PushSpeech.Transcript();
        several.Add("向下翻",1f);
        several.Add("向上翻",1f);
        var rejected = new PushSpeech.Transcript();
        rejected.Add("向下翻",1f);
        rejected.Reject();
        Check(several.Final(true)==null && rejected.Final(true)==null,"first fragment leaked");
        Console.WriteLine("PASS / F9 synthetic dictation rejects uncertain, interrupted and multiple phrases");
    });
}
