using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>Which temperatures count in which mode. The numbers are those that were agreed.</summary>
[TestClass]
public sealed class StressLimitsTests
{
    [TestMethod]
    public void TheProcessorsAreTheSameInEveryMode() =>
        Assert.AreEqual(
            new ChipLimits(80, 85, 88, 93),
            StressLimits.From(Answers.CpuLimits, Answers.Silent, isFixed: true).Cpu);

    [TestMethod]
    public void TheGraphicsCardsFollowTheModeAndFixed()
    {
        AssertGpu(new ChipLimits(70, 82, 85, 87), Answers.Balanced, isFixed: false);
        AssertGpu(new ChipLimits(70, 79, 82, 87), Answers.BalancedInFixed, isFixed: true);
        AssertGpu(new ChipLimits(70, 70, 73, 75), Answers.Silent, isFixed: false);
        AssertGpu(new ChipLimits(67, 67, 70, 75), Answers.SilentInFixed, isFixed: true);
    }

    [TestMethod]
    public void WithoutTheGraphicsCardsLimitsTheLowestCount()
    {
        AssertGpu(new ChipLimits(70, 70, 73, 75), null, isFixed: false);
        AssertGpu(new ChipLimits(67, 67, 70, 75), null, isFixed: true);
    }

    private static void AssertGpu(ChipLimits expected, HandoverLimits? limits, bool isFixed) =>
        Assert.AreEqual(expected, StressLimits.From(Answers.CpuLimits, limits, isFixed).Gpu);
}
