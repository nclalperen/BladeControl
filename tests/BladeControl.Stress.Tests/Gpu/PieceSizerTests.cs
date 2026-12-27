using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>How large the next piece of work is after one that took this long.</summary>
[TestClass]
public sealed class PieceSizerTests
{
    private const int Most = 65_535;

    [TestMethod]
    public void ItBeginsWith64Groups()
    {
        Assert.AreEqual(64, new PieceSizer(Most).Groups);
        Assert.AreEqual(8, new PieceSizer(8).Groups);
    }

    [DataTestMethod]
    [DataRow(0.0, 2000, DisplayName = "no time at all: double")]
    [DataRow(1.0, 2000, DisplayName = "far too short: at most double")]
    [DataRow(8.0, 1250, DisplayName = "a little short: what fits into 10 ms")]
    [DataRow(10.0, 1000, DisplayName = "right")]
    [DataRow(16.0, 625, DisplayName = "a little long")]
    [DataRow(20.001, 500, DisplayName = "above 20 ms: half")]
    [DataRow(100.0, 500, DisplayName = "100 ms: still half")]
    [DataRow(100.001, 64, DisplayName = "above 100 ms: small again")]
    public void TheNextPieceFollowsTheTime(double milliseconds, int expected)
    {
        var sizer = new PieceSizer(Most);
        sizer.Finished(500, TimeSpan.Zero);
        Assert.AreEqual(1000, sizer.Groups);

        sizer.Finished(1000, TimeSpan.FromMilliseconds(milliseconds));

        Assert.AreEqual(expected, sizer.Groups);
    }

    [TestMethod]
    public void ItNeverGrowsAboveTheLimit()
    {
        var sizer = new PieceSizer(Most);
        for (int i = 0; i < 30; i++)
        {
            sizer.Finished(sizer.Groups, TimeSpan.Zero);
        }

        Assert.AreEqual(Most, sizer.Groups);
    }

    [TestMethod]
    public void APieceThatWasTooLongNeverMakesTheNextOneLarger()
    {
        var sizer = new PieceSizer(Most);
        sizer.Finished(1000, TimeSpan.FromMilliseconds(150));
        Assert.AreEqual(64, sizer.Groups);

        sizer.Finished(1000, TimeSpan.FromMilliseconds(30));
        Assert.AreEqual(64, sizer.Groups);
    }

    [TestMethod]
    public void APieceFromBeforeAShrinkMayOnlyShrink()
    {
        var sizer = new PieceSizer(Most);
        sizer.Finished(1000, TimeSpan.Zero);
        int before = sizer.Shrinks;
        sizer.Finished(1000, TimeSpan.FromMilliseconds(40));
        Assert.AreEqual(500, sizer.Groups);
        Assert.AreNotEqual(before, sizer.Shrinks);

        sizer.Finished(1000, TimeSpan.Zero, isOld: true);
        Assert.AreEqual(500, sizer.Groups);

        sizer.Finished(1000, TimeSpan.FromMilliseconds(120), isOld: true);
        Assert.AreEqual(64, sizer.Groups);
    }

    [TestMethod]
    public void WhenEvenTheSmallestPieceTakesFarTooLongItEnds()
    {
        var sizer = new PieceSizer(Most);
        for (int groups = 64; groups > 1; groups /= 2)
        {
            Assert.AreEqual(groups, sizer.Groups);
            sizer.Finished(groups, TimeSpan.FromMilliseconds(150));
        }

        Assert.AreEqual(1, sizer.Groups);
        sizer.StartSmall();
        Assert.AreEqual(1, sizer.Groups, "A rest made it larger.");
        GraphicsLoadException exception = Assert.ThrowsException<GraphicsLoadException>(() =>
            sizer.Finished(1, TimeSpan.FromMilliseconds(150)));
        Assert.AreEqual(
            "The graphics card is too busy or too slow for the test. The test has ended.",
            exception.Message);
    }

    [TestMethod]
    public void AfterARestItBeginsSmallAgain()
    {
        var sizer = new PieceSizer(Most);
        sizer.Finished(1000, TimeSpan.Zero);

        sizer.StartSmall();

        Assert.AreEqual(64, sizer.Groups);
    }
}
