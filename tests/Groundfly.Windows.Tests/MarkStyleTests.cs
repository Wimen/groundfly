using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Groundfly.Core;
using Groundfly.Windows;

// Exercise the same visual across consecutive requests. No window or screen
// capture is involved, including in the negative-coordinate monitor cases.
internal static class MarkStyleTests
{
    static readonly Size Size = new(800, 440);
    static readonly Rect Frame = new(-1400, -160, Size.Width * 1.5, Size.Height * 1.5);
    static Rect Pixels(Rect r) => new(Frame.Left + r.Left * 1.5, Frame.Top + r.Top * 1.5,
        r.Width * 1.5, r.Height * 1.5);

    static RenderTargetBitmap Render(MarkLayer layer, MarkStyle style)
    {
        layer.Restyle(style);
        if (layer.CurrentStyle != style) throw new InvalidOperationException("The annotation ignored its new style");
        return Paint(layer);
    }

    static RenderTargetBitmap Paint(MarkLayer layer)
    {
        if (layer.IsHitTestVisible || layer.Focusable)
            throw new InvalidOperationException("Editing must retain a click-through annotation");
        layer.Measure(Size);
        layer.Arrange(new Rect(Size));
        layer.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Frame.Width, (int)Frame.Height, 144, 144, PixelFormats.Pbgra32);
        bitmap.Render(layer);
        return bitmap;
    }

    static int InkPixels(RenderTargetBitmap bitmap, MarkColor color, Rect box)
    {
        var bounds = new Int32Rect((int)(box.Left * 1.5), (int)(box.Top * 1.5),
            (int)(box.Width * 1.5), (int)(box.Height * 1.5));
        byte[] data = new byte[bounds.Width * bounds.Height * 4];
        bitmap.CopyPixels(bounds, data, bounds.Width * 4, 0);
        int count = 0;
        for (int i = 0; i < data.Length; i += 4)
        {
            if (data[i + 3] < 150) continue;
            int b = data[i], g = data[i + 1], r = data[i + 2];
            if (color switch
            {
                MarkColor.Blue => b > r + 50 && b > g + 18,
                MarkColor.Red => r > b + 40 && r > g + 48,
                MarkColor.Green => g > r + 48 && g > b + 12,
                MarkColor.Amber => r > g + 26 && g > b + 24,
                _ => r > 200 && g > 200 && b > 200
            }) count++;
        }
        return count;
    }

    internal static void Run()
    {
        foreach (var color in Enum.GetValues<MarkColor>())
        {
            var ink = MarkInk.For(color, true);
            if (!ink.HighContrast || ((SolidColorBrush)ink.Edge).Color != Colors.Black ||
                ((SolidColorBrush)ink.Caption).Color != Colors.Black)
                throw new InvalidOperationException("The contrast palette depends on a requested hue");
        }
        var controls = new[] { new Rect(55, 80, 90, 32), new(55, 200, 90, 32), new(55, 320, 90, 32) };
        var marks = new[] { MarkerShape.Circle, MarkerShape.Box, MarkerShape.Arrow }.Select((shape, i) =>
            new DesktopMatch(new(DesktopAction.Point, "Save", Shape: shape, Note: "Save here"),
                Frame, Pixels(controls[i]), [i + 1], Mechanism.Highlight)).ToArray();
        foreach (var mark in marks)
        {
            var marker = new DesktopMarker(mark.Command.Shape, mark);
            var small = Render(marker, new(MarkColor.Red, -1));
            var large = Render(marker, new(MarkColor.Red, 2));
            var region = new Rect(20, DesktopMarker.Local(mark.Bounds, Frame, Size).Top - 28, 225, 90);
            if (!SystemParameters.HighContrast && (InkPixels(small, MarkColor.Red, region) < 15 ||
                InkPixels(large, MarkColor.Red, region) <= InkPixels(small, MarkColor.Red, region)))
                throw new InvalidOperationException("A resized outline or arrow lost its target or color");
        }

        var guide = new GuideLayer(marks, controls.Select(Pixels).ToArray());
        var bar = new Rect(442, 6, 196, 64);
        guide.Avoid(Pixels(bar));
        Render(guide, default);
        var original = guide.Labels.ToArray();
        if (original.Length != marks.Length) throw new InvalidOperationException("Missing initial captions");
        foreach (var color in new[] { MarkColor.Red, MarkColor.Green, MarkColor.Amber, MarkColor.Blue })
        {
            var image = Render(guide, new(color));
            if (!guide.Labels.SequenceEqual(original) || !SystemParameters.HighContrast &&
                guide.Labels.Any(r => InkPixels(image, color, r) < 10))
                throw new InvalidOperationException("A recolor moved a guide or left a numbered label behind");
        }
        Render(guide, new(MarkColor.Red, 2));
        if (guide.Labels.Count != marks.Length || guide.Labels.Where((r, i) =>
            r.Width <= original[i].Width || r.Height <= original[i].Height || !new Rect(Size).Contains(r) ||
            r.IntersectsWith(bar) || controls.Any(r.IntersectsWith) || guide.Labels.Skip(i + 1).Any(r.IntersectsWith)).Any())
            throw new InvalidOperationException("A larger guide covered its neighbors");
        Render(guide, default);
        if (!guide.Labels.SequenceEqual(original)) throw new InvalidOperationException("Reset changed the layout");

        var checkbox = new Rect(36, 84, 102, 24);
        var tight = new GuideLayer([marks[2] with { Bounds = Pixels(checkbox), IsCheckbox = true }],
            [Pixels(checkbox), Pixels(new(0, 0, 800, 70)), Pixels(new(0, 122, 800, 318))]);
        Render(tight, new(MarkColor.Green, 2));
        if (tight.Labels.Count != 1 || tight.Labels[0].Left <= checkbox.Right || tight.Labels[0].Width <= 40 ||
            tight.Controls.Any(tight.Labels[0].IntersectsWith))
            throw new InvalidOperationException("The caption disappeared in a constrained row");
        CheckPlacements();
        CheckEdits(marks, controls);
        CheckNote();
        Console.WriteLine("PASS / edit and restyle arrows, captions, guides and screen notes in place");
    }

    static void CheckPlacements()
    {
        var area = new Rect(Size);
        var anchor = new Rect(350, 194, 96, 34);
        var size = new Size(132, 36);
        (MarkPlacement Placement, double X, double Y)[] positions = [
            (MarkPlacement.TopLeft, 0, 0), (MarkPlacement.Top, .5, 0), (MarkPlacement.TopRight, 1, 0),
            (MarkPlacement.Left, 0, .5), (MarkPlacement.Center, .5, .5), (MarkPlacement.Right, 1, .5),
            (MarkPlacement.BottomLeft, 0, 1), (MarkPlacement.Bottom, .5, 1), (MarkPlacement.BottomRight, 1, 1)
        ];
        foreach (var (placement, x, y) in positions)
        {
            var note = NoteSlot.Around(area, Rect.Empty, placement).Single().Position(size);
            if (note.Left != x * (area.Width - size.Width) || note.Top != y * (area.Height - size.Height))
                throw new InvalidOperationException($"A note missed its {placement} anchor");
            var r = GuideLayer.Place(anchor, size, area, [anchor], true, placement: placement);
            if (r.IsEmpty || r.IntersectsWith(anchor) || !area.Contains(r) ||
                x == 0 && r.Right >= anchor.Left || x == 1 && r.Left <= anchor.Right ||
                y == 0 && r.Bottom >= anchor.Top || y == 1 && r.Top <= anchor.Bottom)
                throw new InvalidOperationException($"A guide missed its {placement} side or obscured the control");
        }
    }

    static void CheckEdits(DesktopMatch[] marks, Rect[] controls)
    {
        var guide = new GuideLayer(marks, controls.Select(Pixels).ToArray());
        AnnotationItem[] items = [new(25, 1, null), new(26, 2, "Second"), new(27, 3, "Third")];
        guide.Update(items);
        Paint(guide);
        var initial = guide.Captions.ToArray();
        if (initial.Length != 3 || initial[0].Text != "Save here")
            throw new InvalidOperationException("A guide lost its original caption");

        items[1] = new(26, 2, "Revised", new(MarkColor.Red, 1), MarkPlacement.Top);
        guide.Update(items);
        items[1] = new(26, 2, "Subsequent edit");
        var image = Paint(guide);
        if (guide.Captions.Count != 3 || guide.Captions[0] != initial[0] || guide.Captions[2] != initial[2] ||
            guide.Captions[1] is not { Id: 26, Number: 2, Text: "Revised" } edited ||
            edited.Bounds.Bottom >= controls[1].Top || !guide.Controls.SequenceEqual(controls) ||
            !SystemParameters.HighContrast && (InkPixels(image, MarkColor.Red, edited.Bounds) < 10 ||
                InkPixels(image, MarkColor.Blue, initial[2].Bounds) < 10))
            throw new InvalidOperationException("An edit moved or recolored another guide");

        var remaining = new GuideLayer([marks[2]], [marks[2].Bounds]);
        remaining.Update([items[2] with { Style = new(MarkColor.Green) }]);
        Paint(remaining);
        if (remaining.Captions is not [{ Id: 27, Number: 3, Text: "Third" }] ||
            remaining.CurrentStyle.Color != MarkColor.Green)
            throw new InvalidOperationException("Removing neighbors renumbered the last guide");

        var target = new Rect(350, 194, 96, 34);
        var board = marks[2] with
        {
            Bounds = Pixels(target),
            Command = new(DesktopAction.Point, "H8", Shape: MarkerShape.Arrow),
            Board = new(new(1, 1, 1, false, Frame, Frame, 144), "fixture", Frame, new(15, 0, 0, 420, 420, new('.', 225)))
        };
        var single = new GuideLayer([board], [board.Bounds]);
        single.Update([new(72, 0, "Next", new(MarkColor.Red, 1), MarkPlacement.Left)]);
        Paint(single);
        if (single.Captions is not [{ Id: 72, Number: 0, Text: "H8  ·  Next" }] ||
            single.Captions[0].Bounds.Right >= target.Left)
            throw new InvalidOperationException("A board annotation lost its location or cell prefix");
        var obstruction = new Rect(0, 0, 344, Size.Height);
        single.Avoid(Pixels(obstruction));
        Paint(single);
        if (single.Labels.Count != 1 || single.Labels[0].IntersectsWith(obstruction) ||
            single.Labels[0].IntersectsWith(target) || single.Controls.Single() != target)
            throw new InvalidOperationException("A blocked placement obscured the bar or its anchor");
    }

    static void CheckNote()
    {
        var monitor = new Rect(0, 12, 640, 412);
        var bar = new Rect(171, 30, 298, 56);
        const string text = "Yes, I can hear you";
        var note = new ScreenNote(text, Frame, Pixels(monitor));
        note.Avoid(Pixels(bar));
        var image = Render(note, default);
        var first = note.NoteBounds;
        if (first.IsEmpty || !monitor.Contains(first) || first.Top <= bar.Bottom ||
            !SystemParameters.HighContrast && InkPixels(image, MarkColor.Default, first) < 10)
            throw new InvalidOperationException("A desktop note missed the space below the bar");
        foreach (var color in new[] { MarkColor.Blue, MarkColor.Green, MarkColor.Amber, MarkColor.Red })
        {
            image = Render(note, new(color));
            if (note.Text != text || note.NoteBounds != first ||
                !SystemParameters.HighContrast && InkPixels(image, color, first) < 10)
                throw new InvalidOperationException("A note lost its text, anchor or color");
        }
        Render(note, new(MarkColor.Red, 2));
        var larger = note.NoteBounds;
        if (larger.Width <= first.Width || larger.Height <= first.Height || larger.Top != first.Top ||
            Math.Abs((larger.Left + larger.Right) - (first.Left + first.Right)) > 1)
            throw new InvalidOperationException("A larger note moved across the monitor");

        var update = new AnnotationItem(91, 0, "Revised", new(MarkColor.Green, 1), MarkPlacement.BottomRight);
        note.Update(update);
        image = Paint(note);
        if (note.Id != 91 || note.Text != "Revised" || note.CurrentStyle != update.Style ||
            note.Placement != update.Placement || note.NoteBounds.BottomRight != new Point(630, 414) ||
            !SystemParameters.HighContrast && InkPixels(image, MarkColor.Green, note.NoteBounds) < 10)
            throw new InvalidOperationException("A note edit missed the requested corner, color or text");
        var overlap = new Rect(483, 340, 147, 74);
        note.Avoid(Pixels(overlap));
        Paint(note);
        if (note.NoteBounds.IsEmpty || !monitor.Contains(note.NoteBounds) || note.NoteBounds.IntersectsWith(overlap))
            throw new InvalidOperationException("A corner note crossed the floating bar");
        note.Update(update with { Placement = MarkPlacement.Center });
        Paint(note);
        if (note.NoteBounds.Left + note.NoteBounds.Right != 640 || note.NoteBounds.Top + note.NoteBounds.Bottom != 436)
            throw new InvalidOperationException("A note missed the center of its monitor");

        var narrow = new Rect(480, 0, 320, 440);
        var bottom = new Rect(606, 354, 184, 68);
        var wrapped = new ScreenNote(new string('字', 80), Frame, Pixels(narrow));
        wrapped.Avoid(Pixels(bottom));
        Render(wrapped, new(MarkColor.Amber, 2));
        if (wrapped.NoteBounds.IsEmpty || !narrow.Contains(wrapped.NoteBounds) ||
            wrapped.NoteBounds.Bottom >= bottom.Top || wrapped.NoteBounds.Height < 70)
            throw new InvalidOperationException("A long note crossed the monitor edge or covered the bar");
    }
}
