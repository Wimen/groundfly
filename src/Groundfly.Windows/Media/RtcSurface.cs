using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;

namespace Groundfly.Windows;

// A detailed desktop can exceed the service's frame budget even at two
// frames per second. This is a client pixel budget, not a codec byte limit.
// Dimensions depend only on the source geometry, never on the application.
internal static class RtcSurface
{
    internal const int MaxPixels = 640 * 480;

    internal static QwenPixels Fit(QwenPixels source)
    {
        if (!source.Valid) throw new ArgumentException("Invalid video surface");
        int width=source.Width, height=source.Height;
        if (width*height<=MaxPixels) return source;
        double scale=Math.Sqrt((double)MaxPixels/(width*height));
        // Round down to even video dimensions. Map the entire source,
        // including edge pixels, onto the negotiated surface.
        int w=Math.Max(2, (int)(width*scale) & ~1);
        int h=Math.Max(2, (int)(height*scale) & ~1);
        var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,
            source.Bgrx.ToArray(),width*4);
        var resized=new TransformedBitmap(bitmap,new ScaleTransform((double)w/width,(double)h/height));
        var opaque=new FormatConvertedBitmap(resized,PixelFormats.Bgra32,null,0);
        if (opaque.PixelWidth!=w || opaque.PixelHeight!=h) throw new InvalidOperationException("Unexpected video geometry");
        var bytes=GC.AllocateUninitializedArray<byte>(w*h*4);
        opaque.CopyPixels(bytes,w*4,0);
        return new(bytes,w,h);
    }
}
