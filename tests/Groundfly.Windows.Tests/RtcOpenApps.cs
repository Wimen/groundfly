using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class Program
{
    internal static byte[][] AppClips(bool reverse)
    {
        var browser=LoadFixture("LaunchAudio/launch-browser.wav","90077A0F39A7365CA59E2EB56AACCEDAD7F1028E2330FB03B1ABCD80F134552A");
        var note=LoadFixture("LaunchAudio/launch-notepad.wav","B84FE65A7791647CDE2C32755C21ED84C838F83CC0B35D4F88598EE5820B1B3D");
        return reverse ? [note,browser,note] : [browser,note,browser];
    }
}

// Disposable Windows runner only, one native peer. No WebSocket, model retry,
// text prompt, injected tool call, process launch by the harness or fake frames.
// Read the final event in place solely to veto proposals outside this trial.
// The real application still parses, authorizes and executes every action.
internal sealed partial class RtcAcceptance
{
    bool openTrial, reverseOpen, warmStart, scaledTrial;
    int openTurn, openOffers;
    WindowChoice? original;

    internal static int OpenApps()
    {
        var probe=new RtcAcceptance { openTrial=true,reverseOpen=Env("GROUNDFLY_OPEN_ORDER")=="editor" };
        try
        {
            Require(Env("GROUNDFLY_OPEN_ORDER") is "editor" or "browser" &&
                Env("GROUNDFLY_OPEN_APPROVED")=="1" && !MeetingFilm.Requested);
            Require(Env("GROUNDFLY_OPEN_WARMUP") is "off" or "video" or "control");
            probe.scaledTrial=Env("GROUNDFLY_OPEN_WARMUP")=="control";
            probe.warmStart=Env("GROUNDFLY_OPEN_WARMUP")=="video";
            var (profile,visual)=probe.Configure();
            Require(!visual && !probe.taskTrial && !profile.Playback && probe.silent==null);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            app.Startup+=async (_,_)=>{
                var result=1;
                try
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await probe.LaunchApps(profile);
                    probe.Log("PASS real WebRTC voice on one peer, two new foreground processes and reuse of the first window");
                    result=0;
                }
                catch(Exception ex) { probe.Failure(ex); probe.Log("exception="+ex.GetType().Name); }
                finally { app.Shutdown(result); }
            };
            return app.Run();
        }
        catch(Exception ex) { probe.Failure(ex); return 1; }
    }

    // Emit only literal categories. A model may fill a switch argument
    // with a caption containing sensitive information or a document name.
    static string SwitchAlias(string value)=>value.ToLowerInvariant() switch
    {
        "浏览器" => "generic_zh", "browser" => "generic_en", "edge" => "edge_short",
        "msedge" => "edge_process", "microsoft edge" => "edge_product",
        "记事本" => "editor_zh", "notepad" => "editor_en",
        "windows notepad" or "microsoft notepad" or "windows 记事本" or "微软记事本" => "editor_product",
        "notepad.exe" => "editor_exe", "untitled - notepad" or "无标题 - 记事本" => "editor_blank",
        _ => "other"
    };

    bool BrowserTurn(int turn)=>(turn!=2)!=reverseOpen;
    bool AllowedApp(DesktopCommand command,int turn)
    {
        if(turn is <1 or >3 || command.Target!=null || command.Point!=null) return false;
        var name=command.Value.ToLowerInvariant();
        if(command.Action==DesktopAction.OpenApp) return BrowserTurn(turn)
            ? name is "default" or "edge"
            : name is "记事本" or "notepad" or "windows notepad" or "微软记事本" or "windows 记事本" or "microsoft notepad";
        if(turn!=3 || command.Action!=DesktopAction.Switch) return false;
        // Only the first verified window is a permitted destination.
        // Compare its exact title locally without printing the title.
        return original is { } first && (first.Title==command.Value || (BrowserTurn(turn)
            ? name is "edge" or "default" or "msedge" or "microsoft edge" or "浏览器" or "browser" or "默认浏览器" or "edge 浏览器"
            : InstalledApps.Product(command.Value)=="记事本" || name=="notepad.exe"));
    }

    void CheckOpenProposal(JsonElement response,int starts,int acknowledged,int posted)
    {
        var current=Volatile.Read(ref openTurn);
        var calls=response.GetProperty("output").EnumerateArray().Where(item=>
            RealtimeResponse.Str(item,"type")=="function_call").ToArray();
        var plan=calls.Length==1 && RealtimeResponse.Str(calls[0],"arguments") is { } args
            ? DesktopPlan.Decode(args) : null;
        var step=plan?.Steps is [var command] ? command : null;
        bool allowed=step!=null && AllowedApp(step,current);
        if(step?.Action==DesktopAction.Switch)
            Log($"switch_alias={SwitchAlias(step.Value)} exact_title={step.Value==original?.Title}");
        Log($"turn={current} model_calls={calls.Length} action={step?.Action.ToString() ?? "none"} "+
            $"default_browser={step?.Value=="default"} allowed={allowed} heard={starts} confirmed={acknowledged}");
        Require(allowed && current==starts && current==acknowledged && posted==current-1 &&
            Interlocked.Increment(ref openOffers)==current);
    }

    async Task LaunchApps(CloudProfile profile)
    {
        Stage("clean-host");
        Require(BrowserLaunch.FixtureStart==null && DesktopScreen.CanInteract() && DesktopScreen.Count==1);
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var ct=budget.Token;
        var browser=BrowserLaunch.Resolve("default",ct);
        var editor=InstalledApps.Resolve("记事本",ct);
        Require(browser?.Name=="Edge" && editor?.Name=="记事本");
        Require(WindowCatalog.Find("Edge",ct).Length==0 && WindowCatalog.Find("记事本",ct).Length==0 &&
            WindowCatalog.Find("default",ct,browser).Length==0 && WindowCatalog.Find("记事本",ct,editor).Length==0);
        var clips=Program.AppClips(reverseOpen);
        var start=DateTime.UtcNow.ToFileTimeUtc();
        Log($"clean_host=True default_resolution=Edge activation_fixture=False editor_first={reverseOpen}");
        var bar=new DesktopBar(DesktopTarget.ForDesktop(0));
        try
        {
            bar.PrepareVoiceEntry();
            bar.Show();
            bar.Activate();
            await Task.Delay(450,ct);
            Stage("voice-entry");
            Require(bar.IsActive && bar.CurrentTarget.Background && DesktopScreen.Exclude(bar) &&
                GetForegroundWindow()==new WindowInteropHelper(bar).Handle);
            var frame=await Task.Run(()=>DesktopScreen.Capture(),ct);
            AudioWorkers.Prepare();
            Stage("webview2");
            var host=await RtcHost.CreateAsync(ct,profile.Playback);
            var trace=new TracePeer(host,this);
            Stage("signaling");
            await using var peer=await QwenRtcConnection.OpenAsync(trace,profile.Options,profile.DashScopeKey!,ct,profile.Playback);
            Require(peer.SupportsPixels);
            await VerifyOpenApps(peer,trace,frame,bar,clips,browser!,editor!,start,ct);
        }
        finally { if(bar.IsVisible) bar.Close(); }
        // No cleanup by title or process name. The single-use VM is discarded.
    }

    async Task VerifyOpenApps(QwenRtcConnection peer,TracePeer trace,WindowFrame frame,DesktopBar bar,byte[][] clips,
        BrowserLaunch browser,IAppLaunch editor,long start,CancellationToken ct)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var mic=new Replay(clips,this);
        int previews=0, approvals=0, readbacks=0, local=0,proposals=0;
        bool failed=false;
        WindowChoice? first=null;
        IAppLaunch Destination(int turn)=>BrowserTurn(turn) ? browser : editor;
        string App(int turn)=>BrowserTurn(turn) ? "Edge" : "Notepad";
        long SinceSpeech()=>clock.ElapsedMilliseconds-Interlocked.Read(ref mic.ClipEnd);
        static bool Same(WindowChoice a,WindowChoice b)=>a.Handle==b.Handle && a.Pid==b.Pid &&
            a.ProcessStart==b.ProcessStart;
        bar.StepFailed+=ex=>{failed=true; Log("step_failure="+ex.GetType().Name);};
        bar.ConfirmationAvailable+=_=>{approvals++; Log("unexpected manual review");};
        bar.DispatchStarted+=_=>Interlocked.Increment(ref attempts);
        void Preview(DesktopMatch match)
        {
            int turn=++previews;
            var existing=match.Destination;
            Log($"turn={turn} preview app={App(turn)} reuse={existing!=null} automatic={match.RequireUniqueDestination} "+
                $"speech_end_to_preview_ms={SinceSpeech()}");
            bool actual=turn==3 ? first!=null && existing!=null && Same(first,existing)
                : existing==null && match.Application?.Name==Destination(turn).Name;
            Require(AllowedApp(match.Command,turn) && match.Method==Mechanism.Switch && match.Evidence!=null &&
                match.RequireUniqueDestination && bar.Following && !bar.Ready && actual &&
                turn==openTurn && turn==openOffers && turn==trace.BoundInputs && attempts==turn-1 && approvals==0);
        }
        void AppliedResult(Applied result)
        {
            int turn=++readbacks;
            bool foreground=Destination(turn).Matches(GetForegroundWindow());
            Log($"turn={turn} actual={result.Outcome} claimed={attempts} foreground={foreground} "+
                $"speech_end_to_verified_ms={SinceSpeech()}");
            Log(AppFlags(Destination(turn),start,ct));
            Require(result.Outcome==Outcome.Done && foreground && turn==previews && turn==attempts);
        }
        void Reply(QwenReply reply)
        {
            if(reply==QwenReply.Proposal) proposals++;
            else if(reply==QwenReply.LocalReceipt) local++;
            else failed=true;
            Log($"reply={reply} local={local} proposals={proposals}");
        }
        Stage("desktop-tracks");
        var session=bar.RunDesktopSessionAsync(peer,mic,frame,true,stop.Token,Preview,AppliedResult,
            replyCompleted:Reply,spokenTask:(_,_,_)=>throw new InvalidOperationException());
        async Task WaitUntil(Func<bool> predicate,int seconds=15)
        {
            long limit=clock.ElapsedMilliseconds+seconds*1000L;
            while(!predicate())
            {
                if(session.IsCompleted) { await session; throw new InvalidOperationException(); }
                if(clock.ElapsedMilliseconds>limit) throw new TimeoutException();
                Require(bar.IsVisible && !failed && approvals==0 && !bar.Ready);
                await Task.Delay(30,ct);
            }
        }

        try
        {
            await WaitUntil(()=>bar.CurrentViewSent && trace.Frames>0 && trace.AudioBlocks>3);
            // Keep the same startup observation and timing. A timeout is a
            // separate media risk. It must not hide the subsequent VAD result.
            Stage("encoder-progress");
            long started=clock.ElapsedMilliseconds;
            bool progressed=await peer.WaitForEncoderAsync(ct);
            Log($"outbound_encoder_rtp={progressed} elapsed_ms={clock.ElapsedMilliseconds-started}");
            if(!progressed) Log("RISK outbound encoder and RTP progress not confirmed before first request");
            if(warmStart) await Task.Delay(2500,ct);
            Log($"before_voice encoder_progress={progressed} warmup={warmStart} pixels={trace.Frames} pcm={trace.AudioBlocks}");
            for(int turn=1;turn<=3;turn++)
            {
                Stage($"speak-{turn}-{App(turn)}");
                await WaitUntil(()=>bar.CurrentViewSent && !bar.CanSkip);
                Require(mic.DeviceStarts==1 && mic.DeviceStops==0 && trace.BoundInputs==turn-1);
                Volatile.Write(ref openTurn,turn);
                Volatile.Write(ref mic.Requested,turn);
                await WaitUntil(()=>trace.Receipts>=turn && local>=turn,21);
                Stage($"foreground-proof-{turn}");
                var app=bar.CurrentTarget;
                var handle=app.Handle;
                var expected=Destination(turn);
                Require(!session.IsCompleted && !failed && !bar.Ready && bar.Following && !app.Background &&
                    proposals==turn && readbacks==turn && attempts==turn && previews==turn && approvals==0 &&
                    trace.Starts==turn && trace.BoundInputs==turn && trace.Receipts==turn &&
                    expected.Matches(handle) && GetForegroundWindow()==handle);
                WindowChoice Confirm()
                {
                    var list=WindowCatalog.Find(expected.Name,ct,expected);
                    Require(list.Length==1 && list[0].Handle==handle && list[0].Pid==app.Pid &&
                        list[0].ProcessStart>=start && !list[0].Minimized && InputSurface.Available(handle) &&
                        expected.Matches(handle) && GetForegroundWindow()==handle);
                    using var child=Process.GetProcessById(app.Pid);
                    Require(!child.HasExited && child.StartTime.ToFileTimeUtc()==list[0].ProcessStart &&
                        child.ProcessName.Equals(BrowserTurn(turn)?"msedge":"notepad",StringComparison.OrdinalIgnoreCase));
                    return list[0];
                }
                var window=Confirm();
                if(turn==1) original=first=window;
                if(turn==3) Require(first!=null && Same(first,window));
                int before=trace.Frames,pcm=trace.AudioBlocks;
                await WaitUntil(()=>trace.Frames>before && trace.AudioBlocks>pcm+12 && bar.CurrentViewSent && !bar.CanSkip);
                // Wait for Edge's initial tab caption and geometry to settle.
                int steady=0;
                for(int i=0;i<60 && steady<14;i++)
                {
                    await Task.Delay(100,ct);
                    var next=Confirm();
                    Require(Same(window,next) && bar.CurrentTarget==app);
                    steady=window.Title==next.Title && bar.CurrentViewSent ? steady+1 : 0;
                    window=next;
                }
                Require(steady>=14);
                if(turn==1) original=window;
                Log($"PASS turn={turn} process={App(turn)} foreground=True unique=True reused={turn==3} fresh_pixels=True");
            }
        }
        finally
        {
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(4)); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            finally
            {
                Log($"open_totals mic={mic.DeviceStarts} starts={trace.Starts} confirmed={trace.BoundInputs} "+
                    $"offers={openOffers} proposals={proposals} previews={previews} approvals={approvals} "+
                    $"dispatches={attempts} verified={readbacks} local={local} receipts={trace.Receipts} "+
                    $"pixels={trace.Frames} pcm={trace.AudioBlocks}");
            }
        }
        Require(attempts==3 && local==3 && trace.Receipts==3 && mic.DeviceStarts==1 && mic.DeviceStops==1);
    }
}
