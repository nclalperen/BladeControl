using System.ComponentModel;
using BladeControl.UI.Services;
using BladeControl.UI.Stress;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// Application shell and composition root for the places of the sheet and the panel beside it. Hardware
/// access is not represented here: all of them share the one <see cref="RuntimeConnection"/> IPC client.
/// </summary>
public sealed class ShellViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private PageViewModel _selectedPage;

    /// <summary>Everything that runs a command and says how it went: the pages and the panel.</summary>
    private readonly IReadOnlyList<PageViewModel> _speakers;
    private bool _minimizeToTray;
    private UiLaunchMode _launchMode;
    private CompactCloseBehavior _compactCloseBehavior;
    private bool _startWithWindows;
    private readonly StartupRegistration? _startupRegistrar;
    private bool _advancedVisible;
    private bool? _asksForLevels;
    private bool _disposed;
    private PageViewModel? _latestResult;
    private bool _serviceSeen;
    private bool _serviceLost;
    private string? _serviceNews;

    /// <summary>What was said when the service was lost. It holds until the service is back.</summary>
    private string? _lostWords;
    private bool _wasSilent;
    private int _troublesOver;
    private bool _inTrouble;
    private WhatToDo? _whatToDo;

    /// <param name="appVersion">Null for the version of this app itself.</param>
    /// <param name="recordFolder">The service's record. Null says that nothing is recorded.</param>
    /// <param name="stressTest">Null for an app without one. The shell ends it when it is disposed.</param>
    public ShellViewModel(
        RuntimeConnection connection,
        UiSettings settings,
        bool isDesignPreview,
        Action<string>? copyToClipboard = null,
        AppVersion? appVersion = null,
        IRecordFolder? recordFolder = null,
        StressTest? stressTest = null)
    {
        appVersion ??= AppVersion.Own;
        Connection = connection ?? throw new ArgumentNullException(nameof(connection));
        ArgumentNullException.ThrowIfNull(settings);
        IsDesignPreview = isDesignPreview;
        _serviceSeen = connection.Status is not null;
        _minimizeToTray = settings.MinimizeToTray;
        _launchMode = settings.LaunchMode;
        _compactCloseBehavior = settings.CompactCloseBehavior;
        _startWithWindows = settings.StartWithWindows;

        Performance = new PerformanceViewModel(
            connection,
            _lifetime.Token,
            isChanging: () => IsChanging);
        FansThermal = new FansThermalViewModel(
            connection,
            _lifetime.Token,
            copyToClipboard,
            () => IsChanging);
        Monitoring = new MonitoringViewModel(
            connection,
            _lifetime.Token,
            settings.GraphWindowSeconds);
        Diagnostics = new DiagnosticsViewModel(
            connection,
            _lifetime.Token,
            copyToClipboard,
            appVersion,
            isChanging: () => IsChanging,
            stressTest: stressTest is null ? null : () => StressTestWords.ForDiagnostics(stressTest));

        Settings = new SettingsViewModel(
            this,
            connection,
            appVersion,
            _lifetime.Token,
            recordFolder,
            copyToClipboard);

        Stress = stressTest is null
            ? null
            : new StressTestViewModel(stressTest, connection, _lifetime.Token);
        Pages = Stress is null
            ? [FansThermal, Monitoring, Diagnostics, Settings]
            : [FansThermal, Monitoring, Stress, Diagnostics, Settings];
        _speakers = [Performance, .. Pages];
        foreach (PageViewModel speaker in _speakers)
        {
            speaker.PropertyChanged += OnPagePropertyChanged;
        }

        // A change of the mode is the newer command where both could have ended Dynamic.
        Performance.EndClaimed += FansThermal.LeaveEndToOtherPage;

        // Older versions had pages that are gone: Dashboard and Performance.
        _selectedPage = Pages.FirstOrDefault(page =>
                string.Equals(page.Key, settings.SelectedPage, StringComparison.Ordinal)) ??
            FansThermal;

        ReconnectCommand = new AsyncRelayCommand(
            ReconnectAsync,
            () => Connection.State == RuntimeConnectionState.Offline);
        FirstLine = new FirstLineViewModel(
            connection,
            FansThermal.StopDynamicCommand,
            ReconnectCommand,
            () => IsChanging);
        ReconnectCommand.CanExecuteChanged += (_, _) => FirstLine.Refresh();
        if (stressTest is not null)
        {
            StressTest = stressTest;
            stressTest.FanControlNow = () => InUse.Cooling(Connection) switch
            {
                CoolingMode.DynamicCurve => "Dynamic",
                CoolingMode.Fixed => "Fixed",
                _ => null
            };
            stressTest.Starting = TakeOlderMessagesAway;
            StressStrip = new StressStripViewModel(stressTest, connection, IsPanelTaken);
            connection.RunningTest = stressTest;
        }

        Connection.Updated += OnConnectionUpdated;
        Connection.TimePassed += OnTimePassed;
        Connection.Locked += OnConnectionLocked;
        Connection.PropertyChanged += OnConnectionPropertyChanged;

        // The shell can be built after the connection already holds an authoritative
        // snapshot. Seed the pages from it — purely from cached state, no extra IPC — so
        // the first frame matches Runtime Core instead of staying uninitialised (and, for
        // Performance, unappliable) until the next poll tick. Diagnostics too: an empty place
        // would get its height only once someone has scrolled to it.
        Diagnostics.Refresh();
        SetPlacesInView([_selectedPage]);
        OnConnectionUpdated();
    }

    public RuntimeConnection Connection { get; }

    public PerformanceViewModel Performance { get; }

    public FansThermalViewModel FansThermal { get; }

    public MonitoringViewModel Monitoring { get; }

    /// <summary>The place of <see cref="StressTest"/> on the sheet, or null without one.</summary>
    public StressTestViewModel? Stress { get; }

    public DiagnosticsViewModel Diagnostics { get; }

    public SettingsViewModel Settings { get; }

    public IReadOnlyList<PageViewModel> Pages { get; }

    public AsyncRelayCommand ReconnectCommand { get; }

    /// <summary>Who controls the fans, at the top of both windows.</summary>
    public FirstLineViewModel FirstLine { get; }

    public bool IsDesignPreview { get; }

    /// <summary>The one stress test of the app, or null when this app has none.</summary>
    public StressTest? StressTest { get; }

    /// <summary>What both windows show of <see cref="StressTest"/>, or null without one.</summary>
    public StressStripViewModel? StressStrip { get; }

    /// <summary>
    /// The place on the sheet whose word is marked: the one chosen last, or the one scrolled to since.
    /// Setting it brings that place into view.
    /// </summary>
    public PageViewModel SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (value is not null && Mark(value))
            {
                if (PlaceRequested is { } bringIntoView)
                {
                    // Whoever does it says afterwards what else is in view with it.
                    bringIntoView(value);
                }
                else
                {
                    SetPlacesInView([value]);
                }
            }
        }
    }

    /// <summary>Asks the window to bring a place into view.</summary>
    public event Action<PageViewModel>? PlaceRequested;

    /// <summary>Brings a place into view, also when its word is marked already.</summary>
    public void Show(PageViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (ReferenceEquals(page, _selectedPage))
        {
            PlaceRequested?.Invoke(page);
        }
        else
        {
            SelectedPage = page;
        }
    }

    /// <summary>Someone scrolled: the word follows, and nothing moves.</summary>
    public void FollowScrolling(PageViewModel page)
    {
        ArgumentNullException.ThrowIfNull(page);
        _ = Mark(page);
    }

    /// <summary>
    /// Which places can be seen now. One that comes into view is read again, and one out of view rests.
    /// </summary>
    public void SetPlacesInView(IReadOnlyCollection<PageViewModel> places)
    {
        ArgumentNullException.ThrowIfNull(places);
        foreach (PageViewModel page in Pages)
        {
            page.IsInView = places.Contains(page);
        }

        FollowWhatIsInView();
    }

    private bool Mark(PageViewModel page) => Set(ref _selectedPage, page, nameof(SelectedPage));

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

    /// <summary>
    /// The state by its name. With a watched Fixed the service calls itself Stopped, which would say
    /// that nothing is on.
    /// </summary>
    public string RuntimeStateLabel
    {
        get
        {
            string state = Connection.WasFixedWatched
                ? "Fixed"
                : Display.RuntimeState(Connection.RuntimeStateName);
            return Display.SessionObservation(
                Connection.ServiceAnswers,
                Connection.RuntimeStateName) == SessionObservationScope.LastReported
                ? $"Last reported · {state}"
                : state;
        }
    }

    /// <summary>
    /// Which part of the panel was asked for last: the levels, the cooling, or null for neither. Both
    /// windows open the same one.
    /// </summary>
    public bool? AsksForLevels
    {
        get => _asksForLevels;
        set => Set(ref _asksForLevels, value);
    }

    /// <summary>
    /// The state at the top of the full window, or the connection while none is known. While Dynamic
    /// does not run it is who controls the fans, as in the small panel.
    /// </summary>
    public string StateText => string.IsNullOrWhiteSpace(Connection.RuntimeStateName)
        ? ConnectionLabel
        : HeaderState.For(Connection, IsChanging)?.Text ?? RuntimeStateLabel;

    /// <summary>The colour of the dot beside <see cref="StateText"/>.</summary>
    public StatusTone StateTone =>
        !Connection.IsOnline || string.IsNullOrWhiteSpace(Connection.RuntimeStateName)
            ? ConnectionTone
            : HeaderState.For(Connection, IsChanging)?.Tone ??
                Display.RuntimeStateTone(Connection.RuntimeStateName);

    /// <summary>A change of the app is not over yet, reading the laptop included.</summary>
    internal bool IsChanging => Performance.IsCommandRunning || FansThermal.IsCommandRunning;

    /// <summary>
    /// What a screen reader has to say without being asked: a current emergency or fault, or that
    /// the service is gone after it had been there, in the words of the first line. Null otherwise, also
    /// while the service still gives the fans back by itself.
    /// </summary>
    public string? EmergencyAnnouncement => Connection.State switch
    {
        RuntimeConnectionState.Online
            when Connection.IsLocked && !Connection.IsNoFaultYet => FirstLineMessage.For(Connection).FullText,
        RuntimeConnectionState.Offline => _lostWords,
        _ => null
    };

    /// <summary>
    /// Which emergency or fault <see cref="EmergencyAnnouncement"/> is about, so that each is
    /// spoken once however its words change. Null for a lost service, which is news every time.
    /// </summary>
    public string? EmergencySubject => Connection.IsLocked && !Connection.IsNoFaultYet
        ? $"{_troublesOver} {Connection.RuntimeStateName} " +
            EmergencyMessage.For(Connection)?.FullText
        : null;

    /// <summary>
    /// What a screen reader says once a command is over, from whichever page ran it, or when a
    /// lost service is back.
    /// </summary>
    public string? ResultAnnouncement => _serviceNews ?? _latestResult?.ResultAnnouncement;

    /// <summary>
    /// What the first line does not say: that nothing here is real, or that a reading failed. After an
    /// emergency or a fault every reading is refused, and <see cref="WhatToDo"/> is there instead. While
    /// the fans are on their way back they are refused too, and the first line says why.
    /// </summary>
    public bool HasConnectionNotice => IsDesignPreview ||
        (Connection.IsOnline &&
            !HasWhatToDo &&
            !Connection.IsNoFaultYet &&
            !string.IsNullOrWhiteSpace(Connection.LastReadError));

    public string ConnectionNoticeTitle =>
        IsDesignPreview ? "Design preview · synthetic data" : "Runtime read failed";

    public string? ConnectionNoticeDetail => IsDesignPreview
        ? "No hardware is connected. State changes affect the in-memory preview only."
        : Connection.LastReadError;

    /// <summary>
    /// What a person can do about the trouble in the first line, or null without trouble. With it the
    /// charts come before the curve.
    /// </summary>
    public WhatToDo? WhatToDo
    {
        get => _whatToDo;
        private set
        {
            // The same steps again are no change: whoever reads them keeps the place.
            if (value?.ToString() != _whatToDo?.ToString() || value?.Tone != _whatToDo?.Tone)
            {
                _whatToDo = value;
                RaiseAll(nameof(WhatToDo), nameof(HasWhatToDo));
            }
        }
    }

    public bool HasWhatToDo => _whatToDo is not null;

    /// <summary>A change is not over yet, or the panel shows the message of the newest one.</summary>
    private bool IsPanelTaken() => IsChanging ||
        (Performance.StatusMessageRevision >= FansThermal.StatusMessageRevision
            ? Performance.HasStatusMessage
            : FansThermal.HasStatusMessage);

    /// <summary>
    /// As every new command does. The panel has no room for an older message beside a test that runs. What
    /// a command that is not over yet has to say stays: it is no older message.
    /// </summary>
    private void TakeOlderMessagesAway()
    {
        foreach (PageViewModel page in new PageViewModel[] { Performance, FansThermal })
        {
            if (page.HasStatusMessage && !page.IsCommandRunning)
            {
                page.ClearStatus(keepsOrder: true);
            }
        }
    }

    public void Start() => Connection.Start();

    /// <summary>Whether the full window is on the screen.</summary>
    public void SetAdvancedVisibility(bool visible)
    {
        _advancedVisible = visible;
        FollowWhatIsInView();
        Settings.SetWindowOnScreen(visible);
        if (visible && Diagnostics.IsInView)
        {
            Diagnostics.Refresh();
        }
    }

    private void FollowWhatIsInView()
    {
        Monitoring.SetPresentationActive(_advancedVisible && Monitoring.IsInView);
        Connection.SetDecisionsOnScreen(_advancedVisible && FansThermal.IsInView);
    }

    public UiSettings CaptureSettings(
        double windowWidth,
        double windowHeight,
        bool windowMaximized,
        int? windowLeft = null,
        int? windowTop = null,
        double windowScale = 1) =>
        new()
        {
            WindowWidth = windowWidth,
            WindowHeight = windowHeight,
            WindowLeft = windowLeft,
            WindowTop = windowTop,
            WindowScale = windowScale,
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
        Connection.TimePassed -= OnTimePassed;
        Connection.Locked -= OnConnectionLocked;
        Connection.PropertyChanged -= OnConnectionPropertyChanged;
        _lifetime.Cancel();
        Stress?.Dispose();
        StressStrip?.Dispose();
        StressTest?.Dispose();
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
        Connection.TimePassed -= OnTimePassed;
        Connection.Locked -= OnConnectionLocked;
        Connection.PropertyChanged -= OnConnectionPropertyChanged;
        _lifetime.Cancel();
        Stress?.Dispose();
        StressStrip?.Dispose();
        StressTest?.Dispose();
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

    private void OnConnectionLocked()
    {
        // A Stop or a Start that is under way says itself how it went.
        Performance.FollowLock(isOtherCommandRunning: FansThermal.IsCommandRunning);
        FansThermal.FollowLock(isOtherCommandRunning: Performance.IsCommandRunning);
    }

    /// <summary>Also while a request gets no answer.</summary>
    private void OnTimePassed()
    {
        EndOldSuccesses();
        if (_advancedVisible && Diagnostics.IsInView)
        {
            Diagnostics.RefreshAges();
        }
    }

    private void EndOldSuccesses()
    {
        bool ended = false;
        foreach (PageViewModel speaker in _speakers)
        {
            ended |= speaker.EndOldSuccess(
                isOtherCommandRunning: speaker != Performance && Performance.IsCommandRunning);
        }

        if (ended)
        {
            // Empty now, so that the same words are news again the next time, unless something
            // newer was said meanwhile.
            Raise(nameof(ResultAnnouncement));
        }
    }

    private void OnConnectionUpdated()
    {
        EndOldSuccesses();
        Performance.Refresh();
        FansThermal.Refresh();
        Stress?.Refresh();
        if (_advancedVisible && Monitoring.IsInView)
        {
            Monitoring.Refresh();
        }

        if (Diagnostics.IsInView)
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

            // Also raised once a change is over, which the line, the header and the words beside the
            // choices wait for.
            FirstLine.Refresh();
            Performance.RaiseNotes();
            FansThermal.RaiseNote();
            if (Diagnostics.IsInView)
            {
                Diagnostics.RefreshCoolingAndPerformance();
            }

            RaiseAll(nameof(StateText), nameof(StateTone));
            StressStrip?.Refresh();
        }
    }

    private void OnConnectionPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(RuntimeConnection.IsCommandInFlight) or
            nameof(RuntimeConnection.State) or
            nameof(RuntimeConnection.Status) or
            nameof(RuntimeConnection.Doctor))
        {
            Performance.Refresh();
            FansThermal.Refresh();
        }
        else if (args.PropertyName is nameof(RuntimeConnection.KnownState))
        {
            // The laptop was read, or that failed, or it is not known any more. The first line follows
            // it at once, and nothing beside it may say something else until the next poll.
            Performance.Refresh();
            FansThermal.Refresh();
            if (Diagnostics.IsInView)
            {
                Diagnostics.RefreshCoolingAndPerformance();
            }
        }
        else if (args.PropertyName is nameof(RuntimeConnection.RecordOrder) && Diagnostics.IsInView)
        {
            // Settings can be in view with it, and has the new words at once.
            Diagnostics.Refresh();
        }

        Stress?.Refresh();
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

        // As in EmergencyNotifier: only these two say that the trouble is over. After that the
        // same words are a new emergency or fault.
        if (Connection.IsLocked)
        {
            _inTrouble = true;
        }
        else if (_inTrouble && online && Connection.RuntimeStateName is "Stopped" or "Running")
        {
            _inTrouble = false;
            _troublesOver++;
        }

        // The wait after a sleep only puts off that it is silent. A service that was silent before the
        // sleep has not answered by it.
        bool wasSilent = _wasSilent;
        _wasSilent = online &&
            Connection.RuntimeStateName is "EmergencyHandoff" &&
            !Connection.ServiceAnswers &&
            (wasSilent || !Connection.IsWaitingAfterWaking);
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
            _lostWords = FirstLineMessage.For(Connection).FullText;
            _serviceNews = null;
            _latestResult = null;
        }
        else if (online && _wasSilent != wasSilent)
        {
            // The emergency itself was spoken already, so only this is said.
            _serviceNews = _wasSilent
                ? FirstLineMessage.Silent
                : "The BladeControl service answers again.";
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
        StressStrip?.Refresh();
        Settings.Refresh();
        WhatToDo = ViewModels.WhatToDo.For(Connection);
        Performance.FollowClaim();
        FansThermal.FollowClaim();
        RaiseAll(
            nameof(ConnectionLabel),
            nameof(ConnectionTone),
            nameof(RuntimeStateLabel),
            nameof(StateText),
            nameof(StateTone),
            nameof(EmergencySubject),
            nameof(EmergencyAnnouncement),
            nameof(HasConnectionNotice),
            nameof(ConnectionNoticeTitle),
            nameof(ConnectionNoticeDetail));
        ReconnectCommand.RaiseCanExecuteChanged();
    }
}
