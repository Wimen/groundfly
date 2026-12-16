using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Groundfly.Core;

namespace Groundfly.Windows;

// A visual pointer only. This layer does not own, move, read or hide the
// hardware cursor. It runs a single finite WPF timeline for each proposal.
internal sealed class PointerTrail : FrameworkElement
{
    static readonly DependencyProperty TravelProperty = DependencyProperty.Register("Travel",
        typeof(double), typeof(PointerTrail), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly Geometry CursorShape = Geometry.Parse(
        "M 0 0 Q -1 -2 2 -1 L 21 9 Q 23 11 20 12 L 13 14 L 10 22 Q 9 24 7 21 Z");
    static readonly Brush Turquoise = new SolidColorBrush(Color.FromRgb(0, 125, 143));
    static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(67, 220, 207));
    static readonly Pen Outline = new(Brushes.White,2.2) { LineJoin = PenLineJoin.Round };
    static readonly Pen Shade = new(new SolidColorBrush(Color.FromArgb(88,0,28,54)),3.4)
        { LineJoin = PenLineJoin.Round };
    readonly IReadOnlyList<DesktopMatch> stops;
    readonly Point start;
    internal static bool? MotionPreference { get; set; }
    internal static bool Animated => (MotionPreference ?? SystemParameters.ClientAreaAnimation) && !SystemParameters.HighContrast;

    internal PointerTrail(Point origin, IReadOnlyList<DesktopMatch> targets)
    {
        start = origin;
        stops = targets;
        ClipToBounds = true;
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            if (!Animated) return;
            var duration = TimeSpan.FromMilliseconds(targets.Count == 1 ? 455 : targets.Count * 500);
            var path = new DoubleAnimation(0,1,duration) { FillBehavior = FillBehavior.Stop };
            Timeline.SetDesiredFrameRate(path,60);
            BeginAnimation(TravelProperty,path);
        };
        Unloaded += (_,_) => BeginAnimation(TravelProperty,null);
    }

    // Prefer the leading edge of a text field and the actual box in a
    // spanning check control. Keep the pointer out of the label text.
    internal static Point Anchor(DesktopMatch target)
    {
        var b = target.Bounds;
        var x = target.IsCheckbox ? b.Left + Math.Min(b.Width / 2,b.Height * .46) :
            target.Method is Mechanism.Fill or Mechanism.StandardEdit || b.Width > 190 ?
                b.Left + Math.Min(24, b.Width * .12) : b.Right - Math.Min(8, b.Width * .18);
        var y = b.Top + (target.IsCheckbox ? b.Height / 2 : Math.Min(b.Height * .78,34));
        return new(x, y);
    }

    internal static Point Curve(Point from, Point to, double t)
    {
        t = Math.Clamp(t,0,1);
        var d = to - from;
        var control = new Vector(d.Y,-d.X);
        var bend = Math.Min(.22,62 / Math.Max(1, d.Length));
        var u = t * t * (3 - 2 * t);
        return from + d * u + control * (bend * 4 * u * (1 - u));
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (stops.Count == 0 || RenderSize.Width < 30 || RenderSize.Height < 30) return;
        var screen = stops[0].Frame;
        Point Local(Point p) => new((p.X - screen.Left) * RenderSize.Width / screen.Width,
                                    (p.Y - screen.Top) * RenderSize.Height / screen.Height);
        var t = (double)GetValue(TravelProperty) * stops.Count;
        int index = Math.Min((int)t,stops.Count-1);
        double phase = t - index;
        var from = Local(index == 0 ? start : Anchor(stops[index-1]));
        var to = Local(Anchor(stops[index]));
        var progress = phase / .68;
        var p = Curve(from,to,progress);
        if (phase is > 0 and < .81)
        {
            for (int i = 8; i >= 1; i--)
            {
                double r = 3.5 - i * .32;
                dc.PushOpacity((9 - i) * .085);
                dc.DrawEllipse(Turquoise, null, Curve(from,to,progress - i * .026),r,r);
                dc.Pop();
            }
        }
        if (phase is > .62 and < 1)
        {
            var tick = (phase - .62) / .38;
            dc.PushOpacity(1-tick);
            dc.DrawEllipse(null, new Pen(Turquoise,2), to, 5+15*tick,5+15*tick);
            dc.Pop();
        }
        if (stops[index].Command.Shape == MarkerShape.Arrow && phase >= .74) return;
        dc.PushTransform(new TranslateTransform(p.X,p.Y));
        dc.PushTransform(new ScaleTransform(p.X > RenderSize.Width-28 ? -1 : 1, p.Y > RenderSize.Height-28 ? -1 : 1));
        dc.PushTransform(new TranslateTransform(0,1.5));
        dc.DrawGeometry(null, Shade, CursorShape);
        dc.Pop();
        dc.DrawGeometry(SystemParameters.HighContrast ? Brushes.Black : Turquoise, Outline, CursorShape);
        dc.DrawEllipse(Teal,null,new Point(9,9),2,2);
        dc.Pop();
        dc.Pop();
    }
}
