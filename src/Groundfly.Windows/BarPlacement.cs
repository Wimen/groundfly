using System.Windows;

namespace Groundfly.Windows;

// All coordinates are absolute, physical pixels, including on displays
// above or to the left of the primary one. The visible cards and their
// shadow are the footprint. The rest of the layered HWND is transparent.
internal static class BarPlacement
{
    // A short draft in a large native editor need not displace the stop
    // button on every turn. Protect the text, the pointer and room for the
    // proposed edit. This estimate affects placement only, never dispatch.
    internal static Rect DraftBounds(DesktopMatch target, Rect? caret)
    {
        var b = target.Bounds;
        var scale = (target.Scope?.Dpi ?? 96) / 96d;
        if (target.Method != Mechanism.StandardEdit || target.Edit is not { } edit ||
            b.Width < 200 * scale || b.Height < 96 * scale || caret is not { IsEmpty: false } c ||
            !b.Contains(c) || !target.Frame.Contains(c) || c.Height <= 0 || c.Width > 24 * scale ||
            c.Bottom > b.Top + 48 * scale) return b;

        // Reserve a line height per character for simple, left-to-right
        // text. Appends extend the measured line end. Keep the full document
        // fallback for complex shaping, wrapping or a scrolled caret.
        static bool Simple(char ch) => ch is '\r' or '\n' or >= ' ' and <= '~' or >= '\u4E00' and <= '\u9FFF';
        var lines = edit.Before.Split("\r\n");
        if (!edit.Before.All(Simple) || !target.Command.Value.All(Simple) || lines.Length > 2 ||
            Math.Abs(c.Top - b.Top - c.Height * (lines.Length - 1)) > 8 * scale) return b;
        var unit = Math.Max(c.Height, 16 * scale);
        var width = Math.Max(64 * scale, c.Right - b.Left + 36 * scale);
        width = Math.Max(width, 16 * scale + unit * Math.Max(lines.Max(s => s.Length), target.Command.Value.Length));
        if (target.Command.Action == Groundfly.Core.DesktopAction.Append)
            width = Math.Max(width, c.Right - b.Left + 8 * scale + unit * target.Command.Value.Length);
        return new Rect(b.Left, b.Top, Math.Min(width, b.Width), b.Height);
    }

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
