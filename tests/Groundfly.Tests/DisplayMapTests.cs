using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.DisplayMap;

static class DisplayMapTests
{
    internal static void Run(Action<bool,string> check)
    {
        var primary = new Box(0, 0, 1920, 1080);
        var left = new Box(-3840, -600, 3840, 2160);
        var above = new Box(200, -2560, 1440, 2560);
        Box[] screens = [left, primary, above];
        // Physical extents as seen by PerMonitorV2. No conversion to a
        // common logical DPI, even when a window straddles two panels.
        check(Focus(screens, new(-600, 20, 800, 500), new(1500,500)) == left &&
            Focus(screens, new(-100, 20, 800, 500), new(-2200,600)) == primary &&
            Focus(screens, default, new(270,-2100)) == above &&
            Focus(screens, default, null) == primary &&
            Focus(screens, default, new(-4,-1700)) == primary,
            "focus follows foreground area, then pointer, then primary display");

        var map = new DisplayMap(screens, primary, 5);
        var thumbnail = new DesktopCommand(DesktopAction.Point, "Tools", Point:map.Normalize(new(-800,415)));
        var active = new DesktopCommand(DesktopAction.Click, "Tools", Point:map.Normalize(new(700,400)));
        var app = new Box(50,70,900,450);
        check(map.Allows(thumbnail, app) && !map.Allows(thumbnail with { Action=DesktopAction.Click }, app) &&
            map.Allows(active, app) && !map.Allows(active, default) &&
            !map.Allows(active with { Point=map.Normalize(new(1100,500)) }, app) &&
            !map.Allows(thumbnail with { Point=new(500,805) }, app) &&
            map.Normalize(new(-4,-1700)) == null && !map.TryLocate(new(-1,50),out _,out _) &&
            !map.TryLocate(new(1001,250),out _,out _),
            "thumbnail guidance is allowed but gutters, physical gaps and redirected clicks are rejected");

        foreach (var screen in screens) RoundTrip(new(screens, screen, 1));
        var wall = Enumerable.Range(0,32).Select(i => new Box(i%8*1280,i/8*720,1280,720)).ToArray();
        RoundTrip(new(wall, wall[13], 1));
        check(true, "physical pixels round-trip across negative, portrait, mixed resolution and 32-monitor layouts");

        var timeline = new ScreenTimeline(() => 100);
        var observation = timeline.Observe(5, 40, [7,8])!;
        bool unbound = !map.BoundTo(timeline.Latest, 5, primary);
        observation.Publish(60, true);
        var sent = timeline.Bind(5);
        var moved = new DisplayMap(screens, left, 6);
        check(unbound && map.BoundTo(sent, 5, primary) && !map.BoundTo(sent, 5, left) &&
            !map.BoundTo(sent, 6, primary) && !moved.BoundTo(sent, 6, left) &&
            !new DisplayMap(screens, primary, 7).BoundTo(sent, 7, primary),
            "a focus change and return cannot reuse an earlier display map or an unsent frame");
    }

    static void RoundTrip(DisplayMap map)
    {
        foreach (var tile in map.Tiles)
        {
            var s = tile.Screen;
            var m = tile.Model;
            if (m.Width < 2 || m.Height < 2 || tile.Canvas.X < 0 || tile.Canvas.Y < 0 ||
                tile.Canvas.X + tile.Canvas.Width > Width || tile.Canvas.Y + tile.Canvas.Height > Height ||
                map.Tiles.Any(t => t != tile && (t.Canvas.Overlap(tile.Canvas) > 0 || t.Model.Overlap(m) > 0)))
                throw new InvalidOperationException("Overlapping display tiles");
            for (int x = 0; x <= 16; x++)
            for (int y = 0; y <= 16; y++)
            {
                var pixel = new Pixel(s.X + (s.Width-1)*x/16, s.Y + (s.Height-1)*y/16);
                if (map.Normalize(pixel) is not { } p || !map.TryLocate(p, out var found, out var result) ||
                    found != tile || Math.Abs(pixel.X - result.X) > Math.Ceiling((s.Width-1d)/(m.Width-1)/2) ||
                    Math.Abs(pixel.Y - result.Y) > Math.Ceiling((s.Height-1d)/(m.Height-1)/2) ||
                    x is 0 or 16 && y is 0 or 16 && result != pixel)
                    throw new InvalidOperationException("Inaccurate desktop coordinate");
            }
        }
    }
}
