using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;

namespace BladeControl.UI.Tests;

/// <summary>
/// The real fan speed on its way from the service to the app and to the command line, which read an
/// answer with different options. Services and clients of different age go on understanding each other.
/// </summary>
[TestClass]
public sealed class FanSpeedStatusTests
{
    [DataTestMethod]
    [DataRow(2010, 2590, 1.25, null)]
    [DataRow(2010, 2590, 12.5, "a fixed word")]
    [DataRow(2010, null, 1.25, null)]
    [DataRow(null, null, null, "a fixed word")]
    [DataRow(null, null, null, null)]
    public void TheSpeedArrivesAsItWasSent(int? fan1, int? fan2, double? age, string? whyNot)
    {
        var speed = new FanSpeed(fan1, fan2, age, whyNot);
        string sent = Sent(speed).ToJsonString();

        Assert.AreEqual(speed, Read(sent, AppOptions).FanSpeed);
        Assert.AreEqual(speed, Read(sent, CommandLineOptions).FanSpeed);
    }

    [TestMethod]
    public void AStatusWithoutTheFieldReadsAsNull()
    {
        JsonObject answer = Sent(new FanSpeed(2010, 2590, 1.25));
        Assert.IsTrue(answer["Data"]!.AsObject().Remove("FanSpeed"));
        string sent = answer.ToJsonString();

        Assert.IsNull(Read(sent, AppOptions).FanSpeed);
        Assert.IsNull(Read(sent, CommandLineOptions).FanSpeed);
    }

    /// <summary>
    /// An older client meets a new field as one that it does not know. It reads the rest. Only the
    /// service refuses unknown fields, and only in a request.
    /// </summary>
    [TestMethod]
    public void AFieldThatTheClientDoesNotKnowIsPassedOver()
    {
        var speed = new FanSpeed(2010, 2590, 1.25);
        JsonObject answer = Sent(speed);
        JsonObject status = answer["Data"]!.AsObject();
        status["FromANewerService"] = new JsonObject { ["Number"] = 1 };
        status["FanSpeed"]!["FromANewerService"] = "a word";
        string sent = answer.ToJsonString();

        foreach (JsonSerializerOptions? options in new[] { AppOptions, CommandLineOptions })
        {
            RuntimeStatusDto read = Read(sent, options);
            Assert.AreEqual("Stopped", read.State);
            Assert.AreEqual(speed, read.FanSpeed);
        }
    }

    /// <summary>
    /// What the app has after the service filled its status with this speed and sent it: through the
    /// service's own mapping, its answer as text and the options with which the app reads.
    /// </summary>
    internal static FanSpeed? FromServiceToApp(FanSpeed? speed) =>
        Read(Sent(Mapped(speed)).ToJsonString(), AppOptions).FanSpeed;

    /// <summary>The service's own way from what it knows to what it sends. It is not public.</summary>
    private static RuntimeStatusDto Mapped(FanSpeed? speed)
    {
        var status = new RuntimeStatus(
            RuntimeState.Stopped,
            SessionId: null,
            StartTimestamp: null,
            CurrentProfile: null,
            CapturedOriginalPerformanceState: null,
            CurrentEffectiveFanTargetRpm: null,
            LatestAuthoritativeTelemetry: null,
            TelemetryHealth: null,
            Scheduler: SchedulerMetrics.Idle(TimeSpan.FromMilliseconds(500)),
            SchedulerHealth: "Idle",
            RuntimeBuild: "test",
            LastRazerWatchdogState: null,
            LastRazerWatchdogObservedAt: null,
            LastFailureReason: null,
            LastStartRejectionReason: null,
            EmergencyStatus: null,
            LastTelemetryAcquisitionDuration: TimeSpan.Zero,
            TelemetryAcquisition: DurationStatistics.Empty,
            ActuatorDuration: DurationStatistics.Empty,
            CpuAcquisition: DurationStatistics.Empty,
            GpuAcquisition: DurationStatistics.Empty,
            WatchdogCoalescedCount: 0,
            TotalEventCount: 0,
            RetainedThermalDecisionCount: 0,
            RetainedThermalTraceCount: 0,
            RecentEvents: [])
        {
            FanSpeed = speed
        };
        return (RuntimeStatusDto)typeof(RuntimeStatusDto).Assembly
            .GetType("BladeControl.Runtime.RuntimeIpcDtoMapper", throwOnError: true)!
            .GetMethod("ToSummaryDto", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [status])!;
    }

    /// <summary>The options with which the app really reads an answer.</summary>
    private static JsonSerializerOptions AppOptions =>
        (JsonSerializerOptions)typeof(NamedPipeRuntimeUiClient).GetField(
            "ResponseOptions",
            BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    /// <summary>The command line reads with none of its own.</summary>
    private static JsonSerializerOptions? CommandLineOptions => null;

    /// <summary>The answer as the service writes it.</summary>
    private static JsonObject Sent(FanSpeed speed) =>
        Sent(RuntimeUiSampleData.Status() with { FanSpeed = speed });

    private static JsonObject Sent(RuntimeStatusDto status) =>
        JsonNode.Parse(RuntimeIpcDispatcher.SerializeResponse(new RuntimeIpcResponse(
            RuntimeIpcDispatcher.ProtocolVersion,
            Guid.NewGuid(),
            true,
            status,
            null)))!.AsObject();

    /// <summary>First the envelope and then the status in it, as both clients do.</summary>
    private static RuntimeStatusDto Read(string sent, JsonSerializerOptions? options)
    {
        RuntimeIpcResponse response = JsonSerializer.Deserialize<RuntimeIpcResponse>(sent, options)!;
        return ((JsonElement)response.Data!).Deserialize<RuntimeStatusDto>(options)!;
    }
}
