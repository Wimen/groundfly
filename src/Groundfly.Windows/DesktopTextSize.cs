using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    bool changingSettings;
    TaskCompletionSource? waitingForApply;
    internal SystemTextSize.Change? SettingPreview { get; private set; }
    SystemTextSize.Change? restoreTextSize;

    void ApplySetting(object sender,RoutedEventArgs e)
    {
        if (IsVisible && TaskApply.IsEnabled && CollaborationOpen && TaskForeground())
            waitingForApply?.TrySetResult();
    }

    // Only a verified change gets a return path. It lives on this receipt
    // alone. Apply revalidates the exact page, scale and controls again before
    // touching the slider, so a later manual edit cannot be overwritten.
    async void RestoreSetting(object sender,RoutedEventArgs e)
    {
        if (restoreTextSize is not { } change || request!=null || dispatch.Busy || RequireFreshReview ||
            !IsVisible || !CollaborationOpen || !TaskRestore.IsEnabled || !TaskForeground() ||
            change.Before.Target!=target) return;
        restoreTextSize=null;
        TaskRestore.IsEnabled=false;
        using var source=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var ct=source.Token;
        request=source;
        try
        {
            if (!DesktopScreen.CanInteract() ||
                (GetForegroundWindow()!=target.Handle && !SetForegroundWindow(target.Handle)) ||
                GetForegroundWindow()!=target.Handle || LastInputTick() is not { } tick)
                throw new OperationCanceledException();
            FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            TaskStatus($"正在还原到 {change.Percent}%","Windows 可能会短暂刷新");
            changingSettings=true;
            var receipt=await dispatch.RunAsync(ticket=>SystemTextSize.Apply(change,ticket),ct,dispatchSession,
                previewInput:new DesktopDispatch.PreviewInput(tick,LastInputTick));
            if (receipt.Outcome==Outcome.Unverified) RequireFreshReview=true;
            if (request!=source || !IsVisible) return;
            ct.ThrowIfCancellationRequested();
            if (receipt.Outcome==Outcome.Done) TaskStatus($"系统文字已还原到 {change.Percent}%","按 Esc 收起");
            else TaskStatus("请核对设置",receipt.Message);
        }
        catch (SystemTextSize.Changed)
        {
            if (request==source && IsVisible) TaskStatus("设置已变化","未还原，已保留当前设置。");
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) StepFailed?.Invoke(ex);
            if (request==source && IsVisible) TaskStatus("还原已停止","请在 Windows 设置中核对文字大小。");
        }
        finally
        {
            changingSettings=false;
            if (request==source) request=null;
        }
    }

    // A system-wide setting always needs a deliberate Apply. No current
    // desktop voice preference or model review can grant it in advance.
    internal async Task<Outcome> ChangeTextSizeAsync(DesktopCommand command)
    {
        if (!target.Desktop || request!=null || CollaborationOpen || dispatch.Busy || RequireFreshReview ||
            !IsVisible || command!=new DesktopCommand(DesktopAction.TextSize,command.Value) ||
            TextSizeRequest.Normalize(command.Value)!=command.Value)
        {
            Hint.Text="请先结束当前操作，再调整 Windows 文字大小。";
            return Outcome.Rejected;
        }
        Cancel("");
        var host=new WindowInteropHelper(this).Handle;
        using var source=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=source.Token;
        request=source;
        bool reading=false;
        try
        {
            BeginTaskStrip(host);
            if (!TaskForeground() || !DesktopScreen.CanInteract()) return Outcome.Stopped;
            TaskStatus("打开 Windows 设置","查看当前文字大小");
            changingSettings=true;
            reading=true;
            var open=await dispatch.RunAsync(SystemTextSize.Open,ct,dispatchSession);
            ct.ThrowIfCancellationRequested();
            if (open.Outcome!=Outcome.Done) throw new LocalMiss(open.Message);
            var before=await Task.Run(()=>SystemTextSize.Observe(ct),ct).WaitAsync(TimeSpan.FromSeconds(10),ct);
            if (request!=source || !IsVisible || GetForegroundWindow()!=before.Target.Handle)
                throw new OperationCanceledException();
            reading=false;
            AdoptForeground(before.Target);
            changingSettings=false;
            if ((before.RegistryPercent??100)!=before.Percent)
                throw new LocalMiss("设置中还有未应用的改动，请先处理。");
            int next=command.Value switch
            {
                "larger" => before.Percent+10,
                "smaller" => Math.Max(100,before.Percent-10),
                _ => int.Parse(command.Value,CultureInfo.InvariantCulture)
            };
            if (next==before.Percent)
            {
                TaskStatus($"文字已经是 {next}%","无需调整");
                return Outcome.Done;
            }
            if (next>150) throw new LocalMiss("超过 150% 的字号，请直接使用系统滑块。");
            var change=SystemTextSize.Plan(before,next);
            var gate=waitingForApply=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var mark=new DesktopMatch(command,before.Scope.Frame,before.Slider,[],Mechanism.Highlight)
                { Scope=before.Scope };
            guideBounds=[before.Slider,before.ApplyButton];
            TaskStatus("Windows 文字大小",$"{before.Percent}%  →  {next}%");
            SettingPreview=change;
            TaskApply.IsEnabled=true;
            FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            SchedulePosition();
            DrawOverlay(mark.Frame,new DesktopMarker(MarkerShape.Box,mark),[mark]);
            await gate.Task.WaitAsync(ct);
            if (request!=source || !IsVisible || !TaskForeground()) throw new OperationCanceledException();
            TaskApply.IsEnabled=false;
            CloseOverlay();
            if (GetForegroundWindow()!=before.Target.Handle && !SetForegroundWindow(before.Target.Handle))
                throw new LocalMiss("请切回 Windows 设置。");
            if (GetForegroundWindow()!=before.Target.Handle || LastInputTick() is not { } tick)
                throw new OperationCanceledException();
            FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            TaskStatus($"正在应用 {next}%","Windows 可能会短暂刷新");
            changingSettings=true;
            source.CancelAfter(TimeSpan.FromSeconds(35));
            SystemTextSize.State? verified=null;
            var receipt=await dispatch.RunAsync(ticket=>SystemTextSize.Apply(change,ticket,state=>verified=state),ct,dispatchSession,
                previewInput:new DesktopDispatch.PreviewInput(tick,LastInputTick));
            if (receipt.Outcome==Outcome.Unverified) RequireFreshReview=true;
            ct.ThrowIfCancellationRequested();
            if (receipt.Outcome==Outcome.Done)
            {
                TaskStatus($"系统文字已调到 {next}%",$"原来是 {before.Percent}%");
                if (verified!=null && before.Percent<=150 && request==source && IsVisible && TaskForeground())
                {
                    restoreTextSize=SystemTextSize.Plan(verified,before.Percent);
                    TaskRestore.ToolTip=$"还原到 {before.Percent}%";
                    TaskRestore.IsEnabled=true;
                    FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
                    SchedulePosition();
                }
            }
            else TaskStatus("请核对设置",receipt.Message);
            return receipt.Outcome;
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) StepFailed?.Invoke(ex);
            if (request==source && IsVisible)
            {
                // Settings can own the foreground without exposing a slider
                // to this desktop. Keep a read-only direction visible there,
                // but never turn a cancelled request or failed Apply into it.
                if (reading && CollaborationOpen && !ct.IsCancellationRequested &&
                    ex is not OperationCanceledException && SystemTextSize.ForegroundSettings() is { } settings)
                {
                    AdoptForeground(settings);
                    string instruction=command.Value switch
                    {
                        "larger" => "向右拖动「文字大小」滑块，再点「应用」",
                        "smaller" => "向左拖动「文字大小」滑块，再点「应用」",
                        _ => $"将「文字大小」拖到 {command.Value}%，再点「应用」"
                    };
                    TaskStatus("请手动调整文字大小",instruction);
                    SchedulePosition();
                    return Outcome.Stopped;
                }
                var reason=ex switch
                {
                    LocalMiss or DesktopDispatch.InputChanged or SystemTextSize.Changed => ex.Message,
                    OperationCanceledException => "已结束，请核对当前设置。",
                    _ => "未能核对系统设置。请在「辅助功能」中查看文字大小。"
                };
                if (CollaborationOpen) TaskStatus("已停止调整",reason);
                else Hint.Text=reason;
            }
            return Outcome.Stopped;
        }
        finally
        {
            changingSettings=false;
            if (request==source) request=null;
            waitingForApply=null;
            SettingPreview=null;
            TaskApply.IsEnabled=false;
            CloseOverlay();
            if (!CollaborationOpen) EndTaskKeys();
        }
    }
}
