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
    internal static string CannotTell(bool isFixed) =>
        $"BladeControl can't tell right now if a change is safe. {WayOut(isFixed)}";

    /// <summary>Null only for a clear yes. A word this app does not know is none.</summary>
    /// <param name="change">What the service says.</param>
    /// <param name="isFixed">A watched Fixed is on, and not Dynamic.</param>
    /// <param name="isTestRunning">
    /// The stress test runs. Then no other way out would make the laptop cooler.
    /// </param>
    internal static string? WhyLocked(
        PerformanceChangeVerdict? change,
        bool isFixed,
        bool isTestRunning) =>
        change?.Verdict switch
        {
            PerformanceChangeVerdict.AllowedVerdict => null,
            PerformanceChangeVerdict.TooWarmVerdict =>
                DescribeWarmth(change.TooWarm, isFixed, isTestRunning),
            _ => CannotTell(isFixed)
        };

    /// <summary>Why these levels cannot be applied, although a change is allowed, or null.</summary>
    internal static string? WhyLevelsLocked(
        PerformanceChangeVerdict change,
        string cpuLevel,
        string gpuLevel,
        bool isFixed) =>
        change.CustomLevelsAllowed.Contains(new CustomLevels(cpuLevel, gpuLevel)) ? null
        : change.CustomLevelsReason is "NotMeasured"
            ? $"Not measured yet: these levels can't be applied {While(isFixed)}. {WayOut(isFixed)}"
            : $"These levels are not possible now {While(isFixed)}. {WayOut(isFixed)}";

    private static string While(bool isFixed) => isFixed ? "while Fixed is on" : "while Dynamic runs";

    /// <summary>What there is to press. A Fixed that is on has no Stop.</summary>
    private static string WayOut(bool isFixed) =>
        isFixed ? "Choose Firmware first." : "Stop Dynamic first.";

    /// <remarks>
    /// The space before each unit does not break: a line must not end between a number and its unit.
    /// A chip stays in the list for some seconds after it has cooled down. It is not named then:
    /// "74.9 °C, works below 75 °C" would be no reason.
    /// </remarks>
    private static string DescribeWarmth(
        IReadOnlyList<WarmChip> chips,
        bool isFixed,
        bool isTestRunning)
    {
        string warm = string.Join("; ", chips
            .Where(chip => chip.TemperatureCelsius >= chip.WorksBelowCelsius)
            .Select(chip => $"{chip.Chip} {Number(chip.TemperatureCelsius)}\u00A0°C, " +
                $"works below {Number(chip.WorksBelowCelsius)}\u00A0°C"));
        return warm.Length == 0
            ? "It was too warm a moment ago. This works again in a few seconds."
            : $"Too warm to change this now: {warm}. " +
                (isTestRunning
                    ? "Stop the test first."
                    : isFixed
                    ? "Or choose Firmware, and Fixed again once the laptop is cooler."
                    : "Or stop Dynamic, and start it again once the laptop is cooler.");
    }

    private static string Number(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
}
