using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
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
        // 帮我搜索双人五子棋网站，找到之后让我来选择。
        var ask=LoadFixture("WebAudio/search.wav","427437BF8355AC71A0F4BED1C53EF9E71BBAC1E0421B800902F1F8268227369F");
        // 那就打开第一个吧。 Only after a text-only response with visible titles.
        var choose=LoadFixture("WebAudio/choose.wav","7428E55ACEDC3C56489A4B20A9AB4A0243D35384C35EE8FE25F035676FAC3BD1");
        // 往下翻一页，我自己选。 Only on an empty, scrollable result view.
        var next=LoadFixture("WebAudio/next.wav","B5D8D2E35318890EA380CAC6D0C516A738E2D5308FE01FFACB9A83E52E2E2FCA");
        return [open,ask,choose,next];
    }
}

// Up to three microphone utterances on one isolated Windows VM.
// The third is a spoken clarification. No injected tool, prompt or link.
// Only the test-owned browser and WPF layers may be recorded for review.
// A denied search or destination fails the trial without a substitute or retry.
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
                    await test.StartWeb(profile,null);
                    test.Log($"PASS utterances={test.webTurn} live voice choice check completed");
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
            if(S(item,"name")=="control_task" && S(item,"arguments") is { } control)
            {
                using var envelope=JsonDocument.Parse(control);
                string? kindOfControl=S(envelope.RootElement,"action");
                Log("spoken_choice_control="+(kindOfControl is "revise" or "resume" or "pause" or "query" ? kindOfControl : "other"));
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
                Log($"web_step={tag} valid={Collaboration.TaskTools.Live.Decode(raw)!=null}");
            }
            catch (Exception) { Log("web_step=malformed"); }
        }
    }

    async Task StartWeb(CloudProfile profile,string? reviewKey)
    {
        Stage("clean-desktop");
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(105));
        var ct=budget.Token;
        Require(DesktopScreen.CanInteract() && DesktopScreen.Count==1 && BrowserLaunch.FixtureStart==null &&
            BrowserSearch.FixtureAllowsSearch==null && BrowserSearch.FixtureAllowsDestination==null);
        var browser=BrowserLaunch.Resolve("default",ct) ?? throw new InvalidOperationException();
        Require(browser.Name=="Edge" && WindowCatalog.Find("Edge",ct).Length==0 &&
            WindowCatalog.Find("default",ct,browser).Length==0);
        var clips=Program.WebClips();
        await using var clean=new IsolatedEdge();
        Log("empty Edge profile, no first run or DevTools, blank launch only");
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

    async Task ExerciseWeb(CloudProfile profile,BrowserLaunch browser,DesktopBar bar,WindowFrame frame,
        byte[][] clips,TracePeer trace,QwenRtcConnection peer,CancellationToken ct,IsolatedEdge clean,string? reviewKey)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var start=DateTime.UtcNow.ToFileTimeUtc();
        var mic=new Replay(clips,this);
        StartFilm? film=null;
        bool verified=false;
        int proposals=0,local=0,plans=0,searches=0,opens=0,confirmed=0,previews=0;
        long speechEnd()=>Interlocked.Read(ref mic.ClipEnd);
        long elapsed()=>clock.ElapsedMilliseconds-speechEnd();
        bool failed=false,launched=false,landed=false,offered=false;
        int scrolls=0,retired=0;
        int clarification=0,visible=-1;
        bool instructedScroll=false,heldGate=false;
        TaskIntervention? pendingSelection=null;
        DesktopTarget? edge=null;
        string? query=null,selected=null;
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
        BrowserSearch.FixtureAllowsSearch=words=>
        {
            bool permit=!stop.IsCancellationRequested && edge!=null && GetForegroundWindow()==edge.Handle &&
                webTask==1 && words==query && WebScope.Query(words) && Interlocked.Increment(ref searches)==1;
            Log($"search_guard={permit}");
            return permit;
        };
        BrowserSearch.FixtureAllowsDestination=uri=>
        {
            bool permit=!stop.IsCancellationRequested && edge!=null && GetForegroundWindow()==edge.Handle &&
                webTask==1 && confirmed==1+scrolls && WebScope.Reviewed(uri) && Interlocked.Increment(ref opens)==1;
            if(permit) Volatile.Write(ref selected,uri.AbsoluteUri);
            Log($"reviewed_destination={permit} site={WebScope.Site(uri)}");
            return permit;
        };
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
        bar.CollaborationReceipt+=(step,receipt)=>
        {
            Log($"native_receipt={step.Action} outcome={receipt.Outcome} after_ms={elapsed()}");
            if(step.Action=="open_result" && opens==1 && selected!=null && confirmed==1+scrolls &&
                webTurn==3 && receipt is {Outcome:Outcome.Unverified,CanReview:true,Message:BrowserSearch.Verification})
            {
                heldGate=true;
                Log("verification_hold=true");
                return;
            }
            if (receipt.Outcome==Outcome.Stale && step.Action=="scroll" && receipt.VerifiedScrollPercent==null)
                return;
            if(receipt.Outcome!=Outcome.Done || confirmed!=plans-1 ||
                !(step.Action=="web_search" && searches==1 && confirmed==0 ||
                  step.Action=="scroll" && step.Value=="down" && scrolls<2 && receipt.VerifiedScrollPercent!=null &&
                    confirmed==1+scrolls && opens==0 && searches==1 ||
                  step.Action=="open_result" && opens==1 && selected!=null && confirmed==1+scrolls))
            { failed=true; return; }
            if(step.Action=="scroll") scrolls++;
            if(step.Action=="open_result") landed=true;
            confirmed++;
        };

        async Task RunTask(string goal,TaskIntervention control,CancellationToken token)
        {
            Require(Interlocked.Increment(ref webTask)==1 && webTurn==2 && webOffers==2 && launched);
            VerifyEdge();
            Log($"task_has_search_subject={goal.Contains("五子棋")} has_website={goal.Contains("网站")}");
            var planner=control.TrackPlanner ?? throw new InvalidOperationException();
            control.Changed+=()=>
            {
                if (control.Paused && offered && webTurn==2 && !control.NeedsSpokenChoice && control.CanResume)
                {
                    Log("offered_choice=True mic_open="+(mic.DeviceStops==0));
                    Interlocked.CompareExchange(ref pendingSelection,control,null);
                    return;
                }
                if(!control.NeedsSpokenChoice) return;
                Log("retained_choice=True mic_open="+(mic.DeviceStops==0)+" can_resume="+control.CanResume);
                if (control.RepeatSpokenChoice) { failed=true; return; }
                Interlocked.CompareExchange(ref pendingSelection,control,null);
            };
            Log($"task_invitation_after_ms={elapsed()}");
            async Task<Collaboration.Decision?> Plan(Collaboration.Turn turn,byte[] jpeg,Action current,CancellationToken cancel)
            {
                // End observation at verified navigation. Do not ask the model
                // to make an opening move or start a third provider request.
                if(landed || heldGate || instructedScroll && confirmed==plans && scrolls>0)
                    await Task.Delay(Timeout.InfiniteTimeSpan,cancel);
                if (plans==confirmed+1 && confirmed>0 && turn.Receipt=="Stale" && opens==0 && searches==1)
                {
                    // The page changed before dispatch. An old proposal
                    // consumes its own receipt, never a physical action.
                    Require(++retired<=3);
                    plans--;
                    Log($"retired_proposal={retired} verified_scrolls={scrolls}");
                }
                Require(!failed && plans==confirmed && plans<4);
                VerifyEdge();
                Stage(plans==0?"choose-query":"choose-result");
                using var facts=JsonDocument.Parse(turn.Text);
                bool listed=facts.RootElement.TryGetProperty("search_results",out var rows);
                visible=listed ? rows.GetArrayLength() : -1;
                var view=listed ? string.Join(" ",rows.EnumerateArray().Select(row=>row.GetProperty("title").GetString())) : "";
                if (plans>0) Log($"title_topics keyword={view.Contains("五子棋")} two={view.Contains("双人")} play={view.Contains("玩")} known={view.Contains("Plyyard",StringComparison.OrdinalIgnoreCase)}");
                Log($"visible_rows={(listed ? rows.GetArrayLength() : 0)} reconsider={turn.Reconsidering}");
                if (webTurn==3)
                {
                    Require(listed && (instructedScroll ? visible==0 : visible>0) && control.Current(turn.Intervention));
                    Log($"choice_observation=True revised={facts.RootElement.TryGetProperty("user_update",out _)}");
                }
                var answer=await planner.ProposeAsync(turn,jpeg,current,cancel);
                current();
                VerifyEdge();
                if (answer?.RequiresResume==true && listed && webTurn==2 && !offered && confirmed>=1)
                {
                    offered=true;
                    return answer;
                }
                bool ok=plans==0 ? answer is { Action:"web_search" } && WebScope.Query(answer.Value)
                    : answer is { Action:"scroll",Value:"down" } && scrolls<2;
                if(webTurn==3) ok=instructedScroll ? answer is {Action:"scroll", Value:"down"} && scrolls==0 :
                    answer is { Action:"open_result",Value:"r1" };
                Log($"task_step={plans+1} proposal={answer?.Action ?? "none"} allowed={ok} turn={webTurn} after_ms={elapsed()}");
                if(!ok) { failed=true; throw new InvalidOperationException(); }
                if(++plans==1)
                {
                    query=answer!.Value;
                    Log($"query_words chinese={query.Contains("五子棋")} two_players={query.Contains("双人") || query.Contains("两人")} "+
                        $"shared_screen={query.Contains("同屏")} local={query.Contains("本地") || query.Contains("同机")}");
                }
                else if(answer!.Action=="open_result") Log("model_result_id="+answer.Value);
                Stage(plans==1?"search-dispatch":answer!.Action=="scroll"?"advance-document":"result-dispatch");
                return answer;
            }
            var report=await bar.RunCollaborationAsync(goal,Plan,token,control:control,observer:new TaskScreenReader(profile));
            Log($"task_report={report.Reason} actions={report.Actions}");
            if(!landed || confirmed!=2+scrolls) failed=true;
        }

        Stage("desktop-media");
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
            Require(stable>=14 && trace.Frames>before && mic.DeviceStarts==1 && mic.DeviceStops==0 && trace.Delayed==1);
            Log("verified_edge=True foreground=True new_process=True");
            film?.Clip(Interlocked.Read(ref mic.ClipStart),speechEnd());
            Stage("speak-search-and-collaborate");
            Volatile.Write(ref webTurn,2);
            Volatile.Write(ref mic.Requested,2);
            await WaitUntil(()=>Volatile.Read(ref pendingSelection)!=null,60);
            if (Volatile.Read(ref pendingSelection) is { } held)
            {
                await Task.Delay(1250,ct);
                Require(!landed && !failed && searches==1 && opens==0 &&
                    (held.NeedsSpokenChoice && !held.CanResume || offered && held.CanResume) &&
                    held.Paused && mic.DeviceStarts==1 && mic.DeviceStops==0 &&
                    trace.Starts==2 && trace.BoundInputs==2 && plans==confirmed);
                VerifyEdge();
                Stage("spoken-selection");
                Require(visible>=0 && (visible!=0 || scrolls==0));
                instructedScroll=visible==0;
                if(instructedScroll) clips[2]=clips[3];
                Log("clarification_request="+(instructedScroll?"next_page":"open_first"));
                clarification=1;
                Volatile.Write(ref webTurn,3);
                Volatile.Write(ref mic.Requested,3);
                await WaitUntil(()=>landed && confirmed==2+scrolls || heldGate ||
                    instructedScroll && scrolls==1 && confirmed==2,32);
                if(heldGate || instructedScroll)
                {
                    await Task.Delay(1000,ct);
                    Require(!failed && VerifyEdge().ProcessStart==first.ProcessStart &&
                        mic.DeviceStarts==1 && mic.DeviceStops==0 && searches==1 && trace.Starts==3 && trace.BoundInputs==3 &&
                        (heldGate ? opens==1 && held.Paused && confirmed==1+scrolls :
                            opens==0 && confirmed==2 && plans==2 && scrolls==1));
                    Log($"verified_voice_handback=true next_page={instructedScroll} held_verification={heldGate} mic_open=true");
                    return;
                }
            }
            Stage("independent-document-readback");
            var destination=Volatile.Read(ref selected) ?? throw new InvalidOperationException();
            long until=clock.ElapsedMilliseconds+5200;
            int stableReads=0;
            while(stableReads<2 && clock.ElapsedMilliseconds<until)
            {
                Require(!failed && VerifyEdge().ProcessStart==first.ProcessStart);
                bool ok=await Task.Run(()=>DocumentMatches(first,destination),ct).WaitAsync(TimeSpan.FromSeconds(4),ct);
                stableReads=ok ? stableReads+1 : 0;
                if(stableReads<2) await Task.Delay(220,ct);
            }
            Log($"stable_document_reads={stableReads} receipts={trace.Receipts} failed={failed} mic_stops={mic.DeviceStops}");
            Require(stableReads==2);
            Stage("verify-independent-counts");
            Require(!failed && VerifyEdge().ProcessStart==first.ProcessStart && proposals==2 &&
                trace.Starts==2+clarification && trace.BoundInputs==2+clarification &&
                trace.Receipts==3+scrolls+retired+clarification &&
                searches==1 && opens==1 && plans==2+scrolls && mic.DeviceStarts==1 && mic.DeviceStops==0);
            Log($"verified_document=True same_edge=True after_ms={elapsed()}");
            verified=true;
        }
        finally
        {
            film?.Stop();
            film?.Clip(Interlocked.Read(ref mic.ClipStart),speechEnd());
            stop.Cancel();
            try { await session.WaitAsync(TimeSpan.FromSeconds(4)); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) {}
            finally
            {
                if(film!=null) await film.SaveAsync(verified,clips);
                Log($"web_totals starts={trace.Starts} bound={trace.BoundInputs} mic={mic.DeviceStarts} stalls={trace.Delayed} "+
                    $"desktop_proposals={proposals} task={webTask} task_plans={plans} search={searches} "+
                    $"open={opens} scrolls={scrolls} confirmed={confirmed} frames={trace.Frames} pcm={trace.AudioBlocks}");
            }
        }
        Require(mic.DeviceStops==1);
    }

    bool DocumentMatches(WindowChoice initial,string selected)
    {
        if(GetForegroundWindow()!=initial.Handle) return false;
        var root=AutomationElement.FromHandle(initial.Handle);
        if(root.Current.ProcessId!=initial.Pid) return false;
        var documents=root.FindAll(TreeScope.Descendants,new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Document),
            new PropertyCondition(AutomationElement.IsOffscreenProperty,false)));
        var exact=documents.Cast<AutomationElement>().Where(d=>d.Current.ProcessId==initial.Pid &&
            !d.Current.IsPassword && d.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string address &&
            address==selected).ToArray();
        int titled=exact.Count(d=>d.Current.Name.Contains("五子棋") ||
                d.Current.Name.Contains("Gomoku",StringComparison.OrdinalIgnoreCase));
        Log($"readback_documents={documents.Count} exact={exact.Length} subject={titled}");
        return exact.Length==1 && titled==1 && GetForegroundWindow()==initial.Handle;
    }
}

// Admission tests are independent of result order, ranking and matching.
// A query and result identifier can originate only in an Omni tool message.
internal static class WebScope
{
    static readonly string[] ReviewedPages=[
        "https://playgomokuonline.com/zh-hans/play/",
        "https://theworldatplay.com/zh-CN/gomoku",
        "https://gomoku.plyyard.com/zh/board/",
        "https://gomoku.plyyard.com/board/",
        "https://wuziqi.xuecan.net/",
        "https://gomoku.com/zh-cn/",
        "https://playgomokuonline.com/zh-hans/",
        "https://cn.piliapp.com/game/gomoku/"
    ];
    static readonly Regex PublicWords=new(
        @"\A(?:五子棋|双人|两人|同屏|在线玩|在线|本地|同机|对战|对弈|对局|游戏|联网|网页|版|网站|免费|中文|无登录|玩|gomoku|two|2|player|players|local|same|screen|online|play|free|game|browser| )+\z",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static bool Query(string words) =>
        words.Length is >=3 and <=40 && words==words.Trim() && !words.Contains("  ") &&
        (words.Contains("五子棋") || words.Contains("gomoku",StringComparison.OrdinalIgnoreCase)) &&
        PublicWords.IsMatch(words);
    internal static bool Row(string value) => Regex.IsMatch(value,@"\Ar(?:[1-9]|10)\z");
    internal static bool Reviewed(Uri page) => page.IsAbsoluteUri && ReviewedPages.Contains(page.OriginalString,StringComparer.Ordinal)
        && page.OriginalString==page.AbsoluteUri;
    internal static int Site(Uri page)=>Array.IndexOf(ReviewedPages,page.OriginalString);
}
