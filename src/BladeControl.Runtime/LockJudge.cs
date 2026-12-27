using System.Globalization;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime;

/// <summary>Why trouble does not lock fan control.</summary>
/// <param name="Interruption">
/// How long BladeControl stood still, or null when the computer's clock was changed or the reason
/// is one of the three below.
/// </param>
internal sealed record LockExcuse(TimeSpan? Interruption)
{
    /// <summary>Something outside BladeControl changed the mode or a level.</summary>
    internal static LockExcuse OutsideChange { get; } =
        new(Interruption: null) { IsOutsideChange = true };

    /// <summary>
    /// The CPU or the GPU got too hot where heat does not lock. That is so in Fixed: its speed can
    /// simply be too low for the work, and that says nothing against a new one once the laptop is
    /// cooler. For Dynamic <see cref="BladeRuntime.HeatLocksDynamicByDefault"/> decides.
    /// </summary>
    internal static LockExcuse Heat { get; } =
        new(Interruption: null) { IsHeat = true };

    /// <summary>
    /// The service ends, and the laptop was not asked any more. The word in the status is that for an
    /// interruption: nobody can read it for longer than the end takes.
    /// </summary>
    internal static LockExcuse NoTimeLeft { get; } =
        new(Interruption: null) { IsNoTimeLeft = true };

    internal bool IsOutsideChange { get; private init; }

    internal bool IsHeat { get; private init; }

    private bool IsNoTimeLeft { get; init; }

    /// <summary>The word for it in the status.</summary>
    internal string EndedBecause =>
        IsHeat ? FixedProtection.Emergency
        : IsOutsideChange ? FixedProtection.OutsideChange
        : FixedProtection.Pause;

    /// <summary>
    /// The beginning of what the event list says. "Interrupted" fits a sleep and a crowded
    /// computer.
    /// </summary>
    internal string Describe() => Interruption is { } duration
        ? $"BladeControl was interrupted for {InWords(duration)}."
        : IsOutsideChange
            ? "The mode or a level was changed outside BladeControl."
            : IsHeat
                ? "The CPU or the GPU got too hot."
                : IsNoTimeLeft
                    ? "The service is ending, and there was no time left for the laptop."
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
/// <para>Trouble locks, unless BladeControl stood still around it, the computer's clock was
/// changed, or it comes from a change of the mode or a level that something outside BladeControl
/// made. Neither of the first two excuses an emergency for heat, and the third does not excuse real
/// heat: see <see cref="ExcuseAfterAnOutsideChange"/>. Nothing excuses an error of BladeControl's
/// own.</para>
/// <para>That the service ends and had no time left to ask the laptop does not lock either, unless the
/// readings of that cycle were hot or not good.</para>
/// <para>It is to be asked when the cause is found and before the fans are handed over: a
/// standstill during the handover says nothing about the cause. Only for heat the first read of
/// the handover can still show a change from outside.</para>
/// <para>It knows nothing about who holds the fans or why, so that whatever watches temperatures
/// can use it. Where heat does not lock is therefore for the caller to say, when it asks and with
/// <see cref="LockExcuse.Heat"/>. This judge is asked first.</para>
/// </remarks>
internal sealed class LockJudge
{
    /// <summary>As many as end a session by themselves. Fewer are an ordinary jump.</summary>
    private const int HotCpuReadingsThatAreRealHeat =
        ThermalPolicy.DefaultCpuSustainedEmergencySamples;

    private readonly StandstillWatch _standstills;
    private (double Celsius, TimeSpan At)? _cpu;
    private (double Celsius, TimeSpan At)? _gpu;
    private (ThermalTelemetrySample Sample, TimeSpan At, DateTimeOffset AtTimeOfDay)? _last;

    /// <summary>
    /// How many readings in a row had the CPU where an emergency begins to count, ordinary ones
    /// and looks. Only a cooler reading of a cycle or a start that is good for both chips ends the
    /// row, because the control loop passes over the others.
    /// </summary>
    private int _hotCpuReadings;

    /// <summary>The highest value since the cycle began, looks included.</summary>
    private double _highestGpu = double.NegativeInfinity;

    /// <summary>
    /// Whether a reading since the cycle began, or that of the start, was good for both chips. A
    /// look counts too: it says how hot they are as well as any other.
    /// </summary>
    private bool _readingWasGood;

    internal LockJudge(StandstillWatch standstills)
    {
        _standstills = standstills;
    }

    /// <summary>Takes in a reading. Every one that is acted on belongs here.</summary>
    /// <param name="began">When it began, by the running clock.</param>
    /// <param name="beganAtTimeOfDay">When it began, by the time of day.</param>
    /// <param name="doneAtTimeOfDay">When it was done.</param>
    /// <param name="isLook">
    /// Whether it belongs to a look at the GPU limits, and not to a cycle or a start.
    /// </param>
    internal void Add(
        ThermalTelemetrySample sample,
        TimeSpan began,
        DateTimeOffset beganAtTimeOfDay,
        DateTimeOffset doneAtTimeOfDay,
        bool isLook)
    {
        _last = (sample, began, beganAtTimeOfDay);
        bool isGood =
            TelemetryHealthEvaluator.EvaluateCpuTemperatureIntegrity(
                sample.CpuPackageTemperatureCelsius,
                doneAtTimeOfDay).IsHealthy &&
            TelemetryHealthEvaluator.EvaluateGpuTemperatureIntegrity(
                sample.GpuTemperatureCelsius,
                doneAtTimeOfDay).IsHealthy;
        _readingWasGood = isGood || (isLook && _readingWasGood);

        if (CpuOf(sample) is { } cpu)
        {
            _cpu = (cpu, began);
            if (cpu >= TelemetryHealthEvaluator.CpuSustainedEmergencyTemperatureCelsius)
            {
                _hotCpuReadings++;
            }
            else if (!isLook && isGood)
            {
                _hotCpuReadings = 0;
            }
        }

        if (GpuOf(sample) is { } gpu)
        {
            _gpu = (gpu, began);
            _highestGpu = Math.Max(_highestGpu, gpu);
        }
    }

    /// <summary>A cycle begins, whose reading may yet fail.</summary>
    internal void BeginCycle()
    {
        _readingWasGood = false;
        _highestGpu = double.NegativeInfinity;
    }

    /// <summary>Whether the reading of this cycle was good and has the GPU below a limit.</summary>
    /// <remarks>To be asked before the cycle looks at the limits, because a look counts too.</remarks>
    internal bool GpuIsBelow(double celsius) => _readingWasGood && _gpu?.Celsius < celsius;

    /// <summary>Forgets every reading, when a new session begins.</summary>
    internal void Forget()
    {
        _cpu = null;
        _gpu = null;
        _last = null;
        _hotCpuReadings = 0;
        BeginCycle();
    }

    /// <summary>
    /// Why trouble that comes from a change made outside BladeControl does not lock, or null when
    /// it does.
    /// </summary>
    /// <param name="gpuRealHeatCelsius">
    /// Where the card is too hot in any mode. The limits in force say less here: they are lower
    /// in some modes, and which of them count is exactly what the change has touched.
    /// </param>
    /// <remarks>
    /// Whether it comes from such a change is for the caller to know. Real heat locks all the same,
    /// and so does trouble without a good reading, because nobody can say then that it is not hot.
    /// </remarks>
    internal LockExcuse? ExcuseAfterAnOutsideChange(
        ThermalTroubleKind kind,
        double gpuRealHeatCelsius)
    {
        return kind == ThermalTroubleKind.OwnError ||
            !_readingWasGood ||
            WasRealHeat(gpuRealHeatCelsius)
            ? null
            : LockExcuse.OutsideChange;
    }

    /// <summary>However old the readings are by now: a slow laptop makes them old.</summary>
    private bool WasRealHeat(double gpuRealHeatCelsius) =>
        _hotCpuReadings >= HotCpuReadingsThatAreRealHeat ||
        _highestGpu >= gpuRealHeatCelsius;

    /// <summary>Why this trouble does not lock, or null when it does.</summary>
    /// <param name="began">When the cycle, the command or the start began that it fell into.</param>
    /// <param name="gpuEmergencyCelsius">Where a GPU emergency begins to count at the moment.</param>
    /// <param name="heatLocks">
    /// Whether heat would lock what is on. If not, it cannot stand in the way of an excuse for
    /// something else.
    /// </param>
    internal LockExcuse? Excuse(
        ThermalTroubleKind kind,
        TimeSpan began,
        TimeSpan now,
        DateTimeOffset timeOfDay,
        double gpuEmergencyCelsius,
        bool heatLocks)
    {
        if (kind is ThermalTroubleKind.Heat or ThermalTroubleKind.OwnError ||
            (heatLocks && IsHot(now, gpuEmergencyCelsius)))
        {
            return null;
        }

        if (_standstills.Find(began, now) is { } standstill)
        {
            return new LockExcuse(standstill.Duration);
        }

        if (kind == ThermalTroubleKind.NoTimeLeft)
        {
            return _readingWasGood && !WasRealHeat(gpuEmergencyCelsius)
                ? LockExcuse.NoTimeLeft
                : null;
        }

        return kind == ThermalTroubleKind.OldReading && OnlyTheClockMadeItOld(now, timeOfDay)
            ? new LockExcuse(Interruption: null)
            : null;
    }

    /// <summary>
    /// Whether the newest value of a chip, still young enough to act on, stands where an
    /// emergency begins to count. For the CPU it also has to have lasted, because it jumps there
    /// for a moment under ordinary work, and right after waking as well.
    /// </summary>
    private bool IsHot(TimeSpan now, double gpuEmergencyCelsius)
    {
        bool cpuIsHot =
            _hotCpuReadings >= HotCpuReadingsThatAreRealHeat &&
            IsAtLeast(_cpu, TelemetryHealthEvaluator.CpuSustainedEmergencyTemperatureCelsius);
        return cpuIsHot || IsAtLeast(_gpu, gpuEmergencyCelsius);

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
