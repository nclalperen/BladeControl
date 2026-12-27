using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>Feeding a pretend card, on the test's own clock and thread.</summary>
[TestClass]
public sealed class GraphicsLoadLoopTests
{
    private static readonly TimeSpan TenSeconds = TimeSpan.FromSeconds(10);

    private readonly ManualClock _clock = new();
    private readonly LoadPermission _permission;
    private int _finished;

    public GraphicsLoadLoopTests()
    {
        _permission = new LoadPermission(_clock);
    }

    [TestMethod]
    public void NeverMoreThanTwoPiecesWaitAndNothingIsLeftAtTheEnd()
    {
        var device = new PretendGraphicsDevice(_clock);

        Run(device, () => 100);

        Assert.AreEqual(2, device.MostPendingSeen);
        Assert.AreEqual(0, device.Pending);
        Assert.AreEqual(device.Works.Count, _finished);
        Assert.IsTrue(device.Busy > TenSeconds * 0.99, $"busy for {device.Busy}");
        Assert.IsTrue(device.Works.Max(work => work.Groups) is > 24_900 and < 25_100);
    }

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(10)]
    [DataRow(25)]
    [DataRow(50)]
    [DataRow(90)]
    public void TheCardWorksForAsLargeAPartOfTheTimeAsAllowed(int strength)
    {
        var device = new PretendGraphicsDevice(_clock);

        Run(device, () => strength);

        Assert.AreEqual(1, device.MostPendingSeen);
        Assert.AreEqual(strength, 100 * (device.Busy / TenSeconds), 1.0);
    }

    [TestMethod]
    public void RestsThatAreLongerThanAskedAreMadeUpFor()
    {
        var device = new PretendGraphicsDevice(_clock);
        TimeSpan step = TimeSpan.FromMilliseconds(15.625);

        Run(device, () => 50, asked => step * Math.Ceiling(asked / step));

        Assert.AreEqual(50, 100 * (device.Busy / TenSeconds), 3.0);
    }

    [TestMethod]
    public void WithoutAPermissionItDoesNothing()
    {
        var device = new PretendGraphicsDevice(_clock) { FillPieces = 3 };

        Run(device, () => null);

        Assert.AreEqual(0, device.Works.Count);
        Assert.AreEqual(0, device.Fills.Count);
    }

    [TestMethod]
    public void OneSecondAfterTheLastPermissionNoNewPieceIsHandedOver()
    {
        var device = new PretendGraphicsDevice(_clock);
        bool allowed = false;

        Run(device, () =>
        {
            int? strength = allowed ? null : 100;
            allowed = true;
            return strength;
        });

        TimeSpan last = device.Works[^1].At;
        Assert.IsTrue(last < LoadPermission.Lasts, $"the last piece came at {last}");
        Assert.IsTrue(last > LoadPermission.Lasts * 0.95, $"the last piece came at {last}");
    }

    [TestMethod]
    public void AfterAPauseItGoesOnWithASmallPiece()
    {
        var device = new PretendGraphicsDevice(_clock);
        TimeSpan pauseEnds = TimeSpan.FromSeconds(4);

        Run(device, () => device.Now < TimeSpan.FromSeconds(1) || device.Now >= pauseEnds ? 100 : 0);

        Assert.AreEqual(64, device.Works[0].Groups);
        (TimeSpan at, int groups) = device.Works.First(work => work.At > TimeSpan.FromSeconds(2));
        Assert.AreEqual(64, groups);
        Assert.IsTrue(at >= pauseEnds && at - pauseEnds <= TimeSpan.FromSeconds(0.1), $"at {at}");
    }

    [TestMethod]
    public void AfterAStopNoNewPieceIsHandedOver()
    {
        var device = new PretendGraphicsDevice(_clock);
        int whenStopped = 0;
        device.Waiting = () =>
        {
            if (device.Now > TimeSpan.FromSeconds(3) && whenStopped == 0)
            {
                _permission.RequestStop();
                whenStopped = device.Works.Count;
            }
        };

        Run(device, () => 100);

        Assert.AreNotEqual(0, whenStopped);
        Assert.AreEqual(whenStopped, device.Works.Count);
        Assert.AreEqual(0, device.Pending);
        Assert.IsTrue(device.Now < TimeSpan.FromSeconds(3.05), $"ended at {device.Now}");
    }

    [TestMethod]
    public void ItEndsAtTheDeadline()
    {
        var device = new PretendGraphicsDevice(_clock);

        Run(device, () => 100);

        Assert.IsTrue(device.Works[^1].At < TenSeconds);
        Assert.IsTrue(device.Now - TenSeconds < TimeSpan.FromSeconds(0.05), $"at {device.Now}");
    }

    [TestMethod]
    public void TheMemoryIsFilledOnceAndBeforeTheWork()
    {
        var device = new PretendGraphicsDevice(_clock) { FillPieces = 5 };

        Run(device, () => 100);

        CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4 }, device.Fills);
        Assert.AreNotEqual(0, device.Works.Count);
        Assert.AreEqual(2, device.MostPendingSeen);
    }

    [TestMethod]
    public void WhenTheCardGetsSlowThePiecesGetSmaller()
    {
        var device = new PretendGraphicsDevice(_clock);
        int before = 0;
        device.Waiting = () =>
        {
            if (device.Now > TimeSpan.FromSeconds(3) && before == 0)
            {
                before = device.Works.Count;
                device.PerGroup *= 8;
            }
        };

        Run(device, () => 100);

        // The one that waited already is slow as well, so the change shows after two pieces.
        Assert.IsTrue(device.Works[before - 1].Groups > 24_900);
        Assert.IsTrue(device.Works[before + 3].Groups <= 12_600);
        Assert.IsTrue(device.Works[^1].Groups is > 3_000 and < 3_200);
    }

    [TestMethod]
    public void ACardThatStaysFarTooSlowEndsIt()
    {
        var device = new PretendGraphicsDevice(_clock)
        {
            PerPiece = TimeSpan.FromMilliseconds(150)
        };

        GraphicsLoadException exception =
            Assert.ThrowsException<GraphicsLoadException>(() => Run(device, () => 100));

        StringAssert.Contains(exception.Message, "too busy or too slow");
        Assert.AreEqual(1, device.Works[^1].Groups);
        Assert.IsTrue(device.Now < TimeSpan.FromSeconds(3), $"ended at {device.Now}");
    }

    [TestMethod]
    public void ACardThatDoesNotAnswerIsGivenUpAfterTwoSeconds()
    {
        var device = new PretendGraphicsDevice(_clock) { IsSilent = true };

        GraphicsCardSilentException exception =
            Assert.ThrowsException<GraphicsCardSilentException>(() => Run(device, () => 100));

        Assert.AreEqual(
            "The graphics card does not answer. The test has ended.", exception.Message);
        Assert.AreEqual(TimeSpan.FromSeconds(2), device.Now);
        Assert.AreEqual(2, device.Works.Count);
    }

    [TestMethod]
    public void ALostCardEndsItAndGetsNothingMore()
    {
        var device = new PretendGraphicsDevice(_clock);
        int whenLost = 0;
        device.Waiting = () =>
        {
            if (device.Works.Count > 20 && whenLost == 0)
            {
                device.Loss = "It is lost.";
                whenLost = device.Works.Count;
            }
        };

        GraphicsLoadException exception =
            Assert.ThrowsException<GraphicsLoadException>(() => Run(device, () => 100));

        Assert.AreEqual("It is lost.", exception.Message);
        Assert.AreEqual(whenLost, device.Works.Count);
    }

    /// <summary>
    /// Runs for ten seconds of the test's clock. As often as the loop sleeps or waits, it is
    /// allowed what <paramref name="allow"/> says; null allows nothing new.
    /// </summary>
    private void Run(
        PretendGraphicsDevice device,
        Func<int?> allow,
        Func<TimeSpan, TimeSpan>? actualRest = null)
    {
        Action? before = device.Waiting;
        device.Waiting = () =>
        {
            before?.Invoke();
            Allow(allow());
        };
        var loop = new GraphicsLoadLoop(
            device,
            _permission,
            _clock,
            asked =>
            {
                Assert.IsTrue(asked > TimeSpan.Zero && asked <= GraphicsLoadLoop.LongestRest);
                _clock.Advance(actualRest?.Invoke(asked) ?? asked);
                Allow(allow());
            },
            () => _finished++);
        _permission.Start(TenSeconds);
        Allow(allow());
        loop.Run();
    }

    private void Allow(int? strength)
    {
        if (strength is { } allowed)
        {
            _permission.Allow(allowed);
        }
    }
}
