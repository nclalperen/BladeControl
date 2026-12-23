using BladeControl.Razer;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// What a running session does when the performance mode or a Custom level changes under it.
/// </summary>
/// <remarks>
/// <para>The GPU ladder is only as good as the limits it was given, and those follow the
/// performance mode. How quickly the driver's thermal target follows a change is not known, so
/// a single discovery just after one proves little: it may still describe the mode that was
/// left. Tightening on it is always safe. Relaxing on it is not.</para>
/// <para>These drive the production Razer client over a simulated HID device. The simpler
/// hardware double accepted a performance change without making it, so no test could tell
/// whether a stop kept it.</para>
/// </remarks>
[TestClass]
public sealed class PerformanceChangeDuringSessionTests
{
    /// <summary>
    /// Immediate handoff in Silent and Custom, an ordinary temperature in Balanced. One sample
    /// at this reading therefore shows which set of limits is in force.
    /// </summary>
    private const double BetweenTheTwoLadders = 79;

    private static readonly GpuThermalLimits Balanced = FakeRuntimeTelemetry.BalancedGpuLimits;
    private static readonly GpuThermalLimits Silent = FakeRuntimeTelemetry.ReferenceGpuLimits;

    // --- A session started just after a change ------------------------------------------------

    /// <summary>
    /// Started right after leaving Balanced, the driver may still answer with Balanced's limits.
    /// </summary>
    [TestMethod]
    [DataRow(true, DisplayName = "Silent")]
    [DataRow(false, DisplayName = "Custom")]
    public async Task StartOutsideBalancedHoldsTheStrictestKnownLimitsAtFirst(bool silent)
    {
        await using Rig rig = Rig.Running(
            silent ? RazerPerformanceMode.Silent : RazerPerformanceMode.Custom,
            Balanced);

        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task StaleLimitsAtTheStartAreReplacedWhenTheDriverCatchesUp()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Balanced);
        await rig.RunFor(2);
        rig.Telemetry.GpuThermalLimits = Silent;
        await rig.RunFor(20);

        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>Higher limits are not wrong outside Balanced, only unproven.</summary>
    [TestMethod]
    public async Task HigherLimitsOutsideBalancedApplyOnceConfirmed()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Custom, Balanced);
        await rig.RunFor(5.5);

        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// Nothing can be left over from a mode with higher limits than Balanced's own, and holding
    /// Silent's here would latch an emergency on a GPU that is merely warm from a game.
    /// </summary>
    [TestMethod]
    public async Task StartInBalancedUsesBalancedLimitsAtOnce()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);

        await rig.AssertLimitsInForceAre(Balanced);
    }

    [TestMethod]
    public async Task StartInBalancedWithLimitsLeftOverFromSilentRelaxesOnceConfirmed()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Silent);
        rig.Telemetry.GpuThermalLimits = Balanced;
        await rig.RunFor(5.5);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        await rig.RunFor(5);

        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// A hot CPU does not make matching limits less true. With nothing to relax there is
    /// nothing to wait for, and each repeat costs a full sample while the machine is hot.
    /// </summary>
    [TestMethod]
    public async Task HotCpuDoesNotRepeatAConfirmationThatWouldChangeNothing()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.Telemetry.FixedCpuTemperature = 92;
        await rig.RunFor(30);

        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
    }

    // --- Changes seen by the watchdog --------------------------------------------------------

    [TestMethod]
    public async Task ObservedChangeToLowerLimitsAppliesThemAtOnce()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.ChangeOutside(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(5.5);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>Higher limits have to be seen twice before the ladder trusts them.</summary>
    [TestMethod]
    public async Task ObservedChangeToHigherLimitsKeepsTheLowerOnesAtFirst()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task HigherLimitsApplyAfterTwoMatchingDiscoveries()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(11);

        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// The driver lagging behind the change is the dangerous case: the first answer after moving
    /// to Silent can still be Balanced's. Settling on it would bring back the original fault.
    /// </summary>
    [TestMethod]
    public async Task LowerLimitsThatArriveLateAreStillAdopted()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.ChangeOutside(RazerPerformanceMode.Silent, Balanced);
        await rig.RunFor(5.5);
        rig.Telemetry.GpuThermalLimits = Silent;
        await rig.RunFor(5.5);

        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task DisagreeingDiscoveriesRestartTheConfirmation()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);
        rig.Telemetry.GpuThermalLimits = Silent;
        await rig.RunFor(5);
        rig.Telemetry.GpuThermalLimits = Balanced;
        await rig.RunFor(5);

        // Balanced, Silent, Balanced: two of three agree, but no two in a row.
        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task ConfirmedLimitsAreNotReadAgain()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(20);
        Assert.AreEqual(
            2,
            rig.Telemetry.QualificationReads,
            "One to start and one to confirm; an undisturbed session then never asks again.");

        rig.ChangeOutside(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(60);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads, "One on the change, one to confirm.");
    }

    // --- Changes made through BladeControl ----------------------------------------------------

    [TestMethod]
    public async Task ChangeThroughTheRuntimeAppliesLowerLimitsBeforeTheNextCycle()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Silent;

        Assert.IsTrue(
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent).Succeeded);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads, "Not left to the 5 s watchdog.");
        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task ChangeThroughTheRuntimeRelaxesOnlyAfterFiveSeconds()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);

        // One second before a watchdog is due. That one must not count as the second
        // discovery: it would come a second after the first, not five.
        await rig.RunFor(4);
        rig.Telemetry.GpuThermalLimits = Balanced;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        await rig.RunFor(4);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);

        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task ChangeThroughTheRuntimeDoesRelaxInTheEnd()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.Telemetry.GpuThermalLimits = Balanced;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        await rig.RunFor(11);

        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// The watchdog compares only the mode, so a level change inside Custom is invisible to it.
    /// </summary>
    [TestMethod]
    public async Task CustomLevelChangeRediscoversTheLimits()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Custom, Balanced);
        rig.Telemetry.GpuThermalLimits = Silent;

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(
            RazerCpuPerformanceLevel.Medium,
            RazerGpuPerformanceLevel.Low));

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task ReapplyingTheCurrentProfileChangesNothing()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);

        PerformanceApplyResult result =
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);

        Assert.AreEqual(PerformanceApplyOutcome.NoChangesRequired, result.Outcome);
        Assert.AreEqual(1, rig.Telemetry.QualificationReads);
    }

    /// <summary>
    /// A change that failed partway leaves the state unknown, so the next cycle reads it instead
    /// of waiting for the watchdog.
    /// </summary>
    [TestMethod]
    public async Task FailedChangeIsReExaminedOnTheNextCycle()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Silent;

        // The two mode writes of the change itself, then the first of the attempt to undo it.
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 2);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
        PerformanceApplyResult result =
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);
        Assert.IsFalse(result.Succeeded);
        rig.SetMode(RazerPerformanceMode.Silent);

        await rig.RunFor(0.5);

        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        await rig.AssertLimitsInForceAre(Silent);
    }

    // --- A mode that does not qualify ----------------------------------------------------------

    [TestMethod]
    [DataRow(true, DisplayName = "changed through BladeControl")]
    [DataRow(false, DisplayName = "changed outside")]
    public async Task UnqualifiedModeHandsBackAndLatches(bool throughRuntime)
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = null;
        if (throughRuntime)
        {
            _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);
        }
        else
        {
            rig.SetMode(RazerPerformanceMode.Silent);
        }

        await rig.RunFor(16);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        rig.Telemetry.GpuThermalLimits = Silent;
        Assert.ThrowsException<RuntimeOwnershipException>(rig.Runtime.StartThermalControl);
    }

    /// <summary>Limits lost before they were confirmed leave nothing to run against.</summary>
    [TestMethod]
    public async Task LosingTheLimitsDuringConfirmationHandsBack()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunFor(15.5);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
    }

    /// <summary>
    /// A CPU at 91 C cannot start a session, but a running one answers it with maximum fans. It
    /// postpones the higher limits; it does not end the session.
    /// </summary>
    [TestMethod]
    public async Task HotCpuDuringConfirmationOnlyPostponesRelaxing()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);
        rig.Telemetry.FixedCpuTemperature = 91;
        await rig.RunFor(5);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        rig.Telemetry.FixedCpuTemperature = 50;
        await rig.RunFor(5);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    // --- Limits that are not established the first time -----------------------------------------

    /// <summary>
    /// The driver's margin and temperature can be a degree apart, and then no limits come out of
    /// them. On a laptop that is cool and healthy that must not end the session.
    /// </summary>
    [TestMethod]
    [DataRow(false, 1, DisplayName = "Balanced, once")]
    [DataRow(false, 2, DisplayName = "Balanced, twice")]
    [DataRow(true, 1, DisplayName = "Silent, once")]
    [DataRow(true, 2, DisplayName = "Silent, twice")]
    public async Task ASlipAfterTheStartOnlyAsksAgain(bool silent, int slips)
    {
        (RazerPerformanceMode mode, GpuThermalLimits limits) = Known(silent);
        await using Rig rig = Rig.Running(mode, limits);
        List<string> lines = rig.CollectSlipLines();

        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(1 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        Assert.AreEqual(slips, lines.Count, "One line for each.");

        rig.Telemetry.GpuThermalLimits = limits;
        await rig.RunFor(20);
        Assert.AreEqual(2 + slips, rig.Telemetry.QualificationReads, "The next good one confirms.");
        await rig.AssertLimitsInForceAre(silent ? Silent : Balanced);
    }

    /// <summary>The look right after the change finds nothing, and perhaps the next one too.</summary>
    [TestMethod]
    [DataRow(true, true, 1, DisplayName = "to Silent in BladeControl, once")]
    [DataRow(true, true, 2, DisplayName = "to Silent in BladeControl, twice")]
    [DataRow(true, false, 1, DisplayName = "to Silent outside, once")]
    [DataRow(true, false, 2, DisplayName = "to Silent outside, twice")]
    [DataRow(false, true, 1, DisplayName = "to Balanced in BladeControl, once")]
    [DataRow(false, true, 2, DisplayName = "to Balanced in BladeControl, twice")]
    [DataRow(false, false, 1, DisplayName = "to Balanced outside, once")]
    [DataRow(false, false, 2, DisplayName = "to Balanced outside, twice")]
    public async Task ASlipRightAfterAChangeOnlyAsksAgain(
        bool toSilent,
        bool throughRuntime,
        int slips)
    {
        await using Rig rig = await ConfirmedIn(silent: !toSilent);
        List<string> lines = rig.CollectSlipLines();

        rig.Change(toSilent, throughRuntime, limits: null);
        await rig.RunUntilLooks(2 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        Assert.AreEqual(slips, lines.Count, "One line for each.");
        StringAssert.Contains(lines[0], "Performance mode changed from");
        StringAssert.Contains(lines[^1], $"attempt {slips} of 3");
        StringAssert.Contains(lines[^1], "max operating 75 C");

        rig.Telemetry.GpuThermalLimits = Known(toSilent).Limits;
        await rig.RunFor(20);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        await rig.AssertLimitsInForceAre(toSilent ? Silent : Balanced);
    }

    /// <summary>The look right after the change is good, and the ones to confirm it are not.</summary>
    [TestMethod]
    [DataRow(true, true, 1, DisplayName = "to Silent in BladeControl, once")]
    [DataRow(true, true, 2, DisplayName = "to Silent in BladeControl, twice")]
    [DataRow(true, false, 1, DisplayName = "to Silent outside, once")]
    [DataRow(true, false, 2, DisplayName = "to Silent outside, twice")]
    [DataRow(false, true, 1, DisplayName = "to Balanced in BladeControl, once")]
    [DataRow(false, true, 2, DisplayName = "to Balanced in BladeControl, twice")]
    [DataRow(false, false, 1, DisplayName = "to Balanced outside, once")]
    [DataRow(false, false, 2, DisplayName = "to Balanced outside, twice")]
    public async Task ASlipWhileAChangeIsConfirmedOnlyAsksAgain(
        bool toSilent,
        bool throughRuntime,
        int slips)
    {
        await using Rig rig = await ConfirmedIn(silent: !toSilent);
        List<string> lines = rig.CollectSlipLines();

        rig.Change(toSilent, throughRuntime, Known(toSilent).Limits);
        await rig.RunUntilLooks(3);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(3 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        Assert.AreEqual(slips, lines.Count, "One line for each.");

        rig.Telemetry.GpuThermalLimits = Known(toSilent).Limits;
        await rig.RunFor(20);
        Assert.AreEqual(4 + slips, rig.Telemetry.QualificationReads, "The next good one confirms.");
        await rig.AssertLimitsInForceAre(toSilent ? Silent : Balanced);
    }

    /// <summary>
    /// Nothing is known about the new mode yet, so the strictest limits of the part count, and a
    /// GPU at 79 C ends the session as it would with limits that were reported.
    /// </summary>
    [TestMethod]
    [DataRow(true, true, 1, DisplayName = "to Silent in BladeControl, once")]
    [DataRow(true, true, 2, DisplayName = "to Silent in BladeControl, twice")]
    [DataRow(true, false, 1, DisplayName = "to Silent outside, once")]
    [DataRow(true, false, 2, DisplayName = "to Silent outside, twice")]
    [DataRow(false, true, 2, DisplayName = "to Balanced in BladeControl, twice")]
    [DataRow(false, false, 2, DisplayName = "to Balanced outside, twice")]
    public async Task WithoutLimitsForTheNewModeTheStrictestKnownOnesCount(
        bool toSilent,
        bool throughRuntime,
        int slips)
    {
        await using Rig rig = await ConfirmedIn(silent: !toSilent);
        rig.Change(toSilent, throughRuntime, limits: null);
        await rig.RunUntilLooks(2 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>At a confirmation the limits in force stay, in the stricter direction too.</summary>
    [TestMethod]
    [DataRow(true, DisplayName = "to Silent")]
    [DataRow(false, DisplayName = "to Balanced")]
    public async Task ASlipWhileAChangeIsConfirmedLeavesTheLimitsAsTheyAre(bool toSilent)
    {
        await using Rig rig = await ConfirmedIn(silent: !toSilent);
        rig.Change(toSilent, throughRuntime: true, Known(toSilent).Limits);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(4);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>
    /// Balanced's own limits were in force from the start there. A slip is no reason to end the
    /// session of a GPU that is merely warm from a game.
    /// </summary>
    [TestMethod]
    public async Task ASlipAfterAStartInBalancedKeepsItsLimits()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(2);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// A look takes time, so less than five seconds lie between its end and the next check. That
    /// must not leave the check after a slip out.
    /// </summary>
    [TestMethod]
    public async Task ASlipAtAConfirmationIsAskedAgainAtTheVeryNextCheck()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        List<string> lines = rig.CollectSlipLines();
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(400);
        rig.Telemetry.GpuThermalLimits = null;

        // A little over twelve seconds: the checks at five and at ten, not the one at fifteen.
        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 24);

        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        Assert.AreEqual(2, lines.Count);
    }

    [TestMethod]
    public async Task TheThirdLookInARowWithoutLimitsEndsTheSession()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunFor(30);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        Assert.AreEqual(4, rig.Telemetry.QualificationReads, "One to start, then three.");
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        rig.Telemetry.GpuThermalLimits = Balanced;
        Assert.ThrowsException<RuntimeOwnershipException>(rig.Runtime.StartThermalControl);
    }

    /// <summary>A further change does not start a new count. Only good limits do.</summary>
    [TestMethod]
    public async Task AThirdSlipOnAnotherChangeEndsTheSession()
    {
        await using Rig rig = await ConfirmedIn(silent: false);
        rig.Change(toSilent: true, throughRuntime: true, limits: null);
        rig.Change(toSilent: false, throughRuntime: true, limits: null);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        rig.Change(toSilent: true, throughRuntime: true, limits: null);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    [TestMethod]
    public async Task GoodLimitsStartTheCountAnew()
    {
        await using Rig rig = await ConfirmedIn(silent: true);
        rig.Change(toSilent: false, throughRuntime: true, limits: null);
        await rig.RunUntilLooks(4);
        rig.Telemetry.GpuThermalLimits = Balanced;
        await rig.RunUntilLooks(5);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(7);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State, "Two, a good one, two more.");

        rig.Telemetry.GpuThermalLimits = Balanced;
        await rig.RunFor(5.5);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>Asking again is for a healthy laptop. Anything else that fails ends it at once.</summary>
    [TestMethod]
    [DataRow("card", DisplayName = "a graphics card without known limits")]
    [DataRow("cpu", DisplayName = "no CPU temperature")]
    [DataRow("gpu", DisplayName = "no GPU temperature")]
    [DataRow("driver", DisplayName = "an unsafe driver")]
    public async Task WithoutLimitsAndSomethingElseWrongTheSessionEndsAtOnce(string wrong)
    {
        await using Rig rig = await ConfirmedIn(silent: false);
        switch (wrong)
        {
            case "card":
                rig.Telemetry.GpuName = "Fake GPU";
                break;
            case "cpu":
                rig.Telemetry.MissingCpu = true;
                break;
            case "gpu":
                rig.Telemetry.MissingGpu = true;
                break;
            default:
                rig.Telemetry.CpuProviderProvenanceSafe = false;
                break;
        }

        rig.Change(toSilent: true, throughRuntime: true, limits: null);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
    }

    /// <summary>
    /// Heat is not a slip's business: the running session answers it itself, and good limits go on
    /// at a confirmation while the laptop is hot, too.
    /// </summary>
    [TestMethod]
    [DataRow(true, 1, DisplayName = "CPU at 92 C, once")]
    [DataRow(true, 2, DisplayName = "CPU at 92 C, twice")]
    [DataRow(false, 1, DisplayName = "GPU at 82 C, once")]
    [DataRow(false, 2, DisplayName = "GPU at 82 C, twice")]
    public async Task ASlipAfterTheStartOnAHotLaptopOnlyAsksAgain(bool cpu, int slips)
    {
        (RazerPerformanceMode mode, GpuThermalLimits limits) = Known(silent: false);
        await using Rig rig = Rig.Running(mode, limits);
        rig.Heat(cpu);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(1 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        rig.Telemetry.GpuThermalLimits = limits;
        await rig.RunFor(20);
        Assert.AreEqual(2 + slips, rig.Telemetry.QualificationReads);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    [TestMethod]
    [DataRow(true, 1, DisplayName = "CPU at 92 C, once")]
    [DataRow(true, 2, DisplayName = "CPU at 92 C, twice")]
    [DataRow(false, 1, DisplayName = "GPU at 82 C, once")]
    [DataRow(false, 2, DisplayName = "GPU at 82 C, twice")]
    public async Task ASlipWhileAChangeIsConfirmedOnAHotLaptopOnlyAsksAgain(bool cpu, int slips)
    {
        await using Rig rig = await ConfirmedInCustomWithGpuHigh();
        GpuThermalLimits limits = Known(silent: false).Limits;
        rig.Change(toSilent: false, throughRuntime: true, limits);
        rig.Heat(cpu);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(5 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        rig.Telemetry.GpuThermalLimits = limits;
        await rig.RunFor(20);
        Assert.AreEqual(6 + slips, rig.Telemetry.QualificationReads);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>Only the look itself is spoiled, so nothing but the look can end the session.</summary>
    [TestMethod]
    [DataRow(true, true, DisplayName = "no CPU temperature")]
    [DataRow(true, false, DisplayName = "an old CPU temperature")]
    [DataRow(false, true, DisplayName = "no GPU temperature")]
    [DataRow(false, false, DisplayName = "an old GPU temperature")]
    public async Task AConfirmationWithoutLimitsOrASoundTemperatureEndsTheSession(
        bool cpu,
        bool missing)
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = null;
        rig.OnlyDuringLooks(looking =>
        {
            TimeSpan age = looking && !missing ? TimeSpan.FromSeconds(3) : TimeSpan.Zero;
            rig.Telemetry.MissingCpu = looking && missing && cpu;
            rig.Telemetry.MissingGpu = looking && missing && !cpu;
            rig.Telemetry.CpuAge = cpu ? age : TimeSpan.Zero;
            rig.Telemetry.GpuAge = cpu ? TimeSpan.Zero : age;
        });
        await rig.RunFor(7);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        StringAssert.Contains(
            rig.Runtime.GetStatus().EmergencyStatus,
            "no longer available");
    }

    /// <summary>A laptop too hot for a start ends the session right after a change, as before.</summary>
    [TestMethod]
    [DataRow(true, DisplayName = "CPU at 92 C")]
    [DataRow(false, DisplayName = "GPU at 82 C")]
    public async Task ASlipRightAfterAChangeOnAHotLaptopEndsTheSession(bool cpu)
    {
        await using Rig rig = await ConfirmedInCustomWithGpuHigh();
        rig.Heat(cpu);

        rig.Change(toSilent: false, throughRuntime: true, limits: null);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
    }

    /// <summary>
    /// No mode has higher limits than Balanced, so the ones in force are already the stricter
    /// ones. The strictest would end the session of a card that was at an ordinary temperature.
    /// </summary>
    [TestMethod]
    [DataRow(true, 1, DisplayName = "in BladeControl, once")]
    [DataRow(true, 2, DisplayName = "in BladeControl, twice")]
    [DataRow(false, 1, DisplayName = "outside, once")]
    [DataRow(false, 2, DisplayName = "outside, twice")]
    public async Task ASlipOnAChangeToBalancedKeepsTheLimitsInForce(bool throughRuntime, int slips)
    {
        await using Rig rig = await ConfirmedInCustomWithGpuHigh();
        rig.Telemetry.FixedGpuTemperature = 78;

        rig.Change(toSilent: false, throughRuntime, limits: null);
        await rig.RunUntilLooks(4 + slips);

        // Three readings from 77 C end a session under the strictest limits.
        await rig.RunFor(3);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        await rig.RunFor(20);
        Assert.AreEqual(5 + slips, rig.Telemetry.QualificationReads, "The next good one confirms.");
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>Coming from lower limits, one good look is not enough to relax.</summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task AfterASlipOnTheWayToBalancedTheLowerLimitsHoldUntilConfirmed(int slips)
    {
        await using Rig rig = await ConfirmedIn(silent: true);
        rig.Change(toSilent: false, throughRuntime: true, limits: null);
        await rig.RunUntilLooks(2 + slips);
        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        await rig.RunUntilLooks(3 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "in BladeControl")]
    [DataRow(false, DisplayName = "outside")]
    public async Task ASlipOnAChangeFromBalancedToCustomCountsTheStrictestAtOnce(
        bool throughRuntime)
    {
        await using Rig rig = await ConfirmedIn(silent: false);
        rig.Telemetry.GpuThermalLimits = null;
        if (throughRuntime)
        {
            _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.Low));
        }
        else
        {
            rig.SetMode(RazerPerformanceMode.Custom);
        }

        await rig.RunUntilLooks(3);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        await rig.AssertLimitsInForceAre(Silent);
    }

    // --- What stopping restores ----------------------------------------------------------------

    [TestMethod]
    public async Task StopKeepsAModeChosenDuringTheSession()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Custom, Silent);
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);
        await rig.RunFor(1);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    [TestMethod]
    public async Task StopKeepsALevelChosenDuringTheSession()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Custom, Silent);
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(
            RazerCpuPerformanceLevel.Medium,
            RazerGpuPerformanceLevel.Low));

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        Assert.AreEqual(RazerCpuPerformanceLevel.Medium, rig.Transport.CpuLevel);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
    }

    /// <summary>
    /// A keyboard shortcut is as deliberate as a button. The levels are read too: the change
    /// may have moved them, and a stop that compared stale ones would report a failure.
    /// </summary>
    [TestMethod]
    public async Task StopKeepsAModeChangedOutside()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.ChangeOutside(RazerPerformanceMode.Custom, Silent);
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Medium;
        await rig.RunFor(5.5);
        Assert.AreEqual(
            RazerPerformanceMode.Custom,
            rig.Runtime.GetStatus().CapturedOriginalPerformanceState!.Zone1PerformanceMode);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(RazerPerformanceMode.Custom, RazerFanMode.Auto);
        Assert.AreEqual(RazerCpuPerformanceLevel.Medium, rig.Transport.CpuLevel);
    }

    [TestMethod]
    public async Task EmergencyKeepsAModeChosenDuringTheSession()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = Silent;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);
        rig.Telemetry.FixedCpuTemperature = 100;
        await rig.RunFor(1);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    /// <summary>
    /// Vendor software can select levels this build is not cleared to write. They cannot become
    /// a promise to restore, and trying to would make the stop itself throw.
    /// </summary>
    [TestMethod]
    public async Task StateThatCannotBeWrittenBackLeavesTheEarlierRestorationState()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.ChangeOutside(RazerPerformanceMode.Custom, Silent);
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.High;
        await rig.RunFor(5.5);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsNotNull(result);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "ended by applying Auto")]
    [DataRow(false, DisplayName = "ended by stopping")]
    public async Task FixedKeepsAModeChosenWhileItWasActive(bool applyAuto)
    {
        await using Rig rig = new(RazerPerformanceMode.Custom, Silent);
        _ = rig.Runtime.ApplyFanProfile(
            FanControlProfile.Fixed(new FanRpm(3000), new FanRpm(3000)));
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Manual);

        if (applyAuto)
        {
            _ = rig.Runtime.ApplyFanProfile(FanControlProfile.Auto);
        }
        else
        {
            _ = await rig.Runtime.StopThermalControlAsync();
        }

        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    /// <summary>A mode with its limits, derived the way the driver's answers are.</summary>
    private static (RazerPerformanceMode Mode, GpuThermalLimits Limits) Known(bool silent)
    {
        ValidatedGpuThermalSignature part = ValidatedGpuThermalSignatures.Rtx4090Laptop;
        Assert.IsTrue(GpuThermalLimits.TryFromValidatedSignature(
            part.DeviceName,
            currentTemperatureCelsius: 45,
            liveMarginCelsius: silent ? 30 : 42,
            part.MaxOperatingSpecification,
            part.SlowdownSpecification,
            part.ShutdownSpecification,
            hardwareShutdownCelsius: 100,
            out GpuThermalLimits? limits,
            out string? rejection), rejection);
        return (silent ? RazerPerformanceMode.Silent : RazerPerformanceMode.Balanced, limits!);
    }

    /// <summary>A session whose limits have been confirmed: two looks so far.</summary>
    private static async Task<Rig> ConfirmedIn(bool silent)
    {
        (RazerPerformanceMode mode, GpuThermalLimits limits) = Known(silent);
        Rig rig = Rig.Running(mode, limits);
        await rig.RunFor(6);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        return rig;
    }

    /// <summary>
    /// Custom with GPU High under Balanced's limits, confirmed: four looks so far. This build
    /// neither writes that level nor starts in it, so something else set it during the session.
    /// </summary>
    private static async Task<Rig> ConfirmedInCustomWithGpuHigh()
    {
        Rig rig = await ConfirmedIn(silent: false);
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.High;
        rig.SetMode(RazerPerformanceMode.Custom);
        await rig.RunUntilLooks(4);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        return rig;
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

        internal static Rig Running(RazerPerformanceMode mode, GpuThermalLimits limits)
        {
            Rig rig = new(mode, limits);
            rig.Runtime.StartThermalControl();
            return rig;
        }

        /// <summary>Changes the mode the way a keyboard shortcut does: fan mode untouched.</summary>
        internal void ChangeOutside(RazerPerformanceMode mode, GpuThermalLimits limits)
        {
            SetMode(mode);
            Telemetry.GpuThermalLimits = limits;
        }

        internal void SetMode(RazerPerformanceMode mode)
        {
            Transport.Zone1Mode = mode;
            Transport.Zone2Mode = mode;
        }

        internal void Change(bool toSilent, bool throughRuntime, GpuThermalLimits? limits)
        {
            Telemetry.GpuThermalLimits = limits;
            if (throughRuntime)
            {
                Assert.IsTrue(Runtime.ApplyPerformanceProfile(
                    toSilent ? PerformanceProfile.Silent : PerformanceProfile.Balanced).Succeeded);
            }
            else
            {
                SetMode(toSilent ? RazerPerformanceMode.Silent : RazerPerformanceMode.Balanced);
            }
        }

        /// <summary>Too hot for a start, and ordinary under load in Balanced.</summary>
        internal void Heat(bool cpu)
        {
            if (cpu)
            {
                Telemetry.FixedCpuTemperature = 92;
            }
            else
            {
                Telemetry.FixedGpuTemperature = 82;
            }
        }

        /// <summary>Tells before each reading whether a look at the limits takes it.</summary>
        internal void OnlyDuringLooks(Action<bool> prepare)
        {
            int looks = Telemetry.QualificationReads;
            Telemetry.BeforeRead = _ =>
            {
                prepare(Telemetry.QualificationReads > looks);
                looks = Telemetry.QualificationReads;
            };
        }

        /// <summary>The event lines about limits that were not established.</summary>
        internal List<string> CollectSlipLines()
        {
            List<string> lines = [];
            Runtime.EventPublished += published =>
            {
                if (published.Message.Contains(
                        "could not be established (attempt",
                        StringComparison.Ordinal))
                {
                    lines.Add(published.Message);
                }
            };
            return lines;
        }

        /// <summary>Runs until the limits have been asked for this often, start included.</summary>
        internal async Task RunUntilLooks(int count)
        {
            for (int cycle = 0; cycle < 60 && Telemetry.QualificationReads < count; cycle++)
            {
                await RunFor(0.5);
            }

            Assert.AreEqual(count, Telemetry.QualificationReads, Runtime.State.ToString());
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

        internal async Task AssertLimitsInForceAre(GpuThermalLimits expected)
        {
            Telemetry.FixedGpuTemperature = BetweenTheTwoLadders;
            await RunFor(0.5);
            Assert.AreEqual(
                expected == Silent ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
                Runtime.State,
                $"Expected {expected.Describe()} to govern {BetweenTheTwoLadders} C.");
        }

        internal void AssertMachineIs(RazerPerformanceMode mode, RazerFanMode fan)
        {
            Assert.AreEqual(mode, Transport.Zone1Mode);
            Assert.AreEqual(mode, Transport.Zone2Mode);
            Assert.AreEqual(fan, Transport.Zone1FanMode);
            Assert.AreEqual(fan, Transport.Zone2FanMode);
        }

        public ValueTask DisposeAsync() => Runtime.DisposeAsync();
    }
}
