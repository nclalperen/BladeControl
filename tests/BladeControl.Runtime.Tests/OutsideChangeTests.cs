using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// What becomes of Dynamic, or of Fixed, when something outside BladeControl changes the mode or a
/// level on a warm laptop.
/// </summary>
/// <remarks>
/// <para>The laptop gets its fans, and nothing is locked: the change is the cause, and not heat.
/// Real heat is still heat, and it locks Dynamic by default. Everything else that such a change does not
/// explain locks both.</para>
/// <para>These drive the production Razer client over a simulated HID device.</para>
/// </remarks>
public abstract class OutsideChangeCases
{
    private protected const string Outside =
        "The mode or a level was changed outside BladeControl. ";

    private protected static readonly RazerPerformanceMode Balanced = RazerPerformanceMode.Balanced;
    private protected static readonly RazerPerformanceMode Silent = RazerPerformanceMode.Silent;
    private protected static readonly RazerPerformanceMode Custom = RazerPerformanceMode.Custom;

    private protected abstract SessionKind Kind { get; }

    // --- The looks at the limits ---------------------------------------------------------------

    [DataTestMethod]
    [DataRow("CPU at 90 C")]
    [DataRow("CPU at 99 C")]
    [DataRow("CPU at 100 C, once")]
    [DataRow("GPU at 80 C")]
    [DataRow("GPU at 88 C")]
    [DataRow("no CPU temperature")]
    [DataRow("no GPU temperature")]
    [DataRow("too old")]
    [DataRow("no limits")]
    public async Task TheLookRightAfterTheChangeDoesNotLock(string trouble)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        switch (trouble)
        {
            case "too old":
                rig.InLook[2] = () => rig.Clock.Advance(TimeSpan.FromSeconds(3));
                break;
            case "no limits":
                rig.LoseTheLimitsForGood();
                break;
            default:
                rig.Looks[2] = trouble switch
                {
                    "CPU at 90 C" => (90, 45),
                    "CPU at 99 C" => (99, 45),
                    "CPU at 100 C, once" => (100, 45),
                    "GPU at 80 C" => (50, 80),
                    "GPU at 88 C" => (50, 88),
                    "no CPU temperature" => (null, 45),
                    _ => (50, null)
                };
                break;
        }

        await rig.RunFor(4);

        await rig.AssertEndedWithoutLock("does not qualify");
    }

    [DataTestMethod]
    [DataRow(false, DisplayName = "no GPU temperature")]
    [DataRow(true, DisplayName = "three looks without limits")]
    public async Task ALookThatConfirmsTheChangeDoesNotLock(bool noLimits)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        rig.Looks[3] = (50, null);
        if (noLimits)
        {
            rig.Looks.Clear();
            rig.DriverNamesNoLimits = true;
        }

        await rig.RunFor(20);

        await rig.AssertEndedWithoutLock();
    }

    // --- Heat in a cycle -----------------------------------------------------------------------

    /// <summary>78 and 79 C are ordinary in Balanced and too much in Silent.</summary>
    [DataTestMethod]
    [DataRow("at once", 78)]
    [DataRow("at once", 79)]
    [DataRow("the driver is late", 78)]
    [DataRow("the driver is late", 79)]
    [DataRow("a look finds no limits", 78)]
    [DataRow("a look finds no limits", 79)]
    public async Task LowerLimitsOfTheNewModeDoNotLock(string when, double gpu)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.Gpu = gpu;
        rig.ChangeOutside(Silent);
        if (when == "the driver is late")
        {
            rig.DriverLimits = FakeRuntimeTelemetry.BalancedGpuLimits;
        }

        rig.DriverNamesNoLimits = when == "a look finds no limits";
        await rig.RunUntilLooks(2);
        if (when == "the driver is late")
        {
            await rig.RunFor(2);
            Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
        }

        rig.DriverLimits = null;
        rig.DriverNamesNoLimits = false;
        await rig.RunFor(10);

        await rig.AssertEndedWithoutLock($"GPU core temperature {(gpu < 79 ? "held" : "reached")}");
    }

    /// <summary>
    /// A shortcut from Silent to Balanced gives the card more power, and it gets warm before the
    /// regular check has seen the change. Only the handover shows it.
    /// </summary>
    [DataTestMethod]
    [DataRow(77)]
    [DataRow(79)]
    [DataRow(88)]
    public async Task HeatBeforeTheCheckHasSeenAChangeUpwardsDoesNotLock(double gpu)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 1, Silent);
        rig.ChangeOutside(Balanced);
        rig.Gpu = gpu;

        await rig.RunFor(2);

        Assert.AreEqual(1, rig.Telemetry.QualificationReads, "No look at the change yet.");
        await rig.AssertEndedWithoutLock("GPU core temperature");
    }

    /// <summary>The low limits still count until the higher ones are confirmed.</summary>
    [DataTestMethod]
    [DataRow(77)]
    [DataRow(88)]
    public async Task HeatWhileTheLowLimitsStillCountDoesNotLock(double gpu)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Silent);
        rig.ChangeOutside(Balanced);
        await rig.RunUntilLooks(2);
        rig.Gpu = gpu;

        await rig.RunFor(2);

        await rig.AssertEndedWithoutLock("GPU core temperature");
    }

    /// <summary>A sleep never excuses heat, so this rule is asked after that of the pause.</summary>
    [TestMethod]
    public async Task HeatAfterASleepAndAChangeDoesNotLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.Clock.Pause(TimeSpan.FromMinutes(2));
        rig.ChangeOutside(Silent);
        rig.Gpu = 78;

        await rig.RunFor(10);

        await rig.AssertEndedWithoutLock("GPU core temperature");
    }

    /// <summary>
    /// Where the sleep explains the ending, the event list names the sleep, also with a CPU that
    /// stands where an emergency begins to count for this one reading.
    /// </summary>
    [DataTestMethod]
    [DataRow(91.0)]
    [DataRow(96.0)]
    [DataRow(100.0)]
    public async Task ASleepIsAskedFirst(double cpu)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.Clock.Pause(TimeSpan.FromMinutes(2));
        rig.ChangeOutside(Silent);
        rig.Looks[2] = (cpu, 45);

        await rig.RunFor(4);

        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State, rig.Describe());
        StringAssert.StartsWith(
            rig.Events.OfType<SessionStoppedEvent>().Single().Message,
            "BladeControl was interrupted for 2 min. ");
        Assert.AreEqual("Pause", rig.EndedBecause);
        rig.AssertNothingSaved();
    }

    // --- Reads that fall into the change -------------------------------------------------------

    [TestMethod]
    public async Task AStateThatCannotBeReadRightAfterTheChangeDoesNotLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        rig.ChangeOutside(Silent);

        // The check takes two calls, and then the whole state is read.
        rig.AtCall(3, rig.FailThisCall);
        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock("could not be read after a change");
    }

    [DataTestMethod]
    [DataRow(true, false, DisplayName = "one half")]
    [DataRow(false, true, DisplayName = "both halves and one fan in Auto")]
    [DataRow(true, true, DisplayName = "one half and one fan in Auto")]
    public async Task ACheckThatFallsIntoTheChangeDoesNotLock(bool oneHalf, bool oneFanInAuto)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        rig.ChangeOutside(Silent);
        if (oneHalf)
        {
            rig.Transport.Zone1Mode = Balanced;
        }

        if (oneFanInAuto)
        {
            rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        }

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock("mismatched or unsafe state");
    }

    /// <summary>Calls 1 and 2 read the modes, 3 to 6 write and read the speeds, 7 and 8 the modes.</summary>
    [DataTestMethod]
    [DataRow(1, "one half")]
    [DataRow(3, "both")]
    [DataRow(7, "one half")]
    [DataRow(8, "both")]
    [DataRow(1, "both, and one fan in Auto")]
    [DataRow(7, "both, and one fan in Auto")]
    [DataRow(7, "both, and both fans in Auto")]
    public async Task AFanWriteThatTheChangeFallsIntoDoesNotLock(int call, string change)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.Cpu = Kind.CpuForAFanWrite;
        rig.AtCall(call, () =>
        {
            rig.ChangeOutside(Silent);
            if (change == "one half")
            {
                rig.Transport.Zone2Mode = Balanced;
            }

            if (change.StartsWith("both, and", StringComparison.Ordinal))
            {
                rig.Transport.Zone2FanMode = RazerFanMode.Auto;
            }

            if (change == "both, and both fans in Auto")
            {
                rig.Transport.Zone1FanMode = RazerFanMode.Auto;
            }
        });

        await rig.RunFor(0.5);

        await rig.AssertEndedWithoutLock("Fan target operation");
    }

    /// <summary>
    /// The change falls between the two halves of the read before the write. Asked once more, the
    /// laptop shows it in both, so the write goes on and the next check takes the change in.
    /// </summary>
    [TestMethod]
    public async Task AChangeBetweenTheHalvesOfTheReadBeforeAFanWriteEndsNothing()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        int writes = rig.Transport.WriteCount;
        rig.Cpu = Kind.CpuForAFanWrite;
        rig.AtCall(2, () => rig.ChangeOutside(Silent));

        await rig.RunFor(0.5);

        Assert.AreEqual(writes + 2, rig.Transport.WriteCount, "Each order was sent once.");
        rig.Cpu = 50;
        await rig.RunUntilLooks(2);
        Assert.IsTrue(rig.IsIn(Silent));
        rig.AssertNothingSaved();
    }

    /// <summary>
    /// Another program sets the mode, and then its own speeds right after the two writes. Only the
    /// speeds make the write fail, but the modes it read show where that comes from.
    /// </summary>
    [TestMethod]
    public async Task AnotherModeAndOtherSpeedsInAFanWriteDoNotLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.Cpu = Kind.CpuForAFanWrite;
        rig.ChangeOutside(Silent);
        rig.AtCall(5, rig.SetOtherSpeeds);

        await rig.RunFor(0.5);

        await rig.AssertEndedWithoutLock("Exact thermal target validation failed");
    }

    /// <summary>Something else has the fans then, so nothing is written, and it is no fault.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "found by the regular check")]
    [DataRow(true, DisplayName = "found by a fan write")]
    public async Task AnotherModeAndBothFansInAutoIsNoFault(bool byFanWrite)
    {
        await using Rig rig = await Rig.RunningFor(Kind, byFanWrite ? 2 : 4.5, Balanced);
        rig.ChangeOutside(Silent);
        rig.Transport.Zone1FanMode = RazerFanMode.Auto;
        rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        rig.Cpu = byFanWrite ? Kind.CpuForAFanWrite : 50;
        int writes = rig.Transport.WriteCount;

        await rig.RunFor(1);

        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual(Silent, rig.Transport.Zone1Mode, "It stays as it was found.");
        await rig.AssertEndedWithoutLock("External ownership change detected");
    }

    // --- Levels, several changes, and a press --------------------------------------------------

    /// <summary>
    /// At 80 C with the GPU on High. The driver names the lower limits at two checks, and from the
    /// second on all of them count.
    /// </summary>
    [DataTestMethod]
    [DataRow("Low")]
    [DataRow("Overclock")]
    public async Task ALevelInsideCustomDoesNotLock(string cpuLevel)
    {
        await using Rig rig = await Rig.RunningFor(
            Kind,
            12,
            Custom,
            RazerGpuPerformanceLevel.High);
        rig.Gpu = 80;
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.Low;
        rig.Transport.CpuLevel = cpuLevel == "Low"
            ? RazerCpuPerformanceLevel.Low
            : RazerCpuPerformanceLevel.Overclock;

        await rig.RunFor(12);

        await rig.AssertEndedWithoutLock("GPU core temperature");
    }

    /// <summary>The first try to read the levels fails, and the next check reads them.</summary>
    [TestMethod]
    public async Task ALevelThatIsReadOnlyAtTheSecondCheckDoesNotLock()
    {
        await using Rig rig = await Rig.RunningFor(
            Kind,
            14.5,
            Custom,
            RazerGpuPerformanceLevel.High);
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.Low;
        rig.AtCall(3, rig.FailThisCall);
        await rig.RunFor(1);
        Assert.AreEqual(1, rig.Transport.FailCallNumbers.Count, "That read was reached.");
        rig.Gpu = 80;

        await rig.RunFor(10);

        await rig.AssertEndedWithoutLock("GPU core temperature");
    }

    /// <summary>A level that was raised, before the check has seen it.</summary>
    [TestMethod]
    public async Task HeatBeforeTheCheckHasSeenAHigherLevelDoesNotLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 1, Custom);
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.High;
        rig.Gpu = 78;

        await rig.RunFor(2);

        await rig.AssertEndedWithoutLock("GPU core temperature");
    }

    [TestMethod]
    public async Task SeveralChangesInARowDoNotLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        await rig.RunUntilLooks(2);
        rig.ChangeOutside(Balanced);
        await rig.RunUntilLooks(3);
        rig.ChangeOutside(Custom);
        await rig.RunUntilLooks(4);
        rig.Gpu = 78;

        await rig.RunFor(5);

        await rig.AssertEndedWithoutLock("GPU core temperature");
    }

    /// <summary>The user asks for the mode that something else has just set.</summary>
    [TestMethod]
    public async Task AChangeThatAPressMeetsFirstDoesNotLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        Assert.AreEqual(
            PerformanceApplyOutcome.NoChangesRequired,
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent).Outcome);
        rig.Gpu = 78;

        await rig.RunFor(2);

        await rig.AssertEndedWithoutLock("GPU core temperature");
    }

    /// <summary>
    /// The press reads two halves that differ, so it is refused before its first write. The next
    /// check finds the change complete.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "the look is hot")]
    [DataRow(false, DisplayName = "the lower limits are crossed")]
    public async Task AChangeThatAPressFallsIntoDoesNotLock(bool byALook)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.Transport.Zone1Mode = Silent;
        int writes = rig.Transport.WriteCount;
        Assert.ThrowsException<PerformanceStateException>(
            () => rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent));
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        rig.ChangeOutside(Silent);
        if (byALook)
        {
            rig.Looks[2] = (91, 45);
        }
        else
        {
            rig.Gpu = 78;
        }

        await rig.RunFor(2);

        await rig.AssertEndedWithoutLock();
    }

    /// <summary>
    /// The first read of the press gets no answer, so it has written nothing, and the change that
    /// the next check finds is still the one from outside.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "of the mode")]
    [DataRow(true, DisplayName = "of the GPU level")]
    public async Task AChangeBeforeAPressWithoutAnAnswerDoesNotLock(bool isALevel)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, isALevel ? Custom : Silent);
        if (isALevel)
        {
            rig.Transport.GpuLevel = RazerGpuPerformanceLevel.High;
        }
        else
        {
            rig.ChangeOutside(Balanced);
        }

        int writes = rig.Transport.WriteCount;
        rig.AtCall(1, rig.FailThisCall);
        Assert.ThrowsException<RazerProtocolException>(
            () => rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced));
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        await rig.RunUntilLooks(2);
        rig.Gpu = 78;

        await rig.RunFor(2);

        await rig.AssertEndedWithoutLock("GPU core temperature held");
    }

    /// <summary>
    /// Nothing has changed, so the look that follows is one after a press, and a CPU that jumps to
    /// 91 C for a moment ends nothing.
    /// </summary>
    [TestMethod]
    public async Task APressWithoutAnAnswerAndAHotLookEndNothing()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.AtCall(1, rig.FailThisCall);
        Assert.ThrowsException<RazerProtocolException>(
            () => rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent));
        rig.Looks[2] = (91, 45);

        await rig.RunUntilLooks(2);
        await rig.RunFor(20);

        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
        rig.AssertNothingSaved();
    }

    // --- What still locks ----------------------------------------------------------------------

    [DataTestMethod]
    [DataRow("CPU at 100 C")]
    [DataRow("CPU at 96 C for the tenth time in the look")]
    [DataRow("CPU at 96 C for the tenth time in the look, after a cycle without a GPU value")]
    [DataRow("CPU at 96 C for the tenth time in the loop")]
    [DataRow("GPU at 89 C in the look")]
    [DataRow("GPU at 89 C")]
    [DataRow("GPU at 93 C, not seen by the check yet")]
    [DataRow("CPU at 100 C after several changes")]
    public async Task RealHeatStillCountsAsHeat(string heat)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 3.5, Balanced);
        switch (heat)
        {
            case "CPU at 96 C for the tenth time in the look":
                // The regular check 10 seconds after the start looks after the ninth reading.
                await rig.RunFor(2);
                int looks = rig.Telemetry.QualificationReads;
                rig.Cpu = 96;
                rig.ChangeOutside(Silent);
                await rig.RunFor(4.5);
                Assert.AreEqual(looks + 1, rig.Telemetry.QualificationReads);
                break;
            case "CPU at 96 C for the tenth time in the look, after a cycle without a GPU value":
                await rig.RunFor(2);
                int looksBefore = rig.Telemetry.QualificationReads;
                rig.Cpu = 96;
                rig.ChangeOutside(Silent);
                await rig.RunFor(4);
                Assert.AreEqual(looksBefore, rig.Telemetry.QualificationReads);
                rig.Gpu = null;
                rig.Looks[looksBefore + 1] = (96, 45);
                await rig.RunFor(0.5);
                break;
            case "GPU at 89 C in the look":
                rig.ChangeOutside(Silent);
                rig.Looks[2] = (50, 89);
                await rig.RunFor(2);
                break;
            case "GPU at 93 C, not seen by the check yet":
                rig.ChangeOutside(Silent);
                rig.Gpu = 93;
                await rig.RunFor(0.5);
                break;
            default:
                rig.ChangeOutside(Silent);
                await rig.RunUntilLooks(2);
                if (heat == "CPU at 100 C after several changes")
                {
                    rig.ChangeOutside(Custom);
                    await rig.RunUntilLooks(3);
                }

                rig.Cpu = heat.StartsWith("CPU at 100 C", StringComparison.Ordinal)
                    ? 100
                    : heat.StartsWith("CPU at 96 C", StringComparison.Ordinal) ? 96 : 50;
                rig.Gpu = heat == "GPU at 89 C" ? 89 : 45;
                await rig.RunFor(6);
                break;
        }

        await rig.AssertEndedByHeat();
    }

    /// <summary>Fewer than ten readings from 95 C are no real heat, also not with the look.</summary>
    [TestMethod]
    public async Task ACpuAtNinetySixForTheNinthTimeInTheLookDoesNotLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 6, Balanced);
        rig.Cpu = 96;
        rig.ChangeOutside(Silent);

        await rig.RunFor(4);

        await rig.AssertEndedWithoutLock("does not qualify");
    }

    /// <summary>
    /// The look has both values, so it is known how hot the laptop is. Only the CPU keeps the new
    /// mode from qualifying, for this one reading.
    /// </summary>
    [DataTestMethod]
    [DataRow(92.0)]
    [DataRow(100.0)]
    public async Task AGoodLookAfterACycleWithoutAGpuValueDoesNotLock(double cpu)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        rig.ChangeOutside(Silent);
        rig.Gpu = null;
        rig.Looks[2] = (cpu, 45);

        await rig.RunFor(0.5);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        await rig.AssertEndedWithoutLock("does not qualify");
    }

    [DataTestMethod]
    [DataRow("CPU")]
    [DataRow("GPU")]
    public async Task ASensorThatFailsInTheCycleAndInTheLookLocks(string sensor)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        rig.ChangeOutside(Silent);
        rig.Cpu = sensor == "CPU" ? null : 50;
        rig.Gpu = sensor == "GPU" ? null : 45;

        await rig.RunFor(0.5);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        rig.AssertLocked("does not qualify");
    }

    [DataTestMethod]
    [DataRow("an unsafe driver")]
    [DataRow("an unclear card")]
    [DataRow("no connection")]
    [DataRow("it throws")]
    public async Task ALookThatFindsSomethingElseWrongLocks(string trouble)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        switch (trouble)
        {
            case "an unsafe driver":
                rig.Telemetry.CpuProviderProvenanceSafe = false;
                break;
            case "an unclear card":
                rig.Telemetry.GpuSelectionDeterministic = false;
                break;
            case "no connection":
                rig.Telemetry.RazerHidAvailable = false;
                break;
            default:
                rig.InLook[2] = () => throw new IOException("injected failure of the look");
                break;
        }

        await rig.RunFor(4);

        rig.AssertLocked(trouble == "it throws" ? "discovery failed" : "does not qualify");
    }

    /// <summary>The look that should confirm the limits finds none, and an unsafe driver.</summary>
    [TestMethod]
    public async Task AnUnsafeDriverInTheConfirmingLookLocks()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        await rig.RunUntilLooks(2);
        rig.Telemetry.CpuProviderProvenanceSafe = false;
        rig.DriverNamesNoLimits = true;

        await rig.RunFor(6);

        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        rig.AssertLocked("no longer available");
    }

    /// <summary>
    /// The second write of the change fails, and so does the first of the undoing. That leaves two
    /// halves that differ, and they are BladeControl's own.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, false, DisplayName = "on its own")]
    [DataRow(true, false, DisplayName = "on top of a change from outside")]
    [DataRow(false, true, DisplayName = "and then a press without an answer")]
    public async Task AChangeMadeHereThatFailsLocks(bool afterOneFromOutside, bool pressAgain)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        if (afterOneFromOutside)
        {
            rig.ChangeOutside(Silent);
            await rig.RunUntilLooks(2);
        }

        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 2);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
        Assert.IsFalse(rig.Runtime.ApplyPerformanceProfile(
            afterOneFromOutside ? PerformanceProfile.Balanced : PerformanceProfile.Silent).Succeeded);
        Assert.AreNotEqual(rig.Transport.Zone1Mode, rig.Transport.Zone2Mode);
        if (pressAgain)
        {
            rig.AtCall(1, rig.FailThisCall);
            Assert.ThrowsException<RazerProtocolException>(
                () => rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced));
        }

        await rig.RunFor(1);

        rig.AssertLocked("mismatched or unsafe state");
    }

    [TestMethod]
    public async Task HeatAfterAChangeMadeHereOnTopOfOneFromOutsideCountsAsHeat()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Custom);
        await rig.RunUntilLooks(2);
        Assert.AreEqual(
            PerformanceApplyOutcome.Applied,
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent).Outcome);
        rig.Gpu = 78;

        await rig.RunFor(2);

        await rig.AssertEndedByHeat("GPU core temperature held");
    }

    /// <summary>A driver that names the low limits late after a press is no change from outside.</summary>
    [TestMethod]
    public async Task ADriverThatIsLateAfterALevelChosenHereIsNoChangeFromOutside()
    {
        await using Rig rig = await Rig.RunningFor(
            Kind,
            12,
            Custom,
            RazerGpuPerformanceLevel.High);
        rig.DriverLimits = FakeRuntimeTelemetry.BalancedGpuLimits;
        Assert.AreEqual(
            PerformanceApplyOutcome.Applied,
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.Low)).Outcome);
        rig.Gpu = 80;
        await rig.RunFor(1);
        rig.DriverLimits = null;

        await rig.RunFor(20);

        await rig.AssertEndedByHeat("GPU core temperature");
    }

    [DataTestMethod]
    [DataRow(false, DisplayName = "found by the regular check")]
    [DataRow(true, DisplayName = "found by a fan write")]
    public async Task OneFanInAutoInTheSessionsOwnModeLocks(bool byFanWrite)
    {
        await using Rig rig = await Rig.RunningFor(Kind, byFanWrite ? 2 : 4.5, Balanced);
        rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        rig.Cpu = byFanWrite ? Kind.CpuForAFanWrite : 50;

        await rig.RunFor(1);

        rig.AssertLocked();
    }

    [TestMethod]
    public async Task OtherSpeedsInAFanWriteInTheSessionsOwnModeLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.Cpu = Kind.CpuForAFanWrite;
        rig.AtCall(5, rig.SetOtherSpeeds);

        await rig.RunFor(0.5);

        rig.AssertLocked();
    }

    [DataTestMethod]
    [DataRow(false, DisplayName = "found by the regular check")]
    [DataRow(true, DisplayName = "found by a fan write")]
    public async Task BothFansInAutoInTheSessionsOwnModeIsAFault(bool byFanWrite)
    {
        await using Rig rig = await Rig.RunningFor(Kind, byFanWrite ? 2 : 4.5, Balanced);
        rig.Transport.Zone1FanMode = RazerFanMode.Auto;
        rig.Transport.Zone2FanMode = RazerFanMode.Auto;
        rig.Cpu = byFanWrite ? Kind.CpuForAFanWrite : 50;

        await rig.RunFor(1);

        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State, rig.Describe());
        Assert.AreEqual(1, rig.Events.OfType<OwnershipLostEvent>().Count());
        Assert.IsNull(rig.EndedBecause);
        rig.AssertNothingSaved();
    }

    /// <summary>A fan write or a check without an answer says nothing about the change.</summary>
    [DataTestMethod]
    [DataRow("a check")]
    [DataRow("a fan write")]
    public async Task NoAnswerLocksAlsoWhileAChangeIsOpen(string what)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        await rig.RunUntilLooks(2);
        if (what == "a fan write")
        {
            rig.Cpu = Kind.CpuForAFanWrite;
            rig.AtCall(3, rig.FailThisCall);
        }
        else
        {
            rig.AtCall(1, rig.FailThisCall);
        }

        await rig.RunFor(6);

        rig.AssertLocked(what == "a check" ? "watchdog read failed" : string.Empty);
    }

    /// <summary>Two faults at once: nothing that was read shows the change.</summary>
    [TestMethod]
    public async Task HeatCountsAsHeatWhenTheFirstReadOfTheHandoverFails()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 1, Silent);
        rig.ChangeOutside(Balanced);
        rig.Gpu = 77;
        await rig.RunFor(1);
        Assert.AreEqual(RuntimeState.Running, rig.State, "Two readings.");
        rig.AtCall(1, rig.FailThisCall);

        await rig.RunFor(0.5);

        Assert.AreEqual(1, rig.Transport.FailCallNumbers.Count, "The handover was reached.");
        await rig.AssertEndedByHeat("GPU core temperature held");
    }

    /// <summary>The first good reading below the limit in force ends it, however warm it is.</summary>
    [TestMethod]
    public async Task HeatLongAfterTheChangeCountsAsHeat()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        rig.Gpu = 74;
        await rig.RunFor(180);
        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
        rig.Gpu = 77;

        await rig.RunFor(2);

        await rig.AssertEndedByHeat("GPU core temperature held");
    }

    /// <summary>
    /// The CPU level moves no GPU limit, so no check ever notices it. It says nothing about a GPU
    /// that gets warm a minute later.
    /// </summary>
    [TestMethod]
    public async Task HeatLongAfterAChangeOfTheCpuLevelCountsAsHeat()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Custom);
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Medium;
        await rig.RunFor(60);
        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
        rig.Gpu = 77;

        await rig.RunFor(2);

        await rig.AssertEndedByHeat("GPU core temperature held");
    }

    /// <summary>
    /// The control loop passes over a reading without the GPU, also when its CPU is cooler, and
    /// ends the session with the tenth one from 95 C. That is real heat.
    /// </summary>
    [TestMethod]
    public async Task ABadReadingBetweenHotOnesDoesNotMakeThemHarmless()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        await rig.RunUntilLooks(2);
        rig.Cpu = 96;
        await rig.RunFor(4);
        (rig.Cpu, rig.Gpu) = (94, null);
        await rig.RunFor(0.5);
        (rig.Cpu, rig.Gpu) = (96, 45);
        await rig.RunFor(0.5);
        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());

        await rig.RunFor(0.5);

        await rig.AssertEndedByHeat("10 consecutive samples");
    }

    /// <summary>A new session knows nothing about a change in the one before.</summary>
    [TestMethod]
    public async Task ANewSessionForgetsTheChange()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, Balanced);
        rig.ChangeOutside(Silent);
        await rig.RunUntilLooks(2);
        _ = await rig.Runtime.StopThermalControlAsync();
        rig.Start();
        rig.Gpu = 78;

        await rig.RunFor(2);

        await rig.AssertEndedByHeat("GPU core temperature held");
    }

    // --- A start that a whole change falls into ------------------------------------------------

    /// <summary>
    /// The start succeeds, because both halves agree. The session begins with the state from
    /// before its writes, so the change is one from outside.
    /// </summary>
    [DataTestMethod]
    [DataRow("downwards")]
    [DataRow("upwards")]
    [DataRow("a level")]
    public async Task HeatAfterAStartThatAWholeChangeFellIntoDoesNotLock(string change)
    {
        await using Rig rig = change switch
        {
            "downwards" => StartWithAChange(Balanced, laptop => laptop.ChangeOutside(Silent)),
            "upwards" => StartWithAChange(Silent, laptop => laptop.ChangeOutside(Balanced)),
            _ => StartWithAChange(
                Custom,
                laptop => laptop.Transport.GpuLevel = RazerGpuPerformanceLevel.High)
        };
        rig.Gpu = 78;

        await rig.RunFor(10);

        await rig.AssertEndedWithoutLock("GPU core temperature held");
    }

    /// <summary>What a Stop puts back follows the change once the first check has found it.</summary>
    [DataTestMethod]
    [DataRow(2, "Balanced", DisplayName = "before the first check")]
    [DataRow(7, "Silent", DisplayName = "after the first check")]
    public async Task AStopAfterAStartThatAWholeChangeFellInto(double seconds, string mode)
    {
        await using Rig rig = StartWithAChange(Balanced, laptop => laptop.ChangeOutside(Silent));
        await rig.RunFor(seconds);
        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());

        Assert.IsTrue((await rig.Runtime.StopThermalControlAsync())!.Succeeded);

        Assert.AreEqual(mode, rig.Transport.Zone1Mode.ToString());
        Assert.AreEqual(mode, rig.Transport.Zone2Mode.ToString());
        rig.AssertNothingSaved();
    }

    /// <summary>
    /// A whole change right after the driver has named the limits (0) and just before each call to
    /// the laptop that a start makes. Whatever becomes of the start, nothing locks, except at the
    /// calls named here, and nothing is a fault.
    /// </summary>
    /// <param name="stillHeat">
    /// Where the change goes to higher limits after the driver has named the low ones, and before
    /// the first read of the mode or the level. No read ever shows the old one, so for BladeControl
    /// the change came before the start.
    /// </param>
    [DataTestMethod]
    [DataRow("down", "")]
    [DataRow("up", "0 1 2 3")]
    [DataRow("a level", "0 1 2 3 4 5 6")]
    public async Task NoCallOfAStartLetsAChangeLock(string change, string stillHeat)
    {
        List<int> countsAsHeat = [];
        List<string> others = [];
        for (int call = 0; call <= CallsOfAStart; call++)
        {
            RazerPerformanceMode before = change switch
            {
                "down" => Balanced,
                "up" => Silent,
                _ => Custom
            };
            await using Rig rig = new(Kind, before) { Gpu = change == "down" ? 78 : 72 };
            Assert.IsTrue(rig.Runtime.InitializeHost());
            if (call == 0)
            {
                rig.InLook[1] = Change;
            }
            else
            {
                rig.AtCall(call, Change);
            }

            string? refusal = rig.TryToStart();
            bool started = rig.State == RuntimeState.Running;
            bool isInTheNewState = change switch
            {
                "down" => rig.IsIn(Silent),
                "up" => rig.IsIn(Balanced),
                _ => rig.Transport.GpuLevel == RazerGpuPerformanceLevel.High
            };
            if (isInTheNewState)
            {
                rig.Gpu = 78;
            }

            await rig.RunFor(12);

            // Heat that is not put down to the change: it locks, or ends it without a lock.
            if (rig.Lock.Saved.Count > 0 || rig.EndedBecause == FixedProtection.Emergency)
            {
                countsAsHeat.Add(call);
            }
            else if (rig.Runtime.State is RuntimeState.Faulted or RuntimeState.EmergencyHandoff ||
                (started && isInTheNewState && rig.EndedBecause != "OutsideChange"))
            {
                others.Add($"{call}: {refusal} {rig.Describe()}");
            }

            void Change()
            {
                switch (change)
                {
                    case "down":
                        rig.ChangeOutside(Silent);
                        break;
                    case "up":
                        rig.ChangeOutside(Balanced);
                        break;
                    default:
                        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.High;
                        break;
                }
            }
        }

        Assert.AreEqual(
            $"Heat at: {stillHeat}. Other trouble: ",
            $"Heat at: {string.Join(" ", countsAsHeat)}. Other trouble: {string.Join(" | ", others)}");
    }

    /// <summary>The start itself shows the change here, and real heat is heat all the same.</summary>
    [DataTestMethod]
    [DataRow("GPU at 89 C")]
    [DataRow("CPU at 100 C")]
    [DataRow("CPU at 96 C ten times")]
    public async Task RealHeatAfterAStartThatShowsAChangeCountsAsHeat(string heat)
    {
        await using Rig rig = Kind.IsFixed
            ? StartWithAChange(Balanced, laptop => laptop.ChangeOutside(Silent), call: 5)
            : StartWithAChange(Silent, laptop => laptop.ChangeOutside(Balanced), call: 5);
        switch (heat)
        {
            case "GPU at 89 C":
                rig.Gpu = 89;
                break;
            case "CPU at 100 C":
                rig.Cpu = 100;
                break;
            default:
                rig.Cpu = 96;
                break;
        }

        await rig.RunFor(6);

        await rig.AssertEndedByHeat();
    }

    [TestMethod]
    public async Task AnOrdinaryStartMakesNoOtherCalls()
    {
        await using Rig rig = new(Kind, Balanced);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        int before = rig.Transport.Requests.Count;

        rig.Start();

        Assert.AreEqual(CallsOfAStart, rig.Transport.Requests.Count - before);
    }

    private int CallsOfAStart => Kind.IsFixed ? 22 : 30;

    /// <summary>
    /// A start into which something else changes the laptop just before one call. If no other is
    /// named, that is its first read after its writes: call 17 for Fixed and 25 for Dynamic.
    /// </summary>
    private protected Rig StartWithAChange(
        RazerPerformanceMode mode,
        Action<Rig> change,
        int? call = null)
    {
        Rig rig = new(Kind, mode);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(call ?? (Kind.IsFixed ? 17 : 25), () => change(rig));
        rig.Start();
        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
        return rig;
    }

    // --- The handover --------------------------------------------------------------------------

    /// <summary>
    /// The number of readings from the change on, and every try to write Auto or a level. The rule
    /// writes nothing by itself, so these are the ones from before it.
    /// </summary>
    [DataTestMethod]
    [DataRow("the look is hot", 2, "1:Silent 2:Silent")]
    [DataRow("the limits are crossed", 5, "1:Silent 2:Silent")]
    [DataRow("the check has not seen it", 3, "1:Balanced 2:Balanced 1:Silent 2:Silent")]
    [DataRow("the check has not seen a level", 3, "1:Custom 2:Custom GPU:Low")]
    [DataRow("the halves differ", 1, "1:Balanced 2:Balanced")]
    [DataRow("a fan write sees it", 1, "1:Balanced 2:Balanced")]
    [DataRow("the state cannot be read", 1, "1:Silent 2:Silent 1:Balanced 2:Balanced")]
    public async Task TheHandoverIsTheSameAsBeforeTheRule(
        string ending,
        int readings,
        string writes)
    {
        bool byHeat = ending.StartsWith("the check has not seen", StringComparison.Ordinal);
        bool byFanWrite = ending == "a fan write sees it";
        await using Rig rig = await Rig.RunningFor(
            Kind,
            byHeat || byFanWrite ? 1 : 4.5,
            ending switch
            {
                "the check has not seen it" => Silent,
                "the check has not seen a level" => Custom,
                _ => Balanced
            });
        int before = rig.Telemetry.ControlReads;
        switch (ending)
        {
            case "the look is hot":
                rig.ChangeOutside(Silent);
                rig.Looks[2] = (91, 45);
                break;
            case "the limits are crossed":
                rig.ChangeOutside(Silent);
                rig.Gpu = 78;
                break;
            case "the check has not seen it":
                rig.ChangeOutside(Balanced);
                rig.Gpu = 77;
                break;
            case "the check has not seen a level":
                rig.Transport.GpuLevel = RazerGpuPerformanceLevel.High;
                rig.Gpu = 77;
                break;
            case "the halves differ":
                rig.Transport.Zone2Mode = Silent;
                break;
            case "a fan write sees it":
                rig.Transport.Zone2Mode = Silent;
                rig.Cpu = Kind.CpuForAFanWrite;
                break;
            default:
                rig.ChangeOutside(Silent);
                rig.AtCall(3, rig.FailThisCall);
                break;
        }

        await rig.RunFor(3);

        Assert.AreNotEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(writes, rig.AutoAndLevelWrites);
        Assert.AreEqual(readings, rig.Telemetry.ControlReads - before);
    }

    /// <summary>Not locked, and every Stop is one more try. BladeControl makes none by itself.</summary>
    [TestMethod]
    public async Task WithoutAnAnswerEveryStopTriesAgainAndNobodyByItself()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5, Balanced);
        rig.ChangeOutside(Silent);
        rig.LoseTheLimitsForGood();
        rig.InLook[2] = rig.FailEveryCall;
        int writes = rig.Transport.WriteCount;

        await rig.RunFor(1);

        Assert.AreEqual(writes + 1, rig.Transport.WriteCount, "One try.");
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State, rig.Describe());
        Assert.IsNull(status.EmergencyStatus);
        StringAssert.StartsWith(
            status.LastFailureReason,
            $"{Outside}{Kind.Name} ended, but it is not confirmed that the laptop has the fans. " +
            "Stop tries again. Nothing is locked. ");
        StringAssert.Contains(status.LastFailureReason, "does not qualify");
        Rig.AssertItDoesNotDenyItsWrites(status.LastFailureReason!);
        Assert.AreEqual(
            status.LastFailureReason,
            rig.Events.OfType<SessionStoppedEvent>().Single().Message);
        Assert.AreEqual(0, rig.Events.OfType<EmergencyHandoffEvent>().Count());
        Assert.AreEqual("OutsideChange", rig.EndedBecause);
        Assert.IsTrue(status.StopWouldHandOver);
        Assert.IsFalse(rig.Runtime.TriesByItself);
        await rig.Runtime.HandOverByItselfAsync(CancellationToken.None);
        Assert.AreEqual(writes + 1, rig.Transport.WriteCount, "Nobody tries by itself.");
        rig.AssertNothingSaved();

        for (int stop = 2; stop <= 3; stop++)
        {
            Assert.IsFalse((await rig.Runtime.StopThermalControlAsync())!.Succeeded);
            Assert.AreEqual(writes + stop, rig.Transport.WriteCount);
            Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State, rig.Describe());
        }

        rig.LetEverythingWork();
        Assert.IsTrue((await rig.Runtime.StopThermalControlAsync())!.Succeeded);

        rig.AssertNothingSaved();
        await rig.AssertAStopChangesNothing();
        await rig.AssertItStartsAgain();
    }

    private protected sealed class Rig : IAsyncDisposable
    {
        private bool _isLook;
        private int _looksSeen;

        internal Rig(
            SessionKind kind,
            RazerPerformanceMode mode,
            RazerGpuPerformanceLevel? gpuLevel = null)
        {
            Kind = kind;
            Transport = new StatefulPerformanceTransport(
                mode,
                RazerCpuPerformanceLevel.Low,
                gpuLevel ?? RazerGpuPerformanceLevel.Low);
            Telemetry = new FakeRuntimeTelemetry(Clock)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                StampsBeforeReading = true,
                BeforeRead = _ => SetSensors(),
                DuringRead = _ => ActDuringLook(),
                AnswerLimitQuestion = NamedByTheDriver
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(
                    Transport,
                    new SequentialTransactionIdSource(),
                    new RecordingFanObservationDelay())),
                new SharedTestOwnershipGate(),
                Clock,
                emergencyLock: Lock,
                heatLocksDynamic: kind.HeatLocksDynamic);
            Runtime.EventPublished += Events.Add;
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SessionKind Kind { get; }

        internal SavedLock Lock { get; } = new();

        internal List<RuntimeEvent> Events { get; } = [];

        /// <summary>See <see cref="SessionKind.StateOf"/>.</summary>
        internal RuntimeState State => Kind.StateOf(Runtime);

        /// <summary>What the CPU sensor says from now on. Null when it says nothing.</summary>
        internal double? Cpu { get; set; } = 50;

        /// <summary>What the GPU sensor says from now on. Null when it says nothing.</summary>
        internal double? Gpu { get; set; } = 45;

        internal bool DriverNamesNoLimits { get; set; }

        /// <summary>What a driver that is late names instead of the limits of the laptop.</summary>
        internal GpuThermalLimits? DriverLimits { get; set; }

        /// <summary>
        /// Other temperatures for single looks at the limits, by number. The start takes the
        /// first.
        /// </summary>
        internal Dictionary<int, (double? Cpu, double? Gpu)> Looks { get; } = [];

        /// <summary>What happens inside single looks at the limits, by number.</summary>
        internal Dictionary<int, Action> InLook { get; } = [];

        internal string? EndedBecause => Kind.EndedBecause(Runtime);

        /// <summary>
        /// Every attempt to write Auto or a level, in order, as "zone:performance mode" and
        /// "chip:level".
        /// </summary>
        internal string AutoAndLevelWrites => string.Join(
            " ",
            Transport.Requests
                .Where(packet =>
                    packet.CommandId == RazerCommands.WriteBackPerformanceLevelCommandId ||
                    (packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId &&
                     packet.Arguments[3] == RazerFanMode.Auto.Value))
                .Select(DescribeWrite));

        private static string DescribeWrite(RazerPacket packet)
        {
            byte value = packet.Arguments[2];
            return packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId
                ? $"{packet.Arguments[1]}:{new RazerPerformanceMode(value)}"
                : packet.Arguments[1] == (byte)RazerPerformanceCluster.Gpu
                    ? $"GPU:{new RazerGpuPerformanceLevel(value)}"
                    : $"CPU:{new RazerCpuPerformanceLevel(value)}";
        }

        internal void Start() => Kind.Start(Runtime);

        /// <summary>Starts it where that may be refused, and says why it was.</summary>
        internal string? TryToStart()
        {
            try
            {
                if (!Kind.IsFixed)
                {
                    Runtime.StartThermalControl();
                    return null;
                }

                FanControlApplyResult result = Runtime.ApplyFanProfile(SessionKind.Fixed2000);
                return result.Succeeded ? null : result.Verification.Message;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return exception.Message;
            }
        }

        internal bool IsIn(RazerPerformanceMode mode) =>
            Transport.Zone1Mode == mode && Transport.Zone2Mode == mode;

        internal static async Task<Rig> RunningFor(
            SessionKind kind,
            double seconds,
            RazerPerformanceMode mode,
            RazerGpuPerformanceLevel? gpuLevel = null)
        {
            Rig rig = new(kind, mode, gpuLevel);
            rig.Start();
            await rig.RunFor(seconds);
            Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
            return rig;
        }

        /// <summary>Changes the mode the way a keyboard shortcut does: fan mode untouched.</summary>
        internal void ChangeOutside(RazerPerformanceMode mode)
        {
            Transport.Zone1Mode = mode;
            Transport.Zone2Mode = mode;
        }

        /// <summary>A card without known limits is not asked again, so the next look ends it.</summary>
        internal void LoseTheLimitsForGood()
        {
            DriverNamesNoLimits = true;
            Telemetry.GpuName = "Fake GPU";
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

        /// <summary>Has both fans at a speed that no test asks for.</summary>
        internal void SetOtherSpeeds() => Transport.Fan1Rpm = Transport.Fan2Rpm = 2500;

        internal void FailThisCall() => Transport.FailCallNumbers.Add(Transport.Requests.Count);

        internal void FailEveryCall() => Transport.AfterRequest = _ => FailThisCall();

        internal void LetEverythingWork()
        {
            Transport.AfterRequest = null;
            Transport.FailCallNumbers.Clear();
            Transport.FailWriteNumbers.Clear();
            Telemetry.CpuProviderProvenanceSafe = true;
            Telemetry.GpuSelectionDeterministic = true;
            Telemetry.RazerHidAvailable = true;
            Telemetry.GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName;
            DriverNamesNoLimits = false;
            DriverLimits = null;
            Looks.Clear();
            InLook.Clear();
            (Cpu, Gpu) = (50, 45);
        }

        /// <summary>Runs the control loop across a stretch of virtual time.</summary>
        internal async Task RunFor(double seconds)
        {
            TimeSpan until = Clock.MonotonicNow + TimeSpan.FromSeconds(seconds);
            while (Clock.MonotonicNow < until && State == RuntimeState.Running)
            {
                Clock.Advance(BladeRuntime.DefaultControlPeriod);
                await Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
            }
        }

        /// <summary>Runs until the limits have been looked at this often, start included.</summary>
        internal async Task RunUntilLooks(int count)
        {
            for (int cycle = 0; cycle < 60 && Telemetry.QualificationReads < count; cycle++)
            {
                await RunFor(0.5);
            }

            Assert.AreEqual(count, Telemetry.QualificationReads, Describe());
            Assert.AreEqual(RuntimeState.Running, State, Describe());
        }

        internal string Describe()
        {
            RuntimeStatus status = Runtime.GetStatus();
            return $"{status.State}; {status.FixedProtection}; {status.DynamicEnding}; " +
                $"emergency: {status.EmergencyStatus ?? "none"}; " +
                $"failure: {status.LastFailureReason ?? "none"}";
        }

        internal void AssertNothingSaved() =>
            Assert.AreEqual(0, Lock.Saved.Count, string.Join(" | ", Lock.Saved));

        /// <summary>All of what the rule promises, up to a new start that works.</summary>
        internal async Task AssertEndedWithoutLock(string technicalReason = "")
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Stopped, status.State, Describe());
            Assert.IsNull(status.LastFailureReason);
            Assert.IsNull(status.EmergencyStatus);
            Assert.IsNull(status.CurrentProfile);
            Assert.IsFalse(status.StopWouldHandOver);
            Assert.IsFalse(status.FixedProtection.IsWatching);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode);
            Assert.AreEqual(Transport.Zone1Mode, Transport.Zone2Mode);
            AssertNothingSaved();
            AssertNoEmergencyInTheEvents();
            string line = Events.OfType<SessionStoppedEvent>().Single().Message;
            StringAssert.StartsWith(
                line,
                $"{Outside}{Kind.Name} ended and the laptop has the fans. Nothing is locked. " +
                $"The laptop is in {Transport.Zone1Mode}. ");
            StringAssert.Contains(line, technicalReason);
            AssertItDoesNotDenyItsWrites(line);
            Assert.AreEqual("OutsideChange", EndedBecause);
            await AssertAStopChangesNothing();
            await AssertItStartsAgain();
        }

        /// <summary>Reasons that are worded for a refused start end with "No SET was sent."</summary>
        internal static void AssertItDoesNotDenyItsWrites(string line) =>
            Assert.IsFalse(
                line.Contains("No SET ", StringComparison.Ordinal) &&
                line.Contains("was sent", StringComparison.Ordinal),
                line);

        private void AssertNoEmergencyInTheEvents()
        {
            foreach (RuntimeEvent item in Events)
            {
                Assert.IsFalse(
                    item is EmergencyHandoffEvent or OwnershipLostEvent ||
                    item is ThermalDecisionEvent { Decision.EmergencyAuto: true } ||
                    item.Message.Contains("emergency", StringComparison.OrdinalIgnoreCase) ||
                    item.Message.Contains("RESTORATION FAILED", StringComparison.Ordinal),
                    $"{item.Kind}: {item.Message}");
            }
        }

        internal async Task AssertAStopChangesNothing()
        {
            string before = Describe();
            int calls = Transport.Requests.Count;
            int events = Events.Count;

            Assert.IsNull(await Runtime.StopThermalControlAsync());

            Assert.AreEqual(before, Describe());
            Assert.AreEqual(calls, Transport.Requests.Count);
            Assert.AreEqual(events, Events.Count);
        }

        internal async Task AssertItStartsAgain()
        {
            LetEverythingWork();
            Start();
            await RunFor(20);
            Assert.AreEqual(RuntimeState.Running, State, Describe());
        }

        /// <summary>
        /// Heat ended it, and not the change from outside. The laptop has the fans. It is locked
        /// only where heat locks.
        /// </summary>
        internal async Task AssertEndedByHeat(string reason = "")
        {
            if (Kind.HeatLocks)
            {
                AssertLocked(reason);
                return;
            }

            Kind.AssertEndedByHeat(Runtime);
            AssertNothingSaved();
            Assert.AreEqual(0, Events.OfType<EmergencyHandoffEvent>().Count());
            string line = Events.OfType<SessionStoppedEvent>().Last().Message;
            StringAssert.StartsWith(line, Kind.HeatEndedIt);
            StringAssert.Contains(line, reason);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode);
            await AssertAStopChangesNothing();
            await AssertItStartsAgain();
        }

        /// <summary>Locked until Windows restarts.</summary>
        internal void AssertLocked(string reason = "")
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.EmergencyHandoff, status.State, Describe());
            StringAssert.Contains(status.EmergencyStatus, reason);
            Assert.AreEqual(1, Lock.Saved.Count);
            Assert.AreEqual(1, Events.OfType<EmergencyHandoffEvent>().Count());
            Assert.IsNull(EndedBecause);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode);
            LetEverythingWork();
            Assert.ThrowsException<RuntimeOwnershipException>(Runtime.StartThermalControl);
            Assert.ThrowsException<RuntimeOwnershipException>(
                () => Runtime.ApplyFanProfile(SessionKind.Fixed2000));
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();

        private GpuThermalLimits? NamedByTheDriver()
        {
            if (DriverNamesNoLimits)
            {
                return null;
            }

            bool high = Transport.Zone1Mode == Balanced ||
                (Transport.Zone1Mode == Custom &&
                 Transport.GpuLevel != RazerGpuPerformanceLevel.Low);
            return DriverLimits ?? (high
                ? FakeRuntimeTelemetry.BalancedGpuLimits
                : FakeRuntimeTelemetry.ReferenceGpuLimits);
        }

        private void SetSensors()
        {
            _isLook = Telemetry.QualificationReads != _looksSeen;
            _looksSeen = Telemetry.QualificationReads;
            (double? cpu, double? gpu) = _isLook && Looks.TryGetValue(_looksSeen, out var look)
                ? look
                : (Cpu, Gpu);
            Telemetry.MissingCpu = cpu is null;
            Telemetry.MissingGpu = gpu is null;
            Telemetry.FixedCpuTemperature = cpu;
            Telemetry.FixedGpuTemperature = gpu;
            Telemetry.GpuThermalLimits = NamedByTheDriver();
            if (Telemetry.GpuThermalLimits is null)
            {
                Telemetry.GpuThermalLimitDiagnostic =
                    "the two readings match no known limits. No SET was sent.";
            }
        }

        private void ActDuringLook()
        {
            if (_isLook && InLook.Remove(_looksSeen, out Action? inLook))
            {
                inLook();
            }
        }
    }

    private protected sealed class SavedLock : IEmergencyLock
    {
        internal List<string> Saved { get; } = [];

        public string? Read() => null;

        public void Save(string reason) => Saved.Add(reason);
    }
}

/// <summary>With Dynamic.</summary>
[TestClass]
public sealed class OutsideChangeTests : OutsideChangeCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    /// <summary>
    /// The change falls between the writes of the start and the read after them, which is call 25.
    /// It ends like a start that is refused.
    /// </summary>
    [DataTestMethod]
    [DataRow("one half")]
    [DataRow("both, and one fan in Auto")]
    [DataRow("both, and other speeds")]
    public async Task AStartThatTheChangeFallsIntoIsRefused(string change)
    {
        await using Rig rig = new(Kind, Balanced);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(25, () =>
        {
            rig.Transport.Zone2Mode = Silent;
            rig.Transport.Zone1Mode = change == "one half" ? Balanced : Silent;
            if (change == "both, and one fan in Auto")
            {
                rig.Transport.Zone1FanMode = RazerFanMode.Auto;
            }

            if (change == "both, and other speeds")
            {
                rig.SetOtherSpeeds();
            }
        });

        ThermalPreflightException refusal =
            Assert.ThrowsException<ThermalPreflightException>(rig.Runtime.StartThermalControl);

        StringAssert.StartsWith(
            refusal.Message,
            $"{Outside}Dynamic did not start and the laptop has the fans. Nothing is locked. " +
            "The laptop is in Balanced. ");
        Rig.AssertItDoesNotDenyItsWrites(refusal.Message);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State, rig.Describe());
        StringAssert.EndsWith(status.LastStartRejectionReason, refusal.Message);
        Assert.IsNull(status.LastFailureReason);
        Assert.IsNull(status.EmergencyStatus);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        rig.AssertNothingSaved();
        await rig.AssertAStopChangesNothing();
        await rig.AssertItStartsAgain();
    }

    /// <summary>In the mode of the start that is a failed start, as ever.</summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "one fan in Auto")]
    [DataRow(true, DisplayName = "other speeds")]
    public async Task AStartThatFailsInItsOwnModeIsAFault(bool otherSpeeds)
    {
        await using Rig rig = new(Kind, Balanced);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(25, () =>
        {
            if (otherSpeeds)
            {
                rig.SetOtherSpeeds();
            }
            else
            {
                rig.Transport.Zone2FanMode = RazerFanMode.Auto;
            }
        });

        Assert.ThrowsException<InvalidOperationException>(rig.Runtime.StartThermalControl);

        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State, rig.Describe());
        rig.AssertNothingSaved();
    }
}

/// <summary>With Dynamic and the switch for its lock off.</summary>
[TestClass]
public sealed class SwitchedOffOutsideChangeTests : OutsideChangeCases
{
    private protected override SessionKind Kind => SessionKind.DynamicWithoutTheLock;
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedOutsideChangeTests : OutsideChangeCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;

    /// <summary>
    /// Twelve calls read before the four writes. Choosing Fixed has its own answer, and has never
    /// locked for this.
    /// </summary>
    [TestMethod]
    public async Task AFixedThatTheChangeFallsIntoIsTakenBack()
    {
        await using Rig rig = new(Kind, Balanced);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(17, () => rig.Transport.Zone2Mode = Silent);

        FanControlApplyResult result = rig.Runtime.ApplyFanProfile(SessionKind.Fixed2000);

        Assert.AreEqual(FanControlApplyOutcome.AutoRestored, result.Outcome);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State, rig.Describe());
        rig.AssertNothingSaved();
        await rig.AssertItStartsAgain();
    }

    /// <summary>
    /// The change falls between the read that allows Fixed and the one before its writes. Once the
    /// limits are confirmed and the GPU was read below them, it is over.
    /// </summary>
    [TestMethod]
    public async Task HeatLongAfterAStartThatShowsAChangeCountsAsHeat()
    {
        await using Rig rig = StartWithAChange(
            Balanced,
            laptop => laptop.ChangeOutside(Silent),
            call: 5);
        rig.Gpu = 70;
        await rig.RunFor(12);
        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
        rig.Gpu = 78;

        await rig.RunFor(2);

        await rig.AssertEndedByHeat("GPU core temperature held");
    }

    /// <summary>Its writes began in the new mode, so that is what a Stop puts back.</summary>
    [TestMethod]
    public async Task AStopAfterAStartThatShowsAChangeKeepsIt()
    {
        await using Rig rig = StartWithAChange(
            Balanced,
            laptop => laptop.ChangeOutside(Silent),
            call: 5);
        await rig.RunFor(2);

        Assert.IsTrue((await rig.Runtime.StopThermalControlAsync())!.Succeeded);

        Assert.IsTrue(rig.IsIn(Silent));
        rig.AssertNothingSaved();
    }
}
