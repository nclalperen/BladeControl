using System.Windows;
using System.Windows.Media;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Lays a window out as Windows shows it at another scaling. The screen of the build machine has
/// only 100 %.
/// </summary>
internal static class Scaling
{
    public static void Set(Window window, double scale)
    {
        // Every edge and letter sits on whole pixels, and those are smaller now.
        VisualTreeHelper.SetRootDpi(window, new DpiScale(scale, scale));
        foreach (UIElement element in window.Descendants().OfType<UIElement>())
        {
            element.InvalidateMeasure();
            element.InvalidateVisual();
        }

        Pump.UntilIdle();
        double found = VisualTreeHelper.GetDpi((Visual)VisualTreeHelper.GetChild(window, 0)).DpiScaleX;
        if (Math.Abs(found - scale) > 0.001)
        {
            throw new InvalidOperationException($"The window is laid out for {found:0.##}, not {scale:0.##}.");
        }
    }
}
