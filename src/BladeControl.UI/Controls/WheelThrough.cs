using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BladeControl.UI.Controls;

/// <summary>
/// A list or a drop-down inside something that scrolls. Once the list is at its end the mouse wheel
/// moves what is around it; without this it would stop there. A closed drop-down never takes the
/// wheel, because WPF would change the choice with it. An open one keeps it for its own list.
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
        if (sender is ComboBox { IsDropDownOpen: true })
        {
            return;
        }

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
