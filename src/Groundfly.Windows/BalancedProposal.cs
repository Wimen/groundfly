using System.Windows;
using System.Windows.Controls;

namespace Groundfly.Windows;

// Keep short two-line proposals together without inserting line breaks
// into the text read by accessibility tools. Longer copy keeps all its space.
public sealed class BalancedProposal : Decorator
{
    double limit;

    protected override Size MeasureOverride(Size available)
    {
        limit = double.PositiveInfinity;
        var normal = base.MeasureOverride(available);
        if (Child is not TextBlock title || !double.IsFinite(available.Width) ||
            !double.IsFinite(title.LineHeight) || Math.Abs(normal.Height - 2*title.LineHeight) > 1 ||
            title.Text.Contains('\n')) return normal;

        var width = Math.Floor(available.Width * .78);
        var shorter = base.MeasureOverride(new Size(width,available.Height));
        if (shorter.Height > normal.Height + 1) return base.MeasureOverride(available);
        limit = width;
        return shorter;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        base.ArrangeOverride(new Size(Math.Min(finalSize.Width,limit), finalSize.Height));
        return finalSize;
    }
}
