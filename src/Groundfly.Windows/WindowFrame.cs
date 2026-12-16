using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Groundfly.Windows;

internal sealed record WindowFrame(byte[] Jpeg, BitmapSource Preview, Rect Bounds)
{
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out Native.Box rect);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateBitmap(int width, int height, uint planes, uint bits, nint data);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);

    internal DesktopScreen.Layout? Screen { get; init; }

    // Ask only the selected window to paint its client area. Never fall back to
    // screen coordinates, which could include an unrelated window on top.
    public static WindowFrame Capture(DesktopTarget target)
    {
        var bounds = target.Frame;
        if (bounds.IsEmpty || !GetClientRect(target.Handle, out var box) ||
            box.Right is < 64 or > 8192 || box.Bottom is < 64 or > 8192 ||
            box.Right * box.Bottom > 24000000) throw new InvalidOperationException();
        var dc = CreateCompatibleDC(0);
        if (dc == 0) throw new InvalidOperationException();
        var bmp = CreateBitmap(box.Right, box.Bottom, 1, 32, 0);
        nint old = 0;
        try
        {
            if (bmp == 0 || (old = SelectObject(dc, bmp)) == 0 || !target.Visible ||
                !PrintWindow(target.Handle, dc, 3) || bounds != target.Frame)
                throw new InvalidOperationException();
            return Encode(bmp, bounds);
        }
        finally
        {
            if (old != 0) SelectObject(dc, old);
            if (bmp != 0) DeleteObject(bmp);
            DeleteDC(dc);
        }
    }

    internal static WindowFrame Encode(nint bitmap, Rect bounds, DesktopScreen.Layout? screen = null)
    {
        var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        var opaque = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        var scale = Math.Min(1, Math.Min(1280d / source.PixelWidth, 900d / source.PixelHeight));
        // For dense desktops only, allow a second, smaller pass instead of
        // silently dropping a busy scene or sending an over-budget frame.
        for (int pass = 0; pass < (screen == null ? 1 : 2); pass++, scale *= .5)
        {
            var resized = new TransformedBitmap(opaque, new ScaleTransform(scale, scale));
            // Small labels and digits can be lost in an early JPEG pass,
            // especially when the selected transport also encodes VP8.
            foreach (var quality in new[] { 88, 74, 55, 36 })
            {
                using var bytes = new MemoryStream();
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(BitmapFrame.Create(resized));
                encoder.Save(bytes);
                if (bytes.Length > 194560) continue;
                bytes.Position = 0;
                var preview = BitmapFrame.Create(bytes, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                preview.Freeze();
                return new WindowFrame(bytes.ToArray(), preview, bounds) { Screen = screen };
            }
        }
        throw new InvalidDataException("Image too large");
    }
}
