using System.Windows;

namespace Groundfly.Windows;

// All coordinates are absolute, physical pixels, including on displays
// above or to the left of the primary one. The visible cards and their
// shadow are the footprint. The rest of the layered HWND is transparent.
internal static class BarPlacement
{
    internal static Point Place(Rect work, Rect preferred, IReadOnlyList<Rect> targets,
        double scale, Point? parked = null)
    {
        var size = preferred.Size;
        Point Inside(Point p) => new(
            Math.Clamp(Math.Round(p.X), work.Left, Math.Max(work.Left, work.Right - size.Width)),
            Math.Clamp(Math.Round(p.Y), work.Top, Math.Max(work.Top, work.Bottom - size.Height)));

        var home = Inside(preferred.TopLeft);
        if (targets.Count == 0) return home;
        // A large document may fill the work area. Keep its first lines
        // visible without treating the entire document as a small control.
        var focus = targets.Where(t => !t.IsEmpty && t.IntersectsWith(work))
            .Select(t => t.Height >= work.Height * .42
                ? new Rect(t.Left, t.Top, t.Width, Math.Min(t.Height, 80 * scale)) : t).ToArray();
        double Covered(Point p)
        {
            var bar = new Rect(p, size);
            double total = 0;
            foreach (var item in focus)
            {
                var overlap = Rect.Intersect(item, bar);
                if (!overlap.IsEmpty) total += overlap.Width * overlap.Height;
            }
            return total;
        }

        // Once moved, keep the stop button in place as a preview grows
        // or shrinks. The user's preferred anchor is never overwritten.
        if (parked is { } here && Covered(Inside(here)) == 0) return Inside(here);
        var best = home;
        var covered = Covered(best);
        if (covered == 0) return best;
        var gap = Math.Ceiling(8 * scale);
        List<double> xs = [home.X], ys = [home.Y];
        foreach (var target in focus)
        {
            xs.Add(target.Left - size.Width - gap);
            xs.Add(target.Right + gap);
            ys.Add(target.Top - size.Height - gap);
            ys.Add(target.Bottom + gap);
        }
        // Check corners too. Moving along one axis alone can cover a
        // second mark. Prefer the shortest move at equal occlusion.
        foreach (var x in xs)
        foreach (var y in ys)
        {
            var candidate = Inside(new Point(x, y));
            var overlap = Covered(candidate);
            if (overlap < covered || overlap == covered &&
                (candidate - home).LengthSquared < (best - home).LengthSquared)
            {
                best = candidate;
                covered = overlap;
            }
        }
        return best;
    }
}
