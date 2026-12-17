using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Threading;
using Groundfly.Core;

namespace Groundfly.Windows;

// A notification is only a reason to look again. The callback never calls UI
// Automation, reads text, walks the desktop or dispatches an action.
internal sealed class ControlWatch : IDisposable
{
    const uint MenuStart = 4, MenuPopupEnd = 7;
    const uint Created = 0x8000, Focus = 0x8005, Location = 0x800B, Name = 0x800C;
    const int WindowObject = 0, ClientObject = -4, MenuObject = -3;
    delegate void Notify(nint hook, uint kind, nint window, int control, int child, uint thread, uint when);
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint first, uint last, nint module,
        Notify callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
    [StructLayout(LayoutKind.Sequential)]
    struct ThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Native.Box CaretBounds;
    }

    readonly Dispatcher? owner = Dispatcher.FromThread(Thread.CurrentThread);
    readonly DesktopTarget target;
    readonly Notify callback;
    readonly List<nint> hooks = [];
    TaskCompletionSource? signal;
    long version;
    int stopped;
    internal long Version => Interlocked.Read(ref version);
    internal bool Registered => hooks.Count != 0;

    internal ControlWatch(DesktopTarget selected)
    {
        target = selected;
        callback = Changed;
        // Out-of-context hooks need a message pump. Timed refresh also works
        // without hooks if the provider, thread or OS cannot supply events.
        if (owner == null || selected.Background || !selected.Visible || selected.Pid <= 0) return;
        void Register(uint first, uint last)
        {
            var hook = SetWinEventHook(first, last, 0, callback, (uint)selected.Pid, 0, 2); // skip our own process
            if (hook != 0) hooks.Add(hook);
        }
        Register(MenuStart, MenuPopupEnd);
        Register(Created, Focus); // create, destroy, show, hide, reorder, focus
        Register(Location, Name); // omit hover state, caret and value changes
        if (Registered) owner.ShutdownStarted += Shutdown;
    }

    void Shutdown(object? sender, EventArgs e) => Dispose();

    void Changed(nint hook, uint kind, nint window, int control, int child, uint thread, uint when)
    {
        if (Volatile.Read(ref stopped) != 0 || window == 0 ||
            control is not (WindowObject or ClientObject or MenuObject) ||
            (window != target.Handle && !IsChild(target.Handle, window))) return;
        Interlocked.Increment(ref version);
        Interlocked.Exchange(ref signal, null)?.TrySetResult();
    }

    // Take Version before starting a query. Events arriving during the query
    // cannot get lost between its completion and the following wait.
    internal async Task<bool> WaitAsync(long observed, int timeoutMs, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
        ct.ThrowIfCancellationRequested();
        var pending = Volatile.Read(ref signal);
        if (pending == null)
        {
            var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = Interlocked.CompareExchange(ref signal, next, null) ?? next;
        }
        if (Volatile.Read(ref stopped) == 0 && Version == observed)
        {
            try { await pending.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), ct); }
            catch (TimeoutException) { }
        }
        ct.ThrowIfCancellationRequested();
        return Volatile.Read(ref stopped) == 0 && Version != observed;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        Interlocked.Exchange(ref signal, null)?.TrySetResult();
        // UnhookWinEvent must run on the installing thread.
        if (owner == null) return;
        void Release()
        {
            owner.ShutdownStarted -= Shutdown;
            foreach (var hook in hooks) UnhookWinEvent(hook);
            hooks.Clear();
            GC.KeepAlive(callback);
        }
        if (owner.CheckAccess()) Release();
        else if (!owner.HasShutdownStarted) owner.BeginInvoke(Release);
    }

    sealed record Sample(ControlScope Scope, DesktopMatch Match, uint ThreadId, nint Focused)
    {
        internal bool SameAs(Sample? last) => last != null && Scope == last.Scope &&
            ThreadId == last.ThreadId && Focused == last.Focused && Match.Command == last.Match.Command &&
            Match.Frame == last.Match.Frame && Match.Bounds == last.Match.Bounds &&
            Match.Method == last.Match.Method && Match.Checked == last.Match.Checked &&
            Match.ScrollPercent == last.Match.ScrollPercent && Match.Origin == last.Match.Origin &&
            Match.Id.SequenceEqual(last.Match.Id);
    }

    static Sample? Observe(DesktopTarget selected, DesktopCommand next, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var scope = ControlScope.Read(selected);
        if (!IsWindowEnabled(selected.Handle)) return null;
        DesktopMatch match;
        try { match = selected.Locate(next, ct); }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or COMException)
        {
            return null; // This control may still be appearing or changing.
        }
        ct.ThrowIfCancellationRequested();
        if (match.Frame != scope.Frame || scope != ControlScope.Read(selected)) return null;
        uint thread = 0;
        nint focused = 0;
        if (match.Method == Mechanism.Navigate)
        {
            // A keyboard gesture has no control ID. Require a stable target
            // thread and focus within the window (or inactive behind our UI).
            thread = Native.GetWindowThreadProcessId(selected.Handle, out int pid);
            var info = new ThreadInfo { Size = (uint)Marshal.SizeOf<ThreadInfo>() };
            if (thread == 0 || pid != selected.Pid || !GetGUIThreadInfo(thread, ref info)) return null;
            focused = info.Focus;
            if (focused != 0 && focused != selected.Handle && !IsChild(selected.Handle, focused)) return null;
        }
        return new(scope, match, thread, focused);
    }

    // Report completed probes without exposing an element or authorizing an
    // action. The next step still performs its own normal resolution and review.
    internal static async Task<int> WaitForStableAsync(DesktopTarget selected, DesktopCommand next, CancellationToken ct,
        ResultGate? result = null, Action? current = null, Action<bool>? sampled = null)
    {
        ct.ThrowIfCancellationRequested();
        if (next.Action == DesktopAction.Explain) return 0;
        using var watch = new ControlWatch(selected);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(next.Action == DesktopAction.Point ? 3500 : 2200);
        var token = limit.Token;
        int attempts = 0;
        Sample? previous = null;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                current?.Invoke();
                var observed = watch.Version;
                attempts++;
                // A slow cross-process provider cannot block the dispatcher or
                // start overlapping probes. A timed-out result has no consumer.
                var sample = await Task.Run(() => Observe(selected, next, token), token).WaitAsync(token);
                token.ThrowIfCancellationRequested();
                current?.Invoke();
                if (sample != null && result != null && !result.Changed(sample.Match)) sample = null;
                sampled?.Invoke(sample != null);
                if (watch.Version == observed && sample?.SameAs(previous) == true)
                {
                    result?.Bind(sample.Match);
                    return attempts;
                }
                previous = watch.Version == observed ? sample : null;
                if (await watch.WaitAsync(observed, sample == null ? 95 : 45, token))
                {
                    previous = null;
                    await Task.Delay(16, token); // Coalesce bursts of structure notifications.
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && limit.IsCancellationRequested)
        {
            if (result != null) throw new ResultGate.Unchanged();
            throw new InvalidOperationException("Next control did not become stable");
        }
    }
}
