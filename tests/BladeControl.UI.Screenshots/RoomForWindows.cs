using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace BladeControl.UI.Screenshots;

/// <summary>
/// Windows keeps a window about as small as the screen, and the screen of the build machine has only
/// 1024 x 768. Without that limit the pictures can show the full window at any size.
/// </summary>
internal static class RoomForWindows
{
    private const int GetMinMaxInfo = 0x0024;

    public static void Allow(Window window) =>
        HwndSource.FromHwnd(new WindowInteropHelper(window).Handle).AddHook(RaiseLimit);

    /// <summary>Gives the window this size, and fails when it did not take it.</summary>
    public static void Resize(Window window, double width, double height)
    {
        window.Width = width;
        window.Height = height;
        Pump.UntilIdle();
        if (Math.Abs(window.ActualWidth - width) > 1 || Math.Abs(window.ActualHeight - height) > 1)
        {
            throw new InvalidOperationException(
                $"The window is {window.ActualWidth} x {window.ActualHeight}, not {width} x {height}.");
        }
    }

    private static nint RaiseLimit(nint window, int message, nint wide, nint info, ref bool handled)
    {
        if (message == GetMinMaxInfo)
        {
            // The last hook added is asked first, so WPF starts from this.
            MinMaxInfo limits = Marshal.PtrToStructure<MinMaxInfo>(info);
            limits.MaxTrackWidth = 8000;
            limits.MaxTrackHeight = 8000;
            Marshal.StructureToPtr(limits, info, fDeleteOld: false);
        }

        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public long Reserved;
        public long MaxSize;
        public long MaxPosition;
        public long MinTrack;
        public int MaxTrackWidth;
        public int MaxTrackHeight;
    }
}
