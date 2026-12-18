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

    internal static bool Covers(Rect client,Rect viewport,Rect other)
    {
        if (client.IsEmpty || !client.Contains(viewport) || viewport.Width<220 || viewport.Height<220)
            return false;
        var visible=Rect.Intersect(client,other);
        return visible.IsEmpty || visible.Width<=0 || visible.Height<=0 || viewport.Contains(visible);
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
        var bounds=new Rect[windows.Count];
        int largest=0;
        for(int i=0;i<windows.Count;i++)
        {
            if (!GetWindowRect(windows[i],out var box) || box.Right<box.Left || box.Bottom<box.Top) return false;
            bounds[i]=box.Rect;
            if (bounds[i].Width*bounds[i].Height>bounds[largest].Width*bounds[largest].Height) largest=i;
        }
        var viewport=bounds[largest];
        if (!bounds.All(box=>Covers(scope.Client,viewport,box))) return false;
        var owner=Owner(viewport);
        if (owner==0 || !InputSurface.Available(owner)) return false;
        for(int i=0;i<windows.Count;i++)
            if (windows[i]==owner && bounds[i]==viewport && GetForegroundWindow()==scope.Handle)
            {
                renderer=owner;
                return true;
            }
        return false;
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
            !InputSurface.Available(renderer) || documents.Any(d=>d.Current.BoundingRectangle!=viewport))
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
