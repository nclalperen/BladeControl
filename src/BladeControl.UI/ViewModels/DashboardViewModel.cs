using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

public sealed class DashboardViewModel : PageViewModel
{
    private readonly PerformanceViewModel _performance;

    public DashboardViewModel(
        RuntimeConnection connection,
        PerformanceViewModel performance,
        CancellationToken lifetime)
        : base(
            connection,
            lifetime,
            "Dashboard",
            "Dashboard",
            "Machine state reported by Runtime Core",
            Icons.Dashboard)
    {
        _performance = performance ?? throw new ArgumentNullException(nameof(performance));
        ApplyBalancedCommand = new AsyncRelayCommand(
            () => ApplyModeAsync("Balanced"),
            () => Connection.CanApplyStaticProfile);
        ApplySilentCommand = new AsyncRelayCommand(
            () => ApplyModeAsync("Silent"),
            () => Connection.CanApplyStaticProfile);
        ApplyCustomCommand = new AsyncRelayCommand(
            () => ApplyModeAsync("Custom"),
            () => Connection.CanApplyStaticProfile && _performance.CanApplyCustomSelection);
        StartCoolingCommand = new AsyncRelayCommand(
            StartCoolingAsync,
            () => Connection.CanStartThermalControl);
        StopCoolingCommand = new AsyncRelayCommand(
            StopCoolingAsync,
            () => Connection.CanStopThermalControl);
    }

    public AsyncRelayCommand ApplyBalancedCommand { get; }

    public AsyncRelayCommand ApplySilentCommand { get; }

    public AsyncRelayCommand ApplyCustomCommand { get; }

    public AsyncRelayCommand StartCoolingCommand { get; }

    public AsyncRelayCommand StopCoolingCommand { get; }

    // CPU -------------------------------------------------------------------
    public string CpuTemperature =>
        Display.Metric(Telemetry?.CpuPackageTemperatureCelsius, "0.0", "°C");

    public string? CpuTemperatureDetail =>
        Display.MetricDetail(Telemetry?.CpuPackageTemperatureCelsius);

    public string CpuPower => Display.Metric(Telemetry?.CpuPackagePowerWatts, "0.0", "W");

    public string? CpuPowerDetail => Display.MetricDetail(Telemetry?.CpuPackagePowerWatts);

    public string CpuLoad => Display.Metric(Telemetry?.CpuTotalLoadPercent, "0", "%");

    public string? CpuLoadDetail => Display.MetricDetail(Telemetry?.CpuTotalLoadPercent);

    // GPU -------------------------------------------------------------------
    public string GpuTemperature =>
        Display.Metric(Telemetry?.GpuTemperatureCelsius, "0.0", "°C");

    public string? GpuTemperatureDetail =>
        Display.MetricDetail(Telemetry?.GpuTemperatureCelsius);

    public string GpuPower => Display.Metric(Telemetry?.GpuPowerWatts, "0.0", "W");

    public string? GpuPowerDetail => Display.MetricDetail(Telemetry?.GpuPowerWatts);

    public string GpuUtilization => Display.Metric(Telemetry?.GpuUtilizationPercent, "0", "%");

    public string? GpuUtilizationDetail => Display.MetricDetail(Telemetry?.GpuUtilizationPercent);

    // Runtime ---------------------------------------------------------------
    public string ConnectionText => Connection.State switch
    {
        RuntimeConnectionState.Online => "Online",
        RuntimeConnectionState.Connecting => "Connecting",
        _ => "Offline"
    };

    public StatusTone ConnectionTone => Connection.State switch
    {
        RuntimeConnectionState.Online => StatusTone.Good,
        RuntimeConnectionState.Connecting => StatusTone.Warning,
        _ => StatusTone.Danger
    };

    public string RuntimeState => !Connection.ServiceAnswers &&
        !string.IsNullOrWhiteSpace(Connection.RuntimeStateName)
        ? $"Last reported · {Display.RuntimeState(Connection.RuntimeStateName)}"
        : Display.RuntimeState(Connection.RuntimeStateName);

    public StatusTone RuntimeStateTone => Connection.IsOnline
        ? Display.RuntimeStateTone(Connection.RuntimeStateName)
        : StatusTone.Muted;

    public string RuntimeStateDescription => !Connection.IsOnline
        ? string.IsNullOrWhiteSpace(Connection.RuntimeStateName)
            ? "Runtime Core is offline; no runtime state has been reported."
            : "Runtime Core is offline; this is the last state it reported."
        : CurrentStateMessage.RuntimeState(Connection);

    /// <summary>True when the runtime has served no thermal session since it started.</summary>
    /// <remarks>
    /// Distinct from stopped. A stopped runtime that ran a session has a last session to report;
    /// one that has never run a session does not, and labelling its zeroes "LAST SESSION
    /// SCHEDULER ... Healthy" describes a session that never happened. Active transition/state,
    /// SessionId, and completed cycles are all evidence: the latter retains compatibility with
    /// a status that has measurements but no ID.
    /// </remarks>
    public bool HasNoSessionHistory => Status is not null &&
        !Display.HasThermalSessionEvidence(Status);

    public string SchedulerHealth => Status is null
        ? Display.Unavailable
        : HasNoSessionHistory
        ? Observation == SessionObservationScope.LastReported
            ? "Last reported · no thermal session since runtime start"
            : "No thermal session since the runtime started"
        : !HasSchedulerMeasurements
            ? "No scheduler cycle has completed yet"
            : Display.Text(Status?.SchedulerHealth);

    public string SchedulerLabel => HasNoSessionHistory
        ? Observation == SessionObservationScope.LastReported
            ? "LAST REPORTED SCHEDULER"
            : "SCHEDULER"
        : Observation switch
        {
            SessionObservationScope.Current => "SCHEDULER",
            SessionObservationScope.Starting => "SCHEDULER · SESSION STARTING",
            SessionObservationScope.Stopping => "SCHEDULER · SESSION STOPPING",
            SessionObservationScope.LastReported => "LAST REPORTED SCHEDULER",
            SessionObservationScope.LastSession => "LAST SESSION SCHEDULER",
            _ => "SCHEDULER"
        };

    public StatusTone SchedulerHealthTone =>
        Status is null || HasNoSessionHistory || !HasSchedulerMeasurements ||
        Observation != SessionObservationScope.Current
        ? StatusTone.Muted
        : Display.SchedulerTone(Status?.SchedulerHealth);

    public string TelemetryHealth => Status is null
        ? Display.Unavailable
        : HasNoSessionHistory
        ? Observation == SessionObservationScope.LastReported
            ? Display.LastReportedNoSessionTelemetry
            : Display.NoSessionTelemetry
        : Status?.TelemetryHealth is { } health
        ? health.IsHealthy ? "Healthy" : health.Kind
        : Display.Unavailable;

    public string? TelemetryHealthDetail => Status is null
        ? null
        : HasNoSessionHistory
        ? Observation == SessionObservationScope.LastReported
            ? Display.LastReportedNoSessionTelemetryDetail
            : Display.NoSessionTelemetryDetail
        : Status?.TelemetryHealth?.Reason;

    public string TelemetryLabel => HasNoSessionHistory
        ? Observation == SessionObservationScope.LastReported
            ? "LAST REPORTED TELEMETRY"
            : "TELEMETRY"
        : Observation switch
        {
            SessionObservationScope.Current => "TELEMETRY",
            SessionObservationScope.Starting => "TELEMETRY · SESSION STARTING",
            SessionObservationScope.Stopping => "TELEMETRY · SESSION STOPPING",
            SessionObservationScope.LastReported => "LAST REPORTED TELEMETRY",
            SessionObservationScope.LastSession => "LAST SESSION TELEMETRY",
            _ => "TELEMETRY"
        };

    public StatusTone TelemetryHealthTone => Status is null || HasNoSessionHistory ||
        Observation != SessionObservationScope.Current
        ? StatusTone.Muted
        : Display.HealthTone(Status?.TelemetryHealth);

    public string ThermalSession => !Connection.ServiceAnswers &&
        !string.IsNullOrWhiteSpace(Connection.RuntimeStateName)
        ? $"Last reported · {Display.ThermalSession(Connection.RuntimeStateName)}"
        : Display.ThermalSession(Connection.RuntimeStateName);

    public StatusTone ThermalSessionTone => Connection.IsOnline
        ? Display.RuntimeStateTone(Connection.RuntimeStateName)
        : StatusTone.Muted;

    public string SessionId => Status?.SessionId is { } id
        ? id.ToString("D")
        : Display.Unavailable;

    /// <summary>Freshness label. Stale telemetry is never presented as live.</summary>
    public string TelemetryFreshness
        => TelemetryFreshnessPresentation.Text;

    public StatusTone TelemetryFreshnessTone => TelemetryFreshnessPresentation.Tone;

    // Cooling ---------------------------------------------------------------
    public string FanTarget => InUse.HasCurrentTarget(Connection)
        ? Display.Rpm(Status?.CurrentEffectiveFanTargetRpm)
        : Display.Unavailable;

    public string FanTargetDetail
    {
        get
        {
            if (Connection.IsFixedInForce && Status?.CurrentEffectiveFanTargetRpm is null)
            {
                return "Runtime Core reports a Fixed profile but no commanded target.";
            }

            if (!InUse.HasCurrentTarget(Connection))
            {
                if (!Connection.IsOnline)
                {
                    return "No current target — Runtime Core is offline.";
                }

                if (Connection.IsFixedInForce)
                {
                    return "Not known. A Fixed speed may still be on.";
                }

                if (!Connection.ServiceAnswers && Connection.RuntimeStateName is not "Faulted")
                {
                    return "Not known. The service does not answer.";
                }

                return Connection.RuntimeStateName switch
                {
                    "EmergencyHandoff" =>
                        "No current target — firmware Auto owns cooling.",
                    "Faulted" =>
                        "No current target — cooling ownership is uncertain; check Diagnostics.",
                    "Starting" or "Stopping" =>
                        "No current target is shown while cooling ownership is changing.",
                    _ => "No current fan target is available."
                };
            }

            return Status?.CurrentEffectiveFanTargetRpm is not null
                ? "Target commanded by Runtime Core."
                : "Runtime Core has not reported a commanded target.";
        }
    }

    /// <summary>
    /// Firmware fan mode as reported by the last Razer watchdog check. This is the
    /// firmware's Auto/Manual flag, not a measured fan speed.
    /// </summary>
    public string FirmwareFanMode
    {
        get
        {
            RuntimeRazerModeStateDto? watchdog = Status?.LastRazerWatchdogState;
            if (watchdog is null)
            {
                return Display.Unavailable;
            }

            return watchdog.IsKnownAuto
                ? "Auto"
                : watchdog.IsAuto ? "Auto (unconfirmed)" : watchdog.Zone1FanMode;
        }
    }

    public bool IsPastFirmwareFanMode => Status?.LastRazerWatchdogState is not null &&
        (Observation != SessionObservationScope.Current || !Connection.ServiceAnswers);

    public string FirmwareFanModeLabel => IsPastFirmwareFanMode
        ? "LAST WATCHDOG OBSERVATION"
        : "FIRMWARE MODE";

    public string FirmwareFan1Value => Connection.KnownState is { } state
        ? Display.FirmwareFanValue(state.Fan1Rpm)
        : Display.Unavailable;

    public string FirmwareFan2Value => Connection.KnownState is { } state
        ? Display.FirmwareFanValue(state.Fan2Rpm)
        : Display.Unavailable;

    // Performance -----------------------------------------------------------
    /// <summary>The mode in use, or the words of the small panel when it is not known.</summary>
    public string PerformanceMode =>
        InUse.Performance(Connection)?.Mode.Zone1PerformanceMode ??
        _performance.Unknown ?? _performance.Note ?? Display.Unavailable;

    /// <summary>
    /// The levels apply only in Custom. In another mode they are left over from the last time it
    /// was used.
    /// </summary>
    public bool HasPerformanceLevels =>
        InUse.Performance(Connection)?.Mode.Zone1PerformanceMode is "Custom";

    public string CpuPerformanceLevel => Display.Text(InUse.Performance(Connection)?.CpuLevel);

    public string GpuPerformanceLevel => Display.Text(InUse.Performance(Connection)?.GpuLevel);

    public string CustomButtonLabel
    {
        get
        {
            (string cpu, string gpu) = _performance.CustomLevels;
            return cpu.Length == 0 || gpu.Length == 0
                ? "Custom"
                : $"Custom · CPU {cpu} / GPU {gpu}";
        }
    }

    // Gating ----------------------------------------------------------------
    public string? ProfileBlockedReason => Connection.StaticProfileBlockedReason;

    public bool HasProfileBlockedReason => !string.IsNullOrEmpty(ProfileBlockedReason);

    /// <summary>Null when it would only repeat <see cref="ProfileBlockedReason"/> above it.</summary>
    public string? StartBlockedReason =>
        Connection.ThermalStartBlockedReason is { } reason && reason != ProfileBlockedReason
            ? reason
            : null;

    public bool HasStartBlockedReason => !string.IsNullOrEmpty(StartBlockedReason);

    /// <summary>
    /// The service's own reason for a failure. What it means for the fans is in the first line, and
    /// so is everything about an emergency.
    /// </summary>
    public string? RuntimeAlert =>
        string.IsNullOrWhiteSpace(Status?.LastFailureReason) ||
        EmergencyMessage.For(Connection) is not null ||
        (!Connection.IsOnline && EmergencyMessage.LastReported(Connection) is not null)
            ? null
        : Connection.IsOnline ? $"Runtime failure: {Status.LastFailureReason}"
        : $"Last reported runtime failure: {Status.LastFailureReason} Runtime Core is offline.";

    public bool HasRuntimeAlert => RuntimeAlert is not null;

    private RuntimeStatusDto? Status => Connection.Status;

    private ThermalTelemetrySampleDto? Telemetry => Connection.Telemetry;

    private SessionObservationScope Observation => Display.SessionObservation(
        Connection.IsOnline,
        Connection.RuntimeStateName);

    private bool IsHistoricalSession =>
        Observation != SessionObservationScope.Current;

    private bool HasSchedulerMeasurements =>
        Status?.Scheduler is { CompletedCycles: > 0 };

    private (string Text, StatusTone Tone) TelemetryFreshnessPresentation
    {
        get
        {
            if (Telemetry is null)
            {
                return ("No telemetry yet", StatusTone.Muted);
            }

            if (!Connection.IsOnline)
            {
                return ("Last known — Runtime Core offline", StatusTone.Muted);
            }

            TimeSpan? age = Connection.TelemetryAge;
            if (Connection.IsTelemetryStale)
            {
                if (IsHistoricalSession)
                {
                    return ($"Last known telemetry · " +
                        $"{Display.ThermalSession(Connection.RuntimeStateName)}",
                        StatusTone.Muted);
                }

                return (age is { } value
                    ? $"Stale — {value.TotalSeconds:0} s old"
                    : "Stale", StatusTone.Warning);
            }

            // A fresh sample without a running session is a monitoring read, not a live
            // session. The age is still reported because it is true and useful; only the
            // ownership claim changes. "Monitoring" is already used by the compact panel for
            // this exact state, so the two surfaces keep one word for one fact.
            if (IsHistoricalSession)
            {
                return (age is { } idle
                    ? $"Monitoring — {idle.TotalSeconds:0} s old"
                    : "Monitoring", StatusTone.Muted);
            }

            // Where a live sample came from is real information, but it is engineering
            // vocabulary: the dashboard answers is-it-live and how-old; Diagnostics carries
            // the provenance.
            return (age is { } live
                ? $"Live — {live.TotalSeconds:0} s old"
                : "Live", StatusTone.Good);
        }
    }

    public override void Refresh()
    {
        RaiseAll(
            nameof(CpuTemperature), nameof(CpuTemperatureDetail),
            nameof(CpuPower), nameof(CpuPowerDetail),
            nameof(CpuLoad), nameof(CpuLoadDetail),
            nameof(GpuTemperature), nameof(GpuTemperatureDetail),
            nameof(GpuPower), nameof(GpuPowerDetail),
            nameof(GpuUtilization), nameof(GpuUtilizationDetail),
            nameof(ConnectionText), nameof(ConnectionTone),
            nameof(RuntimeState), nameof(RuntimeStateTone), nameof(RuntimeStateDescription),
            nameof(SchedulerHealth), nameof(SchedulerLabel), nameof(SchedulerHealthTone),
            nameof(HasNoSessionHistory),
            nameof(TelemetryHealth), nameof(TelemetryLabel),
            nameof(TelemetryHealthDetail), nameof(TelemetryHealthTone),
            nameof(ThermalSession), nameof(ThermalSessionTone), nameof(SessionId),
            nameof(TelemetryFreshness), nameof(TelemetryFreshnessTone),
            nameof(FanTarget), nameof(FanTargetDetail),
            nameof(FirmwareFanMode), nameof(FirmwareFanModeLabel),
            nameof(IsPastFirmwareFanMode),
            nameof(FirmwareFan1Value), nameof(FirmwareFan2Value),
            nameof(PerformanceMode), nameof(HasPerformanceLevels), nameof(CpuPerformanceLevel), nameof(GpuPerformanceLevel),
            nameof(CustomButtonLabel),
            nameof(ProfileBlockedReason), nameof(HasProfileBlockedReason),
            nameof(StartBlockedReason), nameof(HasStartBlockedReason),
            nameof(RuntimeAlert), nameof(HasRuntimeAlert));
        ApplyBalancedCommand.RaiseCanExecuteChanged();
        ApplySilentCommand.RaiseCanExecuteChanged();
        ApplyCustomCommand.RaiseCanExecuteChanged();
        StartCoolingCommand.RaiseCanExecuteChanged();
        StopCoolingCommand.RaiseCanExecuteChanged();
    }

    public override void Activate() => Refresh();

    private async Task ApplyModeAsync(string mode)
    {
        bool custom = string.Equals(mode, "Custom", StringComparison.Ordinal);
        if (custom && !_performance.CanApplyCustomSelection)
        {
            return;
        }

        (string cpu, string gpu) = _performance.CustomLevels;
        await RunPerformanceCommandAsync(mode, cpu, gpu, async (client, token) =>
        {
            RuntimeCommandResultDto result = await client.ApplyPerformanceProfileAsync(
                new ApplyPerformanceProfileRequest(
                    mode,
                    custom ? cpu : null,
                    custom ? gpu : null),
                token).ConfigureAwait(false);
            string message = string.IsNullOrWhiteSpace(result.Message)
                ? $"{mode}: {result.Outcome ?? "applied"}."
                : $"{mode}: {result.Outcome ?? "applied"} — {result.Message}";
            return result.Succeeded
                ? RuntimeCommandOutcome.Ok(message)
                : RuntimeCommandOutcome.Fail(message);
        }).ConfigureAwait(true);
    }

    private async Task StartCoolingAsync() =>
        await RunCoolingCommandAsync(CoolingChange.Start, async (client, token) =>
        {
            RuntimeStatusDto status = await client
                .StartThermalControlAsync("default", token).ConfigureAwait(false);
            Connection.AcceptCommandStatus(status);
            return Display.IsLiveSession(status.State)
                ? RuntimeCommandOutcome.Ok(
                    "Dynamic cooling started on the built-in curve.")
                : RuntimeCommandOutcome.Fail(
                    status.LastFailureReason ??
                    $"Runtime Core reported {status.State} instead of Running.");
        }).ConfigureAwait(true);

    private async Task StopCoolingAsync() =>
        await RunCoolingCommandAsync(CoolingChange.Stop, async (client, token) =>
        {
            StopThermalControlResultDto result = await client
                .StopThermalControlAsync(token).ConfigureAwait(false);
            Connection.AcceptCommandStatus(result.FinalStatus);
            return result.Succeeded
                ? RuntimeCommandOutcome.Ok(result.Message)
                : RuntimeCommandOutcome.Fail(result.Message);
        }).ConfigureAwait(true);
}
