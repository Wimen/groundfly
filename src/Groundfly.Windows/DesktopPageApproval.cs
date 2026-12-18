using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    TaskCompletionSource<uint?>? pendingPage;

    void ApprovePage(object sender,RoutedEventArgs e)
    {
        var tick=LastInputTick();
        if (IsVisible && PageAction.IsEnabled && CollaborationOpen && TaskForeground())
            pendingPage?.TrySetResult(tick);
    }

    void DismissPage()
    {
        pendingPage?.TrySetResult(null);
        pendingPage=null;
        PageAction.IsEnabled=false;
    }

    // One visible action at a time. This gate cannot apply Windows
    // settings, resume a task, or carry forward to another page.
    async Task<uint?> ApprovePageAsync(TaskBrowser.PageProposal proposal,DesktopMatch preview,
        DesktopTarget selected,TaskIntervention control,long version,CancellationTokenSource source,
        CancellationToken cancel)
    {
        var host=taskHandle;
        bool Active() => !cancel.IsCancellationRequested && !source.IsCancellationRequested &&
            control.Current(version) && proposal.Active && taskControl==control && taskHandle==host &&
            request==source && IsVisible && CollaborationOpen && target==selected && !dispatch.Busy &&
            !RequireFreshReview && TaskStamp()==preview.TaskStamp && preview.Scope is { } scope &&
            InputSurface.Available(host) && InputSurface.Available(scope.Handle);
        if (pendingPage!=null || !Active() || GetForegroundWindow()!=selected.Handle) return null;
        var gate=pendingPage=new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var link=proposal.Row.Kind==BrowserSearch.PageKind.Link;
            PageAction.Content=link ? "打开" : "选择";
            AutomationProperties.SetName(PageAction,proposal.Title);
            TaskStatus(proposal.Title,proposal.Domain,wrap:true);
            PageAction.IsEnabled=true;
            FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            DrawOverlay(preview.Frame,new DesktopMarker(MarkerShape.Box,preview),[preview]);
            var until=Environment.TickCount64+20000;
            while (!gate.Task.IsCompleted)
            {
                if (!Active() || Environment.TickCount64>=until) return null;
                var front=GetForegroundWindow();
                if (front!=host && front!=selected.Handle) return null;
                await Task.WhenAny(gate.Task,Task.Delay(100,cancel));
                cancel.ThrowIfCancellationRequested();
            }
            if (await gate.Task is not uint tick || pendingPage!=gate || !Active()) return null;
            PageAction.IsEnabled=false;
            CloseOverlay();
            // A mouse or accessibility approval can activate the strip.
            // Give only the verified foreground window its focus back.
            var transfer=new ApprovalFocus(host,selected.Handle,tick);
            long deadline=Environment.TickCount64+400;
            while (Environment.TickCount64<deadline)
            {
                if (transfer.Ready(GetForegroundWindow(),LastInputTick(),Active(),SetForegroundWindow)) return tick;
                await Task.Delay(20,cancel);
            }
            return null;
        }
        catch (ApprovalInterrupted) { return null; }
        finally
        {
            if (pendingPage==gate)
            {
                DismissPage();
                CloseOverlay();
                if (request==source && IsVisible) FitDisplay(VisualTreeHelper.GetDpi(this).DpiScaleX);
            }
        }
    }
}
