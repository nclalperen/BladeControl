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
/// performance mode. A single discovery just after a change may still describe the mode that was
/// left. Tightening on it is always safe. Relaxing on it is safe only when the new state is known
/// to have the highest limits there are, because then nothing left over can be too high.</para>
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
    public async Task ChangeThroughTheRuntimeRelaxesAtOnceAndIsConfirmedAfterFiveSeconds()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);

        // One second before a watchdog is due. That one must not count as the second
        // discovery: it would come a second after the first, not five.
        await rig.RunFor(4);
        rig.Telemetry.GpuThermalLimits = Balanced;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        rig.AssertStatusNames(Balanced);
        await rig.RunFor(4);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);

        await rig.AssertLimitsInForceAre(Balanced);
        await rig.RunFor(6);
        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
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
    /// The watchdog compares only the mode and would notice it later, by the limits the driver
    /// names then.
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

    // --- Higher limits after a change made through BladeControl ---------------------------------

    /// <summary>
    /// The change gives the GPU more power, so it gets warmer. That is no reason to end a session
    /// whose new limits allow it.
    /// </summary>
    [DataTestMethod]
    [DataRow("Silent", "Balanced")]
    [DataRow("Silent", "Custom Low/Medium")]
    [DataRow("Silent", "Custom Low/High")]
    [DataRow("Custom Low/Low", "Balanced")]
    [DataRow("Custom Low/Low", "Custom Low/Medium")]
    [DataRow("Custom Low/Low", "Custom Low/High")]
    public async Task AGpuThatWarmsUpAfterAChangeToHigherLimitsDoesNotEndTheSession(
        string from,
        string to)
    {
        await using Rig rig = Rig.Running(Profile(from).PerformanceMode, Silent);
        rig.Telemetry.FixedGpuTemperature = 74;
        await rig.RunFor(6);
        rig.Telemetry.GpuThermalLimits = Balanced;

        Assert.AreEqual(
            PerformanceApplyOutcome.Applied,
            rig.Runtime.ApplyPerformanceProfile(Profile(to)).Outcome);

        for (double celsius = 75; celsius <= 82; celsius++)
        {
            rig.Telemetry.FixedGpuTemperature = celsius;
            await rig.RunFor(0.5);
            Assert.AreEqual(RuntimeState.Running, rig.Runtime.State, $"At {celsius} C.");
        }

        await rig.RunFor(20);
        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        rig.AssertStatusNames(Balanced);
    }

    /// <summary>Too warm to start a session with, but not for the limits that were just named.</summary>
    [TestMethod]
    public async Task AGpuThatIsAlreadyWarmerInTheLookAfterTheChangeDoesNotEndTheSession()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.Telemetry.FixedGpuTemperature = 74;
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Balanced;
        rig.Telemetry.BeforeRead = _ => rig.Telemetry.FixedGpuTemperature = 82;

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        await rig.RunFor(20);

        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        rig.AssertStatusNames(Balanced);
    }

    [DataTestMethod]
    [DataRow(88.9, 10, false, DisplayName = "just below 89 for long")]
    [DataRow(89, 1, false, DisplayName = "at 89, twice")]
    [DataRow(89, 1.5, true, DisplayName = "at 89, three times")]
    [DataRow(91, 0.5, true, DisplayName = "at 91, once")]
    public async Task AGpuAtTheHigherLimitsStillEndsTheSessionRightAfterTheChange(
        double celsius,
        double seconds,
        bool handsOver)
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Balanced;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);

        rig.Telemetry.FixedGpuTemperature = celsius;
        await rig.RunFor(seconds);

        Assert.AreEqual(
            handsOver ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
            rig.Runtime.State);
    }

    /// <summary>The driver is late. Until it names the higher limits, nothing relaxes.</summary>
    [TestMethod]
    public async Task HigherLimitsTheDriverDoesNotNameYetDoNotCount()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        rig.Telemetry.GpuThermalLimits = Balanced;
        await rig.RunFor(10);

        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>The second look still comes, and still tightens.</summary>
    [TestMethod]
    public async Task TheSecondLookAfterAChangeToHigherLimitsStillTightens()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Balanced;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        rig.Telemetry.GpuThermalLimits = Silent;
        await rig.RunFor(10);

        Assert.AreEqual(RuntimeState.Running, rig.Runtime.State);
        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>
    /// These have the low limits, so higher ones named right after the change are left over from
    /// somewhere else.
    /// </summary>
    [DataTestMethod]
    [DataRow("Silent", "Custom Low/Low")]
    [DataRow("Silent", "Custom Medium/Low")]
    [DataRow("Custom Low/Low", "Silent")]
    [DataRow("Custom Low/Low", "Custom Medium/Low")]
    public async Task HigherLimitsNamedAfterAChangeToALowLevelDoNotCount(string from, string to)
    {
        await using Rig rig = Rig.Running(Profile(from).PerformanceMode, Silent);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Balanced;

        Assert.AreEqual(
            PerformanceApplyOutcome.Applied,
            rig.Runtime.ApplyPerformanceProfile(Profile(to)).Outcome);

        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>
    /// Asking for what something else has just set writes nothing. It stays a change from outside.
    /// </summary>
    [TestMethod]
    public async Task HigherLimitsOfAModeSetOutsideDoNotCountWhenItIsAskedForHere()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);

        Assert.AreEqual(
            PerformanceApplyOutcome.NoChangesRequired,
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced).Outcome);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>Only a change that was written and read back is known to be in force.</summary>
    [TestMethod]
    public async Task HigherLimitsAfterAChangeThatFailedDoNotCountAtOnce()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);

        // The two mode writes of the change itself, then the first of the attempt to undo it.
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 2);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
        Assert.IsFalse(
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced).Succeeded);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(0.5);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task UnknownLimitsAfterAChangeToBalancedStillEndTheSession()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = null;

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.Runtime.State);
    }

    [TestMethod]
    public async Task GoingBackToSilentBringsTheLowLimitsBackAtOnce()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Balanced;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Silent;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    // --- What the status says about the limits -------------------------------------------------

    /// <summary>
    /// The seconds in which the stricter set counts, although the driver already names the other.
    /// </summary>
    [TestMethod]
    public async Task TheStatusNamesTheStricterGpuLimitsWhileTheyCount()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);

        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task TheStatusNamesTheHigherGpuLimitsOnceTheyAreConfirmed()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(11);

        rig.AssertStatusNames(Balanced);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    [TestMethod]
    public async Task TheStatusNamesLowerGpuLimitsAtOnce()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.AssertStatusNames(Balanced);
        rig.Telemetry.GpuThermalLimits = Silent;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);

        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>The driver still names Balanced's limits, but the session does not use them.</summary>
    [TestMethod]
    public async Task TheStatusNamesTheStrictestGpuLimitsAfterAStartOutsideBalanced()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Silent, Balanced);

        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>When neither set is stricter throughout, what counts is a mix of both.</summary>
    [TestMethod]
    public async Task TheStatusNamesAMixWhenThatIsWhatCounts()
    {
        GpuThermalLimits first = FakeRuntimeTelemetry.Build(80, 88, 92);
        GpuThermalLimits second = FakeRuntimeTelemetry.Build(83, 85, 94);
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, first);
        rig.ChangeOutside(RazerPerformanceMode.Custom, second);
        await rig.RunFor(5.5);

        rig.AssertStatusNames(GpuThermalLimits.Stricter(first, second));
        Assert.AreEqual(new HandoverLimits(80, 85, 91), rig.Status.GpuLimits);
    }

    [TestMethod]
    public async Task TheStatusNamesNoGpuLimitsWithoutARunningSession()
    {
        await using Rig rig = new(RazerPerformanceMode.Balanced, Balanced);
        Assert.IsNull(rig.Status.GpuLimits);
        rig.Runtime.StartThermalControl();
        rig.AssertStatusNames(Balanced);
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.IsNull(rig.Status.GpuLimits, "Stopped.");

        rig.Runtime.StartThermalControl();
        rig.Telemetry.FixedCpuTemperature = 100;
        await rig.RunFor(1);
        Assert.AreEqual("EmergencyHandoff", rig.Status.State);
        Assert.IsNull(rig.Status.GpuLimits, "After an emergency.");
    }

    [TestMethod]
    public async Task TheStatusNamesTheCpuLimitsInEveryState()
    {
        var expected = new HandoverLimits(90, 95, 100);
        await using Rig rig = new(RazerPerformanceMode.Balanced, Balanced);
        Assert.AreEqual(expected, rig.Status.CpuLimits, "Stopped.");
        rig.Runtime.StartThermalControl();
        Assert.AreEqual(expected, rig.Status.CpuLimits, "Running.");
        rig.Telemetry.FixedCpuTemperature = 100;
        await rig.RunFor(1);
        Assert.AreEqual("EmergencyHandoff", rig.Status.State);
        Assert.AreEqual(expected, rig.Status.CpuLimits, "After an emergency.");

        await using Rig faulted = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        await faulted.RunFor(4);
        faulted.Transport.Zone1FanMode = RazerFanMode.Auto;
        faulted.Transport.Zone2FanMode = RazerFanMode.Auto;
        await faulted.RunFor(2);
        Assert.AreEqual("Faulted", faulted.Status.State);
        Assert.AreEqual(expected, faulted.Status.CpuLimits, "After a fault.");
    }

    /// <summary>The numbers have to be the ones the loop acts on, not a copy of them.</summary>
    [DataTestMethod]
    [DataRow(false, -0.1, 10, false, DisplayName = "just below 95 for long")]
    [DataRow(false, 0, 3, true, DisplayName = "at 95 for long")]
    [DataRow(true, -0.1, 0.5, false, DisplayName = "just below 100, once")]
    [DataRow(true, 0, 0.5, true, DisplayName = "at 100, once")]
    public async Task TheSessionHandsOverWhereTheStatusSaysForTheCpu(
        bool atOnce,
        double offset,
        double seconds,
        bool handsOver)
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        HandoverLimits? limits = rig.Status.CpuLimits;
        Assert.IsNotNull(limits);

        rig.Telemetry.FixedCpuTemperature =
            (atOnce ? limits.HandsOverAtOnce : limits.HandsOverIfItStays) + offset;
        await rig.RunFor(seconds);

        Assert.AreEqual(
            handsOver ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
            rig.Runtime.State);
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

        await rig.RunFor(6);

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
        await rig.RunFor(5.5);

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
    /// Another tool can select Overclock, which this build never writes. It cannot become
    /// a promise to restore, and trying to would make the stop itself throw.
    /// </summary>
    [TestMethod]
    public async Task StateThatCannotBeWrittenBackLeavesTheEarlierRestorationState()
    {
        await using Rig rig = Rig.Running(RazerPerformanceMode.Balanced, Balanced);
        rig.ChangeOutside(RazerPerformanceMode.Custom, Silent);
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Overclock;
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

    private static PerformanceProfile Profile(string name) => name switch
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
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a profile here.")
    };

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

        /// <summary>What a client is told.</summary>
        internal RuntimeStatusDto Status => RuntimeIpcDtoMapper.ToSummaryDto(Runtime.GetStatus());

        internal void AssertStatusNames(GpuThermalLimits expected) => Assert.AreEqual(
            new HandoverLimits(
                expected.CriticalCoolingCelsius,
                expected.SustainedEmergencyCelsius,
                expected.ImmediateEmergencyCelsius),
            Status.GpuLimits);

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
