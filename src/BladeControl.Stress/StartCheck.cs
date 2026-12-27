using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>Decides from the service's answers whether a test may start.</summary>
internal sealed class StartCheck
{
    /// <summary>For so long the service may leave the first question open.</summary>
    internal static readonly TimeSpan FirstAnswerWithin = TimeSpan.FromSeconds(2);

    /// <summary>
    /// So long after the order the owner has its answer at the latest. While the laptop has the
    /// fans, new readings come about two seconds apart.
    /// </summary>
    internal static readonly TimeSpan ReadyWithin = TimeSpan.FromSeconds(8);

    /// <summary>Two different ones show that the readings go on.</summary>
    internal const int ReadingsNeeded = 2;

    private readonly StressRequest _request;
    private readonly ServiceWatch _watch;
    private readonly TimeSpan _askedSince;

    /// <param name="request">What was asked for.</param>
    /// <param name="watch">What the service said so far.</param>
    /// <param name="askedSince">When the service was first asked, counted from the order.</param>
    internal StartCheck(StressRequest request, ServiceWatch watch, TimeSpan askedSince)
    {
        _request = request;
        _watch = watch;
        _askedSince = askedSince;
    }

    /// <summary>Whether everything is known that a test needs, and nothing speaks against it.</summary>
    internal bool IsReady(double? gpuOwnReading, HandoverLimits? gpuLimits, bool waitsForGpuLimits) =>
        !waitsForGpuLimits &&
        _watch.HasBothTemperatures &&
        _watch.Readings >= ReadingsNeeded &&
        _watch.PerformanceIsConfirmed &&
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
            return now - _askedSince >= FirstAnswerWithin
                ? new(StressRefusal.ServiceMissing)
                : null;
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

            double warmest = Math.Max(gpu, ServiceWatch.Plausible(gpuOwnReading) ?? gpu);
            if (warmest >= limits.Gpu.StartBelow)
            {
                return TooWarm(StressRefusal.GpuTooWarm, warmest, limits.Gpu);
            }
        }

        // The next look would come too late.
        if (now + StressGuard.BetweenLooks <= ReadyWithin)
        {
            return null;
        }

        return _watch.HasBothTemperatures && !_watch.PerformanceIsConfirmed
            ? new StressRefused(StressRefusal.ServiceMissing, ServiceQuestions.ModeNotRead)
            : new StressRefused(StressRefusal.NoReadings);
    }

    private static StressRefused TooWarm(StressRefusal reason, double celsius, ChipLimits limits) =>
        new(reason, Celsius: celsius, BelowCelsius: limits.StartBelow);
}
