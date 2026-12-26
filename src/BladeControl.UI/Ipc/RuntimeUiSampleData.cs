using BladeControl.Razer;
using BladeControl.Runtime;

namespace BladeControl.UI.Ipc;

/// <summary>
/// Builders for the runtime DTOs. Used by the development fake and by tests so neither has
/// to spell out eighteen positional arguments. Nothing here talks to hardware.
/// </summary>
public static class RuntimeUiSampleData
{
    /// <summary>The build the sample service reports.</summary>
    public const string Build = "0.1.0+sample";

    /// <summary>Where Dynamic acts on the CPU.</summary>
    public static HandoverLimits CpuLimits { get; } = new(90, 95, null, 100);

    /// <summary>Where Dynamic acts on the GPU in Balanced, which the samples are on.</summary>
    public static HandoverLimits GpuLimits { get; } = new(87, 89, 91);

    /// <summary>
    /// What the service says of a change of the mode on a cool laptop while Dynamic runs. Every pair
    /// of levels is measured.
    /// </summary>
    public static PerformanceChangeVerdict ChangeAllowed { get; } = new(
        PerformanceChangeVerdict.AllowedVerdict,
        [],
        [.. PerformanceLevelPolicy.CpuLevels.SelectMany(cpu =>
            PerformanceLevelPolicy.GpuLevels.Select(gpu =>
                new CustomLevels(cpu.ToString(), gpu.ToString())))],
        CustomLevelsReason: null);

    /// <summary>What it says without a temperature to go by.</summary>
    public static PerformanceChangeVerdict ChangeCannotTell { get; } =
        ChangeAllowed with { Verdict = PerformanceChangeVerdict.CannotTellVerdict };

    /// <summary>What it says when these chips are too warm, or were a moment ago.</summary>
    public static PerformanceChangeVerdict ChangeTooWarm(params WarmChip[] chips) =>
        ChangeAllowed with
        {
            Verdict = PerformanceChangeVerdict.TooWarmVerdict,
            TooWarm = chips
        };

    /// <summary>What the service says of readings it can go by.</summary>
    public static TelemetryHealthDto HealthyTelemetry { get; } =
        new("Healthy", "Required telemetry is healthy.", true);

    /// <summary>
    /// What it says of readings from ten seconds ago. It judges the last ones anew at every status,
    /// so soon after an emergency or a fault it says this too.
    /// </summary>
    public static TelemetryHealthDto StaleTelemetry { get; } =
        new("Stale", "CPU Package temperature is stale (age 10000 ms).", false);

    public static TelemetryMetricDto<double> Metric(
        double? value,
        DateTimeOffset? timestamp = null,
        string provider = "fake",
        string metric = "metric",
        string authority = "Authoritative",
        bool isSupported = true,
        string? diagnostic = null) => new(
        value,
        value.HasValue ? timestamp ?? DateTimeOffset.UtcNow : null,
        provider,
        metric,
        authority,
        isSupported,
        value.HasValue,
        value.HasValue,
        diagnostic);

    public static TelemetryMetricDto<ulong> Bytes(ulong? value, DateTimeOffset? timestamp = null) => new(
        value,
        value.HasValue ? timestamp ?? DateTimeOffset.UtcNow : null,
        "nvml",
        "vram",
        "Authoritative",
        value.HasValue,
        value.HasValue,
        value.HasValue,
        null);

    public static ThermalTelemetrySampleDto Telemetry(
        double cpuTemperature = 61.5,
        double gpuTemperature = 52.0,
        double cpuPower = 34.2,
        double cpuLoad = 12.5,
        double gpuPower = 21.7,
        double gpuUtilization = 4.0,
        DateTimeOffset? timestamp = null,
        IReadOnlyList<string>? warnings = null)
    {
        DateTimeOffset now = timestamp ?? DateTimeOffset.UtcNow;
        return new ThermalTelemetrySampleDto(
            now,
            Metric(cpuTemperature, now, "librehardwaremonitor", "cpu-package-temperature"),
            Metric(gpuTemperature, now, "nvml", "gpu-temperature"),
            Metric(cpuTemperature + 6.0, now, "librehardwaremonitor", "cpu-core-max"),
            Metric(cpuPower, now, "librehardwaremonitor", "cpu-package-power"),
            Metric(cpuLoad, now, "librehardwaremonitor", "cpu-total-load"),
            Metric(3_450, now, "librehardwaremonitor", "cpu-clock"),
            Metric(gpuPower, now, "nvml", "gpu-power"),
            Metric(gpuUtilization, now, "nvml", "gpu-utilization"),
            Metric(2.0, now, "nvml", "gpu-memory-utilization"),
            Metric(1_710, now, "nvml", "gpu-graphics-clock"),
            Metric(8_001, now, "nvml", "gpu-memory-clock"),
            Bytes(1_932_735_283, now),
            Bytes(17_179_869_184, now),
            warnings ?? []);
    }

    public static SchedulerMetrics Scheduler(
        long completedCycles = 0,
        long slowCycleCount = 0,
        double latestStartToStartMilliseconds = 0,
        double cycleDurationMilliseconds = 0,
        double maximumCycleExecutionMilliseconds = 0,
        long catchUpCycleCount = 0,
        int recentWindowSize = 0) => new(
        TimeSpan.FromMilliseconds(500),
        completedCycles,
        TimeSpan.FromMilliseconds(latestStartToStartMilliseconds),
        TimeSpan.FromMilliseconds(cycleDurationMilliseconds),
        TimeSpan.Zero,
        slowCycleCount,
        catchUpCycleCount,
        0,
        TimeSpan.FromMilliseconds(maximumCycleExecutionMilliseconds),
        TimeSpan.Zero,
        DurationStatistics.Empty,
        RecentWindowSize: recentWindowSize);

    /// <summary>The service's own words for these cycles (BladeRuntime.DescribeSchedulerHealth).</summary>
    public static string SchedulerHealth(SchedulerMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        if (metrics.RecentWindowSize == 0)
        {
            return metrics.CompletedCycles == 0 ? "No session has run." : "Healthy";
        }

        string history = metrics.SlowCycleCount == 0
            ? "none this session"
            : $"{metrics.SlowCycleCount} this session, " +
                $"max {metrics.MaximumCycleExecutionDuration.TotalMilliseconds:F0} ms";
        return metrics.RecentSlowCycleCount == 0
            ? $"Healthy: no slow cycles in the last {metrics.RecentWindowSize} ({history})."
            : $"Degraded: {metrics.RecentSlowCycleCount} slow cycles in the last " +
                $"{metrics.RecentWindowSize} ({history}).";
    }

    /// <summary>
    /// What the service's watchdog reports. It looks when the service starts
    /// (BladeRuntime.GiveBackFansLeftInManual), where the laptop has the fans, and while Dynamic runs or
    /// a Fixed is watched (RunWatchdog), where anything but Manual in both zones ends that. Nothing
    /// changes it after that. The flags are those of RuntimeRazerModeState: Manual counts as
    /// Balanced Manual only in Balanced.
    /// </summary>
    public static RuntimeRazerModeStateDto Watchdog(bool isAuto = true, string mode = "Balanced") => new(
        mode,
        isAuto ? "Auto" : "Manual",
        mode,
        isAuto ? "Auto" : "Manual",
        true,
        !isAuto && mode == "Balanced",
        isAuto,
        isAuto);

    public static ThermalMachineStateDto MachineState() => new(
        "Balanced",
        "Auto",
        "Balanced",
        "Auto",
        "Medium",
        "Low",
        0,
        0,
        true,
        true);

    public static RuntimeStatusDto Status(
        string state = "Stopped",
        Guid? sessionId = null,
        string? currentProfile = null,
        int? effectiveFanTargetRpm = null,
        ThermalTelemetrySampleDto? telemetry = null,
        TelemetryHealthDto? health = null,
        SchedulerMetrics? scheduler = null,
        string? schedulerHealth = null,
        RuntimeRazerModeStateDto? watchdog = null,
        string? lastFailureReason = null,
        string? emergencyStatus = null,
        long totalEventCount = 0,
        string? startRejectionReason = null,
        IReadOnlyList<RuntimeEventDto>? recentEvents = null)
    {
        SchedulerMetrics cycles = scheduler ?? Scheduler();
        return new RuntimeStatusDto(
            // Named, for the same reason the production mapper is: this record has runs of
            // same-typed neighbours where a transposition compiles and passes.
            State: state,
            SessionId: sessionId,
            StartTimestamp: sessionId.HasValue ? DateTimeOffset.UtcNow.AddMinutes(-3) : null,
            CurrentProfile: currentProfile,
            CapturedOriginalPerformanceState: sessionId.HasValue ? MachineState() : null,
            CurrentEffectiveFanTargetRpm: effectiveFanTargetRpm,
            LatestAuthoritativeTelemetry: telemetry,
            TelemetryHealth: health,
            Scheduler: cycles,
            SchedulerHealth: schedulerHealth ?? SchedulerHealth(cycles),
            RuntimeBuild: Build,
            LastRazerWatchdogState: watchdog,
            LastRazerWatchdogObservedAt: watchdog is null ? null : DateTimeOffset.UtcNow,
            LastFailureReason: lastFailureReason,
            LastStartRejectionReason: startRejectionReason,
            EmergencyStatus: emergencyStatus,
            LastTelemetryAcquisitionDuration: TimeSpan.FromMilliseconds(38),
            TelemetryAcquisition: DurationStatistics.Empty,
            ActuatorDuration: DurationStatistics.Empty,
            CpuAcquisition: DurationStatistics.Empty,
            GpuAcquisition: DurationStatistics.Empty,
            WatchdogCoalescedCount: 0,
            TotalEventCount: totalEventCount,
            RetainedThermalDecisionCount: 0,
            RetainedThermalTraceCount: 0,
            RecentEvents: recentEvents ?? [])
        {
            CpuLimits = CpuLimits,
            GpuLimits = state == "Running" ? GpuLimits : null,
            PerformanceChange = state == "Running" ? ChangeAllowed : null,
            StopWouldHandOver = state == "Running" || currentProfile == "Fan/Fixed"
        };
    }

    public static RuntimeEventDto Event(
        string kind,
        long sequence,
        string message,
        DateTimeOffset? timestamp = null) => new(
        kind,
        sequence,
        timestamp ?? DateTimeOffset.UtcNow,
        message);

    /// <summary>What the service decides at the temperatures of the samples.</summary>
    public static ThermalDecisionDto Decision(
        int? cpuTarget = 3400,
        int? gpuTarget = 3300,
        int? requested = 3400,
        int effective = 3400,
        string? source = "Cpu",
        string reason = "Requested target is unchanged; fan write coalesced.",
        DateTimeOffset? timestamp = null) => new(
        1,
        timestamp ?? DateTimeOffset.UtcNow,
        requested is null
            ? new TelemetryHealthDto("Warning", reason, false)
            : HealthyTelemetry,
        cpuTarget,
        gpuTarget,
        requested,
        effective,
        source,
        ShouldWrite: false,
        EmergencyAuto: false,
        reason);

    public static RuntimeDoctorReportDto Doctor(
        bool thermalOwnershipReady = true,
        IReadOnlyList<string>? reasons = null,
        bool gpuThermalLimitsKnown = true)
    {
        return new RuntimeDoctorReportDto(
            new RuntimeTelemetryCapabilitiesDto(
                true,
                true,
                new RuntimeGpuIdentityDto(
                    "NVIDIA GeForce RTX 4090 Laptop GPU",
                    "GPU-00000000-0000-0000-0000-000000000000",
                    "00000000:01:00.0"),
                true,
                true,
                "0.9.6.0",
                true,
                true,
                true,
                true,
                false,
                [],
                []),
            new RuntimePawnIoProvenanceDto(
                true,
                "1.2.0",
                @"C:\Windows\System32\drivers\PawnIO.sys",
                "Running",
                "1.2.0.0",
                "Valid",
                "Microsoft Windows Hardware Compatibility Publisher",
                "Namazso",
                "DigiCert Timestamp",
                "WindowsTrustedSigner",
                "0000000000000000000000000000000000000000000000000000000000000000",
                true,
                []),
            true,
            true,
            true,
            true,
            true,
            gpuThermalLimitsKnown,
            gpuThermalLimitsKnown
                ? "max operating 87 C, hardware slowdown 89 C, hardware shutdown 92 C"
                : "GPU thermal limits could not be established.",
            thermalOwnershipReady,
            reasons ?? [],
            DateTimeOffset.UtcNow)
        {
            GpuLimits = gpuThermalLimitsKnown ? GpuLimits : null
        };
    }

    /// <summary>
    /// Reports that keep Dynamic from starting, with the reasons as the service words them
    /// (ThermalOwnershipQualifier): no PawnIO, a PawnIO that is not trusted, no heat limits, too warm.
    /// </summary>
    public static IReadOnlyList<RuntimeDoctorReportDto> DoctorsNotReady =>
        [DoctorWithoutPawnIo, DoctorWithUntrustedPawnIo, DoctorWithoutLimits, DoctorTooWarm];

    public static RuntimeDoctorReportDto DoctorWithoutPawnIo => WithoutCpuTemperature(
        _ => new RuntimePawnIoProvenanceDto(
            false,
            "unavailable",
            "unavailable",
            "unavailable",
            "unavailable",
            "Unavailable",
            "unavailable",
            "unavailable",
            "unavailable",
            "Unavailable",
            "unavailable",
            false,
            []));

    public static RuntimeDoctorReportDto DoctorWithUntrustedPawnIo => WithoutCpuTemperature(
        pawnIo => pawnIo with
        {
            AuthenticodeStatus = "Invalid",
            WindowsTrustedSignerSubject = "unavailable",
            IsSafeForThermalOwnership = false,
            Diagnostics =
            [
                "PawnIO Authenticode validation did not succeed; authoritative CPU telemetry is " +
                    "disabled for thermal ownership."
            ]
        });

    public static RuntimeDoctorReportDto DoctorWithoutLimits => Doctor(
        thermalOwnershipReady: false,
        [
            "GPU thermal limits could not be established, so no GPU safety thresholds exist: NVML " +
                "reported no thresholds that qualify."
        ],
        gpuThermalLimitsKnown: false);

    public static RuntimeDoctorReportDto DoctorTooWarm => Doctor(
        thermalOwnershipReady: false,
        ["CPU Package temperature reached 92.3 C.", "GPU core temperature reached 88.4 C."]) with
    {
        CpuPackageTemperatureHealthy = false,
        GpuTemperatureHealthy = false
    };

    /// <summary>Only one chip, and only just: warm from use, with everything readable.</summary>
    public static RuntimeDoctorReportDto DoctorJustWarm => Doctor(
        thermalOwnershipReady: false,
        ["CPU Package temperature reached 90.4 C."]) with
    {
        CpuPackageTemperatureHealthy = false
    };

    /// <summary>The service does not open the CPU's sensors without a PawnIO that it trusts.</summary>
    private static RuntimeDoctorReportDto WithoutCpuTemperature(
        Func<RuntimePawnIoProvenanceDto, RuntimePawnIoProvenanceDto> pawnIo)
    {
        RuntimeDoctorReportDto report = Doctor(
            thermalOwnershipReady: false,
            [
                "PawnIO/CPU provider provenance policy did not pass.",
                "CPU Package temperature is unavailable: no sample."
            ]);
        return report with
        {
            Capabilities = report.Capabilities! with
            {
                PawnIoAvailable = false,
                CpuPackageTemperatureAvailable = false,
                CpuPackagePowerAvailable = false
            },
            PawnIoProvenance = pawnIo(report.PawnIoProvenance!),
            CpuProviderProvenanceSafe = false,
            CpuPackageTemperatureHealthy = false
        };
    }

    public static StoredThermalCurveDocument DefaultCurve() => new(
        1,
        "default",
        [
            new StoredThermalCurvePoint(50, 3000),
            new StoredThermalCurvePoint(60, 3300),
            new StoredThermalCurvePoint(70, 3800),
            new StoredThermalCurvePoint(80, 4400),
            new StoredThermalCurvePoint(88, 5000)
        ],
        [
            new StoredThermalCurvePoint(45, 3000),
            new StoredThermalCurvePoint(55, 3300),
            new StoredThermalCurvePoint(65, 3800),
            new StoredThermalCurvePoint(72, 4400),
            new StoredThermalCurvePoint(78, 5000)
        ]);
}
