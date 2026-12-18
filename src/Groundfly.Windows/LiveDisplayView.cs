using System.Buffers;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using static Groundfly.Windows.DisplayMap;

namespace Groundfly.Windows;

// This is a detached copy of an approved desktop bitmap. The cursor is painted
// here only. No extra HWND, live screen read or overlay is part of composition.
internal sealed record LiveDisplayView(DisplayMap Map, Rect Bounds, Pixel? Pointer)
{
    internal BitmapSource Compose(BitmapSource source)
    {
        if (source.PixelWidth != Bounds.Width || source.PixelHeight != Bounds.Height)
            throw new InvalidOperationException("Desktop image dimensions changed");
        if (source.Format != PixelFormats.Bgr24)
            source = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        const int stride = Width * 3;
        var pixels = ArrayPool<byte>.Shared.Rent(stride * Height);
        try
        {
            Array.Clear(pixels, 0, stride * Height);
            foreach (var tile in Map.Tiles)
            {
                var s = tile.Screen;
                var d = tile.Canvas;
                var monitor = new CroppedBitmap(source,
                    new(s.X - (int)Bounds.X, s.Y - (int)Bounds.Y, s.Width, s.Height));
                var image = new TransformedBitmap(monitor,
                    new ScaleTransform((double)d.Width / s.Width, (double)d.Height / s.Height));
                if (image.PixelWidth != d.Width || image.PixelHeight != d.Height)
                    throw new InvalidOperationException("Unexpected display crop");
                image.CopyPixels(pixels, stride, d.Y * stride + d.X * 3);
                if (Pointer is { } p && s.Contains(p))
                    Halo(pixels, d, s.Map(p, d), s == Map.Active ? 9 : 5);
            }
            var result = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
            result.Freeze();
            return result;
        }
        finally { ArrayPool<byte>.Shared.Return(pixels, clearArray:true); }
    }

    // A blue ring with a white keyline keeps the exact hotspot visible.
    static void Halo(byte[] data, Box tile, Pixel center, int radius)
    {
        for (int y = -radius; y <= radius; y++)
        for (int x = -radius; x <= radius; x++)
        {
            var pixel = new Pixel(center.X + x, center.Y + y);
            if (!tile.Contains(pixel)) continue;
            int r = x*x + y*y;
            if (r < (radius-3)*(radius-3) || r > radius*radius) continue;
            int i = (pixel.Y * Width + pixel.X) * 3;
            bool edge = r > (radius-1)*(radius-1);
            data[i] = 255;
            data[i+1] = edge ? (byte)255 : (byte)110;
            data[i+2] = edge ? (byte)255 : (byte)25;
        }
    }
}

// One map per source revision. The local observer can capture many images
// before one reaches the sender. Only a stamp sealed on the utterance can
// authorize a map, never a newer local capture or the pointer position alone.
internal sealed class LiveDisplays(DesktopScreen.Layout layout)
{
    readonly Box[] screens = layout.Panels;
    DisplayMap? map;
    DesktopTarget? owner;

    static Pixel? Cursor() => WindowNavigation.GetCursorPos(out var p) ? new(p.X,p.Y) : null;
    static Box Application(DesktopTarget owner) =>
        !owner.Background && owner.Frame is { IsEmpty:false } r ? new((int)r.X,(int)r.Y,(int)r.Width,(int)r.Height) : default;

    internal LiveDisplayView Prepare(DesktopTarget target, long revision, Action invalidate)
    {
        var pointer = Cursor();
        var focus = Focus(screens, Application(target), pointer);
        if (map == null || map.Revision != revision || map.Active != focus || owner != target)
        {
            // A window can move across displays without changing its HWND.
            // Invalidate the old revision before replacing its projection.
            if (map?.Revision == revision)
            {
                invalidate();
                return new(map, layout.Bounds, pointer); // The revision guard drops this in-flight sample.
            }
            owner = target;
            map = new(screens, focus, revision);
        }
        return new(map, layout.Bounds, pointer);
    }

    internal DisplayBinding? Bind(DesktopTarget target, DesktopPlan plan, ScreenStamp? sent, long revision)
    {
        if (map == null || owner != target || !map.BoundTo(sent, revision, Focus(screens, Application(target), Cursor())) ||
            !layout.SameAs(DesktopScreen.Current())) return null;
        var window = Application(target);
        if (!plan.Steps.All(step => map.Allows(step, window))) return null;
        var bound = map;
        return new(bound, () => ReferenceEquals(map, bound) && target == owner &&
            bound.Active == Focus(screens, Application(target), Cursor()) && layout.SameAs(DesktopScreen.Current()));
    }
}

internal sealed record DisplayBinding(DisplayMap Map, Func<bool> Current)
{
    internal bool Hits(ImagePoint point, Rect control) =>
        Map.TryLocate(point, out var tile, out var p) && tile.Screen == Map.Active &&
        p.X >= control.Left && p.X < control.Right && p.Y >= control.Top && p.Y < control.Bottom;

    internal (Rect Area, bool Active) Mark(ImagePoint point)
    {
        if (!Map.TryLocate(point, out var tile, out var pixel)) throw new InvalidOperationException("Outside display");
        var panel = tile.Screen;
        int x = Math.Clamp(pixel.X - 17, panel.X, panel.X + panel.Width - 34);
        int y = Math.Clamp(pixel.Y - 17, panel.Y, panel.Y + panel.Height - 34);
        return (new(x, y, 34, 34), panel == Map.Active);
    }
}
