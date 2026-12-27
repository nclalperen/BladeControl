using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace BladeControl.Stress.Cpu;

/// <summary>One short block of calculation, always the same, whose right result is known.</summary>
internal interface ICpuWork
{
    /// <summary>What <see cref="Run"/> returns when the processor calculates rightly.</summary>
    ulong Expected { get; }

    /// <summary>Calculates one block. Used by all threads at once; creates nothing.</summary>
    ulong Run();
}

/// <summary>
/// Keeps the calculating units of one core busy with <c>x = 1 - (a * x) * x</c>.
/// </summary>
/// <remarks>
/// <para>With <c>a</c> between 1.90 and 1.99 the numbers stay between -1 and 1 and never settle.
/// Numbers that become 0, infinite or tiny would let the processor rest parts of itself.</para>
/// <para>Ten independent rows, because each step has to wait for the one before it in its own row
/// only. The table fits into the first cache of a core, so the memory stays free for others.</para>
/// <para>A wrong bit in any step changes all steps after it, so the last numbers are enough to
/// notice it.</para>
/// </remarks>
internal sealed class CpuWork : ICpuWork
{
    /// <summary>
    /// Steps in one block, for about half a millisecond on a loaded core: a fast core needs about
    /// 10 cycles for one step and an efficient core about 20.
    /// </summary>
    internal const int StepsPerBlock = 50_000;

    internal const int Rows = 10;
    internal const int FusedWidth = 4;
    internal const int PlainWidth = 2;

    // The place in the table goes round within 512 numbers; the widest step reads 40 from there.
    internal const int TableMask = 511;

    /// <summary>
    /// The right result of one block. The two ways differ because they round differently. The
    /// tests calculate both again with a plain loop.
    /// </summary>
    internal const ulong FusedResult = 0x801E_1B92_8551_FC10;
    internal const ulong PlainResult = 0x0012_5CDF_BC3E_4D61;

    private static readonly double[] Factors = CreateFactors();
    private static readonly double[] Starts = CreateStarts();

    private readonly bool _fused;

    private CpuWork(bool fused)
    {
        _fused = fused;
        Expected = fused ? FusedResult : PlainResult;

        // Compiles it now and not in the middle of the load. Without a step it does no work.
        _ = Calculate(0);
    }

    public ulong Expected { get; }

    internal static ReadOnlySpan<double> FactorTable => Factors;

    internal static ReadOnlySpan<double> StartNumbers => Starts;

    /// <summary>The strongest work this processor can do.</summary>
    internal static CpuWork ForThisProcessor() => new(Fma.IsSupported);

    /// <summary>The work for a processor without AVX2 and FMA. Every processor can do it.</summary>
    internal static CpuWork Plain() => new(fused: false);

    public ulong Run() => Calculate(StepsPerBlock);

    private ulong Calculate(int steps) => _fused ? RunFused(steps) : RunPlain(steps);

    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    internal static ulong RunFused(int steps)
    {
        ref double a = ref MemoryMarshal.GetArrayDataReference(Factors);
        ref double start = ref MemoryMarshal.GetArrayDataReference(Starts);
        Vector256<double> one = Vector256.Create(1.0);
        Vector256<double> x0 = Vector256.LoadUnsafe(ref start, 0);
        Vector256<double> x1 = Vector256.LoadUnsafe(ref start, 4);
        Vector256<double> x2 = Vector256.LoadUnsafe(ref start, 8);
        Vector256<double> x3 = Vector256.LoadUnsafe(ref start, 12);
        Vector256<double> x4 = Vector256.LoadUnsafe(ref start, 16);
        Vector256<double> x5 = Vector256.LoadUnsafe(ref start, 20);
        Vector256<double> x6 = Vector256.LoadUnsafe(ref start, 24);
        Vector256<double> x7 = Vector256.LoadUnsafe(ref start, 28);
        Vector256<double> x8 = Vector256.LoadUnsafe(ref start, 32);
        Vector256<double> x9 = Vector256.LoadUnsafe(ref start, 36);

        nuint at = 0;
        for (int step = 0; step < steps; step++)
        {
            x0 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at) * x0, x0, one);
            x1 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 4) * x1, x1, one);
            x2 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 8) * x2, x2, one);
            x3 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 12) * x3, x3, one);
            x4 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 16) * x4, x4, one);
            x5 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 20) * x5, x5, one);
            x6 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 24) * x6, x6, one);
            x7 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 28) * x7, x7, one);
            x8 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 32) * x8, x8, one);
            x9 = Fma.MultiplyAddNegated(Vector256.LoadUnsafe(ref a, at + 36) * x9, x9, one);
            at = (at + (Rows * FusedWidth)) & TableMask;
        }

        Vector256<ulong> bits =
            x0.AsUInt64() ^ x1.AsUInt64() ^ x2.AsUInt64() ^ x3.AsUInt64() ^ x4.AsUInt64() ^
            x5.AsUInt64() ^ x6.AsUInt64() ^ x7.AsUInt64() ^ x8.AsUInt64() ^ x9.AsUInt64();
        return bits.GetElement(0) ^ bits.GetElement(1) ^ bits.GetElement(2) ^ bits.GetElement(3);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    internal static ulong RunPlain(int steps)
    {
        ref double a = ref MemoryMarshal.GetArrayDataReference(Factors);
        ref double start = ref MemoryMarshal.GetArrayDataReference(Starts);
        Vector128<double> one = Vector128.Create(1.0);
        Vector128<double> x0 = Vector128.LoadUnsafe(ref start, 0);
        Vector128<double> x1 = Vector128.LoadUnsafe(ref start, 2);
        Vector128<double> x2 = Vector128.LoadUnsafe(ref start, 4);
        Vector128<double> x3 = Vector128.LoadUnsafe(ref start, 6);
        Vector128<double> x4 = Vector128.LoadUnsafe(ref start, 8);
        Vector128<double> x5 = Vector128.LoadUnsafe(ref start, 10);
        Vector128<double> x6 = Vector128.LoadUnsafe(ref start, 12);
        Vector128<double> x7 = Vector128.LoadUnsafe(ref start, 14);
        Vector128<double> x8 = Vector128.LoadUnsafe(ref start, 16);
        Vector128<double> x9 = Vector128.LoadUnsafe(ref start, 18);

        nuint at = 0;
        for (int step = 0; step < steps; step++)
        {
            x0 = one - (Vector128.LoadUnsafe(ref a, at) * x0 * x0);
            x1 = one - (Vector128.LoadUnsafe(ref a, at + 2) * x1 * x1);
            x2 = one - (Vector128.LoadUnsafe(ref a, at + 4) * x2 * x2);
            x3 = one - (Vector128.LoadUnsafe(ref a, at + 6) * x3 * x3);
            x4 = one - (Vector128.LoadUnsafe(ref a, at + 8) * x4 * x4);
            x5 = one - (Vector128.LoadUnsafe(ref a, at + 10) * x5 * x5);
            x6 = one - (Vector128.LoadUnsafe(ref a, at + 12) * x6 * x6);
            x7 = one - (Vector128.LoadUnsafe(ref a, at + 14) * x7 * x7);
            x8 = one - (Vector128.LoadUnsafe(ref a, at + 16) * x8 * x8);
            x9 = one - (Vector128.LoadUnsafe(ref a, at + 18) * x9 * x9);
            at = (at + (Rows * PlainWidth)) & TableMask;
        }

        Vector128<ulong> bits =
            x0.AsUInt64() ^ x1.AsUInt64() ^ x2.AsUInt64() ^ x3.AsUInt64() ^ x4.AsUInt64() ^
            x5.AsUInt64() ^ x6.AsUInt64() ^ x7.AsUInt64() ^ x8.AsUInt64() ^ x9.AsUInt64();
        return bits.GetElement(0) ^ bits.GetElement(1);
    }

    private static double[] CreateFactors()
    {
        var factors = new double[TableMask + 1 + (Rows * FusedWidth)];
        for (int index = 0; index < factors.Length; index++)
        {
            // Mixed, so that neighbours differ by more than a hair.
            factors[index] = 1.90 + (0.09 * (index * 211 % 512) / 512.0);
        }

        return factors;
    }

    private static double[] CreateStarts()
    {
        var starts = new double[Rows * FusedWidth];
        for (int index = 0; index < starts.Length; index++)
        {
            starts[index] = 0.1 + (0.8 * (index + 0.5) / starts.Length);
        }

        return starts;
    }
}
