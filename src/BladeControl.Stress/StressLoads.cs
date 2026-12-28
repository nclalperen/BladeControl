using BladeControl.Stress.Cpu;
using BladeControl.Stress.Gpu;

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
internal sealed class StressLoads(IGraphicsPart graphics) : IStressLoads
{
    /// <summary>Only a test of what lies behind it says something else.</summary>
    internal bool GraphicsLoadIsOff { get; init; } = GraphicsLoadSwitch.IsOff;

    public StressRefused? WhyNever(StressLoadKind part)
    {
        if (part == StressLoadKind.Cpu)
        {
            using var load = new CpuStressLoad();
            return load.WhyNotPossible() is { } whyNot
                ? new StressRefused(StressRefusal.NoSuitableProcessor, whyNot)
                : null;
        }

        // Before the rescue and the card: neither matters for a load that does not exist, and nobody
        // shall change a setting of Windows for it.
        if (GraphicsLoadIsOff)
        {
            return new StressRefused(StressRefusal.GraphicsLoadOff);
        }

        // Next, and without a look at the card. What is not known counts like off.
        if (graphics.Rescue != GraphicsRescueState.On)
        {
            return new StressRefused(
                StressRefusal.GraphicsRescueOff, WindowsGraphicsRescue.Describe(graphics.Rescue));
        }

        return graphics.WhyNoCard() is { } noCard
            ? new StressRefused(StressRefusal.NoSuitableGraphicsCard, noCard)
            : null;
    }

    public IStressLoad Create(StressLoadKind part, bool dryRun)
    {
        if (dryRun)
        {
            return new PretendLoad(TimeProvider.System);
        }

        return part == StressLoadKind.Cpu ? new CpuStressLoad() : graphics.CreateLoad();
    }

    public IGpuThermometer? CreateGpuThermometer() => graphics.CreateThermometer();
}
