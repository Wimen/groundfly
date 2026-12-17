using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class Program
{
    // Keep the expected document independent of TextDraft and the UI's receipt.
    static readonly (string Tool, DesktopAction Action, string Literal, string Document)[] NoteSteps =
    [
        ("type",         DesktopAction.Fill,        "项目复盘",    "项目复盘"),
        ("new_line",     DesktopAction.NewLine,     "周五下午开会","项目复盘\r\n周五下午开会"),
        ("replace_last", DesktopAction.ReplaceLast, "周四上午开会","项目复盘\r\n周四上午开会"),
        ("append",       DesktopAction.Append,      "请准时参加",  "项目复盘\r\n周四上午开会请准时参加")
    ];

    static bool ExpectedEdit(int i, DesktopCommand command) =>
        command == new DesktopCommand(NoteSteps[i].Action, NoteSteps[i].Literal);

    // Keep failures actionable without logging arguments or provider text.
    static string DraftIssue(int i,string? json,DesktopPlan? plan)
    {
        if (plan?.Steps is [var edit])
            return edit.Action != NoteSteps[i].Action ? "different action" :
                edit.Target != null ? "unexpected target" : "different literal";
        if (json == null || json.Length > 4096) return "missing or oversized arguments";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("steps",out var steps) || steps.ValueKind != JsonValueKind.Array) return "invalid envelope";
            if (steps.GetArrayLength() != 1) return "wrong step count";
            var one = steps[0];
            if (one.ValueKind != JsonValueKind.Object) return "invalid step";
            if (RealtimeResponse.Str(one,"action") != NoteSteps[i].Tool) return "different or invalid action";
            if (one.TryGetProperty("target",out _)) return "unexpected target";
            if (one.TryGetProperty("x",out _) || one.TryGetProperty("y",out _)) return "unexpected coordinates";
            return one.EnumerateObject().Any(p => p.Name is not ("action" or "value")) ?
                "unexpected fields" : "missing, duplicate or invalid fields";
        }
        catch (JsonException) { return "invalid JSON"; }
    }

    // Used only by offline replay. Live suggestions must pass ExpectedEdit
    // on their own before either preview or dispatch.
    static string EditProposal(int i) => JsonSerializer.Serialize(new
    {
        steps = new[] { new { action = NoteSteps[i].Tool, value = NoteSteps[i].Literal } }
    });

    static async Task DraftTurns(Process child, DesktopTarget note, DesktopBar bar, DesktopMatch editor,
        WindowFrame empty, bool online)
    {
        Clock.Restart();
        if (editor.Method != Mechanism.StandardEdit || !bar.CurrentTarget.Desktop || !DesktopScreen.Exclude(bar))
            throw new PracticeFailure("expected desktop bar and native editor");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(48));
        var ct = deadline.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var layout = await Task.Run(DesktopScreen.Capture,ct).WaitAsync(ct);
        using var client = online ? new DashScopeWire() : null;
        using var hardStop = ct.Register(() => client?.Dispose());
        if (client != null) await ConnectForTest(client,ct);
        await using var film = online && MeetingFilm.Requested ?
            new MeetingFilm(note,bar,child,Clock,false,draft:true) : null;
        if (film != null) PointerTrail.MotionPreference = true;
        // Reproduce software-render pressure only in the offline rehearsal.
        // The failed hosted recording occupied the WPF thread for 29/43 ms
        // (p50/p95), with short idle gaps. Do not capture any extra pixels.
        int paints = 0;
        var paint = new DispatcherTimer(DispatcherPriority.SystemIdle) { Interval=TimeSpan.FromMilliseconds(8) };
        paint.Tick += (_,_) => Thread.Sleep(++paints % 10 == 0 ? 43 : 29);
        int clip=0, duringPause=0;
        var trigger = online ? null : new TaskCompletionSource<VerifiedExchange?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = trigger == null ? null : BusyWorkers(trigger.Task);
        // Register all three waits before capture. The first packet of
        // phrase three only signals the gate, with no inline work or JIT
        // of the test setup on the device thread.
        static async Task<int> BusyWorkers(Task<VerifiedExchange?> start)
        {
            using var gate = new CountdownEvent(3);
            async Task<int> Wait()
            {
                var microphone = await start.ConfigureAwait(false);
                if (microphone == null) return 0;
                gate.Signal();
                if (!gate.Wait(TimeSpan.FromSeconds(2))) return -1;
                var before = microphone.SentBlocks;
                Thread.Sleep(260);
                return microphone.SentBlocks - before;
            }
            return (await Task.WhenAll(Wait(),Wait(),Wait()).ConfigureAwait(false)).Min();
        }
        var dispatcher = bar.Dispatcher;
        var exchange = new VerifiedExchange(client,empty.Jpeg,Trial.Draft,ClipStarted);
        void ClipStarted(VerifiedExchange microphone)
        {
            if (online) { film?.Speech(); return; }
            // Deliberately freeze WPF at the start of the second spoken
            // request. Count actual PCM packets accepted during the pause.
            if (++clip == 3) trigger!.TrySetResult(microphone);
            if (clip != 2) return;
            dispatcher.InvokeAsync(() =>
            {
                var before = microphone.SentBlocks;
                Thread.Sleep(360);
                duringPause = microphone.SentBlocks - before;
            },DispatcherPriority.Send,ct);
        }
        var wire = new SessionWire(exchange,Mark);
        int previews=0, approvals=0, edits=0, dispatches=0, completed=0;
        string? failure=null;
        System.Windows.Point? initialStop=null;
        int stopSamples=0;
        double maxShift=0;
        void ObserveStop()
        {
            if (exchange.SentBlocks < 8 || !bar.LivePanel.IsVisible || !bar.Voice.IsVisible ||
                !bar.Voice.IsArrangeValid || bar.Voice.ActualWidth<=0) return;
            var center = bar.Voice.PointToScreen(new(bar.Voice.ActualWidth/2,bar.Voice.ActualHeight/2));
            initialStop ??= center;
            maxShift = Math.Max(maxShift,(center-initialStop.Value).Length);
            stopSamples++;
        }
        bool InNote() => bar.IsVisible && bar.Following && note.Visible && !child.HasExited &&
            bar.CurrentTarget.Handle == note.Handle && bar.CurrentTarget.Pid == child.Id &&
            GetForegroundWindow() == note.Handle && empty.IsClientCurrent(note);

        bar.StepFailed += error => failure = error.GetType().Name;
        bar.ConfirmationAvailable += _ => approvals++;
        bar.DispatchStarted += _ =>
        {
            int n = Interlocked.Increment(ref dispatches);
            if (n <= NoteSteps.Length) RecordClaim(n,exchange.End[n-1]);
        };
        void Preview(DesktopMatch match)
        {
            int i = previews++;
            if (bar.LiveState.ToolTip is not string scope || !scope.Contains("整个桌面") || !bar.SharingNotice.IsVisible)
                throw new PracticeFailure($"turn {i+1} missing scope hint or sharing indicator");
            if (exchange.Calls != i+1 || approvals != 0 || bar.Ready || !InNote() || dispatches != i ||
                !ExpectedEdit(i,match.Command) || match != bar.CurrentMatch || match.Method != editor.Method ||
                !match.Id.SequenceEqual(editor.Id) || match.Bounds != editor.Bounds || match.Scope != editor.Scope ||
                match.Edit?.After != NoteSteps[i].Document)
                throw new PracticeFailure($"turn {i+1} editor preview");
            Mark($"turn {i+1}, speech end to preview {Clock.ElapsedMilliseconds-exchange.End[i]} ms");
            ObserveStop();
            Mark($"turn {i+1}, native caret visible {ClassicEdit.Caret(match,placement:true)!=null}, stop shift {Math.Ceiling(maxShift)} px");
        }
        void Verified(Applied result)
        {
            if (++edits != dispatches || previews != edits || result.Outcome != Outcome.Done)
                throw new PracticeFailure($"turn {edits} native edit not verified");
            Mark($"turn {edits}, speech end to verified readback {Clock.ElapsedMilliseconds-exchange.End[edits-1]} ms");
        }
        void Reply(QwenReply kind)
        {
            if (kind == QwenReply.LocalReceipt) completed++;
            else if (kind != QwenReply.Proposal) throw new PracticeFailure("missing proposal");
        }
        Mark(online ? "one Qwen connection, four synthetic editing requests" :
            "one offline desktop session, four replayed editing requests");
        // Keep ordinary foreground tracking and execution, but send only the client
        // crop of this process's new document. Never transmit the desktop bitmap.
        var session = bar.RunDesktopSessionAsync(wire,exchange.Audio(),layout,true,stop.Token,Preview,Verified,
            replyCompleted:Reply,scopedSource:exchange.Snapshot);
        try
        {
            if (!bar.Following || !SetForegroundWindow(note.Handle))
                throw new PracticeFailure("initial editor foreground");
            if (!online) paint.Start();
            for (int turn=1; turn<=NoteSteps.Length; turn++)
            {
                while (!session.IsCompleted && completed < turn)
                {
                    ObserveStop();
                    if (approvals != 0 || bar.Ready || !bar.IsVisible)
                        throw new PracticeFailure($"turn {turn} unexpected prompt or hidden bar");
                    if (wire.Receipts == turn && wire.Outcomes[^1] != "Done")
                        throw new PracticeFailure($"turn {turn} {wire.Outcomes[^1]}, {failure ?? "no error"}, focus {bar.FocusOwner()}");
                    await Task.Delay(20,ct);
                }
                if (session.IsCompleted) { await session; throw new PracticeFailure("session ended early"); }
                if (exchange.Calls != turn || previews != turn || dispatches != turn || edits != turn ||
                    completed != turn || wire.Responses != turn || wire.Receipts != turn || wire.Outcomes[^1] != "Done" ||
                    approvals != 0 || !InNote()) throw new PracticeFailure($"turn {turn} receipt or foreground");
                var app = bar.CurrentTarget;
                var expected = NoteSteps[turn-1].Document;
                var hwnd = FindNoteEdit(note.Handle,0,"Edit",null);
                if (!await Task.Run(() => NoteMatches(app,editor,expected) && ClassicEdit.Matches(app,hwnd,expected),ct).WaitAsync(ct))
                    throw new PracticeFailure($"turn {turn} document or caret mismatch");
                Mark($"turn {turn} verified, foreground Notepad, native text, UIA and caret agree");
                if (turn < NoteSteps.Length)
                {
                    var fresh = await Task.Run(() => WindowFrame.Capture(note),ct).WaitAsync(ct);
                    if (!empty.SameSource(fresh) || !InNote() ||
                        !await Task.Run(() => NoteMatches(app,editor,expected) && ClassicEdit.Matches(app,hwnd,expected),ct).WaitAsync(ct))
                        throw new PracticeFailure($"turn {turn} changed before next input");
                    exchange.Advance(fresh.Jpeg);
                }
            }
            Mark($"stop center, {stopSamples} samples, maximum displacement {Math.Ceiling(maxShift)} px");
            if (stopSamples<40 || maxShift>1) throw new PracticeFailure("stop control moved while drafting");
            if (wire.Images < 4 || wire.Captions != 0) throw new PracticeFailure("unexpected media");
            Mark($"verified native text, {wire.Images} checked images, {wire.Receipts} receipts");
        }
        finally
        {
            paint.Stop();
            trigger?.TrySetResult(null);
            stop.Cancel();
            try { await session; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { client?.Dispose(); }
        }
        ct.ThrowIfCancellationRequested();
        if (!online)
        {
            if (paints < 20 || duringPause < 4) throw new PracticeFailure($"dispatcher stress, {paints} draws, {duringPause} sends");
            Mark($"replayed with {paints} simulated WPF draws, {duringPause} PCM sends during a 360 ms UI pause");
            int progress = busy == null ? 0 : await busy;
            ThreadPool.GetMinThreads(out var workers,out _);
            Mark($"{progress} PCM sends during three concurrent 260 ms worker waits, minimum workers {workers}, logical CPUs {Environment.ProcessorCount}");
            if (progress < 3) throw new PracticeFailure("audio starved by background work");
        }
        if (film != null) await film.Complete();
        Console.WriteLine("PASS / four editing turns, title retained, new line corrected and extended, zero approvals");
    }
}
