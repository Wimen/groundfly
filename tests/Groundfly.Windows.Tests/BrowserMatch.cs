using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    // On a disposable browser, ask the computer to play first. Stop the
    // preview with an OS key before it can write. No recorder or provider.
    static async Task CancelMatchPreview(DesktopTarget target,BoardPage board,System.Windows.Point anchor,CancellationToken ct)
    {
        var test=new DesktopBar(target,anchor);
        var claims=0;
        test.DispatchStarted+=_=>Interlocked.Increment(ref claims);
        try
        {
            test.Show();
            test.Activate();
            await Task.Delay(220,ct);
            test.Command.Text="陪我下五子棋，你先手";
            var task=test.PreviewAsync(direct:true);
            while (!task.IsCompleted && !test.Highlighted) await Task.Delay(10,ct);
            if (!test.MatchOpen || !test.Highlighted || claims!=0)
                throw new BoardException("expected a cancellable opening preview");
            FloatingTests.BrowserEscape(target);
            await task.WaitAsync(TimeSpan.FromSeconds(3),ct);
            await Task.Delay(DesktopBar.PreviewMs+200,ct);
            if (test.IsVisible || claims!=0 || await Task.Run(()=>BoardPage.Read(target,ct,true),ct)!=board)
                throw new BoardException("Escape did not cancel the opening move");
            Mark("PASS / Escape during a black opening preview, no claim or changed intersection");
        }
        finally { if (test.IsVisible) test.Close(); }
    }

    // Only the opening invitation enters the product. Playwright plays black
    // on the site. It never sends a cell, a turn or a board state to this app.
    static async Task BrowserMatch(bool online, DesktopTarget target, BoardPage board, DesktopBar bar,
        Action<string> reply, Func<int> dispatches, Func<int> approvals, CancellationToken ct)
    {
        int replies = 0, previews = 0, starts = 0;
        bool ended = false;
        string? proposed = null;
        bar.StepFailed += ex =>
        {
            if (ex is BoardException) Mark($"match stopped: {ex.Message}");
            else if (!online) Mark($"match stopped: {ex.GetType().Name} at {ex.TargetSite?.Name}");
        };
        bar.MatchChanged += (phase,cell) =>
        {
            Mark($"match {phase} {cell} previews={previews} replies={replies} inputs={dispatches()}");
            if (phase == GomokuPhase.Stopped) return;
            if (ended || !bar.MatchOpen || approvals()!=0 || bar.Ready || !bar.IsVisible)
                throw new BoardException("unexpected match state");
            switch (phase)
            {
                case GomokuPhase.Wait when cell==null:
                    if (++starts!=1 || dispatches()!=0) throw new BoardException("unexpected opening");
                    reply("READY");
                    break;
                case GomokuPhase.Reply:
                    if (starts!=1 || previews++!=replies || dispatches()!=replies || proposed!=null ||
                        BoardPoint.Parse(cell) is not { } move || move.Cell!=cell)
                        throw new BoardException("missing or repeated preview");
                    proposed=cell;
                    break;
                case GomokuPhase.Won:
                case GomokuPhase.Wait:
                    if (proposed==null || cell!=proposed || ++replies!=dispatches() || replies!=previews)
                        throw new BoardException("incorrect receipt");
                    proposed=null;
                    ended=phase==GomokuPhase.Won;
                    reply((ended ? "WIN " : "STONE ")+cell);
                    break;
                case GomokuPhase.Lost:
                    if (proposed!=null || replies!=dispatches()) throw new BoardException("replied after human win");
                    ended=true;
                    reply("LOSS "+cell);
                    break;
                default: throw new BoardException("unexpected end of match");
            }
        };
        await using var film=online ? MeetingFilm.StartMatch(target,board,bar,Clock) : null;
        if (online)
        {
            var side=await SpokenInvitation(target,board,bar,film,ct);
            if (side!=GomokuSide.White || dispatches()!=0 || approvals()!=0 || bar.CurrentTarget!=target)
                throw new BoardException("incorrect invitation");
            await bar.PlayMatchAsync(side).WaitAsync(ct);
        }
        else
        {
            bar.Command.Text="陪我下一盘五子棋，我先手";
            await Task.Delay(750,ct);
            await bar.PreviewAsync(direct:true).WaitAsync(ct);
        }
        if (!ended || starts!=1 || replies<4 || dispatches()!=replies || approvals()!=0 || !bar.MatchOpen)
            throw new BoardException("match did not reach a verified game result");
        await Expect("QUIT",ct);
        if (film!=null) await film.Complete();
        else await Task.Delay(1250,ct);
        if (!bar.IsVisible || dispatches()!=replies) throw new BoardException("unexpected input after match");
        Mark($"PASS / one {(online ? "Qwen voice" : "typed")} invitation, {replies} independent replies, " +
            $"{dispatches()} mouse actions, {approvals()} prompts and a verified result");
        reply("DONE");
    }

    static async Task<GomokuSide> SpokenInvitation(DesktopTarget target,BoardPage board,DesktopBar bar,MeetingFilm? film,CancellationToken ct)
    {
        var pcm=LoadFixture("board-match.wav","B16FF9DD8760681DCE6D067863F3909738B5C4256EB0962863080C3B2E617AF4");
        var layout=await Task.Run(DesktopScreen.Capture,ct);
        var image=await BoardImage(target,ct,board);
        using var client=new DashScopeWire();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(22));
        using var hardStop=limit.Token.Register(client.Dispose);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var wire=new SessionWire(client,Mark);
        await ConnectForTest(client,limit.Token);
        GomokuSide? requested=null;
        Mark("one invitation, synthetic voice and a verified public board crop only");
        try
        {
            await bar.RunDesktopSessionAsync(wire,Replay(pcm,null,()=>film?.Speech()),layout,true,stop.Token,
                scopedSource:_=>Task.FromResult(image),invite: side =>
                {
                    requested=side;
                    stop.Cancel();
                });
        }
        catch (OperationCanceledException) when (requested!=null && !limit.IsCancellationRequested) { }
        limit.Token.ThrowIfCancellationRequested();
        if (requested==null || wire.SpeechStarts!=1 || wire.Images==0 || !wire.LastWasTool)
            throw new BoardException("expected one spoken invitation");
        Mark($"Qwen chose {requested}. Closing the connection before the first local turn");
        return requested.Value;
    }
}
