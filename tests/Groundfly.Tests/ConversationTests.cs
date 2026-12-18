using Groundfly.Core;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;

static partial class ConversationTests
{
    static readonly byte[] Quiet = new byte[1280];
    static readonly byte[] Sound = Enumerable.Range(0, 640).SelectMany(i => BitConverter.GetBytes((short)(i % 2 == 0 ? -1500 : 1500))).ToArray();

    public static async Task Run(Action<bool, string> check)
    {
        await TrackChecks(check);
        await DesktopReceipts(check);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(32));
        foreach (var (error, expected) in new[]
        {
            ("insufficient_quota", FailureKind.BillingOrLimit), ("Throttling.RateQuota", FailureKind.BillingOrLimit),
            ("欠费", FailureKind.BillingOrLimit), ("QuotaExceeded", FailureKind.BillingOrLimit),
            ("invalid_api_key", FailureKind.Permission), ("input_image_buffer.append", FailureKind.Image),
            ("input_audio_buffer.commit", FailureKind.Audio), ("invalid_value", FailureKind.Parameters),
            ("function_call", FailureKind.Tool), ("service_unavailable", FailureKind.Service),
            ("unclassified", FailureKind.Unknown)
        })
        {
            var message = JsonSerializer.SerializeToElement(new { type = "error", error = new { code = error, message = "do not echo" } });
            var ex = ProviderErrors.Reject(message);
            check(ProviderErrors.Classify(message) == expected && !ex.Message.Contains("do not echo") &&
                ProviderErrors.Explain(ex) is { Length: > 0 } text && !text.Contains("do not echo"), $"safe error class {expected}");
        }
        var tooLarge = JsonSerializer.SerializeToElement(new { type="error",
            error=new { detail="frame length exceeds max 262144. do not echo" } });
        check(ProviderErrors.Classify(tooLarge)==FailureKind.Image &&
            !ProviderErrors.Reject(tooLarge).Message.Contains("do not echo"), "classify an RTC frame size rejection without leaking its content");
        var rejected=ProviderErrors.Reject(JsonSerializer.SerializeToElement(new { type="error",
            error=new { message="Error append image before append audio. do not echo" } }));
        check(rejected.Data[nameof(FailureKind)] is FailureKind.Image &&
            ProviderErrors.Brief(rejected).Contains("麦克风重试") &&
            ProviderErrors.Explain(rejected) is { } guidance && guidance.Contains("先核对") &&
            !guidance.Contains("do not echo"),"a rejected RTC frame gives an actionable retry without blaming an unselected window");
        await DesktopDetectors(check, timeout.Token);
        await LocalStart(check,timeout.Token);
        await SkipBeforeVad(check,timeout.Token);
        await DelayedSpeech(check,timeout.Token);
        await CorrectionAtCommit(check,timeout.Token);
        await BlockedUiPreview(check,timeout.Token);
        await ImageRecovery(check,timeout.Token);
        await OutOfOrderSpeech(check,timeout.Token);
        await OverlappingReplies(check,timeout.Token);
        await FirstImage(check,timeout.Token);
        await MicrophoneClock(check,timeout.Token);
        await VerifiedSummary(check,timeout.Token);
        await LiveDrawings(check,timeout.Token);
        await Captions(check, timeout.Token);
        await RetainedCue(check, timeout.Token);
        HintParser(check);
        DraftParser(check);
        await StreamedDrafts(check,timeout.Token);
        await StreamedHints(check,timeout.Token);
        await SkipWaiting(check,timeout.Token);
        await SpokenStop(check,timeout.Token);
        await MissingCorrection(check,timeout.Token);
        await UnverifiedSummary(check, timeout.Token);
        await SlowSender(check, timeout.Token, false);
        await SlowSender(check, timeout.Token, true);
        await NoiseBeforeSkip(check, timeout.Token);
        await StaticWindowDuringSpeech(check,timeout.Token);
        await PauseDuringResponse(check, timeout.Token);
        await ManyTurns(check, timeout.Token);
        await SharingEnds(check, timeout.Token);
        await StaleResponse(check, timeout.Token);
        await CloseDuringAction(check, timeout.Token);
    }

    static async Task DesktopDetectors(Action<bool,string> check, CancellationToken ct)
    {
        const string current = DashScopeWire.DefaultModel, earlier = DashScopeWire.EarlierModel;
        (string? model, QwenVad? option, string expected)[] cases =
        [
            (null, null, "semantic_vad_ec"),
            (current, null, "semantic_vad_ec"),
            (earlier, null, "semantic_vad"),
            (current, QwenVad.Semantic, "semantic_vad"),
            (current, QwenVad.SemanticEc, "semantic_vad_ec"),
            (current, QwenVad.SemanticEcShort, "semantic_vad_ec"),
            (current, QwenVad.Server, "server_vad")
        ];
        foreach (var (model, option, expected) in cases)
        {
            var wire = new Script { QwenModel = model };
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var run = new QwenTurn(wire).ConverseDesktopAsync(Source(wire,_=>{}),
                (_,_)=>Task.FromResult(Outcome.Done),stop.Token,vad:option);
            try
            {
                wire.Open();
                await wire.WaitFor("session.update",1,ct);
                bool shorter = model != earlier && option is null or QwenVad.SemanticEcShort;
                check(wire.Detector == expected && wire.SilenceMs == (shorter ? 680 : null) && !wire.AskedForCaptions,
                    $"continuous desktop {model ?? "offline"} sends {expected} for {option?.ToString() ?? "shipping"}");
            }
            finally
            {
                stop.Cancel();
                try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
        var currentConfig = JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(true,vad:QwenVad.SemanticEcShort));
        var control = JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(true,vad:QwenVad.SemanticEc));
        var settings = currentConfig.GetProperty("turn_detection");
        check(settings.EnumerateObject().Count()==2 && settings.GetProperty("silence_duration_ms").GetInt32()==680 &&
            currentConfig.EnumerateObject().All(p => p.Name=="turn_detection" || p.Value.GetRawText()==control.GetProperty(p.Name).GetRawText()) &&
            JsonSerializer.SerializeToElement(QwenTurn.PlanConfig(false,vad:QwenVad.SemanticEcShort)).GetProperty("turn_detection").ValueKind==JsonValueKind.Null,
            "shorter EC silence changes no other tool, caption, sampling or manual-mode setting");
        foreach (var ec in new[] { QwenVad.SemanticEc, QwenVad.SemanticEcShort })
        {
            var old = new Script { QwenModel = earlier };
            bool rejected = false;
            try
            {
                await new QwenTurn(old).ConverseDesktopAsync(Source(old,_=>{}),
                    (_,_)=>Task.FromResult(Outcome.Done),ct,vad:ec);
            }
            catch (ArgumentException e) when (e.ParamName == "vad") { rejected = true; }
            check(rejected && old.Sent.IsEmpty, $"Qwen 3.5 rejects an unsupported {ec} override before sending a session update");
        }
    }

    static async Task SkipWaiting(Action<bool,string> check,CancellationToken timeout)
    {
        var wire=new Script();
        var skip=Channel.CreateBounded<bool>(1);
        var phases=new ConcurrentQueue<VoicePhase>();
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(timeout);
        int actions=0;
        var capture=Source(wire,_=>{}) with {
            NextSkip=token=>skip.Reader.ReadAsync(token).AsTask(), Phase=phases.Enqueue
        };
        var run=new QwenTurn(wire).ConverseAsync(capture,(_,_)=>{actions++;return Task.FromResult(Outcome.Done);},stop.Token);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append",1,timeout);
        wire.Begin("u1");
        await wire.WaitUntil(()=>phases.Contains(VoicePhase.Hearing),timeout);
        skip.Writer.TryWrite(true);
        await wire.WaitUntil(()=>phases.Contains(VoicePhase.Interrupted),timeout);
        wire.End("u1");
        wire.Tool("r1","c1",FakeWire.Ok);
        wire.Begin("u2");
        wire.End("u2");
        await wire.WaitUntil(()=>phases.Contains(VoicePhase.Thinking),timeout);
        skip.Writer.TryWrite(true);
        await wire.WaitUntil(()=>phases.Count(p=>p==VoicePhase.Interrupted)==2,timeout);
        wire.Tool("r2","c2",FakeWire.Ok);
        wire.Begin("u3");
        wire.End("u3");
        wire.Tool("r3","c3",FakeWire.Ok);
        await wire.WaitFor("response.create",1,timeout);
        check(actions==1 && wire.Receipts.Count==1 && !wire.MicClosed,
            "F8 while speaking or waiting prevents a late Qwen proposal and preserves the next turn");
        stop.Cancel();
        try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static async Task Captions(Action<bool, string> check, CancellationToken timeout)
    {
        var wire = new Script();
        var changes = new ConcurrentQueue<string?>();
        var finals = new ConcurrentQueue<string?>();
        var corrected = new ConcurrentQueue<string?>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        int actions = 0;
        var run = new QwenTurn(wire).ConverseDesktopAsync(Source(wire, _ => { }) with
            { Caption = changes.Enqueue, CaptionCorrected = corrected.Enqueue, SpokenRequest = finals.Enqueue },
            (_, _) => { actions++; return Task.FromResult(Outcome.Done); }, stop.Token);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append", 1, timeout);
        wire.Begin("live");
        wire.Delta("wrong", "点击", "预览");
        wire.Delta("live", "请在会议", "主题里输入");
        wire.Delta("live", "请在会议主题里", "输入项目");
        await wire.WaitUntil(() => changes.Count == 2, timeout);
        check(wire.AskedForCaptions && changes.SequenceEqual(["请在会议主题里输入", "请在会议主题里输入项目"]) &&
              actions == 0, "stable prefix plus revisable suffix replaces the preview before commit");
        wire.End("live");
        wire.Delta("live", "点击", "发送");
        wire.Final("wrong","别的对话");
        wire.Final("live","  会议主题输入项目复盘  ");
        wire.Final("live","重复结果");
        wire.Begin("next");
        wire.Final("live","上一轮的迟到结果");
        wire.Delta("next", "圈出", "预览");
        await wire.WaitUntil(() => changes.Count >= 4, timeout);
        check(changes.ToArray()[2] == null && changes.Last() == "圈出预览" && actions == 0,
            "stale captions retired without dispatch on commit or change of speaker turn");
        check(finals.SequenceEqual([null,"会议主题输入项目复盘",null]),
            "only a final, once per matching turn, can reach the decision gate");
        check(corrected.SequenceEqual(["会议主题输入项目复盘"]),
            "a late matching final corrects committed text once without issuing another cue");
        stop.Cancel();
        try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        check(changes.Last() == null && finals.Count == 4 && finals.Last() == null && wire.MicClosed,
            "closed session clears transcript and microphone");
    }

    static async Task RetainedCue(Action<bool,string> check, CancellationToken timeout)
    {
        var wire = new Script();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var state = new ConcurrentQueue<string>();
        var run = new QwenTurn(wire).ConverseDesktopAsync(Source(wire, _ => { }) with
        {
            Caption = text => state.Enqueue(text == null ? "removed" : "hint"),
            CaptionCommitted = () => state.Enqueue("retained")
        }, (_, _) => throw new InvalidOperationException("Unexpected proposal"), stop.Token);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append", 1, timeout);
        wire.Begin("one");
        wire.Delta("one","会议主题","输入");
        wire.End("one");
        wire.Text("one-reply","请确认具体内容。");
        await wire.WaitUntil(() => state.Count >= 3,timeout);
        check(state.SequenceEqual(["hint","retained","removed"]),
            "an explanation ends the retained cue immediately without a desktop step");
        stop.Cancel();
        try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static async Task UnverifiedSummary(Action<bool, string> check, CancellationToken timeout)
    {
        var wire = new Script();
        var messages = new ConcurrentQueue<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var run = new QwenTurn(wire).ConverseAsync(Source(wire, messages.Enqueue),
            (_, _) => Task.FromResult(Outcome.Unverified), stop.Token);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append", 1, timeout);
        wire.Begin("u1");
        wire.End("u1");
        wire.Tool("r1", "c1", FakeWire.Ok);
        await wire.WaitFor("response.create", 1, timeout);
        wire.Text("summary", "已完成");
        wire.Begin("u2");
        wire.End("u2");
        wire.Text("r2", "请核对");
        await wire.WaitUntil(() => messages.Contains("请核对"), timeout);
        check(wire.Receipts.SequenceEqual(["Unverified"]) && !messages.Contains("已完成"),
            "a confident summary cannot overwrite an unverified local receipt");
        stop.Cancel();
        try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static async Task SlowSender(Action<bool, string> check, CancellationToken timeout, bool noisy)
    {
        var wire = new Script();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new QwenTurn(wire).ConverseAsync(Source(wire, _ => { }), async (_, token) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { revoked.TrySetResult(); }
            return Outcome.Stopped;
        }, stop.Token);
        var background = noisy ? SpeechOnsetTests.Background : Quiet;
        var scenario = noisy ? " with steady background" : " in quiet";
        wire.Open();
        int blocks = noisy ? 22 : 1;
        for (int i = 0; i < blocks; i++) wire.Pcm.Writer.TryWrite(background);
        await wire.WaitFor("input_audio_buffer.append", blocks, timeout);
        await wire.WaitFor("input_image_buffer.append", 1, timeout);
        wire.Begin("u1");
        wire.End("u1");
        wire.Tool("r1", "c1", FakeWire.Ok);
        await started.Task.WaitAsync(timeout);
        wire.BlockAudio = new(TaskCreationOptions.RunContinuationsAsynchronously);
        wire.Pcm.Writer.TryWrite(background);
        await wire.Blocked.Task.WaitAsync(timeout);
        wire.Pcm.Writer.TryWrite(Sound);
        wire.Pcm.Writer.TryWrite(Sound);
        await revoked.Task.WaitAsync(timeout);
        check(wire.Receipts.IsEmpty && !wire.BlockAudio.Task.IsCompleted,
            "local speech stops a pending action while the network sender is blocked" + scenario);
        wire.BlockAudio.TrySetResult();
        await wire.WaitFor("conversation.item.create", 1, timeout);
        stop.Cancel();
        try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        check(wire.MaxWrites == 1 && wire.Receipts.SequenceEqual(["Stopped"]), "no duplicate receipt after recovery" + scenario);
    }

    static async Task StaticWindowDuringSpeech(Action<bool,string> check,CancellationToken timeout)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var wire = new Script();
        var phase = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new ConcurrentQueue<long>();
        var source = Source(wire,_=>{}) with
        {
            Observed = sent => { if (sent) observed.Enqueue(Environment.TickCount64); },
            Phase = p => { if (p == VoicePhase.Hearing) phase.TrySetResult(); }
        };
        var run = new QwenTurn(wire).ConverseDesktopAsync(source,(_,_)=>Task.FromResult(Outcome.Done),stop.Token);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitUntil(()=>observed.Count == 1,timeout);
        wire.Begin("spoken-visual");
        await phase.Task.WaitAsync(timeout);
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitUntil(()=>observed.Count >= 2,timeout);
        await Task.Delay(1100,timeout);
        check(observed.Count == 2 && observed.Last()-observed.First() >= 970 &&
            wire.Sent.Count(t => t == "input_image_buffer.append")==2,
            "repeat a static image once within speech after a quiet lead-in, still rate limited");
        stop.Cancel();
        try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static async Task PauseDuringResponse(Action<bool,string> check, CancellationToken timeout)
    {
        var wire = new Script();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        int samples = 0;
        var feed = Source(wire, _ => { }) with { Observed = _ => Interlocked.Increment(ref samples) };
        var run = new QwenTurn(wire).ConverseAsync(feed, (_, _) => Task.FromResult(Outcome.Done), stop.Token);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append", 1, timeout);
        wire.Begin("new-audio");
        wire.End("new-audio");
        wire.Created("thinking");
        // Cross a full screen-sampling tick with a response still outstanding.
        for (int i = 0; i < 14; i++)
        {
            wire.Pcm.Writer.TryWrite(Quiet);
            await Task.Delay(90, timeout);
        }
        check(Volatile.Read(ref samples) >= 4, "local window sampling continues during the pending response");
        check(wire.Sent.Count(t => t == "input_image_buffer.append") == 1 &&
            wire.Sent.Count(t => t == "input_audio_buffer.append") >= 14,
            "screen frame waits during model generation while live audio continues");
        wire.Tool("thinking", "first", FakeWire.Ok, created: true);
        await wire.WaitFor("input_image_buffer.append", 2, timeout);
        await wire.WaitFor("conversation.item.create", 1, timeout);
        check(wire.Receipts.SequenceEqual(["Done"]), "resume upload after the completed proposal");
        stop.Cancel();
        try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static async Task ManyTurns(Action<bool, string> check, CancellationToken timeout)
    {
        var wire = new Script();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed = new ConcurrentQueue<string>();
        var status = new ConcurrentQueue<string>();
        int images = 0;
        var source = new LiveCapture(wire.Audio(), _ =>
        {
            Interlocked.Increment(ref images);
            return Task.FromResult<byte[]>([255,216,1,255,217]);
        }, () => true, () => { }, status.Enqueue);
        var run = new QwenTurn(wire).ConverseAsync(source, async (goal, token) =>
        {
            if (goal.Targets.Contains(Target.Right))
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            token.ThrowIfCancellationRequested();
            observed.Enqueue(goal.Targets[0].ToString());
            return Outcome.Done;
        }, stop.Token);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append", 1, timeout);
        check(wire.Sent.ToArray().Take(3).SequenceEqual(["session.update", "input_audio_buffer.append", "input_image_buffer.append"]),
            "live handshake, PCM before JPEG");
        wire.Begin("u1");
        wire.End("u1");
        wire.Tool("r1", "c1", FakeWire.Ok);
        await started.Task.WaitAsync(timeout);
        wire.Pcm.Writer.TryWrite(Sound);
        wire.Pcm.Writer.TryWrite(Sound);
        await wire.WaitFor("conversation.item.create", 1, timeout);
        check(wire.Receipts.SequenceEqual(["Stopped"]) && !wire.Sent.Contains("response.create") && observed.IsEmpty,
            "80 ms onset interrupts a pending action before server VAD");
        wire.Begin("u2");
        wire.End("u2");
        wire.Tool("r2", "c2", """{"mode":"apply","color":"orange"}""");
        await wire.WaitFor("response.create", 1, timeout);
        // A new frame is eligible only after the next buffer has audio.
        wire.Pcm.Writer.TryWrite(Quiet);
        wire.Text("r3", "完成");
        wire.Tool("r1", "c1", FakeWire.Ok);
        wire.Begin("u2");
        wire.End("u2");
        wire.Reply("""{"type":"response.done","response":{"id":"r1","status":"completed","output":[]}}""");
        await wire.WaitUntil(() => status.Contains("完成"), timeout);
        check(observed.SequenceEqual(["Orange"]) && wire.Receipts.SequenceEqual(["Stopped", "Done"]),
            "second utterance survives stale response and duplicate commit");
        await wire.WaitFor("input_image_buffer.append", 2, timeout);
        await wire.WaitUntil(() => Volatile.Read(ref images) >= 3, timeout);
        check(wire.Sent.Count(x => x == "input_image_buffer.append") == 2,
            "re-arm image after a commit, skip duplicate unchanged frames");
        check(!wire.Sent.Contains("input_audio_buffer.commit") && wire.Sent.Count(s => s == "response.create") == 1,
            "VAD auto-commit and a single summary request");
        stop.Cancel();
        try { await run; throw new Exception("Loop failed to cancel"); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !timeout.IsCancellationRequested) { }
        check(wire.MicClosed && wire.MaxWrites == 1, "stop releases microphone, no overlapping writes");
    }

    static async Task SharingEnds(Action<bool, string> check, CancellationToken timeout)
    {
        var wire = new Script();
        bool share = true;
        var source = new LiveCapture(wire.Audio(), _ =>
        {
            share = false;
            return Task.FromResult<byte[]>([255,216,2,255,217]);
        }, () => share, () => { }, _ => { });
        var run = new QwenTurn(wire).ConverseAsync(source, (_, _) => throw new Exception("unexpected tool"), timeout);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        try { await run; throw new Exception("Share continued"); }
        catch (InvalidOperationException ex) when (ex.Message == "Capture permission ended") { }
        check(!wire.Sent.Contains("input_image_buffer.append") && wire.MicClosed,
            "losing the target during capture prevents image upload and closes audio");
    }

    static LiveCapture Source(Script wire, Action<string> update) =>
        new(wire.Audio(), _ => Task.FromResult<byte[]>([255,216,255,217]), () => true, () => { }, update);

    static async Task StaleResponse(Action<bool,string> check, CancellationToken timeout)
    {
        var wire = new Script();
        var messages = new ConcurrentQueue<string>();
        var applied = new ConcurrentQueue<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout);
        var counts = new ConcurrentQueue<int>();
        var source = Source(wire, messages.Enqueue) with { Usage = counts.Enqueue };
        var run = new QwenTurn(wire).ConverseAsync(source, (goal, _) =>
        {
            applied.Enqueue(goal.Targets[0].ToString());
            return Task.FromResult(Outcome.Done);
        }, stop.Token);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append", 1, timeout);
        wire.Begin("first");
        wire.End("first");
        wire.Created("old");
        wire.Begin("next");
        wire.End("next");
        wire.Created("fresh");
        wire.Tool("old", "old-call", FakeWire.Ok, created: true);
        wire.Tool("fresh", "new-call", """{"mode":"apply","kind":"line"}""", created: true);
        await wire.WaitFor("response.create", 1, timeout);
        wire.Text("summary", "ok");
        wire.Begin("third");
        wire.End("third");
        wire.Tool("third-response", "new-call", FakeWire.Ok);
        await wire.WaitUntil(() => messages.Any(t => t.Contains("已过期")), timeout);
        stop.Cancel();
        try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        check(counts.SequenceEqual([100, 100]), "count response usage only for matched replies");
        check(applied.SequenceEqual(["Line"]) && wire.Receipts.Count == 1,
            "late arguments cannot cross response IDs, reused call IDs do not act");
    }

    static async Task CloseDuringAction(Action<bool,string> check, CancellationToken timeout)
    {
        var wire = new Script();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool revoked = false;
        var run = new QwenTurn(wire).ConverseAsync(Source(wire, _ => { }), async (_, token) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { revoked = token.IsCancellationRequested; }
            return Outcome.Done;
        }, timeout);
        wire.Open();
        wire.Pcm.Writer.TryWrite(Quiet);
        await wire.WaitFor("input_image_buffer.append", 1, timeout);
        wire.Begin("u1");
        wire.End("u1");
        wire.Tool("r1", "c1", FakeWire.Ok);
        await started.Task.WaitAsync(timeout);
        wire.Reply("""{"type":"error"}""");
        try { await run; throw new Exception("Expected terminal error"); }
        catch (InvalidDataException) { }
        check(revoked && wire.MicClosed && wire.Receipts.IsEmpty, "disconnect cancels in-flight action and microphone without replay");
    }

    sealed class Script : IRealtimeWire
    {
        public string? QwenModel { get; init; }
        internal string? Detector;
        internal int? SilenceMs;
        internal string? Instructions;
        internal readonly ConcurrentQueue<bool> LocalResults = new();
        readonly Channel<string> packets = Channel.CreateUnbounded<string>();
        internal readonly Channel<byte[]> Pcm = Channel.CreateUnbounded<byte[]>();
        internal readonly ConcurrentQueue<string> Sent = new();
        internal readonly ConcurrentQueue<string> Receipts = new();
        internal readonly ConcurrentQueue<JsonElement> Reports = new();
        int writes;
        internal bool AskedForCaptions;
        internal TaskCompletionSource? BlockAudio;
        internal Action<long>? AudioWrite;
        internal TaskCompletionSource Blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Final(string id, string transcript) =>
            Emit(new { type = "conversation.item.input_audio_transcription.completed", item_id = id, transcript });
        internal void Delta(string id, string text, string stash) =>
            Emit(new { type = "conversation.item.input_audio_transcription.delta", item_id = id, text, stash });
        public int MaxWrites { get; private set; }
        public bool MicClosed { get; private set; }

        public async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken token = default)
        {
            try { await foreach (var bytes in Pcm.Reader.ReadAllAsync(token)) yield return bytes; }
            finally { MicClosed = true; }
        }

        public async Task SendAsync(string json, CancellationToken token)
        {
            int concurrency = Interlocked.Increment(ref writes);
            MaxWrites = Math.Max(MaxWrites, concurrency);
            long tick = AudioWrite != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            try
            {
                await Task.Yield();
                using var doc = JsonDocument.Parse(json);
                var type = doc.RootElement.GetProperty("type").GetString()!;
                if (type == "session.update")
                {
                    var config = doc.RootElement.GetProperty("session");
                    Instructions = RealtimeResponse.Str(config,"instructions");
                    if (config.TryGetProperty("turn_detection",out var vad))
                    {
                        Detector = RealtimeResponse.Str(vad,"type");
                        SilenceMs = vad.ValueKind == JsonValueKind.Object && vad.TryGetProperty("silence_duration_ms",out var duration)
                            ? duration.GetInt32() : null;
                        AskedForCaptions = config.TryGetProperty("input_audio_transcription", out var a) &&
                            a.ValueKind == JsonValueKind.Object && a.GetProperty("model").GetString() == "qwen3-asr-flash-realtime";
                    }
                    else if (config.EnumerateObject().Any(p=>p.Name is not ("instructions" or "tools")) || Detector==null)
                        throw new Exception("Unexpected change to a running microphone");
                }
                if (type == "input_audio_buffer.append") AudioWrite?.Invoke(tick);
                if (type == "input_audio_buffer.append" && BlockAudio != null)
                {
                    Blocked.TrySetResult();
                    await BlockAudio.Task.WaitAsync(token);
                }
                if (type == "conversation.item.create")
                {
                    using var output = JsonDocument.Parse(doc.RootElement.GetProperty("item").GetProperty("output").GetString()!);
                    Reports.Enqueue(output.RootElement.Clone());
                    LocalResults.Enqueue(output.RootElement.TryGetProperty("turn_complete",out var done) && done.GetBoolean());
                    Receipts.Enqueue(output.RootElement.GetProperty("outcome").GetString()!);
                }
                Sent.Enqueue(type);
            }
            finally { Interlocked.Decrement(ref writes); }
        }
        public Task<string> ReceiveAsync(CancellationToken ct) => packets.Reader.ReadAsync(ct).AsTask();
        internal Task WaitFor(string type, int n, CancellationToken ct) => WaitUntil(() => Sent.Count(x => x == type) >= n, ct);
        internal async Task WaitUntil(Func<bool> result, CancellationToken ct)
        {
            while (!result()) await Task.Delay(5, ct);
        }
        internal void Reply(string packet) => packets.Writer.TryWrite(packet);
        void Emit(object packet) => Reply(JsonSerializer.Serialize(packet));
        internal void Open() { Emit(new { type = "session.created" }); Emit(new { type = "session.updated" }); }
        internal void Begin(string item) => Emit(new { type = "input_audio_buffer.speech_started", item_id = item });
        internal void End(string item)
        {
            Emit(new { type = "input_audio_buffer.speech_stopped", item_id = item });
            Emit(new { type = "input_audio_buffer.committed", item_id = item });
        }
        internal void Created(string id) => Emit(new { type = "response.created", response = new { id } });
        internal void Tool(string id, string call, string args, bool created = false)
        {
            if (!created) Created(id);
            Emit(new { type = "response.function_call_arguments.done", response_id = id, call_id = call, name = "chart_goal", arguments = args });
            var item = new { type = "function_call", status = "completed", name = "chart_goal", arguments = args, call_id = call };
            Emit(new { type = "response.done", response = new { id, status = "completed", usage = new { total_tokens = 100 }, output = new[] { item } } });
        }
        internal void Text(string id, string text)
        {
            Created(id);
            var item = new { type = "message", content = new[] { new { type = "text", text } } };
            Emit(new { type = "response.done", response = new { id, status = "completed", output = new[] { item } } });
        }
    }
}
