using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    const int ContextLifetimeMs = 12_000;
    sealed record LastPoint(DesktopTarget Target, DesktopMatch Mark, bool PopupOnly, long When);
    sealed record LastScroll(DesktopTarget Target, DesktopMatch After, long When);
    LastPoint? lastPoint;
    LastScroll? lastScroll;

    internal DesktopMatch? CurrentMatch => pending;

    void ForgetReference()
    {
        lastPoint = null;
        lastScroll = null;
    }

    sealed class LocalMiss(string reason) : Exception(reason);
    internal sealed class LookupTimeout() : TimeoutException("应用响应较慢，这一步未执行。请稍后重试。");

    // A provider can finish while WPF is busy. WaitAsync then has a result
    // even though the lookup budget expired before we could show it.
    // A superseded request must never create a preview or start a fallback.
    internal static async Task<DesktopMatch> AwaitLookup(Task<DesktopMatch> lookup,
        CancellationToken limit, CancellationToken session = default)
    {
        try
        {
            var result = await lookup.WaitAsync(limit);
            session.ThrowIfCancellationRequested();
            limit.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !session.IsCancellationRequested)
        {
            throw new LookupTimeout();
        }
    }

    async Task<DesktopMatch> LocateLocal(DesktopCommand command, InstantIntent? intent, CancellationToken ct)
    {
        var selected = target;
        var marked = lastPoint;
        var prior = lastWrite;
        var scrolled = lastScroll;
        ForgetReference();
        long now = Environment.TickCount64;
        DesktopMatch Resolve()
        {
            ct.ThrowIfCancellationRequested();
            if (intent?.Adjacent is { } direction)
            {
                if (marked == null || now - marked.When > ContextLifetimeMs || marked.Target != selected)
                    throw new LocalMiss("先标出一个控件，再指定它上面或下面的同名控件。");
                return selected.Adjacent(marked.Mark, direction == AdjacentPoint.Above, marked.PopupOnly, ct);
            }
            if (intent?.Ordinal is { } ordinal)
                return selected.Ordinal(command.Value, ordinal, intent.PopupOnly, command.Shape, command.Note, ct);
            if (intent?.RequiresBrowser == true && !BrowserWindow.IsBrowser(selected))
                throw new LocalMiss("请先切到浏览器，再说「在本页查找」。");
            if (intent?.RepeatScroll == true && (scrolled == null || scrolled.Target != selected ||
                now - scrolled.When > ContextLifetimeMs || scrolled.After.Command.Value != command.Value))
                throw new LocalMiss("没有可接续的滚动位置，请重新指定方向。");

            var match = selected.Locate(command, ct, prior);
            if (intent?.PopupOnly == true && match.Origin?.Popup == null)
                throw new LocalMiss("没有在当前弹窗找到这个控件。");
            if (intent?.RepeatScroll == true && !SameScroll(scrolled!.After, match))
                throw new LocalMiss("滚动区域或位置已变，请重新指定方向。");
            if (intent?.RequiresBrowser == true)
                match = match with { BrowserOnly = true, Scope = ControlScope.Read(selected) };
            return match;
        }
        var result = await AwaitLookup(Task.Run(Resolve,ct),ct);
        if (target != selected) throw new OperationCanceledException();
        return result;
    }

    internal static bool SameScroll(DesktopMatch previous, DesktopMatch fresh) =>
        previous.Method == Mechanism.Scroll && fresh.Method == Mechanism.Scroll &&
        previous.ScrollPercent is { } percent && double.IsFinite(percent) && percent == fresh.ScrollPercent &&
        previous.ScrollViewSize == fresh.ScrollViewSize && previous.Scope != null && previous.Scope == fresh.Scope &&
        previous.Command == fresh.Command && previous.Bounds == fresh.Bounds &&
        previous.Id.Length > 0 && previous.Id.SequenceEqual(fresh.Id);

    // Only a successful UIA readback establishes the position that "again" refers to.
    void RememberScroll(DesktopTarget selected, DesktopMatch match, Applied result)
    {
        if (selected == target && match.Method == Mechanism.Scroll && result.Outcome == Outcome.Done &&
            result.VerifiedScrollPercent is { } after && match.ScrollPercent is { } before &&
            (match.Command.Value == "up" ? after < before : after > before))
            lastScroll = new(selected, match with { ScrollPercent = after }, Environment.TickCount64);
    }

    async Task ShowLocalPoint(DesktopMatch match, CancellationTokenSource source, bool popupOnly)
    {
        var selected = target;
        var occupied = match.Command.Note == null && match.Command.Shape != MarkerShape.Arrow
            ? [] : match.Board?.Stones() ?? await FreeSpaceAsync(source.Token);
        if (source != request || source.IsCancellationRequested || selected != target || !IsActive ||
            selected.Frame != match.Frame) return;
        if (match.Origin != null)
            lastPoint = new(selected, match, popupOnly || match.Origin.Popup != null, Environment.TickCount64);
        if (match.Command.Note != null || match.Command.Shape == MarkerShape.Arrow)
            ShowGuide([match], null, occupied);
        else
        {
            ShowMatch(match);
            RememberDrawing([match], [], false);
        }
        ReadyForText($"已标出「{match.Command.Value}」");
    }

    CancellationTokenSource? watchingMarks;

    void StopWatchingMarks()
    {
        var previous = watchingMarks;
        watchingMarks = null;
        previous?.Cancel();
    }

    void WatchMarks(IReadOnlyList<DesktopMatch> marks)
    {
        StopWatchingMarks();
        if (!marks.Any(m => m.Origin != null || m.Board != null)) return;
        watchingMarks = new();
        _ = RefreshMarksAsync(watchingMarks,target,marks);
    }

    static bool MarksStillMatch(DesktopTarget selected, IReadOnlyList<DesktopMatch> marks, CancellationToken token)
    {
        if (marks.Any(m => m.Board != null))
        {
            var board = BoardPage.Read(selected, token);
            if (marks.Any(m => m.Board != null && m.Board != board)) return false;
        }
        if (marks.All(m => m.Origin == null)) return true;
        var names = marks.Where(m => m.Origin != null).Select(m => m.Command.Value).ToArray();
        var inline = marks.All(m => m.Origin?.Popup != null);
        var fresh = ControlReader.Read(selected, true, token, requested:names, popupOnly:inline);
        return marks.All(m => m.Origin == null || fresh.Revalidate(m, m.Origin.Popup != null));
    }

    async Task RefreshMarksAsync(CancellationTokenSource owner, DesktopTarget selected, IReadOnlyList<DesktopMatch> marks)
    {
        using var watch = new ControlWatch(selected);
        try
        {
            while (IsVisible && target == selected && ReferenceEquals(owner,watchingMarks))
            {
                if (await watch.WaitAsync(watch.Version, 1100, owner.Token)) await Task.Delay(65,owner.Token);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
                limit.CancelAfter(1850);
                var token = limit.Token;
                if (!await Task.Run(() => MarksStillMatch(selected,marks,token), token).WaitAsync(token)) break;
            }
        }
        catch (Exception) { /* Never keep unknown geometry on the screen. */ }
        finally
        {
            if (ReferenceEquals(watchingMarks,owner))
            {
                watchingMarks = null;
                if (IsVisible && target == selected && ReferenceEquals(pending,marks[0]))
                {
                    Withdraw("界面已变化，请重新指示");
                }
            }
            owner.Dispose();
        }
    }
}
