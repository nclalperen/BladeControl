using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Finds words and buttons that are cut off although there was room for them, and locked choices that
/// look as if they could be chosen.
/// </summary>
internal static class LayoutCheck
{
    /// <summary>A line of text has this much empty space under its letters.</summary>
    private const double EmptyUnderText = 1;

    private static readonly SortedSet<string> Found = new(StringComparer.Ordinal);

    /// <summary>
    /// The lowest thing in the small panel that must be whole before anyone scrolls, in every state
    /// that is too tall for it. Taken from the pictures of version 3.
    /// </summary>
    private static readonly Dictionary<string, Lowest> SmallPanel = new(StringComparer.Ordinal)
    {
        ["emergency-heat"] = new("Start Dynamic Cooling", IsButton: true),
        ["emergency-silent"] = new("Start Dynamic Cooling", IsButton: true),
        ["emergency-no-readings"] = new("Start Dynamic Cooling"),
        ["emergency-then-offline"] = new("Not connected to the BladeControl service.", Lines: 2),
        ["emergency-unconfirmed"] = new("Locked after an emergency."),
        ["fixed"] = new("Apply Fixed", IsButton: true),
        ["fixed-chosen"] = new("Apply Fixed", IsButton: true),
        ["fixed-dynamic-chosen"] = new("Settings"),
        ["offline"] = new("Apply Fixed", IsButton: true)
    };

    public static IReadOnlyCollection<string> Problems => Found;

    /// <summary>Call it with the panel scrolled to the top.</summary>
    public static void InspectSmallPanel(Window window, string scenario)
    {
        InspectLocked(window, "Compact");
        ScrollViewer? scroller = window.Descendants().OfType<ScrollViewer>()
            .FirstOrDefault(item => item.IsVisible && item.ScrollableHeight > 0);
        if (scroller is null)
        {
            return;
        }

        if (!SmallPanel.TryGetValue(scenario, out Lowest? lowest))
        {
            Found.Add($"small panel, {scenario}: it scrolls now, and nobody said what must stay whole");
            return;
        }

        // The same sentence can stand in both cards; the lower one is the one at the edge.
        TextBlock text = scroller.Descendants().OfType<TextBlock>()
            .Last(item => item.IsVisible && item.Text.StartsWith(lowest.Text, StringComparison.Ordinal));
        double bottom;
        if (lowest.IsButton)
        {
            Button button = scroller.Descendants().OfType<Button>()
                .Single(item => item.IsVisible && item.Descendants().Contains(text));
            bottom = button.TranslatePoint(new Point(0, button.ActualHeight), scroller).Y;
        }
        else
        {
            double line = text.FontSize * text.FontFamily.LineSpacing;
            double height = Math.Min(text.ActualHeight, line * lowest.Lines);
            bottom = text.TranslatePoint(new Point(0, height), scroller).Y - EmptyUnderText;
        }

        if (bottom > scroller.ViewportHeight)
        {
            Found.Add(
                $"small panel, {scenario}: the bottom edge cuts \"{lowest.Text}\" " +
                $"by {bottom - scroller.ViewportHeight:0.0}");
        }
    }

    /// <summary>Each chart's names must show at least the letters they showed in version 3.</summary>
    public static void InspectNarrowCharts(Window window)
    {
        string drawn = string.Concat(window.Descendants().OfType<Controls.TelemetryChart>()
            .Select(chart => Words(VisualTreeHelper.GetDrawing(chart))));
        foreach (string name in new[] { "CPU pac", "GPU po", "CPU utili", "GPU utiliz" })
        {
            // The temperature chart has room for "CPU package", so only the shortened ones count.
            string wanted = name == "CPU pac" ? "Package power" + name : name;
            if (!drawn.Contains(wanted, StringComparison.Ordinal))
            {
                Found.Add($"narrow charts: a name shows less than \"{name}\". Drawn: {drawn}");
            }
        }
    }

    /// <summary>A locked choice has a dashed outline, and its name is heavy only if it is the chosen one.</summary>
    public static void InspectLocked(Window window, string place)
    {
        foreach (ListBoxItem item in window.Descendants().OfType<ListBoxItem>()
            .Where(item => item is { IsVisible: true, IsEnabled: false }))
        {
            TextBlock name = item.Descendants().OfType<TextBlock>().First();
            if (!item.Descendants().OfType<Shape>()
                .Any(shape => shape.IsVisible && shape.StrokeDashArray.Count > 0))
            {
                Found.Add($"{place}: locked \"{name.Text}\" has no dashed outline");
            }

            if (!item.IsSelected && name.FontWeight != FontWeights.Normal)
            {
                Found.Add($"{place}: locked \"{name.Text}\" is as heavy as one that can be chosen");
            }
        }
    }

    private static string Words(Drawing? drawing) => drawing switch
    {
        DrawingGroup group => string.Concat(group.Children.Select(Words)),
        GlyphRunDrawing { GlyphRun.Characters: { } letters } => string.Concat(letters),
        _ => string.Empty
    };

    private sealed record Lowest(string Text, int Lines = 1, bool IsButton = false);
}
