using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>Every rule of a running test, at its number and one step below it.</summary>
[TestClass]
public sealed class StressRulesTests
{
    [TestMethod]
    public void TheLoadGoesUpWithTheThirdCoolReadingInARow()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        Assert.AreEqual(0, test.CpuStrength);

        test.Read(84.9, 50);
        test.Read(84.9, 50);
        Assert.AreEqual(0, test.CpuStrength);
        test.Read(84.9, 50);
        Assert.AreEqual(10, test.CpuStrength);
        Assert.AreEqual(StressPhase.Climbing, test.Rules.Phase);
    }

    [TestMethod]
    public void AWarmReadingBetweenThemBeginsTheCountAnew()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        test.Read(60, 50);
        test.Read(60, 50);

        test.Read(85, 50);
        Assert.AreEqual(StressPhase.HeldBack, test.Rules.Phase);
        Assert.AreEqual(StressHeldBackBy.CpuHeat, test.Rules.HeldBackBy);

        test.Read(60, 50);
        test.Read(60, 50);
        Assert.AreEqual(0, test.CpuStrength);
        test.Read(60, 50);
        Assert.AreEqual(10, test.CpuStrength);
        Assert.IsNull(test.Rules.HeldBackBy);
    }

    [TestMethod]
    public void StepsAreTenUpToTheHalfAndFiveAboveIt()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Firmware);
        var seen = new List<int>();
        for (int reading = 0; reading < 60; reading++)
        {
            test.Read(60, 50);
            if (seen.LastOrDefault() != test.CpuStrength)
            {
                seen.Add(test.CpuStrength);
            }
        }

        CollectionAssert.AreEqual(
            new[] { 10, 20, 30, 40, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 100 },
            seen);
        Assert.AreEqual(StressPhase.Holding, test.Rules.Phase);
    }

    [TestMethod]
    public void ItNeverGoesAboveTheWantedStrength()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Firmware, strength: 57);
        test.ReadCool(100);

        Assert.AreEqual(57, test.CpuStrength);
        Assert.AreEqual(57, test.Rules.HighestStrength);
        Assert.AreEqual(StressPhase.Holding, test.Rules.Phase);
    }

    /// <summary>The fans gain only about 40 RPM a second.</summary>
    [TestMethod]
    public void WhileBladeControlDrivesTheFansTheUpperHalfTakesFiveSecondsAStep()
    {
        foreach (RuntimeStatusDto status in new[] { Answers.Dynamic, Answers.Fixed })
        {
            var test = new RunningTest(StressLoadKind.Cpu, status);
            test.ClimbTo(50);
            TimeSpan atHalf = test.Now;

            test.ReadUntil(atHalf + TimeSpan.FromSeconds(4.5));
            Assert.AreEqual(50, test.CpuStrength);
            test.Read(60, 50);
            Assert.AreEqual(55, test.CpuStrength);

            test.ReadUntil(atHalf + TimeSpan.FromSeconds(9.5));
            Assert.AreEqual(55, test.CpuStrength);
            test.Read(60, 50);
            Assert.AreEqual(60, test.CpuStrength);
        }
    }

    [TestMethod]
    public void WhileTheLaptopHasTheFansThreeReadingsAreEnoughInTheUpperHalfToo()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Firmware);
        test.ClimbTo(50);

        test.ReadCool(3);

        Assert.AreEqual(55, test.CpuStrength);
    }

    /// <summary>Three readings would be 1.5 seconds. The graphics card has two at least.</summary>
    [TestMethod]
    public void TheGraphicsCardClimbsNoFasterThanAStepInTwoSeconds()
    {
        var test = new RunningTest(StressLoadKind.Gpu, Answers.Dynamic);
        test.ReadCool(3);
        Assert.AreEqual(10, test.GpuStrength);

        test.ReadCool(3);
        Assert.AreEqual(10, test.GpuStrength);
        test.ReadCool(1);
        Assert.AreEqual(20, test.GpuStrength);
    }

    [DataTestMethod]
    [DataRow(87.9, 50)]
    [DataRow(88, 35)]
    [DataRow(92.9, 35)]
    public void AHotProcessorLowersTheLoadByFifteenWithEveryReading(double celsius, int strength)
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        test.ClimbTo(50);

        Assert.IsNull(test.Read(celsius, 50));
        Assert.AreEqual(strength, test.CpuStrength);
        Assert.AreEqual(StressHeldBackBy.CpuHeat, test.Rules.HeldBackBy);
        Assert.AreEqual(StressPhase.HeldBack, test.Rules.Phase);
    }

    [TestMethod]
    public void ItGoesDownToNothingIfNeeded()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        test.ClimbTo(20);

        test.Read(88, 50);
        Assert.AreEqual(5, test.CpuStrength);
        test.Read(88, 50);
        Assert.AreEqual(0, test.CpuStrength);
        test.Read(88, 50);
        Assert.AreEqual(0, test.CpuStrength);
        Assert.AreEqual(20, test.Rules.HighestStrength);
    }

    [TestMethod]
    public void AfterEasingItWaitsForThreeCoolReadingsAgain()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        test.ClimbTo(40);
        test.Read(88, 50);
        Assert.AreEqual(25, test.CpuStrength);

        test.ReadCool(2);
        Assert.AreEqual(25, test.CpuStrength);
        test.ReadCool(1);
        Assert.AreEqual(35, test.CpuStrength);
    }

    /// <summary>In Balanced, in a Fixed, in Silent, and in a Fixed in Silent.</summary>
    [TestMethod]
    public void AHotGraphicsCardLowersItsLoadWhereTheModeSaysSo()
    {
        AssertEasesFrom(85, Answers.Dynamic);
        AssertEasesFrom(82, Answers.Fixed);
        AssertEasesFrom(73, Answers.Dynamic with { GpuLimits = Answers.Silent });
        AssertEasesFrom(70, Answers.Fixed with { GpuLimits = Answers.SilentInFixed });

        static void AssertEasesFrom(double celsius, RuntimeStatusDto status)
        {
            var test = new RunningTest(StressLoadKind.Gpu, status);
            test.ClimbTo(50);
            test.Read(60, celsius - 0.1);
            Assert.AreEqual(50, test.GpuStrength, $"below {celsius}");
            test.Read(60, celsius);
            Assert.AreEqual(35, test.GpuStrength, $"at {celsius}");
            Assert.AreEqual(StressHeldBackBy.GpuHeat, test.Rules.HeldBackBy);
        }
    }

    /// <summary>E3, one reading.</summary>
    [DataTestMethod]
    [DataRow(92.9, 50, null)]
    [DataRow(93, 50, StressEndReason.CpuHeat)]
    [DataRow(100, 50, StressEndReason.CpuHeat)]
    [DataRow(60, 86.9, null)]
    [DataRow(60, 87, StressEndReason.GpuHeat)]
    public void OneReadingAtTheLimitEndsTheTest(double cpu, double gpu, StressEndReason? expected)
    {
        foreach (StressLoadKind load in Enum.GetValues<StressLoadKind>())
        {
            var test = new RunningTest(load, Answers.Dynamic);
            Assert.AreEqual(expected, test.Read(cpu, gpu), $"{load}");
            Assert.AreEqual(
                expected switch
                {
                    StressEndReason.CpuHeat => 93,
                    StressEndReason.GpuHeat => 87,
                    _ => (double?)null
                },
                test.Rules.LimitReached);
        }
    }

    [TestMethod]
    public void TheLimitOfTheGraphicsCardFollowsTheMode()
    {
        AssertStopsAt(87, Answers.Fixed);
        AssertStopsAt(75, Answers.Dynamic with { GpuLimits = Answers.Silent });
        AssertStopsAt(75, Answers.Fixed with { GpuLimits = Answers.SilentInFixed });
        AssertStopsAt(75, Answers.Dynamic with { GpuLimits = null });
        AssertStopsAt(75, Answers.Firmware);
        AssertStopsAt(87, Answers.Firmware, Answers.Balanced);

        static void AssertStopsAt(
            double celsius,
            RuntimeStatusDto status,
            HandoverLimits? whenAsked = null)
        {
            Assert.IsNull(
                new RunningTest(StressLoadKind.Gpu, status, gpuLimits: whenAsked)
                    .Read(60, celsius - 0.1));
            Assert.AreEqual(
                StressEndReason.GpuHeat,
                new RunningTest(StressLoadKind.Gpu, status, gpuLimits: whenAsked)
                    .Read(60, celsius));
        }
    }

    /// <summary>The limits change during a test when the service tightens them.</summary>
    [TestMethod]
    public void TheNewestLimitsCount()
    {
        var test = new RunningTest(StressLoadKind.Gpu, Answers.Dynamic);
        Assert.IsNull(test.Read(60, 76));

        test.Status = Answers.Dynamic with { GpuLimits = Answers.Silent };

        Assert.AreEqual(StressEndReason.GpuHeat, test.Read(60, 76));
        Assert.AreEqual(75d, test.Rules.LimitReached);
    }

    [TestMethod]
    public void TheHigherOfTheTwoGraphicsTemperaturesCounts()
    {
        var test = new RunningTest(StressLoadKind.Gpu, Answers.Dynamic);
        test.ClimbTo(50);

        test.Read(60, 60, gpuOwn: 85);
        Assert.AreEqual(35, test.GpuStrength);
        test.Read(60, 85, gpuOwn: 60);
        Assert.AreEqual(20, test.GpuStrength);

        // Between two answers of the service too.
        Assert.IsNull(test.Rules.JudgeService(test.Now, 86.9));
        Assert.AreEqual(StressEndReason.GpuHeat, test.Rules.JudgeService(test.Now, 87));
        Assert.AreEqual(87d, test.Rules.GpuHighest);
    }

    /// <summary>A broken thermometer of the guard does not hide what the service reads.</summary>
    [DataTestMethod]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [DataRow(double.NegativeInfinity)]
    [DataRow(0)]
    [DataRow(120)]
    [DataRow(1e9)]
    public void ATemperatureThatNoChipCanHaveDoesNotCount(double gpuOwn)
    {
        var test = new RunningTest(StressLoadKind.Gpu, Answers.Dynamic);
        test.ClimbTo(50);

        Assert.IsNull(test.Read(60, 50, gpuOwn: gpuOwn));
        Assert.AreEqual(50, test.GpuStrength);
        Assert.IsNull(test.Read(60, 85, gpuOwn: gpuOwn));
        Assert.AreEqual(35, test.GpuStrength);
        Assert.AreEqual(StressEndReason.GpuHeat, test.Read(60, 87, gpuOwn: gpuOwn));
        Assert.AreEqual(87d, test.Rules.GpuHighest);
    }

    [TestMethod]
    public void WithLoadOnBothTheHotChipGivesFirstAndTheOtherWhenItHasNothingLeft()
    {
        var test = new RunningTest(StressLoadKind.Both, Answers.Dynamic);
        test.ClimbTo(20);
        int gpu = test.GpuStrength;

        test.Read(88, 50);
        Assert.AreEqual(5, test.CpuStrength);
        Assert.AreEqual(gpu, test.GpuStrength);
        Assert.AreEqual(StressPhase.HeldBack, test.Rules.Phase);

        test.Read(88, 50);
        Assert.AreEqual(0, test.CpuStrength);
        Assert.AreEqual(gpu, test.GpuStrength);

        test.Read(88, 50);
        Assert.AreEqual(Math.Max(0, gpu - 15), test.GpuStrength);
    }

    [TestMethod]
    public void HeatOfAChipWithoutLoadLowersTheOneThereIs()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        test.ClimbTo(50);

        test.Read(60, 85);

        Assert.AreEqual(35, test.CpuStrength);
        Assert.AreEqual(StressHeldBackBy.GpuHeat, test.Rules.HeldBackBy);
    }

    /// <summary>E9.</summary>
    [DataTestMethod]
    [DataRow(0.8, 50, false, null)]
    [DataRow(0.81, 50, true, null)]
    [DataRow(1.0, 50, true, null)]
    [DataRow(1.01, 35, true, null)]
    [DataRow(1.5, 35, true, null)]
    [DataRow(1.51, 35, true, StressEndReason.SlowReadings)]
    public void SlowReadingsHoldLowerAndEndTheLoad(
        double took,
        int strength,
        bool isHeldBack,
        StressEndReason? expected)
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        test.ClimbTo(50);

        Assert.AreEqual(expected, test.Read(60, 50, took));
        Assert.AreEqual(strength, test.CpuStrength);
        Assert.AreEqual(
            isHeldBack ? StressHeldBackBy.SlowReading : (StressHeldBackBy?)null,
            test.Rules.HeldBackBy);
    }

    /// <summary>E4.</summary>
    [DataTestMethod]
    [DataRow("EmergencyHandoff", StressEndReason.Emergency)]
    [DataRow("Faulted", StressEndReason.Fault)]
    public void AnEmergencyAndAFaultEndTheTest(string state, StressEndReason expected)
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            var test = new RunningTest(StressLoadKind.Cpu, status) { Status = Answers.Status(state) };
            Assert.AreEqual(expected, test.Read(60, 50));
        }
    }

    /// <summary>E5.</summary>
    [TestMethod]
    public void TheEndOfDynamicOrFixedEndsTheTest()
    {
        RuntimeStatusDto stopping = Answers.Status("Stopping");
        AssertEnd(StressEndReason.FanControlEnded, Answers.Dynamic, stopping);
        AssertEnd(StressEndReason.FanControlEnded, Answers.Dynamic, Answers.Firmware);
        AssertEnd(StressEndReason.FanControlEnded, Answers.Fixed, Answers.Firmware);
        AssertEnd(
            StressEndReason.FanControlEnded,
            Answers.Fixed,
            Answers.Firmware with { StopWouldHandOver = true });
        AssertEnd(
            StressEndReason.FanControlEnded,
            Answers.Dynamic,
            Answers.Firmware with
            {
                DynamicEnding = new DynamicEnding(DateTimeOffset.UnixEpoch, DynamicEnding.Pause)
            });
    }

    /// <summary>Such an emergency locks nothing, so only the reason tells it.</summary>
    [TestMethod]
    public void AnEmergencyThatEndedFixedIsSaid()
    {
        AssertEnd(
            StressEndReason.Emergency,
            Answers.Fixed,
            FixedEndedBecause(FixedProtection.Emergency));
        AssertEnd(
            StressEndReason.FanControlEnded,
            Answers.Fixed,
            FixedEndedBecause(FixedProtection.Heat));

        // It ended before this test, and the test ran without it.
        AssertGoesOn(
            FixedEndedBecause(FixedProtection.Emergency),
            FixedEndedBecause(FixedProtection.Emergency));

        static RuntimeStatusDto FixedEndedBecause(string because) => Answers.Firmware with
        {
            FixedProtection = new FixedProtection(
                IsWatching: false,
                EndedAt: DateTimeOffset.UnixEpoch,
                EndedBecause: because)
        };
    }

    /// <summary>E6.</summary>
    [TestMethod]
    public void AChangeOfModeOrCoolingEndsTheTest()
    {
        AssertEnd(
            StressEndReason.ModeChanged,
            Answers.Dynamic,
            Answers.Dynamic with { PerformanceApplyCount = 4 });
        AssertEnd(
            StressEndReason.ModeChanged,
            Answers.Dynamic,
            Answers.Dynamic with { CurrentProfile = "Thermal/other" });
        AssertEnd(
            StressEndReason.ModeChanged,
            Answers.Dynamic,
            Answers.Firmware with
            {
                DynamicEnding =
                    new DynamicEnding(DateTimeOffset.UnixEpoch, DynamicEnding.OutsideChange)
            });
        AssertEnd(StressEndReason.ModeChanged, Answers.Firmware, Answers.Status("Starting"));
        AssertEnd(StressEndReason.ModeChanged, Answers.Firmware, Answers.Dynamic);
        AssertEnd(StressEndReason.ModeChanged, Answers.Firmware, Answers.Fixed);
        AssertEnd(StressEndReason.ModeChanged, Answers.Fixed, Answers.Dynamic);

        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        test.Performance = null;
        Assert.IsNull(test.Read(60, 50));
        test.Performance = Answers.BalancedMode with { };
        Assert.IsNull(test.Read(60, 50));
        test.Performance = new PerformanceInForce("Silent", "", "");
        Assert.AreEqual(StressEndReason.ModeChanged, test.Read(60, 50));
    }

    [TestMethod]
    public void ANewSpeedOfTheSameFixedIsNoChange() =>
        AssertGoesOn(
            Answers.Fixed,
            Answers.Fixed with { FixedProtection = new FixedProtection(true, 4200, 4200) });

    /// <summary>E7, the second half.</summary>
    [TestMethod]
    public void AServiceThatWasStartedAnewEndsTheTest()
    {
        AssertEnd(
            StressEndReason.NoContact,
            Answers.Dynamic,
            Answers.Dynamic with { SessionId = Guid.NewGuid() });
        AssertEnd(
            StressEndReason.NoContact,
            Answers.Firmware,
            Answers.Firmware with { TotalEventCount = 99 });
        AssertGoesOn(Answers.Firmware, Answers.Firmware with { TotalEventCount = 101 });
    }

    /// <summary>E7.</summary>
    [TestMethod]
    public void TwoSecondsOfSilenceEndTheTest()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            var test = new RunningTest(StressLoadKind.Cpu, status);
            Assert.IsNull(test.JudgeAfter(1.999));
            Assert.AreEqual(StressEndReason.NoContact, test.JudgeAfter(2));
        }
    }

    /// <summary>E8. In Firmware new readings come about two seconds apart.</summary>
    [TestMethod]
    public void OldReadingsEndTheTestAndLaterInFirmware()
    {
        AssertLongest(2, Answers.Dynamic);
        AssertLongest(2, Answers.Fixed);
        AssertLongest(4, Answers.Firmware);

        static void AssertLongest(double seconds, RuntimeStatusDto status)
        {
            var test = new RunningTest(StressLoadKind.Cpu, status);
            Assert.IsNull(test.AnswerWithTheSameReadingFor(seconds - 0.001));
            Assert.AreEqual(
                StressEndReason.NoReadings,
                test.AnswerWithTheSameReadingFor(0.001));
        }
    }

    [TestMethod]
    public void AMissingOrImpossibleTemperatureEndsTheTestAtOnce()
    {
        AssertNoReadings(null, 50);
        AssertNoReadings(60, null);
        AssertNoReadings(0, 50);
        AssertNoReadings(60, 120);
        AssertNoReadings(double.NaN, 50);

        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        Assert.AreEqual(StressEndReason.NoReadings, test.AnswerWithoutAReading());

        static void AssertNoReadings(double? cpu, double? gpu) =>
            Assert.AreEqual(
                StressEndReason.NoReadings,
                new RunningTest(StressLoadKind.Cpu, Answers.Dynamic).Read(cpu, gpu));
    }

    [TestMethod]
    public void AReadingWithOnlyOneNewTemperatureIsNotNew()
    {
        var watch = new ServiceWatch();
        ThermalTelemetrySampleDto first = Answers.Sample(60, 50, at: 1);
        Assert.IsTrue(Take(first));
        Assert.IsFalse(Take(first));
        Assert.IsFalse(Take(Answers.Sample(61, 51, at: 2) with
        {
            GpuTemperatureCelsius = first.GpuTemperatureCelsius
        }));
        Assert.IsTrue(Take(Answers.Sample(61, 51, at: 2)));
        Assert.AreEqual(2, watch.Readings);

        // After the computer's clock was set back a reading is new all the same.
        Assert.IsTrue(Take(Answers.Sample(61, 51, at: -3600)));

        bool Take(ThermalTelemetrySampleDto sample) => watch.Take(
            new ServiceAnswer(Answers.Dynamic, new ServiceReading(sample, TimeSpan.Zero)),
            TimeSpan.Zero);
    }

    /// <summary>The mode counts once an answer after the look has the same count of changes.</summary>
    [TestMethod]
    public void AModeThatWasReadAroundAChangeDoesNotCount()
    {
        var watch = new ServiceWatch();
        Take(Answers.Dynamic);
        watch.TakePerformance(Answers.BalancedMode);
        Assert.IsFalse(watch.PerformanceIsConfirmed);
        Take(Answers.Dynamic);
        Assert.IsTrue(watch.PerformanceIsConfirmed);
        Take(Answers.Dynamic);
        Assert.IsTrue(watch.PerformanceIsConfirmed);

        Take(Answers.Dynamic with { PerformanceApplyCount = 4 });
        Assert.IsFalse(watch.PerformanceIsConfirmed);
        Assert.IsNull(watch.Performance);

        watch.TakePerformance(Answers.BalancedMode);
        Take(Answers.Dynamic with { PerformanceApplyCount = 4 });
        Assert.IsTrue(watch.PerformanceIsConfirmed);
        Assert.AreEqual(Answers.BalancedMode, watch.Performance);

        void Take(RuntimeStatusDto status) =>
            _ = watch.Take(new ServiceAnswer(status, null), TimeSpan.Zero);
    }

    [TestMethod]
    public void TheThirdFailedLookInARowEndsTheTest()
    {
        Assert.IsNull(StressRules.JudgeLooks(0));
        Assert.IsNull(StressRules.JudgeLooks(2));
        Assert.AreEqual(StressEndReason.NoContact, StressRules.JudgeLooks(3));
    }

    /// <summary>E2, E6, E13, E15 and E16, and what is not understood.</summary>
    [DataTestMethod]
    [DataRow(null, false, false, 2.999, null)]
    [DataRow(null, false, false, 3.0, StressEndReason.OwnerSilent)]
    [DataRow(null, false, true, 0.0, StressEndReason.OwnerSilent)]
    [DataRow(null, true, false, 0.0, StressEndReason.BadOrder)]
    [DataRow(StressStopRequest.User, false, true, 0.0, StressEndReason.StoppedByUser)]
    [DataRow(StressStopRequest.Hidden, false, false, 0.0, StressEndReason.Hidden)]
    [DataRow(StressStopRequest.ModeChange, false, false, 0.0, StressEndReason.ModeChanged)]
    [DataRow(StressStopRequest.SignOut, false, false, 0.0, StressEndReason.SignOut)]
    public void TheOwnersSignsEndTheTest(
        StressStopRequest? stop,
        bool unknown,
        bool gone,
        double silentFor,
        StressEndReason? expected) =>
        Assert.AreEqual(
            expected,
            StressRules.JudgeOwner(
                new OwnerSignals(1, stop, unknown, gone),
                TimeSpan.FromSeconds(silentFor)));

    /// <summary>E10 to E13.</summary>
    [TestMethod]
    public void WindowsSignalsEndTheTest()
    {
        Assert.IsNull(StressRules.JudgeMachine(new MachineSignals(GraphicsRescueOff: true)));
        AssertEnds(StressEndReason.OnBattery, new MachineSignals(OnBattery: true));
        AssertEnds(StressEndReason.Sleep, new MachineSignals(Sleeps: true, OnBattery: true));
        AssertEnds(StressEndReason.Locked, new MachineSignals(Locked: true));
        AssertEnds(StressEndReason.SignOut, new MachineSignals(SigningOut: true, Locked: true));

        static void AssertEnds(StressEndReason expected, MachineSignals signals) =>
            Assert.AreEqual(expected, StressRules.JudgeMachine(signals));
    }

    /// <summary>E11 and E17.</summary>
    [DataTestMethod]
    [DataRow(0.999, null)]
    [DataRow(1.0, StressEndReason.GuardLate)]
    [DataRow(2.0, StressEndReason.GuardLate)]
    [DataRow(2.001, StressEndReason.Sleep)]
    public void AGuardThatStoodStillEndsTheTest(double seconds, StressEndReason? expected) =>
        Assert.AreEqual(expected, StressRules.JudgeStandstill(TimeSpan.FromSeconds(seconds)));

    [TestMethod]
    public void TheHighestTemperaturesAreRemembered()
    {
        var test = new RunningTest(StressLoadKind.Cpu, Answers.Dynamic);
        test.Read(81, 55);
        test.Read(70, 58);
        test.Read(60, 50);

        Assert.AreEqual(81d, test.Rules.CpuHighest);
        Assert.AreEqual(58d, test.Rules.GpuHighest);
    }

    private static void AssertEnd(
        StressEndReason expected,
        RuntimeStatusDto before,
        RuntimeStatusDto after) =>
        Assert.AreEqual(
            expected,
            new RunningTest(StressLoadKind.Cpu, before) { Status = after }.Read(60, 50));

    private static void AssertGoesOn(RuntimeStatusDto before, RuntimeStatusDto after) =>
        Assert.IsNull(new RunningTest(StressLoadKind.Cpu, before) { Status = after }.Read(60, 50));

    /// <summary>The rules of a test that has begun, and new readings every half second.</summary>
    private sealed class RunningTest
    {
        private readonly ServiceWatch _watch = new();

        internal RunningTest(
            StressLoadKind load,
            RuntimeStatusDto status,
            int strength = 100,
            HandoverLimits? gpuLimits = null)
        {
            Status = status;
            _ = Take(60, 50, 0.4);
            Rules = new StressRules(
                new StressRequest(load, TimeSpan.FromMinutes(5), strength),
                _watch,
                gpuLimits);
        }

        internal StressRules Rules { get; }

        internal RuntimeStatusDto Status { get; set; }

        internal PerformanceInForce? Performance { get; set; } = Answers.BalancedMode;

        internal TimeSpan Now { get; private set; }

        internal int CpuStrength => Rules.CpuStrength!.Value;

        internal int GpuStrength => Rules.GpuStrength!.Value;

        internal StressEndReason? Read(
            double? cpu,
            double? gpu,
            double took = 0.4,
            double? gpuOwn = null)
        {
            if (Take(cpu, gpu, took))
            {
                Rules.Regulate(Now, gpuOwn);
            }

            return Rules.JudgeService(Now, gpuOwn);
        }

        internal void ReadCool(int readings)
        {
            for (int reading = 0; reading < readings; reading++)
            {
                Assert.IsNull(Read(60, 50));
            }
        }

        internal void ReadUntil(TimeSpan time)
        {
            while (Now < time)
            {
                ReadCool(1);
            }
        }

        internal void ClimbTo(int strength)
        {
            for (int reading = 0; reading < 500 && Rules.Strength < strength; reading++)
            {
                ReadCool(1);
            }

            Assert.AreEqual(strength, Rules.Strength);
        }

        internal StressEndReason? JudgeAfter(double seconds) =>
            Rules.JudgeService(Now + TimeSpan.FromSeconds(seconds), null);

        internal StressEndReason? AnswerWithTheSameReadingFor(double seconds)
        {
            Now += TimeSpan.FromSeconds(seconds);
            Assert.IsFalse(_watch.Take(_watch.Last!, Now));
            return Rules.JudgeService(Now, null);
        }

        internal StressEndReason? AnswerWithoutAReading()
        {
            _ = _watch.Take(new ServiceAnswer(Status, null), Now);
            return Rules.JudgeService(Now, null);
        }

        private bool Take(double? cpu, double? gpu, double took)
        {
            Now += TimeSpan.FromSeconds(0.5);
            bool isNew = _watch.Take(
                new ServiceAnswer(Status, Answers.Reading(cpu, gpu, Now.TotalSeconds, took)),
                Now);
            if (Performance is not null)
            {
                _watch.TakePerformance(Performance);
            }

            return isNew;
        }
    }
}
