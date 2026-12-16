using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Groundfly.Capture.Probe;

// There is deliberately no handle, process or desktop selector. Both paths
// bind to this exact in-process window and reject a changed geometry.
sealed class Fixture : Window
{
    [StructLayout(LayoutKind.Sequential)]
    struct Box
    {
        public int Left, Top, Right, Bottom;
        public readonly Rect Bounds => new(Left, Top, Right - Left, Bottom - Top);
    }
    [StructLayout(LayoutKind.Sequential)] struct XY { public int X, Y; }
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint hwnd, out Box rect);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Box rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref XY point);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(XY point);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Box box, int size);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateBitmap(int width, int height, uint planes, uint bits, nint data);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);

    public readonly Digits Panel = new();
    int revision;

    public Fixture()
    {
        Title = "Groundfly capture probe";
        Content = Panel;
        Width = 640; Height = 390;
        Left = SystemParameters.WorkArea.Left + 32;
        Top = SystemParameters.WorkArea.Top + 32;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        LocationChanged += (_, _) => revision++;
        SizeChanged += (_, _) => revision++;
        DpiChanged += (_, _) => revision++;
    }

    public nint Handle
    {
        get
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (!IsVisible || WindowState != WindowState.Normal || hwnd == 0 ||
                GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid != Environment.ProcessId)
                throw new InvalidOperationException("Fixture unavailable");
            return hwnd;
        }
    }

    public Layout Current()
    {
        var hwnd = Handle;
        XY p = new();
        var dpi = GetDpiForWindow(hwnd);
        if (!GetClientRect(hwnd, out var client) || !GetWindowRect(hwnd, out var window) ||
            !ClientToScreen(hwnd, ref p) || dpi == 0 || client.Right is < 200 or > 4096 ||
            client.Bottom is < 140 or > 3072 || DwmGetWindowAttribute(hwnd, 9, out var visible, Marshal.SizeOf<Box>()) < 0)
            throw new InvalidOperationException("Cannot establish fixture bounds");
        return new(new Rect(p.X, p.Y, client.Right, client.Bottom), window.Bounds, visible.Bounds, dpi, revision);
    }

    public bool CoveredBy(Window cover)
    {
        var client = Current().Client;
        var center = new XY { X = (int)(client.X + client.Width / 2), Y = (int)(client.Y + client.Height / 2) };
        return WindowFromPoint(center) == new WindowInteropHelper(cover).Handle;
    }

    public Task<byte[]> Print(Layout layout, CancellationToken ct)
    {
        var hwnd = Handle;
        return Task.Run(() =>
        {
            var dc = CreateCompatibleDC(0);
            var bitmap = CreateBitmap(layout.Width, layout.Height, 1, 32, 0);
            nint prior = 0;
            try
            {
                if (dc == 0 || bitmap == 0 || (prior = SelectObject(dc, bitmap)) == 0 ||
                    GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid != Environment.ProcessId ||
                    !PrintWindow(hwnd, dc, 3)) throw new InvalidOperationException("PrintWindow failed");
                var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var bytes = new byte[layout.Width * layout.Height * 4];
                new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0).CopyPixels(bytes, layout.Width * 4, 0);
                return bytes;
            }
            finally
            {
                if (prior != 0) SelectObject(dc, prior);
                if (bitmap != 0) DeleteObject(bitmap);
                if (dc != 0) DeleteDC(dc);
            }
        }, ct).WaitAsync(ct);
    }
}

readonly record struct Layout(Rect Client, Rect Window, Rect Visible, uint Dpi, int Revision)
{
    public int Width => (int)Client.Width;
    public int Height => (int)Client.Height;

    public byte[] Crop(byte[] bgra, int width, int height)
    {
        var size = new Size(width, height);
        if (Client.Size == size) return bgra;
        var source = Visible.Size == size ? Visible : Window.Size == size ? Window : Rect.Empty;
        if (!source.Contains(Client)) throw new InvalidOperationException("Unrecognized WGC frame bounds");
        int x = (int)(Client.X - source.X), y = (int)(Client.Y - source.Y);
        var result = new byte[Width * Height * 4];
        for (int i = 0; i < Height; i++)
            Buffer.BlockCopy(bgra, ((y + i) * width + x) * 4, result, i * Width * 4, Width * 4);
        return result;
    }
}
