using System.Windows;
using System.Windows.Media;
using Groundfly.Core;

namespace Groundfly.Windows;

// Restyling keeps the same overlay, target geometry and pointer timeline.
internal abstract class MarkLayer : FrameworkElement
{
    internal MarkStyle CurrentStyle { get; private set; }
    protected Rect BarArea { get; private set; } = Rect.Empty;

    protected MarkLayer(MarkStyle style)
    {
        CurrentStyle = style;
        IsHitTestVisible = false;
    }

    internal virtual void Restyle(MarkStyle style)
    {
        VerifyAccess();
        if (style == CurrentStyle) return;
        CurrentStyle = style;
        InvalidateVisual();
    }

    internal void Avoid(Rect bar)
    {
        if (bar == BarArea) return;
        BarArea = bar;
        InvalidateVisual();
    }

    protected double Scale => ScaleFor(CurrentStyle);

    protected static double ScaleFor(MarkStyle style) => style.SizeStep switch
    {
        < 0 => 12 / 13.5, 0 => 1, 1 => 1.25, _ => 1.5
    };

    protected MarkInk Ink => MarkInk.For(CurrentStyle.Color, SystemParameters.HighContrast);
}

internal static class MarkDirection
{
    internal static Vector Direction(this MarkPlacement placement) => placement switch
    {
        MarkPlacement.Top => new(0, -1), MarkPlacement.Bottom => new(0, 1),
        MarkPlacement.Left => new(-1, 0), MarkPlacement.Right => new(1, 0),
        MarkPlacement.TopLeft => new(-1, -1), MarkPlacement.TopRight => new(1, -1),
        MarkPlacement.BottomLeft => new(-1, 1), MarkPlacement.BottomRight => new(1, 1),
        _ => default
    };
}

// A white keyline keeps the pointer legible over dark applications. The
// caption uses a deeper shade of the selected color on light paper.
internal sealed class MarkInk
{
    static readonly MarkInk Blue = new(Color.FromRgb(36, 95, 238), Color.FromRgb(30, 81, 224),
        Color.FromRgb(44, 162, 255), Color.FromRgb(25, 37, 65), Color.FromRgb(246, 250, 255));
    static readonly MarkInk Red = new(Color.FromRgb(218, 38, 65), Color.FromRgb(190, 23, 52),
        Color.FromRgb(255, 87, 88), Color.FromRgb(173, 22, 49), Color.FromRgb(255, 246, 247));
    static readonly MarkInk Green = new(Color.FromRgb(4, 123, 92), Color.FromRgb(0, 101, 73),
        Color.FromRgb(27, 184, 127), Color.FromRgb(0, 99, 73), Color.FromRgb(243, 252, 249));
    static readonly MarkInk Amber = new(Color.FromRgb(179, 91, 3), Color.FromRgb(154, 71, 0),
        Color.FromRgb(246, 154, 22), Color.FromRgb(135, 67, 0), Color.FromRgb(255, 249, 239));
    static readonly MarkInk Contrast = new(Colors.Black, Colors.Black, Colors.Black, Colors.Black, Colors.White);

    internal static MarkInk For(MarkColor color, bool highContrast) => highContrast ? Contrast : color switch
    {
        MarkColor.Red => Red, MarkColor.Green => Green, MarkColor.Amber => Amber, _ => Blue
    };

    internal Brush Edge { get; }
    internal Brush Caption { get; }
    internal Brush Badge { get; }
    internal Brush Paper { get; }
    internal Brush Tint { get; }
    internal Brush Glow { get; }
    readonly Color start, end;
    internal bool HighContrast => this == Contrast;

    MarkInk(Color edge, Color start, Color end, Color text, Color paper)
    {
        this.start = start;
        this.end = end;
        Edge = new SolidColorBrush(edge);
        Caption = new SolidColorBrush(text);
        Paper = new LinearGradientBrush(Colors.White, paper, 64);
        Badge = new LinearGradientBrush(edge, start, 50);
        Tint = new SolidColorBrush(Color.FromArgb(10, edge.R, edge.G, edge.B));
        Glow = new SolidColorBrush(Color.FromArgb(38, edge.R, edge.G, edge.B));
        foreach (var brush in new[] { Edge, Caption, Paper, Badge, Tint, Glow }) brush.Freeze();
    }

    internal Brush Arrow(Point tip, Point tail) => HighContrast ? Edge :
        new LinearGradientBrush(start, end, tip, tail) { MappingMode = BrushMappingMode.Absolute };
}
