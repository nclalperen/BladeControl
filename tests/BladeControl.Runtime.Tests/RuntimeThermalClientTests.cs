using BladeControl.Runtime;

namespace BladeControl.Runtime.Tests;

[TestClass]
public sealed class RuntimeThermalClientTests
{
    private static readonly Guid SessionId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    [TestMethod]
    public async Task CancellationSendsExactlyOneTypedStopAndHasNoDirectOwner()
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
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
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            cancellationToken: cancellation.Token);

        CollectionAssert.AreEqual(
            new[]
            {
                RuntimeIpcOperation.StartThermalControl,
                RuntimeIpcOperation.StopThermalControl,
                RuntimeIpcOperation.GetRuntimeEvents
            },
            ipc.Operations);
        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(result.StopRequested);
        Assert.AreEqual(1,
            ipc.Operations.Count(item => item == RuntimeIpcOperation.StopThermalControl));
        AssertNoDirectHardwareDependencies(client);
    }

    [TestMethod]
    public async Task RuntimeUnavailableFailsWithoutDirectFallback()
    {
        var ipc = new ScriptedIpcClient((_, _, _) => throw new TimeoutException("no pipe"));
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync("default");

        Assert.AreEqual(RuntimeThermalClientOutcome.RuntimeUnavailable, result.Outcome);
        StringAssert.Contains(result.Message, "No connection to Runtime Core");
        CollectionAssert.AreEqual(
            new[] { RuntimeIpcOperation.StartThermalControl },
            ipc.Operations);
        Assert.IsFalse(result.StopRequested);
        AssertNoDirectHardwareDependencies(client);
    }

    /// <summary>A service that is busy gives no connection either, so both are named.</summary>
    [TestMethod]
    public async Task AStartWithoutAConnectionSaysThatNothingWasStarted()
    {
        RuntimeThermalClientResult result = await StartThatFailsWith(new TimeoutException("no pipe"));

        Assert.AreEqual(RuntimeThermalClientOutcome.RuntimeUnavailable, result.Outcome);
        Assert.AreEqual(
            string.Join(
                Environment.NewLine,
                "No connection to Runtime Core, so this command did not start Dynamic. " +
                "The service may be busy or not running.",
                "Try again, or look with: runtime status",
                "If it is not running, start the Windows service \"BladeControl Runtime\", " +
                "or run: BladeControl.Cli service console"),
            result.Message);
    }

    [DataTestMethod]
    [DataRow("the pipe broke")]
    [DataRow("no usable answer")]
    public async Task AStartThatMayHaveArrivedSaysThatDynamicMayRun(string what)
    {
        RuntimeThermalClientResult result = await StartThatFailsWith(what is "the pipe broke"
            ? new IOException(what)
            : new System.Text.Json.JsonException(what));

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        Assert.AreEqual(
            string.Join(
                Environment.NewLine,
                $"Contact with Runtime Core broke during the start: {what}",
                "Dynamic may be running. Look with: runtime status. " +
                "Stop it with: runtime stop-thermal."),
            result.Message);
    }

    [TestMethod]
    public async Task SomethingElseOnThePipeIsNamed()
    {
        RuntimeThermalClientResult result = await StartThatFailsWith(
            new UnauthorizedAccessException("The process on the pipe is not the service."));

        Assert.AreEqual(RuntimeThermalClientOutcome.RuntimeUnavailable, result.Outcome);
        Assert.AreEqual(
            "This command did not start Dynamic: The process on the pipe is not the service.",
            result.Message);
    }

    /// <summary>The start is sent once, whatever becomes of it, and nothing follows it.</summary>
    private static async Task<RuntimeThermalClientResult> StartThatFailsWith(Exception failure)
    {
        var ipc = new ScriptedIpcClient((_, _, _) => throw failure);
        RuntimeThermalClientResult result =
            await new RuntimeThermalClient(ipc, TimeSpan.Zero).RunAsync("default");
        CollectionAssert.AreEqual(
            new[] { RuntimeIpcOperation.StartThermalControl },
            ipc.Operations);
        Assert.IsFalse(result.Succeeded);
        Assert.IsFalse(result.StopRequested);
        return result;
    }

    [TestMethod]
    public async Task StartFailureIsSurfacedWithoutRetryOrStop()
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => new RuntimeIpcResponse(
            1,
            Guid.NewGuid(),
            false,
            null,
            operation == RuntimeIpcOperation.StartThermalControl
                ? "authoritative GPU temperature unavailable"
                : "unexpected"));
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync("default");

        Assert.AreEqual(RuntimeThermalClientOutcome.StartRejected, result.Outcome);
        StringAssert.Contains(result.Message, "GPU temperature unavailable");
        CollectionAssert.AreEqual(
            new[] { RuntimeIpcOperation.StartThermalControl },
            ipc.Operations);
    }

    [TestMethod]
    public async Task RuntimeFaultExitsWithoutSecondStopOrRecoveryRequest()
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Faulted", "ownership lost", totalEventCount: 1),
                [Event("OwnershipLost", 1)],
                1,
                1,
                false)),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync("default");

        Assert.AreEqual(RuntimeThermalClientOutcome.RuntimeFaulted, result.Outcome);
        StringAssert.Contains(result.Message, "ownership lost");
        Assert.IsFalse(ipc.Operations.Contains(RuntimeIpcOperation.StopThermalControl));
        CollectionAssert.AreEqual(
            new[]
            {
                RuntimeIpcOperation.StartThermalControl,
                RuntimeIpcOperation.GetRuntimeEvents
            },
            ipc.Operations);
    }

    [TestMethod]
    public async Task StructuredEventRenderingDoesNotChangeClientBehavior()
    {
        string[] eventKinds =
        [
            "SessionStarted",
            "TelemetrySample",
            "ThermalDecision",
            "FanTargetChanged",
            "RazerWatchdogCheck",
            "SchedulerOverrun",
            "EmergencyHandoff",
            "OwnershipLost",
            "RecoveryAttempt",
            "RecoveryResult",
            "SessionStopped",
            "ProtocolExchange"
        ];
        RuntimeEventDto[] events = eventKinds
            .Select((kind, index) => Event(kind, index + 1))
            .ToArray();
        (RuntimeThermalClientResult plain, RuntimeIpcOperation[] plainOperations) =
            await RunTerminalBatchAsync(events, eventReceived: null);
        var received = new List<string>();
        (RuntimeThermalClientResult verbose, RuntimeIpcOperation[] verboseOperations) =
            await RunTerminalBatchAsync(events, item => received.Add(item.Kind));
        (RuntimeThermalClientResult brokenRenderer, RuntimeIpcOperation[] brokenOperations) =
            await RunTerminalBatchAsync(
                events,
                _ => throw new IOException("injected renderer failure"));

        Assert.IsTrue(plain.Succeeded);
        Assert.IsTrue(verbose.Succeeded);
        CollectionAssert.AreEqual(plainOperations, verboseOperations);
        CollectionAssert.AreEqual(plainOperations, brokenOperations);
        CollectionAssert.AreEqual(eventKinds, received);
        Assert.IsFalse(verbose.StopRequested);
        Assert.IsTrue(brokenRenderer.Succeeded);
    }

    [TestMethod]
    public async Task CancellationDrainsAllFinalBatchesThroughTargetSessionStopped()
    {
        var received = new List<long>();
        var requestedCursors = new List<long>();
        var ipc = new ScriptedIpcClient((operation, payload, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Success(new StopThermalControlResultDto(
                true,
                true,
                "safe shutdown complete",
                Status("Stopped", totalEventCount: 4))),
            RuntimeIpcOperation.GetRuntimeEvents => FinalBatch(payload),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            eventReceived: item => received.Add(item.Sequence),
            cancellationToken: cancellation.Token);

        Assert.IsTrue(result.Succeeded, result.Message);
        CollectionAssert.AreEqual(new long[] { 1, 2, 3, 4 }, received);
        CollectionAssert.AreEqual(new long[] { 0, 2 }, requestedCursors);
        Assert.AreEqual("SessionStopped", Event("SessionStopped", received[^1]).Kind);
        Assert.AreEqual(1,
            ipc.Operations.Count(item => item == RuntimeIpcOperation.StopThermalControl));

        RuntimeIpcResponse FinalBatch(object? payload)
        {
            var request = (GetRuntimeEventsRequest)payload!;
            requestedCursors.Add(request.AfterSequence);
            return request.AfterSequence == 0
                ? Success(new RuntimeEventBatchDto(
                    Status("Stopped", totalEventCount: 4),
                    [Event("ProtocolExchange", 1), Event("ProtocolExchange", 2)],
                    1,
                    4,
                    false))
                : Success(new RuntimeEventBatchDto(
                    Status("Stopped", totalEventCount: 4),
                    [Event("ProtocolExchange", 3), Event("SessionStopped", 4)],
                    1,
                    4,
                    false));
        }
    }

    [TestMethod]
    public async Task FinalDrainTimeoutIsBoundedAndDoesNotSendSecondStop()
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Success(new StopThermalControlResultDto(
                true,
                true,
                "safe shutdown complete",
                Status("Stopped"))),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Running"),
                [],
                0,
                0,
                false)),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(
            ipc,
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(40));

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            cancellationToken: cancellation.Token);

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        StringAssert.Contains(result.Message, "timed out");
        StringAssert.Contains(result.Message, "No second stop request");
        Assert.AreEqual(1,
            ipc.Operations.Count(item => item == RuntimeIpcOperation.StopThermalControl));
        Assert.IsTrue(ipc.Operations.Count < 20, "The bounded drain should not busy-loop.");
    }

    [TestMethod]
    public async Task FaultObservedDuringCancellationDoesNotSendStop()
    {
        using var cancellation = new CancellationTokenSource();
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => FaultBatch(),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            cancellationToken: cancellation.Token);

        Assert.AreEqual(RuntimeThermalClientOutcome.RuntimeFaulted, result.Outcome);
        Assert.IsFalse(ipc.Operations.Contains(RuntimeIpcOperation.StopThermalControl));

        RuntimeIpcResponse FaultBatch()
        {
            cancellation.Cancel();
            return Success(new RuntimeEventBatchDto(
                Status("Faulted", "emergency handoff", totalEventCount: 1),
                [Event("EmergencyHandoff", 1)],
                1,
                1,
                false));
        }
    }

    [TestMethod]
    public async Task EventCursorDoesNotRenderDuplicateEvents()
    {
        var received = new List<long>();
        var ipc = new ScriptedIpcClient((operation, payload, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => BatchForCursor(payload),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            eventReceived: item => received.Add(item.Sequence));

        Assert.IsTrue(result.Succeeded, result.Message);
        CollectionAssert.AreEqual(new long[] { 1, 2, 3 }, received);

        static RuntimeIpcResponse BatchForCursor(object? payload)
        {
            var request = (GetRuntimeEventsRequest)payload!;
            return request.AfterSequence == 0
                ? Success(new RuntimeEventBatchDto(
                    Status("Running", totalEventCount: 2),
                    [Event("TelemetrySample", 1), Event("ThermalDecision", 2)],
                    1,
                    2,
                    false))
                : Success(new RuntimeEventBatchDto(
                    Status("Stopped", totalEventCount: 3),
                    [Event("ThermalDecision", 2), Event("SessionStopped", 3)],
                    1,
                    3,
                    false));
        }
    }

    [TestMethod]
    public async Task TruncatedHistoryIsReportedAndDrainContinuesFromOldestRetainedEvent()
    {
        RuntimeEventBatchDto? observedBatch = null;
        long? requestedCursor = null;
        var ipc = new ScriptedIpcClient((operation, payload, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl =>
                Success(Status("Running", totalEventCount: 5)),
            RuntimeIpcOperation.StopThermalControl => Success(new StopThermalControlResultDto(
                true,
                true,
                "safe shutdown complete",
                Status("Stopped", totalEventCount: 12))),
            RuntimeIpcOperation.GetRuntimeEvents => GapBatch(payload),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            batchReceived: batch => observedBatch = batch,
            cancellationToken: cancellation.Token);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(4, requestedCursor);
        Assert.IsNotNull(observedBatch);
        Assert.IsTrue(observedBatch.GapDetected);
        Assert.AreEqual(10, observedBatch.OldestAvailableSequence);

        RuntimeIpcResponse GapBatch(object? payload)
        {
            requestedCursor = ((GetRuntimeEventsRequest)payload!).AfterSequence;
            return Success(new RuntimeEventBatchDto(
                Status("Stopped", totalEventCount: 12),
                [
                    Event("ProtocolExchange", 10),
                    Event("ProtocolExchange", 11),
                    Event("SessionStopped", 12)
                ],
                10,
                12,
                true));
        }
    }

    [TestMethod]
    public async Task DisconnectDuringFinalDrainFailsCleanlyWithoutDirectRecovery()
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Success(new StopThermalControlResultDto(
                true,
                true,
                "safe shutdown complete",
                Status("Stopped", totalEventCount: 1))),
            RuntimeIpcOperation.GetRuntimeEvents => throw new IOException("pipe disconnected"),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            cancellationToken: cancellation.Token);

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        StringAssert.Contains(result.Message, "final event draining failed");
        StringAssert.Contains(result.Message, "pipe disconnected");
        Assert.IsNotNull(result.StopResult);
        Assert.IsTrue(result.StopResult.Succeeded);
        Assert.AreEqual(1,
            ipc.Operations.Count(item => item == RuntimeIpcOperation.StopThermalControl));
        AssertNoDirectHardwareDependencies(client);
    }

    [TestMethod]
    public async Task CursorMovingBackwardsFailsExplicitlyWithoutStopOrRetry()
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl =>
                Success(Status("Running", totalEventCount: 5)),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Running", totalEventCount: 2),
                [Event("TelemetrySample", 2)],
                1,
                2,
                false)),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync("default");

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        StringAssert.Contains(result.Message, "cursor metadata moved backwards");
        StringAssert.Contains(result.Message, "runtime may have restarted");
        Assert.IsFalse(ipc.Operations.Contains(RuntimeIpcOperation.StopThermalControl));
    }

    [TestMethod]
    public async Task DifferentSessionTransitionIsRejectedWithoutRenderingForeignEvent()
    {
        Guid differentSession = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var received = new List<long>();
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Running", totalEventCount: 1),
                [Event("SessionStarted", 1) with { SessionId = differentSession }],
                1,
                1,
                false)),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            eventReceived: item => received.Add(item.Sequence));

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        StringAssert.Contains(result.Message, "different thermal session");
        Assert.AreEqual(0, received.Count);
        Assert.IsFalse(ipc.Operations.Contains(RuntimeIpcOperation.StopThermalControl));
    }

    [TestMethod]
    public async Task ABusyServiceIsAskedAgainAndEveryEventArrivesOnce()
    {
        var received = new List<long>();
        var cursors = new List<long>();
        var ipc = new ScriptedIpcClient((operation, payload, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => Answer(payload),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            eventReceived: item => received.Add(item.Sequence));

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(RuntimeThermalClientOutcome.Stopped, result.Outcome);
        CollectionAssert.AreEqual(new long[] { 1, 2, 3 }, received);
        CollectionAssert.AreEqual(new long[] { 0, 2, 2, 2 }, cursors);

        RuntimeIpcResponse Answer(object? payload)
        {
            cursors.Add(((GetRuntimeEventsRequest)payload!).AfterSequence);
            return cursors.Count switch
            {
                1 => Success(new RuntimeEventBatchDto(
                    Status("Running", totalEventCount: 2),
                    [Event("TelemetrySample", 1), Event("ThermalDecision", 2)],
                    1,
                    2,
                    false)),
                2 or 3 => throw NoConnection(),
                _ => Success(new RuntimeEventBatchDto(
                    Status("Stopped", totalEventCount: 3),
                    [Event("ThermalDecision", 2), Event("SessionStopped", 3)],
                    1,
                    3,
                    false))
            };
        }
    }

    [TestMethod]
    public async Task AStopThatFoundNoConnectionIsTriedAgainUntilOneGetsThrough()
    {
        int tries = 0;
        int arrived = 0;
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Stop(),
            RuntimeIpcOperation.GetRuntimeEvents => LastEvents(),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            cancellationToken: cancellation.Token);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(RuntimeThermalClientOutcome.CancelledAndStopped, result.Outcome);
        Assert.AreEqual(3, tries);
        Assert.AreEqual(1, arrived);

        RuntimeIpcResponse Stop()
        {
            if (++tries <= 2)
            {
                throw NoConnection();
            }

            arrived++;
            return StopAnswer();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AStopThatMayHaveArrivedIsNeverSentAgain(bool afterATryWithoutConnection)
    {
        int tries = 0;
        int mayHaveArrived = 0;
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Stop(),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            cancellationToken: cancellation.Token);

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        Assert.IsTrue(result.StopRequested);
        StringAssert.Contains(result.Message, "pipe disconnected");
        AssertSaysDynamicMayStillRun(result);
        Assert.AreEqual(1, mayHaveArrived);

        RuntimeIpcResponse Stop()
        {
            if (++tries == 1 && afterATryWithoutConnection)
            {
                throw NoConnection();
            }

            mayHaveArrived++;
            throw new IOException("pipe disconnected");
        }
    }

    [TestMethod]
    [DataRow(RuntimeIpcOperation.GetRuntimeEvents)]
    [DataRow(RuntimeIpcOperation.StopThermalControl)]
    public async Task AServiceThatNeverAnswersIsGivenUpAfterTheLimit(RuntimeIpcOperation silent)
    {
        var ipc = new ScriptedIpcClient((operation, _, _) =>
            operation == RuntimeIpcOperation.StartThermalControl
                ? Success(Status("Running"))
                : throw NoConnection());
        using var cancellation = new CancellationTokenSource();
        if (silent == RuntimeIpcOperation.StopThermalControl)
        {
            cancellation.Cancel();
        }

        var client = new RuntimeThermalClient(
            ipc,
            TimeSpan.Zero,
            noAnswerTimeout: TimeSpan.FromMilliseconds(200));

        RuntimeThermalClientResult result = await client.RunAsync(
                "default",
                cancellationToken: cancellation.Token)
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        Assert.IsFalse(result.Succeeded);
        AssertSaysDynamicMayStillRun(result);
        Assert.IsTrue(
            ipc.Operations.Count(item => item == silent) > 1,
            "It must try more than once before it gives up.");
        Assert.IsTrue(
            ipc.Operations.Count < 40,
            "It must pause between two tries.");
        Assert.IsTrue(ipc.Operations.Skip(1).All(item => item == silent));
    }

    [TestMethod]
    public async Task CtrlCWhileTheServiceIsBusySendsTheStop()
    {
        using var cancellation = new CancellationTokenSource();
        int arrived = 0;
        var ipc = new ScriptedIpcClient((operation, _, count) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => Stop(),
            RuntimeIpcOperation.GetRuntimeEvents when arrived > 0 => LastEvents(),
            RuntimeIpcOperation.GetRuntimeEvents => Busy(count),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            cancellationToken: cancellation.Token);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(RuntimeThermalClientOutcome.CancelledAndStopped, result.Outcome);
        Assert.AreEqual(1, arrived);
        Assert.AreEqual(
            RuntimeIpcOperation.StopThermalControl,
            ipc.Operations[3],
            "After Ctrl+C the next request must be the Stop.");

        RuntimeIpcResponse Busy(int count)
        {
            if (count == 3)
            {
                cancellation.Cancel();
            }

            throw NoConnection();
        }

        RuntimeIpcResponse Stop()
        {
            arrived++;
            return StopAnswer();
        }
    }

    /// <summary>
    /// Ctrl+C comes while the last request for events is still under way, and that request does not
    /// work. The Stop is sent all the same, once.
    /// </summary>
    [DataTestMethod]
    [DataRow("the limit passes")]
    [DataRow("the pipe breaks")]
    [DataRow("the service refuses")]
    public async Task CtrlCDuringARequestThatEndsTheAskingSendsTheStop(string end)
    {
        using var cancellation = new CancellationTokenSource();
        var ipc = new ScriptedIpcClient((operation, _, count) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => StopAnswer(),
            RuntimeIpcOperation.GetRuntimeEvents when count > 2 => LastEvents(),
            RuntimeIpcOperation.GetRuntimeEvents => PressedMeanwhile(),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(
            ipc,
            TimeSpan.Zero,
            noAnswerTimeout: TimeSpan.FromMilliseconds(20));

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            cancellationToken: cancellation.Token);

        Assert.IsTrue(result.Succeeded, result.Message);
        Assert.AreEqual(RuntimeThermalClientOutcome.CancelledAndStopped, result.Outcome);
        CollectionAssert.AreEqual(
            new[]
            {
                RuntimeIpcOperation.StartThermalControl,
                RuntimeIpcOperation.GetRuntimeEvents,
                RuntimeIpcOperation.StopThermalControl,
                RuntimeIpcOperation.GetRuntimeEvents
            },
            ipc.Operations);

        RuntimeIpcResponse PressedMeanwhile()
        {
            cancellation.Cancel();
            switch (end)
            {
                case "the limit passes":
                    Thread.Sleep(60);
                    throw NoConnection();
                case "the pipe breaks":
                    throw new IOException("pipe disconnected");
                default:
                    return new RuntimeIpcResponse(1, Guid.NewGuid(), false, null, "refused");
            }
        }
    }

    /// <summary>
    /// While the service was busy, Dynamic ended and more events came up than one answer holds.
    /// </summary>
    [DataTestMethod]
    [DataRow("Stopped", null, RuntimeThermalClientOutcome.Stopped)]
    [DataRow("Faulted", "ownership lost", RuntimeThermalClientOutcome.RuntimeFaulted)]
    public async Task EveryEventArrivesWhenDynamicEndedMeanwhile(
        string state,
        string? failure,
        RuntimeThermalClientOutcome outcome)
    {
        const int Last = 40;
        var received = new List<long>();
        int asked = 0;
        var ipc = new ScriptedIpcClient((operation, payload, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => Answer(payload),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            eventReceived: item => received.Add(item.Sequence));

        Assert.AreEqual(outcome, result.Outcome);
        Assert.AreEqual(state == "Stopped", result.Succeeded);
        Assert.AreEqual(
            failure ?? "Thermal control stopped through Runtime Core.",
            result.Message);
        Assert.IsFalse(result.StopRequested);
        CollectionAssert.AreEqual(
            Enumerable.Range(1, Last).Select(number => (long)number).ToArray(),
            received);
        Assert.AreEqual(6, asked, "Two tries without a connection, one of them near the end.");

        RuntimeIpcResponse Answer(object? payload)
        {
            long after = ((GetRuntimeEventsRequest)payload!).AfterSequence;
            asked++;
            if (asked is 2 or 4)
            {
                throw NoConnection();
            }

            return asked == 1
                ? Success(new RuntimeEventBatchDto(
                    Status("Running", totalEventCount: 1),
                    [Event("TelemetrySample", 1)],
                    1,
                    1,
                    false))
                : Success(OpenEvents(Status(state, failure, Last), after, Last));
        }
    }

    [TestMethod]
    public async Task TheOpenEventsOfAnEndedDynamicDoNotHoldUpTheEndForLong()
    {
        int asked = 0;
        var ipc = new ScriptedIpcClient((operation, payload, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => ++asked == 1
                ? Success(OpenEvents(Status("Stopped", totalEventCount: 40), 0, 40))
                : throw NoConnection(),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(
            ipc,
            TimeSpan.Zero,
            finalEventDrainTimeout: TimeSpan.FromMilliseconds(200));

        RuntimeThermalClientResult result = await client.RunAsync("default")
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.AreEqual(RuntimeThermalClientOutcome.Stopped, result.Outcome);
        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("Thermal control stopped through Runtime Core.", result.Message);
        Assert.IsTrue(asked > 1, "It must ask for the open events.");
    }

    /// <summary>What is open is then not, or not only, what is missing.</summary>
    [DataTestMethod]
    [DataRow(true, DisplayName = "the list ran over")]
    [DataRow(false, DisplayName = "the service has restarted")]
    public async Task EventsThatCannotAllBeTheMissingOnesAreNotFetched(bool ranOver)
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => Success(ranOver
                ? OpenEvents(Status("Stopped", totalEventCount: 60), 20, 60) with
                {
                    OldestAvailableSequence = 21,
                    GapDetected = true
                }
                : OpenEvents(
                    Status("Stopped", totalEventCount: 40) with { SessionId = null },
                    0,
                    40)),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync("default");

        Assert.AreEqual(RuntimeThermalClientOutcome.Stopped, result.Outcome);
        Assert.AreEqual(2, ipc.Operations.Count);
    }

    /// <summary>One answer of a service that has more open events than it holds.</summary>
    private static RuntimeEventBatchDto OpenEvents(RuntimeStatusDto status, long after, long last) =>
        new(
            status,
            Enumerable.Range(1, RuntimeIpcDispatcher.MaximumEventBatchSize)
                .Select(number => after + number)
                .Where(sequence => sequence <= last)
                .Select(sequence => Event(
                    sequence == last ? "SessionStopped" : "TelemetrySample",
                    sequence))
                .ToArray(),
            1,
            last,
            false);

    [TestMethod]
    public async Task AnErrorAfterTheConnectionStillEndsTheAskingAtOnce()
    {
        var ipc = new ScriptedIpcClient((operation, _, _) =>
            operation == RuntimeIpcOperation.StartThermalControl
                ? Success(Status("Running"))
                : throw new IOException("pipe disconnected"));
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync("default");

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        StringAssert.Contains(result.Message, "pipe disconnected");
        AssertSaysDynamicMayStillRun(result);
        Assert.AreEqual(2, ipc.Operations.Count);
    }

    [TestMethod]
    public async Task ABusyServiceIsAskedAgainForTheLastEvents()
    {
        var received = new List<long>();
        int asked = 0;
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => StopAnswer(),
            RuntimeIpcOperation.GetRuntimeEvents =>
                ++asked <= 2 ? throw NoConnection() : LastEvents(),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);

        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            eventReceived: item => received.Add(item.Sequence),
            cancellationToken: cancellation.Token);

        Assert.IsTrue(result.Succeeded, result.Message);
        CollectionAssert.AreEqual(new long[] { 1 }, received);
        Assert.AreEqual(1,
            ipc.Operations.Count(item => item == RuntimeIpcOperation.StopThermalControl));
    }

    [TestMethod]
    public async Task TheLastEventsKeepTheirOwnLimit()
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.StopThermalControl => StopAnswer(),
            RuntimeIpcOperation.GetRuntimeEvents => throw NoConnection(),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var client = new RuntimeThermalClient(
            ipc,
            TimeSpan.Zero,
            finalEventDrainTimeout: TimeSpan.FromMilliseconds(200));

        RuntimeThermalClientResult result = await client.RunAsync(
                "default",
                cancellationToken: cancellation.Token)
            .WaitAsync(TimeSpan.FromSeconds(20));

        Assert.AreEqual(RuntimeThermalClientOutcome.CommunicationFailed, result.Outcome);
        StringAssert.Contains(result.Message, "Final Runtime event drain timed out");
        Assert.IsTrue(result.StopResult?.Succeeded);
        Assert.IsTrue(ipc.Operations.Count is > 3 and < 40);
        Assert.AreEqual(1,
            ipc.Operations.Count(item => item == RuntimeIpcOperation.StopThermalControl));
    }

    [TestMethod]
    public void IpcThermalClientHoldsNoHardwareOrOwnershipObjects()
    {
        var client = new RuntimeThermalClient(
            new ScriptedIpcClient((_, _, _) => throw new IOException()),
            TimeSpan.Zero);

        AssertNoDirectHardwareDependencies(client);
    }

    private static async Task<(RuntimeThermalClientResult Result,
        RuntimeIpcOperation[] Operations)> RunTerminalBatchAsync(
        IReadOnlyList<RuntimeEventDto> events,
        Action<RuntimeEventDto>? eventReceived)
    {
        var ipc = new ScriptedIpcClient((operation, _, _) => operation switch
        {
            RuntimeIpcOperation.StartThermalControl => Success(Status("Running")),
            RuntimeIpcOperation.GetRuntimeEvents => Success(new RuntimeEventBatchDto(
                Status("Stopped", totalEventCount: events[^1].Sequence),
                events,
                events[0].Sequence,
                events[^1].Sequence,
                false)),
            _ => throw new AssertFailedException($"Unexpected operation {operation}.")
        });
        var client = new RuntimeThermalClient(ipc, TimeSpan.Zero);
        RuntimeThermalClientResult result = await client.RunAsync(
            "default",
            eventReceived: eventReceived);
        return (result, ipc.Operations.ToArray());
    }

    /// <summary>What the pipe client throws when the service is too busy to take a call.</summary>
    private static TimeoutException NoConnection() => new("The operation has timed out.");

    private static RuntimeIpcResponse StopAnswer() => Success(new StopThermalControlResultDto(
        true,
        true,
        "safe shutdown complete",
        Status("Stopped", totalEventCount: 1)));

    private static RuntimeIpcResponse LastEvents() => Success(new RuntimeEventBatchDto(
        Status("Stopped", totalEventCount: 1),
        [Event("SessionStopped", 1)],
        1,
        1,
        false));

    private static void AssertSaysDynamicMayStillRun(RuntimeThermalClientResult result)
    {
        StringAssert.Contains(result.Message, "Dynamic may still be running");
        StringAssert.Contains(result.Message, "runtime status");
        StringAssert.Contains(result.Message, "runtime stop-thermal");
    }

    private static RuntimeEventDto Event(string kind, long sequence) => new(
        kind,
        sequence,
        new DateTimeOffset(2026, 8, 17, 0, 0, 0, TimeSpan.Zero)
            .AddMilliseconds(sequence),
        $"{kind} event",
        SessionId: kind is "SessionStarted" or "SessionStopped" ? SessionId : null);

    private static RuntimeStatusDto Status(
        string state,
        string? failure = null,
        long totalEventCount = 0) => new(
        state,
        SessionId,
        null,
        state == "Running" ? "Thermal/default" : null,
        null,
        null,
        null,
        null,
        SchedulerMetrics.Idle(TimeSpan.FromMilliseconds(500)),
        "Healthy",
        "test",
        null,
        null,
        failure,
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

    private static RuntimeIpcResponse Success(object data) => new(
        1,
        Guid.NewGuid(),
        true,
        data,
        null);

    private static void AssertNoDirectHardwareDependencies(RuntimeThermalClient client)
    {
        Type[] fieldTypes = client.GetType()
            .GetFields(System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)
            .Select(field => field.FieldType)
            .ToArray();
        Assert.IsFalse(fieldTypes.Any(type =>
            type.Name.Contains("RazerClient", StringComparison.Ordinal) ||
            type.Name.Contains("Hardware", StringComparison.Ordinal) ||
            type.Name.Contains("Ownership", StringComparison.Ordinal) ||
            type.Name.Contains("Telemetry", StringComparison.Ordinal)));
    }

    private sealed class ScriptedIpcClient : IRuntimeIpcClient
    {
        private readonly Func<RuntimeIpcOperation, object?, int, RuntimeIpcResponse> _handler;

        internal ScriptedIpcClient(
            Func<RuntimeIpcOperation, object?, int, RuntimeIpcResponse> handler)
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
            return Task.FromResult(_handler(operation, payload, Operations.Count));
        }
    }
}
