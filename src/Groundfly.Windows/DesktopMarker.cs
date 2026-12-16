using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

// UI Automation coordinates are physical and may be negative. Keep the
// geometry in local DIPs, including the halo and the entire arrowhead.
internal sealed class DesktopMarker(MarkerShape shape, DesktopMatch? match = null) : FrameworkElement
{
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(36, 95, 238));
    static readonly Brush Tint = new SolidColorBrush(Color.FromArgb(10, 40, 106, 251));
    static readonly Pen Glow = new(new SolidColorBrush(Color.FromArgb(38, 40, 106, 251)), 7);
    static readonly Pen ArrowRim = new(Brushes.White, 2.8) { LineJoin = PenLineJoin.Round };
    static readonly Pen ArrowShadow = new(new SolidColorBrush(Color.FromArgb(46, 6, 34, 91)), 4.5)
        { LineJoin = PenLineJoin.Round };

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
            Draw(c, new Rect(RenderSize), shape);
            return;
        }
        var bounds = Local(match.Bounds, match.Frame, RenderSize);
        if (shape == MarkerShape.Arrow)
            PointAt(c, Focus(bounds, match.IsCheckbox), Surface(this, match), match.IsCheckbox);
        else
            Draw(c, Outline(bounds, shape), shape);
    }

    internal static Rect Outline(Rect bounds, MarkerShape shape)
    {
        double pad = shape == MarkerShape.Circle ? 10 : 7;
        return Rect.Inflate(bounds, pad, pad);
    }

    internal static void Draw(DrawingContext c, Rect view, MarkerShape shape)
    {
        if (view.Width < 10 || view.Height < 10) return;
        if (shape == MarkerShape.Arrow)
        {
            var mid = new Point(view.X + view.Width / 2, view.Y + view.Height / 2);
            var reach = Math.Min(32, Math.Min(view.Width, view.Height) * .45);
            Arrow(c, mid, mid + new Vector(reach, -reach));
            return;
        }
        bool large = view.Width * view.Height > 80_000;
        bool contrast = SystemParameters.HighContrast;
        view.Inflate(-3.5, -3.5);
        void Contour(Brush? fill, Pen stroke)
        {
            if (shape == MarkerShape.Circle)
                c.DrawEllipse(fill, stroke, new Point(view.X + view.Width / 2, view.Y + view.Height / 2),
                    view.Width / 2, view.Height / 2);
            else
                c.DrawRoundedRectangle(fill, stroke, view, 9, 9);
        }
        if (!contrast && !large) Contour(null, Glow);
        Contour(null, new Pen(Brushes.White, large ? 4 : 5));
        Contour(contrast || large ? null : Tint, new Pen(contrast ? Brushes.Black : Blue, large ? 1.75 : 2.25));
    }

    // A standalone arrow points in from an available side instead of sitting
    // on top of the target's text. The same shape connects a numbered note.
    internal static void PointAt(DrawingContext c, Rect target, Rect area, bool checkbox)
    {
        var center = new Point(target.X + target.Width / 2, target.Y + target.Height / 2);
        var sides = new (Point Tip, Vector Outward, double Room)[]
        {
            (new(target.Right, center.Y), new(1, 0), checkbox ? 0 : area.Right - target.Right),
            (new(target.Left, center.Y), new(-1, 0), target.Left - area.Left),
            (new(center.X, target.Bottom), new(0, 1), area.Bottom - target.Bottom),
            (new(center.X, target.Top), new(0, -1), target.Top - area.Top)
        };
        var required = checkbox ? 30 : 52;
        var side = sides.FirstOrDefault(s => s.Room >= required);
        if (side.Room < required) side = sides.MaxBy(s => s.Room);
        if (side.Room < 20)
        {
            Draw(c, Outline(target, MarkerShape.Box), MarkerShape.Box);
            return;
        }
        Arrow(c, side.Tip, side.Tip + side.Outward * Math.Min(48, side.Room - 4));
    }

    internal static void Arrow(DrawingContext c, Point tip, Point tail)
    {
        var axis = tail - tip;
        if (axis.Length < 9) return;
        var length = Math.Min(14, axis.Length * .65);
        axis.Normalize();
        var cross = new Vector(-axis.Y, axis.X);
        var neck = tip + axis * (length * .78);
        var basePoint = tip + axis * length;
        var head = cross * (length * .51);
        var shaft = cross * 1.6;
        var arrow = new StreamGeometry();
        using (var path = arrow.Open())
        {
            path.BeginFigure(tip, true, true);
            path.LineTo(basePoint + head, true, false);
            path.LineTo(neck + shaft, true, false);
            path.LineTo(tail + shaft, true, false);
            path.ArcTo(tail - shaft, new Size(1.6, 1.6), 0, false, SweepDirection.Counterclockwise, true, false);
            path.LineTo(neck - shaft, true, false);
            path.LineTo(basePoint - head, true, false);
        }
        arrow.Freeze();
        var fill = new LinearGradientBrush(Color.FromRgb(30, 81, 224), Color.FromRgb(44, 162, 255), tip, tail)
            { MappingMode = BrushMappingMode.Absolute };
        if (!SystemParameters.HighContrast) c.DrawGeometry(null, ArrowShadow, arrow);
        c.DrawGeometry(null, ArrowRim, arrow);
        c.DrawGeometry(SystemParameters.HighContrast ? Brushes.Black : fill, null, arrow);
    }
}
