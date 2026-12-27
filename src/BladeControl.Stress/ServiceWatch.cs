using BladeControl.Runtime;
using BladeControl.Telemetry;

namespace BladeControl.Stress;

/// <summary>Who has the fans, as far as the service says.</summary>
internal enum CoolingKind
{
    /// <summary>The laptop. The service reads no temperatures by itself then.</summary>
    Firmware,
    Dynamic,

    /// <summary>A Fixed whose temperatures are watched.</summary>
    Fixed,

    /// <summary>A Fixed may be on, and nobody watches it.</summary>
    Unwatched,
    Starting,
    Stopping,
    Emergency,
    Fault,

    /// <summary>A word of the service that this version does not know.</summary>
    Unknown
}

/// <summary>Remembers what the service said last, and when.</summary>
/// <remarks>All times are those of the guard's own running clock.</remarks>
internal sealed class ServiceWatch
{
    private (DateTimeOffset Cpu, DateTimeOffset Gpu)? _newest;
    private long _applyCountBeforeTheLook;

    internal ServiceAnswer? Last { get; private set; }

    internal TimeSpan? LastAnswerAt { get; private set; }

    /// <summary>When the last new reading arrived that has both temperatures.</summary>
    internal TimeSpan? LastReadingAt { get; private set; }

    /// <summary>How many different readings with both temperatures came so far.</summary>
    internal int Readings { get; private set; }

    /// <summary>
    /// The last that was read, or null when it never was, and after a change through BladeControl
    /// until it is read anew.
    /// </summary>
    internal PerformanceInForce? Performance { get; private set; }

    /// <summary>
    /// Whether an answer since then has shown that nothing was changed through BladeControl while
    /// it was read. Then it belongs together with <see cref="Last"/>.
    /// </summary>
    internal bool PerformanceIsConfirmed { get; private set; }

    /// <summary>Of the last answer, or null when it is missing or impossible there.</summary>
    internal double? CpuCelsius { get; private set; }

    /// <inheritdoc cref="CpuCelsius"/>
    internal double? GpuCelsius { get; private set; }

    internal TimeSpan ReadingTook { get; private set; }

    internal bool HasBothTemperatures => CpuCelsius is not null && GpuCelsius is not null;

    internal CoolingKind Cooling => Last is null ? CoolingKind.Unknown : CoolingOf(Last.Status);

    /// <summary>Takes in a good answer and says whether it brought a new reading.</summary>
    internal bool Take(ServiceAnswer answer, TimeSpan now)
    {
        Last = answer;
        LastAnswerAt = now;
        PerformanceIsConfirmed = Performance is not null &&
            answer.Status.PerformanceApplyCount == _applyCountBeforeTheLook;
        if (!PerformanceIsConfirmed)
        {
            Performance = null;
        }

        TelemetryMetricDto<double>? cpu = answer.Reading?.Sample.CpuPackageTemperatureCelsius;
        TelemetryMetricDto<double>? gpu = answer.Reading?.Sample.GpuTemperatureCelsius;
        CpuCelsius = ValueOf(cpu);
        GpuCelsius = ValueOf(gpu);
        if (!HasBothTemperatures)
        {
            return false;
        }

        // Only a reading in which both were read anew says anything about both. The times are
        // only compared with each other: the computer's clock may be set back.
        (DateTimeOffset Cpu, DateTimeOffset Gpu) read = (cpu!.Timestamp!.Value, gpu!.Timestamp!.Value);
        if (_newest is { } newest && (read.Cpu == newest.Cpu || read.Gpu == newest.Gpu))
        {
            return false;
        }

        _newest = read;
        LastReadingAt = now;
        ReadingTook = answer.Reading!.Took;
        Readings++;
        return true;
    }

    /// <summary>Takes in what a look has read. There has been an answer before it.</summary>
    internal void TakePerformance(PerformanceInForce performance)
    {
        Performance = performance;
        PerformanceIsConfirmed = false;
        _applyCountBeforeTheLook = Last!.Status.PerformanceApplyCount;
    }

    /// <summary>A temperature that a chip can have, or null for anything else.</summary>
    internal static double? Plausible(double? celsius) =>
        celsius is > TelemetryHealthEvaluator.MinimumPlausibleTemperatureCelsius and
            < TelemetryHealthEvaluator.MaximumPlausibleTemperatureCelsius
            ? celsius
            : null;

    internal static CoolingKind CoolingOf(RuntimeStatusDto status) => status.State switch
    {
        nameof(RuntimeState.Stopped) when status.FixedProtection?.IsWatching == true =>
            CoolingKind.Fixed,
        nameof(RuntimeState.Stopped) when status.StopWouldHandOver => CoolingKind.Unwatched,
        nameof(RuntimeState.Stopped) => CoolingKind.Firmware,
        nameof(RuntimeState.Running) => CoolingKind.Dynamic,
        nameof(RuntimeState.Starting) => CoolingKind.Starting,
        nameof(RuntimeState.Stopping) => CoolingKind.Stopping,
        nameof(RuntimeState.EmergencyHandoff) => CoolingKind.Emergency,
        nameof(RuntimeState.Faulted) => CoolingKind.Fault,
        _ => CoolingKind.Unknown
    };

    private static double? ValueOf(TelemetryMetricDto<double>? metric) =>
        metric is { IsSupported: true, IsValid: true, HasValue: true, Timestamp: not null }
            ? Plausible(metric.Value)
            : null;
}
