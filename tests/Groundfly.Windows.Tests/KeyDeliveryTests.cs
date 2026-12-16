using System.Diagnostics;
using Groundfly.Core;
using Groundfly.Windows;
using Input = Groundfly.Windows.WindowNavigation.Input;

static class KeyDeliveryTests
{
    static void Check(bool condition, string step)
    {
        if (!condition) throw new InvalidOperationException($"Key delivery failed at {step}");
    }

    // Negative virtual keys represent key-up. Verify every native flag as
    // well as the order, including EXTENDEDKEY for navigation key releases.
    static bool Matches(Input[] batch, int[] keys) =>
        batch.Length == keys.Length && batch.Zip(keys).All(pair =>
            pair.First.Type == 1 && pair.First.Code == Math.Abs(pair.Second) &&
            pair.First.Flags == ((pair.Second < 0 ? 2u : 0u) |
                (Math.Abs(pair.Second) is >= 0x21 and <= 0x28 ? 1u : 0u)));

    static bool ReleasedSeparately(List<Input[]> batches, int[] keys) =>
        batches.Count == keys.Length + 1 && batches.Skip(1).All(batch => batch.Length == 1) &&
        Matches(batches.Skip(1).SelectMany(batch => batch).ToArray(), keys);

    // Exercise the real dispatch gate with a fake sender. No keyboard input.
    internal static async Task Run()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        var dispatch = new DesktopDispatch();

        async Task Prefixes(string key, int[] gesture, int[][] cleanup)
        {
            for (int accepted = 0; accepted <= gesture.Length; accepted++)
            {
                var batches = new List<Input[]>();
                var receipt = await dispatch.RunAsync(ticket => WindowNavigation.Deliver(key, ticket,
                    _ => false, () => true, batch =>
                    {
                        batches.Add(batch);
                        return (uint)(batches.Count == 1 ? accepted : batch.Length);
                    }), ct);
                var missing = cleanup[accepted];
                Check(receipt.Outcome == Outcome.Unverified && receipt.CanReview == (accepted == gesture.Length) &&
                    !receipt.Message.Contains("按键状态"), "only complete delivery permits review");
                Check((accepted == 0) == receipt.Message.Contains("系统未接收"), "zero accepted records reported");
                Check(ReleasedSeparately(batches, missing) && Matches(batches[0], gesture),
                    "only unmatched injected downs released");
            }
        }
        await Prefixes("ctrl+f", [0x11, 0x46, -0x46, -0x11], [[], [-0x11], [-0x46, -0x11], [-0x11], []]);
        await Prefixes("shift+tab", [0x10, 9, -9, -0x10], [[], [-0x10], [-9, -0x10], [-0x10], []]);
        await Prefixes("tab", [9, -9], [[], [-9], []]);
        await Prefixes("pagedown", [0x22, -0x22], [[], [-0x22], []]);

        foreach (var (primary, modifier) in new[] { (0, 1), (1, 0), (0, 0), (-1, 1), (1, -1), (-1, -1), (2, 1) })
        {
            var batches = new List<Input[]>();
            var receipt = await dispatch.RunAsync(ticket => WindowNavigation.Deliver("ctrl+f", ticket,
                _ => false, () => true, batch =>
                {
                    batches.Add(batch);
                    if (batches.Count == 1) return 2;
                    int result = batches.Count == 2 ? primary : modifier;
                    if (result < 0) throw new InvalidOperationException();
                    return (uint)result;
                }), ct);
            Check(receipt is { Outcome: Outcome.Unverified, CanReview: false } && receipt.Message.Contains("按键状态") &&
                ReleasedSeparately(batches, [-0x46, -0x11]), "every release attempted despite another failure");
        }

        foreach (bool throws in new[] { false, true })
        {
            int calls = 0;
            var receipt = await dispatch.RunAsync(ticket => WindowNavigation.Deliver("tab", ticket,
                _ => false, () => true, batch =>
                {
                    calls++;
                    if (throws) throw new InvalidOperationException();
                    return (uint)batch.Length + 1;
                }), ct);
            Check(calls == 1 && receipt is { Outcome: Outcome.Unverified, CanReview: false } &&
                receipt.Message.Contains("按键状态"), "no speculative release without a valid accepted count");
        }

        async Task Blocked(string key, int held, bool current = true)
        {
            int calls = 0;
            bool rejected = false;
            try
            {
                await dispatch.RunAsync(ticket => WindowNavigation.Deliver(key, ticket,
                    vk => vk == held, () => current, batch => { calls++; return (uint)batch.Length; }), ct);
            }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected && calls == 0 && !dispatch.Busy, "held key, invalid gesture or changed target");
        }
        foreach (int key in new[] { 0x10, 0x11, 0x12, 0x5b, 0x5c, 0x46 }) await Blocked("ctrl+f", key);
        await Blocked("tab", 9);
        await Blocked("pagedown", 0x22);
        await Blocked("ctrl+f", 0, current: false);
        await Blocked("ctrl+c", 0);
        await CancelDuringDelivery(dispatch, ct);
        Console.WriteLine("PASS / partial key delivery, paired releases, user-held keys and cancellation");
    }

    static async Task CancelDuringDelivery(DesktopDispatch dispatch, CancellationToken ct)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var resume = new ManualResetEventSlim();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batches = new List<Input[]>();
        var first = dispatch.RunAsync(ticket => WindowNavigation.Deliver("ctrl+f", ticket,
            _ => false, () => true, batch =>
            {
                batches.Add(batch);
                if (batches.Count == 1) { cancel.Cancel(); return 2; }
                if (batches.Count == 2)
                {
                    cleanup.SetResult();
                    resume.Wait(ct);
                }
                return (uint)batch.Length;
            }), cancel.Token, new object());
        try
        {
            await cleanup.Task.WaitAsync(ct);
            var receipt = await first.WaitAsync(ct);
            Check(receipt is { Outcome: Outcome.Unverified, CanReview: false } && dispatch.Busy,
                "cancellation preserves pending cleanup");
            bool blocked = false;
            try { await dispatch.RunAsync(ticket => { ticket.Claim(); return Applied.Unknown; }, ct, new object()); }
            catch (InvalidOperationException) { blocked = true; }
            Check(blocked, "another session cannot issue input during cleanup");
        }
        finally { resume.Set(); }
        while (dispatch.Busy) await Task.Delay(5, ct);
        Check(ReleasedSeparately(batches, [-0x46, -0x11]), "cleanup survives cancellation");
    }

    // Called only in the offline WinForms fixture. A local request arrives
    // after the first verified change and before the next plan step resolves.
    internal static async Task<DesktopBar> BetweenSteps(DesktopBar bar, Process child)
    {
        child.Refresh();
        Check(!child.HasExited && child.Id == bar.CurrentTarget.Pid && child.MainWindowTitle == "Gridlines disabled",
            "expected offline fixture");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = timeout.Token;
        var plan = new DesktopPlan([new(DesktopAction.Check, "Gridlines"), new(DesktopAction.Click, "Preview")]);
        var receipts = new List<Applied>();
        int previews = 0;
        var recipient = bar;
        Task? replacement = null;
        async Task NewCommand()
        {
            // A WinForms Toggle provider can activate the application. In that
            // case the bar must close and revoke everything. A subsequent user
            // request comes through the hotkey on a fresh bar. Never direct
            // synthetic text to a closed window or reactivate it automatically.
            if (!bar.IsVisible)
            {
                Check(!bar.Ready, "a closed provider session retained approval");
                await bar.ConfirmAsync();
                recipient = new DesktopBar(bar.CurrentTarget);
                recipient.Show();
                recipient.Activate();
                await Task.Delay(150,ct);
            }
            Check(recipient.IsVisible && recipient.IsActive, "user owns the replacement field");
            recipient.Command.Text = "click Reset";
            await recipient.PreviewAsync();
        }
        var original = bar.ExecutePlanAsync(plan, false, ct, _ => previews++, receipt =>
        {
            receipts.Add(receipt);
            replacement = NewCommand();
        });
        while (!original.IsCompleted && !bar.Ready) await Task.Delay(20, ct);
        Check(bar.Ready && bar.CurrentCommand == plan.Steps[0], "first plan approval");
        await bar.ConfirmAsync();
        var outcome = await original.WaitAsync(ct);
        if (replacement == null) throw new InvalidOperationException("No replacement request");
        await replacement.WaitAsync(ct);
        // The checkbox readback can precede the external title change.
        for (int i=0; i<30; i++)
        {
            child.Refresh();
            if (child.MainWindowTitle == "Gridlines enabled") break;
            await Task.Delay(25,ct);
        }
        Console.WriteLine($"Replacement after toggle: same bar {recipient == bar}, original {outcome}, " +
            $"verified {receipts.Count(r=>r.Outcome==Outcome.Done)}, previews {previews}, " +
            $"active {recipient.IsActive}, ready {recipient.Ready}, focus {recipient.FocusOwner()}");
        Check(outcome == Outcome.Unverified && receipts is [{ Outcome: Outcome.Done }] && previews == 1,
            "old plan ended after one verified operation");
        Check(child.MainWindowTitle == "Gridlines enabled", "checkbox title independently verified");
        Check(recipient.Ready && recipient.CurrentCommand == new DesktopCommand(DesktopAction.Click, "Reset"),
            "separate approval for replacement");
        recipient.Command.Clear();
        await recipient.ConfirmAsync();
        child.Refresh();
        Check(!recipient.Ready && !bar.Ready && child.MainWindowTitle == "Gridlines enabled",
            "no interleaved or stale activation");
        Console.WriteLine("PASS / a local request between steps retires the old plan before independent approval");
        return recipient;
    }
}
