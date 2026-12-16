using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    internal event Action<Exception>? StepFailed;
    // Every step resolves a new target. A subsequent user command, microphone
    // onset or focus loss invalidates outstanding confirmations and previews.
    internal async Task<Outcome> ExecutePlanAsync(DesktopPlan plan, bool allowSimple, CancellationToken ct,
        Action<DesktopMatch>? preview = null, Action<Applied>? applied = null)
    {
        if (plan.Steps.Count is < 1 or > DesktopPlan.Limit) return Outcome.Rejected;
        InterruptPlan();
        int ticket = version;
        var frame = target.Frame;
        bool touched = false, verified = true;
        string? explanation = null;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (ticket != version) throw new OperationCanceledException();
            if (!OwnsFocus() || frame.IsEmpty || frame != target.Frame) throw new InvalidOperationException();
        }
        try
        {
            // Resolve the entire read-only scene before drawing any of it. A
            // stale or missing target invalidates all numbers in the guide.
            if (plan.IsGuide)
            {
                var marks = new List<DesktopMatch>();
                foreach (var point in plan.Steps.Where(s => s.Action == DesktopAction.Point))
                {
                    Check();
                    var match = await LocateAsync(point, ct);
                    Check();
                    if (!match.ReadOnly || match.Frame != frame || marks.Any(m => m.Bounds == match.Bounds))
                        throw new InvalidOperationException("Guide targets must be distinct");
                    marks.Add(match);
                }
                ShowGuide(marks, plan.Steps.LastOrDefault(s => s.Action == DesktopAction.Explain)?.Value);
                foreach (var mark in marks) preview?.Invoke(mark);
                return Outcome.Pointed;
            }
            for (int i = 0; i < plan.Steps.Count; i++)
            {
                Check();
                var step = plan.Steps[i];
                var prefix = plan.Steps.Count > 1 ? $"{i + 1}/{plan.Steps.Count}    " : "";
                if (step.Action == DesktopAction.Explain)
                {
                    explanation = step.Value;
                    Hint.Text = explanation;
                    continue;
                }
                Clear();
                Hint.Text = prefix + "正在找目标…";
                DesktopMatch match;
                bool mismatch = false;
                try { match = await LocateAsync(step, ct); }
                catch (InvalidOperationException) when (step.Action == DesktopAction.Fill && step.Target != null)
                {
                    // A verbatim label is preferred. An alternative can only be
                    // offered for explicit review if there is one blank editor.
                    Check();
                    match = await LocateAsync(step with { Target = null }, ct);
                    mismatch = true;
                }
                Check();
                if (match.AlreadySet)
                {
                    touched = true;
                    Hint.Text = prefix + "已是所需状态，无需切换。";
                    continue;
                }
                var automatic = !mismatch && allowSimple && verified && match.CanRunWithConsent;
                if (automatic && WindowNavigation.GetCursorPos(out var cursor)) guard = cursor;
                else automatic = false;
                ShowMatch(match, prefix, manual: !automatic);
                preview?.Invoke(match);
                if (match.ReadOnly)
                {
                    Hint.Text = "已标出位置，没有点击。";
                    if (plan.Steps.Skip(i + 1).Any(s => s.Action != DesktopAction.Explain))
                        await Task.Delay(PreviewMs + 450, ct);
                    continue;
                }
                if (automatic)
                {
                    Hint.Text = "即将执行，移动鼠标或按 Esc 可停止。";
                    await Task.Delay(PreviewMs, ct);
                }
                else
                {
                    Hint.Text = EntryPanel.Visibility == Visibility.Collapsed ? "正在预览，尚未写入。" :
                        mismatch ? $"未找到「{step.Target}」。蓝框标出唯一的空白输入框，请核对后确认。" :
                        "请核对本步操作与蓝框。修改指令或按 Esc 可以取消。";
                    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    approval = gate;
                    await gate.Task.WaitAsync(ct);
                    if (approval == gate) approval = null;
                }
                Check();
                var result = await CommitAsync(match, ct);
                touched = true;
                applied?.Invoke(result);
                if (result.Outcome != Outcome.Done) verified = false;
                // A completed edit remains verified if its provider took focus.
                // Only subsequent steps require a still-active session.
                if (i + 1 < plan.Steps.Count) Check();
                if (ticket == version) Hint.Text = prefix + result.Message;
                if (i + 1 < plan.Steps.Count) await Task.Delay(240, ct);
            }
            if (explanation != null) Hint.Text = explanation;
            return !touched ? Outcome.Pointed : verified ? Outcome.Done : Outcome.Unverified;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || ticket != version)
        {
            if (ticket == version) InterruptPlan();
            return Outcome.Stopped;
        }
        catch (Exception failure)
        {
            StepFailed?.Invoke(failure);
            if (ticket == version)
            {
                InterruptPlan();
                Hint.Text = "窗口或控件已变化，或找不到唯一目标。已停止后续操作，请核对结果。";
            }
            return touched ? Outcome.Unverified : Outcome.Rejected;
        }
    }
}
