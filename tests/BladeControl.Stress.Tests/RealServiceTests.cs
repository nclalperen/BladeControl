using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>What the guard gets from the service as it really is, not as a test thinks it is.</summary>
[TestClass]
public sealed class RealServiceTests
{
    private const string Firmware = "Firmware";
    private const string Dynamic = "Dynamic";
    private const string Fixed = "Fixed";

    [DataTestMethod]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task TheStatusBringsEverythingWhileDynamicOrFixedRuns(string cooling)
    {
        await using var world = new RealServiceWorld(cooling);
        var watch = new ServiceWatch();

        Assert.IsTrue(watch.Take(await Ask(world), TimeSpan.Zero));

        Assert.AreEqual(cooling, watch.Cooling.ToString());
        Assert.AreEqual(61d, watch.CpuCelsius);
        Assert.AreEqual(51d, watch.GpuCelsius);
        Assert.AreEqual(TimeSpan.FromSeconds(0.4), watch.ReadingTook);
        Assert.AreEqual(Answers.CpuLimits, watch.Last!.Status.CpuLimits);
        Assert.AreEqual(
            cooling == Fixed ? Answers.BalancedInFixed : Answers.Balanced,
            watch.Last.Status.GpuLimits);

        // The same reading until the next control cycle.
        Assert.IsFalse(watch.Take(await Ask(world), TimeSpan.Zero));
        world.Sensors.CpuCelsius = 64;
        world.Pass(BladeRuntime.DefaultControlPeriod);
        Assert.IsTrue(watch.Take(await Ask(world), TimeSpan.Zero));
        Assert.AreEqual(64d, watch.CpuCelsius);
    }

    [TestMethod]
    public async Task InFirmwareTheReadingIsTakenWhenItIsAskedFor()
    {
        await using var world = new RealServiceWorld(Firmware);
        var watch = new ServiceWatch();

        Assert.IsTrue(watch.Take(await Ask(world), TimeSpan.Zero));

        Assert.AreEqual(CoolingKind.Firmware, watch.Cooling);
        Assert.AreEqual(61d, watch.CpuCelsius);
        Assert.AreEqual(51d, watch.GpuCelsius);
        Assert.AreEqual(TimeSpan.FromSeconds(0.4), watch.ReadingTook);
        Assert.AreEqual(Answers.CpuLimits, watch.Last!.Status.CpuLimits);
        Assert.IsNull(watch.Last.Status.GpuLimits);
        Assert.AreEqual(
            Answers.Balanced,
            await world.Service.AskGpuLimitsAsync(CancellationToken.None));

        // The service gives the same reading for a while.
        world.Sensors.ReadingTakes = TimeSpan.FromSeconds(1.6);
        world.Pass(TimeSpan.FromSeconds(0.25));
        Assert.IsFalse(watch.Take(await Ask(world), TimeSpan.Zero));
        world.Pass(BladeRuntime.MonitoringSampleReuseWindow);
        Assert.IsTrue(watch.Take(await Ask(world), TimeSpan.Zero));
        Assert.AreEqual(TimeSpan.FromSeconds(1.6), watch.ReadingTook);
    }

    [DataTestMethod]
    [DataRow(Firmware)]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task ALookNamesTheModeAndInCustomTheLevels(string cooling)
    {
        await using var world = new RealServiceWorld(cooling);
        Assert.AreEqual(Answers.BalancedMode, await Look(world));

        world.Hardware.Mode = RazerPerformanceMode.Custom;
        world.Hardware.CpuLevel = RazerCpuPerformanceLevel.Boost;
        PerformanceInForce? boost = await Look(world);

        Assert.AreEqual(new PerformanceInForce("Custom", "Boost", "High"), boost);
        Assert.IsTrue(boost!.IsCpuBoost);
    }

    [DataTestMethod]
    [DataRow(Firmware)]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task AWholeTestRunsOnTheRealAnswers(string cooling)
    {
        await using var world = new RealServiceWorld(cooling);
        int looksBefore = world.Hardware.Looks;

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.TimeOver, end.Reason, end.Detail);
        Assert.IsTrue(end.HighestStrength > 0);
        Assert.AreEqual(61d, end.CpuHighest);
        Assert.AreEqual(51d, end.GpuHighest);

        // One before the load, and then one every five seconds or a little later.
        int looks = world.Hardware.Looks - looksBefore;
        Assert.IsTrue(looks is >= 9 and <= 13, $"{looks} looks");
        Assert.AreEqual(cooling != Firmware, world.HasALoop);
    }

    /// <summary>The number that ends the test is the service's, in each of its ways.</summary>
    [DataTestMethod]
    [DataRow(Firmware)]
    [DataRow(Dynamic)]
    [DataRow(Fixed)]
    public async Task HeatEndsTheTestAtTheServicesLimit(string cooling)
    {
        await using var below = new RealServiceWorld(cooling);
        below.At(20, () => below.Sensors.GpuCelsius = 86.9);
        Assert.AreEqual(StressEndReason.TimeOver, below.RunToTheEnd().Reason);

        await using var at = new RealServiceWorld(cooling);
        at.At(20, () => at.Sensors.GpuCelsius = 87);
        StressEnded end = at.RunToTheEnd();
        Assert.AreEqual(StressEndReason.GpuHeat, end.Reason);
        Assert.AreEqual(87d, end.LimitCelsius);
        Assert.AreEqual(cooling != Firmware, at.HasALoop, "The test ends before Dynamic or Fixed.");
    }

    /// <summary>
    /// The service follows a change from outside and goes on, and the CPU level it does not even
    /// notice. So the guard has to look for itself.
    /// </summary>
    [DataTestMethod]
    [DataRow(Firmware, false)]
    [DataRow(Firmware, true)]
    [DataRow(Dynamic, false)]
    [DataRow(Dynamic, true)]
    [DataRow(Fixed, false)]
    [DataRow(Fixed, true)]
    public async Task AChangeFromOutsideEndsTheTestAndNotTheService(string cooling, bool toCpuBoost)
    {
        await using var world = new RealServiceWorld(
            cooling,
            hardware => hardware.Mode = toCpuBoost
                ? RazerPerformanceMode.Custom
                : RazerPerformanceMode.Balanced);
        world.At(20, () =>
        {
            if (toCpuBoost)
            {
                world.Hardware.CpuLevel = RazerCpuPerformanceLevel.Boost;
            }
            else
            {
                world.Hardware.Mode = RazerPerformanceMode.Silent;
            }
        });

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.ModeChanged, end.Reason, end.Detail);
        Assert.IsTrue(end.Ran < TimeSpan.FromSeconds(30), $"{end.Ran}");
        for (int cycle = 0; cycle < 24; cycle++)
        {
            world.Pass(BladeRuntime.DefaultControlPeriod);
        }

        Assert.AreEqual(cooling != Firmware, world.HasALoop);
        Assert.AreEqual(0, world.Runtime.GetStatus().PerformanceApplyCount);
    }

    private static Task<ServiceAnswer> Ask(RealServiceWorld world) =>
        world.Service.AskAsync(CancellationToken.None);

    private static Task<PerformanceInForce?> Look(RealServiceWorld world) =>
        world.Service.LookAtPerformanceAsync(CancellationToken.None);
}
