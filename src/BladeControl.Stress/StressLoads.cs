using BladeControl.Stress.Cpu;

namespace BladeControl.Stress;

/// <summary>Makes the loads of a test.</summary>
internal interface IStressLoads
{
    /// <summary>
    /// Why this laptop can never have load on this part, or null when it can. It makes no load.
    /// </summary>
    /// <param name="part">The processor or the graphics card.</param>
    StressRefused? WhyNever(StressLoadKind part);

    /// <param name="part">The processor or the graphics card.</param>
    /// <param name="dryRun">Whether it has to be the load that makes none.</param>
    IStressLoad Create(StressLoadKind part, bool dryRun);

    /// <summary>A second look at the graphics card, for a test that puts load on it.</summary>
    IGpuThermometer? CreateGpuThermometer();
}

/// <summary>The real loads.</summary>
internal sealed class StressLoads : IStressLoads
{
    public StressRefused? WhyNever(StressLoadKind part)
    {
        if (part == StressLoadKind.Cpu)
        {
            using var load = new CpuStressLoad();
            return load.WhyNotPossible() is { } whyNot
                ? new StressRefused(StressRefusal.NoSuitableProcessor, whyNot)
                : null;
        }

        if (GraphicsJoin.WhyNoCard() is { } noCard)
        {
            return new StressRefused(StressRefusal.NoSuitableGraphicsCard, noCard);
        }

        return GraphicsJoin.IsRescueOff() != false
            ? new StressRefused(StressRefusal.GraphicsRescueOff)
            : null;
    }

    public IStressLoad Create(StressLoadKind part, bool dryRun)
    {
        if (dryRun)
        {
            return new PretendLoad(TimeProvider.System);
        }

        return part == StressLoadKind.Cpu ? new CpuStressLoad() : GraphicsJoin.CreateLoad();
    }

    public IGpuThermometer? CreateGpuThermometer() => GraphicsJoin.CreateThermometer();
}
