using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

internal static class CanvasProbe
{
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromPoint(WindowNavigation.Point point,
        [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible? accessible,
        [MarshalAs(UnmanagedType.Struct)] out object? child);
    [ComImport,Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(in Guid service,in Guid iid,out nint pointer);
    }
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point point);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint hwnd,uint flags);

    static void Diagnose(DesktopTarget target,Point at,CancellationToken ct)
    {
        var scope=ControlScope.Read(target);
        var point=new WindowNavigation.Point { X=(int)at.X,Y=(int)at.Y };
        var handle=WindowFromPoint(point);
        GetWindowThreadProcessId(handle,out var owner);
        Console.WriteLine($"Native root={GetAncestor(handle,2)==target.Handle} owner={owner==target.Pid} availability={InputSurface.Available(handle)} work={WorkArea(at)}");
        try
        {
            var node=AutomationElement.FromPoint(at);
            if (node==null) return;
            var surface=node.Current.BoundingRectangle;
            var root=AutomationElement.FromHandle(target.Handle);
            for (int index=0;node!=null && index<36;index++)
            {
                var n=node.Current;
                Console.WriteLine($" UIA{index} role={n.ControlType.ProgrammaticName}, local role={n.LocalizedControlType}, visible={!n.IsOffscreen}, active={n.IsEnabled}, samePID={n.ProcessId==scope.Pid}, idlen={node.GetRuntimeId()?.Length}, bounds={n.BoundingRectangle}, root={Automation.Compare(node,root)}");
                if (index<3 && n.ControlType!=ControlType.Document)
                {
                    var walker=TreeWalker.RawViewWalker;
                    foreach (bool forward in new[] { true,false })
                    {
                        var peer=node;
                        for (int count=0;count<50;count++)
                        {
                            peer=forward ? walker.GetNextSibling(peer) : walker.GetPreviousSibling(peer);
                            if (peer==null) break;
                            var info=peer.Current;
                            var overlap=Rect.Intersect(surface,info.BoundingRectangle);
                            if (!info.IsOffscreen && !overlap.IsEmpty && overlap.Width>0 && overlap.Height>0)
                                Console.WriteLine($" Overlap index={index} role={info.ControlType.ProgrammaticName} bounds={info.BoundingRectangle} shared={overlap}");
                        }
                    }
                }
                if (n.ControlType==ControlType.Document)
                    Console.WriteLine($" Document URL present={node.GetCurrentPropertyValue(ValuePattern.ValueProperty,true) is string s && Uri.TryCreate(s,UriKind.Absolute,out var uri) && uri.Scheme=="https"}");
                if (Automation.Compare(node,root)) break;
                node=TreeWalker.RawViewWalker.GetParent(node);
            }
            int hr=AccessibleObjectFromPoint(point,out var acc,out var child);
            Console.WriteLine($" MSAA hr={hr:X8} self={child is 0}, service={acc is IServiceProvider}");
            if (hr==0 && acc!=null && child!=null)
            {
                acc.accLocation(out int left,out int top,out int width,out int height,child);
                Console.WriteLine($" MSAA box={left},{top},{width},{height} role={acc.get_accRole(child)}");
                if (acc is IServiceProvider services)
                {
                    foreach (var id in new[] { "E89F726E-C4F4-4C19-BB19-B647D7FA8478","6C9430E9-299D-4E6F-BD01-A82A1E88D3FF" })
                    {
                        var query=services.QueryService(typeof(Accessibility.IAccessible).GUID,new Guid(id),out var ptr);
                        Console.WriteLine($"  IA2 {id[..3]} hr={query:X8} obtained={ptr!=0}");
                        if (ptr!=0) Marshal.Release(ptr);
                    }
                }
            }
            Console.WriteLine($"Fits={BrowserCanvas.Fits(scope,surface,at)}");
            Console.WriteLine($"Tag confirmed={CanvasNode.At(at,surface)}");
            Console.WriteLine($"Bound identity={BrowserCanvas.At(scope,at,ct)!=null}");
        }
        catch (Exception e) { Console.WriteLine($" Probe {e.GetType().Name} {e.HResult:X8} at {e.TargetSite?.Name}"); }
    }

    internal static int Grid(int pid,int x,int y,int step)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        using var source=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        return Task.Run(() =>
        {
            var ct=source.Token;
            var hwnd=GetForegroundWindow();
            if (GetWindowThreadProcessId(hwnd,out int actual)==0 || actual!=pid) return 2;
            var target=DesktopTarget.ForDesktop(hwnd);
            if (!BrowserWindow.IsBrowser(target,true)) return 3;
            var screen=DesktopScreen.Current();
            if (screen is not { Count:1 }) return 4;
            var r=screen.Bounds;
            var view=CollaborationView.Read(target,0,false,true,ct);
            bool passed=true;
            string[] cases=["interactive canvas","static image","link","button","clipped canvas","covered corner"];
            for (int index=0;index<cases.Length;index++)
            {
                int cx=x+step*(index%3),cy=y+step*(index/3);
                var p=new ImagePoint((int)Math.Round((cx-r.X)*1000/(r.Width-1)),(int)Math.Round((cy-r.Y)*1000/(r.Height-1)));
                var command=new DesktopCommand(DesktopAction.Click,"canvas",Point:p);
                var bound=VisualClick.Bind(view,command,ct);
                var hit=AutomationElement.FromPoint(new Point(cx,cy));
                Console.WriteLine($"Fixture {cases[index]} pixel={cx},{cy} role={hit.Current.ControlType.ProgrammaticName} box={hit.Current.BoundingRectangle} permitted={bound!=null}");
                if ((bound!=null)!=(index==0))
                {
                    Diagnose(target,new Point(cx,cy),ct);
                    passed=false;
                }
            }
            return passed ? 0 : 1;
        }).GetAwaiter().GetResult();
    }

    internal static int Inspect(int pid,int x,int y)
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        using var source=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        return Task.Run(() =>
        {
            var ct=source.Token;
            var hwnd=GetForegroundWindow();
            if (GetWindowThreadProcessId(hwnd,out int actual)==0 || actual!=pid) { Console.WriteLine("Foreground is not our isolated Edge"); return 2; }
            var target=DesktopTarget.ForDesktop(hwnd);
            if (!BrowserWindow.IsBrowser(target,true)) { Console.WriteLine("Not identified"); return 3; }
            var screen=DesktopScreen.Current();
            if (screen is not { Count:1 }) return 4;
            var r=screen.Bounds;
            var p=new ImagePoint((int)Math.Round((x-r.X)*1000/(r.Width-1)),(int)Math.Round((y-r.Y)*1000/(r.Height-1)));
            var command=new DesktopCommand(DesktopAction.Click,"canvas",Point:p);
            for (int attempt=0;attempt<3;attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (GetForegroundWindow()!=hwnd) return 5;
                var view=CollaborationView.Read(target,0,false,true,ct);
                var area=view.Guide(command)?.Bounds;
                var start=Environment.TickCount64;
                var bound=VisualClick.Bind(view,command,ct);
                Console.WriteLine($"Attempt {attempt} guide={area}, canvas={bound?.Surface}, elapsed={Environment.TickCount64-start}ms, stable tick={view.Tick==LastInputTick()}");
                if (attempt==0 || bound==null) Diagnose(target,new Point(x,y),ct);
                if (bound!=null)
                {
                    if (VisualClick.Bind(view,command with { Point=new ImagePoint(p.X,43) },ct)!=null ||
                        VisualClick.Bind(view with { Tick=null },command,ct)!=null) return 7;
                    start=Environment.TickCount64;
                    var next=VisualClick.Bind(view,command,ct);
                    Console.WriteLine($"Rebind elapsed={Environment.TickCount64-start}ms");
                    if (next?.Surface!=bound.Surface || attempt!=0) return 8;
                    Console.WriteLine("PASS / stable foreground canvas, rejected toolbar and stale input. No SendInput.");
                    return 0;
                }
                Thread.Sleep(400);
            }
            return 1;
        }).GetAwaiter().GetResult();
    }
}
