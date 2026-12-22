using BladeControl.Runtime;

namespace BladeControl.UI.Services;

/// <summary>Only the shape, so that the tests can be built. Nothing works yet.</summary>
public sealed record ReportedDecision(
    ThermalDecisionDto Decision,
    double? CpuTemperature,
    double? GpuTemperature,
    Guid? SessionId);
