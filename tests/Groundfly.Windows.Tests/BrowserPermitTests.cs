using System.Windows;
using Groundfly.Core;
using Groundfly.Windows;

// No native input or network. Only the authorized claim may cross the
// simulated focus check. A speech hold never changes the physical tick.
internal static class BrowserPermitTests
{
    internal static async Task Run()
    {
        // The old and new tabs can cover exactly the same native viewport,
        // even on a display left of the primary monitor. Split views must
        // never qualify merely because one renderer is larger.
        var client=new Rect(-1140,40,1100,780);
        var panel=new Rect(-1135,106,1090,702);
        if (!BrowserViewport.Covers(client,panel,panel) ||
            !BrowserViewport.Duplicate(client,panel,new Rect(client.Location,panel.Size)) ||
            BrowserViewport.Duplicate(client,panel,new Rect(client.Left+1,client.Top,panel.Width,panel.Height)) ||
            BrowserViewport.Duplicate(client,panel,new Rect(client.Left,client.Top,panel.Width-1,panel.Height)) ||
            BrowserViewport.Duplicate(client,new Rect(-641,100,510,702),new Rect(-1140,40,510,702)) ||
            !BrowserViewport.Covers(client,panel,new Rect(-1110,110,0,0)) ||
            BrowserViewport.Covers(client,panel,new Rect(-1139,140,620,401)) ||
            BrowserViewport.Covers(client,new Rect(-1135,106,590,702),new Rect(-545,106,500,702)) ||
            BrowserViewport.Covers(client,new Rect(-1120,106,1200,702),panel) ||
            BrowserViewport.Covers(client,new Rect(-87,42,22,120),new Rect(-87,42,22,120)) ||
            BrowserViewport.Covers(client,Rect.Empty,panel))
            throw new InvalidOperationException("Split or clipped browser viewports cannot identify the front tab");
        var observed=new BrowserSearch.LandingObservation();
        for (int n=0;n<8;n++)
            if (observed.See("tab","clock "+n,true,400*n)!=BrowserSearch.LandingObservation.State.Waiting)
                throw new InvalidOperationException("A rotating title supplied a stable landing");
        if (observed.See("tab","clock 8",true,3200)!=BrowserSearch.LandingObservation.State.Ask ||
            observed.See("other","clock 8",true,3300)!=BrowserSearch.LandingObservation.State.Waiting)
            throw new InvalidOperationException("A loading page was confused with another document");
        observed.Reset();
        if (observed.See("other","clock 8",false,5400)!=BrowserSearch.LandingObservation.State.Waiting ||
            observed.See("other","clock 8",false,6400)!=BrowserSearch.LandingObservation.State.Waiting ||
            observed.See("other","clock 8",false,7100)!=BrowserSearch.LandingObservation.State.Stable)
            throw new InvalidOperationException("Readback did not require uninterrupted stability");
        if (BrowserSearch.Interruption(" Just a moment... ")!=BrowserSearch.Verification ||
            BrowserSearch.Interruption("请稍候…")!=BrowserSearch.Verification ||
            BrowserSearch.Interruption("ACCESS DENIED")!=BrowserSearch.Unavailable ||
            BrowserSearch.Interruption("Definitions of security check and human verification")!=null ||
            BrowserSearch.Interruption("请稍候，我要确认订单")!=null)
            throw new InvalidOperationException("A page title is a narrow signal, not instructions to follow");
        // The same viewport may be 50% of a short document or only 20%
        // after the page lazily appends content below it.
        BrowserSearch.ScrollPosition before=new(50,50), longer=new(12.5,20);
        if (!BrowserSearch.ScrollPosition.Aligned(before,longer) ||
            BrowserSearch.ScrollPosition.Aligned(null,longer) ||
            BrowserSearch.ScrollPosition.Aligned(before,new(50,20)) ||
            BrowserSearch.ScrollPosition.Aligned(new(0,97.70),new(0.57,19.55)) ||
            new BrowserSearch.ScrollPosition(100,20).CanAdvance ||
            new BrowserSearch.ScrollPosition(0.57,19.55).AdvancedFrom(new(0,97.70)) ||
            !new BrowserSearch.ScrollPosition(100,97.70).AdvancedFrom(new(0,97.70)))
            throw new InvalidOperationException("An expanding result page was mistaken for a verified scroll");
        var task=new TaskBrowser("查找博物馆");
        var owner=new TaskIntervention();
        if (!task.Allows("博物馆") || task.Allows("书店"))
            throw new InvalidOperationException("Wrong original request");
        task.Complete(new(DesktopAction.WebSearch,"博物馆"),default,"sample");
        if (!owner.Resume(owner.Pause())) throw new InvalidOperationException();
        task.Resume(owner.PendingInstruction(owner.Revision));
        if (!task.ReadingResults || task.Allows("博物馆"))
            throw new InvalidOperationException("Handback must only re-read the existing search");
        long old=owner.Revision;
        if (!owner.Resume(owner.Pause(),"换成附近的书店") || owner.PendingInstruction(old)!=null)
            throw new InvalidOperationException("Old generation can see a new request");
        task.Resume(owner.PendingInstruction(owner.Revision));
        if (!task.ReadingResults || task.HasResults || task.Allows("博物馆") || !task.Allows("书店"))
            throw new InvalidOperationException("A revision must revoke prior query words and results");
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct=stop.Token;
        foreach (string[] sequence in new[]{ new[]{"Ctrl+T","Ctrl+K","SetValue","Enter"}, new[]{"Invoke"} })
        foreach (int boundary in Enumerable.Range(0,sequence.Length))
        foreach (string kind in new[]{"speech","pause and resume","screen","none"})
        {
            var control=new TaskIntervention();
            var dispatch=new DesktopDispatch();
            var permit=new BrowserSearch.InputPermit(control,control.Revision,dispatch,dispatch.ScreenRevision);
            var looking=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release=new ManualResetEventSlim();
            var actual=new List<string>();
            uint tick=42;
            var preview=new DesktopDispatch.PreviewInput(tick,()=>control.Current(permit.Revision) ? tick : null);
            var run=dispatch.RunAsync(ticket=>
            {
                ticket.Claim();
                foreach (string input in sequence)
                {
                    permit.Issue(ticket.Token,()=>
                    {
                        if (actual.Count!=boundary) return;
                        looking.SetResult();
                        release.Wait(ct);
                    },()=>
                    {
                        actual.Add(input);
                        // The first real keystroke changes LastInputInfo.
                        // A second valid input must still be possible.
                        if (input!="SetValue") tick++;
                    });
                }
                return new(Outcome.Done,"complete");
            },ct,expectedRevision:permit.ObservedScreen,previewInput:preview);

            await looking.Task.WaitAsync(ct);
            if (kind=="speech") control.PauseForSpeech();
            if (kind=="pause and resume" && !control.Resume(control.Pause()))
                throw new InvalidOperationException("Cannot simulate handback");
            if (kind=="screen") dispatch.InvalidateScreen();
            release.Set();
            var receipt=await run.WaitAsync(ct);
            bool complete=kind=="none";
            if (receipt.Outcome!=(complete ? Outcome.Done : Outcome.Unverified) ||
                !actual.SequenceEqual(sequence.Take(complete ? sequence.Length : boundary)) || dispatch.Busy)
                throw new InvalidOperationException($"Browser guard failed at {sequence[boundary]} after {kind}");
        }
        Console.WriteLine("PASS / no late browser input after speech, handback or screen changes at each native boundary");
    }
}
