using System.Collections.Concurrent;
using System.Diagnostics;
using Groundfly.Core;

static partial class ConversationTests
{
    internal sealed class Device : MicrophoneInput
    {
        public int Closed;
        public bool FailOnStop;
        public Exception? OpenError;
        public void Push(byte[] pcm) => Capture(pcm);
        public void Disconnect() => Stopped(new IOException("private driver details"));
        protected override void Start()
        {
            if (OpenError != null) throw OpenError;
        }
        protected override void Stop()
        {
            Closed++;
            Stopped(null);
            if (FailOnStop) throw new IOException("Device disconnected during shutdown");
        }
    }

    static async Task MicrophoneClock(Action<bool,string> check,CancellationToken ct)
    {
        ThreadPool.GetMinThreads(out var workers,out var io);
        ThreadPool.GetMaxThreads(out var limit,out var ioLimit);
        Groundfly.Windows.AudioWorkers.Prepare();
        Groundfly.Windows.AudioWorkers.Prepare();
        ThreadPool.GetMinThreads(out var ready,out var ioReady);
        ThreadPool.GetMaxThreads(out var afterLimit,out var afterIoLimit);
        check(ready == (limit >= 6 ? Math.Max(6,workers) : workers) && io == ioReady &&
            limit == afterLimit && ioLimit == afterIoLimit,
            "desktop microphone leaves higher worker minimums, I/O settings and thread limits intact");
        await MissingMicrophone(check,ct);
        await IndependentAudio(check,ct);
        await PausedDesktop(check,ct);
        await DesktopWorkers(check,ct);
        await AudioPermissionAfterWait(check,ct);
        await BacklogPriority(check,ct);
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
            catch (AudioDelayException ex)
            {
                refused = ex.Stage == AudioDelayStage.DeviceQueue && ProviderErrors.Explain(ex)?.Contains("延迟")==true;
            }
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
        foreach (var reason in new[] { MicrophoneIssue.Denied, MicrophoneIssue.Busy, MicrophoneIssue.Unavailable })
        {
            var broken = new Device
            {
                FailOnStop = true,
                OpenError = reason == MicrophoneIssue.Unavailable ? new IOException("private driver details") :
                    new MicrophoneStalledException(reason)
            };
            await using var reader = broken.GetAsyncEnumerator(ct);
            bool reported = false;
            try { await reader.MoveNextAsync(); }
            catch (MicrophoneStalledException ex)
            {
                reported = ex.Issue == reason && ex.InnerException == null && !ex.ToString().Contains("private driver details");
            }
            check(reported && broken.Closed == 1, $"microphone open error {reason} survives driver cleanup without device details");
        }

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
        check(ProviderErrors.Brief(new AudioDelayException())=="语音传输延迟\n点麦克风重试" &&
            ProviderErrors.Brief(ProviderErrors.Reject(FailureKind.Permission))=="连接未授权\n请检查模型设置" &&
            ProviderErrors.Brief(ProviderErrors.Reject(FailureKind.BillingOrLimit))=="模型暂不可用\n请检查额度" &&
            ProviderErrors.Brief(new IOException("sensitive"))=="会话已停止\n请检查连接" &&
            Enum.GetValues<FailureKind>().All(cause=>
                ProviderErrors.Brief(ProviderErrors.Reject(cause)).Split('\n') is
                    [{Length: > 0 and <= 8},{Length: > 0 and <= 8}]),
            "compact voice errors contain only two short lines of local guidance");
    }

    sealed class CountPosts : SynchronizationContext
    {
        internal int Posted;
        public override void Post(SendOrPostCallback callback,object? state)
        {
            Interlocked.Increment(ref Posted);
            base.Post(callback,state);
        }
    }

    static async Task IndependentAudio(Action<bool,string> check,CancellationToken ct)
    {
        var wire = new Script();
        var device = new Device { MeasureHandoff=true };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int permitted = 0, levels = 0;
        var source = Source(wire,_=>{}) with
        {
            Audio = device,
            CanShare = () => throw new InvalidOperationException("Desktop sender called the WPF permission callback"),
            CanSendAudioOffThread = () => { Interlocked.Increment(ref permitted); return true; },
            Level = _ => Interlocked.Increment(ref levels)
        };
        using var media = new LiveMedia(wire,source);
        var context = new CountPosts();
        var saved = SynchronizationContext.Current;
        Task sender;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            sender = media.AudioAsync(stop.Token);
        }
        finally { SynchronizationContext.SetSynchronizationContext(saved); }
        var capture = media.ListenAsync(stop.Token);
        try
        {
            for (int i=0; i<6; i++) device.Push(Quiet);
            await wire.WaitFor("input_audio_buffer.append",6,stop.Token).WaitAsync(TimeSpan.FromSeconds(2));
            check(context.Posted==0 && permitted==6 && levels==6 && wire.MaxWrites==1,
                "six paced microphone writes bypass rendering, checking audio permission on each write");
            var t = device.LastHandoff;
            check(t.Captured > 0 && t.Captured<=t.Read && t.Read<=t.Dequeued && t.Dequeued<=t.Paced &&
                t.Paced<=t.Waiting && t.Waiting<=t.Acquired && t.Acquired<=t.Checked,
                "optional PCM diagnostics preserve capture, dequeue, pacing, semaphore and permission order");
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(sender,capture); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        check(device.Closed==1,"off-thread audio cancellation releases the device exactly once");
    }

    sealed class PausedContext : SynchronizationContext
    {
        internal readonly ConcurrentQueue<Action> Work = [];
        public override void Post(SendOrPostCallback callback,object? state) => Work.Enqueue(()=>callback(state));
    }

    static async Task PausedDesktop(Action<bool,string> check,CancellationToken ct)
    {
        var wire = new Script();
        var device = new Device();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int owner=7, bound=0, levels=0, checks=0;
        Action? whileReading=null;
        var source = Source(wire,_=>{}) with
        {
            Audio=device, ReadMicrophoneOffThread=true,
            CanSendAudioOffThread=()=>{ Interlocked.Increment(ref checks); return true; },
            Level=_=>Interlocked.Increment(ref levels),
            CaptureUtteranceStart=() =>
            {
                int snapshot=Volatile.Read(ref owner);
                whileReading?.Invoke();
                return () => bound=snapshot;
            }
        };
        using var media = new LiveMedia(wire,source);
        var ui = new PausedContext();
        var prior = SynchronizationContext.Current;
        Task sending, listening;
        try
        {
            SynchronizationContext.SetSynchronizationContext(ui);
            sending = media.AudioAsync(stop.Token);
            listening = media.ListenAsync(stop.Token);
        }
        finally { SynchronizationContext.SetSynchronizationContext(prior); }
        try
        {
            for (int i=0;i<8;i++) device.Push(i<2 ? Sound : Quiet);
            await wire.WaitFor("input_audio_buffer.append",8,stop.Token).WaitAsync(TimeSpan.FromSeconds(2));
            await media.NextOnset(stop.Token);
            check(ui.Work.IsEmpty && levels==8 && checks==8 && bound==0,
                "desktop microphone reads, onset and eight sends progress without a dispatcher turn");
            Volatile.Write(ref owner,9);
            media.TakeStart(0).Apply?.Invoke();
            check(bound==7,"a stalled desktop cannot retarget the first native onset to a later window");
            for (int i=0;i<5;i++) device.Push(Quiet);
            device.Push(Sound);
            device.Push(Sound);
            await media.NextOnset(stop.Token);
            media.SkipStart();
            check(media.TakeStart(null) is (null,true) && media.TakeStart(null) is (null,false),
                "a desktop worker onset honours a single F8 before delayed VAD");
            whileReading=media.SkipStart;
            for (int i=0;i<6;i++) device.Push(Quiet);
            device.Push(Sound);
            device.Push(Sound);
            await media.NextOnset(stop.Token);
            check(media.TakeStart(null) is (null,true),
                "a focus observation completing after F8 never re-arms the cancelled utterance");
        }
        finally
        {
            stop.Cancel();
            while (ui.Work.TryDequeue(out var step)) step();
            try { await Task.WhenAll(sending,listening).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        check(device.Closed==1,"worker microphone shutdown joins before returning");

        using var gate = new SocketGate();
        await gate.WaitAsync(ct);
        var busy = new FrameWrite(0,0,500,null,0);
        var next = busy.WaitAsync(gate,ct,avoidQueue:true);
        var single = new FrameWrite(0,0,Timeout.Infinite,null,0);
        var required = single.WaitAsync(gate,ct,avoidQueue:true);
        check(next.IsCompletedSuccessfully && !await next && !required.IsCompleted,
            "a replaceable desktop frame cannot queue behind audio while a one-shot frame still waits");
        gate.Release();
        check(await required && single.Begin(),"the approved single frame retains the sender");
    }

    static async Task BacklogPriority(Action<bool,string> check,CancellationToken ct)
    {
        var wire = new Script();
        var device = new Device();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var mic = new PcmStream(Source(wire,_=>{}) with
        {
            Audio=device, CanSendAudioOffThread=()=>true, ReadMicrophoneOffThread=true
        });
        var pump = mic.ListenAsync(stop.Token);
        try
        {
            device.Push(Quiet);
            device.Push(Quiet);
            await wire.WaitUntil(()=>mic.DeferFrame,ct);
            await using var reader = mic.ReadAll(stop.Token).GetAsyncEnumerator();
            check(await reader.MoveNextAsync() && !mic.DeferFrame && await reader.MoveNextAsync() &&
                mic.Captured==1280, "two queued desktop PCM blocks defer a frame until the sender catches up without dropping audio");
        }
        finally
        {
            stop.Cancel();
            try { await pump; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    static async Task DesktopWorkers(Action<bool,string> check,CancellationToken ct)
    {
        // Leave the process-wide pool limits alone. Observe actual threads
        // across channel waits, a contended write, pacing and idle shutdown.
        var reads = new ConcurrentQueue<Thread>();
        var writes = new ConcurrentQueue<Thread>();
        var device = new Device();
        var wire = new Script { BlockAudio = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var media = new LiveMedia(wire,Source(wire,_=>{}) with
        {
            Audio=device, ReadMicrophoneOffThread=true,
            Level=_=>reads.Enqueue(Thread.CurrentThread),
            CanSendAudioOffThread=()=>{ writes.Enqueue(Thread.CurrentThread); return true; }
        });
        var send = media.AudioAsync(stop.Token);
        var pump = media.ListenAsync(stop.Token);
        try
        {
            device.Push(Quiet);
            await wire.Blocked.Task.WaitAsync(ct);
            var control = media.SendAsync("""{"type":"control"}""",stop.Token);
            for (int i=0; i<5; i++) device.Push(Quiet);
            await wire.WaitUntil(()=>reads.Count==6,ct);
            check(!control.IsCompleted && writes.Count==1, "socket contention leaves microphone capture running");
            wire.BlockAudio.TrySetResult();
            await control.WaitAsync(ct);
            await wire.WaitFor("input_audio_buffer.append",6,ct);
            device.Push(Quiet);
            await wire.WaitFor("input_audio_buffer.append",7,ct);
            check(reads.Count==7 && writes.Count==7 && wire.MaxWrites==1 && wire.Sent.Count==8 &&
                reads.Distinct().Count()==1 && writes.Distinct().Count()==1 && reads.First()!=writes.First() &&
                reads.Concat(writes).All(t=>t.IsBackground && !t.IsThreadPoolThread),
                "dedicated read and send loops retain their threads through asynchronous socket and channel waits");
        }
        finally
        {
            wire.BlockAudio.TrySetResult();
            stop.Cancel();
            try { await Task.WhenAll(send,pump).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        // The final task continuation may run inline on the departing
        // worker itself. Join from a separate thread to avoid self-join.
        var joined = await Task.Run(()=>reads.First().Join(1000) && writes.First().Join(1000),ct);
        check(send.IsCanceled && pump.IsCanceled && device.Closed==1 && joined,
            "cancellation with no new PCM closes the device once and joins both desktop workers");

        using var gate = new SocketGate();
        await gate.WaitAsync(ct);
        using var abandon = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var queued = gate.WaitAsync(abandon.Token);
        abandon.Cancel();
        bool cancelled=false;
        try { await queued; }
        catch (OperationCanceledException) when (abandon.IsCancellationRequested) { cancelled=true; }
        gate.Release();
        check(cancelled && await gate.WaitAsync(0,ct) && !await gate.WaitAsync(0,ct),
            "a cancelled wire waiter neither takes nor duplicates the next socket lease");
    }

    static async Task AudioPermissionAfterWait(Action<bool,string> check,CancellationToken ct)
    {
        var wire = new Script { BlockAudio = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var mic = new Device();
        int allowed = 1, consultations = 0, samples = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var media = new LiveMedia(wire,Source(wire,_=>{}) with
        {
            Audio=mic, Level=_=>Interlocked.Increment(ref samples),
            CanSendAudioOffThread=()=>{ Interlocked.Increment(ref consultations); return Volatile.Read(ref allowed)==1; }
        });
        var capture = media.ListenAsync(stop.Token);
        var sender = media.AudioAsync(stop.Token);
        try
        {
            mic.Push(Quiet);
            await wire.Blocked.Task.WaitAsync(ct);
            mic.Push(Quiet);
            await wire.WaitUntil(()=>Volatile.Read(ref samples)==2,ct);
            Volatile.Write(ref allowed,0);
            wire.BlockAudio.TrySetResult();
            bool denied = false;
            try { await sender.WaitAsync(TimeSpan.FromSeconds(2),ct); }
            catch (InvalidOperationException) { denied = true; }
            check(denied && wire.Sent.Count==1 && consultations==2,
                "revoking desktop audio while a write is in flight prevents the next captured block");
        }
        finally
        {
            stop.Cancel();
            try { await capture; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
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
                catch (AudioDelayException ex) { rejected=ex.AgeMs >= 1000; }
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
