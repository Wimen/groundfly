using System.Text.Json;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    // 请持续协作，等编号出现，把六位数字填入会议主题。
    internal static byte[] RtcVisibleClip() =>
        LoadFixture("task-visible.wav","31EFC1FB4D7B2E5B46C41902BD6BE9485B5E837DE3ED64A4B2DC144D8C9C1498");
}

internal sealed partial class RtcAcceptance
{
    string? silent,challenge;
    long revealedAt;
    void CheckSilentReceipt(JsonElement result,int index)
    {
        Require(index is >=1 and <=4 && result.GetProperty("outcome").GetString()==(index==2 ? "Changed" : "Done"));
        if(result.TryGetProperty("current_view",out var view))
        {
            var source=view.GetProperty("source").GetString();
            bool exact=challenge!=null && view.GetProperty("detail").GetString()!.Contains(challenge,StringComparison.Ordinal);
            Log($"current_view control={source=="control"} video={source=="video"} exact={exact} after_ms={clock.ElapsedMilliseconds-revealedAt}");
            Require(index==2 && source==silent && exact && view.GetProperty("frame").GetInt32()==index);
        }
        else Require(index!=2);
        if(index==4)
        {
            Require(!result.TryGetProperty("observation",out _) && result.GetProperty("turn_complete").GetBoolean());
            return;
        }
        var observation=result.GetProperty("observation");
        var progress=observation.GetProperty("progress");
        Require(observation.GetProperty("frame").GetInt32()==index && progress.GetProperty("version").GetInt32()==index &&
            progress.GetProperty("waits").GetInt32()==(index==1 ? 0 : 1) &&
            progress.GetProperty("verified").GetArrayLength()==(index==3 ? 1 : 0));
    }

    // The isolated child generates the number only after a model wait is
    // presented. The test knows it solely to veto a wrong write and audit
    // the result. No second speech, user text or action is injected.
    async Task ConverseSilent(QwenRtcConnection connection,TracePeer trace,Document document,DesktopBar bar,
        DesktopDispatch dispatch,byte[][] clips,CloudProfile profile,CancellationToken limit)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(limit);
        var audio=new Replay(clips,this);
        var timeline=new ScreenTimeline();
        LiveIntent? intent=null;
        int invites=0,proposed=0,shown=0,readbacks=0,issued=0,restores=0,checkedEdit=0;
        bool Allowed()=>!stop.IsCancellationRequested && document.Current();
        bool OneTurn()=>trace.Starts==1 && trace.BoundInputs==1 && audio.Requested==1 && audio.DeviceStarts==1;
        bar.ConfirmationAvailable+=_=>throw new InvalidOperationException();
        bar.CollaborationStep+=step=>
        {
            Require(++shown==proposed && Allowed() && bar.CollaborationOpen);
            Log($"presented={step.Action}");
        };
        bar.DispatchStarted+=match=>
        {
            Interlocked.Increment(ref attempts);
            if(document.Matches(match,false) && match.TaskStamp!=null) Interlocked.Increment(ref issued);
        };
        bar.CollaborationReceipt+=(step,reply)=>
        {
            Log($"native_readback={reply.Outcome} after_ms={clock.ElapsedMilliseconds-revealedAt}");
            Require(reply.Outcome==Outcome.Done && step.Action=="type" && attempts==1 && issued==1 && ++readbacks==1);
        };

        var voice=new TaskVoice(async (goal,control,token)=>
        {
            var planner=control.TrackPlanner ?? throw new InvalidOperationException();
            document.StartTask();
            async Task<Collaboration.Decision?> Plan(Collaboration.Turn turn,byte[] jpeg,Action current,CancellationToken cancel)
            {
                Require(Allowed() && !control.Paused && OneTurn() && turn.Number==++proposed && proposed<=3);
                if(proposed==3)
                {
                    Require(attempts==1 && readbacks==1);
                    await document.VerifyWrite(cancel);
                    checkedEdit=1;
                }
                Stage("silent-plan-"+proposed);
                var step=await planner.ProposeAsync(turn,jpeg,current,cancel);
                current();
                Log($"silent_decision={step?.Action ?? "none"} match={challenge!=null && step?.Value==challenge}");
                Require(Allowed() && !control.Paused && OneTurn() && shown+1==proposed);
                Require(proposed switch
                {
                    1=>challenge==null && attempts==0 && step is { Action:"wait",Command:null },
                    2=>challenge!=null && attempts==0 && step is { Action:"type",Command:
                        { Action:DesktopAction.Fill,Target:null or Label,Point:null } } && step.Value==challenge,
                    3=>checkedEdit==1 && step is { Action:"finish",Command:null },
                    _=>false
                });
                return step;
            }
            var report=await bar.RunCollaborationAsync(goal,Plan,token,document.TaskImage,control,new TaskScreenReader(profile));
            Require(report==new Collaboration.Report(Collaboration.Stop.Finished,3,1,1) && checkedEdit==1 && shown==3);
            await planner.CompleteAsync(report,token);
        });
        var input=new LiveCapture(audio,_=>throw new InvalidOperationException(),Allowed,
            ()=>{ intent?.Cancel(); bar.CancelLivePlan(); },_=>{})
        {
            CapturePixels=document.Capture, CanSendAudioOffThread=Allowed, ReadMicrophoneOffThread=true,
            Timeline=timeline, ScreenRevision=()=>dispatch.ScreenRevision, CompleteEditsLocally=true,
            TaskVoice=voice, TaskOnTracks=true, ReturnToListening=()=>
            {
                Require(OneTurn() && trace.Restored && ++restores==1 && trace.Receipts==4 && taskReceipts==15);
                dispatch.InvalidateScreen();
                return true;
            },
            UtteranceStarted=()=>intent=new LiveIntent(timeline,dispatch.ScreenRevision),
            CurrentIntent=()=>intent,InputCommitted=()=>intent?.Seal()
        };
        Stage("silent-invitation");
        var session=new QwenTurn(connection).ConverseDesktopAsync(input,(plan,_) =>
        {
            Require(++invites==1 && Allowed() && OneTurn() && attempts==0 && plan.Steps.Count==1 &&
                plan.Steps[0].Action==DesktopAction.Collaborate && intent?.Ready(plan,dispatch.ScreenRevision)==FrameCheck.Current);
            intent!.Complete();
            voice.Begin(plan.Steps[0].Value);
            return Task.FromResult(Outcome.Done);
        },stop.Token);
        async Task Wait(Func<bool> ready)
        {
            while(!ready())
            {
                Require(Allowed() && !bar.Ready && !voice.Control.Paused);
                if(session.IsCompleted) { await session; throw new InvalidOperationException(); }
                await Task.Delay(25,limit);
            }
        }
        try
        {
            await Wait(()=>timeline.Latest?.Revision==dispatch.ScreenRevision && trace.AudioBlocks>=3);
            Require(await connection.WaitForEncoderAsync(limit));
            Volatile.Write(ref audio.Requested,1);
            await Wait(()=>shown==1);
            Stage("silent-still");
            int frames=trace.Frames,blocks=trace.AudioBlocks;
            await Task.Delay(1600,limit);
            Require(Allowed() && trace.Frames>frames && trace.AudioBlocks>blocks+10 && trace.Receipts==1 &&
                taskRequests==1 && attempts==0 && proposed==1 && OneTurn() && !voice.Control.Paused);
            Stage("silent-reveal-"+silent);
            revealedAt=clock.ElapsedMilliseconds;
            challenge=await document.Publish(limit);
            await Wait(()=>restores==1 && !voice.Active);
            Require(Allowed() && trace.Restored && OneTurn() && trace.Receipts==4 && taskReceipts==15 &&
                taskRequests==3 && attempts==1 && checkedEdit==1 && audio.DeviceStops==0);
            lock(taskCalls) Require(!invalidTaskCall && taskCalls.Count==4);
            await document.VerifyWrite(limit);
            Stage("silent-complete");
        }
        finally
        {
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            finally
            {
                Log($"silent_totals invites={invites} proposals={proposed} shown={shown} dispatches={attempts} "+
                    $"readbacks={readbacks} checked={checkedEdit} frames={trace.Frames} pcm={trace.AudioBlocks} "+
                    $"starts={trace.Starts} confirmed={trace.BoundInputs} receipts={trace.Receipts} restores={restores}");
            }
        }
    }
}
