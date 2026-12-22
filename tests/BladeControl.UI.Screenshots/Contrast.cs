using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Calculates how well everything a control or window draws stands out from what is behind it, from
/// the colours it really ended up with. Used on the real windows by the picture job and on every
/// control of the theme by the tests.
/// </summary>
internal static class Contrast
{
    public const double ForText = 5;

    /// <summary>For the borders of controls, and for signs without words.</summary>
    public const double ForShapes = 3;

    public static double Ratio(Color one, Color other)
    {
        double first = Luminance(one);
        double second = Luminance(other);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    /// <summary>What is too faint in this part of a window, each once, in words.</summary>
    public static IReadOnlyList<string> Problems(Visual root, Color behind)
    {
        var problems = new SortedSet<string>(StringComparer.Ordinal);
        Walk(root, behind, [], problems);
        return [.. problems];
    }

    /// <summary>
    /// Puts every control under this one into the look it has under the mouse, or takes it out
    /// again. A test has no mouse, so this sets what WPF sets when one arrives.
    /// </summary>
    public static void SetMouseOver(DependencyObject root, bool over)
    {
        foreach (Control control in Below(root).OfType<Control>().Where(item => item.IsEnabled))
        {
            Set(control, typeof(UIElement), "IsMouseOverPropertyKey", over);
        }
    }

    /// <summary>The same for a mouse button that is held down.</summary>
    public static void SetPressed(DependencyObject root, bool pressed)
    {
        foreach (ButtonBase button in Below(root).OfType<ButtonBase>().Where(item => item.IsEnabled))
        {
            Set(button, typeof(ButtonBase), "IsPressedPropertyKey", pressed);
        }
    }

    private static void Set(DependencyObject target, Type owner, string field, bool value)
    {
        var key = (DependencyPropertyKey)(owner.GetField(
            field,
            BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) ??
            throw new InvalidOperationException($"WPF no longer has {field}."));
        if (value)
        {
            target.SetValue(key, true);
        }
        else
        {
            target.ClearValue(key);
        }

        if ((bool)target.GetValue(key.DependencyProperty) != value)
        {
            throw new InvalidOperationException($"{field} did not take, so this proves nothing.");
        }
    }

    private static IEnumerable<DependencyObject> Below(DependencyObject root)
    {
        yield return root;
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            foreach (DependencyObject nested in Below(VisualTreeHelper.GetChild(root, index)))
            {
                yield return nested;
            }
        }
    }

    /// <param name="behind">The colour already drawn where this element goes.</param>
    /// <param name="fades">Every faded ancestor, outermost first, and the colour it fades into.</param>
    private static void Walk(
        DependencyObject node,
        Color behind,
        IReadOnlyList<(double Opacity, Color Into)> fades,
        SortedSet<string> problems)
    {
        if (node is UIElement element)
        {
            if (!element.IsVisible || element.Opacity == 0)
            {
                return;
            }

            if (element.Opacity < 1)
            {
                fades = [.. fades, (element.Opacity, behind)];
            }
        }

        switch (node)
        {
            case TextBlock text when !string.IsNullOrWhiteSpace(text.Text):
                Check(text.Foreground, ForText, $"\"{Shorten(text.Text)}\"");
                break;
            case TextBox box:
                CheckColour(box.Foreground, box.Background, ForText, $"typed \"{Shorten(box.Text)}\"");
                break;
            case Border { TemplatedParent: Control owner } border:
                if (IsClosed(border.BorderThickness) && !IsInsideOfFocusMark(border, owner))
                {
                    Check(border.BorderBrush, ForShapes, $"border of {Describe(owner)}");
                }

                break;
            case Shape { TemplatedParent: Control owner } shape:
                // Filled and outlined shapes need only one of the two to stand out.
                if (new[] { shape.Fill, shape.Stroke }.OfType<SolidColorBrush>()
                    .Where(brush => brush.Color.A > 0)
                    .MaxBy(brush => Ratio(Final(brush), Faded(behind))) is { } clearest)
                {
                    Check(clearest, ForShapes, $"sign on {Describe(owner)}");
                }

                break;
            default:
                break;
        }

        Brush? fill = node switch
        {
            Border border => border.Background,
            Panel panel => panel.Background,
            _ => null
        };
        if (fill is SolidColorBrush solid)
        {
            behind = Over(solid.Color, solid.Opacity, behind);
        }

        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
        {
            Walk(VisualTreeHelper.GetChild(node, index), behind, fades, problems);
        }

        void Check(Brush? brush, double least, string what)
        {
            if (brush is not SolidColorBrush { Color.A: > 0 } colour)
            {
                return;
            }

            Color front = Final(colour);
            Color back = Faded(behind);
            double ratio = Ratio(front, back);
            if (ratio < least)
            {
                problems.Add($"{what}: {ratio:0.0} to 1, {front} on {back}, needs {least:0}");
            }
        }

        void CheckColour(Brush? brush, Brush? own, double least, string what)
        {
            Color before = behind;
            if (own is SolidColorBrush solidOwn)
            {
                behind = Over(solidOwn.Color, solidOwn.Opacity, behind);
            }

            Check(brush, least, what);
            behind = before;
        }

        Color Final(SolidColorBrush brush) => Faded(Over(brush.Color, brush.Opacity, behind));

        Color Faded(Color colour)
        {
            for (int index = fades.Count - 1; index >= 0; index--)
            {
                colour = Over(colour, fades[index].Opacity, fades[index].Into);
            }

            return colour;
        }
    }

    /// <summary>
    /// The focus mark is a light frame with a dark one inside, so that one of the two is seen on
    /// any colour. WPF draws it with a plain <see cref="Control"/>.
    /// </summary>
    private static bool IsInsideOfFocusMark(Border border, Control owner) =>
        owner.GetType() == typeof(Control) && VisualTreeHelper.GetParent(border) is Border;

    private static bool IsClosed(Thickness edges) =>
        edges is { Left: > 0, Top: > 0, Right: > 0, Bottom: > 0 };

    private static string Describe(Control control) =>
        $"{control.GetType().Name}{(control.IsEnabled ? string.Empty : " (locked)")}";

    private static Color Over(Color front, double opacity, Color behind)
    {
        double share = front.A / 255d * opacity;
        return Color.FromRgb(
            Mix(front.R, behind.R),
            Mix(front.G, behind.G),
            Mix(front.B, behind.B));

        byte Mix(byte over, byte under) =>
            (byte)Math.Round((over * share) + (under * (1 - share)));
    }

    private static double Luminance(Color colour)
    {
        return (0.2126 * Linear(colour.R)) +
            (0.7152 * Linear(colour.G)) +
            (0.0722 * Linear(colour.B));

        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    private static string Shorten(string text)
    {
        string line = text.ReplaceLineEndings(" ");
        return line.Length <= 40 ? line : line[..40] + "…";
    }
}
