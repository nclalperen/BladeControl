using System.Diagnostics;
using System.Text.Json;

namespace BladeControl.Runtime;

public enum RuntimeThermalClientOutcome
{
    Stopped,
    CancelledAndStopped,
    StartRejected,
    RuntimeFaulted,
    RuntimeUnavailable,
    CommunicationFailed
}

public sealed record RuntimeThermalClientResult(
    RuntimeThermalClientOutcome Outcome,
    bool Succeeded,
    bool StartRequested,
    bool StopRequested,
    string Message,
    RuntimeStatusDto? FinalStatus)
{
    public StopThermalControlResultDto? StopResult { get; init; }
}

public sealed class RuntimeThermalClient
{
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan DefaultFinalEventDrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a request that gets no connection is tried again. The laptop has shown answers
    /// that took up to about 10 seconds.
    /// </summary>
    public static readonly TimeSpan DefaultNoAnswerTimeout = TimeSpan.FromSeconds(30);

    private const string DynamicMayStillRun =
        "Dynamic may still be running. Look with: runtime status. " +
        "Stop it with: runtime stop-thermal.";

    private readonly IRuntimeIpcClient _ipc;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _finalEventDrainTimeout;
    private readonly TimeSpan _noAnswerTimeout;

    public RuntimeThermalClient(
        IRuntimeIpcClient ipc,
        TimeSpan? pollInterval = null,
        TimeSpan? finalEventDrainTimeout = null,
        TimeSpan? noAnswerTimeout = null)
    {
        _ipc = ipc ?? throw new ArgumentNullException(nameof(ipc));
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _finalEventDrainTimeout = finalEventDrainTimeout ?? DefaultFinalEventDrainTimeout;
        if (_pollInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        }

        if (_finalEventDrainTimeout <= TimeSpan.Zero ||
            _finalEventDrainTimeout == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(finalEventDrainTimeout));
        }

        _noAnswerTimeout = noAnswerTimeout ?? DefaultNoAnswerTimeout;
        if (_noAnswerTimeout <= TimeSpan.Zero || _noAnswerTimeout == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(noAnswerTimeout));
        }
    }

    public async Task<RuntimeThermalClientResult> RunAsync(
        string curve,
        Action<RuntimeStatusDto>? started = null,
        Action<RuntimeEventDto>? eventReceived = null,
        Action<RuntimeEventBatchDto>? batchReceived = null,
        CancellationToken cancellationToken = default,
        Action? stopping = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(curve);
        RuntimeIpcResponse start;
        try
        {
            start = await _ipc.SendAsync(
                RuntimeIpcOperation.StartThermalControl,
                new StartThermalControlRequest(curve),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            IsCommunicationFailure(exception) || exception is JsonException or FormatException)
        {
            return StartWithoutAnAnswer(exception);
        }

        if (!start.Succeeded)
        {
            return new RuntimeThermalClientResult(
                RuntimeThermalClientOutcome.StartRejected,
                false,
                true,
                false,
                start.Error ?? "Runtime Core rejected thermal control without a reason.",
                null);
        }

        RuntimeStatusDto status;
        try
        {
            status = ReadData<RuntimeStatusDto>(start);
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            return new RuntimeThermalClientResult(
                RuntimeThermalClientOutcome.CommunicationFailed,
                false,
                true,
                false,
                $"Runtime Core returned an invalid thermal-start response: {exception.Message}",
                null);
        }

        if (!status.State.Equals(nameof(RuntimeState.Running), StringComparison.Ordinal))
        {
            return TerminalResult(status, startRequested: true);
        }

        InvokeSafely(started, status);

        Guid? targetSessionId = status.SessionId;
        long afterSequence = status.TotalEventCount > 0
            ? status.TotalEventCount - 1
            : 0;
        bool targetSessionStopped = false;
        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return await StopExactlyOnceAsync().ConfigureAwait(false);
            }

            RuntimeIpcResponse response;
            try
            {
                response = await SendOnceConnectedAsync(
                    RuntimeIpcOperation.GetRuntimeEvents,
                    new GetRuntimeEventsRequest(afterSequence),
                    _noAnswerTimeout,
                    requestToken: CancellationToken.None,
                    pauseToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                IsCommunicationFailure(exception) && cancellationToken.IsCancellationRequested)
            {
                // However this request ended, Ctrl+C asks for the Stop, and none was sent yet.
                return await StopExactlyOnceAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (IsCommunicationFailure(exception))
            {
                return new RuntimeThermalClientResult(
                    RuntimeThermalClientOutcome.CommunicationFailed,
                    false,
                    true,
                    false,
                    $"Lost contact with Runtime Core: {WhyNoAnswer(exception)}" +
                    Environment.NewLine + DynamicMayStillRun,
                    status);
            }

            if (!response.Succeeded && cancellationToken.IsCancellationRequested)
            {
                return await StopExactlyOnceAsync().ConfigureAwait(false);
            }

            if (!response.Succeeded)
            {
                return new RuntimeThermalClientResult(
                    RuntimeThermalClientOutcome.CommunicationFailed,
                    false,
                    true,
                    false,
                    response.Error ?? "Runtime Core event polling failed without a reason.",
                    status);
            }

            RuntimeEventBatchDto batch;
            try
            {
                batch = ReadData<RuntimeEventBatchDto>(response);
            }
            catch (Exception exception) when (exception is JsonException or FormatException)
            {
                return new RuntimeThermalClientResult(
                    RuntimeThermalClientOutcome.CommunicationFailed,
                    false,
                    true,
                    false,
                    $"Runtime Core returned an invalid event batch: {exception.Message}",
                    status);
            }

            EventBatchProgress progress = ProcessEventBatch(
                batch,
                afterSequence,
                targetSessionId,
                targetSessionStopped,
                eventReceived,
                batchReceived);
            if (progress.FailureReason is not null)
            {
                return CommunicationFailure(
                    progress.FailureReason,
                    status,
                    stopRequested: false);
            }

            afterSequence = progress.Cursor;
            targetSessionStopped = progress.TargetSessionStopped;
            status = batch.Status;
            if (progress.SessionTransition || IsDifferentActiveSession(status, targetSessionId))
            {
                return CommunicationFailure(
                    "Runtime event polling crossed into a different thermal session; " +
                    "the original session stream was not treated as current.",
                    status,
                    stopRequested: false);
            }

            if (!status.State.Equals(nameof(RuntimeState.Running), StringComparison.Ordinal))
            {
                if (!batch.GapDetected && status.SessionId == targetSessionId)
                {
                    await FetchOpenEventsAsync(
                        targetSessionId,
                        afterSequence,
                        batch.LatestAvailableSequence,
                        targetSessionStopped,
                        eventReceived,
                        batchReceived).ConfigureAwait(false);
                }

                return TerminalResult(status, startRequested: true);
            }

            bool moreRetainedEvents = afterSequence < batch.LatestAvailableSequence;
            if (moreRetainedEvents || _pollInterval == TimeSpan.Zero)
            {
                await Task.Yield();
                continue;
            }

            try
            {
                await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return await StopExactlyOnceAsync().ConfigureAwait(false);
            }
        }

        async Task<RuntimeThermalClientResult> StopExactlyOnceAsync()
        {
            InvokeSafely(stopping);
            RuntimeIpcResponse stop;
            try
            {
                stop = await SendOnceConnectedAsync(
                    RuntimeIpcOperation.StopThermalControl,
                    payload: null,
                    _noAnswerTimeout,
                    requestToken: CancellationToken.None,
                    pauseToken: CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsCommunicationFailure(exception))
            {
                return new RuntimeThermalClientResult(
                    RuntimeThermalClientOutcome.CommunicationFailed,
                    false,
                    true,
                    true,
                    $"Runtime Core stop request failed: {WhyNoAnswer(exception)}" +
                    Environment.NewLine + DynamicMayStillRun,
                    status);
            }

            if (!stop.Succeeded)
            {
                return new RuntimeThermalClientResult(
                    RuntimeThermalClientOutcome.CommunicationFailed,
                    false,
                    true,
                    true,
                    stop.Error ?? "Runtime Core rejected the stop request without a reason.",
                    status);
            }

            StopThermalControlResultDto result;
            try
            {
                result = ReadData<StopThermalControlResultDto>(stop);
            }
            catch (Exception exception) when (exception is JsonException or FormatException)
            {
                return new RuntimeThermalClientResult(
                    RuntimeThermalClientOutcome.CommunicationFailed,
                    false,
                    true,
                    true,
                    $"Runtime Core returned an invalid stop response: {exception.Message}",
                    status);
            }

            return await DrainFinalEventsAsync(
                result,
                targetSessionId,
                afterSequence,
                targetSessionStopped,
                eventReceived,
                batchReceived).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Fetches the events of an ended session that did not fit into the answer that said so.
    /// </summary>
    /// <param name="lastSequence">The last event the service had then. Later ones do not count.</param>
    /// <remarks>
    /// How the session ended is known already, so nothing here changes the result. It gives up
    /// after the time for the last events, at every error, and when events are missing or belong
    /// to something else.
    /// </remarks>
    private async Task FetchOpenEventsAsync(
        Guid? targetSessionId,
        long afterSequence,
        long lastSequence,
        bool targetSessionStopped,
        Action<RuntimeEventDto>? eventReceived,
        Action<RuntimeEventBatchDto>? batchReceived)
    {
        using var timeout = new CancellationTokenSource(_finalEventDrainTimeout);
        while (afterSequence < lastSequence)
        {
            RuntimeEventBatchDto batch;
            try
            {
                RuntimeIpcResponse response = await SendOnceConnectedAsync(
                    RuntimeIpcOperation.GetRuntimeEvents,
                    new GetRuntimeEventsRequest(afterSequence),
                    limit: null,
                    requestToken: timeout.Token,
                    pauseToken: timeout.Token).ConfigureAwait(false);
                if (!response.Succeeded)
                {
                    return;
                }

                batch = ReadData<RuntimeEventBatchDto>(response);
            }
            catch (Exception exception) when (
                IsCommunicationFailure(exception) || exception is JsonException or FormatException)
            {
                return;
            }

            if (batch.Status.SessionId != targetSessionId)
            {
                return;
            }

            EventBatchProgress progress = ProcessEventBatch(
                batch,
                afterSequence,
                targetSessionId,
                targetSessionStopped,
                eventReceived,
                batchReceived);
            if (progress.FailureReason is not null || progress.SessionTransition ||
                batch.GapDetected || progress.Cursor <= afterSequence)
            {
                return;
            }

            afterSequence = progress.Cursor;
            targetSessionStopped = progress.TargetSessionStopped;
        }
    }

    /// <summary>
    /// Sends one request, and tries again only while no connection was made. The request was not
    /// sent then, so it arrives once at most. After every other error it may have arrived, and
    /// the error goes to the caller at once.
    /// </summary>
    /// <param name="limit">
    /// How long to try, or null if <paramref name="pauseToken"/> alone ends the tries.
    /// </param>
    private async Task<RuntimeIpcResponse> SendOnceConnectedAsync(
        RuntimeIpcOperation operation,
        object? payload,
        TimeSpan? limit,
        CancellationToken requestToken,
        CancellationToken pauseToken)
    {
        long begin = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                return await _ipc.SendAsync(operation, payload, requestToken)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException) when (
                limit is null || Stopwatch.GetElapsedTime(begin) < limit)
            {
            }

            await Task.Delay(ShortWait, pauseToken).ConfigureAwait(false);
        }
    }

    /// <summary>Never zero, so that a loop that waits does not keep the processor busy.</summary>
    private TimeSpan ShortWait => _pollInterval > TimeSpan.Zero
        ? _pollInterval
        : TimeSpan.FromMilliseconds(10);

    private string WhyNoAnswer(Exception exception) => exception is TimeoutException
        ? $"no connection for {_noAnswerTimeout.TotalSeconds:F0} seconds."
        : exception.Message;

    private async Task<RuntimeThermalClientResult> DrainFinalEventsAsync(
        StopThermalControlResultDto stopResult,
        Guid? targetSessionId,
        long afterSequence,
        bool targetSessionStopped,
        Action<RuntimeEventDto>? eventReceived,
        Action<RuntimeEventBatchDto>? batchReceived)
    {
        RuntimeStatusDto status = stopResult.FinalStatus;
        using var timeout = new CancellationTokenSource(_finalEventDrainTimeout);
        while (true)
        {
            RuntimeIpcResponse response;
            try
            {
                response = await SendOnceConnectedAsync(
                    RuntimeIpcOperation.GetRuntimeEvents,
                    new GetRuntimeEventsRequest(
                        afterSequence,
                        RuntimeIpcDispatcher.MaximumEventBatchSize),
                    limit: null,
                    requestToken: timeout.Token,
                    pauseToken: timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return FinalDrainFailure(
                    $"Final Runtime event drain timed out after " +
                    $"{_finalEventDrainTimeout.TotalSeconds:F1} seconds. " +
                    "No second stop request was sent.",
                    status,
                    stopResult);
            }
            catch (Exception exception) when (IsCommunicationFailure(exception))
            {
                return FinalDrainFailure(
                    $"Runtime Core stop completed, but final event draining failed: " +
                    $"{exception.Message}",
                    status,
                    stopResult);
            }

            if (!response.Succeeded)
            {
                return FinalDrainFailure(
                    response.Error ??
                        "Runtime Core final event polling failed without a reason.",
                    status,
                    stopResult);
            }

            RuntimeEventBatchDto batch;
            try
            {
                batch = ReadData<RuntimeEventBatchDto>(response);
            }
            catch (Exception exception) when (exception is JsonException or FormatException)
            {
                return FinalDrainFailure(
                    $"Runtime Core returned an invalid final event batch: {exception.Message}",
                    status,
                    stopResult);
            }

            EventBatchProgress progress = ProcessEventBatch(
                batch,
                afterSequence,
                targetSessionId,
                targetSessionStopped,
                eventReceived,
                batchReceived);
            status = batch.Status;
            if (progress.FailureReason is not null)
            {
                return FinalDrainFailure(progress.FailureReason, status, stopResult);
            }

            afterSequence = progress.Cursor;
            targetSessionStopped = progress.TargetSessionStopped;
            if (progress.SessionTransition || IsDifferentActiveSession(status, targetSessionId))
            {
                return FinalDrainFailure(
                    "A different thermal session started during the final event drain; " +
                    "the target session could not be proven fully caught up.",
                    status,
                    stopResult);
            }

            bool caughtUp = afterSequence >= batch.LatestAvailableSequence;
            bool runtimeStopped = status.State.Equals(
                nameof(RuntimeState.Stopped),
                StringComparison.Ordinal);
            if (caughtUp && (targetSessionStopped || runtimeStopped))
            {
                return new RuntimeThermalClientResult(
                    RuntimeThermalClientOutcome.CancelledAndStopped,
                    stopResult.Succeeded && runtimeStopped,
                    true,
                    true,
                    stopResult.Message,
                    status)
                {
                    StopResult = stopResult
                };
            }

            if (!caughtUp)
            {
                await Task.Yield();
                continue;
            }

            try
            {
                await Task.Delay(ShortWait, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return FinalDrainFailure(
                    $"Final Runtime event drain timed out after " +
                    $"{_finalEventDrainTimeout.TotalSeconds:F1} seconds. " +
                    "No second stop request was sent.",
                    status,
                    stopResult);
            }
        }
    }

    private static EventBatchProgress ProcessEventBatch(
        RuntimeEventBatchDto batch,
        long cursor,
        Guid? targetSessionId,
        bool targetSessionStopped,
        Action<RuntimeEventDto>? eventReceived,
        Action<RuntimeEventBatchDto>? batchReceived)
    {
        if (batch.Events is null)
        {
            return EventBatchProgress.Failed(cursor, targetSessionStopped,
                "Runtime Core returned an event batch with no event collection.");
        }

        if (batch.Events.Count > RuntimeIpcDispatcher.MaximumEventBatchSize)
        {
            return EventBatchProgress.Failed(cursor, targetSessionStopped,
                "Runtime Core returned more than the bounded maximum event batch size.");
        }

        if (batch.OldestAvailableSequence < 0 || batch.LatestAvailableSequence < 0 ||
            batch.OldestAvailableSequence > batch.LatestAvailableSequence ||
            (batch.OldestAvailableSequence == 0) !=
                (batch.LatestAvailableSequence == 0) ||
            batch.LatestAvailableSequence < cursor ||
            batch.Status.TotalEventCount < batch.LatestAvailableSequence)
        {
            return EventBatchProgress.Failed(cursor, targetSessionStopped,
                "Runtime Core event cursor metadata moved backwards or was inconsistent; " +
                "the runtime may have restarted.");
        }

        long previousSequence = 0;
        foreach (RuntimeEventDto item in batch.Events)
        {
            if (item.Sequence <= 0 ||
                (previousSequence > 0 && item.Sequence < previousSequence) ||
                item.Sequence < batch.OldestAvailableSequence ||
                item.Sequence > batch.LatestAvailableSequence)
            {
                return EventBatchProgress.Failed(cursor, targetSessionStopped,
                    "Runtime Core returned an invalid or out-of-order event sequence.");
            }

            previousSequence = item.Sequence;
        }

        InvokeSafely(batchReceived, batch);
        bool sessionTransition = false;
        foreach (RuntimeEventDto item in batch.Events)
        {
            if (item.Sequence <= cursor)
            {
                continue;
            }

            if (item.Kind.Equals(nameof(RuntimeEventKind.SessionStarted),
                    StringComparison.Ordinal) &&
                targetSessionId.HasValue &&
                item.SessionId != targetSessionId)
            {
                sessionTransition = true;
                break;
            }

            InvokeSafely(eventReceived, item);
            cursor = item.Sequence;
            if (item.Kind.Equals(nameof(RuntimeEventKind.SessionStopped),
                    StringComparison.Ordinal) &&
                (!targetSessionId.HasValue || item.SessionId == targetSessionId))
            {
                targetSessionStopped = true;
            }
        }

        return new EventBatchProgress(
            cursor,
            targetSessionStopped,
            sessionTransition,
            FailureReason: null);
    }

    private static RuntimeThermalClientResult CommunicationFailure(
        string message,
        RuntimeStatusDto? status,
        bool stopRequested) => new(
            RuntimeThermalClientOutcome.CommunicationFailed,
            false,
            true,
            stopRequested,
            message,
            status);

    private static bool IsDifferentActiveSession(
        RuntimeStatusDto status,
        Guid? targetSessionId) =>
        targetSessionId.HasValue &&
        status.State.Equals(nameof(RuntimeState.Running), StringComparison.Ordinal) &&
        status.SessionId != targetSessionId;

    private static RuntimeThermalClientResult FinalDrainFailure(
        string message,
        RuntimeStatusDto status,
        StopThermalControlResultDto stopResult) =>
        CommunicationFailure(message, status, stopRequested: true) with
        {
            StopResult = stopResult
        };

    private static RuntimeThermalClientResult TerminalResult(
        RuntimeStatusDto status,
        bool startRequested)
    {
        bool stopped = status.State.Equals(nameof(RuntimeState.Stopped), StringComparison.Ordinal);
        return new RuntimeThermalClientResult(
            stopped
                ? RuntimeThermalClientOutcome.Stopped
                : RuntimeThermalClientOutcome.RuntimeFaulted,
            stopped && string.IsNullOrWhiteSpace(status.LastFailureReason),
            startRequested,
            false,
            status.LastFailureReason ?? status.EmergencyStatus ??
                (stopped
                    ? "Thermal control stopped through Runtime Core."
                    : $"Runtime Core entered {status.State}."),
            status);
    }

    /// <summary>
    /// Says of a start without a usable answer only what is certain. It is never sent a second
    /// time.
    /// </summary>
    private static RuntimeThermalClientResult StartWithoutAnAnswer(Exception exception)
    {
        (RuntimeThermalClientOutcome outcome, string message) = exception switch
        {
            // No connection was made, so nothing was sent. A busy service gives none either.
            TimeoutException => (
                RuntimeThermalClientOutcome.RuntimeUnavailable,
                "No connection to Runtime Core, so this command did not start Dynamic. " +
                "The service may be busy or not running." + Environment.NewLine +
                "Try again, or look with: runtime status" + Environment.NewLine +
                "If it is not running, start the Windows service \"BladeControl Runtime\", " +
                "or run: BladeControl.Cli service console"),

            // Something else is on the pipe, and it was sent nothing.
            UnauthorizedAccessException => (
                RuntimeThermalClientOutcome.RuntimeUnavailable,
                $"This command did not start Dynamic: {exception.Message}"),

            _ => (
                RuntimeThermalClientOutcome.CommunicationFailed,
                $"Contact with Runtime Core broke during the start: {exception.Message}" +
                Environment.NewLine +
                "Dynamic may be running. Look with: runtime status. " +
                "Stop it with: runtime stop-thermal.")
        };
        return new RuntimeThermalClientResult(outcome, false, true, false, message, null);
    }

    private static T ReadData<T>(RuntimeIpcResponse response)
    {
        if (response.Data is T typed)
        {
            return typed;
        }

        if (response.Data is JsonElement element)
        {
            return element.Deserialize<T>() ??
                throw new FormatException($"IPC data for {typeof(T).Name} was empty.");
        }

        throw new FormatException($"IPC data was not a {typeof(T).Name} value.");
    }

    private static bool IsCommunicationFailure(Exception exception) =>
        exception is IOException or TimeoutException or OperationCanceledException or
            UnauthorizedAccessException;

    private static void InvokeSafely<T>(Action<T>? callback, T value)
    {
        if (callback is null)
        {
            return;
        }

        try
        {
            callback(value);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and
            not StackOverflowException and not AccessViolationException)
        {
            // Rendering/observer failures must not alter Runtime Core behavior.
        }
    }

    private static void InvokeSafely(Action? callback)
    {
        if (callback is null)
        {
            return;
        }

        try
        {
            callback();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and
            not StackOverflowException and not AccessViolationException)
        {
            // Rendering/observer failures must not alter Runtime Core behavior.
        }
    }

    private sealed record EventBatchProgress(
        long Cursor,
        bool TargetSessionStopped,
        bool SessionTransition,
        string? FailureReason)
    {
        internal static EventBatchProgress Failed(
            long cursor,
            bool targetSessionStopped,
            string reason) => new(
                cursor,
                targetSessionStopped,
                SessionTransition: false,
                reason);
    }
}
