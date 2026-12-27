using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>What the service asks the fans for now, and why, taken from its own decision.</summary>
/// <remarks>
/// Never worked out from the curve: the service waits before it slows down, changes the speed step
/// by step, and goes to full speed on a rule of its own.
/// </remarks>
/// <param name="Rpm">The speed asked for.</param>
/// <param name="Temperature">Where on the picture the dot goes, or null for no dot.</param>
/// <param name="Words">Who asks for it, or why the fans run at another speed than the curve's.</param>
public sealed record AskedFor(int Rpm, double? Temperature, string Words)
{
    /// <summary>
    /// How the engine begins the reason of a decision that holds full speed. It has no field for it.
    /// </summary>
    private const string FullFans = "Critical cooling override:";

    /// <summary>The same for a speed that stays because it is not cool enough to lower it.</summary>
    private const string Holding = "Lower request held by 3 C cooling hysteresis.";

    /// <summary>The same for one step down.</summary>
    private const string SteppingDown = "Lower request qualified;";

    public static AskedFor? From(ReportedDecision? reported)
    {
        if (reported is not { Decision: { EmergencyAuto: false } decision })
        {
            return null;
        }

        (double? cpu, double? gpu) = (reported.CpuTemperature, reported.GpuTemperature);
        if (decision.RequestedTargetRpm is not { } requested)
        {
            return new AskedFor(
                decision.EffectiveTargetRpm,
                null,
                "A temperature is missing. The speed stays for now.");
        }

        if (decision.Reason.StartsWith(FullFans, StringComparison.Ordinal))
        {
            bool isCpu = decision.Reason.Contains("CPU Package", StringComparison.Ordinal);
            bool isGpu = decision.Reason.Contains("GPU core", StringComparison.Ordinal);
            return new AskedFor(
                decision.EffectiveTargetRpm,
                isCpu == isGpu ? Hotter(cpu, gpu) : isCpu ? cpu : gpu,
                isCpu == isGpu ? "Full fans until CPU and GPU have cooled down."
                    : $"Full fans until the {(isCpu ? "CPU" : "GPU")} has cooled down.");
        }

        (string who, double? at) = decision.DemandSource switch
        {
            "Cpu" => (Name("CPU", cpu), cpu),
            "Gpu" => (Name("GPU", gpu), gpu),

            // As the service does it: when both ask for the same, it goes by the hotter one.
            _ => ("CPU and GPU", Hotter(cpu, gpu))
        };
        bool isOne = decision.DemandSource is "Cpu" or "Gpu";
        string words = requested < decision.EffectiveTargetRpm
            ? $"{who} {(isOne ? "asks" : "ask")} for {Display.Rpm(requested)}. " +
                SlowingDown(decision.Reason)
            : isOne ? $"{who} asks for more, so it wins."
            : $"{who} ask for the same.";
        return new AskedFor(decision.EffectiveTargetRpm, at, words);
    }

    /// <summary>
    /// The last one is for a speed that stays although it is cool enough, because it has not been for
    /// long enough. It is true of the other two as well, so it is also for a reason not known here.
    /// </summary>
    private static string SlowingDown(string reason) =>
        reason.StartsWith(Holding, StringComparison.Ordinal)
            ? "The fans hold this speed until it is cooler."
        : reason.StartsWith(SteppingDown, StringComparison.Ordinal)
            ? "The fans slow down step by step."
        : "The fans slow down only once it is cooler, and then step by step.";

    private static string Name(string chip, double? temperature) => temperature is { } value
        ? $"{chip} {value.ToString("0.0", CultureInfo.CurrentCulture)} °C"
        : chip;

    private static double? Hotter(double? one, double? other) =>
        one is { } first && other is { } second ? Math.Max(first, second) : null;
}

/// <summary>What the picture in the place "Curve" shows. Every number in it is the service's.</summary>
/// <param name="Cpu">The CPU's points, as the service gave them. Not what was typed into the table.</param>
/// <param name="Gpu">The same for the GPU.</param>
/// <param name="IsInUse">Dynamic runs. The limits and what is asked for are there only then.</param>
/// <param name="CpuLimits">Where Dynamic acts on the CPU, or null.</param>
/// <param name="GpuLimits">Where Dynamic acts on the GPU, or null.</param>
/// <param name="Now">What is asked for now, or null when the service has not said.</param>
/// <param name="Fixed">The speeds of a Fixed that is in use, or null.</param>
/// <param name="IsFixedWatched">Heat speeds the fans up over <paramref name="Fixed"/>.</param>
public sealed record CurvePicture(
    IReadOnlyList<StoredThermalCurvePoint> Cpu,
    IReadOnlyList<StoredThermalCurvePoint> Gpu,
    bool IsInUse = false,
    HandoverLimits? CpuLimits = null,
    HandoverLimits? GpuLimits = null,
    AskedFor? Now = null,
    (int Fan1, int Fan2)? Fixed = null,
    bool IsFixedWatched = false)
{
    internal const string NotKnownYet = "The curve is not known yet.";

    /// <summary>For how long <see cref="Fixed"/> holds.</summary>
    private string HowLong =>
        IsFixedWatched ? "The same until it gets too hot." : "The same at every temperature.";

    /// <summary>"Fixed 3,500 RPM", or both speeds when they differ.</summary>
    public string? FixedWords => Fixed is not { } speeds ? null
        : speeds.Fan1 == speeds.Fan2 ? $"Fixed {Display.Rpm(speeds.Fan1)}"
        : $"Fixed {Display.Rpm(speeds.Fan1)} and {Display.Rpm(speeds.Fan2)}";

    /// <summary>The speed asked for in large letters: Dynamic's of now, or the Fixed.</summary>
    public string? Speed => Now is { } now ? Display.Rpm(now.Rpm) : FixedWords;

    /// <summary>What stands beside <see cref="Speed"/>.</summary>
    public string? Why => Now is { } now ? now.Words
        : Fixed is not null ? HowLong
        : IsInUse ? "Not known what is asked for now."
        : null;

    /// <summary>What the drawing shows, for people who cannot see it.</summary>
    public string Summary => string.Join(' ', new[]
    {
        $"Dynamic's curve. CPU: {Points(Cpu)}. GPU: {Points(Gpu)}.",
        Now is { } now ? $"Asked for now: {Display.Rpm(now.Rpm)}. {now.Words}" : null,
        FixedWords is { } words ? $"{words}. {HowLong}" : null
    }.OfType<string>());

    /// <summary>What stands under the title: whether the curve is in use.</summary>
    public static string WordsFor(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return !connection.ServiceAnswers
            ? NotKnown
            : connection.RuntimeStateName switch
            {
                "Running" => "The fans follow whichever asks for more, the CPU or the GPU.",
                "Starting" => "Dynamic's curve. Dynamic is starting.",
                "Stopping" => "Dynamic's curve. Dynamic is stopping.",
                "Stopped" when !InUse.NamesFixed(connection) => "Dynamic's curve. Not in use now.",
                "Stopped" => WordsForFixed(connection),
                "EmergencyHandoff" => "Dynamic's curve. Locked until you restart Windows.",
                _ => NotKnown
            };
    }

    private static string WordsForFixed(RuntimeConnection connection)
    {
        string until = connection.IsFixedWatched ? " until it gets too hot" : string.Empty;
        return connection.FixedTargetsInForce is { } speeds && speeds.Fan1 != speeds.Fan2
            ? $"Dynamic's curve is not in use. The fans stay on the flat lines{until}: " +
                $"{Display.Rpm(speeds.Fan1, speeds.Fan2)}."
            : $"Dynamic's curve is not in use. The fans stay on the flat line{until}.";
    }

    /// <summary>
    /// Where the service acts on a chip, in words. Null unless Dynamic runs or Fixed is watched:
    /// nothing else follows this rule.
    /// </summary>
    public static string? RowFor(RuntimeConnection connection, ChartLine chip)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (InUse.Cooling(connection) != CoolingMode.DynamicCurve && !connection.IsFixedWatched)
        {
            return null;
        }

        string name = chip == ChartLine.Cpu ? "CPU" : "GPU";
        return (chip == ChartLine.Cpu ? connection.CpuLimits : connection.GpuLimits) is { } limits
            ? $"{name}: full fans from {Number(limits.FullFans)}, laptop takes over at " +
                $"{Number(limits.HandsOverIfItStays)} if it stays there" +
                (limits.HandsOverAtOnce is { } atOnce ? $", at {Number(atOnce)} at once" : string.Empty)
            : $"{name}: not known";
    }

    /// <summary>Null as long as the service has not told its curve.</summary>
    public static CurvePicture? For(RuntimeConnection connection, StoredThermalCurveDocument? curve)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (curve is null)
        {
            return null;
        }

        return InUse.Cooling(connection) == CoolingMode.DynamicCurve
            ? new CurvePicture(
                curve.Cpu,
                curve.Gpu,
                true,
                connection.CpuLimits,
                connection.GpuLimits,
                AskedFor.From(connection.LatestDecision))
            : new CurvePicture(
                curve.Cpu,
                curve.Gpu,
                Fixed: connection.ServiceAnswers && InUse.NamesFixed(connection)
                    ? connection.FixedTargetsInForce
                    : null,
                IsFixedWatched: connection.IsFixedWatched);
    }

    private const string NotKnown = "Dynamic's curve. Not known if it is in use.";

    private static string Points(IEnumerable<StoredThermalCurvePoint> points) =>
        string.Join(", ", points.Select(point =>
            $"{Display.Rpm(point.Rpm)} at {Number(point.TemperatureCelsius)} °C"));

    private static string Number(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
}
