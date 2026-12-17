using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

internal static partial class DesktopFollowTests
{
    // Use a second process and the actual bar, speaking over a scripted
    // connection. No sound device or outside network is involved.
    internal static async Task DrawingSession(DesktopBar bar, WindowFrame frame)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var replay = new Replay();
        var wire = new SessionWire(replay,_=>{});
        var progress = new List<IntentProgress>();
        bar.IntentChanged += progress.Add;
        int prompts = 0, claims = 0;
        void Prompt(DesktopMatch _) => prompts++;
        void Applied(DesktopMatch _) => Interlocked.Increment(ref claims);
        bar.ConfirmationAvailable += Prompt;
        bar.DispatchStarted += Applied;
        var session = bar.RunDesktopSessionAsync(wire,replay.Audio(),frame,false,stop.Token,guidance:true);

        async Task Wait(Func<bool> ready)
        {
            while (!session.IsCompleted && !ready()) await Task.Delay(12,stop.Token);
            if (session.IsCompleted)
            {
                await session;
                throw new InvalidOperationException("The annotation session ended before its next turn");
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }

        try
        {
            await Wait(()=>bar.CurrentViewSent && bar.LiveState.Text == "正在听");
            if (!bar.SharingNotice.IsVisible || !bar.Voice.IsVisible || bar.ShareStatus.Text != "共享中" ||
                bar.Capsule.ToolTip is string tip && (tip.Contains("tokens") || tip.Contains("看屏") || tip.Contains(" ms")) ||
                !AutomationProperties.GetHelpText(bar.LiveState).Contains("只做指引") ||
                bar.LiveState.ToolTip is not string scope || !scope.Contains("当前窗口") ||
                !Equals(bar.SharingNotice.ToolTip,scope) || bar.LiveState.Text.Contains("窗口"))
                throw new InvalidOperationException("Share scope is missing from help or leaked into the status line");

            string[] steps = [
                """{"action":"screen_note","value":"听得见"}""",
                """{"action":"annotation","value":"larger"}""",
                """{"action":"annotation","value":"red"}""",
                """{"action":"annotation","value":"text","text":"Ready"}""",
                """{"action":"annotation","value":"bottom_left"}"""
            ];
            ScreenNote? original = null;
            for (int i=0; i<steps.Length; i++)
            {
                replay.BeginDrawing(i);
                await Wait(()=>progress.Count(e=>e.Stage==IntentStage.Begin) == i+1);
                if (original != null && bar.VisibleDrawing != original)
                    throw new InvalidOperationException("The current note flashed off during a spoken follow-up");
                replay.FinishDrawing(i,steps[i]);
                await Wait(()=>wire.Receipts == i+1);
                original ??= bar.VisibleDrawing as ScreenNote;
                if (original == null || bar.VisibleDrawing != original || original.NoteBounds.IsEmpty ||
                    original.Id <= 0 || bar.VisibleScene!.Items.Single().Id != original.Id ||
                    !bar.Highlighted || !bar.IsActive || bar.Ready || prompts != 0 || claims != 0)
                    throw new InvalidOperationException("A note was replaced, invisible or turned into input");
            }
            if (original is not { Text:"Ready", CurrentStyle:{ SizeStep:1, Color:MarkColor.Red },
                Placement:MarkPlacement.BottomLeft } || !wire.Outcomes.All(result=>result=="Pointed"))
                throw new InvalidOperationException("Lost a note edit across turns");

            bar.CancelLivePlan();
            if (bar.Highlighted || bar.VisibleDrawing != null || !bar.LivePanel.IsVisible || bar.CurrentViewSent)
                throw new InvalidOperationException("F8 did not retire the old note and its frame");
            await Wait(()=>bar.CurrentViewSent && !bar.CanSkip);
            replay.BeginDrawing(5);
            replay.FinishDrawing(5,steps[1]);
            await Wait(()=>wire.Receipts == 6);
            if (wire.Outcomes.Last() != "Rejected" || bar.Ready || bar.Highlighted || prompts != 0 || claims != 0)
                throw new InvalidOperationException("A follow-up revived a note after takeover");
            Console.WriteLine("PASS / continuous voice replay edits one note in place, with no input or revival after F8");
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            bar.IntentChanged -= progress.Add;
            bar.ConfirmationAvailable -= Prompt;
            bar.DispatchStarted -= Applied;
        }
    }
}
