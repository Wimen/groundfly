using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

// A single click-through drawing surface. Layout is recomputed only when
// its bounds or the floating bar change, independently of pointer motion.
internal sealed class GuideLayer(IReadOnlyList<DesktopMatch> marks, IReadOnlyList<Rect> occupied) : FrameworkElement
{
    static readonly Typeface Face = new(new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    static readonly Typeface Number = new(new FontFamily("Segoe UI"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(25, 37, 65));
    static readonly Brush Paper = new LinearGradientBrush(Colors.White, Color.FromRgb(246, 250, 255), 64);
    static readonly Brush Badge = new LinearGradientBrush(Color.FromRgb(48, 116, 255), Color.FromRgb(28, 81, 227), 50);
    static readonly Pen Border = new(new SolidColorBrush(Color.FromArgb(66, 55, 88, 136)), 1);
    static readonly Brush Shadow = new SolidColorBrush(Color.FromArgb(11, 6, 27, 64));
    static readonly Pen Line = new(new SolidColorBrush(Color.FromRgb(39, 98, 238)), 1.7);
    static readonly Pen Halo = new(Brushes.White, 4.5);
    Rect barArea = Rect.Empty;
    internal int Count => marks.Count;
    internal List<Rect> Labels { get; } = [];
    internal List<Rect> Controls { get; } = [];
    internal void Avoid(Rect bar)
    {
        if (barArea == bar) return;
        barArea = bar;
        InvalidateVisual();
    }

    static Point Center(Rect r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);
    static Point Nearest(Rect r, Point p) => new(Math.Clamp(p.X, r.Left, r.Right), Math.Clamp(p.Y, r.Top, r.Bottom));

    internal static Rect Place(Rect target, Size size, Rect area, List<Rect> avoid, bool arrow)
    {
        double w = size.Width, h = size.Height;
        if (w > area.Width || h > area.Height) return Rect.Empty;
        double x = Center(target).X - w / 2, y = Center(target).Y - h / 2;
        // Prefer short, perpendicular leaders. A cramped side can still fit
        // a shorter arrow or an offset label, but never cover another field.
        foreach (double gap in arrow ? new[] { 32, 20, 46 } : new[] { 14, 9, 32 })
        {
            double right = target.Right + gap, left = target.Left - w - gap;
            double top = target.Top - gap - h, bottom = target.Bottom + gap;
            foreach (var near in new Point[] {
                arrow || target.Width < 125 ? new(right, y) : new(x, top),
                new(target.Right - w, top), new(x, top), new(right, y), new(x, bottom),
                new(left, y), new(target.Left, top), new(target.Right - w, bottom),
                new(target.Left, bottom), new(right, top), new(left, top), new(right, bottom), new(left, bottom)
            })
            {
                var r = new Rect(Math.Clamp(near.X, area.Left, area.Right - w),
                    Math.Clamp(near.Y, area.Top, area.Bottom - h), w, h);
                if (avoid.Any(r.IntersectsWith) || r.IntersectsWith(target)) continue;
                var tip = Nearest(target, Center(r));
                var edge = Nearest(r, tip);
                if ((edge - tip).Length < (arrow ? 17 : 6)) continue;
                var path = Rect.Inflate(new Rect(tip, Center(r)), 2, 2);
                if (!avoid.Any(o => !o.IntersectsWith(target) && o.IntersectsWith(path))) return r;
            }
        }
        return Rect.Empty;
    }

    static void Connect(DrawingContext c, Rect target, Point mid, MarkerShape shape)
    {
        if (shape == MarkerShape.Arrow)
        {
            DesktopMarker.Arrow(c, Nearest(target, mid), mid);
            return;
        }
        target.Inflate(-3.5, -3.5);
        var anchor = Nearest(target, mid);
        if (shape == MarkerShape.Circle)
        {
            // A diagonal line meets the ellipse itself, not the empty
            // corner of its bounding box.
            var center = Center(target);
            var direction = mid - center;
            double x = 2 * direction.X / target.Width, y = 2 * direction.Y / target.Height;
            anchor = center + direction / Math.Sqrt(x * x + y * y);
        }
        c.DrawLine(Halo, anchor, mid);
        c.DrawLine(SystemParameters.HighContrast ? new Pen(Brushes.Black, 2) : Line, anchor, mid);
    }

    static void Label(DrawingContext c, Rect rect, FormattedText? number, FormattedText? caption, double dpi)
    {
        bool contrast = SystemParameters.HighContrast;
        if (!contrast)
        {
            // Layered vector edges give a small local shadow without applying
            // a blur effect to the transparent desktop-sized surface.
            for (int i = 3; i >= 0; i--)
            {
                var shadow = Rect.Inflate(rect, i, i);
                shadow.Offset(0, 1.5);
                c.DrawRoundedRectangle(Shadow, null, shadow, 14 + i, 14 + i);
            }
        }
        c.DrawRoundedRectangle(contrast ? Brushes.White : Paper, contrast ? new Pen(Brushes.Black, 1.5) : Border, rect, 14, 14);
        var badge = new Point(rect.Left + 17, Center(rect).Y);

        double Snap(double x) => Math.Round(x * dpi) / dpi;
        if (number != null)
        {
            c.DrawEllipse(contrast ? Brushes.Black : Badge, null, badge, 10.5, 10.5);
            c.DrawText(number, new(Snap(badge.X - number.Width / 2), Snap(badge.Y - number.Height / 2)));
        }
        if (caption != null) c.DrawText(caption, new(Snap(rect.Left + (number == null ? 13 : 34)),
            Snap(badge.Y - caption.Height / 2)));
    }

    protected override void OnRender(DrawingContext c)
    {
        Labels.Clear();
        Controls.Clear();
        if (marks.Count == 0 || RenderSize.Width < 50 || RenderSize.Height < 50) return;
        var frame = marks[0].Frame;
        Rect Local(Rect r) => DesktopMarker.Local(r, frame, RenderSize);
        var targets = marks.Select(m => DesktopMarker.Outline(Local(m.Bounds), m.Command.Shape)).ToArray();
        var avoid = new List<Rect>(targets);
        Controls.AddRange(occupied.Where(r => !r.IsEmpty).Select(Local));
        avoid.AddRange(Controls.Select(r => Rect.Inflate(r, 3, 3)));
        if (!barArea.IsEmpty) avoid.Add(Rect.Inflate(Local(barArea), 4, 4));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s, Typeface face, double size, Brush fill) =>
            new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, fill, null, TextFormattingMode.Display, dpi);
        for (int i = 0; i < marks.Count; i++)
        {
            var mark = marks[i];
            var cmd = mark.Command;
            var area = DesktopMarker.Surface(this, mark);
            area.Inflate(-8, -8);
            if (area.IsEmpty || area.Width < 34 || area.Height < 34) continue;
            bool arrow = cmd.Shape == MarkerShape.Arrow;
            var target = arrow ? DesktopMarker.Focus(Local(mark.Bounds), mark.IsCheckbox) : targets[i];
            if (!arrow) DesktopMarker.Draw(c, target, cmd.Shape);
            var cell = mark.Board == null ? null : BoardPoint.Parse(cmd.Value)?.Cell;
            var copy = cell != null
                ? cmd.Note == null ? cell : $"{cell}  ·  {cmd.Note}"
                : (mark.Id.Length == 0 ? "约在这里 · " : "") + (cmd.Note ?? cmd.Value);
            var title = Text(copy, Face, 13.5, SystemParameters.HighContrast ? Brushes.Black : Ink);
            title.MaxLineCount = 2;
            title.Trimming = TextTrimming.CharacterEllipsis;
            bool numbered = marks.Count > 1;
            int padding = numbered ? 46 : 26;
            Rect Fit(double width)
            {
                title.MaxTextWidth = Math.Clamp(area.Width - padding, 1, width);
                var size = new Size(Math.Ceiling(title.Width) + padding, Math.Max(34, Math.Ceiling(title.Height) + 12));
                return Place(target, size, area, avoid, arrow);
            }
            var rect = Fit(224);
            if (rect.IsEmpty && arrow && mark.IsCheckbox)
            {
                // In a tight column, a pointer aimed at the checkbox square
                // might cross its caption. Use the control's outer edge.
                target = Local(mark.Bounds);
                rect = Fit(224);
            }
            if (rect.IsEmpty && title.Width > 120) rect = Fit(120);
            bool compact = rect.IsEmpty;
            if (compact) rect = Place(target, new(34, 34), area, avoid, arrow);
            if (rect.IsEmpty)
            {
                if (arrow) DesktopMarker.PointAt(c, target, area, mark.IsCheckbox);
                continue;
            }
            Labels.Add(rect);
            avoid.Add(Rect.Inflate(rect, 5, 5));
            var middle = Center(rect);
            avoid.Add(Rect.Inflate(new Rect(Nearest(target, middle), middle), 3, 3));
            Connect(c, target, middle, cmd.Shape);
            var number = numbered || compact
                ? Text((i + 1).ToString(CultureInfo.InvariantCulture), Number, 12, Brushes.White) : null;
            Label(c, rect, number, compact ? null : title, dpi);
        }
    }
}
