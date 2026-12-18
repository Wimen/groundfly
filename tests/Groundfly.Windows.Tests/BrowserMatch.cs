using Groundfly.Core;
using Groundfly.Windows;
using System.Text.Json;
using System.Windows;

static partial class Program
{
    static int CollaborationBoard(bool online,bool cancel,bool interrupt=false,bool vision=false,bool existing=false)
    {
        if (!NotepadJob(online) || cancel && !DayRecorder.Allowed) return 2;
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup+=async (_,_) =>
        {
            try
            {
                await PlayBoardGoal(online,cancel,interrupt,vision,existing);
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                string reason=ex is PracticeFailure ? ex.Message : MossTrial.Category(ex);
                Console.Error.WriteLine($"FAIL / board {reason} at {ex.TargetSite?.Name?.Trim('<','>')}");
                if (!online) Console.Error.WriteLine($"FAIL / offline {ex.GetType().Name} {ex.StackTrace?.Split('\n').FirstOrDefault()?.Split('(')[0].Replace('<','_').Replace('>','_')}");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task<DesktopTarget> UserBrowser(IsolatedEdge edge,CancellationToken ct)
    {
        var app=BrowserLaunch.Resolve("edge",ct) ?? throw new PracticeFailure("expected Edge");
        app.Open();
        Answer($"EDGE {await edge.ObserverPortAsync(ct)}");
        await Expect("READY",ct);
        nint window=Native.GetForegroundWindow();
        if (!edge.Owns(window) || !app.Matches(window)) throw new PracticeFailure("expected the user browser");
        return DesktopTarget.ForDesktop(window);
    }

    static async Task PlayBoardGoal(bool online,bool cancel,bool interrupt,bool vision,bool existing)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(Collaboration.Seconds+35));
        var ct=deadline.Token;
        await using var edge=new IsolatedEdge(observe:true);
        var bar=new DesktopBar(existing ? await UserBrowser(edge,ct) : DesktopTarget.ForDesktop(0));
        MeetingFilm? film=null;
        Clock.Restart();
        try
        {
            bar.Show();
            bar.Activate();
            await Task.Delay(250,ct);
            if (!bar.IsActive || bar.CurrentTarget.Background==existing || edge.Started!=existing)
                throw new PracticeFailure("wrong initial desktop state");
            var speech=!existing && (online || interrupt) ? new MatchSpeech(online,interrupt) : null;
            string replayGoal=existing ? "就在这个棋盘上陪我下一盘五子棋，我先手。" : "打开浏览器，陪我下一盘五子棋，我先手。";
            Mark(existing ? "one invitation on an already open local board, no navigation or selection" : online ? "one voice goal, browser not started, Qwen chooses every following step" :
                "offline replay with fixed decisions, no browser started");
            List<SessionWire> wires=[];
            int hidden=0;
            string? expected=null;
            await using var planner=!online ? null : new QwenCollaboration.Continuous(()=>
            {
                var client=new DashScopeWire();
                IRealtimeWire transport=vision ? new ImageTrial(client,text=>
                {
                    if (expected==null) return false;
                    if (expected!=text) throw new PracticeFailure("mismatched visual observation");
                    expected=null;
                    Interlocked.Increment(ref hidden);
                    return true;
                }) : client;
                var wire=new SessionWire(transport,Mark) { Continuous=true };
                wires.Add(wire);
                Mark($"opening visual connection {wires.Count}");
                return new(wire,t=>ConnectForTest(client,t),client);
            },ct);
            bool site=existing,connected=false,finished=false;
            bool aim=existing && !online && DayRecorder.Allowed;
            int waits=0,handoffs=0,stones=0,proposals=0,claims=0,clicks=0;
            int paintedMoves=0,paintedWaits=0;
            long lastPreview=0,verifiedAt=0;
            Collaboration.Decision? verified=null;
            Rect boardArea=Rect.Empty;
            string? pending=null;
            BrowserControls.Settings? current=null;
            byte[] desktop=SyntheticSurface(false),blank=SyntheticSurface(true);

            byte[] Restricted(CollaborationView scene)
            {
                var target=scene.Target;
                var frame=scene.Frame;
                if (target.Background && !edge.Started && frame==null) return desktop;
                if (!edge.Owns(target.Handle) || !BrowserWindow.IsBrowser(target,true) ||
                    Native.GetForegroundWindow()!=target.Handle || frame?.IsClientCurrent(target)!=true)
                    throw new PracticeFailure("wrong browser source");
                if (!site) return blank;
                current=scene.Page;
                if (current==null || current.Existing!=existing || !frame.Matches(current.Scope))
                    throw new PracticeFailure("wrong site source");
                if (!vision && scene.Board!=null)
                {
                    if (scene.Board.Grid!=frame.Grid) throw new PracticeFailure("unbound grid");
                    return scene.PlanningImage();
                }
                return CollaborationView.Crop(frame,current.Scope,current.Viewport);
            }

            async Task<Collaboration.Decision?> Propose(Collaboration.Turn turn,byte[] jpeg,Action check,CancellationToken token)
            {
                check();
                if (turn.Number!=++proposals || pending!=null || finished)
                    throw new PracticeFailure("unpaired decisions");
                if (turn.Receipt=="Rejected")
                    Mark("an unissued proposal contradicted the page, requesting another observation");
                if (current is { Mode:"与朋友对战" or "本机双人",Size:"15×15",Renju:false } && !connected)
                {
                    var initial=await Task.Run(()=>existing ? ExistingBoard.Observe(bar.CurrentTarget,token,false).Board! :
                        BoardPage.Read(bar.CurrentTarget,token,true),token);
                    if (existing!=initial.Existing) throw new PracticeFailure("wrong observation path");
                    if (initial.Grid.Cells.Any(c=>c!='.')) throw new PracticeFailure("board was not empty");
                    boardArea=new Rect(initial.Position(new(0,0)),initial.Position(new(14,14)));
                    boardArea.Inflate(boardArea.Width/14,boardArea.Height/14);
                    if (online && !existing) film=MeetingFilm.StartMatch(bar.CurrentTarget,initial,bar,Clock);
                    if (!existing) Answer($"EDGE {await edge.ObserverPortAsync(token)}");
                    connected=true;
                }
                if (planner!=null)
                {
                    bool trial=vision && connected;
                    if (trial) expected=turn.Text;
                    var decision=await planner.ProposeAsync(turn,jpeg,check,token);
                    if (decision?.Action=="finish")
                    {
                        var label=BoardTurn.ResultLabel(decision.Value);
                        Mark($"finish label recognized {label!=null}, equivalent {label!=null && label==current?.Result}");
                    }
                    if (trial)
                    {
                        if (expected!=null) throw new PracticeFailure("board facts were not withheld");
                        Mark($"image trial {hidden}, no board facts, proposed {decision?.Action ?? "invalid"}");
                    }
                    return decision;
                }

                // Deliberately fixed, offline transport rehearsal. The real run
                // has no access to this script or to the observer's black moves.
                string[] script=["H8","I8","J8","K8","L8"];
                if ((cancel || interrupt) && turn.Number==6 && turn.Receipt!="Stale")
                    throw new PracticeFailure("old preview had no cancellation receipt");
                // The site still shows a turn after three black stones. An
                // invented victory may not reach the overlay or the executor.
                // A conditional wait shares the original click call. It is
                // still a turn in the rehearsal but never another proposal.
                int number=turn.Number+(existing ? 3 : 0)+handoffs;
                if (!cancel && number==10 && turn.Receipt!="Rejected")
                    throw new PracticeFailure("false finish did not receive its own rejection");
                int sequence=!cancel && number>9 ? number-1 : number;
                var (action,value)=sequence switch
                {
                    9 when number==9 => ("finish","白方获胜！"),
                    1 => ("open_app","edge"),
                    2 => ("visit","playgomokuonline.com"),
                    3 => ("select","与朋友对战"),
                    6 when cancel => ("click","棋盘 G7 白子"),
                    6 when interrupt => ("click","棋盘 H8 白子"),
                    7 when interrupt => ("wait","轮到你了。"),
                    14 => ("finish",existing ? "白棋胜利" : "白方获胜"),
                    int n when n%2==0 => ("wait",stones==0 ? "你先下黑，我执白。" : "轮到你了。"),
                    _ => ("click","棋盘 "+script[stones]+" 白子")
                };
                // Rehearse a legacy click too. The final click carries the
                // condition but a game result must bypass its wait.
                if (action=="click" && stones!=2)
                    return Collaboration.Decision.Decode(JsonSerializer.Serialize(new { steps=new[] { new { action,value,wait_after=true } } }));
                return Collaboration.Decision.Decode(JsonSerializer.Serialize(new { steps=new[] { new { action,value } } }));
            }

            bar.CuePainted+=cue=>
            {
                if (cue.ScreenBounds.IsEmpty || cue.ScreenBounds.IntersectsWith(boardArea) || current==null ||
                    !current.Viewport.Contains(cue.ScreenBounds)) return;
                if (cue.Preview)
                {
                    if (pending==null || cue.Text!=$"我下 {pending}。") return;
                    lastPreview=cue.FirstPaint;
                    if (bar.TaskMic.IsVisible!=(speech!=null) || bar.SharingNotice.IsVisible)
                        throw new PracticeFailure("wrong microphone status or duplicate disclosure");
                    paintedMoves++;
                    speech?.InterruptPreview();
                    Mark("painted the proposed white cell beside the board");
                }
                else if (!finished)
                {
                    paintedWaits++;
                    Mark("painted the waiting instruction beside the board");
                }
            };
            bar.DispatchStarted+=m=>
            {
                Interlocked.Increment(ref claims);
                if (m.Board!=null) Interlocked.Increment(ref clicks);
            };
            void Invite()
            {
                if (!connected || waits!=stones || current is not { Turn:"黑方回合",Result:null } || pending!=null)
                    throw new PracticeFailure("unverified, late or duplicate player turn");
                waits++;
                if (interrupt && waits==2) speech!.EndGame();
                else if (!aim || waits!=1) Answer("WAIT");
            }
            bar.CollaborationHandoff+=move=>
            {
                if (!ReferenceEquals(verified,move) || !move.WaitAfter || verifiedAt==0 ||
                    bar.TaskTitle.Text!="轮到你了" || bar.ActiveTaskCue is not { Preview:false,Text:"轮到你了。" })
                    throw new PracticeFailure("wrong click or missing handoff cue");
                handoffs++;
                Mark($"conditional handoff {handoffs}, {Environment.TickCount64-verifiedAt} ms after verified move");
                Invite();
            };
            bar.CollaborationStep+=step=>
            {
                Mark($"proposal {proposals} {step.Action}");
                if (existing && step.Action is not ("click" or "wait" or "finish"))
                    throw new PracticeFailure("unexpected action on the open board");
                switch (step.Action)
                {
                    case "open_app" when !edge.Started && proposals==1 && step.Value=="edge": break;
                    case "visit" when edge.Started && !site: break;
                    case "select" when site && !connected: break;
                    case "wait":
                        if (waits==0 && !step.Value.Contains('黑') && !step.Value.Contains("先"))
                            throw new PracticeFailure("no invitation to play first");
                        Invite();
                        break;
                    case "click" when connected && waits==stones+1 && current is { Turn:"白方回合",Result:null } &&
                        BoardPoint.Parse(step.Value) is { Color:'W' } point:
                        pending=point.Cell;
                        Mark($"white proposal {pending}, conditional wait {step.WaitAfter}");
                        break;
                    case "finish" when connected && current?.Result is { } result && stones>=4:
                        if (BoardTurn.ResultLabel(step.Value)!=result)
                            throw new PracticeFailure("winner not stated in finish");
                        finished=true;
                        break;
                    default: throw new PracticeFailure("unexpected decision or wrong side");
                }
            };
            bar.CollaborationReceipt+=(step,receipt)=>
            {
                var outcome=receipt.Outcome;
                Mark($"{step.Action} receipt {outcome}");
                if ((interrupt && pending!=null || cancel && pending=="H8") &&
                    step.Action=="click" && outcome==Outcome.Stale &&
                    clicks==0 && paintedMoves==1 && bar.TaskResume.IsEnabled && !bar.Highlighted)
                {
                    pending=null;
                    return;
                }
                if (outcome!=Outcome.Done) throw new PracticeFailure("action not verified");
                if (step.Action=="visit") site=true;
                if (step.Action!="click") return;
                if (paintedMoves!=stones+(interrupt?2:1) || paintedWaits!=waits || lastPreview==0 ||
                    Environment.TickCount64-lastPreview < DesktopBar.MoveNoticeMs-30)
                    throw new PracticeFailure("move lacked a readable on-board preview");
                if (pending==null || pending!=BoardPoint.Parse(step.Value)?.Cell || cancel)
                    throw new PracticeFailure("wrong click receipt");
                Mark($"board evidence {receipt.BoardEvidence}");
                if (receipt.BoardEvidence==BoardEvidence.None ||
                    receipt.BoardEvidence==BoardEvidence.Pixels && bar.TaskTitle.Text!=$"已下 {pending}" ||
                    receipt.BoardEvidence==BoardEvidence.ResultOnly && (!existing || bar.TaskTitle.Text!="正在核对结果") ||
                    receipt.BoardEvidence==BoardEvidence.MoveList && existing ||
                    stones<4 && receipt.BoardEvidence!=BoardEvidence.Pixels)
                    throw new PracticeFailure("inconsistent board evidence or immediate feedback");
                stones++;
                verified=step;
                verifiedAt=Environment.TickCount64;
                Answer("STONE "+pending);
                pending=null;
            };

            async Task<Collaboration.Report> Start()
            {
                if (speech==null) return await bar.RunCollaborationAsync(replayGoal,Propose,ct,Restricted);
                Collaboration.Report? result=null;
                await speech.Run(bar,async (goal,control,token)=>
                {
                    if (edge.Started) throw new PracticeFailure("early browser launch");
                    using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token,planner?.Token ?? ct);
                    result=await bar.RunCollaborationAsync(goal,Propose,lifetime.Token,Restricted,control);
                },ct);
                if (interrupt && result==null) return new(Collaboration.Stop.Unchanged,proposals,clicks,waits);
                return result ?? throw new PracticeFailure("missing visual result");
            }
            var run=Start();
            if (aim)
            {
                while (!run.IsCompleted && waits==0) await Task.Delay(15,ct);
                var until=Environment.TickCount64+2600;
                bool reverse=false;
                while (!run.IsCompleted && Environment.TickCount64<until)
                {
                    FloatingTests.MoveDuringBoardPreview(bar.CurrentTarget,reverse);
                    reverse=!reverse;
                    await Task.Delay(12,ct);
                }
                if (run.IsCompleted) await run;
                if (proposals!=1 || waits!=1 || clicks!=0 || !bar.IsVisible || run.IsCompleted)
                    throw new PracticeFailure("movement during a player turn interrupted the game");
                Mark("PASS / prolonged pointer movement on a user turn, still waiting without another proposal");
                Answer("WAIT");
            }
            if (cancel)
            {
                while (!run.IsCompleted && (bar.ActiveTaskCue?.Preview!=true || paintedMoves==0)) await Task.Delay(10,ct);
                if (run.IsCompleted) await run;
                if (paintedMoves!=1 || paintedWaits!=1 || !bar.Highlighted || !bar.CollaborationOpen || !edge.Owns(bar.CurrentTarget.Handle) ||
                    waits!=1 || stones!=0 || pending==null || clicks!=0)
                    throw new PracticeFailure("no cancellable white preview");
                FloatingTests.MoveDuringBoardPreview(bar.CurrentTarget);
                while (!run.IsCompleted && !bar.TaskResume.IsEnabled) await Task.Delay(15,ct);
                if (run.IsCompleted) await run;
                await Task.Delay(DesktopBar.MoveNoticeMs+300,ct);
                if (run.IsCompleted || !bar.TaskResume.IsVisible || !bar.TaskResume.IsEnabled ||
                    bar.Highlighted || clicks!=0 || pending!=null || proposals!=5)
                    throw new PracticeFailure("handover did not discard and pause the old point");
                var location=bar.TaskResume.PointToScreen(new Point(bar.TaskResume.ActualWidth/2,bar.TaskResume.ActualHeight/2));
                await FloatingTests.ClickAt(Environment.ProcessId,(int)location.X,(int)location.Y);
                while (!run.IsCompleted && paintedMoves<2) await Task.Delay(15,ct);
                if (run.IsCompleted) await run;
                if (pending!="G7" || clicks!=0 || bar.TaskResume.IsEnabled || proposals!=6 || paintedMoves!=2)
                    throw new PracticeFailure("resume did not reobserve and obtain a new point");
                Mark("PASS / pointer takeover retired H8, manual resume acquired G7, neither issued");
                FloatingTests.BrowserEscape(bar.CurrentTarget);
                try { await run.WaitAsync(TimeSpan.FromSeconds(3),ct); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                if (bar.IsVisible || clicks!=0 || stones!=0) throw new PracticeFailure("preview was issued after Escape");
                Answer("CANCELLED");
            }
            else if (interrupt)
            {
                await run;
                if (bar.IsVisible || clicks!=1 || stones!=1 || paintedMoves!=2 || pending!=null || waits!=2 || finished)
                    throw new PracticeFailure("voice cancellation or fresh move mismatch");
                Mark("PASS / voice interruption cleared the first preview, resumed on a new observation and stopped after one move");
                Answer("STOPPED");
            }
            else
            {
                var report=await run;
                Mark($"report {report.Reason}, views {report.Frames}, actions {report.Actions}, waits {report.Waits}, conditional {report.Handoffs}");
                if (!finished || report.Reason!=Collaboration.Stop.Finished || report.Frames!=proposals ||
                    report.Handoffs!=handoffs || !online && handoffs!=3 ||
                    report.Waits!=waits || report.Actions!=stones+(existing?0:3) || claims!=stones+(existing?0:1) || clicks!=stones ||
                    !bar.IsVisible || !bar.CollaborationOpen || !edge.Owns(bar.CurrentTarget.Handle) ||
                    online && (wires.Sum(w=>w.Images)!=proposals || wires.Sum(w=>w.Responses)!=proposals ||
                        wires.Sum(w=>w.Receipts)!=proposals-1 || wires.SkipLast(1).Any(w=>w.Images!=w.Receipts)))
                    throw new PracticeFailure("no verified finish or incomplete model turnover");
                Answer("FINISH");
            }
            await Expect("QUIT",ct);
            if (film!=null) await film.Complete();
            Mark($"PASS / {(online ? "model" : "offline replay")} wait decisions {waits}, verified white actions {stones}");
            Answer("DONE");
        }
        finally
        {
            if (film!=null) await film.DisposeAsync();
            if (bar.IsVisible) bar.Close();
        }
    }
}
