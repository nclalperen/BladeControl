using System.Buffers.Binary;
using System.Numerics;

namespace BladeControl.Stress.Cpu;

/// <summary>One physical core, as Windows describes it.</summary>
/// <param name="EfficiencyClass">Higher for faster cores. The same for all when there is one kind.</param>
/// <param name="Group">Windows counts processors in groups of at most 64.</param>
/// <param name="Processors">One bit for every logical processor of the core in its group.</param>
internal sealed record CpuCore(byte EfficiencyClass, ushort Group, ulong Processors);

/// <summary>Where one thread of the load works, and when in a round it begins.</summary>
/// <param name="Shift">How far its round is ahead of the common one.</param>
internal sealed record CpuPlace(ushort Group, int Processor, TimeSpan Shift);

/// <summary>Finds the places for the threads: one on every physical core.</summary>
internal static class CpuPlaces
{
    private const int CoreRelation = 0;
    private const int EfficiencyClassOffset = 9;
    private const int GroupCountOffset = 30;
    private const int MaskOffset = 32;
    private const int GroupOffset = 40;
    private const int SmallestCoreEntry = 48;

    /// <summary>One place for every core, or null when the list makes no sense.</summary>
    /// <remarks>
    /// <para>On a core with two logical processors the second one is taken. The service reads the
    /// temperatures on the first, and one thread already fills the core's calculating units.</para>
    /// <para>The shifts are spread over the round for each kind of core by itself. Otherwise all
    /// fast cores would work at the same time, and then all efficient ones.</para>
    /// </remarks>
    internal static IReadOnlyList<CpuPlace>? Choose(IReadOnlyList<CpuCore> cores)
    {
        if (cores.Count == 0 || cores.Any(core => core.Processors == 0))
        {
            return null;
        }

        Dictionary<byte, int> sizes = cores
            .GroupBy(core => core.EfficiencyClass)
            .ToDictionary(kind => kind.Key, kind => kind.Count());
        var used = new Dictionary<byte, int>();
        var places = new List<CpuPlace>(cores.Count);
        foreach (CpuCore core in cores)
        {
            int rank = used.GetValueOrDefault(core.EfficiencyClass);
            used[core.EfficiencyClass] = rank + 1;

            ulong withoutFirst = core.Processors & (core.Processors - 1);
            int processor = BitOperations.TrailingZeroCount(
                withoutFirst == 0 ? core.Processors : withoutFirst);
            long shift = CpuRounds.Length.Ticks * ((2 * rank) + 1) / (2 * sizes[core.EfficiencyClass]);
            places.Add(new CpuPlace(core.Group, processor, TimeSpan.FromTicks(shift)));
        }

        return places;
    }

    /// <summary>
    /// Reads the cores out of the answer of <c>GetLogicalProcessorInformationEx</c> in a 64-bit
    /// process, or returns null when the answer is not understood.
    /// </summary>
    internal static IReadOnlyList<CpuCore>? Read(ReadOnlySpan<byte> answer)
    {
        var cores = new List<CpuCore>();
        while (!answer.IsEmpty)
        {
            if (answer.Length < SmallestCoreEntry)
            {
                return null;
            }

            int relation = BinaryPrimitives.ReadInt32LittleEndian(answer);
            int size = BinaryPrimitives.ReadInt32LittleEndian(answer[sizeof(int)..]);

            // A core always lies in one group.
            if (relation != CoreRelation
                || size < SmallestCoreEntry
                || size > answer.Length
                || BinaryPrimitives.ReadUInt16LittleEndian(answer[GroupCountOffset..]) != 1)
            {
                return null;
            }

            cores.Add(new CpuCore(
                answer[EfficiencyClassOffset],
                BinaryPrimitives.ReadUInt16LittleEndian(answer[GroupOffset..]),
                BinaryPrimitives.ReadUInt64LittleEndian(answer[MaskOffset..])));
            answer = answer[size..];
        }

        return cores;
    }
}
