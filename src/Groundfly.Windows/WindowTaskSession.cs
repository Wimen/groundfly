using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

// A tab or document can change while the client pixels, HWND and controls
// stay identical. Never upload or log the caption or its process-local hash.
internal readonly record struct WindowTaskStamp(long Revision, int? Title);

public partial class DesktopBar
{
    bool windowTaskActive;

    WindowTaskStamp TaskStamp() => new(dispatch.ScreenRevision, WindowCatalog.TitleStamp(target));

    // Task frames always come from PrintWindow, even when the bar was opened
    // from the desktop dock. Never substitute a scaled virtual-desktop capture.
    internal sealed class WindowStepGuard(WindowFrame observed, IReadOnlyList<DesktopMatch> earlier, WindowTaskStamp stamp)
    {
        internal static bool Same(WindowFrame left, WindowFrame right) =>
            left.Scope != null && left.Screen == null && left.SameSource(right) &&
            left.Jpeg.AsSpan().SequenceEqual(right.Jpeg);

        internal DesktopMatch Bind(DesktopMatch match)
        {
            if (match.Scope is not { } scope || !observed.Matches(scope) ||
                !scope.Client.Contains(match.Bounds) || match.Id.Length == 0 ||
                match.Method is not (Mechanism.Fill or Mechanism.StandardEdit or Mechanism.Toggle or
                    Mechanism.Select or Mechanism.Expand or Mechanism.Invoke or Mechanism.Scroll))
                throw new LocalMiss("未能在共享的窗口内确认控件，分步任务已停止。");
            if (earlier.Any(prior => prior.Id.SequenceEqual(match.Id)))
                throw new LocalMiss("这个控件已经操作过，已停止重复操作。");
            // The next suggestion was unknown before the edit. We cannot prove
            // that a row did not belong to the previous query.
            if (earlier.Any(prior => ResultGate.NeedsUpdate(prior, match.Command)))
                throw new LocalMiss("无法核对候选项是否来自刚才的输入，请手动选择。");
            return match with { TaskStamp = stamp };
        }

        internal void CheckApproval(WindowFrame current)
        {
            if (!Same(observed, current))
                throw new LocalMiss("确认时窗口画面已变化，已撤下这一步。");
        }
    }

    // This path always requires a new client-only preview. A remembered
    // desktop voice grant must never authorize a typed task or more images.
    async Task ShareWindowTaskAsync(string goal, DesktopTarget selected, CloudProfile profile, CancellationTokenSource source)
    {
        var ct = source.Token;
        var stamp = TaskStamp();
        var frame = await Task.Run(() => WindowFrame.Capture(selected), ct).WaitAsync(ct);
        bool Current() => request == source && !ct.IsCancellationRequested && IsVisible && IsActive &&
            selected == target && stamp == TaskStamp() && frame.IsClientCurrent(selected);
        source.CancelAfter(Timeout.InfiniteTimeSpan);
        if (!Current() || Review(frame, profile, ShareMode.Steps, Permission.Ask, Current) == null || !Current())
        {
            if (request == source) Cancel("共享已取消或窗口已变化");
            return;
        }

        source.CancelAfter(TimeSpan.FromSeconds(WindowTask.Seconds));
        sharedUntil = Environment.TickCount64 + WindowTask.Seconds * 1000;
        sharedMode = "分步处理 · 仅此窗口 · 麦克风关闭";
        using var session = new ProviderSession(profile);
        await using var planner = session.StartWindowTask(ct);
        await RunWindowTaskAsync(goal, frame, planner.ProposeAsync, planner.Token);
    }

    internal async Task<WindowTask.Report> RunWindowTaskAsync(string goal, WindowFrame approved,
        Func<WindowTask.Turn, byte[], Action, CancellationToken, Task<WindowTask.Step?>> propose,
        CancellationToken ct)
    {
        var selected = target;
        var stamp = TaskStamp();
        var verified = new List<DesktopMatch>();
        WindowFrame? observed = null;

        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (target != selected || !OwnsFocus() || stamp != TaskStamp() || !approved.IsClientCurrent(selected) ||
                !InputSurface.Available(selected.Handle) || dispatch.Busy)
                throw new LocalMiss("原窗口已变化或不在前台，分步任务已停止。");
        }

        async Task<byte[]> Observe(CancellationToken token)
        {
            Check();
            ShowPhase("查看窗口", working:true);
            ShareStatus.Text = $"窗口 {verified.Count + 1}/{WindowTask.MaxImages}";
            reviewStatus = $" · 已核对 {verified.Count} 步";
            if (observed == null)
            {
                // A consent dialog can stay open while the application changes.
                if (!WindowStepGuard.Same(approved, await ReviewFrame(Check, token)))
                    throw new LocalMiss("预览期间窗口已变化，请重新查看后再开始。");
                observed = approved;
                return approved.Jpeg;
            }

            // Wait for the checked change to paint, then require two matching
            // local reads. Nothing from this settling period goes on the wire.
            WindowFrame? last = null;
            for (var i = 0; i < 10; i++)
            {
                await Task.Delay(i == 0 ? 140 : 100, token);
                var current = await ReviewFrame(Check, token);
                if (last != null && WindowStepGuard.Same(last, current) && !WindowStepGuard.Same(observed, current))
                {
                    observed = current;
                    return current.Jpeg;
                }
                last = current;
            }
            if (last != null && WindowStepGuard.Same(observed, last)) return last.Jpeg;
            throw new LocalMiss("窗口画面仍在变化，分步任务已停止。");
        }

        async Task<WindowTask.Step?> Propose(WindowTask.Turn turn, byte[] image, CancellationToken token)
        {
            void Active()
            {
                token.ThrowIfCancellationRequested();
                Check();
            }
            Active();
            ShowPhase("思考中", working:true);
            var step = await propose(turn, image, Active, token);
            Active();
            if (step != null && !WindowStepGuard.Same(observed!, await ReviewFrame(Active, token)))
                throw new LocalMiss("等待回复时窗口画面已变化，已丢弃这条提议。");
            return step;
        }

        async Task<Outcome> ApplyStep(DesktopCommand command, CancellationToken token)
        {
            Check();
            DesktopMatch? pendingStep = null;
            bool receipt = false;
            var outcome = await ExecutePlanAsync(new([command]), false, token,
                preview: match => pendingStep = match,
                applied: result => receipt = result.Outcome == Outcome.Done,
                windowTask: new WindowStepGuard(observed!, verified, stamp));
            // An already satisfied checkbox also returns Done in the ordinary
            // executor. It is not a fresh receipt and cannot advance this task.
            if (outcome != Outcome.Done || !receipt || pendingStep == null) return Outcome.Unverified;
            // A verified write advances our revision. A new title still
            // needs fresh consent before another image can leave this PC.
            stamp = stamp with { Revision = dispatch.ScreenRevision };
            verified.Add(pendingStep);
            VerifiedSteps.Items.Add(pendingStep.Label);
            TaskHistory.Visibility = Visibility.Visible;
            return Outcome.Done;
        }

        windowTaskActive = true;
        ShowSession("准备中", ShareMode.Steps);
        Waveform.Visibility = Visibility.Collapsed;
        Pulse();
        WindowTask.Report report;
        try { report = await WindowTask.RunAsync(goal, Observe, Propose, ApplyStep, ct); }
        finally
        {
            windowTaskActive = false;
            TaskHistory.Visibility = Visibility.Collapsed;
            VerifiedSteps.Items.Clear();
            Waveform.ClearValue(VisibilityProperty);
        }
        ct.ThrowIfCancellationRequested();
        string progress = report.Verified == 0 ? "" : $"已核对 {report.Verified} 步。";
        Hint.Text = progress + (report.Reason switch
        {
            WindowTask.Stop.Finished => report.Verified == 0 ? "模型没有提出操作，请核对窗口。" : "分步已结束，请核对结果。",
            WindowTask.Stop.Blocked => "模型无法继续，请核对当前窗口。",
            WindowTask.Stop.Duplicate => "已停止重复操作。",
            WindowTask.Stop.Unchanged => "画面未更新，已停止。",
            WindowTask.Stop.Limit => "已达到操作上限，请核对结果。",
            WindowTask.Stop.NotVerified => Hint.Text,
            _ => "未收到有效的单步提议，已停止。"
        });
        return report;
    }
}
