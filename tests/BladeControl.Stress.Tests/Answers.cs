using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>Answers of the service, as it would give them.</summary>
internal static class Answers
{
    internal static readonly HandoverLimits CpuLimits = new(90, 95, null, 100);
    internal static readonly HandoverLimits Balanced = new(87, 89, 91);
    internal static readonly HandoverLimits BalancedInFixed = new(84, 89, 91);
    internal static readonly HandoverLimits Silent = new(75, 77, 79);
    internal static readonly HandoverLimits SilentInFixed = new(72, 77, 79);

    internal static readonly PerformanceInForce BalancedMode = new("Balanced", "", "");

    private static readonly DateTimeOffset Midnight = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid Session = new("0f6f7a53-5b0c-4d5c-9a39-3a1d0f9d2b11");

    /// <summary>Dynamic runs in Balanced.</summary>
    internal static RuntimeStatusDto Dynamic { get; } = Status("Running") with
    {
        SessionId = Session,
        CurrentProfile = "Thermal/default",
        GpuLimits = Balanced
    };

    /// <summary>A watched Fixed is on in Balanced.</summary>
    internal static RuntimeStatusDto Fixed { get; } = Status("Stopped") with
    {
        CurrentProfile = "Fan/Fixed",
        GpuLimits = BalancedInFixed,
        StopWouldHandOver = true,
        FixedProtection = new FixedProtection(IsWatching: true, 3500, 3500)
    };

    /// <summary>The laptop has the fans.</summary>
    internal static RuntimeStatusDto Firmware { get; } = Status("Stopped");

    internal static RuntimeStatusDto Status(string state) => new(
        State: state,
        SessionId: null,
        StartTimestamp: null,
        CurrentProfile: null,
        CapturedOriginalPerformanceState: null,
        CurrentEffectiveFanTargetRpm: null,
        LatestAuthoritativeTelemetry: null,
        TelemetryHealth: null,
        Scheduler: SchedulerMetrics.Idle(TimeSpan.FromMilliseconds(500)),
        SchedulerHealth: "Healthy",
        RuntimeBuild: null,
        LastRazerWatchdogState: null,
        LastRazerWatchdogObservedAt: null,
        LastFailureReason: null,
        LastStartRejectionReason: null,
        EmergencyStatus: null,
        LastTelemetryAcquisitionDuration: TimeSpan.FromSeconds(0.4),
        TelemetryAcquisition: null,
        ActuatorDuration: null,
        CpuAcquisition: null,
        GpuAcquisition: null,
        WatchdogCoalescedCount: 0,
        TotalEventCount: 100,
        RetainedThermalDecisionCount: 0,
        RetainedThermalTraceCount: 0,
        RecentEvents: [])
    {
        PerformanceApplyCount = 3,
        CpuLimits = CpuLimits,
        FixedProtection = new FixedProtection(IsWatching: false)
    };

    /// <param name="at">When both temperatures were read, in seconds.</param>
    internal static ThermalTelemetrySampleDto Sample(double? cpu, double? gpu, double at) => new(
        Midnight.AddSeconds(at),
        Metric(cpu, at),
        Metric(gpu, at),
        Metric(null, at),
        Metric(null, at),
        Metric(null, at),
        Metric(null, at),
        Metric(null, at),
        Metric(null, at),
        Metric(null, at),
        Metric(null, at),
        Metric(null, at),
        Bytes,
        Bytes,
        []);

    internal static ServiceReading Reading(
        double? cpu,
        double? gpu,
        double at,
        double took = 0.4) =>
        new(Sample(cpu, gpu, at), TimeSpan.FromSeconds(took));

    internal static TelemetryMetricDto<double> Metric(double? value, double at) => new(
        value,
        value is null ? null : Midnight.AddSeconds(at),
        "Test",
        "Test",
        "Authoritative",
        IsSupported: true,
        IsValid: value is not null,
        HasValue: value is not null,
        Diagnostic: null);

    private static TelemetryMetricDto<ulong> Bytes { get; } = new(
        null, null, "Test", "Test", "Authoritative", true, false, false, null);
}
