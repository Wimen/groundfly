using Groundfly.Core;

namespace Groundfly.Windows;

// Only the first two non-empty receipts establish the exact played cell.
// A visible result can end a game without revealing the covered intersection.
internal enum BoardEvidence { None, Pixels, MoveList, ResultOnly }

internal readonly record struct Applied(Outcome Outcome, string Message)
{
    // Only a normally returned gesture can be checked against a new screen.
    internal bool CanReview { get; init; }
    // The board gesture updates LastInputInfo. Only its own observed tick
    // can permit foreground recovery after a confirmed click.
    internal uint? GestureTick { get; init; }
    internal BoardEvidence BoardEvidence { get; init; }
    internal double? VerifiedScrollPercent { get; init; }
    internal static Applied Unknown => new(Outcome.Unverified, "操作已发出，结果未知。请核对窗口，不会自动重试。");
}

// One workspace shares this gate across consecutive bars. Cancelling a wait cannot
// recall a COM call, so the worker owns the slot until the provider returns.
internal sealed class DesktopDispatch
{
    // A live preview may start with either the bar or the app in front.
    // Keep the original input time through the worker's last UIA lookup.
    // Manual confirmations and local typed commands do not carry this guard.
    internal sealed class PreviewInput(uint tick, Func<uint?> read)
    {
        internal bool Current => read() == tick;
        internal void Check()
        {
            if (!Current) throw new InputChanged();
        }
    }
    internal sealed class InputChanged() : InvalidOperationException("你已接管，后续操作已停止。");

    readonly Lock gate = new();
    Ticket? active;
    long screenRevision;

    // A provider can still be changing the desktop after its original bar
    // has closed. Share the revision with every bar using this dispatch.
    internal long ScreenRevision => Interlocked.Read(ref screenRevision);
    internal void InvalidateScreen() => Interlocked.Increment(ref screenRevision);

    internal bool Busy { get { lock (gate) return active != null; } }
    internal bool ReadingBack(object session)
    {
        lock (gate) return active is { Issued:true } && ReferenceEquals(active.Session,session);
    }

    // UI-thread policy persists if the user closes and reopens the bar
    // while Windows is completing an already dispatched operation.
    internal bool RequireFreshReview { get; set; }

    internal void Revoke(object? session = null)
    {
        lock (gate)
        {
            if (active != null && ReferenceEquals(active.Session, session))
                active.RevokeLocked();
        }
    }

    void RevokeTicket(Ticket ticket)
    {
        lock (gate) if (active == ticket) ticket.RevokeLocked();
    }

    internal Task<Applied> RunAsync(Func<Ticket,Applied> work, CancellationToken request, object? session = null,
        Action? onClaim = null, long? expectedRevision = null, PreviewInput? previewInput = null)
    {
        request.ThrowIfCancellationRequested();
        Ticket ticket;
        lock (gate)
        {
            if (active != null) throw new InvalidOperationException("A desktop operation is still in progress.");
            active = ticket = new(this,request,session,onClaim,expectedRevision,previewInput);
        }
        return ticket.RunAsync(work);
    }

    internal sealed class Ticket(DesktopDispatch owner, CancellationToken request, object? session,
        Action? onClaim = null, long? expectedRevision = null, PreviewInput? previewInput = null)
    {
        internal bool InputCurrent => previewInput?.Current != false;
        internal void CheckInput() => previewInput?.Check();
        internal object? Session { get; } = session;
        readonly TaskCompletionSource<Applied> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // The caller can dispose its timeout while the provider is still using
        // this token's wait handle. Only the worker disposes this source.
        readonly CancellationTokenSource stop = new();
        Task notification = Task.CompletedTask;
        internal CancellationToken Token => stop.Token;
        bool issued;
        internal bool Issued => issued;

        // Called after the final identity, permission and foreground checks,
        // immediately before the sole irreversible native operation.
        internal void Claim()
        {
            CheckInput();
            lock (owner.gate)
            {
                if (owner.active != this || request.IsCancellationRequested || result.Task.IsCompleted)
                    throw new OperationCanceledException(request);
                if (issued) throw new InvalidOperationException("Desktop operation was already issued.");
                // A focus change can arrive after lookup or even while UIA is
                // resolving the target. Compare and advance as one operation.
                if (expectedRevision is long revision)
                {
                    if (Interlocked.CompareExchange(ref owner.screenRevision,revision+1,revision) != revision)
                        throw new OperationCanceledException("The observed screen was retired");
                }
                else owner.InvalidateScreen();
                issued = true;
            }
            // Test diagnostics must not prevent input or hold the dispatch lock.
            if (onClaim != null) try { onClaim(); } catch (Exception) { }
        }

        internal void RevokeLocked()
        {
            if (result.Task.IsCompleted) return;
            // Set IsCancellationRequested now. Callbacks, if any, run outside the lock.
            notification = stop.CancelAsync();
            if (issued) result.TrySetResult(Applied.Unknown);
            else
            {
                // A detached lookup can finish, but can never claim this slot.
                owner.active = null;
                result.TrySetCanceled(request);
            }
        }

        internal async Task<Applied> RunAsync(Func<Ticket,Applied> work)
        {
            using var cancel = request.Register(() => owner.RevokeTicket(this));
            _ = Task.Run(async () =>
            {
                Applied receipt = default;
                Exception? failure = null;
                try
                {
                    Token.ThrowIfCancellationRequested();
                    receipt = work(this);
                }
                catch (Exception ex) { failure = ex; }

                lock (owner.gate)
                {
                    // Discard captures taken during the write, including after
                    // a cancelled caller has already received Unknown.
                    if (issued) owner.InvalidateScreen();
                    if (owner.active == this) owner.active = null;
                    if (issued) result.TrySetResult(failure == null ? receipt : Applied.Unknown);
                    else if (failure is OperationCanceledException) result.TrySetCanceled(request);
                    else result.TrySetException(failure ?? new InvalidOperationException("Missing dispatch claim."));
                }
                try { await notification.ConfigureAwait(false); }
                finally { stop.Dispose(); }
            });
            return await result.Task.ConfigureAwait(false);
        }
    }
}
