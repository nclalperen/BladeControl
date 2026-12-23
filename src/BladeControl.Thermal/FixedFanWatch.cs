using BladeControl.Razer;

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

/// <summary>Not there yet: it never raises, never goes back and counts nothing.</summary>
internal sealed class FixedFanWatch
{
    internal FixedFanWatch(FanSpeeds chosen, FanSpeedReport held)
    {
        Status = new FixedFanStatus(chosen);
        _ = held;
    }

    internal FixedFanStatus Status { get; }

    internal FanSpeeds InForce => Status.Chosen;

    internal void Tick(DateTimeOffset now) => _ = now;

    internal FanSpeeds? Judge(bool cpuHot, bool gpuHot, bool cool, int coolReadingsNeeded) => null;

    internal void RecordWrite(FanSpeeds written) => _ = written;

    internal void Change(FanSpeeds chosen, FanSpeedReport? held) => _ = (chosen, held);

    internal string Describe(double cpuTemperature, double gpuTemperature) =>
        $"Fixed at {Status.Chosen}: {cpuTemperature:F1} C, {gpuTemperature:F1} C.";
}
