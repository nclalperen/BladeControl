using System.IO;
using BladeControl.Razer;
using BladeControl.Telemetry;
using BladeControl.Thermal;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// The interface reads the cause of an emergency out of the thermal engine's sentence, so these
/// take that sentence from the engine itself. A reworded one fails here instead of quietly
/// turning "Too hot" into the general message.
/// </summary>
[TestClass]
public sealed class CoolingMessageSourceTests
{
    private const string Hot = "Too hot. The laptop now controls the fans.";
    private const string Blind = "Temperature readings stopped. The laptop now controls the fans.";
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TelemetrySource Source = TelemetrySources.CpuPackageTemperature;

    [DataTestMethod]
    [DataRow(100.0, 60.0, "CPU stayed at 95 °C or more.")]
    [DataRow(97.0, 60.0, "CPU stayed at 95 °C or more.")]
    [DataRow(60.0, 79.5, "GPU reached 79.5 °C.")]
    [DataRow(60.0, 77.0, "GPU stayed at 77 °C or more.")]
    public async Task HeatFromTheRealEngineIsCalledHeat(double cpu, double gpu, string detail) =>
        await AssertMessageAsync(
            UntilEmergency((engine, now) => engine.Evaluate(
                Snapshot(Reading(cpu, now), Reading(gpu, now), now), now)),
            Hot,
            detail);

    [DataTestMethod]
    [DataRow("missing")]
    [DataRow("invalid")]
    [DataRow("stale")]
    public async Task LostReadingsFromTheRealEngineAreNotCalledHeat(string fault)
    {
        string cpu = UntilEmergency((engine, now) => engine.Evaluate(
            Snapshot(Broken(now), Reading(60, now), now), now));
        await AssertMessageAsync(cpu, Blind, "CPU temperature was missing or out of date.");

        string gpu = UntilEmergency((engine, now) => engine.Evaluate(
            Snapshot(Reading(60, now), Broken(now), now), now));
        await AssertMessageAsync(gpu, Blind, "GPU temperature was missing or out of date.");

        TelemetryMetric<double> Broken(DateTimeOffset now) => fault switch
        {
            "missing" => TelemetryMetric<double>.Missing(now, Source, "no sample"),
            "invalid" => Reading(-40, now),
            _ => Reading(60, now.AddMinutes(-1))
        };
    }

    [TestMethod]
    public async Task AFailedProviderFromTheRealEngineIsLostReadings() =>
        await AssertMessageAsync(
            UntilEmergency((engine, now) => engine.EvaluateProviderFailure("timed out", now)),
            Blind,
            "BladeControl could not read the temperatures.");

    /// <summary>
    /// The app takes this one line of the service for no change, by its beginning. A reworded one fails
    /// here, and so does another line of the service that begins the same way.
    /// </summary>
    [TestMethod]
    public void TheLineAboutConfirmedLimitsBeginsAsTheServiceWritesIt()
    {
        string source = File.ReadAllText(
            Path.Combine(RepositoryRoot(), "src", "BladeControl.Runtime", "BladeRuntime.cs"));
        StringAssert.Contains(
            source,
            $"$\"{ServiceSentence.LimitsConfirmed}{{_sessionPerformanceMode}}: ");
        Assert.AreEqual(2, source.Split(ServiceSentence.LimitsConfirmed).Length, "One line has it.");
    }

    private static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
            directory is not null;
            directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BladeControl.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not locate BladeControl.sln.");
    }

    private static string UntilEmergency(
        Func<ThermalDecisionEngine, DateTimeOffset, ThermalDecision> evaluate)
    {
        Assert.IsTrue(GpuThermalLimits.TryCreate(
            75,
            77,
            80,
            GpuThermalLimitSource.NvmlTemperatureLimitSpecifications,
            out GpuThermalLimits? limits,
            out _));
        var curve = new ThermalCurve(
            [new(40, new FanRpm(3000)), new(80, new FanRpm(4000))]);
        var engine = new ThermalDecisionEngine(
            new ThermalProfile("message-source", curve, curve),
            new ThermalPolicy { GpuLimits = limits });
        engine.InitializeBaseline(Start.AddSeconds(-1));

        for (int sample = 0; sample < 10; sample++)
        {
            ThermalDecision decision = evaluate(engine, Start.AddMilliseconds(500 * sample));
            if (decision.EmergencyAuto)
            {
                return decision.Reason;
            }
        }

        Assert.Fail("The engine never called an emergency.");
        return string.Empty;
    }

    private static TelemetryMetric<double> Reading(double value, DateTimeOffset now) =>
        TelemetryMetric<double>.Available(value, now, Source);

    private static TelemetrySnapshot Snapshot(
        TelemetryMetric<double> cpu,
        TelemetryMetric<double> gpu,
        DateTimeOffset now) => new(now, cpu, gpu);

    private static async Task AssertMessageAsync(string reason, string title, string detail)
    {
        var client = new FakeRuntimeUiClient
        {
            // The runtime puts its own words in front of the engine's when it reports the result.
            Status = RuntimeUiSampleData.Status(
                state: "EmergencyHandoff",
                emergencyStatus: $"Emergency handoff to Balanced + Auto completed: {reason}")
        };
        using var connection = new RuntimeConnection(client, new ImmediateUiDispatcher());
        await connection.PollOnceAsync(CancellationToken.None);

        EmergencyMessage message = EmergencyMessage.For(connection)!;
        Assert.AreEqual(title, message.Title, reason);
        Assert.AreEqual(detail, message.Detail, reason);
    }
}
