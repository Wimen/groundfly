using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

// UI Automation coordinates are physical and may be negative. Keep the
// geometry in local DIPs, including the halo and the entire arrowhead.
internal sealed class DesktopMarker(MarkerShape shape, DesktopMatch? match = null, MarkStyle style = default)
    : MarkLayer(style)
{
    // A 14 DIP tip flares to 7.14 DIPs on each side plus a 2.25 DIP rim.
    internal const double ArrowMargin = 9.5;
    static readonly Brush ArrowShadow = new SolidColorBrush(Color.FromArgb(46, 6, 34, 91));

    // The desktop can be L-shaped. Query geometry only, so a label near a
    // monitor edge cannot disappear into the gap between two displays.
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public Native.Box Bounds, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern nint MonitorFromRect(ref Native.Box rect, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    internal static Rect Local(Rect screen, Rect frame, Size size)
    {
        var sx = size.Width / frame.Width;
        var sy = size.Height / frame.Height;
        return new((screen.Left - frame.Left) * sx, (screen.Top - frame.Top) * sy, screen.Width * sx, screen.Height * sy);
    }

    internal static Rect Surface(FrameworkElement visual, DesktopMatch mark)
    {
        var area = new Rect(visual.RenderSize);
        if (PresentationSource.FromVisual(visual) == null) return area;
        var b = mark.Bounds;
        var box = new Native.Box { Left = (int)Math.Floor(b.Left), Top = (int)Math.Floor(b.Top),
            Right = (int)Math.Ceiling(b.Right), Bottom = (int)Math.Ceiling(b.Bottom) };
        var monitor = MonitorFromRect(ref box, 0);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor != 0 && GetMonitorInfo(monitor, ref info))
            area.Intersect(Local(info.Bounds.Rect, mark.Frame, visual.RenderSize));
        return area;
    }

    internal static Rect Focus(Rect bounds, bool checkbox)
    {
        if (!checkbox) return bounds;
        // UIA often includes the entire caption in a check box's bounds.
        var edge = Math.Min(bounds.Width, bounds.Height * .92);
        return new(bounds.Left, bounds.Top + (bounds.Height - edge) / 2, edge, edge);
    }

    protected override void OnRender(DrawingContext c)
    {
        if (match == null)
        {
            Draw(c, new Rect(RenderSize), shape, Ink, Scale);
            return;
        }
        var bounds = Local(match.Bounds, match.Frame, RenderSize);
        var area = Surface(this, match);
        if (shape == MarkerShape.Arrow)
            PointAt(c, Focus(bounds, match.IsCheckbox), area, match.IsCheckbox, Ink, Scale,
                BarArea.IsEmpty ? [] : [Local(BarArea, match.Frame, RenderSize)]);
        else
            Draw(c, Outline(bounds, shape, area, Scale), shape, Ink, Scale);
    }

    internal static Rect Outline(Rect bounds, MarkerShape shape, Rect area, double scale)
    {
        if (bounds.IsEmpty || !area.IntersectsWith(bounds)) return Rect.Empty;
        // Only expand the halo. Scaling the desktop coordinates would shift
        // the mark away from its control, especially on another monitor.
        double pad = (shape == MarkerShape.Circle ? 10 : 7) * scale;
        return Rect.Intersect(area, Rect.Inflate(bounds, pad, pad));
    }

    internal static Rect ContourBounds(Rect view, double scale)
    {
        var inset = Math.Min(3.5 * scale, Math.Min(view.Width, view.Height) / 3);
        return Rect.Inflate(view, -inset, -inset);
    }

    internal static void Draw(DrawingContext c, Rect view, MarkerShape shape, MarkInk ink, double scale)
    {
        if (view.Width < 10 || view.Height < 10) return;
        if (shape == MarkerShape.Arrow)
        {
            var mid = new Point(view.X + view.Width / 2, view.Y + view.Height / 2);
            var reach = Math.Min(32 * scale, Math.Min(view.Width, view.Height) * .45);
            Arrow(c, mid, mid + new Vector(reach, -reach), ink, scale);
            return;
        }
        bool large = view.Width * view.Height > 80_000;
        view = ContourBounds(view, scale);
        void Contour(Brush? fill, Pen stroke)
        {
            if (shape == MarkerShape.Circle)
                c.DrawEllipse(fill, stroke, new Point(view.X + view.Width / 2, view.Y + view.Height / 2),
                    view.Width / 2, view.Height / 2);
            else
                c.DrawRoundedRectangle(fill, stroke, view, 9, 9);
        }
        if (!ink.HighContrast && !large) Contour(null, new Pen(ink.Glow, 7 * scale));
        Contour(null, new Pen(Brushes.White, (large ? 4 : 5) * scale));
        Contour(ink.HighContrast || large ? null : ink.Tint, new Pen(ink.Edge, (large ? 1.75 : 2.25) * scale));
    }

    // A standalone arrow points in from an available side instead of sitting
    // on top of the target's text. The same shape connects a numbered note.
    internal static void PointAt(DrawingContext c, Rect target, Rect area, bool checkbox,
        MarkInk ink, double scale, IReadOnlyList<Rect> avoid)
    {
        var center = new Point(target.X + target.Width / 2, target.Y + target.Height / 2);
        var sides = new (Point Tip, Vector Outward, double Room)[]
        {
            (new(target.Right, center.Y), new(1, 0), checkbox ? 0 : area.Right - target.Right),
            (new(target.Left, center.Y), new(-1, 0), target.Left - area.Left),
            (new(center.X, target.Bottom), new(0, 1), area.Bottom - target.Bottom),
            (new(center.X, target.Top), new(0, -1), target.Top - area.Top)
        };
        // Keep the tip on the same edge as the size changes. Prefer a shorter
        // shaft to crossing the bar, a different control or a screen edge.
        var required = checkbox ? 30 : 52;
        foreach (var side in sides.OrderByDescending(s => Math.Min(s.Room, required)))
        {
            if (side.Room < 20 || !area.Contains(side.Tip)) continue;
            var cross = side.Outward.Y == 0
                ? Math.Min(side.Tip.Y - area.Top, area.Bottom - side.Tip.Y)
                : Math.Min(side.Tip.X - area.Left, area.Right - side.Tip.X);
            var fit = Math.Min(scale, cross / ArrowMargin);
            if (fit < .65) continue;
            var tip = side.Tip;
            var tail = tip + side.Outward * Math.Min(48 * scale, side.Room - 4 * fit);
            var path = Rect.Inflate(new Rect(tip, tail), ArrowMargin * fit, ArrowMargin * fit);
            if (avoid.Any(r => !r.IntersectsWith(target) && r.IntersectsWith(path))) continue;
            Arrow(c, tip, tail, ink, fit);
            return;
        }
        Draw(c, Outline(target, MarkerShape.Box, area, scale), MarkerShape.Box, ink, scale);
    }

    internal static void Arrow(DrawingContext c, Point tip, Point tail, MarkInk ink, double scale)
    {
        var axis = tail - tip;
        if (axis.Length < 9) return;
        var length = Math.Min(14 * scale, axis.Length * .65);
        axis.Normalize();
        var cross = new Vector(-axis.Y, axis.X);
        var neck = tip + axis * (length * .78);
        var basePoint = tip + axis * length;
        var head = cross * (length * .51);
        var radius = 1.6 * scale;
        var shaft = cross * radius;
        var arrow = new StreamGeometry();
        using (var path = arrow.Open())
        {
            path.BeginFigure(tip, true, true);
            path.LineTo(basePoint + head, true, false);
            path.LineTo(neck + shaft, true, false);
            path.LineTo(tail + shaft, true, false);
            path.ArcTo(tail - shaft, new Size(radius, radius), 0, false, SweepDirection.Counterclockwise, true, false);
            path.LineTo(neck - shaft, true, false);
            path.LineTo(basePoint - head, true, false);
        }
        arrow.Freeze();
        Pen Rim(Brush brush, double width) => new(brush, width * scale) { LineJoin = PenLineJoin.Round };
        if (!ink.HighContrast) c.DrawGeometry(null, Rim(ArrowShadow, 4.5), arrow);
        c.DrawGeometry(null, Rim(Brushes.White, 2.8), arrow);
        c.DrawGeometry(ink.Arrow(tip, tail), null, arrow);
    }
}
