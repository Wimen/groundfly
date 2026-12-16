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
        "M0 1 Q-.6 -1 1.6 -.1 L20 8.2 Q22 9.3 19.8 10.2 L12.3 12.2 9.9 19.8 Q9 22 8.1 20 Z");
    static readonly Geometry Fold = Geometry.Parse("M4 4 L12 12 9 18 Z");
    static readonly Brush Wing = new LinearGradientBrush(Color.FromRgb(23, 74, 208), Color.FromRgb(42, 121, 255), 58);
    static readonly Brush FoldLight = new SolidColorBrush(Color.FromRgb(59, 194, 255));
    static readonly Pen Ripple = new(new SolidColorBrush(Color.FromRgb(40, 106, 251)), 1.6);
    static readonly Pen[] Tail = Enumerable.Range(1,12).Select(i =>
        new Pen(new SolidColorBrush(Color.FromArgb((byte)(132 - i*10), 38, 127, 255)), 3.8 - .26 * i)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }).ToArray();
    static readonly Pen Outline = new(Brushes.White,2.2) { LineJoin = PenLineJoin.Round };
    static readonly Pen Shade = new(new SolidColorBrush(Color.FromArgb(88,0,28,54)),3.4)
        { LineJoin = PenLineJoin.Round };
    readonly IReadOnlyList<DesktopMatch> stops;
    readonly Point[] anchors;
    readonly Point start;
    internal static bool? MotionPreference { get; set; }
    internal static bool Animated => (MotionPreference ?? SystemParameters.ClientAreaAnimation) && !SystemParameters.HighContrast;

    internal PointerTrail(Point origin, IReadOnlyList<DesktopMatch> targets)
    {
        start = origin;
        stops = targets;
        // Resolve the visible caret once per preview, never per animation
        // frame. User input cannot redirect a pointer already in flight.
        anchors = targets.Select(t => Anchor(t, ClassicEdit.Caret(t))).ToArray();
        ClipToBounds = true;
        IsHitTestVisible = false;
        // A first render may precede Loaded on a layered window. Keep that
        // first frame at the origin to avoid briefly flashing the destination.
        if (Animated) SetValue(TravelProperty, 0d);
        Loaded += (_, _) =>
        {
            SetValue(TravelProperty, 1d);
            if (!Animated) return;
            var duration = TimeSpan.FromMilliseconds(targets.Count == 1 ? 455 : targets.Count * 500);
            var path = new DoubleAnimation(0,1,duration) { FillBehavior = FillBehavior.Stop };
            Timeline.SetDesiredFrameRate(path,60);
            BeginAnimation(TravelProperty,path);
        };
        Unloaded += (_,_) => BeginAnimation(TravelProperty,null);
    }

    // An empty document starts at the upper left. Point just below its
    // first line, not at the far edge of an otherwise blank editor. For
    // a short field stay clear of the text and its leading caret.
    internal static Point Anchor(DesktopMatch target, Rect? caret = null)
    {
        var b = target.Bounds;
        var scale = (target.Scope?.Dpi ?? 96) / 96d;
        if (target.Command.WritesText && target.Method is Mechanism.StandardEdit or Mechanism.Fill &&
            b.Height >= 96 * scale && b.Width >= 200 * scale)
        {
            // This is the observed pre-edit caret, not a prediction of
            // the next line or the length of the replacement. Stay below
            // the current text where possible. An invisible or stale caret
            // falls back to the same document landmark as the first fill.
            if (target.Command.ContinuesText && target.Method == Mechanism.StandardEdit &&
                caret is { IsEmpty: false } c && c.Height > 0 && c.Height <= 80 * scale &&
                c.Width <= 24 * scale && b.Contains(c) && target.Frame.Contains(c))
                return new(Math.Clamp(c.Left, b.Left + 6 * scale, b.Right - 24 * scale),
                    Math.Min(c.Bottom + 8 * scale, b.Bottom - 6 * scale));
            return new(b.Left + 28 * scale, b.Top + 32 * scale);
        }
        var x = target.IsCheckbox ? b.Left + Math.Min(b.Width / 2,b.Height * .46) :
            target.Method is Mechanism.Fill or Mechanism.StandardEdit || b.Width > 190 ?
                b.Right - Math.Min(32, b.Width * .15) : b.Right - Math.Min(8, b.Width * .18);
        var y = b.Top + (target.IsCheckbox ? b.Height / 2 : Math.Min(b.Height * .86,36));
        return new(x, y);
    }

    internal static Point Curve(Point from, Point to, double t)
    {
        if (t <= 0) return from;
        if (t >= 1) return to;
        var d = to - from;
        var control = new Vector(d.Y,-d.X);
        var bend = Math.Min(.22,62 / Math.Max(1, d.Length));
        var u = t * t * (3 - 2 * t);
        return from + d * u + control * (bend * 4 * u * (1 - u));
    }

    (int Index, double Phase, Point From, Point To) Segment()
    {
        var t = (double)GetValue(TravelProperty) * stops.Count;
        int index = Math.Min((int)t,stops.Count-1);
        return (index, t-index, index == 0 ? start : anchors[index-1], anchors[index]);
    }

    internal Point Tip
    {
        get
        {
            if (stops.Count == 0) return start;
            var (_, phase, from, to) = Segment();
            return Curve(from, to, phase / .68);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (stops.Count == 0 || RenderSize.Width < 30 || RenderSize.Height < 30) return;
        var screen = stops[0].Frame;
        Point Local(Point p) => new((p.X - screen.Left) * RenderSize.Width / screen.Width,
                                    (p.Y - screen.Top) * RenderSize.Height / screen.Height);
        var (index, phase, from, target) = Segment();
        var to = Local(target);
        var progress = phase / .68;
        var p = Local(Curve(from,target,progress));
        if (phase is > 0 and < .81)
        {
            // Sample the same curve as the tip, tapering continuously behind it.
            var tip = p;
            for (int i = 0; i < Tail.Length; i++)
            {
                var previous = Local(Curve(from, target, progress - (i + 1) * .016));
                if (previous != tip) dc.DrawLine(Tail[i], tip, previous);
                tip = previous;
            }
        }
        if (phase is > .62 and < 1)
        {
            var tick = (phase - .62) / .38;
            dc.PushOpacity(1-tick);
            dc.DrawEllipse(null, Ripple, to, 5+12*tick,5+12*tick);
            dc.Pop();
        }
        if (stops[index].Command.Shape == MarkerShape.Arrow && phase >= .74) return;
        dc.PushTransform(new TranslateTransform(p.X,p.Y));
        // Point back at a checkbox from its empty side, clear of the label.
        bool left = p.X > RenderSize.Width-23 || (stops[index].IsCheckbox && p.X >= 23);
        dc.PushTransform(new ScaleTransform(left ? -.9 : .9, p.Y > RenderSize.Height-23 ? -.9 : .9));
        dc.PushTransform(new TranslateTransform(0,1.5));
        dc.DrawGeometry(null, Shade, CursorShape);
        dc.Pop();
        dc.DrawGeometry(SystemParameters.HighContrast ? Brushes.Black : Wing, Outline, CursorShape);
        if (!SystemParameters.HighContrast) dc.DrawGeometry(FoldLight, null, Fold);
        dc.Pop();
        dc.Pop();
    }
}
