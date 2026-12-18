using System.Diagnostics;
using System.Windows;
using Groundfly.Core;
using Groundfly.Windows;
using SkiaSharp;
using static Groundfly.Windows.Native;

static partial class Program
{
    // Offline only. In the live test Qwen must infer each action from the
    // original Mandarin audio, with no transcript or app names in the fixture.
    static string LaunchProposal(int i) => i switch
    {
        0 => """{"steps":[{"action":"open_app","value":"default"}]}""",
        1 => """{"steps":[{"action":"open_app","value":"记事本"}]}""",
        2 => EditProposal(0),
        _ => throw new PracticeFailure("unexpected launch index")
    };

    static bool ExpectedLaunch(int i, DesktopCommand command) => i switch
    {
        0 => command == new DesktopCommand(DesktopAction.OpenApp,"default"),
        1 => command.Value is "记事本" or "Notepad" or "notepad" &&
            command == new DesktopCommand(DesktopAction.OpenApp,command.Value),
        2 => ExpectedEdit(0,command),
        _ => false
    };

    // Only the local executor observes real HWNDs. Do not transmit the
    // runner's desktop, browser chrome or any part of a user profile.
    static byte[] SyntheticSurface(bool browser)
    {
        using var bitmap = new SKBitmap(800,450,isOpaque:true);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(browser ? SKColors.White : new SKColor(29,89,161));
        using var paint = new SKPaint { Color = new SKColor(28,34,46) };
        canvas.DrawRect(0,426,800,24,paint);
        if (browser)
        {
            paint.Color = new SKColor(229,232,238);
            canvas.DrawRect(0,0,800,52,paint);
            paint.Color = SKColors.White;
            canvas.DrawRoundRect(48,24,680,22,10,10,paint);
        }
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg,80);
        return jpeg.ToArray();
    }

    static int SpokenLaunch(bool live)
    {
        if (!NotepadJob(live) || MeetingFilm.Requested) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_,_) =>
        {
            try
            {
                await LaunchTurns(live);
                Console.WriteLine("PASS / desktop to Edge, new Notepad, verified title and caret, zero approvals");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                var reason = ex is PracticeFailure ? ex.Message : MossTrial.Category(ex);
                Console.Error.WriteLine($"FAIL / spoken launch, {reason}, stage {phase}");
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task LaunchTurns(bool live)
    {
        Clock.Restart();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(48));
        var ct = deadline.Token;
        await using var edge = new IsolatedEdge();
        var existing = Process.GetProcessesByName("notepad");
        foreach (var process in existing) process.Dispose();
        if (existing.Length > 0 || !DesktopScreen.CanInteract() || BrowserLaunch.Resolve("default",ct)?.Name != "Edge")
            throw new PracticeFailure("expected fresh hosted desktop with Edge as default");
        var bar = new DesktopBar(DesktopTarget.ForDesktop(0));
        using var client = live ? new DashScopeWire() : null;
        using var hardStop = ct.Register(() => client?.Dispose());
        var exchange = new VerifiedExchange(client,SyntheticSurface(false),Trial.Launch);
        var wire = new SessionWire(exchange,Mark);
        var started = DateTime.UtcNow;
        int launchedPid = 0;
        void Started(int pid) => Interlocked.CompareExchange(ref launchedPid,pid,0);
        InstalledApps.Started += Started;
        try
        {
            bar.Show();
            bar.Activate();
            await Task.Delay(300,ct);
            if (!bar.IsActive || !bar.CurrentTarget.Background || !DesktopScreen.Exclude(bar))
                throw new PracticeFailure("expected desktop start");
            var layout = await Task.Run(DesktopScreen.Capture,ct).WaitAsync(ct);
            if (client != null)
            {
                await ConnectForTest(client,ct);
                Environment.SetEnvironmentVariable("DASHSCOPE_API_KEY",null);
                Environment.SetEnvironmentVariable("DASHSCOPE_BASE_URL",null);
            }
            Mark(live ? "one Qwen connection, three synthetic requests" : "one offline session, three replayed requests");
            await ExerciseLaunch(bar,edge,layout,exchange,wire,OpenedNote,ct);
        }
        finally
        {
            InstalledApps.Started -= Started;
            if (bar.IsVisible) bar.Close();
            using var child = noteFixture ?? OpenedNote();
            noteFixture = null;
            if (child is { HasExited:false })
            {
                child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
            }
        }

        // Never adopt or clean up an editor selected by title or by focus.
        Process? OpenedNote()
        {
            int pid = Volatile.Read(ref launchedPid);
            if (pid == 0) return null;
            Process process;
            try { process = Process.GetProcessById(pid); }
            catch (ArgumentException) { return null; }
            if (!process.HasExited && process.StartTime.ToUniversalTime() >= started &&
                string.Equals(process.MainModule?.FileName,NotepadPath,StringComparison.OrdinalIgnoreCase)) return process;
            process.Dispose();
            return null;
        }
    }

    static async Task ExerciseLaunch(DesktopBar bar, IsolatedEdge edge, WindowFrame layout, VerifiedExchange exchange,
        SessionWire wire, Func<Process?> openedNote, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        DesktopMatch? editor = null;
        int previews=0, approvals=0, dispatches=0, verified=0, completed=0;
        string? failure=null;
        bar.StepFailed += error => failure = error.GetType().Name;
        bar.ConfirmationAvailable += _ => approvals++;
        bar.DispatchStarted += _ =>
        {
            int n = Interlocked.Increment(ref dispatches);
            if (n <= 3) RecordClaim(n,exchange.End[n-1]);
        };
        void Preview(DesktopMatch match)
        {
            int i = previews++;
            if (exchange.Calls != i+1 || dispatches != i || bar.Ready || match != bar.CurrentMatch ||
                !ExpectedLaunch(i,match.Command) || !bar.Following || match.Evidence == null)
                throw new PracticeFailure($"turn {i+1} unexpected preview");
            var app = bar.CurrentTarget;
            if (i < 2)
            {
                if (match.Method != Mechanism.Switch || match.Destination != null || !match.RequireUniqueDestination ||
                    match.Application?.Name != (i == 0 ? "Edge" : "记事本") ||
                    !(i == 0 ? app.Background : edge.Owns(app.Handle)))
                    throw new PracticeFailure($"turn {i+1} unexpected launch target");
            }
            else if (editor == null || match.Method != Mechanism.StandardEdit || editor.Scope != match.Scope ||
                !editor.Id.SequenceEqual(match.Id) || editor.Bounds != match.Bounds || match.Edit?.After != NoteText ||
                noteFixture == null || !BlankNote(noteFixture,new DesktopTarget(app.Handle)))
                throw new PracticeFailure("unexpected editor preview");
            Mark($"turn {i+1}, speech end to preview {Clock.ElapsedMilliseconds-exchange.End[i]} ms");
        }
        void Verified(Applied result)
        {
            if (++verified != dispatches || previews != verified || result.Outcome != Outcome.Done)
                throw new PracticeFailure($"turn {verified} unverified action");
            Mark($"turn {verified}, speech end to verified readback {Clock.ElapsedMilliseconds-exchange.End[verified-1]} ms");
        }
        void Reply(QwenReply kind)
        {
            if (kind == QwenReply.LocalReceipt) completed++;
            else if (kind != QwenReply.Proposal) throw new PracticeFailure("missing proposal");
        }
        var microphone = exchange.Audio();
        // Exercise a first screen arriving after the old fixed 5-block
        // lead-in. Only this offline fixture delays its first image.
        async Task<byte[]> ColdScreen(CancellationToken token)
        {
            while (exchange.WaitingForLaunchFrame && exchange.SentBlocks<12) await Task.Delay(16,token);
            return await exchange.Snapshot(token);
        }
        var offline=exchange.WaitingForLaunchFrame;
        var session = bar.RunDesktopSessionAsync(wire,microphone,layout,true,stop.Token,Preview,Verified,
            replyCompleted:Reply,scopedSource:offline ? ColdScreen : exchange.Snapshot);
        try
        {
            for (int turn=1; turn<=3; turn++)
            {
                while (!session.IsCompleted && completed < turn)
                {
                    if (exchange.WaitingForLaunchFrame && wire.Images>0 && bar.CurrentViewSent)
                    {
                        // Wait for UI publication, not just a queued JPEG.
                        // speech_started still resets the per-turn frame count.
                        int quiet=exchange.SentBlocks;
                        if (quiet<12 || wire.SpeechStarts!=0 || wire.SpeechCommits!=0)
                            throw new PracticeFailure("speech preceded the first published screen");
                        exchange.StartLaunchReplay();
                        Mark($"offline launch ready after {quiet} quiet PCM blocks, frames {wire.Images}");
                    }
                    if (approvals != 0 || bar.Ready || !bar.IsVisible)
                        throw new PracticeFailure($"turn {turn} unexpected prompt or hidden bar");
                    if (wire.Receipts == turn && wire.Outcomes[^1] != "Done")
                        throw new PracticeFailure($"turn {turn} {wire.Outcomes[^1]}, {failure ?? "no error"}, focus {bar.FocusOwner()}");
                    await Task.Delay(20,ct);
                }
                if (session.IsCompleted) { await session; throw new PracticeFailure("session ended early"); }
                var app = bar.CurrentTarget;
                if (exchange.Calls != turn || previews != turn || dispatches != turn || verified != turn ||
                    completed != turn || wire.Responses != turn || wire.Receipts != turn || wire.Outcomes[^1] != "Done" ||
                    approvals != 0 || !bar.Following || !app.Desktop || app.Background || GetForegroundWindow() != app.Handle)
                    throw new PracticeFailure($"turn {turn} receipt or foreground");
                if (turn == 1)
                {
                    int before = exchange.SentBlocks;
                    await BrowserLaunchTests.WaitForEdgeAsync(bar,app,edge,session,ct);
                    if (exchange.SentBlocks <= before) throw new PracticeFailure("no PCM while Edge settled");
                    if (!edge.Owns(app.Handle) || GetForegroundWindow() != app.Handle)
                        throw new PracticeFailure("expected newly launched Edge in foreground");
                    Mark("verified isolated Edge in foreground");
                    exchange.Advance(SyntheticSurface(true));
                    continue;
                }
                if (turn == 2)
                {
                    var child = noteFixture = openedNote() ?? throw new PracticeFailure("missing new Notepad");
                    var note = new DesktopTarget(app.Handle);
                    if (!BlankNote(child,note)) throw new PracticeFailure("expected empty system Notepad");
                    editor = await Task.Run(() => app.Locate(new(DesktopAction.Fill,NoteText),ct),ct).WaitAsync(ct);
                    var empty = await Task.Run(() => WindowFrame.Capture(note),ct).WaitAsync(ct);
                    if (editor.Method != Mechanism.StandardEdit || !empty.IsClientCurrent(note) || !BlankNote(child,note) ||
                        GetForegroundWindow() != app.Handle || !await Task.Run(() => NoteMatches(app,editor,""),ct).WaitAsync(ct))
                        throw new PracticeFailure("editor changed before input");
                    Mark("verified new empty Notepad in foreground");
                    exchange.Advance(empty.Jpeg);
                    continue;
                }
                var edit = FindNoteEdit(app.Handle,0,"Edit",null);
                if (noteFixture is not { HasExited:false } owner || owner.Id != app.Pid || editor == null ||
                    !await Task.Run(() => NoteMatches(app,editor,NoteText) && ClassicEdit.Matches(app,edit,NoteText),ct).WaitAsync(ct))
                    throw new PracticeFailure("editor, text or caret mismatch");
            }
            if (wire.Images < 3 || wire.Captions != 0) throw new PracticeFailure("unexpected media");
            Mark($"verified title, {wire.Images} checked images, {wire.Receipts} receipts");
        }
        finally
        {
            if (offline && completed<3)
                Console.Error.WriteLine($"Launch replay: ready={!exchange.WaitingForLaunchFrame} " +
                    $"current-screen={bar.CurrentViewSent} frames={wire.Images} blocks={exchange.SentBlocks} " +
                    $"starts={wire.SpeechStarts} commits={wire.SpeechCommits} calls={exchange.Calls} " +
                    $"receipts={wire.Receipts} completed={completed}");
            stop.Cancel();
            try { await session; }
            catch (AudioDelayException error)
            {
                // Read the final sample only after the sender stops. Keep all
                // console I/O off the microphone and shared socket paths.
                var last = microphone.LastHandoff;
                long now = Stopwatch.GetTimestamp();
                long Age(long tick) => tick == 0 ? -1 : (long)Stopwatch.GetElapsedTime(tick,now).TotalMilliseconds;
                Console.Error.WriteLine($"Launch PCM delay at {error.Stage}, block age {error.AgeMs} ms, {exchange.SentBlocks} sent, " +
                    $"{wire.SpeechStarts} starts, {wire.Receipts} receipts, ages in ms at shutdown: " +
                    $"last read sample {Age(microphone.CaptureTick)}, sender sample {Age(last.Captured)}, " +
                    $"read {Age(last.Read)}, dequeue {Age(last.Dequeued)}, paced {Age(last.Paced)}, " +
                    $"waiting {Age(last.Waiting)}, acquired {Age(last.Acquired)}, " +
                    $"sender check {Age(last.Checked)}");
                throw;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        ct.ThrowIfCancellationRequested();
    }
}
