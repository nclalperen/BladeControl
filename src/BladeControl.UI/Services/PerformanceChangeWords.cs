using System.Globalization;
using BladeControl.Runtime;

namespace BladeControl.UI.Services;

/// <summary>
/// Why the service would not take a change of the mode or of the Custom levels now, in a sentence.
/// </summary>
/// <remarks>
/// The verdict and every number are the service's own, and it holds a verdict still for some seconds.
/// Here is no limit and no waiting time.
/// </remarks>
internal static class PerformanceChangeWords
{
    internal const string CannotTell =
        "BladeControl can't tell right now if a change is safe. Stop Dynamic first.";

    /// <summary>Null only for a clear yes. A word this app does not know is none.</summary>
    internal static string? WhyLocked(PerformanceChangeVerdict? change) => change?.Verdict switch
    {
        PerformanceChangeVerdict.AllowedVerdict => null,
        PerformanceChangeVerdict.TooWarmVerdict => DescribeWarmth(change.TooWarm),
        _ => CannotTell
    };

    /// <summary>Why these levels cannot be applied, although a change is allowed, or null.</summary>
    internal static string? WhyLevelsLocked(
        PerformanceChangeVerdict change,
        string cpuLevel,
        string gpuLevel) =>
        change.CustomLevelsAllowed.Contains(new CustomLevels(cpuLevel, gpuLevel)) ? null
        : change.CustomLevelsReason is "NotMeasured"
            ? "Not measured yet: these levels can't be applied while Dynamic runs. Stop Dynamic first."
            : "These levels are not possible now while Dynamic runs. Stop Dynamic first.";

    /// <remarks>
    /// The space before each unit does not break: a line must not end between a number and its unit.
    /// A chip stays in the list for some seconds after it has cooled down. It is not named then:
    /// "74.9 °C, works below 75 °C" would be no reason.
    /// </remarks>
    private static string DescribeWarmth(IReadOnlyList<WarmChip> chips)
    {
        string warm = string.Join("; ", chips
            .Where(chip => chip.TemperatureCelsius >= chip.WorksBelowCelsius)
            .Select(chip => $"{chip.Chip} {Number(chip.TemperatureCelsius)}\u00A0°C, " +
                $"works below {Number(chip.WorksBelowCelsius)}\u00A0°C"));
        return warm.Length == 0
            ? "It was too warm a moment ago. This works again in a few seconds."
            : $"Too warm to change this now: {warm}. Or stop Dynamic, and start it again once the " +
                "laptop is cooler.";
    }

    private static string Number(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
}
