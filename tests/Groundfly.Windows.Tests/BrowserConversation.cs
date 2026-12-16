using System.IO;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    static async Task BoardConversation(bool online, DesktopTarget target, BoardPage board, DesktopBar bar,
        Action<string> reply, CancellationToken ct)
    {
        var center = new BoardPoint(7,7);
        if (center.Expected(board.Grid) != 'B') throw new BoardException("not an empty board");
        var image = await BoardImage(target,ct,board);
        using var client = online ? new DashScopeWire() : null;
        var exchange = new VerifiedExchange(client,image);
        var wire = new SessionWire(exchange,Mark);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(32));
        var limit = deadline.Token;
        using var hardStop = limit.Register(() => client?.Dispose());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit);
        if (client != null) await ConnectForTest(client,limit);
        Mark(online ? "one Qwen connection, two synthetic requests" : "one offline session, replayed Qwen events");

        int plans = 0, previews = 0, applied = 0, dispatches = 0, prompts = 0, summaries = 0;
        bool Current() => bar.IsVisible && bar.CurrentTarget == target && target.Visible &&
            InputSurface.Available(target.Handle) && board.Scope == ControlScope.Read(target);
        bar.ConfirmationAvailable += _ => prompts++;
        bar.DispatchStarted += _ =>
        {
            Interlocked.Increment(ref dispatches);
            RecordClaim(2,exchange.End[1]);
        };
        void Preview(DesktopMatch match)
        {
            var first = previews++ == 0;
            if (previews != plans || match.Board != board || !match.Bounds.Contains(board.Position(center)) ||
                !bar.Highlighted || bar.Ready || bar.CurrentMatch != match || prompts != 0 || dispatches != 0 ||
                BoardPoint.Parse(match.Command.Value)?.Cell != center.Cell || !Current() ||
                match.Method != (first ? Mechanism.Highlight : Mechanism.BoardMove) ||
                first && (match.Command.Shape != MarkerShape.Arrow || bar.VisibleGuide?.Count != 1))
                throw new BoardException("unexpected preview");
            var stage = first ? "arrow" : "cancellable preview";
            Mark($"turn {plans}, speech end to {stage} {Clock.ElapsedMilliseconds-exchange.End[plans-1]} ms");
        }
        void Readback(Applied result)
        {
            if (++applied != 1 || dispatches != 1 || plans != 2 || result.Outcome != Outcome.Done)
                throw new BoardException("unverified move");
            Mark($"turn 2, speech end to verified readback {Clock.ElapsedMilliseconds-exchange.End[1]} ms");
        }
        async Task<Outcome> Execute(DesktopPlan plan, CancellationToken token)
        {
            var first = ++plans == 1;
            if (plans > 2 || plans != exchange.Calls || !Current() || prompts != 0 ||
                wire.Responses != plans*2-1 || !wire.LastWasTool)
                throw new BoardException("unexpected proposal");
            CheckBoardPlan(plan,first,strict:true);
            if (!first) await exchange.FreezeAsync(token);
            var result = await bar.ExecutePlanAsync(plan,true,token,Preview,Readback,guidance:first);
            if (result != (first ? Outcome.Pointed : Outcome.Done) || previews != plans ||
                dispatches != (first ? 0 : 1) || applied != dispatches)
                throw new BoardException("unverified action");
            return result;
        }

        // Run the production duplex protocol without opening a microphone or
        // the full desktop capture used by normal desktop sharing.
        var input = new LiveCapture(exchange.Audio(),exchange.Snapshot,Current,bar.CancelLivePlan,_=>{})
        {
            ScreenRevision = () => exchange.Revision,
            ReplyCompleted = replyKind =>
            {
                if (replyKind == QwenReply.Summary) summaries++;
                else if (replyKind != QwenReply.Proposal) throw new BoardException("no plan");
            }
        };
        var session = new QwenTurn(wire).ConverseDesktopAsync(input,Execute,stop.Token);
        try
        {
            for (int turn=1; turn<=2; turn++)
            {
                while (!session.IsCompleted && summaries < turn)
                {
                    if (prompts != 0 || bar.Ready) throw new BoardException("unexpected confirmation");
                    await Task.Delay(15,limit);
                }
                if (session.IsCompleted) await session;
                if (summaries != turn || plans != turn || wire.Responses != 2*turn || wire.Receipts != turn ||
                    wire.Outcomes[^1] != (turn == 1 ? "Pointed" : "Done") || wire.Captions != 0 || !Current())
                    throw new BoardException("unexpected result or summary");
                if (turn == 2) break;

                // Playwright independently checks that the move log is empty
                // before releasing the second clip on this same audio stream.
                reply("POINT H8");
                if (await Task.Run(Console.ReadLine,limit).WaitAsync(limit) != "PLAY H8" ||
                    await Task.Run(()=>BoardPage.Read(target,limit),limit).WaitAsync(limit) != board)
                    throw new BoardException("board changed between turns");
                exchange.Advance();
            }
        }
        finally
        {
            stop.Cancel();
            try { await session; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { client?.Dispose(); }
        }
        limit.ThrowIfCancellationRequested();
        var after = await Task.Run(()=>BoardPage.Read(target,ct),ct).WaitAsync(ct);
        if (exchange.Calls != 2 || wire.Images < 2 || prompts != 0 || dispatches != 1 || bar.Ready || bar.Highlighted ||
            !center.Verified(board.Grid,after.Grid) || after != (board with { Grid=after.Grid }))
            throw new BoardException("final board or dispatch mismatch");
        Mark($"two turns, Pointed then Done, {wire.Images} verified empty board crops, one black stone");
    }
}
