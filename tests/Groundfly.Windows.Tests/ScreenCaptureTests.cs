using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Groundfly.Core;
using Groundfly.Windows;

internal static class ScreenCaptureTests
{
    static void Reject(Action probe)
    {
        try { probe(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Accepted an invalid screen or coordinate");
    }

    static void Caret()
    {
        static uint Blink(int x,int y) => x==0 ? 0u : 0xffffffu;
        if (!DesktopScreen.PlainCaret(1,18,Blink) ||
            DesktopScreen.PlainCaret(1,18,(x,y) => x==0 && y==7 ? 0x111111u : Blink(x,y)) ||
            DesktopScreen.PlainCaret(1,18,(x,y) => x==1 && y==4 ? 0u : Blink(x,y)) ||
            DesktopScreen.PlainCaret(1,18,(x,y) => x==-1 && y==9 ? uint.MaxValue : Blink(x,y)) ||
            DesktopScreen.PlainCaret(1,18,(_,_)=>0xffffffu) ||
            DesktopScreen.PlainCaret(4,18,(x,_)=>x is >=0 and <4 ? 0u : 0xffffffu) ||
            DesktopScreen.PlainCaret(1,65,Blink))
            throw new InvalidOperationException("A non-caret change was hidden");
        Console.WriteLine("PASS / native caret shape rejects text, adjacent ink, failed reads and oversized regions");
    }

    static void WorkArea()
    {
        var screen=new Rect(-100,0,100,80);
        var work=new Rect(-100,0,100,72);
        var tray=new Rect(-100,72,100,8);
        if (!EditorSurface.FullEdge(screen,work,tray,3) ||
            !EditorSurface.FullEdge(screen,new(-90,0,90,80),new(-100,0,10,80),0) ||
            !EditorSurface.FullEdge(screen,new(-100,8,100,72),new(-100,0,100,8),1) ||
            !EditorSurface.FullEdge(screen,new(-100,0,90,80),new(-10,0,10,80),2) ||
            EditorSurface.FullEdge(screen,work,new(-100,72,99,8),3) ||
            EditorSurface.FullEdge(screen,new(-99,0,99,72),tray,3) ||
            EditorSurface.FullEdge(screen,screen,tray,3) || EditorSurface.FullEdge(screen,work,tray,4))
            throw new InvalidOperationException("Ambiguous work area geometry");
        var scope=new ControlScope(1,2,3,true,work,work,96);
        var editor=new EditorSurface(scope,4,5,work,6,7,8,screen,work,9,10,11);
        var pixels=new byte[100*80*3];
        BitmapSource Frame()=>BitmapSource.Create(100,80,96,96,PixelFormats.Bgr24,null,pixels,300);
        var initial=editor.Fingerprint(Frame()) ?? throw new InvalidOperationException("Missing work area hash");
        pixels[72*300]=55;
        if (!initial.AsSpan().SequenceEqual(editor.Fingerprint(Frame())) ||
            initial.AsSpan().SequenceEqual((editor with { Input=8 }).Fingerprint(Frame())) ||
            initial.AsSpan().SequenceEqual((editor with { Focus=4 }).Fingerprint(Frame())) ||
            initial.AsSpan().SequenceEqual((editor with { Title=5 }).Fingerprint(Frame())))
            throw new InvalidOperationException("Window, editor or input identity lost");
        pixels[72*300-1]=55;
        if (initial.AsSpan().SequenceEqual(editor.Fingerprint(Frame())))
            throw new InvalidOperationException("A single application pixel was ignored");
        Console.WriteLine("PASS / taskbar geometry, exact work area pixels, title, focus and user input");
    }

    static void Geometry()
    {
        var bounds = new Rect(-1600, -200, 3520, 1280);
        var left = new Rect(-1600, -200, 1600, 900);
        var right = new Rect(0, 0, 1920, 1080);
        var layout = new DesktopScreen.Layout(bounds, (1, left), (2, right));
        if (layout.Count != 2 || layout.Mark(new(0, 0)) != new Rect(-1600, -200, 34, 34) ||
            layout.Mark(new(500, 500)) != new Rect(143, 423, 34, 34) ||
            layout.Mark(new(1000, 1000)) != new Rect(1886, 1046, 34, 34) ||
            !layout.SameAs(new(bounds, (2, right), (1, left))) ||
            layout.SameAs(new(bounds, (2, left), (1, right))) ||
            layout.SameAs(new(bounds, (1, new Rect(-1600, -200, 1600, 800)), (2, right))) ||
            layout.SameAs(null))
            throw new InvalidOperationException("Desktop projection or monitor identity");
        Reject(() => layout.Mark(new(0, 1000))); // A gap below the left monitor.
        Reject(() => layout.Mark(new(-1, 500)));
        Reject(() => layout.Mark(new(0, 1001)));
        Reject(() => new DesktopScreen.Layout(Rect.Empty));
        Reject(() => new DesktopScreen.Layout(bounds, (1, right)));
        Reject(() => new DesktopScreen.Layout(bounds, (1, left), (1, right)));
        var excessive = new Rect(0, 0, 8192, 8192);
        Reject(() => new DesktopScreen.Layout(excessive, (1, excessive)));
        Console.WriteLine("PASS / negative display origin, gaps, pixel limits and same-size monitor changes");
    }

    static Window Cover(Rect bounds, Brush color, bool overlay)
    {
        var window = new Window
        {
            Topmost = true, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = overlay, Background = color
        };
        window.Show();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (Native.SetWindowPos(hwnd, -1, (int)bounds.Left, (int)bounds.Top, (int)bounds.Width,
            (int)bounds.Height, 0x0010) && Native.GetWindowRect(hwnd, out var box) && box.Rect == bounds)
            return window;
        window.Close();
        throw new InvalidOperationException("Test surface did not cover the intended area");
    }

    static bool Pattern(WindowFrame frame)
    {
        var image = new FormatConvertedBitmap(frame.Preview, PixelFormats.Bgr24, null, 0);
        var sample = new byte[3];
        void Read(int x) => image.CopyPixels(new Int32Rect(x, image.PixelHeight / 2, 1, 1), sample, 3, 0);
        Read(image.PixelWidth / 4);
        if (sample[0] < 200 || sample[2] > 60) return false;
        Read(image.PixelWidth * 3 / 4);
        return sample[2] > 200 && sample[0] < 60;
    }

    internal static async Task Run()
    {
        Geometry();
        WorkArea();
        await Task.Run(DisplayCompositionTests.Run);
        Caret();
        // Local offline tests never sample a user's screen. The hosted test
        // covers the disposable display with solid colors and stores no files.
        if (!DayRecorder.Allowed) return;
        var bounds = DesktopScreen.Bounds;
        if (bounds.IsEmpty || DesktopScreen.Count != 1)
            throw new InvalidOperationException("Expected one active hosted display");
        var canvas = Cover(bounds, Brushes.Blue, false);
        Window? overlay = null;
        try
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new());
            grid.ColumnDefinitions.Add(new());
            var letter = new TextBlock { Text="7", Margin=new Thickness(24), Foreground=Brushes.White, FontSize=24 };
            var right = new Border { Background = Brushes.Red, Child=letter };
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            canvas.Content = grid;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(180);
            var initial = await Task.Run(DesktopScreen.Capture);
            if (initial.Bounds != bounds || initial.Screen?.Count != 1 || !DesktopScreen.IsCurrent(initial) ||
                !initial.Preview.IsFrozen || initial.Preview.PixelWidth > 1280 || initial.Preview.PixelHeight > 900 ||
                initial.Jpeg.Length > 194560 || !Pattern(initial))
                throw new InvalidOperationException("Missing color pattern or invalid JPEG bounds");
            // One digit in an otherwise static window still invalidates
            // automatic execution. Use real desktop pixels for both samples.
            var timeline = new ScreenTimeline();
            void Observe(WindowFrame source)
            {
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                timeline.Observe(0,start,source.Jpeg)!.Publish(System.Diagnostics.Stopwatch.GetTimestamp(),true);
            }
            Observe(initial);
            var intent = new LiveIntent(timeline,0);
            intent.Seal();
            if (intent.Check(0) != FrameCheck.Current) throw new InvalidOperationException("Initial frame missing");
            letter.Text = "8";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(180);
            Observe(await Task.Run(()=>DesktopScreen.Capture(initial)));
            if (intent.Ready(new DesktopPlan([new(DesktopAction.Fill,"Draft")]),0) != FrameCheck.Review)
                throw new InvalidOperationException("A changed digit inherited automatic approval");
            Console.WriteLine("PASS / one changed digit on a real desktop requires a new review");
            var client = initial with { Screen = null };
            if (DesktopScreen.IsCurrent(client)) throw new InvalidOperationException("Client accepted as desktop");
            Reject(() => DesktopScreen.Capture(client));
            var mark = DesktopScreen.Mark(new(250, 500));
            var region = Rect.Inflate(mark, 40, 40);
            overlay = Cover(region, Brushes.Lime, true);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(180);
            if (Pattern(await Task.Run(() => DesktopScreen.Capture(initial))))
                throw new InvalidOperationException("Missing non-excluded layered overlay");
            if (!DesktopScreen.Exclude(overlay)) throw new InvalidOperationException("Overlay exclusion unavailable");
            await Task.Delay(180);
            if (!Pattern(await Task.Run(() => DesktopScreen.Capture(initial))))
                throw new InvalidOperationException("Overlay remained visible to desktop capture");
            Console.WriteLine("PASS / in-memory desktop JPEG, layered overlay excluded and client scope kept separate");
        }
        finally
        {
            overlay?.Close();
            canvas.Close();
        }
    }
}
