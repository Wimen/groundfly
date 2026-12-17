using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Groundfly.Core;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

internal static partial class DesktopFollowTests
{
    // Two documents with identically labelled text fields and identical
    // geometry. A real End key changes the visible document, not the HWND.
    internal static int PageFixture()
    {
        var tabs = new TabControl();
        foreach (var label in new[] { "A", "B" })
        {
            // Hold the pixels of an idle page still. A blinking caret is a
            // real frame change and can correctly require manual confirmation.
            var field = new TextBox { Margin = new Thickness(18), CaretBrush = System.Windows.Media.Brushes.Transparent };
            AutomationProperties.SetName(field,"会议主题");
            tabs.Items.Add(new TabItem { Header = label, Content = field });
        }
        var window = new Window { Title = "Document A", Content = tabs, Width = 560, Height = 310 };
        window.Loaded += (_,_) => ((TextBox)((TabItem)tabs.Items[0]).Content).Focus();
        window.PreviewKeyDown += (_,e) =>
        {
            if (e.Key != Key.End) return;
            e.Handled = true;
            tabs.SelectedIndex = 1;
            window.Title = "Document B";
        };
        return new Application().Run(window);
    }

    // Route this case through the real continuous microphone queue. The
    // provider and PCM are synthetic and the waveform remains on WPF.
    sealed class FixtureMic(Replay source) : MicrophoneInput
    {
        readonly CancellationTokenSource stop = new();
        Task? pump;
        protected override void Start() => pump=Task.Run(async () =>
        {
            try
            {
                await foreach (var block in source.Audio(stop.Token)) Capture(block);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { Stopped(error); }
        });
        protected override void Stop()
        {
            stop.Cancel();
            pump?.GetAwaiter().GetResult();
            stop.Dispose();
        }
    }

    // Hosted offline only. Occupy both shortcuts before opening the session,
    // so the real bar has to offer a clickable alternative in another app.
    static async Task SameWindowIntervention()
    {
        var executable = Environment.ProcessPath!;
        using var child = Launch(executable,Path.GetFileNameWithoutExtension(executable) == "dotnet"
            ? [typeof(DesktopFollowTests).Assembly.Location,"--focus-fixture"] : ["--focus-fixture"]);
        var blocker = new Window();
        var handle = new WindowInteropHelper(blocker).EnsureHandle();
        bool esc = RegisterHotKey(handle,100,0x4000,0x1b), f8 = RegisterHotKey(handle,101,0x4000,0x77);
        DesktopBar? bar = null;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var ct = stop.Token;
        try
        {
            var app = await WaitForWindow(child);
            var selected = DesktopTarget.ForDesktop(app.Handle);
            bar = new DesktopBar(selected);
            bar.Show();
            bar.Activate();
            await Task.Delay(180,ct);
            var barHandle = new WindowInteropHelper(bar).Handle;
            if (!DesktopScreen.Exclude(bar)) throw new InvalidOperationException("Cannot exclude test assistant");
            var frame = await Task.Run(DesktopScreen.Capture,ct);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var vad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replay = new Replay { BeforeFirstProposal = release.Task, DelayThirdStart = vad.Task };
            var wire = new SessionWire(replay,_=>{});
            int prompts = 0, claims = 0;
            bar.ConfirmationAvailable += _ => prompts++;
            bar.DispatchStarted += _ => Interlocked.Increment(ref claims);
            var session = bar.RunDesktopSessionAsync(wire,new FixtureMic(replay),frame,true,ct);
            async Task Wait(Func<bool> done, string stage)
            {
                var clock = Stopwatch.StartNew();
                while (!session.IsCompleted && !done() && clock.ElapsedMilliseconds < 6500) await Task.Delay(20,ct);
                if (session.IsCompleted) await session;
                if (!done() || session.IsCompleted || !bar.Following)
                    throw new InvalidOperationException($"Intervention failed at {stage}, prompts {prompts}, claims {claims}");
            }
            try
            {
                SetForegroundWindow(app.Handle);
                await Wait(() => wire.Images != 0 && GetForegroundWindow() == app.Handle, "initial focus");
                if (bar.StopShortcut.Text.Contains("Esc") || !bar.StopShortcut.Text.Contains("右侧") ||
                    bar.SkipNow.IsVisible || bar.SkipShortcut.IsVisible || !bar.Voice.IsVisible)
                    throw new InvalidOperationException("Unavailable shortcut advertised or skip visible while idle");

                replay.Start(0);
                await Wait(() => bar.CanSkip && bar.SkipNow.IsVisible, "recording with occupied hotkeys");
                if (bar.SkipShortcut.IsVisible || GetForegroundWindow() != app.Handle)
                    throw new InvalidOperationException("F8 was occupied");
                var end = await Task.Run(()=>selected.Locate(new(DesktopAction.Key,"end"),ct),ct);
                var prior = LastInputTick() ?? throw new InvalidOperationException("Missing input stamp");
                await Task.Delay(45,ct);
                if (!selected.Visible || selected.Pid != child.Id || GetForegroundWindow() != selected.Handle)
                    throw new InvalidOperationException("Synthetic document lost foreground");
                // Use the same bounded, single-gesture sender as the key tests.
                // The independent fixture retains foreground throughout.
                var receipt = await new DesktopDispatch().RunAsync(ticket =>
                    selected.Commit(end,selected.Handle,null,ticket),ct);
                await Wait(() => { child.Refresh(); return child.MainWindowTitle == "Document B"; }, "tab change");
                if (!receipt.CanReview || LastInputTick() == prior || ControlScope.Read(selected) != end.Scope ||
                    WindowNavigation.ReturnFocus(selected,end,barHandle,prior,ct) || GetForegroundWindow() != app.Handle)
                    throw new InvalidOperationException("Focus recovery ignored newer input");
                int beforeRefresh = wire.Images;
                release.SetResult();
                await Wait(() => wire.Outcomes.SequenceEqual(["Stopped"]) && !bar.CanSkip && !bar.SkipNow.IsVisible,
                    "reject proposal bound to the other tab");
                await Task.Delay(DesktopBar.PreviewMs + 100,ct);
                if (claims != 0 || prompts != 0 || bar.Ready || bar.Highlighted || !bar.Hint.Text.Contains("页面已切换") ||
                    !await Task.Run(()=>Read(app) == "",ct))
                    throw new InvalidOperationException("A different document inherited the previous request");
                await Wait(() => wire.Images > beforeRefresh && bar.CurrentViewSent, "new page observed after user takeover");
                replay.Start(1);
                await Wait(() => wire.Outcomes.SequenceEqual(["Stopped","Done"]), "new turn");
                if (claims != 1 || prompts != 0 || GetForegroundWindow() != app.Handle ||
                    !await Task.Run(()=>Read(app) == "测试会议",ct))
                    throw new InvalidOperationException("Fresh input after intervention did not reach the active document");
                Console.WriteLine("PASS / same-window document change, no focus theft, occupied Esc/F8, clickable skip, fresh turn verified with worker microphone");
                // Hold the VAD notification back. The click must take effect
                // before the remote event can acquire any turn or foreground.
                await Wait(() => !bar.CanSkip, "idle after the edit");
                int replies = wire.Responses;
                replay.Start(2);
                await Wait(() => bar.CanSkip && bar.SkipNow.IsVisible, "local sound before VAD");
                bar.SkipNow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Wait(() => !bar.CanSkip && !bar.SkipNow.IsVisible, "early skip");
                vad.SetResult();
                await Wait(() => wire.Responses > replies && !bar.CanSkip, "retire late VAD response");
                if (claims != 1 || prompts != 0 || wire.Receipts != 2 || bar.Ready)
                    throw new InvalidOperationException("An early skip leaked into a new proposal");
                Console.WriteLine("PASS / skip before a server speech event survives delayed delivery");
                // A real pause trial produced two commits, only one reply.
                // The passive session has to leave a visible way to retry.
                if (!bar.Following || !bar.PassiveDesktop || bar.DockNotice != null || GetForegroundWindow() != app.Handle)
                    throw new InvalidOperationException("Skip incorrectly ended the passive share");
                replay.Overlap();
                await session.WaitAsync(TimeSpan.FromSeconds(5),ct);
                if (bar.DockNotice != DesktopBar.RestartNotice || bar.Following || bar.LivePanel.IsVisible ||
                    !bar.Hint.Text.Contains("重新开启语音") || claims != 1 || prompts != 0 ||
                    wire.Receipts != 2 || GetForegroundWindow() != app.Handle || !await Task.Run(()=>Read(app) == "测试会议",ct))
                    throw new InvalidOperationException("Overlapping replies lost the retry hint or changed the document");
                Console.WriteLine("PASS / two audio commits and one unbound response end a passive share with a dock retry hint");
            }
            finally
            {
                stop.Cancel();
                try { await session; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            }
        }
        finally
        {
            if (bar?.IsVisible == true) bar.Close();
            if (esc) UnregisterHotKey(handle,100);
            if (f8) UnregisterHotKey(handle,101);
            blocker.Close();
            if (!child.HasExited) child.Kill();
        }
    }
}
