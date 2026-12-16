using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

// A readback proves the input value. A search result may still belong to
// the previous query. Stable geometry or a new caption alone cannot prove
// that a suggestion in the old list has been replaced.
internal sealed class ResultGate(ControlScope scope, int[][] earlier)
{
    DesktopMatch? ready;
    internal sealed class Unchanged : InvalidOperationException;

    internal static bool Search(string? label)
    {
        if (string.IsNullOrEmpty(label) || label.Length > 160) return false;
        return new[] { "搜索", "检索", "查找", "查询", "筛选", "search", "lookup", "filter" }
            .Any(word => label.Contains(word,StringComparison.OrdinalIgnoreCase));
    }

    internal static bool NeedsUpdate(DesktopMatch field, DesktopCommand? next)
    {
        if (field.Method is not (Mechanism.Fill or Mechanism.StandardEdit) ||
            next is not { Action:DesktopAction.Click }) return false;
        var name = next.Value.Trim();
        // Pressing an explicit search/submit button initiates the query.
        // It is not a suggestion from an asynchronously updating list.
        if (new[] { "搜索", "查询", "查找", "检索", "筛选", "确定", "提交", "search", "go", "find", "filter", "submit" }
            .Contains(name,StringComparer.OrdinalIgnoreCase)) return false;
        return field.SearchInput || Search(field.Command.Target) ||
            new[] { "候选", "建议", "联想", "搜索结果", "查询结果", "suggestion", "search result" }
            .Any(word => name.Contains(word,StringComparison.OrdinalIgnoreCase));
    }

    internal static async Task<ResultGate> BeforeAsync(DesktopTarget app, DesktopMatch field,
        DesktopCommand next, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1600);
        var token = timeout.Token;
        ResultGate Inspect()
        {
            if (field.Scope is not { } scope || scope != ControlScope.Read(app)) throw new Unchanged();
            var root = AutomationElement.FromHandle(app.Handle);
            if (root.Current.ProcessId != app.Pid || root.Current.IsPassword) throw new Unchanged();
            // Retain identities only. Count disabled and hidden old matches too.
            // A reused row is intentionally inconclusive, even after a redraw.
            var candidates = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty,next.Value,PropertyConditionFlags.IgnoreCase));
            if (candidates.Count > 80) throw new Unchanged();
            var ids = new List<int[]>();
            foreach (AutomationElement node in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (node.Current.ProcessId != app.Pid || node.Current.IsPassword) continue;
                var id = node.GetRuntimeId();
                if (id.Length == 0) throw new Unchanged();
                ids.Add(id);
            }
            if (ControlScope.Read(app) != scope) throw new Unchanged();
            return new(scope, ids.ToArray());
        }
        try { return await Task.Run(Inspect,token).WaitAsync(token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new Unchanged(); }
    }

    internal bool Changed(DesktopMatch candidate) => candidate.Scope == scope &&
        candidate.Method is Mechanism.Invoke or Mechanism.Select or Mechanism.Expand &&
        candidate.Id.Length > 0 && !earlier.Any(id => id.SequenceEqual(candidate.Id));

    internal void Bind(DesktopMatch candidate)
    {
        if (!Changed(candidate)) throw new Unchanged();
        ready = candidate;
    }

    internal void Verify(DesktopMatch match)
    {
        if (ready == null || !Changed(match) || !match.Id.SequenceEqual(ready.Id) ||
            match.Command != ready.Command || match.Method != ready.Method || match.Bounds != ready.Bounds)
            throw new Unchanged();
    }
}
