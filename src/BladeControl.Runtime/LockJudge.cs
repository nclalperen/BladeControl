using System.Globalization;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime;

/// <summary>Why trouble does not lock fan control.</summary>
/// <param name="Interruption">
/// How long BladeControl stood still, or null when the computer's clock was changed.
/// </param>
internal sealed record LockExcuse(TimeSpan? Interruption)
{
    /// <summary>
    /// The beginning of what the event list says. "Interrupted" fits a sleep and a crowded
    /// computer.
    /// </summary>
    internal string Describe() => Interruption is { } duration
        ? $"BladeControl was interrupted for {InWords(duration)}."
        : "The computer's clock was changed.";

    internal static string InWords(TimeSpan duration)
    {
        double seconds = Math.Round(duration.TotalSeconds, MidpointRounding.AwayFromZero);
        if (duration.TotalSeconds < 9.95)
        {
            return duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        }

        if (seconds < 60)
        {
            return $"{seconds:0} s";
        }

        long minutes = (long)Math.Round(duration.TotalMinutes, MidpointRounding.AwayFromZero);
        return minutes < 60
            ? $"{minutes} min"
            : minutes % 60 == 0
                ? $"{minutes / 60} h"
                : $"{minutes / 60} h {minutes % 60} min";
    }
}

/// <summary>
/// The one place that answers "does this lock fan control?".
/// </summary>
/// <remarks>
/// <para>Trouble locks, unless BladeControl stood still around it or the computer's clock was
/// changed. Heat locks whatever else happened, and so does an error of BladeControl's own.</para>
/// <para>It is to be asked once, when the cause is found and before the fans are handed over: a
/// standstill during the handover says nothing about the cause.</para>
/// <para>It knows nothing about who holds the fans or why, so that whatever watches temperatures
/// can use it.</para>
/// </remarks>
internal sealed class LockJudge
{
    private readonly StandstillWatch _standstills;
    private (double Celsius, TimeSpan At)? _cpu;
    private (double Celsius, TimeSpan At)? _gpu;
    private (ThermalTelemetrySample Sample, TimeSpan At, DateTimeOffset AtTimeOfDay)? _last;

    internal LockJudge(StandstillWatch standstills)
    {
        _standstills = standstills;
    }

    /// <summary>Takes in a reading. Every one that is acted on belongs here.</summary>
    /// <param name="began">When it began, by the running clock.</param>
    /// <param name="beganAtTimeOfDay">When it began, by the time of day.</param>
    internal void Add(
        ThermalTelemetrySample sample,
        TimeSpan began,
        DateTimeOffset beganAtTimeOfDay)
    {
        _last = (sample, began, beganAtTimeOfDay);
        if (CpuOf(sample) is { } cpu)
        {
            _cpu = (cpu, began);
        }

        if (GpuOf(sample) is { } gpu)
        {
            _gpu = (gpu, began);
        }
    }

    /// <summary>Forgets every reading, when a new session begins.</summary>
    internal void Forget()
    {
        _cpu = null;
        _gpu = null;
        _last = null;
    }

    /// <summary>Why this trouble does not lock, or null when it does.</summary>
    /// <param name="began">When the cycle, the command or the start began that it fell into.</param>
    /// <param name="gpuEmergencyCelsius">Where a GPU emergency begins to count at the moment.</param>
    internal LockExcuse? Excuse(
        ThermalTroubleKind kind,
        TimeSpan began,
        TimeSpan now,
        DateTimeOffset timeOfDay,
        double gpuEmergencyCelsius)
    {
        if (kind is ThermalTroubleKind.Heat or ThermalTroubleKind.OwnError ||
            IsHot(now, gpuEmergencyCelsius))
        {
            return null;
        }

        if (_standstills.Find(began, now) is { } standstill)
        {
            return new LockExcuse(standstill.Duration);
        }

        return kind == ThermalTroubleKind.OldReading && OnlyTheClockMadeItOld(now, timeOfDay)
            ? new LockExcuse(Interruption: null)
            : null;
    }

    /// <summary>
    /// Whether the newest value of a chip, still young enough to act on, stands where an
    /// emergency begins to count.
    /// </summary>
    private bool IsHot(TimeSpan now, double gpuEmergencyCelsius)
    {
        return IsAtLeast(_cpu, TelemetryHealthEvaluator.CpuSustainedEmergencyTemperatureCelsius) ||
            IsAtLeast(_gpu, gpuEmergencyCelsius);

        bool IsAtLeast((double Celsius, TimeSpan At)? value, double limit) =>
            value is { } newest && IsYoung(newest.At, now) && newest.Celsius >= limit;
    }

    /// <summary>
    /// Whether the last reading has both values and was quick, and looks old only by the time of
    /// day.
    /// </summary>
    /// <remarks>
    /// A value that was already old when it was read carries an earlier time than the reading, and
    /// no change of the clock explains it.
    /// </remarks>
    private bool OnlyTheClockMadeItOld(TimeSpan now, DateTimeOffset timeOfDay) =>
        _last is { } last &&
        IsYoung(last.At, now) &&
        CpuOf(last.Sample) is not null &&
        GpuOf(last.Sample) is not null &&
        last.Sample.CpuPackageTemperatureCelsius.Timestamp >= last.AtTimeOfDay &&
        last.Sample.GpuTemperatureCelsius.Timestamp >= last.AtTimeOfDay &&
        timeOfDay - last.AtTimeOfDay > TelemetryHealthEvaluator.MaximumRequiredSampleAge;

    private static bool IsYoung(TimeSpan at, TimeSpan now) =>
        now - at <= TelemetryHealthEvaluator.MaximumRequiredSampleAge;

    /// <summary>The value, or null when it is missing or impossible. Judged when it was read.</summary>
    private static double? CpuOf(ThermalTelemetrySample sample) =>
        TelemetryHealthEvaluator.EvaluateCpuTemperatureIntegrity(
            sample.CpuPackageTemperatureCelsius,
            sample.Timestamp).IsHealthy
            ? sample.CpuPackageTemperatureCelsius.Value
            : null;

    private static double? GpuOf(ThermalTelemetrySample sample) =>
        TelemetryHealthEvaluator.EvaluateGpuTemperatureIntegrity(
            sample.GpuTemperatureCelsius,
            sample.Timestamp).IsHealthy
            ? sample.GpuTemperatureCelsius.Value
            : null;
}
