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
[TestClass]
public sealed class FailedHandoverTests
{
    /// <summary>How many calls one full read of the laptop takes.</summary>
    private const int CallsPerRead = 6;

    private static readonly GpuThermalLimits Balanced = FakeRuntimeTelemetry.BalancedGpuLimits;
    private static readonly GpuThermalLimits Silent = FakeRuntimeTelemetry.ReferenceGpuLimits;

    private static readonly FanControlProfile Fixed3000 =
        FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000));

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
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.LoseTheLimitsForGood();
        rig.JustBeforeTheHandover(() => rig.FailNextCalls(failingReads));

        PerformanceApplyResult result =
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        Assert.AreEqual(autoWrites, rig.AutoWrites);
        rig.AssertLocked();
    }

    [TestMethod]
    public async Task ALevelChangeWhoseHandoverFailsEndsFaultedAndLocked()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.LoseTheLimitsForGood();
        rig.JustBeforeTheHandover(rig.FailEveryCall);

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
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
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(4);
        rig.FailNextCalls(failingReads);
        await rig.RunFor(2);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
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
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(4);
        rig.MakeZonesDiffer(inFanMode);
        await rig.RunFor(2);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual("1:Balanced 2:Balanced", rig.AutoWrites);
        rig.AssertLocked();
    }

    [TestMethod]
    public async Task AHandoverThatFailsInTheLoopEndsFaultedAndLocked()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(4);
        rig.FailEveryCall();
        await rig.RunFor(2);

        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Manual);
        Assert.AreEqual("1:Balanced", rig.AutoWrites, "Tried once, and not on to zone 2.");
        rig.AssertLocked();
    }

    // --- After Auto is confirmed ---------------------------------------------------------------

    /// <summary>The laptop has the fans by then, whatever becomes of its performance mode.</summary>
    [TestMethod]
    public async Task ARestoreThatCannotStartDoesNotUndoAConfirmedHandover()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.LoseTheLimitsForGood();
        rig.FailOnceTheLaptopHasTheFans(afterCalls: CallsPerRead, forGood: false);

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        Assert.AreEqual(1, rig.Transport.FailCallNumbers.Count, "The restore was reached.");
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        rig.AssertLocked();
    }

    /// <summary>
    /// The restore reads, and then neither its write nor any later read works, so it has no
    /// state of its own to report. The Auto read before it still stands.
    /// </summary>
    [TestMethod]
    public async Task ARestoreThatFailsHalfwayDoesNotUndoAConfirmedHandover()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(4);
        rig.MakeZonesDiffer(inFanMode: false);
        rig.FailOnceTheLaptopHasTheFans(afterCalls: 2 * CallsPerRead, forGood: true);
        await rig.RunFor(2);

        Assert.AreNotEqual(0, rig.Transport.FailCallNumbers.Count, "The restore was reached.");
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        rig.AssertLocked();
    }

    // --- Stopping ------------------------------------------------------------------------------

    [TestMethod]
    public async Task StoppingDynamicWithAFailingHandoverEndsFaulted()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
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
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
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

        Assert.AreEqual(expected, rig.Runtime.State);
        Assert.AreEqual(0, callsByTheWaitingChange, "Neither read nor written.");
        Assert.IsTrue(
            refusal is RuntimeOwnershipException or InvalidOperationException,
            $"Refused, not: {refusal}");
        rig.AssertMachineIs(
            RazerPerformanceMode.Silent,
            expected == RuntimeState.Faulted ? RazerFanMode.Manual : RazerFanMode.Auto);
        rig.AssertLocked();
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

    private sealed class Rig : IAsyncDisposable
    {
        private readonly VirtualRuntimeClock _clock = new();

        internal Rig(RazerPerformanceMode mode, GpuThermalLimits limits)
        {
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

        /// <summary>Every attempt to write Auto, in order, as "zone:performance mode".</summary>
        internal string AutoWrites => string.Join(
            " ",
            Transport.Requests
                .Where(packet =>
                    packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId &&
                    packet.Arguments[3] == RazerFanMode.Auto.Value)
                .Select(packet =>
                    $"{packet.Arguments[1]}:{new RazerPerformanceMode(packet.Arguments[2])}"));

        internal static Rig Running(RazerPerformanceMode mode, GpuThermalLimits limits)
        {
            Rig rig = new(mode, limits);
            rig.Runtime.StartThermalControl();
            return rig;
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

        /// <summary>Runs the control loop across a stretch of virtual time.</summary>
        internal async Task RunFor(double seconds)
        {
            TimeSpan until = _clock.MonotonicNow + TimeSpan.FromSeconds(seconds);
            while (_clock.MonotonicNow < until && Runtime.State == RuntimeState.Running)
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
