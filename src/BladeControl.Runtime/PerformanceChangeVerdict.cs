namespace BladeControl.Runtime;

/// <summary>
/// Whether the service would take a change of the performance mode or of the Custom levels now.
/// </summary>
/// <remarks>
/// Made by the same rule that refuses the change. One verdict for every target: what is already
/// in use may always be asked for again. Used on both sides of the pipe, so that the app needs no
/// numbers of its own.
/// </remarks>
/// <param name="Verdict">
/// <see cref="AllowedVerdict"/>, <see cref="TooWarmVerdict"/> or <see cref="CannotTellVerdict"/>.
/// </param>
/// <param name="TooWarm">
/// The chips that are too warm, or were a moment ago. Empty unless the verdict is
/// <see cref="TooWarmVerdict"/>, never null.
/// </param>
/// <param name="CustomLevelsAllowed">
/// The pairs of Custom levels that may be applied, apart from the heat. Never null.
/// </param>
/// <param name="CustomLevelsReason">Why other pairs are refused, or null when none is.</param>
public sealed record PerformanceChangeVerdict(
    string Verdict,
    IReadOnlyList<WarmChip> TooWarm,
    IReadOnlyList<CustomLevels> CustomLevelsAllowed,
    string? CustomLevelsReason)
{
    public const string AllowedVerdict = "Allowed";

    /// <summary>A chip is at or above its number, or was within the last seconds.</summary>
    public const string TooWarmVerdict = "TooWarm";

    /// <summary>A temperature that is needed is missing, impossible or too old.</summary>
    public const string CannotTellVerdict = "CannotTell";

    public IReadOnlyList<WarmChip> TooWarm { get; init; } = TooWarm ?? [];

    public IReadOnlyList<CustomLevels> CustomLevelsAllowed { get; init; } =
        CustomLevelsAllowed ?? [];
}

/// <summary>A chip that is too warm for a change of the performance mode.</summary>
/// <param name="Chip">"CPU" or "GPU".</param>
/// <param name="TemperatureCelsius">
/// The latest reading. It can already be below the number, because a chip stays listed for some
/// seconds after its last reading that was too warm.
/// </param>
/// <param name="WorksBelowCelsius">A change works below this, and not at it.</param>
public sealed record WarmChip(
    string Chip,
    double TemperatureCelsius,
    double WorksBelowCelsius);

/// <summary>A pair of Custom levels, by name.</summary>
public sealed record CustomLevels(string CpuLevel, string GpuLevel);
