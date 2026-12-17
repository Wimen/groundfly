using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

// Playwright sets up an unmodified local two-player game. Only the real Windows
// client can play a stone. An out-of-process observer checks every row of the
// site's history independently. This executable is never part of the app.
static partial class Program
{
    static int Browser(bool online, bool conversation = false, bool handoff = false, bool match = false)
    {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOSS_API_KEY")) ||
            (online ? Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") != "Groundfly model comparison"
                    : !(DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") == "Groundfly model comparison" &&
                         string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY"))))) return 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_,_) =>
        {
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Clock.Start();
                await ExerciseBoard(online, conversation, handoff, match);
                app.Shutdown(0);
            }
            catch (Exception failure)
            {
                var reason = failure is BoardException ? failure.Message : ProviderErrors.Explain(failure) ?? failure.GetType().Name;
                Console.Error.WriteLine($"FAIL / browser at {phase} ({reason})");
                if (!online) Console.Error.WriteLine(failure.StackTrace);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static async Task ExerciseBoard(bool online, bool conversation, bool handoff, bool match)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(145));
        var ct = stop.Token;
        Mark("waiting for a foreground Chromium window");
        DesktopTarget? selected = null;
        for (int i=0; i<50; i++)
        {
            var candidate = DesktopTarget.ForDesktop(GetForegroundWindow());
            if (BrowserWindow.IsBrowser(candidate,true)) { selected=candidate; break; }
            await Task.Delay(80,ct);
        }
        if (selected == null) throw new InvalidOperationException();
        Mark("checking the site and an empty pixel grid");
        var interactive = DesktopScreen.CanInteract();
        var available = InputSurface.Available(selected.Handle);
        Mark($"Desktop interactive={interactive}, browser available={available}");
        if (!interactive || !available) throw new InvalidOperationException("No interactive browser");
        BoardPage board;
        for (int attempt=0;;attempt++)
        {
            try
            {
                board = await Task.Run(() => BoardPage.Read(selected,ct),ct).WaitAsync(ct);
                break;
            }
            catch (BoardException) when (attempt<2 && GetForegroundWindow()==selected.Handle)
            {
                await Task.Delay(220,ct); // Wait for the initial accessibility tree, before any action.
            }
        }
        if (board.Grid.Cells.Any(c=>c!='.')) throw new InvalidOperationException();
        if (DayRecorder.Allowed)
        {
            // Dismiss any browser translation bubble outside the page.
            FloatingTests.BrowserEscape(selected);
            await Task.Delay(420,ct);
            if (GetForegroundWindow() != selected.Handle ||
                await Task.Run(() => BoardPage.Read(selected,ct),ct).WaitAsync(ct) != board)
                throw new InvalidOperationException("Browser changed during setup");
        }
        // Stay strictly inside the work area. Rect.IntersectsWith also counts
        // the taskbar sharing a single edge with a maximized browser.
        var crop = Rect.Inflate(Rect.Intersect(board.Scope.Client,WorkArea(selected.Handle)),-2,-2);
        if (crop.Width < 600 || crop.Height < 400 || crop.Width > 2600 || crop.Height > 1700)
            throw new InvalidOperationException();
        Mark($"verified document and full board in {crop.Width}x{crop.Height} browser");
        var anchor = new Point(crop.Left+crop.Width/2,crop.Top+2);
        if (handoff)
        {
            await BoardHandoff(online,selected,board,anchor,ct);
            return;
        }
        if (match && DayRecorder.Allowed && Environment.GetEnvironmentVariable("GROUNDFLY_PACKAGED_TEST") is { } path)
        {
            await FloatingTests.PackagedMatch(selected,board,path,ct);
            return;
        }
        if (match) throw new InvalidOperationException("A portable build is required");
        var bar = new DesktopBar(selected,anchor);
        var count = 0;
        bar.DispatchStarted += _ => Interlocked.Increment(ref count);
        bar.StepFailed += ex => Console.WriteLine($"Step stopped ({ex.GetType().Name})");
        bar.Show();
        bar.Activate();
        await Task.Delay(300,ct);
        if (!bar.IsActive) throw new InvalidOperationException("Bar activation");
        using var film = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var recording = Stopwatch.StartNew();
        var record = DayRecorder.Allowed && !conversation;
        var video = record ? RecordBoard(selected,crop,recording,film.Token) : Task.CompletedTask;
        try
        {
            var move = 0;
            string[] sequence = "H8 I8 G7 I9 I7 H7 J6 G9 H6 G6".Split(' ');
            int approvals = 0;
            bar.ConfirmationAvailable += _ => approvals++;
            void Return(string text) { Console.WriteLine("GF:"+text); Console.Out.Flush(); }
            Return("READY");
            while (await Task.Run(Console.ReadLine,ct).WaitAsync(ct) is { } input)
            {
                ct.ThrowIfCancellationRequested();
                if (input == "QUIT")
                {
                    if (approvals != 0 || move is not (1 or 10) || move != count || !bar.IsVisible)
                        throw new InvalidOperationException("Incomplete board session");
                    var lastMove = recording.ElapsedMilliseconds;
                    await Task.Delay(420,ct);
                    if (record)
                    {
                        film.Cancel();
                        await video;
                        var timestamps = Directory.EnumerateFiles(Path.Combine("artifacts","browser","board"),"*.png")
                            .Select(f=>long.Parse(Path.GetFileNameWithoutExtension(f))).ToArray();
                        if (timestamps.Length < 30 || timestamps.Max() < lastMove)
                            throw new InvalidOperationException("Recording missing the last board state");
                    }
                    Mark($"PASS / verified board moves {move}, dispatches {count}, confirmation prompts {approvals}");
                    Return("DONE");
                    return;
                }
                if (conversation)
                {
                    if (input != "POINT H8" || move != 0 || count != 0) throw new InvalidDataException();
                    await BoardConversation(online,selected,board,bar,Return,ct);
                    if (count != 1 || approvals != 0) throw new InvalidDataException();
                    move = 1;
                    Return("PLAYED H8");
                    continue;
                }
                if (!online && input == "WRONG H8" && move == 0 && count == 0)
                {
                    bar.Command.Text = "在棋盘正中央落一颗白子";
                    await bar.PreviewAsync(direct:true);
                    if (count != 0 || approvals != 0 || bar.Ready || bar.Highlighted ||
                        !bar.Hint.Text.Contains("轮到黑方")) throw new InvalidOperationException("Wrong color not refused");
                    Mark("white refused on an empty board, no dispatch");
                    Return("WRONG H8");
                    continue;
                }
                var parts = input.Split(' ');
                if (parts is not [_,_] || BoardPoint.Parse(parts[1]) is not { } cell || cell.Cell != parts[1])
                    throw new InvalidOperationException("Unknown board request");
                if (online && cell.Cell != "H8") throw new InvalidOperationException("Unexpected provider case");
                Mark($"case {parts[0]} {cell.Cell}");
                if (count != move || parts[0] is not ("POINT" or "REVISE" or "PLAY" or "REFUSE"))
                    throw new InvalidOperationException("Unexpected driver request");
                var mark = parts[0] == "POINT";
                var refuse = parts[0] == "REFUSE";
                var revise = parts[0] == "REVISE";
                if (online && revise || !mark && !refuse && !revise && (move >= sequence.Length || sequence[move] != cell.Cell))
                    throw new InvalidOperationException("Unexpected board move");
                var at = Clock.ElapsedMilliseconds;
                Task? local = null;
                Task<Outcome>? proposal = null;
                if (online && !refuse)
                {
                    var plan = await BoardVoice(selected,mark,ct);
                    proposal = bar.ExecutePlanAsync(plan,true,ct,guidance:mark);
                }
                else
                {
                    var words = (parts[0], cell.Cell) switch
                    {
                        ("POINT","A1") => "在棋盘左上角画个箭头",
                        ("POINT","O8") => "用箭头标出棋盘右边中点",
                        ("POINT","H8") => "指一下棋盘正中央，旁边写上改到这里",
                        ("POINT",_) => $"指一下{cell.Cell}，旁边写上候选位置",
                        ("PLAY","H8") => "在棋盘正中央落一颗黑子",
                        _ => $"落子 {cell.Cell}"
                    };
                    bar.Command.Text=words;
                    bar.Command.CaretIndex=words.Length;
                    if (!online) await Task.Delay(135,ct);
                    local = bar.PreviewAsync(direct:true);
                }
                var pending = local ?? proposal!;
                if (refuse)
                {
                    await pending;
                    if (bar.Ready || bar.Highlighted || !bar.Hint.Text.Contains("已有棋子") ||
                        count!=move) throw new InvalidOperationException("Occupied intersection not rejected");
                    Return("REFUSED " + cell.Cell);
                    continue;
                }
                while (!pending.IsCompleted && !bar.Highlighted) await Task.Delay(15,ct);
                if (bar.CurrentMatch is not { Board: { } scene } current ||
                    !bar.Highlighted || bar.Ready || current.ReadOnly != mark ||
                    BoardPoint.Parse(current.Command.Value) is not { } shown || shown.Cell != cell.Cell ||
                    !online && !mark && cell.Cell=="H8" && shown.Color!='B' || count != move || approvals != 0 ||
                    mark && (current.Command.Shape != MarkerShape.Arrow || bar.VisibleGuide?.Count != 1))
                    throw new InvalidOperationException("Missing exact board preview");
                var center = scene.Position(cell);
                if (!current.Bounds.Contains(center)) throw new InvalidOperationException("Marker missed target");
                Mark($"correct {(mark?"arrow":"cancellable preview")} after {Clock.ElapsedMilliseconds-at} ms");
                if (revise)
                {
                    await Task.Delay(155,ct);
                    bar.Command.Text = "落子 H8";
                    await pending;
                    await bar.ConfirmAsync(); // No late approval can resurrect the previous cell.
                    if (count != move || bar.CurrentMatch != null || bar.Ready || bar.Highlighted)
                        throw new InvalidOperationException("Superseded preview survived an edit");
                    Mark("G7 withdrawn before dispatch");
                    Return(input);
                    continue;
                }
                await pending;
                if (proposal != null && await proposal != (mark ? Outcome.Pointed : Outcome.Done))
                    throw new InvalidOperationException("Unverified model proposal");
                if (mark)
                {
                    await Task.Delay(950,ct);
                    Return(input);
                    continue;
                }
                if (!bar.IsVisible || count != move+1 || bar.Ready || bar.Highlighted ||
                    (!online && !bar.Placeholder.Text.Contains("已核对 "+cell.Cell)))
                {
                    if (!online) Console.Error.WriteLine($"Stopped before readback. {count} issued. Active {bar.IsActive} foreground {bar.FocusOwner()}. {bar.Hint.Text}");
                    throw new InvalidOperationException("Move did not receive a verified acknowledgement");
                }
                Mark($"verified {cell.Cell} after {Clock.ElapsedMilliseconds-at} ms");
                var after = await Task.Run(()=>BoardPage.Read(selected,ct),ct).WaitAsync(ct);
                if (!cell.Verified(scene.Grid,after.Grid)) throw new InvalidOperationException("Unexpected board change");
                move++;
                Return("PLAYED " + cell.Cell);
            }
            throw new EndOfStreamException();
        }
        finally
        {
            film.Cancel();
            await video;
            bar.Close();
        }
    }

    static async Task RecordBoard(DesktopTarget browser,Rect crop,Stopwatch clock,CancellationToken ct)
    {
        // Only the bounds of this disposable browser, never credentials or other apps.
        if (!DayRecorder.Allowed) throw new InvalidOperationException();
        var scene = new DayRecorder(browser,Environment.ProcessId);
        var top = new WindowNavigation.Point { X=(int)crop.Left,Y=(int)crop.Top };
        var box = new Box { Right=(int)crop.Width, Bottom=(int)crop.Height };
        await using var frames = new RecordingFrames(Path.Combine("artifacts","browser","board"));
        await Task.Run(async () =>
        {
            long due=0;
            while (!ct.IsCancellationRequested && clock.ElapsedMilliseconds<78_000)
            {
                DayRecorder.Save(top,box,()=>scene.Clear(crop),"board",clock,frames);
                var now = clock.ElapsedMilliseconds*30;
                due = Math.Max(due+1000, now+400);
                await Task.Delay((int)Math.Max(1,(due-now)/30));
            }
        });
    }

    static byte[] BoardSpeech(bool mark) => mark
        ? LoadFixture("board-point.wav","DD53C9CB1A2ED85D3F5DB4684925D57D80C4CAD22710E7CA9FE4896C2F8A8BC3")
        : LoadFixture("board-move.wav","2ADE1099DCC01817CA139497B532A53B8D761B90FE939B3D777B31CF2BA774C4");

    // Use only the verified game surface. Exclude browser chrome and the desktop.
    static Task<byte[]> BoardImage(DesktopTarget target, CancellationToken ct, BoardPage? expected = null) =>
        Task.Run(() =>
        {
            var board = BoardPage.Read(target,ct);
            if (expected != null ? expected != board : board.Grid.Cells.Any(c=>c!='.'))
                throw new BoardException("board changed before capture");
            return WindowFrame.ReadPixels(target,(pixels,w,h) =>
            {
                var grid = IntersectionGrid.Detect(pixels,w,h,w*4,ct);
                if (grid == null || grid!=board.Grid || ControlScope.Read(target)!=board.Scope)
                    throw new BoardException("stale board crop");
                int margin = (grid.Right-grid.Left)/14;
                var area = new Int32Rect(grid.Left-margin,grid.Top-margin,
                    grid.Right-grid.Left+margin*2,grid.Bottom-grid.Top+margin*2);
                var visible = new Rect(board.Scope.Client.Left+area.X,board.Scope.Client.Top+area.Y,area.Width,area.Height);
                if (!board.Viewport.Contains(visible)) throw new InvalidOperationException("Crop outside board");
                var all = BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,pixels,4*w);
                var cropped = new CroppedBitmap(all,area);
                var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
                encoder.Frames.Add(BitmapFrame.Create(cropped));
                using var bytes = new MemoryStream();
                encoder.Save(bytes);
                return bytes.ToArray();
            });
        },ct).WaitAsync(ct);

    static DesktopPlan CheckBoardPlan(DesktopPlan? plan, bool mark, bool strict)
    {
        if (plan == null) throw new BoardException("no plan");
        var steps = strict ? plan.Steps : plan.Steps.Where(s=>s.Action!=DesktopAction.Explain).ToArray();
        if (steps is not [var command]) throw new BoardException("step count");
        if (command.Action!=(mark ? DesktopAction.Point : DesktopAction.Click)) throw new BoardException("wrong action");
        if (BoardPoint.Parse(command.Value) is not { } cell) throw new BoardException("unparsed cell");
        if (cell.Cell!="H8") throw new BoardException("wrong cell");
        if (!mark && cell.Color=='W') throw new BoardException("wrong color");
        if (mark && command.Shape!=MarkerShape.Arrow) throw new BoardException("wrong shape");
        return plan;
    }

    static async Task<DesktopPlan> BoardVoice(DesktopTarget target,bool mark, CancellationToken ct)
    {
        var profile = CloudProfile.Current(out _);
        if (profile == null || profile.IsMoss) throw new InvalidOperationException("Missing Qwen profile");
        var speech = BoardSpeech(mark);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(23500);
        var image = await BoardImage(target,timeout.Token);
        using var session = new ProviderSession(profile);
        Mark("Qwen, synthetic speech and a cropped game surface only");
        await session.ConnectAsync(timeout.Token);
        var plan = await session.ListenPlanAsync(Replay(speech,null),image,_=>{},timeout.Token,mark);
        Mark("checking the returned tool against the requested center");
        return CheckBoardPlan(plan,mark,strict:false);
    }
}
