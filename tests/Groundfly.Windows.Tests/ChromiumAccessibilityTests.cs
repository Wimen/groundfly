using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

// Synthetic Win32 host only. This checks Windows provider requests and fresh
// UIA reads. It cannot establish which accessibility mode any browser chooses.
internal static class ChromiumAccessibilityTests
{
    const string Widget = "Chrome_WidgetWin_1", Renderer = "Chrome_RenderWidgetHostHWND";
    const string Save = "Save draft", Agenda = "Show agenda", Hidden = "Hidden action";
    const uint VisibleChild = 0x50000000;
    delegate nint Proc(nint hwnd, uint message, nuint w, nint l);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public uint Style;
        public nint Callback;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu, Name;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClass(in WindowClass type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateWindowEx(uint ex, string cls, string text, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint DefWindowProc(nint hwnd,uint msg,nuint w,nint l);
    [DllImport("user32.dll")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool EnableWindow(nint hwnd,bool enabled);

    static nint main, render;
    static int rootRequests, rendererRequests;
    static readonly Proc Observe = (hwnd,msg,w,l) =>
    {
        if (msg == 0x003D && unchecked((int)l) == -4) // WM_GETOBJECT, OBJID_CLIENT
        {
            if (hwnd == main) rootRequests++;
            if (hwnd == render) rendererRequests++;
        }
        return DefWindowProc(hwnd,msg,w,l);
    };

    internal static int Fixture()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var instance = GetModuleHandle(null);
        foreach (var name in new[] { Widget, Renderer })
        {
            var cls = new WindowClass { Name = name, Callback = Marshal.GetFunctionPointerForDelegate(Observe), Instance = instance };
            if (RegisterClass(in cls) == 0) throw new InvalidOperationException("Fixture registration failed");
        }
        nint Add(string name, string text, uint style, nint parent, int y, int width, int height)
        {
            var hwnd = CreateWindowEx(0,name,text,style,20,y,width,height,parent,0,instance,0);
            return hwnd != 0 ? hwnd : throw new InvalidOperationException("Fixture window failed");
        }
        main = Add(Widget,"Groundfly accessibility fixture",0x10CF0000,0,35,520,300);
        render = Add(Renderer,"",VisibleChild,main,10,430,170);
        var second = Add(Renderer,"",VisibleChild,main,190,430,24);
        Add("BUTTON",Agenda,VisibleChild|3,render,10,180,30);
        var save = Add("BUTTON",Save,VisibleChild|0x08000000,render,50,180,30);
        Add("BUTTON",Hidden,0x40000000,render,90,180,30);
        Native.SetForegroundWindow(main);
        Console.WriteLine(main.ToInt64());
        _ = Task.Run(async () =>
        {
            try
            {
                while (await Console.In.ReadLineAsync() is { } command)
                {
                    string state = await dispatcher.InvokeAsync(() =>
                    {
                        if (command == "single")
                        {
                            DestroyWindow(second);
                            rootRequests = rendererRequests = 0;
                        }
                        if (command == "enable") EnableWindow(save,true);
                        if (command == "stack")
                        {
                            DestroyWindow(render);
                            render=Add(Renderer,"",VisibleChild,main,10,430,225);
                            second=Add(Renderer,"",VisibleChild,main,10,430,225);
                            if (!Native.SetWindowPos(render,0,20,10,430,225,0x10))
                                throw new InvalidOperationException("Initial fixture order failed");
                            return $"{render} {second}";
                        }
                        if (command=="front" || command=="split")
                        {
                            var width=command=="split" ? 195 : 430;
                            if (!Native.SetWindowPos(second,0,20,10,width,225,0x10))
                                throw new InvalidOperationException("Fixture order failed");
                        }
                        return $"{rootRequests} {rendererRequests}";
                    });
                    Console.WriteLine(state);
                }
            }
            finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
        });
        Dispatcher.Run();
        DestroyWindow(main);
        return 0;
    }

    internal static int Run() => Task.Run(Verify).GetAwaiter().GetResult();

    static async Task<int> Verify()
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
            start.ArgumentList.Add(typeof(ChromiumAccessibilityTests).Assembly.Location);
        start.ArgumentList.Add("--accessibility-fixture");
        foreach (var key in new[] { "MOSS_API_KEY", "DASHSCOPE_API_KEY", "DASHSCOPE_BASE_URL", "GROUNDFLY_PROVIDER" })
            start.Environment.Remove(key);
        using var child = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        async Task<string> Response(string? command = null)
        {
            if (command != null) await child.StandardInput.WriteLineAsync(command);
            return await child.StandardOutput.ReadLineAsync(ct) ?? throw new InvalidDataException("Fixture ended");
        }
        try
        {
            var target = new DesktopTarget((nint)long.Parse(await Response()));
            if (target.Pid != child.Id || Native.GetForegroundWindow() != target.Handle)
                throw new InvalidOperationException("Expected the isolated foreground fixture");
            var scope = ControlScope.Read(target);
            if (ChromiumAccessibility.Prepare(target,scope,ct))
                throw new InvalidOperationException("Ambiguous renderer received a warm-up");
            await Response("single");
            var clock = Stopwatch.StartNew();
            if (!ChromiumAccessibility.Prepare(target,scope,ct,out var attempt))
                throw new InvalidOperationException("Foreground renderer was not probed");
            clock.Stop();
            var counts = (await Response("requests")).Split(' ');
            if (counts is not [_,_] || !int.TryParse(counts[0],out int roots) || !int.TryParse(counts[1],out int renderers))
                throw new InvalidDataException("Expected two native provider request counts");
            string detail = $"root={roots}, renderer={renderers}, elapsed={clock.ElapsedMilliseconds} ms, " +
                $"budget={attempt.BudgetMs} ms, workerReturned={attempt.WorkerReturned}";
            if (roots <= 0 || renderers <= 0)
                throw new InvalidOperationException($"Missing native OBJID_CLIENT request ({detail})");
            if (ChromiumAccessibility.Prepare(target,scope,ct))
                throw new InvalidOperationException($"Repeated warm-up for the same surface ({detail})");
            var names = target.CueNames(ct);
            if (!names.Contains(Agenda) || names.Contains(Save) || names.Contains(Hidden))
                throw new InvalidOperationException("Hidden or disabled control escaped the ordinary UIA checks");
            await Response("enable");
            var mark = target.Locate(new DesktopCommand(DesktopAction.Point,Save),ct);
            if (!mark.ReadOnly || mark.Id.Length == 0 || mark.Frame != scope.Frame ||
                Native.GetForegroundWindow() != target.Handle)
                throw new InvalidOperationException("Newly enabled control was not located on the same surface");
            Console.WriteLine($"PASS native widget/renderer client requests and fresh read-only cue ({detail})");
            var handles=(await Response("stack")).Split(' ').Select(h=>(nint)long.Parse(h)).ToArray();
            var live=ControlScope.Read(DesktopTarget.ForDesktop(target.Handle));
            if (handles.Length!=2 || !ChromiumAccessibility.RendererFor(live,out var front) ||
                front!=handles[0] || ChromiumAccessibility.RendererFor(scope,out _))
                throw new InvalidOperationException("A foreground child could not be verified independently");
            await Response("front");
            if (!ChromiumAccessibility.RendererFor(live,out var next) || next!=handles[1] || next==front)
                throw new InvalidOperationException("A matching viewport reused its previous owner");
            await Response("split");
            if (ChromiumAccessibility.RendererFor(live,out _) || Native.GetForegroundWindow()!=target.Handle)
                throw new InvalidOperationException("A partially covered viewport has no single input owner");
            Console.WriteLine("PASS / stacked native child windows, Z-order switch and partial obstruction");
        }
        finally
        {
            child.StandardInput.Close();
            await child.WaitForExitAsync(ct);
        }
        return child.ExitCode;
    }
}
