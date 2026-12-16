using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

// Exercises the actual package through UI Automation on a disposable hosted
// Windows runner. Only synthetic, unsaved documents. Never called by live jobs.
static class FloatingTests
{
    delegate bool Visit(nint window, nint param);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit, nint arg);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint h, StringBuilder name, int capacity);
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window, int flag, out int value, int length);

    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(nint hwnd, int mode);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(WindowNavigation.Point p);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, MouseInput[] data, int size);

    [DllImport("user32.dll", EntryPoint = "SendInput")]
    static extern uint SendKeys(uint count, KeyboardInput[] data, int size);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct KeyboardInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Code;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }

    static async Task FirstLaunch(int owner)
    {
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess) throw new InvalidOperationException();
        var field = await Wait(owner,"Key");
        var memory = (TogglePattern)(await Wait(owner,"Remember")).GetCurrentPattern(TogglePattern.Pattern);
        if (!field.Current.IsPassword || memory.Current.ToggleState != ToggleState.Off ||
            Find(owner,"WindowsList") != null || Find(owner,"DayDemo") != null || Find(owner,"OpenBar") != null)
            throw new InvalidOperationException("Expected first-run model setup only");
        field.SetFocus();
        await Task.Delay(120);
        // Non-credential fixture entered locally. Never activate a network session.
        var strokes = "sk-groundfly-invalid-offline-test".SelectMany(c=>new[]{
            new KeyboardInput { Type=1, Scan=c, Flags=4 },new KeyboardInput { Type=1, Scan=c, Flags=6 }
        }).ToArray();
        GetWindowThreadProcessId(GetForegroundWindow(),out var pid);
        if (pid!=owner || !field.Current.HasKeyboardFocus ||
            SendKeys((uint)strokes.Length,strokes,Marshal.SizeOf<KeyboardInput>())!=strokes.Length)
            throw new InvalidOperationException("First-run setup must own keyboard focus");
        await Task.Delay(160);
        await Click(owner,"SaveSetup");
        await Wait(owner,"OpenBar");
        if (Find(owner,"WindowsList") != null || Find(owner,"DayDemo") != null)
            throw new InvalidOperationException("Unexpected window picker or example gallery");
        Console.WriteLine("PASS / normal package starts at one key then opens the dock without a window picker or example");
    }

    static async Task Press(int owner, ushort key)
    {
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || key is not (0x0d or 0x1b))
            throw new InvalidOperationException();
        var field = await Wait(owner, "Command");
        field.SetFocus();
        await Task.Delay(45);
        var focused = AutomationElement.FocusedElement;
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        if (pid != owner || focused == null || focused.Current.ProcessId != owner ||
            focused.Current.AutomationId != "Command" || !focused.Current.HasKeyboardFocus ||
            SendKeys(2,[new() { Type=1, Code=key }, new() { Type=1, Code=key, Flags=2 }],
                Marshal.SizeOf<KeyboardInput>()) != 2) throw new InvalidOperationException("Command did not own keyboard focus");
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct MouseInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(20)] public uint Flags;
    }

    internal static async Task MoveTo(int owner, int x, int y)
    {
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess) throw new InvalidOperationException();
        var point = new WindowNavigation.Point { X=x, Y=y };
        GetWindowThreadProcessId(WindowFromPoint(point), out int pid);
        if (pid != owner || !WindowNavigation.GetCursorPos(out var from))
            throw new InvalidOperationException("Unexpected mouse target");
        var move = Stopwatch.StartNew();
        double duration = Math.Clamp(150 + Math.Sqrt(Math.Pow(x-from.X, 2) + Math.Pow(y-from.Y, 2)) * .18, 175, 280);
        while (true)
        {
            var t = Math.Min(1, move.Elapsed.TotalMilliseconds / duration);
            var fraction = t*t*(3-2*t);
            if (!SetCursorPos(from.X + (int)Math.Round((x-from.X)*fraction),from.Y+(int)Math.Round((y-from.Y)*fraction)))
                throw new InvalidOperationException("No cursor movement");
            if (t >= 1) break;
            await Task.Delay(10);
        }
    }

    // InvokePattern alone is not a foreground input event. Restrict each
    // click to the expected test process on a disposable offline runner.
    internal static async Task ClickAt(int owner, int x, int y, Stopwatch? click = null)
    {
        await MoveTo(owner, x, y);
        await Task.Delay(80);
        GetWindowThreadProcessId(WindowFromPoint(new() { X=x, Y=y }), out int pid);
        click?.Restart();
        if (pid != owner || !WindowNavigation.GetCursorPos(out var actual) || actual.X != x || actual.Y != y ||
            SendInput(2,[new() { Flags=2 }, new() { Flags=4 }],Marshal.SizeOf<MouseInput>()) != 2)
            throw new InvalidOperationException("No controlled mouse click");
    }

    static async Task OpenBar(int pid, nint target)
    {
        var button = await Wait(pid,"OpenBar");
        var bounds = button.Current.BoundingRectangle;
        if (GetForegroundWindow()!=target || bounds.IsEmpty) throw new InvalidOperationException("Missing foreground app");
        var timer = new Stopwatch();
        await ClickAt(pid,(int)(bounds.Left+bounds.Width/2),(int)(bounds.Top+bounds.Height/2), timer);
        var input = await Wait(pid,"Command");
        Console.WriteLine($"Click to keyboard entry observed {timer.ElapsedMilliseconds} ms (includes UIA polling)");
        if (!input.Current.HasKeyboardFocus || Find(pid, "Confirm") != null || Find(pid, "Voice") == null)
            throw new InvalidOperationException("Idle keyboard layout or focus failed");
    }

    // Minimize runner terminals. A minimized startup dialog leaves its
    // title on the desktop, so hide it until the same finally block restores
    // both kinds of windows. Clean() still checks every frame.
    internal static List<nint> ParkRunnerWindows(int[] owners)
    {
        var parked = new List<nint>();
        if (!DayRecorder.Allowed) return parked;
        EnumWindows((h,_) =>
        {
            GetWindowThreadProcessId(h,out int pid);
            if (!owners.Contains(pid) && IsWindowVisible(h) && !IsIconic(h))
            {
                var name = new StringBuilder(100);
                GetClassName(h,name,name.Capacity);
                var windowClass = name.ToString();
                if (windowClass is "CASCADIA_HOSTING_WINDOW_CLASS" or "ConsoleWindowClass" or "#32770")
                    if (ShowWindowAsync(h, windowClass == "#32770" ? 0 : 6)) parked.Add(h);
            }
            return true;
        },0);
        return parked;
    }

    internal static async Task<Process> Launch(string path, params string[] args)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment.Remove("MOSS_API_KEY");
        start.Environment.Remove("DASHSCOPE_API_KEY");
        start.Environment.Remove("DASHSCOPE_BASE_URL");
        var p = Process.Start(start)!;
        for (int i = 0; i < 160; i++)
        {
            p.Refresh();
            if (p.HasExited) break;
            if (p.MainWindowHandle != 0 && new DesktopTarget(p.MainWindowHandle).Pid == p.Id)
            {
                await Task.Delay(300);
                return p;
            }
            await Task.Delay(100);
        }
        throw new InvalidOperationException("No test-owned window");
    }

    static AutomationElement? Find(int process, string id)
    {
        var windows = AutomationElement.RootElement.FindAll(TreeScope.Children,
            new PropertyCondition(AutomationElement.ProcessIdProperty,process));
        foreach (AutomationElement w in windows)
        {
            try
            {
                if (w.Current.IsOffscreen) continue;
                var item = w.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty,id));
                if (item != null && !item.Current.IsOffscreen && item.Current.ProcessId == process) return item;
            }
            catch (ElementNotAvailableException) { }
        }
        return null;
    }

    static async Task<AutomationElement> Wait(int pid, string id, string? name = null)
    {
        for (int i = 0; i < 100; i++)
        {
            var item = Find(pid,id);
            if (item != null && item.Current.IsEnabled && (name == null || item.Current.Name.Contains(name))) return item;
            await Task.Delay(60);
        }
        throw new InvalidOperationException($"Missing control: {id}");
    }

    static async Task Click(int pid, string id)
    {
        var el = await Wait(pid, id);
        if (id is "Confirm" or "Voice")
        {
            var bounds = el.Current.BoundingRectangle;
            await ClickAt(pid,(int)(bounds.Left+bounds.Width/2),(int)(bounds.Top+bounds.Height/2));
        }
        else ((InvokePattern)el.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    static async Task Enter(int pid, string value)
    {
        var field = await Wait(pid,"Command");
        var edit = (ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern);
        var selection = field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)
            ? pattern as TextPattern : null;
        if (selection?.SupportedTextSelection == SupportedTextSelection.None) selection = null;
        // The correction really replaces the proposed command in the bar.
        // Avoid flashing a caret at the beginning of every growing prefix.
        if (selection != null && !string.IsNullOrEmpty(edit.Current.Value))
        {
            selection.DocumentRange.Select();
            await Task.Delay(160);
        }
        var typing = Stopwatch.StartNew();
        for (int index = 1; index <= value.Length; index++)
        {
            edit.SetValue(value[..index]);
            if (selection != null)
            {
                var caret = selection.DocumentRange;
                caret.MoveEndpointByRange(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End);
                caret.Select();
            }
            long remaining = index * 48 - typing.ElapsedMilliseconds;
            if (remaining > 0) await Task.Delay((int)remaining);
        }
        await Task.Delay(170);
        await Press(pid,0x0d);
    }

    static string Text(nint h)
    {
        var edit = AutomationElement.FromHandle(h).FindFirst(TreeScope.Descendants,
            new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)));
        if (edit == null || edit.Current.IsPassword) throw new InvalidOperationException("Missing edit");
        return (edit.TryGetCurrentPattern(TextPattern.Pattern, out var p) ?
            ((TextPattern)p).DocumentRange.GetText(120) : ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).Current.Value).TrimEnd();
    }

    static async Task Front(nint h)
    {
        SetForegroundWindow(h);
        await Task.Delay(400);
        if (GetForegroundWindow() != h) throw new InvalidOperationException("Focus not on the expected test app");
    }

    // Keep sampling off the dispatcher and the thread pool that encodes PNGs.
    internal static Task Record(int[] owners, CancellationToken token, Stopwatch clock, string folder = "desktop") =>
        Task.Factory.StartNew(() => RecordDesktop(owners, token, clock, folder), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

    static async Task RecordDesktop(int[] owners, CancellationToken token, Stopwatch clock, string folder)
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
        int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
        Console.WriteLine($"Hosted desktop dimensions {width} x {height}");
        if (width is < 700 or > 2560 || height is < 520 or > 1600) return;
        GetWindowThreadProcessId(GetShellWindow(), out var shell);
        var skipped = new HashSet<string>();
        bool Clean()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var front);
            if (!owners.Contains(front)) return false;
            return EnumWindows((h,_) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                if (!GetWindowRect(h,out var rect)) return false;
                if (rect.Right <= 0 || rect.Bottom <= 0 || rect.Left >= width || rect.Top >= height ||
                    rect.Right <= rect.Left || rect.Bottom <= rect.Top) return true;
                if (DwmGetWindowAttribute(h,14,out int cloaked,4) == 0 && cloaked != 0) return true;
                GetWindowThreadProcessId(h,out int pid);
                if (owners.Contains(pid)) return true;
                var buf = new StringBuilder(100);
                GetClassName(h,buf,buf.Capacity);
                string name = buf.ToString();
                if (pid == shell && name is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
                if (skipped.Add(name))
                    Console.WriteLine($"Skipped frame with unrelated window class {name}, area {rect.Right - rect.Left} x {rect.Bottom - rect.Top}, shell {pid == shell}");
                return false;
            },0);
        }
        if (folder is not ("desktop" or "spoken-tour")) throw new ArgumentOutOfRangeException(nameof(folder));
        var box = new Box { Right=width, Bottom=height };
        await using var frames = new RecordingFrames(Path.Combine("artifacts", "smoke", folder));
        // Work in thousandths of a frame. Start the next read immediately
        // after an overrun. Allow up to half a frame of timer jitter to
        // recover on the next tick without accumulating a catch-up backlog.
        const int fps = 30, frame = 1000;
        long due = clock.ElapsedMilliseconds * fps;
        while (!token.IsCancellationRequested && clock.ElapsedMilliseconds < 29000)
        {
            DayRecorder.Save(new(), box, Clean, folder, clock, frames);
            long now = clock.ElapsedMilliseconds;
            due = Math.Max(due + frame, now * fps - frame / 2);
            int wait = (int)(due / fps - now);
            if (wait > 0 && token.WaitHandle.WaitOne(wait)) break;
        }
    }

    internal static async Task<int> Run()
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return 2;
        var path = Environment.GetEnvironmentVariable("GROUNDFLY_PACKAGED_TEST")!;
        using var practice = await Launch(path, "--practice");
        using var note = await Launch(Path.Combine(Environment.SystemDirectory, "notepad.exe"));
        using var home = await Launch(path);
        using var finish = new CancellationTokenSource();
        Task record = Task.CompletedTask;
        var owners = new[] { home.Id, note.Id, practice.Id };
        var parked = ParkRunnerWindows(owners);
        try
        {
            var editor = note.MainWindowHandle;
            var other = practice.MainWindowHandle;
            var work = WorkArea(editor);
            if (Text(editor).Length != 0 || !practice.MainWindowTitle.StartsWith("会议便笺"))
                throw new InvalidOperationException("Expected blank synthetic windows");
            int w = (int)work.Width, h = (int)work.Height;
            SetWindowPos(other,0,Math.Max(2,w - 862),28,Math.Min(w-14,818),Math.Min(h-96,600),0x10);
            SetWindowPos(editor,0,26,Math.Max(42,(h-475)/2),Math.Min(818,w-58),Math.Min(480,h-120),0x10);
            await Front(home.MainWindowHandle);
            await FirstLaunch(home.Id);
            await Front(editor);
            var mic = (TogglePattern)(await Wait(home.Id, "Voice")).GetCurrentPattern(TogglePattern.Pattern);
            if (mic.Current.ToggleState != ToggleState.Off) throw new InvalidOperationException("Unexpected capture state");
            await Click(home.Id,"Voice");
            await Wait(home.Id,"ShareOnce");
            await Wait(home.Id,"Heading","整个桌面");
            await Click(home.Id,"Decline");
            await Wait(home.Id,"Command");
            await Press(home.Id,0x1b);
            await Wait(home.Id,"OpenBar");
            await Front(editor);
            Console.WriteLine("PASS / Voice previews the entire desktop once, cancel restores typing and Escape restores standby");
            parked.AddRange(ParkRunnerWindows(owners));
            await Task.Delay(400);
            if (!SetCursorPos((int)(w*.35),(int)(h*.58))) throw new InvalidOperationException();
            await Task.Delay(300);
            var clock = Stopwatch.StartNew();
            void Mark(string stage) => Console.WriteLine($"Desktop {clock.ElapsedMilliseconds} ms  {stage}");
            record = Record(owners, finish.Token, clock);
            await Task.Delay(500);
            await OpenBar(home.Id,editor);
            Mark("Notepad command bar ready");
            await Task.Delay(230);
            await Enter(home.Id,"输入 周四上午 10 点开设计评审");
            await Wait(home.Id,"Confirm");
            if (Text(editor).Length!=0 || Find(home.Id,"ActionLabel") != null ||
                Find(home.Id,"Voice") != null) throw new InvalidOperationException("Premature edit or duplicate review");
            Mark("first title awaiting confirmation");
            await Task.Delay(830);
            const string revised = "设计评审改到周五下午 3 点，记得带上新版本。";
            await Enter(home.Id,"输入 " + revised);
            await Wait(home.Id,"Confirm");
            if (Text(editor).Length!=0 || Find(home.Id,"ActionLabel") != null)
                throw new InvalidOperationException("Old preview committed or repeated next command");
            Mark("revised title awaiting confirmation");
            await Task.Delay(920);
            await Click(home.Id,"Confirm");
            Mark("confirmed revised title");
            var readback = Stopwatch.StartNew();
            while (Text(editor) != revised)
            {
                if (readback.ElapsedMilliseconds > 2000) throw new InvalidOperationException("Notepad readback failed");
                await Task.Delay(35);
            }
            Mark("Notepad readback verified");
            await Task.Delay(830);
            if (!GetWindowRect(other,out var bounds)) throw new InvalidOperationException("Lost practice window");
            await ClickAt(practice.Id,bounds.Left+132,bounds.Top+15);
            await Task.Delay(280);
            if (GetForegroundWindow() != other) throw new InvalidOperationException("Failed to switch apps");
            Mark("practice foreground");
            await Wait(home.Id,"OpenBar");
            await Task.Delay(180);
            await OpenBar(home.Id,other);
            await Enter(home.Id,"指引 会议主题：先填写会议名称；显示议程：按需勾选；指向 预览：最后查看效果");
            await Wait(home.Id,"Placeholder","3 个位置");
            Mark("three guidance marks visible");
            await Task.Delay(2300);
            if (Find(home.Id,"Confirm") != null ||
                !(await Wait(home.Id,"Placeholder")).Current.Name.Contains("3 个位置"))
                throw new InvalidOperationException("Expected three passive annotations");
            await Press(home.Id,0x1b);
            await Wait(home.Id,"OpenBar");
            Mark("standby");
            await Task.Delay(350);
            if (Text(editor) != revised || Text(other).Length != 0)
                throw new InvalidOperationException("Cross-window mutation");
            Console.WriteLine("PASS / packaged floating dock, a corrected preview, real Notepad readback and passive second-window guidance");
            return 0;
        }
        finally
        {
            finish.Cancel();
            try { await record; }
            finally
            {
                foreach (var h in parked) ShowWindowAsync(h,9);
                foreach (var p in new[] { home, practice, note }) if (!p.HasExited) p.Kill();
            }
        }
    }
}
