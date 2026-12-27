using System.Globalization;
using BladeControl.Razer;
using BladeControl.Telemetry;

namespace BladeControl.Runtime;

/// <summary>
/// Decides from the readings of a session whether a change of the performance mode or of the
/// Custom levels may be made now.
/// </summary>
/// <remarks>
/// The status and the refusal both ask here, so they cannot disagree. Only used under the
/// runtime's operation gate, like everything that adds a reading.
/// </remarks>
internal sealed class PerformanceChangeJudge
{
    /// <summary>
    /// How long a reading that was too warm keeps the answer at no, so that a temperature around
    /// the number does not open and close it with every reading.
    /// </summary>
    private static readonly TimeSpan WarmthCountsFor = TimeSpan.FromSeconds(5);

    /// <summary>Every pair this build sends: their thermal limits have all been measured.</summary>
    private static readonly IReadOnlyList<CustomLevels> EveryPair = Array.AsReadOnly(
        (from cpu in PerformanceLevelPolicy.CpuLevels
         from gpu in PerformanceLevelPolicy.GpuLevels
         select new CustomLevels(cpu.ToString(), gpu.ToString())).ToArray());

    private readonly Queue<Reading> _readings = new();
    private ThermalTelemetrySample? _latest;

    /// <summary>A new session starts without the readings of the one before.</summary>
    internal void Forget()
    {
        _readings.Clear();
        _latest = null;
    }

    internal void Add(ThermalTelemetrySample sample, DateTimeOffset utcNow, TimeSpan now)
    {
        _latest = sample;
        _readings.Enqueue(new Reading(now, CpuOf(sample, utcNow), GpuOf(sample, utcNow)));
        while (now - _readings.Peek().At > WarmthCountsFor)
        {
            _readings.Dequeue();
        }
    }

    /// <param name="gpuWorksBelow">
    /// Where full fans begin in Dynamic with the lowest GPU limits a change could lead to.
    /// </param>
    /// <param name="utcNow">For the age of the latest reading, like the control loop.</param>
    /// <param name="now">For the seconds a warm reading counts: a clock that cannot jump.</param>
    internal PerformanceChangeVerdict Judge(
        double gpuWorksBelow,
        DateTimeOffset utcNow,
        TimeSpan now)
    {
        if (_latest is not { } latest ||
            CpuOf(latest, utcNow) is not { } cpu ||
            GpuOf(latest, utcNow) is not { } gpu)
        {
            return Answer(PerformanceChangeVerdict.CannotTellVerdict, []);
        }

        // Where both fans are at full in every mode, five degrees before heat ends a session.
        const double CpuWorksBelow =
            TelemetryHealthEvaluator.CpuCriticalCoolingTemperatureCelsius;
        Reading[] recent = _readings
            .Where(reading => now - reading.At <= WarmthCountsFor)
            .ToArray();
        var tooWarm = new List<WarmChip>(capacity: 2);
        if (cpu >= CpuWorksBelow || recent.Any(reading => reading.Cpu >= CpuWorksBelow))
        {
            tooWarm.Add(new WarmChip("CPU", cpu, CpuWorksBelow));
        }

        if (gpu >= gpuWorksBelow || recent.Any(reading => reading.Gpu >= gpuWorksBelow))
        {
            tooWarm.Add(new WarmChip("GPU", gpu, gpuWorksBelow));
        }

        return Answer(
            tooWarm.Count == 0
                ? PerformanceChangeVerdict.AllowedVerdict
                : PerformanceChangeVerdict.TooWarmVerdict,
            tooWarm);
    }

    /// <summary>Why a change is refused, as a sentence for the person who asked for it.</summary>
    internal static string DescribeRefusal(PerformanceChangeVerdict verdict)
    {
        if (verdict.Verdict != PerformanceChangeVerdict.TooWarmVerdict)
        {
            return "The temperatures cannot be read right now, so it is not known whether this " +
                "change is safe. Nothing was changed.";
        }

        string warmNow = DescribeWarmChips(verdict.TooWarm);
        return warmNow.Length == 0
            ? "It was too warm a moment ago. This works again in a few seconds. " +
                "Nothing was changed."
            : $"Too warm to change this now: {warmNow}. Nothing was changed.";
    }

    /// <summary>Names the chips that are too warm now, or nothing when none is.</summary>
    internal static string DescribeWarmChips(IEnumerable<WarmChip> chips) => string.Join(
        "; ",
        chips
            .Where(chip => chip.TemperatureCelsius >= chip.WorksBelowCelsius)
            .Select(chip =>
                $"{chip.Chip} {Degrees(chip.TemperatureCelsius)}, " +
                $"works below {Degrees(chip.WorksBelowCelsius)}"));

    private static PerformanceChangeVerdict Answer(
        string verdict,
        IReadOnlyList<WarmChip> tooWarm) =>
        new(verdict, tooWarm, EveryPair, CustomLevelsReason: null);

    /// <summary>The CPU temperature, or null when it is missing, impossible or too old.</summary>
    private static double? CpuOf(ThermalTelemetrySample sample, DateTimeOffset utcNow) =>
        TelemetryHealthEvaluator.EvaluateCpuTemperatureIntegrity(
            sample.CpuPackageTemperatureCelsius,
            utcNow).IsHealthy
            ? sample.CpuPackageTemperatureCelsius.Value
            : null;

    /// <summary>The GPU temperature, or null when it is missing, impossible or too old.</summary>
    private static double? GpuOf(ThermalTelemetrySample sample, DateTimeOffset utcNow) =>
        TelemetryHealthEvaluator.EvaluateGpuTemperatureIntegrity(
            sample.GpuTemperatureCelsius,
            utcNow).IsHealthy
            ? sample.GpuTemperatureCelsius.Value
            : null;

    private static string Degrees(double celsius) =>
        celsius.ToString("0.#", CultureInfo.InvariantCulture) + " \u00B0C";

    private readonly record struct Reading(TimeSpan At, double? Cpu, double? Gpu);
}
