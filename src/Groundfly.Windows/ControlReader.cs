using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Condition = System.Windows.Automation.Condition;

namespace Groundfly.Windows;

// Walk one authorized UIA root. Raw-view navigation lets a password or a
// separate top-level HWND prune its entire branch, including non-control nodes.
internal static class ControlReader
{
    internal const int NodeLimit = 768;
    const int DepthLimit = 24;
    // Optional, async-flow-local test probe. No labels, handles or coordinates.
    internal static readonly AsyncLocal<Action<string>?> Diagnostics = new();
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint flags);

    static bool Named(ControlType type) =>
        type == ControlType.Button || type == ControlType.CheckBox || type == ControlType.ComboBox ||
        type == ControlType.Edit || type == ControlType.Group || type == ControlType.Hyperlink ||
        type == ControlType.ListItem || type == ControlType.MenuItem || type == ControlType.RadioButton ||
        type == ControlType.SplitButton || type == ControlType.TabItem || type == ControlType.TreeItem ||
        type == ControlType.Image || type == ControlType.HeaderItem;

    // A button and its template text form one highlight target. Descending
    // into each button costs a provider round trip and duplicates obstacles.
    // Containers such as split buttons, menus and list items still expand.
    static readonly ControlType[] Leaves = [
        ControlType.Edit, ControlType.Text, ControlType.Image, ControlType.Thumb, ControlType.TitleBar,
        ControlType.Button, ControlType.CheckBox, ControlType.RadioButton, ControlType.Hyperlink
    ];

    // Above an explicitly requested popup, traverse potential containers and
    // dialog roots only. UIA can filter ordinary background buttons in-process.
    // Once inside a popup, enumerate the whole layer, including duplicates.
    static readonly Condition PopupBranches = new OrCondition(
        new PropertyCondition(AutomationElement.IsDialogProperty,true),
        new NotCondition(new OrCondition(Leaves.Select(role =>
            (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty,role)).ToArray())));

    static CacheRequest Properties()
    {
        var request = new CacheRequest { TreeScope = TreeScope.Element, TreeFilter = Condition.TrueCondition };
        request.Add(AutomationElement.ProcessIdProperty);
        request.Add(AutomationElement.RuntimeIdProperty);
        request.Add(AutomationElement.NativeWindowHandleProperty);
        request.Add(AutomationElement.ControlTypeProperty);
        request.Add(AutomationElement.IsPasswordProperty);
        request.Add(AutomationElement.HasKeyboardFocusProperty);
        request.Add(AutomationElement.IsEnabledProperty);
        request.Add(AutomationElement.IsOffscreenProperty);
        request.Add(AutomationElement.IsDialogProperty);
        request.Add(AutomationElement.BoundingRectangleProperty);
        return request;
    }

    internal static ControlSnapshot Read(DesktopTarget target, bool labels, CancellationToken ct, string? point = null,
        IReadOnlyList<string>? requested = null, bool popupOnly = false)
    {
        ct.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        var scope = ControlScope.Read(target);
        if (labels) ChromiumAccessibility.Prepare(target,scope,ct);
        var request = Properties();
        AutomationElement root;
        using (request.Activate()) root = AutomationElement.FromHandle(scope.Handle);
        if (root.Cached.ProcessId != scope.Pid || root.Cached.IsPassword)
            throw new InvalidOperationException("Control root changed");
        var walker = TreeWalker.RawViewWalker;
        var rows = new List<LocalControl>();
        var branches = new Queue<(AutomationElement Root, string Parent, string? Layer, bool Enabled, int Depth, ControlType Role)>();
        var seen = new HashSet<string>();
        string? incomplete = null;
        int widest = 0;
        // Only the popup search uses a filtered batch. Count potential
        // containers without fetching names, bounding boxes or values.
        var ids = new CacheRequest { TreeScope = TreeScope.Element, TreeFilter = Condition.TrueCondition,
            AutomationElementMode = AutomationElementMode.None };
        ids.Add(AutomationElement.RuntimeIdProperty);
        int visited = 0;
        Point? focus = null;
        string? focusLayer = null;
        bool Continue()
        {
            ct.ThrowIfCancellationRequested();
            if (clock.ElapsedMilliseconds < (labels ? 1550 : 290)) return true;
            incomplete ??= "deadline";
            return false;
        }

        // A raw, one-level cache cannot cross an unchecked password container.
        // Do not include Name in this request. Only validated controls below
        // may supply an accessible label, and no value/text pattern is used.
        IEnumerable<AutomationElement> Children(AutomationElement parent, ControlType role, bool popupAncestors)
        {
            // FindAll cannot return a bounded prefix. On a flattened WPF
            // grid even counting the direct children can consume the whole
            // time budget. Stream raw siblings immediately so early labels
            // and rectangles survive an incomplete scan. Only use a filtered
            // batch to skip background leaves above an explicitly named popup.
            bool stream = !popupAncestors || role == ControlType.List || role == ControlType.Tree ||
                role == ControlType.Table || role == ControlType.DataGrid || role == ControlType.Document ||
                NodeLimit - visited < 64;
            AutomationElementCollection? batch = null;
            if (!stream)
            {
                try
                {
                    // Do not splice a previously visited prefix into a new
                    // provider result. All rows come from a single traversal.
                    int remaining = NodeLimit - visited;
                    int count;
                    using (ids.Activate()) count = parent.FindAll(TreeScope.Children, PopupBranches).Count;
                    widest = Math.Max(widest, count);
                    if (count > remaining)
                    {
                        // Never spend the whole deadline caching properties
                        // for a set we cannot use. Stream a bounded prefix.
                        incomplete ??= "sibling-limit";
                    }
                    else if (count > 0 && Continue())
                    {
                        using (request.Activate()) batch = parent.FindAll(TreeScope.Children, PopupBranches);
                        if (batch.Count != count) incomplete ??= "changed-layer";
                    }
                    else yield break;
                }
                catch (Exception ex) when (ex is NotSupportedException or COMException)
                {
                    incomplete ??= "provider";
                }
                if (!Continue()) yield break;
                if (batch != null)
                {
                    foreach (AutomationElement item in batch)
                    {
                        if (visited >= NodeLimit) { incomplete ??= "node-limit"; yield break; }
                        if (!Continue()) yield break;
                        yield return item;
                    }
                    yield break;
                }
            }
            for (var item = walker.GetFirstChild(parent, request); item != null;
                item = walker.GetNextSibling(item, request))
            {
                yield return item;
                if (visited >= NodeLimit) { incomplete ??= "node-limit"; yield break; }
                if (!Continue()) yield break;
            }
        }

        void Scan(AutomationElement parent, string container, string? layer, bool enabled, int depth, ControlType parentRole)
        {
            if (depth >= DepthLimit) { incomplete ??= "depth-limit"; return; }
            foreach (var item in Children(parent, parentRole, popupOnly && layer == null))
            {
                if (!Continue() || visited >= NodeLimit) { incomplete ??= "node-limit"; return; }
                visited++;
                var info = item.Cached;
                if (info.IsPassword || info.IsOffscreen || info.ProcessId != scope.Pid) continue;
                var hwnd = (nint)info.NativeWindowHandle;
                if (hwnd != 0 && hwnd != scope.Handle && GetAncestor(hwnd, 2) != scope.Handle) continue;
                var id = item.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) as int[] ?? item.GetRuntimeId();
                if (id.Length == 0) { incomplete ??= "no-id"; continue; }
                var key = string.Join(',', id);
                if (!seen.Add(key)) { incomplete ??= "duplicate-id"; continue; }
                var role = info.ControlType;
                var bounds = info.BoundingRectangle;
                bool visible = !bounds.IsEmpty && bounds.Width >= 3 && bounds.Height >= 3 && scope.Frame.Contains(bounds);
                bool popup = visible && (role == ControlType.Menu || role == ControlType.Window ||
                    item.GetCachedPropertyValue(AutomationElement.IsDialogProperty) is true);
                var active = popup ? key : layer;
                var available = enabled && info.IsEnabled;
                if (visible && info.HasKeyboardFocus)
                {
                    focus = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                    focusLayer = active;
                }
                if (visible && (!popupOnly || active != null) && (Named(role) || role == ControlType.Text))
                {
                    // Read only accessible labels after checking the branch.
                    // Never request edit values or document text.
                    string? name = null;
                    if (labels && available && role != ControlType.Text &&
                        item.Current.Name?.Trim() is { Length: > 0 and <= 80 } label && !label.Any(char.IsControl) &&
                        (point == null || point.StartsWith(label, StringComparison.OrdinalIgnoreCase)) &&
                        (requested == null || requested.Any(x => x.StartsWith(label,StringComparison.OrdinalIgnoreCase))))
                        name = label;
                    rows.Add(new(id, container, active, role, name, bounds, available));
                }
                if (!popup && Leaves.Contains(role)) continue;
                // Visit a visible inline popup immediately. Other branches use
                // breadth-first traversal so one deep list cannot monopolize a scan.
                if (popup) Scan(item, key, active, available, depth + 1, role);
                else branches.Enqueue((item, key, active, available, depth + 1, role));
                if (!Continue() || visited >= NodeLimit) { incomplete ??= "node-limit"; return; }
            }
        }

        branches.Enqueue((root, string.Join(',', root.GetRuntimeId()), null, root.Cached.IsEnabled, 0, root.Cached.ControlType));
        try
        {
            while (visited < NodeLimit && branches.TryDequeue(out var branch) && Continue())
                Scan(branch.Root, branch.Parent, branch.Layer, branch.Enabled, branch.Depth, branch.Role);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException)
        {
            // Usable vocabulary and geometry survive a provider invalidation.
            // A partial scan can never supply a positional reference.
            incomplete ??= "invalidated";
        }
        ct.ThrowIfCancellationRequested();
        if (scope != ControlScope.Read(target)) throw new InvalidOperationException("Control scope changed");
        Continue(); // The last provider call may itself have crossed the deadline.
        var result = new ControlSnapshot(scope, rows, labels && incomplete == null && branches.Count == 0,
            visited, clock.Elapsed, focus, focusLayer);
        Diagnostics.Value?.Invoke($"UIA popupOnly={popupOnly} visited={visited} widest={widest} labels={result.Names.Length} " +
            $"obstacles={result.Obstacles.Length} elapsed={clock.ElapsedMilliseconds}ms " +
            $"complete={result.Complete} stop={incomplete ?? (result.Complete ? "none" : "projection")}");
        return result;
    }
}
