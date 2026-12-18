using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

public sealed partial class MossTurn
{
    public Task ConverseDesktopAsync(LiveCapture input, Func<DesktopPlan,CancellationToken,Task<Outcome>> execute,
        Func<byte[],int,int,byte[]> encode, CancellationToken ct, bool guidance = false) =>
        Run(input,execute,encode,false,guidance,ct);

    public Task ConverseAsync(LiveCapture input,Func<Goal,CancellationToken,Task<Outcome>> execute,
        Func<byte[],int,int,byte[]> encode,CancellationToken ct) =>
        Run(input,execute,encode,false,false,ct);

    public async Task<DesktopPlan?> ListenPlanAsync(IAsyncEnumerable<byte[]> audio,byte[] jpeg,Action<string> status,
        Func<byte[],int,int,byte[]> encode,CancellationToken ct,bool guidance = false)
    {
        var result = await Run<DesktopPlan>(Once(audio,jpeg,status,ct),null,encode,true,guidance,ct);
        return result.Plan;
    }

    public async Task<Outcome?> ListenAsync(IAsyncEnumerable<byte[]> audio,byte[] jpeg,Action<string> status,
        Func<Goal,CancellationToken,Task<Outcome>> execute,Func<byte[],int,int,byte[]> encode,CancellationToken ct)
    {
        var result = await Run(Once(audio,jpeg,status,ct),execute,encode,true,false,ct);
        return result.Outcome;
    }

    static LiveCapture Once(IAsyncEnumerable<byte[]> audio,byte[] jpeg,Action<string> status,CancellationToken stop)
    {
        QwenTurn.CheckImage(jpeg);
        return new(audio,_=>Task.FromResult(jpeg),()=>!stop.IsCancellationRequested,()=>{},status);
    }

    async Task<(T? Plan,Outcome? Outcome)> Run<T>(LiveCapture input,Func<T,CancellationToken,Task<Outcome>>? execute,
        Func<byte[],int,int,byte[]> encode,bool single,bool guidance,CancellationToken stop) where T:class
    {
        var chart = typeof(T) == typeof(Goal);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        session.CancelAfter(TimeSpan.FromSeconds(single ? 25 : 60));
        var ct = session.Token;
        allowed = input.CanShare;
        try
        {
            await Start(chart,guidance,!single,ct, spokenOnce:single);
            var profile = await ConfigureMedia(ct);
            var loop = new Exchange<T>(this,input,execute,single,chart,guidance,ct);
            return await loop.Listen(profile,encode);
        }
        finally
        {
            session.Cancel();
            await Finish();
        }
    }

    // One instance owns a socket and its callbacks until all capture tasks
    // have stopped. A new share always gets new identifiers and a new ledger.
    sealed class Exchange<T>(MossTurn owner,LiveCapture input,Func<T,CancellationToken,Task<Outcome>>? execute,
        bool single,bool chart,bool guidance,CancellationToken ct) where T:class
    {
        readonly MossCalls calls = new(chart ? "chart_goal" : "propose_steps");
        // Track an early F8 even for a desktop host without a focus callback.
        readonly PcmStream mic = new(input, single || chart ? null : () => input.CaptureUtteranceStart?.Invoke());
        readonly HashSet<string> retiredTurns = [];
        readonly HashSet<string> seenRuns = [];
        readonly HashSet<string> rejectedRuns = [];
        // Speech and async tool lifetimes are independent. Remember a possible
        // first ticket even when F8 precedes input.completed and no run exists.
        // Once two turns overlap, arrival order can no longer resolve ownership.
        bool awaitingTicket, ambiguous;
        string? drainBeforeSpeech;
        readonly Dictionary<string,Outcome> receipts = [];
        string? turn, run, startedRun, final, singleAnswer;
        bool hearing, completed, authorized, displayed, captionSeen, stableSeen, hasImage;
        long epoch, activeEpoch;
        CancellationTokenSource? action;
        Task<Outcome>? active;
        MossCall? current;
        T? proposed;
        Outcome? applied;
        // A local onset can start a turn before MOSS acknowledges any
        // speech. Its late start notification must not undo an earlier F8.
        enum SkippedInput { None, ServerStarted, AwaitingCompletion }
        SkippedInput skippedInput;
        bool finished, localOnly;

        void Trace(string text) => owner.Report(text);

        public async Task<(T?,Outcome?)> Listen(MossVideoProfile video,Func<byte[],int,int,byte[]> encode)
        {
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var capture = CancellationTokenSource.CreateLinkedTokenSource(scope.Token);
            var media = capture.Token;
            input.Update(VoicePhase.Starting,single ? "请说一句，按 Esc 停止" : "正在听 · 可随时改口，Esc 停止");
            var sending = mic.StartSender(token => owner.Audio(mic,token),media);
            var listening = mic.ListenAsync(media);
            // A short utterance can end while the one approved frame is being
            // encoded. End PCM immediately without cancelling that frame.
            var screens = owner.Screens(input,mic,video,encode,single,scope.Token,()=>hasImage=true);
            var onset = mic.NextOnset(media);
            var skip = input.WaitForSkip(scope.Token);
            Task<MossEvent>? packet = null;
            try
            {
                while (!finished)
                {
                    ct.ThrowIfCancellationRequested();
                    packet ??= owner.Read(scope.Token);
                    var pending = new List<Task>(7) { packet, skip, screens };
                    if (!media.IsCancellationRequested) pending.AddRange([listening,sending,onset]);
                    if (active != null) pending.Add(active);
                    await Task.WhenAny(pending);
                    ct.ThrowIfCancellationRequested();
                    if (!input.CanShare()) throw new InvalidOperationException("Capture ended");
                    if (skip.IsCompleted)
                    {
                        await skip;
                        skip = input.WaitForSkip(scope.Token);
                        await SkipTurn();
                    }
                    if (screens.IsCompleted) await screens;
                    if (!media.IsCancellationRequested)
                    {
                        if (listening.IsCompleted) await listening;
                        if (sending.IsCompleted) await sending;
                        // Local takeover wins even if execution and a server
                        // receipt both become ready in this same dispatcher tick.
                        if (onset.IsCompleted)
                        {
                            await onset;
                            onset = mic.NextOnset(media);
                            // A late local onset within confirmed speech cannot own
                            // the next request. For an idle first turn keep only
                            // the local focus snapshot until MOSS reports speech.
                            if (mic.ClaimOnset())
                            {
                                if (hearing) mic.ForgetStart();
                                else if (active != null || displayed || completed || authorized || calls.Pending != null)
                                    await Begin(true);
                            }
                        }
                    }
                    if (packet.IsCompleted)
                    {
                        var next = await packet;
                        packet = null;
                        if (single && next.Name is ("input.speech.stopped" or "input.transcript.done"))
                            capture.Cancel();
                        await Handle(next);
                    }
                    if (active?.IsCompleted == true) await ReportResult();
                }
                return (proposed,applied);
            }
            finally
            {
                scope.Cancel();
                action?.Cancel();
                input.Caption?.Invoke(null);
                input.SpokenRequest?.Invoke(null);
                input.Interrupt();
                foreach (var pending in new Task?[]{active,listening,sending,screens,onset,skip,packet})
                {
                    if (pending == null) continue;
                    try { await pending; } catch (Exception) when (scope.IsCancellationRequested) { }
                }
                action?.Dispose();
            }
        }

        void RetireInference()
        {
            if (!awaitingTicket) return;
            awaitingTicket = false;
            drainBeforeSpeech = !ambiguous && authorized ? run : null;
            ambiguous = true;
        }

        void DiscardProposal(MossEvent e)
        {
            var ticket = calls.Discard(e.Data);
            // A single fully validated ticket for the abandoned inference can
            // be drained ONLY while idle, before the next utterance starts.
            // A voice reply ending, a duplicate or an arbitrary ID cannot
            // establish ownership. Never run the discarded proposal.
            if (drainBeforeSpeech != null && !hearing && !authorized &&
                ticket is { Revision:1, HashVerified:true } &&
                MossCalls.Agrees(e.Data,"run_id",drainBeforeSpeech) &&
                MatchesLiveMode(ticket))
            {
                drainBeforeSpeech = null;
                ambiguous = false;
            }
            Trace("unbound proposal ignored");
        }

        async Task SkipTurn()
        {
            bool pendingStart = mic.ForgetStart();
            if (hearing)
                skippedInput = localOnly ? SkippedInput.AwaitingCompletion : SkippedInput.ServerStarted;
            else if (pendingStart)
            {
                // F8 can beat both the server start and the local onset
                // notification, even while the worker is reading focus.
                skippedInput = SkippedInput.AwaitingCompletion;
                ambiguous = true;
            }
            if (turn != null) retiredTurns.Add(turn);
            await StopAction(false);
            hearing = false;
            input.Update(VoicePhase.Interrupted,"本轮已取消，仍在听");
        }

        async Task StopAction(bool remote)
        {
            var old = current;
            var pending = calls.Pending;
            ++epoch;
            action?.Cancel();
            calls.Clear();
            if (old != null) calls.Retire(old.Id);
            RetireInference();
            if (run != null) rejectedRuns.Add(run);
            if (startedRun != null) rejectedRuns.Add(startedRun);
            startedRun = run = singleAnswer = null;
            authorized = completed = displayed = false;
            input.Caption?.Invoke(null);
            input.SpokenRequest?.Invoke(null);
            input.Interrupt();
            if (old != null || pending != null) Trace("interrupted");
            Outcome? stopped = null;
            if (active != null)
            {
                try { stopped = await active; }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { stopped = Outcome.Stopped; }
                active = null;
            }
            action?.Dispose();
            action = null;
            current = null;
            var cancel = old ?? pending;
            // A local executor that has already stopped can report its
            // actual final state. An explicit server revocation instead
            // invalidates the call and forbids returning a late result.
            if (stopped == Outcome.Unverified)
                input.Status("部分操作可能已发出，请核对窗口后再继续");
            if (!remote && old != null && stopped != null)
                await Receipt(old.Id,stopped.Value);
            else if (!remote && cancel?.TaskId != null)
            {
                await owner.Send(new {action="session.tool_task.cancel",task_id=cancel.TaskId,
                    expected_revision=cancel.Revision},ct);
                Trace("cancel sent");
            }
        }

        async Task Begin(bool local)
        {
            if (hearing) return;
            // MOSS provides no audio_start_ms to identify one of several
            // onsets. Never retarget an ambiguous or expired local start.
            var start = mic.TakeStart(null, requireSingle:input.CaptureUtteranceStart != null);
            // completed tracks the transcript, including after an acknowledged
            // edit or an arrow. Only unfinished work is a cancellation.
            bool interrupted = active != null || completed && awaitingTicket || calls.Pending != null;
            await StopAction(false);
            if (turn != null) retiredTurns.Add(turn);
            turn = final = null;
            drainBeforeSpeech = null;
            if (start.Skipped)
            {
                skippedInput = local ? SkippedInput.AwaitingCompletion : SkippedInput.ServerStarted;
                ambiguous = true;
                input.Update(VoicePhase.Interrupted);
                input.Status("无法确认说话时的窗口，请重新说一次");
                return;
            }
            awaitingTicket = true;
            hearing = true;
            localOnly = local;
            (start.Apply ?? input.UtteranceStarted)?.Invoke();
            if (interrupted) input.Update(VoicePhase.Interrupted,"听到新声音，已暂停旧操作");
            else input.Update(VoicePhase.Hearing,"听到了 · 正在收音");
            Trace(local ? "local onset" : "speech started");
        }

        async Task Caption(MossEvent e,bool done)
        {
            if (skippedInput != SkippedInput.None) return;
            var id = e.Field("turn");
            if (!MossCalls.Identifier(id)) { if (done) Trace("missing turn"); return; }
            if (retiredTurns.Contains(id!) || id == turn && completed) return;
            if (!hearing) await Begin(false);
            if (!hearing || turn != null && turn != id) return;
            localOnly = false;
            turn = id;
            var text = e.Field("text");
            string? valid = DesktopCommand.Literal(text,256) ? text!.Trim() : null;
            if (valid != null && !captionSeen) { captionSeen = true; Trace("first caption"); }
            var stable = e.Field("stable_text");
            if (!stableSeen && !string.IsNullOrWhiteSpace(stable)) { stableSeen = true; Trace("first stable caption"); }
            // MOSS sends the whole evolving transcript, never append stable_text.
            input.Caption?.Invoke(valid);
            if (!done) return;
            if (!single && !chart)
            {
                var unfinished = SpeechCue.IncompleteCorrection(valid);
                if (unfinished || SpeechCue.Withdraw(valid))
                {
                    await SkipTurn();
                    if (unfinished) input.Status("已暂停，请重新说完整指令");
                    return;
                }
            }
            final = valid;
            input.CaptionCommitted?.Invoke();
            hearing = false;
            completed = true;
            input.InputCommitted?.Invoke();
            input.SpokenRequest?.Invoke(final);
            input.Update(VoicePhase.Thinking,"正在理解这句话…");
            Trace("transcript ready");
        }

        void Bind()
        {
            // run_id links a completed utterance to a non-backchannel response.
            // Tool response_id is a different namespace, validated by MossCalls.
            authorized = completed && final != null && run != null && run == startedRun &&
                !rejectedRuns.Contains(run) && !hearing && current == null && hasImage;
            if (authorized) Trace("user response bound");
        }

        async Task Handle(MossEvent e)
        {
            var rid = e.Field("run_id");
            switch (e.Name)
            {
                case "session.closed": throw new EndOfStreamException("MOSS session ended");
                case "input.speech.started":
                    if (skippedInput == SkippedInput.AwaitingCompletion)
                    {
                        input.Status("已跳过这次语音，请重新说");
                        break;
                    }
                    skippedInput = SkippedInput.None;
                    localOnly = false;
                    await Begin(false);
                    break;
                case "input.speech.stopped":
                    if (hearing) input.Update(VoicePhase.Thinking,single ? "已停止收音，正在理解这句话…" : "正在理解这句话…");
                    Trace("speech stopped");
                    break;
                case "input.transcript.updated": await Caption(e,false); break;
                case "input.transcript.done": await Caption(e,true); break;
                case "input.transcript.revised":
                    if (turn == null || e.Field("turn") != turn || e.Field("text") == final) break;
                    await StopAction(false);
                    retiredTurns.Add(turn);
                    hearing = false;
                    input.Update(VoicePhase.Listening);
                    input.Status("识别结果已修订，旧计划已停止。请再说一次");
                    Trace("transcript revised");
                    finished = single;
                    break;
                case "input.completed":
                    if (e.Field("turn") is { } retired && retiredTurns.Contains(retired))
                    {
                        if (skippedInput == SkippedInput.ServerStarted && turn == retired)
                            skippedInput = SkippedInput.None;
                        if (MossCalls.Identifier(rid)) rejectedRuns.Add(rid!);
                        break;
                    }
                    if (skippedInput != SkippedInput.None)
                    {
                        // Keep both identities retired. A duplicated final
                        // transcript and an explicit run_id can arrive later.
                        var skipped = e.Field("turn");
                        if (MossCalls.Identifier(rid)) rejectedRuns.Add(rid!);
                        if (!MossCalls.Identifier(skipped)) break;
                        retiredTurns.Add(skipped!);
                        skippedInput = SkippedInput.None;
                        localOnly = false;
                        break;
                    }
                    if (e.Field("outcome") == "no_response")
                    {
                        Trace("no response");
                        if (turn != null && turn != e.Field("turn") || run != null || startedRun != null) break;
                        // A genuine no-response has no associated inference.
                        awaitingTicket = false;
                        mic.ForgetStart();
                        await StopAction(false);
                        hearing = false;
                        input.Update(VoicePhase.Listening,"正在听");
                        finished = single;
                        break;
                    }
                    Trace("input completed");
                    if (e.Field("outcome") != "response" || !completed || turn == null || e.Field("turn") != turn ||
                        !MossCalls.Identifier(rid) || run != null || rejectedRuns.Contains(rid!)) break;
                    run = rid;
                    Bind();
                    break;
                case "response.created":
                    if (!MossCalls.Identifier(rid) || rejectedRuns.Contains(rid!) || !seenRuns.Add(rid!)) break;
                    if (e.Field("kind") != "speech" || e.Field("client_event_id") is {Length:>0})
                    {
                        Trace("non-user response");
                        rejectedRuns.Add(rid!);
                        break;
                    }
                    Trace("response started");
                    if (!completed || startedRun != null || current != null)
                    {
                        rejectedRuns.Add(rid!);
                        if (startedRun != null && current == null)
                        {
                            rejectedRuns.Add(startedRun);
                            calls.Clear();
                            authorized = false;
                            Trace("too many unresolved responses");
                        }
                        break;
                    }
                    startedRun = rid;
                    Bind();
                    break;
                case "response.audio.started":
                    if (rid != null && (rid == run || rid == startedRun)) Trace("reply audio announced");
                    break;
                case "response.function_call_arguments.done":
                    Trace("tool proposal received");
                    if (current != null && calls.Pending != null)
                    {
                        if (e.Field("call_id") == current.Id || e.Field("response_id") == current.ResponseId ||
                            current.TaskId != null && e.Field("task_id") == current.TaskId)
                        {
                            calls.Announce(e.Data);
                            if (calls.Pending != current || !MossCalls.Agrees(e.Data,"run_id",run)) await Conflict();
                        }
                        else calls.Discard(e.Data);
                        break;
                    }
                    if (!authorized || current != null || !hasImage || e.Data.ValueKind != JsonValueKind.Object ||
                        !MossCalls.Agrees(e.Data,"run_id",run) ||
                        e.Field("task_id") is { } taskId && calls.Pending?.TaskId != taskId &&
                            MossCalls.Number(e.Data,"revision") != 1)
                    {
                        DiscardProposal(e);
                        break;
                    }
                    if (rid == null && ambiguous)
                    {
                        calls.Discard(e.Data);
                        input.Caption?.Invoke(null);
                        input.Update(VoicePhase.Listening);
                        input.Status("两次指令无法区分，已跳过操作。请关闭再打开 Voice。");
                        Trace("overlapping unbound proposal ignored");
                        break;
                    }
                    Trace(e.Field("response_id") == run ? "tool response carries run identity" : "different tool response namespace");
                    Trace(e.Field("run_id") == run ? "explicit run binding" : "missing explicit run binding");
                    if (e.Field("task_id") == null) Trace("tool without task");
                    calls.Announce(e.Data);
                    Trace(calls.Pending == null ? "tool announcement rejected" : "tool announcement accepted");
                    // MOSS-Live may emit only the complete, versioned async
                    // function event. A later optional summary can invalidate
                    // the pending review, never invoke the same plan twice.
                    if (calls.Pending is { TaskId: not null } ticket)
                    {
                        Trace(ticket.HashVerified == true ? "async digest verified" : "no async digest");
                        if (ticket.HashVerified == true || guidance)
                        {
                            Trace("async ticket verified");
                            await Submit(ticket);
                        }
                    }
                    break;
                case "response.done":
                    if (current != null && calls.Pending != null && e.Data.TryGetProperty("response",out var recap) &&
                        Str(recap,"id") == current.ResponseId)
                    {
                        if (!MossCalls.Agrees(e.Data,"run_id",run) || calls.Finish(e.Data) == null) await Conflict();
                        else Trace("tool pair verified");
                        break;
                    }
                    if (!authorized || e.Data.ValueKind != JsonValueKind.Object || !MossCalls.Agrees(e.Data,"run_id",run))
                    {
                        // Reserve ignored summary IDs as well as announcements.
                        if (calls.Pending == null) calls.Finish(e.Data);
                        Trace("unbound tool summary");
                        break;
                    }
                    var call = calls.Finish(e.Data);
                    if (call == null) { Trace("tool pair rejected"); break; }
                    Trace("tool pair verified");
                    Trace(call.HashVerified == true ? "async digest verified" : "no async digest");
                    await Submit(call);
                    break;
                case "response.function_call.cancel_requested":
                    if (current?.MatchesCancellation(e.Data) == true || calls.Pending?.MatchesCancellation(e.Data) == true)
                    {
                        Trace("cancel received");
                        await StopAction(true);
                        input.Update(VoicePhase.Interrupted);
                        finished = single;
                    }
                    else calls.Discard(e.Data);
                    break;
                case "session.tool_task.updated":
                    var task = current ?? calls.Pending;
                    if (task?.TaskId == null || task.TaskId != e.Field("task_id")) break;
                    if (!e.Data.TryGetProperty("revision",out var version) || version.ValueKind != JsonValueKind.Number ||
                        !version.TryGetInt32(out var rev) || rev > task.Revision ||
                        rev == task.Revision && e.Field("state") is "cancelled" or "canceled" or "failed" or "expired")
                    {
                        Trace("cancel received");
                        await StopAction(true);
                        input.Update(VoicePhase.Interrupted);
                        finished = single;
                    }
                    break;
                case "response.interrupted":
                    Trace("reply interrupted");
                    // An async task is distinct from the spoken acknowledgement.
                    if (rid != null && (rid == run || rid == startedRun) && current == null)
                    {
                        await StopAction(true);
                        input.Update(VoicePhase.Listening);
                        finished = single;
                    }
                    break;
                case "output.transcript.done":
                    Trace("spoken reply");
                    if (rid == run && authorized && current == null && calls.Pending == null &&
                        e.Field("text") is { } answer && DesktopCommand.Literal(answer,256))
                    {
                        if (!single) input.Status("MOSS · " + answer);
                        else if (!chart) singleAnswer = answer;
                    }
                    break;
                case "response.ended":
                    Trace(EndStatus(e));
                    if (rid == null || rid != run && rid != startedRun || current != null) break;
                    RetireInference();
                    // Spoken prose is display-only, even when it resembles tool JSON.
                    if (single && !chart && authorized && calls.Pending == null &&
                        e.Field("status") == "completed" && singleAnswer != null)
                        proposed = new DesktopPlan([new(DesktopAction.Explain,singleAnswer)]) as T;
                    rejectedRuns.Add(rid);
                    authorized = false;
                    calls.Clear();
                    input.Caption?.Invoke(null);
                    input.Update(VoicePhase.Listening);
                    finished = single;
                    break;
                case "conversation.item.created":
                    if (e.Data.TryGetProperty("item",out var item) && Str(item,"type") == "function_call_output" &&
                        Str(item,"call_id") is { } id && receipts.Remove(id))
                    {
                        Trace("receipt confirmed");
                        // The Windows overlay already shows the verified result.
                        // No unsolicited continuation or synthetic playback receipt.
                        finished = single;
                    }
                    break;
            }
        }

        async Task Conflict()
        {
            Trace("tool pair rejected");
            await StopAction(true);
            input.Update(VoicePhase.Interrupted);
            input.Status("操作信息有冲突，本轮已停止。请核对窗口");
            finished = single;
        }

        // A synchronous call has no task ticket. It can be submitted only by
        // the response.done path after MossCalls.Finish matched both packets.
        bool MatchesLiveMode(MossCall call) => owner.Study.Sync
            ? call is { TaskId: null, Mode: null or "sync" }
            : call.TaskId != null && call.Mode == (guidance ? "async_query" : "async_effect");

        async Task Submit(MossCall call)
        {
            awaitingTicket = false;
            authorized = false;
            if (run != null) rejectedRuns.Add(run);
            if (current != null || !completed || hearing || !input.CanShare()) return;
            current = call;
            activeEpoch = epoch;
            proposed = chart ? QwenTurn.Decode(call.Arguments) as T :
                DesktopPlan.DecodeForSession(call.Arguments,guidance) as T;
            if (proposed is DesktopPlan plan)
            {
                foreach (var step in plan.Steps) Trace($"proposal step {step.Action}");
            }
            if (proposed == null || guidance && proposed is not DesktopPlan {ReadOnly:true} ||
                !single && !MatchesLiveMode(call))
            {
                proposed = null;
                Trace("invalid proposal or mode");
                input.Status("没有收到有效步骤，未执行");
                if (execute == null) { finished = true; return; }
                active = Task.FromResult(Outcome.Rejected);
                await ReportResult();
                return;
            }
            if (execute == null) { finished = true; return; }
            ct.ThrowIfCancellationRequested();
            input.Update(VoicePhase.Reviewing);
            action = CancellationTokenSource.CreateLinkedTokenSource(ct);
            active = execute(proposed,action.Token);
        }

        async Task ReportResult()
        {
            var result = await active!;
            active = null;
            action?.Dispose();
            action = null;
            if (current == null || activeEpoch != epoch) return;
            ct.ThrowIfCancellationRequested();
            var id = current.Id;
            calls.Retire(id);
            current = null;
            applied = result;
            displayed = result == Outcome.Pointed;
            input.Update(VoicePhase.Listening);
            input.Caption?.Invoke(null);
            await Receipt(id,result);
        }

        async Task Receipt(string id,Outcome result)
        {
            await owner.Send(new { action="conversation.item.create", item=new {
                type="function_call_output",call_id=id,output=JsonSerializer.Serialize(new { outcome=result.ToString() })
            } },ct);
            receipts.Add(id,result);
            Trace("receipt sent");
            Trace($"receipt outcome {result}");
        }
    }

    void Report(string message) => trace?.Invoke(message);
}
