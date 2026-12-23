using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

/// <summary>
/// A gap long enough to be a sleep is dropped, and anything shorter is still caught up.
/// </summary>
/// <remarks>
/// The monotonic clock keeps counting while the machine sleeps, so after eight hours the
/// absolute schedule was 57,600 cycles behind and ran them back to back. Each of those reads the
/// hardware, and none of them is about a moment that still exists.
/// </remarks>
[TestClass]
public sealed class SchedulerLongGapTests
{
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Work = TimeSpan.FromMilliseconds(50);

    [TestMethod]
    [DataRow(10, DisplayName = "10 minutes")]
    [DataRow(60, DisplayName = "60 minutes")]
    [DataRow(480, DisplayName = "8 hours")]
    public async Task ASleepBetweenCyclesIsFollowedByOneCycleAndThenTheNormalPeriod(int minutes)
    {
        TimeSpan gap = TimeSpan.FromMinutes(minutes);
        Run run = await RunWithSleepWhileWaiting(gap);

        // Two cycles before the gap, the one that was waiting through it, then the usual pace.
        CollectionAssert.AreEqual(
            new[] { Period, gap + Period, Work + Period, Period, Period },
            run.Intervals);

        // Due at 1.5 s, 2 s and so on, up to the end of the cycle that ran late.
        Assert.AreEqual(gap.Ticks / Period.Ticks, run.Metrics.SkippedDeadlines);
    }

    [TestMethod]
    public async Task ASleepDuringACycleIsFollowedByTheNormalPeriod()
    {
        Run run = await RunWithSecondCycleTaking(TimeSpan.FromHours(8));

        CollectionAssert.AreEqual(
            new[] { Period, TimeSpan.FromHours(8) + Period, Period, Period, Period },
            run.Intervals);
        Assert.AreEqual(
            TimeSpan.FromHours(8).Ticks / Period.Ticks,
            run.Metrics.SkippedDeadlines);
    }

    /// <summary>Exactly at the threshold the loop still catches up, as it always has.</summary>
    [TestMethod]
    public async Task TwoSecondsLateIsStillCaughtUp()
    {
        // The second cycle starts at 0.5 s, so the next deadline is 1 s and this ends at 3 s.
        Run run = await RunWithSecondCycleTaking(TimeSpan.FromMilliseconds(2500));

        CollectionAssert.AreEqual(
            new[] { Period, TimeSpan.FromMilliseconds(2500), Work, Work, Work },
            run.Intervals);
        Assert.AreEqual(0, run.Metrics.SkippedDeadlines);
    }

    [TestMethod]
    public async Task JustOverTwoSecondsLateIsDropped()
    {
        TimeSpan taken = TimeSpan.FromMilliseconds(2501);
        Run run = await RunWithSecondCycleTaking(taken);

        CollectionAssert.AreEqual(
            new[] { Period, taken + Period, Period, Period, Period },
            run.Intervals);

        // 1, 1.5, 2, 2.5 and 3 s had all passed.
        Assert.AreEqual(5, run.Metrics.SkippedDeadlines);
    }

    [TestMethod]
    public async Task DroppedDeadlinesAddUpAcrossGaps()
    {
        var clock = new VirtualRuntimeClock();
        var scheduler = new DeadlineScheduler(clock, Period);

        await scheduler.RunAsync(
            (cycle, _) =>
            {
                clock.Advance(cycle.Sequence is 2 or 4 ? TimeSpan.FromMinutes(1) : Work);
                return ValueTask.FromResult(true);
            },
            CancellationToken.None,
            maximumCycles: 6);

        Assert.AreEqual(240, scheduler.Metrics.SkippedDeadlines);
    }

    /// <summary>
    /// Lateness that builds up over several slow cycles is dropped at the same point as one
    /// long gap: past two seconds the backlog is not worth replaying whatever caused it.
    /// </summary>
    [TestMethod]
    public async Task LatenessBuiltUpByConsecutiveSlowCyclesIsDroppedToo()
    {
        var clock = new VirtualRuntimeClock();
        var scheduler = new DeadlineScheduler(clock, Period);
        var starts = new List<TimeSpan>();

        await scheduler.RunAsync(
            (cycle, _) =>
            {
                starts.Add(cycle.Start);
                clock.Advance(TimeSpan.FromMilliseconds(1200));
                return ValueTask.FromResult(true);
            },
            CancellationToken.None,
            maximumCycles: 4);

        // 0.7, 1.4 and then 2.1 s behind.
        CollectionAssert.AreEqual(
            new[] { 0d, 1200d, 2400d, 4100d },
            starts.Select(value => value.TotalMilliseconds).ToArray());
        Assert.AreEqual(5, scheduler.Metrics.SkippedDeadlines);
    }

    /// <summary>A session that ends had no schedule left to miss.</summary>
    [TestMethod]
    public async Task ALoopThatStopsAfterAGapReportsNothingSkipped()
    {
        var clock = new VirtualRuntimeClock();
        var scheduler = new DeadlineScheduler(clock, Period);

        await scheduler.RunAsync(
            (_, _) =>
            {
                clock.Advance(TimeSpan.FromMinutes(10));
                return ValueTask.FromResult(false);
            },
            CancellationToken.None);

        Assert.AreEqual(1, scheduler.Metrics.CompletedCycles);
        Assert.AreEqual(0, scheduler.Metrics.SkippedDeadlines);
    }

    private static Task<Run> RunWithSleepWhileWaiting(TimeSpan gap) =>
        RunSixCycles(new SleepingClock(sleepOnDelay: 2, gap), _ => Work);

    private static Task<Run> RunWithSecondCycleTaking(TimeSpan taken) =>
        RunSixCycles(
            new SleepingClock(sleepOnDelay: 0, TimeSpan.Zero),
            sequence => sequence == 2 ? taken : Work);

    private static async Task<Run> RunSixCycles(
        SleepingClock clock,
        Func<long, TimeSpan> workFor)
    {
        var scheduler = new DeadlineScheduler(clock, Period);
        var starts = new List<TimeSpan>();
        await scheduler.RunAsync(
            (cycle, _) =>
            {
                starts.Add(cycle.Start);
                clock.Advance(workFor(cycle.Sequence));
                return ValueTask.FromResult(true);
            },
            CancellationToken.None,
            maximumCycles: 6);
        return new Run(
            starts.Zip(starts.Skip(1), (first, second) => second - first).ToArray(),
            scheduler.Metrics);
    }

    private sealed record Run(TimeSpan[] Intervals, SchedulerMetrics Metrics);

    /// <summary>A clock whose chosen wait ends long after it was meant to.</summary>
    private sealed class SleepingClock(int sleepOnDelay, TimeSpan gap) : IRuntimeClock
    {
        private int _delays;

        public DateTimeOffset UtcNow => DateTimeOffset.UnixEpoch + MonotonicNow;

        public TimeSpan MonotonicNow { get; private set; }

        public ValueTask DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            Advance(++_delays == sleepOnDelay ? delay + gap : delay);
            return ValueTask.CompletedTask;
        }

        public IDisposable StartBeat(TimeSpan interval, Action beat) =>
            throw new NotSupportedException("The scheduler keeps no beat.");

        internal void Advance(TimeSpan duration) => MonotonicNow += duration;
    }
}
