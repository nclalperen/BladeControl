using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using BladeControl.Runtime;
using BladeControl.UI.Ipc;
using BladeControl.UI.Services;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Tests;

/// <summary>
/// What the service itself writes, read with the options of the app's own client. A field that got lost
/// on the way, or got another name on one side, fails here instead of quietly becoming "not known".
/// </summary>
[TestClass]
public sealed class ServiceAnswerTests
{
    /// <summary>
    /// An answer of the installed 0.2.0 at rest, from 27 December 2026. Left out is what the limits do
    /// not need, as the readings.
    /// </summary>
    private const string AtRest =
        """
        {
          "Version": 1,
          "RequestId": "00000000-0000-0000-0000-000000000001",
          "Succeeded": true,
          "Data": {
            "State": "Stopped",
            "SessionId": null,
            "StartTimestamp": null,
            "CurrentProfile": null,
            "CurrentEffectiveFanTargetRpm": null,
            "LatestAuthoritativeTelemetry": null,
            "TelemetryHealth": null,
            "Scheduler": {
              "RequestedPeriod": "00:00:00.5000000",
              "CompletedCycles": 152,
              "LatestStartToStart": "00:00:00.5138906",
              "LatestCycleExecutionDuration": "00:00:00.3874426",
              "LatestDeadlineLateness": "00:00:00.0197458",
              "SlowCycleCount": 1,
              "CatchUpCycleCount": 4,
              "MissedDeadlinePeriods": 0,
              "MaximumCycleExecutionDuration": "00:00:00.8410697",
              "MaximumDeadlineLateness": "00:00:00.3409506",
              "CycleExecution": null,
              "RecentSlowCycleCount": 1,
              "RecentWindowSize": 152,
              "SkippedDeadlines": 0
            },
            "SchedulerHealth": "Degraded: 1 slow cycles in the last 152 (1 this session, max 841 ms).",
            "RuntimeBuild": "0.2.0\u002Be6e46cc40060",
            "LastFailureReason": null,
            "LastStartRejectionReason": null,
            "EmergencyStatus": null,
            "TotalEventCount": 466,
            "RecentEvents": [],
            "PerformanceApplyCount": 2,
            "PerformanceAfterEmergency": null,
            "CpuLimits": {"FullFans":90,"HandsOverIfItStays":95,"HandsOverAtOnce":null,"SlowsDownAt":100},
            "GpuLimits": null,
            "PerformanceChange": null,
            "StopWouldHandOver": false,
            "FixedProtection": {
              "IsWatching": false,
              "ChosenFan1Rpm": null,
              "ChosenFan2Rpm": null,
              "RaisedToRpm": null,
              "RaisedBecause": null,
              "EndedAt": null,
              "EndedBecause": null
            },
            "DynamicEnding": null
          },
          "Error": null
        }
        """;

    private const string CpuLimits =
        """{"FullFans":90,"HandsOverIfItStays":95,"HandsOverAtOnce":null,"SlowsDownAt":100}""";

    /// <param name="what">What is on.</param>
    /// <param name="gpuLimits">What the service names for the GPU then, as JSON. Null for none.</param>
    /// <param name="words">What the line of the CPU says.</param>
    /// <param name="mark">Where its white mark is.</param>
    [DataTestMethod]
    [DataRow("nothing", null, "slows down at 100", 100.0)]
    [DataRow("Fixed", null, "takes over at 95", 95.0)]
    [DataRow("Fixed", OfFixed, "takes over at 95", 95.0)]
    [DataRow("Dynamic", null, "takes over at 95", 95.0)]
    [DataRow("Dynamic", OfDynamic, "takes over at 95", 95.0)]
    public async Task TheLimitsArriveAsTheServiceNamesThem(
        string what,
        string? gpuLimits,
        string words,
        double mark)
    {
        RuntimeStatusDto real = ReadAsTheAppDoes(Answer(what, gpuLimits));

        // And as the service of this build writes it.
        string written = RuntimeIpcDispatcher.SerializeResponse(new RuntimeIpcResponse(
            RuntimeIpcDispatcher.ProtocolVersion,
            Guid.NewGuid(),
            true,
            real,
            null));
        JsonNode data = JsonNode.Parse(written)!["Data"]!;
        Assert.AreEqual(CpuLimits, data["CpuLimits"]?.ToJsonString());
        Assert.AreEqual(gpuLimits, data["GpuLimits"]?.ToJsonString());

        foreach (RuntimeStatusDto status in new[] { real, ReadAsTheAppDoes(written) })
        {
            Assert.AreEqual(new HandoverLimits(90, 95, null, 100), status.CpuLimits);
            Assert.AreEqual(
                gpuLimits is null
                    ? null
                    : new HandoverLimits(what == "Fixed" ? 84 : 87, 89, 91),
                status.GpuLimits);

            using var connection = new RuntimeConnection(
                new FakeRuntimeUiClient { Status = status },
                new ImmediateUiDispatcher());
            await connection.PollOnceAsync(CancellationToken.None);
            TakeoverLine? cpu = TakeoverLine.Cpu(connection);
            Assert.AreEqual(words, cpu?.Words);
            Assert.AreEqual(mark, cpu?.Mark);
        }
    }

    private const string OfFixed =
        """{"FullFans":84,"HandsOverIfItStays":89,"HandsOverAtOnce":91,"SlowsDownAt":null}""";

    private const string OfDynamic =
        """{"FullFans":87,"HandsOverIfItStays":89,"HandsOverAtOnce":91,"SlowsDownAt":null}""";

    /// <summary>The answer at rest, with what the service says differently while something is on.</summary>
    private static string Answer(string what, string? gpuLimits)
    {
        JsonNode answer = JsonNode.Parse(AtRest)!;
        JsonNode data = answer["Data"]!;
        data["GpuLimits"] = gpuLimits is null ? null : JsonNode.Parse(gpuLimits);
        if (what != "nothing")
        {
            data["CurrentProfile"] = what == "Fixed" ? "Fan/Fixed" : "Thermal/default";
            data["CurrentEffectiveFanTargetRpm"] = 3500;
            data["StopWouldHandOver"] = true;
        }

        if (what == "Dynamic")
        {
            data["State"] = "Running";
        }
        else if (what == "Fixed")
        {
            JsonNode protection = data["FixedProtection"]!;
            protection["IsWatching"] = true;
            protection["ChosenFan1Rpm"] = 3500;
            protection["ChosenFan2Rpm"] = 3500;
        }

        return answer.ToJsonString();
    }

    /// <summary>As NamedPipeRuntimeUiClient does it: first the envelope, then what is in it.</summary>
    private static RuntimeStatusDto ReadAsTheAppDoes(string json)
    {
        var options = (JsonSerializerOptions?)typeof(NamedPipeRuntimeUiClient)
            .GetField("ResponseOptions", BindingFlags.NonPublic | BindingFlags.Static)
            ?.GetValue(null);
        Assert.IsNotNull(options, "The client keeps its options under another name now.");
        RuntimeIpcResponse response = JsonSerializer.Deserialize<RuntimeIpcResponse>(json, options)!;
        return ((JsonElement)response.Data!).Deserialize<RuntimeStatusDto>(options)!;
    }
}
