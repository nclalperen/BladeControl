namespace BladeControl.Razer.Tests;

/// <summary>What must hold whichever levels are open.</summary>
/// <remarks>
/// Deliberately does not repeat the lists. Locking a level that fails on real hardware has to be
/// one edit, not one edit and a hunt through the tests.
/// </remarks>
[TestClass]
public sealed class PerformanceLevelPolicyTests
{
    [TestMethod]
    public void OverclockAndUnknownLevelsAreNeverAllowed()
    {
        Assert.IsFalse(PerformanceLevelPolicy.Allows(RazerCpuPerformanceLevel.Overclock));
        Assert.IsFalse(PerformanceLevelPolicy.Allows(new RazerCpuPerformanceLevel(0x05)));
        Assert.IsFalse(PerformanceLevelPolicy.Allows(new RazerGpuPerformanceLevel(0x03)));
    }

    /// <summary>The set exercised on the reference machine, which nothing should lock.</summary>
    [TestMethod]
    public void TheLevelsAlreadyInUseStayAllowed()
    {
        Assert.IsTrue(PerformanceLevelPolicy.Allows(RazerCpuPerformanceLevel.Low));
        Assert.IsTrue(PerformanceLevelPolicy.Allows(RazerCpuPerformanceLevel.Medium));
        Assert.IsTrue(PerformanceLevelPolicy.Allows(RazerGpuPerformanceLevel.Low));
    }

    [TestMethod]
    public void EveryAllowedLevelIsFoundByItsOwnName()
    {
        foreach (RazerCpuPerformanceLevel level in PerformanceLevelPolicy.CpuLevels)
        {
            Assert.IsTrue(PerformanceLevelPolicy.TryParseCpu(
                level.ToString(), StringComparison.Ordinal, out var parsed, out _));
            Assert.AreEqual(level, parsed);
        }

        foreach (RazerGpuPerformanceLevel level in PerformanceLevelPolicy.GpuLevels)
        {
            Assert.IsTrue(PerformanceLevelPolicy.TryParseGpu(
                level.ToString(), StringComparison.Ordinal, out var parsed, out _));
            Assert.AreEqual(level, parsed);
        }
    }

    [DataTestMethod]
    [DataRow("Overclock")]
    [DataRow("Turbo")]
    [DataRow("")]
    [DataRow(null)]
    public void ARefusedNameIsExplained(string? name)
    {
        Assert.IsFalse(PerformanceLevelPolicy.TryParseCpu(
            name, StringComparison.OrdinalIgnoreCase, out _, out string? cpu));
        Assert.IsFalse(PerformanceLevelPolicy.TryParseGpu(
            name, StringComparison.OrdinalIgnoreCase, out _, out string? gpu));
        StringAssert.Contains(cpu, "Low, Medium");
        StringAssert.Contains(gpu, "Use Low");
    }
}
