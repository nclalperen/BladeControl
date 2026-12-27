using System.Globalization;
using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// How close one chip is to the point where the laptop takes the fans over, or slows the chip down.
/// </summary>
/// <remarks>
/// Every limit is the service's own. The app has no numbers to fall back on: without one that is
/// known now there is no mark, and the words say so, or that it is still being read.
/// </remarks>
/// <param name="Chip">Which chip it is.</param>
/// <param name="Reading">Its temperature, or null when it is missing.</param>
/// <param name="IsOld">That temperature is too old to rely on.</param>
/// <param name="Mark">Where the white mark is, or null for none.</param>
/// <param name="FullFans">From where on the service runs the fans at full speed, or null.</param>
/// <param name="Words">What happens at the mark, that it is being read, or that it is not known.</param>
public sealed record TakeoverLine(
    ChartLine Chip,
    double? Reading,
    bool IsOld,
    double? Mark,
    double? FullFans,
    string Words)
{
    public string Name => NameOf(Chip);

    /// <summary>What stands before the line. Without a mark the words name the chip already.</summary>
    public string Label => Mark is null ? string.Empty : Name;

    /// <summary>The number is on its way, so it is not called unknown.</summary>
    public bool IsBeingRead { get; init; }

    /// <summary>The words with the chip they are about, for where the line is not beside them.</summary>
    public string InOneRow => Mark is null ? Words : $"{Name} {Words}";

    /// <summary>
    /// The same for a screen reader. It has no line beside it that tells what is being read.
    /// </summary>
    public string Spoken => IsBeingRead ? $"{InOneRow} its limits" : InOneRow;

    /// <summary>What the drawing shows, for people who cannot see it.</summary>
    public string Picture => string.Join(", ", new[]
    {
        Reading is { } reading
            ? $"{Name} at {Number(reading)} °C{(IsOld ? ", an old reading" : string.Empty)}"
            : $"{Name}, no reading",
        Mark is { } mark ? $"mark at {Number(mark)} °C" : "no mark",
        FullFans is { } full ? $"full fans from {Number(full)} °C" : null
    }.OfType<string>());

    /// <summary>Null without the service: then nothing is said about limits at all.</summary>
    public static TakeoverLine? Cpu(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        // Without Dynamic or a watched Fixed nobody hands over. The chip slows itself down.
        return For(
            connection,
            ChartLine.Cpu,
            connection.Telemetry?.CpuPackageTemperatureCelsius,
            connection.CpuLimits,
            limits => limits.SlowsDownAt ?? limits.HandsOverIfItStays,
            isBeingRead: false);
    }

    /// <inheritdoc cref="Cpu"/>
    public static TakeoverLine? Gpu(RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        // This chip already begins to slow itself down where the service hands over after a second.
        return For(
            connection,
            ChartLine.Gpu,
            connection.Telemetry?.GpuTemperatureCelsius,
            connection.GpuLimits,
            limits => limits.HandsOverIfItStays,
            connection.AreGpuLimitsOnTheirWay);
    }

    /// <summary>The value of a reading that can be shown, or null.</summary>
    internal static double? ValueOf(TelemetryMetricDto<double>? metric) =>
        metric is { HasValue: true, IsValid: true, Value: { } value } && double.IsFinite(value)
            ? value
            : null;

    private static TakeoverLine? For(
        RuntimeConnection connection,
        ChartLine chip,
        TelemetryMetricDto<double>? metric,
        HandoverLimits? limits,
        Func<HandoverLimits, double> slowsDown,
        bool isBeingRead)
    {
        if (!connection.ServiceAnswers)
        {
            return null;
        }

        double? reading = ValueOf(metric);
        if (limits is null)
        {
            return new TakeoverLine(
                chip,
                reading,
                connection.IsTelemetryStale,
                null,
                null,
                $"{NameOf(chip)}: {(isBeingRead ? "reading" : "not known")}")
            {
                IsBeingRead = isBeingRead
            };
        }

        bool runs = connection.IsDynamicOrWatchedFixed;
        double mark = runs ? limits.HandsOverIfItStays : slowsDown(limits);
        return new TakeoverLine(
            chip,
            reading,
            connection.IsTelemetryStale,
            mark,
            runs ? limits.FullFans : null,
            $"{(runs ? "takes over" : "slows down")} at {Number(mark)}");
    }

    private static string NameOf(ChartLine chip) => chip == ChartLine.Cpu ? "CPU" : "GPU";

    private static string Number(double value) => value.ToString("0.#", CultureInfo.CurrentCulture);
}
