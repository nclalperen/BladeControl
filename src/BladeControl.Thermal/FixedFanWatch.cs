using BladeControl.Razer;
using BladeControl.Telemetry;

namespace BladeControl.Thermal;

/// <summary>One speed for each fan.</summary>
public readonly record struct FanSpeeds(FanRpm Fan1, FanRpm Fan2)
{
    public static FanSpeeds Maximum => new(FanRpm.Maximum, FanRpm.Maximum);

    public FanRpm Higher => Fan1.Value >= Fan2.Value ? Fan1 : Fan2;

    public override string ToString() => $"{Fan1.Value}/{Fan2.Value} RPM";
}

/// <summary>What Fixed is doing while its temperatures are watched.</summary>
/// <param name="Chosen">The speeds the user chose, also while the fans are raised.</param>
/// <param name="RaisedToRpm">5000 while heat holds the fans up, otherwise null.</param>
/// <param name="RaisedBecause">
/// Which chip it was, <see cref="ThermalDemandSource.Equal"/> for both. Null while the fans are
/// not raised.
/// </param>
/// <param name="RaisedTooOften">
/// True from the third time that counts within ten minutes. Whoever runs the controller then has
/// to end Fixed with <see cref="ThermalRuntimeController.Stop"/>; until that, it goes on
/// protecting.
/// </param>
public sealed record FixedFanStatus(
    FanSpeeds Chosen,
    int? RaisedToRpm = null,
    ThermalDemandSource? RaisedBecause = null,
    bool RaisedTooOften = false);

/// <summary>The speeds the laptop reported, which can be off by what choosing Fixed tolerates.</summary>
internal readonly record struct FanSpeedReport(int Fan1, int Fan2)
{
    internal static FanSpeedReport Of(ThermalMachineState state) =>
        new(state.FirmwareReportedFan1Rpm, state.FirmwareReportedFan2Rpm);

    internal static FanSpeedReport Of(FanSpeeds speeds) =>
        new(speeds.Fan1.Value, speeds.Fan2.Value);
}

/// <summary>
/// Decides when Fixed is raised, when it goes back, and which times count.
/// </summary>
/// <remarks>
/// It takes no part in emergencies: those are decided before it is asked.
/// </remarks>
internal sealed class FixedFanWatch
{
    /// <summary>Raised fans stay up at least this long.</summary>
    internal static readonly TimeSpan ShortestRaise = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A time counts when a reading this long after its first hot one is hot again, so that a
    /// single jump of the processor never does.
    /// </summary>
    internal static readonly TimeSpan CountsAfter = TimeSpan.FromSeconds(5);

    /// <summary>So many times that count within <see cref="CountWindow"/> are too many.</summary>
    internal const int TooManyTimes = 3;

    internal static readonly TimeSpan CountWindow = TimeSpan.FromMinutes(10);

    private readonly List<TimeSpan> _counted = [];
    private FanSpeedReport _held;

    /// <summary>
    /// The time since the start. It goes on during a pause of the laptop, and stands still when
    /// the computer's clock is set back.
    /// </summary>
    private TimeSpan _time;
    private DateTimeOffset? _lastTick;
    private TimeSpan _raisedAt;

    /// <summary>The first hot reading of this time, or the first one after a pause.</summary>
    private TimeSpan? _firstHotAt;

    /// <summary>Whether this time can still be counted.</summary>
    private bool _mayCount;
    private int _coolReadings;

    internal FixedFanWatch(FanSpeeds chosen, FanSpeedReport held)
    {
        ThrowIfInvalid(chosen);
        Status = new FixedFanStatus(chosen);
        _held = held;
    }

    /// <summary>Replaced as a whole, so another thread never reads half of it.</summary>
    internal FixedFanStatus Status { get; private set; }

    /// <summary>The speeds the fans should have now.</summary>
    internal FanSpeeds InForce =>
        Status.RaisedToRpm is null ? Status.Chosen : FanSpeeds.Maximum;

    /// <summary>Takes in the time of a cycle, whatever its reading says.</summary>
    /// <remarks>
    /// Cycles are half a second apart, and a reading older than
    /// <see cref="TelemetryHealthEvaluator.MaximumRequiredSampleAge"/> is not used at all. A
    /// longer step is therefore a pause of the laptop, or a changed clock.
    /// </remarks>
    internal void Tick(DateTimeOffset now)
    {
        TimeSpan step = now - (_lastTick ?? now);
        _lastTick = now;
        if (step > TimeSpan.Zero)
        {
            _time += step;
        }

        if (step < TimeSpan.Zero || step > TelemetryHealthEvaluator.MaximumRequiredSampleAge)
        {
            _firstHotAt = null;
        }
    }

    /// <summary>Takes in one good reading.</summary>
    /// <param name="cool">Whether both chips are cool enough to go back.</param>
    /// <param name="coolReadingsNeeded">How many such readings in a row it takes.</param>
    /// <returns>The speeds to write now, or null when nothing is to be written.</returns>
    internal FanSpeeds? Judge(bool cpuHot, bool gpuHot, bool cool, int coolReadingsNeeded)
    {
        if (cpuHot || gpuHot)
        {
            _coolReadings = 0;
            if (Status.RaisedToRpm is null)
            {
                _raisedAt = _time;
                _firstHotAt = null;

                // Only a real raise counts: not when the maximum was chosen, and not when the
                // fans still run at it because the chosen speeds are within the tolerance.
                _mayCount = Status.Chosen != FanSpeeds.Maximum &&
                    WriteUnlessHeld(FanSpeeds.Maximum) is not null;
            }

            Status = Status with
            {
                RaisedToRpm = FanRpm.MaximumValue,
                RaisedBecause = Because(cpuHot, gpuHot)
            };
            Count();
            return WriteUnlessHeld(FanSpeeds.Maximum);
        }

        if (Status.RaisedToRpm is null)
        {
            return null;
        }

        _coolReadings = cool ? _coolReadings + 1 : 0;
        if (_coolReadings < coolReadingsNeeded || _time - _raisedAt < ShortestRaise)
        {
            return null;
        }

        Status = Status with { RaisedToRpm = null, RaisedBecause = null };
        return WriteUnlessHeld(Status.Chosen);
    }

    internal void RecordWrite(FanSpeeds written) => _held = FanSpeedReport.Of(written);

    /// <summary>
    /// Takes in new speeds. The count starts anew, and a time that is going on belongs to the old
    /// speeds, so it does not count any more. The same speeds again change nothing.
    /// </summary>
    /// <param name="held">
    /// What the laptop reported after they were written, or null when they were not, because heat
    /// holds the fans up.
    /// </param>
    internal void Change(FanSpeeds chosen, FanSpeedReport? held)
    {
        ThrowIfInvalid(chosen);
        if ((held is null) != (Status.RaisedToRpm is not null))
        {
            throw new InvalidOperationException(held is null
                ? "The fans are not raised, so new speeds have to be written first."
                : "Heat holds the fans up, so new speeds may not be written yet.");
        }

        _held = held ?? _held;
        if (chosen == Status.Chosen)
        {
            return;
        }

        _counted.Clear();
        _mayCount = false;
        Status = Status with { Chosen = chosen, RaisedTooOften = false };
    }

    internal string Describe(double cpuTemperature, double gpuTemperature)
    {
        string readings = $"CPU Package {cpuTemperature:F1} C, GPU core {gpuTemperature:F1} C";
        if (Status.RaisedToRpm is null)
        {
            return $"Fixed at {Status.Chosen}: {readings}.";
        }

        string tooOften = Status.RaisedTooOften
            ? $" It was raised {TooManyTimes} times within {CountWindow.TotalMinutes:F0} minutes."
            : string.Empty;
        return $"Fixed raised from {Status.Chosen} to {FanRpm.MaximumValue} RPM because of heat: " +
            $"{readings}.{tooOften}";
    }

    private void Count()
    {
        _firstHotAt ??= _time;
        if (!_mayCount || _time - _firstHotAt.Value < CountsAfter)
        {
            return;
        }

        _mayCount = false;
        _counted.RemoveAll(at => _time - at > CountWindow);
        _counted.Add(_time);
        if (_counted.Count >= TooManyTimes)
        {
            Status = Status with { RaisedTooOften = true };
        }
    }

    private ThermalDemandSource Because(bool cpuHot, bool gpuHot)
    {
        ThermalDemandSource now = (cpuHot, gpuHot) switch
        {
            (true, true) => ThermalDemandSource.Equal,
            (true, false) => ThermalDemandSource.Cpu,
            _ => ThermalDemandSource.Gpu
        };
        return Status.RaisedBecause is { } before && before != now
            ? ThermalDemandSource.Equal
            : now;
    }

    private FanSpeeds? WriteUnlessHeld(FanSpeeds speeds) =>
        FanSpeedReport.Of(speeds) == _held ? null : speeds;

    private static void ThrowIfInvalid(FanSpeeds speeds)
    {
        if (!speeds.Fan1.IsValid || !speeds.Fan2.IsValid)
        {
            throw new ArgumentException("Both fan speeds must be valid FanRpm values.");
        }
    }
}
