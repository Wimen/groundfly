using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.DisplayMap;

// Runs off the dispatcher like production capture. No real display is read.
internal static class DisplayCompositionTests
{
    static void CheckTransportGeometry()
    {
        foreach (var (width,height) in new[] { (320,240), (640,480), (1024,768), (1280,900), (720,1280), (1279,721) })
        {
            byte[] data=new byte[width*height*4];
            for (int i=0; i<width*height; i++)
                data[4*i+(i%width<width/2 ? 0 : 2)]=255;
            var source=new QwenPixels(data,width,height);
            var outgoing=RtcSurface.Fit(source);
            if (width*height<=RtcSurface.MaxPixels)
            {
                if (outgoing!=source) throw new InvalidOperationException("Small frames must keep the original buffer");
                continue;
            }
            if (!outgoing.Valid || outgoing.Width*outgoing.Height>RtcSurface.MaxPixels ||
                outgoing.Width%2!=0 || outgoing.Height%2!=0 ||
                Math.Abs((double)outgoing.Width/width-(double)outgoing.Height/height)>0.004 ||
                width==1024 && (outgoing.Width!=640 || outgoing.Height!=480) ||
                outgoing.Bgrx.Span[0]!=255 || outgoing.Bgrx.Span[^2]!=255 ||
                outgoing.Bgrx.Span[3]!=255 || data[3]!=0)
                throw new InvalidOperationException("Transport copy lost an edge, source identity, or aspect ratio");
        }
    }

    internal static void Run()
    {
        CheckTransportGeometry();
        var bounds = new Rect(-540,0,1500,900);
        var layout = new DesktopScreen.Layout(bounds, (1,new Rect(0,0,960,540)), (2,new Rect(-540,0,540,900)));
        CheckProjection(layout);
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

    static void CheckProjection(DesktopScreen.Layout layout)
    {
        var screen = new Rect(0,0,960,540);
        var solo = new DesktopScreen.Layout(screen, (1,screen));
        var scope = new ControlScope(1,2,3,true,new Rect(40,40,780,460),new Rect(60,80,720,380),144);
        var client = scope with { Desktop=false };
        var center = new ImagePoint(500,500);
        if (CollaborationView.Project(scope, solo, 3, center) != new Rect(463,253,34,34) ||
            CollaborationView.Project(client, null, 3, center) != new Rect(403,253,34,34) ||
            CollaborationView.Project(scope, null, 3, center) != null ||
            CollaborationView.Project(client, solo, 3, center) != null ||
            CollaborationView.Project(scope, solo, 3, new(-1,500)) != null ||
            CollaborationView.Project(scope, solo, 3, new(500,1001)) != null ||
            CollaborationView.Project(scope, solo, 3, new(70,500)) != null ||
            CollaborationView.Project(client, null, 3, new(0,500)) != null)
            throw new InvalidOperationException("Guidance mixed client and desktop geometry or clipped a cue");

        // Both displays lie inside the foreground client. A cue on the
        // non-focused tile must still be rejected, even for a spanning app.
        var spanning = scope with { Frame=layout.Bounds, Client=layout.Bounds };
        var left = new Rect(-540,0,540,900);
        var portrait = scope with { Frame=left, Client=left };
        var landscape = new DisplayMap(layout.Panels,layout.Panels[0],3);
        var vertical = new DisplayMap(layout.Panels,layout.Panels[1],4);
        var primary = landscape.Normalize(new(480,270))!.Value;
        var thumbnail = landscape.Normalize(new(-270,450))!.Value;
        var secondary = vertical.Normalize(new(-270,450))!.Value;
        if (CollaborationView.Project(spanning, layout, 3, primary) is not { } main || !main.Contains(480,270) ||
            CollaborationView.Project(portrait, layout, 4, secondary) is not { } side || !side.Contains(-270,450) ||
            CollaborationView.Project(spanning, layout, 3, thumbnail) != null ||
            CollaborationView.Project(spanning, layout, 3, new(500,805)) != null ||
            CollaborationView.Project(portrait, layout, 4, new(766,500)) != null ||
            CollaborationView.Project(scope, layout, 3, landscape.Normalize(new(900,270))!.Value) != null)
            throw new InvalidOperationException("Guidance crossed the active tile, foreground client or display gutter");
        Console.WriteLine("PASS / client and desktop cues reject thumbnails, gutters and clipped targets");
    }
}
