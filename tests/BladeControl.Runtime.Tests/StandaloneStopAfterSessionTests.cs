using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Thermal;
using RuntimeRig = BladeControl.Runtime.Tests.RuntimeLifecycleTests.RuntimeRig;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// A stop returns the fans to firmware whoever took them last.
/// </summary>
/// <remarks>
/// The controller of a finished Dynamic session was never forgotten, and the stop path looked at
/// it first. A Fixed profile applied afterwards was therefore invisible to it: stopping the
/// service reported the old session's success and left both zones in Manual with nothing driving
/// them. An upgrade and an uninstall stop the service the same way.
/// </remarks>
[TestClass]
public sealed class StandaloneStopAfterSessionTests
{
    private static readonly FanControlProfile Fixed3000 =
        FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000));

    [TestMethod]
    public async Task FixedAfterAFinishedSessionIsReturnedToAutoOnDispose()
    {
        RuntimeRig rig = new();
        BladeRuntime runtime = rig.CreateRuntime();
        runtime.StartThermalControl();
        _ = await runtime.StopThermalControlAsync();
        Assert.IsTrue(runtime.ApplyFanProfile(Fixed3000).Succeeded);
        Assert.IsTrue(rig.Hardware.ModeState.IsOwnedManual, "Fixed holds the fans.");

        await runtime.DisposeAsync();

        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, rig.Hardware.ModeState.ToString());
    }

    [TestMethod]
    public async Task FixedAfterAFinishedSessionIsReturnedToAutoOnStop()
    {
        RuntimeRig rig = new();
        await using BladeRuntime runtime = rig.CreateRuntime();
        runtime.StartThermalControl();
        _ = await runtime.StopThermalControlAsync();
        _ = runtime.ApplyFanProfile(Fixed3000);

        ThermalSessionResult? result = await runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded);
        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, rig.Hardware.ModeState.ToString());
        Assert.AreEqual(RuntimeState.Stopped, runtime.State);
    }

    [TestMethod]
    public async Task FixedAfterARefusedStartIsReturnedToAutoOnDispose()
    {
        RuntimeRig rig = new();
        BladeRuntime runtime = rig.CreateRuntime();
        RefuseStart(rig, runtime);
        _ = runtime.ApplyFanProfile(Fixed3000);

        await runtime.DisposeAsync();

        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, rig.Hardware.ModeState.ToString());
    }

    /// <summary>
    /// A refused start took nothing, so a stop has nothing to undo. It used to run the refused
    /// controller's stop, find no state to compare, and announce a failed restoration.
    /// </summary>
    [TestMethod]
    public async Task StopAfterARefusedStartIsNotAFailure()
    {
        RuntimeRig rig = new();
        await using BladeRuntime runtime = rig.CreateRuntime();
        RefuseStart(rig, runtime);

        ThermalSessionResult? result = await runtime.StopThermalControlAsync();

        Assert.IsNull(result, "No session was active.");
        Assert.AreEqual(RuntimeState.Stopped, runtime.State);
        Assert.IsNull(runtime.GetStatus().LastFailureReason);
        Assert.AreEqual(0, rig.Hardware.AutoAttempts);
    }

    [TestMethod]
    public async Task AnEmergencyEndsInAutoAndStaysThereThroughDispose()
    {
        RuntimeRig rig = new();
        BladeRuntime runtime = rig.CreateRuntime();
        runtime.StartThermalControl();
        rig.Telemetry.FixedCpuTemperature = 100;
        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 12);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, runtime.State);

        // The latch refuses Fixed too, so nothing can take the fans back before the service
        // stops.
        Assert.ThrowsException<RuntimeOwnershipException>(
            () => runtime.ApplyFanProfile(Fixed3000));
        _ = await runtime.StopThermalControlAsync();
        Assert.ThrowsException<RuntimeOwnershipException>(
            () => runtime.ApplyFanProfile(Fixed3000));
        await runtime.DisposeAsync();

        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, rig.Hardware.ModeState.ToString());
        Assert.AreEqual(1, rig.Hardware.AutoAttempts);
    }

    /// <summary>
    /// A Fixed profile that has already been stopped once must not make the next one's stop look
    /// already done.
    /// </summary>
    [TestMethod]
    public async Task AlternatingSessionsAndFixedProfilesAlwaysEndInAuto()
    {
        RuntimeRig rig = new();
        BladeRuntime runtime = rig.CreateRuntime();
        for (int round = 0; round < 3; round++)
        {
            runtime.StartThermalControl();
            _ = await runtime.StopThermalControlAsync();
            Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, $"Session, round {round}.");

            _ = runtime.ApplyFanProfile(Fixed3000);
            _ = await runtime.StopThermalControlAsync();
            Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto, $"Fixed, round {round}.");
        }

        _ = runtime.ApplyFanProfile(Fixed3000);
        await runtime.DisposeAsync();

        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto);
    }

    /// <summary>
    /// A stop tries the return to Auto once and reports the failure. The end of the service is a
    /// new request and tries once more.
    /// </summary>
    [TestMethod]
    public async Task FailedFixedStopAfterASessionIsReportedAndTriedOnceMoreOnDispose()
    {
        RuntimeRig rig = new();
        BladeRuntime runtime = rig.CreateRuntime();
        runtime.StartThermalControl();
        _ = await runtime.StopThermalControlAsync();
        _ = runtime.ApplyFanProfile(Fixed3000);
        int autoBefore = rig.Hardware.AutoAttempts;
        rig.Hardware.AutoSucceeds = false;

        ThermalSessionResult? result = await runtime.StopThermalControlAsync();
        Assert.IsFalse(result!.Succeeded);
        Assert.AreEqual(RuntimeState.Faulted, runtime.State);
        Assert.AreEqual(autoBefore + 1, rig.Hardware.AutoAttempts);
        await runtime.DisposeAsync();

        Assert.AreEqual(autoBefore + 2, rig.Hardware.AutoAttempts);
    }

    [TestMethod]
    public async Task StatusDescribesTheFixedProfilesOwnRestorationState()
    {
        RuntimeRig rig = new();
        await using BladeRuntime runtime = rig.CreateRuntime();
        rig.Hardware.SetMode(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        runtime.StartThermalControl();
        _ = await runtime.StopThermalControlAsync();
        rig.Hardware.SetMode(RazerPerformanceMode.Silent, RazerFanMode.Auto);

        _ = runtime.ApplyFanProfile(Fixed3000);

        Assert.AreEqual(
            RazerPerformanceMode.Silent,
            runtime.GetStatus().CapturedOriginalPerformanceState!.Zone1PerformanceMode);
    }

    private static void RefuseStart(RuntimeRig rig, BladeRuntime runtime)
    {
        rig.Hardware.FreshFanModeOverride = new ThermalFanModeObservation(
            RazerPerformanceMode.Custom,
            RazerFanMode.Manual,
            RazerPerformanceMode.Custom,
            RazerFanMode.Manual,
            []);
        Assert.ThrowsException<ThermalPreflightException>(runtime.StartThermalControl);
        rig.Hardware.FreshFanModeOverride = null;
    }
}
