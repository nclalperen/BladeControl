using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BladeControl.UI.Screenshots;

/// <summary>Saves what a window draws as PNG files, one for each screenful it scrolls through.</summary>
internal sealed class Camera(string output)
{
    /// <summary>What is laid out for a screen at 100 % is drawn twice as large, to read it better.</summary>
    private const double Larger = 2;

    /// <summary>A window that drew nothing is one flat colour; any real one has hundreds.</summary>
    private const int FewestColours = 16;

    public int Count { get; private set; }

    public void Save(Window window, string name)
    {
        ScrollViewer? scroller = window.Descendants()
            .OfType<ScrollViewer>()
            .Where(item => item.IsVisible && item.ScrollableHeight > 1)
            .MaxBy(item => item.ViewportHeight * item.ViewportWidth);
        scroller?.ScrollToTop();
        Pump.UntilIdle();
        SavePicture(window, name);
        for (int part = 2; scroller is not null && !IsAtEnd(scroller); part++)
        {
            // Overlap the screenfuls a little so nothing is only ever seen cut in half.
            scroller.ScrollToVerticalOffset(
                scroller.VerticalOffset + (scroller.ViewportHeight * 0.9));
            Pump.UntilIdle();
            SavePicture(window, $"{name}-{part}");
        }

        scroller?.ScrollToTop();
        Pump.UntilIdle();
    }

    /// <summary>
    /// Saves one place of the sheet, from its top to its end, and leaves the window as it was.
    /// </summary>
    public void SavePlace(Window window, ScrollViewer sheet, FrameworkElement place, string name)
    {
        Pump.UntilIdle();
        double before = sheet.VerticalOffset;
        SavePicture(window, name);
        for (int part = 2; !IsAtEnd(sheet) && EndOf() > sheet.ViewportHeight + 1; part++)
        {
            // Overlap the screenfuls a little so nothing is only ever seen cut in half.
            sheet.ScrollToVerticalOffset(sheet.VerticalOffset + (sheet.ViewportHeight * 0.9));
            Pump.UntilIdle();
            SavePicture(window, $"{name}-{part}");
        }

        sheet.ScrollToVerticalOffset(before);
        Pump.UntilIdle();

        double EndOf() => place.TranslatePoint(new Point(0, place.ActualHeight), sheet).Y;
    }

    /// <summary>Saves the window as it stands, scrolled to wherever the focus took it.</summary>
    public void SaveAsIs(Window window, string name)
    {
        Pump.UntilIdle();
        SavePicture(window, name);
    }

    private static bool IsAtEnd(ScrollViewer scroller) =>
        scroller.VerticalOffset >= scroller.ScrollableHeight - 1;

    private void SavePicture(Window window, string name)
    {
        var content = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
        double laidOutFor = VisualTreeHelper.GetDpi(content).DpiScaleX;
        double scale = laidOutFor > 1 ? laidOutFor : Larger;
        int width = (int)Math.Ceiling(content.ActualWidth * scale);
        int height = (int)Math.Ceiling(content.ActualHeight * scale);
        if (width == 0 || height == 0)
        {
            throw new InvalidOperationException($"{name} has no size, so it did not render.");
        }

        var bitmap = new RenderTargetBitmap(
            width,
            height,
            96 * scale,
            96 * scale,
            PixelFormats.Pbgra32);
        bitmap.Render(content);
        int[] pixels = new int[width * height];
        bitmap.CopyPixels(pixels, width * sizeof(int), 0);
        if (pixels.Distinct().Take(FewestColours).Count() < FewestColours)
        {
            throw new InvalidOperationException($"{name} is blank, so it did not render.");
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(Path.Combine(output, name + ".png"));
        encoder.Save(stream);
        Count++;
    }
}

internal static class VisualTree
{
    public static IEnumerable<DependencyObject> Descendants(this DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject nested in child.Descendants())
            {
                yield return nested;
            }
        }
    }
}
