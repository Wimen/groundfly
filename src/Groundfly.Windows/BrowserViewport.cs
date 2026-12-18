using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Chromium can leave a full-size child window for each tab visible to
// Win32, and publish a separate outer document for each of them in UIA.
// Restrict this recovery to a foreground window whose whole content area
// has one hit owner. It never makes a background document a click target.
internal static class BrowserViewport
{
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);

    // A background child can retain its size but report the client
    // origin instead of its content offset. This can exclude a duplicate
    // from consideration. It cannot identify the foreground document.
    internal static bool Duplicate(Rect client,Rect viewport,Rect other) =>
        other==viewport || other.Size==viewport.Size && other.Location==client.Location &&
        viewport.Width>=client.Width*.8 && viewport.Height>=client.Height*.6;

    internal static bool Covers(Rect client,Rect viewport,Rect other)
    {
        if (client.IsEmpty || !client.Contains(viewport) || viewport.Width<220 || viewport.Height<220)
            return false;
        var visible=Rect.Intersect(client,other);
        return visible.IsEmpty || visible.Width<=0 || visible.Height<=0 || viewport.Contains(visible) ||
            Duplicate(client,viewport,other);
    }

    // Query the native Z order at the center, sides and corners. Surface
    // edges are deliberately inset to avoid the window resize border.
    internal static nint Owner(Rect viewport)
    {
        if (viewport.IsEmpty || viewport.Width<220 || viewport.Height<220) return 0;
        nint owner=0;
        for(int i=0;i<9;i++)
        {
            int x=(int)(viewport.Left+6+(viewport.Width-12)*(i%3)/2);
            int y=(int)(viewport.Top+6+(viewport.Height-12)*(i/3)/2);
            var hit=WindowFromPoint(new(){X=x,Y=y});
            if (hit==0 || owner!=0 && owner!=hit) return 0;
            owner=hit;
        }
        return owner;
    }

    internal static bool Resolve(ControlScope scope,IReadOnlyList<nint> windows,out nint renderer)
    {
        renderer=0;
        if (GetForegroundWindow()!=scope.Handle || !scope.Desktop || windows.Count<2) return false;
        var client=scope.Client;
        if (client.IsEmpty || client.Width<220 || client.Height<220) return false;
        var owner=WindowFromPoint(new() { X=(int)(client.Left+client.Width/2), Y=(int)(client.Top+client.Height/2) });
        if (owner==0 || !windows.Contains(owner) || !InputSurface.Available(owner) ||
            !GetWindowRect(owner,out var box) || box.Right<=box.Left || box.Bottom<=box.Top) return false;
        var viewport=box.Rect;
        foreach(var hwnd in windows)
        {
            if (!GetWindowRect(hwnd,out var bounds) || bounds.Right<bounds.Left || bounds.Bottom<bounds.Top ||
                !Covers(client,viewport,bounds.Rect)) return false;
        }
        if (Owner(viewport)!=owner || GetForegroundWindow()!=scope.Handle ||
            !GetWindowRect(owner,out var fresh) || fresh.Right<=fresh.Left || fresh.Bottom<=fresh.Top ||
            fresh.Rect!=viewport || !IsWindowVisible(owner) || GetWindowThreadProcessId(owner,out int pid)==0 ||
            pid!=scope.Pid) return false;
        renderer=owner;
        return true;
    }

    // Resolve UIA duplicates only by the current hit path. No selection
    // by title, URL, enumeration order or the renderer of a cached parent.
    internal static AutomationElement? Document(ControlScope scope,AutomationElement root,
        IReadOnlyList<AutomationElement> documents,CancellationToken ct)
    {
        if (documents.Count<2 || !scope.Desktop || GetForegroundWindow()!=scope.Handle ||
            !ChromiumAccessibility.RendererFor(scope,out var renderer) || renderer==0 ||
            !GetWindowRect(renderer,out var box) || box.Right<=box.Left || box.Bottom<=box.Top)
            return null;
        var viewport=box.Rect;
        if (!scope.Client.Contains(viewport) || Owner(viewport)!=renderer ||
            !InputSurface.Available(renderer) || documents.Any(d=>!Duplicate(scope.Client,viewport,d.Current.BoundingRectangle)))
            return null;
        var point=new Point(viewport.Left+viewport.Width/2,viewport.Top+viewport.Height/2);
        var node=AutomationElement.FromPoint(point);
        AutomationElement? active=null;
        for(int depth=0;node!=null && depth<48;depth++)
        {
            ct.ThrowIfCancellationRequested();
            if (Automation.Compare(node,root))
            {
                if (active==null || documents.Count(d=>Automation.Compare(d,active))!=1 ||
                    GetForegroundWindow()!=scope.Handle || Owner(viewport)!=renderer) return null;
                return active;
            }
            var info=node.Current;
            if (info.ProcessId!=scope.Pid || info.IsOffscreen || info.IsPassword) return null;
            if (info.ControlType==ControlType.Document)
            {
                if (active!=null || !info.IsEnabled || info.BoundingRectangle!=viewport) return null;
                active=node;
            }
            node=TreeWalker.RawViewWalker.GetParent(node);
        }
        return null;
    }
}
