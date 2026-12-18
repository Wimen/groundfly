using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

// A task can outlive the model's most recent picture. Remember only physical
// locations that received a complete pointer batch and changed locally. An
// address is never an instruction to press it or to pick a replacement.
internal sealed class VisualHistory
{
    readonly List<(ImagePoint Point,Rect? Region)> delivered=[];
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
        if (changed is { } patch && (patch.IsEmpty || !canvas.Surface.Contains(patch))) changed=null;
        if (delivered.Count<Collaboration.MaxActions) delivered.Add((point,changed));
    }

    internal string? Conflict(ImagePoint point)
    {
        if (delivered.Count==0) return null;
        // Quantization in the model can move the pointer by a few pixels.
        // Withhold only this proposal. Never synthesize a nearby position.
        var area=owner is { } scope ? CollaborationView.Project(scope,screen,0,point) : null;
        foreach (var (p,region) in delivered)
            if (Math.Abs(point.X-p.X)<=7 && Math.Abs(point.Y-p.Y)<=7 ||
                region is { } patch && area is { } bounds &&
                    patch.Contains(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2))
                return "你已点击过这个位置。重复点击已被拒绝，应用未收到输入。请从 current_view 中核对其他可见目标，换到确实不同的位置，不能微调旧坐标。没有把握就等用户或结束。";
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
        string points=string.Join("、",delivered.Select(p=>$"({p.Point.X},{p.Point.Y})"));
        return $"{range}禁止再点的历史位置：{points}。这些位置已有局部变化。根据 current_view 核对当前状态。若任务需要空位，排除已占用位置。";
    }
}
