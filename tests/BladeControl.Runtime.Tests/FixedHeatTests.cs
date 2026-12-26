using System.Text.Json;
using BladeControl.Razer;
using BladeControl.Razer.Protocol;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// Heat while Fixed is on: when both fans go to 5000 RPM and back, when Fixed ends for it, when it
/// is refused, and when nobody watches it.
/// </summary>
/// <remarks>
/// <para>What Fixed shares with Dynamic stands in the classes that run their cases for both, see
/// <see cref="SessionKind"/>.</para>
/// <para>These drive the production Razer client over a simulated HID device. The simulated driver
/// names the limits of the mode and level the laptop is on.</para>
/// </remarks>
[TestClass]
public sealed class FixedHeatTests
{
    private const string OnBalanced = "Balanced";
    private const string OnSilent = "Silent";
    private const string OnLowLow = "Custom Low/Low";
    private const string OnLowHigh = "Custom Low/High";

    private const string EndedByHeat =
        "Fixed ended, because it got too hot three times within 10 minutes. ";

    private static readonly FixedProtection NotWatching = new(false);

    // --- Up, and back --------------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(OnBalanced, 91, 45, "CPU")]
    [DataRow(OnBalanced, 90, 45, "CPU")]
    [DataRow(OnBalanced, 50, 84, "GPU")]
    [DataRow(OnBalanced, 91, 88, "Both")]
    [DataRow(OnSilent, 50, 72, "GPU")]
    [DataRow(OnLowLow, 50, 72, "GPU")]
    [DataRow(OnLowHigh, 50, 84, "GPU")]
    public async Task HeatBringsBothFansToFullSpeedWithThatReading(
        string on,
        double cpu,
        double gpu,
        string because)
    {
        await using Rig rig = Rig.Fixed(on, 2000, 2600);
        await rig.RunFor(20);
        rig.AssertFansAre(2000, 2600);

        (rig.Cpu, rig.Gpu) = (cpu, gpu);
        await rig.RunFor(0.5);

        rig.AssertFansAre(5000, 5000);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(
            new FixedProtection(true, 2000, 2600, 5000, because),
            status.FixedProtection);

        // The app reads these, and they stay as they are without heat.
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.AreEqual("Fan/Fixed", status.CurrentProfile);
        Assert.AreEqual(2600, status.CurrentEffectiveFanTargetRpm);
        Assert.IsNull(status.LastFailureReason);
        Assert.IsNull(status.EmergencyStatus);
    }

    /// <summary>
    /// Right after the start the lowest limits known for the graphics card count, until the driver
    /// has confirmed the higher ones.
    /// </summary>
    [TestMethod]
    public async Task RightAfterTheStartTheLowestLimitRaisesTheFans()
    {
        await using Rig rig = Rig.Fixed(OnLowHigh, 2000, 2600);
        rig.Gpu = 72;

        await rig.RunFor(0.5);

        rig.AssertFansAre(5000, 5000);
        Assert.AreEqual(new FixedProtection(true, 2000, 2600, 5000, "GPU"), rig.Protection);
    }

    /// <summary>
    /// The higher limits count with the second equal answer of the driver, also while the processor
    /// is hot in every look after the start. An ordinary 78 C on the graphics card is no emergency
    /// from then on.
    /// </summary>
    [TestMethod]
    public async Task AHotProcessorDoesNotHoldBackTheHigherLimits()
    {
        await using Rig rig = Rig.Fixed(OnLowHigh, 2000, 2000);
        rig.Cpu = 92;
        await rig.RunFor(4.5);
        Assert.AreEqual(1, rig.Telemetry.QualificationReads);
        Assert.AreEqual(new HandoverLimits(72, 77, 79), rig.GpuLimits);

        await rig.RunFor(1);

        Assert.AreEqual(2, rig.Telemetry.QualificationReads);
        Assert.AreEqual(new HandoverLimits(84, 89, 91), rig.GpuLimits);
        rig.Gpu = 78;
        await rig.RunFor(30);
        Assert.AreEqual(new HandoverLimits(84, 89, 91), rig.GpuLimits);
        Assert.AreEqual(new FixedProtection(true, 2000, 2000, 5000, "CPU"), rig.Protection);
        rig.AssertFansAre(5000, 5000);
    }

    [DataTestMethod]
    [DataRow(OnBalanced, 89, 83)]
    [DataRow(OnSilent, 89, 71)]
    [DataRow(OnLowHigh, 89, 83)]
    public async Task BelowTheNumbersTheFansKeepTheChosenSpeed(string on, double cpu, double gpu)
    {
        await using Rig rig = Rig.Fixed(on, 2000, 2600);
        await rig.RunFor(20);
        int writes = rig.Transport.WriteCount;
        (rig.Cpu, rig.Gpu) = (cpu, gpu);

        await rig.RunFor(60);

        rig.AssertFansAre(2000, 2600);
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual(WatchingAt(2000, 2600), rig.Protection);
    }

    [DataTestMethod]
    [DataRow(2000, 2000)]
    [DataRow(2100, 3400)]
    [DataRow(4700, 3000)]
    public async Task CoolerFansGoBackToTheChosenSpeedsInOneStep(int fan1, int fan2)
    {
        await using Rig rig = Rig.Fixed(OnBalanced, fan1, fan2);
        await rig.RunFor(20);
        rig.Cpu = 91;
        await rig.RunFor(0.5);
        rig.AssertFansAre(5000, 5000);
        int writes = rig.Transport.WriteCount;

        (rig.Cpu, rig.Gpu) = (85, 81);
        await rig.RunFor(29);
        rig.AssertFansAre(5000, 5000);
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        await rig.RunFor(2);

        rig.AssertFansAre(fan1, fan2);
        Assert.AreEqual(writes + 2, rig.Transport.WriteCount, "One speed for each fan.");
        Assert.AreEqual(WatchingAt(fan1, fan2), rig.Protection);
    }

    [TestMethod]
    public async Task ItTakesThreeCoolReadingsInARow()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(20);
        rig.Cpu = 91;
        await rig.RunFor(40);

        rig.Cpu = 80;
        await rig.RunFor(1);
        rig.Cpu = 86;
        await rig.RunFor(0.5);
        rig.Cpu = 80;
        await rig.RunFor(1);
        rig.AssertFansAre(5000, 5000);

        await rig.RunFor(0.5);
        rig.AssertFansAre(2000, 2600);
    }

    [DataTestMethod]
    [DataRow(86, 45, DisplayName = "CPU")]
    [DataRow(50, 82, DisplayName = "GPU")]
    public async Task ALaptopThatStaysWarmKeepsTheFansUp(double cpu, double gpu)
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(20);
        (rig.Cpu, rig.Gpu) = (91, 88);
        await rig.RunFor(0.5);

        (rig.Cpu, rig.Gpu) = (cpu, gpu);
        await rig.RunFor(120);

        rig.AssertFansAre(5000, 5000);
        Assert.AreEqual(5000, rig.Protection.RaisedToRpm);
    }

    // --- The third time ------------------------------------------------------------------------

    [TestMethod]
    public async Task TheThirdTimeEndsFixedWithoutALock()
    {
        await using Rig rig = Rig.Fixed(OnSilent, 2000, 2600);
        await rig.RunFor(20);
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        Assert.IsTrue(rig.Protection.IsWatching);

        rig.Cpu = 91;
        await rig.RunFor(6);

        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.IsNotNull(status.FixedProtection.EndedAt);
        Assert.AreEqual(
            NotWatching with
            {
                EndedAt = status.FixedProtection.EndedAt,
                EndedBecause = "Heat"
            },
            status.FixedProtection);
        Assert.AreEqual(RuntimeState.Stopped, status.State);
        Assert.IsNull(status.CurrentProfile);
        Assert.IsNull(status.CurrentEffectiveFanTargetRpm);
        Assert.IsNull(status.LastFailureReason);
        Assert.IsFalse(status.StopWouldHandOver);
        StringAssert.StartsWith(
            rig.Events.OfType<SessionStoppedEvent>().Single().Message,
            EndedByHeat + "The laptop has the fans. Nothing is locked. ");
        rig.AssertNothingIsLocked();
        await rig.AssertAStopWritesNothing();

        rig.Cpu = 50;
        rig.Choose(2000, 2600);
        Assert.AreEqual(WatchingAt(2000, 2600), rig.Protection);
    }

    [TestMethod]
    public async Task ALoadThatJumpsEveryTenSecondsEndsFixed()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2000);
        await rig.RunFor(20);

        for (int jump = 0; jump < 60 && rig.Protection.IsWatching; jump++)
        {
            await rig.Jump();
            await rig.RunFor(9.5);
        }

        Assert.AreEqual("Heat", rig.Protection.EndedBecause);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        rig.AssertNothingIsLocked();
    }

    [TestMethod]
    public async Task SingleJumpsNeverEndFixed()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2000);
        await rig.RunFor(20);

        for (int jump = 0; jump < 10; jump++)
        {
            await rig.Jump();
            rig.AssertFansAre(5000, 5000);
            await rig.RunFor(40);
            rig.AssertFansAre(2000, 2000);
        }

        Assert.AreEqual(WatchingAt(2000, 2000), rig.Protection);
    }

    [TestMethod]
    public async Task PausesOfACoolLaptopNeverEndFixed()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2000);
        for (int pause = 0; pause < 10; pause++)
        {
            await rig.RunFor(20);
            rig.Clock.Pause(TimeSpan.FromMinutes(1));
        }

        await rig.RunFor(20);

        rig.AssertFansAre(2000, 2000);
        Assert.AreEqual(WatchingAt(2000, 2000), rig.Protection);
    }

    /// <summary>
    /// Hot before a pause and hot after it says nothing about the time between, so it does not
    /// count.
    /// </summary>
    [TestMethod]
    public async Task HeatOnBothSidesOfAPauseDoesNotCount()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2000);
        await rig.RunFor(20);

        for (int pause = 0; pause < 4; pause++)
        {
            rig.Cpu = 91;
            await rig.RunFor(0.5);
            rig.AssertFansAre(5000, 5000);
            rig.Clock.Pause(TimeSpan.FromMinutes(1));
            await rig.RunFor(0.5);
            Assert.AreEqual(5000, rig.Protection.RaisedToRpm);
            rig.Cpu = 50;
            await rig.RunFor(40);
            rig.AssertFansAre(2000, 2000);
        }

        Assert.AreEqual(WatchingAt(2000, 2000), rig.Protection);
    }

    /// <summary>
    /// A pause shortly before is an excuse for trouble, and the third time is none: Fixed ends
    /// because its speed is too low.
    /// </summary>
    [TestMethod]
    public async Task TheThirdTimeRightAfterAPauseIsStillHeat()
    {
        await using Rig rig = Rig.Fixed(OnSilent, 2000, 2600);
        await rig.RunFor(20);
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        rig.Clock.Pause(TimeSpan.FromMinutes(1));
        await rig.RunFor(2);

        rig.Cpu = 91;
        await rig.RunFor(6);

        Assert.AreEqual("Heat", rig.Protection.EndedBecause);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        StringAssert.StartsWith(
            rig.Events.OfType<SessionStoppedEvent>().Single().Message,
            EndedByHeat + "The laptop has the fans. Nothing is locked. ");
        rig.AssertNothingIsLocked();
    }

    /// <summary>There is nothing to raise, so the end by heat could not help either.</summary>
    [TestMethod]
    public async Task HeatNeverEndsAFixedOfFullSpeed()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 5000, 5000);
        await rig.RunFor(20);
        int writes = rig.Transport.WriteCount;

        for (int time = 0; time < 6; time++)
        {
            rig.Cpu = 91;
            await rig.RunFor(10);
            Assert.AreEqual(
                new FixedProtection(true, 5000, 5000, 5000, "CPU"),
                rig.Protection);
            rig.Cpu = 50;
            await rig.RunFor(40);
            Assert.AreEqual(WatchingAt(5000, 5000), rig.Protection);
        }

        Assert.AreEqual(writes, rig.Transport.WriteCount);
    }

    [TestMethod]
    public async Task AnEndByHeatThatIsNotConfirmedLetsEveryStopTryAgain()
    {
        await using Rig rig = Rig.Fixed(OnSilent, 2000, 2600);
        await rig.RunFor(20);
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        rig.FailEveryCallFromTheHandoverOn();
        rig.Cpu = 91;

        await rig.RunFor(6);

        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Manual);
        RuntimeStatus status = rig.Runtime.GetStatus();
        Assert.AreEqual(RuntimeState.Faulted, status.State);
        Assert.IsFalse(status.FixedProtection.IsWatching);
        Assert.AreEqual("Heat", status.FixedProtection.EndedBecause);
        Assert.IsTrue(status.StopWouldHandOver);
        StringAssert.StartsWith(
            status.LastFailureReason,
            EndedByHeat + "It is not confirmed that the laptop has the fans. Stop tries again. " +
                "Nothing is locked. ");
        rig.AssertNothingIsLocked();

        ThermalSessionResult? failed = await rig.Runtime.StopThermalControlAsync();
        Assert.IsFalse(failed!.Succeeded);
        Assert.IsTrue(rig.Runtime.GetStatus().StopWouldHandOver);

        rig.LetEverythingWork();
        ThermalSessionResult? result = await rig.Runtime.StopThermalControlAsync();
        Assert.IsTrue(result!.Succeeded, result.Message);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        rig.AssertNothingIsLocked();
        await rig.AssertAStopWritesNothing();
    }

    /// <summary>
    /// The laptop has the fans, and only the mode that something else has left could not be put
    /// back. The event list names it.
    /// </summary>
    [TestMethod]
    public async Task AnEndByHeatNamesAModeThatWasNotPutBack()
    {
        await using Rig rig = Rig.Fixed(OnSilent, 2000, 2600);
        await rig.RunFor(20);
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        rig.Cpu = 91;
        await rig.RunFor(5);
        Assert.IsTrue(rig.Protection.IsWatching);

        // Two writes give the fans back, and the third would put the mode back.
        rig.ChangeOutside(RazerPerformanceMode.Balanced);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
        await rig.RunFor(0.5);

        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        Assert.AreEqual("Heat", rig.Protection.EndedBecause);
        StringAssert.Contains(
            rig.Events.OfType<SessionStoppedEvent>().Single().Message,
            "Not put back: zone 1 Silent, zone 2 Silent, CPU Low, GPU Low. " +
                "Now: zone 1 Balanced, zone 2 Balanced, CPU Low, GPU Low.");
        await rig.AssertAStopWritesNothing();
    }

    /// <summary>
    /// The same end, but another program takes fan 1 while the mode is put back. That is undone,
    /// with Auto for both fans.
    /// </summary>
    [TestMethod]
    public async Task AnEndByHeatNeverPutsAFanIntoManual()
    {
        await using Rig rig = Rig.Fixed(OnSilent, 2000, 2600);
        await rig.RunFor(20);
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        rig.Cpu = 91;
        await rig.RunFor(5);
        Assert.IsTrue(rig.Protection.IsWatching);
        rig.ChangeOutside(RazerPerformanceMode.Balanced);
        rig.Transport.DisturbTheChangeTo(
            RazerPerformanceMode.Silent,
            RazerFanMode.Manual,
            fan1: true,
            fan2: false);

        await rig.RunFor(0.5);

        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        Assert.AreEqual("Heat", rig.Protection.EndedBecause);
        rig.AssertNothingIsLocked();
        StringAssert.Contains(
            rig.Events.OfType<SessionStoppedEvent>().Single().Message,
            "Not put back: zone 1 Silent, zone 2 Silent, CPU Low, GPU Low. " +
                "Now: zone 1 Balanced, zone 2 Balanced, CPU Low, GPU Low.");
        await rig.AssertAStopWritesNothing();
    }

    // --- When Fixed is refused -----------------------------------------------------------------

    [DataTestMethod]
    [DataRow(OnBalanced, 90, 45, "CPU 90 \u00B0C, works below 90 \u00B0C")]
    [DataRow(OnBalanced, 97.3, 45, "CPU 97.3 \u00B0C, works below 90 \u00B0C")]
    [DataRow(OnBalanced, 50, 80, "GPU 80 \u00B0C, works below 80 \u00B0C")]
    [DataRow(
        OnBalanced,
        95,
        82,
        "CPU 95 \u00B0C, works below 90 \u00B0C; GPU 82 \u00B0C, works below 80 \u00B0C")]
    [DataRow(OnSilent, 50, 78, "GPU 78 \u00B0C, works below 75 \u00B0C")]
    [DataRow(OnSilent, 50, 75, "GPU 75 \u00B0C, works below 75 \u00B0C")]
    [DataRow(OnLowLow, 50, 75, "GPU 75 \u00B0C, works below 75 \u00B0C")]
    [DataRow(OnLowHigh, 50, 75, "GPU 75 \u00B0C, works below 75 \u00B0C")]
    public async Task ATooWarmLaptopRefusesFixed(string on, double cpu, double gpu, string why)
    {
        await using Rig rig = Rig.Laptop(on);
        (rig.Cpu, rig.Gpu) = (cpu, gpu);

        await rig.AssertRefused($"Too warm to start Fixed now: {why}. Nothing was changed.");

        (rig.Cpu, rig.Gpu) = (50, 45);
        rig.Choose(2000, 2600);
        Assert.IsTrue(rig.Protection.IsWatching);
    }

    /// <summary>
    /// A look takes a moment, and a keyboard shortcut can fall into it. The mode that is on
    /// afterwards decides.
    /// </summary>
    [TestMethod]
    public async Task AModeThatChangesDuringTheLookIsTheOneThatCounts()
    {
        await using Rig rig = Rig.Laptop(OnBalanced);
        rig.Gpu = 79;
        rig.Telemetry.DuringRead = _ => rig.ChangeOutside(RazerPerformanceMode.Silent);

        await rig.AssertRefused(
            "Too warm to start Fixed now: GPU 79 \u00B0C, works below 75 \u00B0C. " +
            "Nothing was changed.");
    }

    /// <summary>The start is refused from 75 C, so from 72 C it begins with full fans.</summary>
    [DataTestMethod]
    [DataRow(OnBalanced, 89, 79, false)]
    [DataRow(OnSilent, 89, 71, false)]
    [DataRow(OnSilent, 89, 74, true)]
    [DataRow(OnLowLow, 89, 74, true)]
    [DataRow(OnLowHigh, 89, 74, true)]
    public async Task AWarmLaptopStillStartsFixed(string on, double cpu, double gpu, bool raised)
    {
        await using Rig rig = Rig.Laptop(on);
        (rig.Cpu, rig.Gpu) = (cpu, gpu);

        rig.Choose(2000, 2600);

        rig.AssertFansAre(2000, 2600);
        await rig.RunFor(10);
        Assert.AreEqual(
            raised ? new FixedProtection(true, 2000, 2600, 5000, "GPU") : WatchingAt(2000, 2600),
            rig.Protection);
        rig.AssertFansAre(raised ? 5000 : 2000, raised ? 5000 : 2600);
    }

    [DataTestMethod]
    [DataRow("no CPU temperature")]
    [DataRow("no GPU temperature")]
    [DataRow("an old CPU temperature")]
    [DataRow("a CPU driver that is not safe")]
    [DataRow("sensors that throw")]
    public async Task WithoutTrustworthyTemperaturesFixedIsRefused(string trouble)
    {
        await using Rig rig = Rig.Laptop(OnBalanced);
        switch (trouble)
        {
            case "no CPU temperature":
                rig.Cpu = null;
                break;
            case "no GPU temperature":
                rig.Gpu = null;
                break;
            case "an old CPU temperature":
                rig.Telemetry.CpuAge = TimeSpan.FromSeconds(10);
                break;
            case "a CPU driver that is not safe":
                rig.Telemetry.CpuProviderProvenanceSafe = false;
                break;
            default:
                rig.Telemetry.DuringRead = _ => throw new IOException("injected sensor failure");
                break;
        }

        await rig.AssertRefused(
            "Fixed was not started, because the temperatures cannot be read reliably right now. " +
            "Nothing was changed.");
    }

    [TestMethod]
    public async Task WithoutKnownLimitsFixedIsRefused()
    {
        await using Rig rig = Rig.Laptop(OnBalanced);
        rig.DriverNamesNoLimits = true;

        await rig.AssertRefused(
            "Fixed was not started, because the graphics card did not name its temperature limits " +
            "just now. Nothing was changed.");
    }

    /// <summary>The app and the command line get the answer in this form.</summary>
    [TestMethod]
    public async Task ARefusedFixedIsAnAnswerAndNoError()
    {
        await using Rig rig = Rig.Laptop(OnSilent);
        rig.Gpu = 78;

        JsonElement answer = await rig.AskTheService(2000, 2000);

        Assert.IsFalse(answer.GetProperty("Succeeded").GetBoolean());
        Assert.AreEqual("Refused", answer.GetProperty("Outcome").GetString());
        Assert.AreEqual(
            "Too warm to start Fixed now: GPU 78 \u00B0C, works below 75 \u00B0C. " +
            "Nothing was changed.",
            answer.GetProperty("Message").GetString());
    }

    // --- Modes and levels while Fixed is on ----------------------------------------------------

    [TestMethod]
    public async Task OnACoolLaptopEveryCustomPairCanBeChosen()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        Assert.AreEqual(
            PerformanceChangeVerdict.AllowedVerdict,
            rig.Runtime.GetStatus().PerformanceChange?.Verdict,
            "Also before the first cycle.");
        int pairs = 0;
        foreach (RazerCpuPerformanceLevel cpu in PerformanceLevelPolicy.CpuLevels)
        {
            foreach (RazerGpuPerformanceLevel gpu in PerformanceLevelPolicy.GpuLevels)
            {
                PerformanceApplyResult result = rig.Runtime.ApplyPerformanceProfile(
                    PerformanceProfile.Custom(cpu, gpu));
                Assert.IsTrue(result.Succeeded, $"{cpu}/{gpu}");
                await rig.RunFor(12);
                Assert.AreEqual(cpu, rig.Transport.CpuLevel);
                Assert.AreEqual(gpu, rig.Transport.GpuLevel);
                Assert.AreEqual(WatchingAt(2000, 2600), rig.Protection, $"{cpu}/{gpu}");
                Assert.AreEqual(
                    gpu == RazerGpuPerformanceLevel.Low ? 72 : 84,
                    rig.Runtime.GetStatus().GpuLimits?.FullFans,
                    $"{cpu}/{gpu}");
                pairs++;
            }
        }

        Assert.AreEqual(12, pairs);
        rig.AssertFansAre(2000, 2600);
    }

    /// <summary>
    /// A mode that something else has set and the runtime has taken in is what the end of Fixed
    /// leaves, whichever way it ends.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "Firmware")]
    [DataRow(false, DisplayName = "Stop")]
    public async Task AModeFromOutsideThatWasTakenInIsKept(bool firmware)
    {
        await using Rig rig = Rig.Fixed(OnSilent, 2000, 2600);
        await rig.RunFor(2);
        rig.ChangeOutside(RazerPerformanceMode.Balanced);
        await rig.RunFor(6);

        if (firmware)
        {
            Assert.IsTrue(rig.Runtime.ApplyFanProfile(FanControlProfile.Auto).Succeeded);
        }
        else
        {
            Assert.IsTrue((await rig.Runtime.StopThermalControlAsync())!.Succeeded);
        }

        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual(NotWatching, rig.Protection);
        await rig.AssertAStopWritesNothing();
    }

    [TestMethod]
    public async Task TheEventListSaysFixedAndNotDynamic()
    {
        await using Rig rig = Rig.Fixed(OnLowHigh, 2000, 2600);
        await rig.RunFor(20);
        rig.Transport.GpuLevel = RazerGpuPerformanceLevel.Low;

        await rig.RunFor(6);

        Assert.IsTrue(rig.Events.Any(item => item.Message.Contains(
            "The temperatures at which Fixed ends stay until it names them again.",
            StringComparison.Ordinal)));
        Assert.IsFalse(rig.Events.Any(item => item.Message.Contains(
            "Dynamic",
            StringComparison.Ordinal)));
    }

    // --- A new speed ---------------------------------------------------------------------------

    [TestMethod]
    public async Task ANewSpeedWhileTheFansAreRaisedCountsLater()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(20);
        rig.Cpu = 91;
        await rig.RunFor(1);
        int writes = rig.Transport.WriteCount;

        JsonElement answer = await rig.AskTheService(2500, 3100);

        Assert.IsTrue(answer.GetProperty("Succeeded").GetBoolean());
        Assert.AreEqual("Applied", answer.GetProperty("Outcome").GetString());
        Assert.AreEqual(
            "The new speed counts as soon as the laptop is cooler.",
            answer.GetProperty("Message").GetString());
        Assert.AreEqual(writes, rig.Transport.WriteCount, "Nothing is written.");
        rig.AssertFansAre(5000, 5000);
        Assert.AreEqual(new FixedProtection(true, 2500, 3100, 5000, "CPU"), rig.Protection);
        Assert.AreEqual(3100, rig.Runtime.GetStatus().CurrentEffectiveFanTargetRpm);

        rig.Cpu = 50;
        await rig.RunFor(35);
        rig.AssertFansAre(2500, 3100);
        Assert.AreEqual(writes + 2, rig.Transport.WriteCount);
        Assert.AreEqual(WatchingAt(2500, 3100), rig.Protection);
    }

    [TestMethod]
    public async Task ANewSpeedIsWrittenAtOnceWhileTheFansAreNotRaised()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(20);

        // Hot, but no reading has shown it yet. That is no reason to refuse a new speed.
        rig.Cpu = 95;
        rig.Choose(2500, 3100);
        rig.AssertFansAre(2500, 3100);
        Assert.AreEqual(WatchingAt(2500, 3100), rig.Protection);

        rig.Cpu = 91;
        await rig.RunFor(0.5);
        rig.AssertFansAre(5000, 5000);
        rig.Cpu = 50;
        await rig.RunFor(35);
        rig.AssertFansAre(2500, 3100);
    }

    /// <summary>
    /// The loop leaves such fans alone and ends Fixed. A new speed that comes before it has noticed
    /// asks for the fans anew, so it takes them, and they are watched as before.
    /// </summary>
    [TestMethod]
    public async Task ANewSpeedTakesFansBackThatOtherSoftwareHasTaken()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(6);
        rig.Transport.Zone1FanMode = RazerFanMode.Auto;
        rig.Transport.Zone2FanMode = RazerFanMode.Auto;

        rig.Choose(2500, 3100);

        rig.AssertFansAre(2500, 3100);
        Assert.AreEqual(WatchingAt(2500, 3100), rig.Protection);
        await rig.RunFor(10);
        Assert.AreEqual(WatchingAt(2500, 3100), rig.Protection);
        rig.Cpu = 91;
        await rig.RunFor(0.5);
        rig.AssertFansAre(5000, 5000);
    }

    [TestMethod]
    public async Task ANewSpeedStartsTheCountAnew()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(20);
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        rig.Choose(2500, 3100);
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        Assert.AreEqual(WatchingAt(2500, 3100), rig.Protection);

        await rig.GetHotAndCoolAgain();
        Assert.AreEqual("Heat", rig.Protection.EndedBecause);
    }

    /// <summary>
    /// The new speed failed, but both fans were given back to the laptop. So Fixed is over.
    /// </summary>
    [TestMethod]
    public async Task AFailedNewSpeedThatEndsInAutoEndsTheWatch()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(2);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 1);

        FanControlApplyResult result = rig.Runtime.ApplyFanProfile(Speeds(2500, 3100));

        Assert.AreEqual(FanControlApplyOutcome.AutoRestored, result.Outcome);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        Assert.AreEqual(NotWatching, rig.Protection);
        await rig.AssertAStopWritesNothing();
    }

    // --- Fixed may be on, and nobody watches ---------------------------------------------------

    [DataTestMethod]
    [DataRow("the first speed")]
    [DataRow("a new speed")]
    [DataRow("the first speed after a pause ended Dynamic")]
    public async Task AFixedThatCouldNotBeTakenBackIsNotWatched(string failing)
    {
        await using Rig rig = Rig.Laptop(OnBalanced);
        if (failing == "a new speed")
        {
            rig.Choose(2000, 2600);
            await rig.RunFor(2);
        }
        else if (failing == "the first speed after a pause ended Dynamic")
        {
            rig.Runtime.StartThermalControl();
            await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
            rig.Clock.Pause(TimeSpan.FromMinutes(2));
            rig.Cpu = null;
            await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 6);
            rig.Cpu = 50;
            Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
            rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        }

        // A new Fixed writes the fan modes first. Then the speed fails, and the way back too.
        int writes = rig.Transport.WriteCount + (failing == "a new speed" ? 0 : 2);
        rig.Transport.FailWriteNumbers.UnionWith([writes + 1, writes + 2]);
        FanControlApplyResult result = rig.Runtime.ApplyFanProfile(Speeds(2500, 3100));
        Assert.AreEqual(FanControlApplyOutcome.AutoRestorationFailed, result.Outcome);

        // After a pause that is an ending like any other. Without one Fixed stays noted.
        RuntimeStatus status = rig.Runtime.GetStatus();
        bool afterAPause = failing == "the first speed after a pause ended Dynamic";
        Assert.AreEqual(
            afterAPause ? RuntimeState.Faulted : RuntimeState.Stopped,
            status.State);
        Assert.AreEqual(afterAPause ? null : "Fan/Fixed", status.CurrentProfile);
        if (afterAPause)
        {
            StringAssert.StartsWith(
                status.LastFailureReason,
                "BladeControl was interrupted for 2 min. Fixed ended, but it is not confirmed " +
                "that the laptop has the fans. Stop tries again. Nothing is locked. ");
        }

        Assert.AreEqual(NotWatching, status.FixedProtection);
        Assert.IsNull(status.CurrentEffectiveFanTargetRpm);
        Assert.IsNull(status.GpuLimits);
        Assert.IsNull(status.PerformanceChange);
        Assert.IsTrue(status.StopWouldHandOver);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            async () => await rig.Runtime.RunScheduledAsync(CancellationToken.None, 1));

        writes = rig.Transport.WriteCount;
        ThermalSessionResult? stopped = await rig.Runtime.StopThermalControlAsync();
        Assert.IsTrue(stopped!.Succeeded, stopped.Message);
        Assert.IsTrue(rig.Transport.WriteCount > writes);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        await rig.AssertAStopWritesNothing();
    }

    /// <summary>
    /// It is a new Fixed, so it is checked like one. What is put back stays the state from before
    /// the first.
    /// </summary>
    [TestMethod]
    public async Task FixedChosenAgainThereIsANewFixed()
    {
        await using Rig rig = Rig.Laptop(OnSilent);
        rig.Transport.FailWriteNumbers.UnionWith([3, 4]);
        Assert.AreEqual(
            FanControlApplyOutcome.AutoRestorationFailed,
            rig.Runtime.ApplyFanProfile(Speeds(2000, 2600)).Outcome);
        rig.ChangeOutside(RazerPerformanceMode.Balanced);
        int writes = rig.Transport.WriteCount;

        rig.Cpu = 91;
        Assert.AreEqual(
            FanControlApplyOutcome.Refused,
            rig.Runtime.ApplyFanProfile(Speeds(2000, 2600)).Outcome);
        Assert.AreEqual(writes, rig.Transport.WriteCount);
        Assert.AreEqual("Fan/Fixed", rig.Runtime.GetStatus().CurrentProfile);
        Assert.IsTrue(rig.Runtime.GetStatus().StopWouldHandOver);

        rig.Cpu = 50;
        rig.Choose(2000, 2600);
        Assert.AreEqual(WatchingAt(2000, 2600), rig.Protection);
        rig.Gpu = 87;
        await rig.RunFor(0.5);
        rig.AssertFansAre(5000, 5000);

        Assert.IsTrue((await rig.Runtime.StopThermalControlAsync())!.Succeeded);
        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
    }

    // --- Firmware and Stop ---------------------------------------------------------------------

    [DataTestMethod]
    [DataRow(true, false, DisplayName = "Firmware")]
    [DataRow(false, false, DisplayName = "Stop")]
    [DataRow(true, true, DisplayName = "Firmware, while the fans are raised")]
    [DataRow(false, true, DisplayName = "Stop, while the fans are raised")]
    public async Task TheUserEndsItAndNoReasonIsGiven(bool firmware, bool raised)
    {
        await using Rig rig = Rig.Fixed(OnSilent, 2000, 2600);
        await rig.RunFor(2);
        if (raised)
        {
            rig.Cpu = 91;
            await rig.RunFor(1);
            rig.AssertFansAre(5000, 5000);
        }

        await rig.GiveBack(firmware);

        rig.AssertMachineIs(RazerPerformanceMode.Silent, RazerFanMode.Auto);
        Assert.AreEqual(NotWatching, rig.Protection);
        Assert.AreEqual(RuntimeState.Stopped, rig.Runtime.State);
        await rig.AssertAStopWritesNothing();
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(
            async () => await rig.Runtime.RunScheduledAsync(CancellationToken.None, 1));
    }

    /// <summary>
    /// The laptop falls asleep while it gets the fans back, and the mode that something else has
    /// changed cannot be put back. The user had asked for the end, so the pause is not named as its
    /// reason.
    /// </summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "Firmware")]
    [DataRow(false, DisplayName = "Stop")]
    public async Task APauseInTheEndTheUserAskedForIsNoReason(bool firmware)
    {
        await using Rig rig = Rig.Fixed(OnSilent, 2000, 2600);
        await rig.RunFor(2);
        rig.ChangeOutside(RazerPerformanceMode.Balanced);
        rig.Transport.FailWriteNumbers.Add(rig.Transport.WriteCount + 3);
        rig.BeforeTheHandover(() => rig.Clock.Pause(TimeSpan.FromMinutes(2)));

        await rig.GiveBack(firmware);

        StringAssert.StartsWith(
            rig.Events.OfType<SessionStoppedEvent>().Single().Message,
            "BladeControl was interrupted for 2 min. Fixed ended");
        Assert.AreEqual(NotWatching, rig.Protection);
        rig.AssertNothingIsLocked();
        await rig.AssertAStopWritesNothing();
    }

    [DataTestMethod]
    [DataRow(false, DisplayName = "it does not write")]
    [DataRow(true, DisplayName = "both fans stay in Manual")]
    public async Task AFirmwareThatDoesNotEndFixedLeavesItWatched(bool writes)
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(2);
        if (writes)
        {
            int before = rig.Transport.WriteCount;
            rig.Transport.FailWriteNumbers.UnionWith([before + 1, before + 2]);
        }
        else
        {
            rig.Transport.FailCallNumbers.Add(rig.Transport.Requests.Count + 1);
        }

        await rig.GiveBack(firmware: true);

        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Manual);
        Assert.AreEqual(WatchingAt(2000, 2600), rig.Protection);
        rig.LetEverythingWork();
        rig.Cpu = 91;
        await rig.RunFor(0.5);
        rig.AssertFansAre(5000, 5000);
    }

    [TestMethod]
    public async Task AFirmwareThatGivesBackOnlyOneFanEndsTheWatch()
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(2);
        int before = rig.Transport.WriteCount;
        rig.Transport.FailWriteNumbers.UnionWith(Enumerable.Range(before + 2, 10));

        await rig.GiveBack(firmware: true);

        Assert.AreNotEqual(rig.Transport.Zone1FanMode, rig.Transport.Zone2FanMode);
        Assert.AreEqual(NotWatching, rig.Protection);
        Assert.IsTrue(rig.Runtime.GetStatus().StopWouldHandOver);
        rig.LetEverythingWork();
        Assert.IsTrue((await rig.Runtime.StopThermalControlAsync())!.Succeeded);
        rig.AssertMachineIs(RazerPerformanceMode.Balanced, RazerFanMode.Auto);
        await rig.AssertAStopWritesNothing();
    }

    [DataTestMethod]
    [DataRow("Fixed")]
    [DataRow("Firmware")]
    [DataRow("Dynamic")]
    public async Task WhyFixedEndedStandsThereUntilTheNextChoice(string next)
    {
        await using Rig rig = Rig.Fixed(OnBalanced, 2000, 2600);
        await rig.RunFor(20);
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        await rig.GetHotAndCoolAgain();
        Assert.AreEqual("Heat", rig.Protection.EndedBecause);
        DateTimeOffset? endedAt = rig.Protection.EndedAt;
        _ = await rig.Runtime.StopThermalControlAsync();
        Assert.AreEqual(endedAt, rig.Protection.EndedAt, "A Stop that has nothing to do.");

        switch (next)
        {
            case "Fixed":
                rig.Choose(2000, 2600);
                break;
            case "Firmware":
                _ = rig.Runtime.ApplyFanProfile(FanControlProfile.Auto);
                break;
            default:
                rig.Runtime.StartThermalControl();
                break;
        }

        Assert.IsNull(rig.Protection.EndedAt);
        Assert.IsNull(rig.Protection.EndedBecause);
    }

    // --- The reading for the app ---------------------------------------------------------------

    /// <summary>
    /// The loop reads twice a second. Whoever asks gets its reading, but never the one of a
    /// Dynamic from before.
    /// </summary>
    [TestMethod]
    public async Task TheAppGetsTheReadingOfTheLoop()
    {
        await using Rig rig = Rig.Laptop(OnBalanced);
        rig.Runtime.StartThermalControl();
        await rig.Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
        _ = await rig.Runtime.StopThermalControlAsync();
        rig.Clock.Advance(TimeSpan.FromMinutes(1));
        rig.Choose(2000, 2600);
        rig.Cpu = 61;
        Assert.AreEqual(61, rig.Runtime.GetTelemetrySample().CpuPackageTemperatureCelsius.Value);

        await rig.RunFor(0.5);
        int reads = rig.Telemetry.ControlReads;
        rig.Clock.Advance(TimeSpan.FromSeconds(2));

        Assert.AreEqual(61, rig.Runtime.GetTelemetrySample().CpuPackageTemperatureCelsius.Value);
        Assert.AreEqual(reads, rig.Telemetry.ControlReads);
    }

    /// <summary>What the status says while Fixed is watched and the fans are not raised.</summary>
    private static FixedProtection WatchingAt(int fan1, int fan2) => new(true, fan1, fan2);

    private static FanControlProfile Speeds(int fan1, int fan2) =>
        FanControlProfile.Fixed(new FanRpm(fan1), new FanRpm(fan2));

    private sealed class Rig : IAsyncDisposable
    {
        private readonly RuntimeIpcDispatcher _dispatcher;

        internal Rig(string on)
        {
            RazerPerformanceMode mode = on switch
            {
                OnBalanced => RazerPerformanceMode.Balanced,
                OnSilent => RazerPerformanceMode.Silent,
                _ => RazerPerformanceMode.Custom
            };
            Transport = new StatefulPerformanceTransport(
                mode,
                RazerCpuPerformanceLevel.Low,
                on == OnLowHigh ? RazerGpuPerformanceLevel.High : RazerGpuPerformanceLevel.Low);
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
                Clock,
                emergencyLock: Lock);
            Runtime.EventPublished += Events.Add;

            // The tests run the cycles themselves.
            _dispatcher = new RuntimeIpcDispatcher(Runtime)
            {
                StartLoopTask = _ => Task.CompletedTask
            };
            Assert.IsTrue(Runtime.InitializeHost());
        }

        internal VirtualRuntimeClock Clock { get; } = new();

        internal StatefulPerformanceTransport Transport { get; }

        internal FakeRuntimeTelemetry Telemetry { get; }

        internal BladeRuntime Runtime { get; }

        internal SavedLock Lock { get; } = new();

        internal List<RuntimeEvent> Events { get; } = [];

        /// <summary>What the CPU sensor says from now on. Null when it says nothing.</summary>
        internal double? Cpu { get; set; } = 50;

        /// <summary>What the GPU sensor says from now on. Null when it says nothing.</summary>
        internal double? Gpu { get; set; } = 45;

        internal bool DriverNamesNoLimits { get; set; }

        internal FixedProtection Protection => Runtime.GetStatus().FixedProtection;

        internal HandoverLimits? GpuLimits =>
            RuntimeIpcDtoMapper.ToSummaryDto(Runtime.GetStatus()).GpuLimits;

        internal static Rig Laptop(string on) => new(on);

        internal static Rig Fixed(string on, int fan1, int fan2)
        {
            Rig rig = new(on);
            rig.Choose(fan1, fan2);
            return rig;
        }

        internal void Choose(int fan1, int fan2)
        {
            FanControlApplyResult result = Runtime.ApplyFanProfile(Speeds(fan1, fan2));
            Assert.IsTrue(result.Succeeded, result.Verification.Message);
        }

        /// <summary>Chooses Fixed the way the app and the command line do.</summary>
        internal async Task<JsonElement> AskTheService(int fan1, int fan2)
        {
            RuntimeIpcResponse response = await _dispatcher.DispatchAsync(new RuntimeIpcRequest(
                RuntimeIpcDispatcher.ProtocolVersion,
                Guid.NewGuid(),
                RuntimeIpcOperation.ApplyFanProfile,
                JsonSerializer.SerializeToElement(
                    new ApplyFanProfileRequest("Fixed", fan1, fan2))));
            Assert.IsTrue(response.Succeeded, response.Error);
            return JsonSerializer.SerializeToElement(response.Data);
        }

        /// <summary>
        /// Time goes by, and the loop runs whenever Fixed is watched. Without a watch only the
        /// clock moves, and the fans stay where they are.
        /// </summary>
        internal async Task RunFor(double seconds)
        {
            TimeSpan until = Clock.MonotonicNow + TimeSpan.FromSeconds(seconds);
            while (Clock.MonotonicNow < until)
            {
                Clock.Advance(BladeRuntime.DefaultControlPeriod);
                if (Protection.IsWatching)
                {
                    await Runtime.RunScheduledAsync(CancellationToken.None, maximumCycles: 1);
                }
            }
        }

        /// <summary>The CPU is too hot in one single reading.</summary>
        internal async Task Jump()
        {
            Cpu = 95;
            await RunFor(0.5);
            Cpu = 50;
        }

        /// <summary>Hot for six seconds, which counts, and cool until the fans are down.</summary>
        internal async Task GetHotAndCoolAgain()
        {
            Cpu = 91;
            await RunFor(6);
            Cpu = 50;
            await RunFor(40);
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
            catch (Exception exception) when (exception is not UnitTestAssertException)
            {
                // What it leaves behind is what counts.
            }
        }

        /// <summary>Changes the mode the way a keyboard shortcut does: fan mode untouched.</summary>
        internal void ChangeOutside(RazerPerformanceMode mode)
        {
            Transport.Zone1Mode = mode;
            Transport.Zone2Mode = mode;
        }

        /// <summary>Acts when the first fan is about to be written to Auto.</summary>
        internal void BeforeTheHandover(Action action) => Transport.AfterRequest = packet =>
        {
            if (packet.CommandId == RazerCommands.WriteBackPerformanceAndFanModeCommandId)
            {
                Transport.AfterRequest = null;
                action();
            }
        };

        internal void FailEveryCallFromTheHandoverOn() => BeforeTheHandover(() =>
            Transport.FailCallNumbers.UnionWith(
                Enumerable.Range(Transport.Requests.Count, 1000)));

        internal void LetEverythingWork()
        {
            Transport.AfterRequest = null;
            Transport.FailCallNumbers.Clear();
            Transport.FailWriteNumbers.Clear();
        }

        internal void AssertFansAre(int fan1, int fan2)
        {
            Assert.AreEqual(RazerFanMode.Manual, Transport.Zone1FanMode);
            Assert.AreEqual(RazerFanMode.Manual, Transport.Zone2FanMode);
            Assert.AreEqual(fan1, Transport.Fan1Rpm);
            Assert.AreEqual(fan2, Transport.Fan2Rpm);
        }

        internal void AssertMachineIs(RazerPerformanceMode mode, RazerFanMode fan)
        {
            Assert.AreEqual(mode, Transport.Zone1Mode);
            Assert.AreEqual(mode, Transport.Zone2Mode);
            Assert.AreEqual(fan, Transport.Zone1FanMode);
            Assert.AreEqual(fan, Transport.Zone2FanMode);
        }

        internal void AssertNothingIsLocked()
        {
            Assert.AreNotEqual(RuntimeState.EmergencyHandoff, Runtime.State);
            Assert.IsNull(Runtime.GetStatus().EmergencyStatus);
            Assert.IsFalse(Events.OfType<EmergencyHandoffEvent>().Any());
            Assert.AreEqual(0, Lock.Saved.Count, string.Join(" | ", Lock.Saved));
        }

        internal async Task AssertAStopWritesNothing()
        {
            Assert.IsFalse(Runtime.GetStatus().StopWouldHandOver);
            int calls = Transport.Requests.Count;
            _ = await Runtime.StopThermalControlAsync();
            Assert.AreEqual(calls, Transport.Requests.Count, "Neither read nor written.");
        }

        /// <summary>Refused, and nothing about the laptop or the runtime has moved.</summary>
        internal async Task AssertRefused(string message)
        {
            FanControlApplyResult result = Runtime.ApplyFanProfile(Speeds(2000, 2600));

            Assert.AreEqual(FanControlApplyOutcome.Refused, result.Outcome);
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(message, result.Verification.Message);
            Assert.AreEqual(0, Transport.WriteCount, "Nothing is written.");
            RuntimeStatus status = Runtime.GetStatus();
            Assert.AreEqual(NotWatching, status.FixedProtection);
            Assert.AreEqual(RuntimeState.Stopped, status.State);
            Assert.IsNull(status.CurrentProfile);
            Assert.IsNull(status.LastFailureReason);
            AssertNothingIsLocked();
            await AssertAStopWritesNothing();
        }

        public async ValueTask DisposeAsync()
        {
            await _dispatcher.DisposeAsync();
            await Runtime.DisposeAsync();
        }

        private void SetSensors()
        {
            Telemetry.MissingCpu = Cpu is null;
            Telemetry.FixedCpuTemperature = Cpu;
            Telemetry.MissingGpu = Gpu is null;
            Telemetry.FixedGpuTemperature = Gpu;
            bool high = Transport.Zone1Mode == RazerPerformanceMode.Balanced ||
                (Transport.Zone1Mode == RazerPerformanceMode.Custom &&
                 Transport.GpuLevel != RazerGpuPerformanceLevel.Low);
            Telemetry.GpuThermalLimits = DriverNamesNoLimits
                ? null
                : high
                    ? FakeRuntimeTelemetry.BalancedGpuLimits
                    : FakeRuntimeTelemetry.ReferenceGpuLimits;
        }
    }

    private sealed class SavedLock : IEmergencyLock
    {
        internal List<string> Saved { get; } = [];

        public string? Read() => null;

        public void Save(string reason) => Saved.Add(reason);
    }
}
