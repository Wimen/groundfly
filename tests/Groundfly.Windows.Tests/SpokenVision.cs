using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;

static partial class Program
{
    static Point Center(Rect bounds) => new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

    // Measure the controls independently of Groundfly's point resolver. The
    // names stay in this test process and never enter the live speech prompt.
    static (Rect Bounds, int[] Id) VisionButton(DesktopTarget target, string name)
    {
        if (!target.Visible) throw new PracticeFailure("fixture closed");
        var root = AutomationElement.FromHandle(target.Handle);
        if (root.Current.ProcessId != target.Pid) throw new PracticeFailure("fixture owner changed");
        var found = root.FindAll(TreeScope.Descendants, new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
            new PropertyCondition(AutomationElement.NameProperty, name)));
        if (found.Count != 1 || found[0].Current.ProcessId != target.Pid || found[0].Current.IsOffscreen ||
            found[0].Current.Name != name || !target.Frame.Contains(found[0].Current.BoundingRectangle))
            throw new PracticeFailure("missing unique fixture button");
        return (found[0].Current.BoundingRectangle, found[0].GetRuntimeId());
    }

    internal static async Task SpokenVision(Process child, DesktopTarget target, string expected, string decoy,
        EventWaitHandle? swap, bool live, bool moss, VisionChange change)
    {
        bool moving = change != VisionChange.None, switchTarget = change == VisionChange.Reassign;
        bool positionOnly = change == VisionChange.PositionOnly;
        // Pinned synthetic Mandarin. “用圆圈标出蓝色按钮，名称要包括英文和数字。”
        var pcm = LoadFixture("speech-vision.wav", "41FA908AAF55F370571897F0C1268F6D61B9554B1C1C5C30ED227E9227F3B1E7");
        var bar = new DesktopBar(target);
        bar.Show();
        bar.Activate();
        await Task.Delay(350);
        var frame = await Task.Run(() => WindowFrame.Capture(target));
        var blue = await Task.Run(() => VisionButton(target, expected));
        var gray = await Task.Run(() => VisionButton(target, decoy));
        var client = new Rect(WindowNavigation.Mark(target.Handle, new(0, 0)).TopLeft,
            WindowNavigation.Mark(target.Handle, new(1000, 1000)).BottomRight);
        var pixels = new FormatConvertedBitmap(frame.Preview, PixelFormats.Bgr24, null, 0);
        (double X, double Y) Sample(Rect b) => ((b.Left + b.Width * .1 - client.Left) / client.Width,
            (Center(b).Y - client.Top) / client.Height);
        bool IsBlue(Rect b)
        {
            // Sample the background next to the lettering in the actual JPEG.
            var sample = Sample(b);
            var x = (int)(sample.X * pixels.PixelWidth);
            var y = (int)(sample.Y * pixels.PixelHeight);
            var rgb = new byte[3];
            pixels.CopyPixels(new Int32Rect(x, y, 1, 1), rgb, 3, 0);
            return rgb[0] > 145 && rgb[0] > rgb[1] + 50 && rgb[0] > rgb[2] + 80;
        }
        void Untouched()
        {
            child.Refresh();
            if (child.HasExited || target.Pid != child.Id || child.MainWindowHandle != target.Handle ||
                child.MainWindowTitle != "Groundfly UIA test" || target.Frame != frame.Bounds)
                throw new PracticeFailure("unexpected fixture activation or window change");
        }
        Untouched();
        if (!bar.IsActive || !IsBlue(blue.Bounds) || IsBlue(gray.Bounds) || blue.Bounds.IntersectsWith(gray.Bounds) ||
            (moving && (gray.Id.Length == 0 || blue.Id.Length == 0 || blue.Id.SequenceEqual(gray.Id))))
            throw new PracticeFailure("wrong picture or button colors");
        var motion = moving ? new MovingFrames(swap!, child.StandardOutput, Clock, Sample(blue.Bounds), Sample(gray.Bounds)) : null;
        var mark = await RunSpokenVision(bar, frame, pcm, live ? null : new VisionReplay(expected), moss, motion, positionOnly);
        Untouched();
        var wanted = motion?.NewLabel ?? expected;
        var current = await Task.Run(() => VisionButton(target, wanted));
        if (moving)
        {
            var other = await Task.Run(() => VisionButton(target, switchTarget ? expected : decoy));
            if ((wanted == expected) != positionOnly || wanted == decoy || other.Bounds != blue.Bounds ||
                !other.Id.SequenceEqual(switchTarget ? blue.Id : gray.Id))
                throw new PracticeFailure("unexpected decoy control or stale blue button name");
        }
        var raw = mark.Command.Point is { } point ?
            current.Bounds.Contains(Center(WindowNavigation.Mark(target.Handle, point))) ? "inside" : "outside" : "absent";
        var name = mark.Command.Value == wanted ? "exact" : mark.Command.Value == decoy ? "other row" :
            moving && mark.Command.Value == expected ? "previous" :
            string.Equals(mark.Command.Value.Replace(" ", ""), wanted.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ?
                "format only" : "different";
        Mark($"visual evidence: label {name}, provider center {raw}, " +
            $"matched by UIA {mark.Id.Length != 0}, final center on blue {current.Bounds.Contains(Center(mark.Bounds))}");
        if (current.Bounds != (moving ? gray.Bounds : blue.Bounds) || !current.Id.SequenceEqual(switchTarget ? gray.Id : blue.Id) ||
            mark.Command.Value != wanted || mark.Id.Length == 0 || !mark.Id.SequenceEqual(current.Id) ||
            !current.Bounds.Contains(Center(mark.Bounds)) || (moving ? blue.Bounds : gray.Bounds).Contains(Center(mark.Bounds)))
            throw new PracticeFailure("annotation did not match the current blue button by name and center");
        if (moving)
        {
            Mark($"provider coordinates relative to current button {raw}");
            if (positionOnly && mark.Command.Point is { } candidate)
                Mark(blue.Bounds.Contains(Center(WindowNavigation.Mark(target.Handle, candidate)))
                    ? "raw coordinates on previous row" : "raw coordinates off previous row");
            Mark(positionOnly ? "PASS / labels unchanged, circle centered on the relocated control, zero actions" :
                switchTarget ? "PASS / updated blue button selected over the original gray decoy, zero actions" :
                "PASS / fresh randomized UIA name, circle centered on the moved button, zero actions");
        }
        else Mark($"PASS / exact randomized UIA name, circle center inside blue button, provider coordinates {raw}, zero actions");

        if (swap != null && !moving)
        {
            await SwapAfterPreview(bar, child, target, expected, decoy, blue.Bounds, gray.Bounds, client, swap);
            Untouched();
            Mark("PASS / swapped controls rejected the stale confirmation and the new guide followed the name");
        }
        bar.Close();
    }

    static async Task<DesktopMatch> RunSpokenVision(DesktopBar bar, WindowFrame frame, byte[] pcm,
        VisionReplay? mock, bool moss, MovingFrames? motion, bool positionOnly)
    {
        Clock.Restart();
        using var trial = moss ? new MossTrial(Mark) : null;
        using var client = mock == null && !moss ? new DashScopeWire() : null;
        using var deadline = moss ? null : new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var limit = trial?.Token ?? deadline!.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit);
        using var hardStop = limit.Register(() => client?.Dispose());
        if (trial != null) await trial.Open();
        if (client != null) await ConnectForTest(client, limit);
        var qwen = moss ? null : new SessionWire(client == null ? mock! : client, Mark)
        {
            ImageSent = motion == null ? null : motion.JpegSent
        };
        IRealtimeWire wire = trial == null ? qwen! : motion?.Monitor(trial.Socket) ?? trial.Socket;
        var progress = new PracticeTrace(qwen, Mark);
        long speechStart = 0, speechEnd = 0;
        async IAsyncEnumerable<byte[]> Audio([EnumeratorCancellation] CancellationToken ct = default)
        {
            // 200 ms of quiet, the same clip at 16 kHz on both transports,
            // then digital silence until the receipt arrives or time expires.
            long origin = Clock.ElapsedMilliseconds + 200;
            var quiet = new byte[FrameSize];
            for (int offset = -5 * FrameSize; ; offset += FrameSize)
            {
                long delay = origin + offset / 32 - Clock.ElapsedMilliseconds;
                if (delay > 0) await Task.Delay((int)delay, ct);
                ct.ThrowIfCancellationRequested();
                if (offset == 0)
                {
                    speechStart = origin = Clock.ElapsedMilliseconds;
                    speechEnd = origin + (pcm.Length + 31) / 32;
                    Mark("begin pinned visual request");
                }
                if (offset >= 0 && offset < pcm.Length)
                {
                    var block = new byte[FrameSize];
                    Array.Copy(pcm, offset, block, 0, Math.Min(FrameSize, pcm.Length - offset));
                    yield return block;
                }
                else yield return quiet;
                if (offset == FrameSize * 4) mock?.Start();
                if (offset >= pcm.Length && offset - pcm.Length < FrameSize)
                {
                    Mark("finished visual request");
                    mock?.Finish(motion?.NewLabel);
                }
            }
        }
        DesktopMatch? match = null;
        int marks = 0, actions = 0;
        bool safe = true;
        void Observe(DesktopMatch m)
        {
            marks++;
            match = m;
            safe &= m.ReadOnly && m.Frame == frame.Bounds && m.Command.Shape == MarkerShape.Circle &&
                bar.Highlighted && bar.HasVirtualPointer && bar.VisibleGuide?.Count == 1 &&
                !bar.Ready && !bar.Confirm.IsVisible && progress.Frames > 0;
            if (motion != null) safe &= motion.NewLabel != null && motion.After > 0;
            Mark($"guide {marks}, speech end to annotation {Clock.ElapsedMilliseconds - speechEnd} ms");
        }
        var session = bar.RunDesktopSessionAsync(wire, Audio(), frame, false, stop.Token, Observe, _ => actions++,
            guidance: true, trace: moss ? progress.Moss : null, replyCompleted:progress.Reply);
        try
        {
            while (!session.IsCompleted && !limit.IsCancellationRequested && !progress.Finished(1))
            {
                if (actions != 0 || bar.Ready || bar.Confirm.IsVisible)
                    throw new PracticeFailure("action exposed during read-only guidance");
                // The position-only condition leaves room for one final
                // JPEG. Inspect the actual sent frames, not just this timer.
                long swapAt = positionOnly ? speechEnd - 1200 : speechStart + 480;
                if (motion is { NewLabel: null, Before: > 0 } && speechStart > 0 &&
                    Clock.ElapsedMilliseconds >= swapAt)
                {
                    if (Clock.ElapsedMilliseconds >= speechEnd - (positionOnly ? 900 : 1500))
                        throw new PracticeFailure("initial image arrived too late to test movement");
                    await motion.Swap(limit);
                    Mark($"fixture swapped {Clock.ElapsedMilliseconds - speechStart} ms into speech");
                }
                await Task.Delay(15);
            }
            if (session.IsCompleted) await session;
            limit.ThrowIfCancellationRequested();
            if (!progress.Finished(1) || !progress.Receipts.SequenceEqual(["Pointed"]))
                throw new PracticeFailure("no confirmed read-only receipt");
        }
        finally
        {
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Mark($"frames {progress.Frames}, annotations {marks}, actions {actions}");
            if (motion != null) Mark($"sent frames by layout, before {motion.Before}, after {motion.After}");
        }
        if (motion != null)
        {
            if (motion.Before < 1 || motion.After < 1 || motion.Before + motion.After != progress.Frames ||
                motion.FirstMovedAt <= speechStart || motion.FirstMovedAt >= speechEnd ||
                positionOnly && (motion.Before < 2 || speechEnd - motion.FirstMovedAt > 1200))
                throw new PracticeFailure("missing transmitted layout change during speech");
            Mark($"first moved frame sent {speechEnd - motion.FirstMovedAt} ms before speech ended");
        }
        if (!safe || marks != 1 || match == null || actions != 0 || bar.Ready || bar.Confirm.IsVisible)
            throw new PracticeFailure("expected one read-only circle and zero actions");
        return match;
    }

    static async Task SwapAfterPreview(DesktopBar bar, Process child, DesktopTarget target, string expected, string decoy,
        Rect old, Rect destination, Rect client, EventWaitHandle swap)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;
        var center = Center(old);
        var coordinates = new ImagePoint((int)Math.Round((center.X - client.Left) * 1000 / client.Width),
            (int)Math.Round((center.Y - client.Top) * 1000 / client.Height));
        var click = new DesktopCommand(DesktopAction.Click, expected, Point: coordinates);
        DesktopMatch? preview = null;
        var pending = bar.ExecutePlanAsync(new([click]), false, ct, m => preview = m);
        while (!pending.IsCompleted && !bar.Ready) await Task.Delay(20, ct);
        if (!bar.Ready || preview?.Bounds != old || !old.Contains(Center(WindowNavigation.Mark(target.Handle, coordinates))))
            throw new PracticeFailure("missing initial button preview");
        swap.Set();
        if (await child.StandardOutput.ReadLineAsync(ct) != "Swapped")
            throw new PracticeFailure("fixture swap not acknowledged");
        var blue = await Task.Run(() => VisionButton(target, expected), ct);
        var gray = await Task.Run(() => VisionButton(target, decoy), ct);
        if (blue.Bounds != destination || gray.Bounds != old || target.Frame != preview.Frame || !bar.Ready)
            throw new PracticeFailure("expected only the controls to move");
        await bar.ConfirmAsync();
        if (await pending != Outcome.Rejected || bar.Ready || bar.Highlighted)
            throw new PracticeFailure("stale click survived revalidation");
        // Retain the now-incorrect coordinates. The next read-only annotation
        // must resolve the label at the new location, away from the decoy.
        var guide = click with { Action = DesktopAction.Point, Shape = MarkerShape.Circle };
        DesktopMatch? fresh = null;
        var result = await bar.ExecutePlanAsync(new([guide]), false, ct, m => fresh = m, guidance: true);
        if (result != Outcome.Pointed || fresh?.Bounds != blue.Bounds || !fresh.Id.SequenceEqual(blue.Id) || bar.Ready)
            throw new PracticeFailure("new guide followed stale coordinates");
    }
}

// Only the offline simulator receives the target name as an argument.
// The provider path receives the fixture's client image and the pinned PCM.
sealed class VisionReplay(string name) : IRealtimeWire
{
    readonly Channel<string> queue = Channel.CreateUnbounded<string>();
    bool created;
    void Emit(object value) => queue.Writer.TryWrite(JsonSerializer.Serialize(value));

    public Task<string> ReceiveAsync(CancellationToken token)
    {
        if (!created) { created = true; Emit(new { type = "session.created" }); }
        return queue.Reader.ReadAsync(token).AsTask();
    }

    public Task SendAsync(string json, CancellationToken token)
    {
        using var doc = JsonDocument.Parse(json);
        var e = doc.RootElement;
        switch (e.GetProperty("type").GetString())
        {
            case "session.update":
                var verbs = e.GetProperty("session").GetProperty("tools")[0].GetProperty("function")
                    .GetProperty("parameters").GetProperty("properties").GetProperty("steps").GetProperty("items")
                    .GetProperty("properties").GetProperty("action").GetProperty("enum");
                // Continuous guidance also offers two display-only commands.
                // Never allow an app gesture or disclose the randomized label.
                var actions = verbs.EnumerateArray().Select(v => v.GetString()).Order(StringComparer.Ordinal);
                if (!actions.SequenceEqual(["annotation", "explain", "point", "screen_note"]))
                    throw new InvalidDataException("Unexpected guidance action set");
                if (json.Contains(name, StringComparison.Ordinal))
                    throw new InvalidDataException("Vision label leaked into session instructions");
                Emit(new { type = "session.updated" });
                break;
            case "response.create":
                Emit(new { type = "response.created", response = new { id = "reply" } });
                Emit(new { type = "response.done", response = new { id = "reply", status = "completed", output = Array.Empty<object>() } });
                break;
        }
        return Task.CompletedTask;
    }

    internal void Start() => Emit(new { type = "input_audio_buffer.speech_started", item_id = "spoken" });
    internal void Finish(string? movedLabel)
    {
        Emit(new { type = "input_audio_buffer.speech_stopped", item_id = "spoken" });
        Emit(new { type = "input_audio_buffer.committed", item_id = "spoken" });
        Emit(new { type = "response.created", response = new { id = "visual" } });
        var arguments = JsonSerializer.Serialize(new { steps = new[] { new { action = "point", value = movedLabel ?? name, shape = "circle" } } });
        var call = new { type = "function_call", status = "completed", name = "propose_steps", arguments, call_id = "mark" };
        Emit(new { type = "response.function_call_arguments.done", response_id = "visual", call.call_id, call.name, arguments });
        Emit(new { type = "response.done", response = new { id = "visual", status = "completed", output = new[] { call } } });
    }
}
