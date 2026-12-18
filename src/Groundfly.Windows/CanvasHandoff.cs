using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// A mouse move advances LastInputInfo. It does not by itself produce a
// capture/release pair in Chromium. Observe just that foreground browser's
// WinEvents, never keys, raw mouse messages, user positions or event history.
// This object is created, used and disposed on the bar's dispatcher thread.
internal sealed class CanvasHandoff : IDisposable
{
    const uint CaptureStart=8,CaptureEnd=9,SkipOwnProcess=2;
    delegate void Notify(nint hook,uint kind,nint window,int obj,int child,uint thread,uint when);
    [DllImport("user32.dll")] static extern nint SetWinEventHook(uint first,uint last,nint module,
        Notify callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] static extern bool IsChild(nint parent,nint child);

    // The embedded clock is a DWORD, including during tick wrap. A late
    // release or an old event cannot complete the next capture.
    internal sealed class Gesture(uint sent)
    {
        nint pressed;
        uint start;
        uint? released;
        internal void Signal(bool begin,nint window,uint when)
        {
            released=null;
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
    nint hook;
    int dispatch;
    Gesture? gesture;
    CollaborationView? baseline,confirmed;
    BrowserCanvas? canvas;

    internal CanvasHandoff() => callback=Changed;

    internal bool Active => hook!=0;

    // A spoken question can rebase an open wait. Discard old evidence
    // and observe only subsequent gestures against the new baseline.
    internal void Restore(CollaborationView view,BrowserCanvas? surface)
    {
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
        if (thread==0 || pid<=0 || target.Pid!=pid || target.Handle!=GetForegroundWindow() ||
            view.Tick is not uint sent || view.Frame?.Scope==null || view.Layout==null) return;
        hook=SetWinEventHook(CaptureStart,CaptureEnd,0,callback,(uint)pid,thread,SkipOwnProcess);
        if (hook==0) return;
        baseline=view;
        canvas=surface;
        gesture=new(sent);
    }

    void Changed(nint sender,uint kind,nint window,int obj,int child,uint thread,uint when)
    {
        if (hook==0 || hook!=sender || baseline==null || obj!=0 || child!=0 || window==0) return;
        var hwnd=baseline.Target.Handle;
        if (GetForegroundWindow()!=hwnd || window!=hwnd && !IsChild(hwnd,window)) return;
        confirmed=null;
        gesture?.Signal(kind==CaptureStart,window,when);
    }

    internal void Clear()
    {
        if (hook!=0) UnhookWinEvent(hook);
        hook=0;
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
            GetForegroundWindow()!=scope.Handle || current.Frame is not { } b || !original.SameSource(b))
        {
            Clear();
            return null;
        }
        // A veto during a read may require another observation. Only the
        // same confirmed pixels can carry that proof across a retry.
        if (confirmed!=null && confirmed.Equivalent(current)) return dispatch;
        confirmed=null;
        if (first?.Frame is not { } a || ReferenceEquals(a.Preview,b.Preview) ||
            first.Tick!=current.Tick || !original.SameSource(a) || first.Stamp!=current.Stamp ||
            first.Target!=current.Target || !layout.SameAs(first.Layout) ||
            !signal.Recent(current.Tick,unchecked((uint)Environment.TickCount))) return null;

        // Keep browser accessibility and pixel comparisons off the WinEvent
        // callback and the UI thread. Re-check the original document identity.
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(1400);
        var token=limit.Token;
        bool SameCanvas()
        {
            var area=surface.Surface;
            var center=new Point(area.Left+area.Width/2,area.Top+area.Height/2);
            return VisualChange.LocalChange(original.Preview,a.Preview,b.Preview,scope.Client,area) &&
                BrowserCanvas.At(scope,center,token)==surface;
        }
        try
        {
            if (await Task.Run(SameCanvas,token).WaitAsync(token) && gesture==signal &&
                signal.Recent(current.Tick,unchecked((uint)Environment.TickCount)) &&
                LastInputTick()==current.Tick && GetForegroundWindow()==scope.Handle)
            {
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
