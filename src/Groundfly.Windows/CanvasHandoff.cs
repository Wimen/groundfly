using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// A mouse move advances LastInputInfo. It does not by itself produce a
// capture/release pair in Chromium. Observe just that foreground browser's
// WinEvents. Check containment in the callback without retaining a position.
// No keys, raw mouse messages or event history.
// This object is created, used and disposed on the bar's dispatcher thread.
internal sealed class CanvasHandoff : IDisposable
{
    const uint CaptureStart=8,CaptureEnd=9,SkipOwnProcess=2;
    delegate void Notify(nint hook,uint kind,nint window,int obj,int child,uint thread,uint when);
    [DllImport("user32.dll",SetLastError=true)] static extern nint SetWinEventHook(uint first,uint last,nint module,
        Notify callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);

    // The embedded clock is a DWORD, including during tick wrap. A late
    // release or an old event cannot complete the next capture.
    internal sealed class Gesture(uint sent)
    {
        nint pressed;
        uint start;
        uint? released;
        // A later movement must not lend the callback a different hit.
        internal static bool EventMatches(uint when,uint input) => unchecked(when-input)<=250;
        internal static bool CanReuse(uint confirmed,uint frame,uint? latest) =>
            confirmed==frame && latest==frame;
        internal bool Paired => released.HasValue;
        internal int Version { get; private set; }
        internal void Signal(bool begin,nint window,uint when,bool onCanvas)
        {
            Version++;
            released=null;
            if (!onCanvas) { pressed=0; return; }
            if (begin)
            {
                pressed=unchecked((int)(when-sent))>0 ? window : 0;
                start=when;
            }
            else
            {
                if (pressed!=0 && pressed==window && unchecked(when-start)<=3000) released=when;
                pressed=0;
            }
        }

        internal bool Recent(uint? tick,uint now) => released is uint up && tick is uint input &&
            unchecked((int)(input-sent))>0 && unchecked((int)(input-up))>=-250 &&
            unchecked(now-up)<=3000 && unchecked(now-input)<=3000;
    }

    readonly Notify callback;
    readonly VisualHistory exclusions;
    readonly Func<CancellationToken,Task<CollaborationView>> read;
    readonly Func<bool> interrupted;
    readonly CancellationToken lifetime;
    CancellationTokenSource? sampling;
    nint hook,renderer;
    int dispatch;
    Gesture? gesture;
    CollaborationView? baseline,confirmed;
    BrowserCanvas? canvas;

    internal CanvasHandoff(Func<CancellationToken,Task<CollaborationView>> read,Func<bool> interrupted,
        CancellationToken lifetime,VisualHistory exclusions)
    {
        this.exclusions=exclusions;
        this.read=read;
        this.interrupted=interrupted;
        this.lifetime=lifetime;
        callback=Changed;
    }

    // Isolated Windows trial only. Retain no content, handles, positions or user identifiers.
    internal static Action<string>? Trace;
    internal bool Active => hook!=0;

    // A spoken question can rebase an open wait. Discard old evidence
    // and observe only subsequent gestures against the new baseline.
    internal void Restore(CollaborationView view,BrowserCanvas? surface)
    {
        Trace?.Invoke($"restore active={Active} dispatch={dispatch} surface={surface!=null}");
        if (!Active && dispatch>0 && surface!=null) Listen(view,surface);
    }

    // Arm only after Groundfly's complete input batch and two independent
    // post-dispatch readbacks. A failed subscription leaves the gate closed.
    internal void Arm(CollaborationView view,BrowserCanvas surface)
    {
        dispatch++;
        Listen(view,surface);
    }

    void Listen(CollaborationView view,BrowserCanvas surface)
    {
        Clear();
        var target=view.Target;
        uint thread=GetWindowThreadProcessId(target.Handle,out var pid);
        if (thread==0 || pid<=0 || target.Pid!=pid || target.Handle!=GetForegroundWindow())
        { Trace?.Invoke("listen-owner");return; }
        if(view.Tick is not uint sent || view.Frame?.Scope is not { } scope || view.Layout==null)
        { Trace?.Invoke($"listen-incomplete tick={view.Tick!=null} scope={view.Frame?.Scope!=null} layout={view.Layout!=null}");return; }
        if(!ChromiumAccessibility.RendererFor(scope,out renderer) || renderer==0 || renderer!=surface.Renderer)
        { Trace?.Invoke($"listen-renderer empty={renderer==0}");return; }
        hook=SetWinEventHook(CaptureStart,CaptureEnd,0,callback,(uint)pid,thread,SkipOwnProcess);
        if (hook==0) {Trace?.Invoke("listen-hook-error="+Marshal.GetLastPInvokeError()); return;}
        baseline=view;
        canvas=surface;
        gesture=new(sent);
        Trace?.Invoke($"armed dispatch={dispatch}");
    }

    // Some Chromium versions direct hit tests to the root through a
    // transparent renderer. Either way, require the unique original
    // renderer beneath that point and the original canvas interior.
    internal static bool Inside(ControlScope scope,Rect surface,nint renderer,nint captured,nint hit,
        Rect bounds,Point point) => renderer!=0 && (captured==scope.Handle || captured==renderer) &&
        (hit==scope.Handle || hit==renderer) && bounds.Contains(point) && BrowserCanvas.Fits(scope,surface,point);

    bool OnCanvas(nint window,uint when)
    {
        if (baseline?.Frame?.Scope is not { } scope || canvas==null || renderer==0 ||
            !ChromiumAccessibility.RendererFor(scope,out var active) || active!=renderer ||
            !GetWindowRect(renderer,out var box) || box.Right<=box.Left || box.Bottom<=box.Top ||
            LastInputTick() is not uint input || !Gesture.EventMatches(when,input) ||
            !WindowNavigation.GetCursorPos(out var cursor)) return false;
        return Inside(scope,canvas.Surface,renderer,window,WindowFromPoint(cursor),box.Rect,new(cursor.X,cursor.Y)) &&
            GetForegroundWindow()==scope.Handle && LastInputTick()==input;
    }

    void Changed(nint sender,uint kind,nint window,int obj,int child,uint thread,uint when)
    {
        if (hook==0 || hook!=sender || baseline==null || obj!=0 || child!=0 || window==0) return;
        confirmed=null;
        gesture?.Signal(kind==CaptureStart,window,when,
            GetForegroundWindow()==baseline.Target.Handle && OnCanvas(window,when));
        Trace?.Invoke($"event begin={kind==CaptureStart} paired={gesture?.Paired}");
        sampling?.Cancel();
        if (gesture?.Paired==true && !lifetime.IsCancellationRequested)
        {
            sampling=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            _=SettleAsync(sampling);
        }
    }

    // The previous tool receipt may already be on the wire. Draining that
    // response can take longer than a new gesture stays attributable. Take
    // a bounded pair of local samples now, without publishing or acting.
    // All reads use the bar's current scope and intervention checks.
    async Task SettleAsync(CancellationTokenSource sample)
    {
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            var ct=sample.Token;
            sample.CancelAfter(2700);
            await Task.Delay(90,ct);
            if (confirmed!=null) return;
            var first=await read(ct);
            for (int attempt=0;attempt<3;attempt++)
            {
                await Task.Delay(115,ct);
                if (confirmed!=null) return;
                var second=await read(ct);
                ct.ThrowIfCancellationRequested();
                if (first.Tick==second.Tick && first.Equivalent(second) &&
                    await ObserveAsync(first,second,ct)!=null) return;
                first=second;
            }
        }
        catch (Exception ex) when (sample.IsCancellationRequested || interrupted() || ex is OperationCanceledException or
            CollaborationView.Moving or TimeoutException or InvalidOperationException or Win32Exception or
            ArgumentException or UnauthorizedAccessException) { }
        finally
        {
            if (sampling==sample) sampling=null;
            sample.Dispose();
        }
    }

    internal void Clear()
    {
        sampling?.Cancel();
        if (hook!=0) { UnhookWinEvent(hook); Trace?.Invoke("cleared"); }
        hook=renderer=0;
        gesture=null;
        baseline=confirmed=null;
        canvas=null;
        GC.KeepAlive(callback);
    }

    public void Dispose() => Clear();

    internal async Task<int?> ObserveAsync(CollaborationView? first,CollaborationView current,CancellationToken ct)
    {
        if (baseline is not { Frame:{ Scope:{ } scope } original, Layout:{ } layout } before ||
            canvas is not { } surface || gesture is not { } signal) return null;
        if (before.Target!=current.Target || before.Stamp!=current.Stamp || !layout.SameAs(current.Layout) ||
            GetForegroundWindow()!=scope.Handle || current.Frame is not { } b || !original.SameSource(b) ||
            !ChromiumAccessibility.RendererFor(scope,out var active) || active!=renderer)
        {
            Clear();
            return null;
        }
        // A veto during a read may require another observation. Only the
        // same confirmed pixels can carry that proof across a retry.
        if (confirmed!=null)
        {
            // The ordinary observer can arrive late with a pre-gesture
            // frame. It cannot consume or retire a newer confirmation.
            if (current.Tick is not uint now || confirmed.Tick is not uint then ||
                unchecked((int)(now-then))<0) return null;
            if (confirmed.Equivalent(current) && Gesture.CanReuse(then,now,LastInputTick())) {Trace?.Invoke("confirmed-reused");return dispatch;}
            confirmed=null;
        }
        if (first?.Frame is not { } a || ReferenceEquals(a.Preview,b.Preview) ||
            first.Tick!=current.Tick || !original.SameSource(a) || first.Stamp!=current.Stamp ||
            first.Target!=current.Target || !layout.SameAs(first.Layout) ||
            !signal.Recent(current.Tick,unchecked((uint)Environment.TickCount))) return null;

        // Keep browser accessibility and pixel comparisons off the WinEvent
        // callback and the UI thread. Re-check the original document identity.
        int version=signal.Version;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(1400);
        var token=limit.Token;
        Rect changed=Rect.Empty;
        bool SameCanvas()
        {
            var area=surface.Surface;
            var center=new Point(area.Left+area.Width/2,area.Top+area.Height/2);
            bool pixels=VisualChange.LocalChange(original.Preview,a.Preview,b.Preview,scope.Client,area,out changed);
            bool unchanged=pixels && BrowserCanvas.At(scope,center,token)==surface;
            Trace?.Invoke($"evidence pixels={pixels} same_canvas={unchanged}");
            return unchanged;
        }
        try
        {
            if (await Task.Run(SameCanvas,token).WaitAsync(token) && !ct.IsCancellationRequested &&
                gesture==signal && signal.Version==version && !interrupted() &&
                signal.Recent(current.Tick,unchecked((uint)Environment.TickCount)) &&
                LastInputTick()==current.Tick && GetForegroundWindow()==scope.Handle &&
                ChromiumAccessibility.RendererFor(scope,out var visible) && visible==renderer)
            {
                exclusions.Protect(surface,changed);
                Trace?.Invoke($"confirmed dispatch={dispatch}");
                confirmed=current;
                return dispatch;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is COMException or ElementNotAvailableException or ElementNotEnabledException or
            InvalidOperationException or ArgumentException or Win32Exception or UnauthorizedAccessException or
            TimeoutException or NotSupportedException or InvalidCastException) { }
        return null;
    }
}
