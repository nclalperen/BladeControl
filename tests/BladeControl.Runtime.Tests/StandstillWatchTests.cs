using BladeControl.Razer;
using BladeControl.Razer.Tests;
using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>How BladeControl knows that it stood still, and what it says about it.</summary>
[TestClass]
public sealed class StandstillWatchTests
{
    [DataTestMethod]
    [DataRow(0.5, false)]
    [DataRow(0.51, true)]
    public void MoreThanHalfASecondWithoutABeatIsAStandstill(double seconds, bool expected)
    {
        StandstillWatch watch = BeatingUntil(10);
        TimeSpan next = Seconds(10 + seconds);

        // Before the first beat after it, and after that beat.
        Assert.AreEqual(expected, watch.Find(Seconds(10), next) is not null);
        watch.Beat(next);
        Assert.AreEqual(expected, watch.Find(Seconds(10), next) is not null);
    }

    [DataTestMethod]
    [DataRow(15, true)]
    [DataRow(15.01, false)]
    public void AStandstillCountsForFifteenSecondsAfterItsEnd(double secondsAfter, bool expected)
    {
        StandstillWatch watch = BeatingUntil(10);
        BeatFromTo(watch, 130, 150);

        TimeSpan began = Seconds(130 + secondsAfter);
        Standstill? found = watch.Find(began, Seconds(150));

        Assert.AreEqual(expected ? Seconds(120) : (TimeSpan?)null, found?.Duration);
    }

    /// <summary>The trouble began before the pause and was found after it.</summary>
    [TestMethod]
    public void AStandstillInsideTheTroubleCounts()
    {
        StandstillWatch watch = BeatingUntil(10);
        BeatFromTo(watch, 130, 131);

        Assert.AreEqual(Seconds(120), watch.Find(Seconds(9), Seconds(131))?.Duration);
    }

    [TestMethod]
    public void TheLongestOfSeveralIsNamed()
    {
        StandstillWatch watch = BeatingUntil(10);
        BeatFromTo(watch, 70, 71);
        BeatFromTo(watch, 73, 74);

        Assert.AreEqual(Seconds(60), watch.Find(Seconds(74), Seconds(76))?.Duration);
        Assert.AreEqual(Seconds(2), watch.Find(Seconds(86), Seconds(76))?.Duration);
    }

    [TestMethod]
    public void ManyStandstillsInARowAreKeptInMindWithoutAnEnd()
    {
        var watch = new StandstillWatch();
        for (int second = 0; second <= 10_000; second++)
        {
            watch.Beat(Seconds(second));
        }

        Assert.AreEqual(Seconds(1), watch.Find(Seconds(10_000), Seconds(10_000))?.Duration);
    }

    [TestMethod]
    public void WithoutAnyBeatNothingIsKnown() =>
        Assert.IsNull(new StandstillWatch().Find(Seconds(0), Seconds(1000)));

    [DataTestMethod]
    [DataRow(0.6, "0.6 s")]
    [DataRow(9.94, "9.9 s")]
    [DataRow(9.96, "10 s")]
    [DataRow(29.2, "29 s")]
    [DataRow(59.7, "1 min")]
    [DataRow(120.25, "2 min")]
    [DataRow(3599, "1 h")]
    [DataRow(7800, "2 h 10 min")]
    [DataRow(28800, "8 h")]
    [DataRow(180000, "50 h")]
    public void TheDurationIsNamedInWords(double seconds, string expected) =>
        Assert.AreEqual(expected, LockExcuse.InWords(Seconds(seconds)));

    /// <summary>
    /// The only test that waits for real time: the beat comes from a thread of its own for as
    /// long as the service runs, and the thread is gone once it has closed.
    /// </summary>
    [TestMethod]
    public async Task TheRealBeatLastsAsLongAsTheService()
    {
        using var clock = new ObservedClock();
        var telemetry = new FakeRuntimeTelemetry(new VirtualRuntimeClock());
        var runtime = new BladeRuntime(
            telemetry,
            telemetry,
            new RazerRuntimeHardwareController(new RazerClient(new StatefulPerformanceTransport(
                RazerPerformanceMode.Balanced,
                RazerCpuPerformanceLevel.Low,
                RazerGpuPerformanceLevel.Low))),
            new SharedTestOwnershipGate(),
            clock);
        try
        {
            Assert.IsNull(clock.Thread, "Nothing beats before the service has started.");
            Assert.IsTrue(runtime.InitializeHost());

            Assert.IsTrue(clock.ThreeBeats.Wait(TimeSpan.FromSeconds(30)), "No beat arrived.");
            Assert.AreEqual(TimeSpan.FromMilliseconds(250), clock.Interval);
            Assert.AreNotSame(Thread.CurrentThread, clock.Thread);
            Assert.IsTrue(clock.Thread!.IsAlive);
            Assert.IsTrue(clock.Thread.IsBackground);
            Assert.IsFalse(clock.Thread.IsThreadPoolThread);
            Assert.AreEqual(ThreadPriority.Normal, clock.Thread.Priority);
        }
        finally
        {
            await runtime.DisposeAsync();
        }

        Assert.IsFalse(clock.Thread!.IsAlive, "The thread is gone.");
    }

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);

    private static StandstillWatch BeatingUntil(double end)
    {
        var watch = new StandstillWatch();
        BeatFromTo(watch, 0, end);
        return watch;
    }

    private static void BeatFromTo(StandstillWatch watch, double start, double end)
    {
        for (double at = start; at <= end; at += 0.25)
        {
            watch.Beat(Seconds(at));
        }
    }

    /// <summary>The real clock, with a look at the thread that beats.</summary>
    private sealed class ObservedClock : IRuntimeClock, IDisposable
    {
        private readonly SystemRuntimeClock _clock = new();

        internal CountdownEvent ThreeBeats { get; } = new(3);

        internal Thread? Thread { get; private set; }

        internal TimeSpan Interval { get; private set; }

        public DateTimeOffset UtcNow => _clock.UtcNow;

        public TimeSpan MonotonicNow => _clock.MonotonicNow;

        public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
            _clock.DelayAsync(delay, cancellationToken);

        public IDisposable StartBeat(TimeSpan interval, Action beat)
        {
            Interval = interval;
            return _clock.StartBeat(interval, () =>
            {
                Thread = Thread.CurrentThread;
                beat();
                if (!ThreeBeats.IsSet)
                {
                    _ = ThreeBeats.Signal();
                }
            });
        }

        public void Dispose() => ThreeBeats.Dispose();
    }
}
