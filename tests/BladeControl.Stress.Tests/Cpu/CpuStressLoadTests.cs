using BladeControl.Stress.Cpu;

namespace BladeControl.Stress.Tests.Cpu;

/// <summary>When the threads work and when they end, with pretend work and a clock that stands still.</summary>
[TestClass]
public sealed class CpuStressLoadTests
{
    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(1);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    // Only for a test that would otherwise hang. No result depends on it.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly ManualClock _clock = new();

    [TestMethod]
    public void WithoutAPermissionNothingWorks()
    {
        var platform = new PretendCpuPlatform();
        var work = new PretendCpuWork();
        using CpuStressLoad load = Started(platform, work);

        WaitForPausesOfEach(platform, 5);

        Assert.AreEqual(0, work.Runs);
        Assert.AreEqual(new StressLoadReport(null, 0, null), load.Report);
        End(load);
    }

    [TestMethod]
    public void APermissionRunsOutAfterOneSecondAndANewOneCounts()
    {
        var platform = new PretendCpuPlatform();
        var work = new PretendCpuWork();
        using CpuStressLoad load = Started(platform, work);

        load.Allow(100);
        WaitForWork(work, 10);
        _clock.Advance(LoadPermission.Lasts - OneTick);
        WaitForWork(work, 10);

        _clock.Advance(OneTick);
        AssertRests(platform, work);
        Assert.IsFalse(load.WaitUntilGone(TimeSpan.Zero));

        load.Allow(100);
        WaitForWork(work, 10);
        End(load);
    }

    [TestMethod]
    public void EveryThreadEndsByItselfAtTheDeadline()
    {
        var work = new PretendCpuWork();
        using CpuStressLoad load = Started(new PretendCpuPlatform(), work);
        _clock.Advance(FiveMinutes - OneTick);
        load.Allow(100);
        WaitForWork(work, 10);
        Assert.IsFalse(load.WaitUntilGone(TimeSpan.Zero));

        _clock.Advance(OneTick);

        Assert.IsTrue(load.WaitUntilGone(Patience));
        Assert.IsNull(load.Report.Fault);
    }

    [TestMethod]
    public void AStopEndsAPauseAtOnce()
    {
        var platform = new PretendCpuPlatform { PausesOnlyEndByStop = true };
        using CpuStressLoad load = Started(platform, new PretendCpuWork());
        WaitUntil(() => platform.PausesOfEach() is [1, 1]);
        Assert.IsFalse(load.WaitUntilGone(TimeSpan.Zero));

        load.RequestStop();

        Assert.IsTrue(load.WaitUntilGone(Patience));
        load.RequestStop();
    }

    [TestMethod]
    public void AWrongResultIsAFaultAndEndsAllThreads()
    {
        using CpuStressLoad load = Started(
            new PretendCpuPlatform(), new PretendCpuWork { WrongFrom = 10 });
        load.Allow(100);

        Assert.IsTrue(load.WaitUntilGone(Patience));
        Assert.AreEqual("The processor calculated a wrong result under load.", load.Report.Fault);
    }

    [TestMethod]
    public void AnErrorInTheWorkOrAPauseIsAFaultAndEndsAllThreads()
    {
        using CpuStressLoad inWork = Started(
            new PretendCpuPlatform(), new PretendCpuWork { ThrowsFrom = 10 });
        inWork.Allow(100);
        Assert.IsTrue(inWork.WaitUntilGone(Patience));
        StringAssert.Contains(inWork.Report.Fault, "The pretend work failed.");

        using CpuStressLoad inPause = Started(
            new PretendCpuPlatform { PauseThrows = true }, new PretendCpuWork());
        Assert.IsTrue(inPause.WaitUntilGone(Patience));
        StringAssert.Contains(inPause.Report.Fault, "The pretend pause failed.");
    }

    [TestMethod]
    public void EveryThreadReadsItsPriorityBackBeforeAnyBlock()
    {
        var platform = new PretendCpuPlatform { Cores = InventedCores.Laptop() };
        int blocks = 0;
        var work = new PretendCpuWork
        {
            OnRun = () =>
            {
                if (Interlocked.Exchange(ref blocks, 1) == 0)
                {
                    platform.Note("block");
                }
            }
        };
        using CpuStressLoad load = Started(platform, work);
        load.Allow(100);
        WaitForWork(work, 10);
        End(load);

        (int Thread, string What)[] steps = [.. platform.Steps];
        Assert.AreEqual("full speed", steps[0].What);
        (int Thread, string What)[] before =
            [.. steps.Skip(1).TakeWhile(step => step.What != "block")];
        Assert.AreEqual(24, before.Select(step => step.Thread).Distinct().Count());
        foreach (IGrouping<int, (int Thread, string What)> thread in before.GroupBy(step => step.Thread))
        {
            CollectionAssert.AreEqual(
                new[] { "lower priority", "read priority", "pin" },
                thread.Select(step => step.What).ToArray());
        }
    }

    [TestMethod]
    public void WhenWindowsRefusesSomethingNoBlockIsCalculated()
    {
        foreach (PretendCpuPlatform platform in new[]
        {
            new PretendCpuPlatform { PriorityWorks = false },
            new PretendCpuPlatform { PinThatFails = 2 },
            new PretendCpuPlatform { FullSpeedWorks = false },
            new PretendCpuPlatform { Cores = null },
            new PretendCpuPlatform { Cores = [] }
        })
        {
            var work = new PretendCpuWork();
            using CpuStressLoad load = Started(platform, work);
            load.Allow(100);

            Assert.IsTrue(load.WaitUntilGone(Patience));
            Assert.IsNotNull(load.Report.Fault);
            Assert.AreEqual(0, work.Runs);
        }
    }

    [TestMethod]
    public void AMachineWithoutAnAnswerFromWindowsCannotCarryIt()
    {
        var silent = new PretendCpuPlatform { Cores = null };
        using CpuStressLoad not = new(silent, new PretendCpuWork(), _clock);
        Assert.AreEqual("Windows does not say which cores this processor has.", not.WhyNotPossible());

        var answering = new PretendCpuPlatform();
        using CpuStressLoad possible = new(answering, new PretendCpuWork(), _clock);
        Assert.IsNull(possible.WhyNotPossible());
        Assert.AreEqual(0, answering.Steps.Count);
    }

    [TestMethod]
    public void ItStartsOnlyOnceAndNotAfterAStop()
    {
        using CpuStressLoad load = Started(new PretendCpuPlatform(), new PretendCpuWork());
        Assert.ThrowsException<InvalidOperationException>(() => load.Start(FiveMinutes));
        End(load);

        var platform = new PretendCpuPlatform();
        using CpuStressLoad stopped = new(platform, new PretendCpuWork(), _clock);
        stopped.RequestStop();
        stopped.Start(FiveMinutes);
        stopped.Allow(100);
        Assert.IsTrue(stopped.WaitUntilGone(TimeSpan.Zero));
        Assert.AreEqual(0, platform.Steps.Count);
    }

    [TestMethod]
    public void TheReportSaysHowMuchAndHowLongAgo()
    {
        var platform = new PretendCpuPlatform();
        var work = new PretendCpuWork();
        using CpuStressLoad load = Started(platform, work);
        load.Allow(100);
        WaitForWork(work, 10);
        load.Allow(0);
        AssertRests(platform, work);

        Assert.AreEqual(new StressLoadReport(TimeSpan.Zero, work.Runs, null), load.Report);
        _clock.Advance(TimeSpan.FromSeconds(3));
        Assert.AreEqual(TimeSpan.FromSeconds(3), load.Report.SinceLastWork);
        End(load);
    }

    private CpuStressLoad Started(PretendCpuPlatform platform, PretendCpuWork work)
    {
        var load = new CpuStressLoad(platform, work, _clock);
        Assert.IsTrue(load.WaitUntilGone(TimeSpan.Zero), "Never started is gone.");
        load.Start(FiveMinutes);
        return load;
    }

    private static void End(CpuStressLoad load)
    {
        load.RequestStop();
        Assert.IsTrue(load.WaitUntilGone(Patience));
        Assert.IsNull(load.Report.Fault);
    }

    /// <summary>Lets every thread finish what it had begun, and then sees that no more comes.</summary>
    private static void AssertRests(PretendCpuPlatform platform, PretendCpuWork work)
    {
        // Once a thread has begun a pause it has to ask for the permission again before a block.
        WaitForPausesOfEach(platform, 1);
        long runs = work.Runs;
        WaitForPausesOfEach(platform, 5);
        Assert.AreEqual(runs, work.Runs);
    }

    private static void WaitForWork(PretendCpuWork work, long more)
    {
        long wanted = work.Runs + more;
        WaitUntil(() => work.Runs >= wanted);
    }

    private static void WaitForPausesOfEach(PretendCpuPlatform platform, long more)
    {
        WaitUntil(() => platform.PausesOfEach().Length == platform.Cores!.Count);
        long[] before = platform.PausesOfEach();
        WaitUntil(() => platform.PausesOfEach().Zip(before).All(
            pauses => pauses.First >= pauses.Second + more));
    }

    private static void WaitUntil(Func<bool> condition) =>
        Assert.IsTrue(SpinWait.SpinUntil(condition, Patience), "It never came.");
}
