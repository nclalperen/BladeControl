using BladeControl.Runtime;
using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>Only the shape, so that the tests can be built. Nothing works yet.</summary>
public sealed record AskedFor(int Rpm, double? Temperature, string Words)
{
    public static AskedFor? From(ReportedDecision? reported) => null;
}

/// <summary>Only the shape, so that the tests can be built. Nothing works yet.</summary>
public sealed record CurvePicture(
    IReadOnlyList<StoredThermalCurvePoint> Cpu,
    IReadOnlyList<StoredThermalCurvePoint> Gpu,
    bool IsInUse = false,
    HandoverLimits? CpuLimits = null,
    HandoverLimits? GpuLimits = null,
    AskedFor? Now = null,
    (int Fan1, int Fan2)? Fixed = null)
{
    public string? Speed => null;

    public string? Why => null;

    public string Summary => string.Empty;
}
