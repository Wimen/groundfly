using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

internal readonly record struct GuideCaption(long Id, int Number, string Text, Rect Bounds);

// A single click-through drawing surface. Layout is recomputed only when
// its bounds, style or the floating bar change, independently of pointer motion.
internal sealed class GuideLayer(IReadOnlyList<DesktopMatch> marks, IReadOnlyList<Rect> occupied,
    MarkStyle style = default) : MarkLayer(style)
{
    static readonly Typeface Face = new(new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    static readonly Typeface Number = new(new FontFamily("Segoe UI"),
        FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Pen Border = new(new SolidColorBrush(Color.FromArgb(66, 55, 88, 136)), 1);
    static readonly Brush Shadow = new SolidColorBrush(Color.FromArgb(11, 6, 27, 64));
    AnnotationItem[]? edits;
    readonly List<GuideCaption> captions = [];
    internal IReadOnlyList<GuideCaption> Captions => captions;
    internal int Count => marks.Count;
    internal List<Rect> Labels { get; } = [];
    internal List<Rect> Controls { get; } = [];

    // Geometry comes exclusively from the host's current matches. A caption
    // update can move the label, never the receiving application control.
    internal void Update(IReadOnlyList<AnnotationItem> items)
    {
        VerifyAccess();
        if (items.Count != Count) throw new ArgumentException("Supply one caption per target", nameof(items));
        if (edits != null && edits.SequenceEqual(items)) return;
        edits = items.ToArray();
        if (edits.Length > 0) base.Restyle(edits[0].Style);
        InvalidateVisual();
    }

    internal override void Restyle(MarkStyle style)
    {
        VerifyAccess();
        if (edits != null && edits.Any(item => item.Style != style))
        {
            for (int i = 0; i < edits.Length; i++) edits[i] = edits[i] with { Style = style };
            InvalidateVisual();
        }
        base.Restyle(style);
    }

    static Point Center(Rect r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);
    static Point Nearest(Rect r, Point p) => new(Math.Clamp(p.X, r.Left, r.Right), Math.Clamp(p.Y, r.Top, r.Bottom));

    internal static Rect Place(Rect target, Size size, Rect area, List<Rect> avoid, bool arrow, double scale = 1,
        MarkPlacement placement = MarkPlacement.Auto)
    {
        double w = size.Width, h = size.Height;
        if (target.IsEmpty || w > area.Width || h > area.Height) return Rect.Empty;
        double x = Center(target).X - w / 2, y = Center(target).Y - h / 2;
        Rect Try(Point near, Vector side = default)
        {
            var r = new Rect(Math.Clamp(near.X, area.Left, Math.Max(area.Left, area.Right - w)),
                Math.Clamp(near.Y, area.Top, Math.Max(area.Top, area.Bottom - h)), w, h);
            if (side.X < 0 && r.Right > target.Left || side.X > 0 && r.Left < target.Right ||
                side.Y < 0 && r.Bottom > target.Top || side.Y > 0 && r.Top < target.Bottom ||
                avoid.Any(r.IntersectsWith) || r.IntersectsWith(target)) return Rect.Empty;
            var tip = Nearest(target, Center(r));
            var edge = Nearest(r, tip);
            if ((edge - tip).Length < (arrow ? 17 : 6) * scale) return Rect.Empty;
            double margin = (arrow ? DesktopMarker.ArrowMargin : 2.25) * scale;
            var path = Rect.Inflate(new Rect(tip, Center(r)), margin, margin);
            return avoid.Any(o => !o.IntersectsWith(target) && o.IntersectsWith(path)) ? Rect.Empty : r;
        }

        double[] gaps = arrow ? [32, 20, 46] : [14, 9, 32];
        var preferred = placement.Direction();
        if (preferred != default)
        {
            foreach (var gap in gaps)
            {
                double a = preferred.X < 0 ? target.Left - w - gap : preferred.X > 0 ? target.Right + gap : x;
                double b = preferred.Y < 0 ? target.Top - h - gap : preferred.Y > 0 ? target.Bottom + gap : y;
                var r = Try(new(a, b), preferred);
                if (!r.IsEmpty) return r;
                // Slide along a requested side before abandoning it.
                if (preferred.X == 0)
                {
                    r = Try(new(target.Left, b), preferred);
                    if (r.IsEmpty) r = Try(new(target.Right - w, b), preferred);
                }
                else if (preferred.Y == 0)
                {
                    r = Try(new(a, target.Top), preferred);
                    if (r.IsEmpty) r = Try(new(a, target.Bottom - h), preferred);
                }
                if (!r.IsEmpty) return r;
            }
        }
        // Prefer short, perpendicular leaders. A cramped side can still fit
        // a shorter arrow or an offset label, but never cover another field.
        foreach (double gap in gaps)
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
                var candidate = Try(near);
                if (!candidate.IsEmpty) return candidate;
            }
        }
        return Rect.Empty;
    }

    static void Connect(DrawingContext c, Rect target, Point mid, MarkerShape shape, MarkInk ink, double scale)
    {
        if (shape == MarkerShape.Arrow)
        {
            DesktopMarker.Arrow(c, Nearest(target, mid), mid, ink, scale);
            return;
        }
        target = DesktopMarker.ContourBounds(target, scale);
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
        c.DrawLine(new Pen(Brushes.White, 4.5 * scale), anchor, mid);
        c.DrawLine(new Pen(ink.Edge, (ink.HighContrast ? 2 : 1.7) * scale), anchor, mid);
    }

    static void Label(DrawingContext c, Rect rect, FormattedText? number, FormattedText? caption, double dpi,
        MarkInk ink, double scale)
    {
        double radius = 14 * scale;
        if (!ink.HighContrast)
        {
            // Layered vector edges give a small local shadow without applying
            // a blur effect to the transparent desktop-sized surface.
            for (int i = 3; i >= 0; i--)
            {
                var shadow = Rect.Inflate(rect, i, i);
                shadow.Offset(0, 1.5);
                c.DrawRoundedRectangle(Shadow, null, shadow, radius + i, radius + i);
            }
        }
        c.DrawRoundedRectangle(ink.Paper, ink.HighContrast ? new Pen(ink.Edge, 1.5) : Border, rect, radius, radius);
        var badge = new Point(rect.Left + 17 * scale, Center(rect).Y);

        double Snap(double x) => Math.Round(x * dpi) / dpi;
        if (number != null)
        {
            c.DrawEllipse(ink.Badge, null, badge, 10.5 * scale, 10.5 * scale);
            c.DrawText(number, new(Snap(badge.X - number.Width / 2), Snap(badge.Y - number.Height / 2)));
        }
        if (caption != null) c.DrawText(caption, new(Snap(rect.Left + (number == null ? 13 : 34) * scale),
            Snap(badge.Y - caption.Height / 2)));
    }

    protected override void OnRender(DrawingContext c)
    {
        captions.Clear();
        Labels.Clear();
        Controls.Clear();
        if (marks.Count == 0 || RenderSize.Width < 50 || RenderSize.Height < 50) return;
        var frame = marks[0].Frame;
        Rect Local(Rect r) => DesktopMarker.Local(r, frame, RenderSize);
        var areas = marks.Select(m => DesktopMarker.Surface(this, m)).ToArray();
        var scales = marks.Select((_, i) => ScaleFor(edits?[i].Style ?? CurrentStyle)).ToArray();
        var targets = marks.Select((m, i) => DesktopMarker.Outline(Local(m.Bounds), m.Command.Shape,
            areas[i], scales[i])).ToArray();
        var avoid = new List<Rect>(targets);
        Controls.AddRange(occupied.Where(r => !r.IsEmpty).Select(Local));
        avoid.AddRange(Controls.Select(r => Rect.Inflate(r, 3, 3)));
        if (!BarArea.IsEmpty) avoid.Add(Rect.Inflate(Local(BarArea), 4, 4));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s, Typeface face, double size, Brush fill) =>
            new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, fill, null, TextFormattingMode.Display, dpi);
        for (int i = 0; i < marks.Count; i++)
        {
            var mark = marks[i];
            var cmd = mark.Command;
            var edit = edits?[i];
            var placement = edit?.Placement ?? MarkPlacement.Auto;
            var scale = scales[i];
            var ink = edit == null ? Ink : MarkInk.For(edit.Style.Color, SystemParameters.HighContrast);
            var area = areas[i];
            if (area.IsEmpty || targets[i].IsEmpty) continue;
            if (cmd.Shape != MarkerShape.Arrow) DesktopMarker.Draw(c, targets[i], cmd.Shape, ink, scale);
            area.Inflate(-8, -8);
            bool arrow = cmd.Shape == MarkerShape.Arrow;
            var target = arrow ? DesktopMarker.Focus(Local(mark.Bounds), mark.IsCheckbox) : targets[i];
            var cell = mark.Board == null ? null : BoardPoint.Parse(cmd.Value)?.Cell;
            var note = edit?.Text ?? cmd.Note;
            var copy = cell != null
                ? note == null ? cell : $"{cell}  ·  {note}"
                : (mark.Id.Length == 0 ? "约在这里 · " : "") + (note ?? cmd.Value);
            int ordinal = edit?.Number ?? (marks.Count > 1 ? i + 1 : 0);
            // Preserve the caption before falling back to a number. A large
            // label in a narrow row can grow only as far as the row permits.
            var labelScale = scale;
            FormattedText title;
            Rect rect;
            while (true)
            {
                title = Text(copy, Face, 13.5 * labelScale, ink.Caption);
                title.MaxLineCount = note != null && copy.Length > 30 ? 5 : 2;
                title.Trimming = TextTrimming.CharacterEllipsis;
                double padding = (ordinal > 0 ? 46 : 26) * labelScale;
                Rect Fit(double width)
                {
                    title.MaxTextWidth = Math.Clamp(area.Width - padding, 1, width * labelScale);
                    var size = new Size(Math.Ceiling(title.Width + padding),
                        Math.Ceiling(Math.Max(34 * labelScale, title.Height + 12 * labelScale)));
                    return Place(target, size, area, avoid, arrow, scale, placement);
                }
                rect = Fit(224);
                if (arrow && mark.IsCheckbox && (rect.IsEmpty ||
                    rect.Left >= target.Right && rect.Bottom > target.Top && rect.Top < target.Bottom))
                {
                    // In a tight column, a pointer aimed at the checkbox square
                    // might cross its caption. Use the control's outer edge.
                    target = Local(mark.Bounds);
                    rect = Fit(224);
                }
                if (rect.IsEmpty && title.Width > 120 * labelScale) rect = Fit(120);
                if (!rect.IsEmpty || labelScale <= 1) break;
                labelScale = Math.Max(1, labelScale - .25);
            }
            bool compact = rect.IsEmpty;
            // A compact badge is meaningful only for a numbered guide.
            if (compact && ordinal > 0)
                rect = Place(target, new(34 * labelScale, 34 * labelScale), area, avoid, arrow, scale, placement);
            if (rect.IsEmpty)
            {
                if (arrow) DesktopMarker.PointAt(c, target, areas[i], mark.IsCheckbox, ink, scale, avoid);
                continue;
            }
            Labels.Add(rect);
            avoid.Add(Rect.Inflate(rect, 5, 5));
            var middle = Center(rect);
            double margin = (arrow ? DesktopMarker.ArrowMargin : 3) * scale;
            avoid.Add(Rect.Inflate(new Rect(Nearest(target, middle), middle), margin, margin));
            Connect(c, target, middle, cmd.Shape, ink, scale);
            captions.Add(new(edit?.Id ?? 0, ordinal, compact ? "" : copy, rect));
            var number = ordinal > 0
                ? Text(ordinal.ToString(CultureInfo.InvariantCulture), Number, 12 * labelScale, Brushes.White) : null;
            Label(c, rect, number, compact ? null : title, dpi, ink, labelScale);
        }
    }
}
