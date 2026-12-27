using System.Diagnostics;
using System.Runtime.Intrinsics.X86;
using BladeControl.Stress.Cpu;

namespace BladeControl.Stress.Tests.Cpu;

/// <summary>The calculation is right to the last bit, and it stays work.</summary>
[TestClass]
public sealed class CpuWorkTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(37)]
    [DataRow(1_000)]
    public void BothWaysEqualAPlainLoopBitForBit(int steps)
    {
        Assert.AreEqual(PlainLoop(steps, fused: false), CpuWork.RunPlain(steps));
        RequireFma();
        Assert.AreEqual(PlainLoop(steps, fused: true), CpuWork.RunFused(steps));
    }

    [TestMethod]
    public void TheWrittenResultsAreThoseOfAPlainLoop()
    {
        ulong fused = PlainLoop(CpuWork.StepsPerBlock, fused: true);
        ulong plain = PlainLoop(CpuWork.StepsPerBlock, fused: false);
        TestContext.WriteLine($"Fused 0x{fused:X16}, plain 0x{plain:X16}");

        Assert.AreEqual(
            $"0x{fused:X16} 0x{plain:X16}",
            $"0x{CpuWork.FusedResult:X16} 0x{CpuWork.PlainResult:X16}");
    }

    [TestMethod]
    public void ABlockGivesTheWrittenResult()
    {
        CpuWork plain = CpuWork.Plain();
        Assert.AreEqual(CpuWork.PlainResult, plain.Expected);
        Assert.AreEqual(plain.Expected, plain.Run());

        CpuWork strongest = CpuWork.ForThisProcessor();
        Assert.AreEqual(
            Fma.IsSupported ? CpuWork.FusedResult : CpuWork.PlainResult, strongest.Expected);
        Assert.AreEqual(strongest.Expected, strongest.Run());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void TheNumbersNeverSettleNorBecomeZeroOrTiny(bool fused)
    {
        const int Last = 100;
        int columns = CpuWork.Rows * (fused ? CpuWork.FusedWidth : CpuWork.PlainWidth);
        var seen = new HashSet<double>[columns];
        for (int column = 0; column < columns; column++)
        {
            seen[column] = [];
        }

        _ = PlainLoop(
            CpuWork.StepsPerBlock,
            fused,
            (step, column, x) =>
            {
                if (!double.IsNormal(x) || Math.Abs(x) > 1)
                {
                    Assert.Fail($"Step {step}, number {column} is {x:R}.");
                }

                if (step >= CpuWork.StepsPerBlock - Last)
                {
                    _ = seen[column].Add(x);
                }
            });

        Assert.IsTrue(seen.All(values => values.Count == Last));
    }

    [TestMethod]
    public void HowLongABlockTakesIsOnlyWrittenDown()
    {
        foreach ((string name, CpuWork work) in new[]
        {
            ("Strongest", CpuWork.ForThisProcessor()),
            ("Plain", CpuWork.Plain())
        })
        {
            const int Blocks = 100;
            long start = Stopwatch.GetTimestamp();
            for (int block = 0; block < Blocks; block++)
            {
                _ = work.Run();
            }

            double each = Stopwatch.GetElapsedTime(start).TotalMilliseconds / Blocks;
            TestContext.WriteLine($"{name}: {each:F3} ms for a block. FMA: {Fma.IsSupported}");
        }
    }

    private static void RequireFma()
    {
        if (!Fma.IsSupported)
        {
            Assert.Inconclusive("This machine has no FMA.");
        }
    }

    /// <summary>The same calculation, one number after the other.</summary>
    private static ulong PlainLoop(int steps, bool fused, Action<int, int, double>? look = null)
    {
        int columns = CpuWork.Rows * (fused ? CpuWork.FusedWidth : CpuWork.PlainWidth);
        ReadOnlySpan<double> factors = CpuWork.FactorTable;
        double[] x = CpuWork.StartNumbers[..columns].ToArray();
        int at = 0;
        for (int step = 0; step < steps; step++)
        {
            for (int column = 0; column < columns; column++)
            {
                double ax = factors[at + column] * x[column];
                x[column] = fused
                    ? Math.FusedMultiplyAdd(-ax, x[column], 1.0)
                    : 1.0 - (ax * x[column]);
                look?.Invoke(step, column, x[column]);
            }

            at = (at + columns) & CpuWork.TableMask;
        }

        ulong bits = 0;
        foreach (double number in x)
        {
            bits ^= BitConverter.DoubleToUInt64Bits(number);
        }

        return bits;
    }
}
