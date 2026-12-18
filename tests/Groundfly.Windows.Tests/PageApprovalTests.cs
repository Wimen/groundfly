using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;
using static Groundfly.Windows.BrowserSearch;

internal static partial class DesktopFollowTests
{
    // Exercise the production approval gate inside an active task. Only
    // the displayed choices are synthetic. No browser action is issued.
    [UnsafeAccessor(UnsafeAccessorKind.Method,Name="EndFollowing")]
    static extern void EndFollowing(DesktopBar bar,bool keepAudio);
    [UnsafeAccessor(UnsafeAccessorKind.Field,Name="request")]
    static extern ref CancellationTokenSource? PageRequest(DesktopBar bar);
    [UnsafeAccessor(UnsafeAccessorKind.Method,Name="ApprovePageAsync")]
    static extern Task<uint?> ApprovePageAsync(DesktopBar bar,TaskBrowser.PageProposal proposal,
        DesktopMatch preview,DesktopTarget selected,TaskIntervention control,long version,
        CancellationTokenSource source,CancellationToken cancel);

    internal static async Task PageApproval(DesktopTarget target,CancellationToken token)
    {
        if (!DayRecorder.Allowed || target.Handle!=GetForegroundWindow() || !target.Visible)
            throw new InvalidOperationException("Expected the offline drawing fixture");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(TimeSpan.FromSeconds(12));
        var ct=stop.Token;
        var dispatch=new DesktopDispatch();
        var bar=new DesktopBar(target,dispatch:dispatch);
        var voice=new TaskVoice((_,_,_)=>throw new InvalidOperationException());
        var control=voice.Control;
        var wire=new FakeWire("desktop");
        using var media=new LiveMedia(wire,new LiveCapture(wire.Audio(),_=>throw new InvalidOperationException(),
            ()=>true,()=>{},_=>{}));
        const string goal="Review the drawing";
        voice.Begin(goal);
        control.TrackPlanner=new(goal,control,media,"invite",()=>true);
        Task<Collaboration.Report>? run=null;
        int claims=0,clicks=0;
        bar.DispatchStarted+=_=>Interlocked.Increment(ref claims);
        try
        {
            bar.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await FocusTestBar(bar);
            if (!DesktopScreen.Exclude(bar)) throw new InvalidOperationException("Cannot exclude the strip");
            EndFollowing(bar,keepAudio:true);
            var host=new WindowInteropHelper(bar).Handle;
            var waiting=new TaskCompletionSource<Collaboration.Decision?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            run=bar.RunCollaborationAsync(goal,(_,_,_,cancel)=>
            {
                ready.SetResult();
                return waiting.Task.WaitAsync(cancel);
            },ct,control:control);
            if (await Task.WhenAny(ready.Task,run)!=ready.Task)
                throw new InvalidOperationException($"Task stopped before review: {(await run).Reason}");
            var source=PageRequest(bar) ?? throw new InvalidOperationException("Missing task lifetime");
            var lifetime=source.Token;
            var button=bar.PageAction;
            nint clicked=0;
            button.Click+=(_,_)=>{ clicks++; clicked=GetForegroundWindow(); };
            Task<uint?> Show(bool link)
            {
                var scope=ControlScope.Read(target);
                var box=new Rect(scope.Client.Left+scope.Client.Width/2-40,scope.Client.Top+scope.Client.Height/2,80,28);
                var input=LastInputTick();
                Entry[] rows=link ? [new(PageKind.Link,"Weekly",null,false,box,"link")] :
                    [new(PageKind.Option,"Metric","Units",true,new Rect(box.Left,box.Top-28,80,28),"metric"),
                     new(PageKind.Option,"Imperial","Units",false,box,"imperial")];
                var page=new Catalog("drawing","reader.test","title",scope,input,scope.Client,null,rows);
                DesktopCommand command=link ? new(DesktopAction.OpenLink,"p1") : new(DesktopAction.ChooseOption,"p2");
                var proposal=TaskBrowser.PageProposal.From(page,command,scope,input) ?? throw new InvalidOperationException();
                var preview=new DesktopMatch(command,scope.Frame,box,[],Mechanism.Navigate)
                    { Scope=scope,TaskStamp=new(dispatch.ScreenRevision,WindowCatalog.TitleStamp(target)) };
                var gate=ApprovePageAsync(bar,proposal,preview,target,control,control.Revision,source,lifetime);
                if (gate.IsCompleted || !bar.Highlighted || !button.IsEnabled || bar.TaskTitle.Text!=proposal.Title ||
                    bar.TaskDetail.Text!=page.Domain || AutomationProperties.GetName(button)!=proposal.Title ||
                    !Equals(button.Content,link ? "打开" : "选择") || bar.TaskResume.IsEnabled)
                    throw new InvalidOperationException("Wrong or missing page approval");
                return gate;
            }
            async Task Click(FrameworkElement item)
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!item.IsVisible || !item.IsEnabled || item.ActualWidth<20 || item.ActualHeight<20 ||
                    GetForegroundWindow()!=target.Handle) throw new InvalidOperationException("No visible approval target");
                var at=item.PointToScreen(new Point(item.ActualWidth/2,item.ActualHeight/2));
                await FloatingTests.ClickAt(Environment.ProcessId,(int)at.X,(int)at.Y);
            }

            var choice=Show(false);
            await Click(button);
            if (await choice.WaitAsync(ct) is not uint tick || tick!=LastInputTick() || clicks!=1 || clicked!=host ||
                GetForegroundWindow()!=target.Handle || button.IsEnabled || button.IsVisible || bar.Highlighted)
                throw new InvalidOperationException("A single approval did not return focus to the original app");

            var first=Show(true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (UIElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke)
                is not IInvokeProvider invoke) throw new InvalidOperationException("Inaccessible approval");
            // Queue accessibility input, revoke it via the strip's F8 hook,
            // then re-arm before that old callback can run on the dispatcher.
            invoke.Invoke();
            SendSkipMessage(host,0x0312,0x4754,0x77 << 16);
            if (!control.CanResume || button.IsEnabled || bar.Highlighted || !control.Resume(control.Revision))
                throw new InvalidOperationException("F8 left an active approval");
            var second=Show(false);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (await first.WaitAsync(ct)!=null || second.IsCompleted || clicks!=1 || !button.IsVisible)
                throw new InvalidOperationException("An old Invoke approved the next choice");
            invoke.Invoke();
            voice.SpeechStarted(null);
            if (await second.WaitAsync(ct)!=null || !control.Paused || control.CanResume || button.IsEnabled ||
                bar.Highlighted || voice.Apply("""{"action":"resume"}""","continue")!="resumed")
                throw new InvalidOperationException("Speech did not revoke a pending approval");

            var last=Show(true);
            await Click(bar.StopTaskButton);
            try
            {
                if (await last.WaitAsync(ct)!=null) throw new InvalidOperationException("Close approved an action");
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested && !ct.IsCancellationRequested) { }
            try { await run.WaitAsync(ct); } catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            if (!lifetime.IsCancellationRequested || bar.IsVisible || bar.Highlighted || button.IsEnabled ||
                clicks!=1 || claims!=0 || wire.Sent.Count!=0)
                throw new InvalidOperationException("Closing the strip retained a page action");
            Console.WriteLine("PASS / page approval returned Edge focus, F8, speech and close revoked pending choices without dispatch");
        }
        finally
        {
            stop.Cancel();
            if (bar.IsVisible) bar.Close();
            if (run!=null) try { await run; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
