using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// A one-use capability for the foreground canvas seen by a desktop-video
// observation. It is never a general coordinate input endpoint. Bind and
// Send both run on MTA workers. No COM objects cross the preview boundary.
internal sealed class VisualClick
{
    readonly CollaborationView view;
    readonly BrowserCanvas canvas;
    readonly Point at;
    readonly byte[] digest;
    int consumed;
    internal Rect Area { get; }
    internal Rect Surface => canvas.Surface;
    internal BrowserCanvas Canvas => canvas;

    VisualClick(CollaborationView view,Rect area,BrowserCanvas canvas,byte[] digest)
    {
        this.view=view;
        this.canvas=canvas;
        this.digest=digest;
        Area=area;
        at=Center(area);
    }

    static Point Center(Rect area) => new(area.Left+area.Width/2,area.Top+area.Height/2);

    static bool Current(CollaborationView view) => view.Target is { Desktop:true,Background:false } target &&
        view.Tick is { } tick && GetForegroundWindow()==target.Handle && LastInputTick()==tick &&
        view.Frame?.IsClientCurrent(target)==true && WindowCatalog.TitleStamp(target)==view.Stamp.Title &&
        view.Layout?.SameAs(DesktopScreen.Current())==true && InputSurface.Available(target.Handle);

    // A canvas can repaint without changing any accessibility identity.
    // Retain only a digest of its native client pixels, independent of JPEG
    // rounding, browser chrome and animations elsewhere in the document.
    internal static byte[]? Fingerprint(byte[] source,int width,int height,Rect client,Rect surface)
    {
        if (width is <1 or >8192 || height is <1 or >8192 || width*height>24000000 ||
            source.Length<width*height*4 || client.Width!=width || client.Height!=height ||
            !client.Contains(surface) || surface.Width<128 || surface.Height<128) return null;
        int left=(int)Math.Floor(surface.Left-client.Left),top=(int)Math.Floor(surface.Top-client.Top);
        int right=(int)Math.Ceiling(surface.Right-client.Left),bottom=(int)Math.Ceiling(surface.Bottom-client.Top);
        if (left<0 || top<0 || right>width || bottom>height || left>=right || top>=bottom) return null;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int stride=(right-left)*4;
        var row=ArrayPool<byte>.Shared.Rent(stride);
        try
        {
            for (int y=top;y<bottom;y++)
            {
                source.AsSpan((y*width+left)*4,stride).CopyTo(row);
                // Bgr32's fourth byte is padding, not visible content.
                for (int i=3;i<stride;i+=4) row[i]=0;
                hash.AppendData(row,0,stride);
            }
            return hash.GetHashAndReset();
        }
        finally { ArrayPool<byte>.Shared.Return(row,clearArray:true); }
    }

    internal static void CheckPixels(byte[] expected,byte[]? fresh)
    {
        if (fresh==null || !expected.AsSpan().SequenceEqual(fresh)) throw new DesktopDispatch.InputChanged();
    }

    static byte[]? Capture(CollaborationView view,Rect surface,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (!Current(view) || view.Frame?.Scope is not { } scope) return null;
            var digest=WindowFrame.ReadPixels(view.Target,(source,w,h)=>Fingerprint(source,w,h,scope.Client,surface));
            ct.ThrowIfCancellationRequested();
            return Current(view) ? digest : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or
            COMException or NotSupportedException or UnauthorizedAccessException) { return null; }
    }

    internal static VisualClick? Bind(CollaborationView view,DesktopCommand command,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (command is not { Action:DesktopAction.Click,Point:{ } point,Target:null } ||
            view.Layout==null || view.Frame?.Scope is not { } scope ||
            CollaborationView.Project(scope,view.Layout,view.Stamp.Revision,point) is not { } area ||
            !Current(view) || !BrowserWindow.IsBrowser(view.Target,chromiumOnly:true)) return null;
        try
        {
            bool warming=ChromiumAccessibility.Prepare(view.Target,scope,ct);
            var at=Center(area);
            if (!Current(view) || !Hit(scope,at)) return null;
            var canvas=BrowserCanvas.At(scope,at,ct);
            // Chromium publishes web accessibility asynchronously. A cold
            // lookup can request a fresh provider sample only while the same
            // client image and input epoch are still present. Never retry Send.
            if (canvas==null && warming)
            {
                if (ct.WaitHandle.WaitOne(180)) ct.ThrowIfCancellationRequested();
                if (!Current(view) || !Hit(scope,at)) return null;
                var fresh=CollaborationView.Read(view.Target,view.Stamp.Revision,true,true,ct);
                if (fresh.Tick!=view.Tick || !view.Equivalent(fresh) || !Current(view)) return null;
                canvas=BrowserCanvas.At(scope,at,ct);
            }
            if (canvas==null || Capture(view,canvas.Surface,ct) is not { } digest) return null;
            var result=new VisualClick(view,area,canvas,digest);
            ct.ThrowIfCancellationRequested();
            return result.Visible() ? result : null;
        }
        catch (Exception ex) when (ex is CollaborationView.Moving or COMException or ElementNotAvailableException or ElementNotEnabledException or
            InvalidOperationException or ArgumentException or Win32Exception or UnauthorizedAccessException or
            TimeoutException or NotSupportedException or InvalidCastException) { return null; }
    }

    // No activation, window switching or cursor restoration. The caller
    // must retain the observation revision and user input epoch on the ticket.
    internal Applied Send(DesktopDispatch.Ticket ticket)
    {
        var ct=ticket.Token;
        ct.ThrowIfCancellationRequested();
        ticket.CheckInput();
        if (Interlocked.Exchange(ref consumed,1)!=0 || !Visible() ||
            !BrowserWindow.IsBrowser(view.Target,chromiumOnly:true) ||
            BrowserCanvas.At(view.Frame!.Scope!.Value,at,ct)!=canvas)
            throw new DesktopDispatch.InputChanged();
        // UIA and MSAA are cross-process calls. Sample again after both
        // finish, before claiming a ticket or moving the pointer.
        ticket.CheckInput();
        CheckPixels(digest,Capture(view,Surface,ct));
        ct.ThrowIfCancellationRequested();
        var bounds=view.Layout!.Bounds;
        var result=VisualPointer.Send(
            VisualPointer.Absolute((int)at.X,(int)bounds.Left,(int)bounds.Width),
            VisualPointer.Absolute((int)at.Y,(int)bounds.Top,(int)bounds.Height),ticket,Visible);
        return result.CanReview ? result with { GestureTick=LastInputTick() } : result;
    }

    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32.dll")] static extern bool GetClipCursor(out Box box);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref GuiInfo info);
    [DllImport("user32.dll")] static extern nint GetWindow(nint hwnd,uint command);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(nint hwnd,out uint affinity);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd,uint id,out uint value,uint size);

    [StructLayout(LayoutKind.Sequential)]
    struct GuiInfo
    {
        internal int Size;
        internal uint Flags;
        internal nint Active,Focus,Capture,MenuOwner,MoveSize,Caret;
        internal Box CaretRect;
    }

    static bool Hit(ControlScope scope,Point at)
    {
        var hit=WindowFromPoint(new() { X=(int)at.X,Y=(int)at.Y });
        return hit!=0 && GetAncestor(hit,2)==scope.Handle && GetWindowThreadProcessId(hit,out int pid)!=0 &&
            pid==scope.Pid && InputSurface.Available(hit);
    }

    // The annotation windows span the client even when only a short label
    // is visible. Only our capture-excluded, click-through drawing layers
    // may be ignored. This never exempts the bar or another process.
    static bool DrawingLayer(nint hwnd)
    {
        const int Required=0x08000000 | 0x00080000 | 0x20; // NOACTIVATE | LAYERED | TRANSPARENT
        return GetWindowThreadProcessId(hwnd,out var pid)!=0 && pid==Environment.ProcessId &&
            (GetStyle(hwnd,-20)&Required)==Required && GetWindowDisplayAffinity(hwnd,out var affinity) &&
            affinity==0x11 && GetWindowThreadProcessId(hwnd,out var current)!=0 && current==pid;
    }

    // Windows above the root can cover the target without receiving focus,
    // even when the point itself would pass a hit test. Fail closed on a
    // changing z-order or an unreadable visible occluder.
    static bool Uncovered(nint hwnd,Rect surface)
    {
        const uint Previous=3,Cloaked=14;
        int count=0;
        for (nint other=GetWindow(hwnd,Previous);other!=0;other=GetWindow(other,Previous))
        {
            if (++count>256 || other==hwnd) return false;
            if (!IsWindowVisible(other) || IsIconic(other)) continue;
            if (!GetWindowRect(other,out var box)) return false;
            if (box.Left>=surface.Right || box.Right<=surface.Left || box.Top>=surface.Bottom ||
                box.Bottom<=surface.Top || box.Left>=box.Right || box.Top>=box.Bottom) continue;
            if (DrawingLayer(other)) continue;
            if (DwmGetWindowAttribute(other,Cloaked,out uint cloaked,sizeof(uint))!=0 || cloaked==0) return false;
        }
        return true;
    }

    bool Visible()
    {
        if (!Current(view) || view.Frame?.Scope is not { } scope ||
            !WorkArea(at).Contains(Surface) || !Uncovered(scope.Handle,Surface) ||
            GetSystemMetrics(23)!=0 || !GetClipCursor(out var clip) || // SM_SWAPBUTTON
            at.X<clip.Left || at.X>=clip.Right || at.Y<clip.Top || at.Y>=clip.Bottom) return false;
        var gui=new GuiInfo { Size=Marshal.SizeOf<GuiInfo>() };
        // A mouse capture, active menu or move/size loop can redirect the
        // input even if the visible client still owns the foreground.
        return GetGUIThreadInfo(0,ref gui) && gui.Active==scope.Handle && gui.Capture==0 &&
            gui.MenuOwner==0 && gui.MoveSize==0 && (gui.Flags&0x1e)==0 &&
            Hit(scope,at) && LastInputTick()==view.Tick && GetForegroundWindow()==scope.Handle;
    }
}
