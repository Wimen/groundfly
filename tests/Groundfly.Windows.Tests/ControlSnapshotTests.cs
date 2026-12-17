using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

internal static class ControlSnapshotTests
{
    const string Save = "保存";
    static readonly DesktopCommand Point = new(DesktopAction.Point, Save, Shape: MarkerShape.Circle, Note: "这里");

    // Separate WPF process. The two top-level windows share a PID but never
    // a control table. The inline menu and protected subtree have no HWND.
    sealed class Layer(bool secret = false) : GroupBox
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this, secret);
        sealed class Peer(Layer owner, bool secret) : GroupBoxAutomationPeer(owner)
        {
            protected override AutomationControlType GetAutomationControlTypeCore() =>
                secret ? AutomationControlType.Group : AutomationControlType.Menu;
            protected override bool IsPasswordCore() => secret;
        }
    }

    internal static int Fixture()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var surface = new Canvas();
        // The test bar owns native foreground. Child activation can prevent
        // the parent from taking it back on a local interactive desktop.
        var main = new Window { ShowActivated = false, Left = 28, Top = 30, Width = 820, Height = 640, Content = surface,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Title = "Groundfly control fixture" };
        int clicks = 0;
        Button Button(string name, string id)
        {
            var button = new Button { Content = name, MinHeight = 14 };
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => clicks++;
            return button;
        }
        void Place(FrameworkElement element, int x, int y, int width, int height)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            element.Width = width;
            element.Height = height;
            surface.Children.Add(element);
        }
        var list = new UniformGrid { Columns = 10 };
        for (int i = 0; i < 200; i++) list.Children.Add(Button($"Field {i}", $"field{i}"));
        Place(list, 10, 65, 530, 500);
        Place(Button(Save, "main"), 15, 15, 140, 32);
        var edit = new TextBox { Text = "private edit content" };
        AutomationProperties.SetName(edit, "Editor label");
        Place(edit, 195, 15, 270, 32);
        var second = Button(Save, "second");
        var hidden = Button(Save, "hidden");
        hidden.Visibility = Visibility.Collapsed;
        var disabled = Button(Save, "disabled");
        disabled.IsEnabled = false;
        var popup = new Layer { Content = new StackPanel { Children =
            { Button(Save, "first"), hidden, disabled, second, Button("Popup action", "action") } } };
        AutomationProperties.SetIsDialog(popup, true);
        Place(popup, 555, 280, 230, 215);
        Place(new Layer(true) { Content = Button("Secret descendant", "secret") }, 555, 70, 230, 90);
        var password = new PasswordBox { Password = "not collected" };
        AutomationProperties.SetName(password, "Credential");
        Place(password, 555, 180, 220, 40);
        // Give the popup a logical selection before it has a native window.
        // Calling Focus after Show would activate this child process.
        System.Windows.Input.FocusManager.SetFocusedElement(main, second);
        main.Loaded += async (_, _) =>
        {
            var other = new Window { Owner = main, Content = Button("Outside scope", "sibling"),
                Left = 600, Top = 36, Width = 180, Height = 48, ShowActivated = false, WindowStyle = WindowStyle.None };
            other.Show();
            var firstHandle = new WindowInteropHelper(main).Handle;
            var otherHandle = new WindowInteropHelper(other).Handle;
            while (true)
            {
                main.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Console.WriteLine($"{firstHandle} {otherHandle} {clicks}");
                var command = await Task.Run(Console.ReadLine);
                if (command == "watch-close")
                {
                    // The watcher has already checked this populated tree. Its
                    // hide/reopen case exercises transitions independently of
                    // the cost of scanning the 200 unrelated fields each time.
                    surface.Children.Remove(list);
                    popup.Visibility = Visibility.Collapsed;
                }
                else if (command == "close") popup.Visibility = Visibility.Collapsed;
                else if (command == "open") popup.Visibility = Visibility.Visible;
                else if (command == "reveal") hidden.Visibility = Visibility.Visible;
                else if (command == "hide") hidden.Visibility = Visibility.Collapsed;
                else if (command == "shift") main.Left += 24;
                else if (command == "overflow")
                {
                    var extra = new UniformGrid { Columns = 20 };
                    for (int i = 0; i < 900; i++) extra.Children.Add(new TextBlock { Text = "Fill" });
                    AutomationProperties.SetAutomationId(extra.Children[899], "overflow-end");
                    Place(extra, 10, 65, 530, 500);
                }
                else { app.Shutdown(); break; }
            }
        };
        return app.Run(main);
    }

    static void Reject(Action probe)
    {
        try { probe(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Unexpected control selection");
    }

    // Keep ambiguous cases deterministic even on hosts with a single display.
    static void Geometry(ControlScope scope)
    {
        LocalControl Row(int i, int x, int y) =>
            new([i], "panel", "popup", ControlType.Button, Save, new Rect(x, y, 72, 26), true);
        ControlSnapshot Table(params LocalControl[] rows) => new(scope, rows, true, rows.Length, default, null, null);
        var table = Table(Row(3, 90, 50), Row(1, 0, 0), Row(2, 0, 50));
        var first = table.Ordinal(Point, 1, true);
        if (table.Ordinal(Point, 2, true).Id[0] != 2 || table.Ordinal(Point, 3, true).Id[0] != 3)
            throw new InvalidOperationException("Reading order");
        Reject(() => table.Adjacent(first, false, true)); // Two equally close lower centers.
        Reject(() => Table(Row(1, 0, 0), Row(2, 0, 0)).Ordinal(Point, 2, true));
        var limited = Table(Enumerable.Range(0, ControlSnapshot.TableLimit + 1).Select(i => Row(i, 0, i * 30)).ToArray());
        if (limited.Complete || limited.Names.Length == 0 || limited.Obstacles.Length == 0)
            throw new InvalidOperationException("Independent budgets");
        Reject(() => limited.Ordinal(Point, 1, true));
        if (table.Revalidate(first with { Origin = first.Origin! with { Parent = "other" } }, true) ||
            table.Revalidate(first with { Origin = first.Origin! with { Scope = scope with { Dpi = scope.Dpi + 24 } } }, true))
            throw new InvalidOperationException("Stale parent or DPI retained an annotation");
    }

    // The child signals WPF layout completion. Independently witness the
    // synthetic peer from this process before testing the real cue pathway.
    internal static async Task<int[]> Published(DesktopTarget target, string id, CancellationToken ct)
    {
        var expected = new PropertyCondition(AutomationElement.AutomationIdProperty, id);
        var timer = Stopwatch.StartNew();
        do
        {
            ct.ThrowIfCancellationRequested();
            var peer = AutomationElement.FromHandle(target.Handle).FindFirst(TreeScope.Descendants, expected);
            if (peer != null && peer.Current.ProcessId == target.Pid && !peer.Current.IsOffscreen)
                return peer.GetRuntimeId();
            await Task.Delay(50, ct);
        } while (timer.ElapsedMilliseconds < 3000);
        throw new InvalidOperationException($"Fixture peer {id} not published after {timer.ElapsedMilliseconds} ms");
    }

    internal static async Task Run()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
            start.ArgumentList.Add(typeof(ControlSnapshotTests).Assembly.Location);
        start.ArgumentList.Add("--controls-fixture");
        foreach (var name in new[] { "MOSS_API_KEY", "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
            start.Environment.Remove(name);
        using var child = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var ct = timeout.Token;
        async Task<(nint Main, nint Other)> Change(string? command = null)
        {
            if (command != null) await child.StandardInput.WriteLineAsync(command);
            var row = (await child.StandardOutput.ReadLineAsync(ct))?.Split(' ');
            if (row is not [_, _, "0"]) throw new InvalidOperationException("Unexpected test field change or child exit");
            return ((nint)long.Parse(row[0]), (nint)long.Parse(row[1]));
        }
        try
        {
            var (main, sibling) = await Change();
            var target = new DesktopTarget(main);
            var other = new DesktopTarget(sibling);
            var desktop = DesktopTarget.ForDesktop(main);
            if (target.Pid != child.Id || other.Pid != child.Id || main == sibling)
                throw new InvalidOperationException("Unexpected test windows");
            var peers = await Task.Run(async () =>
            {
                var first = await Published(target, "first", ct);
                var second = await Published(target, "second", ct);
                return new[] { first, second };
            }, ct);
            var bar = new DesktopBar(target);
            bar.Show();
            bar.Activate();
            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var startup = Stopwatch.StartNew();
                while (bar.IsVisible && (!bar.IsActive || bar.FocusOwner() != "bar") && startup.ElapsedMilliseconds < 2000)
                    await Task.Delay(25, ct);
                if (!bar.IsVisible || !bar.IsActive || bar.FocusOwner() != "bar")
                    throw new InvalidOperationException($"Cue fixture not focused, owner={bar.FocusOwner()} active={bar.IsActive}");
                int visible = 0, incorrect = 0, revalidated = 0;
                int rank = 2;
                CuePhase? latest = null;
                bar.CueChanged += phase =>
                {
                    latest = phase;
                    if (phase == CuePhase.Revalidated) revalidated++;
                    if (phase != CuePhase.Visible) return;
                    visible++;
                    if (bar.Ready || bar.CurrentMatch is not
                        { ReadOnly: true, Origin: { Popup: not null, Total: 2 } origin } mark ||
                        origin.Rank != rank || !mark.Id.SequenceEqual(peers[rank - 1])) incorrect++;
                };
                string State() => $"requested={rank} actual={bar.CurrentMatch?.Origin?.Rank} phase={latest} " +
                    $"visible={visible} incorrect={incorrect} revalidated={revalidated} ready={bar.Ready} " +
                    $"showing={bar.ShowingCue} active={bar.IsActive} owner={bar.FocusOwner()}";
                ControlReader.Diagnostics.Value = Console.WriteLine;
                foreach (var value in new[] { 2, 1, 2 })
                {
                    rank = value;
                    latest = null;
                    int previous = visible;
                    var timer = Stopwatch.StartNew();
                    bar.UpdateCue($"指一下弹窗里的第{rank}个保存", ct);
                    while (visible == previous && latest != CuePhase.Missed && bar.IsVisible && timer.ElapsedMilliseconds < 5000)
                        await Task.Delay(20, ct);
                    if (!bar.ShowingCue || visible != previous + 1 || incorrect != 0 ||
                        bar.CurrentMatch?.Origin?.Rank != rank || bar.Ready)
                        throw new InvalidOperationException($"Spoken ordinal failed after {timer.ElapsedMilliseconds} ms, {State()}");
                    Console.WriteLine($"Inline read-only cue #{visible} after {timer.ElapsedMilliseconds} ms");
                }
                var stable = Stopwatch.StartNew();
                int before = revalidated;
                while (bar.ShowingCue && (stable.ElapsedMilliseconds < 1220 || before == revalidated) &&
                    stable.ElapsedMilliseconds < 3500) await Task.Delay(40, ct);
                if (!bar.ShowingCue || bar.CurrentMatch?.Origin?.Rank != rank || before == revalidated)
                    throw new InvalidOperationException($"Stable numbered cue not revalidated, {State()}");
                await Change("close");
                for (int i=0; i<100 && bar.Highlighted; i++) await Task.Delay(45,ct);
                if (visible != 3 || incorrect != 0 || bar.Highlighted || bar.Ready || bar.CurrentMatch != null)
                    throw new InvalidOperationException($"Stale, missing or incorrect partial marks, {State()}");
                bar.UpdateCue(null,ct);
                await Change("open");
                Console.WriteLine($"PASS / correct partial marks={visible} incorrect={incorrect} approvals=0, withdrawn during speech");
                await bar.LocalSpeechAsync((_,_)=>Task.FromResult<string?>("指一下弹窗里的第二个保存，旁边写上先保存草稿"));
                if (bar.Ready || bar.VisibleGuide?.Count != 1 || bar.CurrentMatch is not
                    { Origin.Rank: 2, Command.Shape: MarkerShape.Arrow, Command.Note:"先保存草稿" } second)
                    throw new InvalidOperationException("Expected an arrow and note at the second Save");
                await bar.LocalSpeechAsync((_,_)=>Task.FromResult<string?>("换成上面那个"));
                if (bar.Ready || bar.VisibleGuide?.Count != 1 || bar.CurrentMatch is not
                    { Origin.Rank: 1, Command.Shape: MarkerShape.Arrow, Command.Note:"先保存草稿" } first ||
                    first.Bounds.Top >= second.Bounds.Top)
                    throw new InvalidOperationException("Expected the adjacent mark, including its note");
                await Change("close");
                for (int attempt=0; attempt<100 && bar.Highlighted; attempt++) await Task.Delay(45,ct);
                if (bar.Highlighted || bar.Ready || bar.CurrentMatch != null)
                    throw new InvalidOperationException("Closed inline menu retained a marker");
                bar.Command.Text = "换成下面那个";
                await bar.PreviewAsync();
                if (bar.Highlighted || bar.Ready) throw new InvalidOperationException("Stale context reused");
                await Change("open");
                Console.WriteLine("PASS / second Save, attached note, spoken-style correction and menu dismissal");
            }
            finally { ControlReader.Diagnostics.Value = null; bar.Close(); }
            await Task.Run(async () =>
            {
                var table = target.Controls(ct);
                var frame = WindowFrame.Capture(target);
                if (!frame.Matches(table.Scope) || !frame.IsClientCurrent(target) || frame.IsClientCurrent(other) ||
                    frame.IsClientCurrent(desktop)) throw new InvalidOperationException("Client scope isolation");
                Console.WriteLine($"Control table {table.Visited} visited, {table.Names.Length} labels, " +
                    $"{table.Obstacles.Length} obstacles, {table.Elapsed.TotalMilliseconds:F0} ms, complete {table.Complete}");
                if (!table.Complete || table.Visited < 200 || table.Scope.ProcessStart == 0 ||
                    table.Scope.Client.IsEmpty || table.Scope.Dpi == 0 || !table.IsCurrent(target) ||
                    table.IsCurrent(other) || table.IsCurrent(desktop) || !table.Names.Contains("Popup action") ||
                    table.Names.Length != ControlSnapshot.NameLimit || table.Obstacles.Length != ControlSnapshot.ObstacleLimit)
                    throw new InvalidOperationException("Lost ranked controls in a crowded window");
                var popupTable = target.Controls(ct,Save,true);
                if (!popupTable.Complete || popupTable.Names is not [Save] ||
                    popupTable.Visited >= 100 || popupTable.Ordinal(Point,2,true).Origin is not { Total:2, Rank:2 })
                    throw new InvalidOperationException($"Popup query lost its scope, visited={popupTable.Visited}");
                Console.WriteLine($"PASS / popup-only query visited {popupTable.Visited} vs {table.Visited} nodes in {popupTable.Elapsed.TotalMilliseconds:F0} ms");
                Geometry(table.Scope);
                foreach (var excluded in new[] { "Secret descendant", "Credential", "private edit content", "Outside scope" })
                    if (table.Points(new(DesktopAction.Point, excluded)).Length != 0)
                        throw new InvalidOperationException("Sensitive or foreign control collected");
                if (table.Points(new(DesktopAction.Point, "Editor label")).Length != 1 ||
                    DesktopTarget.ForDesktop(0).CueNames(ct).Length != 0)
                    throw new InvalidOperationException("Expected field metadata only");
                var match = target.Ordinal(Save, 2, true, Point.Shape, Point.Note, ct);
                var upper = target.Adjacent(match, true, true, ct);
                var lower = target.Adjacent(upper, false, true, ct);
                var expected = AutomationElement.FromHandle(main).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "second"));
                if (!match.ReadOnly || !match.Id.SequenceEqual(expected.GetRuntimeId()) ||
                    match.Bounds != expected.Current.BoundingRectangle || !lower.Id.SequenceEqual(match.Id) ||
                    upper.Bounds.Top >= lower.Bounds.Top || lower.Command != Point || table.Version >= target.Controls(ct).Version ||
                    desktop.Revalidate(match, true, ct) || other.Revalidate(match, true, ct))
                    throw new InvalidOperationException("Wrong inline popup mark");
                Reject(() => target.Locate(new(DesktopAction.Click, Save), ct));
                Reject(() => target.Locate(Point, ct));
                await Change("reveal");
                if (target.Revalidate(match, true, ct)) throw new InvalidOperationException("Changed reading order");
                await Change("hide");
                await Change("close");
                if (target.Revalidate(match, true, ct) || target.Locate(Point, ct).Bounds == match.Bounds)
                    throw new InvalidOperationException("Closed popup still active");
                Reject(() => target.Ordinal(Save, 1, true, Point.Shape, null, ct));
                await Change("open");
                var fresh = target.Ordinal(Save, 2, true, Point.Shape, Point.Note, ct);
                await Change("shift");
                if (table.IsCurrent(target) || frame.IsClientCurrent(target) || target.Revalidate(fresh, true, ct))
                    throw new InvalidOperationException("Window moved but annotation survived");
                await CheckMonitors(target, ct);
                await Change("overflow");
                // The child finishing WPF layout does not imply that the
                // cross-process UIA provider has published the new grid.
                await Published(target, "overflow-end", ct);
                var partial = target.Controls(ct);
                // Require a useful prefix on the first read, even when the
                // entire sibling list could not be acquired in time.
                Console.WriteLine($"Truncated table {partial.Visited} visited, {partial.Names.Length} labels, " +
                    $"{partial.Obstacles.Length} obstacles, {partial.Elapsed.TotalMilliseconds:F0} ms, complete {partial.Complete}");
                if (partial.Complete || partial.Visited is < 1 or > ControlReader.NodeLimit || partial.Names.Length == 0 ||
                    partial.Obstacles.Length == 0) throw new InvalidOperationException("Unexpected traversal budget");
                Reject(() => partial.Ordinal(Point, 1, true));
                Reject(() => partial.Points(new(DesktopAction.Point, partial.Names[0])));
                await Change("close");
                Console.WriteLine("PASS / inline popup, ordered controls, hidden duplicate, desktop scope, " +
                    "stale marks withdrawn, truncated traversal rejected, zero writes");
            }, ct).WaitAsync(ct);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    delegate bool Monitor(nint screen, nint dc, ref Native.Box box, nint data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(nint dc, nint clip, Monitor visit, nint data);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(nint screen, int type, out uint x, out uint y);

    static async Task CheckMonitors(DesktopTarget target, CancellationToken ct)
    {
        var current = target.Controls(ct);
        Native.Box? destination = null;
        bool Inspect(nint handle, nint dc, ref Native.Box box, nint data)
        {
            if (GetDpiForMonitor(handle, 0, out var dpi, out _) == 0 && dpi != current.Scope.Dpi)
                destination = box;
            return true;
        }
        if (!EnumDisplayMonitors(0, 0, Inspect, 0)) throw new InvalidOperationException("Monitor enumeration failed");
        if (destination is not { } screen)
        {
            Console.WriteLine("SKIP / physical DPI transition requires displays with different scaling");
            return;
        }
        if (!Native.SetWindowPos(target.Handle, 0, screen.Left + 15, screen.Top + 15, 0, 0, 0x15))
            throw new InvalidOperationException("Could not move fixture across monitors");
        await Task.Delay(400, ct);
        if (current.IsCurrent(target) || current.Scope.Dpi == target.Controls(ct).Scope.Dpi)
            throw new InvalidOperationException("Physical DPI change was not observed");
        Console.WriteLine("PASS / actual monitor DPI change invalidated the original control table");
    }
}
