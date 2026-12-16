using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

static class DayTests
{
    const string Prompt = "把创意评审移到明天，勾选「移到明天」。再把图片中布朗尼配方的四种食材和用量原样填入「采购清单」，用顿号分隔。只做这两步。";
    static AutomationElement Field(nint handle, string id) =>
        AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, id)) ??
            throw new InvalidOperationException("Missing sample field " + id);

    static string[] Items(string text) => Regex.Matches(text.Replace(" ", ""), @"(?:低筋面粉|黄油|可可粉|鸡蛋)[0-9]+[克枚]")
        .Select(m => m.Value).OrderBy(t => t, StringComparer.Ordinal).ToArray();

    static string Edit(nint handle) =>
        ((ValuePattern)Field(handle, "Shopping").GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    static void Verify(nint handle, double initialX, string[] expected)
    {
        var pos = Field(handle, "Meeting").Current.BoundingRectangle;
        if (!Field(handle, "DayLabel").Current.Name.StartsWith("明天") || pos.Left <= initialX + 90)
            throw new InvalidDataException("Meeting did not move");
        var entered = Edit(handle);
        if (expected.Length != 4 || !Items(entered).SequenceEqual(expected) || entered.Contains("一盒") ||
            !Field(handle, "Count").Current.Name.Contains("4")) throw new InvalidDataException("Ingredients mismatch");
    }

    static Process Launch(string path, bool sample)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        start.ArgumentList.Add(sample ? "--day" : "--examples");
        start.Environment.Remove("MOSS_API_KEY");
        start.Environment.Remove("DASHSCOPE_API_KEY");
        start.Environment.Remove("DASHSCOPE_BASE_URL");
        return Process.Start(start)!;
    }

    static async Task WaitWindow(Process app)
    {
        for (int i = 0; i < 150; i++)
        {
            app.Refresh();
            if (app.HasExited) break;
            if (app.MainWindowHandle != 0) { await Task.Delay(400); return; }
            await Task.Delay(100);
        }
        throw new InvalidOperationException("No window");
    }

    // Only use this entry point on the isolated Windows CI runner. Interact
    // with the optional example gallery through accessibility.
    public static async Task<int> Tour()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return 2;
        var path = Environment.GetEnvironmentVariable("GROUNDFLY_PACKAGED_TEST")!;
        using var home = Launch(path, false);
        Process? day = null;
        try
        {
            await WaitWindow(home);
            var launcher = home.MainWindowHandle;
            Native.SetForegroundWindow(launcher);
            await Task.Delay(200);
            Console.WriteLine($"Launched with foreground={Native.GetForegroundWindow() == launcher}");
            var old = Process.GetProcessesByName("Groundfly").Select(p => p.Id).ToHashSet();
            var motion = (TogglePattern)Field(launcher,"PointerMotion").GetCurrentPattern(TogglePattern.Pattern);
            if (motion.Current.ToggleState == ToggleState.Off) motion.Toggle();
            var start = (InvokePattern)Field(home.MainWindowHandle, "DayDemo").GetCurrentPattern(InvokePattern.Pattern);
            start.Invoke();
            for (int i = 0; i < 130 && day == null; i++)
            {
                await Task.Delay(100);
                day = Process.GetProcessesByName("Groundfly").SingleOrDefault(p => !old.Contains(p.Id) &&
                    p.MainWindowTitle.StartsWith("日程与食谱") && p.MainModule?.FileName == path);
            }
            if (day == null) throw new InvalidOperationException("No sample launched");
            await WaitWindow(day);
            var h = day.MainWindowHandle;
            var target = new DesktopTarget(h);
            var x = Field(h, "Meeting").Current.BoundingRectangle.Left;
            var expected = Items(Field(h, "Recipe").Current.Name);
            var recorder = new DayRecorder(target, home.Id);
            bool moved = false;
            string? notice = null;
            for (int i = 0; i < 180; i++)
            {
                await Task.Delay(120);
                recorder.Snapshot();
                if (i % 6 == 0)
                {
                    var status = Field(launcher, "Notice").Current.Name;
                    if (status != notice)
                    {
                        notice = status;
                        Console.WriteLine("Offline launcher state: " + notice);
                    }
                }
                var title = Field(h, "DayLabel").Current.Name;
                moved |= title.StartsWith("明天");
                var text = Edit(h);
                if (text.Contains("一盒")) throw new InvalidOperationException("Superseded write occurred");
                if (text.Length > 0) break;
            }
            await Task.Delay(675);
            recorder.Snapshot();
            File.WriteAllBytes("artifacts/smoke/day-demo.jpg", WindowFrame.Capture(target).Jpeg);
            Console.WriteLine($"Day walk-through observed move={moved}, fields={Items(Edit(h)).Length}");
            Verify(h, x, expected);
            Console.WriteLine("PASS / packaged home button, real independent day window, moved meeting, only corrected recipe list");
            return 0;
        }
        finally
        {
            if (day is { HasExited: false }) day.CloseMainWindow();
            day?.Dispose();
            if (!home.HasExited) home.CloseMainWindow();
            if (!home.WaitForExit(3000)) home.Kill();
        }
    }

    static async Task CheckWaitingCaption(DesktopBar bar, WindowFrame frame)
    {
        // Use the real live desktop loop with local Qwen events and silence.
        // The meeting fixture names a field this day window does not have.
        var replay = new SpokenMeetingWire();
        var wire = new SessionWire(replay, _ => { });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var session = bar.RunDesktopSessionAsync(wire, new FakeWire("desktop").Audio(), frame,
            false, stop.Token, subtitles:true);
        async Task SendEnd(int captions)
        {
            replay.Advance(3960); // final transcript and end of speech
            replay.Advance(4320); // commit
            replay.Advance(440);  // deliberately late partial from that turn
            while (!session.IsCompleted && wire.Captions < captions) await Task.Delay(20, stop.Token);
            if (session.IsCompleted) throw new InvalidOperationException("Live session ended before review");
        }
        try
        {
            // This test commits with no spoken delay. The desktop session
            // must have delivered the first picture before it accepts the turn.
            while (!session.IsCompleted && wire.Images == 0) await Task.Delay(15,stop.Token);
            if (session.IsCompleted) throw new InvalidOperationException("No image before speech");
            replay.Advance(200); // speech started
            await SendEnd(1);
            await DesktopTests.SaveWindow(bar, "waiting-caption");
            if (!bar.Heard.Text.Contains("项目复盘") || !bar.CanSkip || bar.Highlighted || bar.Ready || bar.Confirm.IsVisible)
                throw new InvalidOperationException("Committed speech was lost, overwritten or authorized an edit");
            bar.CancelLivePlan(); // same path as F8
            if (bar.Heard.Text != "") throw new InvalidOperationException("F8 did not clear the caption immediately");
            await SendEnd(2);
            if (bar.Heard.Text != "" || bar.Highlighted || bar.Ready)
                throw new InvalidOperationException("Late transcript or commit revived a cancelled turn");
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        if (bar.Heard.Text != "" || bar.LivePanel.IsVisible)
            throw new InvalidOperationException("Session left a caption visible");
        Console.WriteLine("PASS / committed caption survives the wait without a marker, F8 and late events cannot revive it");
    }

    public static int Run(bool live, bool guideOnly = false, bool moss = false)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            using var child = Launch(Environment.GetEnvironmentVariable("GROUNDFLY_PACKAGED_TEST") ??
                Path.Combine(AppContext.BaseDirectory, "Groundfly.exe"), true);
            try
            {
                await WaitWindow(child);
                var h = child.MainWindowHandle;
                var target = new DesktopTarget(h);
                if (target.Pid != child.Id || !child.MainWindowTitle.StartsWith("日程与食谱")) throw new InvalidDataException();
                var start = await Task.Run(() => Field(h, "Meeting").Current.BoundingRectangle.Left);
                var expected = await Task.Run(() => Items(Field(h, "Recipe").Current.Name));
                if (expected.Length != 4) throw new InvalidDataException("Missing recipe");
                var image = await Task.Run(() => WindowFrame.Capture(target));
                Directory.CreateDirectory("artifacts/smoke");
                if (!live) File.WriteAllBytes("artifacts/smoke/day-before.jpg", image.Jpeg);
                if (guideOnly)
                {
                    await VerifyGuide(live,target,image,moss);
                    app.Shutdown(0);
                    return;
                }
                var plan = await GetPlan(live, expected, image);
                if (plan?.Steps.Count != 2 || plan.Steps[0] is not { Action: DesktopAction.Check or DesktopAction.Click, Value: "移到明天" }
                    || plan.Steps[1].Action != DesktopAction.Fill || !Items(plan.Steps[1].Value).SequenceEqual(expected))
                    throw new InvalidDataException("Unexpected day proposal");
                // The entire plan must match this fixture before a single step can start.
                var bar = new DesktopBar(target);
                if (!live) bar.StepFailed += e => Console.Error.WriteLine(e);
                bar.Show();
                bar.Activate();
                await Task.Delay(350);
                if (!live)
                {
                    await CheckWaitingCaption(bar, image);
                    using var hint = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    bar.UpdateToolCue(new("移到明天", MarkerShape.Box), hint.Token);
                    while (!bar.ShowingCue) await Task.Delay(30,hint.Token);
                    if (bar.Ready || bar.CurrentCommand is not { Action:DesktopAction.Point, Value:"移到明天" } ||
                        !string.IsNullOrEmpty(bar.Heard.Text))
                        throw new InvalidOperationException("A provisional tool label gained a command or caption");
                    await bar.ConfirmAsync();
                    bar.UpdateToolCue(null, hint.Token);
                    if (bar.Highlighted || bar.Ready || !await Task.Run(() => Field(h, "DayLabel").Current.Name.StartsWith("今天")))
                        throw new InvalidOperationException("A tool hint survived retirement or activated the checkbox");
                    Console.WriteLine("PASS / a streamed label without transcription is a read-only mark, withdrawn immediately");
                }
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                if (!live)
                {
                    bar.AttachDayExample(child);
                    bar.Command.Text = DesktopBar.DayGuide;
                    await bar.PreviewAsync();
                    await Task.Delay(280, limit.Token);
                    if (!bar.Highlighted || bar.Ready || !bar.HasVirtualPointer || bar.VisibleGuide is not { Count: 3, Labels.Count: 3 } guide ||
                        guide.Labels.SelectMany((r, i) => guide.Labels.Skip(i + 1).Where(r.IntersectsWith)).Any() ||
                        guide.Controls.Count < 2 || guide.Labels.Any(r => guide.Controls.Any(r.IntersectsWith)) ||
                        !bar.IsActive || await Task.Run(() => Edit(h).Length != 0 ||
                            !Field(h, "DayLabel").Current.Name.StartsWith("今天")))
                        throw new InvalidOperationException("Read-only guide labels missing, overlapping or changed the target");
                    bar.Command.Text = "指引 创意评审；不存在的目标";
                    await bar.PreviewAsync();
                    if (bar.Highlighted || bar.Ready) throw new InvalidOperationException("Partial guide left behind");
                    bar.Command.Text = "";
                    Console.WriteLine("PASS / three read-only labels clear each other and nearby controls, no writes, missing target clears whole guide");
                    bar.UpdateCue("请把创意评审移到明天", limit.Token);
                    for (int i = 0; i < 60 && !bar.ShowingCue; i++) await Task.Delay(30);
                    if (!bar.ShowingCue || bar.Ready) throw new InvalidOperationException("No safe early point");
                    bar.HoldCue(limit.Token);
                    await Task.Delay(150);
                    if (!bar.ShowingCue || bar.Ready || !string.IsNullOrEmpty(bar.Heard.Text))
                        throw new InvalidDataException("Speech handoff lost its read-only marker");
                    bar.UpdateCue("等等，不要", limit.Token);
                    if (bar.Highlighted) throw new InvalidOperationException("Marker survived a correction");
                    bar.UpdateCue("请把创意评审移到明天",limit.Token);
                    for (int i=0; i<60 && !bar.ShowingCue; i++) await Task.Delay(30);
                    if (!bar.ShowingCue) throw new InvalidDataException("No new early point");
                    bar.HoldCue(limit.Token);
                    await Task.Delay(800);
                    if (bar.Highlighted || bar.Ready) throw new InvalidDataException("Expired marker still present");
                    Console.WriteLine("PASS / normal handoff retains a cue, correction revokes it immediately, no stale approval");
                    bar.UpdateCue("勾选移到明天", limit.Token);
                    bar.UpdateCue(null, limit.Token);
                    await Task.Delay(250);
                    if (bar.Highlighted || await Task.Run(() => Field(h, "DayLabel").Current.Name.StartsWith("明天")))
                        throw new InvalidOperationException("Early cue committed a change");
                    Console.WriteLine("PASS / partial speech pointed without writing and was revoked");
                    using (var wait = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
                    {
                        bar.UpdateCue("等等，" + new string('长', 185) + "保留最后几个字", wait.Token);
                        bar.HoldCue(wait.Token, recheck:true);
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        if (!bar.Heard.Text.EndsWith("保留最后几个字") || bar.Heard.ActualHeight is <= 0 or > 43 ||
                            bar.Heard.ActualWidth > 391 || bar.Highlighted || bar.Ready)
                            throw new InvalidOperationException("Long waiting caption overflowed or granted approval");
                        wait.Cancel();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        if (bar.Heard.Text != "") throw new InvalidOperationException("Cancelled caption remained visible");
                    }
                    bool renewed = false, carried = false;
                    bar.CueChanged += phase =>
                    {
                        if (phase == CuePhase.Revalidated) renewed = true;
                        if (phase == CuePhase.HandedOff) carried = true;
                    };
                    bar.UpdateCue("勾选移到明天",limit.Token);
                    for (int i=0; i<60 && !bar.ShowingCue; i++) await Task.Delay(30);
                    if (!bar.ShowingCue) throw new InvalidOperationException("Missing checkbox hint");
                    bar.HoldCue(limit.Token, recheck:true);
                    await Task.Delay(950,limit.Token);
                    if (!renewed || !bar.ShowingCue || bar.Ready || bar.Confirm.IsVisible || bar.Heard.Text != "勾选移到明天")
                        throw new InvalidOperationException("An unchanged hint and its caption must remain read-only");
                    using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(limit.Token))
                    {
                        var request = bar.ExecutePlanAsync(new([new(DesktopAction.Check,"移到明天")]),false,cancel.Token);
                        while (!request.IsCompleted && !bar.Ready) await Task.Delay(20,limit.Token);
                        if (!carried || !bar.Ready || bar.ShowingCue || bar.Heard.Text != "" ||
                            bar.CurrentCommand?.Action != DesktopAction.Check)
                            throw new InvalidOperationException("Failed to promote the same control to a fresh confirmation");
                        cancel.Cancel();
                        if (await request != Outcome.Stopped || bar.Ready || bar.Highlighted || bar.Heard.Text != "" ||
                            await Task.Run(() => Field(h,"DayLabel").Current.Name.StartsWith("明天")))
                            throw new InvalidOperationException("The read-only cue authorized a change");
                    }
                    Console.WriteLine("PASS / unchanged marker remained visible across two fresh lookups, approval still required");
                    bar.Command.Text = DesktopBar.DayRequest;
                    var draft = bar.PreviewAsync();
                    while (!draft.IsCompleted && !bar.Ready) await Task.Delay(20, limit.Token);
                    if (!bar.Ready || bar.CurrentCommand?.Action != DesktopAction.Check)
                        throw new InvalidOperationException("Day practice requires review");
                    bar.Command.Text = "";
                    await draft;
                    if (bar.Ready || await Task.Run(() => Edit(h).Length != 0 ||
                        !Field(h, "DayLabel").Current.Name.StartsWith("今天")))
                        throw new InvalidOperationException("Cancelled day plan caused an edit");
                    Console.WriteLine("PASS / offline day instructions can be cancelled before any change");
                }
                var task = bar.ExecutePlanAsync(plan, true, limit.Token);
                while (!task.IsCompleted)
                {
                    if (bar.Ready) await bar.ConfirmAsync();
                    await Task.Delay(40, limit.Token);
                }
                if (await task != Outcome.Done) throw new InvalidDataException("Failed day task");
                await Task.Delay(300);
                await Task.Run(() => Verify(h, start, expected));
                bar.Command.Text = "勾选 移到明天";
                await bar.PreviewAsync();
                if (bar.Ready || !bar.Hint.Text.Contains("无需切换")) throw new InvalidOperationException("Repeated toggle");
                await Task.Run(() => Verify(h, start, expected));
                Console.WriteLine("PASS / meeting moved once and four changing quantities verified from the target process");
                if (!live)
                {
                    bar.Command.Text = "把创意评审移回今天";
                    var change = bar.PreviewAsync();
                    while (!change.IsCompleted && !bar.Ready) await Task.Delay(20, limit.Token);
                    if (!bar.Ready || bar.CurrentCommand?.Action != DesktopAction.Uncheck)
                        throw new InvalidOperationException("Local correction preview");
                    await bar.ConfirmAsync();
                    await change;
                    if (!await Task.Run(() => Field(h, "DayLabel").Current.Name.StartsWith("今天")))
                        throw new InvalidOperationException("Local calendar correction");
                    Console.WriteLine("PASS / reviewed local follow-up returned meeting to today");
                }
                if (bar.IsVisible) bar.Close();
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(live ? "FAIL / day task (" + MossTrial.Category(ex) + ")" : ex.ToString());
                app.Shutdown(1);
            }
            finally { if (!child.HasExited) child.Kill(); }
        };
        return app.Run();
    }

    static async Task VerifyGuide(bool live, DesktopTarget target, WindowFrame image, bool moss)
    {
        const string query = "请按顺序给我三个指引：圈出今天上午的会议，用箭头指向改期选项，最后框出填写食材的输入框。每项只配一句简短注释。";
        using var client = live && !moss ? new DashScopeWire() : null;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var hardStop = deadline.Token.Register(() => client?.Dispose());
        var clock = Stopwatch.StartNew();
        void Mark(string message) => Console.WriteLine($"{clock.ElapsedMilliseconds} ms  {message}");
        if (client != null) await Program.ConnectForTest(client, deadline.Token);
        IRealtimeWire wire = client != null ? client : new PlanWire("""
            {"steps":[{"action":"point","value":"创意评审","shape":"circle","note":"日程"},
            {"action":"point","value":"移到明天","shape":"arrow","note":"改期选项"},
            {"action":"point","value":"采购清单输入框","shape":"box","note":"录入食材"}]}
            """);
        DesktopPlan? plan;
        if (moss)
        {
            using var trial = new MossTrial(Mark);
            await trial.Open();
            plan = await new MossTurn(trial.Socket,Mark).PlanTextAsync(query,image.Jpeg,trial.Token,true);
        }
        else plan = await new QwenTurn(new SessionWire(wire,Mark)).PlanTextAsync(query,image.Jpeg,deadline.Token,true);
        client?.Dispose();
        Mark("connection ended");
        if (plan is not { IsGuide:true } || plan.Steps.Count(s=>s.Action == DesktopAction.Point) != 3)
            throw new InvalidDataException("Expected three read-only targets");
        var marks = new List<DesktopMatch>();
        var bar = new DesktopBar(target);
        bar.Show();
        bar.Activate();
        await Task.Delay(250);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        var status = await bar.ExecutePlanAsync(plan,false,stop.Token,marks.Add,guidance:true);
        await Task.Delay(450);
        Mark($"guide result {status}, marks {marks.Count}, exact {marks.Count(m => m.Id.Length>0)}, labels {bar.VisibleGuide?.Labels.Count}, controls {bar.VisibleGuide?.Controls.Count}");
        if (status != Outcome.Pointed || marks.Count != 3 || bar.Ready || bar.Confirm.IsVisible ||
            bar.VisibleGuide is not { Labels.Count:3 } guide || guide.Labels.Any(r => guide.Controls.Any(r.IntersectsWith)))
            throw new InvalidDataException("Invalid guide layout");
        await Task.Run(() =>
        {
            string[] ids = ["Meeting","Move","Shopping"];
            for (int i = 0; i < ids.Length; i++)
            {
                var goal = Field(target.Handle,ids[i]).Current.BoundingRectangle;
                var mark = marks[i].Bounds;
                Mark($"guide {i+1} exact name {marks[i].Id.Length>0}, offset in test window {mark.Left+(mark.Width-goal.Width)/2-goal.Left:F0} x {mark.Top+(mark.Height-goal.Height)/2-goal.Top:F0}");
                if (!goal.Contains(new Point(mark.Left+mark.Width/2,mark.Top+mark.Height/2)))
                    throw new InvalidDataException("Guide is not at the expected control");
            }
            if (Edit(target.Handle).Length!=0 || !Field(target.Handle,"DayLabel").Current.Name.StartsWith("今天"))
                throw new InvalidDataException("Read-only exercise changed the application");
        });
        Mark($"PASS / three correct guide positions, {marks.Count(m=>m.Id.Length>0)} exact names, {marks.Count(m=>m.Command.Note != null)} captions, no writes");
        bar.Close();
    }

    static async Task<DesktopPlan?> GetPlan(bool live, string[] expected, WindowFrame image)
    {
        using var client = live ? new DashScopeWire() : null;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var hardStop = deadline.Token.Register(() => client?.Dispose());
        var clock = Stopwatch.StartNew();
        void Mark(string message) => Console.WriteLine($"{clock.ElapsedMilliseconds} ms  {message}");
        try
        {
            if (client != null) await Program.ConnectForTest(client, deadline.Token);
            // Only the offline fixture receives the answer. Live input is the
            // reviewed sample picture plus a prompt with no ingredient values.
            IRealtimeWire wire = client != null ? client : new PlanWire(JsonSerializer.Serialize(new
                { steps = new object[] { new { action = "check", value = "移到明天" },
                    new { action = "type", target = "采购清单", value = string.Join("、", expected) } } }));
            return await new QwenTurn(new SessionWire(wire, Mark)).PlanTextAsync(Prompt, image.Jpeg, deadline.Token);
        }
        finally { client?.Dispose(); Mark("connection ended"); }
    }
}
