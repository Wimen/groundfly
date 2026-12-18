using Groundfly.Core;

namespace Groundfly.Windows;

// All three spaces use pixel centres. Desktop coordinates are signed physical
// pixels, never WPF DIPs. A tile has a distinct inclusive 0..1000 input range.
internal sealed class DisplayMap
{
    internal const int Width = 1280, Height = 900;
    const int Gap = 8;
    internal readonly record struct Pixel(int X, int Y);
    internal readonly record struct Box(int X, int Y, int Width, int Height)
    {
        internal bool Contains(Pixel p) => p.X >= X && p.X < X + Width && p.Y >= Y && p.Y < Y + Height;
        internal long Overlap(Box b) =>
            (long)Math.Max(0, Math.Min(X + Width, b.X + b.Width) - Math.Max(X, b.X)) *
            Math.Max(0, Math.Min(Y + Height, b.Y + b.Height) - Math.Max(Y, b.Y));

        internal Pixel Map(Pixel p, Box to) => new(
            to.X + (int)Math.Round((p.X - X) * (to.Width - 1d) / (Width - 1)),
            to.Y + (int)Math.Round((p.Y - Y) * (to.Height - 1d) / (Height - 1)));
    }
    internal readonly record struct Tile(Box Screen, Box Canvas, Box Model);
    internal IReadOnlyList<Tile> Tiles { get; }
    internal Box Active => Tiles[0].Screen;
    internal long Revision { get; }

    // A window crossing two displays belongs to the one containing most of it.
    // The pointer only chooses focus on the desktop or for an off-screen window.
    internal static Box Focus(IReadOnlyList<Box> screens, Box window, Pixel? pointer)
    {
        var best = screens.MaxBy(s => s.Overlap(window));
        if (best.Overlap(window) > 0) return best;
        if (pointer is { } p)
            foreach (var screen in screens)
                if (screen.Contains(p)) return screen;
        return screens.First(s => s.X == 0 && s.Y == 0);
    }

    internal DisplayMap(IReadOnlyList<Box> screens, Box active, long revision)
    {
        Revision = revision;
        var rest = screens.Where(s => s != active).OrderBy(s => s.X).ThenBy(s => s.Y).ToArray();
        if (screens.Count is < 2 or > 32 || rest.Length + 1 != screens.Count)
            throw new InvalidOperationException("Invalid display selection");
        bool wide = active.Width * Height >= active.Height * Width;
        var main = wide ? new Box(0, 0, Width, 720) : new Box(0, 0, 976, Height);
        var strip = wide ? new Box(0, 720 + Gap, Width, Height - 720 - Gap) :
            new Box(976 + Gap, 0, Width - 976 - Gap, Height);

        // Fit thumbnails without distortion. Choose a grid that maximizes the
        // smallest tile, including portrait panels and large display counts.
        var thumbnails = Enumerable.Range(1, rest.Length).Select(columns =>
        {
            int rows = (rest.Length + columns - 1) / columns;
            int w = (strip.Width + Gap) / columns, h = (strip.Height + Gap) / rows;
            if (w < Gap + 4 || h < Gap + 4) return null;
            return rest.Select((screen, i) => Fit(screen,
                new(strip.X + i % columns * w, strip.Y + i / columns * h, w - Gap, h - Gap))).ToArray();
        }).OfType<Tile[]>().MaxBy(group => group.Min(t => t.Canvas.Width * t.Canvas.Height))!;
        Tiles = Array.AsReadOnly<Tile>([Fit(active, main), .. thumbnails]);
    }

    static Tile Fit(Box source, Box slot)
    {
        var scale = Math.Min((double)slot.Width / source.Width, (double)slot.Height / source.Height);
        int w = Math.Max(4, (int)Math.Round(source.Width * scale));
        int h = Math.Max(4, (int)Math.Round(source.Height * scale));
        int x = slot.X + (slot.Width - w) / 2, y = slot.Y + (slot.Height - h) / 2;
        // Round inwards, so rounding a border can never select a neighbour.
        int left = (int)Math.Ceiling(x * 1000d / (Width - 1)), top = (int)Math.Ceiling(y * 1000d / (Height - 1));
        int right = (x + w - 1) * 1000 / (Width - 1), bottom = (y + h - 1) * 1000 / (Height - 1);
        return new(source, new(x,y,w,h), new(left,top,right-left+1,bottom-top+1));
    }

    internal bool TryLocate(ImagePoint point, out Tile tile, out Pixel location)
    {
        var input = new Pixel(point.X, point.Y);
        foreach (var candidate in Tiles)
        {
            if (!candidate.Model.Contains(input)) continue;
            tile = candidate;
            location = tile.Model.Map(input, tile.Screen);
            return true;
        }
        tile = default;
        location = default;
        return false;
    }

    // A name in a thumbnail must never redirect a click to a matching
    // foreground control. A read-only highlight can refer to any panel.
    internal bool Allows(DesktopCommand step, Box foreground)
    {
        if (step.Point is not { } input) return true;
        return TryLocate(input, out var tile, out var location) && (step.Action == DesktopAction.Point ||
            step.Action == DesktopAction.Click && tile.Screen == Active && foreground.Contains(location));
    }

    internal ImagePoint? Normalize(Pixel point)
    {
        foreach (var tile in Tiles)
        {
            if (!tile.Screen.Contains(point)) continue;
            var p = tile.Screen.Map(point, tile.Model);
            return new(p.X, p.Y);
        }
        return null;
    }

    internal bool BoundTo(ScreenStamp? sent, long revision, Box current) =>
        sent?.Revision == Revision && revision == Revision && current == Active;
}
