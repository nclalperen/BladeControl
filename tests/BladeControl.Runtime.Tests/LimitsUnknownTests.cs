using BladeControl.Razer;
using BladeControl.Runtime;
using Rig = BladeControl.Runtime.Tests.OutsideChangeCases.Rig;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// What becomes of Dynamic, or of Fixed, when the graphics card does not name its temperature
/// limits three times in a row.
/// </summary>
/// <remarks>
/// <para>It ends, and the laptop gets its fans. Nothing is locked if that is all that is wrong and,
/// for Dynamic, BladeControl sees no heat: the driver can hold a temperature and a margin that do not
/// fit together, and that says nothing against the laptop. Everything else still locks.</para>
/// <para>These drive the production Razer client over a simulated HID device.</para>
/// </remarks>
public abstract class LimitsUnknownCases
{
    private const string LimitsUnknown = "LimitsUnknown";

    private const string NotNamed = "The graphics card did not name its temperature limits. ";

    private protected static readonly RazerPerformanceMode Balanced = RazerPerformanceMode.Balanced;
    private protected static readonly RazerPerformanceMode Silent = RazerPerformanceMode.Silent;

    private protected abstract SessionKind Kind { get; }

    // --- What does not lock --------------------------------------------------------------------

    [DataTestMethod]
    [DataRow("Balanced")]
    [DataRow("Silent")]
    [DataRow("Custom Low/Low")]
    [DataRow("Custom Low/Medium")]
    [DataRow("Custom Low/High")]
    public async Task ThreeLooksAfterAStartDoNotLock(string state)
    {
        await using Rig rig = await RunningIn(state, seconds: 0);
        rig.DriverNamesNoLimits = true;

        await rig.RunFor(20);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads, "One to start, then three.");
        AssertIsIn(rig, state);
        await AssertEndedWithoutLock(rig, "no longer available");
    }

    [DataTestMethod]
    [DataRow("Balanced", "Silent")]
    [DataRow("Silent", "Balanced")]
    [DataRow("Balanced", "Custom Low/Low")]
    [DataRow("Balanced", "Custom Low/Medium")]
    [DataRow("Balanced", "Custom Low/High")]
    [DataRow("Custom Low/Low", "Custom Medium/Low")]
    [DataRow("Custom Low/Low", "Custom Low/High")]
    public async Task ThreeLooksAfterAChangeMadeHereDoNotLock(string from, string to)
    {
        await using Rig rig = await RunningIn(from, seconds: 6);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        rig.DriverNamesNoLimits = true;
        ChangeHere(rig, to);

        await rig.RunFor(20);

        Assert.AreEqual(5, rig.Telemetry.QualificationReads, "Two before the change, then three.");
        AssertIsIn(rig, to);
        await AssertEndedWithoutLock(rig, "no longer available");
    }

    /// <summary>The third look is the one right at a change here.</summary>
    [TestMethod]
    public async Task TheThirdOfThreeQuickChangesDoesNotLock()
    {
        await using Rig rig = await RunningIn("Balanced", seconds: 6);
        rig.DriverNamesNoLimits = true;
        ChangeHere(rig, "Silent");
        await rig.RunFor(2);
        ChangeHere(rig, "Balanced");
        await rig.RunFor(3);
        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Running, rig.State, rig.Describe());

        ChangeHere(rig, "Silent");

        Assert.AreEqual(5, rig.Telemetry.QualificationReads);
        AssertIsIn(rig, "Silent");
        await AssertEndedWithoutLock(rig, "does not qualify");
    }

    /// <summary>Only the third look has to have both temperatures.</summary>
    [DataTestMethod]
    [DataRow(2, DisplayName = "missing, slip, slip")]
    [DataRow(3, DisplayName = "slip, missing, slip")]
    public async Task AnEarlierLookWithoutAGpuTemperatureDoesNotLock(int missing)
    {
        await using Rig rig = await RunningIn("Silent", seconds: 0);
        rig.DriverNamesNoLimits = true;
        rig.Looks[missing] = (50, null);

        await rig.RunFor(20);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        await AssertEndedWithoutLock(rig, "no longer available");
    }

    /// <summary>A fault, not locked, and every Stop is one more try. Nobody tries by itself.</summary>
    [TestMethod]
    public async Task WithoutAnAnswerEveryStopTriesAgainAndNobodyByItself()
    {
        await using Rig rig = await AfterTwoLooksIn("Balanced");
        rig.InLook[4] = rig.FailEveryCall;
        int writes = rig.Transport.WriteCount;

        await rig.RunFor(6);

        Assert.AreEqual(writes + 1, rig.Transport.WriteCount, "One try.");
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State, rig.Describe());
        Assert.IsNull(status.EmergencyStatus);
        StringAssert.StartsWith(
            status.LastFailureReason,
            $"{NotNamed}{Kind.Name} ended, but it is not confirmed that the laptop has the fans. " +
            "Stop tries again. Nothing is locked. ");
        Rig.AssertItDoesNotDenyItsWrites(status.LastFailureReason!);
        Assert.AreEqual(0, rig.Events.OfType<EmergencyHandoffEvent>().Count());
        Assert.AreEqual(LimitsUnknown, rig.EndedBecause);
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

    /// <summary>
    /// The check before a start is as strict as ever: refused, nothing written, nothing locked.
    /// </summary>
    [TestMethod]
    public async Task ANewStartWithoutLimitsIsRefusedForThem()
    {
        await using Rig rig = await RunningIn("Balanced", seconds: 0);
        rig.DriverNamesNoLimits = true;
        await rig.RunFor(20);
        int writes = rig.Transport.WriteCount;

        string? refusal = rig.TryToStart();

        StringAssert.Contains(
            refusal,
            Kind.IsFixed
                ? "did not name its temperature limits"
                : "GPU thermal limits could not be established");
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual(RuntimeState.Stopped, rig.State, rig.Describe());
        rig.AssertNothingSaved();
        await rig.AssertItStartsAgain();
    }

    // --- What still locks ----------------------------------------------------------------------

    [DataTestMethod]
    [DataRow("no CPU temperature", false)]
    [DataRow("no CPU temperature", true)]
    [DataRow("no GPU temperature", false)]
    [DataRow("no GPU temperature", true)]
    [DataRow("too old", false)]
    [DataRow("too old", true)]
    [DataRow("an unsafe driver", false)]
    [DataRow("an unsafe driver", true)]
    [DataRow("an unclear card", false)]
    [DataRow("an unclear card", true)]
    [DataRow("no connection", false)]
    [DataRow("no connection", true)]
    [DataRow("it throws", false)]
    [DataRow("it throws", true)]
    [DataRow("an unknown card", false)]
    [DataRow("an unknown card", true)]
    public async Task AThirdLookWithSomethingElseWrongLocks(string trouble, bool rightAtAChange)
    {
        await using Rig rig = await AfterTwoLooksIn("Balanced");
        switch (trouble)
        {
            case "no CPU temperature":
                rig.Looks[4] = (null, 45);
                break;
            case "no GPU temperature":
                rig.Looks[4] = (50, null);
                break;
            case "too old":
                rig.InLook[4] = () => rig.Clock.Advance(TimeSpan.FromSeconds(3));
                break;
            case "an unsafe driver":
                rig.InLook[4] = () => rig.Telemetry.CpuProviderProvenanceSafe = false;
                break;
            case "an unclear card":
                rig.InLook[4] = () => rig.Telemetry.GpuSelectionDeterministic = false;
                break;
            case "no connection":
                rig.InLook[4] = () => rig.Telemetry.RazerHidAvailable = false;
                break;
            case "an unknown card":
                rig.InLook[4] = () => rig.Telemetry.GpuName = "Fake GPU";
                break;
            default:
                rig.InLook[4] = () => throw new IOException("injected failure of the look");
                break;
        }

        await TakeTheThirdLook(rig, rightAtAChange);

        rig.AssertLocked(trouble == "it throws"
            ? "discovery failed"
            : rightAtAChange ? "does not qualify" : "no longer available");
    }

    // --- The handover and the other causes -----------------------------------------------------

    /// <summary>The rule changes what is locked, and none of the orders to the laptop.</summary>
    [DataTestMethod]
    [DataRow("Balanced", false, 11, 2, "1:Balanced 2:Balanced")]
    [DataRow("Silent", false, 11, 2, "1:Silent 2:Silent")]
    [DataRow("Balanced", true, 3, 4, "1:Silent 2:Silent")]
    public async Task TheHandoverIsTheSameAsBeforeTheRule(
        string state,
        bool rightAtAChange,
        int readings,
        int writes,
        string autoAndLevelWrites)
    {
        await using Rig rig = await AfterTwoLooksIn(state);
        int readingsBefore = rig.Telemetry.ControlReads;
        int writesBefore = rig.Transport.WriteCount;

        await TakeTheThirdLook(rig, rightAtAChange);

        Assert.AreNotEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(autoAndLevelWrites, rig.AutoAndLevelWrites);
        Assert.AreEqual(readings, rig.Telemetry.ControlReads - readingsBefore);
        Assert.AreEqual(
            writes,
            rig.Transport.WriteCount - writesBefore,
            "Auto for both fans, and before that the change itself.");
    }

    [TestMethod]
    public async Task APauseKeepsItsOwnWord()
    {
        await using Rig rig = new(Kind, Balanced);
        Assert.IsTrue(rig.Runtime.InitializeHost());
        rig.Clock.Pause(TimeSpan.FromMinutes(2));
        rig.Clock.Advance(TimeSpan.FromSeconds(8));
        rig.Start();
        rig.DriverNamesNoLimits = true;

        await rig.RunFor(16);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State, rig.Describe());
        Assert.AreEqual("Pause", rig.EndedBecause);
        rig.AssertNothingSaved();
    }

    [TestMethod]
    public async Task AChangeFromOutsideKeepsItsOwnWord()
    {
        await using Rig rig = await RunningIn("Balanced", seconds: 4.5);
        rig.ChangeOutside(Silent);
        rig.DriverNamesNoLimits = true;

        await rig.RunFor(20);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        await rig.AssertEndedWithoutLock("no longer available");
    }

    // --- Helpers -------------------------------------------------------------------------------

    private protected static PerformanceProfile Profile(string state) => state switch
    {
        "Silent" => PerformanceProfile.Silent,
        "Balanced" => PerformanceProfile.Balanced,
        "Custom Low/Low" => PerformanceProfile.Custom(
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Low),
        "Custom Medium/Low" => PerformanceProfile.Custom(
            RazerCpuPerformanceLevel.Medium,
            RazerGpuPerformanceLevel.Low),
        "Custom Low/Medium" => PerformanceProfile.Custom(
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.Medium),
        "Custom Low/High" => PerformanceProfile.Custom(
            RazerCpuPerformanceLevel.Low,
            RazerGpuPerformanceLevel.High),
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Not a state here.")
    };

    /// <summary>A session that was started in this state. The CPU level is Low in Custom.</summary>
    private protected Task<Rig> RunningIn(string state, double seconds)
    {
        PerformanceProfile profile = Profile(state);
        return Rig.RunningFor(Kind, seconds, profile.PerformanceMode, profile.GpuLevel);
    }

    /// <summary>The next look is the third in a row without limits, five seconds from now.</summary>
    private protected async Task<Rig> AfterTwoLooksIn(string state)
    {
        Rig rig = await RunningIn(state, seconds: 0);
        rig.DriverNamesNoLimits = true;
        await rig.RunUntilLooks(3);
        return rig;
    }

    /// <summary>Has it come with the regular check, or a second from now with Silent chosen here.</summary>
    private protected static async Task TakeTheThirdLook(Rig rig, bool rightAtAChange)
    {
        await rig.RunFor(rightAtAChange ? 1 : 6);
        if (rightAtAChange)
        {
            Assert.AreEqual(3, rig.Telemetry.QualificationReads);
            ChangeHere(rig, "Silent");
        }

        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
    }

    private protected static void ChangeHere(Rig rig, string to) => Assert.AreEqual(
        PerformanceApplyOutcome.Applied,
        rig.Runtime.ApplyPerformanceProfile(Profile(to)).Outcome);

    private static void AssertIsIn(Rig rig, string state)
    {
        PerformanceProfile profile = Profile(state);
        Assert.IsTrue(rig.IsIn(profile.PerformanceMode), $"{rig.Transport.Zone1Mode}");
        if (profile.IsCustom)
        {
            Assert.AreEqual(profile.CpuLevel, rig.Transport.CpuLevel);
            Assert.AreEqual(profile.GpuLevel, rig.Transport.GpuLevel);
        }
    }

    /// <summary>All of what the rule promises, up to a new start that works.</summary>
    private protected async Task AssertEndedWithoutLock(Rig rig, string technicalReason)
    {
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Stopped, status.State, rig.Describe());
        Assert.IsNull(status.LastFailureReason);
        Assert.IsNull(status.EmergencyStatus);
        Assert.IsNull(status.CurrentProfile);
        Assert.IsFalse(status.StopWouldHandOver);
        Assert.IsFalse(status.FixedProtection.IsWatching);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone1FanMode);
        Assert.AreEqual(RazerFanMode.Auto, rig.Transport.Zone2FanMode);
        rig.AssertNothingSaved();
        rig.AssertNoEmergencyInTheEvents();
        string line = rig.Events.OfType<SessionStoppedEvent>().Single().Message;
        StringAssert.StartsWith(
            line,
            $"{NotNamed}{Kind.Name} ended and the laptop has the fans. Nothing is locked. ");
        StringAssert.Contains(line, technicalReason);
        Rig.AssertItDoesNotDenyItsWrites(line);
        Assert.AreEqual(LimitsUnknown, rig.EndedBecause);
        await rig.AssertAStopChangesNothing();
        await rig.AssertItStartsAgain();
    }
}

/// <summary>With Dynamic, where heat that BladeControl sees still locks.</summary>
[TestClass]
public sealed class LimitsUnknownTests : LimitsUnknownCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    [DataTestMethod]
    [DataRow("Balanced", 88.9)]
    [DataRow("Silent", 76.9)]
    public async Task AGpuJustBelowTheHandBackDoesNotLock(string state, double gpu)
    {
        await using Rig rig = await AfterTwoLooksIn(state);
        rig.Looks[4] = (50, gpu);

        await TakeTheThirdLook(rig, rightAtAChange: false);

        await AssertEndedWithoutLock(rig, "no longer available");
    }

    [DataTestMethod]
    [DataRow("Balanced", 89.0)]
    [DataRow("Silent", 77.0)]
    public async Task AGpuAtTheHandBackLocks(string state, double gpu)
    {
        await using Rig rig = await AfterTwoLooksIn(state);
        rig.Looks[4] = (50, gpu);

        await TakeTheThirdLook(rig, rightAtAChange: false);

        rig.AssertLocked("no longer available");
    }

    /// <summary>The look itself is cooler, but the reading of the same cycle was not.</summary>
    [TestMethod]
    public async Task AGpuAtTheHandBackInTheCycleOfTheLookLocks()
    {
        await using Rig rig = await AfterTwoLooksIn("Balanced");
        await rig.RunFor(4.5);
        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        rig.Gpu = 89;
        rig.Looks[4] = (50, 45);

        await rig.RunFor(0.5);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        rig.AssertLocked("no longer available");
    }

    /// <summary>Ten readings in a row from 95 C are heat, and the look is the last of them.</summary>
    [DataTestMethod]
    [DataRow(1.0, false, DisplayName = "the ninth")]
    [DataRow(0.5, true, DisplayName = "the tenth")]
    public async Task OnlyTheTenthReadingOfAHotCpuLocks(double coolSeconds, bool locks)
    {
        await using Rig rig = await AfterTwoLooksIn("Balanced");
        await rig.RunFor(coolSeconds);
        rig.Cpu = 95;

        await rig.RunFor(5 - coolSeconds);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        if (locks)
        {
            rig.AssertLocked("no longer available");
        }
        else
        {
            await AssertEndedWithoutLock(rig, "no longer available");
        }
    }

    /// <summary>
    /// Silent has lower limits than Balanced, whose own are still in force here. The card does not
    /// say which ones count, so the lowest known ones do.
    /// </summary>
    [DataTestMethod]
    [DataRow(76.9, false)]
    [DataRow(77.0, true)]
    public async Task RightAtAChangeToSilentTheLowestLimitsCount(double gpu, bool locks)
    {
        await using Rig rig = await AfterTwoLooksIn("Balanced");
        rig.Looks[4] = (50, gpu);

        await TakeTheThirdLook(rig, rightAtAChange: true);

        await AssertLockedOrNot(rig, locks);
    }

    /// <summary>No mode has higher limits than Balanced, so the ones in force stay.</summary>
    [DataTestMethod]
    [DataRow(88.9, false)]
    [DataRow(89.0, true)]
    public async Task RightAtAChangeToBalancedTheLimitsInForceCount(double gpu, bool locks)
    {
        await using Rig rig = await RunningIn("Balanced", seconds: 6);
        ChangeHere(rig, "Custom Low/High");
        rig.DriverNamesNoLimits = true;
        await rig.RunUntilLooks(5);
        await rig.RunFor(1);
        rig.Looks[6] = (50, gpu);

        ChangeHere(rig, "Balanced");

        Assert.AreEqual(6, rig.Telemetry.QualificationReads);
        await AssertLockedOrNot(rig, locks);
    }

    private async Task AssertLockedOrNot(Rig rig, bool locks)
    {
        if (locks)
        {
            rig.AssertLocked("does not qualify");
        }
        else
        {
            await AssertEndedWithoutLock(rig, "does not qualify");
        }
    }
}

/// <summary>With a Fixed of 2000 RPM on both fans, where heat never locks.</summary>
[TestClass]
public sealed class FixedLimitsUnknownTests : LimitsUnknownCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;

    [DataTestMethod]
    [DataRow(50.0, 90.0)]
    [DataRow(100.0, 45.0)]
    public async Task AHotThirdLookDoesNotLock(double cpu, double gpu)
    {
        await using Rig rig = await AfterTwoLooksIn("Balanced");
        rig.Looks[4] = (cpu, gpu);

        await TakeTheThirdLook(rig, rightAtAChange: false);

        await AssertEndedWithoutLock(rig, "no longer available");
    }
}
