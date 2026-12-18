using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

internal static class WebMotionProbe
{
    internal static async Task<int> Run(int pid,string mode)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows") return 2;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        var hwnd=GetForegroundWindow();
        if (GetWindowThreadProcessId(hwnd,out int actual)==0 || actual!=pid) return 3;
        var target=DesktopTarget.ForDesktop(hwnd);
        if(!BrowserWindow.IsBrowser(target,true)) return 4;
        var motion=new WebMotion();
        Task<CollaborationView> Read() => Task.Run(()=>CollaborationView.Read(target,0,true,true,ct),ct);
        var initial=await Read();
        var last=initial;
        await Task.Run(()=>ChromiumAccessibility.Prepare(target,initial.Frame!.Scope!.Value,ct));
        int accepted=0,steady=0,protectedCount=0,negatives=0;
        for(int i=0;i<5;i++)
        {
            await Task.Delay(1075,ct);
            var next=await Read();
            var changed=!last.Equivalent(next);
            var t=Stopwatch.StartNew();
            var same=await motion.SameAsync(last,next,ct);
            var ms=t.ElapsedMilliseconds;
            var repeat=await motion.SameAsync(last,next,ct);
            var frozen=await motion.SameAsync(initial,next,ct);
            var area=initial.Frame!.Scope!.Value.Client;
            var guarded=await motion.SameAsync(last,next,ct,area);
            var elsewhere=await motion.SameAsync(last,next,ct,new Rect(100,340,110,110));
            var known=await motion.SameAsync(last,next with { Tick=next.Tick+9 },ct);
            var title=await motion.SameAsync(last,next with { Stamp=new WindowTaskStamp(0,12345) },ct);
            Console.WriteLine($"OBS {mode} i={i} changed={changed} same={same} repeat={repeat} frozen={frozen} guarded={guarded} elsewhere={elsewhere} known={known} title={title} ms={ms}");
            if(mode=="mixed")
            {
                if (CollaborationView.TryDifference(last.Frame!.Preview,next.Frame!.Preview,128,44,out _) ||
                    CollaborationView.TryDifference(initial.Frame!.Preview,next.Frame!.Preview,128,44,out _))
                    throw new InvalidOperationException("Fixture did not change both the text and the canvas");
            }
            if(changed && same) accepted++;
            if(changed && frozen) steady++;
            if(changed && elsewhere) protectedCount++;
            if(changed && (guarded || known || title || i==0 && (same || repeat))) negatives++;
            if(changed && (i<2 || !same))
            {
                try { Diagnose(last,next); }
                catch (ElementNotAvailableException) { Console.WriteLine("DIFF node replaced during diagnostic"); }
                catch (System.Runtime.InteropServices.COMException) { Console.WriteLine("DIFF node busy during diagnostic"); }
            }
            last=next;
        }
        motion.Reset();
        bool reset=await motion.SameAsync(initial,last,ct);
        Console.WriteLine($"RESULT {mode} accepted={accepted} frozen={steady} protected={protectedCount} unsafe={negatives} reset={reset}");
        if(negatives>0 || reset && !initial.Equivalent(last)) return 5;
        return mode is "negative" or "mixed" ? accepted==0 && steady==0 && protectedCount==0 ? 0 : 6 :
            accepted>=2 && steady>=2 && protectedCount>=2 ? 0 : 7;
    }

    static void Diagnose(CollaborationView before,CollaborationView after)
    {
        var scope=before.Frame!.Scope!.Value;
        var pic=before.Frame!.Preview;
        if(!CollaborationView.TryDifference(pic,after.Frame!.Preview,9999,9999,out var diff)) return;
        var location=new Point(scope.Client.Left+(diff.X+diff.Width/2d)*scope.Client.Width/pic.PixelWidth,
            scope.Client.Top+(diff.Y+diff.Height/2d)*scope.Client.Height/pic.PixelHeight);
        Console.WriteLine($"DIFF {diff} @ {location}, input={before.Tick==after.Tick}, title={before.Stamp==after.Stamp}, source={before.Frame.SameSource(after.Frame)}");
        var focus=AutomationElement.FocusedElement;
        Console.WriteLine($"FOCUS {focus?.Current.ControlType.ProgrammaticName} {string.Join('.',focus?.GetRuntimeId()??[])}");
        var node=AutomationElement.FromPoint(location);
        for (int i=0;i<10 && node!=null;i++,node=TreeWalker.RawViewWalker.GetParent(node))
        {
            var e=node.Current;
            Console.WriteLine($"ROLE {e.ControlType.ProgrammaticName} id={string.Join('.',node.GetRuntimeId())} bounds={e.BoundingRectangle} focus={e.IsKeyboardFocusable} invoke={node.GetCurrentPropertyValue(AutomationElement.IsInvokePatternAvailableProperty)} value={node.GetCurrentPropertyValue(AutomationElement.IsValuePatternAvailableProperty)}");
            if(e.ControlType==ControlType.Document) break;
        }
    }
}
