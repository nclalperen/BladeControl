using BladeControl.Razer;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>The rules for reading the real fan speed, one by one and without a runtime.</summary>
[TestClass]
public sealed class FanSpeedReaderTests
{
    private static readonly FanSpeed Nothing = new(WhyNot: "NotReadYet");

    private readonly VirtualRuntimeClock _clock = new();
    private readonly FanSpeedReader _reader = new();
    private readonly List<RazerZone> _asked = [];

    [TestMethod]
    public void AtFirstNothingIsKnownAndAFanMayBeAsked()
    {
        Assert.AreEqual(Nothing, Now());
        Assert.IsNull(_reader.OldestReading);
        Assert.IsTrue(_reader.IsDue(_clock.MonotonicNow));
    }

    [TestMethod]
    public void TwoStepsGiveBothFansWithTheAgeOfTheOlderHalf()
    {
        Answer(3800);
        Assert.AreEqual(Nothing, Now(), "Half a reading is none.");
        Wait(2);
        Answer(3700);
        Wait(1);

        Assert.AreEqual(new FanSpeed(3800, 3700, 3), Now());
        CollectionAssert.AreEqual(new[] { RazerZone.Zone1, RazerZone.Zone2 }, _asked);
    }

    [TestMethod]
    public void AfterAQuestionTheNextOneIsDueTwoSecondsLater()
    {
        Answer(3800);

        Wait(1.999);
        Assert.IsFalse(_reader.IsDue(_clock.MonotonicNow));
        Wait(0.001);
        Assert.IsTrue(_reader.IsDue(_clock.MonotonicNow));
    }

    [DataTestMethod]
    [DataRow(6.0, true)]
    [DataRow(6.001, false)]
    public void AHalfWaitsSixSecondsForTheOtherOne(double seconds, bool counts)
    {
        Answer(3800);
        Wait(seconds);
        Answer(3700);

        Assert.AreEqual(counts ? new FanSpeed(3800, 3700, seconds) : Nothing, Now());
        Assert.AreEqual(counts ? RazerZone.Zone2 : RazerZone.Zone1, _asked[^1]);
        Assert.AreEqual(!counts, _reader.WaitsForFan2);
    }

    /// <summary>The numbers of the last good reading stay, and only grow older.</summary>
    [TestMethod]
    public void AFailedReadKeepsTheLastNumbersAndStartsAgainWithFan1()
    {
        AnswerBoth(3800, 3700);
        Wait(2);
        Answer(4000);
        Wait(2);
        Fail();

        Assert.AreEqual(new FanSpeed(3800, 3700, 6, "ReadFailed"), Now());
        Wait(2);
        AnswerBoth(4100, 4000);
        Assert.AreEqual(RazerZone.Zone1, _asked[^2]);
        Assert.AreEqual(new FanSpeed(4100, 4000, 2), Now());
    }

    [DataTestMethod]
    [DataRow(7000, 7000, true)]
    [DataRow(7100, 3700, false, DisplayName = "Fan 1 too fast")]
    [DataRow(3800, 7100, false, DisplayName = "Fan 2 too fast")]
    [DataRow(0, 3700, false, DisplayName = "Only fan 1 stands still")]
    [DataRow(3800, 0, false, DisplayName = "Only fan 2 stands still")]
    public void ASpeedThatCannotBeTrueIsRefused(int fan1, int fan2, bool isGiven)
    {
        AnswerBoth(3800, 3700);
        Wait(2);

        // After a fan 1 that is too fast, the second answer is a new half.
        AnswerBoth(fan1, fan2);

        Assert.AreEqual(
            isGiven ? new FanSpeed(fan1, fan2, 2) : new FanSpeed(3800, 3700, 6, "OddValue"),
            Now());
    }

    /// <summary>
    /// The laptop sometimes sends a question back as an answer, and that reads as 0. So 0 / 0 is
    /// given only when it is read twice in a row.
    /// </summary>
    [TestMethod]
    public void ZeroIsGivenOnlyWhenItIsReadTwice()
    {
        AnswerBoth(3800, 3700);
        Wait(2);
        AnswerBoth(0, 0);
        Assert.AreEqual(new FanSpeed(3800, 3700, 6), Now(), "The first one changes nothing.");

        Wait(2);
        AnswerBoth(0, 0);
        Assert.AreEqual(new FanSpeed(0, 0, 2), Now());
        for (int look = 0; look < 10; look++)
        {
            Wait(8);
            AnswerBoth(0, 0);
            Assert.AreEqual(new FanSpeed(0, 0, 2), Now(), $"It goes on, look {look}.");
        }
    }

    [DataTestMethod]
    [DataRow(1.999, false)]
    [DataRow(2.0, true)]
    [DataRow(60.0, true)]
    [DataRow(60.001, false, DisplayName = "Then it is a first one again")]
    public void TwoReadingsOfZeroMustLieTwoToSixtySecondsApart(double seconds, bool isGiven)
    {
        Answer(0);
        Answer(0);
        Wait(seconds);
        Answer(0);
        Answer(0);

        Assert.AreEqual(isGiven ? new FanSpeed(0, 0, 0) : Nothing, Now());
        Wait(2);
        Answer(0);
        Answer(0);
        Assert.AreEqual(new FanSpeed(0, 0, 0), Now(), "The next one is given in any case.");
    }

    [DataTestMethod]
    [DataRow("a failure")]
    [DataRow("an odd value")]
    [DataRow("a speed")]
    public void AnythingBetweenThemBreaksTheRowOfZeros(string between)
    {
        AnswerBoth(0, 0);
        Wait(2);
        switch (between)
        {
            case "a failure":
                Fail();
                break;
            case "an odd value":
                Answer(7100);
                break;
            default:
                AnswerBoth(3800, 3700);
                break;
        }

        Wait(2);
        AnswerBoth(0, 0);
        Assert.AreNotEqual(0, Now().Fan1Rpm);
        Wait(2);
        AnswerBoth(0, 0);
        Assert.AreEqual(new FanSpeed(0, 0, 2), Now());
    }

    [TestMethod]
    public void ThreeFailuresInARowPauseTheReadingForThirtySeconds()
    {
        Fail();
        Wait(2);
        Fail();
        Wait(2);
        Answer(3800);
        for (int failure = 0; failure < 3; failure++)
        {
            Wait(2);
            Assert.IsTrue(_reader.IsDue(_clock.MonotonicNow), $"Before failure {failure}.");
            Fail();
        }

        Wait(29.999);
        Assert.IsFalse(_reader.IsDue(_clock.MonotonicNow));
        Wait(0.001);
        Assert.IsTrue(_reader.IsDue(_clock.MonotonicNow));

        // It counts anew.
        Fail();
        Wait(2);
        Assert.IsTrue(_reader.IsDue(_clock.MonotonicNow));
    }

    [DataTestMethod]
    [DataRow(60, 3800, false, "NotReadYet")]
    [DataRow(61, 3800, true, "TooSlow")]
    [DataRow(61, 7100, true, "OddValue")]
    [DataRow(61, null, true, "ReadFailed")]
    public void OneSlowExchangePausesTheReading(
        int milliseconds,
        int? rpm,
        bool pauses,
        string whyNot)
    {
        AnswerSlowly(rpm, milliseconds);

        Assert.AreEqual(new FanSpeed(WhyNot: whyNot), Now());
        Assert.AreEqual(!pauses, _reader.WaitsForFan2, "Fan 2 would come too late.");
        Wait(2);
        Assert.AreEqual(!pauses, _reader.IsDue(_clock.MonotonicNow));
        Wait(28);
        Assert.IsTrue(_reader.IsDue(_clock.MonotonicNow));
    }

    [TestMethod]
    public void AfterASlowAnswerTheOlderNumbersStay()
    {
        AnswerBoth(3800, 3700);
        Wait(2);
        AnswerSlowly(4000, 80);

        Assert.AreEqual(new FanSpeed(3800, 3700, 4.08, "TooSlow"), Now());
    }

    [TestMethod]
    public void ASlowFan2IsTakenAndTheNextGoodPairClearsTheWord()
    {
        Answer(3800);
        Wait(2);
        AnswerSlowly(3700, 80);
        Assert.AreEqual(new FanSpeed(3800, 3700, 2.08, "TooSlow"), Now());

        Wait(30);
        Answer(4000);
        Assert.AreEqual("TooSlow", Now().WhyNot, "Half a reading clears nothing.");
        Wait(2);
        Answer(3900);
        Assert.AreEqual(new FanSpeed(4000, 3900, 2), Now());
    }

    [TestMethod]
    public void DroppingForgetsThePairTheHalfAndTheFirstZero()
    {
        // A pair, then a first 0 / 0, then half a reading.
        AnswerBoth(3800, 3700);
        TimeSpan oldest = _clock.MonotonicNow - TimeSpan.FromSeconds(2);
        Wait(2);
        AnswerBoth(0, 0);
        Wait(2);
        Answer(0);
        Assert.AreEqual(oldest, _reader.OldestReading?.Steady);

        _reader.Forget();

        Assert.AreEqual(Nothing, Now());
        Assert.IsNull(_reader.OldestReading);
        Assert.IsFalse(_reader.WaitsForFan2);
        Wait(2);
        AnswerBoth(0, 0);
        Assert.AreEqual(Nothing, Now(), "This is the first 0 / 0 again.");
    }

    private FanSpeed Now() => _reader.Describe(_clock.MonotonicNow);

    private void Wait(double seconds) => _clock.Advance(TimeSpan.FromSeconds(seconds));

    private void Answer(int rpm) => _reader.Step(
        fan =>
        {
            _asked.Add(fan);
            return rpm;
        },
        _clock);

    private void AnswerBoth(int fan1, int fan2)
    {
        Answer(fan1);
        Wait(2);
        Answer(fan2);
    }

    /// <param name="rpm">Null when the exchange fails.</param>
    private void AnswerSlowly(int? rpm, int milliseconds) => _reader.Step(
        _ =>
        {
            _clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
            return rpm ?? throw new IOException("injected");
        },
        _clock);

    private void Fail() => _reader.Step(_ => throw new IOException("injected"), _clock);
}
