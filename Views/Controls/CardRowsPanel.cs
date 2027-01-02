using System.Windows;
using System.Windows.Controls;

namespace TweakHub.Views.Controls;

/// <summary>
/// Cards in equal columns, at most three, fewer when narrow. The children come in pairs, a card and its details:
/// visible details take the full width under the row of their card, so the neighbouring cards do not stretch.
/// Keeping each pair together also makes Tab go from a card straight into what it opened.
/// </summary>
public sealed class CardRowsPanel : Panel
{
    internal const double MinCardWidth = 260;
    private const int MaxColumns = 3;

    internal static int ColumnsFor(double width) =>
        double.IsInfinity(width) ? MaxColumns : Math.Clamp((int)(width / MinCardWidth), 1, MaxColumns);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MaxColumns * MinCardWidth : availableSize.Width;
        var columns = ColumnsFor(width);
        for (var i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Measure(new Size(i % 2 == 0 ? width / columns : width, double.PositiveInfinity));
        return new Size(width, Layout(width, arrange: false));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width, arrange: true);
        return finalSize;
    }

    private double Layout(double width, bool arrange)
    {
        var columns = ColumnsFor(width);
        var top = 0.0;
        for (var first = 0; first < InternalChildren.Count; first += columns * 2)
        {
            var end = Math.Min(first + columns * 2, InternalChildren.Count);
            var height = 0.0;
            for (var i = first; i < end; i += 2) height = Math.Max(height, InternalChildren[i].DesiredSize.Height);
            if (arrange)
                for (var i = first; i < end; i += 2)
                    InternalChildren[i].Arrange(new Rect((i - first) / 2 * width / columns, top, width / columns, height));
            top += height;
            for (var i = first + 1; i < end; i += 2)
            {
                var details = InternalChildren[i];
                if (arrange) details.Arrange(new Rect(0, top, width, details.DesiredSize.Height));
                top += details.DesiredSize.Height;
            }
        }
        return top;
    }
}
