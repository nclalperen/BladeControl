using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace BladeControl.UI.Controls;

/// <summary>
/// Two columns of cards beside each other, or one below the other where two would get too narrow
/// to read. The cards of a row are as tall as the tallest of them.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    private const int MostColumns = 2;
    private const double Gap = 14;

    /// <summary>The narrowest a card may be before the columns become one.</summary>
    private const double NarrowestColumn = 340;

    private readonly List<double> _heights = [];

    protected override AutomationPeer OnCreateAutomationPeer() => new QuietPeer(this);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width)
            ? (MostColumns * NarrowestColumn) + Gap
            : availableSize.Width;
        (int columns, double each) = ColumnsIn(width);
        _heights.Clear();
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            InternalChildren[index].Measure(new Size(each, double.PositiveInfinity));
            double height = InternalChildren[index].DesiredSize.Height;
            if (index % columns == 0)
            {
                _heights.Add(height);
            }
            else
            {
                _heights[^1] = Math.Max(_heights[^1], height);
            }
        }

        return new Size(width, _heights.Sum() + (Gap * Math.Max(0, _heights.Count - 1)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        (int columns, double each) = ColumnsIn(finalSize.Width);
        double top = 0;
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            int column = index % columns;
            if (index > 0 && column == 0)
            {
                top += _heights[(index / columns) - 1] + Gap;
            }

            InternalChildren[index].Arrange(
                new Rect(column * (each + Gap), top, each, _heights[index / columns]));
        }

        return finalSize;
    }

    private static (int Columns, double Each) ColumnsIn(double width)
    {
        int columns = Math.Clamp((int)((width + Gap) / (NarrowestColumn + Gap)), 1, MostColumns);
        return (columns, Math.Max(0, (width - (Gap * (columns - 1))) / columns));
    }
}
