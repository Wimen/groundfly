using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

// One transparent, non-activating surface. UI Automation reports physical
// screen pixels. Placement and text use WPF units on the destination monitor.
internal sealed class GuideLayer(IReadOnlyList<DesktopMatch> marks, IReadOnlyList<Rect> occupied) : FrameworkElement
{
    static readonly Typeface Face = new(new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(15, 31, 53));
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(18, 90, 205));
    static readonly Pen Border = new(new SolidColorBrush(Color.FromArgb(65, 32, 54, 81)), 1);
    static readonly Brush Shadow = new SolidColorBrush(Color.FromArgb(22, 0, 26, 64));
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

    internal static Rect Place(Rect target, Size size, Rect area, List<Rect> avoid, bool arrow)
    {
        double gap = arrow ? 21 : 12;
        double w = size.Width, h = size.Height;
        if (w > area.Width || h > area.Height) return Rect.Empty;
        var x = target.Left + (target.Width - w) / 2;
        var y = target.Top + (target.Height - h) / 2;
        foreach (var near in new Point[] {
            arrow ? new(target.Right + gap, y) : new(x, target.Top - gap - h),
            new(x, target.Bottom + gap), new(x, target.Top - gap - h),
            new(target.Right + gap, y), new(target.Left - w - gap, y),
            new(target.Left, target.Top - gap - h), new(target.Right - w, target.Bottom + gap),
            new(target.Right + gap, target.Top - h), new(target.Left - w - gap, target.Top - h),
            new(target.Left, target.Bottom + gap), new(target.Right - w, target.Top - gap - h)
        })
        {
            var r = new Rect(Math.Clamp(near.X, area.Left, area.Right - w),
                Math.Clamp(near.Y, area.Top, area.Bottom - h), w, h);
            if (!avoid.Any(r.IntersectsWith)) return r;
        }
        return Rect.Empty;
    }

    static void Connect(DrawingContext c, Rect target, Point mid, bool arrow)
    {
        var anchor = new Point(Math.Clamp(mid.X, target.Left, target.Right), Math.Clamp(mid.Y, target.Top, target.Bottom));
        var toward = mid - anchor;
        if (toward.Length < 1) return;
        toward.Normalize();
        var perpendicular = new Vector(-toward.Y,toward.X);
        foreach (var ink in new[] { new Pen(Brushes.White,4.5), new Pen(Blue,2) })
        {
            ink.StartLineCap = ink.EndLineCap = PenLineCap.Round;
            c.DrawLine(ink, anchor, mid);
            if (!arrow) continue;
            c.DrawLine(ink, anchor, anchor + toward * 7 + perpendicular * 5);
            c.DrawLine(ink, anchor, anchor + toward * 7 - perpendicular * 5);
        }
    }

    protected override void OnRender(DrawingContext c)
    {
        Labels.Clear();
        Controls.Clear();
        var frame = marks[0].Frame;
        var area = new Rect(RenderSize);
        area.Inflate(-8, -8);
        if (area.IsEmpty || area.Width < 40 || area.Height < 40) return;
        var sx = RenderSize.Width / frame.Width;
        var sy = RenderSize.Height / frame.Height;
        Rect Local(Rect r) => new((r.Left - frame.Left) * sx, (r.Top - frame.Top) * sy, r.Width * sx, r.Height * sy);
        var targets = marks.Select(m => Rect.Inflate(Local(m.Bounds), 5, 5)).ToArray();
        var avoid = new List<Rect>(targets);
        Controls.AddRange(occupied.Select(Local));
        avoid.AddRange(Controls.Select(r => Rect.Inflate(r,3,3)));
        if (!barArea.IsEmpty) avoid.Add(Rect.Inflate(Local(barArea), 4, 4));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s, double fontSize, Brush fill) =>
            new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, fontSize, fill, dpi);
        for (int i = 0; i < marks.Count; i++)
        {
            var target = targets[i];
            var cmd = marks[i].Command;
            var arrow = cmd.Shape == MarkerShape.Arrow;
            if (cmd.Shape == MarkerShape.Circle) target.Inflate(5, 5);
            if (!arrow) DesktopMarker.Draw(c, target, cmd.Shape);
            var copy = (marks[i].Id.Length == 0 ? "约在这里 · " : "") + (cmd.Note ?? cmd.Value);
            var title = Text(copy, 13.5, Ink);
            title.MaxTextWidth = Math.Clamp(area.Width - 47, 1, 224);
            title.MaxLineCount = 2;
            title.Trimming = TextTrimming.CharacterEllipsis;
            var rect = Place(target, new(Math.Ceiling(title.Width) + 47, Math.Max(34, Math.Ceiling(title.Height) + 12)), area, avoid, arrow);
            bool compact = rect.IsEmpty;
            if (compact) rect = Place(target, new(34, 34), area, avoid, arrow);
            if (rect.IsEmpty)
            {
                if (arrow) DesktopMarker.Draw(c, target, MarkerShape.Box);
                continue;
            }
            Labels.Add(rect);
            avoid.Add(Rect.Inflate(rect, 4, 4));
            var mid = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            Connect(c,target,mid,arrow);
            c.DrawRoundedRectangle(Shadow,null,new(rect.X - 1,rect.Y + 1.5,rect.Width + 2,rect.Height + 1),13,13);
            c.DrawRoundedRectangle(Brushes.White,Border,rect,12,12);
            var badge = new Point(rect.Left + 17, mid.Y);
            c.DrawEllipse(Blue, null, badge, 10.5, 10.5);
            var number = Text((i + 1).ToString(CultureInfo.InvariantCulture), 12.5, Brushes.White);
            c.DrawText(number, new(badge.X - number.Width / 2, mid.Y - number.Height / 2));
            if (!compact) c.DrawText(title, new(rect.Left + 34, mid.Y - title.Height / 2));
        }
    }
}
