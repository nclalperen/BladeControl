using System.Text.Json;
using System.Text.Json.Serialization;
using BladeControl.Razer;
using BladeControl.Thermal;

namespace BladeControl.Runtime;

public enum RuntimeIpcOperation
{
    GetRuntimeStatus,
    GetRuntimeDoctor,
    GetTelemetrySnapshot,
    GetPerformanceState,
    ApplyPerformanceProfile,
    GetFanState,
    ApplyFanProfile,
    StartThermalControl,
    StopThermalControl,
    GetRuntimeEvents,
    GetThermalCurve,
    ListBuiltInCurves,
    GetTelemetrySample,

    /// <summary>
    /// <see cref="GetPerformanceState"/> for the app's regular looks, which are not logged. A
    /// service from before it refuses the name; <see cref="GetPerformanceState"/> then says the
    /// same.
    /// </summary>
    LookAtPerformanceState,

    /// <summary>
    /// Turns the service's record on or off. It answers with the <see cref="RecordStatus"/> and
    /// does not wait for the disk. On while it is on means: try again now.
    /// </summary>
    SetRecord
}

public sealed record RuntimeIpcRequest(
    int Version,
    Guid RequestId,
    RuntimeIpcOperation Operation,
    JsonElement? Payload);

public sealed record RuntimeIpcResponse(
    int Version,
    Guid RequestId,
    bool Succeeded,
    object? Data,
    string? Error);

public sealed record ApplyPerformanceProfileRequest(
    string Mode,
    string? CpuLevel,
    string? GpuLevel);

public sealed record ApplyFanProfileRequest(
    string Mode,
    int? Fan1Rpm,
    int? Fan2Rpm);

public sealed record StartThermalControlRequest(string Curve);

public sealed record GetThermalCurveRequest(string Name);

/// <param name="On">Null, because it was left out, is refused and does not mean off.</param>
public sealed record SetRecordRequest(bool? On);

public sealed record GetRuntimeEventsRequest(
    long AfterSequence,
    int MaximumEvents = RuntimeIpcDispatcher.MaximumEventBatchSize);

/// <summary>What a performance or fan profile came to.</summary>
public sealed record ApplyProfileResultDto(bool Succeeded, string Outcome, string Message);

/// <summary>
/// The service's record, as far as the pipe is concerned. Neither of these may wait for the disk:
/// the pipe serves one order at a time, so a disk that hangs would hold up Firmware and Stop.
/// </summary>
public interface IRuntimeRecord
{
    RecordStatus Status { get; }

    /// <summary>Stores the choice and answers with the new status.</summary>
    /// <exception cref="InvalidOperationException">It could not be stored.</exception>
    RecordStatus Set(bool on);
}

public interface IRuntimeIpcClient
{
    /// <summary>
    /// Sends one request and waits for its answer. A <see cref="TimeoutException"/> means that no
    /// connection was made, so the request was never sent and may be tried again. An
    /// <see cref="UnauthorizedAccessException"/> means that the pipe is not open to this program or
    /// does not belong to the service, so nothing was sent either. After every other error the
    /// request may have arrived.
    /// </summary>
    Task<RuntimeIpcResponse> SendAsync(
        RuntimeIpcOperation operation,
        object? payload = null,
        CancellationToken cancellationToken = default);
}

public sealed class RuntimeIpcDispatcher : IAsyncDisposable
{
    public const int ProtocolVersion = 1;
    public const int MaximumMessageBytes = 64 * 1024;
    public const int MaximumEventBatchSize = 16;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// Held by every command that can start or end the control loop, until it is done. So there is
    /// never more than one loop. It is not disposed: a stop may still come after the end.
    /// </summary>
    private readonly SemaphoreSlim _loopCommand = new(1, 1);
    private readonly BladeRuntime _runtime;
    private readonly Func<object?> _doctorReport;
    private readonly IRuntimeRecord? _record;
    private CancellationTokenSource? _thermalCancellation;
    private Task? _thermalTask;

    /// <summary>From here on nothing goes on by itself any more.</summary>
    private bool _serviceEnds;

    /// <param name="record">Null when this service writes none. The runtime does not know it.</param>
    public RuntimeIpcDispatcher(
        BladeRuntime runtime,
        Func<object?>? doctorReport = null,
        IRuntimeRecord? record = null)
    {
        _record = record;
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _doctorReport = doctorReport ?? (() => null);
    }

    /// <summary>How the control loop is started. Another one is for tests.</summary>
    internal Func<Func<Task>, Task> StartLoopTask { get; init; } = work => Task.Run(work);

    public static RuntimeIpcRequest ParseRequest(string json)
    {
        // A blank message is malformed input from a client, not a programming error in a
        // caller. ArgumentException said the opposite, and it was the one malformed-input case
        // this method did not report as FormatException — which is what the pipe server
        // catches. A single empty line was therefore enough to take the service down.
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FormatException("IPC request is empty.");
        }

        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaximumMessageBytes)
        {
            throw new FormatException("IPC message exceeds the 64-KiB limit.");
        }

        try
        {
            RuntimeIpcRequest request = JsonSerializer.Deserialize<RuntimeIpcRequest>(json, Options) ??
                throw new FormatException("IPC request is empty.");
            if (request.Version != ProtocolVersion || request.RequestId == Guid.Empty)
            {
                throw new FormatException("IPC version or request ID is invalid.");
            }

            return request;
        }
        catch (JsonException exception)
        {
            throw new FormatException($"Malformed IPC request: {exception.Message}", exception);
        }
    }

    public static string SerializeResponse(RuntimeIpcResponse response) =>
        JsonSerializer.Serialize(response, Options);

    public async ValueTask<RuntimeIpcResponse> DispatchAsync(
        RuntimeIpcRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            object? data = request.Operation switch
            {
                RuntimeIpcOperation.GetRuntimeStatus => WithRecord(_runtime.GetStatus()),
                RuntimeIpcOperation.GetRuntimeDoctor => _doctorReport(),
                RuntimeIpcOperation.GetTelemetrySnapshot =>
                    RuntimeIpcDtoMapper.ToDto(_runtime.GetDiagnosticSnapshot()),
                RuntimeIpcOperation.GetTelemetrySample =>
                    RuntimeIpcDtoMapper.ToDto(_runtime.GetTelemetrySample()),
                RuntimeIpcOperation.GetPerformanceState =>
                    RuntimeIpcDtoMapper.ToDto(_runtime.GetPerformanceState()),
                RuntimeIpcOperation.LookAtPerformanceState =>
                    RuntimeIpcDtoMapper.ToDto(_runtime.LookAtPerformanceState()),
                RuntimeIpcOperation.ApplyPerformanceProfile => ApplyPerformance(request),
                RuntimeIpcOperation.GetFanState =>
                    RuntimeIpcDtoMapper.ToDto(_runtime.GetFanState()),
                RuntimeIpcOperation.ApplyFanProfile =>
                    await ApplyFanAsync(request, cancellationToken).ConfigureAwait(false),
                RuntimeIpcOperation.StartThermalControl =>
                    await StartThermalAsync(request, cancellationToken).ConfigureAwait(false),
                RuntimeIpcOperation.StopThermalControl =>
                    await StopThermalAsync(cancellationToken).ConfigureAwait(false),
                RuntimeIpcOperation.GetRuntimeEvents => GetRuntimeEvents(request),
                RuntimeIpcOperation.GetThermalCurve => GetThermalCurve(request),
                RuntimeIpcOperation.ListBuiltInCurves => new[] { "default" },
                RuntimeIpcOperation.SetRecord => SetRecord(request),
                _ => throw new NotSupportedException(
                    $"IPC operation '{request.Operation}' is not supported.")
            };
            return new RuntimeIpcResponse(
                ProtocolVersion,
                request.RequestId,
                true,
                data,
                null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and
            not StackOverflowException and not AccessViolationException)
        {
            return new RuntimeIpcResponse(
                ProtocolVersion,
                request.RequestId,
                false,
                null,
                exception.Message);
        }
    }

    public async ValueTask DisposeAsync() =>
        _ = await StopThermalAsync(CancellationToken.None, serviceEnds: true).ConfigureAwait(false);

    private object ApplyPerformance(RuntimeIpcRequest request)
    {
        ApplyPerformanceProfileRequest payload = ReadPayload<ApplyPerformanceProfileRequest>(request);
        PerformanceProfile profile = payload.Mode switch
        {
            "Balanced" => PerformanceProfile.Balanced,
            "Silent" => PerformanceProfile.Silent,
            "Custom" => PerformanceProfile.Custom(
                ParseCpuLevel(payload.CpuLevel),
                ParseGpuLevel(payload.GpuLevel)),
            _ => throw new FormatException("Unsupported performance profile mode.")
        };
        PerformanceApplyResult result = _runtime.ApplyPerformanceProfile(profile);
        return new ApplyProfileResultDto(
            result.Succeeded,
            result.Outcome.ToString(),
            result.Verification.Message);
    }

    /// <summary>Applies Fixed or Firmware, and sees to it that a watched Fixed has a loop.</summary>
    /// <remarks>
    /// The loop ends before the command and not after it, because the cycle that is running can end
    /// Fixed. Whether there has to be one is asked afterwards, also when the command failed:
    /// Fixed can still be on then.
    /// </remarks>
    private async ValueTask<object> ApplyFanAsync(
        RuntimeIpcRequest request,
        CancellationToken hostCancellation)
    {
        ApplyFanProfileRequest payload = ReadPayload<ApplyFanProfileRequest>(request);
        FanControlProfile profile = payload.Mode switch
        {
            "Auto" when payload.Fan1Rpm is null && payload.Fan2Rpm is null =>
                FanControlProfile.Auto,
            "Fixed" when payload.Fan1Rpm.HasValue && payload.Fan2Rpm.HasValue =>
                FanControlProfile.Fixed(
                    new FanRpm(payload.Fan1Rpm.Value),
                    new FanRpm(payload.Fan2Rpm.Value)),
            _ => throw new FormatException("Fan profile payload is invalid.")
        };
        await _loopCommand.WaitAsync().ConfigureAwait(false);
        try
        {
            // While Dynamic runs this throws, and its loop goes on.
            _runtime.EnsureStaticOperationAllowed();
            await EndLoopAsync().ConfigureAwait(false);
            try
            {
                FanControlApplyResult result = _runtime.ApplyFanProfile(profile);
                return new ApplyProfileResultDto(
                    result.Succeeded,
                    result.Outcome.ToString(),
                    result.Verification.Message);
            }
            finally
            {
                StartLoopIfNeeded(hostCancellation);
            }
        }
        finally
        {
            _ = _loopCommand.Release();
        }
    }

    private async ValueTask<object> StartThermalAsync(
        RuntimeIpcRequest request,
        CancellationToken hostCancellation)
    {
        StartThermalControlRequest payload = ReadPayload<StartThermalControlRequest>(request);
        if (!payload.Curve.Equals("default", StringComparison.Ordinal))
        {
            throw new FormatException("Only the immutable built-in 'default' curve is available.");
        }

        await _loopCommand.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_thermalTask is { IsCompleted: false } && _runtime.State == RuntimeState.Running)
            {
                throw new RuntimeOwnershipException("Thermal control is already running.");
            }

            // Over a Fixed that is on this throws, and the loop of Fixed goes on.
            TimeSpan? endedBefore = _runtime.EndedByAPauseAt;
            try
            {
                _runtime.StartThermalControl();
            }
            catch when (_runtime.EndedByAPauseAt is { } ended && ended != endedBefore)
            {
                // A pause cut this start, and the laptop did not confirm that it has the fans.
                // After a fault from before, the tries that may be going on are left alone.
                await EndLoopAsync().ConfigureAwait(false);
                StartLoopIfNeeded(hostCancellation);
                throw;
            }

            // There can still be a loop of a Fixed that has just ended and has not noticed yet.
            await EndLoopAsync().ConfigureAwait(false);
            StartLoopIfNeeded(hostCancellation);
        }
        finally
        {
            _ = _loopCommand.Release();
        }

        return WithRecord(_runtime.GetStatus());
    }

    private RuntimeStatusDto WithRecord(RuntimeStatus status) =>
        RuntimeIpcDtoMapper.ToSummaryDto(status) with { Record = _record?.Status };

    /// <summary>
    /// Ends the control loop, if there is one, and waits for the cycle or the try that is running.
    /// Nothing in it is cut.
    /// </summary>
    private async ValueTask EndLoopAsync()
    {
        _thermalCancellation?.Cancel();
        if (_thermalTask is { } task)
        {
            // However it ended: what waits for it has to reach the runtime all the same.
            await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        _thermalTask = null;

        // The linked source is registered on the host token, which lives as long as the service.
        // One that is not disposed is never collected either.
        _thermalCancellation?.Dispose();
        _thermalCancellation = null;
    }

    /// <summary>
    /// Starts the loop for Dynamic or a watched Fixed, or only to hand the fans over again after a
    /// pause. The one before has ended.
    /// </summary>
    private void StartLoopIfNeeded(CancellationToken hostCancellation)
    {
        if (!_runtime.HasALoop && (_serviceEnds || !_runtime.TriesByItself))
        {
            return;
        }

        _thermalCancellation = CancellationTokenSource.CreateLinkedTokenSource(hostCancellation);
        CancellationToken cancellation = _thermalCancellation.Token;
        _thermalTask = StartLoopTask(() => RunLoopAsync(cancellation));
    }

    private async Task RunLoopAsync(CancellationToken cancellation)
    {
        try
        {
            await _runtime.RunScheduledAsync(cancellation).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (!_runtime.HasALoop)
        {
            // What it was started for ended before it got going, for example by a mode change. Or
            // it was started only for what comes next.
        }

        await _runtime.HandOverByItselfAsync(cancellation).ConfigureAwait(false);
    }

    private async ValueTask<object?> StopThermalAsync(
        CancellationToken hostCancellation,
        bool serviceEnds = false)
    {
        ThermalSessionResult? result;
        await _loopCommand.WaitAsync().ConfigureAwait(false);
        try
        {
            _serviceEnds |= serviceEnds;
            await EndLoopAsync().ConfigureAwait(false);
            try
            {
                result = serviceEnds
                    ? await _runtime.StopForServiceEndAsync().ConfigureAwait(false)
                    : await _runtime.StopThermalControlAsync().ConfigureAwait(false);
            }
            finally
            {
                // A stop starts no control, only the tries after a pause.
                if (_runtime.TriesByItself)
                {
                    StartLoopIfNeeded(hostCancellation);
                }
            }
        }
        finally
        {
            _ = _loopCommand.Release();
        }

        RuntimeStatus status = _runtime.GetStatus();
        return result is null
            ? new StopThermalControlResultDto(
                false,
                status.State == RuntimeState.Stopped,
                "No thermal-control session was active.",
                WithRecord(status))
            : new StopThermalControlResultDto(
                true,
                result.Succeeded,
                result.Message,
                WithRecord(status));
    }

    private object GetRuntimeEvents(RuntimeIpcRequest request)
    {
        GetRuntimeEventsRequest payload = ReadPayload<GetRuntimeEventsRequest>(request);
        if (payload.AfterSequence < 0 ||
            payload.MaximumEvents is < 1 or > MaximumEventBatchSize)
        {
            throw new FormatException(
                $"Runtime event cursor must be non-negative and MaximumEvents must be " +
                $"1..{MaximumEventBatchSize}.");
        }

        RuntimeEventBatchDto batch = RuntimeIpcDtoMapper.ToEventBatch(
            _runtime.GetStatus(),
            payload.AfterSequence,
            payload.MaximumEvents);
        return batch with { Status = batch.Status with { Record = _record?.Status } };
    }

    private static object GetThermalCurve(RuntimeIpcRequest request)
    {
        GetThermalCurveRequest payload = ReadPayload<GetThermalCurveRequest>(request);
        if (!payload.Name.Equals("default", StringComparison.Ordinal))
        {
            throw new FormatException("Unknown thermal curve.");
        }

        return RuntimeConfigurationStore.BuiltInDefault;
    }

    private RecordStatus SetRecord(RuntimeIpcRequest request)
    {
        bool on = ReadPayload<SetRecordRequest>(request).On ??
            throw new FormatException("SetRecord needs On, true or false.");
        return _record?.Set(on) ??
            throw new NotSupportedException("This service does not write a record.");
    }

    private static T ReadPayload<T>(RuntimeIpcRequest request)
    {
        if (request.Payload is null || request.Payload.Value.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException($"{request.Operation} requires a typed object payload.");
        }

        try
        {
            return request.Payload.Value.Deserialize<T>(Options) ??
                throw new FormatException("IPC payload is empty.");
        }
        catch (JsonException exception)
        {
            throw new FormatException($"Malformed IPC payload: {exception.Message}", exception);
        }
    }

    private static RazerCpuPerformanceLevel ParseCpuLevel(string? value) =>
        PerformanceLevelPolicy.TryParseCpu(
            value,
            StringComparison.Ordinal,
            out RazerCpuPerformanceLevel level,
            out string? rejection)
            ? level
            : throw new FormatException(rejection);

    private static RazerGpuPerformanceLevel ParseGpuLevel(string? value) =>
        PerformanceLevelPolicy.TryParseGpu(
            value,
            StringComparison.Ordinal,
            out RazerGpuPerformanceLevel level,
            out string? rejection)
            ? level
            : throw new FormatException(rejection);
}
