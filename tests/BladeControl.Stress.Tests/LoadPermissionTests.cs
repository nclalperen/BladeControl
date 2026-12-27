using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>How long a load may work without being allowed again, and when it is over.</summary>
[TestClass]
public sealed class LoadPermissionTests
{
    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(1);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    private readonly ManualClock _clock = new();

    [TestMethod]
    public void ItBeginsAtNothing()
    {
        LoadPermission permission = Started();

        Assert.AreEqual(0, permission.Strength);
        Assert.IsFalse(permission.IsOver);
    }

    [TestMethod]
    public void APermissionCountsForLessThanOneSecond()
    {
        LoadPermission permission = Started();
        permission.Allow(60);
        Assert.AreEqual(60, permission.Strength);

        _clock.Advance(LoadPermission.Lasts - OneTick);
        Assert.AreEqual(60, permission.Strength);

        _clock.Advance(OneTick);
        Assert.AreEqual(0, permission.Strength);
        Assert.IsFalse(permission.IsOver);
    }

    [TestMethod]
    public void ANewPermissionReplacesTheOldOneAndItsTime()
    {
        LoadPermission permission = Started();
        permission.Allow(60);
        _clock.Advance(TimeSpan.FromSeconds(0.9));

        permission.Allow(20);
        Assert.AreEqual(20, permission.Strength);

        _clock.Advance(TimeSpan.FromSeconds(0.9));
        Assert.AreEqual(20, permission.Strength);
    }

    [TestMethod]
    public void AfterItRanOutANewPermissionCounts()
    {
        LoadPermission permission = Started();
        permission.Allow(60);
        _clock.Advance(TimeSpan.FromSeconds(3));

        permission.Allow(30);

        Assert.AreEqual(30, permission.Strength);
    }

    [TestMethod]
    public void AtTheDeadlineItIsOverWhateverIsAllowed()
    {
        LoadPermission permission = Started();
        _clock.Advance(FiveMinutes - OneTick);
        permission.Allow(100);
        Assert.AreEqual(100, permission.Strength);
        Assert.IsFalse(permission.IsOver);

        _clock.Advance(OneTick);
        Assert.AreEqual(0, permission.Strength);
        Assert.IsTrue(permission.IsOver);

        permission.Allow(100);
        Assert.AreEqual(0, permission.Strength);
    }

    [TestMethod]
    public void AfterAStopNothingBringsItBack()
    {
        LoadPermission permission = Started();
        permission.Allow(100);

        permission.RequestStop();
        permission.RequestStop();
        Assert.AreEqual(0, permission.Strength);
        Assert.IsTrue(permission.IsOver);

        permission.Allow(100);
        Assert.AreEqual(0, permission.Strength);
    }

    [TestMethod]
    public void BeforeTheStartNothingCanBeAllowed()
    {
        var permission = new LoadPermission(_clock);
        permission.Allow(100);
        Assert.AreEqual(0, permission.Strength);

        permission.Start(FiveMinutes);

        Assert.AreEqual(0, permission.Strength);
    }

    [TestMethod]
    public void AStopBeforeTheStartCounts()
    {
        var permission = new LoadPermission(_clock);
        permission.RequestStop();

        permission.Start(FiveMinutes);
        permission.Allow(100);

        Assert.AreEqual(0, permission.Strength);
        Assert.IsTrue(permission.IsOver);
    }

    [TestMethod]
    public void ASecondStartIsRefusedAndDoesNotMoveTheDeadline()
    {
        LoadPermission permission = Started();
        _clock.Advance(TimeSpan.FromMinutes(4));

        _ = Assert.ThrowsException<InvalidOperationException>(() => permission.Start(FiveMinutes));

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.IsTrue(permission.IsOver);
    }

    [DataTestMethod]
    [DataRow(-1)]
    [DataRow(101)]
    public void AnImpossibleStrengthIsRefusedAndTheOldOneStays(int strength)
    {
        LoadPermission permission = Started();
        permission.Allow(40);

        _ = Assert.ThrowsException<ArgumentOutOfRangeException>(() => permission.Allow(strength));

        Assert.AreEqual(40, permission.Strength);
    }

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    public void ADeadlineHasToLieAhead(int seconds) =>
        _ = Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            new LoadPermission(_clock).Start(TimeSpan.FromSeconds(seconds)));

    private LoadPermission Started()
    {
        var permission = new LoadPermission(_clock);
        permission.Start(FiveMinutes);
        return permission;
    }
}
