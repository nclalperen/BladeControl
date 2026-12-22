namespace BladeControl.Razer;

/// <summary>
/// The CPU and GPU levels this build will send, decided in one place.
/// </summary>
/// <remarks>
/// <para><b>To lock a level, delete it from its list below.</b> Every layer that accepts a level
/// asks here: the IPC parser, the command line, the Razer client, the packet policy, and the
/// check that a captured state can be restored. They used to keep their own copies, and opening
/// a level in one of them only moved the refusal to the next.</para>
/// <para>This is about writing. Every level the protocol defines is still read and reported, so
/// a machine that some other tool has put in a locked level is described accurately.</para>
/// <para>CPU Overclock is not in the list and is not waiting for validation. It is left out so
/// that BladeControl cannot interfere with tuning done in XTU.</para>
/// <para>Being listed is not evidence that a level is safe to run hot. The thermal limits are
/// read from the GPU in the state it is actually in, and a level under which it reports limits
/// nobody has validated refuses thermal ownership like any other.</para>
/// </remarks>
public static class PerformanceLevelPolicy
{
    public static IReadOnlyList<RazerCpuPerformanceLevel> CpuLevels { get; } = Array.AsReadOnly(
    [
        RazerCpuPerformanceLevel.Low,
        RazerCpuPerformanceLevel.Medium,
        RazerCpuPerformanceLevel.High,
        RazerCpuPerformanceLevel.Boost
    ]);

    public static IReadOnlyList<RazerGpuPerformanceLevel> GpuLevels { get; } = Array.AsReadOnly(
    [
        RazerGpuPerformanceLevel.Low,
        RazerGpuPerformanceLevel.Medium,
        RazerGpuPerformanceLevel.High
    ]);

    public static bool Allows(RazerCpuPerformanceLevel level) => CpuLevels.Contains(level);

    public static bool Allows(RazerGpuPerformanceLevel level) => GpuLevels.Contains(level);

    /// <summary>Finds a sendable CPU level by name.</summary>
    /// <param name="rejection">Why there is none, ready to show to a person.</param>
    public static bool TryParseCpu(
        string? name,
        StringComparison comparison,
        out RazerCpuPerformanceLevel level,
        out string? rejection) =>
        TryParse(CpuLevels, name, comparison, DescribeCpu, out level, out rejection);

    /// <summary>Finds a sendable GPU level by name.</summary>
    /// <param name="rejection">Why there is none, ready to show to a person.</param>
    public static bool TryParseGpu(
        string? name,
        StringComparison comparison,
        out RazerGpuPerformanceLevel level,
        out string? rejection) =>
        TryParse(GpuLevels, name, comparison, DescribeGpu, out level, out rejection);

    internal static string DescribeCpu(string? cpuLevel) =>
        $"CPU level '{cpuLevel}' is not one this build sends. Use {string.Join(", ", CpuLevels)}.";

    internal static string DescribeGpu(string? gpuLevel) =>
        $"GPU level '{gpuLevel}' is not one this build sends. Use {string.Join(", ", GpuLevels)}.";

    private static bool TryParse<T>(
        IReadOnlyList<T> levels,
        string? name,
        StringComparison comparison,
        Func<string?, string> describe,
        out T level,
        out string? rejection)
        where T : struct
    {
        foreach (T candidate in levels)
        {
            if (string.Equals(candidate.ToString(), name, comparison))
            {
                level = candidate;
                rejection = null;
                return true;
            }
        }

        level = default;
        rejection = describe(name);
        return false;
    }
}
