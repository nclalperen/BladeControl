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
public abstract class PerformanceChangeDuringSessionCases
{
    /// <summary>
    /// Immediate handoff in Silent and Custom, an ordinary temperature in Balanced. One sample
    /// at this reading therefore shows which set of limits is in force.
    /// </summary>
    private protected const double BetweenTheTwoLadders = 79;

    private const string NotNamedYet = "The driver does not name the higher GPU thermal limits yet";
    private const string NamesOther = "The driver names other GPU thermal limits in Custom";

    private static readonly GpuThermalLimits Balanced = FakeRuntimeTelemetry.BalancedGpuLimits;
    private protected static readonly GpuThermalLimits Silent =
        FakeRuntimeTelemetry.ReferenceGpuLimits;

    private protected abstract SessionKind Kind { get; }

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
            Kind,
            silent ? RazerPerformanceMode.Silent : RazerPerformanceMode.Custom,
            Balanced);

        await rig.AssertLimitsInForceAre(Silent);
    }

    [TestMethod]
    public async Task StaleLimitsAtTheStartAreReplacedWhenTheDriverCatchesUp()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Balanced);
        await rig.RunFor(2);
        rig.Telemetry.GpuThermalLimits = Silent;
        await rig.RunFor(20);

        Assert.AreEqual(RuntimeState.Running, rig.State);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>Higher limits are not wrong outside Balanced, only unproven.</summary>
    [TestMethod]
    public async Task HigherLimitsOutsideBalancedApplyOnceConfirmed()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Custom, Balanced);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);

        await rig.AssertLimitsInForceAre(Balanced);
    }

    [TestMethod]
    public async Task StartInBalancedWithLimitsLeftOverFromSilentRelaxesOnceConfirmed()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Silent);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.Telemetry.FixedCpuTemperature = 92;
        await rig.RunFor(30);

        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
    }

    // --- Changes seen by the watchdog --------------------------------------------------------

    [TestMethod]
    public async Task ObservedChangeToLowerLimitsAppliesThemAtOnce()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.ChangeOutside(RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(5.5);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        await rig.AssertLimitsInForceAre(Silent, fromOutside: true);
    }

    /// <summary>Higher limits have to be seen twice before the ladder trusts them.</summary>
    [TestMethod]
    public async Task ObservedChangeToHigherLimitsKeepsTheLowerOnesAtFirst()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        await rig.AssertLimitsInForceAre(Silent, fromOutside: true);
    }

    [TestMethod]
    public async Task HigherLimitsApplyAfterTwoMatchingDiscoveries()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.ChangeOutside(RazerPerformanceMode.Silent, Balanced);
        await rig.RunFor(5.5);
        rig.Telemetry.GpuThermalLimits = Silent;
        await rig.RunFor(5.5);

        await rig.AssertLimitsInForceAre(Silent, fromOutside: true);
    }

    [TestMethod]
    public async Task DisagreeingDiscoveriesRestartTheConfirmation()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);
        rig.Telemetry.GpuThermalLimits = Silent;
        await rig.RunFor(5);
        rig.Telemetry.GpuThermalLimits = Balanced;
        await rig.RunFor(5);

        // Balanced, Silent, Balanced: two of three agree, but no two in a row.
        await rig.AssertLimitsInForceAre(Silent, fromOutside: true);
    }

    [TestMethod]
    public async Task ConfirmedLimitsAreNotReadAgain()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);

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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Custom, Balanced);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);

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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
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

        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>
    /// Something gives a fan back to the laptop in the middle of a change. The undoing of such a
    /// change takes the fan mode from fan 1, because the session holds the fans.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "fan 1, and the session ends")]
    [DataRow(false, DisplayName = "fan 2, and the session goes on")]
    public async Task AFanFoundInAutoInAFailedChangeIsTreatedAsEver(bool fan1)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(1);
        int writes = rig.Transport.WriteCount;
        rig.Transport.DisturbTheChangeTo(
            RazerPerformanceMode.Silent,
            RazerFanMode.Auto,
            fan1,
            fan2: !fan1);

        Assert.IsFalse(rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent).Succeeded);
        await rig.RunFor(1);

        Assert.AreEqual(writes + 4, rig.Transport.WriteCount);
        Assert.AreEqual(fan1 ? RuntimeState.Faulted : RuntimeState.Running, rig.State);
        rig.AssertMachineIs(
            RazerPerformanceMode.Balanced,
            fan1 ? RazerFanMode.Auto : RazerFanMode.Manual);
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
        await using Rig rig = Rig.Running(Kind, Profile(from).PerformanceMode, Silent);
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
            Assert.AreEqual(RuntimeState.Running, rig.State, $"At {celsius} C.");
        }

        await rig.RunFor(20);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Balanced);
    }

    /// <summary>Too warm to start a session with, but not for the limits that were just named.</summary>
    [TestMethod]
    public async Task AGpuThatIsAlreadyWarmerInTheLookAfterTheChangeDoesNotEndTheSession()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.Telemetry.FixedGpuTemperature = 74;
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Balanced;
        rig.Telemetry.BeforeRead = _ => rig.Telemetry.FixedGpuTemperature = 82;

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        await rig.RunFor(20);

        Assert.AreEqual(RuntimeState.Running, rig.State);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Balanced;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);

        rig.Telemetry.FixedGpuTemperature = celsius;
        await rig.RunFor(seconds);

        Assert.AreEqual(
            handsOver ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
            rig.State);
    }

    /// <summary>
    /// The driver is late. Until it names the higher limits, nothing relaxes. Then they count the
    /// first time, because the change that was written here is the other half of the proof.
    /// </summary>
    [TestMethod]
    public async Task HigherLimitsTheDriverDoesNotNameYetDoNotCount()
    {
        await using Rig rig =
            Rig.Running(Kind, RazerPerformanceMode.Silent, Known(silent: true).Limits);
        await rig.RunFor(1);

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        await rig.RunFor(8.5);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);

        await rig.RunUntilLooks(3);
        rig.AssertStatusNames(Balanced);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>The second look still comes, and still tightens.</summary>
    [TestMethod]
    public async Task TheSecondLookAfterAChangeToHigherLimitsStillTightens()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = Balanced;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);
        rig.Telemetry.GpuThermalLimits = Silent;
        await rig.RunFor(10);

        Assert.AreEqual(RuntimeState.Running, rig.State);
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
        await using Rig rig = Rig.Running(Kind, Profile(from).PerformanceMode, Silent);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);

        Assert.AreEqual(
            PerformanceApplyOutcome.NoChangesRequired,
            rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced).Outcome);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent, fromOutside: true);
    }

    /// <summary>Only a change that was written and read back is known to be in force.</summary>
    [TestMethod]
    public async Task HigherLimitsAfterAChangeThatFailedDoNotCountAtOnce()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        await rig.RunFor(1);
        rig.Telemetry.GpuThermalLimits = null;
        rig.Telemetry.GpuName = "Fake GPU";

        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Balanced);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
    }

    [TestMethod]
    public async Task GoingBackToSilentBringsTheLowLimitsBackAtOnce()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);

        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent, fromOutside: true);
    }

    [TestMethod]
    public async Task TheStatusNamesTheHigherGpuLimitsOnceTheyAreConfirmed()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(11);

        rig.AssertStatusNames(Balanced);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    [TestMethod]
    public async Task TheStatusNamesLowerGpuLimitsAtOnce()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Balanced);

        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>When neither set is stricter throughout, what counts is a mix of both.</summary>
    [TestMethod]
    public async Task TheStatusNamesAMixWhenThatIsWhatCounts()
    {
        GpuThermalLimits first = FakeRuntimeTelemetry.Build(80, 88, 92);
        GpuThermalLimits second = FakeRuntimeTelemetry.Build(83, 85, 94);
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, first);
        rig.ChangeOutside(RazerPerformanceMode.Custom, second);
        await rig.RunFor(5.5);

        rig.AssertStatusNames(GpuThermalLimits.Stricter(first, second));
        Assert.AreEqual(Kind.GpuLimits(new HandoverLimits(80, 85, 91)), rig.Status.GpuLimits);
    }

    [TestMethod]
    public async Task TheStatusNamesNoGpuLimitsWithoutARunningSession()
    {
        await using Rig rig = new(Kind, RazerPerformanceMode.Balanced, Balanced);
        Assert.IsNull(rig.Status.GpuLimits);
        rig.Start();
        rig.AssertStatusNames(Balanced);
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.IsNull(rig.Status.GpuLimits, "Stopped.");

        rig.Start();
        rig.Telemetry.MissingCpu = true;
        await rig.RunFor(1);
        Assert.AreEqual("EmergencyHandoff", rig.Status.State);
        Assert.IsNull(rig.Status.GpuLimits, "After an emergency.");
    }

    [TestMethod]
    public async Task TheStatusNamesTheCpuLimitsInEveryState()
    {
        var expected = new HandoverLimits(90, 95, null, 100);
        await using Rig rig = new(Kind, RazerPerformanceMode.Balanced, Balanced);
        Assert.AreEqual(expected, rig.Status.CpuLimits, "Stopped.");
        rig.Start();
        Assert.AreEqual(expected, rig.Status.CpuLimits, "Running.");
        rig.Telemetry.MissingCpu = true;
        await rig.RunFor(1);
        Assert.AreEqual("EmergencyHandoff", rig.Status.State);
        Assert.AreEqual(expected, rig.Status.CpuLimits, "After an emergency.");

        await using Rig faulted = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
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
    [DataRow(false, 0, 4.5, false, DisplayName = "at 95 nine times")]
    [DataRow(false, 0, 5, true, DisplayName = "at 95 ten times")]
    [DataRow(true, 0, 4.5, false, DisplayName = "at 100 nine times")]
    [DataRow(true, 0, 5, true, DisplayName = "at 100 ten times")]
    public async Task TheSessionHandsOverWhereTheStatusSaysForTheCpu(
        bool whereItSlowsDown,
        double offset,
        double seconds,
        bool handsOver)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        HandoverLimits? limits = rig.Status.CpuLimits;
        Assert.IsNotNull(limits);

        rig.Telemetry.FixedCpuTemperature =
            (whereItSlowsDown ? limits.SlowsDownAt : limits.HandsOverIfItStays) + offset;
        await rig.RunFor(seconds);

        Assert.AreEqual(
            handsOver ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
            rig.State);
    }

    // --- A mode that does not qualify ----------------------------------------------------------

    [TestMethod]
    [DataRow(true, DisplayName = "changed through BladeControl")]
    [DataRow(false, DisplayName = "changed outside")]
    public async Task UnqualifiedModeHandsBackAndLatchesOnlyAfterAChangeMadeHere(
        bool throughRuntime)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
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

        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        rig.Telemetry.GpuThermalLimits = Silent;
        if (!throughRuntime)
        {
            rig.AssertEndedByTheChangeFromOutside();
            rig.Start();
            Assert.AreEqual(RuntimeState.Running, rig.State);
            return;
        }

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        Assert.ThrowsException<RuntimeOwnershipException>(rig.Runtime.StartThermalControl);
    }

    /// <summary>Limits lost before they were confirmed leave nothing to run against.</summary>
    [TestMethod]
    public async Task LosingTheLimitsDuringConfirmationHandsBack()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunFor(15.5);

        rig.AssertEndedByTheChangeFromOutside();
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
    }

    /// <summary>
    /// A CPU at 91 C cannot start a session, but a running one answers it with maximum fans. It
    /// neither ends the session nor postpones the higher limits.
    /// </summary>
    [TestMethod]
    public async Task HotCpuDuringConfirmationDoesNotPostponeRelaxing()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Silent, Silent);
        rig.ChangeOutside(RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(5.5);
        rig.Telemetry.FixedCpuTemperature = 91;
        await rig.RunFor(5);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Balanced);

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
        await using Rig rig = Rig.Running(Kind, mode, limits);
        List<string> lines = rig.CollectSlipLines();

        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(1 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(slips, lines.Count, "One line for each.");

        rig.Telemetry.GpuThermalLimits = limits;
        await rig.RunFor(20);
        Assert.AreEqual(2 + slips, rig.Telemetry.QualificationReads, "The next good one confirms.");
        Assert.AreEqual(RuntimeState.Running, rig.State);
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
        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(slips, lines.Count, "One line for each.");
        StringAssert.Contains(lines[0], "Performance mode changed from");
        StringAssert.Contains(lines[^1], $"attempt {slips} of 3");
        StringAssert.Contains(lines[^1], "max operating 75 C");

        rig.Telemetry.GpuThermalLimits = Known(toSilent).Limits;
        await rig.RunFor(20);
        Assert.AreEqual(RuntimeState.Running, rig.State);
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
        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(slips, lines.Count, "One line for each.");

        rig.Telemetry.GpuThermalLimits = Known(toSilent).Limits;
        await rig.RunFor(20);
        Assert.AreEqual(4 + slips, rig.Telemetry.QualificationReads, "The next good one confirms.");
        Assert.AreEqual(RuntimeState.Running, rig.State);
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
        Assert.AreEqual(RuntimeState.Running, rig.State);

        await rig.AssertLimitsInForceAre(Silent, fromOutside: !throughRuntime);
    }

    /// <summary>At a confirmation the limits in force stay, in the stricter direction too.</summary>
    [TestMethod]
    [DataRow(true, DisplayName = "to Silent")]
    [DataRow(false, DisplayName = "to Balanced")]
    public async Task ASlipWhileAChangeIsConfirmedLeavesTheLimitsAsTheyAre(bool toSilent)
    {
        await using Rig rig = await ConfirmedIn(silent: !toSilent);
        rig.Change(toSilent, throughRuntime: false, Known(toSilent).Limits);
        await rig.RunUntilLooks(3);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(4);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        await rig.AssertLimitsInForceAre(Silent, fromOutside: true);
    }

    /// <summary>
    /// The driver was late and still named the higher limits after the change. In Silent only the
    /// strictest are right, so a slip puts them in force. In Custom the high ones may be right.
    /// </summary>
    [TestMethod]
    [DataRow(true, true, DisplayName = "Silent, chosen in BladeControl")]
    [DataRow(true, false, DisplayName = "Silent, chosen outside")]
    [DataRow(false, true, DisplayName = "Custom with GPU High")]
    public async Task ASlipWhileAChangeIsConfirmedPutsTheStrictestInForceOnlyInSilent(
        bool toSilent,
        bool throughRuntime)
    {
        await using Rig rig = await ConfirmedInCustom(gpuHigh: true);
        if (toSilent)
        {
            rig.Change(toSilent: true, throughRuntime, Known(silent: false).Limits);
        }
        else
        {
            Assert.IsTrue(rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(
                RazerCpuPerformanceLevel.Medium,
                RazerGpuPerformanceLevel.High)).Succeeded);
        }

        await rig.RunUntilLooks(3);
        rig.AssertStatusNames(Balanced);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(4);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(toSilent ? Silent : Balanced);

        rig.Telemetry.GpuThermalLimits = Known(toSilent).Limits;
        await rig.RunFor(5);
        Assert.AreEqual(5, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(toSilent ? Silent : Balanced);
    }

    /// <summary>
    /// Balanced's own limits were in force from the start there. A slip is no reason to end the
    /// session of a GPU that is merely warm from a game.
    /// </summary>
    [TestMethod]
    public async Task ASlipAfterAStartInBalancedKeepsItsLimits()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(2);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// A look takes time, so less than five seconds lie between its end and the next check. That
    /// must not leave the check after a slip out. In Silent a slip puts other limits in force, and
    /// that must not start the wait anew.
    /// </summary>
    [TestMethod]
    [DataRow(false, DisplayName = "in Balanced")]
    [DataRow(true, DisplayName = "in Silent")]
    public async Task ASlipAtAConfirmationIsAskedAgainAtTheVeryNextCheck(bool silent)
    {
        (RazerPerformanceMode mode, GpuThermalLimits limits) = Known(silent);
        await using Rig rig = Rig.Running(Kind, mode, limits);
        List<string> lines = rig.CollectSlipLines();
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(400);
        rig.Telemetry.GpuThermalLimits = null;

        // A little over twelve seconds: the checks at five and at ten, not the one at fifteen.
        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 24);

        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(2, lines.Count);
    }

    [TestMethod]
    public async Task TheThirdLookInARowWithoutLimitsEndsTheSession()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunFor(30);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        Assert.AreEqual(4, rig.Telemetry.QualificationReads, "One to start, then three.");
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        rig.Telemetry.GpuThermalLimits = Balanced;
        Assert.ThrowsException<RuntimeOwnershipException>(rig.Runtime.StartThermalControl);
    }

    /// <summary>
    /// A further change does not start a new count. Only good limits do. So after three quick
    /// changes a driver that stays silent ends the session at the next regular look.
    /// </summary>
    [TestMethod]
    [DataRow(0, DisplayName = "all at once")]
    [DataRow(2, DisplayName = "two seconds apart")]
    public async Task AfterThreeSlipsOnQuickChangesTheNextRegularOneEndsTheSession(double apart)
    {
        await using Rig rig = await ConfirmedIn(silent: false);
        rig.Change(toSilent: true, throughRuntime: true, limits: null);
        await rig.RunFor(apart);
        rig.Change(toSilent: false, throughRuntime: true, limits: null);
        await rig.RunFor(apart);
        rig.Change(toSilent: true, throughRuntime: true, limits: null);
        Assert.AreEqual(5, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        await rig.RunUntilLooks(6);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    /// <summary>
    /// The app can ask for the next change as soon as the last one is answered. One slip of the
    /// driver can then spoil three looks, and that says nothing against a cool laptop.
    /// </summary>
    [TestMethod]
    public async Task ThreeQuickChangesDuringOneSlipDoNotEndTheSession()
    {
        await using Rig rig = await ConfirmedIn(silent: false);
        List<string> lines = rig.CollectSlipLines();
        rig.Telemetry.WorkDuration = TimeSpan.FromMilliseconds(400);
        rig.Telemetry.GpuThermalLimits = null;

        TimeSpan first = rig.Now;
        rig.ChangeHere("Silent");
        await rig.RunFor(0.5);
        rig.ChangeHere("Custom Low/High");
        await rig.RunFor(0.5);
        Assert.IsTrue(rig.Now - first < BladeRuntime.GpuLimitConfirmationInterval);
        rig.ChangeHere("Balanced");

        Assert.AreEqual(5, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);
        Assert.AreEqual(3, lines.Count, "One line for each.");
        StringAssert.Contains(lines[0], "(attempt 1 of 3)");
        StringAssert.Contains(lines[1], "(attempt 2 of 3)");
        StringAssert.Contains(lines[2], "within five seconds, so the next regular one decides");
        Assert.IsFalse(lines[2].Contains("attempt", StringComparison.Ordinal), lines[2]);

        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        await rig.RunUntilLooks(6);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Balanced);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>Counted from the beginning of the first change to that of the third.</summary>
    [TestMethod]
    [DataRow(4.5, true)]
    [DataRow(5, false)]
    public async Task TheThirdSlipEndsTheSessionOnlyFiveSecondsAfterTheFirst(
        double seconds,
        bool goesOn)
    {
        await using Rig rig = await ConfirmedIn(silent: false);
        TimeSpan first = rig.Now;
        rig.Change(toSilent: true, throughRuntime: true, limits: null);
        await rig.RunFor(2);
        rig.Change(toSilent: false, throughRuntime: true, limits: null);
        await rig.RunFor(seconds - 2);
        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(TimeSpan.FromSeconds(seconds), rig.Now - first);

        rig.Change(toSilent: true, throughRuntime: true, limits: null);

        Assert.AreEqual(
            goesOn ? RuntimeState.Running : RuntimeState.EmergencyHandoff,
            rig.State);
    }

    /// <summary>
    /// However quick the changes are, a GPU temperature that is missing a second time leaves
    /// nothing to go by.
    /// </summary>
    [TestMethod]
    [DataRow("missing, missing")]
    [DataRow("slip, missing, missing")]
    [DataRow("missing, slip, missing")]
    [DataRow("slip, slip, missing, missing")]
    public async Task QuickChangesThatMissTheGpuTemperatureTwiceEndTheSession(string row)
    {
        string[] looks = row.Split(", ");
        await using Rig rig = await ConfirmedIn(silent: false);
        bool toSilent = true;
        foreach (string look in looks)
        {
            Assert.AreEqual(RuntimeState.Running, rig.State, "Before the last one.");

            // Without a good reading since the last look, a change is refused.
            await rig.RunFor(0.5);
            rig.ChangeHere(toSilent ? "Silent" : "Balanced", look);
            toSilent = !toSilent;
        }

        Assert.AreEqual(2 + looks.Length, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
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
        Assert.AreEqual(RuntimeState.Running, rig.State, "Two, a good one, two more.");

        rig.Telemetry.GpuThermalLimits = Balanced;
        await rig.RunFor(5.5);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>Asking again is for a healthy laptop. Anything else that fails ends it at once.</summary>
    [TestMethod]
    [DataRow("card", DisplayName = "a graphics card without known limits")]
    [DataRow("cpu", DisplayName = "no CPU temperature")]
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
            default:
                rig.Telemetry.CpuProviderProvenanceSafe = false;
                break;
        }

        rig.Change(toSilent: true, throughRuntime: true, limits: null);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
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
        await using Rig rig = Rig.Running(Kind, mode, limits);
        rig.Heat(cpu);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(1 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.State);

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
        await using Rig rig = await ConfirmedInCustom(gpuHigh: true);
        GpuThermalLimits limits = Known(silent: false).Limits;
        rig.Change(toSilent: false, throughRuntime: true, limits);
        rig.Heat(cpu);
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(3 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        rig.Telemetry.GpuThermalLimits = limits;
        await rig.RunFor(20);
        Assert.AreEqual(4 + slips, rig.Telemetry.QualificationReads);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>Only the look itself is spoiled, so nothing but the look can end the session.</summary>
    [TestMethod]
    [DataRow(true, DisplayName = "no CPU temperature")]
    [DataRow(false, DisplayName = "an old CPU temperature")]
    public async Task AConfirmationWithoutLimitsOrACpuTemperatureEndsTheSession(bool missing)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = null;
        rig.OnlyDuringLooks(looking =>
        {
            rig.Telemetry.MissingCpu = looking && missing;
            rig.Telemetry.CpuAge = TimeSpan.FromSeconds(looking && !missing ? 3 : 0);
        });
        await rig.RunFor(7);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        StringAssert.Contains(
            rig.Runtime.GetStatus().EmergencyStatus,
            "no longer available");
    }

    /// <summary>
    /// In a look without limits, a GPU temperature that is too old counts as a missing one: that is
    /// forgiven once in a row, and not after a change from outside.
    /// </summary>
    /// <remarks>
    /// The real service gives both readings of a look the same time, so this guards the rule and
    /// not a case that was seen on the laptop.
    /// </remarks>
    [TestMethod]
    [DataRow("at a confirmation")]
    [DataRow("twice in a row")]
    [DataRow("after a change here")]
    [DataRow("after a change from outside")]
    public async Task ALookWithoutLimitsAndWithAnOldGpuTemperatureIsForgivenOnce(string when)
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        await rig.RunFor(1);
        rig.OnlyDuringLooks(looking =>
            rig.Telemetry.GpuAge = TimeSpan.FromSeconds(looking ? 3 : 0));
        List<string> lines = rig.CollectLines("The GPU temperature could not be read");
        rig.Telemetry.GpuThermalLimits = null;
        if (when.StartsWith("after a change", StringComparison.Ordinal))
        {
            rig.Change(
                toSilent: true,
                throughRuntime: when == "after a change here",
                limits: null);
        }

        await rig.RunUntilLooks(2);

        if (when == "after a change from outside")
        {
            rig.AssertEndedByTheChangeFromOutside();
            return;
        }

        // The same limits as after a missing one: the lowest once the mode is another.
        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(1, lines.Count);
        rig.AssertStatusNames(when == "after a change here" ? Silent : Balanced);
        if (when == "twice in a row")
        {
            await rig.RunUntilLooks(3);
            Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
            StringAssert.Contains(
                rig.Runtime.GetStatus().EmergencyStatus,
                "no longer available");
        }

        if (when != "at a confirmation")
        {
            return;
        }

        rig.Telemetry.BeforeRead = null;
        rig.Telemetry.GpuAge = TimeSpan.Zero;
        rig.Telemetry.GpuThermalLimits = Balanced;
        await rig.RunFor(20);
        Assert.AreEqual(3, rig.Telemetry.QualificationReads, "The next good one confirms.");
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// Right after a change it is as with good limits: heat ends the session after one from
    /// outside, and not after one that was let through here.
    /// </summary>
    [TestMethod]
    [DataRow(true, true, DisplayName = "in BladeControl, CPU at 92 C")]
    [DataRow(false, true, DisplayName = "outside, CPU at 92 C")]
    [DataRow(true, false, DisplayName = "in BladeControl, GPU at 82 C")]
    [DataRow(false, false, DisplayName = "outside, GPU at 82 C")]
    public async Task ASlipRightAfterAChangeTreatsHeatAsGoodLimitsDo(bool throughRuntime, bool cpu)
    {
        await using Rig rig = await ConfirmedInCustom(gpuHigh: true);
        rig.OnlyDuringLooks(looking =>
        {
            rig.Telemetry.FixedCpuTemperature = looking && cpu ? 92 : 50;
            rig.Telemetry.FixedGpuTemperature = looking && !cpu ? 82 : 45;
        });

        rig.Change(toSilent: false, throughRuntime, limits: null);
        await rig.RunUntilLooks(3);

        if (!throughRuntime)
        {
            rig.AssertEndedByTheChangeFromOutside();
            return;
        }

        Assert.AreEqual(RuntimeState.Running, rig.State);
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
        await using Rig rig = await ConfirmedInCustom(gpuHigh: true);
        // From 75 C on a change made here is refused. The card gets warmer right after it.
        rig.Telemetry.FixedGpuTemperature = throughRuntime ? 74 : 78;
        rig.Change(toSilent: false, throughRuntime, limits: null);
        rig.Telemetry.FixedGpuTemperature = 78;
        await rig.RunUntilLooks(2 + slips);

        // Three readings from 77 C end a session under the strictest limits.
        await rig.RunFor(3);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        await rig.RunFor(20);
        Assert.AreEqual(3 + slips, rig.Telemetry.QualificationReads, "The next good one confirms.");
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// The regular check saw Balanced, and the read of the whole state right after it something
    /// else. Then it is not known to be Balanced, and the limits in force may be too high.
    /// </summary>
    [TestMethod]
    public async Task ASlipWhileTheModeIsStillMovingCountsTheStrictest()
    {
        await using Rig rig = await ConfirmedInCustom(gpuHigh: true);
        rig.SetMode(RazerPerformanceMode.Balanced);
        int third = rig.Transport.Requests.Count + 3;
        rig.Transport.AfterRequest = _ =>
        {
            // The check reads two halves, and then the full state is read.
            if (rig.Transport.Requests.Count == third)
            {
                rig.SetMode(RazerPerformanceMode.Silent);
            }
        };
        rig.Telemetry.GpuThermalLimits = null;
        await rig.RunUntilLooks(3);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);

        rig.Telemetry.GpuThermalLimits = Known(silent: true).Limits;
        await rig.RunFor(16);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>
    /// The mode stays Custom. A level chosen here is looked at like a mode. One from outside shows
    /// only when the driver names other limits, and until then nothing changes.
    /// </summary>
    [TestMethod]
    [DataRow(true, true, 1, DisplayName = "to GPU High in BladeControl, once")]
    [DataRow(true, true, 2, DisplayName = "to GPU High in BladeControl, twice")]
    [DataRow(true, false, 1, DisplayName = "to GPU High outside, once")]
    [DataRow(true, false, 2, DisplayName = "to GPU High outside, twice")]
    [DataRow(false, true, 1, DisplayName = "to GPU Low in BladeControl, once")]
    [DataRow(false, true, 2, DisplayName = "to GPU Low in BladeControl, twice")]
    [DataRow(false, false, 1, DisplayName = "to GPU Low outside, once")]
    [DataRow(false, false, 2, DisplayName = "to GPU Low outside, twice")]
    public async Task ASlipOnAChangeOfLevelInsideCustomOnlyAsksAgain(
        bool toHigh,
        bool throughRuntime,
        int slips)
    {
        await using Rig rig = await ConfirmedInCustom(gpuHigh: !toHigh);
        RazerGpuPerformanceLevel level =
            toHigh ? RazerGpuPerformanceLevel.High : RazerGpuPerformanceLevel.Low;
        rig.Telemetry.GpuThermalLimits = null;
        if (throughRuntime)
        {
            Assert.IsTrue(rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(
                RazerCpuPerformanceLevel.Medium,
                level)).Succeeded);
            await rig.RunUntilLooks(2 + slips);
        }
        else
        {
            rig.Transport.GpuLevel = level;
            await rig.RunFor(5 * slips);
        }

        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(throughRuntime || toHigh ? Silent : Balanced);

        rig.Telemetry.GpuThermalLimits = Known(silent: !toHigh).Limits;
        await rig.RunFor(16);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        await rig.AssertLimitsInForceAre(toHigh ? Balanced : Silent);
    }

    /// <summary>
    /// Coming from lower limits, those hold until the driver names Balanced's. Once is enough,
    /// because the change was written here and read back.
    /// </summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public async Task AfterASlipOnTheWayToBalancedTheLowerLimitsHoldUntilTheFirstGoodAnswer(
        int slips)
    {
        await using Rig rig = await ConfirmedIn(silent: true);
        rig.Change(toSilent: false, throughRuntime: true, limits: null);
        await rig.RunUntilLooks(2 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);

        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        await rig.RunUntilLooks(3 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Balanced);
        await rig.AssertLimitsInForceAre(Balanced);
    }

    /// <summary>
    /// The warm game. The change gives the GPU more power, and the look right after it brings no
    /// high limits: the driver answers one degree off, without a temperature, or still with those
    /// of the state that was left. The next answer names them, before the card is too warm for
    /// the low ones.
    /// </summary>
    [TestMethod]
    [DataRow("Silent", "Balanced", "slip")]
    [DataRow("Silent", "Custom Low/Medium", "slip")]
    [DataRow("Silent", "Custom Low/High", "slip")]
    [DataRow("Custom Low/Low", "Balanced", "slip")]
    [DataRow("Custom Low/Low", "Custom Low/Medium", "slip")]
    [DataRow("Custom Low/Low", "Custom Low/High", "slip")]
    [DataRow("Silent", "Balanced", "missing")]
    [DataRow("Silent", "Custom Low/Medium", "missing")]
    [DataRow("Silent", "Custom Low/High", "missing")]
    [DataRow("Custom Low/Low", "Custom Low/High", "missing")]
    [DataRow("Silent", "Balanced", "late")]
    [DataRow("Silent", "Custom Low/Medium", "late")]
    [DataRow("Silent", "Custom Low/High", "late")]
    [DataRow("Custom Low/Low", "Custom Low/High", "late")]
    public async Task AWarmGpuGoesOnWhenTheHighLimitsAreNamedOnlyAtTheNextLook(
        string from,
        string to,
        string firstLook)
    {
        await using Rig rig = await ConfirmedAtTheLowLimitsOf(from);
        rig.Telemetry.FixedGpuTemperature = 74;
        await rig.RunFor(1);
        rig.ChangeHere(to, firstLook);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);

        rig.Telemetry.FixedGpuTemperature = 76;
        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        await rig.RunUntilLooks(4);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        rig.Telemetry.FixedGpuTemperature = 82;
        await rig.RunFor(20);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Balanced);
    }

    /// <summary>
    /// The change alone raises nothing. A card that is too warm for the low limits before the
    /// driver has named the high ones ends the session, as it does without a change.
    /// </summary>
    [TestMethod]
    [DataRow("Balanced", "slip", 76.9, 5, false)]
    [DataRow("Balanced", "slip", 77, 1, false)]
    [DataRow("Balanced", "slip", 77, 1.5, true)]
    [DataRow("Balanced", "slip", 79, 0.5, true)]
    [DataRow("Balanced", "missing", 77, 1.5, true)]
    [DataRow("Balanced", "missing", 79, 0.5, true)]
    [DataRow("Balanced", "late", 77, 1.5, true)]
    [DataRow("Balanced", "late", 79, 0.5, true)]
    [DataRow("Custom Low/High", "slip", 77, 1, false)]
    [DataRow("Custom Low/High", "slip", 77, 1.5, true)]
    [DataRow("Custom Low/High", "slip", 79, 0.5, true)]
    [DataRow("Custom Low/High", "missing", 79, 0.5, true)]
    [DataRow("Custom Low/High", "late", 79, 0.5, true)]
    public async Task UntilTheHighLimitsAreNamedTheLowOnesEndTheSession(
        string to,
        string firstLook,
        double celsius,
        double seconds,
        bool handsOver)
    {
        await using Rig rig = await ConfirmedAtTheLowLimitsOf("Silent");
        rig.ChangeHere(to, firstLook);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        // The driver would name them now, but it has not been asked again.
        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        rig.Telemetry.FixedGpuTemperature = celsius;
        await rig.RunFor(seconds);

        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        Assert.AreEqual(
            handsOver ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
            rig.State);
    }

    /// <summary>
    /// Only a change that was written here and read back is half of the proof. After any other one
    /// the driver has to name the high limits twice.
    /// </summary>
    [TestMethod]
    [DataRow("Balanced outside")]
    [DataRow("Custom with GPU High outside")]
    [DataRow("GPU High outside, inside Custom")]
    [DataRow("Balanced here, failed")]
    public async Task AfterASlipOnAnyOtherChangeOneGoodAnswerRaisesNothing(string change)
    {
        bool insideCustom = change == "GPU High outside, inside Custom";
        await using Rig rig = insideCustom
            ? await ConfirmedInCustom(gpuHigh: false)
            : await ConfirmedIn(silent: true);
        rig.Telemetry.GpuThermalLimits = null;
        switch (change)
        {
            case "Balanced outside":
                rig.SetMode(RazerPerformanceMode.Balanced);
                break;
            case "Custom with GPU High outside":
                rig.SetMode(RazerPerformanceMode.Custom);
                rig.Transport.GpuLevel = RazerGpuPerformanceLevel.High;
                break;
            case "GPU High outside, inside Custom":
                rig.Transport.GpuLevel = RazerGpuPerformanceLevel.High;
                break;
            default:
                // The two mode writes of the change itself, then the first of the attempt to
                // undo it.
                rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 2);
                rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
                Assert.IsFalse(rig.Runtime.ApplyPerformanceProfile(
                    PerformanceProfile.Balanced).Succeeded);
                rig.SetMode(RazerPerformanceMode.Balanced);
                break;
        }

        if (insideCustom)
        {
            // Only the limits are asked for there: once without an answer, then once with one.
            await rig.RunUntilLimitQuestions(1);
            rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
            await rig.RunUntilLimitQuestions(2);
        }
        else
        {
            await rig.RunUntilLooks(3);
            rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
            await rig.RunUntilLooks(4);
        }

        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(
            Silent,
            fromOutside: change != "Balanced here, failed");
    }

    /// <summary>An answer that comes without a sound CPU temperature is not the one that counts.</summary>
    [TestMethod]
    [DataRow("Balanced", true, DisplayName = "Balanced, no CPU temperature")]
    [DataRow("Balanced", false, DisplayName = "Balanced, an old CPU temperature")]
    [DataRow("Custom Low/High", true, DisplayName = "GPU High, no CPU temperature")]
    [DataRow("Custom Low/High", false, DisplayName = "GPU High, an old CPU temperature")]
    public async Task HighLimitsWithoutASoundCpuTemperatureRaiseNothingAfterASlip(
        string to,
        bool missing)
    {
        await using Rig rig = await ConfirmedAtTheLowLimitsOf("Silent");
        rig.ChangeHere(to, "slip");
        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        rig.OnlyDuringLooks(looking =>
        {
            rig.Telemetry.MissingCpu = looking && missing;
            rig.Telemetry.CpuAge = TimeSpan.FromSeconds(looking && !missing ? 3 : 0);
        });
        await rig.RunUntilLooks(4);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);

        rig.Telemetry.BeforeRead = null;
        rig.Telemetry.MissingCpu = false;
        rig.Telemetry.CpuAge = TimeSpan.Zero;
        await rig.RunFor(11);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Balanced);
    }

    /// <summary>
    /// The regular check does not read the GPU level, so only the driver shows that something else
    /// has lowered it since. Then nothing is left of the change that was made here.
    /// </summary>
    [TestMethod]
    [DataRow("slip")]
    [DataRow("missing")]
    [DataRow("late")]
    public async Task AGpuLevelLoweredOutsideAfterASlipKeepsTheLowLimits(string firstLook)
    {
        await using Rig rig = await ConfirmedAtTheLowLimitsOf("Custom Low/Low");
        List<string> notYet = rig.CollectLines(NotNamedYet);
        List<string> other = rig.CollectLines(NamesOther);
        rig.ChangeHere("Custom Low/High", firstLook);
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.Low;
        rig.Telemetry.GpuThermalLimits = Known(silent: true).Limits;

        for (int check = 0; check < 5; check++)
        {
            await rig.RunFor(5);
            Assert.AreEqual(RuntimeState.Running, rig.State);
            rig.AssertStatusNames(Silent);
        }

        Assert.AreEqual(1, notYet.Count, "They are the ones in force, so nothing is other.");
        Assert.AreEqual(0, other.Count);
        await rig.AssertLimitsInForceAre(Silent);
    }

    /// <summary>The driver has named the high ones here, so the low ones are other limits.</summary>
    [TestMethod]
    public async Task LowLimitsAfterTheDriverNamedTheHighOnesAreToldAsOther()
    {
        await using Rig rig = await ConfirmedIn(silent: true);
        List<string> notYet = rig.CollectLines(NotNamedYet);
        List<string> other = rig.CollectLines(NamesOther);
        rig.ChangeOutside(RazerPerformanceMode.Custom, Known(silent: false).Limits);
        await rig.RunUntilLooks(3);
        rig.Telemetry.GpuThermalLimits = Known(silent: true).Limits;
        await rig.RunUntilLooks(4);

        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);
        Assert.AreEqual(1, other.Count);
        Assert.AreEqual(0, notYet.Count);
    }

    /// <summary>
    /// The wait for the high limits belongs to the change that began it. After a later one to
    /// Silent, a driver that is late raises nothing by naming them once.
    /// </summary>
    [TestMethod]
    [DataRow(true, DisplayName = "Silent chosen in BladeControl")]
    [DataRow(false, DisplayName = "Silent chosen outside")]
    public async Task ALaterChangeToSilentEndsTheWaitForTheHighLimits(bool throughRuntime)
    {
        await using Rig rig = await ConfirmedAtTheLowLimitsOf("Silent");
        rig.ChangeHere("Balanced", "slip");
        await rig.RunFor(1);
        rig.Change(toSilent: true, throughRuntime, Known(silent: false).Limits);
        await rig.RunUntilLooks(4);

        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);
        await rig.AssertLimitsInForceAre(Silent, fromOutside: !throughRuntime);
    }

    /// <summary>
    /// Only the very next answer completes the proof. If it names the low limits, the high ones
    /// have to be named twice, as after any other change.
    /// </summary>
    [TestMethod]
    [DataRow("Balanced")]
    [DataRow("Custom Low/High")]
    public async Task AfterASlipAndALowAnswerTheHighLimitsHaveToBeNamedTwice(string to)
    {
        await using Rig rig = await ConfirmedAtTheLowLimitsOf("Silent");
        rig.ChangeHere(to, "slip");
        rig.Telemetry.GpuThermalLimits = Known(silent: true).Limits;
        await rig.RunUntilLooks(4);
        await rig.RunFor(0.5);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);

        // From here on one regular check every five seconds, and each of them asks the driver.
        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        int asked = rig.Telemetry.QualificationReads + rig.Telemetry.LimitQuestions;
        await rig.RunFor(5);
        Assert.AreEqual(
            asked + 1,
            rig.Telemetry.QualificationReads + rig.Telemetry.LimitQuestions);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);

        await rig.RunFor(5);
        Assert.AreEqual(
            asked + 2,
            rig.Telemetry.QualificationReads + rig.Telemetry.LimitQuestions);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Balanced);
        await rig.AssertLimitsInForceAre(Balanced);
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
        Assert.AreEqual(RuntimeState.Running, rig.State);

        await rig.AssertLimitsInForceAre(Silent, fromOutside: !throughRuntime);
    }

    /// <summary>
    /// The limits of a change written here to GPU High count at once when they are named. A slip
    /// names none, and then the strictest known ones count until the driver names the high ones.
    /// </summary>
    [TestMethod]
    [DataRow(true, 1, DisplayName = "GPU High, once")]
    [DataRow(true, 2, DisplayName = "GPU High, twice")]
    [DataRow(false, 1, DisplayName = "GPU Medium, once")]
    [DataRow(false, 2, DisplayName = "GPU Medium, twice")]
    public async Task ASlipOnAChangeHereToAHighLevelCountsTheStrictestUntilTheFirstGoodAnswer(
        bool high,
        int slips)
    {
        await using Rig rig = await ConfirmedIn(silent: false);
        rig.Telemetry.GpuThermalLimits = null;
        Assert.IsTrue(rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Custom(
            RazerCpuPerformanceLevel.Low,
            high ? RazerGpuPerformanceLevel.High : RazerGpuPerformanceLevel.Medium)).Succeeded);
        await rig.RunUntilLooks(2 + slips);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Silent);

        rig.Telemetry.GpuThermalLimits = Known(silent: false).Limits;
        await rig.RunUntilLooks(3 + slips);
        rig.AssertStatusNames(Balanced);
        await rig.RunFor(11);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        rig.AssertStatusNames(Balanced);
    }

    // --- Both kinds of looks without limits, in a row ---------------------------------------------

    /// <summary>
    /// Two looks in a row without limits are put up with, whatever the reason, and only one of
    /// them may have missed the GPU temperature.
    /// </summary>
    [TestMethod]
    [DataRow("slip, missing", true)]
    [DataRow("missing, slip", true)]
    [DataRow("missing, missing", false)]
    [DataRow("slip, slip, missing", false)]
    [DataRow("slip, missing, slip", false)]
    [DataRow("missing, slip, slip", false)]
    [DataRow("missing, slip, missing", false)]
    [DataRow("slip, missing, good, missing, slip", true)]
    public async Task LooksWithoutLimitsInARowAreCountedTogether(string row, bool goesOn)
    {
        string[] looks = row.Split(", ");
        (RazerPerformanceMode mode, GpuThermalLimits limits) = Known(silent: true);
        await using Rig rig = Rig.Running(Kind, mode, limits);

        // A good look in between names other limits, so that they are still to be confirmed.
        rig.OnlyDuringLooks(looking =>
        {
            int next = rig.Telemetry.QualificationReads - 2;
            string kind = looking && next < looks.Length ? looks[next] : "good";
            rig.Telemetry.MissingGpu = kind == "missing";
            rig.Telemetry.GpuThermalLimits = kind == "slip"
                ? null
                : next < looks.Length ? Known(silent: false).Limits : limits;
        });

        await rig.RunUntilLooks(looks.Length);
        Assert.AreEqual(RuntimeState.Running, rig.State, "Before the last one.");
        await rig.RunUntilLooks(1 + looks.Length);

        Assert.AreEqual(
            goesOn ? RuntimeState.Running : RuntimeState.EmergencyHandoff,
            rig.State);
    }

    // --- What stopping restores ----------------------------------------------------------------

    [TestMethod]
    public async Task StopKeepsAModeChosenDuringTheSession()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Custom, Silent);
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);
        await rig.RunFor(1);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsTrue(result!.Succeeded, result.Message);
        Assert.AreEqual(RuntimeState.Stopped, rig.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    [TestMethod]
    public async Task StopKeepsALevelChosenDuringTheSession()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Custom, Silent);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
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
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.Telemetry.GpuThermalLimits = Silent;
        _ = rig.Runtime.ApplyPerformanceProfile(PerformanceProfile.Silent);
        rig.Telemetry.MissingCpu = true;
        await rig.RunFor(1);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    /// <summary>
    /// Another tool can select Overclock, which this build never writes. It cannot become
    /// a promise to restore, and trying to would make the stop itself throw.
    /// </summary>
    [TestMethod]
    public async Task StateThatCannotBeWrittenBackLeavesTheEarlierRestorationState()
    {
        await using Rig rig = Rig.Running(Kind, RazerPerformanceMode.Balanced, Balanced);
        rig.ChangeOutside(RazerPerformanceMode.Custom, Silent);
        rig.Transport.CpuLevel = RazerCpuPerformanceLevel.Overclock;
        await rig.RunFor(5.5);
        Assert.AreEqual(RuntimeState.Running, rig.State);

        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();

        Assert.IsNotNull(result);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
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
    private async Task<Rig> ConfirmedIn(bool silent)
    {
        (RazerPerformanceMode mode, GpuThermalLimits limits) = Known(silent);
        Rig rig = Rig.Running(Kind, mode, limits);
        await rig.RunFor(6);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        return rig;
    }

    /// <summary>In a state with the low limits, and those confirmed: two looks so far.</summary>
    private async Task<Rig> ConfirmedAtTheLowLimitsOf(string from)
    {
        Rig rig = Rig.Running(Kind, Profile(from).PerformanceMode, Known(silent: true).Limits);
        await rig.RunFor(6);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        return rig;
    }

    /// <summary>Custom with the limits of its GPU level confirmed: two looks so far.</summary>
    private async Task<Rig> ConfirmedInCustom(bool gpuHigh)
    {
        Rig rig = new(Kind, RazerPerformanceMode.Custom, Known(silent: !gpuHigh).Limits);
        rig.Transport.GpuLevel = gpuHigh ? RazerGpuPerformanceLevel.High : RazerGpuPerformanceLevel.Low;
        rig.Start();
        await rig.RunFor(6);
        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        rig.AssertStatusNames(gpuHigh ? Balanced : Silent);
        return rig;
    }

    private protected sealed class Rig : IAsyncDisposable
    {
        private readonly VirtualRuntimeClock _clock = new();

        internal Rig(SessionKind kind, RazerPerformanceMode mode, GpuThermalLimits limits)
        {
            Kind = kind;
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

        /// <summary>The time the runtime measures by.</summary>
        internal TimeSpan Now => _clock.MonotonicNow;

        internal void Start() => Kind.Start(Runtime);

        internal static Rig Running(
            SessionKind kind,
            RazerPerformanceMode mode,
            GpuThermalLimits limits)
        {
            Rig rig = new(kind, mode, limits);
            rig.Start();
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

        /// <summary>
        /// Makes a change through the runtime. The look right after it finds no limits (slip), no
        /// GPU temperature either (missing), or the low limits (late).
        /// </summary>
        internal void ChangeHere(string to, string firstLook = "slip")
        {
            Telemetry.GpuThermalLimits =
                firstLook == "late" ? Known(silent: true).Limits : null;
            Telemetry.MissingGpu = firstLook == "missing";
            Assert.AreEqual(
                PerformanceApplyOutcome.Applied,
                Runtime.ApplyPerformanceProfile(Profile(to)).Outcome);
            Telemetry.MissingGpu = false;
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
        internal List<string> CollectSlipLines() =>
            CollectLines("The session continues and asks again.");

        /// <summary>The event lines from now on that contain this.</summary>
        internal List<string> CollectLines(string part)
        {
            List<string> lines = [];
            Runtime.EventPublished += published =>
            {
                if (published.Message.Contains(part, StringComparison.Ordinal))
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

            Assert.AreEqual(count, Telemetry.QualificationReads, State.ToString());
        }

        /// <summary>
        /// Runs until the driver has been asked this often for nothing but its limits, as it is
        /// at the regular checks in Custom.
        /// </summary>
        internal async Task RunUntilLimitQuestions(int count)
        {
            for (int cycle = 0; cycle < 60 && Telemetry.LimitQuestions < count; cycle++)
            {
                await RunFor(0.5);
            }

            Assert.AreEqual(count, Telemetry.LimitQuestions, State.ToString());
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

        /// <summary>What a client is told.</summary>
        internal RuntimeStatusDto Status => RuntimeIpcDtoMapper.ToSummaryDto(Runtime.GetStatus());

        internal void AssertStatusNames(GpuThermalLimits expected) => Assert.AreEqual(
            Kind.GpuLimits(new HandoverLimits(
                expected.CriticalCoolingCelsius,
                expected.SustainedEmergencyCelsius,
                expected.ImmediateEmergencyCelsius)),
            Status.GpuLimits);

        /// <param name="fromOutside">
        /// Whether a change from outside is why they count. Then the end they bring locks nothing.
        /// </param>
        internal async Task AssertLimitsInForceAre(
            GpuThermalLimits expected,
            bool fromOutside = false)
        {
            Telemetry.FixedGpuTemperature = BetweenTheTwoLadders;
            await RunFor(0.5);
            if (fromOutside)
            {
                Assert.AreEqual(Silent, expected, "Only the lower ones end it at that point.");
                AssertEndedByTheChangeFromOutside();
                return;
            }

            Assert.AreEqual(
                expected == Silent ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
                State,
                $"Expected {expected.Describe()} to govern {BetweenTheTwoLadders} C.");
        }

        /// <summary>Ended, and nothing is locked.</summary>
        internal void AssertEndedByTheChangeFromOutside()
        {
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(RuntimeState.Stopped, status.State, status.EmergencyStatus);
            Assert.IsNull(status.EmergencyStatus);
            Assert.AreEqual(
                "OutsideChange",
                Kind.IsFixed
                    ? status.FixedProtection.EndedBecause
                    : status.DynamicEnding?.EndedBecause);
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

/// <summary>With Dynamic.</summary>
[TestClass]
public sealed class PerformanceChangeDuringSessionTests : PerformanceChangeDuringSessionCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    [TestMethod]
    [DataRow(true, DisplayName = "ended by applying Auto")]
    [DataRow(false, DisplayName = "ended by stopping")]
    public async Task FixedKeepsAModeChosenWhileItWasActive(bool applyAuto)
    {
        await using Rig rig = new(Kind, RazerPerformanceMode.Custom, Silent);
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

        Assert.AreEqual(RuntimeState.Stopped, rig.State);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedPerformanceChangeDuringSessionTests : PerformanceChangeDuringSessionCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
