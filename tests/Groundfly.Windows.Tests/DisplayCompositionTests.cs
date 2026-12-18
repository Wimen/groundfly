using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Windows;
using static Groundfly.Windows.DisplayMap;

// Runs off the dispatcher like production capture. No real display is read.
internal static class DisplayCompositionTests
{
    internal static void Run()
    {
        var bounds = new Rect(-540,0,1500,900);
        var layout = new DesktopScreen.Layout(bounds, (1,new Rect(0,0,960,540)), (2,new Rect(-540,0,540,900)));
        var panels = layout.Panels;
        var scope = layout.VoiceScope;
        var pointer = new Pixel(480,270);
        foreach (var format in new[] { PixelFormats.Bgr24, PixelFormats.Bgr32 })
        {
            int bpp = format.BitsPerPixel / 8;
            var data = new byte[1500*900*bpp];
            for (int y = 0; y < 900; y++)
            for (int x = 0; x < 1500; x++)
                data[(1500*y+x)*bpp + (x < 540 ? 0 : y < 540 ? 2 : 1)] = 255;
            // Blue portrait panel, red primary and a green sentinel in the
            // gap. Non-default DPI must not change even one physical crop.
            var source = BitmapSource.Create(1500,900,144,144,format,null,data,1500*bpp);
            foreach (var panel in panels)
            {
                var map = new DisplayMap(panels,panel,3);
                var view = new LiveDisplayView(map,bounds,pointer);
                var image = view.Compose(source);
                if (!image.IsFrozen || image.PixelWidth != Width || image.PixelHeight != Height ||
                    image.Format != PixelFormats.Bgr24 || scope != layout.VoiceScope)
                    throw new InvalidOperationException("Composed image or original desktop grant changed");
                var raw = WindowFrame.Video(source, view.Compose);
                if (raw.Width != Width || raw.Height != Height)
                    throw new InvalidOperationException("Video geometry changed");
                var rgb = new byte[Width*Height*3];
                image.CopyPixels(rgb, Width*3, 0);
                var video = raw.Bgrx.Span;
                for (int i = 0; i < Width*Height; i++)
                    if (video[4*i+3] != 255 || !video.Slice(i*4,3).SequenceEqual(rgb.AsSpan(i*3,3)))
                        throw new InvalidOperationException("Video and JPEG source projections differ");
                (byte B, byte G, byte R) Read(Pixel p)
                {
                    int i = 3*(p.Y*Width+p.X);
                    return (rgb[i],rgb[i+1],rgb[i+2]);
                }
                var red = map.Tiles.Single(t => t.Screen.X == 0);
                var blue = map.Tiles.Single(t => t.Screen.X < 0);
                var cursor = red.Screen.Map(pointer,red.Canvas);
                var ring = cursor with { X=cursor.X + (red.Screen == panel ? 7 : 3) };
                var center = new Pixel(-270,450);
                var gutter = panel.X == 0 ? new Pixel(640,723) : new Pixel(980,450);
                if (Read(cursor) != (0,0,255) || Read(ring) != (255,110,25) ||
                    Read(blue.Screen.Map(center,blue.Canvas)) != (255,0,0) || Read(gutter) != (0,0,0))
                    throw new InvalidOperationException("Incorrect monitor, padding or cursor rendering");
                var binding = new DisplayBinding(map, () => true);
                var (area,active) = binding.Mark(map.Normalize(center)!.Value);
                if (!area.Contains(center.X,center.Y) || active != (panel.X < 0) ||
                    binding.Hits(map.Normalize(center)!.Value,new Rect(0,0,960,540)))
                    throw new InvalidOperationException("Projected guidance escaped its physical panel");
            }
        }
        Console.WriteLine("PASS / live BGR24 and BGR32 focus tiles, cursor and negative-origin guidance at 144 DPI");
    }
}
