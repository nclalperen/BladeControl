using BladeControl.Telemetry;

namespace BladeControl.Runtime;

/// <summary>
/// The temperatures at which a running session acts on a chip, in degrees Celsius.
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
/// Here a single reading is enough. Null when no single reading is, as for the CPU.
/// </param>
/// <param name="SlowsDownAt">
/// Where the chip slows itself down, when that is none of the numbers above. It is the chip's own
/// limit, and a session does nothing there. The app falls back to
/// <paramref name="HandsOverIfItStays"/> when it is null, as for the GPU.
/// </param>
public sealed record HandoverLimits(
    double FullFans,
    double HandsOverIfItStays,
    double? HandsOverAtOnce,
    double? SlowsDownAt = null)
{
    /// <summary>What the control loop uses for the CPU, whatever the performance mode.</summary>
    internal static HandoverLimits Cpu { get; } = new(
        TelemetryHealthEvaluator.CpuCriticalCoolingTemperatureCelsius,
        TelemetryHealthEvaluator.CpuSustainedEmergencyTemperatureCelsius,
        HandsOverAtOnce: null,
        SlowsDownAt: TelemetryHealthEvaluator.CpuSlowsItselfDownTemperatureCelsius);

    /// <summary>What Dynamic makes of these GPU limits, or null without any.</summary>
    public static HandoverLimits? From(GpuThermalLimits? limits) => limits is null
        ? null
        : new HandoverLimits(
            limits.CriticalCoolingCelsius,
            limits.SustainedEmergencyCelsius,
            limits.ImmediateEmergencyCelsius);

    /// <summary>The same for a Fixed that is watched, which has full fans a little earlier.</summary>
    internal static HandoverLimits? ForFixed(GpuThermalLimits? limits) => From(limits) is { } ofDynamic
        ? ofDynamic with
        {
            FullFans = ofDynamic.FullFans - GpuThermalLimits.FixedEarlierPolicyMarginCelsius
        }
        : null;
}
