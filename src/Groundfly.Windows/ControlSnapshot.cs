using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

// A client area can move within the same outer bounds. Neither a recycled
// HWND nor a different window of the same process owns an earlier mark.
internal readonly record struct ControlScope(nint Handle, int Pid, long ProcessStart, bool Desktop,
    Rect Frame, Rect Client, uint Dpi)
{
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint handle, ref WindowNavigation.Point point);
    [DllImport("user32.dll")] static extern bool GetClientRect(nint handle, out Native.Box box);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint handle);

    internal static ControlScope Read(DesktopTarget target)
    {
        var handle = target.Handle;
        var frame = target.Frame;
        var origin = new WindowNavigation.Point();
        var dpi = GetDpiForWindow(handle);
        if (target.Background || frame.IsEmpty || dpi == 0 || !GetClientRect(handle, out var box) ||
            box.Right < 1 || box.Bottom < 1 || !ClientToScreen(handle, ref origin))
            throw new InvalidOperationException("No application client area");
        using var process = Process.GetProcessById(target.Pid);
        var client = new Rect(origin.X, origin.Y, box.Right, box.Bottom);
        return new(handle, target.Pid, process.StartTime.ToFileTimeUtc(), target.Desktop, frame, client, dpi);
    }
}

internal sealed record ControlReference(ControlScope Scope, string Parent, string? Popup, ControlType Role, string Name,
    int Rank, int Total);

internal sealed record LocalControl(int[] Id, string Parent, string? Popup, ControlType Role, string? Name,
    Rect Bounds, bool Enabled);

// Local UIA metadata only. The projections are independent of each other
// and of the complete set needed for positional references.
internal sealed class ControlSnapshot
{
    internal const int TableLimit = 320, NameLimit = 128, ObstacleLimit = 96;
    static long version;
    internal long Version { get; } = Interlocked.Increment(ref version);
    internal ControlScope Scope { get; }
    internal bool Complete { get; }
    internal int Visited { get; }
    internal TimeSpan Elapsed { get; }
    internal string[] Names { get; }
    internal Rect[] Obstacles { get; }
    readonly LocalControl[] rows;
    readonly string? focusLayer;

    internal ControlSnapshot(ControlScope scope, IReadOnlyList<LocalControl> controls, bool complete, int visited,
        TimeSpan elapsed, Point? focus, string? focusLayer)
    {
        Scope = scope;
        Visited = visited;
        Elapsed = elapsed;
        this.focusLayer = focusLayer;
        int Priority(LocalControl c)
        {
            if (c.Popup != null) return c.Popup == focusLayer ? 0 : 1;
            if (focus is Point p && (Center(c.Bounds) - p).Length <= 150 * scope.Dpi / 96d) return 2;
            return c.Enabled && c.Role != ControlType.Text && c.Role != ControlType.Group ? 3 : 4;
        }
        var ordered = controls.OrderBy(Priority).ThenBy(c => c.Bounds.Top).ThenBy(c => c.Bounds.Left).ToArray();
        // Passive text may be useful for label avoidance but never consumes a
        // slot for a named target. The geometry-only path reads no names.
        Obstacles = ordered.Select(c => c.Bounds)
            .Where(b => b.Width * b.Height < scope.Frame.Width * scope.Frame.Height * .16)
            .Distinct().Take(ObstacleLimit).ToArray();
        rows = ordered.Where(c => c.Enabled && c.Name != null).Take(TableLimit + 1).ToArray();
        Complete = complete && rows.Length <= TableLimit;
        if (rows.Length > TableLimit) rows = rows[..TableLimit];
        Names = rows.Select(c => c.Name!).Where(n => n.Length is >= 2 and <= 64)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(NameLimit).ToArray();
    }

    internal bool IsCurrent(DesktopTarget target)
    {
        if (target.Background || target.Handle != Scope.Handle || target.Pid != Scope.Pid || target.Desktop != Scope.Desktop)
            return false;
        try { return Scope == ControlScope.Read(target); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    static Point Center(Rect rect) => new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);

    // A passive observation must never infer ordering, choose among duplicate
    // labels, or read an underlying control while a popup has ownership.
    internal LocalControl[] ObservationRows()
    {
        if (!Complete || rows.Any(c => c.Popup != null)) return [];
        return rows.Where(c => (c.Role == ControlType.Button || c.Role == ControlType.CheckBox) &&
            c.Id.Length != 0 && !c.Bounds.IsEmpty && Scope.Client.Contains(c.Bounds) &&
            DesktopCommand.Literal(c.Name,64) && !c.Name!.Contains('「') && !c.Name.Contains('」') &&
            rows.Count(r => string.Equals(c.Name,r.Name,StringComparison.OrdinalIgnoreCase)) == 1).ToArray();
    }

    LocalControl[] Named(string label, bool popupOnly)
    {
        if (!Complete) throw new InvalidOperationException("Incomplete control set");
        var matches = rows.Where(c => string.Equals(c.Name, label, StringComparison.OrdinalIgnoreCase)).ToArray();
        var layers = matches.Select(c => c.Popup).Where(p => p != null).Distinct().ToArray();
        if (layers.Length == 0) return popupOnly ? [] : matches;
        var popup = layers.Length == 1 ? layers[0] : focusLayer;
        if (popup == null || !layers.Contains(popup)) throw new InvalidOperationException("Ambiguous popup");
        return matches.Where(c => c.Popup == popup).ToArray();
    }

    // No priority or provider enumeration tie-break can resolve overlapping
    // controls. Number distinct rows top-to-bottom and columns left-to-right.
    static LocalControl[] ReadOrder(LocalControl[] matches)
    {
        var sorted = matches.OrderBy(c => c.Bounds.Top).ToArray();
        for (int start = 0; start < sorted.Length;)
        {
            var row = sorted[start].Bounds;
            int end = start + 1;
            double bottom = row.Bottom;
            while (end < sorted.Length && sorted[end].Bounds.Top < bottom)
            {
                var next = sorted[end].Bounds;
                if (Math.Abs(Center(row).Y - Center(next).Y) > Math.Min(row.Height, next.Height) / 4)
                    throw new InvalidOperationException("Unclear row order");
                bottom = Math.Max(bottom, next.Bottom);
                end++;
            }
            Array.Sort(sorted, start, end - start, Comparer<LocalControl>.Create((a,b) => a.Bounds.Left.CompareTo(b.Bounds.Left)));
            for (int i = start + 1; i < end; i++)
                if (sorted[i].Bounds.Left < sorted[i-1].Bounds.Right)
                    throw new InvalidOperationException("Overlapping controls");
            start = end;
        }
        return sorted;
    }

    DesktopMatch Mark(LocalControl[] matches, int index, DesktopCommand point)
    {
        if (point.Action != DesktopAction.Point || index < 0 || index >= matches.Length)
            throw new InvalidOperationException("No such visible control");
        var row = matches[index];
        return new DesktopMatch(point, Scope.Frame, row.Bounds, row.Id, Mechanism.Highlight,
            IsCheckbox: row.Role == ControlType.CheckBox)
        {
            Origin = new(Scope, row.Parent, row.Popup, row.Role, row.Name!, index + 1, matches.Length)
        };
    }

    internal DesktopMatch Ordinal(DesktopCommand point, int index, bool popupOnly) =>
        Mark(ReadOrder(Named(point.Value, popupOnly)), index - 1, point);

    LocalControl[] Verify(DesktopMatch previous, bool popupOnly)
    {
        if (!previous.ReadOnly || previous.Command.Action != DesktopAction.Point ||
            previous.Origin is not { } origin || origin.Scope != Scope || previous.Frame != Scope.Frame)
            throw new InvalidOperationException("No current read-only reference");
        var matches = ReadOrder(Named(previous.Command.Value, popupOnly));
        var fresh = Mark(matches, origin.Rank - 1, previous.Command);
        if (origin != fresh.Origin || previous.Bounds != fresh.Bounds || !previous.Id.SequenceEqual(fresh.Id))
            throw new InvalidOperationException("Marked control changed");
        return matches;
    }

    internal bool Revalidate(DesktopMatch previous, bool popupOnly)
    {
        try { _ = Verify(previous, popupOnly); return true; }
        catch (InvalidOperationException) { return false; }
    }

    internal DesktopMatch Adjacent(DesktopMatch previous, bool above, bool popupOnly)
    {
        var matches = Verify(previous, popupOnly);
        var anchor = Center(previous.Bounds);
        var neighbors = matches.Select((c, index) => (index, d: (above ? -1 : 1) * (Center(c.Bounds).Y - anchor.Y)))
            .Where(n => n.d > 0 && (above ? matches[n.index].Bounds.Bottom <= previous.Bounds.Top :
                matches[n.index].Bounds.Top >= previous.Bounds.Bottom)).OrderBy(n => n.d).ToArray();
        if (neighbors.Length == 0 || neighbors.Length > 1 && neighbors[1].d - neighbors[0].d < 1)
            throw new InvalidOperationException("No unambiguous vertical neighbor");
        return Mark(matches, neighbors[0].index, previous.Command with { Point = null });
    }

    internal DesktopMatch[] Points(DesktopCommand command)
    {
        var matches = Named(command.Value, false);
        if (matches.Length == 0)
        {
            foreach (var suffix in new[] { "输入框", "复选框", "文本框", "编辑框", "按钮", "一栏", "选项", "框", "栏" })
            {
                if (!command.Value.EndsWith(suffix, StringComparison.Ordinal) || command.Value.Length - suffix.Length < 2)
                    continue;
                var shorter = command.Value[..^suffix.Length].TrimEnd();
                matches = Named(shorter, false);
                if (matches.Length == 0) continue;
                command = command with { Value = shorter };
                break;
            }
        }
        var ordered = ReadOrder(matches);
        return ordered.Select((_, i) => Mark(ordered, i, command)).ToArray();
    }
}
