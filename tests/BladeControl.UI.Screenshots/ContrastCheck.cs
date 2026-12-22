using System.Windows;
using System.Windows.Media;

namespace BladeControl.UI.Screenshots;

/// <summary>Measures the contrast of everything in the real windows, also under the mouse.</summary>
internal static class ContrastCheck
{
    private static readonly SortedSet<string> Found = new(StringComparer.Ordinal);

    public static IReadOnlyCollection<string> Problems => Found;

    public static void Inspect(Window window, string place)
    {
        Color behind = ((SolidColorBrush)window.FindResource("WindowBackgroundBrush")).Color;
        Measure("");
        Contrast.SetMouseOver(window, true);
        Measure("under the mouse, ");
        Contrast.SetPressed(window, true);
        Measure("pressed, ");
        Contrast.SetPressed(window, false);
        Contrast.SetMouseOver(window, false);
        Pump.UntilIdle();

        void Measure(string how)
        {
            Pump.UntilIdle();
            foreach (string problem in Contrast.Problems(window, behind))
            {
                Found.Add($"{place}: {how}{problem}");
            }
        }
    }
}
