using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;

internal static class ClientGeometryTests
{
    static void Reject(WindowFrame frame, DesktopMatch choice)
    {
        try { DesktopReview.ClientCenter(frame, choice); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Accepted an unrelated or off-image control");
    }

    internal static void Run()
    {
        // A bordered window on the monitor to the left, with a scaled JPEG.
        // The test uses only artificial geometry and never samples a display.
        var outer = new Rect(-1616,-296,1632,1052);
        var client = new Rect(-1600,-256,1600,1000);
        var scope = new ControlScope(123,45,678,false,outer,client,144);
        var preview = BitmapSource.Create(320,200,96,96,PixelFormats.Gray8,null,new byte[320*200],320);
        var picture = new WindowFrame([1],preview,outer) { Scope = scope };
        LocalControl Save(int id, double x, double y) => new([id],"panel",null,ControlType.Button,"Save",
            new Rect(x-40,y-12,80,24),true);
        var table = new ControlSnapshot(scope,[Save(1,-1200,-6),Save(2,-400,494)],true,2,default,null,null);
        var choices = table.Points(new DesktopCommand(DesktopAction.Point,"Save"));
        if (choices.Length != 2 || DesktopReview.ClientCenter(picture,choices[0]) != new Point(.25,.25) ||
            DesktopReview.ClientCenter(picture,choices[1]) != new Point(.75,.75) ||
            !picture.Matches(scope) || DesktopReview.Change(picture,picture with { Jpeg = [1] }) != 0)
            throw new InvalidOperationException("Incorrect client projection or source comparison");

        var first = choices[0];
        Reject(picture,first with { Bounds = new Rect(-1300,-290,30,20) }); // In the title bar.
        Reject(picture,first with { Bounds = new Rect(-1,50,2,20) }); // Center on the exclusive right edge.
        Reject(picture,first with { Origin = null });
        Reject(picture,first with { Scope = scope with { Handle = 999 } });
        Reject(picture with { Scope = null },first);
        foreach (var changed in new[]
        {
            scope with { Client = new Rect(-1600,-255,1600,1000) },
            scope with { Client = new Rect(-1599,-256,1600,1000) },
            scope with { Client = new Rect(-1600,-256,1599,1000) },
            scope with { Dpi = 96 }, scope with { ProcessStart = 679 }, scope with { Pid = 46 },
            scope with { Handle = 124 }, scope with { Desktop = true }
        })
        {
            // Same outer bounds, preview and JPEG. Content equality cannot
            // revive the previous source or authorize a review response.
            var stale = picture with { Scope = changed };
            if (picture.Matches(changed) || picture.SameSource(stale) || DesktopReview.Change(picture,stale) != 1)
                throw new InvalidOperationException("Stale client identity or DPI");
            Reject(stale,first);
        }

        var left = new Rect(-1600,-256,1600,1000);
        var right = new Rect(0,0,1920,1080);
        var bounds = Rect.Union(left,right);
        var desktop = picture with { Bounds = bounds, Scope = null, Screen = new(bounds,(1,left),(2,right)) };
        var same = desktop with { Screen = new(bounds,(2,right),(1,left)) };
        var swapped = desktop with { Screen = new(bounds,(2,left),(1,right)) };
        var ambiguous = desktop with { Scope = scope with { Frame = bounds } };
        if (!desktop.SameSource(same) || desktop.SameSource(swapped) || desktop.SameSource(ambiguous) ||
            ambiguous.SameSource(desktop) || picture.SameSource(picture with { Scope = null }))
            throw new InvalidOperationException("Desktop and single-window source isolation");
        Console.WriteLine("PASS / client-only projection, negative origins, unchanged outer frame and stale sources");
    }
}
