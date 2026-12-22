using System.ComponentModel;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// Application shell and composition root for the five pages. Hardware access is not
/// represented here: every page shares the one <see cref="RuntimeConnection"/> IPC client.
/// </summary>
public sealed class ShellViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private PageViewModel _selectedPage;
    private bool _minimizeToTray;
    private UiLaunchMode _launchMode;
    private CompactCloseBehavior _compactCloseBehavior;
    private bool _startWithWindows;
    private readonly StartupRegistration? _startupRegistrar;
    private bool _advancedVisible;
    private bool _disposed;
    private PageViewModel? _latestResult;
    private bool _serviceSeen;
    private bool _serviceLost;
    private string? _serviceNews;

    public ShellViewModel(
        RuntimeConnection connection,
        UiSettings settings,
        bool isDesignPreview,
        Action<string>? copyToClipboard = null)
    {
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        ArgumentNullException.ThrowIfNull(settings);
        IsDesignPreview = isDesignPreview;
        _minimizeToTray = settings.MinimizeToTray;
        _launchMode = settings.LaunchMode;
        _compactCloseBehavior = settings.CompactCloseBehavior;
        _startWithWindows = settings.StartWithWindows;

        Performance = new PerformanceViewModel(connection, _lifetime.Token);
        Dashboard = new DashboardViewModel(connection, Performance, _lifetime.Token);
        FansThermal = new FansThermalViewModel(
            connection,
            _lifetime.Token,
            copyToClipboard);
        Monitoring = new MonitoringViewModel(
            connection,
            _lifetime.Token,
            settings.GraphWindowSeconds);
        Diagnostics = new DiagnosticsViewModel(
            connection,
            _lifetime.Token,
            copyToClipboard);

        // The pages that draw a chart take one from Monitoring's history. Each gets the series
        // that page is actually about: temperature on the dashboard, the fan target beside the
        // fan controls, and package power on Performance, which is where a mode or level change
        // shows up as a changed power ceiling rather than as a number that merely moved.
        Dashboard.Chart = Monitoring.Temperatures;
        FansThermal.Chart = Monitoring.FanTarget;
        Performance.Chart = Monitoring.Power;

        Pages = [Dashboard, Performance, FansThermal, Monitoring, Diagnostics];
        foreach (PageViewModel page in Pages)
        {
            page.PropertyChanged += OnPagePropertyChanged;
        }

        _selectedPage = Pages.FirstOrDefault(page =>
                string.Equals(page.Key, settings.SelectedPage, StringComparison.Ordinal)) ??
            Dashboard;
        _selectedPage.IsSelected = true;

        ReconnectCommand = new AsyncRelayCommand(
            ReconnectAsync,
            () => Connection.State == RuntimeConnectionState.Offline);
        FirstLine = new FirstLineViewModel(
            connection,
            FansThermal.StopDynamicCommand,
            ReconnectCommand);
        ReconnectCommand.CanExecuteChanged += (_, _) => Raise(nameof(CanReconnect));
        Connection.Updated += OnConnectionUpdated;
        Connection.Faulted += OnConnectionFaulted;
        Connection.PropertyChanged += OnConnectionPropertyChanged;

        // The shell can be built after the connection already holds an authoritative
        // snapshot. Seed the pages from it — purely from cached state, no extra IPC — so
        // the first frame matches Runtime Core instead of staying uninitialised (and, for
        // Performance, unappliable) until the next poll tick.
        OnConnectionUpdated();
    }

    public RuntimeConnection Connection { get; }

    public DashboardViewModel Dashboard { get; }

    public PerformanceViewModel Performance { get; }

    public FansThermalViewModel FansThermal { get; }

    public MonitoringViewModel Monitoring { get; }

    public DiagnosticsViewModel Diagnostics { get; }

    public IReadOnlyList<PageViewModel> Pages { get; }

    public AsyncRelayCommand ReconnectCommand { get; }

    /// <summary>Who controls the fans. Not in a window yet.</summary>
    public FirstLineViewModel FirstLine { get; }

    /// <summary>Why a Stop from the first line did not work. There is no such Stop yet.</summary>
    public string? StopFailure => null;

    public bool IsDesignPreview { get; }

    public PageViewModel SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedPage))
            {
                return;
            }

            _selectedPage.IsSelected = false;
            if (Set(ref _selectedPage, value))
            {
                _selectedPage.IsSelected = true;
                Monitoring.SetPresentationActive(ChartsAreOnScreen);
                RaiseAll(nameof(CurrentTitle), nameof(CurrentSubtitle));
            }
        }
    }

    public string CurrentTitle => _selectedPage.Title;

    public string CurrentSubtitle => _selectedPage.Subtitle;

    public bool MinimizeToTray
    {
        get => _minimizeToTray;
        set => Set(ref _minimizeToTray, value);
    }

    public UiLaunchMode LaunchMode
    {
        get => _launchMode;
        set => Set(ref _launchMode, value);
    }

    public CompactCloseBehavior CompactCloseBehavior
    {
        get => _compactCloseBehavior;
        set => Set(ref _compactCloseBehavior, value);
    }

    /// <summary>
    /// Whether BladeControl starts at sign-in, as Windows has it registered. Setting it asks <see cref="StartupRegistrar"/> to
    /// write the per-user Run key; if Windows refuses, the property reverts so the checkbox
    /// keeps telling the truth about what will actually happen.
    /// </summary>
    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (_startWithWindows == value)
            {
                return;
            }

            if (StartupRegistrar is { } registrar && !registrar.TrySet(value))
            {
                Raise();
                return;
            }

            Set(ref _startWithWindows, value);
        }
    }

    /// <summary>
    /// Injected by the application host. Null in design preview and in tests that do not
    /// exercise startup registration, in which case the preference is in-memory only.
    /// </summary>
    /// <remarks>
    /// The registration replaces the saved preference: an installer or Windows itself can have
    /// changed it since, and the checkbox has to say what will happen at the next sign-in.
    /// </remarks>
    public StartupRegistration? StartupRegistrar
    {
        get => _startupRegistrar;
        init
        {
            _startupRegistrar = value;
            if (value is not null)
            {
                _startWithWindows = value.IsEnabled();
            }
        }
    }

    public string ConnectionLabel => Connection.State == RuntimeConnectionState.Online
        ? "Runtime online"
        : Connection.IsAwaitingRuntimeStartup ? "Runtime starting"
        : Connection.State == RuntimeConnectionState.Connecting ? "Connecting"
        : "Runtime offline";

    public StatusTone ConnectionTone => Connection.State == RuntimeConnectionState.Online
        ? StatusTone.Good
        : Connection.IsAwaitingRuntimeStartup ||
            Connection.State == RuntimeConnectionState.Connecting
            ? StatusTone.Warning
            : StatusTone.Danger;

    public string RuntimeStateLabel => Display.SessionObservation(
        Connection.IsOnline,
        Connection.RuntimeStateName) == SessionObservationScope.LastReported
        ? $"Last reported · {Display.RuntimeState(Connection.RuntimeStateName)}"
        : Display.RuntimeState(Connection.RuntimeStateName);

    /// <summary>
    /// What a screen reader has to say without being asked: a current emergency or fault, in the
    /// Dashboard's words, or that the service is gone after it had been there. Null otherwise.
    /// </summary>
    public string? EmergencyAnnouncement => Connection.State switch
    {
        RuntimeConnectionState.Online
            when Connection.RuntimeStateName is "EmergencyHandoff" or "Faulted" =>
            Dashboard.RuntimeAlert,
        RuntimeConnectionState.Offline when Connection.Status is not null =>
            $"{OfflineTitle}. {OfflineDetail}",
        _ => null
    };

    /// <summary>
    /// What a screen reader says once a command is over, from whichever page ran it, or when a
    /// lost service is back.
    /// </summary>
    public string? ResultAnnouncement => _serviceNews ?? _latestResult?.ResultAnnouncement;

    private const string OfflineTitle = "Not connected to the BladeControl service";

    /// <summary>Keeps an earlier emergency in view: losing the service does not end it.</summary>
    private string OfflineDetail =>
        "It can't tell you who controls the fans. Diagnostics has the technical reason." +
        (EmergencyMessage.LastReported(Connection) is { } last ? $" {last.FullText}" : "");

    public bool HasConnectionNotice => IsDesignPreview ||
        Connection.State != RuntimeConnectionState.Online ||
        !string.IsNullOrWhiteSpace(Connection.LastReadError);

    public StatusTone ConnectionNoticeTone => IsDesignPreview || Connection.IsAwaitingRuntimeStartup
        ? StatusTone.Warning
        : Connection.State == RuntimeConnectionState.Offline
            ? StatusTone.Danger
            : StatusTone.Warning;

    public string ConnectionNoticeTitle
    {
        get
        {
            if (IsDesignPreview)
            {
                return "Design preview · synthetic data";
            }

            if (Connection.IsAwaitingRuntimeStartup)
            {
                return "Connecting to BladeControl Runtime…";
            }

            if (Connection.State == RuntimeConnectionState.Connecting)
            {
                return "Connecting to Runtime Core";
            }

            if (Connection.State == RuntimeConnectionState.Offline)
            {
                return OfflineTitle;
            }

            return "Runtime read failed";
        }
    }

    public string ConnectionNoticeDetail
    {
        get
        {
            if (IsDesignPreview)
            {
                return "No hardware is connected. State changes affect the in-memory preview only.";
            }

            if (Connection.IsAwaitingRuntimeStartup)
            {
                return "The BladeControl Runtime service starts a little after sign-in. " +
                    "This panel will connect on its own; no hardware fallback will be used.";
            }

            if (Connection.State == RuntimeConnectionState.Connecting)
            {
                return "Waiting for the local named-pipe endpoint. No hardware fallback will be used.";
            }

            if (Connection.State == RuntimeConnectionState.Offline)
            {
                return OfflineDetail;
            }

            return Connection.LastReadError ??
                "The most recent Runtime Core read did not complete.";
        }
    }

    /// <summary>
    /// Stays true while an attempt runs, so that the button, and the keyboard with it, only goes
    /// away once the service is back.
    /// </summary>
    public bool CanReconnect =>
        Connection.State == RuntimeConnectionState.Offline || ReconnectCommand.IsRunning;

    public void Start() => Connection.Start();

    /// <summary>
    /// True when the visible page draws charts, so history keeps redrawing rather than freezing.
    /// </summary>
    /// <remarks>
    /// Monitoring used to be the only page with charts, so its presentation flag doubled as
    /// "is Monitoring selected". Dashboard, Fans &amp; Thermal and Performance draw from the same
    /// history now, and gating on Monitoring alone would leave their charts static — collecting
    /// samples but never repainting.
    /// </remarks>
    private bool ChartsAreOnScreen =>
        _advancedVisible &&
        (ReferenceEquals(SelectedPage, Monitoring) ||
         ReferenceEquals(SelectedPage, Dashboard) ||
         ReferenceEquals(SelectedPage, FansThermal) ||
         ReferenceEquals(SelectedPage, Performance));

    public void SetAdvancedVisibility(bool visible)
    {
        _advancedVisible = visible;
        Monitoring.SetPresentationActive(ChartsAreOnScreen);
        if (visible && ReferenceEquals(SelectedPage, Diagnostics))
        {
            Diagnostics.Refresh();
        }
    }

    public UiSettings CaptureSettings(
        double windowWidth,
        double windowHeight,
        bool windowMaximized) =>
        new()
        {
            WindowWidth = windowWidth,
            WindowHeight = windowHeight,
            WindowMaximized = windowMaximized,
            SelectedPage = SelectedPage.Key,
            MinimizeToTray = MinimizeToTray,
            GraphWindowSeconds = Monitoring.WindowSeconds,
            LaunchMode = LaunchMode,
            StartWithWindows = StartWithWindows,
            CompactCloseBehavior = CompactCloseBehavior
        };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Connection.Updated -= OnConnectionUpdated;
        Connection.Faulted -= OnConnectionFaulted;
        Connection.PropertyChanged -= OnConnectionPropertyChanged;
        _lifetime.Cancel();
        Connection.Dispose();
        _lifetime.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Connection.Updated -= OnConnectionUpdated;
        Connection.Faulted -= OnConnectionFaulted;
        Connection.PropertyChanged -= OnConnectionPropertyChanged;
        _lifetime.Cancel();
        await Connection.StopAsync().ConfigureAwait(false);
        Connection.Dispose();
        _lifetime.Dispose();
    }

    private async Task ReconnectAsync()
    {
        try
        {
            await Connection.ReconnectAsync(_lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Application shutdown.
        }
    }

    private void OnConnectionFaulted()
    {
        Dashboard.DropMessageFromBeforeFault();
        Performance.DropMessageFromBeforeFault();
        FansThermal.DropMessageFromBeforeFault();
    }

    private void OnConnectionUpdated()
    {
        Dashboard.Refresh();
        Performance.Refresh();
        FansThermal.Refresh();
        if (ChartsAreOnScreen)
        {
            Monitoring.Refresh();
        }
        if (ReferenceEquals(SelectedPage, Diagnostics))
        {
            Diagnostics.Refresh();
        }

        RaiseConnectionProperties();
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(PageViewModel.ResultAnnouncement))
        {
            _latestResult = (PageViewModel?)sender;
            _serviceNews = null;
            Raise(nameof(ResultAnnouncement));
        }
    }

    private void OnConnectionPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(RuntimeConnection.IsCommandInFlight) or
            nameof(RuntimeConnection.State) or
            nameof(RuntimeConnection.Status) or
            nameof(RuntimeConnection.Doctor))
        {
            Dashboard.Refresh();
            Performance.Refresh();
            FansThermal.Refresh();
        }

        RaiseConnectionProperties();
    }

    /// <summary>
    /// Says once that a lost service is back. Losing it takes the last result back, so that the
    /// same words are news again the next time.
    /// </summary>
    private void FollowService()
    {
        bool online = Connection.State == RuntimeConnectionState.Online;
        _serviceSeen |= online;
        if (_serviceLost && online)
        {
            _serviceLost = false;
            _serviceNews = "Connected to the BladeControl service again.";
        }
        else if (!_serviceLost &&
            _serviceSeen &&
            Connection.State == RuntimeConnectionState.Offline)
        {
            _serviceLost = true;
            _serviceNews = null;
            _latestResult = null;
        }
        else
        {
            return;
        }

        Raise(nameof(ResultAnnouncement));
    }

    private void RaiseConnectionProperties()
    {
        FollowService();
        FirstLine.Refresh();
        RaiseAll(
            nameof(ConnectionLabel),
            nameof(ConnectionTone),
            nameof(RuntimeStateLabel),
            nameof(EmergencyAnnouncement),
            nameof(HasConnectionNotice),
            nameof(ConnectionNoticeTone),
            nameof(ConnectionNoticeTitle),
            nameof(ConnectionNoticeDetail),
            nameof(CanReconnect));
        ReconnectCommand.RaiseCanExecuteChanged();
    }
}
