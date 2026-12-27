using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// What becomes of Dynamic, or of Fixed, when the laptop stands still for a while, as it does when it
/// sleeps.
/// </summary>
/// <remarks>
/// <para>A reading that is cut in two by a sleep is minutes or hours old when it is judged, and a
/// laptop that has just woken may not answer. Neither says that anything is wrong, so neither may
/// lock fan control. Real heat, a sensor that really fails and an error of BladeControl's own
/// still do.</para>
/// <para>These drive the production Razer client over a simulated HID device. The simulated
/// sensors give a reading the time at which it began, as the real session does.</para>
/// </remarks>
public abstract class InterruptionCases
{
    private protected const string Interrupted2Min = "BladeControl was interrupted for 2 min. ";

    private protected static readonly TimeSpan TwoMinutes = TimeSpan.FromMinutes(2);

    private protected static readonly RazerPerformanceMode OnBalanced =
        RazerPerformanceMode.Balanced;

    private protected static readonly RazerPerformanceMode OnSilent = RazerPerformanceMode.Silent;

    private protected abstract SessionKind Kind { get; }

    // --- A pause does not lock: the sensors ----------------------------------------------------

    [DataTestMethod]
    [DataRow(2, 0, "2 min")]
    [DataRow(2, 12, "2 min")]
    [DataRow(480, 0, "8 h")]
    [DataRow(480, 12, "8 h")]
    public async Task AReadingThatIsCutInTwoDoesNotLock(
        int minutesAsleep,
        int secondsUntilTheDriverAnswers,
        string inWords)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.InNextReading = () =>
        {
            rig.Clock.Pause(TimeSpan.FromMinutes(minutesAsleep));
            rig.Clock.Advance(TimeSpan.FromSeconds(secondsUntilTheDriverAnswers));
        };

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock(
            $"BladeControl was interrupted for {inWords}. ",
            "is stale");
    }

    [DataTestMethod]
    [DataRow("CPU", false)]
    [DataRow("GPU", false)]
    [DataRow("both", false)]
    [DataRow("the provider", false)]
    [DataRow("CPU", true, DisplayName = "CPU, Dynamic started after waking")]
    [DataRow("GPU", true, DisplayName = "GPU, Dynamic started after waking")]
    [DataRow("both", true, DisplayName = "both, Dynamic started after waking")]
    [DataRow("the provider", true, DisplayName = "the provider, Dynamic started after waking")]
    public async Task ASensorThatFailsRightAfterWakingDoesNotLock(string sensor, bool startAfter)
    {
        await using Rig rig = new(Kind);
        if (startAfter)
        {
            Assert.IsTrue(rig.Runtime.InitializeHost());
        }
        else
        {
            rig.Start();
            await rig.RunFor(2);
        }

        rig.Clock.Pause(TwoMinutes);
        if (startAfter)
        {
            rig.Start();
        }

        rig.BreakSensor(sensor);
        await rig.RunFor(2);

        await rig.AssertEndedWithoutLock(Interrupted2Min);
    }

    /// <summary>A value from before the pause says nothing about the laptop after it.</summary>
    [DataTestMethod]
    [DataRow(96.0, 45.0)]
    [DataRow(100.0, 45.0)]
    [DataRow(50.0, 90.0)]
    public async Task AHotReadingThatIsCutInTwoDoesNotLock(double cpu, double gpu)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        (rig.Cpu, rig.Gpu) = (cpu, gpu);
        rig.InNextReading = () => rig.Clock.Pause(TwoMinutes);

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock(Interrupted2Min, "is stale");
    }

    /// <summary>
    /// Two readings have to fail. The first one counts, even if only the second one comes later
    /// than 15 seconds after the pause.
    /// </summary>
    [DataTestMethod]
    [DataRow(14.5, false)]
    [DataRow(15, true)]
    public async Task ASensorThatFailsTwiceCountsFromTheFirstTime(
        double secondsWithout,
        bool locks)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        TimeSpan awakeAgain = rig.Clock.MonotonicNow;
        await rig.RunFor(secondsWithout);
        rig.Cpu = null;

        await rig.RunFor(1);

        Assert.IsTrue(rig.Clock.MonotonicNow - awakeAgain > TimeSpan.FromSeconds(15.25));
        if (locks)
        {
            rig.AssertLocked("CPU Package temperature is unavailable");
        }
        else
        {
            await rig.AssertEndedWithoutLock(
                Interrupted2Min,
                "CPU Package temperature is unavailable");
        }
    }

    /// <summary>
    /// A look at the limits missed the GPU temperature 13 seconds after waking. That does not
    /// make a CPU sensor that fails three seconds later a matter of the pause.
    /// </summary>
    [TestMethod]
    public async Task ALookThatFailedOnceDoesNotExcuseASensorThatFailsLater()
    {
        await using Rig rig = new(Kind);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Clock.Pause(TwoMinutes);
        TimeSpan awakeAgain = rig.Clock.MonotonicNow;
        rig.Clock.Advance(TimeSpan.FromSeconds(8));
        rig.Start();
        rig.Looks[2] = (50, null);
        await rig.RunFor(7.5);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        Assert.AreEqual(TimeSpan.FromSeconds(15.5), rig.Clock.MonotonicNow - awakeAgain);
        rig.Cpu = null;

        await rig.RunFor(1);

        rig.AssertLocked("CPU Package temperature is unavailable");
    }

    /// <summary>A slow sensor cannot be told from a waking one in the first seconds.</summary>
    [TestMethod]
    public async Task ASensorThatIsSlowRightAfterWakingDoesNotLock()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        rig.Telemetry.WorkDuration = TimeSpan.FromSeconds(3);

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock(Interrupted2Min, "is stale");
    }

    // --- The regular check ---------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task ARegularCheckThatIsCutDoesNotLock(int call)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5);
        rig.PauseInCall(call);

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock(Interrupted2Min, "Razer watchdog read failed");
    }

    [DataTestMethod]
    [DataRow(true, DisplayName = "in fan mode")]
    [DataRow(false, DisplayName = "in performance mode")]
    public async Task HalvesThatDifferAfterWakingDoNotLock(bool inFanMode)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        rig.MakeZonesDiffer(inFanMode);

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock(Interrupted2Min, "mismatched or unsafe state");
    }

    // --- The looks at the limits ---------------------------------------------------------------

    /// <summary>
    /// A change from outside is examined with a read of the laptop and a look at the limits.
    /// </summary>
    [DataTestMethod]
    [DataRow("the laptop is cut")]
    [DataRow("the look is cut")]
    [DataRow("the look throws")]
    [DataRow("no limits")]
    [DataRow("no GPU temperature")]
    [DataRow("CPU at 91 C")]
    [DataRow("GPU at 81 C")]
    public async Task ALookAfterAChangeFromOutsideDoesNotLockAfterAPause(string trouble)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5);
        rig.ChangeOutside(OnSilent);
        RazerPerformanceMode left = OnSilent;
        switch (trouble)
        {
            // The check reads two halves, and then the full state is read.
            case "the laptop is cut":
                rig.PauseInCall(3);
                left = OnBalanced;
                break;
            case "the look is cut":
                rig.InLook[2] = () => rig.Clock.Pause(TwoMinutes);
                break;
            case "the look throws":
                rig.InLook[2] = () =>
                {
                    rig.Clock.Pause(TwoMinutes);
                    throw new IOException("injected discovery failure");
                };
                break;
            case "no limits":
                rig.Clock.Pause(TwoMinutes);
                rig.LoseTheLimitsForGood();
                break;
            case "no GPU temperature":
                rig.Clock.Pause(TwoMinutes);
                rig.Looks[2] = (50, null);
                break;
            case "CPU at 91 C":
                rig.Clock.Pause(TwoMinutes);
                rig.Looks[2] = (91, 45);
                break;
            default:
                rig.Clock.Pause(TwoMinutes);
                rig.Looks[2] = (50, 81);
                break;
        }

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock(Interrupted2Min, mode: left);
    }

    [DataTestMethod]
    [DataRow(true, DisplayName = "it throws")]
    [DataRow(false, DisplayName = "it finds none")]
    public async Task ASecondLookAtTheLimitsDoesNotLockAfterAPause(bool throws)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5);
        rig.DriverNamesNoLimits = !throws;
        rig.InLook[2] = () =>
        {
            rig.Clock.Pause(TwoMinutes);
            if (throws)
            {
                throw new IOException("injected discovery failure");
            }
        };

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock(Interrupted2Min);
    }

    /// <summary>
    /// 13 and 18 seconds after waking. When a reading fails twice, the first time counts.
    /// </summary>
    [TestMethod]
    public async Task TwoLooksWithoutAGpuTemperatureCountFromTheFirst()
    {
        await using Rig rig = new(Kind);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Clock.Pause(TwoMinutes);
        rig.Clock.Advance(TimeSpan.FromSeconds(8));
        rig.Start();
        rig.Looks[2] = (50, null);
        rig.Looks[3] = (50, null);

        await rig.RunFor(11);

        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        await rig.AssertEndedWithoutLock(Interrupted2Min);
    }

    /// <summary>
    /// 13, 18 and 23 seconds after waking, or without a pause. The driver names no limits, and the
    /// temperatures are good. Here too the first time counts. A hot GPU keeps the pause from
    /// excusing it, but not in Fixed or with the switch off, where heat locks nothing.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, 45, DisplayName = "after a pause")]
    [DataRow(true, 90, DisplayName = "after a pause, with a hot GPU in the last look")]
    [DataRow(false, 45, DisplayName = "without a pause")]
    public async Task ThreeLooksWithoutLimitsCountFromTheFirst(
        bool afterAPause,
        double gpuInTheLastLook)
    {
        bool locks = !afterAPause || (gpuInTheLastLook >= 89 && Kind.HeatLocks);
        await using Rig rig = new(Kind);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        if (afterAPause)
        {
            rig.Clock.Pause(TwoMinutes);
        }

        rig.Clock.Advance(TimeSpan.FromSeconds(8));
        rig.Start();
        rig.DriverNamesNoLimits = true;
        rig.Looks[4] = (50, gpuInTheLastLook);

        await rig.RunFor(16);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        if (locks)
        {
            rig.AssertLocked("no longer available");
        }
        else
        {
            await rig.AssertEndedWithoutLock(Interrupted2Min);
        }
    }

    /// <summary>
    /// Limits nobody knows end Dynamic after a change made in BladeControl too, but after a pause
    /// without a lock.
    /// </summary>
    [TestMethod]
    public async Task ALookAfterAnOwnChangeDoesNotLockAfterAPause()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        await rig.RunFor(1);
        rig.LoseTheLimitsForGood();

        Assert.IsTrue(rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent).Succeeded);

        await rig.AssertEndedWithoutLock(Interrupted2Min, mode: OnSilent);
    }

    /// <summary>A reading that is cut in the look after an own change does not end Dynamic.</summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "in the look")]
    [DataRow(false, DisplayName = "in a write")]
    public async Task AnOwnChangeThatIsCutNeverLocks(bool inTheLook)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        if (inTheLook)
        {
            rig.InLook[2] = () => rig.Clock.Pause(TwoMinutes);
        }
        else
        {
            // Six reads come first. This is the second half of the new mode.
            rig.PauseInCall(8);
        }

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);
        await rig.RunFor(10);

        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
        rig.AssertNothingSaved();
    }

    // --- A fan write ---------------------------------------------------------------------------

    /// <summary>Two reads, two writes, two reads of the speed, two reads of the mode.</summary>
    [DataTestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    [DataRow(5)]
    [DataRow(8)]
    public async Task AFanWriteThatIsCutDoesNotLock(int call)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);
        rig.Cpu = Kind.CpuForAFanWrite;
        rig.PauseInCall(call);

        await rig.RunFor(0.5);

        await rig.AssertEndedWithoutLock(
            Interrupted2Min,
            "Fan target operation",
            mode: OnSilent);
    }

    // --- Both fans found in Auto ---------------------------------------------------------------

    [DataTestMethod]
    [DataRow(true, DisplayName = "a fan write finds it")]
    [DataRow(false, DisplayName = "the regular check finds it")]
    public async Task FansThatTheLaptopHasAfterWakingAreNoFault(bool byFanWrite)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        rig.LaptopTakesTheFans();
        rig.Cpu = byFanWrite ? Kind.CpuForAFanWrite : 50;
        int writes = rig.Transport.WriteCount;

        await rig.RunFor(0.5);

        Assert.AreEqual(writes, rig.Transport.WriteCount, "Nothing is written.");
        await rig.AssertEndedWithoutLock(Interrupted2Min);
    }

    /// <summary>
    /// Without a pause other software has them. The write that finds it out ends as the regular
    /// check does: a fault until the service starts anew, and nothing that outlives it.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "a fan write finds it")]
    [DataRow(false, DisplayName = "the regular check finds it")]
    public async Task FansThatOtherSoftwareTookAreAFaultUntilTheServiceStartsAnew(bool byFanWrite)
    {
        await using Rig rig = await Rig.RunningFor(Kind, byFanWrite ? 2 : 4.5);
        rig.LaptopTakesTheFans();
        rig.Cpu = byFanWrite ? Kind.CpuForAFanWrite : 50;
        int writes = rig.Transport.WriteCount;

        await rig.RunFor(0.5);

        Assert.AreEqual(writes, rig.Transport.WriteCount, "Nothing is written.");
        rig.AssertTakenByOtherSoftware();
    }

    // --- The time of day -----------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(true, DisplayName = "in the look after a change from outside")]
    [DataRow(false, DisplayName = "in the control loop")]
    public async Task AClockThatIsSetForwardInsideAReadingDoesNotLock(bool inALook)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5);
        Action setForward = () => rig.Clock.ClockChange = TimeSpan.FromHours(1);
        if (inALook)
        {
            rig.ChangeOutside(OnSilent);
            rig.InLook[2] = setForward;
        }
        else
        {
            rig.InNextReading = setForward;
        }

        await rig.RunFor(1);

        await rig.AssertEndedWithoutLock(
            "The computer's clock was changed. ",
            "is stale",
            inALook ? OnSilent : OnBalanced);
        Assert.IsFalse(rig.Events.Any(item => item.Message.Contains("interrupted")));
    }

    [DataTestMethod]
    [DataRow("a sensor is slow", "is stale")]
    [DataRow("a sensor fails", "is unavailable")]
    [DataRow("the provider fails", "Telemetry provider failure")]
    [DataRow("too hot", "CPU Package temperature held at or above")]
    [DataRow("GPU too hot in the same reading", "is stale")]
    [DataRow("a hot moment of the CPU in the same reading", "is stale")]
    [DataRow("a value is missing in the same reading", "is stale")]
    public async Task AClockThatWasChangedExcusesNothingElse(string trouble, string reason)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        void SetForward() => rig.Clock.ClockChange = TimeSpan.FromHours(1);
        switch (trouble)
        {
            case "a hot moment of the CPU in the same reading":
                rig.Cpu = 96;
                rig.InNextReading = SetForward;
                break;
            case "GPU too hot in the same reading":
                rig.Gpu = 90;
                rig.InNextReading = SetForward;
                break;
            case "a value is missing in the same reading":
                rig.Gpu = null;
                rig.InNextReading = SetForward;
                break;
            default:
                SetForward();
                break;
        }

        switch (trouble)
        {
            case "a sensor is slow":
                rig.Telemetry.WorkDuration = TimeSpan.FromSeconds(3);
                break;
            case "a sensor fails":
                rig.Cpu = null;
                break;
            case "the provider fails":
                rig.BreakSensor("the provider");
                break;
            case "too hot":
                rig.Cpu = 100;
                break;
        }

        await rig.RunFor(6);

        if (trouble == "too hot")
        {
            await rig.AssertEndedByHeat(reason);
        }
        else if (trouble == "a hot moment of the CPU in the same reading" ||
            (!Kind.HeatLocks && trouble == "GPU too hot in the same reading"))
        {
            // One hot value of the CPU is no trouble, and here heat locks nothing. Only the old
            // reading is left then, and the clock made it.
            await rig.AssertEndedWithoutLock("The computer's clock was changed. ", reason);
        }
        else
        {
            rig.AssertLocked(reason);
        }
    }

    // --- Awake only for a moment ---------------------------------------------------------------

    [DataTestMethod]
    [DataRow(380, true, DisplayName = "readings of 380 ms")]
    [DataRow(0, false, DisplayName = "readings that are never cut")]
    public async Task AwakeForOneSecondInThirtyAllNight(int readingMilliseconds, bool ends)
    {
        await using Rig rig = new(Kind);
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(readingMilliseconds);
        rig.Start();
        await rig.RunFor(5);
        rig.Clock.Nap(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(29));
        TimeSpan morning = rig.Clock.MonotonicNow + TimeSpan.FromHours(8);

        while (rig.Clock.MonotonicNow < morning && rig.State == RuntimeState.Running)
        {
            await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 100);
        }

        int cut = rig.Events
            .OfType<TelemetrySampleEvent>()
            .Count(item => item.AcquisitionDuration > TimeSpan.FromSeconds(2));
        if (ends)
        {
            Assert.AreEqual(1, cut, "The first one that is cut ends Dynamic.");
            rig.AssertStoppedWithoutLock("BladeControl was interrupted for 29 s. ", "is stale");
        }
        else
        {
            Assert.AreEqual(0, cut);
            Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
            rig.AssertNothingSaved();
        }
    }

    // --- Real trouble still locks --------------------------------------------------------------

    [DataTestMethod]
    [DataRow("CPU at 100 C", "CPU Package temperature held at or above")]
    [DataRow("CPU at 96 C", "CPU Package temperature held at or above")]
    [DataRow("GPU at 93 C", "GPU core temperature reached 93")]
    [DataRow("GPU at 90 C", "GPU core temperature held at or above")]
    [DataRow("GPU at 90 C and no CPU value", "CPU Package temperature is unavailable")]
    [DataRow("GPU at 90 C and a fan write fails", "")]
    public async Task HeatRightAfterAPauseIsNotExcused(string trouble, string reason)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        switch (trouble)
        {
            case "CPU at 100 C":
                rig.Cpu = 100;
                break;
            case "CPU at 96 C":
                rig.Cpu = 96;
                break;
            case "GPU at 93 C":
                rig.Gpu = 93;
                break;
            case "GPU at 90 C":
                rig.Gpu = 90;
                break;
            case "GPU at 90 C and no CPU value":
                (rig.Cpu, rig.Gpu) = (null, 90);
                break;
            case "GPU at 90 C and a fan write fails":
                rig.Gpu = 90;
                rig.AtCall(3, rig.FailThisCall);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(trouble), trouble, null);
        }

        await rig.RunFor(6);

        // With a missing value or a failed write as well, heat is not all that is wrong. It keeps
        // the pause from excusing that, but only where heat itself would lock.
        if (!trouble.Contains(" and ", StringComparison.Ordinal))
        {
            await rig.AssertEndedByHeat(reason);
        }
        else if (!Kind.HeatLocks)
        {
            await rig.AssertEndedWithoutLock(Interrupted2Min, reason);
        }
        else
        {
            rig.AssertLocked(reason);
        }
    }

    /// <summary>
    /// The CPU jumps there for a moment under ordinary work, and right after waking as well. That
    /// makes nothing worse and nothing better.
    /// </summary>
    [DataTestMethod]
    [DataRow(95.0, "no GPU value", true)]
    [DataRow(100.0, "no GPU value", true)]
    [DataRow(95.0, "a fan write fails", true)]
    [DataRow(100.0, "a fan write fails", true)]
    [DataRow(100.0, "no GPU value", false)]
    [DataRow(100.0, "a fan write fails", false)]
    public async Task AHotMomentOfTheCpuDoesNotCountAgainstAPause(
        double cpu,
        string trouble,
        bool afterAPause)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        if (afterAPause)
        {
            rig.Clock.Pause(TwoMinutes);
        }

        rig.Cpu = cpu;
        if (trouble == "no GPU value")
        {
            rig.Gpu = null;
        }
        else
        {
            rig.AtCall(3, rig.FailThisCall);
        }

        await rig.RunFor(1);

        if (afterAPause)
        {
            await rig.AssertEndedWithoutLock(Interrupted2Min);
        }
        else
        {
            rig.AssertLocked("");
        }
    }

    /// <summary>
    /// The two readings without a GPU value have a hot CPU as well and count. For an emergency
    /// they do not, so it is their failing that ends the session.
    /// </summary>
    [DataTestMethod]
    [DataRow(7, false)]
    [DataRow(8, true)]
    public async Task ACpuThatStaysHotCountsAgainstAPauseInDynamic(int goodReadings, bool isRealHeat)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);

        // The check that is due looks at the limits, and a look would count as well.
        await rig.RunFor(0.5);
        int looks = rig.Telemetry.QualificationReads;
        rig.Cpu = 96;
        for (int reading = 0; reading < goodReadings; reading++)
        {
            await rig.RunFor(0.5);
        }

        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
        rig.Gpu = null;

        await rig.RunFor(1);

        Assert.AreEqual(looks, rig.Telemetry.QualificationReads);
        const string Reason = "GPU core temperature is unavailable";
        if (isRealHeat && Kind.HeatLocks)
        {
            rig.AssertLocked(Reason);
        }
        else
        {
            await rig.AssertEndedWithoutLock(Interrupted2Min, Reason);
        }
    }

    /// <summary>
    /// The laptop falls asleep only during the handover that follows. That excuses nothing.
    /// </summary>
    [DataTestMethod]
    [DataRow("a sensor is slow", false, "is stale")]
    [DataRow("a sensor is slow", true, "is stale")]
    [DataRow("CPU", false, "CPU Package temperature is unavailable")]
    [DataRow("CPU", true, "CPU Package temperature is unavailable")]
    [DataRow("the provider", false, "Telemetry provider failure")]
    [DataRow("the provider", true, "Telemetry provider failure")]
    public async Task ASensorThatFailsWhileBladeControlRunsLocks(
        string sensor,
        bool asleepInTheHandover,
        string reason)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        if (sensor == "a sensor is slow")
        {
            rig.Telemetry.WorkDuration = TimeSpan.FromSeconds(3);
        }
        else
        {
            rig.BreakSensor(sensor);
        }

        if (asleepInTheHandover)
        {
            rig.AtCall(1, () => rig.Clock.Pause(TwoMinutes));
        }

        await rig.RunFor(1);

        rig.AssertLocked(reason);
    }

    [TestMethod]
    public async Task AnUnexpectedErrorRightAfterAPauseLocks()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        rig.Clock.BeforeDelay = () => throw new InvalidOperationException("injected own error");

        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 2);

        rig.Clock.BeforeDelay = null;
        rig.AssertLocked("injected own error");
    }

    [DataTestMethod]
    [DataRow(8, false)]
    [DataRow(16, true)]
    public async Task ACheckThatFailsLocksOnlyLongerAfterAPause(double secondsAfter, bool locks)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        await rig.RunFor(secondsAfter);
        rig.AtCall(1, rig.FailThisCall);

        await rig.RunFor(6);

        if (locks)
        {
            rig.AssertLocked("Razer watchdog read failed");
        }
        else
        {
            await rig.AssertEndedWithoutLock(Interrupted2Min);
        }
    }

    [DataTestMethod]
    [DataRow(8, false)]
    [DataRow(16, true)]
    public async Task OtherSoftwareThatTakesTheFansIsAFaultOnlyLongerAfterAPause(
        double secondsAfter,
        bool isAFault)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2);
        rig.Clock.Pause(TwoMinutes);
        await rig.RunFor(secondsAfter);
        rig.LaptopTakesTheFans();

        await rig.RunFor(6);

        if (isAFault)
        {
            rig.AssertTakenByOtherSoftware();
        }
        else
        {
            await rig.AssertEndedWithoutLock(Interrupted2Min);
        }
    }

    // --- The handover is the same, and how it ends ---------------------------------------------

    /// <summary>
    /// Every call to the laptop from the trouble on, and the number of readings until then.
    /// </summary>
    [DataTestMethod]
    [DataRow("a sensor fails")]
    [DataRow("a sensor is slow")]
    [DataRow("the check fails")]
    [DataRow("the halves differ")]
    [DataRow("a fan write fails")]
    [DataRow("a fan write fails before it writes")]
    [DataRow("the handover fails")]
    public async Task TheHandoverIsTheSameWithAndWithoutAPause(string trouble)
    {
        double hot = Kind.CpuForAFanWrite;
        (string calls, int readings) = await HandOver(Kind, trouble, withPause: false, hot);
        (string callsAfterAPause, int readingsAfterAPause) =
            await HandOver(Kind, trouble, withPause: true, hot);

        Assert.AreEqual(calls, callsAfterAPause);
        Assert.AreEqual(readings, readingsAfterAPause);
        StringAssert.Contains(calls, "02:01", "It did hand over.");
    }

    /// <param name="hot">The CPU temperature that brings about the fan write.</param>
    private protected static async Task<(string Calls, int Readings)> HandOver(
        SessionKind kind,
        string trouble,
        bool withPause,
        double hot)
    {
        await using Rig rig = await Rig.RunningFor(kind, 4.5, OnSilent);
        if (trouble is not ("a sensor fails" or "the CPU is too hot"))
        {
            // So that there is a mode to put back. The second failing reading of a sensor comes
            // only after the check, which would take the new mode in, and so does the tenth hot one.
            rig.ChangeOutside(OnBalanced);
        }

        int calls = rig.Transport.Requests.Count;
        int readings = rig.Telemetry.ControlReads;
        void Pause()
        {
            if (withPause)
            {
                rig.Clock.Pause(TwoMinutes);
            }
        }

        rig.InNextReading = Pause;
        switch (trouble)
        {
            case "a sensor fails":
                rig.BreakSensor("CPU");
                break;
            case "a sensor is slow":
                rig.Telemetry.WorkDuration = TimeSpan.FromSeconds(3);
                break;
            case "the check fails":
                rig.InNextReading = null;
                rig.AtCall(1, () =>
                {
                    Pause();
                    rig.FailThisCall();
                });
                break;
            case "the halves differ":
                rig.InNextReading = null;
                Pause();
                rig.MakeZonesDiffer(inFanMode: true);
                break;
            case "a fan write fails":
            case "a fan write fails before it writes":
                rig.InNextReading = null;
                rig.Cpu = hot;
                rig.AtCall(trouble == "a fan write fails" ? 3 : 1, () =>
                {
                    Pause();
                    rig.FailThisCall();
                });
                break;
            case "the CPU is too hot":
                rig.Cpu = 100;
                break;
            case "the GPU is too hot":
                rig.Gpu = 93;
                break;
            case "the GPU is too hot and the handover fails":
                rig.Gpu = 93;
                rig.FailEveryCall();
                break;
            default:
                rig.Telemetry.WorkDuration = TimeSpan.FromSeconds(3);
                rig.FailEveryCall();
                break;
        }

        // More than once, because a pause uses up the time of the first one, and ten hot readings of
        // the CPU take five seconds.
        await rig.RunFor(2);
        await rig.RunFor(2);
        await rig.RunFor(2);

        Assert.AreNotEqual(RuntimeState.Running, rig.State);
        return (
            string.Join(" ", rig.Transport.Requests.Skip(calls).Select(Describe)),
            rig.Telemetry.ControlReads - readings);

        static string Describe(RazerPacket packet) =>
            $"{packet.CommandId:X2}:{Convert.ToHexString(packet.Arguments[1..4])}";
    }

    [DataTestMethod]
    [DataRow("a reading is cut")]
    [DataRow("the check is cut")]
    [DataRow("a fan write is cut")]
    [DataRow("a fan write is cut before it writes")]
    [DataRow("the look after a change from outside is cut")]
    public async Task WithoutAnAnswerAfterAPauseEveryStopTriesAgain(string trouble)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 4.5);
        RazerPerformanceMode chosen = OnBalanced;
        switch (trouble)
        {
            case "a reading is cut":
                rig.InNextReading = () => rig.Clock.Pause(TwoMinutes);
                rig.FailEveryCall();
                break;
            case "the check is cut":
                rig.PauseInCall(1, forGood: true);
                break;
            case "a fan write is cut":
                rig.Cpu = Kind.CpuForAFanWrite;
                rig.PauseInCall(3, forGood: true);
                break;
            case "a fan write is cut before it writes":
                rig.Cpu = Kind.CpuForAFanWrite;
                rig.PauseInCall(1, forGood: true);
                break;
            default:
                rig.ChangeOutside(OnSilent);
                chosen = OnSilent;
                rig.InLook[2] = () =>
                {
                    rig.Clock.Pause(TwoMinutes);
                    rig.FailEveryCall();
                };
                break;
        }

        await rig.RunFor(0.5);

        await rig.AssertStopTriesUntilTheLaptopHasTheFans(chosen);
    }

    /// <summary>
    /// The laptop has the fans, and only the mode could not be put back. That is no fault.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "the write fails")]
    [DataRow(false, DisplayName = "the read before it fails")]
    public async Task AModeThatCouldNotBePutBackIsNamedAndIsNoFault(bool inTheWrite)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);
        rig.ChangeOutside(OnBalanced);
        rig.InNextReading = () => rig.Clock.Pause(TwoMinutes);
        if (inTheWrite)
        {
            // Two writes give the fans back.
            rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
        }
        else
        {
            // Six reads, two writes, and six reads that confirm it.
            rig.AtCall(15, rig.FailThisCall);
        }

        await rig.RunFor(0.5);

        rig.AssertMachineIs(OnBalanced, RazerFanMode.Auto);
        await rig.AssertEndedWithoutLock(Interrupted2Min, "was not put back");
    }

    /// <summary>
    /// Both fans were read in Auto, and the read before the mode is put back shows two different
    /// halves. The last answer decides, so Stop has to write once more.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "they differ in fan mode")]
    [DataRow(false, DisplayName = "they differ in performance mode")]
    public async Task HalvesThatDifferAfterTheHandoverAreNotConfirmed(bool inFanMode)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);
        rig.InNextReading = () => rig.Clock.Pause(TwoMinutes);

        // Six reads, two writes, and six reads that confirm it.
        rig.AtCall(15, () =>
        {
            if (inFanMode)
            {
                rig.Transport.Zone2FanMode = RazerFanMode.Manual;
            }
            else
            {
                rig.MakeZonesDiffer(inFanMode: false);
            }
        });

        await rig.RunFor(0.5);

        rig.AssertNotConfirmed();
        rig.LetEverythingWork();
        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(OnSilent, RazerFanMode.Auto);
        await rig.AssertOverAndFree();
    }

    /// <summary>
    /// One half of the laptop got its old mode back and the other did not. Every start and every
    /// change would refuse such a laptop, so Stop has to write once more.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, false, DisplayName = "and read back")]
    [DataRow(true, false, DisplayName = "and not read back")]
    [DataRow(false, true, DisplayName = "and Stop cannot put the mode back either")]
    public async Task AModeThatWasPutBackHalfwayIsRepairedByStop(
        bool silentAfterwards,
        bool stopCannotPutItBack)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);
        rig.ChangeOutside(OnBalanced);
        rig.InNextReading = () => rig.Clock.Pause(TwoMinutes);
        int writes = rig.Transport.WriteCount;

        // Two writes give the fans back. The third puts the mode back in one half, the fourth
        // would do it in the other, and the fifth would undo the third.
        rig.Transport.FailWriteNumbers.UnionWith([writes + 4, writes + 5]);
        if (silentAfterwards)
        {
            rig.FailEveryCallAfterWrite(writes + 3);
        }

        await rig.RunFor(0.5);

        Assert.AreNotEqual(rig.Transport.Zone1Mode, rig.Transport.Zone2Mode, "Only one half.");
        rig.AssertNotConfirmed();

        rig.LetEverythingWork();
        if (stopCannotPutItBack)
        {
            rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
        }

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(stopCannotPutItBack ? OnBalanced : OnSilent, RazerFanMode.Auto);
        await rig.AssertOverAndFree();
    }

    /// <summary>
    /// Somebody presses Stop and closes the lid. That never locked, but it could leave a fault
    /// that no Stop clears.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "the mode is not put back")]
    [DataRow(true, DisplayName = "the mode is put back halfway")]
    public async Task AStopThatIsCutLeavesNoFaultThatStopCannotClear(bool halfway)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);
        rig.ChangeOutside(OnBalanced);
        int writes = rig.Transport.WriteCount;
        rig.Transport.FailWriteNumbers.Add(writes + (halfway ? 4 : 3));
        rig.Transport.FailWriteNumbers.Add(writes + (halfway ? 5 : 3));

        // Eight calls give the fans back, and the next six confirm it.
        rig.AtCall(12, () => rig.Clock.Pause(TwoMinutes));

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        rig.AssertNothingSaved();
        if (halfway)
        {
            Assert.IsFalse(result!.Succeeded);
            rig.AssertNotConfirmed(inAStop: true);
            rig.LetEverythingWork();
            Assert.IsTrue((await rig.Runtime.StopThermalControlAsync())!.Succeeded);
            rig.AssertMachineIs(OnSilent, RazerFanMode.Auto);
        }
        else
        {
            Assert.IsTrue(result!.Succeeded, result.Message);
            rig.AssertMachineIs(OnBalanced, RazerFanMode.Auto);
        }

        await rig.AssertOverAndFree();
    }

    /// <summary>
    /// The same Stop, with both fans already read in Auto, and then two different halves in the
    /// read before the mode is put back. Nobody may call that a success.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "a Stop is cut and they differ in fan mode")]
    [DataRow(false, DisplayName = "a Stop is cut and they differ in performance mode")]
    public async Task AStopThatIsCutBeforeHalvesDifferIsNotConfirmed(bool inFanMode)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);

        // Eight calls give the fans back, and the next six confirm it. The one after them is the
        // first of the read before the mode is put back.
        rig.AtCall(12, () =>
        {
            rig.Clock.Pause(TwoMinutes);
            rig.AtCall(3, () =>
            {
                if (inFanMode)
                {
                    rig.Transport.Zone2FanMode = RazerFanMode.Manual;
                }
                else
                {
                    rig.MakeZonesDiffer(inFanMode: false);
                }
            });
        });

        ThermalSessionResult? cut = await rig.Runtime.StopThermalControlAsync();

        Assert.IsFalse(cut!.Succeeded, cut.Message);
        StringAssert.Contains(cut.Message, "a later read did not confirm it");
        rig.AssertNotConfirmed(inAStop: true);
        rig.LetEverythingWork();
        int writes = rig.Transport.WriteCount;
        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        Assert.IsTrue(rig.Transport.WriteCount > writes, "Stop writes again.");
        rig.AssertMachineIs(OnSilent, RazerFanMode.Auto);
        await rig.AssertOverAndFree();
    }

    // --- Another program takes a fan while the mode is put back --------------------------------

    /// <summary>
    /// Two writes give the fans back, two put the mode back, and because another program has taken
    /// fan 1 meanwhile, two undo that. The last two carry Auto for both fans.
    /// </summary>
    [DataTestMethod]
    [DataRow("a Stop")]
    [DataRow("a Stop in a pause")]
    [DataRow("the end of the service")]
    public async Task AnEndNeverPutsAFanIntoManual(string end)
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);
        rig.ChangeOutside(OnBalanced);
        int writes = rig.Transport.WriteCount;
        if (end == "a Stop in a pause")
        {
            // Eight calls give the fans back, and the next six confirm it.
            rig.AtCall(12, () => rig.Clock.Pause(TwoMinutes));
        }

        rig.Transport.DisturbTheChangeTo(
            OnSilent,
            RazerFanMode.Manual,
            fan1: true,
            fan2: false);
        if (end == "the end of the service")
        {
            await new RuntimeIpcDispatcher(rig.Runtime).DisposeAsync();
        }
        else
        {
            ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();
            Assert.AreEqual(end == "a Stop in a pause", result!.Succeeded, result.Message);
        }

        rig.AssertMachineIs(OnBalanced, RazerFanMode.Auto);
        Assert.AreEqual(writes + 6, rig.Transport.WriteCount);
        rig.AssertNothingSaved();
        if (end == "a Stop")
        {
            await AssertFaultedAndAStopWritesNothing(
                rig,
                Kind.IsFixed
                    ? "Standalone Manual fan profile reached Auto, but performance restoration failed."
                    : "Thermal session stopped in Auto, but performance restoration was incomplete.");
        }
        else if (end == "a Stop in a pause")
        {
            StringAssert.Contains(
                rig.Events.OfType<SessionStoppedEvent>().Single().Message,
                "Not put back: zone 1 Silent, zone 2 Silent, CPU Low, GPU Low. " +
                "Now: zone 1 Balanced, zone 2 Balanced, CPU Low, GPU Low.");
            await rig.AssertOverAndFree();
        }
    }

    /// <summary>
    /// The other program takes fan 1 once more after the undoing. That is not answered: nothing
    /// more is written, and the last read shows it. Fan 2 stays with the laptop.
    /// </summary>
    [TestMethod]
    public async Task AFanThatIsTakenAgainAfterTheUndoingIsLeftAlone()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);
        rig.ChangeOutside(OnBalanced);
        int writes = rig.Transport.WriteCount;
        rig.Transport.DisturbTheChangeTo(
            OnSilent,
            RazerFanMode.Manual,
            fan1: true,
            fan2: false,
            againAfterwards: true);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsFalse(result!.Succeeded, result.Message);
        Assert.AreEqual(RazerFanMode.Manual, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        Assert.AreEqual(writes + 6, rig.Transport.WriteCount);
        rig.AssertNothingSaved();
        await AssertFaultedAndAStopWritesNothing(
            rig,
            Kind.IsFixed
                ? "Standalone Manual fan profile reached Auto, but performance restoration failed."
                : "FAN AUTO RESTORATION FAILED");
    }

    private static async Task AssertFaultedAndAStopWritesNothing(Rig rig, string reason)
    {
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State, rig.Describe());
        Assert.AreEqual(reason, status.LastFailureReason);
        Assert.IsNull(status.EmergencyStatus);
        Assert.IsFalse(status.StopWouldHandOver);
        int writes = rig.Transport.WriteCount;

        _ = await rig.Runtime.StopThermalControlAsync();

        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State, rig.Describe());
    }

    // --- The end of the service ----------------------------------------------------------------

    [TestMethod]
    public async Task TheEndOfTheServiceChangesNothingAfterAPauseEndedDynamic()
    {
        Rig rig = await Rig.RunningFor(Kind, 2);
        rig.InNextReading = () => rig.Clock.Pause(TwoMinutes);
        await rig.RunFor(0.5);
        rig.AssertStoppedWithoutLock(Interrupted2Min, "is stale");
        int events = rig.Events.Count;
        int calls = rig.Transport.Requests.Count;

        await rig.DisposeAsync();

        Assert.AreEqual(events, rig.Events.Count);
        Assert.AreEqual(calls, rig.Transport.Requests.Count);
    }

    [TestMethod]
    public async Task TheEndOfTheServiceTriesOnceAfterAHandoverThatWasNotConfirmed()
    {
        Rig rig = await Rig.RunningFor(Kind, 4.5);
        rig.PauseInCall(1, forGood: true);
        await rig.RunFor(0.5);
        rig.AssertNotConfirmed();
        int writes = rig.Transport.WriteCount;

        await rig.DisposeAsync();

        Assert.AreEqual(writes + 1, rig.Transport.WriteCount);
    }

    private protected sealed class Rig : IAsyncDisposable
    {
        private readonly RuntimeIpcDispatcher _dispatcher;
        private bool _providerFails;
        private bool _isLook;
        private int _looksSeen;

        internal Rig(
            SessionKind kind,
            RazerPerformanceMode? mode = null,
            ThermalProfile? profile = null)
        {
            Kind = kind;
            Transport = new StatefulPerformanceTransport(
                mode ?? RazerPerformanceMode.Balanced,
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.Low);
            Telemetry = new FakeRuntimeTelemetry(Clock)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                StampsBeforeReading = true,
                BeforeRead = _ => SetSensors(),
                DuringRead = _ => ActDuringRead()
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                Clock,
                profile,
                emergencyLock: Lock,
                heatLocksDynamic: kind.HeatLocksDynamic);
            Runtime.EventPublished += Events.Add;
            _dispatcher = new RuntimeIpcDispatcher(Runtime);
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SessionKind Kind { get; }

        /// <summary>See <see cref="SessionKind.StateOf"/>.</summary>
        internal RuntimeState State => Kind.StateOf(Runtime);

        internal void Start() => Kind.Start(Runtime);

        internal SavedLock Lock { get; } = new();

        internal List<RuntimeEvent> Events { get; } = [];

        /// <summary>What the CPU sensor says from now on. Null when it says nothing.</summary>
        internal double? Cpu { get; set; } = 50;

        /// <summary>What the GPU sensor says from now on. Null when it says nothing.</summary>
        internal double? Gpu { get; set; } = 45;

        internal bool DriverNamesNoLimits { get; set; }

        /// <summary>
        /// Other temperatures for single looks at the limits, by number. The start takes the
        /// first.
        /// </summary>
        internal Dictionary<int, (double? Cpu, double? Gpu)> Looks { get; } = [];

        /// <summary>What happens inside single looks at the limits, by number.</summary>
        internal Dictionary<int, Action> InLook { get; } = [];

        /// <summary>What happens inside the next reading of the control loop, once.</summary>
        internal Action? InNextReading { get; set; }

        internal static async Task<Rig> RunningFor(
            SessionKind kind,
            double seconds,
            RazerPerformanceMode? mode = null)
        {
            Rig rig = new(kind, mode);
            rig.Start();
            await rig.RunFor(seconds);
            Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());
            return rig;
        }

        /// <summary>A card without known limits is not asked again, so the next look ends it.</summary>
        internal void LoseTheLimitsForGood()
        {
            DriverNamesNoLimits = true;
            Telemetry.GpuName = "Fake GPU";
        }

        internal void BreakSensor(string sensor)
        {
            switch (sensor)
            {
                case "CPU":
                    Cpu = null;
                    break;
                case "GPU":
                    Gpu = null;
                    break;
                case "both":
                    (Cpu, Gpu) = (null, null);
                    break;
                case "the provider":
                    _providerFails = true;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(sensor), sensor, null);
            }
        }

        /// <summary>Changes the mode the way a keyboard shortcut does: fan mode untouched.</summary>
        internal void ChangeOutside(RazerPerformanceMode mode)
        {
            Transport.Zone1Mode = mode;
            Transport.Zone2Mode = mode;
        }

        internal void LaptopTakesTheFans()
        {
            Transport.Zone1FanMode = RazerFanMode.Auto;
            Transport.Zone2FanMode = RazerFanMode.Auto;
        }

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
        internal void PauseInCall(int number, bool forGood = false) => AtCall(number, () =>
        {
            Clock.Pause(TwoMinutes);
            FailThisCall();
            if (forGood)
            {
                FailEveryCall();
            }
        });

        internal void FailThisCall() => Transport.FailCallNumbers.Add(Transport.Requests.Count);

        internal void FailEveryCall() => Transport.AfterRequest = _ => FailThisCall();

        internal void FailEveryCallAfterWrite(int write) => Transport.AfterRequest = _ =>
        {
            if (Transport.WriteCount >= write)
            {
                FailThisCall();
            }
        };

        internal void LetEverythingWork()
        {
            Transport.AfterRequest = null;
            Transport.FailCallNumbers.Clear();
            Transport.FailWriteNumbers.Clear();
            Telemetry.WorkDuration = TimeSpan.Zero;
            _providerFails = false;
            DriverNamesNoLimits = false;
            Telemetry.GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName;
            InNextReading = null;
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

        internal string Describe()
        {
            RuntimeStatus status = Runtime.GetStatus();
            return $"{status.State}; {status.FixedProtection}; " +
                $"emergency: {status.EmergencyStatus ?? "none"}; " +
                $"failure: {status.LastFailureReason ?? "none"}";
        }

        internal void AssertMachineIs(RazerPerformanceMode mode, RazerFanMode fan)
        {
            Assert.AreEqual(mode, Transport.Zone1Mode);
            Assert.AreEqual(mode, Transport.Zone2Mode);
            Assert.AreEqual(fan, Transport.Zone1FanMode);
            Assert.AreEqual(fan, Transport.Zone2FanMode);
        }

        internal void AssertNothingSaved() =>
            Assert.AreEqual(0, Lock.Saved.Count, string.Join(" | ", Lock.Saved));

        /// <summary>Neither an emergency nor a failed return of the fans.</summary>
        internal void AssertNoEmergencyInTheEvents()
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

        /// <summary>All of what the rule promises, up to a new start that works.</summary>
        internal async Task AssertEndedWithoutLock(
            string beginning,
            string technicalReason = "",
            RazerPerformanceMode? mode = null)
        {
            AssertStoppedWithoutLock(beginning, technicalReason);
            RazerPerformanceMode left = mode ?? Transport.Zone1Mode;
            AssertMachineIs(left, RazerFanMode.Auto);
            await AssertOverAndFree();
        }

        internal void AssertStoppedWithoutLock(string beginning, string technicalReason)
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Stopped, status.State, Describe());
            Assert.IsNull(status.LastFailureReason);
            Assert.IsNull(status.EmergencyStatus);
            Assert.IsNull(status.CurrentProfile);
            Assert.IsFalse(status.StopWouldHandOver);
            AssertNothingSaved();
            AssertNoEmergencyInTheEvents();
            string line = Events.OfType<SessionStoppedEvent>().Single().Message;
            StringAssert.StartsWith(line, beginning);
            StringAssert.Contains(
                line,
                $"{Kind.Name} ended and the laptop has the fans. Nothing is locked.");
            StringAssert.Contains(line, technicalReason);
            AssertThePauseEndedIt();
            Assert.AreEqual("Pause", Kind.EndedBecause(Runtime));
        }

        /// <summary>
        /// For Fixed the status has the reason and a time, and says that nobody watches any more.
        /// </summary>
        private void AssertThePauseEndedIt()
        {
            FixedProtection now = Runtime.GetStatus().FixedProtection;
            if (Kind.IsFixed)
            {
                Assert.IsNotNull(now.EndedAt);
                Assert.IsTrue(now.EndedAt > DateTimeOffset.MinValue && now.EndedAt <= Clock.UtcNow);
            }

            Assert.AreEqual(
                Kind.IsFixed
                    ? new FixedProtection(false, EndedAt: now.EndedAt, EndedBecause: "Pause")
                    : new FixedProtection(false),
                now);
        }

        /// <summary>A later Stop has nothing to do, and it can be started again.</summary>
        internal async Task AssertOverAndFree()
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Stopped, status.State, Describe());
            Assert.IsNull(status.LastFailureReason);
            Assert.IsNull(status.EmergencyStatus);
            AssertNothingSaved();
            await AssertAStopChangesNothing();
            await AssertItStartsAgain();
        }

        internal async Task AssertAStopChangesNothing()
        {
            string before = Describe();
            int calls = Transport.Requests.Count;
            int events = Events.Count;

            Assert.IsNull(await Runtime.StopThermalControlAsync());
            RuntimeIpcResponse response = await _dispatcher.DispatchAsync(new RuntimeIpcRequest(
                RuntimeIpcDispatcher.ProtocolVersion,
                Guid.NewGuid(),
                RuntimeIpcOperation.StopThermalControl,
                null));
            Assert.AreEqual(
                "No thermal-control session was active.",
                ((StopThermalControlResultDto)response.Data!).Message);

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
        /// The laptop did not answer, so nobody knows who has the fans. Not locked, and Stop is
        /// what helps.
        /// </summary>
        /// <param name="inAStop">The user had asked for the end, so BladeControl did not end it.</param>
        internal void AssertNotConfirmed(bool inAStop = false)
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.IsFalse(status.FixedProtection.IsWatching);
            if (inAStop)
            {
                Assert.AreEqual(new FixedProtection(false), status.FixedProtection);
            }
            else
            {
                AssertThePauseEndedIt();
            }

            Assert.AreEqual(RuntimeState.Faulted, status.State, Describe());
            Assert.IsNull(status.EmergencyStatus);
            Assert.IsNull(status.CurrentProfile);
            StringAssert.StartsWith(status.LastFailureReason, Interrupted2Min);
            StringAssert.Contains(
                status.LastFailureReason,
                "it is not confirmed that the laptop has the fans. Stop tries again. " +
                "Nothing is locked.");
            Assert.IsTrue(status.StopWouldHandOver);
            AssertNothingSaved();
            Assert.IsFalse(Events.Any(item => item is EmergencyHandoffEvent or
                ThermalDecisionEvent { Decision.EmergencyAuto: true }));
            Assert.AreEqual(
                status.LastFailureReason,
                Events.OfType<SessionStoppedEvent>().Single().Message);
        }

        /// <summary>Every Stop is one more try, and the one that is confirmed ends it.</summary>
        internal async Task AssertStopTriesUntilTheLaptopHasTheFans(RazerPerformanceMode mode)
        {
            AssertNotConfirmed();
            for (int stop = 1; stop <= 2; stop++)
            {
                int writes = Transport.WriteCount;
                ThermalSessionResult? failed = await Runtime.StopThermalControlAsync();
                Assert.IsFalse(failed!.Succeeded);
                Assert.AreEqual(writes + 1, Transport.WriteCount, $"Stop {stop} tries once.");
                Assert.AreEqual(RuntimeState.Faulted, Runtime.State, Describe());
                Assert.IsTrue(Runtime.GetStatus().StopWouldHandOver);
            }

            LetEverythingWork();
            ThermalSessionResult? result = await Runtime.StopThermalControlAsync();

            Assert.IsTrue(result!.Succeeded, result.Message);
            AssertMachineIs(mode, RazerFanMode.Auto);
            await AssertOverAndFree();
        }

        /// <summary>
        /// Heat ended it. The laptop has the fans, and it is locked only where heat locks.
        /// </summary>
        internal async Task AssertEndedByHeat(string reason)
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

        /// <summary>As without a pause: locked until Windows restarts, for this cause.</summary>
        internal void AssertLocked(string reason)
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.EmergencyHandoff, status.State, Describe());
            StringAssert.Contains(status.EmergencyStatus, reason);
            Assert.AreEqual(1, Lock.Saved.Count);
            StringAssert.Contains(Lock.Saved[0], reason);
            Assert.AreEqual(1, Events.OfType<EmergencyHandoffEvent>().Count());
            Assert.AreEqual(0, Events.OfType<SessionStoppedEvent>().Count());
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Auto, Transport.Zone2FanMode);
            LetEverythingWork();
            Assert.AreEqual(new FixedProtection(false), status.FixedProtection);
            AssertNeitherStarts<RuntimeOwnershipException>();
        }

        internal void AssertTakenByOtherSoftware()
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Faulted, status.State, Describe());
            StringAssert.StartsWith(
                status.LastFailureReason,
                "External ownership change detected: ");
            Assert.IsNull(status.EmergencyStatus);
            Assert.IsFalse(status.StopWouldHandOver);
            Assert.AreEqual(
                status.LastFailureReason,
                Events.OfType<OwnershipLostEvent>().Single().Message);
            Assert.AreEqual(0, Events.OfType<EmergencyHandoffEvent>().Count());
            AssertNothingSaved();
            Assert.AreEqual(new FixedProtection(false), status.FixedProtection);
            LetEverythingWork();
            AssertNeitherStarts<InvalidOperationException>();
        }

        private void AssertNeitherStarts<TRefusal>()
            where TRefusal : Exception
        {
            Assert.ThrowsException<TRefusal>(Runtime.StartThermalControl);
            Assert.ThrowsException<TRefusal>(
                () => Runtime.ApplyFanProfile(SessionKind.Fixed2000));
        }

        /// <summary>In the order in which the service host does it.</summary>
        public async ValueTask DisposeAsync()
        {
            await _dispatcher.DisposeAsync();
            await Runtime.DisposeAsync();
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
            Telemetry.GpuThermalLimits = DriverNamesNoLimits
                ? null
                : Transport.Zone1Mode == RazerPerformanceMode.Balanced
                    ? FakeRuntimeTelemetry.BalancedGpuLimits
                    : FakeRuntimeTelemetry.ReferenceGpuLimits;
        }

        private void ActDuringRead()
        {
            if (_isLook)
            {
                if (InLook.Remove(_looksSeen, out Action? inLook))
                {
                    inLook();
                }

                return;
            }

            Action? inReading = InNextReading;
            InNextReading = null;
            inReading?.Invoke();
            if (_providerFails)
            {
                throw new IOException("injected sensor failure");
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
public sealed class InterruptionTests : InterruptionCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    /// <summary>
    /// Reads until call 20, then two writes of the fan mode, two of the speed and six reads.
    /// </summary>
    [DataTestMethod]
    [DataRow(1, DisplayName = "the first read of the laptop")]
    [DataRow(7, DisplayName = "the second one")]
    [DataRow(13, DisplayName = "the read of the fan mode")]
    [DataRow(15, DisplayName = "the read before the first write")]
    [DataRow(21, DisplayName = "the first write")]
    [DataRow(22, DisplayName = "the second write")]
    [DataRow(23, DisplayName = "the first fan speed")]
    [DataRow(25, DisplayName = "the read after the writes")]
    public async Task AStartThatIsCutIsRefused(int call)
    {
        await using Rig rig = new(Kind, OnSilent);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.PauseInCall(call);

        Assert.ThrowsException<ThermalPreflightException>(rig.Runtime.StartThermalControl);

        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State, rig.Describe());
        StringAssert.Contains(status.LastStartRejectionReason, "Thermal session start rejected");
        Assert.IsNull(status.LastFailureReason);
        Assert.IsNull(status.EmergencyStatus);
        rig.AssertMachineIs(OnSilent, RazerFanMode.Auto);
        rig.AssertNoEmergencyInTheEvents();
        rig.AssertNothingSaved();
        await rig.AssertAStopChangesNothing();
        await rig.AssertItStartsAgain();
    }

    /// <summary>
    /// Without a pause. Calls 1 to 12 read what is to be put back, 13 and 14 the fan modes, 15 to
    /// 20 are the last look before the first write.
    /// </summary>
    [DataTestMethod]
    [DataRow(1, DisplayName = "the first read of the laptop")]
    [DataRow(7, DisplayName = "the second one")]
    [DataRow(13, DisplayName = "the read of the fan mode")]
    [DataRow(15, DisplayName = "the read before the first write")]
    [DataRow(20, DisplayName = "the last call before the first write")]
    public async Task AnUnansweredReadBeforeTheFirstWriteOnlyRefusesTheStart(int call)
    {
        await using Rig rig = new(Kind, OnSilent);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        int calls = rig.Transport.Requests.Count;
        rig.AtCall(call, rig.FailThisCall);

        ThermalPreflightException refusal =
            Assert.ThrowsException<ThermalPreflightException>(rig.Runtime.StartThermalControl);

        Assert.AreEqual(calls + call, rig.Transport.Requests.Count, "Nothing after that call.");
        StringAssert.EndsWith(refusal.Message, ". No SET was sent.");
        await AssertRefusedWithoutAWrite(rig, refusal);
        await rig.AssertItStartsAgain();
    }

    [TestMethod]
    public async Task ALastLookThatFindsTheZonesDifferentOnlyRefusesTheStart()
    {
        await using Rig rig = new(Kind, OnSilent);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(15, () => rig.MakeZonesDiffer(inFanMode: false));

        ThermalPreflightException refusal =
            Assert.ThrowsException<ThermalPreflightException>(rig.Runtime.StartThermalControl);

        rig.ChangeOutside(OnSilent);
        await AssertRefusedWithoutAWrite(rig, refusal);
        await rig.AssertItStartsAgain();
    }

    /// <summary>
    /// The four writes of a start and the read after them. The laptop has its fans back every time,
    /// but something was written.
    /// </summary>
    [DataTestMethod]
    [DataRow(21, DisplayName = "the first write")]
    [DataRow(22, DisplayName = "the second write")]
    [DataRow(23, DisplayName = "the first fan speed")]
    [DataRow(24, DisplayName = "the second fan speed")]
    [DataRow(25, DisplayName = "the read after the writes")]
    public async Task AStartThatFailsFromTheFirstWriteOnIsAFault(int call)
    {
        await using Rig rig = new(Kind, OnSilent);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(call, rig.FailThisCall);

        Assert.ThrowsException<InvalidOperationException>(rig.Runtime.StartThermalControl);

        AssertFaultedStart(rig);
    }

    /// <summary>
    /// Other software holds both fans at 3000 RPM just before the first write. The start then has
    /// nothing to write, but giving the fans back after a failed read does write.
    /// </summary>
    [TestMethod]
    public async Task AStartThatOnlyWroteTheHandoverIsAFault()
    {
        await using Rig rig = new(Kind, OnSilent);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(15, () => TakeBothFansAt3000(rig));
        rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + 21);

        Assert.ThrowsException<InvalidOperationException>(rig.Runtime.StartThermalControl);

        AssertFaultedStart(rig);
        Assert.AreEqual(2, rig.Transport.WriteCount);
        Assert.IsFalse(rig.Runtime.GetStatus().StopWouldHandOver, "The laptop has confirmed it.");
        _ = await rig.Runtime.StopThermalControlAsync();
        await new RuntimeIpcDispatcher(rig.Runtime).DisposeAsync();
        Assert.AreEqual(2, rig.Transport.WriteCount, "No second handover.");
    }

    /// <summary>
    /// The same, but the first write of the handover fails too. The fans are still in Manual, so
    /// the handover is open.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "a Stop")]
    [DataRow(true, DisplayName = "the end of the service")]
    public async Task AHandoverThatFailsInAStartWithoutOwnWritesIsTriedAgain(bool serviceEnds)
    {
        await using Rig rig = new(Kind, OnSilent);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(15, () => TakeBothFansAt3000(rig));
        rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + 21);
        rig.Transport.FailWriteNumbers.Add(1);

        Assert.ThrowsException<InvalidOperationException>(rig.Runtime.StartThermalControl);

        Assert.AreEqual(RuntimeState.Faulted, rig.Runtime.State, rig.Describe());
        rig.AssertMachineIs(OnSilent, RazerFanMode.Manual);
        Assert.AreEqual(1, rig.Transport.WriteCount);
        Assert.IsTrue(rig.Runtime.GetStatus().StopWouldHandOver);
        rig.LetEverythingWork();

        if (serviceEnds)
        {
            await new RuntimeIpcDispatcher(rig.Runtime).DisposeAsync();
        }
        else
        {
            ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();
            Assert.IsTrue(result!.Succeeded, result.Message);
            Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State, rig.Describe());
        }

        rig.AssertMachineIs(OnSilent, RazerFanMode.Auto);
        Assert.AreEqual(3, rig.Transport.WriteCount);
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.AreEqual(3, rig.Transport.WriteCount, "Nothing is left to hand back.");
    }

    /// <summary>The same with a pause, after which the laptop does not answer any more.</summary>
    [TestMethod]
    public async Task ACutStartWithoutOwnWritesDoesNotSayThatTheLaptopHasTheFans()
    {
        await using Rig rig = new(Kind, OnSilent);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.AtCall(15, () =>
        {
            TakeBothFansAt3000(rig);
            rig.PauseInCall(6, forGood: true);
        });

        Assert.ThrowsException<InvalidOperationException>(rig.Runtime.StartThermalControl);

        rig.AssertMachineIs(OnSilent, RazerFanMode.Manual);
        await rig.AssertStopTriesUntilTheLaptopHasTheFans(OnSilent);
    }

    private static void TakeBothFansAt3000(Rig rig)
    {
        rig.Transport.Zone1FanMode = RazerFanMode.Manual;
        rig.Transport.Zone2FanMode = RazerFanMode.Manual;
        rig.Transport.Fan1Rpm = 3000;
        rig.Transport.Fan2Rpm = 3000;
    }

    private static async Task AssertRefusedWithoutAWrite(
        Rig rig,
        ThermalPreflightException refusal)
    {
        StringAssert.Contains(refusal.Message, ". No SET ");
        Assert.AreEqual(0, rig.Transport.WriteCount);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State, rig.Describe());
        Assert.AreEqual(
            $"Thermal session start rejected: {refusal.Message}",
            status.LastStartRejectionReason);
        Assert.IsNull(status.LastFailureReason);
        Assert.IsNull(status.EmergencyStatus);
        Assert.IsFalse(status.StopWouldHandOver);
        rig.AssertMachineIs(OnSilent, RazerFanMode.Auto);
        rig.AssertNoEmergencyInTheEvents();
        rig.AssertNothingSaved();
        await rig.AssertAStopChangesNothing();
    }

    private static void AssertFaultedStart(Rig rig)
    {
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State, rig.Describe());
        StringAssert.StartsWith(status.LastFailureReason, "Thermal session start failed: ");
        Assert.IsNull(status.LastStartRejectionReason);
        rig.AssertMachineIs(OnSilent, RazerFanMode.Auto);
        rig.AssertNothingSaved();
    }

    [TestMethod]
    public async Task AStartThatIsCutWithoutAnAnswerLetsStopTryAgain()
    {
        await using Rig rig = new(Kind, OnSilent);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.PauseInCall(23, forGood: true);

        Assert.ThrowsException<InvalidOperationException>(rig.Runtime.StartThermalControl);

        await rig.AssertStopTriesUntilTheLaptopHasTheFans(OnSilent);
    }

    /// <summary>
    /// A fan write of Dynamic that fails hands over in Balanced, so Silent really has to be written
    /// back. Fixed keeps the mode there. On a laptop that may be hot, another program takes fan 1
    /// in that moment.
    /// </summary>
    [TestMethod]
    public async Task AnEmergencyLeavesTheFansWithTheLaptop()
    {
        await using Rig rig = await Rig.RunningFor(Kind, 2, OnSilent);
        rig.Cpu = Kind.CpuForAFanWrite;

        // Two reads come before the write.
        rig.AtCall(3, rig.FailThisCall);
        rig.Transport.DisturbTheChangeTo(
            OnSilent,
            RazerFanMode.Manual,
            fan1: true,
            fan2: false);
        int writes = rig.Transport.WriteCount;

        await rig.RunFor(0.5);

        // The one that failed, two of the handover, two of Silent and two that undo it.
        Assert.AreEqual(writes + 7, rig.Transport.WriteCount);
        rig.AssertMachineIs(OnBalanced, RazerFanMode.Auto);
        // The reason is that of the cycle in which the write failed, so it names no write.
        rig.AssertLocked("Temperature demand increased");
        Assert.IsFalse(rig.Runtime.GetStatus().StopWouldHandOver);
    }

    [TestMethod]
    public async Task ABrokenRuleRightAfterAPauseLocks()
    {
        await using Rig rig = new(Kind, profile: new ThermalProfile("broken", null!, null!));
        rig.Start();
        rig.Clock.Pause(TwoMinutes);

        await rig.RunFor(0.5);

        rig.AssertLocked("internal invariant failure");
    }
}

/// <summary>With Dynamic and the switch for its lock off.</summary>
[TestClass]
public sealed class SwitchedOffInterruptionTests : InterruptionCases
{
    private protected override SessionKind Kind => SessionKind.DynamicWithoutTheLock;

    /// <summary>
    /// The switch decides only what comes after the handover. The laptop gets its fans with the same
    /// reading and the same calls.
    /// </summary>
    [DataTestMethod]
    [DataRow("the CPU is too hot")]
    [DataRow("the GPU is too hot")]
    [DataRow("the GPU is too hot and the handover fails")]
    public async Task HeatHandsOverWithTheSameCallsAsWithTheLock(string heat)
    {
        (string calls, int readings) =
            await HandOver(SessionKind.Dynamic, heat, withPause: false, hot: 90);
        (string callsWithoutTheLock, int readingsWithoutTheLock) =
            await HandOver(Kind, heat, withPause: false, hot: 90);

        Assert.AreEqual(calls, callsWithoutTheLock);
        Assert.AreEqual(readings, readingsWithoutTheLock);
        StringAssert.Contains(calls, "02:01", "It did hand over.");
    }
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedInterruptionTests : InterruptionCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;

    /// <summary>
    /// Fixed gives the fans back with the same calls to the laptop as Dynamic. At 90 C both write
    /// the same speed.
    /// </summary>
    [DataTestMethod]
    [DataRow("a sensor fails")]
    [DataRow("a sensor is slow")]
    [DataRow("the check fails")]
    [DataRow("the halves differ")]
    [DataRow("a fan write fails")]
    [DataRow("a fan write fails before it writes")]
    [DataRow("the handover fails")]
    public async Task TheHandoverIsTheSameAsOfDynamic(string trouble)
    {
        foreach (bool withPause in new[] { false, true })
        {
            (string calls, int readings) =
                await HandOver(SessionKind.Dynamic, trouble, withPause, hot: 90);
            (string callsOfFixed, int readingsOfFixed) =
                await HandOver(SessionKind.Fixed, trouble, withPause, hot: 90);

            Assert.AreEqual(calls, callsOfFixed);
            Assert.AreEqual(readings, readingsOfFixed);
        }
    }

    /// <summary>
    /// A pause in the check before the start of Fixed. The reading is too old then, so nothing is
    /// written, and nothing is locked either.
    /// </summary>
    [TestMethod]
    public async Task AStartCheckThatIsCutRefusesFixed()
    {
        await using Rig rig = new(Kind);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.InLook[1] = () => rig.Clock.Pause(TwoMinutes);

        FanControlApplyResult result = rig.Runtime.ApplyFanProfile(SessionKind.Fixed2000);

        Assert.AreEqual(FanControlApplyOutcome.Refused, result.Outcome);
        Assert.AreEqual(0, rig.Transport.WriteCount);
        Assert.AreEqual(new FixedProtection(false), rig.Runtime.GetStatus().FixedProtection);
        await rig.AssertOverAndFree();
    }
}
