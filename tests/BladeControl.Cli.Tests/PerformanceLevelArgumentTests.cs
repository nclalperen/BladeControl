using BladeControl.Razer;

namespace BladeControl.Cli.Tests;

/// <summary>The command line accepts what the shared level policy lists, and nothing else.</summary>
[TestClass]
public sealed class PerformanceLevelArgumentTests
{
    [TestMethod]
    public void EveryAllowedPairIsAccepted()
    {
        foreach (RazerCpuPerformanceLevel cpu in PerformanceLevelPolicy.CpuLevels)
        {
            foreach (RazerGpuPerformanceLevel gpu in PerformanceLevelPolicy.GpuLevels)
            {
                Assert.IsTrue(
                    Parse(cpu.ToString().ToLowerInvariant(), gpu.ToString().ToUpperInvariant(), out var profile),
                    $"{cpu}/{gpu}");
                Assert.AreEqual(cpu, profile!.CpuLevel);
                Assert.AreEqual(gpu, profile.GpuLevel);
            }
        }
    }

    [DataTestMethod]
    [DataRow("overclock", "low")]
    [DataRow("low", "overclock")]
    [DataRow("turbo", "low")]
    public void AnythingElseIsRefused(string cpu, string gpu)
    {
        Assert.IsFalse(Parse(cpu, gpu, out PerformanceProfile? profile));
        Assert.IsNull(profile);
    }

    private static bool Parse(string cpu, string gpu, out PerformanceProfile? profile) =>
        Program.TryParsePerformanceProfile(
            ["custom", "--cpu", cpu, "--gpu", gpu],
            out profile,
            out _);
}
