using System.Windows;
using System.Windows.Interop;
using Groundfly.Core;
using static Groundfly.Windows.Native;

namespace Groundfly.Windows;

public partial class DesktopBar
{
    sealed record NotesWindow(ControlScope Scope,int Title,Window Overlay,AnchoredNotes Layer);
    NotesWindow? notes;
    internal AnchoredNotes? VisibleNotes => notes?.Layer;

    void DropNotes()
    {
        var previous=notes;
        notes=null;
        previous?.Overlay.Close();
    }

    bool SurfaceCurrent(DesktopTarget owner,int title,ControlScope scope)
    {
        if (target!=owner || owner.Background || !IsVisible || !owner.Visible ||
            !DesktopScreen.CanInteract() || WindowCatalog.TitleStamp(owner)!=title) return false;
        var front=GetForegroundWindow();
        if (front!=owner.Handle && front!=new WindowInteropHelper(this).Handle) return false;
        try { return ControlScope.Read(owner)==scope; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    // A verified edit advances the input revision but does not revoke text
    // attached to this window. A new tab, client rectangle or owner does.
    void CheckNotes()
    {
        if (notes is { } live && !SurfaceCurrent(target,live.Title,live.Scope)) DropNotes();
    }

    Outcome DrawNotes(DesktopCommand command,WindowFrame frame,int title)
    {
        if (!command.ValidDrawing || frame.Scope is not { } scope ||
            !SurfaceCurrent(target,title,scope)) return Outcome.Stale;
        CheckNotes();
        var previous=notes?.Layer.Scene;
        if (command.Action==DesktopAction.ScreenNote && previous?.Items.Last().Text==command.Value)
            return Outcome.Rejected;
        var next=command.Action==DesktopAction.ScreenNote
            ? previous==null ? AnnotationScene.Note(command.Value) : previous.AppendNote(command.Value)
            : previous?.Edit(command);
        if (next==null) return Outcome.Rejected;
        if (next.Items.Count==0) DropNotes();
        else if (notes is { } current) current.Layer.Update(frame,next);
        else
        {
            var layer=new AnchoredNotes(frame,next);
            var window=OpenOverlay(frame.Bounds,layer,layer);
            notes=new(scope,title,window,layer);
            UpdateGuideExclusion();
        }
        return Outcome.Pointed;
    }

    async Task<Outcome> DrawLiveNote(DesktopCommand command,CancellationToken ct)
    {
        int ticket=version;
        var owner=target;
        if (WindowCatalog.TitleStamp(owner) is not int title) return Outcome.Rejected;
        var frame=await Task.Run(()=>WindowFrame.Capture(owner),ct).WaitAsync(TimeSpan.FromSeconds(2),ct);
        if (ticket!=version || !Following || !OwnsFocus() || owner!=target || ct.IsCancellationRequested)
            return Outcome.Stopped;
        InterruptPlan();
        var result=DrawNotes(command,frame,title);
        Hint.Text=result==Outcome.Pointed ? "" : "请重新指定要改的标注。";
        return result;
    }
}
