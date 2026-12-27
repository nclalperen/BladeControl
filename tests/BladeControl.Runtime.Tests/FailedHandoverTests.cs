using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// What becomes of the fans, and of what the runtime says about them, when handing them back to
/// the laptop goes wrong.
/// </summary>
/// <remarks>
/// <para>Two promises. The laptop is named as the owner only after Auto was read back in both
/// zones. And a laptop that cannot be read first, or whose zones differ, is still given Auto:
/// refusing to write left the fans at their last speed in exactly the cases a handover is
/// for.</para>
/// <para>These drive the production Razer client over a simulated HID device.</para>
/// </remarks>
public abstract class FailedHandoverCases
{
    /// <summary>How many calls one full read of the laptop takes.</summary>
    private protected const int CallsPerRead = 6;

    private protected static readonly GpuThermalLimits Balanced =
        FakeRuntimeTelemetry.BalancedGpuLimits;
    private protected static readonly GpuThermalLimits Silent =
        FakeRuntimeTelemetry.ReferenceGpuLimits;

    private protected static readonly FanControlProfile Fixed3000 =
        FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000));

    private protected abstract SessionKind Kind { get; }

    // --- A level change that ends Dynamic, outside the control loop ----------------------------

    /// <summary>
    /// The mode is only known if the second read works. Without it the laptop goes to Balanced,
    /// and the chosen mode is put back once Auto is confirmed.
    /// </summary>
    [TestMethod]
    [DataRow(1, "1:Silent 2:Silent", DisplayName = "first read fails")]
    [DataRow(
        2,
        "1:Balanced 2:Balanced 1:Silent 2:Silent",
        DisplayName = "both reads before the write fail")]
    public async Task ALevelChangeStillHandsBackWhenTheLaptopCannotBeReadFirst(
        int failingReads,
        string autoWrites)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.LoseTheLimitsForGood();
        rig.JustBeforeTheHandover(() => rig.FailNextCalls(failingReads));

        PerformanceApplyResult result =
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        Assert.AreEqual(autoWrites, rig.AutoWrites);
        rig.AssertLocked();
    }

    [TestMethod]
    public async Task ALevelChangeWhoseHandoverFailsEndsFaultedAndLocked()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.LoseTheLimitsForGood();
        rig.JustBeforeTheHandover(rig.FailEveryCall);

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        Assert.AreEqual(RuntimeState.Faulted, rig.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Manual);
        Assert.AreEqual("1:Balanced", rig.AutoWrites, "Tried once, and not on to zone 2.");
        RuntimeStatus status = rig.Runtime.GetStatus();
        StringAssert.Contains(status.EmergencyStatus, "Emergency handoff to firmware Auto failed");
        StringAssert.Contains(status.LastFailureReason, "does not qualify");
        rig.AssertLocked();
    }

    // --- In the control loop -------------------------------------------------------------------

    /// <summary>The first failing call is the watchdog's own read, the next ones the handover's.</summary>
    [TestMethod]
    [DataRow(1, DisplayName = "the watchdog read")]
    [DataRow(2, DisplayName = "and the first read of the handover")]
    [DataRow(3, DisplayName = "and the second")]
    public async Task AFailedWatchdogReadStillWritesAuto(int failingReads)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(4);
        rig.FailNextCalls(failingReads);
        await rig.RunFor(2);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        StringAssert.Contains(
            rig.Runtime.GetStatus().EmergencyStatus,
            "Razer watchdog read failed");
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual("1:Balanced 2:Balanced", rig.AutoWrites);
        rig.AssertLocked();
    }

    /// <summary>
    /// The watchdog starts a handover because the zones differ, so that cannot also be the
    /// reason to refuse it.
    /// </summary>
    [TestMethod]
    [DataRow(true, DisplayName = "in fan mode")]
    [DataRow(false, DisplayName = "in performance mode")]
    public async Task ZonesThatDifferAreStillGivenAuto(bool inFanMode)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(4);
        rig.MakeZonesDiffer(inFanMode);
        await rig.RunFor(2);

        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual("1:Balanced 2:Balanced", rig.AutoWrites);
        if (!inFanMode)
        {
            // Another mode in one half is a change from outside, and that locks nothing.
            Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
            Assert.IsNull(rig.Runtime.GetStatus().EmergencyStatus);
            return;
        }

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        rig.AssertLocked();
    }

    [TestMethod]
    public async Task AHandoverThatFailsInTheLoopEndsFaultedAndLocked()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(4);
        rig.FailEveryCall();
        await rig.RunFor(2);

        Assert.AreEqual(RuntimeState.Faulted, rig.State);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Manual);
        Assert.AreEqual("1:Balanced", rig.AutoWrites, "Tried once, and not on to zone 2.");
        rig.AssertLocked();
    }

    // --- After Auto is confirmed ---------------------------------------------------------------

    /// <summary>The laptop has the fans by then, whatever becomes of its performance mode.</summary>
    [TestMethod]
    public async Task ARestoreThatCannotStartDoesNotUndoAConfirmedHandover()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.LoseTheLimitsForGood();
        rig.FailOnceTheLaptopHasTheFans(afterCalls: CallsPerRead, forGood: false);

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        Assert.AreEqual(1, rig.Transport.FailCallNumbers.Count, "The restore was reached.");
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        rig.AssertLocked();
    }

    /// <summary>
    /// The restore reads, and then neither its write nor any later read works. After a change from
    /// outside the last answer decides, so the handover does not count as confirmed any more. That
    /// is a fault, and still no lock.
    /// </summary>
    [TestMethod]
    public async Task ARestoreThatFailsHalfwayAfterAChangeFromOutsideIsAFaultWithoutALock()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(4);
        rig.MakeZonesDiffer(inFanMode: false);
        rig.FailOnceTheLaptopHasTheFans(afterCalls: 2 * CallsPerRead, forGood: true);
        await rig.RunFor(2);

        Assert.AreNotEqual(0, rig.Transport.FailCallNumbers.Count, "The restore was reached.");
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State, status.LastFailureReason);
        Assert.IsNull(status.EmergencyStatus);
    }

    // --- A new stop after an emergency ---------------------------------------------------------

    /// <summary>The laptop gets its fans back, but the emergency keeps its lock.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "found by the watchdog")]
    [DataRow(true, DisplayName = "found by the controller")]
    public async Task AStopThatWorksAfterAnEmergencyKeepsTheLock(bool noTemperature)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(4);
        if (noTemperature)
        {
            // The second reading without a value hands the fans over.
            rig.Telemetry.MissingCpu = true;
            await rig.RunFor(0.5);
        }

        rig.FailEveryCall();
        await rig.RunFor(2);
        Assert.AreEqual(RuntimeState.Faulted, rig.State);
        Assert.AreEqual("1:Balanced", rig.AutoWrites);

        ThermalSessionResult? failed = await rig.Runtime.StopThermalControlAsync();
        Assert.IsFalse(failed!.Succeeded);
        Assert.AreEqual(RuntimeState.Faulted, rig.State);
        Assert.AreEqual("1:Balanced 1:Balanced", rig.AutoWrites);

        rig.LetEverythingWork();
        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual("1:Balanced 1:Balanced 1:Balanced 2:Balanced", rig.AutoWrites);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.IsNull(status.LastFailureReason);
        StringAssert.StartsWith(
            status.EmergencyStatus,
            "Emergency handoff to Balanced + Auto completed: ");
        rig.AssertLocked();

        int writes = rig.Transport.WriteCount;
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        rig.AssertLocked();
    }

    /// <summary>
    /// Other software can take a fan back at any time, and only a new look shows it. So this one
    /// question is still answered, and nothing else changes by asking it.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, false, DisplayName = "nobody took a fan")]
    [DataRow(true, false, DisplayName = "fan 1 was taken")]
    [DataRow(false, true, DisplayName = "fan 2 was taken")]
    public async Task AfterAnEmergencyTheServiceStillTellsWhoHasTheFans(bool fan1, bool fan2)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await using var service = new RuntimeIpcDispatcher(rig.Runtime);
        await rig.RunFor(4);
        rig.Telemetry.MissingCpu = true;
        await rig.RunFor(2);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        rig.LeaveBehind(RazerPerformanceMode.Balanced, fan1, RazerPerformanceMode.Balanced, fan2);
        RuntimeStatus before = rig.Runtime.GetStatus();
        int writes = rig.Transport.WriteCount;

        RuntimeIpcResponse answer = await service.DispatchAsync(new RuntimeIpcRequest(
            RuntimeIpcDispatcher.ProtocolVersion,
            Guid.NewGuid(),
            RuntimeIpcOperation.GetFanState,
            null));

        Assert.IsTrue(answer.Succeeded, answer.Error);
        RuntimeModeDto mode = ((FanStateDto)answer.Data!).Mode;
        Assert.AreEqual(fan1 ? "Manual" : "Auto", mode.Zone1FanMode);
        Assert.AreEqual(fan2 ? "Manual" : "Auto", mode.Zone2FanMode);
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        RuntimeStatus after = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.EmergencyHandoff, after.State);
        Assert.AreEqual(before.EmergencyStatus, after.EmergencyStatus);
        Assert.AreEqual(before.LastFailureReason, after.LastFailureReason);
        Assert.AreEqual(before.StopWouldHandOver, after.StopWouldHandOver);
        Assert.ThrowsException<RuntimeOwnershipException>(rig.Runtime.GetPerformanceState);
        Assert.ThrowsException<RuntimeOwnershipException>(rig.Runtime.LookAtPerformanceState);
        rig.AssertLocked();
    }

    /// <summary>
    /// Here the failed handover is the one that a failed fan speed makes itself. Writes 5 and 6
    /// are the first new speed after the start and the return of zone 1 to Auto.
    /// </summary>
    [TestMethod]
    public async Task AStopTriesAgainAfterAFanSpeedThatCouldNotBeTakenBack()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.Transport.FailWriteNumbers.UnionWith([5, 6]);
        rig.Telemetry.FixedCpuTemperature = Kind.CpuForAFanWrite;
        await rig.RunFor(20);
        Assert.AreEqual(RuntimeState.Faulted, rig.State);

        // Fixed keeps the mode when it gives the fans back itself, Dynamic goes to Balanced.
        string first = Kind.IsFixed ? "1:Silent" : "1:Balanced";
        Assert.AreEqual(first, rig.AutoWrites);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        Assert.AreEqual($"{first} 1:Silent 2:Silent", rig.AutoWrites);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        rig.AssertLocked();
    }

    // --- Other software has the fans -----------------------------------------------------------

    [TestMethod]
    public async Task AStopWritesNothingOnceOtherSoftwareHasTakenTheFans()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(4);
        rig.Transport.Zone1FanMode = RazerFanMode.Auto;
        rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        await rig.RunFor(2);
        Assert.AreEqual(RuntimeState.Faulted, rig.State);
        int calls = rig.Transport.Requests.Count;

        _ = await rig.Runtime.StopThermalControlAsync();
        await rig.EndTheService();

        Assert.AreEqual(calls, rig.Transport.Requests.Count, "Neither read nor written.");
    }

    /// <summary>
    /// The Stop has nothing to hand over. The status keeps the real reason, and nothing says that
    /// giving the fans back failed.
    /// </summary>
    [TestMethod]
    public async Task AStopAfterOtherSoftwareTookTheFansKeepsTheReason()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await using var service = new RuntimeIpcDispatcher(rig.Runtime);
        await rig.RunFor(4);
        rig.Transport.Zone1FanMode = RazerFanMode.Auto;
        rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        await rig.RunFor(2);
        string? reason = rig.Runtime.GetStatus().LastFailureReason;
        StringAssert.StartsWith(reason, "External ownership change detected: ");
        int calls = rig.Transport.Requests.Count;

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsFalse(result!.Succeeded);
        Assert.AreEqual(NothingWasHandedOver, result.Message);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        Assert.AreEqual(reason, rig.Runtime.GetStatus().LastFailureReason);

        RuntimeIpcResponse response = await service.DispatchAsync(new RuntimeIpcRequest(
            RuntimeIpcDispatcher.ProtocolVersion,
            Guid.NewGuid(),
            RuntimeIpcOperation.StopThermalControl,
            null));

        var stop = (StopThermalControlResultDto)response.Data!;
        Assert.IsFalse(stop.Succeeded);
        Assert.AreEqual(NothingWasHandedOver, stop.Message);
        Assert.AreEqual("Faulted", stop.FinalStatus.State);
        Assert.AreEqual(reason, stop.FinalStatus.LastFailureReason);
        Assert.IsFalse(stop.FinalStatus.StopWouldHandOver);
        Assert.AreEqual(calls, rig.Transport.Requests.Count, "Neither read nor written.");
    }

    private protected const string NothingWasHandedOver =
        "Nothing was handed over, because BladeControl had already found both fans in Auto.";

    // --- A level change that waited for the handover -------------------------------------------

    /// <summary>
    /// It was allowed when it was asked for, so only a second look once it is its turn can
    /// refuse it. Four failing calls are the two reads before the write, the write and the read
    /// after it; everything works again when the waiting change gets its turn.
    /// </summary>
    [DataTestMethod]
    [DataRow(0, RuntimeState.EmergencyHandoff, DisplayName = "that reached Auto")]
    [DataRow(4, RuntimeState.Faulted, DisplayName = "that failed")]
    public async Task ALevelChangeThatWaitedForAHandoverIsRefused(
        int failingCalls,
        RuntimeState expected)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.LoseTheLimitsForGood();
        Exception? refusal = null;
        var waiting = new Thread(() =>
        {
            try
            {
                _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(
                    RazerCpuPerformanceLevel.Medium,
                    RazerGpuPerformanceLevel.Low));
            }
            catch (Exception exception)
            {
                refusal = exception;
            }
        })
        {
            IsBackground = true
        };
        int callsByTheWaitingChange = 0;
        rig.Transport.AfterRequest = _ =>
        {
            if (Thread.CurrentThread == waiting)
            {
                callsByTheWaitingChange++;
            }
        };
        rig.JustBeforeTheHandover(() =>
        {
            waiting.Start();
            Assert.IsTrue(
                SpinWait.SpinUntil(
                    () => waiting.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                    TimeSpan.FromSeconds(30)),
                "The second change must be waiting for its turn.");
            rig.FailNextCalls(failingCalls);
        });

        Assert.IsTrue(
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent).Succeeded);
        Assert.IsTrue(waiting.Join(TimeSpan.FromSeconds(30)));

        Assert.AreEqual(expected, rig.State);
        Assert.AreEqual(0, callsByTheWaitingChange, "Neither read nor written.");
        Assert.IsTrue(
            refusal is RuntimeOwnershipException or InvalidOperationException,
            $"Refused, not: {refusal}");
        rig.AssertMachineIs(
            RazerPerformanceMode.Silent,
            expected == RuntimeState.Faulted ? RazerFanMode.Manual : RazerFanMode.Auto);
        rig.AssertLocked();
    }

    private protected sealed class Rig : IAsyncDisposable
    {
        private readonly VirtualRuntimeClock _clock = new();

        internal Rig(
            RazerPerformanceMode mode,
            GpuThermalLimits limits,
            SessionKind? kind = null)
        {
            Kind = kind ?? SessionKind.Dynamic;
            Transport = new StatefulPerformanceTransport(
                mode,
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.Low);
            Telemetry = new FakeRuntimeTelemetry(_clock)
            {
                GpuThermalLimits = limits,
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                FixedCpuTemperature = 50,
                FixedGpuTemperature = 45
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                _clock);
        }

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SessionKind Kind { get; }

        /// <summary>See <see cref="SessionKind.StateOf"/>.</summary>
        internal RuntimeState State => Kind.StateOf(Runtime);

        /// <summary>Every attempt to write Auto, in order, as "zone:performance mode".</summary>
        internal string AutoWrites => string.Join(
            " ",
            Transport.Requests
                .Where(packet =>
                    packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId &&
                    packet.Arguments[3] == RazerFanMode.Auto.Value)
                .Select(packet =>
                    $"{packet.Arguments[1]}:{new RazerPerformanceMode(packet.Arguments[2])}"));

        internal static Rig Running(
            SessionKind kind,
            RazerPerformanceMode mode,
            GpuThermalLimits limits)
        {
            Rig rig = new(mode, limits, kind);
            kind.Start(rig.Runtime);
            return rig;
        }

        /// <summary>A laptop in Silent whose fans this runtime holds.</summary>
        internal static Rig Holding(bool dynamic)
        {
            Rig rig = new(RazerPerformanceMode.Silent, Silent);
            if (dynamic)
            {
                rig.Runtime.StartThermalControl();
            }
            else
            {
                Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
            }

            return rig;
        }

        /// <summary>Fixed, chosen while the laptop was in a level BladeControl cannot write.</summary>
        internal static Rig FixedInOverclock()
        {
            Rig rig = new(RazerPerformanceMode.Custom, Silent);
            rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Overclock;
            Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
            return rig;
        }

        internal static async Task<Rig> InSituationAsync(string situation)
        {
            Rig rig;
            switch (situation)
            {
                case "Dynamic, handover not confirmed":
                case "Fixed, handover not confirmed":
                    rig = Holding(dynamic: situation.StartsWith("Dynamic", StringComparison.Ordinal));
                    rig.FailEveryCall();
                    _ = await rig.Runtime.StopThermalControlAsync();
                    return rig;

                case "emergency, handover not confirmed":
                    rig = Holding(dynamic: true);
                    await rig.RunFor(4);
                    rig.FailEveryCall();
                    await rig.RunFor(2);
                    return rig;

                // Write 3 is the first fan speed, 4 the return of zone 1 to Auto.
                case "start failed, handover not confirmed":
                    rig = new(RazerPerformanceMode.Silent, Silent);
                    rig.Transport.FailWriteNumbers.UnionWith([3, 4]);
                    Assert.ThrowsException<InvalidOperationException>(
                        rig.Runtime.StartThermalControl);
                    return rig;

                case "start failed, laptop has the fans":
                    rig = new(RazerPerformanceMode.Silent, Silent);
                    rig.Transport.FailWriteNumbers.Add(3);
                    Assert.ThrowsException<InvalidOperationException>(
                        rig.Runtime.StartThermalControl);
                    rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
                    return rig;

                // Something else changed the mode, so there is one to put back.
                case "Dynamic stopped, mode not restored":
                case "Fixed stopped, mode not restored":
                    rig = Holding(dynamic: situation.StartsWith("Dynamic", StringComparison.Ordinal));
                    rig.Transport.Zone1Mode = RazerPerformanceMode.Balanced;
                    rig.Transport.Zone2Mode = RazerPerformanceMode.Balanced;
                    rig.FailOnceTheLaptopHasTheFans(afterCalls: CallsPerRead, forGood: false);
                    _ = await rig.Runtime.StopThermalControlAsync();
                    rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
                    return rig;

                // The first two writes give the fans back, the next ones restore the mode.
                case "Firmware chosen, mode not restored":
                    rig = Holding(dynamic: false);
                    rig.Transport.Zone1Mode = RazerPerformanceMode.Balanced;
                    rig.Transport.Zone2Mode = RazerPerformanceMode.Balanced;
                    for (int write = 3; write <= 12; write++)
                    {
                        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + write);
                    }

                    Assert.ThrowsException<InvalidOperationException>(
                        () => rig.Runtime.ApplyFanProfile(FanControlProfile.Auto));
                    Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
                    Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
                    return rig;

                case "other software took the fans":
                    rig = Holding(dynamic: true);
                    await rig.RunFor(4);
                    rig.Transport.Zone1FanMode = RazerFanMode.Auto;
                    rig.Transport.Zone2FanMode = RazerFanMode.Auto;
                    await rig.RunFor(2);
                    return rig;

                case "emergency, laptop has the fans":
                    rig = Holding(dynamic: true);
                    rig.Telemetry.FixedCpuTemperature = 100;
                    await rig.RunFor(5);
                    return rig;

                case "Fixed failed and could not be taken back":
                    rig = new(RazerPerformanceMode.Custom, Silent);
                    rig.FailFixed(3, 4);
                    return rig;

                case "Fixed is on":
                    return Holding(dynamic: false);

                case "Dynamic runs":
                    return Holding(dynamic: true);

                case "nothing was started":
                    rig = new(RazerPerformanceMode.Silent, Silent);
                    Assert.IsTrue(rig.Runtime.InitializeHost());
                    return rig;

                default:
                    throw new ArgumentOutOfRangeException(nameof(situation), situation, null);
            }
        }

        /// <summary>In the order in which the service host does it.</summary>
        internal async Task EndTheService()
        {
            await new RuntimeIpcDispatcher(Runtime).DisposeAsync();
            await Runtime.DisposeAsync();
        }

        /// <summary>A card without known limits is not asked again, so the next look ends it.</summary>
        internal void LoseTheLimitsForGood()
        {
            Telemetry.GpuThermalLimits = null;
            Telemetry.GpuName = "Fake GPU";
        }

        /// <summary>
        /// Acts on the next temperature read. On a level change that is the one that looks for
        /// the new limits, right before the fans are handed back.
        /// </summary>
        internal void JustBeforeTheHandover(Action action) => Telemetry.BeforeRead = _ =>
        {
            Telemetry.BeforeRead = null;
            action();
        };

        /// <summary>
        /// Fails single calls. A read gives up at its first failed call, so each failed call is
        /// one failed read.
        /// </summary>
        internal void FailNextCalls(int count)
        {
            for (int call = 1; call <= count; call++)
            {
                Transport.FailCallNumbers.Add(Transport.Requests.Count + call);
            }
        }

        internal void FailEveryCall() =>
            Transport.AfterRequest = _ => Transport.FailCallNumbers.Add(Transport.Requests.Count);

        internal void LetEverythingWork()
        {
            Transport.AfterRequest = null;
            Transport.FailCallNumbers.Clear();
            Transport.FailWriteNumbers.Clear();
        }

        /// <summary>
        /// Fails after a number of calls counted from the moment both zones are in Auto. The
        /// first of those are the read that confirms the handover.
        /// </summary>
        internal void FailOnceTheLaptopHasTheFans(int afterCalls, bool forGood)
        {
            int calls = 0;
            Transport.AfterRequest = _ =>
            {
                if (Transport.Zone1FanMode != RazerFanMode.Auto ||
                    Transport.Zone2FanMode != RazerFanMode.Auto)
                {
                    return;
                }

                calls++;
                if (forGood ? calls > afterCalls : calls == afterCalls + 1)
                {
                    Transport.FailCallNumbers.Add(Transport.Requests.Count);
                }
            };
        }

        /// <summary>
        /// Other software puts one fan into Manual, once, after a number of calls counted like
        /// those of <see cref="FailOnceTheLaptopHasTheFans"/>.
        /// </summary>
        internal void TakeAFanOnceTheLaptopHasTheFans(int afterCalls, bool fan1)
        {
            int calls = 0;
            Transport.AfterRequest = _ =>
            {
                if (Transport.Zone1FanMode != RazerFanMode.Auto ||
                    Transport.Zone2FanMode != RazerFanMode.Auto ||
                    ++calls <= afterCalls)
                {
                    return;
                }

                Transport.AfterRequest = null;
                if (fan1)
                {
                    Transport.Zone1FanMode = RazerFanMode.Manual;
                }
                else
                {
                    Transport.Zone2FanMode = RazerFanMode.Manual;
                }
            };
        }

        /// <summary>What an earlier service left, before this one has looked.</summary>
        internal void LeaveBehind(
            RazerPerformanceMode mode1,
            bool fan1Manual,
            RazerPerformanceMode mode2,
            bool fan2Manual)
        {
            Transport.Zone1Mode = mode1;
            Transport.Zone1FanMode = fan1Manual ? RazerFanMode.Manual : RazerFanMode.Auto;
            Transport.Zone2Mode = mode2;
            Transport.Zone2FanMode = fan2Manual ? RazerFanMode.Manual : RazerFanMode.Auto;
        }

        /// <summary>Zone 2 leaves what the session set, in one respect.</summary>
        internal void MakeZonesDiffer(bool inFanMode)
        {
            if (inFanMode)
            {
                Transport.Zone2FanMode = RazerFanMode.Auto;
            }
            else
            {
                Transport.Zone2Mode = RazerPerformanceMode.Custom;
            }
        }

        /// <summary>Applies Fixed from idle with these writes failing.</summary>
        internal void FailFixed(params int[] writes)
        {
            Transport.FailWriteNumbers.UnionWith(writes);
            FanControlApplyResult result = Runtime.ApplyFanProfile(Fixed3000);
            Assert.AreEqual(FanControlApplyOutcome.AutoRestorationFailed, result.Outcome);
        }

        internal void AssertFixedIsRemembered()
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Stopped, status.State);
            Assert.AreEqual("Fan/Fixed", status.CurrentProfile);
            Assert.IsNull(status.CurrentEffectiveFanTargetRpm, "No speed was confirmed.");
            Assert.ThrowsException<RuntimeOwnershipException>(Runtime.StartThermalControl);
        }

        internal void AssertFixedIsOverAndCanBeChosenAgain()
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Stopped, status.State);
            Assert.IsNull(status.CurrentProfile);
            Assert.IsNull(status.CurrentEffectiveFanTargetRpm);
            Assert.IsNull(status.LastFailureReason);
            Assert.IsTrue(Runtime.ApplyFanProfile(Fixed3000).Succeeded);
            Assert.AreEqual("Fan/Fixed", Runtime.GetStatus().CurrentProfile);
        }

        /// <summary>Runs the control loop across a stretch of virtual time.</summary>
        internal async Task RunFor(double seconds)
        {
            TimeSpan until = _clock.MonotonicNow + TimeSpan.FromSeconds(seconds);
            while (_clock.MonotonicNow < until && State == RuntimeState.Running)
            {
                _clock.Advance(BladeRuntime.DefaultControlPeriod);
                await Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
            }
        }

        internal void AssertMachineIs(RazerPerformanceMode mode, RazerFanMode fan)
        {
            Assert.AreEqual(mode, Transport.Zone1Mode);
            Assert.AreEqual(mode, Transport.Zone2Mode);
            Assert.AreEqual(fan, Transport.Zone1FanMode);
            Assert.AreEqual(fan, Transport.Zone2FanMode);
        }

        /// <summary>With everything working again, nothing may take the fans.</summary>
        internal void AssertLocked()
        {
            Transport.AfterRequest = null;
            Transport.FailCallNumbers.Clear();
            Telemetry.GpuThermalLimits = Silent;
            RuntimeState state = Runtime.State;
            int writes = Transport.WriteCount;

            AssertRefused(Runtime.StartThermalControl);
            AssertRefused(() => Runtime.ApplyFanProfile(Fixed3000));

            Assert.AreEqual(writes, Transport.WriteCount);
            Assert.AreEqual(state, Runtime.State);
            Assert.IsNotNull(Runtime.GetStatus().EmergencyStatus);
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();

        // After a fault the refusal is an InvalidOperationException, after a completed handover
        // a RuntimeOwnershipException.
        private static void AssertRefused(Action action)
        {
            bool refused = false;
            try
            {
                action();
            }
            catch (Exception exception) when (
                exception is RuntimeOwnershipException or InvalidOperationException)
            {
                refused = true;
            }

            Assert.IsTrue(refused, "The runtime must refuse to take the fans.");
        }
    }
}

/// <summary>With Dynamic, and all that is about one of the two only.</summary>
[TestClass]
public sealed class FailedHandoverTests : FailedHandoverCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    [DataTestMethod]
    [DataRow("emergency, handover not confirmed")]
    [DataRow("Dynamic, handover not confirmed")]
    [DataRow("other software took the fans")]
    public async Task AFaultStillRefusesToReadTheFans(string situation)
    {
        await using Rig rig = await Rig.InSituationAsync(situation);
        rig.LetEverythingWork();
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        int calls = rig.Transport.Requests.Count;

        Assert.ThrowsException<InvalidOperationException>(rig.Runtime.GetFanState);

        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        Assert.AreEqual(calls, rig.Transport.Requests.Count, "Neither read nor written.");
    }

    // --- Stopping ------------------------------------------------------------------------------

    [TestMethod]
    public async Task StoppingDynamicWithAFailingHandoverEndsFaulted()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(1);
        rig.FailEveryCall();

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsFalse(result!.Succeeded);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        Assert.AreEqual(
            "FAN AUTO RESTORATION FAILED",
            rig.Runtime.GetStatus().LastFailureReason);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Manual);
        Assert.AreEqual("1:Balanced", rig.AutoWrites);
    }

    [TestMethod]
    public async Task StoppingFixedWithAFailingHandoverEndsFaulted()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        rig.FailEveryCall();

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsFalse(result!.Succeeded);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        Assert.AreEqual(
            "FAN AUTO RESTORATION FAILED",
            rig.Runtime.GetStatus().LastFailureReason);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Manual);
    }

    [TestMethod]
    public async Task StoppingFixedWithAFailingRestoreEndsFaulted()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        rig.FailOnceTheLaptopHasTheFans(afterCalls: CallsPerRead, forGood: false);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsFalse(result!.Succeeded);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        StringAssert.Contains(result.Message, "reached Auto, but performance restoration failed");
        Assert.IsTrue(result.FinalState!.IsAuto);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
    }

    // --- A Fixed that fails and cannot be taken back -------------------------------------------

    /// <summary>
    /// Writes 3 and 4 are the first fan speed and the return of zone 1 to Auto.
    /// </summary>
    [TestMethod]
    public async Task AFixedThatFailsInManualIsRememberedAndFirmwareEndsIt()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        rig.FailFixed(3, 4);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Manual);
        rig.AssertFixedIsRemembered();

        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);

        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        Assert.IsNull(rig.Runtime.GetStatus().CurrentProfile);
    }

    /// <summary>
    /// Write 5 is the return of zone 2 to Auto, so only zone 1 gets there.
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "stopped")]
    [DataRow(true, DisplayName = "end of the service")]
    public async Task AFixedThatFailsWithOneZoneInAutoIsRememberedAndAStopEndsIt(bool dispose)
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        rig.FailFixed(3, 5);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone2FanMode);
        rig.AssertFixedIsRemembered();

        if (dispose)
        {
            await rig.Runtime.DisposeAsync();
        }
        else
        {
            ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();
            Assert.IsTrue(result!.Succeeded, result.Message);
            Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
            Assert.IsNull(rig.Runtime.GetStatus().CurrentProfile);
        }

        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
    }

    // --- A way out after a Fixed that left one fan in Manual -----------------------------------

    /// <summary>
    /// The first failing write leaves Fixed half applied, the second stops the return to Auto.
    /// Firmware is offered then, and used to be refused because the two fans differ.
    /// </summary>
    [DataTestMethod]
    [DataRow(2, 3, true, DisplayName = "fan 1 left in Manual")]
    [DataRow(3, 5, false, DisplayName = "fan 2 left in Manual")]
    public async Task FirmwareGivesBackASingleFanAndOpensTheRestAgain(
        int failingWrite,
        int failingReturn,
        bool fan1Manual)
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        rig.FailFixed(failingWrite, failingReturn);
        Assert.AreEqual(
            fan1Manual ? RazerFanMode.Manual : RazerFanMode.Auto,
            rig.Transport.Zone1FanMode);
        Assert.AreEqual(
            fan1Manual ? RazerFanMode.Auto : RazerFanMode.Manual,
            rig.Transport.Zone2FanMode);
        rig.AssertFixedIsRemembered();

        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);

        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsNull(status.CurrentProfile);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);
        rig.Runtime.StartThermalControl();
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
    }

    [TestMethod]
    public async Task FirmwareThatFailsForASingleFanCanBeChosenAgain()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        rig.FailFixed(3, 5);
        int writes = rig.Transport.WriteCount;
        rig.Transport.FailWriteNumbers.Add(writes + 1);

        FanControlApplyResult failed = rig.Runtime.ApplyFanProfile(FanControlProfile.Auto);

        Assert.AreEqual(FanControlApplyOutcome.AutoRestorationFailed, failed.Outcome);
        Assert.AreEqual(writes + 1, rig.Transport.WriteCount, "Not on to zone 2.");
        rig.AssertFixedIsRemembered();

        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
    }

    // --- Firmware when the old performance state cannot be put back ----------------------------

    /// <summary>
    /// Fixed changes neither mode nor levels, so a level BladeControl cannot write is still there
    /// and nothing has to be put back.
    /// </summary>
    [TestMethod]
    public async Task FirmwareEndsAFixedWhoseOldLevelCannotBeWritten()
    {
        await using Rig rig = Rig.FixedInOverclock();
        int writes = rig.Transport.WriteCount;

        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);

        Assert.AreEqual("1:Custom 2:Custom", rig.AutoWrites);
        Assert.AreEqual(writes + 2, rig.Transport.WriteCount, "Only the two Auto writes.");
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        Assert.AreEqual(RazerCpuPerformanceLevel.Overclock, rig.Transport.CpuLevel);
        Assert.AreEqual(RazerGpuPerformanceLevel.Low, rig.Transport.GpuLevel);
        Assert.IsFalse(
            rig.Runtime.GetStatus().RecentEvents.OfType<RecoveryResultEvent>().Any(),
            "Nothing was lost, so there is nothing to report.");
        rig.AssertFixedIsOverAndCanBeChosenAgain();
    }

    /// <summary>
    /// Another program changed mode and levels while Fixed was on. The highest levels can be
    /// written, so they come back like any other.
    /// </summary>
    [TestMethod]
    public async Task FirmwarePutsBackTheHighestLevelsFromBeforeFixed()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Boost;
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.High;
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        rig.Transport.Zone1Mode = RazerPerformanceMode.Balanced;
        rig.Transport.Zone2Mode = RazerPerformanceMode.Balanced;
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Low;
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.Low;

        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);

        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        Assert.AreEqual(RazerCpuPerformanceLevel.Boost, rig.Transport.CpuLevel);
        Assert.AreEqual(RazerGpuPerformanceLevel.High, rig.Transport.GpuLevel);
        Assert.IsFalse(rig.Runtime.GetStatus().RecentEvents.OfType<RecoveryResultEvent>().Any());
        rig.AssertFixedIsOverAndCanBeChosenAgain();
    }

    /// <summary>
    /// The old state cannot be written, so the laptop stays in the mode the other program chose.
    /// </summary>
    [TestMethod]
    public async Task FirmwareEndsAFixedAndNamesTheStateItCouldNotPutBack()
    {
        await using Rig rig = Rig.FixedInOverclock();
        rig.Transport.Zone1Mode = RazerPerformanceMode.Balanced;
        rig.Transport.Zone2Mode = RazerPerformanceMode.Balanced;

        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);

        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual("1:Balanced 2:Balanced", rig.AutoWrites);
        RecoveryResultEvent notPutBack = rig.Runtime.GetStatus().RecentEvents
            .OfType<RecoveryResultEvent>()
            .Single();
        Assert.IsFalse(notPutBack.Succeeded);
        StringAssert.Contains(
            notPutBack.Message,
            "Not put back: zone 1 Custom, zone 2 Custom, CPU Overclock, GPU Low.");
        StringAssert.Contains(notPutBack.Message, "Now: zone 1 Balanced, zone 2 Balanced");
        rig.AssertFixedIsOverAndCanBeChosenAgain();
    }

    /// <summary>
    /// Once Auto is confirmed, putting the old state back reads the laptop twice. Neither
    /// reading can undo that the laptop has the fans.
    /// </summary>
    [DataTestMethod]
    [DataRow(1, DisplayName = "the first reading")]
    [DataRow(2, DisplayName = "the second reading")]
    public async Task FirmwareEndsAFixedWhenAReadingFailsAfterAutoWasConfirmed(int failingReading)
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        rig.FailOnceTheLaptopHasTheFans(
            afterCalls: failingReading * CallsPerRead,
            forGood: false);

        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);

        Assert.AreEqual(1, rig.Transport.FailCallNumbers.Count, "The reading was reached.");
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        rig.LetEverythingWork();
        rig.AssertFixedIsOverAndCanBeChosenAgain();
    }

    /// <summary>
    /// The write for the second fan takes effect, but its answer is wrong. Both fans read back
    /// as Auto, and the mode another program changed is put back as after any other handover.
    /// </summary>
    [TestMethod]
    public async Task FirmwareEndsAFixedWhenTheLastAutoWriteReportsAnErrorButWorked()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        rig.Transport.Zone1Mode = RazerPerformanceMode.Balanced;
        rig.Transport.Zone2Mode = RazerPerformanceMode.Balanced;
        rig.Transport.WrongEchoWriteNumbers.Add(rig.Transport.WriteCount + 2);

        FanControlApplyResult result = rig.Runtime.ApplyFanProfile(FanControlProfile.Auto);

        Assert.AreEqual(FanControlApplyOutcome.AutoRestored, result.Outcome);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        rig.AssertFixedIsOverAndCanBeChosenAgain();
    }

    /// <summary>
    /// Other software takes a fan again after Auto was confirmed, and one of the two readings of
    /// the restore shows it. The laptop does not have the fans then, so Fixed is not over.
    /// </summary>
    [DataTestMethod]
    [DataRow(1, true, DisplayName = "fan 1, seen by the first reading")]
    [DataRow(1, false, DisplayName = "fan 2, seen by the first reading")]
    [DataRow(2, true, DisplayName = "fan 1, seen by the second reading")]
    [DataRow(2, false, DisplayName = "fan 2, seen by the second reading")]
    public async Task FirmwareDoesNotEndAFixedWhenAFanIsFoundInManualAgain(
        int reading,
        bool fan1)
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        rig.TakeAFanOnceTheLaptopHasTheFans(afterCalls: reading * CallsPerRead, fan1);

        Exception? refusal = null;
        try
        {
            _ = rig.Runtime.ApplyFanProfile(FanControlProfile.Auto);
        }
        catch (Exception exception)
        {
            refusal = exception;
        }

        Assert.AreEqual(
            RazerFanMode.Manual,
            fan1 ? rig.Transport.Zone1FanMode : rig.Transport.Zone2FanMode,
            "The reading was reached.");
        Assert.IsNotNull(refusal, "Firmware must not be reported as done.");
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual("Fan/Fixed", status.CurrentProfile);
        Assert.IsFalse(
            status.FixedProtection.IsWatching,
            "The laptop had both fans, so the watch is over.");
        Assert.IsFalse(status.RecentEvents.OfType<RecoveryResultEvent>().Any());
        if (reading == 2)
        {
            Assert.AreEqual(RuntimeState.Faulted, status.State);
            return;
        }

        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        rig.AssertFixedIsOverAndCanBeChosenAgain();
    }

    // --- A new stop after a handover that was not confirmed ------------------------------------

    [DataTestMethod]
    [DataRow(false, DisplayName = "Fixed")]
    [DataRow(true, DisplayName = "Dynamic")]
    public async Task EachNewStopTriesAFailedHandoverOnceMore(bool dynamic)
    {
        await using Rig rig = Rig.Holding(dynamic);
        rig.FailEveryCall();

        for (int stop = 1; stop <= 3; stop++)
        {
            ThermalSessionResult? failed = await rig.Runtime.StopThermalControlAsync();
            Assert.IsFalse(failed!.Succeeded);
            Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
            Assert.AreEqual(
                string.Join(" ", Enumerable.Repeat("1:Balanced", stop)),
                rig.AutoWrites,
                "One try for each stop, and not on to zone 2.");
        }

        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Manual);
        rig.LetEverythingWork();
        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        Assert.IsNull(rig.Runtime.GetStatus().LastFailureReason);
        Assert.IsNull(rig.Runtime.GetStatus().CurrentProfile);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        StringAssert.EndsWith(rig.AutoWrites, "1:Balanced 1:Silent 2:Silent");

        int writes = rig.Transport.WriteCount;
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.AreEqual(writes, rig.Transport.WriteCount, "Nothing is left to hand back.");
        rig.Runtime.StartThermalControl();
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
    }

    /// <summary>Writes 3 and 4 are the first fan speed and the return of zone 1 to Auto.</summary>
    [TestMethod]
    public async Task AStopTriesAgainAfterADynamicThatFailedToStart()
    {
        await using Rig rig = new(RazerPerformanceMode.Silent, Silent);
        rig.Transport.FailWriteNumbers.UnionWith([3, 4]);
        Assert.ThrowsException<InvalidOperationException>(rig.Runtime.StartThermalControl);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Manual);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        Assert.AreEqual("1:Silent 1:Silent 2:Silent", rig.AutoWrites);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
    }

    /// <summary>
    /// The end of the service asks twice, first through the dispatcher and then in the runtime.
    /// That is one request.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, false, 1, DisplayName = "Fixed, never stopped before")]
    [DataRow(true, false, 1, DisplayName = "Dynamic, never stopped before")]
    [DataRow(false, true, 2, DisplayName = "Fixed, after a failed stop")]
    [DataRow(true, true, 2, DisplayName = "Dynamic, after a failed stop")]
    public async Task TheEndOfTheServiceTriesOnceInAll(bool dynamic, bool stopFirst, int tries)
    {
        await using Rig rig = Rig.Holding(dynamic);
        rig.FailEveryCall();
        if (stopFirst)
        {
            _ = await rig.Runtime.StopThermalControlAsync();
        }

        await rig.EndTheService();

        Assert.AreEqual(
            string.Join(" ", Enumerable.Repeat("1:Balanced", tries)),
            rig.AutoWrites);
    }

    [DataTestMethod]
    [DataRow(false, DisplayName = "Fixed")]
    [DataRow(true, DisplayName = "Dynamic")]
    public async Task TheEndOfTheServiceGivesTheFansBackAfterAFailedStop(bool dynamic)
    {
        await using Rig rig = Rig.Holding(dynamic);
        rig.FailEveryCall();
        _ = await rig.Runtime.StopThermalControlAsync();
        rig.LetEverythingWork();

        await rig.EndTheService();

        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        Assert.AreEqual("1:Balanced 1:Silent 2:Silent", rig.AutoWrites);
    }

    /// <summary>The laptop has the fans, so there is no handover left to try.</summary>
    [TestMethod]
    public async Task AFailedRestoreAfterAConfirmedHandoverIsNotTriedAgain()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        rig.FailOnceTheLaptopHasTheFans(afterCalls: CallsPerRead, forGood: false);
        _ = await rig.Runtime.StopThermalControlAsync();
        rig.LetEverythingWork();
        int calls = rig.Transport.Requests.Count;

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();
        await rig.EndTheService();

        Assert.IsFalse(result!.Succeeded);
        Assert.AreEqual(calls, rig.Transport.Requests.Count, "Neither read nor written.");
    }

    // --- What the status says about a new stop -------------------------------------------------

    /// <summary>
    /// For every kind of fault, and for the states without one: the status says beforehand
    /// whether a stop writes, and then the stop is made.
    /// </summary>
    [DataTestMethod]
    [DataRow("Dynamic, handover not confirmed", "Faulted", true)]
    [DataRow("Fixed, handover not confirmed", "Faulted", true)]
    [DataRow("emergency, handover not confirmed", "Faulted", true)]
    [DataRow("start failed, handover not confirmed", "Faulted", true)]
    [DataRow("start failed, laptop has the fans", "Faulted", false)]
    [DataRow("Dynamic stopped, mode not restored", "Faulted", false)]
    [DataRow("Fixed stopped, mode not restored", "Faulted", false)]
    [DataRow("Firmware chosen, mode not restored", "Faulted", false)]
    [DataRow("other software took the fans", "Faulted", false)]
    [DataRow("emergency, laptop has the fans", "EmergencyHandoff", false)]
    [DataRow("Fixed failed and could not be taken back", "Stopped", true)]
    [DataRow("Fixed is on", "Stopped", true)]
    [DataRow("Dynamic runs", "Running", true)]
    [DataRow("nothing was started", "Stopped", false)]
    public async Task TheStatusSaysWhetherANewStopWouldHandOver(
        string situation,
        string state,
        bool expected)
    {
        await using Rig rig = await Rig.InSituationAsync(situation);
        rig.LetEverythingWork();
        RuntimeStatusDto status = RuntimeIpcDtoMapper.ToSummaryDto(rig.Runtime.GetStatus());
        Assert.AreEqual(state, status.State);
        int writes = rig.Transport.WriteCount;

        _ = await rig.Runtime.StopThermalControlAsync();

        Assert.AreEqual(expected, rig.Transport.WriteCount > writes, "What the stop did.");
        Assert.AreEqual(expected, status.StopWouldHandOver, "What the status said before.");

        writes = rig.Transport.WriteCount;
        Assert.IsFalse(rig.Runtime.GetStatus().StopWouldHandOver, "Nothing is left to hand back.");
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.AreEqual(writes, rig.Transport.WriteCount);
    }

    /// <summary>
    /// The start wrote something, failed, and gave the fans back. A Stop has nothing to do then.
    /// </summary>
    [TestMethod]
    public async Task AStopAfterAStartThatGaveTheFansBackKeepsTheReason()
    {
        await using Rig rig = await Rig.InSituationAsync("start failed, laptop has the fans");
        rig.LetEverythingWork();
        string? reason = rig.Runtime.GetStatus().LastFailureReason;
        StringAssert.StartsWith(reason, "Thermal session start failed: ");
        int calls = rig.Transport.Requests.Count;

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsFalse(result!.Succeeded);
        Assert.AreEqual(NothingWasHandedOver, result.Message);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        Assert.AreEqual(reason, rig.Runtime.GetStatus().LastFailureReason);
        Assert.AreEqual(calls, rig.Transport.Requests.Count, "Neither read nor written.");
    }

    /// <summary>
    /// An emergency handed the fans over in Balanced, and the read before Silent was put back found
    /// one fan in Manual again. A Stop writes nothing, but the status keeps what it says. Write 5 is
    /// the first new fan speed after the start.
    /// </summary>
    [TestMethod]
    public async Task AStopKeepsInTheStatusThatALaterReadDidNotConfirmAuto()
    {
        await using Rig rig = Rig.Holding(dynamic: true);
        rig.Transport.FailWriteNumbers.Add(5);
        rig.TakeAFanOnceTheLaptopHasTheFans(afterCalls: CallsPerRead, fan1: true);
        rig.Telemetry.FixedCpuTemperature = Kind.CpuForAFanWrite;
        await rig.RunFor(20);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone1FanMode);
        int calls = rig.Transport.Requests.Count;

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        const string Sentence =
            "Both fans were read in Auto, but a later read did not confirm it.";
        Assert.AreEqual(Sentence, result!.Message);
        Assert.IsFalse(result.NothingToHandOver);
        Assert.AreEqual(Sentence, rig.Runtime.GetStatus().LastFailureReason);
        Assert.AreEqual(calls, rig.Transport.Requests.Count, "Neither read nor written.");
    }

    /// <summary>A stop that fails again leaves the same way out as before.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "Fixed")]
    [DataRow(true, DisplayName = "Dynamic")]
    public async Task TheStatusOffersANewStopForAsLongAsNoneWorked(bool dynamic)
    {
        await using Rig rig = Rig.Holding(dynamic);
        rig.FailEveryCall();
        for (int stop = 1; stop <= 3; stop++)
        {
            _ = await rig.Runtime.StopThermalControlAsync();
            Assert.IsTrue(rig.Runtime.GetStatus().StopWouldHandOver, $"After stop {stop}.");
        }
    }

    // --- A second Fixed that fails -------------------------------------------------------------

    /// <summary>
    /// Writes 1 to 4 are the first Fixed, 5 is the first speed of the second.
    /// </summary>
    [TestMethod]
    public async Task ASecondFixedThatEndsInAutoAlsoEndsTheFirst()
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
        rig.Transport.FailWriteNumbers.Add(5);

        FanControlApplyResult result = rig.Runtime.ApplyFanProfile(
            FanControlProfile.Fixed(new FanRpm(4000), new FanRpm(4000)));

        Assert.AreEqual(FanControlApplyOutcome.AutoRestored, result.Outcome);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsNull(status.CurrentProfile);
        Assert.IsNull(status.CurrentEffectiveFanTargetRpm);
        rig.Runtime.StartThermalControl();
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
    }

    // --- Left behind when the service starts ---------------------------------------------------

    /// <summary>
    /// A handover that got only one zone to Auto leaves this. Refusing it kept the service from
    /// ever starting again, with the other fan at its old speed.
    /// </summary>
    [DataTestMethod]
    [DataRow((byte)0x00, true, false, DisplayName = "Balanced, fan 1")]
    [DataRow((byte)0x00, false, true, DisplayName = "Balanced, fan 2")]
    [DataRow((byte)0x04, true, false, DisplayName = "Custom, fan 1")]
    [DataRow((byte)0x04, false, true, DisplayName = "Custom, fan 2")]
    [DataRow((byte)0x05, true, false, DisplayName = "Silent, fan 1")]
    [DataRow((byte)0x05, false, true, DisplayName = "Silent, fan 2")]
    public async Task AStartGivesBackASingleFanAndKeepsTheMode(
        byte modeValue,
        bool fan1Manual,
        bool fan2Manual)
    {
        var mode = new RazerPerformanceMode(modeValue);
        await using Rig rig = new(mode, Silent);
        rig.LeaveBehind(mode, fan1Manual, mode, fan2Manual);

        Assert.IsTrue(rig.Runtime.InitializeHost(), rig.Runtime.GetStatus().LastFailureReason);
        Assert.IsTrue(rig.Runtime.InitializeHost(), "Asking again must not recover again.");

        rig.AssertMachineIs(mode, RazerFanMode.Auto);
        Assert.AreEqual($"1:{mode} 2:{mode}", rig.AutoWrites);
        Assert.AreEqual(2, rig.Transport.WriteCount);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsTrue(status.LastRazerWatchdogState!.IsKnownAuto);
        Assert.IsTrue(status.RecentEvents.OfType<RecoveryResultEvent>().Single().Succeeded);

        rig.Runtime.StartThermalControl();
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
    }

    /// <summary>With two modes there is no single one to keep, so both zones get Balanced.</summary>
    [DataTestMethod]
    [DataRow(true, false, DisplayName = "fan 1")]
    [DataRow(false, true, DisplayName = "fan 2")]
    [DataRow(true, true, DisplayName = "both fans")]
    public async Task AStartGivesFansBackInBalancedWhenTheModesDiffer(
        bool fan1Manual,
        bool fan2Manual)
    {
        await using Rig rig = new(RazerPerformanceMode.Silent, Silent);
        rig.LeaveBehind(
            RazerPerformanceMode.Silent,
            fan1Manual,
            RazerPerformanceMode.Custom,
            fan2Manual);

        Assert.IsTrue(rig.Runtime.InitializeHost(), rig.Runtime.GetStatus().LastFailureReason);

        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual("1:Balanced 2:Balanced", rig.AutoWrites);
    }

    [DataTestMethod]
    [DataRow(true, false, DisplayName = "fan 1")]
    [DataRow(false, true, DisplayName = "fan 2")]
    public async Task AStartThatCannotGiveASingleFanBackEndsFaulted(
        bool fan1Manual,
        bool fan2Manual)
    {
        await using Rig rig = new(RazerPerformanceMode.Silent, Silent);
        rig.LeaveBehind(
            RazerPerformanceMode.Silent,
            fan1Manual,
            RazerPerformanceMode.Silent,
            fan2Manual);
        rig.Transport.FailWriteNumbers.Add(1);

        Assert.IsFalse(rig.Runtime.InitializeHost());
        Assert.IsFalse(rig.Runtime.InitializeHost());

        Assert.AreEqual("1:Silent", rig.AutoWrites, "Tried once, and not on to zone 2.");
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State);
        StringAssert.Contains(status.LastFailureReason, "ORPHANED MANUAL MODE RECOVERY FAILED");
    }

    [DataTestMethod]
    [DataRow((byte)0x07, true, (byte)0x07, true, DisplayName = "unknown mode, both fans in Manual")]
    [DataRow((byte)0x07, true, (byte)0x07, false, DisplayName = "unknown mode, fan 1 in Manual")]
    [DataRow((byte)0x07, false, (byte)0x05, true, DisplayName = "zone 1 unknown, fan 2 in Manual")]
    [DataRow((byte)0x05, true, (byte)0x07, false, DisplayName = "zone 2 unknown, fan 1 in Manual")]
    [DataRow((byte)0x07, false, (byte)0x07, false, DisplayName = "unknown mode, no fan in Manual")]
    [DataRow((byte)0x05, false, (byte)0x04, false, DisplayName = "modes differ, no fan in Manual")]
    public async Task AStartInAnyOtherStateIsRefusedWithoutAWrite(
        byte mode1,
        bool fan1Manual,
        byte mode2,
        bool fan2Manual)
    {
        await using Rig rig = new(RazerPerformanceMode.Silent, Silent);
        rig.LeaveBehind(
            new RazerPerformanceMode(mode1),
            fan1Manual,
            new RazerPerformanceMode(mode2),
            fan2Manual);

        Assert.IsFalse(rig.Runtime.InitializeHost());

        Assert.AreEqual(0, rig.Transport.WriteCount);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State);
        StringAssert.Contains(status.LastFailureReason, "not a safe known Auto state");
    }

    /// <summary>An empty answer reads as Auto, but never as a mode that is not known.</summary>
    [DataTestMethod]
    [DataRow(true, 1, DisplayName = "performance mode, first look")]
    [DataRow(true, 2, DisplayName = "performance mode, second look")]
    [DataRow(false, 1, DisplayName = "fan mode, first look")]
    [DataRow(false, 2, DisplayName = "fan mode, second look")]
    public async Task AnUnknownModeInOneOfTwoLooksRefusesTheStart(bool inPerformance, int look)
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced, Balanced);
        if (inPerformance)
        {
            rig.Transport.Zone1Mode = new RazerPerformanceMode(0x07);
        }
        else
        {
            rig.Transport.Zone1FanMode = new RazerFanMode(0x02);
        }

        rig.Transport.EmptyAnswerCallNumbers.UnionWith(
            Enumerable.Range(look == 1 ? 3 : 1, 2));

        Assert.IsFalse(rig.Runtime.InitializeHost());

        Assert.AreEqual(0, rig.Transport.WriteCount);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State);
        StringAssert.Contains(status.LastFailureReason, "Unknown(0x");
    }

    // --- Nothing to hand over ------------------------------------------------------------------

    [TestMethod]
    public void ALaptopAlreadyInAutoIsNotWrittenToEvenInAnUnknownMode()
    {
        var transport = new StatefulPerformanceTransport(
            new RazerPerformanceMode(0x07),
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Low);
        var device = new RazerThermalControlDevice(new RazerClient(transport));

        ThermalControlOperationResult result = device.ReturnToFirmwareAuto();

        Assert.AreEqual(0, transport.WriteCount);
        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.IsTrue(result.AutoActive);
        Assert.IsFalse(result.AnyWriteAttempted);
        Assert.IsTrue(result.FinalState!.IsAuto);
    }
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedFailedHandoverTests : FailedHandoverCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
