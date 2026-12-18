using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Groundfly.Windows;
using static Groundfly.Windows.Native;

// Exercises the typed fixture through UI Automation on a disposable hosted
// Windows runner. Only synthetic, unsaved documents. Never called by live jobs.
static partial class FloatingTests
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

    // Crop only the typed fixture window on the same isolated desktop
    // used by RecordDesktop. The setup snapshot precedes all keyboard input.
    static async Task Snapshot(int owner, Func<bool> clean, string name, AutomationElement item,
        AutomationElement? last = null)
    {
        await Task.Delay(180);
        var bounds = item.Current.BoundingRectangle;
        var h = WindowFromPoint(new() { X=(int)(bounds.Left+bounds.Width/2), Y=(int)(bounds.Top+bounds.Height/2) });
        GetWindowThreadProcessId(h,out var pid);
        if (pid != owner || !GetWindowRect(h,out var box) || !box.Rect.Contains(bounds))
            throw new InvalidOperationException($"Expected a visible test-owned window for {name}");
        if (last != null)
            box.Right = Math.Min(box.Right,(int)Math.Ceiling(last.Current.BoundingRectangle.Right+bounds.Height*.48));
        var top = new WindowNavigation.Point { X=box.Left, Y=box.Top };
        var size = new Box { Right=box.Right-box.Left, Bottom=box.Bottom-box.Top };
        var file = Path.Combine("artifacts","smoke","dock","000000.png");
        for (int i=0; i<8; i++)
        {
            DayRecorder.Save(top,size,()=>IsWindowVisible(h) && clean(),"dock",new Stopwatch());
            if (File.Exists(file))
            {
                File.Move(file, Path.Combine("artifacts","smoke",name+".png"), true);
                return;
            }
            await Task.Delay(100);
        }
        throw new InvalidOperationException($"No isolated snapshot for {name}");
    }

    // Accessibility can report a layout change one frame before the
    // compositor updates the hit map of a layered window. Check both.
    static async Task WaitHit(int owner, double x, double y, bool visible)
    {
        var point = new WindowNavigation.Point { X=(int)x, Y=(int)y };
        for (int i=0; i<40; i++)
        {
            GetWindowThreadProcessId(WindowFromPoint(point),out var pid);
            if ((pid == owner) == visible) return;
            await Task.Delay(30);
        }
        throw new InvalidOperationException(visible ? "Dock did not become clickable" : "Collapsed wing intercepted a click");
    }

    static async Task Hover(int owner, bool configured = true)
    {
        var wing = (await Wait(owner,"OpenBar")).Current.BoundingRectangle;
        var x = (int)(wing.Left+wing.Width/2);
        var y = (int)(wing.Top+wing.Height/2);
        await WaitHit(owner,x,y,true);
        await MoveTo(owner,x,y);
        await Wait(owner,"ConfigDock",configured ? "设置" : "配置");
        var exit = (await Wait(owner,"ExitDock","退出 Groundfly")).Current.BoundingRectangle;
        await WaitHit(owner,exit.Left+exit.Width/2,exit.Top+exit.Height/2,true);
        if (!configured)
        {
            if (Find(owner,"Voice") != null) throw new InvalidOperationException("Microphone before setup");
            return;
        }
        var mic = (await Wait(owner,"Voice")).Current.BoundingRectangle;
        if (mic.Right > exit.Left || wing != (await Wait(owner,"OpenBar")).Current.BoundingRectangle)
            throw new InvalidOperationException("Dock shifted or exit overlaps the microphone");
        await WaitHit(owner,mic.Left+mic.Width/2,mic.Top+mic.Height/2,true);
    }

    // A session-only placeholder. Never submit a request or persist it.
    static async Task SaveSyntheticSetup(int owner, AutomationElement field, System.Windows.Rect location)
    {
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || !field.Current.IsPassword ||
            ((TogglePattern)(await Wait(owner,"Remember")).GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState != ToggleState.Off)
            throw new InvalidOperationException("Setup must have masked, session-only credentials");
        field.SetFocus();
        await Task.Delay(120);
        var strokes = DummyKey.SelectMany(c=>new[]{
            new KeyboardInput { Type=1, Scan=c, Flags=4 },new KeyboardInput { Type=1, Scan=c, Flags=6 }
        }).ToArray();
        GetWindowThreadProcessId(GetForegroundWindow(),out var pid);
        if (pid!=owner || !field.Current.HasKeyboardFocus ||
            SendKeys((uint)strokes.Length,strokes,Marshal.SizeOf<KeyboardInput>())!=strokes.Length)
            throw new InvalidOperationException("First-run setup must own keyboard focus");
        // InvokePattern does not move the pointer off the old Config
        // button. A real hover there immediately replaces the hint.
        if (!SetCursorPos((int)location.Left, (int)(location.Bottom + location.Height * 2)))
            throw new InvalidOperationException("Could not move clear of the returning dock");
        var address = await Wait(owner,"Base");
        ((ValuePattern)address.GetCurrentPattern(ValuePattern.Pattern)).SetValue(
            "https://llm-example.cn-beijing.maas.aliyuncs.com/compatible-mode/v1");
        await Task.Delay(160);
        await Click(owner,"SaveSetup");
    }

    static async Task FirstLaunch(int owner, int[] owners, nint editor)
    {
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess) throw new InvalidOperationException();
        var clean = FrameGuard(owners,GetSystemMetrics(0),GetSystemMetrics(1));
        var location = (await Wait(owner,"OpenBar")).Current.BoundingRectangle;
        bool introduced = false;

        async Task CheckDock(bool configured)
        {
            var wing = (await Wait(owner,"OpenBar")).Current.BoundingRectangle;
            if (wing.IsEmpty || location != wing ||
                new[] { "Key", "MossKey", "WindowsList", "DayDemo", "Command", "ShareOnce" }.Any(id => Find(owner,id) != null))
                throw new InvalidOperationException("Expected only the stationary, idle dock");
            if (!SetCursorPos((int)wing.Left,(int)(wing.Bottom+wing.Height*2)))
                throw new InvalidOperationException("Could not leave the dock");
            for (int i=0; i<30 && Find(owner,"ExitDock") != null; i++) await Task.Delay(40);
            if (!configured) await Wait(owner,"ConfigDock","配置");
            else
            {
                // Leaving the wing must expose the underlying app again,
                // including the pixels previously occupied by the buttons.
                await WaitHit(owner,wing.Right+wing.Width,wing.Top+wing.Height/2,false);
                if (Find(owner,"ConfigDock") != null)
                    throw new InvalidOperationException("Settings remained exposed after collapse");
            }
            if (Find(owner,"ExitDock") != null || Find(owner,"Voice") != null || Find(owner,"DockGuide") != null)
                throw new InvalidOperationException("Unexpected controls or setup hint at rest");
        }

        async Task<AutomationElement> Setup()
        {
            await Click(owner,"ConfigDock");
            var field = await Wait(owner,"Key");
            var memory = (TogglePattern)(await Wait(owner,"Remember")).GetCurrentPattern(TogglePattern.Pattern);
            if (!field.Current.IsPassword || memory.Current.ToggleState != ToggleState.Off ||
                Find(owner,"Moss") != null || Find(owner,"MossKey") != null || Find(owner,"Model") != null ||
                Find(owner,"Qwen") == null || Find(owner,"OpenBar") != null || Find(owner,"Pace") != null)
                throw new InvalidOperationException("Expected the short setup dialog after a click");
            return field;
        }

        async Task ConfigureForSession()
        {
            AutomationElement? original = null;
            AutomationElement field;
            if (introduced)
            {
                // Exercise setup from the composer after clearing the first
                // session. The same command field should remain available.
                await Front(editor);
                await OpenBar(owner,editor);
                original = await Wait(owner,"Command");
                await Click(owner,"Voice");
                field = await Wait(owner,"Key");
                if (!field.Current.IsPassword) throw new InvalidOperationException("Expected protected input");
            }
            else field = await Setup();
            await SaveSyntheticSetup(owner, field, location);
            if (!introduced)
            {
                introduced = true;
                var wing = await Wait(owner,"OpenBar");
                var guide = await Wait(owner,"DockGuide","悬停翼标，点麦克风");
                var text = guide.Current.BoundingRectangle;
                if (!guide.Current.Name.Contains("打开记事本") ||
                    wing.Current.BoundingRectangle != location || text.Left < location.Right ||
                    text.IsEmpty || text.Bottom > location.Bottom + 1 || Find(owner,"Voice") != null ||
                    Find(owner,"Command") != null || Find(owner,"Key") != null)
                    throw new InvalidOperationException("Setup hint moved the dock or opened a command");
                await Snapshot(owner,clean,"dock-guide",wing,guide);
                for (int i=0; i<50 && Find(owner,"DockGuide") != null; i++) await Task.Delay(80);
            }
            else
            {
                var ready = await Wait(owner,"Voice","开启语音");
                var command = await Wait(owner,"Command");
                if (original == null || !Automation.Compare(original,command) || Find(owner,"ShareOnce") != null ||
                    ((TogglePattern)ready.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState != ToggleState.Off)
                    throw new InvalidOperationException("Saving setup replaced the composer or started a share");
                ((ValuePattern)command.GetCurrentPattern(ValuePattern.Pattern)).SetValue("打开记事本");
                await Wait(owner,"WindowTask");
                await Press(owner,0x1b);
                await Wait(owner,"OpenBar");
                Console.WriteLine("PASS / setup enabled voice and step controls immediately without starting a session");
            }
            await CheckDock(true);
        }

        // Quick start belongs to the voice-only package. The test host
        // exposes the old command surface exclusively under --typed-fixture.
        if (Find(owner,"QuickStartTitle") != null || GetForegroundWindow() != editor)
            throw new InvalidOperationException("Typed fixture displayed the guide or took focus");
        await CheckDock(false);
        await Snapshot(owner,clean,"dock-new",await Wait(owner,"OpenBar"),await Wait(owner,"ConfigDock"));
        await Hover(owner,false);
        await Snapshot(owner,clean,"dock-new-hover",await Wait(owner,"OpenBar"),await Wait(owner,"ExitDock"));

        // Open the composer on the same editor. A microphone tap with no
        // key leads to setup, not an error requiring Esc and a second tap.
        await Front(editor);
        await OpenBar(owner,editor);
        var composer = await Wait(owner,"Command");
        await Wait(owner,"Voice","配置语音");
        await Click(owner,"Voice");
        var noKey = await Wait(owner,"Key");
        noKey.SetFocus();
        await Task.Delay(80);
        GetWindowThreadProcessId(GetForegroundWindow(),out int focused);
        if (focused != owner || !noKey.Current.HasKeyboardFocus || !noKey.Current.IsPassword)
            throw new InvalidOperationException("Escape requires focus on the empty setup field");
        SendEscape();
        for (int i=0; i<50 && Find(owner,"Key") != null; i++) await Task.Delay(40);
        var returned = await Wait(owner,"Command");
        if (!Automation.Compare(composer,returned) || Find(owner,"Key") != null || Find(owner,"ShareOnce") != null ||
            Find(owner,"QuickStartTitle") != null || Text(editor).Length != 0)
            throw new InvalidOperationException("Closing setup replaced the composer, shared or changed the target");
        await Press(owner,0x1b);
        await Wait(owner,"OpenBar");
        await CheckDock(false);
        Console.WriteLine("PASS / cancelling setup in the typed fixture returned to the same composer");

        await Hover(owner,false);
        var empty = await Setup();
        await Snapshot(owner,clean,"dock-setup",empty);
        await Click(owner,"CancelSetup");
        await CheckDock(false);
        await ConfigureForSession();
        await Front(editor);
        var mini = await Wait(owner,"OpenBar");
        await Snapshot(owner,clean,"dock-mini",mini,mini);
        await Hover(owner);
        var hovered = await Wait(owner,"OpenBar");
        var mic = await Wait(owner,"Voice");
        if (GetForegroundWindow() != editor || hovered.Current.BoundingRectangle != location ||
            ((TogglePattern)mic.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState != ToggleState.Off)
            throw new InvalidOperationException("Hover moved the wing, took focus or enabled voice");
        var exit = await Wait(owner,"ExitDock");
        await Snapshot(owner,clean,"dock-hover",hovered,exit);
        var button = exit.Current.BoundingRectangle;
        await CheckDock(true);
        await WaitHit(owner,button.Left+button.Width/2,button.Top+button.Height/2,false);
        await Hover(owner);
        await Click(owner,"ConfigDock");
        await Wait(owner,"Pace");
        if (Find(owner,"Model") != null || Find(owner,"Moss") != null || Find(owner,"MossKey") != null)
            throw new InvalidOperationException("Unexpected provider choice in the typed fixture");
        await Click(owner,"CancelSetup");
        await CheckDock(true);
        await Hover(owner);
        await Click(owner,"ConfigDock");
        // Never remove a user's saved profile, even on a misconfigured runner.
        var clear = await Wait(owner,"ClearSetup","清除本次配置");
        ((InvokePattern)clear.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        await CheckDock(false);
        await ConfigureForSession();
        Console.WriteLine("PASS / dock-only launch, explicit setup, stationary hover, click-through, cancellation and reconfiguration");
    }

    static async Task Press(int owner, ushort key, bool shift = false)
    {
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || key is not (0x0d or 0x1b))
            throw new InvalidOperationException();
        var field = await Wait(owner, "Command");
        field.SetFocus();
        await Task.Delay(45);
        KeyboardInput[] keys = shift ?
            [new() { Type=1, Code=0x10 }, new() { Type=1, Code=key }, new() { Type=1, Code=key, Flags=2 }, new() { Type=1, Code=0x10, Flags=2 }] :
            [new() { Type=1, Code=key }, new() { Type=1, Code=key, Flags=2 }];
        var focused = AutomationElement.FocusedElement;
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        if (pid != owner || focused == null || focused.Current.ProcessId != owner ||
            focused.Current.AutomationId != "Command" || !focused.Current.HasKeyboardFocus ||
            SendKeys((uint)keys.Length,keys,Marshal.SizeOf<KeyboardInput>()) != keys.Length) throw new InvalidOperationException("Command did not own keyboard focus");
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct MouseInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int Dx;
        [FieldOffset(20)] public uint Flags;
    }

    internal static void MoveDuringSpeech(DesktopTarget owner)
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            !Environment.Is64BitProcess || GetForegroundWindow()!=owner.Handle ||
            !InputSurface.Available(owner.Handle) ||
            SendInput(1,[new() { Flags=1, Dx=2 }],Marshal.SizeOf<MouseInput>())!=1)
            throw new InvalidOperationException("Unable to move the pointer on the isolated desktop");
    }

    internal static void SettingsEscape(DesktopTarget settings)
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            !Environment.Is64BitProcess || SystemTextSize.SettingsProcess(settings)==0 ||
            !InputSurface.Available(settings.Handle) || GetForegroundWindow()!=settings.Handle)
            throw new InvalidOperationException("Unexpected Settings focus");
        SendEscape();
    }

    static void SendEscape()
    {
        var up = new KeyboardInput { Type=1, Code=0x1b, Flags=2 };
        var size = Marshal.SizeOf<KeyboardInput>();
        var sent = SendKeys(2,[new() { Type=1, Code=0x1b },up],size);
        if (sent == 1) SendKeys(1,[up],size);
        if (sent != 2) throw new InvalidOperationException("Failed to press Escape");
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

    const string DummyKey = "sk-groundfly-invalid-offline-test";

    static Process Start(string path, string[] args, out bool dock)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment.Remove("MOSS_API_KEY");
        start.Environment.Remove("DASHSCOPE_API_KEY");
        start.Environment.Remove("DASHSCOPE_BASE_URL");
        dock = args.Length == 0 && path == TypedFixture;
        if (dock)
        {
            start.Environment.Remove("GROUNDFLY_PROVIDER");
            start.Environment.Remove("GROUNDFLY_REGION");
            start.Environment.Remove("GROUNDFLY_MODEL");
            ConfigureTypedFixture(start);
        }
        return Process.Start(start) ?? throw new InvalidOperationException("Fixture did not start");
    }

    internal static async Task<Process> Launch(string path, params string[] args)
    {
        var p = Start(path,args,out var dock);
        for (int i = 0; i < 160; i++)
        {
            p.Refresh();
            if (p.HasExited) break;
            // A non-activating tool window need not have a process main HWND.
            if (dock ? Find(p.Id,"ConfigDock") != null :
                p.MainWindowHandle != 0 && new DesktopTarget(p.MainWindowHandle).Pid == p.Id)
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
        if (id is "Confirm" or "Voice" or "ConfigDock" or "ExitDock" or "OpenBar" or "QuickVoice" or "CloseQuickStart")
        {
            var bounds = el.Current.BoundingRectangle;
            var x = (int)(bounds.Left+bounds.Width/2);
            var y = (int)(bounds.Top+bounds.Height/2);
            await WaitHit(pid,x,y,true);
            await ClickAt(pid,x,y);
        }
        else ((InvokePattern)el.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }

    static async Task Enter(int pid, string value, bool manual = false)
    {
        var field = await Wait(pid,"Command");
        var edit = (ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern);
        if (!DayRecorder.Allowed || !Environment.Is64BitProcess || value.Any(char.IsControl))
            throw new InvalidOperationException("Expected short synthetic input");
        field.SetFocus();
        await Task.Delay(70);
        if (!string.IsNullOrEmpty(edit.Current.Value))
        {
            if (!field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || pattern is not TextPattern selection ||
                selection.SupportedTextSelection == SupportedTextSelection.None)
                throw new InvalidOperationException("The previous command must be selectable");
            selection.DocumentRange.Select();
            await Task.Delay(160);
        }
        var bar = GetForegroundWindow();
        GetWindowThreadProcessId(bar,out var owner);
        if (owner != pid || !field.Current.HasKeyboardFocus || field.Current.IsPassword)
            throw new InvalidOperationException("Only type into the typed fixture command field");
        // Let Windows handle text entry and caret advancement. Replacing
        // the full value and selecting a range on each keystroke introduces
        // several cross-process calls per character and visibly jumps the caret.
        var typing = Stopwatch.StartNew();
        for (int i=0; i<value.Length; i++)
        {
            if (bar != GetForegroundWindow() || SendKeys(2,
                [new() { Type=1, Scan=value[i], Flags=4 }, new() { Type=1, Scan=value[i], Flags=6 }],
                Marshal.SizeOf<KeyboardInput>()) != 2) throw new InvalidOperationException("Interrupted typing");
            var remaining = (i+1)*65 - typing.ElapsedMilliseconds;
            if (remaining > 0) await Task.Delay((int)remaining);
        }
        for (int i=0; i<20 && edit.Current.Value != value; i++) await Task.Delay(50);
        if (edit.Current.Value != value || !field.Current.HasKeyboardFocus)
            throw new InvalidOperationException("Unexpected command after physical input");
        Console.WriteLine($"Typed {value.Length} test characters in {typing.ElapsedMilliseconds} ms");
        await Task.Delay(110);
        await Press(pid,0x0d,manual);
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
        var clean = FrameGuard(owners,width,height);
        if (folder is not ("desktop" or "spoken-tour")) throw new ArgumentOutOfRangeException(nameof(folder));
        var box = new Box { Right=width, Bottom=height };
        await using var frames = new RecordingFrames(Path.Combine("artifacts", "smoke", folder));
        // Work in thousandths of a frame. Start the next read immediately
        // after an overrun. Allow up to half a frame of timer jitter to
        // recover on the next tick without accumulating a catch-up backlog.
        const int fps = 30, frame = 1000;
        long due = clock.ElapsedMilliseconds * fps;
        while (!token.IsCancellationRequested && clock.ElapsedMilliseconds < 47000)
        {
            DayRecorder.Save(new(), box, clean, folder, clock, frames);
            long now = clock.ElapsedMilliseconds;
            due = Math.Max(due + frame, now * fps - frame / 2);
            int wait = (int)(due / fps - now);
            if (wait > 0 && token.WaitHandle.WaitOne(wait)) break;
        }
    }

    static Func<bool> FrameGuard(int[] owners,int width,int height)
    {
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
        return Clean;
    }

    // Register on the calling thread and release immediately. The running
    // dock should own both keys, and closing it should free them both.
    static void CheckHotkeys(bool running)
    {
        foreach (uint modifiers in new uint[] { 0x4003, 0x4007 })
        {
            bool available = RegisterHotKey(0,0x4750,modifiers,0x47);
            if (available && !UnregisterHotKey(0,0x4750))
                throw new InvalidOperationException("Could not release the hotkey probe");
            if (available == running)
                throw new InvalidOperationException($"Unexpected shortcut state, dock running={running}, modifiers={modifiers}");
        }
    }

    // Exercise the same native shutdown path on the typed test host and on
    // the shipping app. Each caller supplies its own relaunch operation.
    static async Task ExitLifecycle(Process home, nint editor, Func<Process> restart, Process? practice = null)
    {
        static async Task CleanExit(Process process)
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            if (process.ExitCode != 0) throw new InvalidOperationException($"Unexpected exit code {process.ExitCode}");
        }

        async Task QuitByMouse(Process dock, bool configured)
        {
            CheckHotkeys(true);
            await Hover(dock.Id,configured);
            if (GetForegroundWindow() != editor) throw new InvalidOperationException("Exit control stole focus");
            await Click(dock.Id,"ExitDock");
            await CleanExit(dock);
            CheckHotkeys(false);
            if (GetForegroundWindow() != editor || practice?.HasExited == true)
                throw new InvalidOperationException("Exiting the dock affected the foreground app");
        }

        var idleWing = (await Wait(home.Id,"OpenBar")).Current.BoundingRectangle;
        if (!SetCursorPos((int)idleWing.Left,(int)(idleWing.Bottom + 2*idleWing.Height)))
            throw new InvalidOperationException("Could not move off the wing before relaunch");
        for (int i=0; i<30 && Find(home.Id,"ExitDock") != null; i++) await Task.Delay(40);
        if (Find(home.Id,"DockRunning") != null || Find(home.Id,"ExitDock") != null)
            throw new InvalidOperationException("Expected a quiet dock before second launch");
        using (var duplicate = restart())
        {
            try { await CleanExit(duplicate); }
            finally { if (!duplicate.HasExited) duplicate.Kill(); }
        }
        var signal = (await Wait(home.Id,"DockRunning","已在运行")).Current.BoundingRectangle;
        if (home.HasExited || signal.IsEmpty || signal.Left < idleWing.Right ||
            (await Wait(home.Id,"OpenBar")).Current.BoundingRectangle != idleWing || Find(home.Id,"Command") != null ||
            Find(home.Id,"Key") != null || Find(home.Id,"ShareOnce") != null || GetForegroundWindow() != editor)
            throw new InvalidOperationException("Second launch disturbed the original dock");

        // A press on the cross followed by a drag to Settings does neither.
        await Hover(home.Id);
        if (Find(home.Id,"DockRunning") != null)
            throw new InvalidOperationException("The running hint blocked the dock actions");
        var cross = (await Wait(home.Id,"ExitDock")).Current.BoundingRectangle;
        var config = (await Wait(home.Id,"ConfigDock")).Current.BoundingRectangle;
        int x = (int)(cross.Left+cross.Width/2), y = (int)(cross.Top+cross.Height/2);
        await MoveTo(home.Id,x,y);
        await Task.Delay(80);
        await WaitHit(home.Id,x,y,true);
        int size = Marshal.SizeOf<MouseInput>();
        if (!WindowNavigation.GetCursorPos(out var pointer) || pointer.X != x || pointer.Y != y ||
            SendInput(1,[new() { Flags=2 }],size) != 1)
            throw new InvalidOperationException("Drag did not start over Exit");
        try { await MoveTo(home.Id,(int)(config.Left+config.Width/2),(int)(config.Top+config.Height/2)); }
        finally
        {
            if (SendInput(1,[new() { Flags=4 }],size) != 1) throw new InvalidOperationException("Drag did not end");
        }
        await Task.Delay(200);
        if (home.HasExited || Find(home.Id,"ExitDock") == null || Find(home.Id,"Key") != null ||
            (await Wait(home.Id,"ConfigDock")).Current.BoundingRectangle != config)
            throw new InvalidOperationException("A drag from the cross triggered an action");
        await QuitByMouse(home,true);
        var idle = Stopwatch.StartNew();
        while (idle.ElapsedMilliseconds < 2000)
        {
            foreach (var p in Process.GetProcessesByName("Groundfly"))
                using (p)
                    if (p.Id != practice?.Id && !p.HasExited)
                        throw new InvalidOperationException("Unexpected process after dock exit");
            await Task.Delay(100);
        }
        using var reopened = restart();
        try
        {
            await Wait(reopened.Id,"ConfigDock","配置");
            await Task.Delay(300);
            if (Find(reopened.Id,"QuickStartTitle") != null || Find(reopened.Id,"Key") != null ||
                Find(reopened.Id,"Command") != null || Find(reopened.Id,"ShareOnce") != null)
                throw new InvalidOperationException("The relaunched dock should be idle and unconfigured");
            if (practice != null) await QuitByMouse(reopened,false);
            else
            {
                CheckHotkeys(true);
                await WingMenu(reopened.Id,"ExitMenu");
                await CleanExit(reopened);
                CheckHotkeys(false);
            }
        }
        finally { if (!reopened.HasExited) reopened.Kill(); }
        var host = practice == null ? "published wing" : "typed fixture";
        Console.WriteLine($"PASS / {host} single instance, cancelled exit drag, configured and fresh exit, hotkey release, no restart for 2 s and explicit relaunch");
    }

    internal static async Task<int> Run()
    {
        if (!DayRecorder.Allowed || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return 2;
        var path = TypedFixture;
        using var practice = await Launch(Path.Combine(AppContext.BaseDirectory, "Groundfly.exe"), "--practice");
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
            await Front(editor);
            await FirstLaunch(home.Id,owners,editor);
            await Front(editor);
            // Only the explicitly opened test composer should survive a
            // cancelled voice prompt. A direct wing tap returns to standby.
            await OpenBar(home.Id,editor);
            var before = await Wait(home.Id,"Command");
            var mic = (TogglePattern)(await Wait(home.Id, "Voice")).GetCurrentPattern(TogglePattern.Pattern);
            if (mic.Current.ToggleState != ToggleState.Off) throw new InvalidOperationException("Unexpected capture state");
            var systemState = MicrophoneAccess.Check();
            var grant = Path.Combine(TypedProfile,"desktop-voice.dat");
            if (File.Exists(grant)) throw new InvalidOperationException("Unexpected grant before the first microphone click");
            await Click(home.Id,"Voice");
            if (systemState == Groundfly.Core.MicrophoneIssue.None)
            {
                await Wait(home.Id,"ShareOnce","允许并开始");
                await Wait(home.Id,"Scope","查看整个桌面");
                await Click(home.Id,"Decline");
                Console.WriteLine("PASS / typed fixture first microphone tap offered product permission before capture");
            }
            else
            {
                await Wait(home.Id,"MicrophoneIssue");
                if (Find(home.Id,"ShareOnce") != null || Find(home.Id,"Snapshot") != null)
                    throw new InvalidOperationException("Unexpected capture preview before microphone setup");
                await Click(home.Id,"DismissMicrophoneHelp");
                Console.WriteLine($"PASS / typed fixture Windows microphone help first, {systemState}, no capture or application grant");
            }
            if (!Automation.Compare(before,await Wait(home.Id,"Command")) || File.Exists(grant))
                throw new InvalidOperationException("Cancellation replaced the composer or saved permission");
            await Press(home.Id,0x1b);
            await Wait(home.Id,"OpenBar");
            await Front(editor);
            Console.WriteLine("PASS / cancel restores typing and Escape restores standby");
            parked.AddRange(ParkRunnerWindows(owners));
            await Task.Delay(400);
            if (!SetCursorPos((int)(w*.35),(int)(h*.58))) throw new InvalidOperationException();
            await Task.Delay(300);
            var clock = Stopwatch.StartNew();
            void Mark(string stage) => Console.WriteLine($"Desktop {clock.ElapsedMilliseconds} ms  {stage}");
            record = Record(owners, finish.Token, clock);
            await Task.Delay(500);
            await OpenBar(home.Id,editor);
            await Wait(home.Id,"Placeholder","打开浏览器");
            Mark("Notepad command bar ready");
            await Task.Delay(230);
            await Enter(home.Id,"输入 周四上午 10 点开设计评审",manual:true);
            await Wait(home.Id,"Confirm");
            if (Text(editor).Length!=0 || Find(home.Id,"ActionLabel") != null ||
                Find(home.Id,"Voice") != null) throw new InvalidOperationException("Premature edit or duplicate review");
            Mark("Shift+Enter preview only, first title withheld");
            await Task.Delay(830);
            string revised = "设计评审改到周五下午 3 点，记得带上新版本。";
            await Enter(home.Id,"输入 " + revised);
            Mark("revised title submitted with Enter");
            var readback = Stopwatch.StartNew();
            while (Text(editor) != revised)
            {
                if (readback.ElapsedMilliseconds > 4500 || Text(editor).Length != 0 && Text(editor) != revised ||
                    Find(home.Id,"Confirm") != null)
                    throw new InvalidOperationException("Notepad automatic edit failed or committed the previous text");
                await Task.Delay(35);
            }
            Mark("Notepad readback verified");
            await Wait(home.Id,"Placeholder","已核对");
            revised = await TakeOverNotepad(home.Id,note,editor,revised);
            Mark("Human room edit preserved, caret returned to the start");
            async Task FromPractice()
            {
                if (!GetWindowRect(other,out var bounds)) throw new InvalidOperationException("Lost practice window");
                // The floating command bar may overlap part of this title.
                // Only click an exposed portion and stay away from caption buttons.
                int captionY = bounds.Top+15;
                int captionX = Enumerable.Range(0,12).Select(i=>bounds.Left+66+42*i)
                    .FirstOrDefault(x => x < bounds.Right-180 &&
                        WindowFromPoint(new() { X=x, Y=captionY }) == other);
                if (captionX == 0) throw new InvalidOperationException("No exposed title area on the practice window");
                await ClickAt(practice.Id,captionX,captionY);
                await Task.Delay(280);
                if (GetForegroundWindow() != other) throw new InvalidOperationException("Failed to switch apps");
                Mark("practice foreground");
                await Wait(home.Id,"OpenBar");
                await Task.Delay(180);
                await OpenBar(home.Id,other);
            }

            // Only the test knows where Home left the caret. The product
            // verified key delivery alone, so the next action requires a
            // fresh review even when the requested window is unique.
            await FromPractice();
            await Enter(home.Id,"切换到 Notepad");
            await Wait(home.Id,"Confirm");
            await Wait(home.Id,"ActionLabel","切换到 记事本");
            if (WindowCatalog.Find("Notepad",CancellationToken.None) is not [var only] ||
                only.Handle != editor || only.Pid != note.Id || GetForegroundWindow() == editor)
                throw new InvalidOperationException("Expected a pending switch to the original Notepad");
            await Click(home.Id,"Confirm");
            await Wait(home.Id,"OpenBar");
            if (GetForegroundWindow() != editor || Text(editor) != revised || Text(other).Length != 0)
                throw new InvalidOperationException("Reviewed switch lost focus or changed a document");
            Mark("review after Home completed, Notepad foreground verified");

            // A verified switch restores automatic previews. Check that a
            // later request after passive guidance needs no further click.
            await FromPractice();
            await Enter(home.Id,"指引 会议主题：先填写会议名称；显示议程：按需勾选；指向 预览：最后查看效果");
            var guideAt = Stopwatch.StartNew();
            try { await Wait(home.Id,"Placeholder","3 个位置"); }
            catch (InvalidOperationException)
            {
                // Disposable fixture windows, only synthetic commands.
                Mark($"guide failed after {guideAt.ElapsedMilliseconds} ms, message {Find(home.Id,"Hint")?.Current.Name}");
                throw;
            }
            Mark($"guide resolved after {guideAt.ElapsedMilliseconds} ms");
            Mark("three guidance marks visible");
            await Task.Delay(2300);
            if (Find(home.Id,"Confirm") != null ||
                !(await Wait(home.Id,"Placeholder")).Current.Name.Contains("3 个位置"))
                throw new InvalidOperationException("Expected three passive annotations");
            var typingTop = (await Wait(home.Id,"Command")).Current.BoundingRectangle.Top;
            await Enter(home.Id,"切回记事本");
            Mark("named switch requested with Enter");
            var transition = Stopwatch.StartNew();
            bool stayed = false;
            for (int i=0; i<80 && GetForegroundWindow()!=editor; i++)
            {
                try
                {
                    if (Find(home.Id,"Confirm") != null)
                        throw new InvalidOperationException("Unique window asked for confirmation");
                    if (Find(home.Id,"Hint") is { } message &&
                        message.Current.Name.Contains("Notepad",StringComparison.OrdinalIgnoreCase) &&
                        Find(home.Id,"Command") is { } entry)
                    {
                        var top = entry.Current.BoundingRectangle;
                        if (!top.IsEmpty)
                        {
                            if (Math.Abs(top.Top-typingTop) > 8)
                                throw new InvalidOperationException("App switching moved the floating control");
                            stayed = true;
                        }
                    }
                }
                catch (ElementNotAvailableException) when (GetForegroundWindow() == editor) { }
                await Task.Delay(20);
            }
            Mark($"switch after {transition.ElapsedMilliseconds} ms, stable preview observed {stayed}");
            await Wait(home.Id,"OpenBar");
            for (int i=0; i<30 && GetForegroundWindow()!=editor; i++) await Task.Delay(50);
            if (GetForegroundWindow()!=editor) throw new InvalidOperationException("Named switch did not restore Notepad");
            Mark("named switch verified, dock at rest");
            await Task.Delay(950);
            if (Text(editor) != revised || Text(other).Length != 0)
                throw new InvalidOperationException("Cross-window mutation");
            Console.WriteLine("PASS / typed fixture floating dock, corrected preview, real Notepad readback, manual app change, guidance and automatic switch back");
            finish.Cancel();
            await record;
            // Exercise the shipped command parser and foreground transfer,
            // independently of the replay transport and development host.
            await Front(other);
            await OpenBar(home.Id,other);
            await Enter(home.Id,"请帮我打开记事本");
            await Wait(home.Id,"OpenBar");
            if (GetForegroundWindow() != editor || Text(editor) != revised ||
                WindowCatalog.Find("记事本",CancellationToken.None) is not [var selected] || selected.Handle != editor)
                throw new InvalidOperationException("Open did not reuse the typed fixture's original editor");
            Console.WriteLine("PASS / typed fixture open reused the original Notepad window without changing the document");
            await ExitLifecycle(home,editor,() => Start(path,[],out _),practice);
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
