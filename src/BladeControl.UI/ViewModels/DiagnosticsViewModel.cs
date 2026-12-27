using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

public sealed record DiagnosticItem(
    string Label,
    string Value,
    string? Detail = null,
    StatusTone Tone = StatusTone.Neutral)
{
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    // Screen readers read a listed item by its text.
    public override string ToString() =>
        $"{Label}: {(Value == Display.Unavailable ? "not available" : Value)}" +
        (HasDetail ? $". {Detail}" : string.Empty);
}

public sealed class DiagnosticGroup : ObservableObject
{
    public DiagnosticGroup(string title)
    {
        _title = title;
        Items = [];
    }

    private string _title;

    public string Title
    {
        get => _title;
        internal set => Set(ref _title, value);
    }

    public ObservableCollection<DiagnosticItem> Items { get; }

    /// <summary>
    /// The service does not answer. What it found good last is not known to hold, so nothing here has
    /// the good colour. What was bad stays so.
    /// </summary>
    internal bool IsLastReported { get; set; }

    public override string ToString() => Title;

    /// <remarks>The same rows again are no change: whoever reads them keeps the place.</remarks>
    internal void Replace(IEnumerable<DiagnosticItem> items)
    {
        DiagnosticItem[] rows =
        [
            .. items.Select(item => IsLastReported && item.Tone == StatusTone.Good
                ? item with { Tone = StatusTone.Muted }
                : item)
        ];
        if (Items.SequenceEqual(rows))
        {
            return;
        }

        Items.Clear();
        foreach (DiagnosticItem row in rows)
        {
            Items.Add(row);
        }
    }
}

public sealed class RuntimeEventViewModel : ObservableObject
{
    private bool _isExpanded;

    /// <param name="zone">The one of this computer when none is given.</param>
    public RuntimeEventViewModel(RuntimeEventDto item, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        Kind = item.Kind;
        Sequence = item.Sequence;
        Time = item.Timestamp;
        Timestamp = Display.EventTimestamp(item.Timestamp, zone);
        WholeTimestamp = Display.WholeEventTimestamp(item.Timestamp, zone);
        Message = item.Message;
        Detail = BuildDetail(item);
        Tone = EventTone(item);
    }

    public string Kind { get; }

    public long Sequence { get; }

    public DateTimeOffset Time { get; }

    /// <summary>The day and the time in words.</summary>
    public string Timestamp { get; }

    /// <summary>The date and the time in the copied text.</summary>
    public string WholeTimestamp { get; }

    public string Message { get; }

    public string? Detail { get; }

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    /// <summary>The line for a screen reader.</summary>
    public string Spoken => $"{Timestamp}, {Kind}. {Message}";

    public override string ToString() => Spoken;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }

    public StatusTone Tone { get; }

    private static StatusTone EventTone(RuntimeEventDto item) => item.Kind switch
    {
        // These events carry the outcome that their detail prints. Ignoring it made a
        // successful handoff red while saying "Succeeded: Yes", and a failed recovery green
        // while saying "Succeeded: No".
        "EmergencyHandoff" => item.Succeeded switch
        {
            true => StatusTone.Warning,
            false => StatusTone.Danger,
            null => StatusTone.Danger
        },
        // Nothing here is praise. The service also reports a look that found no GPU limits as a
        // recovery that succeeded, because the session goes on.
        "RecoveryResult" => item.Succeeded switch
        {
            true => StatusTone.Neutral,
            false => StatusTone.Danger,
            null => StatusTone.Warning
        },
        "OwnershipLost" => StatusTone.Danger,
        "SchedulerOverrun" or "RecoveryAttempt" => StatusTone.Warning,
        "SessionStarted" or "SessionStopped" => StatusTone.Neutral,
        _ => StatusTone.Muted
    };

    private static string? BuildDetail(RuntimeEventDto item)
    {
        var builder = new StringBuilder();
        if (item.ThermalDecision is { } decision)
        {
            builder.AppendLine(CultureInfo.CurrentCulture,
                $"Effective target: {decision.EffectiveTargetRpm} RPM");
            builder.AppendLine(CultureInfo.CurrentCulture,
                $"CPU curve: {Nullable(decision.CpuCurveTargetRpm)} · " +
                $"GPU curve: {Nullable(decision.GpuCurveTargetRpm)} · " +
                $"Requested: {Nullable(decision.RequestedTargetRpm)}");
            builder.AppendLine(CultureInfo.CurrentCulture,
                $"Demand source: {Display.Text(decision.DemandSource)} · " +
                $"Write: {Display.Boolean(decision.ShouldWrite)} · " +
                $"Emergency: {Display.Boolean(decision.EmergencyAuto)}");
            builder.AppendLine(CultureInfo.CurrentCulture,
                $"Health: {decision.Health.Kind} — {decision.Health.Reason}");
            builder.Append(CultureInfo.CurrentCulture, $"Reason: {decision.Reason}");
        }

        if (item.WatchdogState is { } watchdog)
        {
            Separate(builder);
            builder.AppendLine(CultureInfo.CurrentCulture,
                $"Zone 1: {watchdog.Zone1PerformanceMode}/{watchdog.Zone1FanMode} · " +
                $"Zone 2: {watchdog.Zone2PerformanceMode}/{watchdog.Zone2FanMode}");
            builder.Append(CultureInfo.CurrentCulture,
                $"Zones agree: {Display.Boolean(watchdog.ZonesAgree)} · " +
                $"Known Auto: {Display.Boolean(watchdog.IsKnownAuto)}");
        }

        if (item.TargetRpm is { } target)
        {
            Separate(builder);
            builder.Append(CultureInfo.CurrentCulture, $"Fan target: {target} RPM");
        }

        if (item.OverrunMilliseconds is { } overrun)
        {
            Separate(builder);
            builder.Append(CultureInfo.CurrentCulture,
                $"Overrun: {overrun.ToString("0.0", CultureInfo.CurrentCulture)} ms");
        }

        if (item.AcquisitionDurationMilliseconds is { } acquisition)
        {
            Separate(builder);
            builder.Append(CultureInfo.CurrentCulture,
                $"Acquisition: {acquisition.ToString("0.0", CultureInfo.CurrentCulture)} ms");
        }

        if (item.Succeeded is { } succeeded)
        {
            Separate(builder);
            builder.Append(CultureInfo.CurrentCulture,
                $"Succeeded: {Display.Boolean(succeeded)}");
        }

        if (item.SessionId is { } sessionId)
        {
            Separate(builder);
            builder.Append(CultureInfo.CurrentCulture, $"Session: {sessionId:D}");
        }

        if (item.Exchange is { } exchange)
        {
            Separate(builder);
            builder.Append(CultureInfo.CurrentCulture,
                $"Exchange {exchange.Command} (transaction 0x{exchange.TransactionId:X2}), " +
                $"response: {Display.Boolean(exchange.HasResponse)}");
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    private static void Separate(StringBuilder builder)
    {
        if (builder.Length > 0 && builder[^1] != '\n')
        {
            builder.AppendLine();
        }
    }

    private static string Nullable(int? value) =>
        value is { } number
            ? number.ToString(CultureInfo.CurrentCulture)
            : Display.Unavailable;
}

/// <summary>
/// Read-only provenance and health view. It deliberately exposes no hardware write control:
/// everything here is a report obtained over IPC.
/// </summary>
public sealed class DiagnosticsViewModel : PageViewModel
{
    public const int MaximumRetainedEvents = 500;

    /// <summary>So much of what Dynamic wrote last is never given up for other lines.</summary>
    private static readonly TimeSpan CompleteRoutine = TimeSpan.FromSeconds(30);

    /// <summary>
    /// What the service writes again and again while Dynamic runs. A kind that is missing here is
    /// treated by its number like all others.
    /// </summary>
    private static readonly HashSet<string> RoutineKinds = new(StringComparer.Ordinal)
    {
        nameof(RuntimeEventKind.TelemetrySample),
        nameof(RuntimeEventKind.ThermalDecision),
        nameof(RuntimeEventKind.FanTargetChanged),
        nameof(RuntimeEventKind.RazerWatchdogCheck),
        nameof(RuntimeEventKind.ProtocolExchange)
    };

    private readonly Action<string>? _copyToClipboard;
    private readonly AppVersion _appVersion;
    private readonly PublicText _publicText;
    private readonly Func<bool> _isChanging;
    private readonly Func<string?>? _stressTest;
    private readonly ObservableCollection<RuntimeEventViewModel> _events = [];
    private readonly ObservableCollection<string> _kinds = ["All"];
    private string _selectedKind = "All";
    private bool _gapDetected;
    private bool _isAboutACopy;
    private bool _wasCopiedOnSettings;

    /// <param name="connection">What is known.</param>
    /// <param name="lifetime">Ends with the app.</param>
    /// <param name="copyToClipboard">Null where there is no clipboard.</param>
    /// <param name="appVersion">The app's own when none is given.</param>
    /// <param name="publicText">The one of this computer when none is given.</param>
    /// <param name="isChanging">
    /// Whether a change of the app is not over yet, reading the laptop included. Null for never.
    /// </param>
    /// <param name="stressTest">
    /// One line about the last stress test, or null while there was none. Null for an app without one.
    /// </param>
    public DiagnosticsViewModel(
        RuntimeConnection connection,
        CancellationToken lifetime,
        Action<string>? copyToClipboard = null,
        AppVersion? appVersion = null,
        PublicText? publicText = null,
        Func<bool>? isChanging = null,
        Func<string?>? stressTest = null)
        : base(
            connection,
            lifetime,
            "Diagnostics",
            "Diagnostics")
    {
        _copyToClipboard = copyToClipboard;
        _appVersion = appVersion ?? AppVersion.Own;
        _publicText = publicText ?? PublicText.OfThisComputer;
        _isChanging = isChanging ?? (() => false);
        _stressTest = stressTest;
        Readings = new DiagnosticGroup("Readings");
        CoolingAndPerformance = new DiagnosticGroup("Cooling and performance");
        Runtime = new DiagnosticGroup("Runtime");
        Razer = new DiagnosticGroup("Razer");
        Qualification = new DiagnosticGroup("Most recent thermal ownership qualification");
        Telemetry = new DiagnosticGroup("Telemetry");
        PawnIo = new DiagnosticGroup("PawnIO");
        Scheduler = new DiagnosticGroup("Scheduler");
        Groups =
        [
            Readings, CoolingAndPerformance, Runtime, Razer, Qualification, Telemetry, PawnIo, Scheduler
        ];
        Events = new ReadOnlyObservableCollection<RuntimeEventViewModel>(_events);
        FilteredEvents = [];
        EventKinds = new ReadOnlyObservableCollection<string>(_kinds);
        RefreshDiagnosticsCommand = new AsyncRelayCommand(
            RefreshDiagnosticsAsync,
            () => Connection.IsOnline);
        CopyDiagnosticsCommand = new RelayCommand(CopyDiagnostics, () => _copyToClipboard is not null);
        ClearEventsCommand = new RelayCommand(ClearEvents);
        Connection.EventsReceived += OnEventsReceived;
        Connection.EventStreamReset += OnEventStreamReset;
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(HasStatusMessage) or nameof(StatusIsError))
            {
                RaiseMessagePlaces();
            }
        };
    }

    /// <summary>What was measured last.</summary>
    public DiagnosticGroup Readings { get; }

    /// <summary>What drives the fans, and which mode is on.</summary>
    public DiagnosticGroup CoolingAndPerformance { get; }

    public DiagnosticGroup Runtime { get; }

    public DiagnosticGroup Razer { get; }

    /// <summary>
    /// The most recently evaluated qualification result, independent of runtime session state.
    /// </summary>
    /// <remarks>
    /// Its own group because it is not session data. It previously sat inside Telemetry under a
    /// historical heading while stopped, so the latest "may this machine take thermal
    /// ownership" answer was presented as a record of a session that, after a service restart,
    /// had never run. Telemetry also keeps a source-neutral heading because it contains
    /// capabilities and latest-sample provenance, but qualification remains a separate decision.
    /// </remarks>
    public DiagnosticGroup Qualification { get; }

    public DiagnosticGroup Telemetry { get; }

    public DiagnosticGroup PawnIo { get; }

    public DiagnosticGroup Scheduler { get; }

    public IReadOnlyList<DiagnosticGroup> Groups { get; }

    public ReadOnlyObservableCollection<RuntimeEventViewModel> Events { get; }

    public ObservableCollection<RuntimeEventViewModel> FilteredEvents { get; }

    public ReadOnlyObservableCollection<string> EventKinds { get; }

    /// <summary>Also behind the button on Settings, which gives its own page along.</summary>
    public RelayCommand CopyDiagnosticsCommand { get; }

    /// <summary>What came of the last copy, for the button on Settings. Null for any other message.</summary>
    public string? CopyResult => _isAboutACopy ? StatusMessage : null;

    public StatusTone CopyResultTone => StatusIsError ? StatusTone.Warning : StatusTone.Neutral;

    /// <summary>
    /// Whether the message stands on Diagnostics. That of a copy made on Settings stands there: here,
    /// above it, it would move the button away from under the mouse.
    /// </summary>
    public bool ShowsMessage => HasStatusMessage && !(_isAboutACopy && _wasCopiedOnSettings);

    public AsyncRelayCommand RefreshDiagnosticsCommand { get; }

    public RelayCommand ClearEventsCommand { get; }

    public string SelectedKind
    {
        get => _selectedKind;
        set
        {
            if (Set(ref _selectedKind, string.IsNullOrEmpty(value) ? "All" : value))
            {
                ApplyFilter();
            }
        }
    }

    /// <summary>True when the runtime's bounded log dropped events before we read them.</summary>
    public bool GapDetected
    {
        get => _gapDetected;
        private set => Set(ref _gapDetected, value);
    }

    public string EventSummary =>
        $"{EventsKept} · cursor {Connection.EventCursor}";

    private string EventsKept =>
        $"{_events.Count} {(_events.Count == 1 ? "event" : "events")} kept in the app " +
        $"({MaximumRetainedEvents} at most)";

    public override void Refresh()
    {
        RebuildGroups();
        Raise(nameof(EventSummary));
        RefreshDiagnosticsCommand.RaiseCanExecuteChanged();
    }

    public override void Activate() => Refresh();

    /// <summary>The two groups that say how old something is, so that it counts on without an answer.</summary>
    internal void RefreshAges()
    {
        Readings.Replace(CurrentReadings.Sensors(Connection));
        RefreshCoolingAndPerformance();
    }

    /// <summary>What drives the fans and which mode is on, as soon as that is read or no longer known.</summary>
    internal void RefreshCoolingAndPerformance() =>
        CoolingAndPerformance.Replace(
            CurrentReadings.CoolingAndPerformance(Connection, _isChanging()));

    public void ClearEvents()
    {
        _events.Clear();
        GapDetected = false;
        ApplyFilter();
        Raise(nameof(EventSummary));
    }

    /// <summary>Appends runtime events, newest first, bounded to <see cref="MaximumRetainedEvents"/>.</summary>
    public void AppendEvents(IReadOnlyList<RuntimeEventDto> items, bool gapDetected)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (gapDetected)
        {
            GapDetected = true;
        }

        foreach (RuntimeEventDto item in items)
        {
            var viewModel = new RuntimeEventViewModel(item);
            _events.Insert(0, viewModel);
            if (!_kinds.Contains(item.Kind, StringComparer.Ordinal))
            {
                _kinds.Add(item.Kind);
            }
        }

        MakeRoom();
        ApplyFilter();
        Raise(nameof(EventSummary));
    }

    /// <summary>
    /// Takes the oldest event of the kind that has the most, until the list is short enough.
    /// </summary>
    /// <remarks>
    /// Dynamic writes several events a second. If the oldest of all went, a sleep or a fault would
    /// be gone after two minutes.
    /// </remarks>
    private void MakeRoom()
    {
        int tooMany = _events.Count - MaximumRetainedEvents;
        if (tooMany <= 0)
        {
            return;
        }

        HashSet<RuntimeEventViewModel> complete = NewestRoutine();
        Queue<RuntimeEventViewModel>[] kinds =
        [
            .. _events
                .Where(item => !complete.Contains(item))
                .Reverse()
                .GroupBy(item => item.Kind, StringComparer.Ordinal)
                .Select(kind => new Queue<RuntimeEventViewModel>(kind))
        ];
        Dictionary<string, int> counts = _events
            .GroupBy(item => item.Kind, StringComparer.Ordinal)
            .ToDictionary(kind => kind.Key, kind => kind.Count(), StringComparer.Ordinal);
        var leaving = new HashSet<RuntimeEventViewModel>();
        while (leaving.Count < tooMany)
        {
            RuntimeEventViewModel oldest = kinds
                .Where(kind => kind.Count > 0)
                .MaxBy(kind => counts[kind.Peek().Kind])!
                .Dequeue();
            counts[oldest.Kind]--;
            leaving.Add(oldest);
        }

        for (int index = _events.Count - 1; index >= 0; index--)
        {
            if (leaving.Contains(_events[index]))
            {
                _events.RemoveAt(index);
            }
        }
    }

    /// <summary>
    /// The routine events of the last seconds in which there were any; none if they alone would
    /// fill the list.
    /// </summary>
    private HashSet<RuntimeEventViewModel> NewestRoutine()
    {
        RuntimeEventViewModel[] routine = [.. _events.Where(item => RoutineKinds.Contains(item.Kind))];

        // Either way, because the clock can have been set back in between.
        HashSet<RuntimeEventViewModel> newest =
        [
            .. routine.Where(item => (routine[0].Time - item.Time).Duration() <= CompleteRoutine)
        ];
        return newest.Count < MaximumRetainedEvents ? newest : [];
    }

    /// <summary>A service that is only starting is not called offline.</summary>
    private string ConnectionWord => Connection.IsStillConnecting
        ? "Starting"
        : Connection.State.ToString();

    /// <summary>
    /// Everything on this page, for a report on a public page. It leaves out who and which computer it
    /// comes from.
    /// </summary>
    public string BuildDiagnosticsText()
    {
        var builder = new StringBuilder();
        builder.AppendLine("BladeControl UI diagnostics");
        builder.AppendLine(CultureInfo.InvariantCulture, $"App version: {_appVersion.Whole}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Service version: {ServiceVersionInReport}");
        builder.AppendLine(
            CultureInfo.InvariantCulture,
            $"Windows version: {Environment.OSVersion.Version}");

        // Up to here nothing can name anyone, and a computer called TEST would spoil "0.1.8-test".
        string versions = builder.ToString();
        builder.Clear();
        builder.AppendLine(CultureInfo.CurrentCulture,
            $"Captured: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        builder.AppendLine(CultureInfo.CurrentCulture,
            $"Connection: {ConnectionWord}");
        if (Connection.TransportError is { } transport)
        {
            builder.AppendLine(CultureInfo.CurrentCulture, $"Transport error: {transport}");
        }

        foreach (DiagnosticGroup group in Groups)
        {
            builder.AppendLine();
            builder.AppendLine(CultureInfo.CurrentCulture, $"[{group.Title}]");
            foreach (DiagnosticItem item in group.Items)
            {
                builder.AppendLine(CultureInfo.CurrentCulture,
                    $"  {item.Label}: {item.Value}");
                if (item.HasDetail)
                {
                    builder.AppendLine(CultureInfo.CurrentCulture, $"    {item.Detail}");
                }
            }
        }

        if (_stressTest?.Invoke() is { } lastTest)
        {
            builder.AppendLine();
            builder.AppendLine("[Stress test]");
            builder.AppendLine(CultureInfo.InvariantCulture, $"  {lastTest}");
        }

        builder.AppendLine();
        builder.AppendLine(CultureInfo.CurrentCulture,
            $"[Runtime events] newest first, {EventsKept}");
        foreach (RuntimeEventViewModel item in _events)
        {
            builder.AppendLine(CultureInfo.CurrentCulture,
                $"  {item.WholeTimestamp} #{item.Sequence} {item.Kind}: {item.Message}");
        }

        return versions + _publicText.Clean(builder.ToString());
    }

    private string ServiceVersionInReport
    {
        get
        {
            if (Connection.Status is not { } status)
            {
                return "not known";
            }

            string build = string.IsNullOrWhiteSpace(status.RuntimeBuild)
                ? "none, the service is older and does not say it"
                : status.RuntimeBuild;
            return Connection.IsOnline ? build : $"not known now; last reported: {build}";
        }
    }

    private void CopyDiagnostics(object? askedOn)
    {
        if (_copyToClipboard is null)
        {
            return;
        }

        // Out of view this page rests, and Settings can be all that is in view.
        Refresh();
        _isAboutACopy = true;
        _wasCopiedOnSettings = askedOn is SettingsViewModel;
        try
        {
            _copyToClipboard(BuildDiagnosticsText());
            StatusMessage = "Diagnostics copied to the clipboard.";
            StatusIsError = false;
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or
            System.Runtime.InteropServices.ExternalException)
        {
            StatusMessage = $"Clipboard unavailable: {exception.Message}";
            StatusIsError = true;
        }

        // The same words again are no change, but the other button can have asked for them.
        RaiseMessagePlaces();
    }

    private void RaiseMessagePlaces() =>
        RaiseAll(nameof(CopyResult), nameof(CopyResultTone), nameof(ShowsMessage));

    private async Task RefreshDiagnosticsAsync()
    {
        ClearStatus();
        bool succeeded = await Connection.RefreshDiagnosticsNowAsync(Lifetime)
            .ConfigureAwait(true);
        _isAboutACopy = false;
        StatusMessage = succeeded
            ? "Diagnostics refreshed from Runtime Core."
            : Connection.LastReadError ?? Connection.TransportError ??
                "Runtime Core diagnostics could not be refreshed.";
        StatusIsError = !succeeded;
        Refresh();
    }

    private void OnEventsReceived(IReadOnlyList<RuntimeEventDto> items, bool gap) =>
        AppendEvents(items, gap);

    private void OnEventStreamReset()
    {
        _events.Clear();
        _kinds.Clear();
        _kinds.Add("All");
        SelectedKind = "All";
        GapDetected = true;
        ApplyFilter();
        Raise(nameof(EventSummary));
    }

    private void ApplyFilter()
    {
        FilteredEvents.Clear();
        foreach (RuntimeEventViewModel item in _events)
        {
            if (_selectedKind == "All" ||
                string.Equals(item.Kind, _selectedKind, StringComparison.Ordinal))
            {
                FilteredEvents.Add(item);
            }
        }
    }

    /// <summary>
    /// The report's yes or no to a chip's temperature. No to one that was read and is only warm is said
    /// as that: nothing is broken.
    /// </summary>
    private static (string Value, StatusTone Tone) Temperature(RuntimeDoctorReportDto? doctor, string chip)
    {
        if (doctor is null)
        {
            return (Display.Unavailable, StatusTone.Muted);
        }

        bool isHealthy = chip == "CPU"
            ? doctor.CpuPackageTemperatureHealthy
            : doctor.GpuTemperatureHealthy;
        return MissingForDynamic.IsOnlyTooWarm(doctor, chip)
            ? ("Too warm", StatusTone.Warning)
            : (Display.Boolean(isHealthy), Display.BooleanTone(isHealthy));
    }

    private void RebuildGroups()
    {
        RuntimeStatusDto? status = Connection.Status;
        // State snapshots survive a transport loss. Keep current-versus-retained classification
        // behind Display so offline Running and transition states cannot silently fall through
        // as current here while another row calls the same readings historical.
        SessionObservationScope observation = Display.SessionObservation(Connection);
        bool isSilent = Connection.IsOnline && !Connection.ServiceAnswers;
        bool profileIsCurrent = observation != SessionObservationScope.LastReported &&
            !isSilent &&
            !(Connection.IsLocked && !string.IsNullOrWhiteSpace(status?.CurrentProfile)) &&
            (!Connection.IsFixedInForce || InUse.NamesFixed(Connection));
        bool currentSession = observation == SessionObservationScope.Current;
        bool historicalSession = !currentSession;
        // These groups mix process-lifetime qualification/profile snapshots with session data.
        // A historical suffix on the whole group falsely relabels the latest doctor report;
        // the individual watchdog and scheduler rows say which values are history instead.
        Razer.Title = "Razer";
        Telemetry.Title = "Telemetry";
        Scheduler.Title = observation switch
        {
            SessionObservationScope.Current => "Scheduler",
            SessionObservationScope.Starting => "Scheduler · session starting",
            SessionObservationScope.Stopping => "Scheduler · session stopping",
            SessionObservationScope.LastReported => "Last reported scheduler",
            SessionObservationScope.LastSession => "Last session scheduler",
            _ => "Scheduler"
        };
        bool isAnotherVersion = VersionCheck.IsAnother(_appVersion, status?.RuntimeBuild);
        RecordState record = RecordState.For(Connection, _appVersion);
        RuntimeDoctorReportDto? doctor = Connection.Doctor;
        RuntimeTelemetryCapabilitiesDto? capabilities = doctor?.Capabilities;
        RuntimePawnIoProvenanceDto? pawnIo = doctor?.PawnIoProvenance;
        Qualification.Title = Connection.ServiceAnswers || status is null
            ? "Most recent thermal ownership qualification"
            : doctor is null
                ? "Thermal ownership qualification"
                : "Last reported thermal ownership qualification";
        foreach (DiagnosticGroup group in Groups)
        {
            group.IsLastReported = !Connection.ServiceAnswers;
        }

        RefreshAges();
        Runtime.Replace(
        [
            new DiagnosticItem(
                "Connection",
                ConnectionWord,
                Connection.TransportError ?? (isSilent ? "The service does not answer." : null),
                Connection.ServiceAnswers ? StatusTone.Good
                    : Connection.IsOnline || Connection.IsStillConnecting ? StatusTone.Warning
                    : StatusTone.Danger),
            new DiagnosticItem(
                "Pipe",
                NamedPipeRuntimeUiClient.PipeName,
                Connection.Client.IsLiveRuntimeChannel
                    ? "Local named pipe, for users signed in on this PC."
                    : "Development preview client — not connected to hardware.",
                Connection.Client.IsLiveRuntimeChannel ? StatusTone.Neutral : StatusTone.Warning),
            new DiagnosticItem(
                observation == SessionObservationScope.LastReported || isSilent
                    ? "Last reported runtime state"
                    : "Runtime state",
                Display.Text(status?.State),
                Connection.IsOnline
                    ? CurrentStateMessage.RuntimeState(Connection)
                    : observation == SessionObservationScope.LastReported
                        ? "Runtime Core is offline; this is the last state it reported."
                        : $"Runtime Core is {(Connection.IsStillConnecting ? "starting" : "offline")}; " +
                            "no runtime state has been reported.",
                Display.ReportedStateTone(Connection)),
            new DiagnosticItem(
                Display.SessionObservation(Connection.IsOnline, status?.State) switch
                {
                    SessionObservationScope.LastReported => "Last reported session ID",
                    SessionObservationScope.LastSession => "Last session ID",
                    _ => "Session ID"
                },
                status?.SessionId is { } id ? id.ToString("D") : Display.Unavailable,
                status?.StartTimestamp is { } start
                    ? $"Started {start.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
                    : null),
            new DiagnosticItem(
                profileIsCurrent ? "Active profile" : "Last reported active profile",
                Display.Text(status?.CurrentProfile),
                profileIsCurrent
                    ? null
                    : "Retained status snapshot; not a claim about current hardware state.",
                profileIsCurrent ? StatusTone.Neutral : StatusTone.Muted),
            new DiagnosticItem("App version", _appVersion.Whole, "This app, from its own file."),

            // Reported by the server process itself, not inferred from this executable. The
            // two can differ - an upgrade that replaced the GUI while the old service was
            // still running is exactly the case worth catching - so deriving it here would
            // describe the wrong process precisely when it matters.
            new DiagnosticItem(
                "Runtime version",
                Display.Text(status?.RuntimeBuild),
                status is null
                    ? "No runtime status snapshot is available."
                    : status.RuntimeBuild is { Length: > 0 }
                        ? isAnotherVersion
                            ? "Reported by the runtime host over IPC. It is not the app's version."
                            : "Reported by the runtime host over IPC."
                        : "This runtime is older than the build identifier and reports none.",
                isAnotherVersion ? StatusTone.Warning
                    : status?.RuntimeBuild is { Length: > 0 } ? StatusTone.Neutral
                    : StatusTone.Muted),
            new DiagnosticItem(
                "Protocol version",
                RuntimeIpcDispatcher.ProtocolVersion.ToString(CultureInfo.CurrentCulture)),
            new DiagnosticItem(
                "Total events",
                status?.TotalEventCount.ToString("N0", CultureInfo.CurrentCulture) ??
                    Display.Unavailable),
            new DiagnosticItem(
                "Last failure",
                Display.Text(status?.LastFailureReason),
                !Connection.IsOnline && !string.IsNullOrWhiteSpace(status?.LastFailureReason)
                    ? "Runtime Core is offline; this is the last failure it reported."
                    : null,
                !Connection.IsOnline
                    ? StatusTone.Muted
                    : string.IsNullOrWhiteSpace(status?.LastFailureReason)
                        ? StatusTone.Neutral
                        : StatusTone.Danger),
            new DiagnosticItem(
                observation == SessionObservationScope.LastReported
                    ? "Last reported emergency status"
                    : "Emergency status",
                Display.Text(status?.EmergencyStatus),
                null,
                !Connection.IsOnline
                    ? StatusTone.Muted
                    : string.IsNullOrWhiteSpace(status?.EmergencyStatus)
                        ? StatusTone.Neutral
                        : Display.RuntimeStateTone(status?.State)),
            new DiagnosticItem("Record", record.Row, record.RowDetail, record.Tone)
        ]);

        RuntimeRazerModeStateDto? watchdog = status?.LastRazerWatchdogState;
        bool retainedWatchdog = CurrentReadings.IsWatchdogPast(Connection);
        Razer.Replace(
        [
            new DiagnosticItem(
                "HID available",
                doctor is null ? Display.Unavailable : Display.Boolean(doctor.RazerHidAvailable),
                "Microsoft HID; no proprietary Razer driver is required.",
                doctor is null ? StatusTone.Muted : Display.BooleanTone(doctor.RazerHidAvailable)),
            new DiagnosticItem(
                retainedWatchdog ? "Last watchdog zone 1" : "Watchdog zone 1",
                watchdog is null
                    ? Display.Unavailable
                    : $"{watchdog.Zone1PerformanceMode} / {watchdog.Zone1FanMode}"),
            new DiagnosticItem(
                retainedWatchdog ? "Last watchdog zone 2" : "Watchdog zone 2",
                watchdog is null
                    ? Display.Unavailable
                    : $"{watchdog.Zone2PerformanceMode} / {watchdog.Zone2FanMode}"),
            new DiagnosticItem(
                retainedWatchdog ? "Last watchdog zones agree" : "Watchdog zones agree",
                watchdog is null ? Display.Unavailable : Display.Boolean(watchdog.ZonesAgree),
                null,
                watchdog is null || retainedWatchdog
                    ? StatusTone.Muted
                    : Display.BooleanTone(watchdog.ZonesAgree)),
            new DiagnosticItem(
                retainedWatchdog ? "Last watchdog known Auto" : "Watchdog known Auto",
                watchdog is null ? Display.Unavailable : Display.Boolean(watchdog.IsKnownAuto),
                watchdog is { IsKnownAuto: false }
                    ? retainedWatchdog
                        ? "When the watchdog last looked, it did not confirm both fans in Auto."
                        : $"While {CurrentReadings.WhenItLooks(Connection)}, the fans are in Manual."
                    : "Auto confirmed by a firmware read rather than inferred.",
                watchdog is null || retainedWatchdog ? StatusTone.Muted
                    : watchdog.IsKnownAuto ? StatusTone.Warning
                    : StatusTone.Neutral),
            new DiagnosticItem(
                retainedWatchdog
                    ? "Last watchdog balanced manual"
                    : "Watchdog balanced manual",
                watchdog is null ? Display.Unavailable : Display.Boolean(watchdog.IsBalancedManual),
                retainedWatchdog
                    ? "Retained watchdog observation; not a claim about current ownership."
                    : null,
                watchdog is null || retainedWatchdog ? StatusTone.Muted : StatusTone.Neutral),
            new DiagnosticItem(
                "Firmware-reported fan state · last direct profile read",
                Connection.Fan is { } fan
                    ? $"{(Connection.IsOnline && !Connection.IsLocked ? null : "Last reported · ")}" +
                        $"Fan 1 {Display.FirmwareFanValue(fan.Fan1Rpm)} · " +
                        $"Fan 2 {Display.FirmwareFanValue(fan.Fan2Rpm)}"
                    : Display.Unavailable,
                // This value comes from GetFanState, not LastRazerWatchdogState. It has no
                // timestamp, so runtime state cannot establish whether it is current or
                // historical. Name its independent source without presenting it as a live fan
                // reading: it is what was last asked for. The real speed has a row of its own.
                "Most recent direct profile-read snapshot; not a watchdog observation or a " +
                    "live fan reading. It is what was last asked of the firmware (Razer 0x0D81), " +
                    "not the real speed.",
                StatusTone.Muted)
        ]);

        (string cpuTemperature, StatusTone cpuTemperatureTone) = Temperature(doctor, "CPU");
        (string gpuTemperature, StatusTone gpuTemperatureTone) = Temperature(doctor, "GPU");
        Telemetry.Replace(
        [
            new DiagnosticItem(
                "CPU package sensor",
                cpuTemperature,
                capabilities is null
                    ? null
                    : $"Available: {Display.Boolean(capabilities.CpuPackageTemperatureAvailable)} · " +
                        $"Power: {Display.Boolean(capabilities.CpuPackagePowerAvailable)}",
                cpuTemperatureTone),
            new DiagnosticItem(
                "CPU provider provenance",
                doctor is null
                    ? Display.Unavailable
                    : Display.Boolean(doctor.CpuProviderProvenanceSafe),
                "Whether the CPU sensor path is trusted for thermal ownership.",
                doctor is null
                    ? StatusTone.Muted
                    : Display.BooleanTone(doctor.CpuProviderProvenanceSafe)),
            new DiagnosticItem(
                "GPU sensor",
                gpuTemperature,
                capabilities is null
                    ? null
                    : $"NVML: {Display.Boolean(capabilities.NvmlAvailable)} · " +
                        $"Temperature: {Display.Boolean(capabilities.GpuTemperatureSupported)} · " +
                        $"Power: {Display.Boolean(capabilities.GpuPowerSupported)}",
                gpuTemperatureTone),
            new DiagnosticItem(
                "GPU selection deterministic",
                doctor is null
                    ? Display.Unavailable
                    : Display.Boolean(doctor.GpuSelectionDeterministic),
                capabilities?.GpuSelectionAmbiguous == true
                    ? "More than one candidate GPU was enumerated."
                    : null,
                doctor is null
                    ? StatusTone.Muted
                    : Display.BooleanTone(doctor.GpuSelectionDeterministic)),
            new DiagnosticItem(
                "Selected GPU",
                Display.Text(capabilities?.SelectedGpu?.Name)),
            new DiagnosticItem(
                "GPU PCI ID",
                Display.Text(capabilities?.SelectedGpu?.PciBusId)),
            new DiagnosticItem(
                !Connection.IsOnline && Connection.TelemetryOrigin != TelemetryOrigin.None
                    ? "Last reported telemetry origin"
                    : "Telemetry origin",
                Connection.TelemetryOrigin switch
                {
                    TelemetryOrigin.ThermalSession => "Thermal session sample",
                    TelemetryOrigin.ProviderSample => "Provider-only sample",
                    TelemetryOrigin.DiagnosticSnapshot => "Diagnostic acquisition",
                    _ => Display.Unavailable
                },
                "Which acquisition path produced the most recently reported reading."),
            new DiagnosticItem(
                "LibreHardwareMonitor",
                Display.Text(capabilities?.LibreHardwareMonitorVersion)),
            new DiagnosticItem(
                "ACPI thermal zones",
                capabilities is null
                    ? Display.Unavailable
                    : Display.Boolean(capabilities.AcpiZonesAvailable)),
        ]);

        // The doctor speaks of the sensors. In an emergency or a fault nothing can be started now,
        // and what it found good is not known to hold while the service is silent.
        (string Value, string? Detail, StatusTone Tone) readiness =
            Connection.IsGivingBack
                ? ("Not now", RuntimeConnection.WaitWhileGivingBack, StatusTone.Warning)
            : doctor is null ? (Display.Unavailable, Connection.ThermalReadinessReason, StatusTone.Muted)
            : doctor.ThermalOwnershipReady &&
                (Connection.IsLocked ? Connection.StopCouldHaveEndedFault : !Connection.ServiceAnswers)
                ? ("Not known", "The service does not answer.", StatusTone.Warning)
            : !doctor.ThermalOwnershipReady || !Connection.IsLocked
                ? (Display.Boolean(doctor.ThermalOwnershipReady),
                    Connection.ThermalReadinessReason,
                    Display.BooleanTone(doctor.ThermalOwnershipReady))
            : Connection.StopCouldEndFault
                ? ("Not now",
                    $"A fault is in the way. Press {Connection.StopName}. Last failure has the reason.",
                    StatusTone.Danger)
            : status?.State is "Faulted"
                ? ("Locked", "Fan control is locked by a fault; see Last failure.", StatusTone.Danger)
            : ("Locked", "Fan control is locked after an emergency.", StatusTone.Warning);
        Qualification.Replace(
        [
            new DiagnosticItem(
                "Thermal ownership ready",
                readiness.Value,
                readiness.Detail,
                readiness.Tone),
            new DiagnosticItem(
                "GPU thermal limits",
                doctor is null ? Display.Unavailable : Display.Boolean(doctor.GpuThermalLimitsKnown),
                doctor?.GpuThermalLimitDiagnostic,
                doctor is null
                    ? StatusTone.Muted
                    : Display.BooleanTone(doctor.GpuThermalLimitsKnown)),
            new DiagnosticItem(
                "CPU provider trust",
                doctor is null
                    ? Display.Unavailable
                    : Display.Boolean(doctor.CpuProviderProvenanceSafe),
                null,
                doctor is null
                    ? StatusTone.Muted
                    : Display.BooleanTone(doctor.CpuProviderProvenanceSafe)),
            new DiagnosticItem(
                "CPU temperature",
                cpuTemperature,
                null,
                cpuTemperatureTone),
            new DiagnosticItem(
                "GPU temperature",
                gpuTemperature,
                null,
                gpuTemperatureTone),
            new DiagnosticItem(
                "GPU selection",
                doctor is null
                    ? Display.Unavailable
                    : Display.Boolean(doctor.GpuSelectionDeterministic),
                null,
                doctor is null
                    ? StatusTone.Muted
                    : Display.BooleanTone(doctor.GpuSelectionDeterministic)),
            new DiagnosticItem(
                "Razer HID",
                doctor is null ? Display.Unavailable : Display.Boolean(doctor.RazerHidAvailable),
                null,
                doctor is null
                    ? StatusTone.Muted
                    : Display.BooleanTone(doctor.RazerHidAvailable)),
            new DiagnosticItem(
                "Evaluated",
                doctor?.QualificationTimestamp is { } evaluated
                    ? evaluated.ToLocalTime().ToString("HH:mm:ss")
                    : Display.Unavailable,
                "Most recent qualification evaluation; not a live or session-derived reading.")
        ]);

        PawnIo.Replace(
        [
            new DiagnosticItem(
                "Installed",
                pawnIo is null ? Display.Unavailable : Display.Boolean(pawnIo.Installed),
                null,
                pawnIo is null ? StatusTone.Muted : Display.BooleanTone(pawnIo.Installed)),
            new DiagnosticItem("Version", Display.Text(pawnIo?.Version)),
            new DiagnosticItem("File version", Display.Text(pawnIo?.FileVersion)),
            new DiagnosticItem(
                "Service state",
                Display.Text(pawnIo?.ServiceState),
                Display.Text(pawnIo?.DriverPath)),
            new DiagnosticItem(
                "Authenticode",
                Display.Text(pawnIo?.AuthenticodeStatus),
                Display.Text(pawnIo?.SignatureSource),
                string.Equals(pawnIo?.AuthenticodeStatus, "Valid", StringComparison.Ordinal)
                    ? StatusTone.Good
                    : pawnIo is null ? StatusTone.Muted : StatusTone.Warning),
            new DiagnosticItem(
                "Windows trusted signer",
                Display.Text(pawnIo?.WindowsTrustedSignerSubject)),
            new DiagnosticItem("Embedded signer", Display.Text(pawnIo?.EmbeddedSignerSubject)),
            new DiagnosticItem("Timestamp signer", Display.Text(pawnIo?.TimestampSignerSubject)),
            new DiagnosticItem("SHA256", Display.Text(pawnIo?.Sha256)),
            new DiagnosticItem(
                "Safe for thermal ownership",
                pawnIo is null
                    ? Display.Unavailable
                    : Display.Boolean(pawnIo.IsSafeForThermalOwnership),
                pawnIo?.Diagnostics is { Count: > 0 } diagnostics
                    ? string.Join(" ", diagnostics)
                    : null,
                pawnIo is null
                    ? StatusTone.Muted
                    : Display.BooleanTone(pawnIo.IsSafeForThermalOwnership))
        ]);

        SchedulerMetrics? metrics = status?.Scheduler;

        if (status is null)
        {
            Scheduler.Title = "Scheduler";
            Scheduler.Replace(
            [
                new DiagnosticItem(
                    "History",
                    Display.Unavailable,
                    "No runtime status snapshot is available.",
                    StatusTone.Muted)
            ]);
            return;
        }

        // A session ID is issued before the first scheduled cycle and retained after stop. It
        // therefore distinguishes "a session ran but completed no cycle" from "no session ever
        // ran". CompletedCycles alone used to collapse those states and claim no session even
        // while the Runtime group displayed that session's ID.
        if (metrics is null || metrics.CompletedCycles == 0)
        {
            bool sessionExists = Display.HasThermalSessionEvidence(status);
            Scheduler.Title = !sessionExists
                ? observation == SessionObservationScope.LastReported
                    ? "Last reported scheduler"
                    : "Scheduler"
                : observation switch
                {
                    SessionObservationScope.Current => "Scheduler",
                    SessionObservationScope.Starting => "Scheduler · session starting",
                    SessionObservationScope.Stopping => "Scheduler · session stopping",
                    SessionObservationScope.LastReported => "Last reported scheduler",
                    SessionObservationScope.LastSession => "Last session scheduler",
                    _ => "Scheduler"
                };
            Scheduler.Replace(
            [
                new DiagnosticItem(
                    "History",
                    sessionExists
                        ? "No scheduler cycle yet"
                        : observation == SessionObservationScope.LastReported
                            ? "No session reported"
                            : "No session yet",
                    sessionExists
                        ? observation switch
                        {
                            SessionObservationScope.Current =>
                                "The thermal session has not completed its first scheduler cycle.",
                            SessionObservationScope.Starting =>
                                "The thermal session is starting and has not completed its first scheduler cycle.",
                            SessionObservationScope.Stopping =>
                                "The thermal session is stopping; no scheduler cycle completed before handoff began.",
                            SessionObservationScope.LastReported =>
                                "Runtime Core is offline; retained status reports no completed scheduler cycle.",
                            SessionObservationScope.LastSession =>
                                "The last thermal session ended before a scheduler cycle completed.",
                            _ => "The reported session has no completed scheduler cycle."
                        }
                        : observation == SessionObservationScope.LastReported
                            ? "Retained status snapshot; no thermal session had been reported " +
                                "before disconnect."
                            : "The runtime has not run a thermal session since it started.",
                    StatusTone.Muted)
            ]);
            return;
        }

        Scheduler.Replace(
        [
            new DiagnosticItem(
                "Requested period",
                metrics is null ? Display.Unavailable : Display.Duration(metrics.RequestedPeriod)),
            new DiagnosticItem(
                "Latest start-to-start",
                metrics is null
                    ? Display.Unavailable
                    : Display.Duration(metrics.LatestStartToStart)),
            new DiagnosticItem(
                "Cycle execution",
                metrics is null
                    ? Display.Unavailable
                    : Display.Duration(metrics.LatestCycleExecutionDuration)),
            new DiagnosticItem(
                "Deadline lateness",
                metrics is null ? Display.Unavailable : Display.Duration(metrics.LatestDeadlineLateness)),
            new DiagnosticItem(
                "Completed cycles",
                metrics?.CompletedCycles.ToString("N0", CultureInfo.CurrentCulture) ??
                    Display.Unavailable),
            new DiagnosticItem(
                "Overruns",
                metrics?.SlowCycleCount.ToString("N0", CultureInfo.CurrentCulture) ??
                    Display.Unavailable,
                null,
                metrics is null || historicalSession || isSilent
                    ? StatusTone.Muted
                    : metrics.SlowCycleCount == 0 ? StatusTone.Good : StatusTone.Warning),
            new DiagnosticItem(
                "Maximum overrun",
                metrics is null ? Display.Unavailable : Display.Duration(metrics.MaximumCycleExecutionDuration)),
            new DiagnosticItem(
                "Skipped deadlines",
                metrics?.SkippedDeadlines.ToString("N0", CultureInfo.CurrentCulture) ??
                    Display.Unavailable),
            new DiagnosticItem(
                "Scheduler health",
                Display.SchedulerHealth(
                    status?.SchedulerHealth,
                    metrics?.SlowCycleCount ?? 0,
                    currentSession && Connection.ServiceAnswers && !Connection.IsTelemetryStale &&
                        !Display.IsWatchedFixedDoubtful(Connection)),
                null,
                historicalSession || isSilent
                    ? StatusTone.Muted
                    : Display.SchedulerTone(status?.SchedulerHealth)),
            new DiagnosticItem(
                "Last acquisition",
                status is null
                    ? Display.Unavailable
                    : Display.Duration(status.LastTelemetryAcquisitionDuration))
        ]);
    }
}
