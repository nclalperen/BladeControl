using BladeControl.Razer;
using BladeControl.Runtime;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// What a new start of the service knows of an emergency before it: a second runtime on the same
/// simulated laptop, with a stand-in for the registry key. The key itself is tested in
/// BladeControl.Service.Tests.
/// </summary>
public abstract class EmergencyLockCases
{
    private protected abstract SessionKind Kind { get; }

    [DataTestMethod]
    [DataRow(true, DisplayName = "handover confirmed")]
    [DataRow(false, DisplayName = "handover not confirmed")]
    public async Task ANewStartAfterAnEmergencyIsLockedForTheSameReason(bool confirmed)
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        var memory = new MemoryLock();
        string reason = await LoseTheSensorAsync(rig, memory, confirmed);
        Assert.AreEqual(confirmed, rig.Hardware.ModeState.IsKnownAuto);
        rig.Hardware.AutoSucceeds = true;
        memory.WhenRead = () => Assert.IsTrue(
            rig.Hardware.ModeState.IsKnownAuto,
            "A fan left in Manual is given back before the lock is looked at.");

        for (int start = 1; start <= 2; start++)
        {
            await using BladeRuntime next = rig.CreateRuntime(emergencyLock: memory);
            Assert.IsTrue(next.InitializeHost(), next.GetStatus().LastFailureReason);

            Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto);
            RuntimeStatus status = next.GetStatus();
            Assert.AreEqual(RuntimeState.EmergencyHandoff, status.State);
            Assert.AreEqual(
                $"Emergency handoff to Custom + Auto completed: {reason}",
                status.EmergencyStatus);
            AssertRefusesEverything(rig, next);

            _ = await next.StopThermalControlAsync();
            Assert.AreEqual(RuntimeState.EmergencyHandoff, next.State, "A Stop does not unlock.");
        }
    }

    /// <summary>The lock hides nothing: who has the fans can be asked after a new start too.</summary>
    [TestMethod]
    public async Task AfterAStartThatFoundTheLockTheServiceTellsWhoHasTheFans()
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        var memory = new MemoryLock();
        _ = await LoseTheSensorAsync(rig, memory, confirmed: true);
        await using BladeRuntime next = rig.CreateRuntime(emergencyLock: memory);
        Assert.IsTrue(next.InitializeHost());
        Assert.AreEqual(RuntimeState.EmergencyHandoff, next.State);
        string? emergency = next.GetStatus().EmergencyStatus;
        int operations = rig.Hardware.Operations.Count;

        PerformanceState handedOver = next.GetFanState().PerformanceState;
        Assert.AreEqual(RazerFanMode.Auto, handedOver.Zone1Mode.FanMode);
        Assert.AreEqual(RazerFanMode.Auto, handedOver.Zone2Mode.FanMode);

        rig.Hardware.SetMode(
            RazerPerformanceMode.Custom,
            RazerFanMode.Manual,
            RazerPerformanceMode.Custom,
            RazerFanMode.Auto);
        PerformanceState taken = next.GetFanState().PerformanceState;
        Assert.AreEqual(RazerFanMode.Manual, taken.Zone1Mode.FanMode);
        Assert.AreEqual(RazerFanMode.Auto, taken.Zone2Mode.FanMode);

        Assert.AreEqual(operations, rig.Hardware.Operations.Count, "Nothing was written.");
        Assert.AreEqual(emergency, next.GetStatus().EmergencyStatus);
        AssertRefusesEverything(rig, next);
    }

    /// <summary>The watchdog reports its emergencies in another place than the controller.</summary>
    [TestMethod]
    public async Task ANewStartAfterAnEmergencyOfTheWatchdogIsLocked()
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        var memory = new MemoryLock();
        await using (BladeRuntime runtime = rig.CreateRuntime(emergencyLock: memory))
        {
            Kind.Start(runtime);
            rig.Hardware.SetMode(
                RazerPerformanceMode.Custom,
                RazerFanMode.Manual,
                RazerPerformanceMode.Custom,
                RazerFanMode.Auto);
            await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 12);
            Assert.AreEqual(RuntimeState.EmergencyHandoff, runtime.State);
        }

        await using BladeRuntime next = rig.CreateRuntime(emergencyLock: memory);
        Assert.IsTrue(next.InitializeHost());

        Assert.AreEqual(RuntimeState.EmergencyHandoff, next.State);
        StringAssert.Contains(next.GetStatus().EmergencyStatus, "Razer watchdog found mismatched");
        AssertRefusesEverything(rig, next);
    }

    [DataTestMethod]
    [DataRow(true, DisplayName = "a fan cannot be given back")]
    [DataRow(false, DisplayName = "an unknown mode")]
    public async Task AStartThatFailsKeepsTheLockAsWell(bool fanInManual)
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        var memory = new MemoryLock();
        string reason = await LoseTheSensorAsync(rig, memory, confirmed: !fanInManual);
        if (!fanInManual)
        {
            rig.Hardware.SetMode(new RazerPerformanceMode(0x07), RazerFanMode.Auto);
        }

        await using BladeRuntime next = rig.CreateRuntime(emergencyLock: memory);
        Assert.IsFalse(next.InitializeHost());
        _ = await next.StopThermalControlAsync();

        RuntimeStatus status = next.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State, "Auto was not read.");
        StringAssert.Contains(
            status.LastFailureReason,
            fanInManual ? "RECOVERY FAILED" : "not a safe known Auto state");
        StringAssert.Contains(status.EmergencyStatus, reason);
        AssertRefusesEverything(rig, next);
    }

    // --- Remembering never stands in the way ---------------------------------------------------

    [DataTestMethod]
    [DataRow(true, DisplayName = "found by the controller")]
    [DataRow(false, DisplayName = "found by the watchdog")]
    public async Task TheFansAreHandedOverBeforeAnythingIsSaved(bool noTemperature)
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        bool? autoWhenSaved = null;
        var memory = new MemoryLock();
        memory.WhenSaved = () => autoWhenSaved ??= rig.Hardware.ModeState.IsKnownAuto;
        await using BladeRuntime runtime = rig.CreateRuntime(emergencyLock: memory);
        Kind.Start(runtime);
        if (noTemperature)
        {
            rig.Telemetry.MissingCpu = true;
        }
        else
        {
            rig.Hardware.SetMode(
                RazerPerformanceMode.Custom,
                RazerFanMode.Manual,
                RazerPerformanceMode.Custom,
                RazerFanMode.Auto);
        }

        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 12);

        Assert.AreEqual(true, autoWhenSaved);
    }

    [TestMethod]
    public async Task AKeyThatCannotBeWrittenChangesNothingButTheEventList()
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        var memory = new MemoryLock { SaveFails = true };
        await using BladeRuntime runtime = rig.CreateRuntime(emergencyLock: memory);
        Kind.Start(runtime);
        rig.Telemetry.MissingCpu = true;

        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 5);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, runtime.State);
        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto);
        Assert.AreEqual(1, rig.Hardware.AutoAttempts);
        Assert.IsNull(runtime.GetStatus().LastFailureReason);
        AssertEventSaysTheKeyFailed(runtime, "could not be saved");
        AssertRefusesEverything(rig, runtime);
    }

    /// <summary>A Stop that gives the fans back after all reports the emergency once more.</summary>
    [TestMethod]
    public async Task AStopThatWorksAfterAnEmergencySavesTheLockAgain()
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        var memory = new MemoryLock { SaveFails = true };
        rig.Hardware.AutoSucceeds = false;
        await using BladeRuntime runtime = rig.CreateRuntime(emergencyLock: memory);
        rig.Telemetry.FixedCpuTemperature = 50;
        Kind.Start(runtime);
        rig.Telemetry.MissingCpu = true;
        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 5);
        Assert.AreEqual(RuntimeState.Faulted, runtime.State);
        Assert.IsNull(memory.Reason);

        memory.SaveFails = false;
        rig.Hardware.AutoSucceeds = true;
        _ = await runtime.StopThermalControlAsync();

        Assert.AreEqual(RuntimeState.EmergencyHandoff, runtime.State);
        StringAssert.Contains(runtime.GetStatus().EmergencyStatus, memory.Reason ?? "not saved");
    }

    /// <summary>
    /// Runs one service into an emergency, ends it and lets the sensor work again.
    /// </summary>
    /// <returns>The cause as that service reported it.</returns>
    private async Task<string> LoseTheSensorAsync(
        RuntimeLifecycleTests.RuntimeRig rig,
        MemoryLock memory,
        bool confirmed)
    {
        await using BladeRuntime runtime = rig.CreateRuntime(emergencyLock: memory);
        Kind.Start(runtime);
        rig.Hardware.AutoSucceeds = confirmed;
        rig.Telemetry.MissingCpu = true;
        await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 5);

        Assert.AreEqual(
            confirmed ? RuntimeState.EmergencyHandoff : RuntimeState.Faulted,
            runtime.State);
        string? reason = runtime.GetStatus().EmergencyStatus;
        StringAssert.Contains(reason, "CPU Package temperature is unavailable");
        rig.Telemetry.MissingCpu = false;
        return reason!;
    }

    // After a fault the refusal is an InvalidOperationException, otherwise a
    // RuntimeOwnershipException.
    private protected static void AssertRefusesEverything(
        RuntimeLifecycleTests.RuntimeRig rig,
        BladeRuntime runtime)
    {
        RuntimeState state = runtime.State;
        int fanWrites = rig.Hardware.FanWrites;
        int performanceWrites = rig.Hardware.PerformanceApplies;
        RuntimeRazerModeState mode = rig.Hardware.ModeState;

        AssertRefused(runtime.StartThermalControl, "Dynamic");
        AssertRefused(
            () => runtime.ApplyFanProfile(
                FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000))),
            "Fixed");
        AssertRefused(
            () => runtime.ApplyPerformanceProfile(PerformanceProfile.Silent),
            "A mode change");

        Assert.AreEqual(state, runtime.State);
        Assert.AreEqual(fanWrites, rig.Hardware.FanWrites);
        Assert.AreEqual(performanceWrites, rig.Hardware.PerformanceApplies);
        Assert.AreEqual(mode.ToString(), rig.Hardware.ModeState.ToString());
    }

    private static void AssertRefused(Action action, string what)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (
            exception is RuntimeOwnershipException or InvalidOperationException)
        {
            return;
        }

        Assert.Fail($"{what} must be refused.");
    }

    private protected static void AssertEventSaysTheKeyFailed(BladeRuntime runtime, string what)
    {
        RecoveryResultEvent failure = runtime.GetStatus().RecentEvents
            .OfType<RecoveryResultEvent>()
            .Single(item => !item.Succeeded);
        StringAssert.Contains(failure.Message, what);
        StringAssert.Contains(failure.Message, "injected key failure");
    }

    private protected sealed class MemoryLock : IEmergencyLock
    {
        internal string? Reason { get; set; }

        internal bool ReadFails { get; set; }

        internal bool SaveFails { get; set; }

        internal Action? WhenRead { get; set; }

        internal Action? WhenSaved { get; set; }

        public string? Read()
        {
            WhenRead?.Invoke();
            return ReadFails ? throw new IOException("injected key failure") : Reason;
        }

        public void Save(string reason)
        {
            WhenSaved?.Invoke();
            Reason = SaveFails ? throw new IOException("injected key failure") : reason;
        }
    }
}

/// <summary>With Dynamic, and all that is about one of the two only.</summary>
[TestClass]
public sealed class EmergencyLockTests : EmergencyLockCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    [TestMethod]
    public async Task ALockWhoseCauseIsLostIsStillALock()
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        await using BladeRuntime runtime = rig.CreateRuntime(
            emergencyLock: new MemoryLock { Reason = string.Empty });

        Assert.IsTrue(runtime.InitializeHost());

        Assert.AreEqual(RuntimeState.EmergencyHandoff, runtime.State);
        StringAssert.Contains(runtime.GetStatus().EmergencyStatus, "not known");
        AssertRefusesEverything(rig, runtime);
    }

    [DataTestMethod]
    [DataRow(false, DisplayName = "fans with the laptop")]
    [DataRow(true, DisplayName = "fans left in Manual")]
    public async Task AKeyThatCannotBeReadLeavesTheStartAsItIsToday(bool fansInManual)
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        if (fansInManual)
        {
            rig.Hardware.SetMode(RazerPerformanceMode.Custom, RazerFanMode.Manual);
        }

        await using BladeRuntime runtime = rig.CreateRuntime(
            emergencyLock: new MemoryLock { ReadFails = true });
        Assert.IsTrue(runtime.InitializeHost());

        Assert.IsTrue(rig.Hardware.ModeState.IsKnownAuto);
        Assert.AreEqual(RuntimeState.Stopped, runtime.State);
        AssertEventSaysTheKeyFailed(runtime, "could not be read");
        runtime.StartThermalControl();
        Assert.AreEqual(RuntimeState.Running, runtime.State);
    }

    // --- Nothing else gets locked --------------------------------------------------------------

    [DataTestMethod]
    [DataRow("Dynamic stopped")]
    [DataRow("Fixed stopped")]
    [DataRow("Dynamic stopped, handover not confirmed")]
    [DataRow("Dynamic failed to start")]
    [DataRow("other software took the fans")]
    public async Task ANewStartAfterAnythingElseIsOpen(string before)
    {
        RuntimeLifecycleTests.RuntimeRig rig = new();
        var memory = new MemoryLock();
        await using (BladeRuntime runtime = rig.CreateRuntime(emergencyLock: memory))
        {
            RuntimeState expected = RuntimeState.Faulted;
            switch (before)
            {
                case "Dynamic stopped":
                    runtime.StartThermalControl();
                    _ = await runtime.StopThermalControlAsync();
                    expected = RuntimeState.Stopped;
                    break;

                case "Fixed stopped":
                    _ = runtime.ApplyFanProfile(
                        FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000)));
                    _ = await runtime.StopThermalControlAsync();
                    expected = RuntimeState.Stopped;
                    break;

                case "Dynamic stopped, handover not confirmed":
                    runtime.StartThermalControl();
                    rig.Hardware.AutoSucceeds = false;
                    _ = await runtime.StopThermalControlAsync();
                    break;

                case "Dynamic failed to start":
                    rig.Hardware.FanApplySucceeds = false;
                    Assert.ThrowsException<InvalidOperationException>(
                        runtime.StartThermalControl);
                    break;

                case "other software took the fans":
                    runtime.StartThermalControl();
                    rig.Hardware.SetMode(RazerPerformanceMode.Custom, RazerFanMode.Auto);
                    await runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 12);
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(before), before, null);
            }

            Assert.AreEqual(expected, runtime.State);
        }

        Assert.IsNull(memory.Reason);
        rig.Hardware.AutoSucceeds = true;
        rig.Hardware.FanApplySucceeds = true;

        await using BladeRuntime next = rig.CreateRuntime(emergencyLock: memory);
        Assert.IsTrue(next.InitializeHost(), next.GetStatus().LastFailureReason);

        Assert.AreEqual(RuntimeState.Stopped, next.State);
        Assert.IsNull(next.GetStatus().EmergencyStatus);
        next.StartThermalControl();
        Assert.AreEqual(RuntimeState.Running, next.State);
    }
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedEmergencyLockTests : EmergencyLockCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
