using System.Text.Json;
using BladeControl.Runtime;
using BladeControl.Stress;

namespace BladeControl.Stress.Tests;

/// <summary>Which questions go to the service, and what is made of its answers.</summary>
[TestClass]
public sealed class StressServiceTests
{
    private readonly ManualClock _clock = new();
    private readonly PretendPipe _pipe = new();
    private readonly StressService _service;

    public StressServiceTests()
    {
        _pipe.Answers[RuntimeIpcOperation.GetRuntimeStatus] = Answers.Dynamic with
        {
            LatestAuthoritativeTelemetry = Answers.Sample(61, 51, at: 5)
        };
        _pipe.Answers[RuntimeIpcOperation.GetTelemetrySample] = Answers.Sample(71, 41, at: 9);
        SetMode("Balanced", "Balanced", "Low", "High");
        _service = new StressService(_pipe, _clock);
    }

    [TestMethod]
    public async Task WhileDynamicOrFixedRunsTheStatusBringsTheTemperatures()
    {
        foreach (RuntimeStatusDto status in new[] { Answers.Dynamic, Answers.Fixed })
        {
            _pipe.Asked.Clear();
            _pipe.Answers[RuntimeIpcOperation.GetRuntimeStatus] = status with
            {
                LatestAuthoritativeTelemetry = Answers.Sample(61, 51, at: 5)
            };

            ServiceAnswer answer = await _service.AskAsync(CancellationToken.None);

            Assert.AreEqual(61d, answer.Reading!.Sample.CpuPackageTemperatureCelsius.Value);
            Assert.AreEqual(TimeSpan.FromSeconds(0.4), answer.Reading.Took);
            CollectionAssert.DoesNotContain(_pipe.Asked, RuntimeIpcOperation.GetTelemetrySample);
        }
    }

    /// <summary>The status still has the last reading of a Dynamic that ended long ago.</summary>
    [TestMethod]
    public async Task InFirmwareTheTemperaturesAreAskedForAndTheQuestionIsTimed()
    {
        _pipe.Answers[RuntimeIpcOperation.GetRuntimeStatus] = Answers.Firmware with
        {
            LatestAuthoritativeTelemetry = Answers.Sample(61, 51, at: 5)
        };
        _pipe.WhenAsked = operation =>
        {
            if (operation == RuntimeIpcOperation.GetTelemetrySample)
            {
                _clock.Advance(TimeSpan.FromSeconds(0.7));
            }
        };

        ServiceAnswer answer = await _service.AskAsync(CancellationToken.None);

        Assert.AreEqual(71d, answer.Reading!.Sample.CpuPackageTemperatureCelsius.Value);
        Assert.AreEqual(TimeSpan.FromSeconds(0.7), answer.Reading.Took);
    }

    /// <summary>
    /// The open app has started a slow reading. The status waits behind it, and then the sample
    /// comes out of the store at once.
    /// </summary>
    [TestMethod]
    public async Task InFirmwareAStatusThatHadToWaitCountsAsASlowReading()
    {
        _pipe.Answers[RuntimeIpcOperation.GetRuntimeStatus] = Answers.Firmware;
        _pipe.WhenAsked = operation => _clock.Advance(TimeSpan.FromSeconds(
            operation == RuntimeIpcOperation.GetRuntimeStatus ? 1.6 : 0.001));

        ServiceAnswer answer = await _service.AskAsync(CancellationToken.None);

        Assert.AreEqual(TimeSpan.FromSeconds(1.6), answer.Reading!.Took);
    }

    [TestMethod]
    public async Task TemperaturesThatTheServiceRefusesAreMissing()
    {
        _pipe.Answers[RuntimeIpcOperation.GetRuntimeStatus] = Answers.Firmware;
        _ = _pipe.Answers.Remove(RuntimeIpcOperation.GetTelemetrySample);

        Assert.IsNull((await _service.AskAsync(CancellationToken.None)).Reading);
    }

    [TestMethod]
    public async Task OutsideOfItsRestTheServiceIsOnlyAskedForItsState()
    {
        foreach (string state in new[] { "Starting", "Stopping", "EmergencyHandoff", "Faulted" })
        {
            _pipe.Asked.Clear();
            _pipe.Answers[RuntimeIpcOperation.GetRuntimeStatus] = Answers.Status(state);

            ServiceAnswer answer = await _service.AskAsync(CancellationToken.None);

            Assert.IsNull(answer.Reading);
            CollectionAssert.AreEqual(new[] { RuntimeIpcOperation.GetRuntimeStatus }, _pipe.Asked);
        }
    }

    /// <summary>The look can take long, so the temperatures never wait for it.</summary>
    [TestMethod]
    public async Task TheModeIsAQuestionOfItsOwn()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            _pipe.Answers[RuntimeIpcOperation.GetRuntimeStatus] = status;
            _ = await _service.AskAsync(CancellationToken.None);
        }

        CollectionAssert.DoesNotContain(_pipe.Asked, RuntimeIpcOperation.LookAtPerformanceState);

        _pipe.Asked.Clear();
        Assert.AreEqual(Answers.BalancedMode, await Performance());
        CollectionAssert.AreEqual(
            new[] { RuntimeIpcOperation.LookAtPerformanceState },
            _pipe.Asked);

        _ = _pipe.Answers.Remove(RuntimeIpcOperation.LookAtPerformanceState);
        Assert.IsNull(await Performance());
    }

    [TestMethod]
    public async Task TheLevelsOnlyCountInCustom()
    {
        SetMode("Custom", "Custom", "Boost", "High");
        PerformanceInForce? mode = await Performance();

        Assert.AreEqual(new PerformanceInForce("Custom", "Boost", "High"), mode);
        Assert.IsTrue(mode!.IsCpuBoost);
    }

    [TestMethod]
    public async Task TwoZonesThatDisagreeAreNoModeOfTheirOwn()
    {
        SetMode("Balanced", "Silent", "Low", "High");
        Assert.AreEqual("Balanced/Silent", (await Performance())!.Mode);
    }

    [TestMethod]
    public async Task TheGraphicsLimitsComeFromTheReadinessReport()
    {
        _pipe.Answers[RuntimeIpcOperation.GetRuntimeDoctor] = new
        {
            GpuThermalLimitsKnown = true,
            GpuLimits = Answers.Silent
        };
        Assert.AreEqual(
            Answers.Silent,
            await _service.AskGpuLimitsAsync(CancellationToken.None));

        _ = _pipe.Answers.Remove(RuntimeIpcOperation.GetRuntimeDoctor);
        Assert.IsNull(await _service.AskGpuLimitsAsync(CancellationToken.None));
    }

    [TestMethod]
    public async Task AServiceThatDoesNotAnswerIsAFailedQuestion()
    {
        _pipe.WhenAsked = _ => throw new TimeoutException();
        _ = await Assert.ThrowsExceptionAsync<TimeoutException>(
            () => _service.AskAsync(CancellationToken.None));

        _pipe.WhenAsked = _ => { };
        _ = _pipe.Answers.Remove(RuntimeIpcOperation.GetRuntimeStatus);
        _ = await Assert.ThrowsExceptionAsync<FormatException>(
            () => _service.AskAsync(CancellationToken.None));
    }

    /// <summary>A stress test never changes anything in the service.</summary>
    [TestMethod]
    public async Task OnlyReadingQuestionsAreSent()
    {
        foreach (RuntimeStatusDto status in
            new[] { Answers.Dynamic, Answers.Fixed, Answers.Firmware })
        {
            _pipe.Answers[RuntimeIpcOperation.GetRuntimeStatus] = status;
            _ = await _service.AskAsync(CancellationToken.None);
            _ = await Performance();
            _ = await _service.AskGpuLimitsAsync(CancellationToken.None);
        }

        CollectionAssert.IsSubsetOf(
            _pipe.Asked,
            new[]
            {
                RuntimeIpcOperation.GetRuntimeStatus,
                RuntimeIpcOperation.GetRuntimeStatus,
                RuntimeIpcOperation.GetRuntimeStatus,
                RuntimeIpcOperation.GetTelemetrySample,
                RuntimeIpcOperation.LookAtPerformanceState,
                RuntimeIpcOperation.LookAtPerformanceState,
                RuntimeIpcOperation.LookAtPerformanceState,
                RuntimeIpcOperation.GetRuntimeDoctor,
                RuntimeIpcOperation.GetRuntimeDoctor,
                RuntimeIpcOperation.GetRuntimeDoctor
            });
    }

    private Task<PerformanceInForce?> Performance() =>
        _service.LookAtPerformanceAsync(CancellationToken.None);

    private void SetMode(string zone1, string zone2, string cpu, string gpu) =>
        _pipe.Answers[RuntimeIpcOperation.LookAtPerformanceState] = new PerformanceStateDto(
            new RuntimeModeDto(zone1, "Auto", zone2, "Auto"), cpu, gpu, 0, 0);

    /// <summary>Answers like the pipe: with JSON, or with a refusal when it has no answer.</summary>
    private sealed class PretendPipe : IRuntimeIpcClient
    {
        internal Dictionary<RuntimeIpcOperation, object> Answers { get; } = [];

        internal List<RuntimeIpcOperation> Asked { get; } = [];

        internal Action<RuntimeIpcOperation> WhenAsked { get; set; } = _ => { };

        public Task<RuntimeIpcResponse> SendAsync(
            RuntimeIpcOperation operation,
            object? payload = null,
            CancellationToken cancellationToken = default)
        {
            Asked.Add(operation);
            WhenAsked(operation);
            return Task.FromResult(Answers.TryGetValue(operation, out object? data)
                ? new RuntimeIpcResponse(
                    1, Guid.NewGuid(), true, JsonSerializer.SerializeToElement(data), null)
                : new RuntimeIpcResponse(1, Guid.NewGuid(), false, null, "Refused."));
        }
    }
}
