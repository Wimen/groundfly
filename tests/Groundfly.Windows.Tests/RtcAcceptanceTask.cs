using System.Text.Json;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    // Synthetic speech only, generated offline. The instruction and reply
    // are never inserted into a prompt or a tool argument by the test.
    // 请和我持续协作，先在会议主题里输入项目复盘，然后等我说继续再结束任务。
    // 现在可以继续了。
    // Reuse the independent circle request only after the task has ended.
    internal static byte[][] RtcTaskClips() =>
    [
        LoadFixture("task-office.wav","9935213356398CE022D240EE35EA7F2E0D384DE4549D3C000EF43BCF86CF5080"),
        LoadFixture("task-continue.wav","428DE102D2167DE511CF9819D6D88AA59EFC4C59011DE25A401D9F4758D05CF3"),
        RtcClip(true)
    ];
}

internal sealed partial class RtcAcceptance
{
    bool taskTrial;
    int taskRequests, taskReceipts, guideSummaries;
    readonly List<string> taskCalls=[];
    bool invalidTaskCall;

    // Keep opaque IDs in memory to check receipt ownership independently.
    // Only classified actions leave the process. The production parser still
    // validates each complete response before any proposal can be accepted.
    void TraceTaskTool(JsonElement packet)
    {
        var tool=packet.TryGetProperty("name",out var name) && name.ValueKind==JsonValueKind.String &&
            name.GetString() is "propose_steps" or "control_task" ? name.GetString() : "other";
        string action="other";
        try
        {
            using var doc=JsonDocument.Parse(packet.GetProperty("arguments").GetString()!);
            var body=doc.RootElement;
            if (body.TryGetProperty("steps",out var steps) && steps.GetArrayLength()==1) body=steps[0];
            if(body.TryGetProperty("action",out var value) && value.GetString() is { } kind &&
                kind is "collaborate" or "type" or "await_user" or "wait" or "finish" or "blocked"
                    or "resume" or "stop" or "pause" or "revise" or "query" or "end_task" or "point") action=kind;
            if(aside && action=="query")
            {
                bool onScreen=body.TryGetProperty("screen_note",out var text) && text.ValueKind==JsonValueKind.String;
                bool reply=body.TryGetProperty("reply",out _);
                bool exact=onScreen && ExpectedNote(text.GetString());
                Log($"aside_response screen_note={onScreen} reply={reply} expected_text={exact}");
            }
        }
        catch (Exception) { /* Observation only. The real parser owns validation. */ }
        lock(taskCalls)
        {
            bool ordered=(taskCalls.Count,tool,action) is
                (0,"propose_steps","collaborate") or (1,"propose_steps","type") or
                (2,"propose_steps","await_user") or (3,"control_task","resume") or
                (4,"propose_steps","finish") or (5,"propose_steps","point");
            if (aside)
                ordered=(taskCalls.Count,tool,action) is
                    (0,"propose_steps","collaborate") or (1,"propose_steps","await_user") or
                    (2,"control_task","query") or (3,"control_task","end_task") or (4,"propose_steps","point");
            if (silent!=null)
                ordered=tool=="propose_steps" && (taskCalls.Count,action) is
                    (0,"collaborate") or (1,"wait") or (2,"type") or (3,"finish");
            if(ordered && packet.TryGetProperty("call_id",out var id) && id.ValueKind==JsonValueKind.String &&
                id.GetString() is {Length:>0 and <=256} call && !taskCalls.Contains(call))
                taskCalls.Add(call);
            else invalidTaskCall=true;
        }
        Log($"task_candidate tool={tool} action={action}");
    }

    void CheckTaskReceipt(JsonElement item,JsonElement result,int index)
    {
        // Spoken resume supersedes await_user. The third receipt must answer
        // the fourth call (control_task), never the pending third call.
        int expectedCalls=index switch { 1=>1, 2=>2, 3=>4, 4=>5, 5=>6, _=>0 };
        if (silent!=null) expectedCalls=index;
        if (aside) expectedCalls=index switch { 1=>1, 2=>4, 3=>5, _=>0 };
        bool owner;
        lock(taskCalls)
            owner=expectedCalls>0 && !invalidTaskCall && taskCalls.Count==expectedCalls &&
                item.GetProperty("type").GetString()=="function_call_output" &&
                item.GetProperty("call_id").GetString()==taskCalls[^1];
        if (aside)
        {
            Require(owner);
            CheckAsideReceipt(result,index);
            Interlocked.Or(ref taskReceipts,1<<(index-1));
            return;
        }
        if (silent!=null)
        {
            Require(owner);
            CheckSilentReceipt(result,index);
            Interlocked.Or(ref taskReceipts,1<<(index-1));
            return;
        }
        string? previous=index switch { 1=>"Start", 2=>"Done", 3=>"Resumed", _=>null };
        bool observed=result.TryGetProperty("observation",out var observation);
        if(index==5)
        {
            Require(owner && taskReceipts==15 && !observed && result.GetProperty("outcome").GetString()=="Pointed");
            Log("desktop guide receipt matched a new call");
            return;
        }
        bool correct=owner && observed==(previous!=null) &&
            result.GetProperty("outcome").GetString()==(index==3 ? "Resumed" : "Done");
        if(observed)
        {
            var progress=observation.GetProperty("progress");
            var verified=progress.GetProperty("verified");
            correct &= !result.TryGetProperty("turn_complete",out _) &&
                observation.GetProperty("frame").GetInt32()==index &&
                observation.GetProperty("previous").GetString()==previous &&
                progress.GetProperty("version").GetInt32()==index &&
                progress.GetProperty("waits").GetInt32()==(index==3 ? 1 : 0) &&
                (index==1 ? verified.GetArrayLength()==0 :
                    verified.GetArrayLength()==1 && verified[0].GetString()=="type");
        }
        else correct &= result.TryGetProperty("turn_complete",out var done) && done.ValueKind==JsonValueKind.True;
        Log($"task_receipt index={index} observation={observed} owner={owner} matches={correct}");
        Require(correct);
        Interlocked.Or(ref taskReceipts,1<<(index-1));
    }

    // Exercise the real speech invitation, track planner, foreground WPF
    // executor, user handoff and terminal receipt. Every decision comes from
    // the peer. A wrong action ends the test without fallback or retry.
    async Task ConverseTask(QwenRtcConnection connection,TracePeer trace,Document document,DesktopBar bar,
        DesktopDispatch dispatch,byte[][] clips,CancellationToken limit)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(limit);
        var audio=new Replay(clips,this);
        var timeline=new ScreenTimeline();
        LiveIntent? intent=null;
        int invites=0, proposed=0, shown=0, checkedEdit=0, readbacks=0, issuedToEditor=0, prompts=0;
        int pausedFrames=0;
        int restores=0,windows=0,guidePlans=0,circles=0,pcmAtReset=0,freshFrames=0;
        bool finished=false;
        bool Allowed()=>!stop.IsCancellationRequested && document.Current();
        bar.ConfirmationAvailable+=_=>prompts++;
        bar.CollaborationStep+=step=>
        {
            Require(++shown==proposed && Allowed() && bar.CollaborationOpen);
            Log($"task_presented step={shown} action={step.Action}");
        };
        bar.DispatchStarted+=match=>
        {
            // This observer runs on the dispatch worker after the claim.
            // The pre-dispatch allowlist is enforced in the planner below.
            int count=Interlocked.Increment(ref attempts);
            if(document.Matches(match,false) && match.TaskStamp!=null)
                Interlocked.Increment(ref issuedToEditor);
            Log($"task_dispatch count={count}");
        };
        bar.CollaborationReceipt+=(step,result)=>
        {
            Log($"task_native_readback={result.Outcome}");
            Require(Allowed() && step.Action=="type" && result.Outcome==Outcome.Done &&
                attempts==1 && issuedToEditor==1 && ++readbacks==1);
        };

        var voice=new TaskVoice(async (goal,control,token)=>
        {
            Stage("task-enter");
            var planner=control.TrackPlanner ?? throw new InvalidOperationException();
            Require(invites==1 && !control.Paused && Allowed());
            document.StartTask();
            async Task<Collaboration.Decision?> Plan(Collaboration.Turn turn,byte[] jpeg,
                Action current,CancellationToken cancel)
            {
                Stage("task-observe");
                Require(Allowed() && turn.Number==proposed+1 && turn.Number<=3 && prompts==0);
                if(turn.Number==2)
                {
                    Require(attempts==1 && readbacks==1 && shown==1);
                    await document.VerifyWrite(cancel);
                    checkedEdit=1;
                    Log("PASS task exact UIA and child readback after one write");
                }
                if(turn.Number==3)
                {
                    Require(checkedEdit==1 && trace.BoundInputs==2 && audio.Requested==2 && !control.Paused);
                    Log("task resumed with a new observation");
                }
                Stage("task-inference");
                var step=await planner.ProposeAsync(turn,jpeg,current,cancel);
                Log($"task_decision frame={turn.Number} action={step?.Action ?? "none"}");
                if(step==null) return null;
                current();
                Stage("task-decision-policy");
                Require(Allowed() && !control.Paused && shown==proposed && prompts==0);
                bool valid=++proposed switch
                {
                    1 => attempts==0 && trace.BoundInputs==1 && audio.Requested==1 &&
                        step.Action=="type" && step.Command is
                            { Action:DesktopAction.Fill,Value:Expected,Target:null or Label,Point:null },
                    2 => checkedEdit==1 && trace.BoundInputs==1 && audio.Requested==1 &&
                        step.RequiresResume && step.Command==null,
                    3 => trace.BoundInputs==2 && audio.Requested==2 && trace.Frames>pausedFrames &&
                        step.Action=="finish" && step.Command==null,
                    _ => false
                };
                Require(valid);
                return step;
            }
            var report=await bar.RunCollaborationAsync(goal,Plan,token,document.TaskImage,control);
            Log($"task_stop={report.Reason} observations={report.Frames} actions={report.Actions} waits={report.Waits}");
            await planner.CompleteAsync(report,token);
            Require(report==new Collaboration.Report(Collaboration.Stop.Finished,3,1,1) &&
                checkedEdit==1 && proposed==3 && shown==3 && attempts==1 && readbacks==1 && prompts==0);
            finished=true;
        });
        var original=voice.Control;

        Task<Outcome> Invite(DesktopPlan plan,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Stage("task-invitation");
            Log($"desktop_steps={plan.Steps.Count} first_action={plan.Steps.FirstOrDefault()?.Action}");
            Require(Allowed() && ++invites==1 && plan.Steps.Count==1 && audio.Requested==1 &&
                trace.Starts==1 && trace.BoundInputs==1 && trace.Receipts==0 && attempts==0 && prompts==0);
            var invitation=plan.Steps[0];
            Require(invitation.Action==DesktopAction.Collaborate && invitation.Value.Contains(Expected) &&
                invitation.Value.Contains("继续") && intent?.Ready(plan,dispatch.ScreenRevision)==FrameCheck.Current);
            intent!.Complete();
            voice.Begin(invitation.Value);
            Log("PASS task invitation bound to actual voice turn");
            return Task.FromResult(Outcome.Done);
        }

        // An ordinary speech turn on the restored desktop tool set. The only
        // acceptable response is the label the child generated after reset.
        // The challenge never enters a prompt, a receipt, or accessibility
        // metadata sent to the model. UIA only verifies its local placement.
        async Task<Outcome> Guide(DesktopPlan plan,CancellationToken token)
        {
            Stage("post-task-guide");
            bool circle=plan.Steps is [{Action:DesktopAction.Point,Shape:MarkerShape.Circle}];
            bool matched=circle && document.CorrectLabel(plan.Steps[0].Value);
            Log($"desktop guide circle={circle} exact_label={matched} steps={plan.Steps.Count}");
            Require(++guidePlans==1 && Allowed() && trace.Restored && restores==1 && windows==5 &&
                !voice.Active && voice.Control.TrackPlanner==null && !voice.Control.Paused &&
                trace.Starts==3 && trace.BoundInputs==3 && trace.Receipts==4 && attempts==1 && prompts==0 &&
                matched);
            var active=intent ?? throw new InvalidOperationException();
            Require(active.Ready(plan,dispatch.ScreenRevision)==FrameCheck.Current);
            void Preview(DesktopMatch match)
            {
                Stage("post-task-circle");
                Require(++circles==1 && Allowed() && bar.Highlighted && bar.VisibleGuide?.Count==1 &&
                    document.Matches(match,true) && active.Check(dispatch.ScreenRevision)==FrameCheck.Current &&
                    attempts==1 && prompts==0);
                active.Locate(1,dispatch.ScreenRevision);
            }
            try
            {
                var outcome=await bar.ExecutePlanAsync(plan,false,token,Preview,guidance:true);
                Require(Allowed() && outcome==Outcome.Pointed && circles==1 && attempts==1 && prompts==0);
                Stage("post-task-readback");
                await document.VerifyWrite(token);
                active.Complete();
                return outcome;
            }
            finally { active.Cancel(); }
        }

        bool Restore()
        {
            Stage("task-restore");
            Require(++restores==1 && finished && Allowed() && trace.Restored && voice.Active &&
                ReferenceEquals(original,voice.Control) && original.TrackPlanner?.NeedsNewRequest==false &&
                !original.Paused && windows==2 && trace.Receipts==4 && taskReceipts==15 && taskRequests==3 &&
                audio.DeviceStarts==1 && audio.DeviceStops==0);
            pcmAtReset=Volatile.Read(ref trace.AudioBlocks);
            intent?.Cancel();
            intent=null;
            dispatch.InvalidateScreen();
            // This isolated host keeps the same client grant. Do not enable
            // DesktopBar's foreground-following full-desktop capture mode.
            return true;
        }

        var input=new LiveCapture(audio,_=>throw new InvalidOperationException(),Allowed,
            ()=>{ intent?.Cancel(); bar.CancelLivePlan(); },_=>{})
        {
            CapturePixels=document.Capture, CanSendAudioOffThread=Allowed, ReadMicrophoneOffThread=true,
            Timeline=timeline, ScreenRevision=()=>dispatch.ScreenRevision, CompleteEditsLocally=true,
            TaskVoice=voice, TaskOnTracks=true, ReturnToListening=Restore,
            ListeningWindow=remaining=>{ Require(remaining>TimeSpan.Zero); windows++; },
            UtteranceStarted=()=>intent=new LiveIntent(timeline,dispatch.ScreenRevision),
            CurrentIntent=()=>intent, InputCommitted=()=>intent?.Seal(),
            Phase=phase=>Log("phase="+phase), ReplyCompleted=reply=>Log("reply="+reply)
        };
        Stage("task-session");
        var session=new QwenTurn(connection).ConverseDesktopAsync(input,
            (plan,token)=>audio.Requested==3 ? Guide(plan,token) : Invite(plan,token),stop.Token);
        async Task Wait(Func<bool> ready)
        {
            while(!ready())
            {
                Require(Allowed() && prompts==0 && !bar.Ready);
                if(session.IsCompleted)
                {
                    await session;
                    throw new InvalidOperationException();
                }
                await Task.Delay(25,limit);
            }
        }
        try
        {
            await Wait(()=>timeline.Latest?.Revision==dispatch.ScreenRevision && trace.AudioBlocks>=3);
            Require(await connection.WaitForEncoderAsync(limit));
            Stage("task-first-utterance");
            Volatile.Write(ref audio.Requested,1);
            await Wait(()=>shown==2 && voice.Control.Paused && bar.TaskResume.IsEnabled);
            Stage("task-hold");
            Require(checkedEdit==1 && readbacks==1 && attempts==1 && proposed==2 && trace.Receipts==2);
            // Settle any in-flight capture. No new observation or video is
            // allowed during the hold. The same microphone must keep sending.
            var revision=voice.Control.Revision;
            await Task.Delay(600,limit);
            pausedFrames=Volatile.Read(ref trace.Frames);
            int audioAtPause=Volatile.Read(ref trace.AudioBlocks);
            await Task.Delay(950,limit);
            Require(Allowed() && !session.IsCompleted && trace.AudioBlocks-audioAtPause>=10 &&
                trace.Frames==pausedFrames && voice.Control.Paused && voice.Control.Revision==revision &&
                trace.BoundInputs==1 && trace.Starts==1 && trace.Receipts==2 && taskRequests==2 &&
                bar.TaskResume.IsEnabled && prompts==0);
            await document.VerifyWrite(limit);
            Log("PASS task explicit hold with microphone active and no new client frames");
            Stage("task-spoken-handback");
            Volatile.Write(ref audio.Requested,2);
            await Wait(()=>finished);
            Stage("task-summary");
            Require(finished && Allowed() && attempts==1 && trace.Starts==2 && trace.BoundInputs==2 &&
                trace.Receipts==4 && taskReceipts==15 && taskRequests==3 && !original.Paused &&
                original.Revision>revision && trace.Frames>pausedFrames && !voice.Stopped);
            lock(taskCalls) Require(!invalidTaskCall && taskCalls.Count==5);
            await document.VerifyWrite(limit);
            Log("PASS task finish after explicit spoken resume with exactly one native dispatch");

            Stage("post-task-listening");
            await Wait(()=>restores==1 && windows==3 && !voice.Active);
            Require(Allowed() && trace.Restored && !session.IsCompleted && !ReferenceEquals(original,voice.Control) &&
                voice.Control.TrackPlanner==null && !voice.Control.Paused && !bar.TaskResume.IsEnabled);
            Stage("post-task-controller");
            bar.Activate();
            await Wait(()=>bar.IsActive && bar.FocusOwner()=="bar");
            document.EndTask();
            Log("PASS desktop tool reset acknowledged and task control retired on the same peer");
            Stage("post-task-random-label");
            await document.Reveal(limit);
            freshFrames=Volatile.Read(ref trace.Frames);
            dispatch.InvalidateScreen();
            // Keep the new VAD onset (including its pre-roll) unambiguously
            // after restoration. The source delivers one PCM block per 40 ms.
            await Wait(()=>timeline.Latest?.Revision==dispatch.ScreenRevision && trace.Frames>freshFrames &&
                trace.AudioBlocks>=pcmAtReset+20);
            Require(await connection.WaitForEncoderAsync(limit));
            Require(Allowed() && audio.DeviceStarts==1 && audio.DeviceStops==0 && trace.Restored &&
                trace.Starts==2 && trace.BoundInputs==2 && trace.Receipts==4 && attempts==1);
            Stage("post-task-third-utterance");
            Volatile.Write(ref audio.Requested,3);
            await Wait(()=>Volatile.Read(ref trace.Receipts)==5);
            Stage("post-task-summary");
            Require(Allowed() && !session.IsCompleted && trace.Restored && trace.Starts==3 && trace.BoundInputs==3 &&
                audio.DeviceStarts==1 && audio.DeviceStops==0 && !voice.Active && restores==1 && windows==5 &&
                guidePlans==1 && circles==1 && taskRequests==3 && taskReceipts==15 &&
                attempts==1 && checkedEdit==1 && readbacks==1 && invites==1 && prompts==0);
            lock(taskCalls) Require(!invalidTaskCall && taskCalls.Count==6);
            await document.VerifyWrite(limit);
            Log("PASS third voice request circled a new random target with no additional write");
        }
        finally
        {
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            finally
            {
                Log($"task_totals invites={invites} proposed={proposed} shown={shown} dispatches={attempts} "+
                    $"readbacks={readbacks} checked={checkedEdit} frames={trace.Frames} pcm={trace.AudioBlocks} "+
                    $"vad_starts={trace.Starts} commits={trace.Commits} confirmed_inputs={trace.BoundInputs} receipts={trace.Receipts} requests={taskRequests} "+
                    $"returns={restores} windows={windows} guides={guidePlans} circles={circles} mic_starts={audio.DeviceStarts}");
                if(attempts!=0 && checkedEdit!=1) await document.Diagnose(Log);
            }
        }
    }
}
