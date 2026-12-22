using System.Runtime.InteropServices;

namespace BladeControl.UI.Services;

/// <summary>Asks Windows for the screens and for a window's place on them, in screen pixels.</summary>
public static class Screens
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint MonitorInfoPrimary = 1;
    private const int EffectiveDpi = 0;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private delegate bool MonitorProc(nint monitor, nint context, nint bounds, nint data);

    public static IReadOnlyList<ScreenArea> All()
    {
        var found = new List<ScreenArea>();
        _ = EnumDisplayMonitors(
            0,
            0,
            (monitor, _, _, _) =>
            {
                if (Describe(monitor) is { } screen)
                {
                    found.Add(screen);
                }

                return true;
            },
            0);
        return found;
    }

    public static ScreenArea? UnderPointer() => GetCursorPos(out PointNative pointer)
        ? Describe(MonitorFromPoint(pointer, MonitorDefaultToNearest))
        : null;

    /// <summary>The screen with most of the window, or the nearest one.</summary>
    public static ScreenArea? Of(nint window) =>
        Describe(MonitorFromWindow(window, MonitorDefaultToNearest));

    public static PixelRect? PlaceOf(nint window) =>
        GetWindowRect(window, out RectNative bounds) ? ToPixelRect(bounds) : null;

    public static void Move(nint window, PixelRect place) => _ = SetWindowPos(
        window,
        0,
        place.Left,
        place.Top,
        place.Width,
        place.Height,
        SwpNoActivate | SwpNoZOrder);

    private static ScreenArea? Describe(nint monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
        {
            return null;
        }

        PixelRect free = ToPixelRect(info.Work);
        if (free.Width <= 0 || free.Height <= 0)
        {
            return null;
        }

        double scale = GetDpiForMonitor(monitor, EffectiveDpi, out uint dpi, out _) == 0 && dpi > 0
            ? dpi / 96d
            : 1;
        return new ScreenArea(free, scale, (info.Flags & MonitorInfoPrimary) != 0);
    }

    private static PixelRect ToPixelRect(RectNative rect) =>
        new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointNative
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectNative
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public RectNative Monitor;
        public RectNative Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(
        nint context,
        nint clip,
        [MarshalAs(UnmanagedType.FunctionPtr)] MonitorProc found,
        nint data);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointNative point);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(PointNative point, uint flags);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out RectNative bounds);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint window,
        nint insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
}
