using BladeControl.Razer;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// The two ways out of Fixed, a Stop and Firmware, when the laptop falls asleep in the middle.
/// </summary>
/// <remarks>
/// <para>Either the laptop has its fans afterwards, or the next Stop tries again. Neither may end
/// in an error that only a new start of the service clears, and nothing is ever locked. Without a
/// pause everything ends as <see cref="FailedHandoverTests"/> says.</para>
/// <para>These drive the production Razer client over a simulated HID device, with a simulated
/// clock.</para>
/// </remarks>
[TestClass]
public sealed class FixedWayOutTests
{
    /// <summary>How a way out ends that was cut in one exchange with the laptop.</summary>
    public enum End
    {
        /// <summary>As without a pause: the laptop has the fans, and Fixed is over.</summary>
        Usual,

        /// <summary>The same, but the event list says that it was interrupted.</summary>
        Over,

        /// <summary>The last answer is not both fans in Auto. A fault, and Stop tries again.</summary>
        TriesAgain,

        /// <summary>Firmware failed and both fans stayed in Manual, so Fixed is still on.</summary>
        StillOn
    }

    private const string Interrupted2Min = "BladeControl was interrupted for 2 min. ";

    private const string OverSentence =
        "Fixed ended and the laptop has the fans. Nothing is locked. ";

    private const string TriesAgainSentence =
        "Fixed ended, but it is not confirmed that the laptop has the fans. Stop tries again. " +
        "Nothing is locked. ";

    private static readonly TimeSpan TwoMinutes = TimeSpan.FromMinutes(2);

    private static readonly FanControlProfile Fixed3000 =
        FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000));

    // --- Every exchange with the laptop --------------------------------------------------------

    /// <summary>
    /// The laptop is in Silent. Six reads, two writes and six reads give the fans back. Six reads,
    /// the writes that are needed and six reads put the performance state back. Nothing has to be
    /// written there, unless something else has changed the mode while Fixed was on.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, false, 26)]
    [DataRow(true, false, 26)]
    [DataRow(false, true, 28)]
    [DataRow(true, true, 28)]
    public async Task TheTableBelowHasEveryExchange(bool firmware, bool modeChanged, int exchanges)
    {
        await using Rig rig = Rig.InFixed(modeChanged);
        int calls = rig.Transport.Requests.Count;

        await rig.GiveBack(firmware);

        Assert.AreEqual(exchanges, rig.Transport.Requests.Count - calls);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    /// <summary>
    /// The laptop falls asleep in one exchange, which then fails. Afterwards it either answers
    /// again at once, or it stays silent.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, false, false, 1, 6, End.Usual, DisplayName = "Stop: the read before it")]
    [DataRow(false, false, false, 7, 8, End.TriesAgain, DisplayName = "Stop: the two writes")]
    [DataRow(false, false, false, 9, 14, End.Usual, DisplayName = "Stop: the read that confirms it")]
    [DataRow(false, false, false, 15, 26, End.Over, DisplayName = "Stop: the two reads for the mode")]
    [DataRow(false, false, true, 1, 14, End.TriesAgain, DisplayName = "Stop, silent: until Auto is confirmed")]
    [DataRow(false, false, true, 15, 26, End.Over, DisplayName = "Stop, silent: after that")]
    [DataRow(false, true, false, 1, 6, End.Usual, DisplayName = "Stop, other mode: the read before it")]
    [DataRow(false, true, false, 7, 8, End.TriesAgain, DisplayName = "Stop, other mode: the two writes")]
    [DataRow(false, true, false, 9, 14, End.Usual, DisplayName = "Stop, other mode: the read that confirms it")]
    [DataRow(false, true, false, 15, 28, End.Over, DisplayName = "Stop, other mode: putting it back")]
    [DataRow(false, true, true, 1, 14, End.TriesAgain, DisplayName = "Stop, other mode, silent: until Auto is confirmed")]
    [DataRow(false, true, true, 15, 20, End.Over, DisplayName = "Stop, other mode, silent: before the mode is written")]
    [DataRow(false, true, true, 21, 28, End.TriesAgain, DisplayName = "Stop, other mode, silent: from that write on")]
    [DataRow(true, false, false, 1, 7, End.StillOn, DisplayName = "Firmware: up to the first write")]
    [DataRow(true, false, false, 8, 8, End.TriesAgain, DisplayName = "Firmware: the second write")]
    [DataRow(true, false, false, 9, 26, End.Usual, DisplayName = "Firmware: after them")]
    [DataRow(true, false, true, 1, 6, End.StillOn, DisplayName = "Firmware, silent: the read before it")]
    [DataRow(true, false, true, 7, 14, End.TriesAgain, DisplayName = "Firmware, silent: until Auto is confirmed")]
    [DataRow(true, false, true, 15, 26, End.Usual, DisplayName = "Firmware, silent: after that")]
    [DataRow(true, true, false, 1, 7, End.StillOn, DisplayName = "Firmware, other mode: up to the first write")]
    [DataRow(true, true, false, 8, 8, End.TriesAgain, DisplayName = "Firmware, other mode: the second write")]
    [DataRow(true, true, false, 9, 20, End.Usual, DisplayName = "Firmware, other mode: before the mode is written")]
    [DataRow(true, true, false, 21, 28, End.Over, DisplayName = "Firmware, other mode: from that write on")]
    [DataRow(true, true, true, 1, 6, End.StillOn, DisplayName = "Firmware, other mode, silent: the read before it")]
    [DataRow(true, true, true, 7, 14, End.TriesAgain, DisplayName = "Firmware, other mode, silent: until Auto is confirmed")]
    [DataRow(true, true, true, 15, 20, End.Usual, DisplayName = "Firmware, other mode, silent: before the mode is written")]
    [DataRow(true, true, true, 21, 28, End.TriesAgain, DisplayName = "Firmware, other mode, silent: from that write on")]
    public async Task APauseInAnyExchangeLeavesTheFansBackOrAStopThatTriesAgain(
        bool firmware,
        bool modeChanged,
        bool silentAfterwards,
        int first,
        int last,
        End end)
    {
        foreach ((int minutes, string inWords) in new[] { (2, "2 min"), (480, "8 h") })
        {
            for (int call = first; call <= last; call++)
            {
                await using Rig rig = Rig.InFixed(modeChanged);
                rig.Where = $"Call {call}, {inWords}. ";
                rig.PauseInCall(call, TimeSpan.FromMinutes(minutes), silentAfterwards);

                await rig.GiveBack(firmware);

                Assert.IsTrue(rig.HasSlept, rig.Where);
                rig.AssertEndedAs(end, $"BladeControl was interrupted for {inWords}. ");
                rig.AssertALostModeIsNamed();
                await rig.AssertTheWayOutIsOpen(tryFirmwareFirst: end == End.StillOn && firmware);
            }
        }
    }

    /// <summary>
    /// The laptop falls asleep in any exchange and does not answer for any number of further ones.
    /// Whatever that leaves behind, a Stop ends it once the laptop answers.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, false, DisplayName = "Stop")]
    [DataRow(false, true, DisplayName = "Stop, other mode")]
    [DataRow(true, false, DisplayName = "Firmware")]
    [DataRow(true, true, DisplayName = "Firmware, other mode")]
    public async Task HoweverLongTheLaptopIsSilentAStopEndsFixed(bool firmware, bool modeChanged)
    {
        for (int call = 1; call <= 28; call++)
        {
            for (int silentFor = 1; silentFor <= 20; silentFor++)
            {
                await using Rig rig = Rig.InFixed(modeChanged);
                rig.Where = $"Call {call}, silent for {silentFor}. ";
                rig.PauseInCall(call, TwoMinutes, silentAfterwards: false, silentFor);

                await rig.GiveBack(firmware);

                rig.AssertNothingIsLocked();
                rig.AssertALostModeIsNamed();
                await rig.AssertTheWayOutIsOpen(tryFirmwareFirst: false);
            }
        }
    }

    // --- The last answer of the laptop decides -------------------------------------------------

    /// <summary>
    /// Both fans were read in Auto, and the read that follows shows something else. Nobody may
    /// call that a success.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, "one fan", DisplayName = "Stop, one fan in Manual again")]
    [DataRow(false, "both fans", DisplayName = "Stop, both fans in Manual again")]
    [DataRow(false, "the mode", DisplayName = "Stop, two different modes")]
    [DataRow(true, "one fan", DisplayName = "Firmware, one fan in Manual again")]
    [DataRow(true, "both fans", DisplayName = "Firmware, both fans in Manual again")]
    [DataRow(true, "the mode", DisplayName = "Firmware, two different modes")]
    public async Task ALaterAnswerThatTakesTheConfirmationBackLetsStopTryAgain(
        bool firmware,
        string different)
    {
        await using Rig rig = Rig.InFixed(modeChanged: false);
        rig.AtCall(12, () =>
        {
            rig.Clock.Pause(TwoMinutes);
            rig.AtCall(15 - 12, () =>
            {
                if (different == "the mode")
                {
                    rig.Transport.Zone2Mode = RazerPerformanceMode.Custom;
                    return;
                }

                rig.Transport.Zone2FanMode = RazerFanMode.Manual;
                if (different == "both fans")
                {
                    rig.Transport.Zone1FanMode = RazerFanMode.Manual;
                }
            });
        });

        await rig.GiveBack(firmware);

        rig.AssertEndedAs(End.TriesAgain, Interrupted2Min);
        Assert.AreEqual(
            Interrupted2Min + TriesAgainSentence +
                "Both fans were read in Auto, but a later read did not confirm it.",
            rig.Runtime.GetStatus().LastFailureReason);
        rig.LetEverythingWork();
        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        rig.AssertOverAndFree();
    }

    /// <summary>
    /// The laptop still does not answer at the next Stops, and at the one that works the pause is
    /// long past. That Stop cannot put the mode back, which is no reason to keep the fault.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "after a Stop")]
    [DataRow(true, DisplayName = "after Firmware")]
    public async Task EveryStopTriesAgainUntilTheLaptopHasTheFans(bool firmware)
    {
        await using Rig rig = Rig.InFixed(modeChanged: true);
        rig.PauseInCall(21, TwoMinutes, silentAfterwards: true);
        await rig.GiveBack(firmware);
        rig.AssertEndedAs(End.TriesAgain, Interrupted2Min);

        for (int stop = 1; stop <= 2; stop++)
        {
            rig.Clock.Advance(TimeSpan.FromMinutes(1));
            int writes = rig.Transport.WriteCount;
            ThermalSessionResult? failed = await rig.Runtime.StopThermalControlAsync();
            Assert.IsFalse(failed!.Succeeded);
            Assert.AreEqual(writes + 1, rig.Transport.WriteCount, $"Stop {stop} tries once.");
            Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State);
            Assert.IsTrue(rig.Runtime.GetStatus().StopWouldHandOver);
        }

        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        rig.LetEverythingWork();

        // Both fans are in Auto already, so the first write is the one for the mode.
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 1);
        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        rig.AssertALostModeIsNamed();
        rig.AssertNothingIsLocked();
        rig.LetEverythingWork();
        rig.AssertOverAndFree();
    }

    /// <summary>The end of the service asks twice, and that is one more try.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "after a Stop")]
    [DataRow(true, DisplayName = "after Firmware")]
    public async Task TheEndOfTheServiceTriesOnceMore(bool firmware)
    {
        await using Rig rig = Rig.InFixed(modeChanged: true);
        rig.PauseInCall(21, TwoMinutes, silentAfterwards: true);
        await rig.GiveBack(firmware);
        int writes = rig.Transport.WriteCount;

        await new RuntimeIpcDispatcher(rig.Runtime).DisposeAsync();
        await rig.Runtime.DisposeAsync();

        Assert.AreEqual(writes + 1, rig.Transport.WriteCount);
        rig.AssertNothingSaved();
    }

    /// <summary>The words of the event list, which are the only place that names what happened.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "Stop")]
    [DataRow(true, DisplayName = "Firmware")]
    public async Task TheEventListNamesThePauseAndTheModeThatWasNotPutBack(bool firmware)
    {
        await using Rig rig = Rig.InFixed(modeChanged: true);
        rig.PauseInCall(21, TwoMinutes, silentAfterwards: false);

        await rig.GiveBack(firmware);

        Assert.AreEqual(
            Interrupted2Min + OverSentence +
                "The performance state from before was not put back. " +
                "Not put back: zone 1 Silent, zone 2 Silent, CPU Low, GPU Low. " +
                "Now: zone 1 Balanced, zone 2 Balanced, CPU Low, GPU Low. " +
                "Standalone Manual fan profile reached Auto, but performance restoration failed.",
            rig.Events.OfType<SessionStoppedEvent>().Single().Message);
        Assert.IsFalse(rig.Events.OfType<RecoveryResultEvent>().Any(), "It is said once.");
    }

    /// <summary>
    /// Another program takes fan 1 while Firmware puts the mode back. Firmware undoes its own
    /// write then, with Auto for both fans.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "without a pause")]
    [DataRow(true, DisplayName = "in a pause")]
    public async Task FirmwareNeverPutsAFanIntoManual(bool inAPause)
    {
        await using Rig rig = Rig.InFixed(modeChanged: true);
        int writes = rig.Transport.WriteCount;
        if (inAPause)
        {
            // Six reads, two writes, and six reads that confirm it.
            rig.AtCall(12, () => rig.Clock.Pause(TwoMinutes));
        }

        rig.Transport.DisturbTheChangeTo(
            RazerPerformanceMode.Silent,
            RazerFanMode.Manual,
            fan1: true,
            fan2: false);

        await rig.GiveBack(firmware: true);

        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual(writes + 6, rig.Transport.WriteCount);
        if (inAPause)
        {
            rig.AssertEndedAs(End.Over, Interrupted2Min);
            rig.AssertALostModeIsNamed();
            rig.LetEverythingWork();
            rig.AssertOverAndFree();
            return;
        }

        rig.AssertNothingIsLocked();
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State, rig.Describe());
        StringAssert.StartsWith(
            status.LastFailureReason,
            "Standalone fan-profile performance restoration failed: ");
        Assert.IsFalse(status.StopWouldHandOver);
    }

    // --- Without a pause it ends as ever -------------------------------------------------------

    /// <summary>
    /// A pause counts for 15 seconds after its end. What fails later has nothing to do with it,
    /// and Fixed itself was chosen before the pause.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, 14, true, DisplayName = "Stop, 14 seconds after a pause")]
    [DataRow(false, 16, false, DisplayName = "Stop, 16 seconds after a pause")]
    [DataRow(true, 14, true, DisplayName = "Firmware, 14 seconds after a pause")]
    [DataRow(true, 16, false, DisplayName = "Firmware, 16 seconds after a pause")]
    public async Task AFailureLongerAfterAPauseEndsAsEver(
        bool firmware,
        int secondsAfter,
        bool excused)
    {
        await using Rig rig = Rig.InFixed(modeChanged: true);
        rig.Clock.Pause(TwoMinutes);
        rig.Clock.Advance(TimeSpan.FromSeconds(secondsAfter));
        rig.AtCall(21, rig.FailThisCall);

        await rig.GiveBack(firmware);

        if (excused)
        {
            rig.AssertEndedAs(End.Over, Interrupted2Min);
            return;
        }

        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State);
        Assert.IsFalse(status.StopWouldHandOver);
        StringAssert.StartsWith(
            status.LastFailureReason,
            firmware
                ? "Standalone fan-profile performance restoration failed: "
                : "Standalone Manual fan profile reached Auto, but performance restoration failed.");
        rig.AssertNothingSaved();
    }

    // --- A Fixed that waited for its turn ------------------------------------------------------

    /// <summary>
    /// Fixed was allowed when it was asked for, so only a second look once it is its turn can
    /// refuse it.
    /// </summary>
    [DataTestMethod]
    [DataRow("a start that works", RuntimeState.Running)]
    [DataRow("a start that fails", RuntimeState.Faulted)]
    [DataRow("a Firmware that fails", RuntimeState.Faulted)]
    public async Task AFixedThatWaitedForItsTurnIsNotWrittenAnyMore(
        string behind,
        RuntimeState expected)
    {
        bool firmware = behind == "a Firmware that fails";
        await using Rig rig = firmware
            ? Rig.InFixed(modeChanged: true)
            : new Rig(RazerPerformanceMode.Silent);
        Exception? refusal = null;
        var waiting = new Thread(() =>
        {
            try
            {
                _ = rig.Runtime.ApplyFanProfile(
                    FanControlProfile.Fixed(new FanRpm(4000), new FanRpm(4000)));
            }
            catch (Exception exception)
            {
                refusal = exception;
            }
        })
        {
            IsBackground = true
        };
        int callsOfTheWaitingOne = 0;
        void AskForFixed()
        {
            waiting.Start();
            Assert.IsTrue(
                SpinWait.SpinUntil(
                    () => waiting.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                    TimeSpan.FromSeconds(30)),
                "Fixed must be waiting for its turn.");
        }

        int firstCall = rig.Transport.Requests.Count + 1;
        rig.Transport.AfterRequest = _ =>
        {
            if (Thread.CurrentThread == waiting)
            {
                callsOfTheWaitingOne++;
            }
            else if (firmware && rig.Transport.Requests.Count == firstCall)
            {
                AskForFixed();
            }
        };
        if (firmware)
        {
            // The first two give the fans back, the next ones would restore the mode.
            int writes = rig.Transport.WriteCount;
            rig.Transport.FailWriteNumbers.UnionWith(Enumerable.Range(writes + 3, 10));
            Assert.ThrowsException<InvalidOperationException>(
                () => rig.Runtime.ApplyFanProfile(FanControlProfile.Auto));
        }
        else
        {
            Assert.IsTrue(rig.Runtime.InitializeHost());
            rig.Telemetry.BeforeRead = _ =>
            {
                rig.Telemetry.BeforeRead = null;
                AskForFixed();
            };
            if (expected == RuntimeState.Faulted)
            {
                // Write 3 is the first fan speed. The fans go back to Auto after it.
                rig.Transport.FailWriteNumbers.Add(3);
                Assert.ThrowsException<InvalidOperationException>(
                    rig.Runtime.StartThermalControl);
            }
            else
            {
                rig.Runtime.StartThermalControl();
            }
        }

        Assert.IsTrue(waiting.Join(TimeSpan.FromSeconds(30)));

        Assert.AreEqual(0, callsOfTheWaitingOne, "Neither read nor written.");
        Assert.IsTrue(
            refusal is RuntimeOwnershipException or InvalidOperationException,
            $"Refused, not: {refusal}");
        Assert.AreEqual(expected, rig.Runtime.State);
        RazerFanMode fan = expected == RuntimeState.Running
            ? RazerFanMode.Manual
            : RazerFanMode.Auto;
        Assert.AreEqual(fan, rig.Transport.Zone1FanMode);
        Assert.AreEqual(fan, rig.Transport.Zone2FanMode);
        rig.AssertNothingSaved();
    }

    /// <summary>
    /// The same behind an emergency: the runtime is locked before Fixed gets its turn.
    /// </summary>
    /// <remarks>
    /// A running Dynamic refuses Fixed before it can wait, so the emergency is one from before the
    /// service started. The runtime learns of it when it starts, while a reading of the laptop has
    /// the turn and Fixed waits behind it.
    /// </remarks>
    [TestMethod]
    public async Task AFixedThatWaitedWhileTheRuntimeWasLockedIsNotWrittenAnyMore()
    {
        await using Rig rig = new(RazerPerformanceMode.Silent);
        using var hasTheTurn = new ManualResetEventSlim();
        using var mayGoOn = new ManualResetEventSlim();
        Exception? refusal = null;
        int callsOfTheWaitingOne = 0;
        var reading = new Thread(() => _ = rig.Runtime.GetFanState()) { IsBackground = true };
        var waiting = new Thread(() =>
        {
            try
            {
                _ = rig.Runtime.ApplyFanProfile(Fixed3000);
            }
            catch (Exception exception)
            {
                refusal = exception;
            }
        })
        {
            IsBackground = true
        };
        rig.Transport.AfterRequest = _ =>
        {
            if (Thread.CurrentThread == waiting)
            {
                callsOfTheWaitingOne++;
            }
            else if (Thread.CurrentThread == reading && !hasTheTurn.IsSet)
            {
                hasTheTurn.Set();
                mayGoOn.Wait(TimeSpan.FromSeconds(60));
            }
        };
        rig.Lock.OnRead = () =>
        {
            Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State, "Not locked yet.");
            reading.Start();
            Assert.IsTrue(hasTheTurn.Wait(TimeSpan.FromSeconds(30)));
            waiting.Start();
            Assert.IsTrue(
                SpinWait.SpinUntil(
                    () => waiting.ThreadState.HasFlag(ThreadState.WaitSleepJoin),
                    TimeSpan.FromSeconds(30)),
                "Fixed must be waiting for its turn.");
            return "CPU package temperature reached 100 C.";
        };

        Assert.IsTrue(rig.Runtime.InitializeHost());
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        Assert.IsTrue(waiting.IsAlive, "Still waiting, and the runtime is locked.");
        mayGoOn.Set();

        Assert.IsTrue(reading.Join(TimeSpan.FromSeconds(30)));
        Assert.IsTrue(waiting.Join(TimeSpan.FromSeconds(30)));
        Assert.AreEqual(0, callsOfTheWaitingOne, "Neither read nor written.");
        Assert.IsInstanceOfType<RuntimeOwnershipException>(refusal);
        StringAssert.Contains(refusal!.Message, "while runtime state is EmergencyHandoff");
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        Assert.AreEqual(0, rig.Transport.WriteCount);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    private sealed class Rig : IAsyncDisposable
    {
        internal Rig(RazerPerformanceMode mode)
        {
            Transport = new StatefulPerformanceTransport(
                mode,
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.Low);
            Telemetry = new FakeRuntimeTelemetry(Clock)
            {
                GpuThermalLimits = FakeRuntimeTelemetry.ReferenceGpuLimits,
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                FixedCpuTemperature = 50,
                FixedGpuTemperature = 45
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                Clock,
                emergencyLock: Lock);
            Runtime.EventPublished += Events.Add;
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SavedLock Lock { get; } = new();

        internal List<RuntimeEvent> Events { get; } = [];

        internal bool HasSlept { get; private set; }

        /// <summary>Which of many rounds this is, for a message.</summary>
        internal string Where { get; set; } = string.Empty;

        /// <summary>Fixed is on, chosen in Silent.</summary>
        /// <param name="modeChanged">
        /// Whether something else has set Balanced since, so that there is a mode to put back.
        /// </param>
        internal static Rig InFixed(bool modeChanged)
        {
            Rig rig = new(RazerPerformanceMode.Silent);
            Assert.IsTrue(rig.Runtime.ApplyFanProfile(Fixed3000).Succeeded);
            if (modeChanged)
            {
                rig.Transport.Zone1Mode = RazerPerformanceMode.Balanced;
                rig.Transport.Zone2Mode = RazerPerformanceMode.Balanced;
            }

            return rig;
        }

        /// <summary>One of the two ways out. Firmware may throw, a Stop may not.</summary>
        internal async Task GiveBack(bool firmware)
        {
            if (!firmware)
            {
                Assert.IsNotNull(await Runtime.StopThermalControlAsync());
                return;
            }

            try
            {
                _ = Runtime.ApplyFanProfile(FanControlProfile.Auto);
            }
            catch (Exception exception) when (
                exception is not UnitTestAssertException)
            {
                // What it leaves behind is what counts.
            }
        }

        /// <summary>Acts in one call to the laptop, counted from now. The next one is 1.</summary>
        internal void AtCall(int number, Action action)
        {
            int target = Transport.Requests.Count + number;
            Transport.AfterRequest = _ =>
            {
                if (Transport.Requests.Count == target)
                {
                    action();
                }
            };
        }

        /// <summary>The laptop falls asleep in one call, which then fails.</summary>
        internal void PauseInCall(
            int number,
            TimeSpan duration,
            bool silentAfterwards,
            int failingCalls = 1)
        {
            int first = Transport.Requests.Count + number;
            Transport.AfterRequest = _ =>
            {
                int call = Transport.Requests.Count;
                if (call == first)
                {
                    HasSlept = true;
                    Clock.Pause(duration);
                }

                if (call >= first && (silentAfterwards || call < first + failingCalls))
                {
                    FailThisCall();
                }
            };
        }

        internal void FailThisCall() => Transport.FailCallNumbers.Add(Transport.Requests.Count);

        internal void LetEverythingWork()
        {
            Transport.AfterRequest = null;
            Transport.FailCallNumbers.Clear();
            Transport.FailWriteNumbers.Clear();
        }

        internal string Describe()
        {
            RuntimeStatus status = Runtime.GetStatus();
            return $"{Where}{status.State}; profile: {status.CurrentProfile ?? "none"}; " +
                $"failure: {status.LastFailureReason ?? "none"}";
        }

        internal void AssertMachineIs(RazerPerformanceMode mode, RazerFanMode fan)
        {
            Assert.AreEqual(mode, Transport.Zone1Mode, Where);
            Assert.AreEqual(mode, Transport.Zone2Mode, Where);
            Assert.AreEqual(fan, Transport.Zone1FanMode, Where);
            Assert.AreEqual(fan, Transport.Zone2FanMode, Where);
        }

        internal void AssertNothingSaved() =>
            Assert.AreEqual(0, Lock.Saved.Count, string.Join(" | ", Lock.Saved));

        internal void AssertNothingIsLocked()
        {
            Assert.AreNotEqual(RuntimeState.EmergencyHandoff, Runtime.State, Describe());
            Assert.IsNull(Runtime.GetStatus().EmergencyStatus, Describe());
            Assert.IsFalse(Events.OfType<EmergencyHandoffEvent>().Any(), Where);
            AssertNothingSaved();
        }

        internal void AssertEndedAs(End end, string interrupted)
        {
            AssertNothingIsLocked();
            RuntimeStatus status = Runtime.GetStatus();
            string[] lines = Events
                .OfType<SessionStoppedEvent>()
                .Select(item => item.Message)
                .ToArray();
            Assert.AreEqual(
                end == End.TriesAgain ? RuntimeState.Faulted : RuntimeState.Stopped,
                status.State,
                Describe());
            Assert.AreEqual(
                end is End.TriesAgain or End.StillOn,
                status.StopWouldHandOver,
                Describe());
            Assert.AreEqual(
                end == End.StillOn ? "Fan/Fixed" : null,
                status.CurrentProfile,
                Describe());
            switch (end)
            {
                case End.Over:
                    Assert.IsNull(status.LastFailureReason, Describe());
                    Assert.AreEqual(1, lines.Length, Where);
                    StringAssert.StartsWith(lines[0], interrupted + OverSentence, Where);
                    break;

                case End.TriesAgain:
                    Assert.AreEqual(1, lines.Length, Where);
                    StringAssert.StartsWith(lines[0], interrupted + TriesAgainSentence, Where);
                    Assert.AreEqual(lines[0], status.LastFailureReason, Where);
                    break;

                default:
                    Assert.IsNull(status.LastFailureReason, Describe());
                    Assert.IsFalse(
                        lines.Any(line => line.StartsWith(interrupted, StringComparison.Ordinal)),
                        string.Join(" | ", lines));
                    break;
            }
        }

        /// <summary>
        /// Once Fixed is over, a mode that is not the one from before stands in the event list.
        /// </summary>
        internal void AssertALostModeIsNamed()
        {
            RuntimeStatus status = Runtime.GetStatus();
            if (status.State != RuntimeState.Stopped || status.CurrentProfile is not null)
            {
                return;
            }

            Assert.AreEqual(Transport.Zone1Mode, Transport.Zone2Mode, Where);
            AssertMachineIs(Transport.Zone1Mode, RazerFanMode.Auto);
            Assert.AreEqual(
                Transport.Zone1Mode != RazerPerformanceMode.Silent,
                Events.Any(item => item.Message.Contains(
                    "was not put back",
                    StringComparison.Ordinal)),
                Describe());
        }

        /// <summary>
        /// A minute later the laptop answers again. Then one Stop, or one Firmware where Fixed is
        /// still on, ends whatever is left.
        /// </summary>
        internal async Task AssertTheWayOutIsOpen(bool tryFirmwareFirst)
        {
            LetEverythingWork();
            Clock.Advance(TimeSpan.FromMinutes(1));
            bool somethingIsLeft = Runtime.GetStatus().StopWouldHandOver;
            int calls = Transport.Requests.Count;
            if (tryFirmwareFirst)
            {
                Assert.IsTrue(
                    Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded,
                    Describe());
            }
            else
            {
                ThermalSessionResult? result = await Runtime.StopThermalControlAsync();
                Assert.IsFalse(result is { Succeeded: false }, Describe());
            }

            Assert.AreEqual(somethingIsLeft, Transport.Requests.Count > calls, Describe());
            if (somethingIsLeft)
            {
                AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
            }

            AssertOverAndFree();
        }

        /// <summary>Nothing is left to hand back, and everything can be chosen again.</summary>
        internal void AssertOverAndFree()
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Stopped, status.State, Describe());
            Assert.IsNull(status.LastFailureReason, Describe());
            Assert.IsNull(status.CurrentProfile, Describe());
            Assert.IsNull(status.CurrentEffectiveFanTargetRpm, Describe());
            Assert.IsFalse(status.StopWouldHandOver, Describe());
            AssertNothingIsLocked();
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode, Where);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode, Where);
            Assert.IsTrue(Runtime.ApplyFanProfile(Fixed3000).Succeeded, Describe());
            Assert.IsTrue(Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded, Describe());
            Runtime.StartThermalControl();
            Assert.AreEqual(RuntimeState.Running, Runtime.State, Describe());
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }

    private sealed class SavedLock : IEmergencyLock
    {
        internal List<string> Saved { get; } = [];

        /// <summary>What an earlier service saved. Nothing, unless a test says otherwise.</summary>
        internal Func<string?>? OnRead { get; set; }

        public string? Read() => OnRead?.Invoke();

        public void Save(string reason) => Saved.Add(reason);
    }
}
