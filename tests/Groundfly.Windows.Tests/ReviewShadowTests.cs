using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;

// Offline comparison only. No desktop bar, approval, model call or input dispatch.
internal static class ReviewShadowTests
{
    const int Width = 384, Height = 256, Columns = 96, Rows = 64;
    static readonly Rect Button = new(256, 192, 64, 32);
    sealed record Shot(WindowFrame Frame, ControlSnapshot Table, byte[] Gray);

    static Shot Render(bool banner = false, bool pulse = false, bool rename = false, bool dialog = false,
        bool incomplete = false, bool moved = false, bool badge = false, bool overlay = false)
    {
        var client = new Rect(moved ? -280 : -312, 60, Width, Height);
        var outer = new Rect(client.Left - 8, 36, Width + 16, Height + 32);
        var scope = new ControlScope(123, 45, 678, false, outer, client, 96);
        var text = rename ? "Send" : "Save";
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
            dc.DrawRectangle(banner ? Brushes.Black : Brushes.LightGray, null, new Rect(16, 16, 128, 48));
            dc.DrawRectangle(pulse ? Brushes.LightGray : Brushes.Black, null, Button);
            void Label(string label, double x, double y) =>
                dc.DrawText(new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 16, Brushes.White, 1), new Point(x, y));
            Label(text, Button.Left + 12, Button.Top + 5);
            // A new graphic can appear even when the accessibility tree is unchanged.
            if (dialog)
            {
                dc.DrawRectangle(Brushes.DarkSlateGray, null, new Rect(144, 80, 160, 80));
                Label("Review", 160, 88);
                dc.DrawRectangle(Brushes.Black, null, new Rect(232, 120, 56, 32));
                Label("OK", 248, 125);
            }
            if (badge) dc.DrawRectangle(Brushes.Black, null, new Rect(16, 144, 16, 16));
            if (overlay) dc.DrawRectangle(Brushes.Gray, null, new Rect(32, 32, 16, 16));
        }
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        using var stream = new MemoryStream();
        var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0)));
        encoder.Save(stream);
        stream.Position = 0;
        var preview = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        preview.Freeze();
        var frame = new WindowFrame(stream.ToArray(), preview, outer) { Scope = scope };

        var bounds = Rect.Offset(Button, client.Left, client.Top);
        var row = new LocalControl([11], "panel", null, ControlType.Button, text, bounds, true);
        var table = new ControlSnapshot(scope, [row], !incomplete, 1, default, null, null);
        var scaled = new TransformedBitmap(preview, new ScaleTransform((double)Columns / Width, (double)Rows / Height));
        var gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
        var pixels = new byte[Columns * Rows];
        gray.CopyPixels(pixels, Columns, 0);
        return new(frame, table, pixels);
    }

    // Four prior frames must demonstrate a repeating two-phase cycle. The
    // held-out frame may repeat a known state, never train its own mask.
    static void Compare(string scenario, Func<int, Shot> render, bool expectFull, bool expectShadow)
    {
        var shots = Enumerable.Range(0, 5).Select(render).ToArray();
        var before = shots[3].Frame;
        var after = shots[4].Frame;
        double full = DesktopReview.Change(before, after);
        var target = shots[0].Table.Ordinal(new DesktopCommand(DesktopAction.Point, "Save"), 1, false);
        var stable = shots.All(s => before.SameSource(s.Frame) && s.Frame.Matches(s.Table.Scope) &&
            s.Table.Complete && s.Table.Revalidate(target, false));
        var client = shots[0].Table.Scope.Client;
        int excluded = 0, remaining = 0;
        for (int i = 0; i < Columns * Rows; i++)
        {
            bool Changed(int a, int b) => Math.Abs(shots[a].Gray[i] - shots[b].Gray[i]) >= 12;
            if (!Changed(3, 4)) continue;
            var tile = new Rect(client.Left + i % Columns * (Width / Columns), client.Top + i / Columns * (Height / Rows),
                Width / Columns, Height / Rows);
            if (stable && !tile.IntersectsWith(target.Bounds) && Changed(0, 1) && Changed(1, 2) &&
                Changed(2, 3) && !Changed(0, 2) && !Changed(1, 3) && !Changed(2, 4))
                excluded++;
            else remaining++;
        }
        // Any new or target-region change in this experiment requires review,
        // even when it occupies less than the production whole-frame threshold.
        bool original = full >= .035;
        bool shadow = !stable || remaining != 0;
        double residual = before.SameSource(after) ? (double)remaining / (Columns * Rows) : 1;
        Console.WriteLine(FormattableString.Invariant(
            $"Review shadow {scenario} frames=5 stable={stable} full={full:F5} excluded={excluded} residual={residual:F5} current_recheck={original} shadow_recheck={shadow}"));
        if (original != expectFull || shadow != expectShadow ||
            Math.Abs(full - residual - (double)excluded / (Columns * Rows)) > 1e-9)
            throw new InvalidOperationException("Unexpected synthetic review measurement for " + scenario);
    }

    internal static void Run()
    {
        Compare("still", _ => Render(), false, false);
        Compare("banner-loop", i => Render(banner: i % 2 == 1), true, false);
        Compare("button-label", i => Render(rename: i == 4), false, true);
        Compare("dialog", i => Render(dialog: i == 4), true, true);
        Compare("target-pulse", i => Render(pulse: i % 2 == 1), false, true);
        Compare("new-badge", i => Render(badge: i == 4), false, true);
        Compare("banner-and-badge", i => Render(banner: i % 2 == 1, badge: i == 4), true, true);
        Compare("new-overlay-inside-banner", i => Render(banner: i % 2 == 1, overlay: i == 4), true, true);
        Compare("incomplete-table", i => Render(incomplete: i == 4), false, true);
        Compare("incomplete-history", i => Render(banner: i % 2 == 1, incomplete: i == 1), true, true);
        Compare("moved-window", i => Render(moved: i == 4), true, true);
        Console.WriteLine("PASS / offline animation shadow measurements only, no approvals or dispatch");
    }
}
