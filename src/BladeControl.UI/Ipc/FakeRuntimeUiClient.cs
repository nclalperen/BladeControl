using System.Diagnostics;
using BladeControl.Runtime;

namespace BladeControl.UI.Ipc;

/// <summary>
/// Scriptable in-memory runtime used by tests and by the <c>--design</c> development
/// preview. It is never selected by a production launch: <see cref="IsLiveRuntimeChannel"/>
/// is false and <see cref="App"/> refuses to bind a non-live client unless the preview
/// switch was passed explicitly on the command line.
/// </summary>
public sealed class FakeRuntimeUiClient : IRuntimeUiClient
{
    private readonly object _sync = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<RuntimeEventDto> _events = [];
    private long _sequence;

    public FakeRuntimeUiClient()
    {
        Status = RuntimeUiSampleData.Status(
            telemetry: RuntimeUiSampleData.Telemetry(),
            health: new TelemetryHealthDto("Healthy", "Telemetry is live.", true),
            watchdog: RuntimeUiSampleData.Watchdog());
        Doctor = RuntimeUiSampleData.Doctor();
        TelemetrySample = RuntimeUiSampleData.Telemetry();
        PerformanceState = new PerformanceStateDto(
            new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto"),
            "Medium",
            "Low",
            0,
            0);
        FanState = new FanStateDto(
            new RuntimeModeDto("Balanced", "Auto", "Balanced", "Auto"),
            0,
            0);
        Append("SessionStopped", "Runtime host ready; no thermal session active.");
    }

    public bool IsLiveRuntimeChannel => false;

    /// <summary>When false every operation fails as a transport error.</summary>
    public bool IsOnline { get; set; } = true;

    /// <summary>Drifts telemetry over time so the preview and graphs look alive.</summary>
    public bool SimulateDrift { get; set; }

    /// <summary>When set, reports one invented emergency this long after it was created.</summary>
    public TimeSpan? EmergencyAfter { get; set; }

    public RuntimeStatusDto Status { get; set; }

    public RuntimeDoctorReportDto Doctor { get; set; }

    public ThermalTelemetrySampleDto TelemetrySample { get; set; }

    public PerformanceStateDto PerformanceState { get; set; }

    public FanStateDto FanState { get; set; }

    public StoredThermalCurveDocument Curve { get; set; } = RuntimeUiSampleData.DefaultCurve();

    /// <summary>
    /// When set, every state-changing command awaits this task before completing. Tests use
    /// it to hold a command "in flight" and assert that duplicate requests are refused.
    /// </summary>
    public TaskCompletionSource? CommandGate { get; set; }

    /// <summary>When set, reading the status awaits this, as when the service is slow to answer.</summary>
    public TaskCompletionSource? StatusGate { get; set; }

    /// <summary>True once a status request has reached <see cref="StatusGate"/>.</summary>
    public bool IsStatusHeld { get; private set; }

    /// <summary>When set, the next state-changing command is rejected with this message.</summary>
    public string? RejectCommandsWith { get; set; }

    /// <summary>When set, read operations are rejected (mirrors a runtime state transition).</summary>
    public string? RejectReadsWith { get; set; }

    /// <summary>When set, reading the curve is rejected with this message, and nothing else.</summary>
    public string? RejectCurveWith { get; set; }

    /// <summary>Behaves like a service from before the regular looks, which refuses them.</summary>
    public bool RefusesLooks { get; set; }

    public int StatusRequestCount { get; private set; }

    public int FastTelemetryRequestCount { get; private set; }

    public int DiagnosticSnapshotRequestCount { get; private set; }

    public int TelemetryRequestCount =>
        FastTelemetryRequestCount + DiagnosticSnapshotRequestCount;

    public int EventRequestCount { get; private set; }

    public int DoctorRequestCount { get; private set; }

    public int PerformanceStateRequestCount { get; private set; }

    /// <summary>The regular looks alone. <see cref="PerformanceStateRequestCount"/> has them too.</summary>
    public int LookRequestCount { get; private set; }

    public int FanStateRequestCount { get; private set; }

    public long LastRequestedEventCursor { get; private set; } = -1;

    public List<ApplyPerformanceProfileRequest> PerformanceRequests { get; } = [];

    public List<ApplyFanProfileRequest> FanRequests { get; } = [];

    public List<string> StartThermalRequests { get; } = [];

    public int StopThermalRequestCount { get; private set; }

    public async Task<RuntimeStatusDto> GetStatusAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (StatusGate is { } gate)
        {
            IsStatusHeld = true;
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        EnsureOnline();
        lock (_sync)
        {
            StatusRequestCount++;
            if (EmergencyAfter is { } after && _clock.Elapsed >= after)
            {
                EmergencyAfter = null;
                Status = Status with
                {
                    State = "EmergencyHandoff",
                    CurrentProfile = null,
                    EmergencyStatus = "Emergency handoff to Balanced + Auto completed: CPU " +
                        "Package temperature reached 100.0 C, at or above the 100 C immediate limit."
                };
                Append("EmergencyHandoff", Status.EmergencyStatus);
            }

            if (SimulateDrift && Status.LatestAuthoritativeTelemetry is not null)
            {
                Status = Status with { LatestAuthoritativeTelemetry = Drift() };
            }

            return Status;
        }
    }

    public Task<TelemetrySnapshotDto> GetTelemetrySnapshotAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        EnsureReadable();
        lock (_sync)
        {
            DiagnosticSnapshotRequestCount++;
            return Task.FromResult(new TelemetrySnapshotDto(
                SimulateDrift ? Drift() : TelemetrySample,
                [],
                null,
                []));
        }
    }

    public Task<ThermalTelemetrySampleDto> GetTelemetrySampleAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        EnsureReadable();
        lock (_sync)
        {
            FastTelemetryRequestCount++;
            return Task.FromResult(SimulateDrift ? Drift() : TelemetrySample);
        }
    }

    public Task<PerformanceStateDto> GetPerformanceStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        EnsureReadable();
        PerformanceStateRequestCount++;
        return Task.FromResult(PerformanceState);
    }

    public Task<PerformanceStateDto> LookAtPerformanceStateAsync(
        CancellationToken cancellationToken)
    {
        if (RefusesLooks)
        {
            throw new RuntimeUiException(
                RuntimeUiFailureKind.Protocol,
                "Runtime Core returned a mismatched response envelope.");
        }

        LookRequestCount++;
        return GetPerformanceStateAsync(cancellationToken);
    }

    public Task<FanStateDto> GetFanStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        EnsureReadable();
        FanStateRequestCount++;
        return Task.FromResult(FanState);
    }

    public Task<RuntimeDoctorReportDto> GetDoctorAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        EnsureReadable();
        lock (_sync)
        {
            DoctorRequestCount++;
            return Task.FromResult(Doctor);
        }
    }

    public Task<RuntimeEventBatchDto> GetEventsAsync(
        long afterSequence,
        int maximumEvents,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        lock (_sync)
        {
            EventRequestCount++;
            LastRequestedEventCursor = afterSequence;
            RuntimeEventDto[] batch = _events
                .Where(item => item.Sequence > afterSequence)
                .Take(maximumEvents)
                .ToArray();
            long oldest = _events.Count == 0 ? 0 : _events[0].Sequence;
            long latest = _events.Count == 0 ? 0 : _events[^1].Sequence;
            return Task.FromResult(new RuntimeEventBatchDto(
                Status,
                batch,
                oldest,
                latest,
                afterSequence > 0 && oldest > afterSequence + 1));
        }
    }

    public Task<IReadOnlyList<string>> ListBuiltInCurvesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        return Task.FromResult<IReadOnlyList<string>>(["default"]);
    }

    public Task<StoredThermalCurveDocument> GetThermalCurveAsync(
        string name,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        if (!string.Equals(name, "default", StringComparison.Ordinal))
        {
            throw new RuntimeUiException(
                RuntimeUiFailureKind.Rejected,
                "Unknown thermal curve.");
        }

        if (RejectCurveWith is { } rejection)
        {
            throw new RuntimeUiException(RuntimeUiFailureKind.Rejected, rejection);
        }

        return Task.FromResult(Curve);
    }

    public async Task<RuntimeCommandResultDto> ApplyPerformanceProfileAsync(
        ApplyPerformanceProfileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_sync)
        {
            PerformanceRequests.Add(request);
        }

        await BeginCommandAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            PerformanceState = new PerformanceStateDto(
                PerformanceState.Mode with
                {
                    Zone1PerformanceMode = request.Mode,
                    Zone2PerformanceMode = request.Mode
                },
                request.CpuLevel ?? PerformanceState.CpuLevel,
                request.GpuLevel ?? PerformanceState.GpuLevel,
                PerformanceState.Fan1Rpm,
                PerformanceState.Fan2Rpm);
            Status = Status with { PerformanceApplyCount = Status.PerformanceApplyCount + 1 };
            if (Status.State == "Running")
            {
                Append("RecoveryResult", $"Performance state changed to {request.Mode}.");
            }

            return new RuntimeCommandResultDto(true, "Applied", "Verified against firmware.");
        }
    }

    public async Task<RuntimeCommandResultDto> ApplyFanProfileAsync(
        ApplyFanProfileRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_sync)
        {
            FanRequests.Add(request);
        }

        await BeginCommandAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            FanState = new FanStateDto(
                new RuntimeModeDto(
                    FanState.Mode.Zone1PerformanceMode,
                    request.Mode == "Auto" ? "Auto" : "Manual",
                    FanState.Mode.Zone2PerformanceMode,
                    request.Mode == "Auto" ? "Auto" : "Manual"),
                request.Fan1Rpm ?? 0,
                request.Fan2Rpm ?? 0);

            // One laptop: the regular looks read the fans from here.
            PerformanceState = PerformanceState with
            {
                Mode = PerformanceState.Mode with
                {
                    Zone1FanMode = FanState.Mode.Zone1FanMode,
                    Zone2FanMode = FanState.Mode.Zone2FanMode
                },
                Fan1Rpm = FanState.Fan1Rpm,
                Fan2Rpm = FanState.Fan2Rpm
            };
            Status = Status with
            {
                CurrentProfile = request.Mode == "Auto" ? null : "Fan/Fixed",
                CurrentEffectiveFanTargetRpm = request.Mode == "Auto"
                    ? null
                    : Math.Max(request.Fan1Rpm ?? 0, request.Fan2Rpm ?? 0),
                StopWouldHandOver = request.Mode != "Auto"
            };
            Append("FanTargetChanged", $"Fan profile applied: {request.Mode}.");
            return new RuntimeCommandResultDto(true, "Applied", "Verified against firmware.");
        }
    }

    public async Task<RuntimeStatusDto> StartThermalControlAsync(
        string curve,
        CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            StartThermalRequests.Add(curve);
        }

        await BeginCommandAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            // The runtime refuses these, so a sample client that accepted them would let the
            // interface offer a button that always fails.
            if (Status.State != "Stopped" || Status.CurrentProfile == "Fan/Fixed")
            {
                throw new RuntimeUiException(
                    RuntimeUiFailureKind.Rejected,
                    Status.State != "Stopped"
                        ? "Thermal ownership cannot be acquired while runtime state is " +
                            $"{Status.State}."
                        : "A standalone fixed fan profile owns Manual mode. Apply Auto before " +
                            "starting thermal control.");
            }

            Status = Status with
            {
                State = "Running",
                SessionId = Guid.NewGuid(),
                StartTimestamp = DateTimeOffset.UtcNow,
                CurrentProfile = curve,
                CurrentEffectiveFanTargetRpm = 3300,
                GpuLimits = Doctor.GpuLimits,
                StopWouldHandOver = true,
                LatestAuthoritativeTelemetry =
                    Status.LatestAuthoritativeTelemetry ?? RuntimeUiSampleData.Telemetry(),
                TelemetryHealth = new TelemetryHealthDto("Healthy", "Telemetry is live.", true)
            };
            Append("SessionStarted", $"Thermal session started on curve '{curve}'.");
            return Status;
        }
    }

    public async Task<StopThermalControlResultDto> StopThermalControlAsync(
        CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            StopThermalRequestCount++;
        }

        await BeginCommandAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            bool wasActive = Status.SessionId.HasValue;
            Status = Status with
            {
                State = "Stopped",
                SessionId = null,
                StartTimestamp = null,
                CurrentProfile = null,
                CurrentEffectiveFanTargetRpm = null,
                GpuLimits = null,
                StopWouldHandOver = false
            };
            Append("SessionStopped", "Thermal session stopped; cooling returned to firmware Auto.");
            return new StopThermalControlResultDto(
                wasActive,
                true,
                wasActive
                    ? "Thermal session stopped and cooling handed back to firmware Auto."
                    : "No thermal-control session was active.",
                Status);
        }
    }

    /// <summary>Appends a runtime event, mirroring the bounded server-side log.</summary>
    public void Append(string kind, string message, DateTimeOffset? timestamp = null) =>
        Append(sequence => RuntimeUiSampleData.Event(kind, sequence, message, timestamp));

    /// <summary>Appends one decision, and before it the readings it was made from.</summary>
    public void AppendDecision(ThermalDecisionDto decision, ThermalTelemetrySampleDto readings)
    {
        ArgumentNullException.ThrowIfNull(decision);
        Append(sequence => new RuntimeEventDto(
            "TelemetrySample",
            sequence,
            decision.Timestamp,
            "Readings.",
            Telemetry: readings));
        Append(sequence => new RuntimeEventDto(
            "ThermalDecision",
            sequence,
            decision.Timestamp,
            decision.Reason,
            ThermalDecision: decision));
    }

    private void Append(Func<long, RuntimeEventDto> create)
    {
        lock (_sync)
        {
            _events.Add(create(++_sequence));
            if (_events.Count > 256)
            {
                _events.RemoveAt(0);
            }

            Status = Status with { TotalEventCount = _sequence };
        }
    }

    private async Task BeginCommandAsync(CancellationToken cancellationToken)
    {
        EnsureOnline();
        TaskCompletionSource? gate = CommandGate;
        if (gate is not null)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (RejectCommandsWith is { } rejection)
        {
            throw new RuntimeUiException(RuntimeUiFailureKind.Rejected, rejection);
        }
    }

    private void EnsureOnline()
    {
        if (!IsOnline)
        {
            throw new RuntimeUiException(
                RuntimeUiFailureKind.Transport,
                "Runtime Core is not reachable (simulated).");
        }
    }

    private void EnsureReadable()
    {
        if (RejectReadsWith is { } rejection)
        {
            throw new RuntimeUiException(RuntimeUiFailureKind.Rejected, rejection);
        }
    }

    private ThermalTelemetrySampleDto Drift()
    {
        double seconds = _clock.Elapsed.TotalSeconds;
        return RuntimeUiSampleData.Telemetry(
            cpuTemperature: 58 + (12 * Math.Sin(seconds / 9)) + (3 * Math.Sin(seconds / 1.7)),
            gpuTemperature: 49 + (9 * Math.Sin((seconds / 11) + 1.2)),
            cpuPower: 32 + (18 * Math.Abs(Math.Sin(seconds / 6))),
            cpuLoad: 14 + (30 * Math.Abs(Math.Sin(seconds / 4.5))),
            gpuPower: 20 + (26 * Math.Abs(Math.Sin((seconds / 7) + 0.6))),
            gpuUtilization: 6 + (40 * Math.Abs(Math.Sin((seconds / 5) + 2.1))));
    }
}
