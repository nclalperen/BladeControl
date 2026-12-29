using System.Diagnostics;
using System.Globalization;
using BladeControl.Runtime;
using BladeControl.Telemetry;
using BladeControl.UI.ViewModels;

namespace BladeControl.UI.Ipc;

/// <summary>
/// Scriptable in-memory runtime used by tests and by the <c>--design</c> development
/// preview. It is never selected by a production launch: <see cref="IsLiveRuntimeChannel"/>
/// is false and <see cref="App"/> refuses to bind a non-live client unless the preview
/// switch was passed explicitly on the command line.
/// </summary>
public sealed class FakeRuntimeUiClient : IRuntimeUiClient
{
    /// <summary>
    /// After a start and between two checks of the watchdog (BladeRuntime.DefaultWatchdogInterval,
    /// StartThermalControl and RunScheduledCycleAsync).
    /// </summary>
    private static readonly TimeSpan WatchdogPeriod = TimeSpan.FromSeconds(5);

    /// <summary>
    /// What the service says when a new speed has to wait, because heat holds the fans up
    /// (BladeRuntime.TakeInSpeedsForLater).
    /// </summary>
    public const string SpeedCountsLater = ServiceSentence.SpeedCountsLater;

    /// <summary>
    /// What it says to a Stop in a fault in which the fans were found in Auto
    /// (ThermalRuntimeController.Stop).
    /// </summary>
    public const string NothingToHandOver = ServiceSentence.NothingToHandOver;

    /// <summary>How the service's sentence about a pause begins (LockExcuse.Describe).</summary>
    private const string Interrupted = "BladeControl was interrupted for 2 min.";

    /// <summary>How it begins after an end for <see cref="FixedMessage.LimitsUnknown"/>.</summary>
    private const string NoLimitsNamed = "The graphics card did not name its temperature limits.";

    /// <summary>The reading that ends a Fixed for heat (ThermalDecisionEngine).</summary>
    private const string HeatThatStays =
        "Emergency firmware handoff required: CPU Package temperature held at or above 95 C for 10 " +
            "consecutive samples (latest 96.0 C).";

    private readonly object _sync = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<RuntimeEventDto> _events = [];
    private long _sequence;

    /// <summary>A fault that a Fixed left behind: the next Stop is about it, not about a session.</summary>
    private bool _isEndOfFixedOpen;

    /// <summary>Since when the Fixed that is on is watched, or null while none is.</summary>
    private DateTimeOffset? _fixedSince;

    /// <param name="now">The clock of the service. Null for the real one.</param>
    public FakeRuntimeUiClient(Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Status = RuntimeUiSampleData.Status(
            telemetry: RuntimeUiSampleData.Telemetry(timestamp: Now),
            health: RuntimeUiSampleData.HealthyTelemetry,
            watchdog: RuntimeUiSampleData.Watchdog()) with
        {
            LastRazerWatchdogObservedAt = Now
        };
        Doctor = RuntimeUiSampleData.Doctor() with { QualificationTimestamp = Now };
        TelemetrySample = RuntimeUiSampleData.Telemetry(timestamp: Now);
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

    /// <summary>The time by the clock of this service.</summary>
    public DateTimeOffset Now => _now();

    /// <summary>When false every operation fails as a transport error.</summary>
    public bool IsOnline { get; set; } = true;

    /// <summary>Drifts telemetry over time so the preview and graphs look alive.</summary>
    public bool SimulateDrift { get; set; }

    /// <summary>When set, reports one invented emergency this long after it was created.</summary>
    public TimeSpan? EmergencyAfter { get; set; }

    /// <summary>
    /// What the service would say, as it was set. It is handed out with everything that
    /// <see cref="Complete"/> adds.
    /// </summary>
    public RuntimeStatusDto Status { get; set; }

    /// <summary>
    /// A service from before Fixed was watched: it says nothing about that, and in a fault it answers
    /// every Stop with its old sentence.
    /// </summary>
    public bool IsOldService { get; set; }

    /// <summary>
    /// False for a service that watches a Fixed but does not read the real fan speed, as 0.2.0.
    /// </summary>
    public bool SaysFanSpeed { get; set; } = true;

    /// <summary>
    /// How fast the fans really turn. Null for what fits the state: see <see cref="RealSpeed"/>.
    /// </summary>
    public FanSpeed? RealFans { get; set; }

    /// <summary>
    /// When set, a Fixed that is not on yet is refused with this sentence, as on a laptop that is too
    /// warm (BladeRuntime.WhyFixedCannotStart). A new speed for a Fixed that is on is never refused so.
    /// </summary>
    public string? RefusesFixedWith { get; set; }

    /// <summary>Its watchdog hangs: what it saw last gets older.</summary>
    public bool WatchdogRests { get; set; }

    /// <summary>It never says whether it would take a change of the mode, also not while Fixed is watched.</summary>
    public bool GivesNoVerdict { get; set; }

    public RuntimeDoctorReportDto Doctor { get; set; }

    public ThermalTelemetrySampleDto TelemetrySample { get; set; }

    public PerformanceStateDto PerformanceState { get; set; }

    /// <summary>
    /// What the next readings of mode, levels and fans answer, one each, before
    /// <see cref="PerformanceState"/> is the answer again. As on a laptop that answers oddly once.
    /// </summary>
    public Queue<Func<PerformanceStateDto>> NextAnswers { get; } = new();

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

    /// <summary>When set, reading mode, levels and fans awaits this, as on a laptop that takes a while.</summary>
    public TaskCompletionSource? ReadGate { get; set; }

    /// <summary>True once such a reading has reached <see cref="ReadGate"/>.</summary>
    public bool IsReadHeld { get; private set; }

    /// <summary>When set, the next state-changing command is rejected with this message.</summary>
    public string? RejectCommandsWith { get; set; }

    /// <summary>
    /// When set, the laptop is paused while the next Firmware or Stop ends Fixed, so that it is not
    /// confirmed who has the fans (<see cref="EndFixedWithoutLock"/>). This is the technical reason.
    /// </summary>
    public string? CutsEndOfFixed { get; set; }

    /// <summary>
    /// When set, the next Firmware after Fixed gives the laptop the fans, but the mode cannot be put
    /// back after it: a fault that no Stop can end. This is the technical reason.
    /// </summary>
    public string? FailsToPutBackAfterFixed { get; set; }

    /// <summary>When set, read operations are rejected (mirrors a runtime state transition).</summary>
    public string? RejectReadsWith { get; set; }

    /// <summary>When set, reading the curve is rejected with this message, and nothing else.</summary>
    public string? RejectCurveWith { get; set; }

    /// <summary>Behaves like a service from before the regular looks, which refuses them.</summary>
    public bool RefusesLooks { get; set; }

    public int StatusRequestCount { get; private set; }

    public int FastTelemetryRequestCount { get; private set; }

    public int DiagnosticSnapshotRequestCount { get; private set; }

    public int EventRequestCount { get; private set; }

    public int DoctorRequestCount { get; private set; }

    public int PerformanceStateRequestCount { get; private set; }

    /// <summary>The regular looks alone. <see cref="PerformanceStateRequestCount"/> has them too.</summary>
    public int LookRequestCount { get; private set; }

    public int FanStateRequestCount { get; private set; }

    public List<ApplyPerformanceProfileRequest> PerformanceRequests { get; } = [];

    public List<ApplyFanProfileRequest> FanRequests { get; } = [];

    public List<string> StartThermalRequests { get; } = [];

    public int StopThermalRequestCount { get; private set; }

    /// <summary>What the record was asked to be, one after the other.</summary>
    public List<bool> RecordRequests { get; } = [];

    /// <summary>What becomes of the record when it is turned on. Null when it writes at once.</summary>
    public RecordStatus? RecordWhenOn { get; set; }

    /// <summary>When set, the record is not switched, and the service says this.</summary>
    public string? RefusesRecordWith { get; set; }

    /// <summary>When set, switching the record awaits this.</summary>
    public TaskCompletionSource? RecordGate { get; set; }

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
                        "Package temperature held at or above 95 C for 10 consecutive samples " +
                        "(latest 100.0 C).",
                    PerformanceChange = null,
                    TelemetryHealth = RuntimeUiSampleData.StaleTelemetry
                };
                Append("EmergencyHandoff", Status.EmergencyStatus);
            }

            if (SimulateDrift && Status.LatestAuthoritativeTelemetry is not null)
            {
                Status = Status with { LatestAuthoritativeTelemetry = Drift() };
            }

            RunAsTheServiceDoes();
            return Complete(Status);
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
                AsItCanRead(SimulateDrift ? Drift() : TelemetrySample),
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
            return Task.FromResult(AsItCanRead(SimulateDrift ? Drift() : TelemetrySample));
        }
    }

    /// <summary>
    /// The sample without the CPU's power where <see cref="Doctor"/> says that it cannot be read: the
    /// service needs a PawnIO that it trusts for it.
    /// </summary>
    public ThermalTelemetrySampleDto AsItCanRead(ThermalTelemetrySampleDto sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        return Doctor.Capabilities is { CpuPackagePowerAvailable: false }
            ? sample with { CpuPackagePowerWatts = RuntimeUiSampleData.Metric(null) }
            : sample;
    }

    public async Task<PerformanceStateDto> GetPerformanceStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ReadGate is { } gate)
        {
            IsReadHeld = true;
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        EnsureOnline();
        EnsureReadable();
        PerformanceStateRequestCount++;
        return NextAnswers.TryDequeue(out Func<PerformanceStateDto>? answer)
            ? answer()
            : PerformanceState;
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
            RuntimeEventDto[] batch = _events
                .Where(item => item.Sequence > afterSequence)
                .Take(maximumEvents)
                .ToArray();
            long oldest = _events.Count == 0 ? 0 : _events[0].Sequence;
            long latest = _events.Count == 0 ? 0 : _events[^1].Sequence;
            return Task.FromResult(new RuntimeEventBatchDto(
                Complete(Status),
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
            // As the service compares it (PerformanceControl.BuildPerformanceApplyPlan): the levels
            // count only in Custom.
            PerformanceStateDto before = PerformanceState;
            bool changes = before.Mode.Zone1PerformanceMode != request.Mode ||
                before.Mode.Zone2PerformanceMode != request.Mode ||
                (request.Mode == "Custom" &&
                    (before.CpuLevel != request.CpuLevel || before.GpuLevel != request.GpuLevel));
            if (changes && Refuse(request) is { } refusal)
            {
                return new RuntimeCommandResultDto(false, "Refused", refusal);
            }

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
            if (changes && Status.State == "Running")
            {
                Append("RecoveryResult", $"Performance state changed to {request.Mode}.");
            }

            return new RuntimeCommandResultDto(
                true,
                changes ? "Applied" : "NoChangesRequired",
                "Target state verified.");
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
            if (request.Mode == "Auto" && Status.CurrentProfile == "Fan/Fixed" &&
                TakeCut() is { } reason)
            {
                throw new RuntimeUiException(
                    RuntimeUiFailureKind.Rejected,
                    EndFixedWithoutLock(laptopHasTheFans: false, reason));
            }

            if (request.Mode == "Auto" && Status.CurrentProfile == "Fan/Fixed" &&
                FailsToPutBackAfterFixed is { } notPutBack)
            {
                FailsToPutBackAfterFixed = null;
                throw new RuntimeUiException(
                    RuntimeUiFailureKind.Rejected,
                    FailToPutBackAfterFixed(notPutBack));
            }

            if (request.Mode != "Auto" && RefusesFixedWith is { } tooWarm &&
                Complete(Status).FixedProtection?.IsWatching != true)
            {
                return new RuntimeCommandResultDto(false, "Refused", tooWarm);
            }

            if (request is { Mode: "Fixed", Fan1Rpm: { } later1, Fan2Rpm: { } later2 } &&
                Complete(Status).FixedProtection is { IsWatching: true, RaisedToRpm: not null } raised)
            {
                // Nothing is written: the fans stay where heat holds them.
                Status = Status with
                {
                    CurrentEffectiveFanTargetRpm = Math.Max(later1, later2),
                    FixedProtection = raised with { ChosenFan1Rpm = later1, ChosenFan2Rpm = later2 }
                };
                return new RuntimeCommandResultDto(true, "Applied", SpeedCountsLater);
            }

            // As the service compares it (FanControl.BuildFanControlPlan).
            string fans = request.Mode == "Auto" ? "Auto" : "Manual";
            bool changes = !AreBoth(FanState.Mode, fans) ||
                !AreBoth(PerformanceState.Mode, fans) ||
                (request.Mode != "Auto" &&
                    (FanState.Fan1Rpm != request.Fan1Rpm || FanState.Fan2Rpm != request.Fan2Rpm));
            FanState = new FanStateDto(
                new RuntimeModeDto(
                    FanState.Mode.Zone1PerformanceMode,
                    fans,
                    FanState.Mode.Zone2PerformanceMode,
                    fans),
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
                StopWouldHandOver = request.Mode != "Auto",
                PerformanceChange = request.Mode == "Auto" ? null : Status.PerformanceChange,

                // The service forgets both endings together (BladeRuntime.ForgetWhatEnded).
                FixedProtection = null,
                DynamicEnding = null
            };
            Append("FanTargetChanged", $"Fan profile applied: {request.Mode}.");
            string mode = PerformanceState.Mode.Zone1PerformanceMode;
            return new RuntimeCommandResultDto(
                true,
                changes ? "Applied" : "NoChangesRequired",
                request.Mode == "Auto"
                    ? $"{mode} + Auto verified; firmware fan control is active."
                    : $"{mode} + Manual verified; RPM targets verified.");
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
                StartTimestamp = Now,
                CurrentProfile = curve,
                CurrentEffectiveFanTargetRpm = 3300,
                GpuLimits = Doctor.GpuLimits,
                PerformanceChange = RuntimeUiSampleData.ChangeAllowed,
                StopWouldHandOver = true,
                FixedProtection = null,
                DynamicEnding = null,
                LatestAuthoritativeTelemetry =
                    Status.LatestAuthoritativeTelemetry ??
                        RuntimeUiSampleData.Telemetry(timestamp: Now),
                TelemetryHealth = RuntimeUiSampleData.HealthyTelemetry
            };
            Append("SessionStarted", $"Thermal session started on curve '{curve}'.");
            return Complete(Status);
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
            // What the service does in each state (BladeRuntime.StopAsync): an emergency stays one,
            // and a fault ends only if the laptop takes the fans now.
            RuntimeStatusDto before = Status;
            bool endsFixed = _isEndOfFixedOpen || before.CurrentProfile == "Fan/Fixed";
            if (endsFixed && TakeCut() is { } reason)
            {
                _ = EndFixedWithoutLock(laptopHasTheFans: false, reason);
                return new StopThermalControlResultDto(true, false, reason, Complete(Status));
            }

            if (before is { State: "Faulted", StopWouldHandOver: false } && !IsOldService)
            {
                Append("SessionStopped", NothingToHandOver);
                return new StopThermalControlResultDto(
                    true, false, NothingToHandOver, Complete(Status));
            }

            _isEndOfFixedOpen = false;
            bool wasEmergency = !string.IsNullOrWhiteSpace(before.EmergencyStatus);
            if (before is { State: "Faulted", StopWouldHandOver: false })
            {
                const string Failure = "FAN AUTO RESTORATION FAILED";
                Status = before with
                {
                    CurrentProfile = null,
                    CurrentEffectiveFanTargetRpm = null,
                    LastFailureReason = Failure
                };
                Append("SessionStopped", Failure);
                return new StopThermalControlResultDto(true, false, Failure, Complete(Status));
            }

            string state = before.State == "EmergencyHandoff" ||
                (before.State == "Faulted" && wasEmergency)
                    ? "EmergencyHandoff"
                    : "Stopped";
            string mode = PerformanceState.Mode.Zone1PerformanceMode;
            if (before.State != "EmergencyHandoff")
            {
                HandOver();
            }

            // The session keeps its name after it ended.
            Status = before with
            {
                State = state,
                CurrentProfile = null,
                CurrentEffectiveFanTargetRpm = null,
                GpuLimits = null,
                PerformanceChange = null,
                LastFailureReason = before.State == "Faulted" ? null : before.LastFailureReason,
                StopWouldHandOver = false
            };
            if (before.State == "Faulted" && state == "EmergencyHandoff")
            {
                Status = Status with
                {
                    EmergencyStatus =
                        $"Emergency handoff to {mode} + Auto completed: {before.EmergencyStatus}",
                    PerformanceAfterEmergency = PerformanceState
                };
            }
            else if (before.State == "Faulted")
            {
                // The service reads the laptop again.
                RejectReadsWith = null;
            }

            // A session that is over keeps its name, but there is nothing left to stop.
            bool hadSession = !endsFixed && before.State != "Stopped" &&
                (before.SessionId.HasValue || before.State is "Running" or "EmergencyHandoff");
            bool hadFixed = endsFixed || before.State == "Faulted";
            string message = hadSession
                ? "Thermal session stopped; firmware Auto was established before the performance " +
                    $"state was restored to {mode}."
                : hadFixed
                    ? "Standalone Manual fan profile stopped; Auto was verified before performance " +
                        "restoration."
                    : "No thermal-control session was active.";
            Append("SessionStopped", message);
            return new StopThermalControlResultDto(
                hadSession || hadFixed,
                true,
                message,
                Complete(Status));
        }
    }

    public async Task<RecordStatus> SetRecordAsync(bool on, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureOnline();
        lock (_sync)
        {
            RecordRequests.Add(on);
        }

        if (RecordGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (RefusesRecordWith is { } refusal)
        {
            throw new RuntimeUiException(RuntimeUiFailureKind.Rejected, refusal);
        }

        lock (_sync)
        {
            RecordStatus record = on
                ? RecordWhenOn ?? new RecordStatus(true, true, Now, Now)
                : new RecordStatus(false, false);
            Status = Status with { Record = record };
            return record;
        }
    }

    /// <summary>
    /// The service ends Dynamic by itself, without a lock and in its own words
    /// (BladeRuntime.EndWithoutLock). Its status names when and why.
    /// </summary>
    /// <param name="laptopHasTheFans">
    /// False when that is not confirmed. Then it is a fault, and a Stop tries again.
    /// </param>
    /// <param name="reason">The technical reason, which comes last.</param>
    /// <param name="because"><see cref="DynamicEnding.EndedBecause"/>.</param>
    /// <param name="at">When. Null for now.</param>
    /// <returns>What the event list says of it.</returns>
    public string EndWithoutLock(
        bool laptopHasTheFans,
        string reason,
        string because = DynamicEnding.Pause,
        DateTimeOffset? at = null)
    {
        lock (_sync)
        {
            string cause = because switch
            {
                DynamicEnding.Pause => Interrupted,
                DynamicEnding.OutsideChange =>
                    "The mode or a level was changed outside BladeControl.",
                FixedMessage.LimitsUnknown => NoLimitsNamed,
                _ => "The service had another reason."
            };
            string message = EndWithoutLock($"{cause} Dynamic ended", laptopHasTheFans, reason);
            Status = Status with { DynamicEnding = new DynamicEnding(at ?? Now, because) };
            return message;
        }
    }

    /// <summary>
    /// A Stop of the user is cut by a pause while it ends Dynamic, so that it is not confirmed who has
    /// the fans. The service did not end it by itself, so it notes no ending.
    /// </summary>
    /// <returns>What the event list says of it.</returns>
    public string CutStopOfDynamic(string reason)
    {
        lock (_sync)
        {
            return EndWithoutLock($"{Interrupted} Dynamic ended", laptopHasTheFans: false, reason);
        }
    }

    /// <summary>
    /// Ends Fixed as <see cref="EndWithoutLock(bool, string, string, DateTimeOffset?)"/> ends Dynamic
    /// (BladeRuntime.EndFixedWithoutLock), while a Firmware or a Stop was ending it. The service names
    /// no reason for the app then. When it ends Fixed by itself: <see cref="EndFixedBecause"/>.
    /// </summary>
    /// <returns>What the event list says of it.</returns>
    public string EndFixedWithoutLock(bool laptopHasTheFans, string reason)
    {
        lock (_sync)
        {
            _isEndOfFixedOpen = !laptopHasTheFans;
            return EndWithoutLock($"{Interrupted} Fixed ended", laptopHasTheFans, reason);
        }
    }

    /// <summary>The service ends a watched Fixed by itself, without a lock, and says why.</summary>
    /// <param name="because"><see cref="FixedProtection.EndedBecause"/>.</param>
    /// <param name="laptopHasTheFans">
    /// False when that is not confirmed. Then it is a fault, and a Stop tries again.
    /// </param>
    /// <param name="at">When. Null for now.</param>
    public void EndFixedBecause(string because, bool laptopHasTheFans = true, DateTimeOffset? at = null)
    {
        lock (_sync)
        {
            _isEndOfFixedOpen = !laptopHasTheFans;
            if (because == FixedProtection.Emergency)
            {
                _ = EndWithoutLock(
                    "The CPU or the GPU got too hot. Fixed ended",
                    laptopHasTheFans,
                    HeatThatStays);
            }
            else
            {
                string cause = because switch
                {
                    FixedProtection.Heat =>
                        "Fixed ended, because it got too hot three times within 10 minutes.",
                    FixedProtection.Pause => $"{Interrupted} Fixed ended.",
                    FixedMessage.LimitsUnknown => $"{NoLimitsNamed} Fixed ended.",
                    _ => "The mode or a level was changed outside BladeControl. Fixed ended."
                };
                _ = End(
                    laptopHasTheFans
                        ? $"{cause} The laptop has the fans. Nothing is locked."
                        : $"{cause} It is not confirmed that the laptop has the fans. Stop tries again. " +
                            "Nothing is locked.",
                    laptopHasTheFans);
            }

            Status = Status with
            {
                FixedProtection = new FixedProtection(
                    false,
                    EndedAt: at ?? Now,
                    EndedBecause: because)
            };
        }
    }

    /// <summary>
    /// The service's own next try after a pause works (BladeRuntime tries for about 15 seconds): the
    /// laptop has the fans, and nobody pressed anything. What ended stays in the status.
    /// </summary>
    public void GiveBackByItself()
    {
        lock (_sync)
        {
            _isEndOfFixedOpen = false;
            HandOver();
            RejectReadsWith = null;
            Status = Status with
            {
                State = "Stopped",
                LastFailureReason = null,
                StopWouldHandOver = false
            };
        }
    }

    /// <summary>
    /// Heat raises the fans of a watched Fixed. The speeds that were chosen stay in the status, and
    /// the laptop is read at the raised ones.
    /// </summary>
    public void RaiseFixed(string because = FixedProtection.Cpu)
    {
        lock (_sync)
        {
            if (Complete(Status).FixedProtection is not { IsWatching: true } watched)
            {
                throw new InvalidOperationException("No Fixed is watched.");
            }

            Status = Status with
            {
                FixedProtection = watched with { RaisedToRpm = 5000, RaisedBecause = because }
            };
            FanState = FanState with { Fan1Rpm = 5000, Fan2Rpm = 5000 };
            PerformanceState = PerformanceState with { Fan1Rpm = 5000, Fan2Rpm = 5000 };
        }
    }

    /// <summary>
    /// What the service always says beside the rest: whether it writes its record, whether Fixed is
    /// watched, and while it is, where the graphics card is too warm and whether the mode can be changed.
    /// What was set about Fixed counts only while the rest fits it.
    /// </summary>
    public RuntimeStatusDto Complete(RuntimeStatusDto status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (IsOldService)
        {
            return status with
            {
                FixedProtection = null,
                DynamicEnding = null,
                FanSpeed = null,
                Record = null
            };
        }

        bool isFixed = status is { State: "Stopped", CurrentProfile: "Fan/Fixed" };
        FixedProtection protection = status.FixedProtection switch
        {
            null when isFixed && status.CurrentEffectiveFanTargetRpm is { } target => Watching(target),
            null or { IsWatching: true } when !isFixed => new FixedProtection(false),
            null => new FixedProtection(false),
            { } said => said
        };
        return status with
        {
            FixedProtection = protection,
            Record = status.Record ?? new RecordStatus(false, false),
            GpuLimits = protection.IsWatching
                ? status.GpuLimits ?? ForFixed(Doctor.GpuLimits)
                : status.GpuLimits,
            PerformanceChange = protection.IsWatching && !GivesNoVerdict
                ? status.PerformanceChange ?? RuntimeUiSampleData.ChangeAllowed
                : status.PerformanceChange,
            FanSpeed = SaysFanSpeed ? RealFans ?? RealSpeed(status, protection) : null
        };

        // The status names the higher speed only.
        FixedProtection Watching(int target) =>
            FanState is { Fan1Rpm: > 0, Fan2Rpm: > 0 } fans &&
            Math.Max(fans.Fan1Rpm, fans.Fan2Rpm) == target
                ? new FixedProtection(true, fans.Fan1Rpm, fans.Fan2Rpm)
                : new FixedProtection(true, target, target);

        // The report names those of Dynamic. A watched Fixed has full fans earlier, by the service's own
        // number (HandoverLimits.ForFixed).
        static HandoverLimits? ForFixed(HandoverLimits? ofDynamic) => ofDynamic is null
            ? null
            : ofDynamic with
            {
                FullFans = ofDynamic.FullFans - GpuThermalLimits.FixedEarlierPolicyMarginCelsius
            };
    }

    /// <summary>
    /// The fans as they turn once they had time: 100 below what was asked for, and in Custom not below
    /// <see cref="FanWords.CustomFloorRpm"/>. The service reads nothing in an emergency, a fault, a start
    /// or a stop, so the number is an old one then.
    /// </summary>
    private FanSpeed RealSpeed(RuntimeStatusDto status, FixedProtection protection)
    {
        const double Lately = 2;
        const double LongAgo = 60;
        bool isInCustom = PerformanceState.Mode is
        {
            Zone1PerformanceMode: "Custom",
            Zone2PerformanceMode: "Custom"
        };
        (int Fan1, int Fan2)? target = status switch
        {
            { State: "Running", CurrentEffectiveFanTargetRpm: { } rpm } => (rpm, rpm),
            { State: "Stopped", CurrentProfile: "Fan/Fixed" } => protection switch
            {
                { RaisedToRpm: { } raised } => (raised, raised),
                { ChosenFan1Rpm: { } fan1, ChosenFan2Rpm: { } fan2 } => (fan1, fan2),
                _ => null
            },
            _ => null
        };
        double age = status.State is "Stopped" or "Running" ? Lately : LongAgo;
        return target is { } asked
            ? new FanSpeed(Reached(asked.Fan1), Reached(asked.Fan2), age)
            : new FanSpeed(2000, 1800, age);

        int Reached(int rpm) => status.State == "Stopped" && isInCustom
            ? Math.Max(rpm - 100, FanWords.CustomFloorRpm)
            : rpm - 100;
    }

    /// <summary>
    /// What the service does then (BladeRuntime.ApplyFanProfile). It keeps the name of the Fixed, and
    /// its event list has nothing about it.
    /// </summary>
    private string FailToPutBackAfterFixed(string reason)
    {
        string message = $"Standalone fan-profile performance restoration failed: {reason}";
        HandOver();
        Status = Status with
        {
            State = "Faulted",
            LastFailureReason = message,
            StopWouldHandOver = false
        };

        // A faulted service refuses every reading with its last failure.
        RejectReadsWith = message;
        return message;
    }

    private string EndWithoutLock(string what, bool laptopHasTheFans, string reason) => End(
        what +
            (laptopHasTheFans
                ? " and the laptop has the fans. "
                : ", but it is not confirmed that the laptop has the fans. Stop tries again. ") +
            $"Nothing is locked. {reason}",
        laptopHasTheFans);

    private string End(string message, bool laptopHasTheFans)
    {
        lock (_sync)
        {
            if (laptopHasTheFans)
            {
                HandOver();
            }
            else
            {
                // A faulted service refuses every reading with its last failure.
                RejectReadsWith = message;
            }

            Status = Status with
            {
                State = laptopHasTheFans ? "Stopped" : "Faulted",
                CurrentProfile = null,
                CurrentEffectiveFanTargetRpm = null,
                GpuLimits = null,
                PerformanceChange = null,
                EmergencyStatus = null,
                LastFailureReason = laptopHasTheFans ? null : message,
                StopWouldHandOver = !laptopHasTheFans
            };
            Append("SessionStopped", message);
            return message;
        }
    }

    /// <summary>
    /// Why the service would not take this change now, by the verdict in its status, or null.
    /// </summary>
    private string? Refuse(ApplyPerformanceProfileRequest request)
    {
        if (Complete(Status).PerformanceChange is not { } change)
        {
            return null;
        }

        if (change.Verdict == PerformanceChangeVerdict.TooWarmVerdict)
        {
            string warm = string.Join("; ", change.TooWarm.Select(chip => string.Create(
                CultureInfo.InvariantCulture,
                $"{chip.Chip} {chip.TemperatureCelsius:0.#} \u00B0C, " +
                    $"works below {chip.WorksBelowCelsius:0.#} \u00B0C")));
            return $"Too warm to change this now: {warm}. Nothing was changed.";
        }

        if (change.Verdict != PerformanceChangeVerdict.AllowedVerdict)
        {
            return "The temperatures cannot be read right now, so it is not known whether this " +
                "change is safe. Nothing was changed.";
        }

        return request is { Mode: "Custom", CpuLevel: { } cpu, GpuLevel: { } gpu } &&
            !change.CustomLevelsAllowed.Contains(new CustomLevels(cpu, gpu))
                ? "These levels have not been measured. Nothing was changed."
                : null;
    }

    /// <summary>
    /// The one loop of the service, for Dynamic and for a watched Fixed. Its cycles are counted here
    /// only for Fixed, which has no other start than the first status that says it is watched.
    /// </summary>
    private void RunAsTheServiceDoes()
    {
        if (Complete(Status).FixedProtection?.IsWatching != true)
        {
            _fixedSince = null;
            LookAsTheWatchdogDoes(Status.State == "Running" ? Status.StartTimestamp : null);
            return;
        }

        DateTimeOffset since = _fixedSince ??= Now;
        long cycles = 1 + (long)((Now - since) / TimeSpan.FromMilliseconds(500));
        SchedulerMetrics metrics = RuntimeUiSampleData.Scheduler(
            cycles,
            0,
            500,
            370,
            390,
            recentWindowSize: (int)Math.Min(cycles, 120));
        Status = Status with
        {
            TelemetryHealth = Status.TelemetryHealth ?? RuntimeUiSampleData.HealthyTelemetry,
            Scheduler = metrics,
            SchedulerHealth = RuntimeUiSampleData.SchedulerHealth(metrics)
        };
        LookAsTheWatchdogDoes(since);
    }

    /// <summary>
    /// Five seconds after a start, every five from then on, and soon after a change of the mode the
    /// service sees both fans in Manual, in the mode that is on.
    /// </summary>
    private void LookAsTheWatchdogDoes(DateTimeOffset? started)
    {
        if (WatchdogRests ||
            started is not { } start ||
            Status.LastRazerWatchdogState is not { } last ||
            Status.LastRazerWatchdogObservedAt is not { } seen)
        {
            return;
        }

        string mode = PerformanceState.Mode.Zone1PerformanceMode;
        bool isOfThisSession = seen >= start;
        if (Now - (isOfThisSession ? seen : start) < WatchdogPeriod &&
            (!isOfThisSession || last.Zone1PerformanceMode == mode))
        {
            return;
        }

        Status = Status with
        {
            LastRazerWatchdogState = RuntimeUiSampleData.Watchdog(isAuto: false, mode),
            LastRazerWatchdogObservedAt = Now
        };
    }

    /// <summary>One pause cuts one try.</summary>
    private string? TakeCut()
    {
        string? reason = CutsEndOfFixed;
        CutsEndOfFixed = null;
        return reason;
    }

    private void HandOver()
    {
        PerformanceState = PerformanceState with
        {
            Mode = PerformanceState.Mode with { Zone1FanMode = "Auto", Zone2FanMode = "Auto" },
            Fan1Rpm = 0,
            Fan2Rpm = 0
        };
        FanState = new FanStateDto(PerformanceState.Mode, 0, 0);
    }

    private static bool AreBoth(RuntimeModeDto mode, string fans) =>
        mode.Zone1FanMode == fans && mode.Zone2FanMode == fans;

    /// <summary>Appends a runtime event, mirroring the bounded server-side log.</summary>
    public void Append(
        string kind,
        string message,
        DateTimeOffset? timestamp = null,
        bool? succeeded = null) =>
        Append(sequence => RuntimeUiSampleData.Event(kind, sequence, message, timestamp ?? Now) with
        {
            Succeeded = succeeded
        });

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
            gpuUtilization: 6 + (40 * Math.Abs(Math.Sin((seconds / 5) + 2.1))),
            timestamp: Now);
    }
}
