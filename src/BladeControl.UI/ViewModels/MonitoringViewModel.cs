using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>Which line it is. The theme gives each its colour, shape and kind of line.</summary>
public enum ChartLine
{
    Cpu,
    Gpu,
    FanTarget
}

public sealed class ChartSeriesViewModel : ObservableObject
{
    private readonly Func<bool>? _isCurrent;
    private readonly Func<string>? _currentWords;
    private bool _wasCurrent = true;
    private bool _isVisible = true;

    /// <param name="series">The values that are drawn.</param>
    /// <param name="line">How they are drawn.</param>
    /// <param name="isCurrent">
    /// Whether the last value may still be shown as the one that holds now, or null when only its
    /// age matters. The line itself is history and stays.
    /// </param>
    /// <param name="lower">A second line of the same kind below it, or null.</param>
    /// <param name="currentWords">What holds now in words, when the last value is not all of it.</param>
    public ChartSeriesViewModel(
        MetricSeries series,
        ChartLine line,
        Func<bool>? isCurrent = null,
        MetricSeries? lower = null,
        Func<string>? currentWords = null)
    {
        Series = series ?? throw new ArgumentNullException(nameof(series));
        Line = line;
        _isCurrent = isCurrent;
        Lower = lower;
        _currentWords = currentWords;
    }

    public MetricSeries Series { get; }

    /// <summary>The other fan's target, where it is a lower one. Null for a line that has no second.</summary>
    public MetricSeries? Lower { get; }

    /// <summary>What is drawn for it. The later one is on top.</summary>
    internal IEnumerable<MetricSeries> Drawn => Lower is null ? [Series] : [Lower, Series];

    public ChartLine Line { get; }

    public string Label => Series.Label;

    public string Unit => Series.Unit;

    public bool IsVisible
    {
        get => _isVisible;
        set => Set(ref _isVisible, value);
    }

    public bool HasData => Latest.HasValue;

    private double? Latest => _isCurrent?.Invoke() == false ? null : Series.Latest;

    public string LatestText => Latest is { } value
        ? _currentWords?.Invoke() ?? $"{Format(value)} {Unit}"
        : Display.Unavailable;

    /// <summary>The latest, lowest and highest value held, in words.</summary>
    internal string Summary
    {
        get
        {
            double[] values = [.. Drawn
                .SelectMany(series => Enumerable.Range(0, series.Count).Select(index => series[index]))
                .Where(double.IsFinite)];
            return values.Length == 0
                ? $"{Label} no reading."
                : $"{Label} {(HasData ? LatestText : "no reading now")}, " +
                    $"lowest {Format(values.Min())}, highest {Format(values.Max())}.";
        }
    }

    // Screen readers read a listed item by its text.
    public override string ToString() => $"{Label} {(HasData ? LatestText : "no reading")}";

    private string Format(double value) =>
        value.ToString(Unit == "RPM" ? "N0" : "0.0", CultureInfo.CurrentCulture);

    /// <summary>Takes the last value off the screen, or puts it back, without a new sample.</summary>
    internal void FollowWhatIsCurrent()
    {
        bool isCurrent = _isCurrent?.Invoke() ?? true;
        if (isCurrent != _wasCurrent)
        {
            _wasCurrent = isCurrent;
            RaiseSampleChanged();
        }
    }

    internal void RaiseSampleChanged() => RaiseAll(nameof(LatestText), nameof(HasData));
}

public sealed class ChartViewModel : ObservableObject
{
    private int _revision;
    private DateTimeOffset? _emergencyAt;

    public ChartViewModel(string title, string unit, params ChartSeriesViewModel[] series)
    {
        Title = title;
        Unit = unit;
        Series = series;
    }

    public string Title { get; }

    public string Unit { get; }

    public IReadOnlyList<ChartSeriesViewModel> Series { get; }

    /// <summary>Bumped after every appended sample so the chart control repaints once.</summary>
    public int Revision
    {
        get => _revision;
        private set => Set(ref _revision, value);
    }

    /// <summary>When the service handed the fans over in an emergency. Null for never.</summary>
    public DateTimeOffset? EmergencyAt
    {
        get => _emergencyAt;
        internal set
        {
            if (Set(ref _emergencyAt, value))
            {
                Revision = unchecked(_revision + 1);
            }
        }
    }

    /// <summary>What the drawing shows, in words, for people who cannot see it.</summary>
    public string Summary => EmergencyAt is { } at && IsOnTheChart(at)
        ? $"{Readings} Emergency at {at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture)}."
        : Readings;

    private string Readings
    {
        get
        {
            ChartSeriesViewModel[] visible = [.. Series.Where(series => series.IsVisible)];
            if (visible.Length == 0)
            {
                return $"{Title} chart. Every line is hidden.";
            }

            ChartSeriesViewModel[] filled = [.. visible.Where(series => series.Series.HasData)];
            if (filled.Length == 0)
            {
                return $"{Title} chart. No readings yet.";
            }

            double seconds = filled.Max(series =>
                (series.Series.TimestampAt(series.Series.Count - 1) -
                    series.Series.TimestampAt(0)).TotalSeconds);
            string lines = string.Join(' ', visible.Select(series => series.Summary));
            return $"{Title} chart, last {Math.Round(seconds)} seconds. {lines}";
        }
    }

    public bool HasAnyData => Series.Any(item => item.Series.Count > 0);

    private bool IsOnTheChart(DateTimeOffset at) => Series.Any(item =>
        item is { IsVisible: true, Series.Count: > 0 } &&
        item.Series.TimestampAt(0) <= at &&
        item.Series.TimestampAt(item.Series.Count - 1) >= at);

    public override string ToString() => Title;

    internal void Invalidate()
    {
        foreach (ChartSeriesViewModel series in Series)
        {
            series.RaiseSampleChanged();
        }

        Revision = unchecked(_revision + 1);
        Raise(nameof(HasAnyData));
    }
}

/// <summary>
/// Real-time graphs fed exclusively by telemetry that arrived over IPC. The page never
/// acquires telemetry itself and keeps only a bounded rolling window in memory.
/// </summary>
public sealed class MonitoringViewModel : PageViewModel
{
    /// <summary>What the small panel shows, whatever is chosen on this page.</summary>
    public static readonly TimeSpan PanelWindow = TimeSpan.FromSeconds(120);

    private readonly TelemetryHistory _history;
    private readonly TelemetryHistory _panelHistory = new(PanelWindow);
    private int _windowSeconds = 120;
    private bool _presentationActive;
    private TelemetryOrigin _latestAcceptedOrigin;
    private bool _latestAcceptedInFixed;

    /// <summary>What the service says next about an emergency is about the one that is marked.</summary>
    private bool _isMarked;

    public MonitoringViewModel(
        RuntimeConnection connection,
        CancellationToken lifetime,
        int windowSeconds = 120)
        : base(
            connection,
            lifetime,
            "Monitoring",
            "Charts")
    {
        _windowSeconds = windowSeconds is 60 or 120 ? windowSeconds : 120;
        _history = new TelemetryHistory(TimeSpan.FromSeconds(_windowSeconds));

        Temperatures = new ChartViewModel(
            "Temperatures",
            "°C",
            new ChartSeriesViewModel(_history[TelemetryHistory.CpuTemperatureKey], ChartLine.Cpu),
            new ChartSeriesViewModel(_history[TelemetryHistory.GpuTemperatureKey], ChartLine.Gpu));
        FanTarget = new ChartViewModel(
            "Effective fan target",
            "RPM",
            new ChartSeriesViewModel(
                _history[TelemetryHistory.FanTargetKey],
                ChartLine.FanTarget,
                () => InUse.HasCurrentTarget(Connection),
                _history[TelemetryHistory.LowerFanTargetKey],
                () => InUse.Target(Connection)));
        Power = new ChartViewModel(
            "Package power",
            "W",
            new ChartSeriesViewModel(_history[TelemetryHistory.CpuPowerKey], ChartLine.Cpu),
            new ChartSeriesViewModel(_history[TelemetryHistory.GpuPowerKey], ChartLine.Gpu));
        Utilization = new ChartViewModel(
            "Utilization",
            "%",
            new ChartSeriesViewModel(_history[TelemetryHistory.CpuLoadKey], ChartLine.Cpu),
            new ChartSeriesViewModel(_history[TelemetryHistory.GpuUtilizationKey], ChartLine.Gpu));
        Charts = [Temperatures, FanTarget, Power, Utilization];
        PanelTemperatures = new ChartViewModel(
            "Temperatures",
            "°C",
            new ChartSeriesViewModel(_panelHistory[TelemetryHistory.CpuTemperatureKey], ChartLine.Cpu),
            new ChartSeriesViewModel(_panelHistory[TelemetryHistory.GpuTemperatureKey], ChartLine.Gpu));

        ClearCommand = new RelayCommand(() =>
        {
            Clear();
            Announce("Charts cleared.");
        });
        Connection.TelemetryObserved += OnTelemetryObserved;
        Connection.EventsReceived += OnEventsReceived;
    }

    public ChartViewModel Temperatures { get; }

    /// <summary>
    /// The last two minutes for the small panel. Drawn again with every sample, also while the full
    /// window is closed.
    /// </summary>
    public ChartViewModel PanelTemperatures { get; }

    /// <summary>When a CPU temperature last came, however long ago. Null for never.</summary>
    public DateTimeOffset? LastCpuTemperatureAt { get; private set; }

    /// <inheritdoc cref="LastCpuTemperatureAt"/>
    public DateTimeOffset? LastGpuTemperatureAt { get; private set; }

    public ChartViewModel FanTarget { get; }

    public ChartViewModel Power { get; }

    public ChartViewModel Utilization { get; }

    public IReadOnlyList<ChartViewModel> Charts { get; }

    public RelayCommand ClearCommand { get; }

    public TelemetryHistory History => _history;

    /// <summary>Rolling retention window in seconds. Only 60 and 120 are offered.</summary>
    public int WindowSeconds
    {
        get => _windowSeconds;
        set
        {
            int clamped = value is 60 or 120 ? value : 120;
            if (Set(ref _windowSeconds, clamped))
            {
                _history.Window = TimeSpan.FromSeconds(clamped);
                RaiseAll(nameof(Is60Seconds), nameof(Is120Seconds), nameof(WindowLabel));
                InvalidateCharts();
            }
        }
    }

    public bool Is60Seconds
    {
        get => _windowSeconds == 60;
        set
        {
            if (value)
            {
                WindowSeconds = 60;
            }
        }
    }

    public bool Is120Seconds
    {
        get => _windowSeconds == 120;
        set
        {
            if (value)
            {
                WindowSeconds = 120;
            }
        }
    }

    public string WindowLabel => $"Last {_windowSeconds} s";

    public string SampleCountLabel =>
        _history.SampleCount == 1
            ? "1 sample in these charts"
            : $"{_history.SampleCount} samples in these charts";

    public string SourceLabel => _latestAcceptedOrigin switch
    {
        TelemetryOrigin.ThermalSession => "Latest sample: read by Dynamic",
        TelemetryOrigin.ProviderSample when _latestAcceptedInFixed =>
            "Latest sample: read while Fixed is on",
        TelemetryOrigin.ProviderSample => "Latest sample: read while Dynamic is off",
        TelemetryOrigin.DiagnosticSnapshot => "Latest sample: read for Diagnostics",
        _ when _history.SampleCount > 0 => "Latest sample: source not known",
        _ => "Latest sample: waiting for the first one"
    };

    public bool IsStale => !Connection.IsOnline || Connection.IsTelemetryStale;

    public string StaleLabel => Connection.IsOnline
        ? "Graph paused — telemetry is stale"
        : Connection.IsStillConnecting ? "Graph paused — Runtime Core is starting"
        : "Graph paused — Runtime Core is offline";

    public void Clear()
    {
        _history.Clear();
        _panelHistory.Clear();
        PanelTemperatures.Invalidate();
        _latestAcceptedOrigin = TelemetryOrigin.None;
        _latestAcceptedInFixed = false;
        InvalidateCharts();
        RaiseAll(nameof(SourceLabel), nameof(SampleCountLabel));
    }

    public override void Refresh()
    {
        RaiseAll(nameof(SourceLabel), nameof(IsStale), nameof(StaleLabel));
        foreach (ChartSeriesViewModel series in FanTarget.Series)
        {
            series.FollowWhatIsCurrent();
        }
    }

    public override void Activate() => Refresh();

    public void SetPresentationActive(bool active)
    {
        if (_presentationActive == active)
        {
            return;
        }

        _presentationActive = active;
        if (active)
        {
            Refresh();
            InvalidateCharts();
        }
    }

    /// <summary>Records a sample. Public so tests can drive history without a live runtime.</summary>
    public void Append(ThermalTelemetrySampleDto sample)
    {
        // Telemetry continues outside a session, but a target retained by a transition or
        // terminal safety state is not current. Store a gap rather than extending that last
        // command across the chart after firmware took over or ownership became uncertain.
        // While heat holds both fans up, they have one speed, whatever was chosen for them.
        int? raisedTo = Connection.FixedRaisedTo;
        int? currentTarget = Display.HasCurrentFanTarget(
            Connection.IsOnline,
            Connection.RuntimeStateName,
            Connection.Status?.CurrentProfile)
            ? raisedTo ?? Connection.Status?.CurrentEffectiveFanTargetRpm
            : null;
        int? lowerTarget = currentTarget is not null &&
            raisedTo is null &&
            Connection.FixedTargetsInForce is { } speeds &&
            speeds.Fan1 != speeds.Fan2
                ? Math.Min(speeds.Fan1, speeds.Fan2)
                : null;
        AppendForThePanel(sample, currentTarget);
        if (!_history.Append(sample, currentTarget, lowerTarget))
        {
            return;
        }

        // TelemetryOrigin describes the connection's most recent response, which may be a
        // duplicate or delayed sample that history deliberately refused. Capture it only after
        // the point is accepted so the provenance label describes the chart rather than a
        // response that never reached it.
        _latestAcceptedOrigin = Connection.TelemetryOrigin;
        _latestAcceptedInFixed = Connection.WasFixedWatched;

        if (_presentationActive)
        {
            InvalidateCharts();
            RaiseAll(nameof(SourceLabel), nameof(SampleCountLabel));
        }
    }

    private void AppendForThePanel(ThermalTelemetrySampleDto sample, int? currentTarget)
    {
        // The clock was set back. Refusing everything until it has caught up would leave an old
        // graph standing as the last two minutes.
        if (_panelHistory.LatestTimestamp - sample.Timestamp > RuntimeConnection.StaleTelemetryThreshold)
        {
            _panelHistory.Clear();
        }

        if (!_panelHistory.Append(sample, currentTarget))
        {
            return;
        }

        if (TakeoverLine.ValueOf(sample.CpuPackageTemperatureCelsius) is not null)
        {
            LastCpuTemperatureAt = sample.Timestamp;
        }

        if (TakeoverLine.ValueOf(sample.GpuTemperatureCelsius) is not null)
        {
            LastGpuTemperatureAt = sample.Timestamp;
        }

        PanelTemperatures.Invalidate();
    }

    private void OnTelemetryObserved(ThermalTelemetrySampleDto sample) => Append(sample);

    /// <summary>
    /// The moment comes from the service's own list. It can report one emergency more than once, and
    /// only a new session can bring another.
    /// </summary>
    private void OnEventsReceived(IReadOnlyList<RuntimeEventDto> events, bool hasGap)
    {
        foreach (RuntimeEventDto item in events)
        {
            if (item.Kind is "SessionStarted")
            {
                _isMarked = false;
            }
            else if (item.Kind is "EmergencyHandoff" && !_isMarked)
            {
                _isMarked = true;
                foreach (ChartViewModel chart in Charts)
                {
                    chart.EmergencyAt = item.Timestamp;
                }
            }
        }
    }

    private void InvalidateCharts()
    {
        foreach (ChartViewModel chart in Charts)
        {
            chart.Invalidate();
        }
    }
}
