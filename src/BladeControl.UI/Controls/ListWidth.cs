using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace BladeControl.UI.Controls;

/// <summary>
/// Around a row of a list: the row takes the width the list has, and asks for none of its own. A list
/// lays out all its rows as wide as the widest it keeps. When it gets narrower, a row that is no longer
/// in view keeps its old width for a while, and without this all others lose their right edge to it.
/// </summary>
public sealed class ListWidth : Decorator
{
    protected override AutomationPeer OnCreateAutomationPeer() => new QuietPeer(this);

    protected override Size MeasureOverride(Size constraint) => double.IsInfinity(constraint.Width)
        ? base.MeasureOverride(constraint)
        : new Size(0, base.MeasureOverride(constraint).Height);
}
