// Compiled only for the isolated install test. Capture the two installer
// windows with PrintWindow, never the desktop or the app's settings.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class GroundflyWizardProbe
{
    [StructLayout(LayoutKind.Sequential)]
    struct Box { public int Left, Top, Right, Bottom; }
    delegate bool Callback(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback visit, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr root, Callback visit, IntPtr state);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Box box);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

    static string Text(IntPtr window, bool className)
    {
        var buffer = new StringBuilder(128);
        if (className) GetClassName(window, buffer, buffer.Capacity);
        else GetWindowText(window, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    static bool Owned(IntPtr window, int owner)
    {
        int pid;
        return GetWindowThreadProcessId(window, out pid) != 0 && pid == owner && IsWindowVisible(window) && IsWindowEnabled(window);
    }

    // GetTempPath can be a short 8.3 path. Check parentage instead of
    // comparing a temporary directory string with a module path.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry
    {
        public uint Size, Usage;
        public int Pid;
        public IntPtr Heap;
        public int Module, Threads, Parent, Priority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Image;
    }
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool Process32First(IntPtr snap, ref Entry entry);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] static extern bool Process32Next(IntPtr snap, ref Entry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    static bool Child(int parent, int pid)
    {
        var entry = new Entry { Size=(uint)Marshal.SizeOf(typeof(Entry)) };
        var snap = CreateToolhelp32Snapshot(2, 0);
        if (snap == new IntPtr(-1)) return false;
        try
        {
            if (Process32First(snap,ref entry))
                do { if (entry.Pid == pid) return entry.Parent == parent; } while (Process32Next(snap,ref entry));
            return false;
        }
        finally { CloseHandle(snap); }
    }

    static string observed="no matching window";
    static IntPtr FindWizard(Process launch, out int owner)
    {
        IntPtr result = IntPtr.Zero;
        int id = 0;
        // Inno Setup's loader uses a temporary child as
        // the owner of TWizardForm. The runner started with no other setup.
        EnumWindows(delegate(IntPtr w, IntPtr data) {
            int pid;
            if (!IsWindowVisible(w) || Text(w,true)!="TWizardForm" || GetWindowThreadProcessId(w, out pid)==0 ||
                (pid!=launch.Id && !Child(launch.Id,pid))) return true;
            using (var child = Process.GetProcessById(pid))
            {
                var name = Text(w,true);
                bool product = Text(w,false).Contains("Groundfly");
                observed = name + ", product=" + product + ", child=" + (pid != launch.Id);
                if (child.StartTime < launch.StartTime || !product) return true;
                result = w;
                id = pid;
                return false;
            }
        }, IntPtr.Zero);
        owner = id;
        return result;
    }

    static void Capture(IntPtr window, string path)
    {
        Box b;
        if (!GetWindowRect(window, out b) || b.Right-b.Left < 300 || b.Bottom-b.Top < 200 ||
            b.Right-b.Left > 2200 || b.Bottom-b.Top > 1800) throw new InvalidOperationException("Unexpected wizard size.");
        using (var bitmap = new Bitmap(b.Right-b.Left, b.Bottom-b.Top, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(bitmap))
            {
                IntPtr dc = g.GetHdc();
                try { if (!PrintWindow(window, dc, 2)) throw new InvalidOperationException("No installer image."); }
                finally { g.ReleaseHdc(dc); }
            }
            bitmap.Save(path, ImageFormat.Png);
        }
    }

    static void Advance(Process launch, IntPtr wizard, int owner, string title, string image)
    {
        var timer = Stopwatch.StartNew();
        while (!launch.HasExited && timer.ElapsedMilliseconds < 35000)
        {
            Thread.Sleep(120);
            if (!Owned(wizard, owner)) continue;
            IntPtr button = IntPtr.Zero;
            EnumChildWindows(wizard, delegate(IntPtr w, IntPtr data) {
                if (Owned(w, owner) && Text(w, true) == "TNewButton" && Text(w, false).StartsWith(title, StringComparison.Ordinal))
                    button = w;
                return true;
            }, IntPtr.Zero);
            if (button == IntPtr.Zero) continue;
            Thread.Sleep(450);
            Capture(wizard, image);
            if (!Owned(wizard,owner) || !Owned(button,owner) || !Text(button,false).StartsWith(title, StringComparison.Ordinal))
                throw new InvalidOperationException("The selected page changed.");
            if (!PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception(); // BM_CLICK
            return;
        }
        throw new TimeoutException("Missing button for " + Path.GetFileName(image) + ", " + observed);
    }

    public static void Complete(Process launch, string folder)
    {
        var timer = Stopwatch.StartNew();
        while (!launch.HasExited && timer.ElapsedMilliseconds < 14000)
        {
            Thread.Sleep(125);
            int owner;
            IntPtr w = FindWizard(launch, out owner);
            if (w == IntPtr.Zero) continue;
            Directory.CreateDirectory(folder);
            Advance(launch, w, owner, "\u5b89\u88c5", Path.Combine(folder, "install.png"));
            Advance(launch, w, owner, "\u5b8c\u6210", Path.Combine(folder, "finish.png"));
            if (!launch.WaitForExit(10000) || launch.ExitCode != 0) throw new InvalidOperationException("Unexpected setup exit.");
            return;
        }
        throw new TimeoutException("The Chinese Groundfly installation window did not appear, " + observed);
    }
}
