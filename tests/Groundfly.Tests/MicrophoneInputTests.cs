using System.Collections.Concurrent;
using System.Diagnostics;
using Groundfly.Core;

static partial class ConversationTests
{
    sealed class Device : MicrophoneInput
    {
        public int Closed;
        public bool FailOnStop;
        public void Push(byte[] pcm) => Capture(pcm);
        public void Disconnect() => Stopped(new IOException("private driver details"));
        protected override void Start() { }
        protected override void Stop()
        {
            Closed++;
            Stopped(null);
            if (FailOnStop) throw new IOException("Device disconnected during shutdown");
        }
    }

    static async Task MicrophoneClock(Action<bool,string> check,CancellationToken ct)
    {
        await MissingMicrophone(check,ct);
        var device = new Device();
        await using (var reader = device.GetAsyncEnumerator(ct))
        {
            var buffer = new byte[1280];
            for (byte i=0;i<3;i++)
            {
                if (i>0) await Task.Delay(40,ct);
                buffer[1] = i;
                device.Push(buffer);
                buffer[1] = 9;
                var next = reader.MoveNextAsync();
                check(next.IsCompletedSuccessfully && await next && reader.Current[1]==i,
                    $"normal 40 ms microphone block {i+1} is copied and available without an extra timer");
            }
        }
        check(device.Closed==1, "direct microphone reader releases its device once");

        var full = new Device();
        for (int i=0; i<26; i++) full.Push(Quiet);
        await using (var reader = full.GetAsyncEnumerator(ct))
        {
            bool refused = false;
            try { await reader.MoveNextAsync(); }
            catch (AudioDelayException ex) { refused = ProviderErrors.Explain(ex)?.Contains("延迟")==true; }
            check(refused && full.Closed==1, "microphone overflow rejects the whole backlog before the first write");
        }

        var stopped = new Device { FailOnStop=true };
        using (var stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            await using var reader = stopped.GetAsyncEnumerator(stop.Token);
            var pending = reader.MoveNextAsync();
            stop.Cancel();
            bool cancelled = false;
            try { await pending; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { cancelled=true; }
            check(cancelled && stopped.Closed==1, "stop during a microphone read survives a driver shutdown error");
        }

        await DelayedMicrophone(check,ct,expire:false);
        await DelayedMicrophone(check,ct,expire:true);
    }

    static async Task MissingMicrophone(Action<bool,string> check,CancellationToken ct)
    {
        foreach (var mode in new[] { "startup", "mid-stream", "driver error" })
        {
            var device = new Device { StallTimeout=TimeSpan.FromMilliseconds(100) };
            await using var reader = device.GetAsyncEnumerator(ct);
            if (mode != "startup")
            {
                device.Push(Quiet);
                await reader.MoveNextAsync();
            }
            var pending = reader.MoveNextAsync();
            if (mode == "driver error") device.Disconnect();
            else device.Push([]);
            bool reported = false;
            try { await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(2),ct); }
            catch (MicrophoneStalledException ex)
            {
                reported = ProviderErrors.Explain(ex)?.Contains("输入设备")==true &&
                    !ex.ToString().Contains("private driver details") &&
                    ProviderErrors.Brief(ex)=="没收到麦克风数据\n请检查输入设备";
            }
            check(reported && device.Closed==1,$"missing microphone at {mode} closes once with safe device guidance");
        }

        var silent = new Device { StallTimeout=TimeSpan.FromMilliseconds(200) };
        await using (var reader = silent.GetAsyncEnumerator(ct))
        {
            for (int i=0; i<9; i++)
            {
                silent.Push(Quiet);
                await reader.MoveNextAsync();
                await Task.Delay(40,ct);
            }
        }
        check(silent.Closed==1, "silent 40 ms PCM keeps the microphone alive beyond its stall timeout");
        check(ProviderErrors.Brief(new AudioDelayException())=="音频发送超时\n请检查网络" &&
            ProviderErrors.Brief(ProviderErrors.Reject(FailureKind.Permission))=="连接未授权\n请检查模型设置" &&
            ProviderErrors.Brief(ProviderErrors.Reject(FailureKind.BillingOrLimit))=="模型暂不可用\n请检查额度" &&
            ProviderErrors.Brief(new IOException("sensitive"))=="会话已停止\n请检查连接" &&
            Enum.GetValues<FailureKind>().All(cause=>
                ProviderErrors.Brief(ProviderErrors.Reject(cause)).Split('\n') is
                    [{Length: > 0 and <= 8},{Length: > 0 and <= 8}]),
            "compact voice errors contain only two short lines of local guidance");
    }

    static async Task DelayedMicrophone(Action<bool,string> check, CancellationToken ct, bool expire)
    {
        var writes = new ConcurrentQueue<long>();
        var wire = new Script
        {
            BlockAudio = new(TaskCreationOptions.RunContinuationsAsynchronously),
            AudioWrite = writes.Enqueue
        };
        var mic = new Device();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var media = new LiveMedia(wire,Source(wire,_=>{}) with { Audio=mic });
        // Occupy the wire independently so even the first real microphone
        // block has to wait behind another sender.
        var held = media.SendAsync("""{"type":"input_audio_buffer.append"}""",stop.Token);
        var sender = media.AudioAsync(stop.Token);
        var capture = media.ListenAsync(stop.Token);
        try
        {
            await wire.Blocked.Task.WaitAsync(ct);
            mic.Push(Sound);
            mic.Push(Sound);
            mic.Push(Quiet);
            mic.Push(Quiet);
            await media.NextOnset(stop.Token);
            check(writes.Count==1, "audio onset is independent of a blocked socket");
            await Task.Delay(expire ? 1050 : 100,ct);
            wire.BlockAudio.TrySetResult();
            await held;
            if (expire)
            {
                bool rejected = false;
                try { await sender.WaitAsync(ct); }
                catch (AudioDelayException) { rejected=true; }
                check(rejected && writes.Count==1, "speech older than a second cannot start a send after the gate opens");
            }
            else
            {
                await wire.WaitUntil(()=>writes.Count==5,ct);
                long[] sent = writes.Skip(1).ToArray();
                check(sent.Zip(sent.Skip(1)).All(pair=>Stopwatch.GetElapsedTime(pair.First,pair.Second).TotalMilliseconds>=19),
                    "short microphone jitter preserves four 40 ms blocks without a catch-up burst");
            }
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(sender,capture,held); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (AudioDelayException) when (expire) { }
        }
        check(mic.Closed==1, "live cancellation closes the microphone once");
    }
}
