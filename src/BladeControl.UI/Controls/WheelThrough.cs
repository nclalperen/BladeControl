using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BladeControl.UI.Controls;

/// <summary>
/// A list that scrolls by itself inside something that scrolls too. Once it is at its end the mouse
/// wheel moves what is around it; without this it would stop there.
/// </summary>
public static class WheelThrough
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn",
        typeof(bool),
        typeof(WheelThrough),
        new PropertyMetadata(false, OnIsOnChanged));

    public static bool GetIsOn(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsOnProperty);
    }

    public static void SetIsOn(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsOnProperty, value);
    }

    private static void OnIsOnChanged(
        DependencyObject element,
        DependencyPropertyChangedEventArgs args)
    {
        if (element is not UIElement list)
        {
            return;
        }

        list.PreviewMouseWheel -= OnWheel;
        if (args.NewValue is true)
        {
            list.PreviewMouseWheel += OnWheel;
        }
    }

    private static void OnWheel(object sender, MouseWheelEventArgs args)
    {
        var list = (UIElement)sender;
        ScrollViewer? inner = ScrollerIn(list);
        bool moves = inner is not null &&
            (args.Delta > 0
                ? inner.VerticalOffset > 0
                : inner.VerticalOffset < inner.ScrollableHeight);
        if (moves || VisualTreeHelper.GetParent(list) is not UIElement around)
        {
            return;
        }

        args.Handled = true;
        around.RaiseEvent(new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent
        });
    }

    private static ScrollViewer? ScrollerIn(DependencyObject element)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(element, index);
            if ((child as ScrollViewer ?? ScrollerIn(child)) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
