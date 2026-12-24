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

    private const string ServiceMessage = "the service's own message";
    private const string NotConfirmed =
        "The service did not confirm that the laptop controls the fans.";
    private const string Again = "Try again: runtime stop-thermal";
    private const string Locked =
        "Fan control stays locked until you restart Windows. Choose Restart, not Shut down.";

    /// <summary>A Stop that did not succeed is where the advice is needed most.</summary>
    [DataTestMethod]
    [DataRow("Faulted", "refused", "Not confirmed by Runtime Core")]
    [DataRow("Stopped", "Auto/Auto", "Both fans were read in Auto after the stop")]
    public async Task AStopThatDidNotSucceedIsLookedAtToo(string state, string fans, string handoff)
    {
        bool laptopHasTheFans = fans is "Auto/Auto";

        Outcome outcome = await StopWithCtrlC(
            stopSucceeded: false,
            Status(state, totalEventCount: 1) with { StopWouldHandOver = !laptopHasTheFans },
            fans);

        Assert.AreEqual(1, outcome.ExitCode);
        string[] advice =
        [
            ServiceMessage,
            NotConfirmed,
            Again,
            "If that does not help, restart Windows. Choose Restart, not Shut down."
        ];
        CollectionAssert.AreEqual(
            laptopHasTheFans ? new[] { ServiceMessage } : advice,
            outcome.Errors);
        Assert.AreEqual(
            laptopHasTheFans,
            outcome.Output.Contains("The laptop controls the fans.", StringComparison.Ordinal));
        StringAssert.Contains(outcome.Output, $"Safe Auto handoff                {handoff}");
        StringAssert.Contains(
            outcome.Output,
            "Original performance restoration Not confirmed by Runtime Core");
    }

    /// <summary>The lock is named once, whoever has the fans.</summary>
    [DataTestMethod]
    [DataRow("Auto/Auto", false, Locked)]
    [DataRow(
        "Manual/Auto",
        false,
        NotConfirmed,
        "Restart Windows. Choose Restart, not Shut down.",
        Locked)]
    [DataRow(
        "Manual/Auto",
        true,
        NotConfirmed,
        Again,
        "If that does not help, restart Windows. Fan control stays locked until then. " +
        "Choose Restart, not Shut down.")]
    public async Task AnEmergencyJustBeforeTheStopNamesTheLock(
        string fans,
        bool stopWouldHandOver,
        params string[] expected)
    {
        Outcome outcome = await StopWithCtrlC(
            stopSucceeded: true,
            Status("EmergencyHandoff", totalEventCount: 1) with
            {
                EmergencyStatus = "too hot",
                StopWouldHandOver = stopWouldHandOver
            },
            fans);

        Assert.AreEqual(1, outcome.ExitCode);
        CollectionAssert.AreEqual(
            expected.Prepend(ServiceMessage).ToArray(),
            outcome.Errors);
    }

    /// <summary>
    /// The fans may still be in Manual then, and nobody watches. No Stop was sent, so the advice
    /// is that of <c>runtime perf</c>.
    /// </summary>
    [DataTestMethod]
    [DataRow(
        "too hot",
        true,
        "Stop tries again to give the laptop the fans: runtime stop-thermal",
        Locked)]
    [DataRow(
        null,
        false,
        "Restart Windows. Choose Restart, not Shut down.",
        "Restarting only the Windows service \"BladeControl Runtime\" can be enough.")]
    public async Task AFaultThatEndsDynamicNamesWhatHelps(
        string? emergency,
        bool stopWouldHandOver,
        string first,
        string second)
    {
        RuntimeStatusDto last = Status("Faulted", totalEventCount: 1) with
        {
            LastFailureReason = "why it ended",
            EmergencyStatus = emergency,
            StopWouldHandOver = stopWouldHandOver
        };

        Outcome outcome = await Run(stop: null, last, "refused");

        Assert.AreEqual(1, outcome.ExitCode);
        CollectionAssert.AreEqual(
            new[]
            {
                "why it ended",
                "The service cannot confirm who controls the fans.",
                first,
                second
            },
            outcome.Errors);
    }

    /// <summary>
    /// The emergency gave the fans back and no Stop was sent, so there is no look, only the lock
    /// to name.
    /// </summary>
    [TestMethod]
    public async Task AnEmergencyThatEndsDynamicNamesTheLock()
    {
        RuntimeStatusDto last = Status("EmergencyHandoff", totalEventCount: 1) with
        {
            EmergencyStatus = "too hot"
        };

        Outcome outcome = await Run(stop: null, last, "Auto/Auto");

        Assert.AreEqual(1, outcome.ExitCode);
        CollectionAssert.AreEqual(new[] { "too hot", Locked }, outcome.Errors);
    }

    /// <summary>Its fans are in Manual, and a Stop would end what somebody has just started.</summary>
    [TestMethod]
    public async Task ADynamicThatBeganMeanwhileBringsNoAdvice()
    {
        RuntimeStatusDto other = Status("Running", totalEventCount: 1) with
        {
            SessionId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            StopWouldHandOver = true
        };

        Outcome outcome = await Run(
            new StopThermalControlResultDto(true, true, ServiceMessage, Status("Stopped")),
            other,
            "Manual/Manual");

        Assert.AreEqual(1, outcome.ExitCode);
        Assert.AreEqual(1, outcome.Errors.Length, string.Join(Environment.NewLine, outcome.Errors));
        StringAssert.Contains(outcome.Errors[0], "A different thermal session started");
    }

    private static Task<Outcome> StopWithCtrlC(
        bool stopSucceeded,
        RuntimeStatusDto last,
        string fans) => Run(
            new StopThermalControlResultDto(true, stopSucceeded, ServiceMessage, last),
            last,
            fans);

    /// <summary>One whole thermal run.</summary>
    /// <param name="stop">The answer to Ctrl+C, or null for a run without it.</param>
    /// <param name="last">The status that comes with the last events.</param>
    private static async Task<Outcome> Run(
        StopThermalControlResultDto? stop,
        RuntimeStatusDto last,
        string fans)
    {
        var ipc = new FakeIpcClient((operation, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl when stop is not null => Success(stop),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                last,
                [Event("SessionStopped", 1)],
                1,
                1,
                false)),
            RuntimeIpcOperation.GetFanState => FanAnswer(fans),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        if (stop is not null)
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
        return new Outcome(exitCode, output.ToString(), Lines(error));
    }

    private sealed record Outcome(int ExitCode, string Output, string[] Errors);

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
