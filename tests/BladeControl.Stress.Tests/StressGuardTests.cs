using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>The guard from the order to the end, on a pretend service and clock.</summary>
[TestClass]
public sealed class StressGuardTests
{
    /// <summary>A question every quarter of a second, and a look every twentieth.</summary>
    private const double SeenWithin = 0.35;

    /// <summary>E1.</summary>
    [TestMethod]
    public void TheTestEndsWhenItsTimeIsOver()
    {
        var world = new PretendWorld();

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.TimeOver, end.Reason);
        Assert.AreEqual(TimeSpan.FromMinutes(1), end.Ran);
        Assert.AreEqual(60, world.Cpu.StoppedAt!.Value, 0.001);
        Assert.IsTrue(end.LoadGone);
        Assert.IsTrue(world.Cpu.IsDisposed);
        Assert.AreEqual(100, end.HighestStrength);
        Assert.AreEqual(60d, end.CpuHighest);
        Assert.AreEqual(50d, end.GpuHighest);
        Assert.IsNull(end.LimitCelsius);
    }

    /// <summary>Whatever becomes of the guard, the load ends by itself at the same moment.</summary>
    [TestMethod]
    public void TheLoadGetsWhatIsLeftOfTheTime()
    {
        var world = new PretendWorld();

        _ = world.RunToTheEnd(minutes: 5);

        Assert.AreEqual(300, world.Cpu.StartedAt!.Value + world.Cpu.Deadline.TotalSeconds, 0.001);
    }

    /// <summary>E2.</summary>
    [TestMethod]
    public void TheUsersStopCountsWithTheNextLook()
    {
        var world = new PretendWorld();
        world.At(20, () =>
            world.Owner.Signals = world.Owner.Signals with { Stop = StressStopRequest.User });

        Assert.AreEqual(StressEndReason.StoppedByUser, world.RunToTheEnd().Reason);
        Assert.AreEqual(20, world.Cpu.StoppedAt!.Value, 0.051);
    }

    /// <summary>E3 to E6 and E9: what an answer of the service says.</summary>
    [TestMethod]
    public void WhatTheServiceSaysCountsWithItsNextAnswer()
    {
        AssertEnds(StressEndReason.CpuHeat, world => world.Service.CpuCelsius = 93, 0.5);
        AssertEnds(StressEndReason.GpuHeat, world => world.Service.GpuCelsius = 87, 0.5);
        AssertEnds(StressEndReason.NoReadings, world => world.Service.GpuCelsius = null, 0.5);
        AssertEnds(StressEndReason.SlowReadings, world => world.Service.ReadingTook = 1.6, 0.5);
        AssertEnds(
            StressEndReason.Emergency,
            world => world.Service.Status = Answers.Status("EmergencyHandoff"));
        AssertEnds(
            StressEndReason.Fault,
            world => world.Service.Status = Answers.Status("Faulted"));
        AssertEnds(
            StressEndReason.FanControlEnded,
            world => world.Service.Status = Answers.Status("Stopping"));
        AssertEnds(StressEndReason.GpuHeat, world => world.Thermometer.Celsius = 87);
    }

    /// <summary>
    /// E6. The service goes on when something else changes the mode or a level, so only the
    /// guard's own look sees it.
    /// </summary>
    [TestMethod]
    public void AChangeFromOutsideCountsWithTheNextLookAtTheMode()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            AssertSeen(status, new PerformanceInForce("Silent", "", ""));
            AssertSeen(status, new PerformanceInForce("Custom", "Boost", "High"));
        }

        static void AssertSeen(RuntimeStatusDto status, PerformanceInForce changedTo) =>
            AssertEnds(
                StressEndReason.ModeChanged,
                world => world.Service.Performance = changedTo,
                newReadingWithin: 5.5,
                status);
    }

    /// <summary>
    /// A look waits for a control cycle and for the laptop. The readings are missed for a while
    /// then, and the test goes on.
    /// </summary>
    [TestMethod]
    public void ALongLookAtTheModeEndsNothing()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            var world = new PretendWorld();
            world.Service.Status = status;
            world.Service.SecondsToLook = 1.4;

            Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd().Reason, status.State);
            AssertNeverInterrupted(world);
            AssertLooksAreApart(world, atLeast: 5, atMost: 6.5);
        }
    }

    /// <summary>The temperatures come first, and the look is only sent when they are judged.</summary>
    [TestMethod]
    public void AHotReadingNeverWaitsForALook()
    {
        var calm = new PretendWorld();
        calm.Service.SecondsToLook = 1.5;
        _ = calm.RunToTheEnd();
        double due = calm.Service.LookedAt[1];

        var world = new PretendWorld();
        world.Service.SecondsToLook = 1.5;
        world.At(due - 0.5, () => world.Service.CpuCelsius = 93);

        Assert.AreEqual(StressEndReason.CpuHeat, world.RunToTheEnd().Reason);
        Assert.IsTrue(world.Cpu.StoppedAt <= due + 0.001, $"{world.Cpu.StoppedAt} s");
        Assert.AreEqual(1, world.Service.LookedAt.Count);
    }

    /// <summary>After a slow reading the service is behind, and a look would only add to it.</summary>
    [TestMethod]
    public void ALookWaitsForAQuickReading()
    {
        var world = new PretendWorld();
        world.At(8, () => world.Service.ReadingTook = 0.8);
        world.At(25, () => world.Service.ReadingTook = 0.79);

        Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd().Reason);

        Assert.IsFalse(world.Service.LookedAt.Any(at => at is > 9 and < 25));
        Assert.IsTrue(world.Service.LookedAt.Any(at => at is >= 25 and < 26));
    }

    /// <summary>
    /// With Dynamic or Fixed a look after a slow reading holds up the next one for too long, so it
    /// is not sent at all. Nothing is missing then, and the test goes on.
    /// </summary>
    [DataTestMethod]
    [DataRow(0.9)]
    [DataRow(0.95)]
    [DataRow(1.0)]
    public void SteadySlowReadingsWithDynamicOrFixedEndNothing(double seconds)
    {
        foreach (RuntimeStatusDto status in new[] { Answers.Dynamic, Answers.Fixed })
        {
            var world = new PretendWorld();
            world.Service.Status = status;
            world.Service.DoesOneThingAtATime = true;
            world.Service.SecondsToLook = 1.4;
            world.At(12, () => world.Service.ReadingTook = seconds);

            StressEnded end = world.RunToTheEnd(minutes: 2);

            Assert.AreEqual(StressEndReason.TimeOver, end.Reason, $"after {end.Ran}");
            Assert.IsTrue(world.Service.LookedAt.Count >= 2);
            Assert.IsFalse(world.Service.LookedAt.Any(at => at > 14));
            AssertNeverInterrupted(world);
        }
    }

    [TestMethod]
    public void InFirmwareALookIsPutOffForThirtySecondsAtMost()
    {
        var world = new PretendWorld();
        world.Service.Status = Answers.Firmware;
        world.Service.ReadingTook = 0.9;

        Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd(minutes: 2).Reason);

        AssertLooksAreApart(world, atLeast: 35, atMost: 36);
        Assert.IsTrue(world.Service.LookedAt.Count >= 4);
    }

    [TestMethod]
    public void ThreeLooksInARowWithoutAnAnswerEndTheTest()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            var world = new PretendWorld();
            world.Service.Status = status;
            world.At(20, () => world.Service.Performance = null);

            StressEnded end = world.RunToTheEnd();

            Assert.AreEqual(StressEndReason.NoContact, end.Reason);
            Assert.AreEqual("The performance mode could not be read.", end.Detail);
            Assert.AreEqual(3, world.Service.LookedAt.Count(at => at >= 20));
            AssertLooksAreApart(world, atLeast: 5, atMost: 6);
            Assert.AreEqual(world.Service.LookedAt[^1] + 0.05, world.Cpu.StoppedAt!.Value, 0.001);
            AssertNeverInterrupted(world);
        }
    }

    [TestMethod]
    public void TwoFailedLooksAndAGoodOneEndNothing()
    {
        var world = new PretendWorld();
        world.At(21, () => world.Service.Performance = null);
        world.At(31, () => world.Service.Performance = Answers.BalancedMode);
        world.At(38, () => world.Service.Performance = null);
        world.At(48, () => world.Service.Performance = Answers.BalancedMode);

        Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd().Reason);
        AssertNeverInterrupted(world);
    }

    /// <summary>E10 to E13, and the owner's other words.</summary>
    [TestMethod]
    public void WhatWindowsAndTheOwnerSayCountsWithTheNextLook()
    {
        AssertMachine(StressEndReason.OnBattery, new MachineSignals(OnBattery: true));
        AssertMachine(StressEndReason.Sleep, new MachineSignals(Sleeps: true));
        AssertMachine(StressEndReason.Locked, new MachineSignals(Locked: true));
        AssertMachine(StressEndReason.SignOut, new MachineSignals(SigningOut: true));
        AssertEnds(
            StressEndReason.BadOrder,
            world => world.Owner.Signals =
                world.Owner.Signals with { SentSomethingUnknown = true });
        AssertEnds(
            StressEndReason.OwnerSilent,
            world => world.Owner.Signals = world.Owner.Signals with { IsGone = true });

        static void AssertMachine(StressEndReason expected, MachineSignals signals) =>
            AssertEnds(expected, world => world.Machine.Signals = signals);
    }

    /// <summary>E7. The question that never returns.</summary>
    [TestMethod]
    public void WhenAQuestionNeverReturnsTheLoadStopsAfterTwoSeconds()
    {
        var world = new PretendWorld();
        world.At(20, () => world.Service.IsSilent = true);

        Assert.AreEqual(StressEndReason.NoContact, world.RunToTheEnd().Reason);
        Assert.AreEqual(world.Service.LastNewReadingAt + 2, world.Cpu.StoppedAt!.Value, 0.001);
        Assert.IsTrue(world.Cpu.StoppedAt <= world.Service.LastAnswerAt + 2);
    }

    /// <summary>Here the readings may be older, so the silence itself counts.</summary>
    [TestMethod]
    public void InFirmwareTheSilenceItselfEndsTheTestAfterTwoSeconds()
    {
        var world = new PretendWorld();
        world.Service.Status = Answers.Firmware;
        world.Service.SecondsBetweenReadings = 2;
        world.At(20, () => world.Service.IsSilent = true);

        Assert.AreEqual(StressEndReason.NoContact, world.RunToTheEnd().Reason);
        Assert.AreEqual(world.Service.LastAnswerAt + 2, world.Cpu.StoppedAt!.Value, 0.001);
    }

    [TestMethod]
    public void AServiceThatOnlyFailsIsNoContactAndSaysWhy()
    {
        var world = new PretendWorld();
        world.At(20, () => world.Service.Fails = "The pipe is broken.");

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.NoContact, end.Reason);
        Assert.AreEqual("The pipe is broken.", end.Detail);
        Assert.IsTrue(world.Cpu.StoppedAt <= world.Service.LastAnswerAt + 2.001);
    }

    /// <summary>One failed question is no trouble when the next is answered.</summary>
    [TestMethod]
    public void AShortFailureChangesNothing()
    {
        var world = new PretendWorld();
        world.At(20, () => world.Service.Fails = "Busy.");
        world.At(21, () => world.Service.Fails = null);

        Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd().Reason);
        AssertNeverInterrupted(world);
    }

    /// <summary>E8, with Dynamic and in Firmware.</summary>
    [TestMethod]
    public void WhenTheReadingsStopTheTestEndsAfterTwoSecondsAndInFirmwareAfterFour()
    {
        AssertEndsAfter(2, Answers.Dynamic, 0.5);
        AssertEndsAfter(2, Answers.Fixed, 0.5);
        AssertEndsAfter(4, Answers.Firmware, 2);

        static void AssertEndsAfter(double seconds, RuntimeStatusDto status, double between)
        {
            var world = new PretendWorld();
            world.Service.Status = status;
            world.Service.SecondsBetweenReadings = between;
            world.At(20, () => world.Service.SecondsBetweenReadings = 1000);

            Assert.AreEqual(StressEndReason.NoReadings, world.RunToTheEnd().Reason);
            Assert.AreEqual(
                world.Service.LastNewReadingAt + seconds,
                world.Cpu.StoppedAt!.Value,
                0.001);
        }
    }

    /// <summary>
    /// The permission follows the guard's own beat and not the answers. Otherwise a slow reading
    /// would switch the load off and on.
    /// </summary>
    [TestMethod]
    public void SlowAnswersDoNotInterruptTheLoad()
    {
        foreach (double seconds in new[] { 0.9, 1.0, 1.5, 1.9 })
        {
            var world = new PretendWorld();
            world.Service.SecondsToAnswer = seconds;

            Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd().Reason, $"{seconds} s");
            AssertNeverInterrupted(world);
        }
    }

    [TestMethod]
    public void ReadingsTwoSecondsApartInFirmwareDoNotInterruptTheLoad()
    {
        var world = new PretendWorld();
        world.Service.Status = Answers.Firmware;
        world.Service.SecondsBetweenReadings = 2;
        world.Service.SecondsToAnswer = 0.4;

        Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd(minutes: 2).Reason);
        AssertNeverInterrupted(world);
    }

    /// <summary>E17. Nothing but the clock moves while the guard hangs.</summary>
    [TestMethod]
    public void WhenTheGuardHangsTheLoadIsAtNothingAfterOneSecond()
    {
        var world = new PretendWorld();
        world.HangAt(20, 1);

        Assert.AreEqual(StressEndReason.GuardLate, world.RunToTheEnd().Reason);
        Assert.IsTrue(StrengthAt(world, 20.95) > 0);
        Assert.AreEqual(0, StrengthAt(world, 21));
        Assert.AreEqual(21, world.Cpu.StoppedAt!.Value, 0.001);
    }

    [TestMethod]
    public void AGuardThatIsLateByLessThanASecondGoesOn()
    {
        var world = new PretendWorld();
        world.HangAt(20, 0.95);

        Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd().Reason);
        AssertNeverInterrupted(world);
    }

    /// <summary>
    /// What was judged before the guard hung is old by then, so it allows nothing any more.
    /// </summary>
    [DataTestMethod]
    [DataRow(1, StressEndReason.GuardLate)]
    [DataRow(3, StressEndReason.Sleep)]
    public void AfterAHangInsideALookThereIsNoLoadAgain(double seconds, StressEndReason expected)
    {
        var world = new PretendWorld();
        world.HangInALookAt(20, seconds);

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(expected, end.Reason);
        Assert.AreEqual(20 + seconds, world.Cpu.StoppedAt!.Value, 0.001);
        Assert.IsTrue(StrengthAt(world, 20.9) > 0);
        Assert.IsTrue(world.History.Where(item => item.At >= 21).All(item => item.Cpu == 0));
    }

    /// <summary>The look found it before anybody noticed how long the look had taken.</summary>
    [DataTestMethod]
    [DataRow(1)]
    [DataRow(3)]
    public void WhatALookFoundStaysTheReasonAfterAHangInsideIt(double seconds)
    {
        var world = new PretendWorld();
        world.HangInALookAt(20, seconds);
        world.At(20.5, () => world.Machine.Signals = new MachineSignals(OnBattery: true));

        Assert.AreEqual(StressEndReason.OnBattery, world.RunToTheEnd().Reason);
        Assert.AreEqual(20 + seconds, world.Cpu.StoppedAt!.Value, 0.001);
        Assert.IsTrue(world.History.Where(item => item.At >= 21).All(item => item.Cpu == 0));
    }

    [TestMethod]
    public void AShortHangInsideALookInterruptsNothing()
    {
        var world = new PretendWorld();
        world.HangInALookAt(20, 0.9);

        Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd().Reason);
        AssertNeverInterrupted(world);
    }

    /// <summary>E11, without a notice from Windows.</summary>
    [TestMethod]
    public void ALongerStandstillIsASleepAndTheTestDoesNotGoOnAfterIt()
    {
        var world = new PretendWorld();
        world.HangAt(20, 300);

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.Sleep, end.Reason);
        Assert.AreEqual(0, StrengthAt(world, 21));
        Assert.IsTrue(world.History.Where(item => item.At >= 21).All(item => item.Cpu == 0));
    }

    /// <summary>E15.</summary>
    [TestMethod]
    public void AnOwnerWithoutASignOfLifeForThreeSecondsEndsTheTest()
    {
        var world = new PretendWorld();
        world.At(20, () => world.Owner.Beats = false);

        Assert.AreEqual(StressEndReason.OwnerSilent, world.RunToTheEnd().Reason);
        Assert.AreEqual(world.Owner.LastBeatAt + 3, world.Cpu.StoppedAt!.Value, 0.001);
    }

    /// <summary>E18, after the deadline and after the permission ran out.</summary>
    [TestMethod]
    public void ALoadThatDoesNotEndByItselfEndsItsProcess()
    {
        var world = new PretendWorld();
        world.Cpu.DoesNotStop = true;

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.LoadStuck, end.Reason);
        Assert.IsFalse(end.LoadGone);
        Assert.AreEqual("After TimeOver.", end.Detail);
        Assert.AreEqual(TimeSpan.FromSeconds(1), world.Cpu.WaitedAtMost);
        CollectionAssert.AreEqual(new[] { end }, world.Process.Ends);

        var late = new PretendWorld();
        late.Cpu.DoesNotStop = true;
        late.HangAt(20, 1);
        Assert.AreEqual(StressEndReason.LoadStuck, late.RunToTheEnd().Reason);
        Assert.AreEqual(1, late.Process.Ends.Count);
    }

    /// <summary>The process ends as well, and the first reason stays.</summary>
    [TestMethod]
    public void ALoadThatDoesNotStopAfterAnotherReasonLeavesThatReason()
    {
        AssertStays(StressEndReason.StoppedByUser, world =>
            world.Owner.Signals = world.Owner.Signals with { Stop = StressStopRequest.User });
        AssertStays(StressEndReason.CpuHeat, world => world.Service.CpuCelsius = 93);
        AssertStays(StressEndReason.Sleep, world => world.HangAt(20.05, 3));
        AssertStays(StressEndReason.LoadFault, world => world.Cpu.Fault = "A wrong result.");

        static void AssertStays(StressEndReason expected, Action<PretendWorld> change)
        {
            var world = new PretendWorld();
            world.Cpu.DoesNotStop = true;
            world.At(20, () => change(world));

            StressEnded end = world.RunToTheEnd();

            Assert.AreEqual(expected, end.Reason);
            Assert.IsFalse(end.LoadGone);
            Assert.AreEqual(TimeSpan.FromSeconds(1), world.Cpu.WaitedAtMost);
            CollectionAssert.AreEqual(new[] { end }, world.Process.Ends);
        }
    }

    [TestMethod]
    public void ALoadThatStopsDoesNotEndItsProcess()
    {
        var world = new PretendWorld();
        _ = world.RunToTheEnd();
        Assert.AreEqual(0, world.Process.Ends.Count);
    }

    [TestMethod]
    public void WithLoadOnBothOneThatDoesNotStopIsEnough()
    {
        var world = new PretendWorld();
        world.Gpu.DoesNotStop = true;

        StressEnded end = world.RunToTheEnd(StressLoadKind.Both);

        Assert.AreEqual(StressEndReason.LoadStuck, end.Reason);
        Assert.IsNotNull(world.Cpu.StoppedAt);
        Assert.IsNotNull(world.Gpu.StoppedAt);
        Assert.AreEqual(1, world.Process.Ends.Count);
    }

    [TestMethod]
    public void AFaultOfTheLoadEndsTheTest()
    {
        var world = new PretendWorld();
        world.At(20, () => world.Cpu.Fault = "A wrong result.");

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.LoadFault, end.Reason);
        Assert.AreEqual("A wrong result.", end.Detail);
        Assert.AreEqual(20, world.Cpu.StoppedAt!.Value, 0.051);
    }

    [TestMethod]
    public void ALoadThatCannotStartEndsTheTest()
    {
        var world = new PretendWorld();
        world.Cpu.CannotStart = true;

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.LoadFault, end.Reason);
        Assert.AreEqual("It cannot start.", end.Detail);
    }

    [TestMethod]
    public void ALoadThatDoesNothingEndsTheTestAfterSixSeconds()
    {
        var world = new PretendWorld();
        world.Cpu.DoesNothing = true;

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.LoadFault, end.Reason);
        double first = world.History.First(item => item.Cpu > 0).At;
        Assert.AreEqual(first + 6, world.Cpu.StoppedAt!.Value, 0.101);
    }

    [TestMethod]
    public void WithALimitTheLoadNeverGetsStronger()
    {
        var world = new PretendWorld();

        StressEnded end = world.RunToTheEnd(StressLoadKind.Both, minutes: 2, strength: 30);

        Assert.AreEqual(30, end.HighestStrength);
        Assert.AreEqual(30, world.History.Max(item => item.Cpu));
        Assert.AreEqual(30, world.History.Max(item => item.Gpu));
    }

    [TestMethod]
    public void OnlyInFirmwareTheServiceIsAskedForTheGraphicsLimitsAndOnlyOnce()
    {
        Assert.AreEqual(0, QuestionsAboutLimits(Answers.Dynamic));
        Assert.AreEqual(0, QuestionsAboutLimits(Answers.Fixed));
        Assert.AreEqual(1, QuestionsAboutLimits(Answers.Firmware));

        static int QuestionsAboutLimits(RuntimeStatusDto status)
        {
            var world = new PretendWorld();
            world.Service.Status = status;
            _ = world.RunToTheEnd(StressLoadKind.Gpu);
            return world.Service.QuestionsAboutLimits;
        }
    }

    /// <summary>With an answer, with one that says nothing, and with none at all.</summary>
    [TestMethod]
    public void WithoutThoseLimitsTheLowestCount()
    {
        Assert.AreEqual(87d, StopsAt(world => { }));
        Assert.AreEqual(75d, StopsAt(world => world.Service.GpuLimitsWhenAsked = null));
        Assert.AreEqual(75d, StopsAt(world => world.Service.AnswersAboutLimits = false));

        static double? StopsAt(Action<PretendWorld> change)
        {
            var world = new PretendWorld();
            world.Service.Status = Answers.Firmware;
            change(world);
            world.At(20, () => world.Service.GpuCelsius = 90);
            return world.RunToTheEnd(StressLoadKind.Gpu).LimitCelsius;
        }
    }

    /// <summary>
    /// The first question for the limits was given up. After a change through BladeControl they are
    /// asked for again, and that answer counts.
    /// </summary>
    [TestMethod]
    public void AfterAQuestionThatWasGivenUpTheNextOneIsHeard()
    {
        var world = new PretendWorld();
        world.Service.Status = Answers.Firmware;
        world.Service.AnswersAboutLimits = false;
        world.Service.SecondsToLook = 1;
        world.At(2, () =>
        {
            world.Service.AnswersAboutLimits = true;
            world.Service.Status = Answers.Firmware with
            {
                PerformanceApplyCount = Answers.Firmware.PerformanceApplyCount + 1
            };
        });
        world.At(20, () => world.Service.GpuCelsius = 90);

        StressEnded end = world.RunToTheEnd(StressLoadKind.Gpu);

        Assert.AreEqual(2, world.Service.QuestionsAboutLimits);
        Assert.AreEqual(StressEndReason.GpuHeat, end.Reason);
        Assert.AreEqual(87d, end.LimitCelsius);
    }

    [TestMethod]
    public void TheOwnerHearsEveryChangeAndAtLeastOnceASecond()
    {
        var world = new PretendWorld();

        _ = world.RunToTheEnd();

        List<StressState> heard = world.Owner.Heard;
        List<double> at = world.Owner.HeardAt;
        Assert.AreEqual(StressPhase.Climbing, heard[0].Phase);
        Assert.AreEqual(StressPhase.Stopping, heard[^1].Phase);
        Assert.AreEqual(0, heard[^1].Strength);
        Assert.IsTrue(heard.Any(state => state.Phase == StressPhase.Holding));
        for (int index = 1; index < at.Count; index++)
        {
            Assert.IsTrue(at[index] - at[index - 1] <= 1.051, $"silent from {at[index - 1]} s");
        }

        // Rounded up: the first word comes shortly after the order.
        Assert.AreEqual(60, heard[0].SecondsLeft);
        Assert.AreEqual(0, heard[^1].SecondsLeft);
        Assert.IsTrue(heard.All(state => state.GpuStrength is null && state.WantedStrength == 100));
        CollectionAssert.AreEqual(
            new[] { 0, 10, 20, 30, 40, 50, 55, 60, 65, 70, 75, 80, 85, 90, 95, 100, 0 },
            heard.Select(state => state.Strength)
                .Aggregate(new List<int>(), (list, strength) =>
                {
                    if (list.Count == 0 || list[^1] != strength)
                    {
                        list.Add(strength);
                    }

                    return list;
                }));
    }

    /// <summary>A dry run goes through everything, with a load that makes none.</summary>
    [TestMethod]
    public void ThePretendLoadKeepsThePromisesOfALoad()
    {
        var clock = new ManualClock();
        using var load = new PretendLoad(clock);
        Assert.IsNull(load.WhyNotPossible());
        Assert.IsTrue(load.WaitUntilGone(TimeSpan.Zero));
        Assert.AreEqual(new StressLoadReport(null, 0, null), load.Report);

        load.Start(TimeSpan.FromMinutes(1));
        Assert.IsFalse(load.WaitUntilGone(TimeSpan.Zero));
        load.Allow(40);
        Assert.AreEqual(40, load.Strength);
        Assert.AreEqual(new StressLoadReport(TimeSpan.Zero, 1, null), load.Report);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(0, load.Strength);
        Assert.AreEqual(new StressLoadReport(TimeSpan.FromSeconds(1), 1, null), load.Report);

        load.RequestStop();
        Assert.IsTrue(load.WaitUntilGone(TimeSpan.Zero));
    }

    private static void AssertEnds(
        StressEndReason expected,
        Action<PretendWorld> change,
        double newReadingWithin = 0,
        RuntimeStatusDto? status = null)
    {
        var world = new PretendWorld();
        world.Service.Status = status ?? Answers.Dynamic;
        world.At(20, () => change(world));

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(expected, end.Reason);
        Assert.IsTrue(world.Cpu.StoppedAt >= 20, $"{expected}: {world.Cpu.StoppedAt} s");
        Assert.IsTrue(
            world.Cpu.StoppedAt <= 20 + newReadingWithin + SeenWithin,
            $"{expected}: {world.Cpu.StoppedAt} s");
    }

    private static int StrengthAt(PretendWorld world, double seconds) =>
        world.History.Last(item => item.At <= seconds + 0.001).Cpu;

    private static void AssertLooksAreApart(PretendWorld world, double atLeast, double atMost)
    {
        List<double> at = world.Service.LookedAt;
        Assert.IsTrue(at.Count > 2);
        for (int index = 1; index < at.Count; index++)
        {
            double apart = at[index] - at[index - 1];
            Assert.IsTrue(
                apart >= atLeast - 0.001 && apart <= atMost + 0.001,
                $"{apart} s after {at[index - 1]} s");
        }
    }

    /// <summary>From its first step to its end the load was never without a strength.</summary>
    private static void AssertNeverInterrupted(PretendWorld world)
    {
        double first = world.History.First(item => item.Cpu > 0).At;
        (double At, int Cpu, int Gpu, int Readings) gap = world.History.FirstOrDefault(
            item => item.At >= first && item.At < 59.9 && item.Cpu == 0);
        Assert.AreEqual(0d, gap.At, $"interrupted at {gap.At} s");
    }
}
