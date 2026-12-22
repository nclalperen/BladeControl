using System.Text.Json;
using BladeControl.Runtime.Tests;
using BladeControl.Telemetry;

namespace BladeControl.Service.Tests;

/// <summary>What the readiness report says about the GPU limits.</summary>
[TestClass]
public sealed class ReadinessReportTests
{
    [TestMethod]
    public void TheReportNamesTheGpuLimitsAsNumbersBesideItsSentence()
    {
        const string Sentence = "max operating 87 C, hardware slowdown 89 C, hardware shutdown 92 C";
        JsonElement report = Report(FakeRuntimeTelemetry.BalancedGpuLimits, Sentence);

        Assert.AreEqual(Sentence, report.GetProperty("GpuThermalLimitDiagnostic").GetString());
        Assert.IsTrue(report.TryGetProperty("GpuLimits", out JsonElement limits));
        Assert.AreEqual(87, limits.GetProperty("FullFans").GetDouble());
        Assert.AreEqual(89, limits.GetProperty("HandsOverIfItStays").GetDouble());
        Assert.AreEqual(91, limits.GetProperty("HandsOverAtOnce").GetDouble());
    }

    [TestMethod]
    public void WithoutLimitsTheReportNamesNone()
    {
        JsonElement report = Report(null, "no validated thermal signature");

        Assert.IsTrue(report.TryGetProperty("GpuLimits", out JsonElement limits));
        Assert.AreEqual(JsonValueKind.Null, limits.ValueKind);
        Assert.IsFalse(report.GetProperty("ThermalOwnershipReady").GetBoolean());
    }

    private static JsonElement Report(GpuThermalLimits? limits, string diagnostic)
    {
        var telemetry = new FakeRuntimeTelemetry(new VirtualRuntimeClock())
        {
            GpuThermalLimits = limits,
            GpuThermalLimitDiagnostic = diagnostic
        };
        return JsonSerializer.SerializeToElement(RuntimeWindowsHost.DescribeQualification(
            telemetry.QualifyThermalOwnership(),
            pawnIoProvenance: null));
    }
}
