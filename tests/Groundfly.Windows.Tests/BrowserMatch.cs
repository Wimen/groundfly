using Groundfly.Core;
using Groundfly.Windows;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;

static partial class Program
{
    static int CollaborationBoard(bool online,bool cancel,bool interrupt=false,bool vision=false)
    {
        if (!NotepadJob(online) || cancel && !DayRecorder.Allowed) return 2;
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Startup+=async (_,_) =>
        {
            try
            {
                await PlayBoardGoal(online,cancel,interrupt,vision);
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

    static async Task PlayBoardGoal(bool online,bool cancel,bool interrupt,bool vision)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(Collaboration.Seconds+35));
        var ct=deadline.Token;
        await using var edge=new IsolatedEdge(observe:true);
        var bar=new DesktopBar(DesktopTarget.ForDesktop(0));
        MeetingFilm? film=null;
        Clock.Restart();
        try
        {
            bar.Show();
            bar.Activate();
            await Task.Delay(250,ct);
            if (!bar.IsActive || !bar.CurrentTarget.Background || edge.Started)
                throw new PracticeFailure("expected a desktop with no browser");
            var speech=online || interrupt ? new MatchSpeech(online,interrupt) : null;
            const string replayGoal="打开浏览器，陪我下一盘五子棋，我先手。";
            Mark(online ? "one voice goal, browser not started, Qwen chooses every following step" :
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
            bool site=false,connected=false,finished=false;
            int waits=0,stones=0,proposals=0,claims=0,clicks=0;
            int paintedMoves=0,paintedWaits=0;
            long lastPreview=0;
            Rect boardArea=Rect.Empty;
            string? pending=null;
            BrowserControls.Settings? current=null;
            byte[] desktop=SyntheticSurface(false),blank=SyntheticSurface(true);

            byte[] Restricted(DesktopTarget target,WindowFrame? frame)
            {
                if (target.Background && !edge.Started && frame==null) return desktop;
                if (!edge.Owns(target.Handle) || !BrowserWindow.IsBrowser(target,true) ||
                    Native.GetForegroundWindow()!=target.Handle || frame?.IsClientCurrent(target)!=true)
                    throw new PracticeFailure("wrong browser source");
                if (!site) return blank;
                current=BrowserControls.Observe(target,ct);
                if (!frame.Matches(current.Scope)) throw new PracticeFailure("wrong site source");
                return VisibleSite(frame,current);
            }

            async Task<Collaboration.Decision?> Propose(Collaboration.Turn turn,byte[] jpeg,Action check,CancellationToken token)
            {
                check();
                if (turn.Number!=++proposals || pending!=null || finished)
                    throw new PracticeFailure("unpaired decisions");
                if (turn.Receipt=="Rejected")
                    Mark("an unissued proposal contradicted the page, requesting another observation");
                if (current is { Mode:"与朋友对战",Size:"15×15",Renju:false } && !connected)
                {
                    int port=await edge.ObserverPortAsync(token);
                    var initial=await Task.Run(()=>BoardPage.Read(bar.CurrentTarget,token,true),token);
                    if (initial.Grid.Cells.Any(c=>c!='.')) throw new PracticeFailure("board was not empty");
                    boardArea=new Rect(initial.Position(new(0,0)),initial.Position(new(14,14)));
                    boardArea.Inflate(boardArea.Width/14,boardArea.Height/14);
                    if (online) film=MeetingFilm.StartMatch(bar.CurrentTarget,initial,bar,Clock);
                    Answer($"EDGE {port}");
                    connected=true;
                }
                if (planner!=null)
                {
                    bool trial=vision && connected;
                    if (trial) expected=turn.Text;
                    var decision=await planner.ProposeAsync(turn,jpeg,check,token);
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
                if (!cancel && turn.Number==10 && turn.Receipt!="Rejected")
                    throw new PracticeFailure("false finish did not receive its own rejection");
                int sequence=!cancel && turn.Number>9 ? turn.Number-1 : turn.Number;
                var (action,value)=sequence switch
                {
                    9 when turn.Number==9 => ("finish","白方获胜！"),
                    1 => ("open_app","edge"),
                    2 => ("visit","playgomokuonline.com"),
                    3 => ("select","与朋友对战"),
                    6 when cancel => ("click","棋盘 G7 白子"),
                    6 when interrupt => ("click","棋盘 H8 白子"),
                    7 when interrupt => ("wait","轮到你了。"),
                    14 => ("finish","白方获胜"),
                    int n when n%2==0 => ("wait",stones==0 ? "你先下黑，我执白。" : "轮到你了。"),
                    _ => ("click","棋盘 "+script[stones]+" 白子")
                };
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
                    if (speech!=null && !bar.TaskMic.IsVisible) throw new PracticeFailure("microphone indicator hidden");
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
            bar.CollaborationStep+=step=>
            {
                Mark($"proposal {proposals} {step.Action}");
                switch (step.Action)
                {
                    case "open_app" when !edge.Started && proposals==1 && step.Value=="edge": break;
                    case "visit" when edge.Started && !site: break;
                    case "select" when site && !connected: break;
                    case "wait" when connected && waits==stones && current is { Turn:"黑方回合",Result:null }:
                        if (waits==0 && !step.Value.Contains('黑') && !step.Value.Contains("先"))
                            throw new PracticeFailure("no invitation to play first");
                        waits++;
                        if (interrupt && waits==2) speech!.EndGame();
                        else Answer("WAIT");
                        break;
                    case "click" when connected && waits==stones+1 && current is { Turn:"白方回合",Result:null } &&
                        BoardPoint.Parse(step.Value) is { Color:'W' } point:
                        pending=point.Cell;
                        Mark($"white proposal {pending}");
                        break;
                    case "finish" when connected && current?.Result is { } result && stones>=4:
                        if (!step.Value.Contains(result[0]) && !step.Value.Contains(result[0]=='白' ? "我赢" : "你赢"))
                            throw new PracticeFailure("winner not stated in finish");
                        finished=true;
                        break;
                    default: throw new PracticeFailure("unexpected decision or wrong side");
                }
            };
            bar.CollaborationReceipt+=(step,outcome)=>
            {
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
                stones++;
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
                Mark($"report {report.Reason}, views {report.Frames}, actions {report.Actions}, waits {report.Waits}");
                if (!finished || report.Reason!=Collaboration.Stop.Finished || report.Frames!=proposals ||
                    report.Waits!=waits || report.Actions!=stones+3 || claims!=stones+1 || clicks!=stones ||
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

    // The test sends only the authorized public document viewport. The
    // browser chrome, desktop, overlay and other windows are excluded.
    static byte[] VisibleSite(WindowFrame frame,BrowserControls.Settings page)
    {
        var area=page.Scope.Client;
        var view=Rect.Intersect(page.Viewport,area);
        if (view.IsEmpty) throw new PracticeFailure("missing site viewport");
        var image=frame.Preview;
        double x=image.PixelWidth/area.Width, y=image.PixelHeight/area.Height;
        int left=(int)Math.Ceiling((view.Left-area.Left)*x),top=(int)Math.Ceiling((view.Top-area.Top)*y);
        int right=(int)Math.Floor((view.Right-area.Left)*x),bottom=(int)Math.Floor((view.Bottom-area.Top)*y);
        var crop=new CroppedBitmap(image,new Int32Rect(left,top,right-left,bottom-top));
        foreach (int quality in new[]{86,72,50,35})
        {
            var encoder=new JpegBitmapEncoder { QualityLevel=quality };
            encoder.Frames.Add(BitmapFrame.Create(crop));
            using var bytes=new MemoryStream();
            encoder.Save(bytes);
            if (bytes.Length<=194560) return bytes.ToArray();
        }
        throw new PracticeFailure("page image too large");
    }
}
