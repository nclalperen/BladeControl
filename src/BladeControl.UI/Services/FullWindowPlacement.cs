namespace BladeControl.UI.Services;

/// <summary>
/// Where the full window opens and how large, worked out without a window. For now as the window
/// does it itself: in the middle of the screen, at the saved size.
/// </summary>
public static class FullWindowPlacement
{
    public const double FirstWidth = 1400;
    public const double FirstHeight = 940;
    public const double SmallestWidth = 1000;
    public const double SmallestHeight = 692;

    /// <param name="screens">Every screen, the main one among them.</param>
    /// <param name="first">The screen for a window that has no saved place yet.</param>
    /// <param name="width">The saved or first width in WPF units.</param>
    /// <param name="height">The saved or first height in WPF units.</param>
    /// <param name="left">The saved place. Null, as <paramref name="top"/>, when there is none.</param>
    /// <param name="top">The saved place.</param>
    public static PixelRect Calculate(
        IReadOnlyList<ScreenArea> screens,
        ScreenArea first,
        double width,
        double height,
        int? left,
        int? top)
    {
        int newWidth = (int)Math.Round(width * first.Scale);
        int newHeight = (int)Math.Round(height * first.Scale);
        return new PixelRect(
            first.Free.Left + ((first.Free.Width - newWidth) / 2),
            first.Free.Top + ((first.Free.Height - newHeight) / 2),
            newWidth,
            newHeight);
    }

    /// <summary>The smallest size in WPF units.</summary>
    public static (double Width, double Height) SmallestOn(ScreenArea screen) => (900, 600);

    /// <summary>Whether anything of a window can be seen on one of the screens.</summary>
    public static bool IsSeen(IReadOnlyList<ScreenArea> screens, PixelRect window) => true;
}

/// <param name="Free">What the taskbar leaves free, in screen pixels.</param>
/// <param name="Scale">1.5 for a screen set to 150 %.</param>
/// <param name="IsMain">Whether it is the main screen of Windows.</param>
public readonly record struct ScreenArea(PixelRect Free, double Scale, bool IsMain);
