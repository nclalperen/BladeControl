using BladeControl.Runtime;

namespace BladeControl.Cli.Tests;

[TestClass]
public sealed class ThermalIpcCommandTests
{
    private static readonly Guid SessionId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    [TestMethod]
    public async Task ThermalRunUsesOnlyTypedStartAndStopIpcRequests()
    {
        var ipc = new FakeIpcClient((operation, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Success(new StopThermalControlResultDto(
                true,
                true,
                "safe shutdown complete",
                Status("Stopped", totalEventCount: 1))),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Stopped", totalEventCount: 1),
                [Event("SessionStopped", 1)],
                1,
                1,
                false)),
            RuntimeIpcOperation.GetFanState => FanAnswer("Auto/Auto"),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalIpcClientAsync(
            verbose: false,
            ipc,
            cancellation.Token,
            output,
            error);

        Assert.AreEqual(0, exitCode, error.ToString());
        CollectionAssert.AreEqual(
            new[]
            {
                RuntimeIpcOperation.StartThermalControl,
                RuntimeIpcOperation.StopThermalControl,
                RuntimeIpcOperation.GetRuntimeEvents,
                RuntimeIpcOperation.GetFanState
            },
            ipc.Operations);
        Assert.AreEqual(1,
            ipc.Operations.Count(item => item == RuntimeIpcOperation.StopThermalControl));
    }

    [TestMethod]
    public async Task MissingRuntimeHasClearErrorAndNoDirectFallback()
    {
        var ipc = new FakeIpcClient((_, _) => throw new TimeoutException("pipe unavailable"));
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalIpcClientAsync(
            verbose: false,
            ipc,
            CancellationToken.None,
            output,
            error);

        Assert.AreEqual(1, exitCode);
        CollectionAssert.AreEqual(
            new[] { RuntimeIpcOperation.StartThermalControl },
            ipc.Operations);
        StringAssert.Contains(error.ToString(), "No connection to Runtime Core");
        StringAssert.Contains(error.ToString(), "did not start Dynamic");
        StringAssert.Contains(error.ToString(), "BladeControl.Cli service console");
    }

    [TestMethod]
    public async Task RuntimeStartFailureIsSurfacedWithoutRetry()
    {
        var ipc = new FakeIpcClient((_, _) => new RuntimeIpcResponse(
            1,
            Guid.NewGuid(),
            false,
            null,
            "authoritative CPU Package temperature unavailable"));
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalIpcClientAsync(
            verbose: false,
            ipc,
            CancellationToken.None,
            output,
            error);

        Assert.AreEqual(1, exitCode);
        StringAssert.Contains(error.ToString(), "CPU Package temperature unavailable");
        CollectionAssert.AreEqual(
            new[] { RuntimeIpcOperation.StartThermalControl },
            ipc.Operations);
    }

    [TestMethod]
    public async Task VerboseRendersStructuredEventsWithoutChangingRequests()
    {
        RuntimeEventDto protocol = new(
            "ProtocolExchange",
            1,
            new DateTimeOffset(2026, 8, 17, 0, 0, 0, TimeSpan.Zero),
            "Razer command 0x0D82",
            Exchange: new ProtocolExchangeDto(
                0x01,
                "0x0D82",
                true,
                "0001",
                "0002"));
        var ipc = new FakeIpcClient((operation, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Stopped", totalEventCount: 1),
                [protocol],
                1,
                1,
                false)),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalIpcClientAsync(
            verbose: true,
            ipc,
            CancellationToken.None,
            output,
            error);

        Assert.AreEqual(0, exitCode, error.ToString());
        StringAssert.Contains(output.ToString(), "ProtocolExchange #1");
        StringAssert.Contains(output.ToString(), "0x0D82");
        StringAssert.Contains(output.ToString(), "request  0001");
        CollectionAssert.AreEqual(
            new[]
            {
                RuntimeIpcOperation.StartThermalControl,
                RuntimeIpcOperation.GetRuntimeEvents
            },
            ipc.Operations);
    }

    [TestMethod]
    public async Task FinalSessionStoppedEventIsRenderedBeforeSuccessfulReturnSummary()
    {
        RuntimeEventDto firstSample = Event("TelemetrySample", 1) with
        {
            AcquisitionDurationMilliseconds = 12.5
        };
        RuntimeEventDto secondSample = Event("TelemetrySample", 2) with
        {
            Timestamp = firstSample.Timestamp.AddMilliseconds(500),
            AcquisitionDurationMilliseconds = 11.0
        };
        SchedulerMetrics scheduler = SchedulerMetrics.Idle(TimeSpan.FromMilliseconds(500)) with
        {
            CompletedCycles = 2,
            LatestStartToStart = TimeSpan.FromMilliseconds(500),
            LatestCycleExecutionDuration = TimeSpan.FromMilliseconds(20),
            SlowCycleCount = 1,
            MaximumCycleExecutionDuration = TimeSpan.FromMilliseconds(508)
        };
        var ipc = new FakeIpcClient((operation, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Success(new StopThermalControlResultDto(
                true,
                true,
                "safe shutdown complete",
                Status("Stopped", totalEventCount: 3, scheduler: scheduler))),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Stopped", totalEventCount: 3, scheduler: scheduler),
                [firstSample, secondSample, Event("SessionStopped", 3)],
                1,
                3,
                false)),
            RuntimeIpcOperation.GetFanState => FanAnswer("Auto/Auto"),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalIpcClientAsync(
            verbose: true,
            ipc,
            cancellation.Token,
            output,
            error);

        string rendered = output.ToString();
        Assert.AreEqual(0, exitCode, error.ToString());
        int stopRequested = rendered.IndexOf(
            "Runtime Core stop requested",
            StringComparison.Ordinal);
        int stoppedEvent = rendered.IndexOf("SessionStopped #3", StringComparison.Ordinal);
        int stopMessage = rendered.IndexOf("safe shutdown complete", StringComparison.Ordinal);
        Assert.IsTrue(stopRequested >= 0, rendered);
        Assert.IsTrue(stoppedEvent > stopRequested, rendered);
        Assert.IsTrue(stoppedEvent >= 0, rendered);
        Assert.IsTrue(stopMessage > stoppedEvent, rendered);
        StringAssert.Contains(rendered, "Average actual start-to-start    500.0 ms");
        StringAssert.Contains(rendered, "Safe Auto handoff                Completed");
        StringAssert.Contains(rendered, "Original performance restoration Completed");
        StringAssert.Contains(
            rendered,
            "fields above describe the finished session; they are not a current hardware read.");
    }

    /// <summary>
    /// The Stop read Auto, but other software may have taken a fan since. So the summary calls the
    /// handover completed only after one more look.
    /// </summary>
    [DataTestMethod]
    [DataRow("Auto/Auto", true)]
    [DataRow("Manual/Auto", false)]
    [DataRow("refused", false)]
    [DataRow("no connection", false)]
    public async Task ThermalRunCallsTheHandoffCompletedOnlyAfterALook(string fans, bool completed)
    {
        var ipc = new FakeIpcClient((operation, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Success(new StopThermalControlResultDto(
                true,
                true,
                "the service's own message",
                Status("Stopped", totalEventCount: 1))),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Stopped", totalEventCount: 1),
                [Event("SessionStopped", 1)],
                1,
                1,
                false)),
            RuntimeIpcOperation.GetFanState => FanAnswer(fans),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalIpcClientAsync(
            verbose: false,
            ipc,
            cancellation.Token,
            output,
            error);

        Assert.AreEqual(completed ? 0 : 1, exitCode);
        string summary = output.ToString();
        StringAssert.Contains(summary, "the service's own message");
        StringAssert.Contains(
            summary,
            "Safe Auto handoff                " +
            (completed ? "Completed" : "Not confirmed by a later read"));
        StringAssert.Contains(summary, "Original performance restoration Completed");
        string[] advice =
        [
            "The service did not confirm that the laptop controls the fans.",
            "Choose Firmware in the BladeControl app. It asks the laptop to take both fans.",
            "If that does not help, restart Windows. Choose Restart, not Shut down."
        ];
        CollectionAssert.AreEqual(completed ? Array.Empty<string>() : advice, Lines(error));
    }

    [DataTestMethod]
    [DataRow(
        true,
        "Not confirmed (the stop request got no usable answer)",
        DisplayName = "after Ctrl+C")]
    [DataRow(
        false,
        "Not reported (this client did not request stop)",
        DisplayName = "without Ctrl+C")]
    public async Task TheSummarySaysWhetherAStopWasRequested(bool ctrlC, string expected)
    {
        var ipc = new FakeIpcClient((operation, _) =>
            operation == RuntimeIpcOperation.StartThermalControl
                ? Success(Status("Running"))
                : throw new IOException("pipe disconnected"));
        using var cancellation = new CancellationTokenSource();
        if (ctrlC)
        {
            cancellation.Cancel();
        }

        using var output = new StringWriter();
        using var error = new StringWriter();

        int exitCode = await Program.RunThermalIpcClientAsync(
            verbose: false,
            ipc,
            cancellation.Token,
            output,
            error);

        Assert.AreEqual(1, exitCode);
        string summary = output.ToString();
        StringAssert.Contains(summary, $"Safe Auto handoff                {expected}");
        StringAssert.Contains(summary, $"Original performance restoration {expected}");
    }

    [TestMethod]
    public void StoppedRuntimeStatusLabelsDiagnosticValuesAsHistorical()
    {
        SchedulerMetrics scheduler = SchedulerMetrics.Idle(TimeSpan.FromMilliseconds(500)) with
        {
            CompletedCycles = 122,
            LatestStartToStart = TimeSpan.FromMilliseconds(501),
            LatestCycleExecutionDuration = TimeSpan.FromMilliseconds(80),
            LatestDeadlineLateness = TimeSpan.FromMilliseconds(2),
            SlowCycleCount = 7,
            MaximumCycleExecutionDuration = TimeSpan.FromMilliseconds(544)
        };
        var watchdog = new RuntimeRazerModeStateDto(
            "Balanced",
            "Manual",
            "Balanced",
            "Manual",
            true,
            true,
            false,
            false);
        RuntimeStatusDto status = Status(
            "Stopped",
            totalEventCount: 482,
            scheduler: scheduler,
            telemetryHealth: new TelemetryHealthDto("Stale", "sample is historical", false),
            watchdog: watchdog);
        using var output = new StringWriter();

        Program.PrintRuntimeStatus(status, verbose: true, output);

        string rendered = output.ToString();
        StringAssert.Contains(
            rendered,
            "Last session telemetry (historical; not a current hardware read)");
        StringAssert.Contains(
            rendered,
            "Last watchdog observation (historical; not current firmware state)");
        StringAssert.Contains(rendered, "Last session scheduler statistics");
        StringAssert.Contains(rendered, "Balanced + Manual");
        Assert.IsFalse(rendered.Contains(
            "Current watchdog observation",
            StringComparison.Ordinal));
    }

    private static RuntimeEventDto Event(string kind, long sequence) => new(
        kind,
        sequence,
        new DateTimeOffset(2026, 8, 17, 0, 0, 0, TimeSpan.Zero)
            .AddMilliseconds(sequence),
        $"{kind} event",
        SessionId: kind is "SessionStarted" or "SessionStopped" ? SessionId : null);

    internal static RuntimeStatusDto Status(
        string state,
        long totalEventCount = 0,
        SchedulerMetrics? scheduler = null,
        TelemetryHealthDto? telemetryHealth = null,
        RuntimeRazerModeStateDto? watchdog = null) => new(
        state,
        SessionId,
        null,
        null,
        null,
        null,
        null,
        telemetryHealth,
        scheduler ?? new SchedulerMetrics(
            TimeSpan.FromMilliseconds(500),
            0,
            TimeSpan.Zero,
            TimeSpan.Zero,
            TimeSpan.Zero,
            0,
            0,
            0,
            TimeSpan.Zero,
            TimeSpan.Zero,
            DurationStatistics.Empty),
        scheduler?.SlowCycleCount > 0 ? "Degraded" : "Healthy",
        "test",
        watchdog,
        null,
        null,
        null,
        null,
        TimeSpan.Zero,
        null,
        null,
        null,
        null,
        0,
        totalEventCount,
        0,
        0,
        []);

    /// <summary>
    /// The answer to the question who has the fans: "fan 1/fan 2", "refused" or "no connection".
    /// </summary>
    internal static RuntimeIpcResponse FanAnswer(string fans) => fans switch
    {
        "no connection" => throw new TimeoutException("no connection"),
        "refused" => new RuntimeIpcResponse(1, Guid.NewGuid(), false, null, "refused"),
        _ => Success(new FanStateDto(
            new RuntimeModeDto("Silent", fans.Split('/')[0], "Silent", fans.Split('/')[1]),
            0,
            0))
    };

    internal static string[] Lines(StringWriter text) => text.ToString().Split(
        Environment.NewLine,
        StringSplitOptions.RemoveEmptyEntries);

    private static RuntimeIpcResponse Success(object data) => new(
        1,
        Guid.NewGuid(),
        true,
        data,
        null);

    private sealed class FakeIpcClient : IRuntimeIpcClient
    {
        private readonly Func<RuntimeIpcOperation, object?, RuntimeIpcResponse> _handler;

        internal FakeIpcClient(
            Func<RuntimeIpcOperation, object?, RuntimeIpcResponse> handler)
        {
            _handler = handler;
        }

        internal List<RuntimeIpcOperation> Operations { get; } = [];

        public Task<RuntimeIpcResponse> SendAsync(
            RuntimeIpcOperation operation,
            object? payload = null,
            CancellationToken cancellationToken = default)
        {
            _ = cancellationToken;
            Operations.Add(operation);
            return Task.FromResult(_handler(operation, payload));
        }
    }
}
