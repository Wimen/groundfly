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
            CheckTaskCaptions();
            CheckPersistentNotes();
            foreach (var scale in new[] { 1, 1.25, 1.5 }) CheckPlacement(scale);
        }
        finally { PointerTrail.MotionPreference = old; }
        Console.WriteLine("PASS / numbered annotations, arrow, circle, box, negative origin, 150% scale and reduced motion");
    }

    static void CheckPlacement(double scale)
    {
        // Negative coordinates, a top taskbar and a user-dragged position.
        Rect Area(int x, int y, int w, int h) => new(-1800 + scale*x, -260 + scale*y, scale*w, scale*h);
        var work = Area(0, 40, 1024, 680);
        var home = Area(272, 44, 480, 120);
        var field = Area(440, 80, 160, 36);
        var next = Area(440, 184, 160, 36);
        var moved = BarPlacement.Place(work, home, [field], scale);
        var visible = new Rect(moved, home.Size);
        if (visible.IntersectsWith(field) || !work.Contains(visible) || moved.X != home.X ||
            Math.Abs(moved.Y - field.Bottom - 8 * scale) > 1 ||
            BarPlacement.Place(work,home,[],scale,moved) != home.TopLeft)
            throw new InvalidOperationException("The floating bar crossed the display or failed to return");
        var smaller = Area(272, 44, 480, 84);
        var multiple = new Rect(BarPlacement.Place(work,home,[field,next],scale),home.Size);
        if (BarPlacement.Place(work,smaller,[field],scale,moved) != moved ||
            !work.Contains(multiple) || multiple.IntersectsWith(field) || multiple.IntersectsWith(next))
            throw new InvalidOperationException("The floating bar bounced or covered another annotation");
        var dragged = Area(64, 304, 480, 120);
        var edge = Area(524, 320, 40, 32);
        var beside = new Rect(BarPlacement.Place(work,dragged,[edge],scale),dragged.Size);
        if (!work.Contains(beside) || beside.IntersectsWith(edge) || beside.Top != dragged.Top ||
            BarPlacement.Place(work,dragged,[],scale,beside.TopLeft) != dragged.TopLeft)
            throw new InvalidOperationException("A dragged bar lost its preferred position");

        var doc = Area(68, 152, 888, 448);
        var mark = new DesktopMatch(new(DesktopAction.Fill, "开局记录"), work, doc, [1], Mechanism.StandardEdit)
            { Scope = new ControlScope(1, 1, 1, false, work, doc, (uint)(96 * scale)) };
        var trail = new PointerTrail(work.TopLeft, [mark]);
        var at = trail.Tip;
        if (!Area(76, 176, 56, 24).Contains(at) || trail.IsHitTestVisible ||
            PointerTrail.Anchor(mark with { Method = Mechanism.Fill }) != at ||
            PointerTrail.Anchor(mark with { Bounds = field }).X < field.Left + field.Width / 2)
            throw new InvalidOperationException("The pointer missed the first line or covered a short field");

        // The same native insertion position on a second line, in absolute
        // screen pixels. No text-width estimate or HWND is used in this test.
        var caret = Area(180, 184, 1, 16);
        foreach (var action in new[] { DesktopAction.NewLine, DesktopAction.ReplaceLast, DesktopAction.Append })
        {
            var edit = mark with { Command = new(action, "会议记录") };
            if (PointerTrail.Anchor(edit, caret) != new Point(caret.Left, caret.Bottom + 8 * scale) ||
                PointerTrail.Anchor(edit) != at || PointerTrail.Anchor(edit, field) != at ||
                PointerTrail.Anchor(edit, Rect.Empty) != at || PointerTrail.Anchor(edit, doc) != at ||
                PointerTrail.Anchor(edit with { Method = Mechanism.Fill }, caret) != at)
                throw new InvalidOperationException("A continuation pointed away from the editor or trusted an invalid caret");
        }
        if (PointerTrail.Anchor(mark, caret) != at)
            throw new InvalidOperationException("A stale caret overrode an initial fill");

        // A centered stop switch must stay put throughout a short native
        // draft. Realistic edit and caret offsets from a 900 px Notepad.
        var bar = Area(272, 152, 480, 120);
        EditorDraft? prior = null;
        foreach (var (action, value, x, y, right) in new[] {
            (DesktopAction.Fill, "会议记录", 72, 154, 132),
            (DesktopAction.NewLine, "周五下午开会", 132, 154, 162),
            (DesktopAction.ReplaceLast, "周四下午开会", 162, 172, 162),
            (DesktopAction.Append, "请准时参加", 162, 172, 237)
        })
        {
            var command = new DesktopCommand(action, value);
            var start = 0;
            var nextText = prior == null ? TextDraft.Start(value) : prior.Draft.Continue(command, true, out start)!;
            var change = new EditorChange(prior, nextText, start, 1);
            var match = mark with { Command = command, Edit = change };
            var insertion = Area(x, y, 1, 18);
            var bounds = BarPlacement.DraftBounds(match, insertion);
            if (!bounds.Contains(insertion) || !bounds.Contains(Area(72,154,right-72,36)) ||
                !bounds.Contains(PointerTrail.Anchor(match, insertion)) ||
                BarPlacement.Place(work, bar, [bounds], scale) != bar.TopLeft)
                throw new InvalidOperationException($"The stop switch moved or obscured a draft on {action}");
            var overText = Area(80, 152, 480, 120);
            var away = BarPlacement.Place(work, overText, [bounds], scale);
            if (new Rect(away, overText.Size).IntersectsWith(Area(72,154,right-72,36)))
                throw new InvalidOperationException("A bar dragged over the draft hid the current edit");
            var fallback = BarPlacement.DraftBounds(match, null);
            if (fallback != doc || BarPlacement.DraftBounds(match, field) != doc ||
                new Rect(BarPlacement.Place(work,bar,[fallback],scale),bar.Size).IntersectsWith(Area(68,152,888,80)))
                throw new InvalidOperationException("An unknown caret left the draft under the floating bar");
            prior = change.Verified(match);
        }
    }

    static void CheckTaskCaptions()
    {
        byte[] pane=Enumerable.Repeat((byte)246,90*45).ToArray();
        Int32Rect region=new(5,4,74,32);
        if (!TaskCue.Blank(pane,90,region,out var light) || light)
            throw new InvalidOperationException("Expected a plain light background");
        for (int y=0;y<45;y++) pane[y*90+21]=232;
        if (TaskCue.Blank(pane,90,region,out _))
            throw new InvalidOperationException("Caption crossed a low-contrast divider");
        Array.Fill(pane,(byte)31);
        if (!TaskCue.Blank(pane,90,region,out var dark) || !dark ||
            TaskCue.Blank(pane,90,new Int32Rect(30,5,64,25),out _))
            throw new InvalidOperationException("Unexpected dark caption contrast or clipping");
        var available=new Rect(-1920,90,1700,850);
        var focus=new Rect(-1300,180,440,440);
        var control=new Rect(-840,188,320,64);
        var slots=TaskCue.Slots(available,focus,new Size(145,42),control).ToArray();
        if (slots.Length==0 || slots[0].Left<=focus.Right ||
            slots.Any(r=>r.IntersectsWith(control)||r.IntersectsWith(focus)||!available.Contains(r)))
            throw new InvalidOperationException("Caption covered the subject, bar or viewport edge");
    }

    static void CheckPersistentNotes()
    {
        var frame=new Rect(-1420,-175,1230,630);
        var scope=new ControlScope(1,2,3,true,frame,frame,144);
        var image=BitmapSource.Create(820,420,96,96,PixelFormats.Gray8,null,
            Enumerable.Repeat((byte)245,820*420).ToArray(),820);
        var view=new WindowFrame([],image,frame){Scope=scope};
        var cue=new TaskCue("我等你。",view,frame,Rect.Empty);
        var changes=new List<bool>();
        cue.PlacementChanged+=current=>changes.Add(!current.ScreenBounds.IsEmpty);
        void CueAt(Rect exclude)
        {
            cue.Avoid(exclude);
            cue.Measure(Size);
            cue.Arrange(new Rect(Size));
            cue.UpdateLayout();
            new RenderTargetBitmap(1230,630,144,144,PixelFormats.Pbgra32).Render(cue);
        }
        CueAt(Rect.Empty);
        CueAt(frame);
        CueAt(frame);
        CueAt(Rect.Empty);
        if (!changes.SequenceEqual([true,false,true]) || cue.IsHitTestVisible || cue.FirstPaint==0)
            throw new InvalidOperationException("The bar must restore the full answer when the margin is unavailable");
        var one=AnnotationScene.Note("你先填，我来核对。");
        var layer=new AnchoredNotes(view,one);
        Rect Screen(Rect r)=>new(frame.Left+r.Left*1.5,frame.Top+r.Top*1.5,r.Width*1.5,r.Height*1.5);
        var bar=new Rect(200,5,350,70);
        layer.Avoid(Screen(bar));
        void RenderLines(int count)
        {
            layer.Measure(Size);
            layer.Arrange(new Rect(Size));
            layer.UpdateLayout();
            var surface=new RenderTargetBitmap(1230,630,144,144,PixelFormats.Pbgra32);
            surface.Render(layer);
            if (layer.IsHitTestVisible || layer.Focusable || layer.Lines.Count!=count ||
                layer.Lines.Any(line=>bar.IntersectsWith(line.Bounds) || !new Rect(Size).Contains(line.Bounds) ||
                    layer.Lines.Any(other=>other.Id!=line.Id && line.Bounds.IntersectsWith(other.Bounds))))
                throw new InvalidOperationException("Anchored notes clipped, overlapped or consumed a gesture");
        }
        RenderLines(1);
        var original=layer.Lines[0];
        var two=one.AppendNote("第二项我来。")!;
        layer.Update(view,two);
        RenderLines(2);
        if (layer.Lines[0]!=original || layer.Lines[1].Bounds.Top<=original.Bounds.Bottom)
            throw new InvalidOperationException("Adding a line displaced its predecessor");
        layer.AvoidTargets([Screen(original.Bounds)]);
        RenderLines(2);
        if (layer.Lines.Any(line=>line.Bounds.IntersectsWith(original.Bounds)))
            throw new InvalidOperationException("An anchored note covered a new preview");
        var next=two.Edit(new DesktopCommand(DesktopAction.Annotation,"text")
            {MarkNumber=1,Replacement="等你把日期填好。"})!;
        layer.AvoidTargets([]);
        layer.Update(view,next);
        RenderLines(2);
        if (layer.Lines[0].Id!=original.Id || layer.Scene.Items[1]!=two.Items[1])
            throw new InvalidOperationException("An edit lost its identity or replaced a neighboring line");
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
