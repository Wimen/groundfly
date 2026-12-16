using System.Runtime.InteropServices;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

// Only fixed navigation and formatting gestures can be produced here.
// Text is assigned through ValuePattern, never emitted as keystrokes.
internal static class WindowNavigation
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { public int X, Y; }

    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint handle, ref Point point);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint handle, out Box box);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);

    // INPUT has a union whose largest member is MOUSEINPUT. This layout is
    // specific to the published 64-bit Windows build and only uses KEYBDINPUT.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Code;
        [FieldOffset(12)] public uint Flags;
    }

    public static System.Windows.Rect Mark(nint hwnd, ImagePoint point)
    {
        var origin = new Point();
        if (!GetClientRect(hwnd, out var box) || box.Right < 40 || box.Bottom < 40 ||
            !ClientToScreen(hwnd, ref origin) || point.X is < 0 or > 1000 || point.Y is < 0 or > 1000)
            throw new InvalidOperationException();
        var x = Math.Clamp(box.Right * point.X / 1000d, 17, box.Right - 17);
        var y = Math.Clamp(box.Bottom * point.Y / 1000d, 17, box.Bottom - 17);
        return new System.Windows.Rect(origin.X + x - 17, origin.Y + y - 17, 34, 34);
    }

    public static Applied Navigate(DesktopTarget target, DesktopMatch match, nint bar, DesktopDispatch.Ticket dispatch)
    {
        var ct = dispatch.Token;
        var key = match.Command.Action == DesktopAction.Scroll
            ? match.Command.Value == "up" ? "pageup" : "pagedown" : match.Command.Value;
        if (!DesktopCommand.AllowedKey(key) || !Environment.Is64BitProcess) throw new InvalidOperationException();
        ct.ThrowIfCancellationRequested();
        var before = LastInputTick();
        uint? sent = null;
        if (before == null || GetForegroundWindow() != bar || target.Frame != match.Frame ||
            !InputSurface.Available(target.Handle) || !SetForegroundWindow(target.Handle))
            throw new InvalidOperationException();
        try
        {
            // Foreground transfer between queues can complete asynchronously.
            for (var i = 0; i < 12 && GetForegroundWindow() != target.Handle; i++)
            {
                var current = GetForegroundWindow();
                if (current != bar && current != 0 && current != target.Handle) throw new InvalidOperationException();
                if (ct.WaitHandle.WaitOne(20)) ct.ThrowIfCancellationRequested();
            }
            var receipt = Deliver(key, dispatch, static k => GetAsyncKeyState(k) < 0,
                () => target.Frame == match.Frame && InputSurface.Available(target.Handle) &&
                    GetForegroundWindow() == target.Handle && LastInputTick() == before,
                static inputs => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()));
            // Let the selected app consume a complete gesture before returning focus.
            if (!receipt.CanReview) return receipt;
            sent = LastInputTick();
            ct.WaitHandle.WaitOne(140);
            return receipt with { GestureTick = sent };
        }
        finally
        {
            if (bar != target.Handle && sent is { } tick) ReturnFocus(target,match,bar,tick,ct);
        }
    }

    // A user can resume typing in the very same application while Windows
    // consumes the gesture. Foreground ownership alone is insufficient.
    internal static bool ReturnFocus(DesktopTarget target, DesktopMatch match, nint bar, uint tick, CancellationToken ct) =>
        !ct.IsCancellationRequested && LastInputTick() == tick && GetForegroundWindow() == target.Handle &&
        InputSurface.Available(target.Handle) && InputSurface.Available(bar) && ControlScope.Read(target) == match.Scope &&
        GetForegroundWindow() == target.Handle && LastInputTick() == tick && !ct.IsCancellationRequested &&
        SetForegroundWindow(bar);

    internal static Applied Deliver(string key, DesktopDispatch.Ticket dispatch, Func<int, bool> held,
        Func<bool> stillTarget, Func<Input[], uint> send)
    {
        var code = key switch
        {
            "tab" or "shift+tab" => 0x09, "pageup" => 0x21, "pagedown" => 0x22, "end" => 0x23,
            "home" => 0x24, "left" => 0x25, "up" => 0x26, "right" => 0x27, "down" => 0x28,
            "ctrl+f" => 0x46, "ctrl+z" => 0x5a, "ctrl+b" => 0x42, "ctrl+i" => 0x49,
            _ => throw new InvalidOperationException()
        };
        int modifier = key.StartsWith("ctrl+") ? 0x11 : key.StartsWith("shift+") ? 0x10 : 0;
        static Input Stroke(int vk, bool release = false) => new()
        {
            Type = 1, Code = (ushort)vk, Flags = (release ? 2u : 0u) | (vk is >= 0x21 and <= 0x28 ? 1u : 0u)
        };
        Input[] sequence = modifier == 0 ? [Stroke(code), Stroke(code, true)]
            : [Stroke(modifier), Stroke(code), Stroke(code, true), Stroke(modifier, true)];

        Applied Warning() => new(Outcome.Unverified,
            $"已停止后续操作。请核对按键状态，{key.ToUpperInvariant()} 可能未完全松开。");

        // A held primary key belongs to the user just as much as a modifier.
        if (new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c, code }.Any(held) || !stillTarget())
            throw new InvalidOperationException();
        dispatch.Claim();
        uint accepted;
        try { accepted = send(sequence); }
        catch (Exception) { return Warning(); } // Unknown count. Never guess which keys to release.
        if (accepted > sequence.Length) return Warning();
        if (accepted == sequence.Length)
            return new(Outcome.Unverified, "按键已发送，请核对结果") { CanReview = true };
        if (accepted == 0)
            return new(Outcome.Unverified, "系统未接收按键。后续操作已停止，不会自动重试。");

        // Only the accepted prefix can have changed key state. Unwind its
        // unpaired downs even if the request was cancelled during SendInput.
        var releases = new Stack<Input>();
        foreach (var stroke in sequence.AsSpan(0, (int)accepted))
        {
            if ((stroke.Flags & 2) == 0) releases.Push(stroke with { Flags = stroke.Flags | 2 });
            else if (!releases.TryPop(out var down) || down.Code != stroke.Code) return Warning();
        }

        // Each up gets exactly one attempt. A blocked primary-key release
        // must not prevent us from attempting to release the modifier.
        bool failed = false;
        while (releases.TryPop(out var release))
        {
            try { if (send([release]) != 1) failed = true; }
            catch (Exception) { failed = true; }
        }
        if (failed) return Warning();
        return new(Outcome.Unverified, "按键未完整发送，后续操作已停止。请核对窗口，不会自动重试。");
    }
}
