using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

// Keep the model's own dispatch history separate from local protection
// of visible edits. Exclusions have no order, gesture or user identity.
// Only the assistant's own points can appear in a planning observation.
internal sealed class VisualHistory
{
    readonly List<ImagePoint> delivered=[];
    readonly HashSet<Rect> excluded=[];
    ControlScope? owner;
    DesktopScreen.Layout? screen;
    BrowserCanvas? surface;
    int? page;
    internal BrowserCanvas? Surface => surface;

    internal void Clear()
    {
        owner=null;
        screen=null;
        surface=null;
        page=null;
        delivered.Clear();
        excluded.Clear();
    }

    internal void Observe(ControlScope? scope,int? title,DesktopScreen.Layout? layout)
    {
        if (scope==null || scope!=owner || page!=title || screen?.SameAs(layout)!=true) Clear();
    }

    internal void Record(ControlScope scope,int title,DesktopScreen.Layout layout,BrowserCanvas canvas,ImagePoint point,Rect? changed=null)
    {
        Observe(scope,title,layout);
        if (surface!=canvas) Clear();
        owner=scope;
        page=title;
        screen=layout;
        surface=canvas;
        if (delivered.Count<Collaboration.MaxActions) delivered.Add(point);
        if (changed is { } patch) Protect(canvas,patch);
    }

    internal void Protect(BrowserCanvas canvas,Rect patch)
    {
        if (canvas==surface && !patch.IsEmpty && patch.Width>0 && patch.Height>0 &&
            canvas.Surface.Contains(patch) && excluded.Count<2*Collaboration.MaxActions) excluded.Add(patch);
    }

    internal string? Conflict(ImagePoint point)
    {
        if (delivered.Count==0) return null;
        // Echo only the model's own rejected proposal. Never return
        // protected bounds, the user's pointer or a replacement target.
        string rejected=FormattableString.Invariant($"你提议的({point.X},{point.Y})没有点击。");
        // Quantization in the model can move the pointer by a few pixels.
        // Withhold only this proposal. Never synthesize a nearby position.
        if (delivered.Any(p=>Math.Abs(point.X-p.X)<=7 && Math.Abs(point.Y-p.Y)<=7))
            return rejected+"你已点击过这个位置。核对最新图形，另选一个明显不同的目标，不要微调旧坐标。没有把握就等用户。";
        if (owner is { } scope && CollaborationView.Project(scope,screen,0,point) is { } area &&
            excluded.Any(p=>p.Contains(area.Left+area.Width/2,area.Top+area.Height/2)))
            return rejected+"该位置与已经变化的图形重叠。排除该处和邻近偏移，即使读图称其为空。核对 current_view 中其他方向的可见目标，无法区分就请用户接手。";
        return null;
    }

    internal string Facts()
    {
        if (delivered.Count==0 || surface==null || screen==null || owner==null) return "";
        var area=surface.Surface;
        var range="";
        // Do not disclose physical desktop or browser identifiers. The
        // coordinates below refer to the shared view, never client DIPs.
        if (screen.Count==1 && screen.Bounds.Contains(area))
        {
            var b=screen.Bounds;
            int X(double value)=>(int)Math.Round((value-b.Left)*1000/(b.Width-1));
            int Y(double value)=>(int)Math.Round((value-b.Top)*1000/(b.Height-1));
            range=$"网页画布左上({X(area.Left)},{Y(area.Top)})，右下({X(area.Right-1)},{Y(area.Bottom-1)})。";
        }
        string points=string.Join("、",delivered.Select(p=>$"({p.X},{p.Y})"));
        return $"{range}禁止再点的历史位置：{points}。这些位置已有局部变化。根据 current_view 核对当前状态。若任务需要空位，排除已占用位置。";
    }
}
