using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Windows;

static class InputSurfaceTests
{
    [DllImport("user32.dll")] static extern bool EnableWindow(nint hwnd, bool enable);

    static void Check(bool condition, string step)
    {
        if (!condition) throw new InvalidOperationException($"Window input failed at {step}");
    }

    // Use the live user32 window state at the dispatch boundary. The last
    // dependency is a counter, so no key events ever reach the desktop.
    static async Task Boundary(nint hwnd, bool expected)
    {
        var dispatch = new DesktopDispatch();
        int sends = 0;
        Applied? receipt = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            receipt = await dispatch.RunAsync(ticket => WindowNavigation.Deliver("tab", ticket,
                _ => false, () => InputSurface.Available(hwnd), batch =>
                {
                    sends++;
                    return (uint)batch.Length;
                }), timeout.Token);
        }
        catch (InvalidOperationException) when (!expected) { }
        Check(!dispatch.Busy && (expected ? sends == 1 && receipt is { CanReview: true }
            : sends == 0 && receipt == null), "check availability before claiming input");
    }

    internal static async Task Run(Window owner)
    {
        var hwnd = new WindowInteropHelper(owner).Handle;
        Check(Native.GetWindowThreadProcessId(hwnd, out int pid) != 0 && pid == Environment.ProcessId &&
            InputSurface.Available(hwnd) && !InputSurface.Available(0), "visible test owner");
        var tool = new Window { Owner = owner, Width = 220, Height = 140, ShowInTaskbar = false, ShowActivated = false };
        tool.Show();
        var palette = new WindowInteropHelper(tool).Handle;
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(InputSurface.Available(hwnd) && InputSurface.Available(palette), "modeless palette");
            var tip = new ToolTip { PlacementTarget = tool, Content = "Fixture", IsOpen = true };
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(tip.IsOpen && InputSurface.Available(palette), "tooltip leaves owner usable");
            }
            finally { tip.IsOpen = false; }

            EnableWindow(palette, false);
            try { await Boundary(palette, false); }
            finally { EnableWindow(palette, true); }
            tool.WindowState = WindowState.Minimized;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(Native.IsIconic(palette) && !InputSurface.Available(palette), "minimized palette");
            tool.WindowState = WindowState.Normal;
            tool.Hide();
            Check(!InputSurface.Available(palette), "hidden palette");
            tool.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Boundary(palette, true);
        }
        finally { tool.Close(); }
        Check(!InputSurface.Available(palette), "closed handle");

        // Closing and reopening the dialog must be observed immediately.
        // The enabled modal is a different HWND, never a replacement target.
        for (int round = 0; round < 2; round++)
        {
            var dialog = new Window { Owner = owner, Width = 240, Height = 160, ShowInTaskbar = false };
            var probe = owner.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var modal = new WindowInteropHelper(dialog).Handle;
                    Check(!InputSurface.Available(hwnd, out bool blocked) && blocked &&
                        modal != hwnd && InputSurface.Available(modal), "disabled owner with enabled popup");
                    await Boundary(hwnd, false);
                }
                finally { dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            dialog.ShowDialog();
            await probe.Task.Unwrap();
            await Boundary(hwnd, true);
        }
        Console.WriteLine("PASS / modal owner blocked before input, reopening, hidden windows and modeless tools");
    }
}
