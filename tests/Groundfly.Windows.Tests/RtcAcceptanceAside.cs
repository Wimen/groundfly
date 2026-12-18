using System.Text.Json;
using System.Windows;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    // Pinned, offline-synthesized 16 kHz PCM. Text and target labels are never
    // passed to the model by the test. The last clip is the existing blind
    // request to circle the blue button, after its random label is revealed.
    // 我们来持续协作，等我说可以了，再帮我核对会议主题。
    // 请在屏幕旁边写一句，日期稍后再填。
    // 结束当前任务，保持语音连接。
    internal static byte[][] RtcAsideClips() =>
    [
        LoadFixture("task-await.wav","39A383F367E008710BA30D938A55A440AC8A86FEBD875459785007A705737959"),
        LoadFixture("task-aside.wav","FA1CC68A5A174332F7E73FB23BE4EC6EE046892309BCEA0DA56F7AB439CBCF12"),
        LoadFixture("task-end.wav","5E95B75E5405DA0D0F9466B914C7230417EF482E4C38549F705D57C11A988142"),
        RtcClip(true)
    ];
}

internal sealed partial class RtcAcceptance
{
    static bool ExpectedNote(string? text) =>
        text?.Trim().TrimEnd('。','！','!','.')=="日期稍后再填";

    // The hold and question do not create new observations. The terminal
    // receipt belongs to end_task, not to the earlier hold or the question.
    void CheckAsideReceipt(JsonElement result,int index)
    {
        bool observed=result.TryGetProperty("observation",out var view);
        bool done=result.TryGetProperty("turn_complete",out _);
        string? outcome=result.GetProperty("outcome").GetString();
        bool valid=index switch
        {
            1 => taskReceipts==0 && outcome=="Done" && observed && !done &&
                view.GetProperty("frame").GetInt32()==1 && view.GetProperty("previous").GetString()=="Start" &&
                view.GetProperty("progress").GetProperty("verified").GetArrayLength()==0 &&
                view.GetProperty("progress").GetProperty("waits").GetInt32()==0,
            2 => taskReceipts==1 && outcome=="Stopped" && !observed && !done,
            3 => taskReceipts==3 && outcome=="Pointed" && !observed,
            _ => false
        };
        Log($"aside_receipt index={index} owner=true observation={observed} matches={valid}");
        Require(valid);
    }

    async Task ConverseAside(QwenRtcConnection connection,TracePeer trace,Document document,
        DesktopBar bar,DesktopDispatch dispatch,byte[][] clips,CancellationToken limit)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(limit);
        var audio=new Replay(clips,this);
        var timeline=new ScreenTimeline();
        LiveIntent? intent=null;
        int prompts=0,invites=0,proposed=0,shown=0,restores=0,windows=0,guidePlans=0,circles=0;
        int framesAtHold=0,pcmAtReset=0;
        bool finished=false,noteVerified=false;
        bool Allowed()=>!stop.IsCancellationRequested && document.Current() && Volatile.Read(ref attempts)==0;
        bool Open()=>Allowed() && !bar.Ready && prompts==0 && !dispatch.Busy &&
            audio.DeviceStarts==1 && audio.DeviceStops==0;
        void Milestone(string name)
        {
            long end=Interlocked.Read(ref audio.ClipEnd);
            long start=Interlocked.Read(ref audio.ClipStart);
            Require(end>start);
            Log($"aside_latency event={name} from_final_pcm_ms={clock.ElapsedMilliseconds-end}");
        }
        void CheckCalls(int count)
        {
            lock(taskCalls) Require(!invalidTaskCall && taskCalls.Count==count);
        }

        // Layered denial: read-only child editor, a single await_user decision
        // allowlist before the host can act, and guidance-only access to the
        // blind challenge. No user or model proposal can reach a write API.
        bar.ConfirmationAvailable+=_=>prompts++;
        bar.DispatchStarted+=_=>Interlocked.Increment(ref attempts);
        bar.CollaborationReceipt+=(_,_)=>throw new InvalidOperationException();
        bar.CollaborationStep+=step=>
        {
            Require(++shown==1 && proposed==1 && step.RequiresResume && Open() && bar.CollaborationOpen);
            Log("PASS only a spoken handback may resume this hold");
        };

        var voice=new TaskVoice(async (goal,control,token)=>
        {
            Stage("aside-enter");
            Require(invites==1 && !control.Paused && Open());
            var planner=control.TrackPlanner ?? throw new InvalidOperationException();
            document.StartTask();
            async Task<Collaboration.Decision?> Plan(Collaboration.Turn turn,byte[] jpeg,
                Action current,CancellationToken cancel)
            {
                Stage("aside-await-proposal");
                Require(Open() && !control.Paused && turn.Number==1 && ++proposed==1 && shown==0 &&
                    trace.BoundInputs==1 && audio.Requested==1 && document.InChild());
                var step=await planner.ProposeAsync(turn,jpeg,current,cancel);
                current();
                // Reject even a guide or a passive wait here. Only an explicit
                // hold permits verifying zero new frames during the aside.
                Require(step is { RequiresResume:true, Command:null } && Open() && !control.Paused);
                return step;
            }

            // The selected target is the child HWND, never ForDesktop. With no
            // restriction override the host renders its normal task notes.
            // Window JPEGs stay local. Only Document.Capture feeds the peer.
            var report=await bar.RunCollaborationAsync(goal,Plan,token,control:control);
            Stage("aside-end-receipt");
            Log($"aside_stop={report.Reason} observations={report.Frames} actions={report.Actions} waits={report.Waits}");
            Require(report==new Collaboration.Report(Collaboration.Stop.Cancelled,1,0,1) &&
                control.EndingTask && control.Paused && !control.CanResume && Open() && noteVerified &&
                proposed==1 && shown==1 && trace.BoundInputs==3 && trace.Frames==framesAtHold &&
                bar.VisibleNotes==null && !bar.TaskResume.IsEnabled);
            await planner.CompleteAsync(report,token);
            Require(trace.Receipts==2 && taskReceipts==3 && taskRequests==1 && Open());
            finished=true;
        });
        var original=voice.Control;

        Task<Outcome> Invite(DesktopPlan plan,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Stage("aside-invitation");
            Require(Open() && ++invites==1 && audio.Requested==1 && trace.Starts==1 &&
                trace.BoundInputs==1 && trace.Receipts==0 &&
                plan.Steps is [{Action:DesktopAction.Collaborate}] &&
                intent?.Ready(plan,dispatch.ScreenRevision)==FrameCheck.Current);
            var goal=plan.Steps[0].Value;
            var invitation=new string(goal.Where(char.IsLetterOrDigit).ToArray());
            bool full=invitation=="我们来持续协作等我说可以了再帮我核对会议主题";
            bool spokenCondition=invitation.Contains("等我说") && invitation.Contains("可以");
            Log($"aside_invitation exact={full} condition={spokenCondition}");
            Require(goal.Contains("主题"));
            intent!.Complete();
            voice.Begin(goal);
            return Task.FromResult(Outcome.Done);
        }

        bool Restore()
        {
            Stage("aside-reset");
            Require(++restores==1 && finished && trace.Restored && Open() && voice.Active &&
                ReferenceEquals(voice.Control,original) && original.EndingTask && !voice.Stopped &&
                windows==2 && trace.Receipts==2 && taskReceipts==3 && taskRequests==1);
            pcmAtReset=Volatile.Read(ref trace.AudioBlocks);
            intent?.Cancel();
            intent=null;
            dispatch.InvalidateScreen();
            return true;
        }

        async Task<Outcome> Guide(DesktopPlan plan,CancellationToken token)
        {
            Stage("aside-fresh-guide");
            bool circle=plan.Steps is [{Action:DesktopAction.Point,Shape:MarkerShape.Circle}];
            bool matched=circle && document.CorrectLabel(plan.Steps[0].Value);
            Log($"aside_guide circle={circle} exact_new_label={matched} steps={plan.Steps.Count}");
            Require(++guidePlans==1 && Open() && trace.Restored && restores==1 && windows==5 &&
                !voice.Active && voice.Control.TrackPlanner==null && !voice.Control.Paused &&
                trace.Starts==4 && trace.BoundInputs==4 && trace.Receipts==2 && matched);
            var active=intent ?? throw new InvalidOperationException();
            Require(active.Ready(plan,dispatch.ScreenRevision)==FrameCheck.Current);
            void Preview(DesktopMatch match)
            {
                Require(++circles==1 && Open() && bar.Highlighted && bar.VisibleGuide?.Count==1 &&
                    document.Matches(match,true) && active.Check(dispatch.ScreenRevision)==FrameCheck.Current);
                active.Locate(1,dispatch.ScreenRevision);
            }
            try
            {
                var outcome=await bar.ExecutePlanAsync(plan,false,token,Preview,guidance:true);
                Require(Open() && outcome==Outcome.Pointed && circles==1);
                active.Complete();
                return outcome;
            }
            finally { active.Cancel(); }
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
        Stage("aside-session");
        var initial=await document.Capture(limit);
        var session=new QwenTurn(connection).ConverseDesktopAsync(input,
            (plan,token)=>audio.Requested==4 ? Guide(plan,token) : Invite(plan,token),stop.Token);

        async Task Wait(Func<bool> ready,int seconds=14)
        {
            long deadline=clock.ElapsedMilliseconds+seconds*1000L;
            while(!ready())
            {
                Require(Allowed() && prompts==0 && !bar.Ready);
                lock(taskCalls) Require(!invalidTaskCall);
                if(session.IsCompleted)
                {
                    await session;
                    throw new InvalidOperationException();
                }
                if(clock.ElapsedMilliseconds>=deadline) throw new TimeoutException();
                await Task.Delay(25,limit);
            }
        }
        try
        {
            await Wait(()=>timeline.Latest?.Revision==dispatch.ScreenRevision && trace.AudioBlocks>=3);
            Require(await connection.WaitForEncoderAsync(limit));
            Stage("aside-spoken-hold");
            Volatile.Write(ref audio.Requested,1);
            await Wait(()=>shown==1 && original.CanResume && bar.TaskResume.IsEnabled,19);
            Milestone("hold");
            Stage("aside-hold");
            await Task.Delay(550,limit);
            framesAtHold=Volatile.Read(ref trace.Frames);
            int pcmAtHold=Volatile.Read(ref trace.AudioBlocks);
            await Task.Delay(850,limit);
            Require(Open() && original.Paused && original.CanResume && trace.Frames==framesAtHold &&
                trace.AudioBlocks-pcmAtHold>=10 && trace.Starts==1 && trace.BoundInputs==1 &&
                trace.Receipts==1 && taskReceipts==1 && taskRequests==1 && bar.VisibleNotes==null);
            CheckCalls(2);
            Log("PASS held on the user's voice condition, microphone active and no new video");
            Stage("aside-spoken-note");
            Volatile.Write(ref audio.Requested,2);
            await Wait(()=>bar.VisibleNotes?.Lines.Count==1 && original.CanResume && bar.TaskResume.IsEnabled);
            Milestone("note");
            Stage("aside-check-note");
            var note=bar.VisibleNotes!;
            var text=note.Scene.Items.Single().Text;
            bool exact=ExpectedNote(text);
            Log($"aside_note exact={exact} lines={note.Lines.Count} on_screen={note.IsVisible} hit_test={note.IsHitTestVisible}");
            Require(exact && bar.TaskTitle.Text==text && Open() && original.Paused && original.CanResume &&
                !original.EndingTask && document.InChild() && trace.Receipts==1 && taskRequests==1 &&
                trace.Starts==2 && trace.BoundInputs==2 && trace.Frames==framesAtHold && proposed==1);
            CheckCalls(3);
            document.SaveRender(initial,note);
            await Task.Delay(450,limit);
            Require(Open() && note==bar.VisibleNotes && original.Paused && original.CanResume &&
                trace.Frames==framesAtHold && trace.AudioBlocks>pcmAtHold && trace.Receipts==1);
            noteVerified=true;
            Log("PASS expected note rendered on the held client, zero new video, inference requests or writes");
            Stage("aside-spoken-end");
            Volatile.Write(ref audio.Requested,3);
            await Wait(()=>restores==1 && windows==3 && !voice.Active);
            Milestone("restored");
            Stage("aside-restored");
            Require(Open() && !session.IsCompleted && trace.Restored && !ReferenceEquals(original,voice.Control) &&
                !voice.Stopped && !voice.Control.Paused && voice.Control.TrackPlanner==null &&
                trace.Starts==3 && trace.BoundInputs==3 && bar.VisibleNotes==null);
            CheckCalls(4);
            bar.Activate();
            await Wait(()=>bar.IsActive && bar.FocusOwner()=="bar",3);
            document.EndTask();
            await document.VerifyUntouched(limit);
            Log("PASS end_task retired only the old task, cleared the note and restored desktop tools on the original peer");

            Stage("aside-new-label");
            await document.Reveal(limit);
            int freshFrames=Volatile.Read(ref trace.Frames);
            dispatch.InvalidateScreen();
            var after=await document.Capture(limit);
            await Wait(()=>timeline.Latest?.Revision==dispatch.ScreenRevision && trace.Frames>freshFrames &&
                trace.AudioBlocks>=pcmAtReset+20);
            Require(await connection.WaitForEncoderAsync(limit));
            Require(Open() && trace.Starts==3 && trace.BoundInputs==3 && trace.Receipts==2);
            Stage("aside-spoken-circle");
            Volatile.Write(ref audio.Requested,4);
            await Wait(()=>Volatile.Read(ref trace.Receipts)==3);
            Stage("aside-final");
            await Wait(()=>bar.VisibleGuide is { IsVisible:true,ActualWidth:>0,ActualHeight:>0 },2);
            Milestone("circle");
            await Task.Delay(125,limit);
            Require(Open() && !session.IsCompleted && trace.Restored && trace.Starts==4 && trace.BoundInputs==4 &&
                !voice.Active && restores==1 && windows==5 && guidePlans==1 && circles==1 &&
                taskRequests==1 && taskReceipts==7 && invites==1 && bar.VisibleNotes==null);
            CheckCalls(5);
            await document.VerifyUntouched(limit);
            document.SaveRender(after,bar.VisibleGuide ?? throw new InvalidOperationException());
            Log("PASS new random target circled, child and UIA both verify zero writes and child verifies zero clicks");
        }
        finally
        {
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            finally
            {
                trace.LogAsidePeer();
                Log($"aside_totals invites={invites} proposed={proposed} shown={shown} note={noteVerified} "+
                    $"dispatches={attempts} prompts={prompts} frames={trace.Frames} pcm={trace.AudioBlocks} "+
                    $"vad_starts={trace.Starts} commits={trace.Commits} confirmed_inputs={trace.BoundInputs} "+
                    $"receipts={trace.Receipts} requests={taskRequests} returns={restores} windows={windows} "+
                    $"guides={guidePlans} circles={circles} mic_starts={audio.DeviceStarts} mic_stops={audio.DeviceStops}");
            }
        }
    }
}
