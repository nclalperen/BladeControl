using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>Decides from the service's answers whether a test may start.</summary>
internal sealed class StartCheck
{
    /// <summary>For so long the service may leave the first answer open.</summary>
    internal static readonly TimeSpan FirstAnswerWithin = TimeSpan.FromSeconds(2);

    /// <summary>By then everything has to be known.</summary>
    internal static readonly TimeSpan ReadyWithin = TimeSpan.FromSeconds(4);

    /// <summary>Two different ones show that the readings go on.</summary>
    internal const int ReadingsNeeded = 2;

    private readonly StressRequest _request;
    private readonly ServiceWatch _watch;

    internal StartCheck(StressRequest request, ServiceWatch watch)
    {
        _request = request;
        _watch = watch;
    }

    /// <summary>Whether everything is known that a test needs, and nothing speaks against it.</summary>
    internal bool IsReady(double? gpuOwnReading, HandoverLimits? gpuLimits, bool waitsForGpuLimits) =>
        !waitsForGpuLimits &&
        _watch.HasBothTemperatures &&
        _watch.Readings >= ReadingsNeeded &&
        _watch.Performance is not null &&
        Refuse(TimeSpan.Zero, gpuOwnReading, gpuLimits, waitsForGpuLimits) is null;

    /// <param name="now">The time since the order.</param>
    /// <param name="gpuOwnReading">What the guard's own thermometer says, or null.</param>
    /// <param name="gpuLimits">What the service said when asked for them, or null.</param>
    /// <param name="waitsForGpuLimits">Whether that question is still to be answered.</param>
    internal StressRefused? Refuse(
        TimeSpan now,
        double? gpuOwnReading,
        HandoverLimits? gpuLimits,
        bool waitsForGpuLimits)
    {
        if (_watch.Last?.Status is not { } status)
        {
            return now >= FirstAnswerWithin ? new(StressRefusal.ServiceMissing) : null;
        }

        CoolingKind cooling = _watch.Cooling;
        StressRefusal? atOnce = cooling switch
        {
            // First, because an old service leaves out what the kind of cooling is told by.
            _ when status.CpuLimits is null || status.FixedProtection is null =>
                StressRefusal.ServiceTooOld,
            CoolingKind.Emergency => StressRefusal.Emergency,
            CoolingKind.Fault => StressRefusal.Fault,
            CoolingKind.Starting or CoolingKind.Stopping => StressRefusal.Busy,
            CoolingKind.Unwatched => StressRefusal.FixedUnwatched,
            CoolingKind.Unknown => StressRefusal.ServiceTooOld,
            _ when _request.IncludesCpu && _watch.Performance?.IsCpuBoost == true =>
                StressRefusal.CpuBoost,
            _ => null
        };
        if (atOnce is { } reason)
        {
            return new StressRefused(reason);
        }

        // Too warm is only said with two readings: a single one can be an old one.
        if (!waitsForGpuLimits &&
            _watch.Readings >= ReadingsNeeded &&
            _watch.CpuCelsius is { } cpu &&
            _watch.GpuCelsius is { } gpu)
        {
            var limits = StressLimits.From(
                status.CpuLimits!,
                status.GpuLimits ?? gpuLimits,
                cooling == CoolingKind.Fixed);
            if (cpu >= limits.Cpu.StartBelow)
            {
                return TooWarm(StressRefusal.CpuTooWarm, cpu, limits.Cpu);
            }

            double warmest = Math.Max(gpu, gpuOwnReading ?? gpu);
            if (warmest >= limits.Gpu.StartBelow)
            {
                return TooWarm(StressRefusal.GpuTooWarm, warmest, limits.Gpu);
            }
        }

        if (now < ReadyWithin)
        {
            return null;
        }

        return _watch.HasBothTemperatures && _watch.Performance is null
            ? new StressRefused(StressRefusal.ServiceMissing, "The performance mode could not be read.")
            : new StressRefused(StressRefusal.NoReadings);
    }

    private static StressRefused TooWarm(StressRefusal reason, double celsius, ChipLimits limits) =>
        new(reason, FormattableString.Invariant(
            $"{celsius:0.#} °C, a test starts below {limits.StartBelow:0.#} °C."));
}
