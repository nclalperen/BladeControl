using System.Windows;

namespace BladeControl.UI.Controls;

/// <summary>
/// Lets a drawing rest while it is scrolled out of view. Whoever scrolls it says so, and once it is
/// back it draws the newest readings before anyone can see the old ones.
/// </summary>
public static class InView
{
    public static readonly DependencyProperty IsSeenProperty = DependencyProperty.RegisterAttached(
        "IsSeen",
        typeof(bool),
        typeof(InView),
        new PropertyMetadata(true, OnIsSeenChanged));

    public static bool GetIsSeen(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsSeenProperty);
    }

    public static void SetIsSeen(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsSeenProperty, value);
    }

    private static void OnIsSeenChanged(
        DependencyObject element,
        DependencyPropertyChangedEventArgs args) => (element as UIElement)?.InvalidateVisual();
}
