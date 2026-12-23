using System.Windows;
using System.Windows.Controls;

namespace BladeControl.UI.Controls;

/// <summary>
/// Around a row of a list: the row takes the width the list has, and asks for none of its own. A list
/// remembers the widest row it ever measured and lays out all rows that wide, so without this they
/// lose their right edge as soon as the list gets narrower.
/// </summary>
public sealed class ListWidth : Decorator
{
    protected override Size MeasureOverride(Size constraint) => double.IsInfinity(constraint.Width)
        ? base.MeasureOverride(constraint)
        : new Size(0, base.MeasureOverride(constraint).Height);
}
