namespace BladeControl.UI.Services;

/// <summary>
/// Where the full window opens and how large, worked out without a window. Places are in screen
/// pixels; sizes that are saved or fixed are in WPF units, so they grow with a screen's scaling.
/// </summary>
public static class FullWindowPlacement
{
    public const double FirstWidth = 1400;
    public const double FirstHeight = 940;
    public const double SmallestWidth = 1000;
    public const double SmallestHeight = 692;

    /// <summary>
    /// Windows counts a strip nobody sees at the left, right and bottom as part of a window. A window
    /// at the edge of the screen has it outside, and there it may come back.
    /// </summary>
    public const double UnseenEdge = 8;

    /// <param name="screens">Every screen, the main one among them.</param>
    /// <param name="first">The screen for a window that has no saved place yet.</param>
    /// <param name="width">The saved or first width in WPF units.</param>
    /// <param name="height">The saved or first height in WPF units.</param>
    /// <param name="scale">The scale of the screen it was on, which tells how far it reached.</param>
    /// <param name="left">The saved place. Null, as <paramref name="top"/>, when there is none.</param>
    /// <param name="top">The saved place.</param>
    public static PixelRect Calculate(
        IReadOnlyList<ScreenArea> screens,
        ScreenArea first,
        double width,
        double height,
        double scale,
        int? left,
        int? top)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (left is not { } x || top is not { } y)
        {
            return InTheMiddle(first, width, height);
        }

        var last = new PixelRect(x, y, ToPixels(width, scale), ToPixels(height, scale));
        ScreenArea holder = screens.MaxBy(screen => SeenOn(screen, last));
        if (SeenOn(holder, last) == 0)
        {
            return InTheMiddle(screens.First(screen => screen.IsMain), width, height);
        }

        int edge = ToPixels(UnseenEdge, holder.Scale);
        PixelRect free = holder.Free;
        (int smallestWidth, int smallestHeight) = SmallestInPixels(holder);
        int newWidth = Math.Min(
            Math.Max(ToPixels(width, holder.Scale), smallestWidth),
            free.Width + (2 * edge));
        int newHeight = Math.Min(
            Math.Max(ToPixels(height, holder.Scale), smallestHeight),
            free.Height + edge);
        return new PixelRect(
            Math.Clamp(x, free.Left - edge, free.Right + edge - newWidth),
            Math.Clamp(y, free.Top, free.Bottom + edge - newHeight),
            newWidth,
            newHeight);
    }

    /// <summary>The smallest size in WPF units: all of the screen's free part if that is less.</summary>
    public static (double Width, double Height) SmallestOn(ScreenArea screen) =>
        (Math.Min(SmallestWidth, screen.Free.Width / screen.Scale),
            Math.Min(SmallestHeight, screen.Free.Height / screen.Scale));

    /// <summary>Whether anything of a window can be seen on one of the screens.</summary>
    public static bool IsSeen(IReadOnlyList<ScreenArea> screens, PixelRect window) =>
        screens.Any(screen => SeenOn(screen, window) > 0);

    private static PixelRect InTheMiddle(ScreenArea screen, double width, double height)
    {
        PixelRect free = screen.Free;
        (int smallestWidth, int smallestHeight) = SmallestInPixels(screen);
        int newWidth = Math.Min(Math.Max(ToPixels(width, screen.Scale), smallestWidth), free.Width);
        int newHeight = Math.Min(Math.Max(ToPixels(height, screen.Scale), smallestHeight), free.Height);
        return new PixelRect(
            free.Left + ((free.Width - newWidth) / 2),
            free.Top + ((free.Height - newHeight) / 2),
            newWidth,
            newHeight);
    }

    private static (int Width, int Height) SmallestInPixels(ScreenArea screen)
    {
        (double width, double height) = SmallestOn(screen);
        return (ToPixels(width, screen.Scale), ToPixels(height, screen.Scale));
    }

    /// <summary>How many pixels of the window can be seen on the screen.</summary>
    private static long SeenOn(ScreenArea screen, PixelRect window)
    {
        int edge = ToPixels(UnseenEdge, screen.Scale);
        PixelRect free = screen.Free;
        long width = Math.Min(free.Right, window.Right - edge) - Math.Max(free.Left, window.Left + edge);
        long height = Math.Min(free.Bottom, window.Bottom - edge) - Math.Max(free.Top, window.Top);
        return width > 0 && height > 0 ? width * height : 0;
    }

    private static int ToPixels(double units, double scale) => (int)Math.Round(units * scale);
}

/// <param name="Free">What the taskbar leaves free, in screen pixels.</param>
/// <param name="Scale">1.5 for a screen set to 150 %.</param>
/// <param name="IsMain">Whether it is the main screen of Windows.</param>
public readonly record struct ScreenArea(PixelRect Free, double Scale, bool IsMain);
