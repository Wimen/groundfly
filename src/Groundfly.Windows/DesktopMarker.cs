using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

// A small click-through overlay. Its window is positioned in physical pixels,
// while WPF scales pen widths and the arrow head for the selected monitor.
internal sealed class DesktopMarker(MarkerShape shape, DesktopMatch? match = null) : FrameworkElement
{
    protected override void OnRender(DrawingContext c)
    {
        base.OnRender(c);
        var view = new Rect(RenderSize);
        if (match != null)
        {
            var b = match.Bounds;
            var f = match.Frame;
            var x = RenderSize.Width / f.Width;
            var y = RenderSize.Height / f.Height;
            view = new((b.Left-f.Left)*x,(b.Top-f.Top)*y,b.Width*x,b.Height*y);
            var inset = shape == MarkerShape.Circle ? 11 : shape == MarkerShape.Arrow ? 30 : 6;
            view.Inflate(inset,inset);
            if (shape == MarkerShape.Arrow && match.IsCheckbox)
                view.X += Math.Min(b.Width/2,b.Height*.46)*x-b.Width*x/2;
        }
        Draw(c, view, shape);
    }

    internal static void Draw(DrawingContext c, Rect view, MarkerShape shape)
    {
        if (view.Width < 10 || view.Height < 10) return;
        var blue = new SolidColorBrush(Color.FromRgb(24, 112, 239));
        var large = view.Width * view.Height > 80_000;
        var tint = new SolidColorBrush(Color.FromArgb(large ? (byte)0 : (byte)14, 24, 112, 239));
        var white = new Pen(Brushes.White, large ? 3.5 : 4.5);
        var color = new Pen(blue, large ? 1.6 : 2.25);
        view.Inflate(-3, -3);
        if (shape == MarkerShape.Circle)
        {
            var center = new Point(view.Left + view.Width / 2, view.Top + view.Height / 2);
            c.DrawEllipse(null, white, center, view.Width / 2, view.Height / 2);
            c.DrawEllipse(tint, color, center, view.Width / 2, view.Height / 2);
            return;
        }
        if (shape == MarkerShape.Arrow)
        {
            var tip = new Point(view.Left + view.Width / 2, view.Top + view.Height / 2);
            double size = Math.Min(24, Math.Min(view.Width, view.Height) / 2);
            var arrow = new StreamGeometry();
            using (var path = arrow.Open())
            {
                path.BeginFigure(tip, true, true);
                path.LineTo(new Point(tip.X + size, tip.Y - size * .34), true, false);
                path.LineTo(new Point(tip.X + size * .54, tip.Y - size * .46), true, false);
                path.LineTo(new Point(tip.X + size * .39, tip.Y - size), true, false);
            }
            c.DrawGeometry(blue, new Pen(Brushes.White, 2), arrow);
            return;
        }
        c.DrawRoundedRectangle(null, white, view, 9, 9);
        c.DrawRoundedRectangle(tint, color, view, 9, 9);
    }
}
