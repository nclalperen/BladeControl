using System.Text.Json;
using System.Text.Json.Nodes;
using BladeControl.Razer;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// A change that would end Dynamic, or Fixed, is refused before anything is written, and the status
/// says so at every moment.
/// </summary>
/// <remarks>
/// These run the production dispatcher, runtime and Razer client. Only the HID device and the
/// sensors are simulated, and the simulated driver reports the limits of the mode and level the
/// laptop is on, as measured on the reference machine.
/// </remarks>
public abstract class PerformanceChangeRefusalCases
{
    private protected const string OnBalanced = "Balanced";
    private const string OnSilent = "Silent";
    private const string OnLowLow = "Custom Low/Low";
    private const string OnLowHigh = "Custom Low/High";

    private const string HeldSentence =
        "It was too warm a moment ago. This works again in a few seconds. Nothing was changed.";

    private const string CannotTellSentence =
        "The temperatures cannot be read right now, so it is not known whether this change is " +
        "safe. Nothing was changed.";

    private protected abstract SessionKind Kind { get; }

    private HandoverLimits LowLimits => Kind.GpuLimits(new(75, 77, 79));

    private HandoverLimits HighLimits => Kind.GpuLimits(new(87, 89, 91));

    // --- Too warm ------------------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(OnBalanced, 50, 75)]
    [DataRow(OnBalanced, 90, 45)]
    [DataRow(OnBalanced, 50, 78)]
    [DataRow(OnBalanced, 91, 45)]
    [DataRow(OnSilent, 50, 75)]
    [DataRow(OnSilent, 90, 45)]
    [DataRow(OnLowLow, 50, 75)]
    [DataRow(OnLowLow, 90, 45)]
    [DataRow(OnLowHigh, 50, 75)]
    [DataRow(OnLowHigh, 90, 45)]
    public async Task AWarmLaptopRefusesEveryChangeAndDynamicGoesOn(
        string on,
        double cpu,
        double gpu)
    {
        await using Rig rig = Rig.Running(Kind, on);

        // Until the limits of every mode are confirmed: the number is the same afterwards.
        await rig.RunFor(11);
        (rig.Cpu, rig.Gpu) = (cpu, gpu);
        await rig.RunFor(0.5);

        await rig.AssertRefuses(on == OnSilent ? "Balanced" : "Silent");
        await rig.AssertRefuses("Custom", "Medium", "Medium");

        await rig.RunFor(30);
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    [DataTestMethod]
    [DataRow(OnBalanced, 50, 74.9)]
    [DataRow(OnBalanced, 89.9, 45)]
    [DataRow(OnSilent, 50, 74.9)]
    [DataRow(OnSilent, 89.9, 45)]
    [DataRow(OnLowLow, 50, 74.9)]
    [DataRow(OnLowLow, 89.9, 45)]
    [DataRow(OnLowHigh, 50, 74.9)]
    [DataRow(OnLowHigh, 89.9, 45)]
    public async Task JustBelowTheNumberAChangeWorks(string on, double cpu, double gpu)
    {
        await using Rig rig = Rig.Running(Kind, on);
        await rig.RunFor(11);
        (rig.Cpu, rig.Gpu) = (cpu, gpu);
        await rig.RunFor(0.5);

        Answer answer = await rig.Ask(on == OnSilent ? "Balanced" : "Silent");

        Assert.AreEqual("Applied", answer.Outcome, answer.Message);
        await rig.RunFor(30);
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    [DataTestMethod]
    [DataRow(50, 78, "GPU 78 \u00B0C, works below 75 \u00B0C")]
    [DataRow(90, 45, "CPU 90 \u00B0C, works below 90 \u00B0C")]
    [DataRow(92.4, 78, "CPU 92.4 \u00B0C, works below 90 \u00B0C; GPU 78 \u00B0C, works below 75 \u00B0C")]
    public async Task ARefusalNamesTheChipItsTemperatureAndTheNumber(
        double cpu,
        double gpu,
        string expected)
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        (rig.Cpu, rig.Gpu) = (cpu, gpu);
        await rig.RunFor(0.5);

        Answer answer = await rig.AssertRefuses("Silent");

        Assert.AreEqual(
            $"Too warm to change this now: {expected}. Nothing was changed.",
            answer.Message);
    }

    [TestMethod]
    public async Task TheStatusNamesTheWarmChips()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        (rig.Cpu, rig.Gpu) = (91, 78);
        await rig.RunFor(0.5);

        PerformanceChangeVerdict verdict = await rig.Verdict();

        Assert.AreEqual("TooWarm", verdict.Verdict);
        CollectionAssert.AreEqual(
            new[] { new WarmChip("CPU", 91, 90), new WarmChip("GPU", 78, 75) },
            verdict.TooWarm.ToArray());
        Assert.AreEqual(12, verdict.CustomLevelsAllowed.Count, "The heat has its own field.");
    }

    /// <summary>For a part without known modes the limits in force are all there is.</summary>
    [TestMethod]
    public async Task WithoutKnownLowestLimitsTheOnesInForceCount()
    {
        await using Rig rig = Rig.Laptop(Kind, OnBalanced);
        rig.Telemetry.GpuName = "Fake GPU";
        rig.Start();
        rig.Gpu = 86.9;
        await rig.RunFor(0.5);
        Assert.AreEqual("Allowed", (await rig.Verdict()).Verdict);

        rig.Gpu = 87;
        await rig.RunFor(0.5);
        Assert.AreEqual(
            new WarmChip("GPU", 87, 87),
            (await rig.Verdict()).TooWarm.Single());
        await rig.AssertRefuses("Silent");
    }

    // --- What is already in use ----------------------------------------------------------------

    [DataTestMethod]
    [DataRow(OnBalanced, "Balanced", null, null)]
    [DataRow(OnLowHigh, "Custom", "Low", "High")]
    public async Task WhatIsInUseMayBeAskedForHoweverWarmItIs(
        string on,
        string mode,
        string? cpu,
        string? gpu)
    {
        await using Rig rig = Rig.Running(Kind, on);
        await rig.RunFor(11);
        rig.Gpu = 82;
        await rig.RunFor(0.5);
        int writes = rig.Transport.WriteCount;

        Answer answer = await rig.Ask(mode, cpu, gpu);

        Assert.IsTrue(answer.Succeeded, answer.Message);
        Assert.AreEqual("NoChangesRequired", answer.Outcome);
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        await rig.RunFor(10);
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    /// <summary>
    /// Nothing was written, so a failed read must not bring about a look that could itself end
    /// Dynamic. The CPU is warm enough for that.
    /// </summary>
    [TestMethod]
    public async Task WhenWhatIsInUseCannotBeReadTheRequestFailsAndDynamicGoesOn()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        await rig.RunFor(6);
        (rig.Cpu, rig.Gpu) = (92, 78);
        await rig.RunFor(0.5);
        int writes = rig.Transport.WriteCount;
        int looks = rig.Telemetry.QualificationReads;
        long count = (await rig.Status()).PerformanceApplyCount;
        rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + 1);

        RuntimeIpcResponse response = await rig.Send(
            RuntimeIpcOperation.ApplyPerformanceProfile,
            new ApplyPerformanceProfileRequest("Silent", null, null));

        Assert.IsFalse(response.Succeeded);
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual(count, (await rig.Status()).PerformanceApplyCount);
        await rig.RunFor(10);
        Assert.AreEqual(RuntimeState.Running, rig.State);
        Assert.AreEqual(looks, rig.Telemetry.QualificationReads);
    }

    /// <summary>
    /// Other software set a level whose limits are lower. Taking it in now would end Dynamic, so
    /// asking for exactly that level is judged like a change.
    /// </summary>
    [TestMethod]
    public async Task ALevelDynamicDoesNotKnowYetIsJudgedLikeAChange()
    {
        await using Rig rig = Rig.Running(Kind, OnLowHigh);
        await rig.RunFor(11);
        Assert.AreEqual(HighLimits, (await rig.Status()).GpuLimits);
        rig.Gpu = 82;
        await rig.RunFor(0.5);
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.Low;

        await rig.AssertRefuses("Custom", "Low", "Low");

        // Until the driver has named the lower limits twice. Then they end Dynamic at 82 C.
        await rig.RunFor(8);
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    [TestMethod]
    public async Task OnACoolLaptopALevelDynamicDoesNotKnowYetIsTakenIn()
    {
        await using Rig rig = Rig.Running(Kind, OnLowHigh);
        await rig.RunFor(11);
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.Low;

        Answer answer = await rig.Ask("Custom", "Low", "Low");

        Assert.AreEqual("NoChangesRequired", answer.Outcome, answer.Message);
        Assert.AreEqual(LowLimits, (await rig.Status()).GpuLimits);
    }

    // --- Cannot tell ---------------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(null, 45.0, DisplayName = "no CPU temperature")]
    [DataRow(50.0, null, DisplayName = "no GPU temperature")]
    [DataRow(50.0, 125.0, DisplayName = "an impossible GPU temperature")]
    [DataRow(92.0, null, DisplayName = "no GPU temperature and a warm CPU")]
    public async Task WithoutAUsableTemperatureNothingIsChanged(double? cpu, double? gpu)
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        (rig.Cpu, rig.Gpu) = (cpu, gpu);
        await rig.RunFor(0.5);

        PerformanceChangeVerdict verdict = await rig.Verdict();
        Assert.AreEqual("CannotTell", verdict.Verdict);
        Assert.AreEqual(0, verdict.TooWarm.Count);
        Answer answer = await rig.AssertRefuses("Silent");
        Assert.AreEqual(CannotTellSentence, answer.Message);
    }

    /// <summary>One good reading is enough: a missing one says nothing about heat.</summary>
    [TestMethod]
    public async Task OnceTheTemperatureIsBackAChangeWorksAtOnce()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.Gpu = null;
        await rig.RunFor(0.5);
        await rig.AssertRefuses("Silent");
        rig.Gpu = 45;
        await rig.RunFor(0.5);

        Assert.AreEqual("Allowed", (await rig.Verdict()).Verdict);
        Assert.AreEqual("Applied", (await rig.Ask("Silent")).Outcome);
    }

    [TestMethod]
    public async Task AReadingThatIsThreeSecondsOldSaysNothing()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        await rig.RunFor(1);
        rig.Clock.Advance(TimeSpan.FromSeconds(3));

        Assert.AreEqual("CannotTell", (await rig.Verdict()).Verdict);
        Answer answer = await rig.AssertRefuses("Silent");
        Assert.AreEqual(CannotTellSentence, answer.Message);
    }

    // --- The status and the refusal, reading by reading ------------------------------------------

    [TestMethod]
    public async Task AfterOneWarmReadingBothStayClosedForFiveSecondsAndOpenTogether()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.Gpu = 78;
        await rig.RunFor(0.5);
        await rig.AssertRefuses("Silent");
        rig.Gpu = 70;

        string next = "Silent";
        double openedAfter = 0;
        for (double seconds = 0.5; seconds <= 8; seconds += 0.5)
        {
            await rig.RunFor(0.5);
            PerformanceChangeVerdict verdict = await rig.Verdict();
            Answer answer = await rig.Ask(next);
            Assert.AreEqual(
                verdict.Verdict == "Allowed",
                answer.Succeeded,
                $"{seconds} s: {verdict.Verdict}, but {answer.Outcome}.");
            if (answer.Succeeded)
            {
                openedAfter = openedAfter == 0 ? seconds : openedAfter;
                next = next == "Silent" ? "Balanced" : "Silent";
            }
            else
            {
                Assert.AreEqual("Refused", answer.Outcome);
                Assert.AreEqual(HeldSentence, answer.Message);
                Assert.AreEqual("TooWarm", verdict.Verdict);
                Assert.AreEqual(new WarmChip("GPU", 70, 75), verdict.TooWarm.Single());
            }
        }

        // The reading that was too warm is five seconds old at 5, and out of the window after it.
        Assert.AreEqual(5.5, openedAfter);
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    /// <summary>The look right after a change takes a reading of its own, and it counts.</summary>
    [TestMethod]
    public async Task TheReadingOfTheLookAfterAChangeCountsForTheNextOne()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.Cpu = 88;
        await rig.RunFor(0.5);
        rig.InNextLook(cpu: 96, gpu: 45);
        Assert.AreEqual("Applied", (await rig.Ask("Silent")).Outcome);

        PerformanceChangeVerdict verdict = await rig.Verdict();
        Assert.AreEqual("TooWarm", verdict.Verdict);
        Assert.AreEqual(new WarmChip("CPU", 96, 90), verdict.TooWarm.Single());
        await rig.AssertRefuses("Balanced");
    }

    [TestMethod]
    public async Task TheFirstAnswerAfterAStartRestsOnItsOwnReading()
    {
        await using Rig rig = Rig.Laptop(Kind, OnBalanced);
        rig.Gpu = 79;
        rig.Start();
        Assert.AreEqual(
            new WarmChip("GPU", 79, 75),
            (await rig.Verdict()).TooWarm.Single());
        await rig.AssertRefuses("Silent");

        // A new session knows nothing of the readings of the one before.
        _ = await rig.Runtime.StopThermalControlAsync();
        rig.Gpu = 60;
        rig.Start();
        Assert.AreEqual("Allowed", (await rig.Verdict()).Verdict);
        Assert.AreEqual("Applied", (await rig.Ask("Silent")).Outcome);
    }

    private static IEnumerable<CustomLevels> EveryPair() =>
        from cpu in PerformanceLevelPolicy.CpuLevels
        from gpu in PerformanceLevelPolicy.GpuLevels
        select new CustomLevels(cpu.ToString(), gpu.ToString());

    [TestMethod]
    public async Task OnACoolLaptopEveryPairWorksAndTheStatusListsThemAll()
    {
        CustomLevels[] pairs = EveryPair().ToArray();
        Assert.AreEqual(12, pairs.Length);
        await using Rig rig = Rig.Running(Kind, OnBalanced);

        foreach (CustomLevels pair in pairs)
        {
            PerformanceChangeVerdict verdict = await rig.Verdict();
            Assert.AreEqual("Allowed", verdict.Verdict);
            Assert.AreEqual(0, verdict.TooWarm.Count);
            CollectionAssert.AreEqual(pairs, verdict.CustomLevelsAllowed.ToArray());
            Assert.IsNull(verdict.CustomLevelsReason);

            Answer answer = await rig.Ask("Custom", pair.CpuLevel, pair.GpuLevel);
            Assert.AreEqual("Applied", answer.Outcome, $"{pair}: {answer.Message}");
            await rig.RunFor(0.5);
        }

        await rig.RunFor(20);
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    [TestMethod]
    public async Task TheStatusSaysNothingUnlessDynamicRuns()
    {
        await using Rig rig = Rig.Laptop(Kind, OnBalanced);
        Assert.IsNull((await rig.Status()).PerformanceChange, "Nothing has run.");

        rig.Start();
        for (int reading = 0; reading < 30; reading++)
        {
            Assert.IsNotNull((await rig.Status()).PerformanceChange);
            await rig.RunFor(0.5);
        }

        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.IsNull((await rig.Status()).PerformanceChange, "Stopped.");

        rig.Start();
        rig.Cpu = 100;
        await rig.RunFor(0.5);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
        Assert.IsNull((await rig.Status()).PerformanceChange, "After an emergency.");
    }

    // --- The look right after a change that was let through --------------------------------------

    [DataTestMethod]
    [DataRow(false, DisplayName = "a processor that jumps")]
    [DataRow(true, DisplayName = "a processor reading that is missing")]
    public async Task ACpuThatFailsInTheLookAfterAChangeDoesNotEndDynamic(bool missing)
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.Cpu = 89;
        await rig.RunFor(0.5);
        rig.InNextLook(cpu: missing ? null : 91, gpu: 45);

        Assert.AreEqual("Applied", (await rig.Ask("Silent")).Outcome);

        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(LowLimits, status.GpuLimits, "The stricter limits count at once.");
        await rig.RunFor(10);
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    [TestMethod]
    public async Task LastingHeatAfterAChangeStillEndsDynamic()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.Cpu = 89;
        await rig.RunFor(0.5);
        rig.InNextLook(cpu: 91, gpu: 45);
        Assert.AreEqual("Applied", (await rig.Ask("Silent")).Outcome);

        rig.Cpu = 95;
        await rig.RunFor(1);
        Assert.AreEqual(RuntimeState.Running, rig.State, "Two readings.");
        await rig.RunFor(0.5);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State, "Three.");
    }

    /// <summary>Only temperatures are let off once, not the way to give the fans back.</summary>
    [TestMethod]
    public async Task AnythingElseThatFailsInTheLookAfterAChangeStillEndsDynamic()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        await rig.RunFor(1);
        rig.Telemetry.RazerHidAvailable = false;

        _ = await rig.Ask("Silent");

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
    }

    [TestMethod]
    public async Task AHotCpuInTheLookAfterAChangeFromOutsideEndsDynamicWithoutALock()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.Cpu = 91;
        await rig.RunFor(1);
        rig.ChangeOutside(RazerPerformanceMode.Silent);
        await rig.RunFor(5);

        Assert.AreEqual(RuntimeState.Stopped, rig.State);
        Assert.AreEqual("OutsideChange", Kind.EndedBecause(rig.Runtime));
    }

    /// <summary>
    /// The laptop did not take the change, and the look at what it is on now comes with the next
    /// cycle. It follows a press like the other one, so it is as mild.
    /// </summary>
    [TestMethod]
    public async Task AHotCpuInTheLookAfterAFailedChangeDoesNotEndDynamic()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        await rig.RunFor(1);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 2);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
        Assert.IsFalse((await rig.Ask("Silent")).Succeeded);
        rig.ChangeOutside(RazerPerformanceMode.Silent);
        rig.InNextLook(cpu: 91, gpu: 45);

        await rig.RunFor(0.5);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(LowLimits, status.GpuLimits);
    }

    // --- A look without a GPU temperature --------------------------------------------------------

    [DataTestMethod]
    [DataRow("Silent", null, null, false)]
    [DataRow("Custom", "Low", "High", true)]
    public async Task ALookAfterAChangeMayMissTheGpuTemperatureOnce(
        string mode,
        string? cpu,
        string? gpu,
        bool endsWithHighLimits)
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        await rig.RunFor(1);
        rig.InNextLook(cpu: 50, gpu: null);

        Assert.AreEqual("Applied", (await rig.Ask(mode, cpu, gpu)).Outcome);

        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(LowLimits, status.GpuLimits, "The lowest known limits count.");
        Assert.AreEqual("CannotTell", status.PerformanceChange!.Verdict);

        await rig.RunFor(20);
        status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(endsWithHighLimits ? HighLimits : LowLimits, status.GpuLimits);
    }

    [TestMethod]
    public async Task TheSecondLookAfterAStartMayMissTheGpuTemperatureOnce()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.InNextLook(cpu: 50, gpu: null);
        await rig.RunFor(5);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(HighLimits, status.GpuLimits, "The limits in force stay.");

        // The next look agrees with the one of the start, and then nothing is left to confirm.
        await rig.RunFor(5);
        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        await rig.RunFor(10);
        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        Assert.AreEqual(HighLimits, (await rig.Status()).GpuLimits);
    }

    /// <summary>
    /// 79 C is ordinary in Balanced. With the lowest known limits it would end the session at once.
    /// </summary>
    [DataTestMethod]
    [DataRow(false, DisplayName = "missing once")]
    [DataRow(true, DisplayName = "missing in the next look too")]
    public async Task InBalancedAWarmGpuGoesOnWhenTheSecondLookMissesItsTemperature(bool again)
    {
        await using Rig rig = Rig.Laptop(Kind, OnBalanced);
        rig.Gpu = 79;
        rig.Start();
        rig.Looks[2] = (50, null);
        if (again)
        {
            rig.Looks[3] = (50, null);
        }

        await rig.RunFor(9.5);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(HighLimits, status.GpuLimits);

        await rig.RunFor(10);

        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        Assert.AreEqual(
            again ? RuntimeState.EmergencyHandoff : RuntimeState.Running,
            rig.State);
    }

    /// <summary>
    /// It changes nothing, and what the driver named before still counts.
    /// </summary>
    [TestMethod]
    public async Task TheSecondLookAfterAChangeMayMissTheGpuTemperatureOnce()
    {
        await using Rig rig = Rig.Running(Kind, OnSilent);
        await rig.RunFor(1);
        Assert.AreEqual("Applied", (await rig.Ask("Balanced")).Outcome);
        rig.InNextLook(cpu: 50, gpu: null);

        await rig.RunFor(9);

        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(HighLimits, status.GpuLimits, "The limits in force stay.");

        await rig.RunFor(5);

        Assert.AreEqual(4, rig.Telemetry.QualificationReads);
        Assert.AreEqual(HighLimits, (await rig.Status()).GpuLimits, "Named twice by now.");
    }

    /// <summary>
    /// Outside Balanced a start holds the low limits. A missing temperature does not raise them.
    /// </summary>
    [TestMethod]
    public async Task ASecondLookWithoutAGpuTemperatureDoesNotRaiseTheLimits()
    {
        await using Rig rig = Rig.Running(Kind, OnLowHigh);
        rig.InNextLook(cpu: 50, gpu: null);

        await rig.RunFor(9);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(LowLimits, status.GpuLimits, "The limits in force stay.");

        await rig.RunFor(5);

        Assert.AreEqual(3, rig.Telemetry.QualificationReads);
        Assert.AreEqual(HighLimits, (await rig.Status()).GpuLimits, "Named twice by now.");
    }

    [DataTestMethod]
    [DataRow(true, DisplayName = "after a change")]
    [DataRow(false, DisplayName = "after a start")]
    public async Task TwoLooksInARowWithoutAGpuTemperatureEndDynamic(bool afterAChange)
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.Looks[2] = (50, null);
        rig.Looks[3] = (50, null);
        await rig.RunFor(afterAChange ? 1 : 5);
        if (afterAChange)
        {
            Assert.AreEqual("Applied", (await rig.Ask("Silent")).Outcome);
        }

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Running, rig.State, "The first.");

        await rig.RunFor(10);

        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State, "The second.");
        Assert.ThrowsException<RuntimeOwnershipException>(rig.Runtime.StartThermalControl);
    }

    /// <summary>
    /// The driver names no limits, but both temperatures are good readings. They count for the
    /// next change like any other.
    /// </summary>
    [TestMethod]
    public async Task ALookThatOnlyNamesNoLimitsStillCountsAsAReading()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        await rig.RunFor(1);
        rig.DriverNamesNoLimits = true;
        rig.InNextLook(cpu: 91, gpu: 45);

        Assert.AreEqual("Applied", (await rig.Ask("Silent")).Outcome);

        RuntimeStatusDto status = await rig.Status();
        Assert.AreEqual(RuntimeState.Running, rig.State, status.EmergencyStatus);
        Assert.AreEqual(LowLimits, status.GpuLimits, "The lowest known limits count.");
        _ = await rig.AssertRefuses("Balanced");
    }

    /// <summary>Limits nobody knows are something else than a reading that is missing once.</summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "after a change")]
    [DataRow(false, DisplayName = "after a start")]
    public async Task UnknownLimitsEndDynamicAtOnce(bool afterAChange)
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        rig.DriverNamesNoLimits = true;
        rig.Telemetry.GpuName = "Fake GPU";
        if (afterAChange)
        {
            _ = await rig.Ask("Silent");
        }
        else
        {
            await rig.RunFor(5);
        }

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.EmergencyHandoff, rig.State);
    }

    /// <summary>It ends the session, unlike after a change made here, but locks nothing.</summary>
    [DataTestMethod]
    [DataRow(2, DisplayName = "in the look at the change")]
    [DataRow(3, DisplayName = "in the look that confirms it")]
    public async Task AfterAChangeFromOutsideAMissingGpuTemperatureEndsDynamic(int look)
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        await rig.RunFor(1);
        rig.Looks[look] = (50, null);
        rig.ChangeOutside(RazerPerformanceMode.Silent);
        await rig.RunFor(10);

        Assert.AreEqual(look, rig.Telemetry.QualificationReads);
        Assert.AreEqual(RuntimeState.Stopped, rig.State);
        Assert.AreEqual("OutsideChange", Kind.EndedBecause(rig.Runtime));
    }

    // --- The start -------------------------------------------------------------------------------

    /// <summary>
    /// "Stop Dynamic, change, start again" must not lead into the lock that a refusal avoids.
    /// </summary>
    [DataTestMethod]
    [DataRow(OnSilent, 75)]
    [DataRow(OnSilent, 79)]
    [DataRow(OnLowLow, 75)]
    [DataRow(OnLowLow, 79)]
    [DataRow(OnLowHigh, 75)]
    [DataRow(OnLowHigh, 79)]
    public async Task OutsideBalancedAWarmGpuRefusesTheStart(string on, double gpu)
    {
        await using Rig rig = Rig.Laptop(Kind, on);
        rig.Gpu = gpu;

        await rig.AssertStartRefused(gpu);

        rig.Gpu = 74.9;
        rig.Start();
        await rig.RunFor(10);
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    [TestMethod]
    public async Task InBalancedDynamicStartsUpToTheOldNumber()
    {
        await using Rig rig = Rig.Laptop(Kind, OnBalanced);
        rig.Gpu = 79;
        rig.Start();
        await rig.RunFor(10);

        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    /// <summary>Just changed from Silent, and the driver still names the limits from there.</summary>
    [TestMethod]
    public async Task InBalancedLowLimitsThatAreStillReportedCountForTheStart()
    {
        await using Rig rig = Rig.Laptop(Kind, OnBalanced);
        rig.DriverLimits = FakeRuntimeTelemetry.ReferenceGpuLimits;
        rig.Gpu = 75;

        await rig.AssertStartRefused(75);

        rig.Gpu = 74.9;
        rig.Start();
        Assert.AreEqual(RuntimeState.Running, rig.State);
    }

    /// <summary>What a client is told about a change it asked for.</summary>
    private protected sealed record Answer(bool Succeeded, string Outcome, string Message);

    private protected sealed class Rig : IAsyncDisposable
    {
        private readonly RuntimeIpcDispatcher _dispatcher;
        private int _looksSeen;

        private Rig(
            SessionKind kind,
            RazerPerformanceMode mode,
            RazerGpuPerformanceLevel gpuLevel)
        {
            Kind = kind;
            Transport = new StatefulPerformanceTransport(
                mode,
                RazerCpuPerformanceLevel.Low,
                gpuLevel);
            Telemetry = new FakeRuntimeTelemetry(Clock)
            {
                GpuName = ValidatedGpuThermalSignatures.Rtx4090Laptop.DeviceName,
                BeforeRead = _ => SetSensors()
            };
            Runtime = new BladeRuntime(
                Telemetry,
                Telemetry,
                new RazerRuntimeHardwareController(new RazerClient(Transport)),
                new SharedTestOwnershipGate(),
                Clock);
            _dispatcher = new RuntimeIpcDispatcher(Runtime);
            Assert.IsTrue(Runtime.InitializeHost());
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SessionKind Kind { get; }

        /// <summary>See <see cref="SessionKind.StateOf"/>.</summary>
        internal RuntimeState State => Kind.StateOf(Runtime);

        internal void Start() => Kind.Start(Runtime);

        /// <summary>What the CPU sensor says from now on. Null when it says nothing.</summary>
        internal double? Cpu { get; set; } = 50;

        /// <summary>What the GPU sensor says from now on. Null when it says nothing.</summary>
        internal double? Gpu { get; set; } = 45;

        /// <summary>
        /// Other temperatures for single looks at the limits, by number. The start takes the
        /// first.
        /// </summary>
        internal Dictionary<int, (double? Cpu, double? Gpu)> Looks { get; } = [];

        /// <summary>Overrides the limits that belong to what the laptop is on.</summary>
        internal GpuThermalLimits? DriverLimits { get; set; }

        internal bool DriverNamesNoLimits { get; set; }

        internal static Rig Laptop(SessionKind kind, string on) => on switch
        {
            OnBalanced => new Rig(
                kind,
                RazerPerformanceMode.Balanced,
                RazerGpuPerformanceLevel.Low),
            OnSilent => new Rig(kind, RazerPerformanceMode.Silent, RazerGpuPerformanceLevel.Low),
            OnLowLow => new Rig(kind, RazerPerformanceMode.Custom, RazerGpuPerformanceLevel.Low),
            OnLowHigh => new Rig(kind, RazerPerformanceMode.Custom, RazerGpuPerformanceLevel.High),
            _ => throw new ArgumentOutOfRangeException(nameof(on), on, "Not a state of the rig.")
        };

        internal static Rig Running(SessionKind kind, string on)
        {
            Rig rig = Laptop(kind, on);
            rig.Start();
            return rig;
        }

        internal void InNextLook(double? cpu, double? gpu) =>
            Looks[Telemetry.QualificationReads + 1] = (cpu, gpu);

        /// <summary>Changes the mode the way a keyboard shortcut does: fan mode untouched.</summary>
        internal void ChangeOutside(RazerPerformanceMode mode)
        {
            Transport.Zone1Mode = mode;
            Transport.Zone2Mode = mode;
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

        internal async Task<RuntimeIpcResponse> Send(
            RuntimeIpcOperation operation,
            object? payload = null) =>
            await _dispatcher.DispatchAsync(new RuntimeIpcRequest(
                RuntimeIpcDispatcher.ProtocolVersion,
                Guid.NewGuid(),
                operation,
                payload is null ? null : JsonSerializer.SerializeToElement(payload)));

        internal async Task<RuntimeStatusDto> Status() =>
            (RuntimeStatusDto)(await Send(RuntimeIpcOperation.GetRuntimeStatus)).Data!;

        internal async Task<PerformanceChangeVerdict> Verdict()
        {
            PerformanceChangeVerdict? verdict = (await Status()).PerformanceChange;
            Assert.IsNotNull(verdict, "Never null while Dynamic runs.");
            return verdict;
        }

        /// <summary>Asks for a change the way the app and the command line do.</summary>
        internal async Task<Answer> Ask(string mode, string? cpu = null, string? gpu = null)
        {
            RuntimeIpcResponse response = await Send(
                RuntimeIpcOperation.ApplyPerformanceProfile,
                new ApplyPerformanceProfileRequest(mode, cpu, gpu));
            Assert.IsTrue(response.Succeeded, response.Error);
            using JsonDocument json = JsonDocument.Parse(
                RuntimeIpcDispatcher.SerializeResponse(response));
            JsonElement data = json.RootElement.GetProperty("Data");
            return new Answer(
                data.GetProperty("Succeeded").GetBoolean(),
                data.GetProperty("Outcome").GetString()!,
                data.GetProperty("Message").GetString()!);
        }

        /// <summary>Refused, and nothing about the laptop or the session has moved.</summary>
        internal async Task<Answer> AssertRefuses(
            string mode,
            string? cpu = null,
            string? gpu = null)
        {
            int writes = Transport.WriteCount;
            int looks = Telemetry.QualificationReads;
            long count = (await Status()).PerformanceApplyCount;

            Answer answer = await Ask(mode, cpu, gpu);

            Assert.AreEqual("Refused", answer.Outcome, answer.Message);
            Assert.IsFalse(answer.Succeeded);
            Assert.AreEqual(writes, Transport.WriteCount, "Nothing is written.");
            Assert.AreEqual(looks, Telemetry.QualificationReads, "Nothing is measured for it.");
            RuntimeStatusDto status = await Status();
            Assert.AreEqual(count, status.PerformanceApplyCount, "It is not an attempt.");
            Assert.AreEqual(RuntimeState.Running, State);
            Assert.IsNull(status.EmergencyStatus);
            Assert.AreNotEqual("Allowed", status.PerformanceChange!.Verdict);
            return answer;
        }

        internal async Task AssertStartRefused(double gpu)
        {
            string? rejection = null;
            if (Kind.IsFixed)
            {
                FanControlApplyResult result = Runtime.ApplyFanProfile(SessionKind.Fixed2000);
                Assert.AreEqual(FanControlApplyOutcome.Refused, result.Outcome);
                Assert.AreEqual(
                    $"Too warm to start Fixed now: GPU {gpu:F0} \u00B0C, works below 75 \u00B0C. " +
                    "Nothing was changed.",
                    result.Verification.Message);
            }
            else
            {
                rejection = Assert.ThrowsException<ThermalPreflightException>(
                    Runtime.StartThermalControl).Message;
                StringAssert.Contains(rejection, $"GPU core temperature is {gpu:F0}");
                StringAssert.Contains(rejection, "below 75 C");
                StringAssert.Contains(rejection, "No SET was sent.");
            }

            Assert.AreEqual(0, Transport.WriteCount);
            RuntimeStatusDto status = await Status();
            Assert.AreEqual("Stopped", status.State);
            StringAssert.Contains(
                status.LastStartRejectionReason ?? string.Empty,
                rejection ?? string.Empty);
            Assert.IsNull(status.LastFailureReason);
            Assert.IsNull(status.EmergencyStatus);
        }

        public async ValueTask DisposeAsync()
        {
            await _dispatcher.DisposeAsync();
            await Runtime.DisposeAsync();
        }

        /// <summary>
        /// Before each reading. A look at the limits is a qualification, which counts itself
        /// before it reads.
        /// </summary>
        private void SetSensors()
        {
            bool look = Telemetry.QualificationReads != _looksSeen;
            _looksSeen = Telemetry.QualificationReads;
            (double? Cpu, double? Gpu) now =
                look && Looks.TryGetValue(_looksSeen, out var special)
                    ? special
                    : (Cpu, Gpu);
            Telemetry.MissingCpu = now.Cpu is null;
            Telemetry.FixedCpuTemperature = now.Cpu;
            Telemetry.MissingGpu = now.Gpu is null;
            Telemetry.FixedGpuTemperature = now.Gpu;

            bool high = Transport.Zone1Mode == RazerPerformanceMode.Balanced ||
                (Transport.Zone1Mode == RazerPerformanceMode.Custom &&
                 Transport.GpuLevel != RazerGpuPerformanceLevel.Low);
            Telemetry.GpuThermalLimits = DriverNamesNoLimits
                ? null
                : DriverLimits ?? (high
                    ? FakeRuntimeTelemetry.BalancedGpuLimits
                    : FakeRuntimeTelemetry.ReferenceGpuLimits);
        }
    }
}

/// <summary>With Dynamic.</summary>
[TestClass]
public sealed class PerformanceChangeRefusalTests : PerformanceChangeRefusalCases
{
    private protected override SessionKind Kind => SessionKind.Dynamic;

    [TestMethod]
    public async Task WithDynamicOffAWarmLaptopTakesEveryChange()
    {
        await using Rig rig = Rig.Laptop(Kind, OnBalanced);
        (rig.Cpu, rig.Gpu) = (92, 82);

        Assert.IsNull((await rig.Status()).PerformanceChange);
        Assert.AreEqual("Applied", (await rig.Ask("Silent")).Outcome);
        Assert.AreEqual("Applied", (await rig.Ask("Custom", "High", "Low")).Outcome);
        Assert.IsNull((await rig.Status()).PerformanceChange);
    }

    [TestMethod]
    public async Task AnAnswerThatLacksTheVerdictOrItsListsCanBeRead()
    {
        await using Rig rig = Rig.Running(Kind, OnBalanced);
        JsonObject older = JsonSerializer.SerializeToNode(await rig.Status())!.AsObject();
        Assert.IsTrue(older.Remove("PerformanceChange"));

        Assert.IsNull(older.Deserialize<RuntimeStatusDto>()!.PerformanceChange);

        PerformanceChangeVerdict bare = JsonSerializer.Deserialize<PerformanceChangeVerdict>(
            """{"Verdict":"TooWarm"}""")!;
        Assert.AreEqual("TooWarm", bare.Verdict);
        Assert.AreEqual(0, bare.TooWarm.Count);
        Assert.AreEqual(0, bare.CustomLevelsAllowed.Count);
    }
}

/// <summary>With a Fixed of 2000 RPM on both fans.</summary>
[TestClass]
public sealed class FixedPerformanceChangeRefusalTests : PerformanceChangeRefusalCases
{
    private protected override SessionKind Kind => SessionKind.Fixed;
}
