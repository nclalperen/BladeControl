using System.Diagnostics;
using BladeControl.Stress.Gpu;

namespace BladeControl.Stress.Tests.Gpu;

/// <summary>
/// The real program, on Windows' software card and very small. It equals a calculation in C#.
/// </summary>
/// <remarks>
/// This also shows that every position in <see cref="Direct3DNative"/> that the load uses is right.
/// </remarks>
[TestClass]
public sealed class HeatProgramTests
{
    // Only ends a test that hangs. How fast the machine is does not matter.
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(60);

    public TestContext TestContext { get; set; } = null!;

    [DataTestMethod]
    [DataRow(4096, 64, 8, DisplayName = "one filling, memory read once")]
    [DataRow(4096, 16, 40, DisplayName = "memory read three times")]
    [DataRow(512 * 1024, 16, 8, DisplayName = "two fillings")]
    public void TheSoftwareCardCalculatesWhatCSharpCalculates(int values, int groups, int rounds)
    {
        var size = new HeatWorkSize(values, groups, rounds);

        float[] results = RunOnSoftwareCard(size);

        float[] expected = Calculate(size);
        Assert.AreEqual(expected.Length, results.Length);
        float worst = expected.Zip(results, (mine, its) => Math.Abs(mine - its)).Max();
        TestContext.WriteLine($"Largest difference: {worst}");
        Assert.IsTrue(worst < 1e-4f, $"The largest difference is {worst}.");
        Assert.IsTrue(expected.Distinct().Count() > expected.Length * 0.9);
    }

    [TestMethod]
    public void EveryRoundCounts()
    {
        float[] eight = RunOnSoftwareCard(new HeatWorkSize(4096, 4, 8));
        float[] nine = RunOnSoftwareCard(new HeatWorkSize(4096, 4, 9));

        int different = eight.Zip(nine, (a, b) => Math.Abs(a - b) > 1e-3f).Count(d => d);
        Assert.IsTrue(different > eight.Length * 0.9, $"{different} of {eight.Length}");
    }

    [TestMethod]
    public void TheCompilerHasNothingToSay()
    {
        using Direct3DDevice device = Direct3DDevice.OpenSoftwareCard(new HeatWorkSize(64, 1, 1));

        Assert.AreEqual("", device.CompilerRemarks);
        Assert.IsNull(device.WhyLost());
    }

    [TestMethod]
    public void TheCardTakesNoThirdPieceAndNoneThatIsTooLarge()
    {
        using Direct3DDevice device = Direct3DDevice.OpenSoftwareCard(new HeatWorkSize(64, 2, 1));
        _ = Assert.ThrowsException<ArgumentOutOfRangeException>(() => device.Work(3));
        _ = Assert.ThrowsException<ArgumentOutOfRangeException>(() => device.Work(0));

        device.Fill(0);
        device.Work(1);
        _ = Assert.ThrowsException<InvalidOperationException>(() => device.Work(1));

        Assert.IsTrue(device.WaitForOldest(Generous));
        device.Work(1);
        Assert.IsTrue(device.WaitForOldest(Generous));
        Assert.IsTrue(device.WaitForOldest(Generous));
        _ = Assert.ThrowsException<InvalidOperationException>(() => device.WaitForOldest(Generous));
    }

    [DataTestMethod]
    [DataRow(64, 65_536, 1)]
    [DataRow(64, 1, 2049)]
    [DataRow(100, 1, 1)]
    [DataRow(32, 1, 1)]
    public void NothingLargerThanTheLimitsIsPrepared(int values, int groups, int rounds) =>
        _ = Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            Direct3DDevice.OpenSoftwareCard(new HeatWorkSize(values, groups, rounds)));

    [TestMethod]
    public void TheLimitOfRoundsIsTheSameInTheProgramItself()
    {
        StringAssert.Contains(
            HeatProgram.Source, $"static const uint MostRounds = {HeatProgram.MostRounds};");
        StringAssert.Contains(
            HeatProgram.Source, $"[numthreads({HeatProgram.ThreadsPerGroup}, 1, 1)]");
    }

    [TestMethod]
    public void TheWholeLoadRunsOnTheSoftwareCard()
    {
        // The clock stands still, so nothing here depends on how fast the machine is.
        var cards = new PretendGraphicsCards(() =>
            new PatientDevice(Direct3DDevice.OpenSoftwareCard(new HeatWorkSize(4096, 16, 8))));
        using var load = new GraphicsStressLoad(cards, Cards.Watched, new ManualClock());
        load.Start(TimeSpan.FromMinutes(1));
        load.Allow(100);

        bool worked = SpinWait.SpinUntil(
            () => load.Report.WorkDone >= 10 || load.Report.Fault is not null, Generous);
        load.RequestStop();
        var stopping = Stopwatch.StartNew();
        bool gone = load.WaitUntilGone(Generous);

        TestContext.WriteLine($"Gone {stopping.Elapsed.TotalMilliseconds:F1} ms after the stop.");
        Assert.IsNull(load.Report.Fault);
        Assert.IsTrue(worked);
        Assert.IsTrue(gone);
    }

    private float[] RunOnSoftwareCard(HeatWorkSize size)
    {
        using Direct3DDevice device = Direct3DDevice.OpenSoftwareCard(size);
        var time = Stopwatch.StartNew();
        for (int piece = 0; piece < device.FillPieces; piece++)
        {
            device.Fill(piece);
            Assert.IsTrue(device.WaitForOldest(Generous));
        }

        device.Work(size.MostGroups);
        Assert.IsTrue(device.WaitForOldest(Generous));
        TestContext.WriteLine($"{device.FillPieces} fillings and one piece: {time.Elapsed}");
        Assert.IsNull(device.WhyLost());
        return device.ReadResults(size.MostGroups * HeatProgram.ThreadsPerGroup);
    }

    /// <summary>The same calculation as in <see cref="HeatProgram.Source"/>, for every thread.</summary>
    private static float[] Calculate(HeatWorkSize size)
    {
        int threads = size.MostGroups * HeatProgram.ThreadsPerGroup;
        var results = new float[threads * 4];
        uint mask = (uint)size.SourceValues - 1;
        for (int thread = 0; thread < threads; thread++)
        {
            for (int part = 0; part < 4; part++)
            {
                results[(thread * 4) + part] = CalculateOne((uint)thread, (uint)part, mask, size.Rounds);
            }
        }

        return results;
    }

    private static float CalculateOne(uint thread, uint part, uint mask, int rounds)
    {
        unchecked
        {
            uint at = thread * 2654435761u;
            var a = new float[4];
            var b = new float[4];
            for (uint pair = 0; pair < 4; pair++)
            {
                a[pair] = Memory(at + (2 * pair), part, mask);
                b[pair] = Memory(at + (2 * pair) + 1, part, mask);
            }

            for (int round = 0; round < rounds; round++)
            {
                for (int pair = 0; pair < 4; pair++)
                {
                    a[pair] += b[pair] * HeatProgram.Turn;
                    b[pair] -= a[pair] * HeatProgram.Turn;
                }

                if (round % 16 == 0)
                {
                    at = (at * 1664525u) + 1013904223u;
                    a[0] += Memory(at, part, mask) * HeatProgram.Mix;
                }
            }

            return a.Sum() + b.Sum();
        }
    }

    private static float Memory(uint at, uint part, uint mask)
    {
        unchecked
        {
            uint x = ((at & mask) * 4) + part;
            x = (x * 1664525u) + 1013904223u;
            x ^= x >> 15;
            x *= 2654435761u;
            x ^= x >> 13;
            return ((x >> 8) * (1f / 8388608f)) - 1f;
        }
    }

    /// <summary>Waits longer than the load would, because a busy test machine is not a hung card.</summary>
    private sealed class PatientDevice(IGraphicsDevice inner) : IGraphicsDevice
    {
        public int FillPieces => inner.FillPieces;

        public int MostGroups => inner.MostGroups;

        public void Fill(int piece) => inner.Fill(piece);

        public void Work(int groups) => inner.Work(groups);

        public bool WaitForOldest(TimeSpan atMost) =>
            inner.WaitForOldest(atMost > TimeSpan.Zero ? Generous : TimeSpan.Zero);

        public string? WhyLost() => inner.WhyLost();

        public void Dispose() => inner.Dispose();
    }
}
