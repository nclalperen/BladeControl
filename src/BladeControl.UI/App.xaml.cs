using System.Windows;
using System.Windows.Threading;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI;

public partial class App : Application
{
    private UiSettingsStore? _settingsStore;
    private UiSettings? _loadedSettings;
    private ShellViewModel? _shell;
    private CompactControlViewModel? _compactViewModel;
    private CompactControlWindow? _compactWindow;
    private MainWindow? _fullWindow;
    private NotificationAreaService? _notificationArea;
    private EmergencyNotifier? _emergencyNotifier;
    private StartupRegistration? _startupRegistration;
    private WindowsOnScreen? _windowsOnScreen;
    private StressTimer? _stressTimer;
    private OneApp? _oneApp;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Before anything that reads, asks, saves or shows something. The answer to a later start waits
        // in the queue until this one is done.
        _oneApp = OneApp.Start(
            OneApp.NameFor(e.Args),
            token => Dispatcher.InvokeAsync(ComeToFront, DispatcherPriority.Normal, token).Task);
        if (_oneApp is null)
        {
            Shutdown();
            return;
        }

        Open(e.Args);
    }

    private void Open(string[] arguments)
    {
        _settingsStore = new UiSettingsStore();
        _loadedSettings = _settingsStore.Load();
        RuntimeClientSelection selection = RuntimeClientFactory.Create(arguments);
        var connection = new RuntimeConnection(
            selection.Client,
            new WpfUiDispatcher(Dispatcher),
            sinceWindowsStarted: () => TimeSpan.FromMilliseconds(Environment.TickCount64));
        // Design preview must never touch the real Run key.
        _startupRegistration = selection.IsDesignPreview ? null : new StartupRegistration();
        StressTest? stressTest = StressTestFactory.Create(selection.IsDesignPreview);
        _stressTimer = stressTest is null ? null : new StressTimer(stressTest, Dispatcher);
        _shell = new ShellViewModel(
            connection,
            _loadedSettings,
            selection.IsDesignPreview,
            text => Clipboard.SetText(text),
            recordFolder: selection.IsDesignPreview ? new SampleRecordFolder() : new RecordFolder(),
            stressTest: stressTest)
        {
            StartupRegistrar = _startupRegistration
        };

        // An upgrade can move the executable; re-point an existing registration at the
        // installed path so sign-in launch keeps working. Never creates one.
        _startupRegistration?.RepairIfEnabled();
        _compactViewModel = new CompactControlViewModel(_shell);
        _compactWindow = new CompactControlWindow(_compactViewModel);
        _compactWindow.FullWindowRequested += ShowFullWindowOn;
        _compactWindow.CloseRequested += CloseCompactWindow;

        _windowsOnScreen = new WindowsOnScreen(onScreen =>
        {
            connection.SetWindowOnScreen(onScreen);
            stressTest?.SetWindowOnScreen(onScreen);
        });
        _windowsOnScreen.Watch(_compactWindow);

        _notificationArea = new NotificationAreaService(connection);
        _notificationArea.OpenRequested += ShowCompactWindow;
        _notificationArea.StartCoolingRequested += () =>
            _shell.FansThermal.StartDynamicCommand.Execute(null);
        _notificationArea.StopCoolingRequested += () =>
            _shell.FansThermal.StopDynamicCommand.Execute(null);
        _notificationArea.FirmwareAutoRequested += () =>
            _shell.FansThermal.ApplyFirmwareAutoCommand.Execute(null);
        _notificationArea.ExitRequested += RequestExit;
        _emergencyNotifier = new EmergencyNotifier(
            connection,
            new WindowsAttention(() => [_compactWindow, _fullWindow]),
            _notificationArea.ShowMessage);

        if (UiStartupPolicy.SelectInitialSurface(_loadedSettings) == InitialUiSurface.Full)
        {
            ShowFullWindow();
        }
        else
        {
            MainWindow = _compactWindow;
            _compactWindow.ShowAndActivate();
        }

        _shell.Start();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _shell?.StressTest?.EndNow("SignOut");
        RequestExit();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _oneApp?.Dispose();
        _emergencyNotifier?.Dispose();
        _notificationArea?.Dispose();
        _compactViewModel?.Dispose();
        _stressTimer?.Dispose();
        _shell?.Dispose();
        base.OnExit(e);
    }

    /// <summary>BladeControl was opened again. True once a window can be seen.</summary>
    private bool ComeToFront()
    {
        if (_exiting || _shell is null || _compactWindow is null)
        {
            return false;
        }

        InitialUiSurface surface = UiStartupPolicy.SelectSurfaceInFront(
            _fullWindow?.IsVisible == true,
            _compactWindow.IsVisible,
            _shell.LaunchMode);
        if (surface == InitialUiSurface.Full)
        {
            ShowFullWindow();
        }
        else if (_compactWindow.IsVisible)
        {
            _compactWindow.ComeToFront();
        }
        else
        {
            ShowCompactWindow();
        }

        if (MainWindow is not { IsVisible: true } window || window.WindowState == WindowState.Minimized)
        {
            return false;
        }

        // Windows may refuse the front to a program that nobody has just used, and does not raise a
        // window that has the keyboard already. In both cases this lays it above the others.
        window.Topmost = true;
        window.Topmost = false;
        return true;
    }

    private void ShowCompactWindow()
    {
        if (_compactWindow is null)
        {
            return;
        }

        _fullWindow?.Hide();
        _shell?.SetAdvancedVisibility(false);
        MainWindow = _compactWindow;
        _compactWindow.ShowAndActivate();
    }

    private void ShowFullWindow()
    {
        if (_shell is null || _loadedSettings is null)
        {
            return;
        }

        if (_fullWindow is null)
        {
            _fullWindow = new MainWindow(_shell, _loadedSettings);
            _fullWindow.ExitRequested += RequestExit;
            _fullWindow.CompactRequested += ShowCompactWindow;
            _windowsOnScreen?.Watch(_fullWindow);
        }

        _compactWindow?.Hide();
        _shell.SetAdvancedVisibility(true);
        MainWindow = _fullWindow;
        _fullWindow.ShowAndActivate();
    }

    /// <param name="page">Null for the page that was open last.</param>
    private void ShowFullWindowOn(PageViewModel? page)
    {
        if (_shell is not null && page is not null)
        {
            _shell.Show(page);
        }

        ShowFullWindow();
    }

    private void CloseCompactWindow()
    {
        if (_shell?.CompactCloseBehavior == CompactCloseBehavior.Exit)
        {
            RequestExit();
        }
        else
        {
            _compactWindow?.Hide();
        }
    }

    /// <summary>The full window was not open this time, so its size and place stay as they were.</summary>
    private UiSettings CaptureWithoutFullWindow(ShellViewModel shell)
    {
        UiSettings last = _loadedSettings ?? new UiSettings();
        return shell.CaptureSettings(
            last.WindowWidth,
            last.WindowHeight,
            last.WindowMaximized,
            last.WindowLeft,
            last.WindowTop,
            last.WindowScale);
    }

    private async void RequestExit()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;

        // First of all, and without waiting: no load outlives the app.
        _shell?.StressTest?.EndNow("User");
        if (_settingsStore is not null && _shell is not null)
        {
            UiSettings settings = _fullWindow?.CaptureSettings() ?? CaptureWithoutFullWindow(_shell);
            _settingsStore.Save(settings);
        }

        // From here on a new start opens instead of asking this app, and finds the saved settings.
        _oneApp?.Dispose();

        _emergencyNotifier?.Dispose();
        _notificationArea?.Dispose();
        _notificationArea = null;
        if (_shell is not null)
        {
            await _shell.DisposeAsync();
        }

        _compactViewModel?.Dispose();
        _compactWindow?.CloseExplicitly();
        _fullWindow?.CloseExplicitly();
        Shutdown();
    }
}
