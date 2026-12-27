using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>
/// Whole tests on laptops that get warm. The numbers of these laptops are invented. What counts is
/// that the load settles or stops before 95 °C on all of them.
/// </summary>
[TestClass]
public sealed class SimulatedLaptopTests
{
    /// <summary>The most a step may cost, all of it at once.</summary>
    [DataTestMethod]
    [DataRow(40)]
    [DataRow(43)]
    [DataRow(44.9)]
    [DataRow(48)]
    [DataRow(60)]
    [DataRow(79.9)]
    public void WithFiveDegreesAStepTheProcessorStaysBelowNinetyFive(double coldCelsius)
    {
        var world = new PretendWorld();
        world.Service.CpuCelsius = coldCelsius;
        double highest = 0;
        world.Physics = _ =>
        {
            world.Service.CpuCelsius = coldCelsius + (5 * StepsIn(world.Cpu.Strength));
            highest = Math.Max(highest, world.Service.CpuCelsius.Value);
        };

        StressEnded end = world.RunToTheEnd(minutes: 5);

        Print(world, highest);
        Assert.IsTrue(highest < 95, $"{highest:0.0} °C");
        Assert.AreEqual(StressEndReason.TimeOver, end.Reason);
        AssertNeverUpRightAfterEasing(world);
    }

    /// <summary>
    /// The fans gain 40 RPM a second and start at 2,000. The chip itself is warm within a second,
    /// the metal around it within a minute or two, so the heat of a step comes long after it.
    /// </summary>
    /// <param name="metal">How much warmer the metal gets at full load and full fans.</param>
    /// <param name="chip">How much warmer than the metal the chip is at full load.</param>
    [DataTestMethod]
    [DataRow(20, 25)]
    [DataRow(30, 25)]
    [DataRow(45, 25)]
    [DataRow(60, 20)]
    [DataRow(30, 45)]
    [DataRow(40, 60)]
    public void WithFansThatFollowSlowlyTheLoadSettlesBelowNinetyFive(double metal, double chip)
    {
        var world = new PretendWorld();
        var laptop = new SlowLaptop(metal, chip);
        world.Physics = seconds =>
            world.Service.CpuCelsius = laptop.Pass(seconds, world.Cpu.Strength);

        StressEnded end = world.RunToTheEnd(minutes: 10);

        Print(world, laptop.Highest);
        Assert.IsTrue(laptop.Highest < 95, $"{laptop.Highest:0.0} °C");
        Assert.AreEqual(StressEndReason.TimeOver, end.Reason);
        Assert.IsTrue(end.HighestStrength >= 40, $"It only reached {end.HighestStrength} %.");
        AssertNeverUpRightAfterEasing(world);

        // Settled: over the last two minutes the load moves by two steps down at most.
        int[] last = world.History
            .Where(item => item.At is > 480 and < 599)
            .Select(item => item.Cpu)
            .ToArray();
        Assert.IsTrue(last.Max() - last.Min() <= 2 * LoadClimb.StepDown, $"{last.Min()} to {last.Max()} %");
    }

    /// <summary>In Firmware the readings come every two seconds and the laptop drives the fans.</summary>
    [DataTestMethod]
    [DataRow(30, 25)]
    [DataRow(45, 25)]
    [DataRow(40, 45)]
    public void WithRareReadingsInFirmwareItStaysBelowNinetyFiveToo(double metal, double chip)
    {
        var world = new PretendWorld();
        world.Service.Status = Answers.Firmware;
        world.Service.SecondsBetweenReadings = 2;
        var laptop = new SlowLaptop(metal, chip);
        world.Physics = seconds =>
            world.Service.CpuCelsius = laptop.Pass(seconds, world.Cpu.Strength);

        _ = world.RunToTheEnd(minutes: 10);

        Print(world, laptop.Highest);
        Assert.IsTrue(laptop.Highest < 95, $"{laptop.Highest:0.0} °C");
        AssertNeverUpRightAfterEasing(world);
    }

    /// <summary>
    /// A laptop whose heat goes on although the load is gone: the test ends, whoever makes it.
    /// </summary>
    [TestMethod]
    public void HeatThatDoesNotComeFromTheLoadEndsTheTest()
    {
        var world = new PretendWorld();
        world.Physics = seconds => world.Service.CpuCelsius += 0.5 * seconds;

        StressEnded end = world.RunToTheEnd(minutes: 5);

        Assert.AreEqual(StressEndReason.CpuHeat, end.Reason);
        Assert.IsTrue(world.Service.CpuCelsius < 95);
        Assert.AreEqual(93d, end.LimitCelsius);
        Assert.AreEqual(0, world.History[^1].Cpu);
    }

    private static double StepsIn(int strength) =>
        strength <= 50 ? strength / 10.0 : 5 + ((strength - 50) / 5.0);

    /// <summary>The first step up comes with the third reading after the last step down.</summary>
    private static void AssertNeverUpRightAfterEasing(PretendWorld world)
    {
        int? easedWith = null;
        for (int index = 1; index < world.History.Count; index++)
        {
            (double at, int now, _, int readings) = world.History[index];
            int before = world.History[index - 1].Cpu;
            if (now < before)
            {
                easedWith = readings;
            }
            else if (now > before)
            {
                Assert.IsTrue(
                    easedWith is null || readings - easedWith >= LoadClimb.CalmReadingsPerStep,
                    $"up again at {at:0.00} s");
                easedWith = null;
            }
        }
    }

    /// <summary>One line every five seconds, for whoever reads the test's result.</summary>
    private static void Print(PretendWorld world, double highest)
    {
        Console.WriteLine(FormattableString.Invariant($"highest {highest:0.0} °C"));
        Console.WriteLine(string.Join(
            ' ',
            world.History.Where((_, index) => index % 100 == 0).Select(item => item.Cpu)));
    }

    /// <summary>A chip, the metal around it, and fans that follow Dynamic's target slowly.</summary>
    private sealed class SlowLaptop(double metalAtFullLoad, double chipAtFullLoad)
    {
        private const double Room = 30;
        private const double SlowestFans = 2000;
        private const double FullFans = 5000;
        private const double FansGainASecond = 40;
        private const double SecondsOfTheChip = 0.5;
        private const double SecondsOfTheMetal = 40;

        private double _metal = 45;
        private double _chip = 48;
        private double _fans = SlowestFans;

        internal double Highest { get; private set; }

        internal double Pass(double seconds, int strength)
        {
            // Never quite idle, as no laptop is.
            double load = Math.Max(0.05, strength / 100.0);
            double target = Math.Clamp(
                SlowestFans + ((_chip - 50) / (88 - 50) * (FullFans - SlowestFans)),
                SlowestFans,
                FullFans);
            double change = FansGainASecond * seconds;
            _fans = Math.Clamp(target, _fans - change, _fans + change);

            // Slower fans carry less heat away: the metal gets warmer, and later.
            double less = Math.Pow(FullFans / _fans, 0.8);
            double metalGoesTo = Room + (metalAtFullLoad * less * load);
            _metal += (metalGoesTo - _metal) * seconds / (SecondsOfTheMetal * less);
            _chip += (_metal + (chipAtFullLoad * load) - _chip) * seconds / SecondsOfTheChip;
            Highest = Math.Max(Highest, _chip);
            return _chip;
        }
    }
}
