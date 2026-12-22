using BladeControl.Runtime;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Services;

/// <summary>One decision of the service, with the temperatures it was made from.</summary>
/// <param name="Decision">The decision, word for word.</param>
/// <param name="CpuTemperature">Null when it was missing.</param>
/// <param name="GpuTemperature">Null when it was missing.</param>
/// <param name="SessionId">The session it belongs to.</param>
public sealed record ReportedDecision(
    ThermalDecisionDto Decision,
    double? CpuTemperature,
    double? GpuTemperature,
    Guid? SessionId)
{
    /// <summary>The newest decision among these events, or null without one.</summary>
    public static ReportedDecision? In(RuntimeEventBatchDto batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ThermalDecisionDto? decision = null;
        ThermalTelemetrySampleDto? sample = null;
        ThermalTelemetrySampleDto? decidedOn = null;
        foreach (RuntimeEventDto item in batch.Events.OrderBy(item => item.Sequence))
        {
            if (item.Kind is "SessionStarted")
            {
                // What came before it was decided for another session.
                decision = null;
                sample = null;
            }

            // The service reports the readings first, and then what it made of them.
            sample = item.Telemetry ?? sample;
            if (item.ThermalDecision is { } made)
            {
                decision = made;
                decidedOn = sample;
            }
        }

        if (decision is null)
        {
            return null;
        }

        // The write of a new speed can stand between the two and push the readings out of reach.
        decidedOn ??= batch.Status.LatestAuthoritativeTelemetry;
        return new ReportedDecision(
            decision,
            TakeoverLine.ValueOf(decidedOn?.CpuPackageTemperatureCelsius),
            TakeoverLine.ValueOf(decidedOn?.GpuTemperatureCelsius),
            batch.Status.SessionId);
    }
}
