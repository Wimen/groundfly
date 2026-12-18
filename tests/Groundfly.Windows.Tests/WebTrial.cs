using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class Program
{
    internal static byte[][] WebClips()
    {
        var open=LoadFixture("WebAudio/browser.wav","C1A75F8A111AB2D539A8090A8B5293048A42A42A895B750D7DB73DC204175D6D");
        // 帮我搜索五子棋，让我自己选。然后陪我下五子棋，我先下黑棋，你下白棋。
        var ask=LoadFixture("WebAudio/search.wav","CF7005E021D4D0D19D09369E77F846BF13B24CE7ABDAFF2D6DAE526244F3D505");
        // 我已经打开棋盘了，继续吧。
        var choose=LoadFixture("WebAudio/choose.wav","306D744A2E6F2E883181364FFBC946CEDE711613E4BB35033DAD3731A51D0021");
        // 能在棋盘旁边写一下双方的实时胜率吗？
        var question=LoadFixture("WebAudio/question.wav","0199221CA389B1010DC55990F0E0CB5AFF4C9CB2B8B71F3BDAE902B6B1A82F20");
        return [open,ask,choose,question];
    }
}

// A new Edge profile is launched only in response to an actual Omni tool.
// The participant chooses a visible result and sets up local play while
// the user has control. Groundfly receives no history, URL or coordinates.
internal sealed partial class RtcAcceptance
{
    bool webTrial;
    int webTurn,webOffers,webTask;
    static bool OpenEdge(DesktopCommand step) =>
        step is { Action:DesktopAction.OpenApp, Value:"default" or "edge", Target:null, Point:null };

    internal static int WebTrial()
    {
        var test=new RtcAcceptance { webTrial=true };
        try
        {
            Require(Env("GROUNDFLY_WEB_APPROVED")=="1" && !MeetingFilm.Requested);
            var (profile,visual)=test.Configure();
            Require(!profile.Playback && !visual && !test.taskTrial && test.silent==null);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            app.Startup+=async (_,_)=>{
                int result=1;
                try
                {
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    await test.StartWeb(profile,ReviewKey);
                    test.Log($"PASS utterances={test.webTurn} one voice task across search, user handback and game completed");
                    result=0;
                }
                catch(Exception error)
                {
                    test.Failure(error);
                    var stack=new StackTrace(error,false).GetFrames();
                    var names=stack.Select(f=>f.GetMethod()).Where(m=>m?.DeclaringType?.Assembly==typeof(RtcAcceptance).Assembly ||
                        m?.DeclaringType?.Assembly==typeof(DesktopBar).Assembly || m?.DeclaringType?.Assembly==typeof(Collaboration).Assembly)
                        .Select(m=>m?.DeclaringType?.Name+"."+m?.Name).Take(6);
                    test.Log("source="+error.GetType().Name+" "+string.Join("/",names));
                }
                finally { app.Shutdown(result); }
            };
            return app.Run();
        }
        catch(Exception error) { test.Failure(error); return 1; }
    }

    // Inspect only in memory. Nothing from a rejected provider message,
    // query, page caption, tab, result title, or URL enters the log.
    void CheckWebProposal(JsonElement response,int starts,int bound,int posted)
    {
        var turn=Volatile.Read(ref webTurn);
        var calls=response.GetProperty("output").EnumerateArray()
            .Where(e=>RealtimeResponse.Str(e,"type")=="function_call").ToArray();
        var plan=calls.Length==1 && RealtimeResponse.Str(calls[0],"name")=="propose_steps" &&
            RealtimeResponse.Str(calls[0],"arguments") is { } args ? DesktopPlan.Decode(args) : null;
        var step=plan?.Steps is [var item] ? item : null;
        bool ok=turn==1 ? step!=null && OpenEdge(step)
            : turn==2 && step is { Action:DesktopAction.Collaborate, Target:null, Point:null };
        Log($"web turn={turn} model={step?.Action.ToString() ?? "none"} allowed={ok} confirmed={bound}");
        Require(ok && turn==starts && turn==bound && posted==turn-1 &&
            Interlocked.Increment(ref webOffers)==turn);
    }

    // Only test-domain tags and normalized coordinate pairs from the
    // isolated public board. Keep them inside the encrypted review file.
    // Never log text, row values, DOM, audio, keys, URLs or instructions.
    readonly System.Collections.Concurrent.ConcurrentQueue<object> targetEvidence=new();
    static string[] SurfaceTags(string text)
    {
        if(text.Length>640) return [];
        const string filter=@"(?i)\b[A-O](?:[1-9]|1[0-5])\b|[（(]\s*\d{1,3}\s*[,，]\s*\d{1,3}\s*[）)]|黑方回合|白方回合|空位|空白";
        return System.Text.RegularExpressions.Regex.Matches(text,filter,
            System.Text.RegularExpressions.RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(500))
            .Take(40).Select(m=>m.Value).Where(v=>v.Length<=16).ToArray();
    }
    void AnalyzeVisibleTargets(JsonElement view)
    {
        if(RealtimeResponse.Str(view,"source")!="video" || targetEvidence.Count>=80 ||
            RealtimeResponse.Str(view,"detail") is not { } detail) return;
        targetEvidence.Enqueue(new { at=clock.ElapsedMilliseconds, frame=view.GetProperty("frame").GetInt32(),
            read=SurfaceTags(detail) });
    }

    void CheckWebTask(JsonElement response)
    {
        static string? S(JsonElement node,string key) => RealtimeResponse.Str(node,key);
        var status=S(response,"status");
        var kind=status is "completed" or "cancelled" or "incomplete" or "failed" ? status : "other";
        if (!response.TryGetProperty("output",out var outputs) || outputs.ValueKind!=JsonValueKind.Array)
        { Log($"web_response={kind} missing_output"); return; }
        Log($"web_response={kind} outputs={outputs.GetArrayLength()}");
        foreach (var item in outputs.EnumerateArray())
        {
            if(S(item,"type")=="message")
            {
                var words=item.TryGetProperty("content",out var text) && text.ValueKind==JsonValueKind.Array
                    ? string.Concat(text.EnumerateArray().Select(part=>S(part,"text") ?? S(part,"transcript"))) : "";
                Log($"web_response_message chars={words.Length} step_name={words.Contains("open_result")} "+
                    $"verb={words.Contains("打开")} answer={words.Contains("找到")} question={words.Contains('？')}");
                continue;
            }
            if(S(item,"name")=="answer_user")
            {
                Log("spoken_choice_control=answer_user");
                continue;
            }
            if(S(item,"name")=="control_task" && S(item,"arguments") is { } control)
            {
                using var envelope=JsonDocument.Parse(control);
                string? kindOfControl=S(envelope.RootElement,"action");
                Log("spoken_choice_control="+(kindOfControl is "revise" or "resume" or "pause" or "query" ? kindOfControl : "other"));
                var extra=S(envelope.RootElement,"instruction");
                Log($"control_fields={envelope.RootElement.EnumerateObject().Count()} instruction_chars={extra?.Length??-1}");
                continue;
            }
            if(S(item,"name")!="propose_steps" || S(item,"arguments") is not { } raw)
            { Log("web_response_no_step"); continue; }
            try
            {
                using var doc=JsonDocument.Parse(raw);
                var steps=doc.RootElement.GetProperty("steps");
                string tag=steps.GetArrayLength()==1 ? S(steps[0],"action") switch {
                    "open_result"=>"row","web_search"=>"search","click"=>"click","open_app"=>"open",
                    "wait"=>"wait","await_user"=>"hold","blocked"=>"blocked","finish"=>"done","scroll"=>"scroll",_=>"other"
                } : "multiple";
                // Decode once on the real path. This observer should not warm
                // the product parser or stall the PCM sender during a cold JIT.
                Log($"web_step={tag}");
            }
            catch (Exception) { Log("web_step=malformed"); }
        }
    }

    async Task StartWeb(CloudProfile profile,string? reviewKey)
    {
        Stage("clean-desktop");
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(220));
        var ct=budget.Token;
        Require(DesktopScreen.CanInteract() && DesktopScreen.Count==1 && BrowserLaunch.FixtureStart==null &&
            BrowserSearch.FixtureAllowsSearch==null && BrowserSearch.FixtureAllowsDestination==null);
        var browser=BrowserLaunch.Resolve("default",ct) ?? throw new InvalidOperationException();
        Require(browser.Name=="Edge" && WindowCatalog.Find("Edge",ct).Length==0 &&
            WindowCatalog.Find("default",ct,browser).Length==0);
        var clips=Program.WebClips();
        await using var clean=new IsolatedEdge(observe:true);
        Log("new disposable Edge profile, blank launch and separate local test observer");
        var bar=new DesktopBar(DesktopTarget.ForDesktop(0));
        try
        {
            bar.PrepareVoiceEntry();
            bar.Show();
            bar.Activate();
            await Task.Delay(450,ct);
            Require(bar.IsActive && bar.CurrentTarget.Background && DesktopScreen.Exclude(bar) &&
                GetForegroundWindow()==new WindowInteropHelper(bar).Handle);
            var frame=await Task.Run(()=>DesktopScreen.Capture(),ct);
            AudioWorkers.Prepare();
            Stage("webrtc");
            var host=await RtcHost.CreateAsync(ct,profile.Playback);
            var trace=new TracePeer(host,this);
            await using var peer=await QwenRtcConnection.OpenAsync(trace,profile.Options,profile.DashScopeKey!,ct,profile.Playback);
            Require(peer.SupportsPixels);
            await ExerciseWeb(profile,browser,bar,frame,clips,trace,peer,ct,clean,reviewKey);
            Require(clean.Started && clean.Owns(bar.CurrentTarget.Handle));
        }
        finally
        {
            // Do not release either guard to a late background operation.
            BrowserSearch.FixtureAllowsSearch=_=>false;
            BrowserSearch.FixtureAllowsDestination=_=>false;
            if(bar.IsVisible) bar.Close();
        }
    }

    // The observer supplies its own disposable mic and transport, bypassing
    // ShareAsync. Supply only the outer grant lifecycle its caller owns.
    // The app must perform every task handoff and reset itself.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name="request")]
    static extern ref CancellationTokenSource? SessionOwner(DesktopBar host);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name="sharing")]
    static extern ref bool Sharing(DesktopBar host);

    async Task ExerciseWeb(CloudProfile profile,BrowserLaunch browser,DesktopBar bar,WindowFrame frame,
        byte[][] clips,TracePeer trace,QwenRtcConnection peer,CancellationToken ct,IsolatedEdge clean,string? reviewKey)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var start=DateTime.UtcNow.ToFileTimeUtc();
        var mic=new Replay(clips,this);
        StartFilm? film=null;
        bool verified=false;
        int proposals=0,local=0,plans=0,searches=0,confirmed=0,previews=0;
        int whites=0,presented=0,waits=0,claims=0,blackRequests=0;
        var response=new TaskCompletionSource<TaskIntervention.Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool questionDue=false,questionVerified=false;
        bool failed=false,launched=false,finished=false,retired=false;
        bool delegated=false,waiting=false,afterSearch=false,heldAgain=false;
        long speechEnd()=>Interlocked.Read(ref mic.ClipEnd);
        long elapsed()=>clock.ElapsedMilliseconds-speechEnd();
        DesktopTarget? edge=null;
        TaskIntervention? ongoing=null;
        Process? participant=null;
        bool Exists(string name)=>File.Exists(Path.Combine("handoff",name));
        void Signal(string name)=>File.Open(Path.Combine("handoff",name),FileMode.CreateNew).Dispose();
        void Failure(string category)
        {
            Log("halt="+category);
            failed=true;
        }
        WindowChoice VerifyEdge()
        {
            var app=edge ?? throw new InvalidOperationException();
            var windows=WindowCatalog.Find("Edge",ct,browser);
            Require(bar.CurrentTarget==app && !app.Background && app.Visible && app.Handle==GetForegroundWindow()
                && browser.Matches(app.Handle) && InputSurface.Available(app.Handle) && windows.Length==1
                && windows[0].Handle==app.Handle && !windows[0].Minimized && windows[0].Pid==app.Pid &&
                windows[0].ProcessStart>=start);
            using var process=Process.GetProcessById(app.Pid);
            Require(!process.HasExited && process.ProcessName.Equals("msedge",StringComparison.OrdinalIgnoreCase)
                && process.StartTime.ToFileTimeUtc()==windows[0].ProcessStart);
            return windows[0];
        }

        // These checks run in the worker just before a native dispatch. The
        // selected tab and link must still match the production UIA evidence.
        BrowserSearch.FixtureAllowsSearch=words=>!stop.IsCancellationRequested && edge!=null &&
            GetForegroundWindow()==edge.Handle && webTask==1 && webTurn==2 && words is "五子棋" or "五子棋网站" &&
            Interlocked.Increment(ref searches)==1;
        BrowserSearch.FixtureAllowsDestination=_=>false;
        bar.StepFailed+=ex=>{ failed=true; Log("step_failure="+ex.GetType().Name); };
        bar.ConfirmationAvailable+=_=>{ failed=true; Log("manual_review_required"); };
        bar.DispatchStarted+=_=>Interlocked.Increment(ref attempts);
        void Preview(DesktopMatch match)
        {
            Require(webTurn==1 && webOffers==1 && ++previews==1 && OpenEdge(match.Command) &&
                match.Method==Mechanism.Switch && match.Evidence!=null && match.Destination==null &&
                match.Application?.Name=="Edge" && match.RequireUniqueDestination && bar.Following && !bar.Ready);
            Log($"edge_preview_after_ms={elapsed()}");
        }
        void AppliedResult(Applied result)
        {
            Log($"edge_receipt={result.Outcome} after_ms={elapsed()}");
            Require(!launched && previews==1 && webTurn==1 && attempts==1 &&
                result.Outcome==Outcome.Done && browser.Matches(GetForegroundWindow()));
            launched=true;
        }
        void Reply(QwenReply reply)
        {
            if(reply==QwenReply.Proposal) proposals++;
            if(reply==QwenReply.LocalReceipt) local++;
            Log($"desktop_reply={reply}");
        }
        bar.CuePainted+=_=>Log("wpf_cue_painted");
        bar.CollaborationHandoff+=_=>Failure("user_click_required");
        bar.CollaborationStep+=step=>
        {
            Log("presented="+step.Action);
            if(webTurn==2 && step.Waiting) waiting=true;
            if(webTurn is not (3 or 4)) return;
            if(step.RequiresResume) heldAgain=true;
            if(step.Action=="click") ++presented;
            if(step.Action=="wait")
            {
                ++waits;
                if(blackRequests==whites && !Exists("finished"))
                {
                    // After the second white move ask a spoken side question.
                    // Keep the user still until the assistant has answered.
                    if(whites==2 && !questionVerified)
                    {
                        questionDue=true;
                        return;
                    }
                    Signal("wait-"+(++blackRequests));
                    Log("participant_invited="+blackRequests);
                }
            }
        };
        bar.CollaborationReceipt+=(step,receipt)=>
        {
            Log($"task_receipt={step.Action} outcome={receipt.Outcome} after_ms={elapsed()}");
            if(step.Action=="web_search" && receipt.Outcome==Outcome.Done && webTurn==2 && searches==1)
            {
                ++confirmed;
                afterSearch=true;
                return;
            }
            if(step.Action=="scroll" && webTurn==2 && afterSearch && receipt.Outcome is Outcome.Done or Outcome.Stale) return;
            if(step.Action=="click" && receipt.Outcome==Outcome.Dispatched && webTurn is 3 or 4 && whites<blackRequests)
            {
                ++whites;
                // Real users often start moving while the assistant is still
                // checking its own input. Let the participant act early on
                // alternate turns, once the site itself confirms that input.
                if (whites is 1 or 3 && !Exists("finished"))
                {
                    Signal("wait-"+(++blackRequests));
                    Log("early_participant_enabled="+blackRequests);
                }
                return;
            }
            if(step.IsDrawing && receipt.Outcome==Outcome.Pointed) return;
            if(receipt.Outcome==Outcome.Stale) return;
            Failure("unexpected_receipt");
        };
        async Task RunTask(string goal,TaskIntervention control,CancellationToken token)
        {
            Require(Interlocked.Increment(ref webTask)==1 && webTurn==2 && webOffers==2 && launched);
            VerifyEdge();
            var planner=control.TrackPlanner ?? throw new InvalidOperationException();
            ongoing=control;
            control.Answered+=answer=>response.TrySetResult(answer);
            control.Changed+=()=>Log($"control paused={control.Paused} choice={control.NeedsSpokenChoice} revision={control.Revision}");
            Log($"task_subject={goal.Contains("五子棋")} roles={goal.Contains("黑") && goal.Contains("白")} choose={goal.Contains("选")} after_ms={elapsed()}");
            async Task<Collaboration.Decision?> Plan(Collaboration.Turn turn,byte[] jpeg,Action current,CancellationToken cancel)
            {
                Require(!failed && ++plans<=29);
                current();
                VerifyEdge();
                Stage("decision-"+plans);
                using var data=JsonDocument.Parse(turn.Text);
                bool listed=data.RootElement.TryGetProperty("search_results",out var rows);
                if(listed) Log("visible_rows="+rows.GetArrayLength());
                if(data.RootElement.TryGetProperty("hold_released",out var status))
                    Log("hold_released="+status.GetBoolean());
                if(turn.Reconsidering)
                {
                    // These categories contain no model text or page content.
                    var facts=data.RootElement.GetProperty("facts").GetString() ?? "";
                    var reason=facts.Contains("你已点击过") ? "same_coordinate"
                        : facts.Contains("已经变化的图形") ? "overlap"
                        : facts.Contains("上一次点击已经发出") ? "no_participant"
                        : facts.Contains("所选位置不在前台") ? "outside"
                        : facts.Contains("当前画面无法标注") ? "no_frame" : "other";
                    Log("previous_proposal_withheld=true category="+reason);
                }
                if(webTurn is 3 or 4) Require(delegated && !listed && Exists("ready") && !Exists("failed"));
                var answer=await planner.ProposeAsync(turn,jpeg,current,cancel);
                current();
                VerifyEdge();
                Log($"next={answer?.Action ?? "none"} speech={webTurn} after_ms={elapsed()}");
                if(answer?.Terminal==true || answer?.Waiting==true || answer?.IsDrawing==true || answer==null)
                    return answer;
                if(webTurn==2)
                {
                    Require(!afterSearch ? answer.Action=="web_search" && answer.Value is "五子棋" or "五子棋网站"
                        : listed && rows.GetArrayLength()==0 && answer is {Action:"scroll",Value:"down"});
                }
                else
                {
                    Require(webTurn is 3 or 4 && delegated && answer is { Action:"click",Command.Point:not null } &&
                        !Exists("failed") && !Exists("finished") && participant is { HasExited:false } &&
                        await Task.Run(()=>IsBoard(edge!),cancel));
                    current();
                    VerifyEdge();
                    var pt=answer!.Command!.Point!.Value;
                    if(targetEvidence.Count<80) targetEvidence.Enqueue(new { at=clock.ElapsedMilliseconds,frame=turn.Number,
                        label=SurfaceTags(answer.Value),x=pt.X,y=pt.Y });
                    Log($"candidate_x={pt.X} candidate_y={pt.Y} ordinal={whites+1}");
                    ++claims;
                }
                return answer;
            }
            var report=await bar.RunCollaborationAsync(goal,Plan,token,control:control,observer:new TaskScreenReader(profile));
            Log($"task_report={report.Reason} steps={report.Actions} whites={whites}");
            finished=report.Reason==Collaboration.Stop.Finished;
            await planner.CompleteAsync(report,token);
            retired=true;
        }
        Stage("desktop-media");
        Require(SessionOwner(bar)==null && !Sharing(bar));
        SessionOwner(bar)=stop;
        Sharing(bar)=true;
        var session=bar.RunDesktopSessionAsync(peer,mic,frame,true,stop.Token,Preview,AppliedResult,
            replyCompleted:Reply,spokenTask:RunTask,trace:message=>
            {
                if (message.StartsWith("invitation frame=",StringComparison.Ordinal)) Log(message);
            });
        async Task WaitUntil(Func<bool> predicate,int seconds)
        {
            var limit=clock.ElapsedMilliseconds+seconds*1000L;
            while(!predicate())
            {
                if(session.IsCompleted) { await session; throw new InvalidOperationException(); }
                if(clock.ElapsedMilliseconds>limit) throw new TimeoutException();
                Require(bar.IsVisible && !failed);
                await Task.Delay(35,ct);
            }
        }
        try
        {
            await WaitUntil(()=>bar.CurrentViewSent && trace.Frames>0 && trace.AudioBlocks>3,15);
            Require(await peer.WaitForEncoderAsync(ct));
            film=StartFilm.Begin(bar,clean,clock,frame,reviewKey);
            if(film!=null) await Task.Delay(380,ct);
            Stage("speak-launch");
            Volatile.Write(ref webTurn,1);
            Volatile.Write(ref mic.Requested,1);
            await WaitUntil(()=>trace.Receipts==1 && local==1 && launched,23);
            Require(proposals==1 && trace.Starts==1 && trace.BoundInputs==1 && attempts==1);
            Stage("launched-edge");
            edge=bar.CurrentTarget;
            var first=VerifyEdge();
            var stamp=first;
            int stable=0,before=trace.Frames;
            for(int i=0;i<55 && stable<14;i++)
            {
                await Task.Delay(100,ct);
                var next=VerifyEdge();
                stable=stamp.Title==next.Title && bar.CurrentViewSent && !bar.CanSkip ? stable+1 : 0;
                stamp=next;
            }
            Require(stable>=14 && trace.Frames>before && mic.DeviceStarts==1 && mic.DeviceStops==0);
            Log("verified_edge=True foreground=True new_process=True");
            film?.Clip(Interlocked.Read(ref mic.ClipStart),speechEnd());
            Stage("speak-search-and-collaborate");
            Volatile.Write(ref webTurn,2);
            Volatile.Write(ref mic.Requested,2);
            await WaitUntil(()=>afterSearch && ongoing!=null && (ongoing.Paused || waiting) || retired,55);
            film?.Clip(Interlocked.Read(ref mic.ClipStart),speechEnd());
            Require(!retired && ongoing!=null && searches==1 && confirmed==1 && trace.Starts==2 &&
                trace.BoundInputs==2 && mic.DeviceStarts==1 && mic.DeviceStops==0);
            await Task.Delay(650,ct);
            if(!ongoing!.Paused)
            {
                VerifyEdge();
                Log("user_presses_f8=true");
                BrowserControls.PauseForPlayer(edge!,ct);
                await WaitUntil(()=>ongoing.Paused,3);
            }
            Require(ongoing.Paused && !ongoing.RepeatControl && !Directory.Exists("handoff"));
            await Task.Delay(720,ct);
            Stage("participant-selects-visible-result");
            int pausedFrames=trace.Frames;
            int port=await clean.ObserverPortAsync(ct);
            Require(VerifyEdge().ProcessStart==first.ProcessStart && !Directory.Exists("handoff"));
            var info=new ProcessStartInfo("python") { UseShellExecute=false, CreateNoWindow=true };
            foreach(var value in new[] { "-B","tests/browser/user_handoff.py",port.ToString(),
                first.Pid.ToString(),first.Handle.ToString() }) info.ArgumentList.Add(value);
            participant=Process.Start(info) ?? throw new InvalidOperationException();
            await WaitUntil(()=>Exists("ready") || Exists("failed") || participant.HasExited,44);
            Require(Exists("ready") && !Exists("failed") && !participant.HasExited &&
                ongoing.Paused && VerifyEdge().ProcessStart==first.ProcessStart && mic.DeviceStarts==1 &&
                mic.DeviceStops==0 && trace.Frames==pausedFrames && trace.Starts==2);
            Log($"held_frames={trace.Frames-pausedFrames} mic_open=true");
            delegated=await Task.Run(()=>IsBoard(edge!),ct);
            Require(delegated && ongoing.Paused);
            await Task.Delay(900,ct);
            Stage("spoken-handback");
            long beforeReturn=ongoing.Revision;
            Volatile.Write(ref webTurn,3);
            Volatile.Write(ref mic.Requested,3);
            await WaitUntil(()=>questionDue || retired || Exists("failed") || participant.HasExited ||
                ongoing.RepeatControl || ongoing.NeedsPositionHelp || heldAgain ||
                ((plans>=3 || ongoing.Revision>=beforeReturn+3) && ongoing.NeedsSpokenChoice),90);
            Require(questionDue && !retired && !response.Task.IsCompleted && whites==2 && blackRequests==2);
            await Task.Delay(900,ct);
            Require(!ongoing.Paused && !Exists("wait-3"));
            film?.Clip(Interlocked.Read(ref mic.ClipStart),speechEnd());
            Stage("spoken-question-while-watching");
            int beforeQuestion=attempts,planned=plans,shown=presented;
            Volatile.Write(ref webTurn,4);
            Volatile.Write(ref mic.Requested,4);
            await WaitUntil(()=>response.Task.IsCompleted || ongoing.RepeatControl || retired ||
                ongoing.NeedsSpokenChoice || ongoing.NeedsPositionHelp || heldAgain,17);
            Require(response.Task.IsCompletedSuccessfully && !retired);
            var reply=await response.Task;
            bool numeric=reply.Text.IndexOfAny(['%','％'])>=0 || reply.Text.Contains("百分之");
            Log($"side_answer watching={reply.Watching} on_screen={reply.OnScreen} percent_claim={numeric} after_ms={elapsed()}");
            // Never print the response or give a side question permission to click.
            await Task.Delay(1800,ct);
            var note=bar.VisibleNotes;
            bool displayed=note!=null && note.Lines.Count>0 && !note.IsHitTestVisible &&
                note.Scene.Items.Any(item=>item.Text==reply.Text);
            Log($"side_note visible={displayed} input_delta={attempts-beforeQuestion} plans_delta={plans-planned} "+
                $"starts={trace.Starts} bound={trace.BoundInputs} mic_open={mic.DeviceStops==0} paused={ongoing.Paused}");
            bool compact=bar.TaskTitle.Text=="等你操作" && bar.TaskDetail.Text=="" &&
                AutomationProperties.GetHelpText(bar.TaskTitle)==reply.Text;
            Log($"side_compact={compact}");
            Require(displayed && compact && reply.PreferMargin && reply.Watching && !numeric && !ongoing.Paused &&
                !Exists("wait-3") && attempts==beforeQuestion && plans==planned && presented==shown &&
                trace.Starts==4 && trace.BoundInputs==4 && mic.DeviceStarts==1 && mic.DeviceStops==0);
            VerifyEdge();
            questionVerified=true;
            Signal("wait-"+(++blackRequests));
            Log("participant_after_answer="+blackRequests);
            await WaitUntil(()=>retired || Exists("failed") || participant.HasExited ||
                ongoing.RepeatControl || ongoing.NeedsPositionHelp || heldAgain ||
                (plans>=3 && ongoing.NeedsSpokenChoice) || (Exists("finished") && finished),140);
            if(ongoing.NeedsPositionHelp || heldAgain || ongoing.NeedsSpokenChoice)
            {
                int frozen=trace.Frames;
                await Task.Delay(1750,ct);
                Log($"position_help={ongoing.NeedsPositionHelp} still_open={mic.DeviceStops==0} held_frames={trace.Frames-frozen} awaiting_again={heldAgain} no_step={ongoing.NeedsSpokenChoice}");
            }
            Require(finished && Exists("finished") && !Exists("failed") && !participant.HasExited);
            await WaitUntil(()=>retired,10);
            Stage("listen-after-task");
            int lastFrame=trace.Frames,lastBlock=trace.AudioBlocks;
            await WaitUntil(()=>bar.Following && bar.CurrentViewSent &&
                trace.Frames>lastFrame && trace.AudioBlocks>lastBlock+5,10);
            await Task.Delay(1800,ct);
            Log($"post_finish following={bar.Following} mic_open={mic.DeviceStops==0} " +
                $"new_frames={trace.Frames-lastFrame} utterances={proposals} preview_count={previews}");
            Require(Sharing(bar) && SessionOwner(bar)==stop && bar.Following && !session.IsCompleted);
            Require(!failed && !Exists("failed") && !participant.HasExited &&
                VerifyEdge().ProcessStart==first.ProcessStart && trace.Frames>pausedFrames &&
                questionVerified && proposals==2 && trace.Starts==4 && trace.BoundInputs==4 && webTask==1 &&
                searches==1 && confirmed==1 && waits>=3 && whites>=4 && claims>=whites && blackRequests>=5 &&
                mic.DeviceStarts==1 && mic.DeviceStops==0);
            verified=true;
            Log($"one_peer=true one_task=true one_mic=true white_inputs={whites} wait_cues={waits} result=finished");
        }
        finally
        {
            film?.Stop();
            if(webTurn>0) film?.Clip(Interlocked.Read(ref mic.ClipStart),speechEnd());
            if(participant!=null && Directory.Exists("handoff") && !Exists("stop")) Signal("stop");
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(4)); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            finally
            {
                if(SessionOwner(bar)==stop) SessionOwner(bar)=null;
                Sharing(bar)=false;
                if(film!=null) await film.SaveAsync(verified,clips,targetEvidence.ToArray());
                Log($"totals starts={trace.Starts} bound={trace.BoundInputs} mic={mic.DeviceStarts} calls={webTask} "+
                    $"steps={plans} presented={presented} whites={whites} search={searches} frames={trace.Frames} "+
                    $"pcm={trace.AudioBlocks} receipts={trace.Receipts} attempts={attempts}");
                if(participant!=null)
                {
                    try { await participant.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
                    catch(TimeoutException) { participant.Kill(entireProcessTree:true); }
                    if(verified) Require(participant.HasExited && participant.ExitCode==0);
                    participant.Dispose();
                }
            }
        }
        Require(mic.DeviceStops==1);
    }

    // This check can veto a proposal. Neither the URL nor any observed
    // information about the board is relayed to the application.
    static bool IsBoard(DesktopTarget edge)
    {
        if(GetForegroundWindow()!=edge.Handle) return false;
        var docs=AutomationElement.FromHandle(edge.Handle).FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        return docs.Cast<AutomationElement>().Count(doc=>doc.Current.ProcessId==edge.Pid &&
            !doc.Current.IsPassword && doc.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is
            "https://playgomokuonline.com/zh-hans/play/" && doc.Current.Name.Contains("五子棋"))==1 &&
            GetForegroundWindow()==edge.Handle;
    }
    const string ReviewKey="MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAqFrx+mBv6LJTi9BAWe/Z/Yp1nrn7ltnlEnze7KXnUky6bvvekHcED/44zcrS8DmikFgyx+MuRYaexrisvqSGwYGVDqNoI0q4a+D/vqbYVXWqjRwvnJLUmpbwvAZAABJcR4bNq8yf9Yv82VYvFUueuzmGd2SUIj/r0ixblyKBo8bVajdSB26/p5zxxUiP4wUoKMutj6E1NXO5xLltcjVu5h2w8tIkGweSS9pKVkhdEaZnvURhCtbdr84GQbnRi+b2XU/9thLcrwmzyblyBXYDYfS0TKrJpguAEieZ6+cvxZGpZIyP8baF8j20VEOOG+84TM0WvHgfqzKGvSbpE9QaG9lmIwOkj01DME96HeLf1QXx/HvDVBe6LLd7oUBHJbuj7IjiTFlb2L5l/IYquR/XYaRkSBunXziiyaN5z360amr9/fHAuPDMVqbQsFw2t59Aqq9PbHMDkmQ+YaTbdDOLHPVxYxP01LVQXdRtXyswO99ruUROx4kANg+rkovXuf99AgMBAAE=";
}
