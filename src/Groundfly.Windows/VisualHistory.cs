using System.Windows;
using Groundfly.Core;

namespace Groundfly.Windows;

// A task can outlive the model's most recent picture. Remember only physical
// locations that received a complete pointer batch and changed locally. An
// address is never an instruction to press it or to pick a replacement.
internal sealed class VisualHistory
{
    readonly List<ImagePoint> delivered=[];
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

    internal void Record(ControlScope scope,int title,DesktopScreen.Layout layout,BrowserCanvas canvas,ImagePoint point)
    {
        Observe(scope,title,layout);
        if (surface!=canvas) Clear();
        owner=scope;
        page=title;
        screen=layout;
        surface=canvas;
        if (delivered.Count<Collaboration.MaxActions) delivered.Add(point);
    }

    internal string? Conflict(ImagePoint point)
    {
        if (delivered.Count==0) return null;
        // Quantization in the model can move the pointer by a few pixels.
        // Withhold only this proposal. Never synthesize a nearby position.
        foreach (var p in delivered)
            if (Math.Abs(point.X-p.X)<=7 && Math.Abs(point.Y-p.Y)<=7)
                return $"你已点击过 ({p.X},{p.Y}) 附近，此次未执行。请查看最新画面，重新选择未操作过的目标、等待或结束。";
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
        return $"{range}你在当前画布已点击并看到局部变化的位置为{points}。不要重复。根据本轮可见信息核对效果。";
    }
}
