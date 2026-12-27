using System.Diagnostics;
using BladeControl.Stress.Cpu;

namespace BladeControl.Stress.Tests.Cpu;

/// <summary>
/// Real threads, real work, the real Windows: on at most two cores and for a moment. Times are
/// written down, because another machine may be slower; only a whole second fails.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CpuOnThisMachineTests
{
    private static readonly TimeSpan TooLong = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void WindowsNamesTheCores()
    {
        IReadOnlyList<CpuCore>? cores = new WindowsCpuPlatform().ReadCores();

        Assert.IsNotNull(cores);
        TestContext.WriteLine(string.Join(Environment.NewLine, cores));
        Assert.IsNotNull(CpuPlaces.Choose(cores));
        using CpuStressLoad load = new();
        Assert.IsNull(load.WhyNotPossible());
    }

    [TestMethod]
    public void AThreadGetsItsPriorityAndItsPlace()
    {
        bool before = true;
        bool after = false;
        bool pinned = false;
        int processor = -1;
        var windows = new WindowsCpuPlatform();
        CpuPlace place = CpuPlaces.Choose(windows.ReadCores()!)![^1];
        var thread = new Thread(() =>
        {
            before = windows.HasLowestPriority();
            windows.LowerPriority();
            after = windows.HasLowestPriority();
            pinned = windows.Pin(place);
            processor = Thread.GetCurrentProcessorId();
        });
        thread.Start();
        Assert.IsTrue(thread.Join(Patience));

        Assert.IsFalse(before);
        Assert.IsTrue(after);
        Assert.IsTrue(pinned);
        TestContext.WriteLine($"Wanted {place}, was on processor {processor}.");
    }

    [TestMethod]
    public void ItWorksAndIsGoneAfterAStop()
    {
        using var load = new CpuStressLoad(
            new FewCores(2), CpuWork.ForThisProcessor(), TimeProvider.System);
        load.Start(Patience);
        KeepAllowingUntil(load, 100, () => load.Report.WorkDone >= 200);

        long stop = Stopwatch.GetTimestamp();
        load.RequestStop();
        TimeSpan returned = Stopwatch.GetElapsedTime(stop);
        bool gone = load.WaitUntilGone(Patience);
        TimeSpan took = Stopwatch.GetElapsedTime(stop);

        TestContext.WriteLine(
            $"RequestStop returned after {returned.TotalMilliseconds:F3} ms, "
            + $"the load was gone after {took.TotalMilliseconds:F3} ms. {load.Report}");
        Assert.IsTrue(gone);
        Assert.IsNull(load.Report.Fault);
        Assert.IsTrue(took < TooLong, $"It took {took}.");
    }

    [TestMethod]
    public void AStopEndsARealPause()
    {
        using var stop = new ManualResetEvent(false);
        using var pausing = new ManualResetEvent(false);
        long ended = 0;
        var thread = new Thread(() =>
        {
            using ICpuPause pause = new WindowsCpuPlatform().CreatePause(stop);
            _ = pausing.Set();
            pause.Wait(TimeSpan.FromMinutes(5));
            ended = Stopwatch.GetTimestamp();
        });
        thread.Start();
        Assert.IsTrue(pausing.WaitOne(Patience));

        long told = Stopwatch.GetTimestamp();
        _ = stop.Set();
        Assert.IsTrue(thread.Join(Patience));

        TimeSpan took = Stopwatch.GetElapsedTime(told, ended);
        TestContext.WriteLine($"The pause ended {took.TotalMilliseconds:F3} ms after the stop.");
        Assert.IsTrue(took < TooLong, $"It took {took}.");
    }

    [TestMethod]
    public void HowExactPausesAreIsOnlyWrittenDown()
    {
        using var stop = new ManualResetEvent(false);
        using ICpuPause pause = new WindowsCpuPlatform().CreatePause(stop);
        foreach (int milliseconds in new[] { 1, 10, 36 })
        {
            TimeSpan wanted = TimeSpan.FromMilliseconds(milliseconds);
            TimeSpan longest = TimeSpan.Zero;
            TimeSpan sum = TimeSpan.Zero;
            const int Pauses = 10;
            for (int index = 0; index < Pauses; index++)
            {
                long start = Stopwatch.GetTimestamp();
                pause.Wait(wanted);
                TimeSpan took = Stopwatch.GetElapsedTime(start);
                sum += took;
                longest = took > longest ? took : longest;
            }

            TestContext.WriteLine(
                $"Wanted {milliseconds} ms: {sum.TotalMilliseconds / Pauses:F3} ms on average, "
                + $"{longest.TotalMilliseconds:F3} ms at most.");
        }
    }

    [TestMethod]
    public void WhileItRunsAThreadCreatesNothing()
    {
        var platform = new FewCores(1);
        long first = -1;
        long last = -1;
        var work = new WatchedCpuWork(() =>
        {
            // The first rounds may still set something up in .NET itself.
            if (first < 0 && platform.Pauses >= 5)
            {
                first = GC.GetAllocatedBytesForCurrentThread();
            }
            else if (last < 0 && platform.Pauses >= 15)
            {
                Volatile.Write(ref last, GC.GetAllocatedBytesForCurrentThread());
            }
        });
        using var load = new CpuStressLoad(platform, work, TimeProvider.System);
        load.Start(Patience);
        KeepAllowingUntil(load, 50, () => Volatile.Read(ref last) >= 0);
        load.RequestStop();
        Assert.IsTrue(load.WaitUntilGone(Patience));

        Assert.AreEqual(first, last);
    }

    [TestMethod]
    public void HowMuchWorkAStrengthGivesIsOnlyWrittenDown()
    {
        foreach (int strength in new[] { 10, 50, 100 })
        {
            using var load = new CpuStressLoad(
                new FewCores(1), CpuWork.ForThisProcessor(), TimeProvider.System);
            load.Start(Patience);
            long start = Stopwatch.GetTimestamp();
            KeepAllowingUntil(
                load, strength, () => Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(0.4));
            StressLoadReport report = load.Report;
            load.RequestStop();
            Assert.IsTrue(load.WaitUntilGone(Patience));
            Assert.IsNull(load.Report.Fault);
            TestContext.WriteLine($"Strength {strength}: {report.WorkDone} blocks in 0.4 s.");
        }
    }

    private static void KeepAllowingUntil(CpuStressLoad load, int strength, Func<bool> enough)
    {
        long start = Stopwatch.GetTimestamp();
        while (!enough())
        {
            Assert.IsNull(load.Report.Fault);
            Assert.IsTrue(Stopwatch.GetElapsedTime(start) < Patience, "It never came.");
            load.Allow(strength);
            Thread.Sleep(5);
        }
    }
}
