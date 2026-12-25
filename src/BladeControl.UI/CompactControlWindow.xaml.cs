using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using BladeControl.UI.Controls;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI;

public partial class CompactControlWindow : Window
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private const int EffectiveDpi = 0;
    private bool _explicitClose;

    public CompactControlWindow(CompactControlViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        Panel.PageRequested += page => FullWindowRequested?.Invoke(page);
        Panel.OtherWindowRequested += () => FullWindowRequested?.Invoke(null);

        // Stop is in the first line, what it ends and what started it are below.
        FocusKeeper.SetHome(FirstLine, Panel.DynamicChoice);
        FocusKeeper.SetCounterpart(Panel.StartDynamic, FirstLine.Stop);
        ContentRendered += (_, _) => PositionAtBottomRight();

        // Later, because Windows gets the new size only after the layout.
        SizeChanged += (_, args) =>
        {
            if (args.NewSize.Height > args.PreviousSize.Height)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, KeepOnScreen);
            }
        };
    }

    /// <summary>Asks for the full window, on this page or on the one it showed last.</summary>
    public event Action<PageViewModel?>? FullWindowRequested;

    public event Action? CloseRequested;

    public void ShowAndActivate()
    {
        Show();
        PositionAtBottomRight();
        Activate();
        Focus();
    }

    /// <summary>Like <see cref="ShowAndActivate"/>, but an open panel stays where it was put.</summary>
    public void ComeToFront()
    {
        if (!IsVisible)
        {
            ShowAndActivate();
            return;
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        KeepOnScreen();
        Activate();
        Focus();
    }

    public void CloseExplicitly()
    {
        _explicitClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_explicitClose)
        {
            e.Cancel = true;
            CloseRequested?.Invoke();
        }

        base.OnClosing(e);
    }

    private void PositionAtBottomRight()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !GetCursorPos(out PointNative cursor))
        {
            return;
        }

        nint monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double dpiScaleX = dpi.DpiScaleX;
        double dpiScaleY = dpi.DpiScaleY;
        if (GetDpiForMonitor(monitor, EffectiveDpi, out uint dpiX, out uint dpiY) == 0)
        {
            dpiScaleX = dpiX / 96d;
            dpiScaleY = dpiY / 96d;
        }

        // Always from the whole height: the last screen may have had room for less.
        PixelRect target = CompactWindowPlacement.Calculate(
            ToPixelRect(info.Work),
            ActualWidth > 0 ? ActualWidth : Width,
            CompactWindowPlacement.PanelHeight,
            dpiScaleX,
            dpiScaleY);
        _ = SetWindowPos(
            handle,
            0,
            target.Left,
            target.Top,
            target.Width,
            target.Height,
            SwpNoActivate | SwpNoZOrder);
    }

    private void KeepOnScreen()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle == 0 || !IsVisible || !GetWindowRect(handle, out RectNative bounds))
        {
            return;
        }

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(handle, MonitorDefaultToNearest), ref info))
        {
            return;
        }

        PixelRect now = ToPixelRect(bounds);
        PixelRect target = CompactWindowPlacement.KeepOnScreen(ToPixelRect(info.Work), now);
        if (target != now)
        {
            _ = SetWindowPos(
                handle,
                0,
                target.Left,
                target.Top,
                target.Width,
                target.Height,
                SwpNoActivate | SwpNoZOrder);
        }
    }

    private static PixelRect ToPixelRect(RectNative rect) =>
        new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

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
    private static extern int GetDpiForMonitor(
        nint monitor,
        int dpiType,
        out uint dpiX,
        out uint dpiY);
}
