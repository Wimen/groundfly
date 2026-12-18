using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using Groundfly.Core;

namespace Groundfly.Windows;

// A desktop share is a distinct source. Never reach it through a failed
// client-area capture. Coordinates throughout this class are physical pixels.
internal static class DesktopScreen
{
    const int MaxDisplays = 32;
    const int VirtualLeft = 76, VirtualTop = 77, VirtualWidth = 78, VirtualHeight = 79, MonitorCount = 80;
    const uint ExcludeFromCapture = 0x11, Blackness = 0x00000042, SrcCopyWithLayers = 0x40CC0020;

    delegate bool Visit(nint monitor, nint dc, ref Native.Box rect, nint state);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, Visit visit, nint state);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW")]
    static extern bool InputState(nint desktop, int index, out int active, int length, out int needed);
    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern bool DesktopName(nint desktop, int index, StringBuilder name, int length, out int needed);
    [DllImport("user32.dll")] static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] static extern bool PatBlt(nint dc, int x, int y, int width, int height, uint mode);
    [DllImport("gdi32.dll")] static extern bool BitBlt(nint dc, int x, int y, int width, int height,
        nint source, int left, int top, uint mode);

    internal sealed class Layout
    {
        readonly (nint Id, Rect Area)[] displays;
        internal Rect Bounds { get; }
        internal int Count => displays.Length;
        internal DisplayMap.Box[] Panels => displays.Select(d => new DisplayMap.Box(
            (int)d.Area.X, (int)d.Area.Y, (int)d.Area.Width, (int)d.Area.Height)).ToArray();

        internal Layout(Rect bounds, params (nint Id, Rect Area)[] monitors)
        {
            // Bound the allocation before asking GDI for a screen-sized bitmap.
            // Two 4K panels or an 8K panel fit the full 32-bit surface budget.
            static bool Sane(Rect area) => area.Left is >= -16384 and <= 16384 && area.Top is >= -16384 and <= 16384 &&
                area.Width is >= 64 and <= 16384 && area.Height is >= 64 and <= 16384 &&
                area.Left == (int)area.Left && area.Top == (int)area.Top &&
                area.Width == (int)area.Width && area.Height == (int)area.Height;
            if (!Sane(bounds) || bounds.Width * bounds.Height > 33_554_432 ||
                monitors.Length is < 1 or > MaxDisplays || !monitors.Any(m => m.Area.TopLeft == new Point()))
                throw new InvalidOperationException("Unsupported desktop size");
            var union = Rect.Empty;
            var ids = new HashSet<nint>();
            foreach (var (id, area) in monitors)
            {
                if (id == 0 || !ids.Add(id) || !Sane(area)) throw new InvalidOperationException("Invalid display");
                union.Union(area);
            }
            if (union != bounds) throw new InvalidOperationException("Desktop changed");
            Bounds = bounds;
            displays = monitors.OrderBy(m => m.Id).ToArray();
        }

        // Monitor handles can change across reboots. Reuse a desktop grant
        // only for the same arrangement of physical screen rectangles.
        internal string VoiceScope => string.Join("|", displays
            .Select(d => d.Area.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Order(StringComparer.Ordinal));

        internal bool SameAs(Layout? other) => other != null && Bounds == other.Bounds &&
            displays.SequenceEqual(other.displays);

        internal Rect Mark(ImagePoint point)
        {
            if (point.X is < 0 or > 1000 || point.Y is < 0 or > 1000) throw new InvalidOperationException();
            var center = new Point(
                Bounds.Left + Math.Clamp(Bounds.Width * point.X / 1000, 17, Bounds.Width - 17),
                Bounds.Top + Math.Clamp(Bounds.Height * point.Y / 1000, 17, Bounds.Height - 17));
            if (!displays.Any(m => m.Area.Contains(center))) throw new InvalidOperationException("No screen at point");
            return new Rect(center.X - 17, center.Y - 17, 34, 34);
        }

        internal void Copy(nint source, nint destination)
        {
            // Leave gaps in L-shaped layouts black. Never read pixels outside
            // visible monitors or include an uninitialized area of the bitmap.
            if (!PatBlt(destination, 0, 0, (int)Bounds.Width, (int)Bounds.Height, Blackness))
                throw new InvalidOperationException();
            foreach (var (_, area) in displays)
                if (!BitBlt(destination, (int)(area.Left - Bounds.Left), (int)(area.Top - Bounds.Top),
                    (int)area.Width, (int)area.Height, source, (int)area.Left, (int)area.Top, SrcCopyWithLayers))
                    throw new InvalidOperationException("Screen not available");
        }
    }

    [DllImport("wtsapi32.dll", EntryPoint="WTSQuerySessionInformationW")]
    static extern bool ReadSession(nint server, uint id, int kind, out nint data, out int size);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(nint data);

    // A locally running process can survive an RDP disconnect. UOI_IO and
    // WTSActive are independent checks. Neither grants input to a secure desktop.
    internal static bool CanInteract()
    {
        if (!Active() || !ReadSession(0, uint.MaxValue, 8, out var state, out int size)) return false;
        try { return state != 0 && size >= sizeof(int) && Marshal.ReadInt32(state) == 0; }
        finally { if (state != 0) WTSFreeMemory(state); }
    }

    static bool Active()
    {
        // Query our existing desktop, never open or switch to a lock or UAC
        // desktop. UOI_IO is false when this desktop no longer receives input.
        var desktop = GetThreadDesktop(GetCurrentThreadId());
        var name = new StringBuilder(32);
        return desktop != 0 && InputState(desktop, 6, out int active, sizeof(int), out _) && active != 0 &&
            DesktopName(desktop, 2, name, name.Capacity * 2, out _) &&
            string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
    }

    internal static Layout? Current()
    {
        if (!CanInteract()) return null;
        int count = GetSystemMetrics(MonitorCount), width = GetSystemMetrics(VirtualWidth), height = GetSystemMetrics(VirtualHeight);
        if (count is < 1 or > MaxDisplays || width < 64 || height < 64) return null;
        var bounds = new Rect(GetSystemMetrics(VirtualLeft), GetSystemMetrics(VirtualTop), width, height);
        var monitors = new List<(nint, Rect)>(count);
        bool Collect(nint id, nint dc, ref Native.Box box, nint state)
        {
            if (monitors.Count == count || box.Right <= box.Left || box.Bottom <= box.Top) return false;
            monitors.Add((id, new Rect(box.Left, box.Top, (double)box.Right - box.Left, (double)box.Bottom - box.Top)));
            return true;
        }
        if (!EnumDisplayMonitors(0, 0, Collect, 0) || monitors.Count != count) return null;
        try { return new Layout(bounds, monitors.ToArray()); }
        catch (InvalidOperationException) { return null; }
    }

    internal static Rect Bounds => Current()?.Bounds ?? Rect.Empty;
    internal static int Count => Current()?.Count ?? 0;
    internal static bool IsCurrent(WindowFrame approved) => approved.Screen?.SameAs(Current()) == true;
    internal static Rect Mark(ImagePoint normalized) => (Current() ?? throw new InvalidOperationException()).Mark(normalized);

    // Called on the UI thread after the overlay has its top-level HWND.
    internal static bool Exclude(Window overlay)
    {
        var hwnd = new WindowInteropHelper(overlay).Handle;
        return hwnd != 0 && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) &&
            SetWindowDisplayAffinity(hwnd, ExcludeFromCapture);
    }

    internal static WindowFrame Capture() => CaptureLayout(Current() ?? throw new InvalidOperationException());

    internal static WindowFrame Capture(Layout approved)
    {
        if (!approved.SameAs(Current())) throw new InvalidOperationException("Desktop changed");
        return CaptureLayout(approved);
    }

    internal static WindowFrame Capture(WindowFrame approved, Func<BitmapSource,BitmapSource>? compose = null)
    {
        if (!IsCurrent(approved)) throw new InvalidOperationException("Desktop changed");
        return CaptureLayout(approved.Screen!, compose);
    }

    [DllImport("gdi32.dll")] static extern uint GetPixel(nint dc, int x, int y);

    // The native EDIT caret blinks even in a blank, untouched document.
    // Accept only a solid black caret bounded by flat white on both sides.
    // Any text, color, read failure or incomplete strip keeps the original.
    internal static bool PlainCaret(int width, int height, Func<int,int,uint> pixel)
    {
        if (width is < 1 or > 3 || height is < 6 or > 64) return false;
        for (int y = 0; y < height; y++)
        {
            if (pixel(-1,y) != 0xffffff || pixel(width,y) != 0xffffff) return false;
            for (int x = 0; x < width; x++)
                if (pixel(x,y) != 0) return false;
        }
        return true;
    }

    static void SuppressBlink(nint copy, Rect bounds, ClassicEdit.Blink caret)
    {
        int x = caret.X - (int)bounds.Left, y = caret.Y - (int)bounds.Top;
        if (x <= 0 || y < 0 || x + caret.Width >= bounds.Width || y + caret.Height > bounds.Height ||
            !PlainCaret(caret.Width,caret.Height,(dx,dy)=>GetPixel(copy,x+dx,y+dy))) return;
        // WHITENESS affects only the detached capture bitmap, before JPEG
        // scaling. Keep exact frame equality everywhere else.
        if (!PatBlt(copy,x,y,caret.Width,caret.Height,0x00ff0062))
            throw new InvalidOperationException("Could not prepare the desktop image");
    }

    static WindowFrame CaptureLayout(Layout layout, Func<BitmapSource,BitmapSource>? compose = null) => ReadDesktop(layout,(bitmap,bounds)=>
    {
        var frame=WindowFrame.Encode(bitmap,bounds,layout,compose);
        if (!IsCurrent(frame)) throw new InvalidOperationException("Desktop changed");
        return frame;
    });

    internal static QwenPixels CaptureVideo(WindowFrame approved,Func<BitmapSource,BitmapSource>? compose=null)
    {
        if (!IsCurrent(approved)) throw new InvalidOperationException("Desktop changed");
        var pixels=ReadDesktop(approved.Screen!,(bitmap,_)=>WindowFrame.Video(bitmap,compose));
        if (!IsCurrent(approved)) throw new InvalidOperationException("Desktop changed");
        return pixels;
    }

    static T ReadDesktop<T>(Layout layout,Func<nint,Rect,T> read)
    {
        var screen = GetDC(0);
        if (screen == 0) throw new InvalidOperationException();
        nint dc = 0, bitmap = 0, prior = 0;
        try
        {
            var bounds = layout.Bounds;
            dc = CreateCompatibleDC(screen);
            bitmap = CreateCompatibleBitmap(screen, (int)bounds.Width, (int)bounds.Height);
            if (dc == 0 || bitmap == 0 || (prior = SelectObject(dc, bitmap)) == 0 || !CanInteract())
                throw new InvalidOperationException();
            var blink = ClassicEdit.VisibleBlink();
            layout.Copy(screen, dc);
            if (blink is { } caret && ClassicEdit.VisibleBlink() == caret)
                SuppressBlink(dc,bounds,caret);
            if (!layout.SameAs(Current())) throw new InvalidOperationException("Desktop changed");
            return read(bitmap,bounds);
        }
        finally
        {
            if (prior != 0) SelectObject(dc, prior);
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }
}
