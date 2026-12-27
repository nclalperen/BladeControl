using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BladeControl.UI.Controls;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI;

public partial class MainWindow : Window
{
    private readonly ShellViewModel _shell;
    private readonly UiSettings _settings;
    private bool _explicitClose;

    /// <summary>Whether it is maximised, or will be again once it is not minimised.</summary>
    private bool _maximized;

    public MainWindow(ShellViewModel shell, UiSettings settings)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        InitializeComponent();
        DataContext = shell;
        var panel = new CompactControlViewModel(shell, isInFullWindow: true);
        Panel.DataContext = panel;
        WholeMessage.DataContext = panel;
        Panel.PageRequested += page => ShowPlace(
            page,
            isFromKeyboard: InputManager.Current.MostRecentInputDevice is KeyboardDevice);
        Panel.OtherWindowRequested += () => CompactRequested?.Invoke();
        Closed += (_, _) => panel.Dispose();

        // Another word is chosen by the list itself. These are for the one that is marked already.
        Words.PreviewKeyDown += (_, args) =>
        {
            if (args.Key is Key.Enter or Key.Space && PageAt(args.OriginalSource) is { } page)
            {
                args.Handled = true;
                ShowPlace(page, isFromKeyboard: true);
            }
        };
        Words.AddHandler(
            Mouse.MouseUpEvent,
            new MouseButtonEventHandler((_, args) =>
            {
                if (args.ChangedButton == MouseButton.Left &&
                    ReferenceEquals(PageAt(args.OriginalSource), shell.SelectedPage))
                {
                    ShowPlace(shell.SelectedPage, isFromKeyboard: false);
                }
            }),
            handledEventsToo: true);

        // As in the small window: Stop is in the first line, what started it is below.
        FocusKeeper.SetHome(FirstLine, Panel.DynamicChoice);
        FocusKeeper.SetCounterpart(Panel.StartDynamic, FirstLine.Stop);
        FocusKeeper.SetCounterpart(Sheet.StressTest.Start, Panel.StressStrip.Stop);
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;
        _maximized = settings.WindowMaximized;
        if (_maximized)
        {
            Loaded += (_, _) => WindowState = WindowState.Maximized;
        }
    }

    public event Action? ExitRequested;

    public event Action? CompactRequested;

    public UiSettings CaptureSettings()
    {
        PixelRect? place = PlaceWhenNormal();
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return _shell.CaptureSettings(
            place?.Width / scale ?? _settings.WindowWidth,
            place?.Height / scale ?? _settings.WindowHeight,
            _maximized,
            place is null ? _settings.WindowLeft : place.Value.Left,
            place is null ? _settings.WindowTop : place.Value.Top,
            place is null ? _settings.WindowScale : scale);
    }

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _maximized ? WindowState.Maximized : WindowState.Normal;
        }

        ComeBackOnScreen();
        Activate();
    }

    public void CloseExplicitly()
    {
        _explicitClose = true;
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TryEnableDarkTitleBar(Handle);
        LocationChanged += (_, _) => FitSmallestSize();
        FitSmallestSize();

        // Whoever says Manual has already put the window where it belongs.
        if (WindowStartupLocation != WindowStartupLocation.Manual)
        {
            Place(
                _settings.WindowWidth,
                _settings.WindowHeight,
                _settings.WindowScale,
                _settings.WindowLeft,
                _settings.WindowTop);
        }
    }

    protected override void OnStateChanged(EventArgs e)
    {
        if (WindowState != WindowState.Minimized)
        {
            _maximized = WindowState == WindowState.Maximized;
        }

        // Minimised it counts as visible, but nobody sees it.
        _shell.Settings.SetWindowOnScreen(IsVisible && WindowState != WindowState.Minimized);
        base.OnStateChanged(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_explicitClose)
        {
            e.Cancel = true;
            if (_shell.MinimizeToTray)
            {
                Hide();
                Dispatcher.BeginInvoke(() => CompactRequested?.Invoke());
            }
            else
            {
                Dispatcher.BeginInvoke(() => ExitRequested?.Invoke());
            }
        }

        base.OnClosing(e);
    }

    private void ShowPlace(PageViewModel page, bool isFromKeyboard)
    {
        if (isFromKeyboard)
        {
            Sheet.FocusPlace(page);
        }

        _shell.Show(page);
    }

    private static PageViewModel? PageAt(object source) =>
        (source as FrameworkElement)?.DataContext as PageViewModel;

    private nint Handle => new WindowInteropHelper(this).Handle;

    private void Place(double width, double height, double scale, int? left, int? top)
    {
        IReadOnlyList<ScreenArea> screens = Screens.All();
        if (!screens.Any(screen => screen.IsMain))
        {
            return;
        }

        PixelRect place = FullWindowPlacement.Calculate(
            screens,
            Screens.UnderPointer() ?? screens.First(screen => screen.IsMain),
            width,
            height,
            scale,
            left,
            top);
        if (place == Screens.PlaceOf(Handle))
        {
            return;
        }

        // Twice, because arriving on a screen with other scaling changes the size once more.
        Screens.Move(Handle, place);
        FitSmallestSize();
        Screens.Move(Handle, place);
    }

    /// <summary>Its screen may have gone or shrunk while the window was hidden.</summary>
    private void ComeBackOnScreen()
    {
        if (Screens.PlaceOf(Handle) is not { } now)
        {
            return;
        }

        bool maximized = WindowState == WindowState.Maximized;
        if (maximized)
        {
            if (FullWindowPlacement.IsSeen(Screens.All(), now))
            {
                return;
            }

            WindowState = WindowState.Normal;
            now = Screens.PlaceOf(Handle) ?? now;
        }

        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Place(now.Width / scale, now.Height / scale, scale, now.Left, now.Top);
        if (maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    /// <summary>The place it has, or goes back to when it is no longer maximised or minimised.</summary>
    private PixelRect? PlaceWhenNormal()
    {
        if (Handle == 0)
        {
            return null;
        }

        if (WindowState == WindowState.Normal)
        {
            return Screens.PlaceOf(Handle);
        }

        Rect bounds = RestoreBounds;
        if (bounds.IsEmpty)
        {
            return null;
        }

        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return new PixelRect(
            (int)Math.Round(bounds.Left * scale),
            (int)Math.Round(bounds.Top * scale),
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale));
    }

    private void FitSmallestSize()
    {
        if (Screens.Of(Handle) is { } screen)
        {
            (MinWidth, MinHeight) = FullWindowPlacement.SmallestOn(screen);
        }
    }

    private static void TryEnableDarkTitleBar(nint handle)
    {
        const int useImmersiveDarkMode = 20;
        int enabled = 1;
        _ = DwmSetWindowAttribute(
            handle,
            useImmersiveDarkMode,
            ref enabled,
            Marshal.SizeOf<int>());
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        nint window,
        int attribute,
        ref int value,
        int valueSize);
}
