using BladeControl.Telemetry;

namespace BladeControl.Thermal.Tests;

/// <summary>The combination used while it is not known which of two sets is in force.</summary>
[TestClass]
public sealed class StricterGpuLimitsTests
{
    [TestMethod]
    public void TheLowerSetWinsInEitherOrder()
    {
        GpuThermalLimits balanced = Limits(87, 89, 92);
        GpuThermalLimits silent = Limits(75, 77, 80);

        Assert.AreEqual(silent, GpuThermalLimits.Stricter(balanced, silent));
        Assert.AreEqual(silent, GpuThermalLimits.Stricter(silent, balanced));
    }

    [TestMethod]
    public void EachRungIsTakenSeparately()
    {
        GpuThermalLimits combined = GpuThermalLimits.Stricter(
            Limits(80, 89, 92),
            Limits(84, 86, 95));

        Assert.AreEqual(Limits(80, 86, 92), combined);
    }

    [TestMethod]
    public void TheLessEstablishedSourceIsReported()
    {
        const GpuThermalLimitSource Lesser =
            GpuThermalLimitSource.NvmlTemperatureLimitSpecifications;
        GpuThermalLimits validated = Limits(87, 89, 92);
        GpuThermalLimits derived = Limits(75, 77, 80, Lesser);

        Assert.AreEqual(Lesser, GpuThermalLimits.Stricter(validated, derived).Source);
        Assert.AreEqual(Lesser, GpuThermalLimits.Stricter(derived, validated).Source);
    }

    [TestMethod]
    public void TheStrictestKnownSetOfTheReferencePartIsSilents()
    {
        Assert.AreEqual(
            Limits(75, 77, 80),
            ValidatedGpuThermalSignatures.StrictestFor(
                ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName));
    }

    /// <summary>A null here would silently leave a session on its unconfirmed limits.</summary>
    [TestMethod]
    public void EveryValidatedPartHasAStrictestSet()
    {
        foreach (ValidatedGpuThermalSignature signature in ValidatedGpuThermalSignatures.All)
        {
            Assert.IsNotNull(
                ValidatedGpuThermalSignatures.StrictestFor(signature.DeviceName),
                signature.DeviceName);
        }
    }

    [TestMethod]
    public void AnUnknownPartHasNoStrictestSet() =>
        Assert.IsNull(ValidatedGpuThermalSignatures.StrictestFor("Some other GPU"));

    private static GpuThermalLimits Limits(
        double maximum,
        double slowdown,
        double shutdown,
        GpuThermalLimitSource source =
            GpuThermalLimitSource.NvmlTemperatureLimitSpecificationsOnValidatedSignature)
    {
        Assert.IsTrue(
            GpuThermalLimits.TryCreate(
                maximum,
                slowdown,
                shutdown,
                source,
                out GpuThermalLimits? limits,
                out string? rejection),
            rejection);
        return limits!;
    }
}
