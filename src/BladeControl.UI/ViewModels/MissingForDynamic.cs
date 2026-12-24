using System.Globalization;
using System.Text.RegularExpressions;
using BladeControl.UI.Ipc;

namespace BladeControl.UI.ViewModels;

/// <summary>What keeps Dynamic from starting, in one sentence, and what to do about it.</summary>
/// <remarks>
/// It decides nothing: the service's report says yes or no to each check, and here is only which no
/// is said first and in which words. The service's own reasons stay on Diagnostics.
/// </remarks>
public sealed partial record MissingForDynamic(string Sentence, string? WhatToDo)
{
    private const string WaitOrRestart = "Wait a moment. If this stays, restart Windows.";

    /// <summary>The first cause that fits, from the top.</summary>
    /// <param name="report">The service's report, or null while there is none.</param>
    /// <param name="isFirmwareOn">Whether the service confirmed that the laptop controls the fans.</param>
    public static MissingForDynamic For(RuntimeDoctorReportDto? report, bool isFirmwareOn) => report switch
    {
        null => new("Checking whether Dynamic can start.", null),
        { RazerHidAvailable: false } => new(
            "BladeControl can't reach the laptop's fan control.",
            "Restart Windows. If this stays, this laptop may not be supported."),
        { PawnIoProvenance.Installed: false } => new(
            "Dynamic needs the driver PawnIO to read the processor's temperature. It is not installed.",
            "Install PawnIO from its maker, then restart Windows."),
        { PawnIoProvenance.IsSafeForThermalOwnership: false } => new(
            "Windows does not confirm that the installed PawnIO driver is genuine.",
            "Install PawnIO again from its maker. Diagnostics has the details."),
        _ when TooHot(report) is { Length: > 0 } chips => new(
            $"It is too warm to start Dynamic now: {chips}.",
            (isFirmwareOn ? "Firmware is on. " : string.Empty) +
                "Start Dynamic once the laptop is cooler."),
        { CpuPackageTemperatureHealthy: false } => new(
            "BladeControl can't read the processor's temperature right now.",
            WaitOrRestart),
        { GpuSelectionDeterministic: false } or { GpuTemperatureHealthy: false } => new(
            "BladeControl can't read the graphics card's temperature right now.",
            WaitOrRestart),
        { GpuThermalLimitsKnown: false } => new(
            "BladeControl does not know this graphics card's heat limits, so it can't protect it.",
            (isFirmwareOn ? "Firmware is on." : "Choose Firmware.") + " It works without them."),
        _ => new("Dynamic can't start right now.", "Diagnostics has the reason.")
    };

    /// <summary>Both sentences, for a place that has only one text.</summary>
    public override string ToString() => WhatToDo is null ? Sentence : $"{Sentence} {WhatToDo}";

    /// <summary>
    /// The chips that the service calls too hot. Its yes or no does not tell them from a chip that it
    /// cannot read, only its reason does (TelemetryHealthEvaluator).
    /// </summary>
    private static string TooHot(RuntimeDoctorReportDto report) => string.Join(", ",
        (report.Reasons ?? [])
            .Select(reason => TemperatureReached().Match(reason))
            .Where(match => match.Success)
            .Select(match => $"{match.Groups["chip"].Value} {Number(match.Groups["celsius"].Value)} °C"));

    private static string Number(string celsius) =>
        double.Parse(celsius.Replace(',', '.'), CultureInfo.InvariantCulture)
            .ToString("0.#", CultureInfo.CurrentCulture);

    // The service writes the number the way its own Windows account does, so also with a comma.
    [GeneratedRegex(@"^(?<chip>CPU|GPU) (Package|core) temperature reached (?<celsius>[0-9]+([.,][0-9]+)?) C\.")]
    private static partial Regex TemperatureReached();
}
