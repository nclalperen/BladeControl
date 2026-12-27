using BladeControl.Stress.Cpu;

namespace BladeControl.Stress.Tests.Cpu;

/// <summary>Strength as short work and pauses, shifted from thread to thread.</summary>
[TestClass]
public sealed class CpuRoundsTests
{
    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(1);

    [TestMethod]
    public void NothingIsAlwaysPauseAndFullIsAlwaysWork()
    {
        for (int milliseconds = 0; milliseconds < 80; milliseconds++)
        {
            TimeSpan now = TimeSpan.FromMilliseconds(milliseconds);
            Assert.AreEqual(CpuRounds.Length, CpuRounds.PauseAt(now, TimeSpan.Zero, 0));
            Assert.AreEqual(TimeSpan.Zero, CpuRounds.PauseAt(now, TimeSpan.Zero, 100));
        }
    }

    [TestMethod]
    public void AQuarterWorksTenMillisecondsAndPausesThirty()
    {
        TimeSpan worked = TimeSpan.FromMilliseconds(10);

        Assert.AreEqual(TimeSpan.Zero, CpuRounds.PauseAt(TimeSpan.Zero, TimeSpan.Zero, 25));
        Assert.AreEqual(TimeSpan.Zero, CpuRounds.PauseAt(worked - OneTick, TimeSpan.Zero, 25));
        Assert.AreEqual(
            TimeSpan.FromMilliseconds(30), CpuRounds.PauseAt(worked, TimeSpan.Zero, 25));
        Assert.AreEqual(
            OneTick, CpuRounds.PauseAt(CpuRounds.Length - OneTick, TimeSpan.Zero, 25));
        Assert.AreEqual(TimeSpan.Zero, CpuRounds.PauseAt(CpuRounds.Length, TimeSpan.Zero, 25));
    }

    [TestMethod]
    public void AShiftMovesTheWholeRound() =>
        Assert.AreEqual(
            CpuRounds.PauseAt(TimeSpan.FromMilliseconds(17), TimeSpan.Zero, 30),
            CpuRounds.PauseAt(TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(12), 30));

    [TestMethod]
    public void AtEveryMomentTheSameShareOfEachKindOfCoreWorks()
    {
        IReadOnlyList<CpuPlace>? places = CpuPlaces.Choose(InventedCores.Laptop());
        Assert.IsNotNull(places);
        CpuPlace[] fast = [.. places.Take(8)];
        CpuPlace[] efficient = [.. places.Skip(8)];

        for (int strength = 0; strength <= 100; strength++)
        {
            for (int tenths = 0; tenths < 400; tenths++)
            {
                TimeSpan now = TimeSpan.FromMilliseconds(tenths / 10.0);
                AssertShare(fast, now, strength);
                AssertShare(efficient, now, strength);
            }
        }
    }

    private static void AssertShare(CpuPlace[] places, TimeSpan now, int strength)
    {
        int working = places.Count(
            place => CpuRounds.PauseAt(now, place.Shift, strength) == TimeSpan.Zero);
        double wanted = places.Length * strength / 100.0;
        if (Math.Abs(working - wanted) >= 1)
        {
            Assert.Fail($"{working} of {places.Length} work at strength {strength}, {now}.");
        }
    }
}
