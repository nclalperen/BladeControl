using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>The load as a whole, with a pretend card and its own thread.</summary>
/// <remarks>The waiting times are generous: they only end a test that hangs.</remarks>
[TestClass]
public sealed class GraphicsStressLoadTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan OneHour = TimeSpan.FromHours(1);

    private readonly ManualClock _clock = new();

    [TestMethod]
    public void AStopEndsItAndGivesTheCardBack()
    {
        var device = new PretendGraphicsDevice(_clock);
        var cards = new PretendGraphicsCards(() => device);
        using GraphicsStressLoad load = Create(cards);
        Assert.IsNull(load.WhyNotPossible());
        Assert.IsNull(load.Report.SinceLastWork);

        load.Start(OneHour);
        AllowUntil(load, () => load.Report.WorkDone > 10);
        load.RequestStop();

        Assert.IsTrue(load.WaitUntilGone(Generous));
        Assert.IsTrue(device.IsDisposed);
        Assert.AreEqual(0, device.Pending);
        Assert.IsNull(load.Report.Fault);
        Assert.AreEqual(device.Works.Count, load.Report.WorkDone);

        _clock.Advance(TimeSpan.FromSeconds(7));
        Assert.IsTrue(load.Report.SinceLastWork >= TimeSpan.FromSeconds(7));
    }

    [TestMethod]
    public void AtStrength0ItOnlyWaits()
    {
        var device = new PretendGraphicsDevice(_clock) { FillPieces = 2 };
        var opened = new ManualResetEventSlim();
        using GraphicsStressLoad load = Create(new PretendGraphicsCards(() =>
        {
            opened.Set();
            return device;
        }));

        load.Start(OneHour);
        load.Allow(0);
        Assert.IsTrue(opened.Wait(Generous));
        Assert.IsFalse(load.WaitUntilGone(TimeSpan.FromMilliseconds(200)));
        load.RequestStop();

        Assert.IsTrue(load.WaitUntilGone(Generous));
        Assert.AreEqual(0, device.Works.Count + device.Fills.Count);
        Assert.AreEqual(new StressLoadReport(null, 0, null), load.Report);
    }

    [TestMethod]
    public void ALostCardIsAFaultWithoutASecondTry()
    {
        var device = new PretendGraphicsDevice(_clock);
        device.Waiting = () => device.Loss = device.Works.Count > 5 ? "It is lost." : null;
        var cards = new PretendGraphicsCards(() => device);
        using GraphicsStressLoad load = Create(cards);

        load.Start(OneHour);
        AllowUntil(load, () => load.Report.Fault is not null);
        Assert.IsTrue(load.WaitUntilGone(Generous));
        int works = device.Works.Count;
        load.Allow(100);

        Assert.AreEqual("It is lost.", load.Report.Fault);
        Assert.IsTrue(load.WaitUntilGone(TimeSpan.Zero));
        Assert.AreEqual(1, cards.TimesOpened);
        Assert.AreEqual(works, device.Works.Count);
        Assert.IsTrue(device.IsDisposed);
        _ = Assert.ThrowsException<InvalidOperationException>(() => load.Start(OneHour));
    }

    [TestMethod]
    public void ACardThatDoesNotAnswerIsNeverCalledGone()
    {
        var device = new PretendGraphicsDevice(_clock) { IsSilent = true };
        using GraphicsStressLoad load = Create(new PretendGraphicsCards(() => device));

        load.Start(OneHour);
        AllowUntil(load, () => load.Report.Fault is not null);

        Assert.AreEqual(
            "The graphics card does not answer. The test has ended.", load.Report.Fault);
        Assert.IsFalse(load.WaitUntilGone(TimeSpan.FromMilliseconds(200)));

        // Giving back what the card may still use could wait for ever.
        Assert.IsFalse(device.IsDisposed);
    }

    [TestMethod]
    public void APieceThatNobodyCanWaitForIsNeverCalledGone()
    {
        var device = new PretendGraphicsDevice(_clock)
        {
            WorkFault = (3, new GraphicsWorkLeftException("It did not work."))
        };
        using GraphicsStressLoad load = Create(new PretendGraphicsCards(() => device));

        load.Start(OneHour);
        AllowUntil(load, () => load.Report.Fault is not null);

        Assert.AreEqual("It did not work.", load.Report.Fault);
        Assert.IsFalse(load.WaitUntilGone(TimeSpan.FromMilliseconds(200)));
        Assert.IsFalse(device.IsDisposed);
    }

    [TestMethod]
    public void WithoutWindowsRescueNoCardIsOpened()
    {
        string? reason = RealCardGate.WhyShutFor(
            RealCardGate.OnlyProgram, GraphicsRescueState.Off);
        var cards = new PretendGraphicsCards(() => throw new NotSupportedException())
        {
            Refusal = reason
        };
        using GraphicsStressLoad load = Create(cards);
        Assert.IsNotNull(reason);
        Assert.AreEqual(reason, load.WhyNotPossible());

        load.Start(OneHour);

        Assert.IsTrue(load.WaitUntilGone(Generous));
        Assert.AreEqual(reason, load.Report.Fault);
        Assert.AreEqual(0, cards.TimesOpened);
    }

    [TestMethod]
    public void NothingLeavesItsThreadWhateverGoesWrong()
    {
        using GraphicsStressLoad load = Create(
            new PretendGraphicsCards(() => throw new NotSupportedException("Something odd.")));

        load.Start(OneHour);

        Assert.IsTrue(load.WaitUntilGone(Generous));
        Assert.AreEqual("The graphics card load failed: Something odd.", load.Report.Fault);
    }

    [TestMethod]
    public void WithoutAFittingCardNoneIsOpened()
    {
        var cards = new PretendGraphicsCards(() => throw new NotSupportedException())
        {
            Adapters = [Cards.Intel, Cards.Software]
        };
        using GraphicsStressLoad load = Create(cards);
        const string Reason = "No NVIDIA graphics card was found.";
        Assert.AreEqual(Reason, load.WhyNotPossible());

        load.Start(OneHour);

        Assert.IsTrue(load.WaitUntilGone(Generous));
        Assert.AreEqual(Reason, load.Report.Fault);
        Assert.AreEqual(0, cards.TimesOpened);
    }

    [TestMethod]
    public void WhatIsMissingInWindowsIsSaidFirst()
    {
        using GraphicsStressLoad load = Create(
            new PretendGraphicsCards(() => throw new NotSupportedException()) { Refusal = "Missing." });

        Assert.AreEqual("Missing.", load.WhyNotPossible());
    }

    [TestMethod]
    public void AStopBeforeTheStartOpensNothing()
    {
        var cards = new PretendGraphicsCards(() => throw new NotSupportedException());
        using GraphicsStressLoad load = Create(cards);
        Assert.IsTrue(load.WaitUntilGone(TimeSpan.Zero));

        load.RequestStop();
        load.Start(OneHour);

        Assert.IsTrue(load.WaitUntilGone(Generous));
        Assert.AreEqual(0, cards.TimesOpened);
        Assert.IsNull(load.Report.Fault);
    }

    private GraphicsStressLoad Create(IGraphicsCards cards) => new(cards, Cards.Watched, _clock);

    private static void AllowUntil(GraphicsStressLoad load, Func<bool> reached) =>
        Assert.IsTrue(
            SpinWait.SpinUntil(
                () =>
                {
                    load.Allow(100);
                    return reached();
                },
                Generous),
            "It did not come to that.");
}
