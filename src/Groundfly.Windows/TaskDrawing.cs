using System.Windows;
using System.Windows.Automation;
using Groundfly.Core;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    // A task guide belongs to the exact observed window. A spoken revision
    // may edit its text, never turn the suggestion into a click target.
    sealed record TaskGuide(CollaborationView View,GuideLayer Layer,DesktopMatch Mark,AnnotationScene Scene);
    TaskGuide? taskGuide;

    void RetireTaskGuide()
    {
        if (taskGuide==null) return;
        if (ring?.Tag==taskGuide.Layer) CloseOverlay();
        taskGuide=null;
        guideBounds=null;
        if (parked!=null) SchedulePosition();
    }

    void ObserveDrawings(CollaborationView next,bool changed)
    {
        if (taskGuide!=null && !taskGuide.View.Equivalent(next)) RetireTaskGuide();
        CheckNotes();
        if (changed && notes is { } live && next.Frame is { } frame && frame.Matches(live.Scope))
            live.Layer.Update(frame,live.Layer.Scene);
    }

    // Exact UIA names take priority. If only a picture is available, use
    // the projection of this observation, never a different desktop frame.
    static async Task<DesktopMatch?> ReadPoint(CollaborationView view,DesktopCommand command,CancellationToken ct)
    {
        if (view.Frame?.Scope is not { } scope || command.Action!=DesktopAction.Point) return null;
        Rect? projected=command.Point is { } point
            ? CollaborationView.Project(scope,view.Layout,view.Stamp.Revision,point) : null;
        if (command.Point!=null && projected==null) return null;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(900);
        var token=budget.Token;
        try
        {
            var marks=await Task.Run(()=>view.Target.PointCandidates(command,token,projected),token).WaitAsync(token);
            if (marks is [var match] && match.ReadOnly && match.Frame==scope.Frame &&
                scope.Client.Contains(match.Bounds) && (match.Id.Length>0 || match.Bounds==projected)) return match;
            if (projected is { } focus && marks.Where(m=>m.ReadOnly && m.Frame==scope.Frame &&
                scope.Client.Contains(m.Bounds) && m.Bounds.IntersectsWith(focus)).ToArray() is [var hit]) return hit;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) {}
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or ElementNotAvailableException
            or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException) {}
        ct.ThrowIfCancellationRequested();
        return projected is { } area ? new DesktopMatch(command,scope.Frame,area,[],Mechanism.Highlight) : null;
    }

    async Task<Outcome> ShowTaskDrawing(CollaborationView view,DesktopCommand command,
        Func<CancellationToken,Task<bool>> current,CancellationToken ct)
    {
        if (view.Frame?.Scope is not { } scope || view.Stamp.Title is not int title) return Outcome.Rejected;
        DesktopMatch? point=null;
        if (command.Action==DesktopAction.Point)
        {
            point=await ReadPoint(view,command,ct);
            if (point==null) return Outcome.Rejected;
        }
        if (!await current(ct)) return Outcome.Stale;
        ct.ThrowIfCancellationRequested();
        if (view.Target!=target || !SurfaceCurrent(target,title,scope) || view.Stamp!=TaskStamp())
            return Outcome.Stale;
        if (point!=null)
        {
            RetireTaskGuide();
            var layer=new GuideLayer([point],[]);
            var scene=AnnotationScene.Guide([command.Note]);
            layer.Update(scene.Items);
            guideBounds=[point.Bounds];
            Position();
            DrawOverlay(point.Frame,layer,[point]);
            taskGuide=new(view,layer,point,scene);
            return Outcome.Pointed;
        }
        if (command.Action==DesktopAction.Annotation && taskGuide is { } previous)
        {
            if (!previous.View.Equivalent(view)) return Outcome.Stale;
            var edited=previous.Scene.Edit(command);
            if (edited==null) return Outcome.Rejected;
            if (edited.Items.Count==0) RetireTaskGuide();
            else
            {
                // A spoken interruption hid the old HWND. Its content is
                // not reusable, even when pixels and identity still match.
                var layer=ring?.Tag==previous.Layer ? previous.Layer : new GuideLayer([previous.Mark],[]);
                layer.Update(edited.Items);
                if (layer!=previous.Layer) DrawOverlay(previous.Mark.Frame,layer);
                taskGuide=previous with { Scene=edited, Layer=layer };
            }
            return Outcome.Pointed;
        }
        if (command.Action==DesktopAction.ScreenNote) RetireTaskGuide();
        return DrawNotes(command,view.Frame,title);
    }
}
