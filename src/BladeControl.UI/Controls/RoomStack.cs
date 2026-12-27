using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace BladeControl.UI.Controls;

/// <summary>
/// A stack in which some parts give way, one step after the other, until the rest fits into
/// <see cref="Room"/>.
/// </summary>
/// <remarks>
/// At step 0 everything is there. A part with <see cref="UpToProperty"/> goes after that step, and
/// one with <see cref="FromProperty"/> comes at that step, to stand in for one that went. The first
/// step at which everything fits is taken. It depends on the sizes alone, never on what was shown
/// before, so it cannot flicker between two. That is also why new room has the
/// <see cref="ScrollViewer"/> around it measure again: until then the parts can have been too high for a
/// moment, and beside the scroll bar of that moment a sentence may take a line more and keep the bar there.
/// </remarks>
public sealed class RoomStack : Panel
{
    private const int Always = int.MaxValue;

    /// <summary>Layout rounds to whole pixels.</summary>
    private const double Tolerance = 0.01;

    public static readonly DependencyProperty RoomProperty = DependencyProperty.Register(
        nameof(Room),
        typeof(double),
        typeof(RoomStack),
        new FrameworkPropertyMetadata(
            0d,
            FrameworkPropertyMetadataOptions.AffectsMeasure,
            (stack, _) => (((RoomStack)stack).Parent as ScrollViewer)?.InvalidateMeasure()));

    public static readonly DependencyProperty UpToProperty = DependencyProperty.RegisterAttached(
        "UpTo",
        typeof(int),
        typeof(RoomStack),
        new FrameworkPropertyMetadata(
            Always,
            FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static readonly DependencyProperty FromProperty = DependencyProperty.RegisterAttached(
        "From",
        typeof(int),
        typeof(RoomStack),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    /// <summary>The height there is, with this panel's margin.</summary>
    public double Room
    {
        get => (double)GetValue(RoomProperty);
        set => SetValue(RoomProperty, value);
    }

    /// <summary>How many steps of giving way were needed.</summary>
    public int Step { get; private set; }

    /// <summary>The last step at which this part is shown.</summary>
    public static int GetUpTo(DependencyObject part) => (int)part.GetValue(UpToProperty);

    public static void SetUpTo(DependencyObject part, int value) => part.SetValue(UpToProperty, value);

    /// <summary>The first step at which this part is shown.</summary>
    public static int GetFrom(DependencyObject part) => (int)part.GetValue(FromProperty);

    public static void SetFrom(DependencyObject part, int value) => part.SetValue(FromProperty, value);

    protected override AutomationPeer OnCreateAutomationPeer() => new QuietPeer(this);

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0;
        int last = 0;
        foreach (UIElement part in InternalChildren)
        {
            part.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, part.DesiredSize.Width);
            last = Math.Max(last, GetFrom(part));
            if (GetUpTo(part) is not Always and int upTo)
            {
                last = Math.Max(last, upTo + 1);
            }
        }

        double room = Room - Margin.Top - Margin.Bottom + Tolerance;
        int step = 0;
        while (step < last && HeightAt(step) > room)
        {
            step++;
        }

        Step = step;
        foreach (UIElement part in InternalChildren)
        {
            if (GetFrom(part) > 0 || GetUpTo(part) != Always)
            {
                // Hidden, not collapsed: it must still say how much room it would need.
                part.SetCurrentValue(
                    VisibilityProperty,
                    IsShownAt(part, step) ? Visibility.Visible : Visibility.Hidden);
            }
        }

        return new Size(width, HeightAt(step));
    }

    /// <remarks>The last part, if it gives way first, also gets what is left over.</remarks>
    protected override Size ArrangeOverride(Size finalSize)
    {
        double top = 0;
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            UIElement part = InternalChildren[index];
            bool shown = IsShownAt(part, Step);
            double height = part.DesiredSize.Height;
            if (shown && height > 0 && index == InternalChildren.Count - 1 && GetUpTo(part) == 0)
            {
                height = Math.Max(height, finalSize.Height - top);
            }

            part.Arrange(new Rect(0, shown ? top : 0, finalSize.Width, height));
            top += shown ? height : 0;
        }

        return finalSize;
    }

    private double HeightAt(int step)
    {
        double height = 0;
        foreach (UIElement part in InternalChildren)
        {
            height += IsShownAt(part, step) ? part.DesiredSize.Height : 0;
        }

        return height;
    }

    private static bool IsShownAt(DependencyObject part, int step) =>
        step >= GetFrom(part) && step <= GetUpTo(part);
}
