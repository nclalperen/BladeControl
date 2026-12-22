using BladeControl.Telemetry;

namespace BladeControl.Runtime;

/// <summary>
/// The three temperatures at which a running session acts on a chip, in degrees Celsius.
/// </summary>
/// <remarks>
/// A report, never an input: nothing in the control path reads it. Used on both sides of the
/// pipe, so that the app needs no numbers of its own.
/// </remarks>
/// <param name="FullFans">From here on both fans run at full speed.</param>
/// <param name="HandsOverIfItStays">
/// From here on the fans go back to the laptop if the chip stays this hot. For the GPU this is
/// also where the chip begins to slow itself down.
/// </param>
/// <param name="HandsOverAtOnce">
/// Here a single reading is enough. For the CPU this is also where the chip slows itself down.
/// </param>
public sealed record HandoverLimits(
    double FullFans,
    double HandsOverIfItStays,
    double HandsOverAtOnce)
{
    /// <summary>What the control loop uses for the CPU, whatever the performance mode.</summary>
    internal static HandoverLimits Cpu { get; } = new(
        TelemetryHealthEvaluator.CpuCriticalCoolingTemperatureCelsius,
        TelemetryHealthEvaluator.CpuSustainedEmergencyTemperatureCelsius,
        TelemetryHealthEvaluator.CpuImmediateEmergencyTemperatureCelsius);

    /// <summary>What the control loop makes of these GPU limits, or null without any.</summary>
    public static HandoverLimits? From(GpuThermalLimits? limits) => limits is null
        ? null
        : new HandoverLimits(
            limits.CriticalCoolingCelsius,
            limits.SustainedEmergencyCelsius,
            limits.ImmediateEmergencyCelsius);
}
