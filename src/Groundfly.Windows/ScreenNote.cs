using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

// The overlay covers the desktop. Keep the note on the chosen monitor and
// anchor its near edge to the bar so resizing feels like editing one object.
internal sealed class ScreenNote(string text, Rect frame, Rect area, MarkStyle style = default) : MarkLayer(style)
{
    static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.Medium, FontStretches.Normal);
    static readonly Brush Paper = new SolidColorBrush(Color.FromArgb(247, 17, 20, 27));
    static readonly Pen Rim = new(new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)), 1);
    static readonly Brush Shadow = new SolidColorBrush(Color.FromArgb(12, 5, 9, 19));

    internal Rect NoteBounds { get; private set; } = Rect.Empty;
    internal string Text { get; private set; } = text;
    internal long Id { get; private set; }
    internal MarkPlacement Placement { get; private set; }

    internal void Update(AnnotationItem item)
    {
        VerifyAccess();
        Id = item.Id;
        Text = item.Text ?? Text;
        Placement = item.Placement;
        Restyle(item.Style);
        InvalidateVisual();
    }

    Brush ForegroundInk() => SystemParameters.HighContrast ? SystemColors.WindowTextBrush : CurrentStyle.Color switch
    {
        MarkColor.Blue => new SolidColorBrush(Color.FromRgb(126, 188, 255)),
        MarkColor.Red => new SolidColorBrush(Color.FromRgb(255, 113, 127)),
        MarkColor.Green => new SolidColorBrush(Color.FromRgb(87, 223, 166)),
        MarkColor.Amber => new SolidColorBrush(Color.FromRgb(255, 195, 92)),
        _ => Brushes.White
    };

    // Find the narrowest width with the same line count. This avoids one
    // isolated word on a second line and preserves native word boundaries.
    static bool Balance(FormattedText title, double width, double maxHeight)
    {
        var natural = Math.Ceiling(title.WidthIncludingTrailingWhitespace) + 1;
        title.MaxTextWidth = Math.Min(natural, width);
        if (Math.Ceiling(title.Height) > maxHeight) return false;
        if (natural > width)
        {
            double height = title.Height, low = 1, high = width;
            while (high - low > 2)
            {
                var mid = Math.Floor((low + high) / 2);
                title.MaxTextWidth = mid;
                if (title.Height <= height) high = mid;
                else low = mid;
            }
            title.MaxTextWidth = high;
        }
        title.TextAlignment = TextAlignment.Center;
        return true;
    }

    protected override void OnRender(DrawingContext c)
    {
        NoteBounds = Rect.Empty;
        if (string.IsNullOrWhiteSpace(Text) || frame.Width <= 0 || frame.Height <= 0 || area.IsEmpty) return;
        Rect Local(Rect r) => DesktopMarker.Local(r, frame, RenderSize);
        var display = Rect.Intersect(new Rect(RenderSize), Local(area));
        if (display.Width < 80 || display.Height < 64) return;
        var slots = NoteSlot.Around(Rect.Inflate(display, -10, -10), BarArea.IsEmpty ? Rect.Empty : Local(BarArea), Placement);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var ink = ForegroundInk();
        // Keep the full text when a large type size won't fit next to the bar.
        for (double scale = Scale; scale >= .75; scale -= .125)
        {
            double em = 18 * scale, padX = Math.Ceiling(em), padY = Math.Ceiling(10 * scale);
            foreach (var slot in slots)
            {
                var width = Math.Floor(Math.Min(em * 26, slot.Room.Width - 2 * padX));
                if (width < em || slot.Room.Height < em + 2 * padY) continue;
                var title = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face,
                    em, ink, null, TextFormattingMode.Display, dpi) { Trimming = TextTrimming.None };
                if (!Balance(title, width, slot.Room.Height - 2 * padY)) continue;
                var size = new Size(title.MaxTextWidth + 2 * padX, Math.Ceiling(title.Height) + 2 * padY);
                NoteBounds = slot.Position(size);
                if (NoteBounds.IsEmpty) continue;
                var radius = Math.Min(size.Height / 2, 24 * scale);
                if (SystemParameters.HighContrast)
                    c.DrawRoundedRectangle(SystemColors.WindowBrush, new Pen(ink, 1.5), NoteBounds, radius, radius);
                else
                {
                    for (int i = 4; i >= 1; i--)
                    {
                        var shadow = Rect.Inflate(NoteBounds, i, i);
                        shadow.Offset(0, 2);
                        c.DrawRoundedRectangle(Shadow, null, shadow, radius + i, radius + i);
                    }
                    c.DrawRoundedRectangle(Paper, Rim, NoteBounds, radius, radius);
                }
                double Snap(double x) => Math.Round(x * dpi) / dpi;
                c.DrawText(title, new(Snap(NoteBounds.Left + padX), Snap(NoteBounds.Top + padY)));
                return;
            }
        }
    }
}

// Prefer the side with the most vertical space, independent of text size.
// If a short monitor leaves no vertical room, try the wider side instead.
internal readonly record struct NoteSlot(Rect Room, Point Anchor, double XFraction, double YFraction, Rect? Block = null)
{
    internal Rect Position(Size size)
    {
        if (size.Width > Room.Width || size.Height > Room.Height) return Rect.Empty;
        var preferred = new Rect(
            Math.Clamp(Anchor.X - size.Width * XFraction, Room.Left, Math.Max(Room.Left, Room.Right - size.Width)),
            Math.Clamp(Anchor.Y - size.Height * YFraction, Room.Top, Math.Max(Room.Top, Room.Bottom - size.Height)),
            size.Width, size.Height);
        if (Block is not { } bar || !preferred.IntersectsWith(bar)) return preferred;
        // Keep a corner or center request as close as possible to its named
        // position. The bar's exclusion already includes a 12 DIP margin.
        Rect[] adjacent = [
            new(new Point(preferred.Left, bar.Bottom), size),
            new(new Point(preferred.Left, bar.Top - size.Height), size),
            new(new Point(bar.Right, preferred.Top), size),
            new(new Point(bar.Left - size.Width, preferred.Top), size)
        ];
        return adjacent.Where(Room.Contains).OrderBy(r => (r.TopLeft - preferred.TopLeft).LengthSquared)
            .FirstOrDefault(Rect.Empty);
    }

    internal static NoteSlot[] Around(Rect work, Rect bar, MarkPlacement placement = MarkPlacement.Auto)
    {
        var block = bar.IntersectsWith(work) ? Rect.Intersect(work, Rect.Inflate(bar, 12, 12)) : Rect.Empty;
        if (placement != MarkPlacement.Auto)
        {
            var direction = placement.Direction();
            double dx = (direction.X + 1) / 2, dy = (direction.Y + 1) / 2;
            var anchor = new Point(work.Left + dx * work.Width, work.Top + dy * work.Height);
            var requested = new NoteSlot(work, anchor, dx, dy, block);
            // A narrow area beside the bar may need its own wrapping width.
            return block.IsEmpty ? [requested] : [requested, .. Around(work, bar)];
        }
        if (block.IsEmpty)
            return [new(work, new(work.Left + work.Width / 2, work.Top + Math.Min(72, work.Height * .1)), .5, 0)];
        double x = block.Left + block.Width / 2, y = block.Top + block.Height / 2;
        return [
            work.Bottom - block.Bottom >= block.Top - work.Top
                ? new(new Rect(new Point(work.Left, block.Bottom), work.BottomRight), new(x, block.Bottom), .5, 0)
                : new(new Rect(work.TopLeft, new Point(work.Right, block.Top)), new(x, block.Top), .5, 1),
            work.Right - block.Right >= block.Left - work.Left
                ? new(new Rect(new Point(block.Right, work.Top), work.BottomRight), new(block.Right, y), 0, .5)
                : new(new Rect(work.TopLeft, new Point(block.Left, work.Bottom)), new(block.Left, y), 1, .5)
        ];
    }
}
