using System.Diagnostics;
using System.IO;
using System.Windows;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

static partial class Program
{
    const string GameTitle = "开局记录";

    // Real Edge, classic Notepad, one floating bar and one media session.
    // The observer owns neither application input nor the model connection.
    static async Task BoardHandoff(bool online, DesktopTarget browser, BoardPage board, Point anchor, CancellationToken ct)
    {
        if (!NotepadJob(online) || !browser.Desktop) throw new BoardException("expected isolated desktop");
        using var child = FreshNote();
        noteFixture = child;
        DesktopBar? bar = null;
        try
        {
            var note = await PlaceNote(child);
            if (!BlankNote(child,note) || note.Pid == browser.Pid || note.Frame==browser.Frame)
                throw new BoardException("expected a different blank editor at distinct bounds");
            // Prepare the initial foreground while the process still owns the editor.
            SetForegroundWindow(browser.Handle);
            await Task.Delay(300,ct);
            if (GetForegroundWindow() != browser.Handle || await Task.Run(()=>BoardPage.Read(browser,ct),ct) != board)
                throw new BoardException("browser did not return to the initial board");
            bar = new DesktopBar(browser,anchor);
            bar.Show();
            bar.Activate();
            await Task.Delay(300,ct);
            if (!bar.IsActive || !DesktopScreen.Exclude(bar)) throw new BoardException("bar setup");
            var layout = await Task.Run(DesktopScreen.Capture,ct);
            var empty = await BoardImage(browser,ct,board);
            Mark("initial surfaces verified, waiting for observer");
            Answer("READY");
            await Expect("POINT H8",ct);
            await using var film = MeetingFilm.StartHandoff(online,browser,board,note,child,bar,Clock);
            if (film != null) PointerTrail.MotionPreference = true;
            await PlayAndWrite(online,browser,board,bar,layout,empty,child,note,film,ct);
            Answer("NOTED");
            await Expect("QUIT",ct);
            if (film != null) await film.Complete();
            Mark("PASS / one session, H8 arrow, one stone, one foreground switch, one verified Notepad edit, no approvals");
            Answer("DONE");
        }
        finally
        {
            noteFixture = null;
            if (bar?.IsVisible == true) bar.Close();
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
        }
    }

    static void Answer(string value) { Console.WriteLine("GF:"+value); Console.Out.Flush(); }

    static async Task Expect(string value,CancellationToken ct)
    {
        if (await Task.Run(Console.ReadLine,ct).WaitAsync(ct) != value)
            throw new BoardException("independent check did not advance");
    }

    static async Task PlayAndWrite(bool online, DesktopTarget browser, BoardPage board, DesktopBar bar,
        WindowFrame layout, byte[] empty, Process child, DesktopTarget note, MeetingFilm? film, CancellationToken ct)
    {
        var center = new BoardPoint(7,7);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(46));
        var limit = deadline.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit);
        using var client = online ? new DashScopeWire() : null;
        using var hardStop = limit.Register(() => client?.Dispose());
        var exchange = new VerifiedExchange(client,empty,Trial.Handoff,clipStarted:_ => film?.Speech());
        var wire = new SessionWire(exchange,Mark);
        int previews=0, prompts=0, dispatches=0, edits=0, completed=0;
        DesktopMatch? editor = null;
        uint? inputAtPreview=null;
        string? lastFailure=null;
        bar.StepFailed += ex=>lastFailure=ex.GetType().Name;
        bar.PreviewRevoked += ()=>Mark($"turn {previews} withdrawn, focus {bar.FocusOwner()}, input changed {LastInputTick()!=inputAtPreview}");
        bool InFront(DesktopTarget app) => app.Visible && bar.IsVisible && bar.Following &&
            GetForegroundWindow()==app.Handle && bar.CurrentTarget.Handle==app.Handle && bar.CurrentTarget.Pid==app.Pid;
        bar.ConfirmationAvailable += _=>prompts++;
        bar.DispatchStarted += match =>
        {
            int number=Interlocked.Increment(ref dispatches);
            if (number<=3) RecordClaim(number+1,exchange.End[number]);
        };
        void Preview(DesktopMatch match)
        {
            var turn=++previews;
            inputAtPreview=LastInputTick();
            if (bar.LiveState.ToolTip is not string scope || !scope.Contains("整个桌面") || !bar.SharingNotice.IsVisible ||
                turn==3 && bar.ActionLabel.Text!="切换到 记事本")
                throw new BoardException("missing scope hint, sharing indicator or application name");
            if (exchange.Calls!=turn || prompts!=0 || bar.Ready || !InFront(turn==4 ? note : browser) ||
                dispatches!=Math.Max(0,turn-2) || match!=bar.CurrentMatch)
                throw new BoardException("preview state mismatch");
            bool valid = turn switch
            {
                1 or 2 => match.Board==board && bar.Highlighted && match.Bounds.Contains(board.Position(center)) &&
                    (turn==1 ? match.Method==Mechanism.Highlight && bar.VisibleGuide?.Count==1
                             : match.Method==Mechanism.BoardMove),
                3 => match.Method==Mechanism.Switch && match.Destination?.Handle==note.Handle &&
                    match.Destination.Pid==note.Pid && !child.HasExited,
                4 => editor != null && match.Method is Mechanism.StandardEdit or Mechanism.Fill && match.Scope==editor.Scope &&
                    match.Bounds==editor.Bounds && match.Id.SequenceEqual(editor.Id) && BlankNote(child,note),
                _ => false
            };
            if (!valid) throw new BoardException("wrong preview surface");
            if (match.Frame != bar.CurrentTarget.Frame) throw new BoardException("preview frame mismatch");
            Mark($"turn {turn}, speech end to {(turn==1 ? "arrow" : "preview")} {Clock.ElapsedMilliseconds-exchange.End[turn-1]} ms");
        }
        void Verified(Applied receipt)
        {
            if (++edits!=dispatches || receipt.Outcome!=Outcome.Done || previews!=edits+1)
                throw new BoardException("unverified dispatch");
            Mark($"turn {edits+1}, speech end to verified readback {Clock.ElapsedMilliseconds-exchange.End[edits]} ms");
        }
        void Reply(QwenReply kind)
        {
            if (kind==(completed==0 ? QwenReply.Summary : QwenReply.LocalReceipt)) completed++;
            else if (kind!=QwenReply.Proposal) throw new BoardException("missing action");
        }
        if (client!=null) await ConnectForTest(client,limit);
        Mark(online ? "one Qwen connection, four synthetic requests" : "one offline desktop session, four replayed requests");
        // Use normal desktop focus tracking, action policy and dispatch.
        // The media source serves only pre-checked, isolated client pixels.
        // VerifiedExchange independently compares every upload byte for byte.
        var session = bar.RunDesktopSessionAsync(wire,exchange.Audio(),layout,true,stop.Token,
            Preview,Verified,replyCompleted:Reply,scopedSource:exchange.Snapshot);
        try
        {
            // Simulate the user putting focus on Edge before the first PCM clip.
            // Subsequent focus changes must come exclusively from Groundfly.
            if (!bar.Following || !SetForegroundWindow(browser.Handle))
                throw new BoardException("initial browser foreground");
            bool retired = false;
            for (int turn=1;turn<=4;turn++)
            {
                while (!session.IsCompleted && completed<turn)
                {
                    if (!online && turn==2 && wire.SpeechStarts==1 && !bar.Highlighted && !retired)
                    {
                        if (bar.Hint.Text.Length != 0 || bar.ActionLabel.Text.Length != 0)
                            throw new BoardException("guide text outlived its arrow during the follow-up");
                        retired = true;
                        Mark("guide and explanation retired together before the second server speech event");
                    }
                    // A stopped tool has no follow-up summary. Report it at
                    // once instead of waiting for the connection deadline.
                    if (wire.Outcomes.Count>=turn && wire.Outcomes[turn-1]!=(turn==1?"Pointed":"Done"))
                    {
                        var cause = bar.Hint.Text switch
                        {
                            var h when h.Contains("你已接管") => "input",
                            var h when h.Contains("位置已变化") => "geometry",
                            var h when h.Contains("任务栏") => "activation",
                            var h when h.Contains("应用已切换") => "foreground",
                            _ => lastFailure ?? "other"
                        };
                        throw new BoardException($"turn {turn} {wire.Outcomes[turn-1]}, reason {cause}, focus {bar.FocusOwner()}, input changed {LastInputTick()!=inputAtPreview}");
                    }
                    if (prompts!=0 || bar.Ready || !bar.IsVisible) throw new BoardException("unexpected approval or hidden bar");
                    await Task.Delay(20,limit);
                }
                if (session.IsCompleted) { await session; throw new BoardException("ended early"); }
                if (previews!=turn || dispatches!=turn-1 || edits!=dispatches || completed!=turn || wire.Responses!=turn+1 ||
                    wire.Receipts!=turn || wire.Outcomes[^1]!=(turn==1?"Pointed":"Done") || prompts!=0 ||
                    !InFront(turn<=2?browser:note))
                    throw new BoardException("unexpected receipt or foreground");
                Mark($"turn {turn} verified, foreground {(turn<=2?"Edge":"Notepad")}, {dispatches} dispatches");
                if (turn==1)
                {
                    if (!online && (!bar.Highlighted || !bar.Hint.Text.Contains("先不下子")))
                        throw new BoardException("missing replay guide explanation");
                    Answer("POINT H8");
                    await Expect("PLAY H8",limit);
                    if (await Task.Run(()=>BoardPage.Read(browser,limit),limit)!=board)
                        throw new BoardException("guide changed board");
                    exchange.Advance();
                }
                else if (turn==2)
                {
                    if (!online && !retired) throw new BoardException("guide waited for the server to retire");
                    var played=await Task.Run(()=>BoardPage.Read(browser,limit),limit);
                    if (played!=(board with { Grid=played.Grid }) || !center.Verified(board.Grid,played.Grid))
                        throw new BoardException("unexpected stone");
                    Answer("PLAYED H8");
                    await Expect("SWITCH",limit);
                    var updated=await BoardImage(browser,limit,played);
                    if (!InFront(browser)) throw new BoardException("browser focus lost before switch");
                    exchange.Advance(updated);
                }
                else if (turn==3)
                {
                    if (!BlankNote(child,note)) throw new BoardException("editor changed before dictation");
                    var app=bar.CurrentTarget;
                    editor=await Task.Run(()=>app.Locate(new(DesktopAction.Fill,GameTitle),limit),limit);
                    var fresh=await Task.Run(()=>WindowFrame.Capture(note),limit);
                    if (!InFront(note) || !BlankNote(child,note) || editor.Scope?.Client!=fresh.Scope?.Client ||
                        !await Task.Run(()=>NoteMatches(app,editor,""),limit))
                        throw new BoardException("new editor not empty");
                    exchange.Advance(fresh.Jpeg);
                }
            }
            var finalApp=bar.CurrentTarget;
            if (editor==null || wire.Images<4 || wire.Captions!=0 ||
                !await Task.Run(()=>NoteMatches(finalApp,editor,GameTitle),limit))
                throw new BoardException("final editor readback");
            Mark($"verified native text, {wire.Images} checked images, {wire.Receipts} receipts");
        }
        finally
        {
            stop.Cancel();
            try { await session; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        limit.ThrowIfCancellationRequested();
    }
}
