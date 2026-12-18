using Groundfly.Core;
using Groundfly.Windows;

// No native input or network. Only the authorized claim may cross the
// simulated focus check. A speech hold never changes the physical tick.
internal static class BrowserPermitTests
{
    internal static async Task Run()
    {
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
