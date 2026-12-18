using System.IO;
using Groundfly.Core;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Groundfly.Windows;

internal sealed record WindowFrame(byte[] Jpeg, BitmapSource Preview, Rect Bounds)
{
    [DllImport("user32.dll")] static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateBitmap(int width, int height, uint planes, uint bits, nint data);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);

    internal DesktopScreen.Layout? Screen { get; init; }
    // Bounds identifies the outer window. The pixels in a client capture
    // start at Scope.Client.TopLeft, even when the JPEG has been scaled.
    internal ControlScope? Scope { get; init; }

    internal bool Matches(ControlScope scope) =>
        Screen == null && Scope == scope && Bounds == scope.Frame;

    internal bool SameSource(WindowFrame other)
    {
        if (Bounds != other.Bounds) return false;
        if (Screen is { } layout)
            return Scope == null && other.Scope == null && Bounds == layout.Bounds && layout.SameAs(other.Screen);
        return Scope is { } scope && other.Matches(scope);
    }

    internal bool IsClientCurrent(DesktopTarget target)
    {
        if (Screen != null || Scope is not { } scope || target.Background || target.Handle != scope.Handle ||
            target.Pid != scope.Pid || target.Desktop != scope.Desktop) return false;
        try { return Matches(ControlScope.Read(target)); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    // Ask only the selected window to paint its client area. Never fall back to
    // screen coordinates, which could include an unrelated window on top.
    public static WindowFrame Capture(DesktopTarget target) =>
        ReadClient(target, (bmp,scope) => Encode(bmp,scope.Frame) with { Scope = scope });

    // Local geometric checks need native pixels, before JPEG encoding or resizing.
    // The caller only receives the derived result, never handles to a live frame.
    internal static T ReadPixels<T>(DesktopTarget target, Func<byte[],int,int,T> inspect) =>
        ReadClient(target, (bmp,_) => ReadPixels(bmp,inspect));

    static T ReadPixels<T>(nint bmp, Func<byte[],int,int,T> inspect)
    {
        var source = Imaging.CreateBitmapSourceFromHBitmap(bmp,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        var bgra = new FormatConvertedBitmap(source,PixelFormats.Bgr32,null,0);
        int stride = checked(4*bgra.PixelWidth);
        var pixels = System.Buffers.ArrayPool<byte>.Shared.Rent(checked(stride*bgra.PixelHeight));
        try
        {
            bgra.CopyPixels(pixels, stride, 0);
            return inspect(pixels,bgra.PixelWidth,bgra.PixelHeight);
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(pixels,clearArray:true); }
    }

    static T ReadClient<T>(DesktopTarget target, Func<nint,ControlScope,T> inspect)
    {
        var scope = ControlScope.Read(target);
        int width = (int)scope.Client.Width, height = (int)scope.Client.Height;
        if (width is < 64 or > 8192 || height is < 64 or > 8192 ||
            width * height > 24000000) throw new InvalidOperationException();
        var dc = CreateCompatibleDC(0);
        if (dc == 0) throw new InvalidOperationException();
        var bmp = CreateBitmap(width, height, 1, 32, 0);
        nint old = 0;
        try
        {
            if (bmp == 0 || (old = SelectObject(dc, bmp)) == 0 || !target.Visible ||
                !PrintWindow(target.Handle, dc, 3) || scope != ControlScope.Read(target))
                throw new InvalidOperationException();
            return inspect(bmp, scope);
        }
        finally
        {
            if (old != 0) SelectObject(dc, old);
            if (bmp != 0) DeleteObject(bmp);
            DeleteDC(dc);
        }
    }

    internal static QwenPixels Video(nint bitmap,Func<BitmapSource,BitmapSource>? compose)
    {
        var source=Imaging.CreateBitmapSourceFromHBitmap(bitmap,0,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
        return Video(source,compose);
    }

    internal static QwenPixels Video(BitmapSource source,Func<BitmapSource,BitmapSource>? compose=null)
    {
        // Make every alpha byte opaque before crossing the shared boundary.
        // Pad bits in a source DIB must not become data or visual changes.
        BitmapSource view=new FormatConvertedBitmap(source,PixelFormats.Bgr24,null,0);
        if (compose!=null) view=compose(view);
        double scale=Math.Min(1,Math.Min(1280d/view.PixelWidth,900d/view.PixelHeight));
        if (scale<1) view=new TransformedBitmap(view,new ScaleTransform(scale,scale));
        var packed=new FormatConvertedBitmap(view,PixelFormats.Bgra32,null,0);
        int width=packed.PixelWidth,height=packed.PixelHeight;
        var bytes=GC.AllocateUninitializedArray<byte>(checked(width*height*4));
        packed.CopyPixels(bytes,width*4,0);
        return new(bytes,width,height);
    }

    internal static WindowFrame Encode(nint bitmap, Rect bounds, DesktopScreen.Layout? screen = null,
        Func<BitmapSource,BitmapSource>? compose = null)
    {
        var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        BitmapSource opaque = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        if (compose != null) opaque = compose(opaque);
        var jpeg=EncodeJpeg(opaque,screen!=null);
        using var bytes=new MemoryStream(jpeg,false);
        var preview = BitmapFrame.Create(bytes, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        preview.Freeze();
        return new WindowFrame(jpeg, preview, bounds) { Screen = screen };
    }

    // Reuse the opaque buffer accepted by the video sender. Do not capture
    // another window or substitute a local PrintWindow comparison image.
    internal static byte[] PublishedJpeg(QwenVideoFrame video)
    {
        if (video.Pixels==null) return video.Jpeg.ToArray();
        if (video.Pixels is not { Valid:true } raw || !video.Jpeg.IsEmpty) throw new InvalidDataException();
        var source=BitmapSource.Create(raw.Width,raw.Height,96,96,PixelFormats.Bgr32,null,
            raw.Bgrx.ToArray(),raw.Width*4);
        return EncodeJpeg(new FormatConvertedBitmap(source,PixelFormats.Bgr24,null,0),true);
    }

    static byte[] EncodeJpeg(BitmapSource opaque,bool shrink)
    {
        var scale = Math.Min(1, Math.Min(1280d / opaque.PixelWidth, 900d / opaque.PixelHeight));
        // For dense desktops only, allow a second, smaller pass instead of
        // silently dropping a busy scene or sending an over-budget frame.
        for (int pass = 0; pass < (shrink ? 2 : 1); pass++, scale *= .5)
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
                return bytes.ToArray();
            }
        }
        throw new InvalidDataException("Image too large");
    }
}
