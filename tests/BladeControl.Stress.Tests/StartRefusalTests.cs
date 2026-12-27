using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>Every reason not to start, at its number and one step below it.</summary>
[TestClass]
public sealed class StartRefusalTests
{
    [TestMethod]
    public void WithNothingAgainstItTheTestStartsAfterTwoReadings()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            var world = new PretendWorld();
            world.Service.Status = status;

            StressEnded end = world.RunToTheEnd();

            Assert.AreEqual(StressEndReason.TimeOver, end.Reason);
            Assert.AreEqual(
                2,
                world.History.Last(item => item.At <= world.Cpu.StartedAt + 0.001).Readings);
        }
    }

    /// <summary>R1.</summary>
    [TestMethod]
    public void WithoutAnAnswerForTwoSecondsTheServiceIsMissing()
    {
        var silent = new PretendWorld();
        silent.Service.IsSilent = true;
        AssertRefused(StressRefusal.ServiceMissing, silent);

        var failing = new PretendWorld();
        failing.Service.Fails = "No such pipe.";
        Assert.AreEqual("No such pipe.", AssertRefused(StressRefusal.ServiceMissing, failing).Detail);

        var late = new PretendWorld();
        late.Service.SecondsToAnswer = 1.95;
        Assert.IsNull(late.Run().Refused);

        var tooLate = new PretendWorld();
        tooLate.Service.SecondsToAnswer = 2.05;
        AssertRefused(StressRefusal.ServiceMissing, tooLate);
    }

    /// <summary>R2 to R5.</summary>
    [TestMethod]
    public void AServiceThatIsTooOldOrNotAtRestIsAReason()
    {
        AssertRefused(StressRefusal.ServiceTooOld, Answers.Dynamic with { CpuLimits = null });
        AssertRefused(StressRefusal.ServiceTooOld, Answers.Firmware with { FixedProtection = null });
        AssertRefused(StressRefusal.ServiceTooOld, Answers.Status("SomethingNew"));
        AssertRefused(StressRefusal.Emergency, Answers.Status("EmergencyHandoff"));
        AssertRefused(StressRefusal.Fault, Answers.Status("Faulted"));
        AssertRefused(StressRefusal.Busy, Answers.Status("Starting"));
        AssertRefused(StressRefusal.Busy, Answers.Status("Stopping"));
        AssertRefused(
            StressRefusal.FixedUnwatched,
            Answers.Firmware with { StopWouldHandOver = true });
    }

    /// <summary>R6.</summary>
    [TestMethod]
    public void WithoutTwoReadingsInEightSecondsThereAreNone()
    {
        AssertNoReadings(world => world.Service.CpuCelsius = null);
        AssertNoReadings(world => world.Service.GpuCelsius = null);
        AssertNoReadings(world => world.Service.GpuCelsius = 0);
        AssertNoReadings(world => world.Service.SecondsBetweenReadings = 8.05);

        var slow = new PretendWorld();
        slow.Service.SecondsBetweenReadings = 7.7;
        Assert.IsNull(slow.Run().Refused);

        static void AssertNoReadings(Action<PretendWorld> spoil)
        {
            var world = new PretendWorld();
            spoil(world);
            _ = AssertRefused(StressRefusal.NoReadings, world);
            Assert.AreEqual(8, world.History[^1].At, 0.001);
        }
    }

    [TestMethod]
    public void WithoutThePerformanceModeItDoesNotStart()
    {
        var world = new PretendWorld();
        world.Service.Performance = null;
        AssertRefused(StressRefusal.ServiceMissing, world);
    }

    /// <summary>R7.</summary>
    [TestMethod]
    public void AWarmLaptopIsAReason()
    {
        AssertStartsBelow(80, StressRefusal.CpuTooWarm, Answers.Dynamic);
        AssertStartsBelow(80, StressRefusal.CpuTooWarm, Answers.Firmware);
        AssertStartsBelow(70, StressRefusal.GpuTooWarm, Answers.Dynamic);
        AssertStartsBelow(70, StressRefusal.GpuTooWarm, Answers.Fixed);
        AssertStartsBelow(
            70,
            StressRefusal.GpuTooWarm,
            Answers.Dynamic with { GpuLimits = Answers.Silent });
        AssertStartsBelow(
            67,
            StressRefusal.GpuTooWarm,
            Answers.Fixed with { GpuLimits = Answers.SilentInFixed });

        static void AssertStartsBelow(
            double celsius,
            StressRefusal reason,
            RuntimeStatusDto status)
        {
            Assert.IsNull(At(celsius - 0.1).Run().Refused, $"below {celsius}");
            StressRefused refused = AssertRefused(reason, At(celsius));
            Assert.AreEqual(celsius, refused.Celsius);
            Assert.AreEqual(celsius, refused.BelowCelsius);

            PretendWorld At(double temperature)
            {
                var world = new PretendWorld();
                world.Service.Status = status;
                if (reason == StressRefusal.CpuTooWarm)
                {
                    world.Service.CpuCelsius = temperature;
                }
                else
                {
                    world.Service.GpuCelsius = temperature;
                }

                return world;
            }
        }
    }

    [TestMethod]
    public void TheGuardsOwnThermometerCountsBeforeTheStartToo()
    {
        var world = new PretendWorld();
        world.Thermometer.Celsius = 70;
        Assert.AreEqual(70d, AssertRefused(StressRefusal.GpuTooWarm, world).Celsius);

        var broken = new PretendWorld();
        broken.Thermometer.Celsius = double.NaN;
        broken.Service.GpuCelsius = 70;
        Assert.AreEqual(70d, AssertRefused(StressRefusal.GpuTooWarm, broken).Celsius);
    }

    [TestMethod]
    public void ATooWarmChipIsNamedWithItsReadingAndTheNumberItMustBeBelow()
    {
        var world = new PretendWorld();
        world.Service.CpuCelsius = 84.5;

        Assert.AreEqual(
            new StressRefused(StressRefusal.CpuTooWarm, null, 84.5, 80),
            AssertRefused(StressRefusal.CpuTooWarm, world));
    }

    /// <summary>R8, and what else Windows says.</summary>
    [TestMethod]
    public void WindowsSignalsAreAReason()
    {
        AssertMachine(StressRefusal.OnBattery, new MachineSignals(OnBattery: true));
        AssertMachine(StressRefusal.Sleep, new MachineSignals(Sleeps: true));
        AssertMachine(StressRefusal.Locked, new MachineSignals(Locked: true));

        // The same while the service is still being asked.
        var world = new PretendWorld();
        world.At(0.3, () => world.Machine.Signals = new MachineSignals(OnBattery: true));
        AssertRefused(StressRefusal.OnBattery, world);

        var asleep = new PretendWorld();
        asleep.HangAt(0.3, 2.05);
        AssertRefused(StressRefusal.Sleep, asleep);

        static void AssertMachine(StressRefusal expected, MachineSignals signals)
        {
            var world = new PretendWorld();
            world.Machine.Signals = signals;
            _ = AssertRefused(expected, world);
            Assert.AreEqual(0, world.Service.Questions);
        }
    }

    [TestMethod]
    public void WithoutWindowsRescueThereIsNoLoadOnTheGraphicsCard()
    {
        AssertRefusedFor(StressLoadKind.Gpu, StressRefusal.GraphicsRescueOff);
        AssertRefusedFor(StressLoadKind.Both, StressRefusal.GraphicsRescueOff);
        AssertRefusedFor(StressLoadKind.Cpu, null);

        static void AssertRefusedFor(StressLoadKind load, StressRefusal? expected)
        {
            var world = new PretendWorld();
            world.Machine.Signals = new MachineSignals(GraphicsRescueOff: true);
            Assert.AreEqual(expected, world.Run(load).Refused?.Reason);
        }
    }

    /// <summary>R9.</summary>
    [TestMethod]
    public void ASecondTestDoesNotStart()
    {
        var world = new PretendWorld();
        world.OneTest.IsTakenByAnother = true;
        AssertRefused(StressRefusal.AlreadyRunning, world);
    }

    /// <summary>R10.</summary>
    [TestMethod]
    public void ALoadThatIsNotPossibleHereSaysWhy()
    {
        var cpu = new PretendWorld();
        cpu.Cpu.WhyNot = "No AVX2.";
        Assert.AreEqual("No AVX2.", AssertRefused(StressRefusal.NoSuitableProcessor, cpu).Detail);

        var gpu = new PretendWorld();
        gpu.Gpu.WhyNot = "No card.";
        StressRefused? refused = gpu.Run(StressLoadKind.Both).Refused;
        Assert.AreEqual(
            new StressRefused(StressRefusal.NoSuitableGraphicsCard, "No card."),
            refused);
    }

    /// <summary>R12.</summary>
    [TestMethod]
    public void CpuBoostIsAReasonForLoadOnTheProcessor()
    {
        AssertRefusedFor(StressLoadKind.Cpu, "Custom", "Boost", StressRefusal.CpuBoost);
        AssertRefusedFor(StressLoadKind.Both, "Custom", "Boost", StressRefusal.CpuBoost);
        AssertRefusedFor(StressLoadKind.Gpu, "Custom", "Boost", null);
        AssertRefusedFor(StressLoadKind.Cpu, "Custom", "High", null);

        static void AssertRefusedFor(
            StressLoadKind load,
            string mode,
            string level,
            StressRefusal? expected)
        {
            var world = new PretendWorld();
            world.Service.Performance = new PerformanceInForce(mode, level, "High");
            Assert.AreEqual(expected, world.Run(load).Refused?.Reason);
        }
    }

    /// <summary>The mode was read just before somebody changed it through BladeControl.</summary>
    [TestMethod]
    public void AChangeToCpuBoostDuringTheCheckIsAReason()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            PretendWorld world = ChangedDuringTheCheck(
                status,
                new PerformanceInForce("Custom", "Boost", "High"));
            AssertRefused(StressRefusal.CpuBoost, world);
            Assert.AreEqual(2, world.Service.LookedAt.Count);
        }
    }

    [TestMethod]
    public void AfterAnotherChangeDuringTheCheckItBeginsAnewAndStarts()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            PretendWorld world = ChangedDuringTheCheck(
                status,
                new PerformanceInForce("Silent", "", ""));

            Assert.AreEqual(StressEndReason.TimeOver, world.RunToTheEnd().Reason);
            Assert.IsTrue(world.Service.LookedAt[1] < world.Cpu.StartedAt);

            // The limits of the graphics card belong to the mode.
            Assert.AreEqual(
                status == Answers.Firmware ? 2 : 0,
                world.Service.QuestionsAboutLimits);
        }
    }

    [TestMethod]
    public void AnOwnerThatStopsBeforeTheLoadEndsTheTestWithoutAny()
    {
        var world = new PretendWorld();
        world.Owner.Signals = new OwnerSignals(0, StressStopRequest.User);

        StressEnded end = world.RunToTheEnd();

        Assert.AreEqual(StressEndReason.StoppedByUser, end.Reason);
        Assert.IsTrue(end.LoadGone);
        Assert.AreEqual(0, end.HighestStrength);
        Assert.IsNull(world.Cpu.StartedAt);
        Assert.IsTrue(world.Cpu.IsDisposed);
    }

    [TestMethod]
    public void AnImpossibleOrderIsRefusedAtOnce()
    {
        AssertImpossible(TimeSpan.FromSeconds(59.9), 100);
        AssertImpossible(TimeSpan.FromSeconds(900.1), 100);
        AssertImpossible(TimeSpan.FromMinutes(5), 9);
        AssertImpossible(TimeSpan.FromMinutes(5), 101);
        _ = new StressRequest(StressLoadKind.Cpu, TimeSpan.FromMinutes(1), 10);
        _ = new StressRequest(StressLoadKind.Both, TimeSpan.FromMinutes(15), 100);

        static void AssertImpossible(TimeSpan duration, int strength) =>
            _ = Assert.ThrowsException<ArgumentOutOfRangeException>(
                () => new StressRequest(StressLoadKind.Cpu, duration, strength));
    }

    /// <summary>The first look has been answered by then, and the next status has not.</summary>
    private static PretendWorld ChangedDuringTheCheck(
        RuntimeStatusDto status,
        PerformanceInForce changedTo)
    {
        var world = new PretendWorld();
        world.Service.Status = status;
        world.At(0.2, () =>
        {
            Assert.AreEqual(1, world.Service.LookedAt.Count);
            Assert.AreEqual(1, world.Service.Questions);
            world.Service.Performance = changedTo;
            world.Service.Status = status with { PerformanceApplyCount = 4 };
        });
        return world;
    }

    private static void AssertRefused(StressRefusal expected, RuntimeStatusDto status)
    {
        var world = new PretendWorld();
        world.Service.Status = status;
        _ = AssertRefused(expected, world);
    }

    private static StressRefused AssertRefused(StressRefusal expected, PretendWorld world)
    {
        StressResult result = world.Run();
        Assert.AreEqual(expected, result.Refused?.Reason);
        Assert.IsNull(world.Cpu.StartedAt, "A refused test must not start the load.");
        Assert.IsTrue(world.History.All(item => item.Cpu == 0));
        return result.Refused!;
    }
}
