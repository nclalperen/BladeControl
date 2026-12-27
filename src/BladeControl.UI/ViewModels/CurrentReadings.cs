using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// What the laptop and the service report now, as rows for Diagnostics. The panel has the few of
/// them that matter while using the laptop; here are all of them, with where they come from.
/// </summary>
internal static class CurrentReadings
{
    /// <summary>Three of the watchdog's regular checks.</summary>
    private static readonly TimeSpan LongestSinceALook = TimeSpan.FromSeconds(15);

    /// <summary>The words of the service for why a reading of the real fan speed failed.</summary>
    private const string NotReadYet = "NotReadYet";
    private const string ReadFailed = "ReadFailed";
    private const string OddValue = "OddValue";
    private const string TooSlow = "TooSlow";

    private const string LastTryFailed = "The last try failed.";
    private const string LastValueLeftOut = "The last value made no sense and was left out.";
    private const string LastTooSlow = "The last answer took too long, so the service waits 30 seconds.";

    public static IReadOnlyList<DiagnosticItem> Sensors(RuntimeConnection connection)
    {
        ThermalTelemetrySampleDto? sample = connection.Telemetry;
        (string freshness, StatusTone tone) = Freshness(connection);
        return
        [
            new DiagnosticItem("Freshness", freshness, null, tone),
            Metric("CPU package temperature", sample?.CpuPackageTemperatureCelsius, "0.0", "°C"),
            Metric("CPU package power", sample?.CpuPackagePowerWatts, "0.0", "W"),
            Metric("CPU utilization", sample?.CpuTotalLoadPercent, "0", "%"),
            Metric("NVIDIA GPU temperature", sample?.GpuTemperatureCelsius, "0.0", "°C"),
            Metric("NVIDIA GPU power", sample?.GpuPowerWatts, "0.0", "W"),
            Metric("NVIDIA GPU utilization", sample?.GpuUtilizationPercent, "0", "%"),
            SessionTelemetry(connection)
        ];
    }

    /// <param name="connection">What is known.</param>
    /// <param name="isChanging">A change of the app is not over yet, reading the laptop included.</param>
    public static IReadOnlyList<DiagnosticItem> CoolingAndPerformance(
        RuntimeConnection connection,
        bool isChanging)
    {
        string? state = connection.RuntimeStateName;
        string session = connection.WasFixedWatched
            ? "Fixed, watching the temperature"
            : Display.ThermalSession(state);
        bool hasTarget = InUse.HasCurrentTarget(connection);
        PerformanceStateDto? performance = InUse.Performance(connection);
        return
        [
            new DiagnosticItem(
                "Thermal session",
                !connection.ServiceAnswers && !string.IsNullOrWhiteSpace(state)
                    ? $"Last reported · {session}"
                    : session,
                null,
                Display.ReportedStateTone(connection)),
            new DiagnosticItem(
                "Fan target",
                InUse.Target(connection),
                TargetDetail(connection, hasTarget)),
            new DiagnosticItem("Real fan speed", RealFanSpeed(connection), RealFanSpeedDetail(connection)),
            new DiagnosticItem("Firmware fan mode", FirmwareFanMode(connection)),
            new DiagnosticItem(
                "Reported fan state",
                connection.KnownState is { } fans
                    ? $"Fan 1 {Display.FirmwareFanValue(fans.Fan1Rpm)} · " +
                        $"Fan 2 {Display.FirmwareFanValue(fans.Fan2Rpm)}"
                    : Display.Unavailable,
                "What was last asked of the firmware (Razer 0x0D81), not the real speed."),
            WatchdogFanMode(connection),
            new DiagnosticItem(
                "Performance",
                performance?.Mode.Zone1PerformanceMode ??
                    StateNote.Unknown(connection, isKnown: false) ??
                    StateNote.For(connection, isKnown: false, isChosen: false, isChanging) ??
                    Display.Unavailable,

                // The levels apply only in Custom. In another mode they are left over from the
                // last time it was used.
                performance?.Mode.Zone1PerformanceMode is "Custom"
                    ? $"CPU {Display.Text(performance.CpuLevel)} · GPU {Display.Text(performance.GpuLevel)}"
                    : null),
            new DiagnosticItem("Performance last read", LastReadPerformance(connection))
        ];
    }

    /// <summary>
    /// The mode of the last reading, in full. It also names two halves that disagree, which are
    /// not a mode in use.
    /// </summary>
    public static string LastReadPerformance(RuntimeConnection connection)
    {
        if (connection.Performance is not { } state)
        {
            return Display.Unavailable;
        }

        string mode = state.Mode.Zone1PerformanceMode;
        string summary = mode != state.Mode.Zone2PerformanceMode
            ? $"Zone 1 {mode} · Zone 2 {state.Mode.Zone2PerformanceMode}"
            : mode == "Custom"
                ? $"Custom · CPU {state.CpuLevel} · GPU {state.GpuLevel}"
                : mode;
        return connection.IsOnline ? summary : $"Last reported · {summary}";
    }

    private static DiagnosticItem Metric(
        string label,
        TelemetryMetricDto<double>? metric,
        string format,
        string unit) =>
        new(label, Display.Metric(metric, format, unit), Display.MetricDetail(metric));

    /// <summary>Stale telemetry is never presented as live.</summary>
    private static (string Text, StatusTone Tone) Freshness(RuntimeConnection connection)
    {
        if (connection.Telemetry is null)
        {
            return ("No telemetry yet", StatusTone.Muted);
        }

        if (!connection.IsOnline)
        {
            return ("Last known — Runtime Core offline", StatusTone.Muted);
        }

        bool isSession = Observation(connection) == SessionObservationScope.Current;
        string? age = connection.TelemetryAge is { } value ? $" — {value.TotalSeconds:0} s old" : null;
        if (connection.IsTelemetryStale)
        {
            return isSession
                ? ($"Stale{age}", StatusTone.Warning)
                : ($"Last known telemetry · {Display.ThermalSession(connection.RuntimeStateName)}",
                    StatusTone.Muted);
        }

        // A fresh sample without a running session is a monitoring read, not a live session. The
        // age is still reported because it is true and useful; only the claim changes. The same goes for
        // a watched Fixed that the last look at the fans speaks against.
        return isSession && !Display.IsWatchedFixedDoubtful(connection)
            ? ($"Live{age}", StatusTone.Good) : ($"Monitoring{age}", StatusTone.Muted);
    }

    private static DiagnosticItem SessionTelemetry(RuntimeConnection connection)
    {
        RuntimeStatusDto? status = connection.Status;
        SessionObservationScope observation = Observation(connection);
        if (status is null)
        {
            return new DiagnosticItem(
                "Session telemetry", Display.Unavailable, null, StatusTone.Muted);
        }

        // Distinct from stopped. A runtime that never ran a session has no last one to report.
        if (!Display.HasThermalSessionEvidence(status))
        {
            return observation == SessionObservationScope.LastReported
                ? new DiagnosticItem(
                    "Last reported telemetry",
                    Display.LastReportedNoSessionTelemetry,
                    Display.LastReportedNoSessionTelemetryDetail,
                    StatusTone.Muted)
                : new DiagnosticItem(
                    "Session telemetry",
                    Display.NoSessionTelemetry,
                    Display.NoSessionTelemetryDetail,
                    StatusTone.Muted);
        }

        (string value, string? detail, StatusTone tone) = SessionHealth(connection, observation);
        return new DiagnosticItem(
            observation switch
            {
                SessionObservationScope.Current when !connection.ServiceAnswers =>
                    "Last reported telemetry",
                SessionObservationScope.Starting => "Session telemetry · session starting",
                SessionObservationScope.Stopping => "Session telemetry · session stopping",
                SessionObservationScope.LastReported => "Last reported telemetry",
                SessionObservationScope.LastSession => "Last session telemetry",
                _ => "Session telemetry"
            },
            value,
            detail,
            tone);
    }

    /// <summary>
    /// What the service says of a session's readings. "Healthy" holds only as long as the service
    /// answers, the session lasts and the readings are new; any other word of it stays.
    /// </summary>
    private static (string Value, string? Detail, StatusTone Tone) SessionHealth(
        RuntimeConnection connection,
        SessionObservationScope observation)
    {
        TelemetryHealthDto? health = connection.Status?.TelemetryHealth;
        StatusTone tone = observation == SessionObservationScope.Current
            ? Display.HealthTone(health)
            : StatusTone.Muted;
        if (health is null)
        {
            return (Display.Unavailable, null, tone);
        }

        if (!health.IsHealthy)
        {
            return (health.Kind, health.Reason, tone);
        }

        if (!connection.ServiceAnswers)
        {
            return (
                "Not known",
                "The service does not answer.",
                connection.IsOnline ? StatusTone.Warning : StatusTone.Muted);
        }

        if (observation == SessionObservationScope.LastSession)
        {
            return ("Session over", "No newer readings come from it.", StatusTone.Muted);
        }

        return connection.IsTelemetryStale
            ? ("Old readings", Display.ReadingsTooOld, StatusTone.Warning)
            : Display.IsWatchedFixedDoubtful(connection)
                ? ("Not known", "BladeControl can't confirm who controls the fans.", StatusTone.Warning)
                : ("Healthy", health.Reason, tone);
    }

    /// <summary>Without "RPM", which only a target has here: that names who has the fans.</summary>
    private static string RealFanSpeed(RuntimeConnection connection)
    {
        return connection.RealFans is { } fans
            ? $"Fan 1 {Number(fans.Fan1Rpm)} · Fan 2 {Number(fans.Fan2Rpm)}"
            : Display.Unavailable;

        // Fans that stand still are a reading too.
        static string Number(int? rpm) =>
            rpm?.ToString("N0", CultureInfo.CurrentCulture) ?? Display.Unavailable;
    }

    /// <summary>Where the number comes from and how old it is, or why there is none.</summary>
    private static string RealFanSpeedDetail(RuntimeConnection connection)
    {
        string? whyNot = connection.Status?.FanSpeed?.WhyNot;
        if (connection.RealFans is not null && connection.FanSpeedAge is { } age)
        {
            string read = string.Create(
                CultureInfo.CurrentCulture,
                $"In RPM, measured in the laptop (Razer 0x0D88). Read {age.TotalSeconds:0} s ago.");
            return whyNot switch
            {
                ReadFailed => $"{read} {LastTryFailed}",
                OddValue => $"{read} {LastValueLeftOut}",
                TooSlow => $"{read} {LastTooSlow}",
                _ => read
            };
        }

        return connection.IsStillConnecting ? "Runtime Core is starting."
            : !connection.IsOnline ? "Runtime Core is offline."
            : !connection.SaysFanSpeed ? "This service does not read it."
            : whyNot switch
            {
                null => "The last reading is too old to show.",
                NotReadYet => "Not read yet.",
                ReadFailed => LastTryFailed,
                OddValue => LastValueLeftOut,
                TooSlow => LastTooSlow,
                _ => "Not available."
            };
    }

    private static string TargetDetail(RuntimeConnection connection, bool hasTarget)
    {
        bool hasNumber = connection.Status?.CurrentEffectiveFanTargetRpm is not null;
        if (connection.IsFixedInForce && !hasNumber)
        {
            return "Runtime Core reports a Fixed profile but no commanded target.";
        }

        if (hasTarget && RaisedByHeat(connection) is { } raised)
        {
            return raised;
        }

        if (hasTarget)
        {
            return hasNumber
                ? "Target commanded by Runtime Core."
                : "Runtime Core has not reported a commanded target.";
        }

        return connection.IsStillConnecting ? "No current target — Runtime Core is starting."
            : !connection.IsOnline ? "No current target — Runtime Core is offline."
            : connection.IsFixedInForce ? "Not known. A Fixed speed may still be on."
            : !connection.ServiceAnswers && connection.RuntimeStateName is not "Faulted"
                ? "Not known. The service does not answer."
            : connection.RuntimeStateName switch
            {
                "EmergencyHandoff" => "No current target — firmware Auto owns cooling.",
                "Faulted" =>
                    "No current target — cooling ownership is uncertain; see Last failure.",
                "Starting" or "Stopping" =>
                    "No current target is shown while cooling ownership is changing.",
                _ => "No current fan target is available."
            };
    }

    /// <summary>Which chip holds the fans above what was chosen, or null.</summary>
    private static string? RaisedByHeat(RuntimeConnection connection)
    {
        if (connection.FixedRaisedTo is null ||
            connection.FixedTargetsInForce is not { } chosen ||
            FixedMessage.IsAlreadyThatFast(connection))
        {
            return null;
        }

        string by = connection.Status?.FixedProtection?.RaisedBecause switch
        {
            FixedProtection.Cpu => " (CPU)",
            FixedProtection.Gpu => " (GPU)",
            FixedProtection.Both => " (CPU and GPU)",
            _ => string.Empty
        };
        return $"Raised by heat{by}. Chosen: {Display.Rpm(chosen.Fan1, chosen.Fan2)}.";
    }

    /// <summary>One word when both fans agree, otherwise each fan by itself.</summary>
    private static string FirmwareFanMode(RuntimeConnection connection) =>
        connection.KnownState?.Mode is not { } mode ? Display.Unavailable
        : mode.Zone1FanMode == mode.Zone2FanMode ? Display.Text(mode.Zone1FanMode)
        : $"Fan 1 {Display.Text(mode.Zone1FanMode)}, fan 2 {Display.Text(mode.Zone2FanMode)}";

    /// <summary>
    /// The firmware's Auto/Manual flag as the last watchdog check saw it, not a measured speed.
    /// </summary>
    private static DiagnosticItem WatchdogFanMode(RuntimeConnection connection)
    {
        RuntimeRazerModeStateDto? watchdog = connection.Status?.LastRazerWatchdogState;
        bool isPast = IsWatchdogPast(connection);
        return new DiagnosticItem(
            isPast ? "Last watchdog fan mode" : "Watchdog fan mode",
            watchdog is null ? Display.Unavailable
                : watchdog.IsKnownAuto ? "Auto"
                : watchdog.IsAuto ? "Auto (unconfirmed)"
                : watchdog.Zone1FanMode,
            isPast ? WhenTheWatchdogLooked(connection) : null,
            isPast || watchdog is null ? StatusTone.Muted : StatusTone.Neutral);
    }

    /// <summary>
    /// What the watchdog saw is of now only while Dynamic runs or Fixed is watched, and the service
    /// answers. Its first check comes some seconds after a start, and until then the status still has
    /// the one from before.
    /// </summary>
    /// <remarks>
    /// No time says when a watched Fixed began, so there the age of the look counts: older than three
    /// of the regular checks (BladeRuntime) is past. One that saw the fans in Auto is too: it is from
    /// before Fixed set them to Manual, or the service is about to end that Fixed.
    /// </remarks>
    public static bool IsWatchdogPast(RuntimeConnection connection)
    {
        RuntimeStatusDto? status = connection.Status;
        return status?.LastRazerWatchdogState is not null &&
            (Observation(connection) != SessionObservationScope.Current ||
                !connection.ServiceAnswers ||
                (connection.WasFixedWatched
                    ? status.LastRazerWatchdogState.IsAuto ||
                        connection.Now - status.LastRazerWatchdogObservedAt > LongestSinceALook
                    : status.LastRazerWatchdogObservedAt < status.StartTimestamp));
    }

    /// <summary>
    /// The service looks when it starts and while Dynamic runs or Fixed is watched (BladeRuntime). So
    /// "Manual" can stand beside fans that the laptop has, and with an older service "Auto" beside a
    /// Fixed.
    /// </summary>
    private static string WhenTheWatchdogLooked(RuntimeConnection connection)
    {
        string rule = "The watchdog looks when the service starts and " +
            $"while {WhenItLooks(connection)}, and at no other time.";
        return connection.Status?.LastRazerWatchdogObservedAt is { } at
            ? $"Seen {at.ToLocalTime():yyyy-MM-dd HH:mm:ss}. {rule}"
            : rule;
    }

    /// <summary>While that is so the watchdog looks, and the fans are in Manual.</summary>
    public static string WhenItLooks(RuntimeConnection connection) =>
        connection.CanWatchFixed ? "Dynamic or Fixed is on" : "Dynamic runs";

    private static SessionObservationScope Observation(RuntimeConnection connection) =>
        Display.SessionObservation(connection);
}
