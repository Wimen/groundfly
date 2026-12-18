using System.Text.Json;
using static Groundfly.Core.RealtimeResponse;

namespace Groundfly.Core;

public sealed partial class QwenTurn
{
    public Task ConverseAsync(LiveCapture input, Func<Goal, CancellationToken, Task<Outcome>> execute, CancellationToken ct) =>
        new LiveConversation<Goal>(wire, input, Config, ChartTool, Decode, execute).RunAsync(ct);
}

// One reader owns the protocol state. A local tool can be waiting for a
// preview or confirmation while the reader continues accepting interruptions.
internal sealed class LiveConversation<T>(
    IRealtimeWire wire, LiveCapture input, object config, string tool, Func<string, T?> decode,
    Func<T, CancellationToken, Task<Outcome>> execute, Action<TargetHint?>? showHint = null,
    Action<DraftHint?>? showDraft = null) where T : class
{
    enum Awaiting { Nothing, Proposal, Summary, Obsolete }

    readonly HashSet<string> inputs = [], responses = [], calls = [];
    string? speaking, skipped, interruptedResponse;
    string? captionItem, reviewItem;
    Awaiting awaiting;
    int unbound;
    Task? drainDeadline;
    RealtimeResponse? response;
    // The two tools share one provider session. A proposed action on a
    // speech turn can only earn a rejection, never a desktop dispatch.
    RealtimeResponse? misroutedPlan;
    ProposalHint? hint;
    DraftStream? draft;
    readonly HashSet<string> draftCalls = [];
    bool summary, allowSummary, replacing;
    CancellationTokenSource? action;
    Task<Outcome>? running;
    string? callId;
    DesktopProgress? progress;
    LiveIntent? sealedIntent;
    bool hasPreview, drawingOnly;
    TaskVoice? voice;
    QwenTrackPlanner? trackTask;
    bool SamePeer => input.TaskOnTracks && wire is IQwenLiveConnection && typeof(T)==typeof(DesktopPlan);
    bool IdleResponse() => speaking==null && response==null && awaiting==Awaiting.Nothing && unbound==0;
    long? taskSpeechStart, speechEndSample;
    bool? imageAtStop;
    Task? taskRun;
    bool endedByVoice;
    volatile bool unsafeReturn;
    TaskCompletionSource? controlReady;
    Action? renewListening;

    internal async Task RunAsync(CancellationToken stop)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        session.CancelAfter(TimeSpan.FromSeconds(60));
        var ct = session.Token;
        var window=SamePeer && (input.ListeningWindow!=null || input.ReturnToListening!=null)
            ? new ListeningWindow(Environment.TickCount64) : null;
        void Renew(bool returning)
        {
            ct.ThrowIfCancellationRequested();
            long now=Environment.TickCount64;
            var remaining=returning ? window!.AfterTask(now) : window!.OnSpeech(now);
            if (remaining==TimeSpan.Zero)
            {
                session.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            session.CancelAfter(remaining);
            input.ListeningWindow?.Invoke(remaining);
        }
        if (window!=null) renewListening=()=>Renew(false);
        using var media = new LiveMedia(wire,input,desktop:typeof(T)==typeof(DesktopPlan));
        Task? audio = null, listening = null, screens = null, skip = null;
        Task<bool>? onset = null;
        Task<string>? packet = null;
        Exception? failure = null;
        try
        {
            await ConfigureAsync(media, ct);
            input.Update(VoicePhase.Starting, "正在听 · 可随时改口，Esc 停止");
            audio = media.AudioAsync(ct);
            listening = media.ListenAsync(ct);
            screens = media.ScreensAsync(ct);
            onset = media.NextOnset(ct);
            skip = input.WaitForSkip(ct);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                packet ??= wire.ReceiveAsync(ct);
                // The microphone may already have cancelled the edit before
                // this reader sees the onset. Let the onset own its receipt.
                var pending = drainDeadline ?? (action?.IsCancellationRequested == true ? null : running) ?? taskRun;
                if (pending == null) await Task.WhenAny(listening, audio, screens, onset, skip, packet);
                else await Task.WhenAny(listening, audio, screens, onset, skip, packet, pending);
                ct.ThrowIfCancellationRequested();
                if (taskRun?.IsCompleted==true)
                {
                    await taskRun;
                    if (!SamePeer || input.ReturnToListening==null || voice==null || trackTask==null ||
                        !await RestoreAsync(voice,trackTask,input.ReturnToListening)) return;
                    taskRun=null;
                    controlReady=null;
                    voice=null;
                    trackTask=null;
                    summary=allowSummary=replacing=false;
                    sealedIntent=null;
                    taskSpeechStart=speechEndSample=null;
                    imageAtStop=null;
                    reviewItem=null;
                    media.AcceptScreens();
                    Renew(true);
                    input.Update(VoicePhase.Listening);
                    continue;
                }
                if (listening.IsCompleted) await listening;
                if (audio.IsCompleted) await audio;
                if (screens.IsCompleted) await screens;
                if (!input.CanShare()) throw new InvalidOperationException("Capture ended");
                if (drainDeadline?.IsCompleted == true) break;
                if (skip.IsCompleted)
                {
                    await skip;
                    skip = input.WaitForSkip(ct);
                    media.SkipStart();
                    await SkipTurnAsync(media, ct);
                    if (endedByVoice) return;
                }
                // A new utterance takes priority over a tool finishing in the same tick.
                if (onset.IsCompleted)
                {
                    await onset;
                    onset = media.NextOnset(ct);
                    bool fresh = media.ClaimOnset();
                    if (fresh && speaking == null && (running != null || hasPreview || response != null ||
                        awaiting == Awaiting.Proposal || media.Playback && awaiting == Awaiting.Summary))
                    {
                        // Continuing after a completed guide removes its marker.
                        // It does not cancel any pending desktop operation.
                        var clearingGuide = hasPreview && running == null && awaiting != Awaiting.Proposal &&
                            (response == null || summary);
                        await InterruptAsync(media, ct, newSpeech:true, silence:true);
                        if (endedByVoice) return;
                        if (!clearingGuide) input.Update(VoicePhase.Interrupted, "听到新声音，已暂停旧操作");
                    }
                    else if (fresh && speaking == null && voice == null)
                    {
                        // The event stream may be idle while the device still
                        // plays the end of an explanation. Cut that tail too.
                        await media.SilenceAsync(ct);
                    }
                }
                if (packet.IsCompleted)
                {
                    using var message = JsonDocument.Parse(await packet);
                    packet = null;
                    if (!await HandleAsync(message.RootElement, media, ct)) break;
                }
                if (endedByVoice) return;
                if (running?.IsCompleted == true && action?.IsCancellationRequested != true)
                {
                    if (input.TaskVoice is { Active:true } && voice == null)
                    {
                        if (SamePeer) await media.SilenceAsync(ct);
                        else await media.SuspendVideoAsync();
                    }
                    var result=await FinishActionAsync(media,false,ct);
                    if (input.TaskVoice is { Active:true } bridge && voice==null)
                    {
                        if (result!=Outcome.Done || typeof(T)!=typeof(DesktopPlan) || awaiting!=Awaiting.Nothing)
                            throw new InvalidOperationException("Incomplete task invitation");
                        voice=bridge;
                        session.CancelAfter(TimeSpan.FromSeconds(Collaboration.Seconds+8));
                        controlReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
                        await media.SendAsync(QwenTurn.Packet("session.update","session",trackTask?.Configuration ?? TaskVoice.Configuration),ct);
                        taskRun=StartTaskAsync(bridge,controlReady.Task,ct);
                    }
                }
            }
            // A passive bar can close before the explanation is painted.
            // Tell its owner to retain a local retry hint without forwarding
            // arbitrary model text or a transcript to the dock.
            ct.ThrowIfCancellationRequested();
            input.Update(VoicePhase.RestartRequired);
            input.Status("未能区分语音请求，已停止共享。请重新开启语音再试。");

            // Keep the one outstanding read. Only passive receipt notices
            // may cross the update. A competing input or response closes this
            // session instead of being reinterpreted under a broader tool set.
            async Task<bool> RestoreAsync(TaskVoice owner,QwenTrackPlanner planner,Func<bool> restore)
            {
                bool Clear() => !ct.IsCancellationRequested && !unsafeReturn && !endedByVoice &&
                    planner.CanReturn && IdleResponse() && interruptedResponse==null && drainDeadline==null &&
                    running==null && action==null && callId==null && !hasPreview &&
                    !skip.IsCompleted && !onset.IsCompleted && !listening.IsCompleted && !audio.IsCompleted &&
                    !screens.IsCompleted && media.Quiet && input.CanShare() && window!.CanReturn(Environment.TickCount64);
                if (!Clear()) return false;
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(6));
                var original=JsonSerializer.SerializeToElement(config);
                var update=new
                {
                    modalities=original.GetProperty("modalities"),
                    instructions=original.GetProperty("instructions"),
                    tools=original.GetProperty("tools")
                };
                bool sent=false;
                try
                {
                    while (Clear())
                    {
                        limit.Token.ThrowIfCancellationRequested();
                        packet??=wire.ReceiveAsync(ct);
                        if (!sent && !packet.IsCompleted)
                        {
                            await media.SendAsync(QwenTurn.Packet("session.update","session",update),limit.Token);
                            sent=true;
                        }
                        await Task.WhenAny(packet,skip,onset,listening,audio,screens).WaitAsync(limit.Token);
                        if (!Clear()) return false;
                        using var message=JsonDocument.Parse(await packet);
                        packet=null;
                        var e=message.RootElement;
                        switch (Str(e,"type"))
                        {
                            case "error": throw ProviderErrors.Reject(e);
                            case "rate_limits.updated": continue;
                            case "conversation.item.created" when e.TryGetProperty("item",out var item) &&
                                Str(item,"type")=="function_call_output" && calls.Contains(Id(item,"call_id")):
                                continue;
                            case "session.updated" when sent:
                                if (e.TryGetProperty("session",out var ack) && (ack.ValueKind!=JsonValueKind.Object ||
                                    ack.TryGetProperty("instructions",out var text) && !JsonElement.DeepEquals(text,update.instructions) ||
                                    ack.TryGetProperty("tools",out var tools) && !JsonElement.DeepEquals(tools,update.tools) ||
                                    ack.TryGetProperty("modalities",out var modes) && !JsonElement.DeepEquals(modes,update.modalities)))
                                    return false;
                                return !limit.IsCancellationRequested && Clear() && restore() && Clear() && media.Rearm(owner,planner);
                            default: return false;
                        }
                    }
                }
                catch (OperationCanceledException) when (limit.IsCancellationRequested && !ct.IsCancellationRequested) { }
                return false;
            }
        }
        catch (Exception error)
        {
            failure = error;
            throw;
        }
        finally
        {
            session.Cancel();
            var detach = media.SuspendVideoAsync();
            action?.Cancel();
            RetireHint();
            input.Caption?.Invoke(null);
            input.SpokenRequest?.Invoke(null);
            if (voice==null) input.Interrupt();
            // Join every producer before disposing the socket and mic. Preserve
            // the error from the event loop rather than a secondary cancellation.
            foreach (var task in new Task?[] { running, listening, audio, screens, onset, skip, packet, taskRun })
            {
                if (task == null) continue;
                try { await task; } catch (Exception) when (ct.IsCancellationRequested) { }
            }
            await media.ReleasePreview();
            action?.Dispose();
            try { await detach; }
            catch (Exception) when (failure != null) { /* Preserve the original transport failure. */ }
        }
    }

    static async Task StartTaskAsync(TaskVoice bridge,Task ready,CancellationToken ct)
    {
        await ready.WaitAsync(TimeSpan.FromSeconds(6),ct);
        ct.ThrowIfCancellationRequested();
        bridge.Control.TrackPlanner?.Start();
        await bridge.RunAsync(ct);
    }

    async Task ConfigureAsync(LiveMedia media, CancellationToken ct)
    {
        bool configured = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var message = JsonDocument.Parse(await wire.ReceiveAsync(ct));
            switch (Str(message.RootElement, "type"))
            {
                case "session.created" when !configured:
                    await media.SendAsync(QwenTurn.Packet("session.update", "session", config), ct);
                    configured = true;
                    break;
                case "session.updated" when configured:
                    return;
                case "error":
                    throw ProviderErrors.Reject(message.RootElement);
            }
        }
    }

    async Task SkipTurnAsync(LiveMedia media, CancellationToken ct)
    {
        if (voice!=null) unsafeReturn=true;
        skipped = speaking;
        replacing = false;
        reviewItem = null;
        input.SpokenRequest?.Invoke(null);
        await InterruptAsync(media,ct,silence:true);
        input.Update(VoicePhase.Interrupted,"本轮已取消，仍在听");
    }

    async Task InterruptAsync(LiveMedia media, CancellationToken ct, bool newSpeech = false, bool silence = false)
    {
        action?.Cancel();
        RetireHint();
        ClearCaption();
        if (voice==null) input.Interrupt();
        hasPreview = false;
        if (response != null && !summary) interruptedResponse = response.Id;
        response = null;
        misroutedPlan = null;
        // Only a response.created supplies the server's response ID. If it is
        // still in flight we must consume it before binding a later response.
        if (awaiting != Awaiting.Nothing) awaiting = Awaiting.Obsolete;
        // The peer handles server speech_started at the data channel. A
        // second mute for that event could silence the new, valid reply.
        if (silence && voice == null) await media.SilenceAsync(ct);
        if (running != null)
        {
            var prior = await FinishActionAsync(media, true, ct);
            // The local onset can precede the server speech event. Do not
            // reset this on a second notification for the same utterance.
            replacing = newSpeech && prior == Outcome.Stopped;
        }
    }

    async Task<Outcome> FinishActionAsync(LiveMedia media, bool interrupted, CancellationToken ct)
    {
        Outcome result;
        try { result = await running!; }
        catch (OperationCanceledException) when (interrupted && !ct.IsCancellationRequested) { result = Outcome.Stopped; }
        running = null;
        var status = progress?.Close(result,interrupted);
        progress = null;
        if (status is { Uncertain:true }) result = Outcome.Unverified;
        RetireHint();
        input.Update(VoicePhase.Listening);
        await media.ReleasePreview();
        action!.Dispose();
        action = null;
        ct.ThrowIfCancellationRequested();
        hasPreview = !interrupted && result == Outcome.Pointed;
        // Approval can finish just before an interruption wins the event
        // loop. Neither role can claim that utterance. Retire the invitation
        // instead of leaving the microphone active with no task planner.
        if (interrupted && SamePeer && input.TaskVoice is {Active:true})
        {
            result=Outcome.Stopped;
            endedByVoice=true;
        }
        // A completed drawing change has its own visible answer. As with
        // verified edits, leave the next response slot free for new speech.
        // Ordinary guides still get their spoken-request explanation.
        // A failed edit must not produce a spoken success summary.
        bool localResult = !interrupted &&
            (input.CompleteEditsLocally && (result == Outcome.Done || drawingOnly && result == Outcome.Pointed) ||
             (status != null || media.Playback) && result is not (Outcome.Done or Outcome.Pointed or Outcome.Stopped));
        drawingOnly = false;
        if (!interrupted && result==Outcome.Done && SamePeer && input.TaskVoice is {Active:true} active)
        {
            // Return this invitation with the first fresh observation. The
            // next tool remains on this peer throughout the entire task.
            active.Control.TrackPlanner=trackTask=new(active.Goal,active.Control,media,callId!,IdleResponse,
                ()=>!unsafeReturn && !endedByVoice && interruptedResponse==null && drainDeadline==null);
            callId=null;
            return result;
        }
        await media.SendAsync(QwenTurn.Receipt(callId!, result, localResult, status), ct);
        callId = null;
        // Never ask for a summary of an interrupted turn while speech is in progress.
        if (interrupted || result == Outcome.Stopped) return result;
        // A conversational summary must not override a local warning about
        // a failed, stale or unverified action.
        if (localResult)
        {
            // Keep the conversation history accurate via the receipt above.
            // Leave the next response slot free for the next VAD commit.
            input.ReplyCompleted?.Invoke(QwenReply.LocalReceipt);
            return result;
        }
        allowSummary = result == Outcome.Pointed || result == Outcome.Done;
        awaiting = Awaiting.Summary;
        await media.SendAsync(QwenTurn.Packet("response.create"), ct);
        return result;
    }

    void ReportUsage(JsonElement end)
    {
        if (end.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object &&
            usage.TryGetProperty("total_tokens", out var count) && count.ValueKind == JsonValueKind.Number &&
            count.TryGetInt32(out var tokens) && tokens > 0) input.Usage?.Invoke(tokens);
    }

    static string Id(JsonElement element, string field) =>
        Str(element, field) is { Length: > 0 and <= 256 } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new InvalidDataException("Missing event identifier");

    // Qwen can acknowledge VAD through the created conversation item.
    // Only an audio-only user item for this exact stopped speech can stand
    // in for the commit. A stop, transcript or unbound response cannot.
    bool MatchesStoppedAudio(JsonElement e)
    {
        if (wire is not IQwenLiveConnection || speaking==null || imageAtStop==null ||
            !e.TryGetProperty("item",out var item) || Str(item,"id")!=speaking ||
            Str(item,"type")!="message" || Str(item,"role")!="user" ||
            item.TryGetProperty("status",out _) && Str(item,"status")!="completed") return false;
        return item.TryGetProperty("content",out var parts) && parts.ValueKind==JsonValueKind.Array &&
            parts.GetArrayLength()==1 && Str(parts[0],"type")=="input_audio";
    }

    void RetireHint()
    {
        draft?.Clear();
        draft = null;
        hint?.Clear();
        hint = null;
    }

    void ClearCaption()
    {
        if (captionItem != null) input.Caption?.Invoke(null);
        captionItem = null;
    }

    void SealIntent()
    {
        input.InputCommitted?.Invoke();
        sealedIntent = input.CurrentIntent?.Invoke();
    }

    // False ends this share when replies can no longer be attributed safely.
    async Task<bool> HandleAsync(JsonElement e, LiveMedia media, CancellationToken ct)
    {
        switch (Str(e, "type"))
        {
            case "error":
            case "input_image_buffer.rejected":
                throw ProviderErrors.Reject(e);
            case "session.updated" when voice!=null:
                if (controlReady?.TrySetResult()!=true) unsafeReturn=true;
                break;
            case "input_audio_buffer.speech_started":
                var speech = Id(e, "item_id");
                if (!inputs.Add(speech)) break;
                // A second start before the first commit would overwrite its
                // owner. A late response.created has no audio item ID.
                if (speaking != null) return false;
                long? startMs = e.TryGetProperty("audio_start_ms",out var start) && start.ValueKind == JsonValueKind.Number &&
                    start.TryGetInt32(out int ms) && ms >= 0 ? ms : null;
                var local = media.TakeStart(startMs);
                if (local.Ambiguous) return false;
                await InterruptAsync(media, ct, newSpeech:true);
                if (endedByVoice) break;
                interruptedResponse = null;
                input.SpokenRequest?.Invoke(null);
                speaking = speech;
                speechEndSample = null;
                imageAtStop = null;
                sealedIntent = null;
                if (local.Skipped)
                {
                    voice?.Control.AwaitControl();
                    skipped = speech;
                    reviewItem = null;
                    break;
                }
                if (voice!=null)
                {
                    taskSpeechStart=startMs;
                    voice.SpeechStarted(local.Apply);
                    reviewItem=null;
                    break;
                }
                renewListening?.Invoke();
                reviewItem = speech;
                (local.Apply ?? input.UtteranceStarted)?.Invoke();
                captionItem = speech;
                media.AcceptScreens(newUtterance: true);
                input.Update(VoicePhase.Hearing, "听到了 · 正在收音");
                break;
            case "conversation.item.input_audio_transcription.delta":
            case "conversation.item.input_audio_transcription.completed":
                if (reviewItem == null || Str(e,"item_id") != reviewItem) break;
                if (Str(e,"type") == "conversation.item.input_audio_transcription.completed")
                {
                    var final = Str(e, "transcript");
                    reviewItem = null;
                    // Use only an already enabled transcript of this utterance.
                    // A delayed final cannot undo a dispatched change or silence the next request.
                    if (typeof(T) == typeof(DesktopPlan) && input.Caption != null &&
                        (speaking != null || awaiting == Awaiting.Proposal || (response != null && !summary) || running != null))
                    {
                        var unfinished = SpeechCue.IncompleteCorrection(final);
                        if (unfinished || SpeechCue.Withdraw(final))
                        {
                            await SkipTurnAsync(media,ct);
                            if (unfinished) input.Status("已暂停，请重新说完整指令");
                            break;
                        }
                    }
                    var words = DesktopCommand.Literal(final, 256) ? final!.Trim() : null;
                    input.SpokenRequest?.Invoke(words);
                    if (captionItem == null && input.Caption != null &&
                        (awaiting == Awaiting.Proposal || response != null && !summary))
                        input.CaptionCorrected?.Invoke(words);
                    else if (captionItem != null) input.Caption?.Invoke(words);
                    break;
                }
                if (input.Caption == null || captionItem == null || Str(e, "item_id") != captionItem) break;
                // Qwen sends a complete stable prefix and a revisable suffix, not
                // append-only chunks. Never pass either to the tool dispatcher.
                var heard = (Str(e,"text") ?? "") + Str(e,"stash");
                input.Caption(DesktopCommand.Literal(heard, 256) ? heard!.Trim() : null);
                break;
            case "conversation.item.input_audio_transcription.failed":
                if (reviewItem != null && Str(e, "item_id") == reviewItem)
                {
                    reviewItem = null;
                    input.SpokenRequest?.Invoke(null);
                    if (captionItem != null) ClearCaption();
                }
                break;
            case "input_audio_buffer.speech_stopped":
                if (speaking != skipped && Str(e, "item_id") == speaking && imageAtStop == null)
                {
                    // Freeze the exact frame before displaying Thinking. A
                    // later upload cannot authorize this earlier utterance.
                    imageAtStop = media.EndSpeech();
                    if (voice == null && awaiting == Awaiting.Nothing) SealIntent();
                    if (voice!=null && taskSpeechStart is { } first &&
                        e.TryGetProperty("audio_end_ms",out var last) && last.ValueKind==JsonValueKind.Number &&
                        last.TryGetInt32(out int endMs))
                        media.TakeContinuation(first,endMs)?.Invoke();
                    taskSpeechStart=null;
                    if (voice == null && typeof(T) == typeof(DesktopPlan))
                    {
                        // Provider time is in milliseconds from this connection.
                        // Without a usable timestamp the local capture clock
                        // still protects corrections arriving before commit.
                        var captured = media.Captured;
                        speechEndSample ??= e.TryGetProperty("audio_end_ms", out var endTime) &&
                            endTime.ValueKind == JsonValueKind.Number && endTime.TryGetInt32(out int endOffset) &&
                            endOffset > 0 && endOffset <= captured / 16 ? endOffset * 16L : captured;
                    }
                    input.Update(VoicePhase.Thinking, "正在理解这句话…");
                }
                break;
            case "conversation.item.created" when MatchesStoppedAudio(e):
            case "input_audio_buffer.committed":
                var committed = Str(e,"type")=="conversation.item.created"
                    ? Id(e.GetProperty("item"),"id") : Id(e,"item_id");
                // Repeated commits for retired turns are harmless. A commit
                // with no start can have a future reply we cannot account for.
                if (committed != speaking) return inputs.Contains(committed);
                // A response ID carries no originating audio item ID. Once two
                // starts are outstanding, neither arrival order is trustworthy.
                // Retire both IDs, or close the session if one never arrives.
                // A VAD commit before a requested continuation has an ID
                // gives two possible owners. Neither is safe to execute.
                if (trackTask?.Unbound==true) return false;
                if (speaking!=skipped && voice==null) renewListening?.Invoke();
                bool overlap = awaiting != Awaiting.Nothing;
                bool blind = typeof(T) == typeof(DesktopPlan) && !(imageAtStop ?? media.EndSpeech());
                bool corrected = media.NewAudioBuffer(speaking != skipped ? speechEndSample : null);
                if (overlap || blind || corrected || speaking == skipped)
                {
                    // A data-channel commit can reopen a playback slot even
                    // after an earlier F8. Retire sound with the invalid turn.
                    if (voice == null) await media.SilenceAsync(ct);
                    if (overlap)
                    {
                        unbound = unbound == 0 ? 2 : unbound + 1;
                        drainDeadline ??= Task.Delay(TimeSpan.FromSeconds(2),ct);
                        input.Update(VoicePhase.Interrupted);
                        input.Status("语音回复重叠，已跳过操作，请稍候。");
                    }
                    else if (corrected)
                    {
                        input.Interrupt();
                        input.Update(VoicePhase.Interrupted, "听到新声音，上一条已撤下");
                    }
                    else if (blind && speaking != skipped)
                    {
                        input.Update(VoicePhase.Listening);
                        input.Status("刚才还没看到画面，未执行操作。请稍后再说一次。");
                    }
                    ClearCaption();
                    reviewItem = null;
                    replacing = false;
                    input.SpokenRequest?.Invoke(null);
                    awaiting = Awaiting.Obsolete;
                }
                else
                {
                    if (captionItem != null && input.CaptionCommitted != null)
                    {
                        input.CaptionCommitted();
                        captionItem = null;
                    }
                    else ClearCaption();
                    // Some providers send a commit without a stop event.
                    if (voice == null && imageAtStop == null) SealIntent();
                    awaiting = Awaiting.Proposal;
                }
                skipped = speaking = null;
                break;
            case "response.created":
                var id = Id(e.GetProperty("response"), "id");
                if (!responses.Add(id))
                {
                    if (voice!=null) unsafeReturn=true;
                    break;
                }
                if (trackTask?.Unbound==true)
                {
                    if (awaiting!=Awaiting.Nothing || !trackTask.Begin(id)) return false;
                    break;
                }
                // A provider response without either input acknowledgement
                // has no owner. Retire it as a unit, including late commits.
                // Do not strand the UI in Thinking until the idle timeout.
                if (wire is IQwenLiveConnection && speaking!=null && awaiting==Awaiting.Nothing &&
                    response==null && unbound==0)
                {
                    bool retry=skipped!=speaking;
                    await InterruptAsync(media,ct,silence:true);
                    media.NewAudioBuffer(speechEndSample);
                    if (!media.GateDesktop) media.AcceptScreens();
                    interruptedResponse=id;
                    skipped=speaking=reviewItem=null;
                    imageAtStop=null;
                    speechEndSample=taskSpeechStart=null;
                    sealedIntent=null;
                    replacing=false;
                    input.SpokenRequest?.Invoke(null);
                    input.Update(VoicePhase.Listening);
                    if (retry)
                    {
                        input.Status("这次语音未确认，未执行。请再说一次。");
                        if (voice==null) input.ReplyCompleted?.Invoke(QwenReply.Invalid);
                    }
                    break;
                }
                if (voice!=null && awaiting==Awaiting.Nothing) unsafeReturn=true;
                if (unbound != 0)
                {
                    if (--unbound != 0) break;
                    drainDeadline = null;
                    if (speaking == null)
                    {
                        input.Update(VoicePhase.Listening);
                        input.Status("已跳过重叠的语音，请重新说一次。");
                    }
                }
                if (awaiting is Awaiting.Proposal or Awaiting.Summary)
                {
                    // Only a new, bound utterance may carry an answer. A
                    // visual continuation still accepts just the plan tool.
                    response = new RealtimeResponse(id, voice!=null ? TaskVoice.Tool : tool,
                        trackTask!=null && voice!=null && awaiting==Awaiting.Proposal ? TaskVoice.AnswerTool : null);
                    misroutedPlan = trackTask!=null && voice!=null && awaiting==Awaiting.Proposal
                        ? new RealtimeResponse(id,QwenTurn.PlanTool) : null;
                    draft?.Clear();
                    draft = null;
                    summary = awaiting == Awaiting.Summary;
                    if (voice==null && !summary && showHint != null) hint = new(tool,showHint);
                    if (voice==null && !summary && showDraft != null)
                        draft = new(id,tool,showDraft,call=>!calls.Contains(call) && draftCalls.Add(call));
                }
                else if (awaiting == Awaiting.Obsolete && speaking == null) interruptedResponse = id;
                awaiting = Awaiting.Nothing;
                break;
            case "response.output_item.added":
            case "response.output_item.done":
            case "response.text.delta":
            case "response.text.done":
            case "response.function_call_arguments.delta":
                if (trackTask!=null && (response==null || Str(e,"response_id")!=response.Id))
                {
                    if (!trackTask.ObservePartial(e)) unsafeReturn=true;
                    break;
                }
                if (Str(e,"type")=="response.function_call_arguments.delta" &&
                    response != null && Str(e,"response_id") == response.Id)
                {
                    hint?.Append(e);
                    draft?.Append(e);
                }
                break;
            case "response.function_call_arguments.done":
                if (trackTask?.Record(e)==true) break;
                if (response != null && !summary && Str(e, "response_id") == response.Id)
                {
                    misroutedPlan?.Record(e);
                    if (response.Record(e))
                    {
                        hint?.Complete(e);
                        draft?.Complete(e);
                    }
                    else RetireHint();
                }
                else if (voice!=null) unsafeReturn=true;
                break;
            case "response.done":
                var end = e.GetProperty("response");
                // F8 or local noise can retire an in-flight proposal without
                // another server speech event. End its image pause only once
                // that exact reply drains. Never process its text or tools.
                if (interruptedResponse != null && Str(end,"id") == interruptedResponse)
                {
                    interruptedResponse = null;
                    if (speaking == null && response == null && awaiting == Awaiting.Nothing)
                        media.AcceptScreens();
                    break;
                }
                if (trackTask?.Finish(end,calls)==true)
                {
                    ReportUsage(end);
                    break;
                }
                if (response == null || Str(end, "id") != response.Id)
                {
                    if (voice!=null) unsafeReturn=true;
                    break;
                }
                ReportUsage(end);
                var completed = response;
                var wrongTool = misroutedPlan;
                misroutedPlan = null;
                // The real proposal, caption and execution paths own the
                // display from now on. No draft grants action authority.
                draft?.Clear();
                draft = null;
                var replacement = replacing && !summary;
                if (!summary)
                {
                    media.AcceptScreens();
                    replacing = false;
                }
                response = null;
                if (voice!=null)
                {
                    // Pair the final call to this utterance with the same strict
                    // response/argument checks used for desktop proposals.
                    var directive=completed.Finish(end);
                    if (directive!=null && completed.CallId is { } idForTask && calls.Add(idForTask))
                    {
                        var state=voice.Apply(directive,idForTask,completed.MatchedTool==TaskVoice.AnswerTool);
                        if (state=="stopped") { endedByVoice=true; break; }
                        // The planner owns this call until a fresh observation
                        // or a settled end-of-task receipt. Never answer twice.
                        if (trackTask!=null && state is ("resumed" or "revised" or "paused" or "answered" or "ending")) break;
                        await media.SendAsync(QwenTurn.Receipt(idForTask,
                            state=="ignored" ? Outcome.Rejected : Outcome.Done,true),ct);
                    }
                    else if (trackTask!=null && voice.MissingDirective() &&
                        wrongTool?.Finish(end)!=null && wrongTool.CallId is { } rejected && calls.Add(rejected))
                    {
                        // Match both the argument packet and final output. A
                        // rejection supplies no observation or response.create.
                        await media.SendAsync(QwenTurn.Receipt(rejected,Outcome.Rejected,true),ct);
                    }
                    break;
                }
                if (summary || IsTextOnly(end))
                {
                    if (!IsTextOnly(end)) throw new InvalidDataException("Unexpected continuation");
                    RetireHint();
                    if (!summary) input.Caption?.Invoke(null);
                    input.Update(VoicePhase.Listening);
                    var text = Reply(end, media.Playback);
                    // Reply text is for display. Only a tool result can confirm an action.
                    if (text != null && (!summary || allowSummary)) input.Status(text);
                    else if (replacement) input.Status("上一条已停，没收到新操作，请再说一次");
                    else if (!summary) input.Status("没有明确操作，请继续说");
                    input.ReplyCompleted?.Invoke(summary ? QwenReply.Summary :
                        text == null ? QwenReply.Empty : QwenReply.Explanation);
                    break;
                }
                var args = completed.Finish(end);
                if (args == null || completed.CallId == null || !calls.Add(completed.CallId) ||
                    decode(args) is not { } command || running != null)
                {
                    RetireHint();
                    input.Caption?.Invoke(null);
                    input.Update(VoicePhase.Listening);
                    input.Status(replacement ? "上一条已停，新指令未生效，请再说一次" : "指令无效或已过期，未执行");
                    input.ReplyCompleted?.Invoke(QwenReply.Invalid);
                    break;
                }
                ct.ThrowIfCancellationRequested();
                action = CancellationTokenSource.CreateLinkedTokenSource(ct);
                callId = completed.CallId;
                input.Update(VoicePhase.Reviewing);
                drawingOnly = command is DesktopPlan { Steps: [{ DrawsOnly:true }] };
                bool retired = false;
                if (command is DesktopPlan { ReadOnly:false } plan &&
                    plan.Steps is not [{ Action:DesktopAction.Collaborate or DesktopAction.TextSize }])
                {
                    if (input.CurrentIntent != null)
                    {
                        // Never bind the previous proposal to a replacement
                        // intent or its newer frame, even on the same surface.
                        if (sealedIntent != null && ReferenceEquals(sealedIntent,input.CurrentIntent()))
                            progress = sealedIntent.Track(plan);
                        retired = progress == null;
                        progress ??= new DesktopProgress(plan);
                    }
                    media.ArmPreview(action);
                }
                try { running = retired || action.IsCancellationRequested ? Task.FromResult(Outcome.Stopped) : execute(command, action.Token); }
                catch (OperationCanceledException) when (action.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    running = Task.FromResult(Outcome.Stopped);
                }
                input.ReplyCompleted?.Invoke(QwenReply.Proposal);
                break;
        }
        return true;
    }

    internal static string? Reply(JsonElement end, bool playback = false)
    {
        foreach (var message in end.GetProperty("output").EnumerateArray())
        {
            if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) continue;
            foreach (var part in content.EnumerateArray())
            {
                // Only the final, matching response can supply a caption.
                // Audio deltas and transcript events never enter the tool path.
                string? text = Str(part, "type") switch
                {
                    "text" => Str(part, "text"),
                    "audio" when playback && Str(message,"role") is (null or "assistant") &&
                        Str(message,"status") is (null or "completed") => Str(part,"transcript"),
                    _ => null
                };
                if (text is not { Length: > 0 }) continue;
                var display = string.Concat(text.Where(c => !char.IsControl(c)).Take(180)).Trim();
                if (display.Length != 0) return display;
            }
        }
        return null;
    }
}
