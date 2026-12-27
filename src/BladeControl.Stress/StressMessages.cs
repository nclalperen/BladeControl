namespace BladeControl.Stress;

/// <summary>What the user asked for.</summary>
public sealed record StressRequest
{
    public static readonly TimeSpan ShortestDuration = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan LongestDuration = TimeSpan.FromMinutes(15);

    public const int LowestStrength = 10;

    /// <param name="load">What to put load on.</param>
    /// <param name="duration">How long the test may last, its checks before the load included.</param>
    /// <param name="strength">The highest strength that may be reached.</param>
    /// <exception cref="ArgumentOutOfRangeException">A number no test may have.</exception>
    public StressRequest(StressLoadKind load, TimeSpan duration, int strength = 100)
    {
        if (!Enum.IsDefined(load))
        {
            throw new ArgumentOutOfRangeException(nameof(load));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(duration, ShortestDuration);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(duration, LongestDuration);
        ArgumentOutOfRangeException.ThrowIfLessThan(strength, LowestStrength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(strength, LoadPermission.FullStrength);
        Load = load;
        Duration = duration;
        Strength = strength;
    }

    public StressLoadKind Load { get; }

    public TimeSpan Duration { get; }

    public int Strength { get; }

    internal bool IncludesCpu => Load is StressLoadKind.Cpu or StressLoadKind.Both;

    internal bool IncludesGpu => Load is StressLoadKind.Gpu or StressLoadKind.Both;
}

/// <summary>How a running test stands.</summary>
/// <param name="Phase">What it is doing.</param>
/// <param name="Strength">From 0 to 100. With load on both, the higher of the two.</param>
/// <param name="CpuStrength">Null without load on the processor.</param>
/// <param name="GpuStrength">Null without load on the graphics card.</param>
/// <param name="WantedStrength">The highest strength that may be reached.</param>
/// <param name="SecondsLeft">Rounded up.</param>
/// <param name="HeldBackBy">Null unless something keeps the load down.</param>
/// <param name="CpuCelsius">The newest that was judged, or null when there was none.</param>
/// <param name="GpuCelsius">The same for the graphics card.</param>
public sealed record StressState(
    StressPhase Phase,
    int Strength,
    int? CpuStrength,
    int? GpuStrength,
    int WantedStrength,
    int SecondsLeft,
    StressHeldBackBy? HeldBackBy,
    double? CpuCelsius,
    double? GpuCelsius);

/// <summary>That a test does not start, and why.</summary>
/// <param name="Detail">For Diagnostics, never the main sentence. May be null.</param>
/// <param name="Celsius">
/// The reading, with <see cref="StressRefusal.CpuTooWarm"/> and
/// <see cref="StressRefusal.GpuTooWarm"/>. Otherwise null.
/// </param>
/// <param name="BelowCelsius">The number it has to be below, together with it.</param>
public sealed record StressRefused(
    StressRefusal Reason,
    string? Detail = null,
    double? Celsius = null,
    double? BelowCelsius = null);

/// <summary>How a test ended.</summary>
/// <param name="Reason">Why.</param>
/// <param name="Ran">From the order until the load was gone.</param>
/// <param name="HighestStrength">0 when it ended before there was any load.</param>
/// <param name="CpuHighest">The highest temperature during the test, or null without any.</param>
/// <param name="GpuHighest">The same for the graphics card.</param>
/// <param name="LimitCelsius">
/// The limit that was reached, with <see cref="StressEndReason.CpuHeat"/> and
/// <see cref="StressEndReason.GpuHeat"/>. The reading itself can be higher.
/// </param>
/// <param name="LoadGone">False only when the load did not confirm it.</param>
/// <param name="Detail">For Diagnostics, never the main sentence. May be null.</param>
public sealed record StressEnded(
    StressEndReason Reason,
    TimeSpan Ran,
    int HighestStrength,
    double? CpuHighest,
    double? GpuHighest,
    double? LimitCelsius,
    bool LoadGone,
    string? Detail = null);

/// <summary>What came of an order. One of the two is there.</summary>
public sealed record StressResult(StressRefused? Refused, StressEnded? Ended);
