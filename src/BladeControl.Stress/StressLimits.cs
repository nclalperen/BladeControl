using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>What the load does at which temperature of one chip.</summary>
/// <param name="StartBelow">A test only starts below it.</param>
/// <param name="ClimbBelow">The load only grows below it.</param>
/// <param name="EaseFrom">From here on it goes down with every new reading.</param>
/// <param name="StopFrom">Here a single reading ends the test.</param>
internal sealed record ChipLimits(
    double StartBelow,
    double ClimbBelow,
    double EaseFrom,
    double StopFrom);

/// <summary>The limits of both chips.</summary>
/// <remarks>
/// Only distances stand here. The temperatures they are measured from come from the service, so
/// they follow the performance mode and Fixed, whose full fans begin a little earlier.
/// </remarks>
internal sealed record StressLimits(ChipLimits Cpu, ChipLimits Gpu)
{
    private const double CpuStartBelow = 80;
    private const double GpuStartBelow = 70;

    private const double ClimbsBelowFullFans = 5;
    private const double EasesBelowFullFans = 2;
    private const double StopsBelowHandover = 2;

    /// <summary>
    /// Those of Silent, the lowest the graphics card has. They count while its own are not known.
    /// </summary>
    internal static HandoverLimits LowestGpu { get; } = new(75, 77, 79);

    internal static HandoverLimits LowestGpuInFixed { get; } = new(72, 77, 79);

    internal static StressLimits From(HandoverLimits cpu, HandoverLimits? gpu, bool isFixed) => new(
        From(cpu, CpuStartBelow),
        From(gpu ?? (isFixed ? LowestGpuInFixed : LowestGpu), GpuStartBelow));

    private static ChipLimits From(HandoverLimits limits, double startBelow)
    {
        double climbBelow = limits.FullFans - ClimbsBelowFullFans;
        return new ChipLimits(
            Math.Min(startBelow, climbBelow),
            climbBelow,
            limits.FullFans - EasesBelowFullFans,
            limits.HandsOverIfItStays - StopsBelowHandover);
    }
}
