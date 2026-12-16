using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

// One transparent, non-activating surface for the selected window. Geometry
// arrives in physical screen pixels. WPF lays out text in device-independent units.
internal sealed class GuideLayer(IReadOnlyList<DesktopMatch> marks) : FrameworkElement
{
    static readonly Typeface Face = new(new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Brush Navy = new SolidColorBrush(Color.FromRgb(18, 45, 78));
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(24, 101, 218));
    static readonly Pen Border = new(Brushes.White, 1.5);
    Rect barArea = Rect.Empty;
    internal int Count => marks.Count;
    internal List<Rect> Labels { get; } = [];
    internal void Avoid(Rect bar)
    {
        if (barArea == bar) return;
        barArea = bar;
        InvalidateVisual();
    }

    static Rect Place(Rect target, Size size, Rect area, List<Rect> avoid, bool side)
    {
        const double gap = 10;
        double w = size.Width, h = size.Height;
        if (w > area.Width || h > area.Height) return Rect.Empty;
        var x = target.Left + (target.Width - w) / 2;
        var y = target.Top + (target.Height - h) / 2;
        foreach (var near in new Point[] {
            side ? new(target.Right + 2 * gap, y) : new(x, target.Top - gap - h),
            new(x, target.Bottom + gap), new(x, target.Top - gap - h),
            new(target.Right + gap, y), new(target.Left - w - gap, y),
            new(target.Left, target.Top - gap - h), new(target.Right - w, target.Bottom + gap),
            new(target.Right + gap, target.Top - h), new(target.Left - w - gap, target.Top - h)
        })
        {
            var candidate = new Rect(Math.Clamp(near.X, area.Left, area.Right - w),
                Math.Clamp(near.Y, area.Top, area.Bottom - h), w, h);
            if (!avoid.Any(candidate.IntersectsWith)) return candidate;
        }
        return Rect.Empty;
    }

    protected override void OnRender(DrawingContext c)
    {
        Labels.Clear();
        var frame = marks[0].Frame;
        var area = new Rect(RenderSize);
        area.Inflate(-8, -8);
        if (area.IsEmpty || area.Width < 40 || area.Height < 40) return;
        var sx = RenderSize.Width / frame.Width;
        var sy = RenderSize.Height / frame.Height;
        Rect Local(Rect r) => new((r.Left - frame.Left) * sx, (r.Top - frame.Top) * sy, r.Width * sx, r.Height * sy);
        var targets = marks.Select(m => Rect.Inflate(Local(m.Bounds), 5, 5)).ToArray();
        var avoid = new List<Rect>(targets);
        if (!barArea.IsEmpty) avoid.Add(Rect.Inflate(Local(barArea), 4, 4));
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s, int fontSize) => new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Face, fontSize, Brushes.White, dpi);
        for (int i = 0; i < marks.Count; i++)
        {
            var target = targets[i];
            var mark = marks[i];
            if (mark.Command.Shape == MarkerShape.Circle) target.Inflate(5, 5);
            if (mark.Command.Shape == MarkerShape.Arrow)
            {
                if (mark.IsCheckbox) target.X += Math.Min(target.Width/2,(target.Height-10)*.46+5)-target.Width/2;
                target.Inflate(22,22);
            }
            DesktopMarker.Draw(c, target, mark.Command.Shape);
        }
        for (int i = 0; i < marks.Count; i++)
        {
            var cmd = marks[i].Command;
            var copy = (marks[i].Id.Length == 0 ? "约在这里 · " : "") + (cmd.Note ?? cmd.Value);
            var title = Text(copy, 14);
            title.MaxTextWidth = Math.Clamp(area.Width - 46, 1, 224);
            title.MaxLineCount = 2;
            title.Trimming = TextTrimming.CharacterEllipsis;
            var target = targets[i];
            if (cmd.Shape == MarkerShape.Circle) target.Inflate(5, 5);
            var rect = Place(target, new(Math.Ceiling(title.Width) + 46, Math.Max(34, Math.Ceiling(title.Height) + 12)), area, avoid, cmd.Shape == MarkerShape.Arrow);
            bool compact = rect.IsEmpty;
            if (compact) rect = Place(target, new(34, 34), area, avoid, cmd.Shape == MarkerShape.Arrow);
            if (rect.IsEmpty) continue; // Keep the shape and command bar clear in a crowded window.
            Labels.Add(rect);
            avoid.Add(Rect.Inflate(rect, 4, 4));
            var mid = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            var anchor = new Point(Math.Clamp(mid.X, target.Left, target.Right), Math.Clamp(mid.Y, target.Top, target.Bottom));
            c.DrawLine(new Pen(Brushes.White, 4), anchor, mid);
            c.DrawLine(new Pen(Blue, 2), anchor, mid);
            c.DrawRoundedRectangle(Navy, Border, rect, 9, 9);
            var badge = new Point(rect.Left + 17, mid.Y);
            c.DrawEllipse(Blue, null, badge, 11, 11);
            var number = Text((i + 1).ToString(CultureInfo.InvariantCulture), 13);
            c.DrawText(number, new(badge.X - number.Width / 2, mid.Y - number.Height / 2));
            if (!compact) c.DrawText(title, new(rect.Left + 34, mid.Y - title.Height / 2));
        }
    }
}
