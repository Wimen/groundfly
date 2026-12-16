using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;

// Render only in-memory controls with invented data. No HWND, screen read,
// UI Automation lookup, microphone or model is needed for these fixtures.
static class AnnotationTests
{
    static readonly Size Size = new(820, 420);
    static readonly Rect Topic = new(42, 166, 360, 44);
    static readonly Rect Agenda = new(42, 242, 102, 28);
    static readonly Rect Preview = new(42, 319, 92, 40);
    static readonly Rect Export = new(646, 310, 90, 38);

    internal static void Run()
    {
        var old = PointerTrail.MotionPreference;
        try
        {
            PointerTrail.MotionPreference = false;
            Render(false, 1);
            Render(true, 1.5);
            CheckEdges();
        }
        finally { PointerTrail.MotionPreference = old; }
        Console.WriteLine("PASS / numbered annotations, arrow, circle, box, negative origin, 150% scale and reduced motion");
    }

    static void CheckEdges()
    {
        var area = new Rect(0, 0, 360, 192);
        foreach (var x in new[] { 0, 320 })
            foreach (var y in new[] { 0, 162 })
            {
                var anchor = new Rect(x, y, 40, 30);
                var label = GuideLayer.Place(anchor, new Size(128, 34), area, [anchor], true);
                if (label.IsEmpty || !area.Contains(label) || label.IntersectsWith(anchor))
                    throw new InvalidOperationException("The note left the edge of the display");
            }

        var check = new Rect(36, 84, 102, 24);
        DesktopMatch mark = new(new(DesktopAction.Point, "显示议程", Shape: MarkerShape.Arrow,
            Note: "按需勾选"), area, check, [5], Mechanism.Highlight, IsCheckbox: true);
        var guide = new GuideLayer([mark], [check, new(0, 0, 360, 70), new(0, 122, 360, 70)]);
        guide.Measure(area.Size);
        guide.Arrange(area);
        guide.UpdateLayout();
        new RenderTargetBitmap(360, 192, 96, 96, PixelFormats.Pbgra32).Render(guide);
        if (guide.Labels.Count != 1 || guide.Labels[0].Left <= check.Right)
            throw new InvalidOperationException("A constrained arrow obscured the checkbox caption");
    }

    static void Render(bool dark, double scale)
    {
        var frame = new Rect(-1536, -182, Size.Width * scale, Size.Height * scale);
        Rect Pixels(Rect local) => new(frame.Left + local.Left * scale, frame.Top + local.Top * scale,
            local.Width * scale, local.Height * scale);
        DesktopMatch Mark(int id, string value, string note, MarkerShape shape, Rect rect) =>
            new(new(DesktopAction.Point, value, Shape: shape, Note: note), frame, Pixels(rect), [id],
                Mechanism.Highlight, IsCheckbox: rect == Agenda);
        DesktopMatch[] marks = [
            Mark(1, "会议主题", "填写会议名称", MarkerShape.Box, Topic),
            Mark(2, "显示议程", "按需勾选", MarkerShape.Circle, Agenda),
            Mark(3, "预览", "查看会议便笺", MarkerShape.Arrow, Preview)
        ];
        var extra = Mark(4, "导出", "", MarkerShape.Arrow, Export);
        Rect[] controls = [Topic, Agenda, Preview, Export, new(42, 116, 74, 24), new(454, 112, 324, 262)];
        var guide = new GuideLayer(marks, controls.Select(Pixels).ToArray());
        Rect bar = new(232, 6, 360, 58);
        guide.Avoid(Pixels(bar));
        var trail = new PointerTrail(frame.TopLeft, marks);
        if (trail.Tip != PointerTrail.Anchor(marks[^1]) || trail.IsHitTestVisible ||
            DesktopMarker.Local(marks[1].Bounds, frame, Size) != Agenda)
            throw new InvalidOperationException("Pointer or monitor projection drifted");

        var surface = new Grid { IsHitTestVisible = false, ClipToBounds = true,
            Children = { new Meeting(dark), guide, new DesktopMarker(MarkerShape.Arrow, extra), trail } };
        surface.Measure(Size);
        surface.Arrange(new Rect(Size));
        surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)(Size.Width * scale), (int)(Size.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(surface);

        if (guide.Labels.Count != marks.Length || guide.Labels.Any(r => r.Width <= 34 ||
            !new Rect(Size).Contains(r) || r.IntersectsWith(bar) || guide.Controls.Any(r.IntersectsWith)) ||
            guide.Labels.Where((r, i) => guide.Labels.Skip(i + 1).Any(r.IntersectsWith)).Any())
            throw new InvalidOperationException("An annotation was clipped, reduced or blocked another control");
        // The connector must run from the numbered note to the right edge
        // of Preview. Its shaft occupies a region that was blank initially.
        if (!SystemParameters.HighContrast)
        {
            var sample = new Int32Rect((int)((Preview.Right + 4) * scale), (int)((Preview.Top + 16) * scale),
                (int)(21 * scale), (int)(8 * scale));
            var bytes = new byte[sample.Width * sample.Height * 4];
            bitmap.CopyPixels(sample, bytes, sample.Width * 4, 0);
            if (Enumerable.Range(0, bytes.Length / 4).Count(i => bytes[4*i] > bytes[4*i + 2] + 90) < 20)
                throw new InvalidOperationException("The note lost its arrow");
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory("artifacts/smoke");
        using var file = File.Create($"artifacts/smoke/annotations-{(dark ? "dark" : "light")}.png");
        encoder.Save(file);
    }

    sealed class Meeting(bool dark) : FrameworkElement
    {
        protected override void OnRender(DrawingContext c)
        {
            var ink = dark ? Brushes.White : new SolidColorBrush(Color.FromRgb(25, 37, 65));
            var surface = dark ? new SolidColorBrush(Color.FromRgb(20, 29, 48)) : Brushes.White;
            var panel = new SolidColorBrush(dark ? Color.FromRgb(34, 49, 78) : Color.FromRgb(237, 244, 255));
            var border = new Pen(new SolidColorBrush(dark ? Color.FromRgb(93, 116, 148) : Color.FromRgb(188, 204, 228)), 1);
            void Text(string value, double x, double y, double size = 15, Brush? color = null)
            {
                var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI, Microsoft YaHei UI"), size, color ?? ink, 1);
                c.DrawText(text, new(x, y));
            }
            c.DrawRectangle(surface, null, new Rect(RenderSize));
            Text("会议安排", 42, 24, 24);
            Text("周二    14:00 – 14:30", 626, 30);
            c.DrawLine(border, new(42, 81), new(778, 81));
            Text("会议主题", 42, 117);
            c.DrawRoundedRectangle(surface, border, Topic, 6, 6);
            Text("项目复盘", 56, 177, 16);
            c.DrawRoundedRectangle(surface, border, new(42, 247, 18, 18), 4, 4);
            Text("显示议程", 69, 245);
            c.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(36, 95, 238)), null, Preview, 8, 8);
            Text("预览", 73, 328, 15, Brushes.White);
            c.DrawRoundedRectangle(panel, null, new(454, 112, 324, 262), 14, 14);
            Text("会议便笺", 482, 145);
            Text("项目复盘", 482, 185, 22);
            Text("暂无议程", 482, 231);
            c.DrawRoundedRectangle(surface, border, Export, 8, 8);
            Text("导出", 676, 318);
        }
    }
}
