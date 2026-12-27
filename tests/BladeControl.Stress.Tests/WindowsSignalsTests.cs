using BladeControl.Runtime;

namespace BladeControl.Stress.Tests;

/// <summary>R8, R9, E10 to E13: what comes from Windows itself.</summary>
[TestClass]
public sealed class WindowsSignalsTests
{
    public required TestContext TestContext { get; set; }

    [TestMethod]
    public void OnMainsWithTheUserThereNothingSpeaksAgainstATest()
    {
        var windows = new PretendWindows();
        using var signals = new WindowsMachineSignals(windows, new ManualClock(), false);

        Assert.AreEqual(new MachineSignals(GraphicsRescueOff: false), signals.Read());
    }

    /// <summary>What Windows does not say counts like the worst it could say.</summary>
    [TestMethod]
    public void BatteryAndLockCountWithTheNextLookAndSoDoesSilence()
    {
        var windows = new PretendWindows();
        using var signals = new WindowsMachineSignals(windows, new ManualClock(), false);
        foreach (bool? answer in new bool?[] { false, null })
        {
            windows.OnMains = answer;
            signals.LookNow();
            Assert.IsTrue(signals.Read() is { OnBattery: true, Locked: false });

            windows.OnMains = true;
            windows.UserThere = answer;
            signals.LookNow();
            Assert.IsTrue(signals.Read() is { OnBattery: false, Locked: true });

            windows.UserThere = true;
            signals.LookNow();
            Assert.IsTrue(signals.Read() is { OnBattery: false, Locked: false });
        }

        windows.Fails = true;
        signals.LookNow();
        Assert.IsTrue(signals.Read() is { OnBattery: true, Locked: true, SigningOut: false });
    }

    /// <summary>The thread that asks may hang. Then its last answer must not count for ever.</summary>
    [TestMethod]
    public void AnAnswerCountsForLessThanThreeSeconds()
    {
        var clock = new ManualClock();
        using var signals = new WindowsMachineSignals(new PretendWindows(), clock, false);

        clock.Advance(WindowsMachineSignals.CountsFor - TimeSpan.FromMilliseconds(1));
        Assert.IsTrue(signals.Read() is { OnBattery: false, Locked: false });

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.IsTrue(signals.Read() is { OnBattery: true, Locked: true });

        signals.LookNow();
        Assert.IsTrue(signals.Read() is { OnBattery: false, Locked: false });
    }

    /// <summary>The notice counts at once and for good. After waking no test goes on.</summary>
    [TestMethod]
    public void SleepAndTheEndOfWindowsStay()
    {
        var windows = new PretendWindows();
        using var signals = new WindowsMachineSignals(windows, new ManualClock(), false);

        windows.GoesToSleep!();
        Assert.IsTrue(signals.Read() is { Sleeps: true, SigningOut: false });
        signals.LookNow();
        Assert.IsTrue(signals.Read().Sleeps);

        windows.Ends!();
        Assert.IsTrue(signals.Read().SigningOut);

        var others = new PretendWindows();
        using var polled = new WindowsMachineSignals(others, new ManualClock(), false);
        others.Ending = true;
        polled.LookNow();
        others.Ending = false;
        polled.LookNow();
        Assert.IsTrue(polled.Read().SigningOut);
    }

    [TestMethod]
    public void AnUnknownGraphicsRescueStaysUnknown()
    {
        using var signals = new WindowsMachineSignals(
            new PretendWindows(), new ManualClock(), graphicsRescueOff: null);
        Assert.IsNull(signals.Read().GraphicsRescueOff);
        Assert.IsNull(default(MachineSignals).GraphicsRescueOff);
    }

    /// <summary>From Windows' answer to the end of the load, through the real guard.</summary>
    [TestMethod]
    public void WhatWindowsSaysEndsARunningTest()
    {
        AssertEnds(StressEndReason.OnBattery, windows => windows.OnMains = false);
        AssertEnds(StressEndReason.Locked, windows => windows.UserThere = false);
        AssertEnds(StressEndReason.Sleep, windows => windows.GoesToSleep!());
        AssertEnds(StressEndReason.SignOut, windows => windows.Ending = true);

        static void AssertEnds(StressEndReason expected, Action<PretendWindows> change)
        {
            var world = new PretendWorld();
            var windows = new PretendWindows();
            using var signals = new WindowsMachineSignals(windows, world.Clock, false);
            for (int second = 1; second < 60; second++)
            {
                world.At(second, () =>
                {
                    signals.LookNow();
                    world.Machine.Signals = signals.Read();
                });
            }

            world.At(20.5, () =>
            {
                change(windows);
                world.Machine.Signals = signals.Read();
            });

            StressEnded end = world.RunToTheEnd();

            Assert.AreEqual(expected, end.Reason);
            Assert.IsTrue(world.Cpu.StoppedAt is >= 20.5 and <= 21.1, $"{world.Cpu.StoppedAt} s");
        }
    }

    /// <summary>Only asks. What a machine of GitHub answers is written down and not judged.</summary>
    [TestMethod]
    public void TheRealWindowsAnswers()
    {
        var windows = new WindowsState();
        TestContext.WriteLine($"On mains: {windows.IsOnMains()?.ToString() ?? "not known"}");
        TestContext.WriteLine($"User there: {windows.IsUserThere()?.ToString() ?? "not known"}");
        Assert.IsFalse(windows.IsEnding());

        using WindowsMachineSignals signals = WindowsMachineSignals.Start(null);
        MachineSignals read = signals.Read();
        TestContext.WriteLine($"{read}");
        Assert.IsFalse(read.Sleeps);
        Assert.IsFalse(read.SigningOut);
    }

    /// <summary>R9.</summary>
    [TestMethod]
    public void OnlyOneTestHasTheTurnAndItsEndFreesIt()
    {
        string name = $@"Global\BladeControl.StressTest.{Guid.NewGuid():N}";
        var first = new OneStressTest(name);
        var second = new OneStressTest(name);

        IDisposable? turn = first.TryTake();
        Assert.IsNotNull(turn);
        Assert.IsNull(second.TryTake());
        Assert.IsNull(first.TryTake());

        turn.Dispose();
        using IDisposable? next = second.TryTake();
        Assert.IsNotNull(next);
    }

    /// <summary>What the command line says before the start is what the guard goes by.</summary>
    [TestMethod]
    public async Task TheMarksAreThoseOfTheModeAndTheCooling()
    {
        Assert.AreEqual(
            new StressMarks(StressFans.Dynamic, 88, 85, 93, 87), await Ask(Answers.Dynamic));
        Assert.AreEqual(
            new StressMarks(StressFans.Fixed, 88, 82, 93, 87), await Ask(Answers.Fixed));
        Assert.AreEqual(
            new StressMarks(StressFans.Laptop, 88, 85, 93, 87), await Ask(Answers.Firmware));
        Assert.AreEqual(
            new StressMarks(StressFans.Laptop, 88, 73, 93, 75),
            await AskWith(Answers.Firmware, limits: null));
        Assert.IsNull(await Ask(Answers.Status("Faulted")));
        Assert.IsNull(await Ask(Answers.Dynamic with { CpuLimits = null }));

        static Task<StressMarks?> Ask(RuntimeStatusDto status) => AskWith(status, Answers.Balanced);

        static Task<StressMarks?> AskWith(RuntimeStatusDto status, HandoverLimits? limits) =>
            StressMarks.AskAsync(new OneAnswer(status, limits), CancellationToken.None);
    }

    private sealed class OneAnswer(RuntimeStatusDto status, HandoverLimits? limits) : IStressService
    {
        public Task<ServiceAnswer> AskAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ServiceAnswer(status, null));

        public Task<PerformanceInForce?> LookAtPerformanceAsync(CancellationToken cancellationToken) =>
            Task.FromResult<PerformanceInForce?>(null);

        public Task<HandoverLimits?> AskGpuLimitsAsync(CancellationToken cancellationToken) =>
            Task.FromResult(limits);
    }

    private sealed class PretendWindows : IWindowsState
    {
        internal bool? OnMains { get; set; } = true;

        internal bool? UserThere { get; set; } = true;

        internal bool Ending { get; set; }

        internal bool Fails { get; set; }

        internal Action? GoesToSleep { get; private set; }

        internal Action? Ends { get; private set; }

        public bool? IsOnMains() => Fails ? throw new InvalidOperationException() : OnMains;

        public bool? IsUserThere() => Fails ? throw new InvalidOperationException() : UserThere;

        public bool IsEnding() => Fails ? throw new InvalidOperationException() : Ending;

        public void ListenForSleep(Action goesToSleep) => GoesToSleep = goesToSleep;

        public void ListenForEnd(Action ends) => Ends = ends;
    }
}
