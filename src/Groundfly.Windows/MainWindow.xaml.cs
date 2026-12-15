using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using static Groundfly.Windows.PlotRenderer;

namespace Groundfly.Windows;

public partial class MainWindow : Window, IChartSurface
{
    readonly ControlLoop loop;
    readonly bool smoke;
    bool running;
    Chart chart = new();
    Button? marked;
    int clicks;
    internal int ClickCount => clicks;

    public MainWindow(bool smoke, int? previewMs = null)
    {
        InitializeComponent();
        this.smoke = smoke;
        loop = new ControlLoop(this, () => Task.Delay(previewMs ?? (smoke ? 120 : 850)));
        foreach (Button button in Controls.Children)
            AutomationProperties.SetAutomationId(button, $"chart-{button.Tag}");
        Plot.SizeChanged += (_, _) => Draw(Plot, chart);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Halt(); e.Handled = true; }
            else if ((running || voiceRequest != null) && e.Key != Key.Enter) Halt();
        };
        PreviewMouseDown += (_, _) =>
        {
            if (voiceRequest != null && (Voice.IsMouseOver || Continuous.IsMouseOver)) return;
            if (running || voiceRequest != null) Halt();
        };
        Deactivated += (_, _) => { if (!smoke) Halt(); };
        Closing += (_, _) => Halt();
        Refresh();
    }

    void Log(string message)
    {
        Status.Text = message;
        Activity.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}   {message}");
        if (Activity.Items.Count > 40) Activity.Items.RemoveAt(40);
    }

    void Refresh()
    {
        foreach (Button b in Controls.Children)
        {
            var selected = chart.With(Enum.Parse<Target>((string)b.Tag)) == chart;
            b.Background = Paint(selected ? "#DDEBFF" : "#F1F4F8");
            b.Foreground = Paint(selected ? "#1846AE" : "#334E65");
        }
        Draw(Plot, chart);
    }

    void Choose(object sender, RoutedEventArgs e)
    {
        var choice = Enum.Parse<Target>((string)((Button)sender).Tag);
        chart = chart.With(choice);
        clicks++;
        Refresh();
        Log($"已选择 {choice.Label()}");
    }

    bool IChartSurface.IsActive => IsVisible && WindowState != WindowState.Minimized && (smoke || IsActive);
    public Chart Read() => chart;

    // Restrict lookup to this window's six known WPF controls. No desktop-wide input.
    Button? Resolve(Target t) => Controls.Children.OfType<Button>().FirstOrDefault(b =>
        AutomationProperties.GetAutomationId(b) == $"chart-{t}" && b.IsVisible && b.IsEnabled &&
        Equals(b.Content, t.Label()) && b.ActualWidth > 0 && b.ActualHeight > 0);

    public void Preview(Target t)
    {
        ClearPreview();
        marked = Resolve(t);
        if (marked == null) return;
        marked.BorderBrush = Paint("#ED8B20");
        Log($"目标  ·  {t.Label()}");
    }

    public void ClearPreview()
    {
        marked?.ClearValue(Control.BorderBrushProperty);
        marked = null;
    }

    public bool TryClick(Target t)
    {
        if (marked == null || Resolve(t) != marked) return false;
        marked.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, marked));
        return true;
    }

    void Halt()
    {
        loop.Interrupt();
        var wasActive = running || voiceRequest != null;
        CancelVoice();
        if (wasActive) Log("已停止，保留已完成的修改");
        running = false;
    }

    async Task<Outcome> Apply(long ticket, Goal goal, CancellationToken ct = default)
    {
        if (!loop.Current(ticket)) return Outcome.Stopped;
        running = true;
        var result = await loop.RunAsync(ticket, goal, ct);
        if (loop.Current(ticket))
        {
            running = false;
            Log(result switch
            {
                Outcome.Done => "已检查图表状态，操作完成",
                Outcome.Pointed => "已标出位置，图表未修改",
                _ => $"已暂停，未继续执行 ({result})"
            });
        }
        return result;
    }

    async Task<Outcome> Run(string text)
    {
        Halt();
        if (text.Trim() is "停止" or "取消" or "停") return Outcome.Stopped;
        var goal = Commands.Parse(text);
        if (goal == null)
        {
            Log("未执行。请试试“图例放右边”或“改成橙色”。");
            return Outcome.Rejected;
        }
        return await Apply(loop.Interrupt(), goal);
    }

    void Stop(object sender, RoutedEventArgs e) => Halt();

    void Export(object sender, RoutedEventArgs e)
    {
        Halt();
        var picker = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出可编辑的 Excel 图表", FileName = "每月新增用户.xlsx", Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx", AddExtension = true, OverwritePrompt = true
        };
        if (picker.ShowDialog(this) != true) return;
        if (!Path.GetExtension(picker.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            Log("请使用 .xlsx 文件名。");
            return;
        }
        try
        {
            using var buffer = new MemoryStream();
            ChartWorkbook.Write(buffer, chart);
            File.WriteAllBytes(picker.FileName, buffer.ToArray());
            Log("已导出工作簿。修改 C5 到 C10 的数字即可更新图表。");
        }
        catch (Exception) { Log("无法保存，请检查文件是否被占用，或换一个保存位置。"); }
    }
    void Reset(object sender, RoutedEventArgs e)
    {
        Halt();
        chart = new Chart();
        Refresh();
        Log("已重置图表");
    }

    async void Submit(object sender, RoutedEventArgs e) => await Run(Input.Text);
    async void OnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await Run(Input.Text);
    }
    async void Example(object sender, RoutedEventArgs e)
    {
        Input.Text = (string)((Button)sender).Content;
        await Run(Input.Text);
    }

    internal byte[] CaptureBoard(bool verifyBars = false)
    {
        // A click updates the model synchronously, but WPF may not have measured
        // the new bars yet. Never send a pre-layout frame to the vision model.
        Board.UpdateLayout();
        var scale = Math.Min(1.5, 1000 / Board.ActualWidth);
        var image = new RenderTargetBitmap((int)(Board.ActualWidth * scale), (int)(Board.ActualHeight * scale),
            scale * 96, scale * 96, PixelFormats.Pbgra32);
        image.Render(Board);
        if (verifyBars)
        {
            var stride = image.PixelWidth * 4;
            var pixels = new byte[stride * image.PixelHeight];
            image.CopyPixels(pixels, stride, 0);
            int orange = 0;
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 2] > 190 && pixels[i + 1] is > 70 and < 170 && pixels[i] < 90) orange++;
            if (orange < image.PixelWidth * image.PixelHeight / 25)
                throw new InvalidDataException($"Orange bars missing: {orange} pixels");
        }
        var encoder = new JpegBitmapEncoder { QualityLevel = 78 };
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    void CaptureDemoWindow()
    {
        // Only the app's own visual tree, only in the synthetic smoke test.
        var view = (FrameworkElement)Content;
        view.UpdateLayout();
        var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight,
            96, 96, PixelFormats.Pbgra32);
        image.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create("smoke-window.png");
        encoder.Save(file);
    }

    internal async void Smoke(object sender, RoutedEventArgs e)
    {
        try
        {
            await Task.Delay(200);
            if (await Run("在哪里改图表类型？") != Outcome.Pointed || clicks != 0 ||
                await Run("改成柱状图，图例放到底部") != Outcome.Done || chart != new Chart(Target.Bar) ||
                await Run("保留柱状图，图例移到右边") != Outcome.Done ||
                chart != new Chart(Target.Bar, Target.Right) || clicks != 2)
                throw new Exception("Chart guidance, change and revised legend");
            using (var file = File.Create("editable-chart.xlsx")) ChartWorkbook.Write(file, chart);
            chart = new();
            clicks = 0;
            Refresh();
            if (await Run("指出柱状图在哪里") != Outcome.Pointed || clicks != 0) throw new Exception("Preview");
            if (await Run(Input.Text) != Outcome.Done || chart != new Chart(Target.Bar, Target.Right, Target.Orange) || clicks != 3)
                throw new Exception("Three-step intent");
            var pending = Run("改成蓝色");
            if (marked == null) throw new Exception("Missing highlight");
            Halt();
            if (await pending != Outcome.Stopped || clicks != 3) throw new Exception("Cancel");
            var old = Run("改成折线图");
            var next = Run("等等，图例放到底部");
            if (await old != Outcome.Stopped || await next != Outcome.Done || chart.Kind != Target.Bar ||
                chart.Legend != Target.Bottom || clicks != 4) throw new Exception("Correction");
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var jpeg = CaptureBoard(verifyBars: true);
            if (jpeg.Length is < 1000 or > 194560) throw new Exception("JPEG");
            File.WriteAllBytes("smoke-board.jpg", jpeg);
            CaptureDemoWindow();
            File.WriteAllText("smoke-result.txt", "PASS: WPF preview, three clicks, stop, correction, orange chart pixels, JPEG, chart guidance and editable Excel chart");
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            File.WriteAllText("smoke-result.txt", ex.ToString());
            Application.Current.Shutdown(1);
        }
    }
}
