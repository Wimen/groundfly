using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Request the supported platform interfaces for an already authorized foreground
// control lookup. A Chromium-style class is a hint, never a browser identity or
// an input grant. No global screen-reader setting, focus change or page script.
internal static class ChromiumAccessibility
{
    const string Widget = "Chrome_WidgetWin_1", Renderer = "Chrome_RenderWidgetHostHWND";
    const uint Client = unchecked((uint)-4), Root = 2;
    static readonly Guid Accessible = new("618736E0-3C3D-11CF-810C-00AA00389B71");
    // One cold worker per process gets a little more headroom for loading
    // oleacc and the provider. All subsequent surfaces keep the 220 ms cap.
    static readonly AccessibilityWarmup warmup = new(firstBudgetMs:440);

    delegate bool Visit(nint hwnd, nint data);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint parent, Visit visit, nint data);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(nint hwnd, StringBuilder name, int size);
    [DllImport("ole32.dll")] static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(nint hwnd, uint objectId, in Guid iid, out nint accessible);

    static bool Class(nint hwnd, string expected)
    {
        var type = new StringBuilder(64);
        return GetClassName(hwnd,type,type.Capacity) == expected.Length && type.ToString() == expected;
    }

    // A detached renderer is evidence of a stale UIA parent only. It
    // cannot receive input or serve as the current document's identity.
    internal static bool RetiredRenderer(ControlScope scope,nint hwnd) =>
        GetWindowThreadProcessId(hwnd,out var pid)!=0 && pid==scope.Pid &&
        Class(hwnd,Renderer) && !IsWindowVisible(hwnd) && GetAncestor(hwnd,Root)!=scope.Handle;

    // Keep warm-up limited to a single renderer. A browser with a verified
    // input surface can also disambiguate stacked renderers under one root.
    internal static bool RendererFor(ControlScope scope, out nint renderer)
    {
        int visited = 0;
        List<nint> found=[];
        bool valid = true;
        EnumChildWindows(scope.Handle, (hwnd, _) =>
        {
            if (++visited > 64) return valid = false;
            if (!IsWindowVisible(hwnd) || !Class(hwnd, Renderer)) return true;
            if (GetAncestor(hwnd,Root) != scope.Handle ||
                GetWindowThreadProcessId(hwnd,out var pid) == 0 || pid != scope.Pid)
                return valid = false;
            found.Add(hwnd);
            return true;
        },0);
        renderer=0;
        if (!valid) return false;
        if (found.Count>1) return BrowserViewport.Resolve(scope,found,out renderer);
        if (found.Count==1) renderer=found[0];
        return true;
    }

    static bool Unavailable(Exception ex) => ex is COMException or ElementNotAvailableException or TimeoutException or
        InvalidOperationException or UnauthorizedAccessException or Win32Exception or ArgumentException or
        NotSupportedException or DllNotFoundException or EntryPointNotFoundException;

    static void RequestClient(nint hwnd)
    {
        // Microsoft sends WM_GETOBJECT on the client's behalf. Release exactly
        // the native reference we acquired, even on a late COM return.
        nint pointer = 0;
        try { _ = AccessibleObjectFromWindow(hwnd,Client,in Accessible,out pointer); }
        catch (Exception ex) when (Unavailable(ex)) { /* UIA may still be available. */ }
        finally { if (pointer != 0) Marshal.Release(pointer); }
    }

    static void Probe(nint hwnd, AccessibilityWarmup.Surface surface, Func<bool> current)
    {
        if (CoInitializeEx(0,0) < 0) return; // COINIT_MULTITHREADED, never change an existing STA.
        try
        {
            if (!current()) return;
            RequestClient(hwnd);
            // Prefer the renderer when present. The normal lookup always
            // acquires its own UIA root for the original top-level HWND.
            if (surface.Renderer != 0 && hwnd == surface.Root) return;
            ProbeFragment(hwnd,surface,current);
        }
        catch (Exception ex) when (Unavailable(ex)) { /* Ordinary lookup remains authoritative. */ }
        finally { CoUninitialize(); }
    }

    // Keep UIA binding/JIT off the path to both native OBJID_CLIENT requests.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ProbeFragment(nint hwnd, AccessibilityWarmup.Surface surface, Func<bool> current)
    {
        if (!current()) return;
        var root = AutomationElement.FromHandle(hwnd);
        if (!current() || root.Current.ProcessId != surface.Pid || !current()) return;
        _ = root.Current.ControlType;
        if (hwnd != surface.Renderer || !current()) return;
        // Chromium distinguishes native UI from web accessibility requests.
        // Ask for the fragment's role only. Never fetch names, text, values,
        // patterns or descendants of this first child in the warm-up.
        var fragment = TreeWalker.RawViewWalker.GetFirstChild(root);
        if (fragment != null && current() && fragment.Current.ProcessId == surface.Pid && current())
            _ = fragment.Current.ControlType;
    }

    internal static bool Prepare(DesktopTarget target, ControlScope scope, CancellationToken ct) =>
        Prepare(target,scope,ct,out _);

    internal static bool Prepare(DesktopTarget target, ControlScope scope, CancellationToken ct,
        out AccessibilityWarmup.Attempt attempt)
    {
        attempt = default;
        ct.ThrowIfCancellationRequested();
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA || target.Background ||
            scope.Handle == 0 || target.Handle != scope.Handle || target.Pid != scope.Pid ||
            GetForegroundWindow() != scope.Handle || !Class(scope.Handle,Widget) ||
            GetAncestor(scope.Handle,Root) != scope.Handle || !InputSurface.Available(scope.Handle) ||
            !RendererFor(scope,out var renderer)) return false;

        bool Current()
        {
            try
            {
                return GetForegroundWindow() == scope.Handle && Class(scope.Handle,Widget) &&
                    GetAncestor(scope.Handle,Root) == scope.Handle && InputSurface.Available(scope.Handle) &&
                    ControlScope.Read(target) == scope && (renderer == 0 ||
                    RendererFor(scope,out var child) && child == renderer);
            }
            catch (Exception ex) when (Unavailable(ex)) { return false; }
        }

        var surface = new AccessibilityWarmup.Surface(scope.Handle,scope.Pid,scope.ProcessStart,renderer);
        if (!warmup.TryPrepare(surface,Current,(hwnd,valid) => Probe(hwnd,surface,valid),ct,out attempt))
            return false;
        if (!Current()) throw new InvalidOperationException("Window changed during accessibility request");
        return true;
    }
}
