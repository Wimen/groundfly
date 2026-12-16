using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Windows;

// Test executable only. Record the synthetic appointment window with its
// actual click-through overlays on a disposable, offline GitHub runner.
// Never capture a desktop in the app, local tests or the provider workflow.
sealed class DayRecorder(DesktopTarget day, int home)
{
    readonly Stopwatch elapsed = Stopwatch.StartNew();
    [DllImport("user32.dll")] static extern bool GetClientRect(nint handle, out Native.Box box);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint handle, ref WindowNavigation.Point point);
    [DllImport("user32.dll")] static extern nint GetWindow(nint h, uint order);
    [DllImport("user32.dll")] static extern nint GetDC(nint h);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dc, int u, int v, int w, int h, nint src, int x, int y, uint mode);

    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo
    {
        public uint Size, Flags;
        public nint Handle;
        public WindowNavigation.Point Position;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct IconInfo
    {
        public int IsIcon, HotX, HotY;
        public nint Mask, Color;
    }
    [DllImport("user32.dll")] static extern bool GetIconInfo(nint cursor, out IconInfo icon);
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height,
        uint step, nint brush, uint flags);

    internal bool Clear(Rect crop)
    {
        if (!day.Visible || !day.Frame.Contains(crop)) return false;
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out int owner);
        if (owner != day.Pid && owner != home) return false;
        nint current = day.Handle;
        for (var i = 0; i < 128; i++)
        {
            current = GetWindow(current, 3); // GW_HWNDPREV
            if (current == 0) return true;
            if (!Native.IsWindowVisible(current) || Native.IsIconic(current)) continue;
            Native.GetWindowThreadProcessId(current, out int pid);
            if (pid != home && pid != day.Pid &&
                (!Native.GetWindowRect(current, out var box) || crop.IntersectsWith(box.Rect))) return false;
        }
        return false;
    }

    public void Snapshot()
    {
        if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") != "Windows validation") return;
        var top = new WindowNavigation.Point();
        if (!GetClientRect(day.Handle, out var box) || !ClientToScreen(day.Handle, ref top) ||
            box.Right is < 500 or > 2000 || box.Bottom is < 400 or > 1400) return;
        var crop = new Rect(top.X, top.Y, box.Right, box.Bottom);
        if (!Clear(crop)) return;
        Save(top, box, () => Clear(crop), "tour", elapsed);
    }

    internal static bool Allowed => Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted" &&
        Environment.GetEnvironmentVariable("GITHUB_WORKFLOW") == "Windows validation" &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MOSS_API_KEY")) &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DASHSCOPE_API_KEY"));

    internal static void Save(WindowNavigation.Point top, Native.Box box, Func<bool> clean, string folder,
        Stopwatch elapsed, RecordingFrames? frames = null)
    {
        if (!Allowed || !clean()) return;
        var screen = GetDC(0);
        if (screen == 0) return;
        var dc = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, box.Right, box.Bottom);
        nint old = 0;
        try
        {
            if (dc == 0 || bmp == 0 || (old = SelectObject(dc, bmp)) == 0) return;
            if (!BitBlt(dc, 0, 0, box.Right, box.Bottom, screen, top.X, top.Y, 0x40CC0020)) return;
            long stamp = elapsed.ElapsedMilliseconds;
            if (!clean()) return;
            if (folder is "desktop" or "spoken-tour" or "board")
            {
                // BitBlt omits the hardware pointer. Include the Windows cursor
                // at its live screen position, as in a normal screen recorder.
                var cursor = new CursorInfo { Size = (uint)Marshal.SizeOf<CursorInfo>() };
                if (GetCursorInfo(ref cursor) && cursor.Flags == 1 && GetIconInfo(cursor.Handle, out var icon))
                {
                    // The cursor position is the hot spot, not its top-left.
                    try { DrawIconEx(dc,cursor.Position.X-top.X-icon.HotX,cursor.Position.Y-top.Y-icon.HotY,
                        cursor.Handle,0,0,0,0,3); }
                    finally
                    {
                        if (icon.Mask != 0) DeleteObject(icon.Mask);
                        if (icon.Color != 0) DeleteObject(icon.Color);
                    }
                }
            }
            var source = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (frames != null)
            {
                source.Freeze();
                frames.TryAdd(stamp, source);
                return;
            }
            var rgb = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rgb));
            Directory.CreateDirectory($"artifacts/smoke/{folder}");
            using var f = File.Create($"artifacts/smoke/{folder}/{elapsed.ElapsedMilliseconds:D6}.png");
            encoder.Save(f);
        }
        finally
        {
            if (old != 0) SelectObject(dc, old);
            if (bmp != 0) DeleteObject(bmp);
            if (dc != 0) DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }
}
