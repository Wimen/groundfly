using Groundfly.Core;
using Groundfly.Windows;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

static partial class Program
{
    internal static byte[] MatchRequest() =>
        LoadFixture("request.wav","013E958CADC6D57114567587272ABFE68C1B29560DA1C859AE0649DDC577C28C");
}

// Hosted, disposable session. The black-side participant is separate. The
// assistant receives only pixels and PCM. No board coordinates or history.
internal sealed partial class RtcAcceptance
{
    static string Flag(string name) => Path.Combine("match-signal",name);
    static bool Has(string name)=>File.Exists(Flag(name));
    static void Say(string name) => File.Open(Flag(name), FileMode.CreateNew).Dispose();

    // Only static presence bits from the read-only model on this synthetic
    // board. Do not log the observation itself or steer planning in any way.
    sealed class Audit(RtcHost inner,Action<string> log) : QwenRtcConnection.IRawPeer
    {
        public ValueTask DisposeAsync()=>inner.DisposeAsync();
        public Task<string> ReceiveAsync(CancellationToken token)=>inner.ReceiveAsync(token);
        public Task SendPixelsAsync(int id,ReadOnlyMemory<byte> value,int width,int height,long stamp,CancellationToken token)=>
            inner.SendPixelsAsync(id,value,width,height,stamp,token);
        public Task SendAsync(string envelope,CancellationToken token)
        {
            using var outer=JsonDocument.Parse(envelope);
            if(outer.RootElement.GetProperty("type").GetString()=="event")
            {
                using var packet=JsonDocument.Parse(outer.RootElement.GetProperty("json").GetString()!);
                if(packet.RootElement.GetProperty("type").GetString()=="conversation.item.create")
                {
                    using var reply=JsonDocument.Parse(packet.RootElement.GetProperty("item").GetProperty("output").GetString()!);
                    if(reply.RootElement.TryGetProperty("current_view",out var view))
                    {
                        string text=view.GetProperty("detail").GetString()!;
                        log($"view_read white_turn={text.Contains("白方回合") || text.Contains("白棋回合")} black_turn={text.Contains("黑方回合") || text.Contains("黑棋回合")} new_input={text.Contains("G8")} chars={text.Length}");
                    }
                }
            }
            return inner.SendAsync(envelope,token);
        }
    }

    internal static int Match()
    {
        var probe=new RtcAcceptance();
        try
        {
            Require(OperatingSystem.IsWindows() && Environment.Is64BitProcess &&
                Env("GITHUB_ACTIONS")=="true" && Env("GITHUB_REPOSITORY")=="Wimen/groundfly" &&
                Env("RUNNER_ENVIRONMENT")=="github-hosted" && Env("RUNNER_OS")=="Windows" &&
                Env("GITHUB_WORKFLOW")=="Native WebRTC voice check" && Env("GITHUB_EVENT_NAME")=="workflow_dispatch" &&
                Env("GITHUB_REF")=="refs/heads/test/match-release" && Env("GITHUB_RUN_ATTEMPT")=="1" &&
                Env("GROUNDFLY_RTC_MATCH")=="approved" && !Directory.Exists("match-signal"));
            var options=DashScopeOptions.FromConsole(Env("DASHSCOPE_BASE_URL") ?? "");
            Environment.SetEnvironmentVariable("DASHSCOPE_BASE_URL",options.BaseUrl);
            var profile=CloudProfile.ForDesktop() ?? throw new InvalidOperationException();
            Require(!profile.IsMoss && !profile.ConflictingKeys && profile.UseRtc &&
                profile.DashScopeKey!=null && !profile.Playback && profile.Options.RtcEndpoint==options.RtcEndpoint);
            foreach (string name in Environment.GetEnvironmentVariables().Keys)
                if (!Allowed.Contains(name)) Environment.SetEnvironmentVariable(name,null);
            Require(Env("DASHSCOPE_API_KEY")==null && Env("DASHSCOPE_BASE_URL")==null);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            app.Startup+=async (_,_)=>{
                int result=1;
                try
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await probe.StartMatch(profile);
                    result=0;
                }
                catch(Exception ex) { probe.Failure(ex); probe.Log("exception="+ex.GetType().Name+" method="+ex.TargetSite?.Name); }
                finally { app.Shutdown(result); }
            };
            return app.Run();
        }
        catch(Exception ex) { probe.Failure(ex); return 1; }
    }

    async Task StartMatch(CloudProfile profile)
    {
        Stage("independent-player");
        var welcome=new Window { Width=340, Height=90, Title="Groundfly · Windows",
            WindowStartupLocation=WindowStartupLocation.CenterScreen };
        welcome.Show();
        welcome.Activate();
        await Task.Delay(220);
        byte[] clip=Program.MatchRequest();
        using var player=Process.Start(new ProcessStartInfo("python",
            "-B tests/browser/match_observer.py --sync match-signal --seconds 220 --rounds 0 --delay-ms 2400")
            { UseShellExecute=false, CreateNoWindow=true }) ?? throw new InvalidOperationException();
        try
        {
            using var preparation=new CancellationTokenSource(TimeSpan.FromSeconds(55));
            while(!Has("ready") && !player.HasExited && !Has("failed")) await Task.Delay(120,preparation.Token);
            Require(Has("ready") && !Has("failed") && !player.HasExited);
            nint hwnd=nint.Parse(File.ReadAllText(Flag("hwnd")));
            var page=new DesktopTarget(hwnd);
            using var browser=Process.GetProcessById(page.Pid);
            Require(page.Visible && browser.ProcessName.Equals("msedge",StringComparison.OrdinalIgnoreCase)
                && BrowserWindow.IsBrowser(page,chromiumOnly:true));
            Stage("activate-page");
            welcome.Activate();
            Native.SetForegroundWindow(hwnd);
            await Task.Delay(400);
            welcome.Close();
            await Task.Delay(350);
            var edge=DesktopTarget.ForDesktop(hwnd);
            Stage("independent-window");
            Require(edge.Handle==hwnd && edge.Visible && Native.GetForegroundWindow()==hwnd &&
                BrowserWindow.IsBrowser(edge,chromiumOnly:true) && DesktopScreen.Count==1);
            using var proc=Process.GetProcessById(edge.Pid);
            Require(proc.ProcessName.Equals("msedge",StringComparison.OrdinalIgnoreCase));
            var bar=new DesktopBar(edge);
            try
            {
                bar.PrepareVoiceEntry();
                bar.Show();
                bar.Activate();
                var owner=new WindowInteropHelper(bar).Handle;
                await Task.Delay(420,preparation.Token);
                Require(bar.IsActive && Native.GetForegroundWindow()==owner && DesktopScreen.Exclude(bar));
                Stage("clean-screen");
                var frame=await Task.Run(()=>DesktopScreen.Capture(),preparation.Token);
                using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(135));
                bool InFront()=>Native.GetForegroundWindow() is var front && (front==owner || front==hwnd)
                    && edge.Visible && bar.IsVisible && !Has("failed") && !player.HasExited;
                Stage("WebRTC");
                AudioWorkers.Prepare();
                var host=await RtcHost.CreateAsync(budget.Token,false);
                await using var peer=await QwenRtcConnection.OpenAsync(new Audit(host,Log),profile.Options,profile.DashScopeKey!,budget.Token,false);
                Require(InFront() && peer.SupportsPixels);
                await RecordMatch(peer,frame,hwnd,bar,clip,profile,InFront,budget.Token);
            }
            finally { if(bar.IsVisible) bar.Close(); }
        }
        finally
        {
            if(Directory.Exists("match-signal") && !Has("stop")) Say("stop");
            try { await player.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
            catch (TimeoutException) { player.Kill(entireProcessTree:true); }
        }
    }

    async Task RecordMatch(QwenRtcConnection peer,WindowFrame frame,nint hwnd,DesktopBar bar,byte[] clip,
        CloudProfile profile,Func<bool> inFront,CancellationToken ct)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        int waits=0,plans=0,cues=0,actions=0,invites=0;
        long finishAt=0,pointed=0,lastProgress=0;
        var mic=new Replay([clip],this);
        var entries=new List<object>();
        void Note(string evt,string kind="")
        {
            lastProgress=clock.ElapsedMilliseconds;
            Log($"event={evt} type={kind}");
            entries.Add(new { at=clock.ElapsedMilliseconds,evt,kind });
        }
        bar.CuePainted+=cue=>{ if(++cues<10) Note("painted"); };
        bar.CollaborationStep+=step=>
        {
            Note("presented",step.Action);
            if(step.Action=="wait")
            {
                ++waits;
                string request="wait-"+(actions+1);
                if(!Has(request)) Say(request);
            }
            if(step.Action=="await_user" || step.Terminal) finishAt=clock.ElapsedMilliseconds+3450;
        };
        bar.CollaborationHandoff+=step=>
        {
            Note("human_click_required",step.Action);
            pointed=clock.ElapsedMilliseconds;
            finishAt=pointed+4400;
        };
        bar.DispatchStarted+=_=>Note("claimed");
        bar.CollaborationReceipt+=(step,result)=>
        {
            actions++;
            Note("receipt",result.Outcome.ToString());
            // Isolate the first early handoff. The simulator independently
            // verifies a legal user turn in the browser before any input.
            if(actions==1 && result.Outcome==Outcome.Dispatched)
            {
                Note("participant_before_wait");
                Say("wait-2");
            }
        };
        async Task RunTask(string goal,TaskIntervention control,CancellationToken cancel)
        {
            Require(++invites==1 && inFront());
            Note("task");
            var live=control.TrackPlanner ?? throw new InvalidOperationException();
            async Task<Collaboration.Decision?> Plan(Collaboration.Turn turn,byte[] jpeg,Action current,CancellationToken token)
            {
                Require(inFront() && ++plans<=26);
                Stage("turn-"+plans);
                if(turn.Text.Contains("参与者操作及局部画面变化")) Note("participant_observed");
                if(turn.Reconsidering) Note("tool_withheld");
                var decision=await live.ProposeAsync(turn,jpeg,current,token);
                current();
                Require(inFront());
                Note("model",decision?.Action ?? "none");
                if (decision?.Command?.Point is { } pt) Log($"proposed point x={pt.X} y={pt.Y}");
                // Veto unrelated actions. Never change or fabricate a model proposal.
                Require(decision==null || decision.Waiting || decision.Terminal || decision.IsDrawing ||
                    decision is { Action:"click", Command.Point:not null });
                return decision;
            }
            var report=await bar.RunCollaborationAsync(goal,Plan,cancel,control:control,observer:new TaskScreenReader(profile));
            Note("report",report.Reason.ToString());
            await live.CompleteAsync(report,cancel);
            finishAt=clock.ElapsedMilliseconds+3200;
        }
        Stage("native-ready");
        var session=bar.RunDesktopSessionAsync(peer,mic,frame,true,stop.Token,
            preview:_=>throw new InvalidOperationException(),spokenTask:RunTask,
            replyCompleted:reply=>Note("reply",reply.ToString()));
        try
        {
            while(!session.IsCompleted && !bar.CurrentViewSent) { Require(inFront()); await Task.Delay(45,ct); }
            if(session.IsCompleted) { await session; throw new InvalidOperationException(); }
            Require(await peer.WaitForEncoderAsync(ct));
            Stage("recording");
            using var film=new MatchFilm(bar,hwnd,clock,"frames");
            await Task.Delay(810,ct);
            Require(inFront());
            Volatile.Write(ref mic.Requested,1);
            while(!session.IsCompleted && !ct.IsCancellationRequested)
            {
                Require(inFront());
                if(Has("finished") && finishAt==0) { Note("site_finished"); finishAt=clock.ElapsedMilliseconds+12500; }
                if(finishAt!=0 && clock.ElapsedMilliseconds>=finishAt) break;
                if(lastProgress>0 && clock.ElapsedMilliseconds-lastProgress>=25000)
                {
                    Note("no_progress");
                    break;
                }
                if(invites==0 && Interlocked.Read(ref mic.ClipEnd) is var end && end>0 && clock.ElapsedMilliseconds-end>16700) break;
                await Task.Delay(70,ct);
            }
            if(session.IsCompleted) await session;
        }
        finally
        {
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(4)); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            finally
            {
                Log($"sample offers={invites} waits={waits} plans={plans} receipts={actions} handoff={pointed>0} site_finished={Has("finished")}");
                File.WriteAllText("timing.json",JsonSerializer.Serialize(new { start=mic.ClipStart,
                    end=mic.ClipEnd,stop=clock.ElapsedMilliseconds,waits,invites,plans,actions,pointed,entries }));
            }
        }
        Require(mic.ClipStart>0 && mic.ClipEnd>mic.ClipStart);
        Log("Recording completed. Gameplay results require the separate site log.");
    }
}
