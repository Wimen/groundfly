using Groundfly.Core;
using Groundfly.Windows;

internal sealed partial class RtcAcceptance
{
    async Task Converse(QwenRtcConnection connection,TracePeer trace,Document document,DesktopBar bar,
        DesktopDispatch dispatch,byte[][] clips,CancellationToken limit)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(limit);
        var audio=new Replay(clips,this);
        var timeline=new ScreenTimeline();
        LiveIntent? intent=null;
        int proposals=0, previews=0, verified=0, prompts=0;
        int lost=0;
        bool allowed()
        {
            if(stop.IsCancellationRequested) return false;
            if(document.Current()) return true;
            if(Interlocked.Exchange(ref lost,1)==0) Log("fixture grant lost");
            return false;
        }
        bar.Deactivated+=(_,_)=>Log("bar deactivated, foreground="+bar.FocusOwner());
        void Timing(int turn,string label)
        {
            long now=clock.ElapsedMilliseconds;
            var speech=Interlocked.Read(ref audio.ClipStart);
            var end=Interlocked.Read(ref audio.ClipEnd);
            var vad=Interlocked.Read(ref trace.HeardAt);
            var stopped=Interlocked.Read(ref trace.StoppedAt);
            Log($"turn={turn} {label} speech_to_vad_ms={vad-speech} vad_to_event_ms={now-vad} "+
                $"speech_end_to_event_ms={(end>speech?now-end:-1)} vad_stop_to_event_ms={(stopped>=vad?now-stopped:-1)}");
        }
        bar.ConfirmationAvailable+=_=>prompts++;
        async Task<Outcome> Execute(DesktopPlan plan,CancellationToken token)
        {
            int turn=++proposals;
            bool guide=turn==2;
            Stage("proposal-guard");
            Timing(turn,"proposal");
            Require(allowed() && turn<=clips.Length && turn==audio.Requested && turn==trace.Starts &&
                turn==trace.BoundInputs && trace.Receipts==turn-1 && prompts==0 && plan.Steps.Count==1);
            var action=plan.Steps[0];
            Log($"turn={turn} proposed_action={action.Action} shape={action.Shape}");
            // Reject every operation other than this exact synthetic field
            // value or a read-only circle on the newly generated blue label.
            if(guide)
            {
                Stage("fresh-label");
                Require(action.Action==DesktopAction.Point && action.Shape==MarkerShape.Circle &&
                    document.CorrectLabel(action.Value));
            }
            else
            {
                Stage("edit-policy");
                Require(action.Action==DesktopAction.Fill && action.Value==Expected && action.Target is null or Label);
            }
            var active=intent ?? throw new InvalidOperationException();
            Stage("frame-binding");
            Require(active.Ready(plan,dispatch.ScreenRevision)==FrameCheck.Current);
            // The fixture owns the client timeline. The bar's internal
            // desktop utterance is never armed for a window-only grant.
            ActionEvidence? location=null;
            void Preview(DesktopMatch match)
            {
                Stage("preview-guard");
                Require(++previews==turn && allowed() && bar.Highlighted && document.Matches(match,guide) &&
                    active.Check(dispatch.ScreenRevision)==FrameCheck.Current &&
                    (guide ? bar.VisibleGuide?.Count==1 && attempts==1 : attempts==0));
                location=active.Locate(1,dispatch.ScreenRevision);
                Timing(turn,guide ? "circle" : "preview");
            }
            void Issued(DesktopMatch match)
            {
                document.BeginWrite();
                Interlocked.Increment(ref attempts);
                if(location is { } evidence) active.Dispatched(evidence);
                Timing(turn,"native-dispatch");
            }
            void Applied(Applied result)
            {
                active.ReadBack(result.Outcome);
                Log($"native_readback={result.Outcome} provider_interrupted={result==Groundfly.Windows.Applied.Unknown} "+
                    $"provider_foreground={Volatile.Read(ref document.SawProviderFocus)} owner={bar.FocusOwner()}");
                if(result.Outcome==Outcome.Done) verified++;
            }
            bar.DispatchStarted+=Issued;
            try
            {
                Stage("execute");
                var answer=await bar.ExecutePlanAsync(plan,true,token,Preview,Applied,guidance:guide);
                Log("outcome="+answer);
                Stage("independent-readback");
                Require(allowed() && answer==(guide?Outcome.Pointed:Outcome.Done) && prompts==0 &&
                    previews==turn && verified==1 && attempts==1);
                await document.VerifyWrite(token);
                active.Complete();
                Timing(turn,"verified");
                return answer;
            }
            finally
            {
                document.EndWrite();
                bar.DispatchStarted-=Issued;
                active.Cancel();
            }
        }

        var input=new LiveCapture(audio,_=>throw new InvalidOperationException(),allowed,
            ()=>{ intent?.Cancel(); bar.CancelLivePlan(); },_=>{})
        {
            CapturePixels=document.Capture, CanSendAudioOffThread=allowed, ReadMicrophoneOffThread=true,
            Timeline=timeline, ScreenRevision=()=>dispatch.ScreenRevision, CompleteEditsLocally=true,
            UtteranceStarted=()=>intent=new LiveIntent(timeline,dispatch.ScreenRevision),
            CurrentIntent=()=>intent, InputCommitted=()=>intent?.Seal(),
            Phase=phase=>Log("phase="+phase),
            ReplyCompleted=reply=>Log("reply="+reply)
        };
        Stage("session");
        var session=new QwenTurn(connection).ConverseDesktopAsync(input,Execute,stop.Token);
        async Task Wait(Func<bool> ready)
        {
            while(!ready())
            {
                Require(prompts==0 && !bar.Ready);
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
            for(int turn=1;turn<=clips.Length;turn++)
            {
                if(turn==2)
                {
                    Stage("reveal-after-receipt");
                    await document.Reveal(limit);
                    dispatch.InvalidateScreen();
                }
                Stage("raw-frame");
                await Wait(()=>timeline.Latest?.Revision==dispatch.ScreenRevision && trace.AudioBlocks>=3);
                Stage("outbound-encoder");
                Require(await connection.WaitForEncoderAsync(limit));
                Log($"turn={turn} outbound encoder and RTP progressed");
                Stage("await-voice-plan");
                Volatile.Write(ref audio.Requested,turn);
                await Wait(()=>Volatile.Read(ref trace.Receipts)>=turn);
                Require(proposals==turn && previews==turn && attempts==1 && verified==1 && prompts==0);
                Log($"PASS turn={turn} {(turn==1?"verified UIA edit":"fresh random blue-target circle")}");
            }
        }
        finally
        {
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            finally
            {
                Log($"totals pcm_blocks={trace.AudioBlocks} pixel_frames={trace.Frames} vad_starts={trace.Starts} "+
                    $"commits={trace.Commits} confirmed_inputs={trace.BoundInputs} proposals={proposals} previews={previews} native_dispatches={attempts} "+
                    $"verified_edits={verified} receipts={trace.Receipts} provider_foreground={Volatile.Read(ref document.SawProviderFocus)}");
                if(attempts!=0 && verified!=1) await document.Diagnose(Log);
            }
        }
        Require(!limit.IsCancellationRequested && attempts==1 && verified==1 && trace.Receipts==clips.Length);
    }
}
