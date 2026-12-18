using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    // Only a completed drawing can be edited. Early cues, click previews
    // and app edits are never part of a scene.
    sealed record Drawing(DesktopTarget Owner, long Revision, Rect Frame, DesktopMatch[] Marks,
        Rect[] Occupied, bool Guide, AnnotationScene Scene, long? HiddenAt = null);
    Drawing? drawing;

    internal MarkLayer? VisibleDrawing => drawing is { HiddenAt:null } ? ring?.Tag as MarkLayer : null;
    internal AnnotationScene? VisibleScene => VisibleDrawing == null ? null : drawing?.Scene;

    void RememberDrawing(IReadOnlyList<DesktopMatch> marks, Rect[] occupied, bool guide, AnnotationScene? scene = null)
    {
        if (marks.Count == 0 || marks.Any(m => !m.ReadOnly || m.Command.Action != DesktopAction.Point)) return;
        scene ??= AnnotationScene.Guide(marks.Select(m=>m.Command.Note).ToArray());
        drawing = new(target, dispatch.ScreenRevision, marks[0].Frame, marks.ToArray(), occupied, guide, scene);
    }

    bool CanKeepDrawing => VisibleDrawing != null && request == null && approval == null &&
        !sharing && !submitting && pending is not { ReadOnly:false };

    void DrawNote(AnnotationScene scene)
    {
        var frame = target.Frame;
        var work = BarWorkArea();
        if (work.IsEmpty || frame.IsEmpty) throw new InvalidOperationException("Missing note surface");
        // Anchor free text to the bar's monitor, independently of scroll.
        Clear();
        Position();
        var item = scene.Items.Single();
        var layer = new ScreenNote(item.Text!, work, work, item.Style);
        layer.Update(item);
        DrawOverlay(work, layer);
        drawing = new(target, dispatch.ScreenRevision, frame, [], [], false, scene);
    }

    bool DrawingBelongsHere(Drawing previous) =>
        previous.Owner == target && previous.Revision == dispatch.ScreenRevision &&
        target.Visible && target.Frame == previous.Frame &&
        (previous.HiddenAt == null || Environment.TickCount64 - previous.HiddenAt <= ContextLifetimeMs);

    void Redraw(Drawing previous, AnnotationScene scene, Rect[] occupied)
    {
        // A partial clear keeps the surviving IDs and their original UIA
        // anchors. Rebuild the watch list only when the set itself changes.
        var first = scene.Items[0];
        bool fewer = scene.Items.Count != previous.Scene.Items.Count;
        bool guide = previous.Guide || !scene.IsNote && (first.Text != null || first.Placement != MarkPlacement.Auto);
        if (!fewer && VisibleDrawing is { } layer && guide == previous.Guide)
        {
            if (layer is ScreenNote note) note.Update(first);
            else if (layer is GuideLayer group) group.Update(scene.Items);
            else layer.Restyle(first.Style);
            drawing = previous with { Scene = scene };
        }
        else if (scene.IsNote) DrawNote(scene);
        else if (guide)
        {
            var marks = fewer
                ? previous.Marks.Where((_,i) => scene.Items.Any(item => item.Id == previous.Scene.Items[i].Id)).ToArray()
                : previous.Marks;
            ShowGuide(marks, null, occupied, scene, replay:false);
        }
        else
        {
            Clear();
            pending = previous.Marks[0];
            Position();
            var mark = ProjectMark(pending);
            DrawOverlay(mark.Frame, new DesktopMarker(mark.Command.Shape, mark, first.Style));
            WatchMarks(previous.Marks);
            drawing = previous with { Scene = scene, HiddenAt = null };
        }
        ActionLabel.Text = "";
    }

    async Task<Outcome> UpdateDrawingAsync(DesktopCommand command, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Outcome.Stopped;
        if (!command.ValidDrawing || approval != null || dispatch.Busy || pending is { ReadOnly:false } || !OwnsFocus())
        {
            InterruptPlan();
            Hint.Text = "当前操作已暂停，请重新指定标注。";
            return Outcome.Rejected;
        }

        int ticket = version;
        var previous = drawing;
        try
        {
            if (Following && !target.Background &&
                (command.Action==DesktopAction.ScreenNote || previous==null && notes!=null))
                return await DrawLiveNote(command,ct);
            if (command.Action == DesktopAction.ScreenNote)
            {
                InterruptPlan();
                ticket = version;
                DrawNote(AnnotationScene.Note(command.Value));
                Hint.Text = "已显示便签，可继续说「放大一点」";
                return Outcome.Pointed;
            }
            if (previous == null)
            {
                InterruptPlan();
                Hint.Text = "当前没有标注。请先指出一个位置或显示便签。";
                return Outcome.Rejected;
            }

            var scene = previous.Scene.Edit(command);
            if (scene?.Items.Count == 0)
            {
                InterruptPlan();
                Hint.Text = "已清除标注";
                return Outcome.Pointed;
            }

            bool current = DrawingBelongsHere(previous);
            var occupied = previous.Occupied;
            if (current && previous.Marks.Length != 0)
            {
                // Never resurrect a coordinate without a verifiable identity.
                current = previous.Marks.All(m => m.Origin != null);
                if (current)
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(1850);
                    var token = limit.Token;
                    current = await Task.Run(() => MarksStillMatch(previous.Owner, previous.Marks, token), token)
                        .WaitAsync(token);
                    if (current && !previous.Guide && (command.Value == "text" ||
                        scene?.Items[0].Placement is not (null or MarkPlacement.Auto)))
                        occupied = await FreeSpaceAsync(token);
                }
            }
            if (ct.IsCancellationRequested || ticket != version || !ReferenceEquals(previous,drawing)) return Outcome.Stopped;
            if (current && OwnsFocus() && DrawingBelongsHere(previous))
            {
                if (scene == null)
                {
                    if (VisibleDrawing == null) Redraw(previous,previous.Scene,occupied);
                    Hint.Text = command.Replacement?.Length > 36 && !previous.Scene.IsNote ?
                        "每条指引最多 36 个字" : "请指定画面中的标注编号。";
                    return Outcome.Rejected;
                }
                Redraw(previous, scene, occupied);
                bool same = previous.Scene.Items.SequenceEqual(scene.Items);
                Hint.Text = command.Value switch
                {
                    "larger" => same ? "标注已是最大" : "已放大标注",
                    "smaller" => same ? "标注已是最小" : "已缩小标注",
                    "text" => "已修改标注文字",
                    "clear" => "已移除这条标注",
                    "reset" => "已恢复默认样式",
                    "red" or "blue" or "green" or "amber" => "已更新标注颜色",
                    _ => "已调整标注位置"
                };
                return Outcome.Pointed;
            }
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested || ticket != version) return Outcome.Stopped;
            StepFailed?.Invoke(ex);
        }
        InterruptPlan();
        Hint.Text = "原位置已变化，请重新指定标注。";
        return Outcome.Rejected;
    }

    async Task LocalDrawingAsync(DesktopCommand command)
    {
        if (request != null) Cancel("");
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        request = source;
        try
        {
            var outcome = await UpdateDrawingAsync(command, source.Token);
            if (request == source && outcome == Outcome.Pointed) ReadyForText(Hint.Text);
        }
        finally { if (request == source) request = null; }
    }
}
