using System.Text.Json;
using BladeControl.Runtime;

namespace BladeControl.Stress;

/// <summary>Asks the service over its pipe.</summary>
/// <remarks>It only reads. Nothing here can change a fan, a mode or a lock.</remarks>
public sealed class StressService : IStressService
{
    private readonly IRuntimeIpcClient _client;
    private readonly TimeProvider _clock;

    public StressService(IRuntimeIpcClient client, TimeProvider clock)
    {
        _client = client;
        _clock = clock;
    }

    /// <inheritdoc/>
    public Task<ServiceAnswer> AskAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ReadAnswerAsync(cancellationToken), cancellationToken);

    /// <inheritdoc/>
    public Task<PerformanceInForce?> LookAtPerformanceAsync(CancellationToken cancellationToken) =>
        Task.Run(() => ReadPerformanceAsync(cancellationToken), cancellationToken);

    /// <inheritdoc/>
    public Task<HandoverLimits?> AskGpuLimitsAsync(CancellationToken cancellationToken) =>
        Task.Run(
            async () => (await TryReadAsync<Readiness>(
                RuntimeIpcOperation.GetRuntimeDoctor,
                cancellationToken).ConfigureAwait(false))?.GpuLimits,
            cancellationToken);

    private async Task<ServiceAnswer> ReadAnswerAsync(CancellationToken cancellationToken)
    {
        long asked = _clock.GetTimestamp();
        RuntimeStatusDto status = await TryReadAsync<RuntimeStatusDto>(
            RuntimeIpcOperation.GetRuntimeStatus,
            cancellationToken).ConfigureAwait(false) ??
            throw new FormatException("The service did not say its state.");
        TimeSpan statusTook = _clock.GetElapsedTime(asked);
        return new ServiceAnswer(
            status,
            await ReadTemperaturesAsync(status, statusTook, cancellationToken).ConfigureAwait(false));
    }

    private async Task<ServiceReading?> ReadTemperaturesAsync(
        RuntimeStatusDto status,
        TimeSpan statusTook,
        CancellationToken cancellationToken)
    {
        CoolingKind cooling = ServiceWatch.CoolingOf(status);
        if (cooling is CoolingKind.Dynamic or CoolingKind.Fixed)
        {
            return status.LatestAuthoritativeTelemetry is { } latest
                ? new ServiceReading(latest, status.LastTelemetryAcquisitionDuration)
                : null;
        }

        // The status still has the last reading of a Dynamic that ended long ago.
        if (cooling != CoolingKind.Firmware)
        {
            return null;
        }

        long asked = _clock.GetTimestamp();
        ThermalTelemetrySampleDto? sample = await TryReadAsync<ThermalTelemetrySampleDto>(
            RuntimeIpcOperation.GetTelemetrySample,
            cancellationToken).ConfigureAwait(false);
        if (sample is null)
        {
            return null;
        }

        // When the open app has started a slow reading, the status waits behind it, and the sample
        // then comes out of the store at once. So the longer question counts.
        TimeSpan sampleTook = _clock.GetElapsedTime(asked);
        return new ServiceReading(sample, sampleTook > statusTook ? sampleTook : statusTook);
    }

    private async Task<PerformanceInForce?> ReadPerformanceAsync(CancellationToken cancellationToken)
    {
        PerformanceStateDto? state = await TryReadAsync<PerformanceStateDto>(
            RuntimeIpcOperation.LookAtPerformanceState,
            cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            return null;
        }

        string first = state.Mode.Zone1PerformanceMode;
        string second = state.Mode.Zone2PerformanceMode;
        string mode = first == second ? first : $"{first}/{second}";

        // The levels only count in Custom, and may say anything in the other modes.
        return mode == "Custom"
            ? new PerformanceInForce(mode, state.CpuLevel, state.GpuLevel)
            : new PerformanceInForce(mode, string.Empty, string.Empty);
    }

    /// <summary>
    /// Null when the service answered and refused. Fails when it did not answer, or with something
    /// that makes no sense.
    /// </summary>
    private async Task<T?> TryReadAsync<T>(
        RuntimeIpcOperation operation,
        CancellationToken cancellationToken)
        where T : class
    {
        RuntimeIpcResponse response = await _client
            .SendAsync(operation, payload: null, cancellationToken)
            .ConfigureAwait(false);
        return !response.Succeeded
            ? null
            : response.Data is JsonElement element
                ? element.Deserialize<T>()
                : throw new FormatException($"The answer to {operation} was not understood.");
    }

    /// <summary>The one part of the readiness report that is needed here.</summary>
    private sealed record Readiness(HandoverLimits? GpuLimits);
}
