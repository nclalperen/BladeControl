using System.Reflection;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using BladeControl.Razer;
using BladeControl.Telemetry;
using BladeControl.Thermal;

namespace BladeControl.Runtime;

public enum RuntimeState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    EmergencyHandoff,
    Faulted
}

public sealed record RuntimeStatus(
    RuntimeState State,
    Guid? SessionId,
    DateTimeOffset? StartTimestamp,
    string? CurrentProfile,
    ThermalMachineState? CapturedOriginalPerformanceState,
    int? CurrentEffectiveFanTargetRpm,
    ThermalTelemetrySample? LatestAuthoritativeTelemetry,
    TelemetryHealth? TelemetryHealth,
    SchedulerMetrics Scheduler,
    string SchedulerHealth,
    string RuntimeBuild,
    RuntimeRazerModeState? LastRazerWatchdogState,
    DateTimeOffset? LastRazerWatchdogObservedAt,
    string? LastFailureReason,
    string? LastStartRejectionReason,
    string? EmergencyStatus,
    TimeSpan LastTelemetryAcquisitionDuration,
    DurationStatistics TelemetryAcquisition,
    DurationStatistics ActuatorDuration,
    DurationStatistics CpuAcquisition,
    DurationStatistics GpuAcquisition,
    long WatchdogCoalescedCount,
    long TotalEventCount,
    int RetainedThermalDecisionCount,
    int RetainedThermalTraceCount,
    IReadOnlyList<RuntimeEvent> RecentEvents)
{
    /// <summary>Rare events from before <see cref="RecentEvents"/>, the oldest first.</summary>
    public IReadOnlyList<RuntimeEvent> OlderRareEvents { get; init; } = [];

    /// <summary>
    /// How many performance changes have been attempted, whatever came of them.
    /// </summary>
    /// <remarks>
    /// Lets a client notice that another one changed something and read the state again. Without
    /// a session nothing else would tell it.
    /// </remarks>
    public long PerformanceApplyCount { get; init; }

    /// <summary>
    /// The state a completed emergency handoff read back last. Null when there was none, and also
    /// when this start of the service only found the lock of an earlier emergency.
    /// </summary>
    /// <remarks>
    /// The performance state cannot be read after a handoff, so this is the only account of it.
    /// </remarks>
    public ThermalMachineState? StateAfterEmergency { get; init; }

    /// <summary>Where a session acts on the CPU. The same in every state.</summary>
    public HandoverLimits? CpuLimits { get; init; }

    /// <summary>
    /// Where the running session acts on the GPU at this moment, or null when none is running.
    /// </summary>
    /// <remarks>
    /// Not always what the driver reports: for some seconds after a performance change the
    /// stricter of two sets counts.
    /// </remarks>
    public HandoverLimits? GpuLimits { get; init; }

    /// <summary>
    /// Whether a change of the performance mode or of the Custom levels would be taken now. Null
    /// when no session holds the fans.
    /// </summary>
    public PerformanceChangeVerdict? PerformanceChange { get; init; }

    /// <summary>
    /// Whether a new stop would hand the fans to the laptop, or try again to.
    /// </summary>
    /// <remarks>
    /// False means that a stop writes nothing. After a fault it then changes nothing either, and
    /// only a restart helps.
    /// </remarks>
    public bool StopWouldHandOver { get; init; }

    /// <summary>What is done about the temperatures while Fixed is on. Never null.</summary>
    public FixedProtection FixedProtection { get; init; } = new(IsWatching: false);

    /// <summary>
    /// When and why BladeControl ended Dynamic by itself and without an emergency, until the next
    /// Dynamic, Fixed or Firmware. Null when the user ended it.
    /// </summary>
    public DynamicEnding? DynamicEnding { get; init; }

    /// <summary>How fast the fans really turn. Only shown: nothing is decided by it.</summary>
    public FanSpeed? FanSpeed { get; init; }
}

public sealed class RuntimeOwnershipException : Exception
{
    public RuntimeOwnershipException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Remembers an emergency beyond the end of the service, and no longer than until Windows
/// restarts.
/// </summary>
public interface IEmergencyLock
{
    /// <summary>
    /// The cause of the emergency, empty if it cannot be told any more, or null when there was
    /// none since Windows started.
    /// </summary>
    string? Read();

    void Save(string reason);
}

public sealed class BladeRuntime : IAsyncDisposable
{
    public static readonly TimeSpan DefaultControlPeriod = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan DefaultWatchdogInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The least time between two GPU limit discoveries for the second to confirm the first.
    /// </summary>
    /// <remarks>
    /// The driver named the new limits at most 0.2 s after a mode change, measured four times on
    /// a cool laptop with no session running. On a warm one nobody has measured it. Two reads
    /// taken together could both describe the mode that was left, so agreement only counts once
    /// the driver has had ample time to move.
    /// </remarks>
    public static readonly TimeSpan GpuLimitConfirmationInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long an on-demand monitoring acquisition may be reused before the hardware is read
    /// again. Applies only when no thermal session is running; a session serves its own
    /// authoritative samples and never reaches the acquisition path.
    /// </summary>
    /// <remarks>
    /// <para>Public because the ceiling on it is a cross-component invariant. The interface
    /// treats telemetry as stale at 3 s and polls at 500 ms, so a reused sample must still be
    /// comfortably fresh when it arrives and for the poll interval after it. 1.5 s leaves a
    /// sample at worst 2 s old on screen against that 3 s budget, and cuts idle acquisitions
    /// by roughly three quarters.</para>
    /// <para>Raising this above the client's staleness threshold would make a correctly served
    /// sample read as stale, which is why the number is exported rather than buried: whoever
    /// changes either side should be able to see both.</para>
    /// </remarks>
    public static readonly TimeSpan MonitoringSampleReuseWindow = TimeSpan.FromMilliseconds(1500);

    private readonly object _sync = new();
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly IControlTelemetryProvider _controlTelemetry;
    private readonly ITelemetryProvider _diagnosticTelemetry;
    private readonly IRuntimeHardwareController _hardware;
    private readonly IRuntimeOwnershipGate _ownershipGate;
    private readonly IEmergencyLock? _emergencyLock;
    private readonly IRuntimeClock _clock;
    private readonly ThermalProfile _profile;
    private readonly TimeSpan _watchdogInterval;
    private readonly TimeSpan _controlPeriod;

    /// <summary>
    /// Rolling windows for the two costs that actually compete for the control period.
    /// </summary>
    /// <remarks>
    /// Recording is O(1) into a pre-allocated ring; percentiles are computed only when a
    /// diagnostics request reads them, never on the 500 ms path.
    /// </remarks>
    private readonly RollingDurationWindow _acquisitionWindow = new();
    private readonly RollingDurationWindow _actuatorWindow = new();

    /// <summary>
    /// Acquisition split by provider, because the aggregate cannot answer the question the
    /// scheduler limitation actually poses: which of the two reads is spending the period.
    /// </summary>
    private readonly RollingDurationWindow _cpuAcquisitionWindow = new();
    private readonly RollingDurationWindow _gpuAcquisitionWindow = new();
    private long _watchdogCoalescedCount;
    private readonly BoundedRuntimeEventLog _events;
    private readonly ControlTelemetryAdapter _telemetryAdapter;

    /// <summary>
    /// Knows when BladeControl itself stood still, from the start of the service on. So a sleep
    /// just before a start of Dynamic is known as well.
    /// </summary>
    private readonly StandstillWatch _standstills = new();
    private readonly StandstillReport _standstillReport = new();

    /// <summary>The real fan speed. Used only under <c>_operationGate</c>.</summary>
    private readonly FanSpeedReader _fanSpeed = new();
    private readonly LockJudge _lockJudge;

    /// <summary>
    /// Whether heat that hands the fans to the laptop also locks fan control when Dynamic was on.
    /// This is the one place to change that. It never locks after Fixed.
    /// </summary>
    internal const bool HeatLocksDynamicByDefault = true;

    /// <summary><see cref="HeatLocksDynamicByDefault"/>, unless a test asks for the other way.</summary>
    private readonly bool _heatLocksDynamic;
    private IDisposable? _beat;
    private IRuntimeOwnershipLease? _hostLease;
    private ThermalRuntimeController? _controller;
    private DeadlineScheduler _scheduler;
    private RuntimeState _state = RuntimeState.Stopped;
    private RuntimeRazerModeState? _lastWatchdog;

    /// <summary>
    /// The last on-demand monitoring acquisition, and the monotonic instant it was taken, so
    /// polling clients share one hardware read instead of each causing their own. Both are
    /// written and read only under <c>_operationGate</c>.
    /// </summary>
    private ThermalTelemetrySample? _monitoringSample;
    private TimeSpan _monitoringSampleAcquiredAt;

    /// <summary>
    /// When the last watchdog observation was actually taken.
    /// </summary>
    /// <remarks>
    /// An ownership observation without a time is an assertion about the present made from an
    /// unknown moment. A stopped runtime once presented a fan reading sixteen minutes old as
    /// current firmware state; a reader could not tell, because nothing carried when it was
    /// read.
    /// </remarks>
    private DateTimeOffset? _lastWatchdogAt;

    /// <summary>Why the last start attempt was refused, as distinct from a fault.</summary>
    private string? _lastRejection;

    /// <summary>
    /// The performance mode the running session is in, or null when none is running.
    /// </summary>
    /// <remarks>
    /// A session runs in whichever mode the user chose and preserves it, and the GPU thermal
    /// limits it operates under were derived from that mode's thermal anchor. The mode can
    /// still change from outside — a keyboard shortcut, vendor software — and the fan mode
    /// would be untouched, so nothing about ownership would look wrong while the ladder went
    /// on using limits for a mode the machine had left.
    /// </remarks>
    private RazerPerformanceMode? _sessionPerformanceMode;

    /// <summary>The GPU limits the running session's ladder is using.</summary>
    private GpuThermalLimits? _sessionGpuLimits;

    /// <summary>
    /// What the last discovery reported, at the start of a session or after a performance
    /// change, until a later one agrees. After a change that was written here to a state with the
    /// highest limits, those, although the driver has not named them yet: see
    /// <see cref="AwaitTheHighestGpuLimits"/>.
    /// Null when nothing is waiting to be confirmed.
    /// </summary>
    private GpuThermalLimits? _unconfirmedGpuLimits;
    private TimeSpan _unconfirmedGpuLimitsAt;

    /// <summary>
    /// True while those are the highest limits and the driver has not named them since the change.
    /// Only for what the event list says.
    /// </summary>
    private bool _awaitedLimitsNotNamedYet;

    /// <summary>
    /// What the driver named last inside Custom without a change of the mode, while it does not
    /// fully count yet. Null when what it named last is what the ladder uses.
    /// </summary>
    private GpuThermalLimits? _namedGpuLimits;

    /// <summary>When the driver named them for the first time in a row.</summary>
    private TimeSpan _namedGpuLimitsAt;

    /// <summary>
    /// True when other limits have shown that the levels have changed, until the laptop has said
    /// which ones are on.
    /// </summary>
    private bool _levelsToBeRead;

    /// <summary>
    /// True from the moment other limits have shown a change of the levels, or a performance state
    /// could not be taken in, until the session has taken one in again. Until then the limits in
    /// force and what a stop puts back can belong to different levels.
    /// </summary>
    /// <remarks>
    /// Not the same as <see cref="_levelsToBeRead"/>: levels that cannot be written back are read
    /// once, but never taken in.
    /// </remarks>
    private bool _levelsNotTakenIn;

    /// <summary>
    /// True when the driver did not answer the last question for its limits, which the event list
    /// says once.
    /// </summary>
    private bool _driverNamedNoLimits;

    /// <summary>
    /// True when a performance change may have taken effect without being read back, so the
    /// next watchdog must examine the machine even if the mode looks the same.
    /// </summary>
    private bool _performanceStateUncertain;

    /// <summary>
    /// True when that change was asked for through this runtime, and not made by something else.
    /// </summary>
    private bool _uncertainAfterOwnChange;

    /// <summary>
    /// True when a press that wrote nothing is why the machine is to be examined. If something has
    /// changed, it was not this runtime. If nothing has, the look is one after a press.
    /// </summary>
    private bool _uncertainAfterAnUnansweredPress;

    /// <summary>
    /// True after the running session has taken in a change that something else made, until one
    /// that was asked for through this runtime.
    /// </summary>
    private bool _lastChangeCameFromOutside;

    /// <summary>
    /// True while a change of the mode or a level that something outside BladeControl made may
    /// still end the session: from the moment the session learns of it until the first good reading
    /// that has the GPU below the emergency point in force, once no limits wait to be confirmed. A
    /// change that was written here ends it too, whatever came of that one.
    /// </summary>
    /// <remarks>What comes of it meanwhile does not lock. See <see cref="LockJudge"/>.</remarks>
    private bool _outsideChangeIsOpen;

    /// <summary>
    /// The levels the session began with or has taken in since. Null before it holds the fans.
    /// </summary>
    private (RazerCpuPerformanceLevel Cpu, RazerGpuPerformanceLevel Gpu)? _sessionLevels;

    /// <summary>
    /// How many looks in a row without GPU limits a session puts up with. Further ones only while
    /// the first of them is less than <see cref="GpuLimitConfirmationInterval"/> ago.
    /// </summary>
    private const int LooksWithoutLimitsAllowed = 2;

    /// <summary>
    /// How many looks in a row have found no GPU limits. See <see cref="JudgeLook"/>.
    /// </summary>
    private int _looksWithoutLimits;

    /// <summary>True when one of them found none because the GPU temperature was missing.</summary>
    private bool _aLookMissedTheGpuTemperature;

    /// <summary>
    /// When the cycle, the command or the start began that is being worked on. Trouble that is
    /// found in it began then.
    /// </summary>
    private TimeSpan _workBegan;

    /// <summary>
    /// When the cycle began in which the readings of the loop started to fail, or null while they
    /// work.
    /// </summary>
    private TimeSpan? _readingsFailSince;

    /// <summary>The same for looks at the GPU limits that find none.</summary>
    private TimeSpan _looksFailSince;

    /// <summary>What the controller has found in this cycle or start, already judged.</summary>
    private JudgedTrouble? _found;

    /// <summary>
    /// A standstill from which on the laptop may have slept, and the last fan speed says nothing
    /// any more.
    /// </summary>
    private static readonly TimeSpan ShortestSleep = TimeSpan.FromSeconds(2);

    /// <summary>How long BladeControl waits between two tries of its own.</summary>
    private static readonly TimeSpan TimeBetweenOwnTries = TimeSpan.FromSeconds(2);

    /// <summary>
    /// When a pause ended something and the laptop did not confirm that it has the fans. Null once
    /// it did, and after any other trouble: then only a request is a try.
    /// </summary>
    private TimeSpan? _endedByAPauseAt;

    /// <summary>When a stop was last over, or what a pause ended.</summary>
    private TimeSpan _lastTryAt;

    /// <summary>
    /// True when the last session ended without a lock and the laptop has the fans, or when the
    /// watch over Fixed ended with its controller still in Manual. A stop then has nothing to do
    /// for it, as if none had been started.
    /// </summary>
    private bool _sessionIsOver;

    /// <summary>
    /// When BladeControl ended the last Fixed by itself and without a lock, until the next Fixed,
    /// Firmware or Dynamic.
    /// </summary>
    private DateTimeOffset? _fixedEndedAt;

    /// <summary>
    /// Why: <see cref="FixedProtection.Heat"/>, <see cref="FixedProtection.Emergency"/>,
    /// <see cref="FixedProtection.Pause"/> or <see cref="FixedProtection.OutsideChange"/>.
    /// </summary>
    private string? _fixedEndedBecause;

    /// <inheritdoc cref="RuntimeStatus.DynamicEnding"/>
    private DynamicEnding? _dynamicEnding;

    /// <summary>Whether a performance change may be made now, from the session's readings.</summary>
    private readonly PerformanceChangeJudge _changeJudge = new();

    private long _performanceApplyCount;
    private Guid? _sessionId;
    private DateTimeOffset? _startTimestamp;
    private TimeSpan _nextWatchdog;
    private string? _lastFailure;
    private string? _emergencyStatus;

    /// <summary>
    /// Why the runtime is locked, so that a later handover can still name the cause.
    /// </summary>
    private string? _emergencyReason;
    private int? _currentTarget;
    private string? _currentProfile;
    private ThermalMachineState? _standaloneManualOriginal;
    private ThermalSessionResult? _standaloneStopResult;
    private bool _standaloneShutdownAttempted;

    /// <summary>
    /// True when the last stop of a Fixed profile did not confirm that the laptop has the fans.
    /// </summary>
    private bool _standaloneHandoverUnconfirmed;

    /// <summary>
    /// True after a pause cut the end of a Fixed profile and the laptop did not say that it has
    /// the fans. Every stop then tries again, and only the last answer counts.
    /// </summary>
    private bool _standaloneTriesUntilTheLaptopHasTheFans;

    /// <summary>The end of the service has already asked for its stop.</summary>
    private bool _serviceEndStopRequested;
    private bool _initialized;
    private bool _emergencyLatched;

    /// <summary>
    /// True while a regular look of the app or the reading of the real fan speed asks the laptop.
    /// Their exchanges are not logged. Those for the real speed go to
    /// <see cref="FanSpeedExchangeCompleted"/> instead.
    /// Only written under <c>_operationGate</c>, which every later exchange needs as well.
    /// </summary>
    private bool _lookInProgress;
    private bool _disposed;

    public BladeRuntime(
        IControlTelemetryProvider controlTelemetry,
        ITelemetryProvider diagnosticTelemetry,
        IRuntimeHardwareController hardware,
        IRuntimeOwnershipGate ownershipGate,
        IRuntimeClock? clock = null,
        ThermalProfile? profile = null,
        TimeSpan? controlPeriod = null,
        TimeSpan? watchdogInterval = null,
        int eventCapacity = 2048,
        IEmergencyLock? emergencyLock = null,
        bool heatLocksDynamic = HeatLocksDynamicByDefault)
    {
        _controlTelemetry = controlTelemetry ??
            throw new ArgumentNullException(nameof(controlTelemetry));
        _diagnosticTelemetry = diagnosticTelemetry ??
            throw new ArgumentNullException(nameof(diagnosticTelemetry));
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _ownershipGate = ownershipGate ?? throw new ArgumentNullException(nameof(ownershipGate));
        _emergencyLock = emergencyLock;
        _heatLocksDynamic = heatLocksDynamic;
        _clock = clock ?? new SystemRuntimeClock();
        _profile = profile ?? BuiltInThermalProfiles.Default;
        _watchdogInterval = watchdogInterval ?? DefaultWatchdogInterval;
        if (_watchdogInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(watchdogInterval));
        }

        _lockJudge = new LockJudge(_standstills);
        _events = new BoundedRuntimeEventLog(eventCapacity);
        _telemetryAdapter = new ControlTelemetryAdapter(
            _controlTelemetry,
            _clock,
            OnTelemetrySample);
        _scheduler = new DeadlineScheduler(
            _clock,
            controlPeriod ?? DefaultControlPeriod);
        _controlPeriod = controlPeriod ?? DefaultControlPeriod;
        _scheduler.CycleOverrun += OnSchedulerOverrun;
        _hardware.ExchangeCompleted += OnExchangeCompleted;
    }

    public RuntimeState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public event Action<RuntimeEvent>? EventPublished;

    /// <summary>
    /// One question for the real fan speed, whatever came back, and when. It is no event: it has no
    /// number and is not in the event list, where these questions would push out other lines.
    /// </summary>
    /// <remarks>
    /// Raised inside the exchange, on the control thread while Dynamic or Fixed is on. What a
    /// listener does counts into the time that <see cref="FanSpeedReader"/> allows for it.
    /// </remarks>
    public event Action<DateTimeOffset, RazerExchangeTrace>? FanSpeedExchangeCompleted;

    public bool InitializeHost()
    {
        ThrowIfDisposed();
        lock (_sync)
        {
            if (_initialized)
            {
                return _state != RuntimeState.Faulted;
            }

            _hostLease = _ownershipGate.TryAcquire();
            if (_hostLease is null)
            {
                _lastFailure = "Another BladeControl runtime already owns the hardware session.";
                _state = RuntimeState.Faulted;
                throw new RuntimeOwnershipException(_lastFailure);
            }

            _initialized = true;
            _beat = _clock.StartBeat(
                StandstillWatch.BeatInterval,
                OnBeat);
        }

        // The fans first: what an earlier emergency left behind must not delay them.
        bool laptopHasTheFans = GiveBackFansLeftInManual();
        LockAgainAfterAnEarlierEmergency(laptopHasTheFans);
        return laptopHasTheFans;
    }

    /// <summary>Reads the laptop at the start of the service, and gives it its fans back.</summary>
    /// <remarks>
    /// The laptop is asked twice, because an answer without values reads as Auto and would leave a
    /// fan in Manual, with nobody watching the heat. A fan in Manual in one of the two is enough.
    /// Otherwise one of them has to show both fans in Auto, and none a mode that is not known: only
    /// the laptop itself can have said that.
    /// </remarks>
    /// <returns>True if both fans were read in Auto. Otherwise the runtime is faulted.</returns>
    private bool GiveBackFansLeftInManual()
    {
        RuntimeRazerModeState startupState;
        try
        {
            startupState = _hardware.ReadModeState();
            if (!startupState.HasFanLeftInManual && !startupState.HasUnknownMode)
            {
                RuntimeRazerModeState second = _hardware.ReadModeState();
                if (second.HasFanLeftInManual ||
                    second.HasUnknownMode ||
                    !startupState.IsKnownAuto)
                {
                    startupState = second;
                }
            }

            _lastWatchdog = startupState;
            _lastWatchdogAt = _clock.UtcNow;
        }
        catch (Exception exception)
        {
            Fault($"Startup Razer mode read failed: {exception.Message}");
            return false;
        }

        if (startupState.IsKnownAuto)
        {
            return true;
        }

        // A crashed session strands the fans in whatever mode it was running in, which is now
        // the mode the user chose rather than always Balanced. Checking for Balanced + Manual
        // specifically would have walked straight past a session orphaned in Silent and called
        // it an unsafe startup state instead of recovering it. A single fan in Manual counts
        // too: a handover that failed halfway leaves one, and refusing it here would refuse
        // every later start as well, with that fan held at its old speed.
        if (!startupState.HasFanLeftInManual)
        {
            Fault($"Startup firmware state is not a safe known Auto state: {startupState}.");
            return false;
        }

        AddEvent((sequence, timestamp) => new RecoveryAttemptEvent(
            sequence,
            timestamp,
            (startupState.IsOwnedManual
                ? $"Potentially orphaned {startupState.Zone1PerformanceMode} + Manual mode detected; "
                : $"Potentially orphaned Manual mode detected ({startupState}); ") +
            "attempting one recovery to firmware Auto."));
        ThermalControlOperationResult recovery;
        try
        {
            recovery = _hardware.ReturnToFirmwareAuto();
        }
        catch (Exception exception)
        {
            recovery = new ThermalControlOperationResult(
                false,
                true,
                true,
                false,
                exception.Message,
                null,
                []);
        }

        bool succeeded = recovery.Succeeded && recovery.FinalState?.IsKnownAuto == true;

        // Adopt the recovery's own readback as the watchdog observation. Until this was
        // added, _lastWatchdog kept the pre-recovery Balanced + Manual reading taken a few
        // exchanges earlier, and every diagnostic reported it: a machine the runtime had just
        // returned to firmware Auto was described as still held in Manual, which reads as the
        // recovery never having happened. The fresher observation existed all along and was
        // being discarded. Adopted whatever the outcome — a failed recovery's final state is
        // equally the most recent thing known about the hardware.
        if (recovery.FinalState is { } recovered)
        {
            _lastWatchdog = new RuntimeRazerModeState(
                recovered.Zone1PerformanceMode,
                recovered.Zone1FanMode,
                recovered.Zone2PerformanceMode,
                recovered.Zone2FanMode,
                recovered.Exchanges);
            _lastWatchdogAt = _clock.UtcNow;
        }

        string message = succeeded
            ? "ORPHANED MANUAL MODE RECOVERED"
            : $"ORPHANED MANUAL MODE RECOVERY FAILED: {recovery.Message}";
        AddEvent((sequence, timestamp) => new RecoveryResultEvent(
            sequence,
            timestamp,
            message,
            succeeded));
        if (!succeeded)
        {
            Fault(message);
        }

        return succeeded;
    }

    /// <summary>
    /// Locks this start too if there was an emergency since Windows started.
    /// </summary>
    private void LockAgainAfterAnEarlierEmergency(bool laptopHasTheFans)
    {
        string? reason;
        try
        {
            reason = _emergencyLock?.Read();
        }
        catch (Exception exception)
        {
            AddEvent((sequence, timestamp) => new RecoveryResultEvent(
                sequence,
                timestamp,
                "Whether there was an emergency since Windows started could not be read, so fan " +
                $"control is not locked: {exception.Message}",
                false));
            return;
        }

        if (reason is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            reason = "The cause is not known any more.";
        }

        lock (_sync)
        {
            _emergencyLatched = true;
            _emergencyReason = reason;
            if (laptopHasTheFans)
            {
                _state = RuntimeState.EmergencyHandoff;
                _emergencyStatus = DescribeCompletedHandoff(
                    _lastWatchdog!.Zone1PerformanceMode,
                    reason);
            }
            else
            {
                // The start has already said what went wrong, and the state stays Faulted.
                _emergencyStatus = $"Locked by an earlier emergency: {reason}";
            }
        }
    }

    /// <summary>
    /// Has the next start of the service lock too. Only called once the handover is over.
    /// </summary>
    private void SaveEmergencyLock()
    {
        try
        {
            _emergencyLock?.Save(_emergencyReason ?? string.Empty);
        }
        catch (Exception exception)
        {
            AddEvent((sequence, timestamp) => new RecoveryResultEvent(
                sequence,
                timestamp,
                "The emergency lock could not be saved, so it may end when the service starts anew: " +
                exception.Message,
                false));
        }
    }

    public void StartThermalControl()
    {
        ThrowIfDisposed();
        if (!InitializeHost())
        {
            throw new InvalidOperationException(_lastFailure ?? "Runtime host initialization failed.");
        }

        WaitForTurn();
        _workBegan = _clock.MonotonicNow;
        try
        {
            lock (_sync)
            {
                if (_state != RuntimeState.Stopped)
                {
                    throw new RuntimeOwnershipException(
                        $"Thermal ownership cannot be acquired while runtime state is {_state}.");
                }

                if (_emergencyLatched)
                {
                    throw new RuntimeOwnershipException(
                        "This runtime experienced an emergency and cannot re-enter Manual mode. Restart Windows first.");
                }

                if (_standaloneManualOriginal is not null)
                {
                    throw new RuntimeOwnershipException(
                        "A standalone fixed fan profile owns Manual mode. Apply Auto before starting thermal control.");
                }
            }

            ThermalOwnershipQualification qualification =
                _controlTelemetry.QualifyThermalOwnership();
            if (!qualification.ThermalOwnershipReady)
            {
                throw new ThermalPreflightException(
                    $"Fresh thermal ownership qualification failed: " +
                    $"{string.Join(" ", qualification.Reasons)} No SET was sent.");
            }

            lock (_sync)
            {
                _state = RuntimeState.Starting;
                _lastRejection = null;
                _sessionId = Guid.NewGuid();
                _startTimestamp = _clock.UtcNow;
                _lastFailure = null;
                _emergencyStatus = null;
            }

            ThermalRuntimeController? starting = null;
            try
            {
                // The GPU ladder is built from limits the device reported at qualification.
                // Passing them per-session keeps the engine free of provider concerns and
                // keeps discovery off the telemetry path.
                //
                // Before the start takes its own reading, which is the first of this session.
                ForgetLastSession(qualification.GpuThermalLimits);
                starting = new ThermalRuntimeController(
                    _telemetryAdapter,
                    _hardware,
                    _profile,
                    policy: new ThermalPolicy
                    {
                        GpuLimits = _sessionGpuLimits
                    },
                    clock: new ThermalClockAdapter(_clock),
                    startingGpuLimits: mode =>
                        StartingGpuLimits(mode, qualification.GpuThermalLimits!),
                    troubleFound: OnTroubleFound);
                _controller = starting;
                _controller.Start();

                // The performance mode the session qualified and took ownership in. The GPU
                // thermal limits above were derived from that mode's thermal anchor, so if the
                // mode changes underneath the session those limits stop describing the machine.
                BeginLoop(
                    _controller.OriginalState!,
                    qualification.GpuThermalLimits!,
                    [.. _controller.RestorationCaptures, _controller.FinalState!]);
                _currentTarget = ThermalCurve.MinimumDynamicRpm;
                _currentProfile = "Thermal/default";
                ForgetWhatEnded();
                lock (_sync)
                {
                    _state = RuntimeState.Running;
                }

                // Record which GPU thermal limits the session is running under. When a handoff
                // is later reported from the field, the event log says what the thresholds
                // were rather than leaving them to be inferred.
                GpuThermalLimits? gpuLimits = _sessionGpuLimits;
                PublishCapturedRestorationState(accepted: true);
                AddEvent((sequence, timestamp) => new SessionStartedEvent(
                    sequence,
                    timestamp,
                    "Thermal session started with fast telemetry and deadline scheduling. " +
                    $"GPU thermal limits: {gpuLimits?.Describe() ?? "unavailable"}, until the " +
                    $"reported {_unconfirmedGpuLimits!.Describe()} are confirmed.",
                    _sessionId!.Value));
            }
            catch (ThermalPreflightException exception)
            {
                // Whatever the controller managed to capture before refusing is the only
                // record of what the firmware actually reported at that instant.
                PublishCapturedRestorationState(accepted: false);

                // A prerequisite was not met and no SET was sent, so firmware still owns
                // cooling exactly as it did a moment ago. Nothing is broken: the runtime is
                // simply not in a thermal session, which is what Stopped means.
                //
                // Faulting here was wrong and expensive — it made a benign "your fans are not
                // in Auto" answer look like a runtime failure and demanded a service restart
                // to clear. Faulted is reserved for conditions where the runtime or the
                // hardware control path is actually broken.
                RejectStart($"Thermal session start rejected: {exception.Message}");
                throw;
            }
            catch (Exception) when (_found is { Excuse: not null })
            {
                JudgedTrouble found = _found!;
                PublishCapturedRestorationState(accepted: false);
                if (EndStartWithoutLock(found.Excuse!, found.Trouble) is { } refusal)
                {
                    throw new ThermalPreflightException(refusal);
                }

                throw;
            }
            catch (Exception exception) when (starting is { StartWroteNothing: true })
            {
                // Also only a prerequisite: the laptop did not answer before the first write, so
                // nothing was changed, and the next start may work. After a pause the case above
                // comes first, because its words say more.
                PublishCapturedRestorationState(accepted: false);
                LetEveryStopTryAgainUnless(laptopHasTheFans: true);
                string refusal = exception.Message.Contains("No SET ", StringComparison.Ordinal)
                    ? exception.Message
                    : $"{exception.Message.TrimEnd('.')}. No SET was sent.";
                RejectStart($"Thermal session start rejected: {refusal}");
                throw new ThermalPreflightException(refusal);
            }
            catch (Exception exception)
            {
                Fault($"Thermal session start failed: {exception.Message}");
                throw;
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>
    /// The clean start that Dynamic and a watched Fixed share: nothing of the session before
    /// counts for the next one.
    /// </summary>
    /// <param name="limits">The GPU limits the driver has just named.</param>
    private void ForgetLastSession(GpuThermalLimits? limits)
    {
        _sessionGpuLimits = limits;
        _unconfirmedGpuLimits = null;
        _driverNamedNoLimits = false;
        _levelsNotTakenIn = false;
        _performanceStateUncertain = false;
        _uncertainAfterOwnChange = false;
        _uncertainAfterAnUnansweredPress = false;
        _lastChangeCameFromOutside = false;
        _outsideChangeIsOpen = false;
        _sessionPerformanceMode = null;
        _sessionLevels = null;
        _looksWithoutLimits = 0;
        _aLookMissedTheGpuTemperature = false;
        _changeJudge.Forget();
        _lockJudge.Forget();
        _readingsFailSince = null;
        _found = null;
        _sessionIsOver = false;
    }

    /// <summary>The other half of it, once the controller holds the fans.</summary>
    /// <param name="before">
    /// The performance state that was read before its first write. The session begins with it.
    /// </param>
    /// <param name="discovered">The GPU limits the driver has just named.</param>
    /// <param name="reads">
    /// What else the start has read. If one of these shows another mode or GPU level, something
    /// outside BladeControl has changed it in the middle of the start.
    /// </param>
    private void BeginLoop(
        ThermalMachineState before,
        GpuThermalLimits discovered,
        IEnumerable<ThermalMachineState> reads)
    {
        _sessionPerformanceMode = before.Zone1PerformanceMode;
        _sessionLevels = (before.CpuLevel, before.GpuLevel);
        _outsideChangeIsOpen = reads.Any(read => ShowsAnOutsideChange(ReadingOf(read)));
        HoldStartingLimitsUntilConfirmed(discovered);
        _nextWatchdog = _clock.MonotonicNow + _watchdogInterval;
    }

    private void OnTroubleFound(ThermalTrouble trouble) =>
        _found = new JudgedTrouble(
            trouble,
            ExcuseFor(
                trouble.Kind,
                comesFromOutsideChange: trouble.Kind switch
                {
                    ThermalTroubleKind.Heat => _outsideChangeIsOpen,
                    ThermalTroubleKind.LaptopAnswer or ThermalTroubleKind.FansInAuto =>
                        trouble.Reads.Any(ShowsAnOutsideChange),
                    _ => false
                }));

    /// <summary>
    /// Asks once more about heat, now that the handover has read the laptop. A mode that gives the
    /// GPU more power can heat it before the regular check has seen the change.
    /// </summary>
    /// <remarks>
    /// The reading is the same, and nothing was read for this. What the handover read before its
    /// first write counts, because later reads show what it has written itself.
    /// </remarks>
    private void JudgeHeatAgainAfterTheHandover()
    {
        if (_found is
            {
                Excuse: null or { IsHeat: true },
                Trouble: { Kind: ThermalTroubleKind.Heat } trouble
            } &&
            _controller!.ReadBeforeTheHandover is { } read &&
            ShowsAnOutsideChange(read))
        {
            _found = new JudgedTrouble(
                trouble,
                ExcuseFor(trouble.Kind, comesFromOutsideChange: true));
        }
    }

    /// <summary>
    /// Whether a read shows that something outside BladeControl has changed the mode or the GPU
    /// level: both halves in known modes, and not both in the one of the session.
    /// </summary>
    /// <remarks>
    /// What the fans say does not matter. While a change made here is uncertain, any difference can
    /// be its own. Levels are compared only while the session knows which ones are on. The CPU level
    /// alone is no answer: it moves no GPU limit, and no check notices it, so it may have been
    /// changed hours ago.
    /// </remarks>
    private bool ShowsAnOutsideChange(RazerPerformanceReading read)
    {
        if (_uncertainAfterOwnChange ||
            !read.Zone1Mode.IsKnown ||
            !read.Zone2Mode.IsKnown ||
            (_sessionPerformanceMode ?? _controller?.OriginalState?.Zone1PerformanceMode)
                is not { } known)
        {
            return false;
        }

        return read.Zone1Mode != known ||
            read.Zone2Mode != known ||
            (!_levelsNotTakenIn &&
             known == RazerPerformanceMode.Custom &&
             _sessionLevels is { } levels &&
             read.GpuLevel is { } gpuLevel &&
             gpuLevel != levels.Gpu);
    }

    /// <summary>Whether levels that count in a mode are not those of the session.</summary>
    private bool HasOtherLevels(
        RazerPerformanceMode mode,
        RazerCpuPerformanceLevel cpu,
        RazerGpuPerformanceLevel gpu) =>
        mode == RazerPerformanceMode.Custom &&
        _sessionLevels is { } known &&
        (cpu != known.Cpu || gpu != known.Gpu);

    /// <summary>
    /// A change from outside is over once the GPU was read below the emergency point in force, and
    /// that point is the one of the state that is on now.
    /// </summary>
    private void CloseOutsideChangeOnceItIsOver()
    {
        if (_found is null &&
            !_performanceStateUncertain &&
            _unconfirmedGpuLimits is null &&
            _namedGpuLimits is null &&
            _sessionGpuLimits is { } limits &&
            _lockJudge.GpuIsBelow(limits.SustainedEmergencyCelsius))
        {
            _outsideChangeIsOpen = false;
        }
    }

    private void ForgetWhatEnded()
    {
        _dynamicEnding = null;
        _fixedEndedAt = null;
        _fixedEndedBecause = null;
    }

    public ThermalOwnershipQualification QualifyThermalOwnership()
    {
        EnsureReadOperationAllowed();
        WaitForTurn();
        try
        {
            return _controlTelemetry.QualifyThermalOwnership();
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>
    /// Runs the control loop of Dynamic, or of a Fixed that is watched, until it ends.
    /// </summary>
    /// <exception cref="InvalidOperationException">Neither of the two is on.</exception>
    public async ValueTask RunScheduledAsync(
        CancellationToken cancellationToken,
        long? maximumCycles = null)
    {
        ThrowIfDisposed();
        if (!HasALoop)
        {
            throw new InvalidOperationException("Thermal control is not running.");
        }

        try
        {
            await _scheduler.RunAsync(
                RunCycleAndReadFanSpeedAsync,
                cancellationToken,
                maximumCycles).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            await EmergencyFromUnexpectedExceptionAsync(exception).ConfigureAwait(false);
        }
    }

    /// <summary>Gives the fans back to the laptop, whoever took them last.</summary>
    /// <remarks>
    /// A handover is one try. If it was not confirmed, each new call here is a new request and
    /// tries once more. The runtime does so by itself only for a short time after a pause: see
    /// <see cref="HandOverByItselfAsync"/>. After an emergency a try that works gives the fans
    /// back but does not open the lock.
    /// </remarks>
    public ValueTask<ThermalSessionResult?> StopThermalControlAsync() =>
        StopAsync(handOverAgain: true);

    /// <summary>The stop at the end of the service.</summary>
    /// <remarks>
    /// The dispatcher and then the runtime itself ask for it. Both are the same request, so only
    /// the first may try an unconfirmed handover again.
    /// </remarks>
    internal ValueTask<ThermalSessionResult?> StopForServiceEndAsync()
    {
        bool first = !_serviceEndStopRequested;
        _serviceEndStopRequested = true;
        return StopAsync(handOverAgain: first);
    }

    /// <summary>
    /// When a pause ended something without an answer of the laptop, or null when there is nothing
    /// of that kind left to hand over.
    /// </summary>
    internal TimeSpan? EndedByAPauseAt
    {
        get
        {
            lock (_sync)
            {
                return _endedByAPauseAt;
            }
        }
    }

    /// <summary>
    /// Whether BladeControl may repeat the handover by itself now: a pause ended something, the
    /// laptop has not confirmed that it has the fans, and neither the ending nor the end of the
    /// last standstill is longer ago than a pause counts.
    /// </summary>
    internal bool TriesByItself
    {
        get
        {
            lock (_sync)
            {
                TimeSpan now = _clock.MonotonicNow;
                return !_disposed &&
                    _state == RuntimeState.Faulted &&
                    !_emergencyLatched &&
                    _endedByAPauseAt is { } endedAt &&
                    (now - endedAt <= StandstillWatch.CountsFor ||
                     _standstills.Find(now, now) is not null);
            }
        }
    }

    /// <summary>
    /// Repeats a handover that the laptop did not confirm after a pause, until it does or
    /// <see cref="TriesByItself"/> ends. Returns at once when there is nothing of that kind.
    /// </summary>
    /// <remarks>
    /// A laptop that has just woken may take some seconds to answer. Each try is the stop that a
    /// press would be. It waits only for the operation gate, never for a press, so a press can end
    /// this and wait for it.
    /// </remarks>
    /// <param name="cancellationToken">Ends the waiting. A try that has begun is finished.</param>
    internal async Task HandOverByItselfAsync(CancellationToken cancellationToken)
    {
        while (TriesByItself && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                TimeSpan wait = _lastTryAt + TimeBetweenOwnTries - _clock.MonotonicNow;
                await _clock.DelayAsync(wait, cancellationToken).ConfigureAwait(false);
                _ = await StopAsync(
                    handOverAgain: true,
                    byItself: true,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException and
                not StackOverflowException and
                not AccessViolationException)
            {
                // It is a try that failed. The next one comes after the same wait.
                _lastTryAt = _clock.MonotonicNow;
                AddEvent((sequence, timestamp) => new RecoveryResultEvent(
                    sequence,
                    timestamp,
                    DescribeTry(exception.Message, byItself: true),
                    false));
            }
        }
    }

    private static string DescribeTry(string message, bool byItself) =>
        byItself ? $"BladeControl tried again by itself. {message}" : message;

    /// <param name="byItself">
    /// Whether nobody asked for it. Then it does nothing if that has become needless while it
    /// waited for its turn.
    /// </param>
    private async ValueTask<ThermalSessionResult?> StopAsync(
        bool handOverAgain,
        bool byItself = false,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (byItself && !TriesByItself)
            {
                return null;
            }

            _workBegan = _clock.MonotonicNow;
            // The controller outlives its session so that diagnostics can still describe it, so
            // its existence says nothing about who holds the fans. Only one in Manual does. A
            // Fixed profile applied after a finished or refused session used to be skipped here,
            // which left the fans in Manual with nothing driving them once the service exited.
            if (SessionToStop() is not { } controller)
            {
                return _sessionIsOver && _standaloneManualOriginal is null
                    ? null
                    : StopStandaloneManual(handOverAgain, byItself);
            }

            if (controller.TriesUntilTheLaptopHasTheFans)
            {
                return StopAfterAnEndWithoutLock(controller, handOverAgain, byItself);
            }

            RuntimeState stateBeforeStop;
            lock (_sync)
            {
                stateBeforeStop = _state;
                if (_state == RuntimeState.Running)
                {
                    _state = RuntimeState.Stopping;
                }
            }

            bool wasUnconfirmed = controller.HandoverUnconfirmed;
            ThermalSessionResult result = controller.Stop(handOverAgain);
            if ((!result.Succeeded || !controller.LaptopHasTheFans) &&
                stateBeforeStop == RuntimeState.Running &&
                ExcuseFor(ThermalTroubleKind.LaptopAnswer) is { } excuse)
            {
                // Here the trouble is the handover itself, so a pause anywhere in this stop
                // counts.
                EndSessionWithoutLock(
                    excuse,
                    controller.LaptopHasTheFans,
                    result.Message,
                    wasAskedFor: true);
                return result with { Succeeded = controller.LaptopHasTheFans };
            }

            bool confirmedNow = wasUnconfirmed && !controller.HandoverUnconfirmed;
            lock (_sync)
            {
                if (confirmedNow)
                {
                    _lastFailure = null;
                }

                if (confirmedNow && _emergencyLatched)
                {
                    // The laptop has the fans after all. That ends the fault, not the lock.
                    _state = RuntimeState.EmergencyHandoff;
                    _emergencyStatus = DescribeCompletedHandoff(
                        controller.FinalState!.Zone1PerformanceMode,
                        _emergencyReason);
                }
                else if (confirmedNow ||
                    stateBeforeStop is not RuntimeState.Faulted and
                    not RuntimeState.EmergencyHandoff)
                {
                    _state = result.Succeeded ? RuntimeState.Stopped : RuntimeState.Faulted;
                }

                _currentProfile = null;
                _sessionPerformanceMode = null;
                _currentTarget = null;

                if (!result.Succeeded && !result.NothingToHandOver)
                {
                    _lastFailure = result.Message;
                }
            }

            AddEvent((sequence, timestamp) => new SessionStoppedEvent(
                sequence,
                timestamp,
                result.Message,
                _sessionId));
            if (confirmedNow && _emergencyLatched)
            {
                SaveEmergencyLock();
            }

            return result;
        }
        finally
        {
            lock (_sync)
            {
                _lastTryAt = _clock.MonotonicNow;
                if (_state != RuntimeState.Faulted)
                {
                    _endedByAPauseAt = null;
                }
            }

            _operationGate.Release();
        }
    }

    /// <summary>
    /// One more try after a session that ended without a lock and without an answer of the laptop.
    /// </summary>
    /// <remarks>
    /// Only the last answer counts: once the laptop has the fans, the fault is over, even if the
    /// performance state from before could not be put back.
    /// </remarks>
    private ThermalSessionResult StopAfterAnEndWithoutLock(
        ThermalRuntimeController controller,
        bool handOverAgain,
        bool byItself)
    {
        ThermalSessionResult result = controller.Stop(handOverAgain);
        bool over = controller.LaptopHasTheFans;
        string message = DescribeStateNotPutBack(controller) is { } notPutBack && over
            ? $"{result.Message} {notPutBack}"
            : result.Message;
        lock (_sync)
        {
            _state = over ? RuntimeState.Stopped : RuntimeState.Faulted;
            SetFailureAfterAStop(over ? null : message, byItself);
        }

        _sessionIsOver = over;
        AddEvent((sequence, timestamp) => new SessionStoppedEvent(
            sequence,
            timestamp,
            DescribeTry(message, byItself),
            _sessionId));
        return result with { Succeeded = over, Message = message };
    }

    /// <summary>
    /// A try that nobody asked for and that failed says nothing new. What the pause ended stays the
    /// failure then.
    /// </summary>
    private void SetFailureAfterAStop(string? failure, bool byItself)
    {
        if (failure is null || !byItself)
        {
            _lastFailure = failure;
        }
    }

    /// <summary>The session a stop is about, or null when it is about a Fixed profile.</summary>
    /// <remarks>
    /// A stop of Fixed goes its own way also while a controller watches it. Only once that
    /// controller has ended Fixed by itself, the stop is about the controller.
    /// </remarks>
    private ThermalRuntimeController? SessionToStop() =>
        !_sessionIsOver &&
        _controller is { } controller &&
        controller.State != ThermalControllerStateKind.Created &&
        _standaloneManualOriginal is null
            ? controller
            : null;

    /// <summary>What <see cref="StopThermalControlAsync"/> would do if it were asked now.</summary>
    private bool StopWouldHandOver() => SessionToStop() is { } controller
        ? controller.WouldHandOver(handOverAgain: true)
        : !StandaloneStopIsOver(handOverAgain: true) && _standaloneManualOriginal is not null;

    public RuntimeStatus GetStatus()
    {
        ThrowIfDisposed();
        WaitForTurn();
        try
        {
            lock (_sync)
            {
                // Some events are added without waiting for the operation gate, so the count and
                // the lists have to come from one moment.
                (long totalEventCount,
                    IReadOnlyList<RuntimeEvent> recentEvents,
                    IReadOnlyList<RuntimeEvent> olderRareEvents) = _events.Snapshot();
                return new RuntimeStatus(
                    _state,
                    _sessionId,
                    _startTimestamp,
                    _currentProfile,
                    _standaloneManualOriginal ?? _controller?.OriginalState,
                    _currentTarget,
                    _telemetryAdapter.Latest,
                    _telemetryAdapter.Latest is null
                        ? null
                        : TelemetryHealthEvaluator.Evaluate(
                            _telemetryAdapter.Latest.ToDiagnosticSnapshot(),
                            _clock.UtcNow),
                    _scheduler.Metrics,
                    DescribeSchedulerHealth(_scheduler.Metrics),
                    RuntimeBuildIdentifier,
                    _lastWatchdog,
                    _lastWatchdogAt,
                    _lastFailure,
                    _lastRejection,
                    _emergencyStatus,
                    _telemetryAdapter.LastAcquisitionDuration,
                    DurationStatistics.From(_acquisitionWindow),
                    DurationStatistics.From(_actuatorWindow),
                    DurationStatistics.From(_cpuAcquisitionWindow),
                    DurationStatistics.From(_gpuAcquisitionWindow),
                    _watchdogCoalescedCount,
                    totalEventCount,
                    _controller?.Decisions.Count ?? 0,
                    _controller?.Trace.Count ?? 0,
                    recentEvents)
                {
                    OlderRareEvents = olderRareEvents,
                    PerformanceApplyCount = _performanceApplyCount,
                    StateAfterEmergency = _state == RuntimeState.EmergencyHandoff
                        ? _controller?.FinalState
                        : null,
                    CpuLimits = HandoverLimits.Cpu,
                    GpuLimits = WatchedFixed is not null
                        ? HandoverLimits.ForFixed(_sessionGpuLimits)
                        : HasALoop
                            ? HandoverLimits.From(_sessionGpuLimits)
                            : null,
                    PerformanceChange = JudgePerformanceChange(),
                    StopWouldHandOver = StopWouldHandOver(),
                    FixedProtection = DescribeFixedProtection(),
                    DynamicEnding = _dynamicEnding,
                    FanSpeed = DescribeFanSpeed()
                };
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private FixedProtection DescribeFixedProtection() =>
        WatchedFixed?.Fixed is { } now
            ? new FixedProtection(
                IsWatching: true,
                now.Chosen.Fan1.Value,
                now.Chosen.Fan2.Value,
                now.RaisedToRpm,
                now.RaisedBecause switch
                {
                    ThermalDemandSource.Cpu => FixedProtection.Cpu,
                    ThermalDemandSource.Gpu => FixedProtection.Gpu,
                    ThermalDemandSource.Equal => FixedProtection.Both,
                    _ => null
                })
            : new FixedProtection(
                IsWatching: false,
                EndedAt: _fixedEndedAt,
                EndedBecause: _fixedEndedBecause);

    public TelemetrySnapshot GetDiagnosticSnapshot()
    {
        EnsureReadOperationAllowed();
        WaitForTurn();
        try
        {
            return _diagnosticTelemetry.GetSnapshot();
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>
    /// Returns the provider sample used by monitoring clients. While thermal control or a watched
    /// Fixed is running, the controller's latest authoritative sample is reused so the UI cannot
    /// introduce a second provider acquisition into the control cadence. While it is not
    /// running, an acquisition is performed on demand and briefly reused.
    /// </summary>
    /// <remarks>
    /// <para>This is not a lightweight call, which the previous summary claimed and the
    /// measurements contradict: a provider acquisition costs 330–420 ms, against about 1 ms
    /// for a status request. The interface polls every 500 ms, so an idle machine sitting in
    /// the notification area was spending a large and permanent fraction of wall-clock time
    /// reading hardware in order to control nothing.</para>
    /// <para>Two consequences, both measured. It held <c>_operationGate</c> for the duration,
    /// so every control operation queued behind up to 400 ms of monitoring. And the polling
    /// kept the discrete GPU out of its deep power-saving state: 38 consecutive NVML power and
    /// utilization reads succeeded under continuous polling, where an otherwise idle machine
    /// refuses them (see docs/known-limitations.md). BladeControl was holding the GPU awake to
    /// watch it sleep.</para>
    /// <para>The rate limit belongs here rather than in the client. The runtime owns the
    /// hardware, and how often it may be touched is its invariant to keep — a polite client is
    /// not a guarantee, and there can be more than one.</para>
    /// </remarks>
    public ThermalTelemetrySample GetTelemetrySample()
    {
        ThrowIfDisposed();
        WaitForTurn();
        try
        {
            if (HasALoop && _telemetryAdapter.Latest is { } latest)
            {
                return latest;
            }

            // Measured monotonically, not against the sample's wall-clock timestamp: a clock
            // step from NTP or a resume must not be able to wedge the cache shut or make a
            // sample look older than it is.
            TimeSpan now = _clock.MonotonicNow;
            if (_monitoringSample is { } cached &&
                now - _monitoringSampleAcquiredAt < MonitoringSampleReuseWindow)
            {
                return cached;
            }

            ThermalTelemetrySample sample = _controlTelemetry.GetControlSample();
            _monitoringSample = sample;
            _monitoringSampleAcquiredAt = now;
            return sample;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>
    /// Reads the performance state, and then the real fan speed as after
    /// <see cref="LookAtPerformanceState"/>.
    /// </summary>
    /// <remarks>
    /// The app asks for it after a command. Without the second reading it would have no fan speed
    /// until its next look.
    /// </remarks>
    public PerformanceState GetPerformanceState()
    {
        EnsureReadOperationAllowed();
        WaitForTurn();
        PerformanceState state;
        try
        {
            state = _hardware.GetPerformanceState();
        }
        finally
        {
            _operationGate.Release();
        }

        _ = TryReadFanSpeed(nextCycle: null);
        return state;
    }

    /// <summary>
    /// The same reading as <see cref="GetPerformanceState"/>, without a line in the event log.
    /// </summary>
    /// <remarks>
    /// For the app, which looks every few seconds while one of its windows is open. Six lines
    /// each time would push everything else out of the log. While neither Dynamic nor Fixed is on,
    /// the real fan speed is read only right after one of these two: with no window open nobody
    /// would see it.
    /// </remarks>
    public PerformanceState LookAtPerformanceState()
    {
        EnsureReadOperationAllowed();
        WaitForTurn();
        PerformanceState state;
        try
        {
            _lookInProgress = true;
            state = _hardware.GetPerformanceState();
        }
        finally
        {
            _lookInProgress = false;
            _operationGate.Release();
        }

        _ = TryReadFanSpeed(nextCycle: null);
        return state;
    }

    /// <summary>One control cycle, and after it the real speed of one fan if there is time.</summary>
    private async ValueTask<bool> RunCycleAndReadFanSpeedAsync(
        SchedulerCycle cycle,
        CancellationToken cancellationToken)
    {
        bool goesOn = await RunScheduledCycleAsync(cycle, cancellationToken)
            .ConfigureAwait(false);
        if (goesOn && !cancellationToken.IsCancellationRequested)
        {
            await ReadFanSpeedAfterCycleAsync(
                nextCycle: cycle.Deadline + _controlPeriod,
                cancellationToken).ConfigureAwait(false);
        }

        return goesOn;
    }

    /// <summary>
    /// Tries to read the real speed of one fan, and a little later again if somebody else has the
    /// gate.
    /// </summary>
    /// <remarks>
    /// <para>Whoever asks for the status in step with the cycles gets the gate the moment the cycle
    /// gives it back. With one try only, that pushed the reading out for half a minute.</para>
    /// <para>There is no try and no wait unless a reading is due when the cycle ends. So after one
    /// that came a little later than its cycle, the next one comes after 2.5 seconds and not
    /// 2.</para>
    /// <para>Nothing gets out of here, a cancelled wait included.</para>
    /// </remarks>
    private async ValueTask ReadFanSpeedAfterCycleAsync(
        TimeSpan nextCycle,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!_fanSpeed.IsDue(_clock.MonotonicNow))
            {
                return;
            }

            int moreTries = FanSpeedReader.MoreTries;
            while (!_serviceEndStopRequested &&
                   !TryReadFanSpeed(nextCycle) &&
                   moreTries-- > 0 &&
                   nextCycle - _clock.MonotonicNow >=
                       FanSpeedReader.BetweenTries + FanSpeedReader.LongestExchange)
            {
                await _clock.DelayAsync(FanSpeedReader.BetweenTries, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The loop sees a cancellation by itself. Any other error here would end the session
            // and lock.
        }
    }

    /// <summary>
    /// Reads the real fan speed if nothing speaks against it now. Otherwise, and after any
    /// failure, only the number is missing.
    /// </summary>
    /// <remarks>
    /// <para>It has a turn of its own at the gate and never stands in line for it, so whoever does
    /// goes first. It is no part of the cycle, of the regular check or of a command.</para>
    /// <para>Nothing gets out of here. An exception that reached the loop would count as an error
    /// of BladeControl's own, which ends the session and locks.</para>
    /// </remarks>
    /// <param name="nextCycle">
    /// When the next control cycle begins, or null after the performance state was read. In the loop
    /// one fan is asked. Otherwise both are, because no cycle waits then. Not private, so that a test can
    /// let something else have its turn just before.
    /// </param>
    /// <returns>False only when somebody else has the gate, so that another try may help.</returns>
    internal bool TryReadFanSpeed(TimeSpan? nextCycle)
    {
        try
        {
            if (!_operationGate.Wait(0))
            {
                return false;
            }

            try
            {
                DropFanSpeedFromBeforeAPause();
                if (!MayReadFanSpeed(nextCycle))
                {
                    return true;
                }

                _lookInProgress = true;
                _fanSpeed.Step(_hardware.ReadMeasuredFanSpeed, _clock);
                if (nextCycle is null && _fanSpeed.WaitsForFan2)
                {
                    _fanSpeed.Step(_hardware.ReadMeasuredFanSpeed, _clock);
                }
            }
            finally
            {
                _lookInProgress = false;
                _operationGate.Release();
            }
        }
        catch (Exception)
        {
            // The gate is gone when the service ends in this moment.
        }

        return true;
    }

    /// <summary>
    /// Whether the laptop may be asked for the real fan speed now. Only asked while the gate is
    /// held.
    /// </summary>
    private bool MayReadFanSpeed(TimeSpan? nextCycle)
    {
        TimeSpan now = _clock.MonotonicNow;
        if (_serviceEndStopRequested ||
            !_fanSpeed.IsDue(now) ||
            _standstills.Find(now, now) is not null)
        {
            return false;
        }

        // Asked again here, because somebody else may have had the gate since the cycle or the look.
        // While Fixed is on the state says Stopped as well. Then the reading is the loop's. A stop
        // would hand over whenever there is a loop, so HasALoop only says it plainly.
        return nextCycle is { } start
            ? SessionHoldsFans && start - now >= FanSpeedReader.LongestExchange
            : State == RuntimeState.Stopped && !HasALoop && !StopWouldHandOver();
    }

    private FanSpeed DescribeFanSpeed()
    {
        DropFanSpeedFromBeforeAPause();
        return _fanSpeed.Describe(_clock.MonotonicNow);
    }

    /// <summary>
    /// Forgets a speed that was read before the laptop slept, so that it cannot look new after
    /// waking.
    /// </summary>
    /// <remarks>
    /// Usually the steady clock runs on through sleep and the standstill shows. If it does not on
    /// some laptop, the time of day has moved on further than that clock. A shorter standstill is
    /// only a busy computer.
    /// </remarks>
    private void DropFanSpeedFromBeforeAPause()
    {
        if (_fanSpeed.OldestReading is not { } read)
        {
            return;
        }

        TimeSpan now = _clock.MonotonicNow;
        TimeSpan uncounted = _clock.UtcNow - read.TimeOfDay - (now - read.Steady);
        if (_standstills.Find(read.Steady, now)?.Duration >= ShortestSleep ||
            uncounted > ShortestSleep)
        {
            _fanSpeed.Forget();
        }
    }

    /// <summary>Applies a performance profile, with or without a session running.</summary>
    /// <remarks>
    /// <para>While a session holds the fans, a change that could end it is refused before the
    /// first write, because the end of a session through heat locks fan control. The result then
    /// says <see cref="PerformanceApplyOutcome.Refused"/> and why.</para>
    /// <para>A running session re-derives its GPU limits before this returns, so no control cycle
    /// runs against limits for the state that was just left. The result reports the profile alone:
    /// if the new state does not qualify, the profile is still in force and the session has handed
    /// the fans back, which the runtime status says.</para>
    /// </remarks>
    public PerformanceApplyResult ApplyPerformanceProfile(PerformanceProfile profile)
    {
        EnsurePerformanceOperationAllowed();
        WaitForTurn();
        _workBegan = _clock.MonotonicNow;
        try
        {
            // Again, now that it is this change's turn: what it waited for may have been a
            // handover that ended in an emergency or a fault.
            EnsurePerformanceOperationAllowed();

            if (RefusePerformanceChange(profile) is { } refused)
            {
                return refused;
            }

            _performanceApplyCount++;
            PerformanceApplyResult result;
            try
            {
                result = _hardware.ApplyPerformanceProfile(profile);
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException and
                not StackOverflowException and
                not AccessViolationException)
            {
                // It throws only before its first write. Later failures come as a result. So
                // whatever the next check finds was not changed here, and what this read has found
                // can be the two halves of a change from outside.
                if (SessionHoldsFans)
                {
                    bool fromOutside =
                        exception is PerformanceStateException { Observed: { } observed } &&
                        ShowsAnOutsideChange(observed);
                    _outsideChangeIsOpen |= fromOutside;
                    _uncertainAfterAnUnansweredPress |= !fromOutside;
                }

                ExaminePerformanceStateOnNextCycle(writtenHere: false);
                throw;
            }
            catch
            {
                ExaminePerformanceStateOnNextCycle(writtenHere: true);
                throw;
            }

            if (result.Succeeded && result.FinalState is { } final)
            {
                OnPerformanceApplied(
                    Convert(final),
                    writtenHere: result.Outcome == PerformanceApplyOutcome.Applied);
            }
            else
            {
                _outsideChangeIsOpen = false;
                ExaminePerformanceStateOnNextCycle(writtenHere: true);
            }

            return result;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>
    /// What <see cref="ApplyPerformanceProfile"/> would say to a change now, or null when no
    /// session holds the fans and every change is taken.
    /// </summary>
    /// <remarks>
    /// The GPU number is where full fans begin in Dynamic with the lowest limits known for the
    /// part, also while Fixed is watched. Those limits are what a change can lead to, and what
    /// counts after any change for as long as the driver still names them.
    /// </remarks>
    private PerformanceChangeVerdict? JudgePerformanceChange() =>
        SessionHoldsFans && _sessionGpuLimits is { } inForce
            ? _changeJudge.Judge(
                StricterWithLowestKnown(inForce).CriticalCoolingCelsius,
                _clock.UtcNow,
                _clock.MonotonicNow)
            : null;

    /// <summary>
    /// The refusal of a change that could end the running session, or null when it may go ahead.
    /// </summary>
    /// <remarks>
    /// <para>No temperature is read for it: that could differ from what the status has just said.
    /// The performance state is read, but only once the answer would be no, because what is in
    /// use may always be asked for again.</para>
    /// <para>A failure of that read is the failure of the request. Nothing was written, so it
    /// brings about no look at the laptop either; that look could itself end the session.</para>
    /// </remarks>
    private PerformanceApplyResult? RefusePerformanceChange(PerformanceProfile profile)
    {
        if (JudgePerformanceChange() is not { } verdict ||
            verdict.Verdict == PerformanceChangeVerdict.AllowedVerdict)
        {
            return null;
        }

        PerformanceState current = _hardware.GetPerformanceState();
        bool inUse =
            current.Zone1Mode.PerformanceMode == profile.PerformanceMode &&
            current.Zone2Mode.PerformanceMode == profile.PerformanceMode &&
            (!profile.IsCustom ||
             (current.CpuPerformanceLevel == profile.CpuLevel &&
              current.GpuPerformanceLevel == profile.GpuLevel));

        // What something else has set, and this session has not taken in yet, is judged like a
        // change: taking it in is what could end the session.
        return inUse && SessionKnows(Convert(current))
            ? null
            : PerformanceApplyResult.Refuse(
                current,
                profile,
                PerformanceChangeJudge.DescribeRefusal(verdict));
    }

    /// <summary>Asks the laptop who has the fans, also in <c>EmergencyHandoff</c>.</summary>
    /// <remarks>
    /// <para>Other software can take a fan at any time after the handover, and nobody looks by
    /// then. So whoever wants to say that the laptop has the fans has to ask. Nothing is written.
    /// </para>
    /// <para>The performance state and the full diagnostic reading stay refused in that state, and
    /// the temperatures are read as before. In <c>Faulted</c> this question is refused too.</para>
    /// </remarks>
    public FanControlState GetFanState()
    {
        EnsureReadOperationAllowed(alsoAfterAnEmergency: true);
        WaitForTurn();
        try
        {
            return _hardware.GetFanState();
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>Applies Fixed or gives the fans back to the laptop.</summary>
    /// <remarks>
    /// <para>A new Fixed is refused before the first write when nobody could watch it, or when the
    /// laptop is too warm for it. The result then says
    /// <see cref="FanControlApplyOutcome.Refused"/> and why. A Fixed that is watched already takes
    /// a new speed at any temperature; while heat holds the fans up it is not written before the
    /// laptop is cooler.</para>
    /// <para>If the laptop does not confirm what was asked for and perhaps still holds a fan in
    /// Manual, Fixed is remembered but not watched any more, and nothing is written for it until
    /// somebody asks. If a pause cut it, Fixed ends like at a stop that was cut, and BladeControl
    /// tries by itself.</para>
    /// </remarks>
    public FanControlApplyResult ApplyFanProfile(FanControlProfile profile)
    {
        EnsureStaticOperationAllowed();
        WaitForTurn();
        _workBegan = _clock.MonotonicNow;
        try
        {
            // Again, now that it is this profile's turn: what it waited for may have been a start
            // of Dynamic, or a handover that ended in an emergency or a fault.
            EnsureStaticOperationAllowed();

            ThermalRuntimeController? watched = WatchedFixed;
            StartLook? look = null;
            if (profile.IsFixed)
            {
                if (watched?.Fixed is { RaisedToRpm: not null })
                {
                    return TakeInSpeedsForLater(watched, profile);
                }

                if (watched is null && RefuseFixed(profile, out look) is { } refused)
                {
                    return refused;
                }
            }

            // It throws only before its first write. A Fixed that is on then stays watched.
            FanControlApplyResult result = _hardware.ApplyFanProfile(profile);
            if (watched is not null && !StillHoldsFixed(result))
            {
                _sessionIsOver = true;
            }

            if (profile.IsFixed || result.Succeeded)
            {
                ForgetWhatEnded();
            }

            // A Fixed that failed and could not be taken back may still hold the fans. It is
            // remembered like one that is on, or nothing would hand them back later, but
            // without a speed, because none was confirmed.
            if (profile.IsFixed &&
                (result.Succeeded ||
                 result.Outcome == FanControlApplyOutcome.AutoRestorationFailed))
            {
                _standaloneManualOriginal ??= Convert(result.InitialState);
                _standaloneShutdownAttempted = false;
                _standaloneStopResult = null;
                _currentProfile = "Fan/Fixed";
                _currentTarget = result.Succeeded
                    ? Math.Max(
                        profile.Fan1Rpm!.Value.Value,
                        profile.Fan2Rpm!.Value.Value)
                    : null;
                if (result.Succeeded && watched is not null)
                {
                    watched.ChangeFixedSpeeds(SpeedsOf(profile), HeldState(result));
                }
                else if (result.Succeeded && look is not null)
                {
                    WatchFixed(
                        SpeedsOf(profile),
                        Convert(result.InitialState),
                        HeldState(result),
                        look);
                }
            }
            else if (profile.IsFixed &&
                     result.Outcome == FanControlApplyOutcome.AutoRestored)
            {
                // The laptop has both fans, so an earlier Fixed is over as well. Nothing has to
                // be put back: Fixed does not change the performance mode.
                ForgetStandaloneManual();
            }
            else if (!profile.IsFixed &&
                     (result.Succeeded ||
                      result.Outcome == FanControlApplyOutcome.AutoRestored) &&
                     _standaloneManualOriginal is not null)
            {
                // Both fans were read in Auto, also when the write for the last one reported an
                // error. From here a fault is only a write that goes wrong, or a fan that the
                // restore found in Manual again: then the laptop does not have the fans. After a
                // pause the last answer of the laptop decides instead.
                ThermalMachineState? handedOver = HandedOverState(result);
                ThermalControlOperationResult? restore = null;
                Exception? failure = null;
                string? notRestored = null;
                try
                {
                    restore = _hardware.RestorePerformance(_standaloneManualOriginal);
                    notRestored = restore.Succeeded ? null : restore.Message;
                }
                catch (Exception exception) when (
                    exception is not PerformanceStateException and
                    not OutOfMemoryException and
                    not StackOverflowException and
                    not AccessViolationException)
                {
                    // It throws only before its first write. Later failures come as a result.
                    // A PerformanceStateException is not caught: a reading worked and no longer
                    // shows what was confirmed, perhaps a fan in Manual, so Fixed stays noted.
                    notRestored = exception.Message;
                }
                catch (PerformanceStateException exception) when (
                    ExcuseFor(ThermalTroubleKind.LaptopAnswer) is not null)
                {
                    // After a pause that is an answer like any other.
                    failure = exception;
                }

                bool laptopHasTheFans = LastAnswerIsAuto(handedOver, restore, failure);
                if ((!laptopHasTheFans ||
                     restore is { Succeeded: false, AnyWriteAttempted: true }) &&
                    ExcuseFor(ThermalTroubleKind.LaptopAnswer) is { } excuse)
                {
                    string message = EndFixedWithoutLock(
                        excuse,
                        _standaloneManualOriginal,
                        restore?.FinalState ?? handedOver,
                        laptopHasTheFans,
                        DescribeFixedHandover(handedOver, laptopHasTheFans));
                    return laptopHasTheFans
                        ? result
                        : throw new InvalidOperationException(message);
                }

                bool fanInManualAgain = restore?.FinalState is { } final &&
                    (final.Zone1FanMode != RazerFanMode.Auto ||
                     final.Zone2FanMode != RazerFanMode.Auto);
                if (restore is { Succeeded: false } &&
                    (restore.AnyWriteAttempted || fanInManualAgain))
                {
                    _standaloneShutdownAttempted = true;
                    _standaloneHandoverUnconfirmed = false;
                    _standaloneStopResult = new ThermalSessionResult(
                        ThermalControllerStateKind.EmergencyStopped,
                        false,
                        "Standalone fan profile reached Auto, but performance restoration failed.",
                        _standaloneManualOriginal,
                        restore.FinalState,
                        [],
                        []);
                    Fault($"Standalone fan-profile performance restoration failed: {restore.Message}");
                    throw new InvalidOperationException(_lastFailure);
                }

                if (notRestored is not null)
                {
                    ReportStateNotPutBack(
                        _standaloneManualOriginal,
                        restore?.FinalState ?? handedOver,
                        notRestored);
                }

                ForgetStandaloneManual();
            }

            EndFixedThatAPauseLeftUnwatched(result, wasWatched: watched is not null);
            return result;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>
    /// Ends a Fixed that may hold the fans while nobody watches them, because a pause cut the
    /// profile that was just written. Without a pause it stays noted until somebody asks.
    /// </summary>
    private void EndFixedThatAPauseLeftUnwatched(FanControlApplyResult result, bool wasWatched)
    {
        if (result.Outcome != FanControlApplyOutcome.AutoRestorationFailed ||
            _standaloneManualOriginal is not { } original ||
            WatchedFixed is not null ||
            ExcuseFor(ThermalTroubleKind.LaptopAnswer) is not { } excuse)
        {
            return;
        }

        ThermalMachineState? last = HandedOverState(result);
        _ = EndFixedWithoutLock(
            excuse,
            original,
            last,
            LastAnswerIsAuto(last, restore: null, failure: null),
            result.Verification.Message);
        if (result.RequestedProfile.IsFixed && wasWatched)
        {
            // The user asked for another speed and not for the end.
            NoteThatFixedEnded(FixedProtection.Pause);
        }
    }

    private static FanSpeeds SpeedsOf(FanControlProfile profile) =>
        new(profile.Fan1Rpm!.Value, profile.Fan2Rpm!.Value);

    /// <summary>What the laptop was read in last by a fan profile that worked.</summary>
    private static ThermalMachineState HeldState(FanControlApplyResult result) =>
        Convert(result.FinalState ?? result.InitialState);

    /// <summary>
    /// Whether a Fixed that was watched is still on after another fan profile was written.
    /// </summary>
    /// <remarks>
    /// Yes after a new speed that worked, and after a Firmware that failed while the last answer
    /// of the laptop is both fans in Manual. Once Firmware has read both fans in Auto the answer
    /// is no, whatever becomes of the performance state afterwards.
    /// </remarks>
    private static bool StillHoldsFixed(FanControlApplyResult result) =>
        result.RequestedProfile.IsFixed
            ? result.Succeeded
            : HandedOverState(result)?.IsOwnedManual == true;

    /// <summary>The reading a new Fixed was allowed on. It becomes its first one.</summary>
    /// <param name="Began">When it began, by the clock that cannot jump.</param>
    /// <param name="BeganAtTimeOfDay">The same as a time of day.</param>
    /// <param name="Done">When it was judged.</param>
    /// <param name="DoneAtTimeOfDay">The same as a time of day.</param>
    private sealed record StartLook(
        ThermalOwnershipQualification Found,
        TimeSpan Began,
        DateTimeOffset BeganAtTimeOfDay,
        TimeSpan Done,
        DateTimeOffset DoneAtTimeOfDay)
    {
        /// <summary>The state of the laptop it was judged for, read right after it.</summary>
        internal ThermalMachineState? Judged { get; init; }
    }

    /// <summary>
    /// Refuses a new Fixed that could not be watched or would begin too warm, before anything is
    /// written.
    /// </summary>
    /// <param name="look">The reading it may start on, or null when it is refused.</param>
    /// <returns>The refusal, or null when Fixed may start.</returns>
    private FanControlApplyResult? RefuseFixed(FanControlProfile profile, out StartLook? look)
    {
        look = LookBeforeFixed();

        // After the look, which takes a moment: the mode can change during it.
        FanControlState state = _hardware.GetFanState();
        ThermalMachineState judged = Convert(state);
        string? reason = WhyFixedCannotStart(look?.Found, judged);
        if (reason is null)
        {
            look = look! with { Judged = judged };
            return null;
        }

        look = null;
        return FanControlApplyResult.Refuse(state, profile, $"{reason} Nothing was changed.");
    }

    /// <summary>Asks the sensors once, or says null when they throw.</summary>
    private StartLook? LookBeforeFixed()
    {
        TimeSpan began = _clock.MonotonicNow;
        DateTimeOffset beganAtTimeOfDay = _clock.UtcNow;
        try
        {
            ThermalOwnershipQualification found = _controlTelemetry.QualifyThermalOwnership();
            return new StartLook(
                found,
                began,
                beganAtTimeOfDay,
                _clock.MonotonicNow,
                _clock.UtcNow);
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException and
            not StackOverflowException and
            not AccessViolationException)
        {
            return null;
        }
    }

    /// <summary>A sentence for the person who asked for Fixed, or null when it may start.</summary>
    /// <remarks>
    /// The numbers are those of a start of Dynamic. A look without limits is not forgiven, but the
    /// next one may well find them, so the sentence says nothing about later.
    /// </remarks>
    private string? WhyFixedCannotStart(
        ThermalOwnershipQualification? look,
        ThermalMachineState state)
    {
        const string CannotTell =
            "Fixed was not started, because the temperatures cannot be read reliably right now.";
        if (look is null || !OnlyReadingsFail(look) || !HasSoundTemperatures(look))
        {
            return CannotTell;
        }

        double cpu = look.Sample!.CpuPackageTemperatureCelsius.Value!.Value;
        double gpu = look.Sample.GpuTemperatureCelsius.Value!.Value;
        RazerPerformanceMode? mode = state.ZonesAgree ? state.Zone1PerformanceMode : null;
        double gpuWorksBelow = TelemetryHealthEvaluator.GpuEmergencyTemperatureCelsius;
        if (look.GpuThermalLimits is { } limits)
        {
            gpuWorksBelow = Math.Min(
                gpuWorksBelow,
                StartingGpuLimits(mode, limits).CriticalCoolingCelsius);
        }

        string warm = PerformanceChangeJudge.DescribeWarmChips(
        [
            new WarmChip("CPU", cpu, TelemetryHealthEvaluator.CpuEmergencyTemperatureCelsius),
            new WarmChip("GPU", gpu, gpuWorksBelow)
        ]);
        if (warm.Length > 0)
        {
            return $"Too warm to start Fixed now: {warm}.";
        }

        if (look.GpuThermalLimits is null)
        {
            return "Fixed was not started, because the graphics card did not name its " +
                "temperature limits just now.";
        }

        return look.ThermalOwnershipReady ? null : CannotTell;
    }

    /// <summary>Has the control loop watch a Fixed that was just written.</summary>
    /// <param name="before">What the laptop was read in before its first write.</param>
    /// <param name="held">What the laptop was read in after it.</param>
    private void WatchFixed(
        FanSpeeds speeds,
        ThermalMachineState before,
        ThermalMachineState held,
        StartLook look)
    {
        GpuThermalLimits limits = look.Found.GpuThermalLimits!;
        ForgetLastSession(limits);
        _telemetryAdapter.Forget();
        _lockJudge.Add(
            look.Found.Sample!,
            look.Began,
            look.BeganAtTimeOfDay,
            look.DoneAtTimeOfDay,
            isLook: false);
        _changeJudge.Add(look.Found.Sample!, look.DoneAtTimeOfDay, look.Done);
        _controller = ThermalRuntimeController.HoldFixed(
            _telemetryAdapter,
            _hardware,
            speeds,
            held,
            _standaloneManualOriginal!,
            new ThermalPolicy { GpuLimits = limits },
            new ThermalClockAdapter(_clock),
            OnTroubleFound);
        BeginLoop(before, limits, [look.Judged!, held]);
    }

    /// <summary>
    /// Takes in new speeds while heat holds the fans up. They are written as soon as the laptop is
    /// cooler.
    /// </summary>
    private FanControlApplyResult TakeInSpeedsForLater(
        ThermalRuntimeController watched,
        FanControlProfile profile)
    {
        FanControlState state = _hardware.GetFanState();
        FanSpeeds speeds = SpeedsOf(profile);
        watched.ChangeFixedSpeeds(speeds, held: null);
        _currentTarget = speeds.Higher.Value;
        return FanControlApplyResult.TakeInForLater(
            state,
            profile,
            "The new speed counts as soon as the laptop is cooler.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (_controller is not null || _standaloneManualOriginal is not null)
        {
            await StopForServiceEndAsync().ConfigureAwait(false);
        }

        _hardware.ExchangeCompleted -= OnExchangeCompleted;
        _beat?.Dispose();
        _hostLease?.Dispose();
        _hostLease = null;
        _ownershipGate.Dispose();
        _operationGate.Dispose();
        _disposed = true;
    }

    private async ValueTask<bool> RunScheduledCycleAsync(
        SchedulerCycle cycle,
        CancellationToken cancellationToken)
    {
        await _operationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!HasALoop || _controller is null)
            {
                return false;
            }

            _workBegan = _clock.MonotonicNow;
            _found = null;
            _lockJudge.BeginCycle();
            long cycleStarted = Stopwatch.GetTimestamp();
            ThermalDecision decision = _controller.RunCycle();
            JudgeHeatAgainAfterTheHandover();
            CloseOutsideChangeOnceItIsOver();
            _readingsFailSince = decision.Health.IsHealthy
                ? null
                : _readingsFailSince ?? _workBegan;
            _acquisitionWindow.Record(_telemetryAdapter.LastAcquisitionDuration);
            _cpuAcquisitionWindow.Record(_controlTelemetry.LastCpuAcquisitionDuration);
            _gpuAcquisitionWindow.Record(_controlTelemetry.LastGpuAcquisitionDuration);

            // The actuator's share is whatever the cycle spent that acquisition did not. On a
            // cycle with no write that is the decision alone; on a write cycle it is the eight
            // HID exchanges, which is the number worth watching.
            TimeSpan cycleSoFar = Stopwatch.GetElapsedTime(cycleStarted);
            _actuatorWindow.Record(Positive(cycleSoFar - _telemetryAdapter.LastAcquisitionDuration));
            if (!decision.EmergencyAuto || _found is not { Excuse: not null })
            {
                AddEvent((sequence, timestamp) => new ThermalDecisionEvent(
                    sequence,
                    timestamp,
                    decision.Reason,
                    decision));
            }

            if (_found is { Trouble.Kind: ThermalTroubleKind.FansInAuto } taken)
            {
                return EndWithFansInAuto(
                    Convert(_controller.LastOwnershipObservation!),
                    taken.Excuse);
            }

            if (decision.ShouldWrite)
            {
                // For Fixed the target stays the speed the user chose, also while heat holds the
                // fans up. The protection says what they are raised to.
                _currentTarget = _controller.Fixed is { } inFixed
                    ? inFixed.Chosen.Higher.Value
                    : decision.EffectiveTarget.Value;
                AddEvent((sequence, timestamp) => new FanTargetChangedEvent(
                    sequence,
                    timestamp,
                    decision.Reason,
                    decision.EffectiveTarget.Value));
            }

            if (_found is { Excuse: { } excuse } found)
            {
                EndSessionWithoutLock(
                    excuse,
                    _controller.LaptopHasTheFans,
                    found.Trouble.Reason);
                return false;
            }

            if (_controller.State == ThermalControllerStateKind.EmergencyStopped)
            {
                // A deliberate safety handoff that reached firmware Auto is not a fault: the
                // protection worked. Reporting it as Faulted made a successful handoff look
                // like a broken runtime. Faulted is reserved for a handoff that could not be
                // established.
                bool auto = _controller.FinalState?.IsAuto == true;

                // When the laptop did not answer as it should, the decision only says why a write
                // was due, and not what went wrong with it.
                string reason = _found is { Trouble.Kind: ThermalTroubleKind.LaptopAnswer } failed
                    ? $"{decision.Reason} {failed.Trouble.Reason}"
                    : decision.Reason;
                _emergencyLatched = true;
                _emergencyStatus = reason;
                _emergencyReason = reason;
                lock (_sync)
                {
                    _state = auto ? RuntimeState.EmergencyHandoff : RuntimeState.Faulted;
                    _currentProfile = null;
                    _sessionPerformanceMode = null;
                }

                if (!auto)
                {
                    _lastFailure = reason;
                }

                ForgetFixedAfterItsController();
                AddEvent((sequence, timestamp) => new EmergencyHandoffEvent(
                    sequence,
                    timestamp,
                    reason,
                    auto));
                SaveEmergencyLock();
                return false;
            }

            if (_controller.Fixed is { RaisedTooOften: true })
            {
                EndFixedForHeat(decision.Reason);
                return false;
            }

            if (_clock.MonotonicNow >= _nextWatchdog)
            {
                if (!RunWatchdog(_controller.LastOwnershipObservation))
                {
                    return false;
                }

                // The due point advances in absolute steps, exactly as before. Coalescing
                // changes which read answers the deadline, never when the next one falls due,
                // so a satisfied watchdog cannot push its own schedule forward.
                do
                {
                    _nextWatchdog += _watchdogInterval;
                }
                while (_nextWatchdog <= _clock.MonotonicNow);
            }

            return true;
        }
        finally
        {
            _operationGate.Release();
        }
    }

    /// <summary>
    /// How recent a fan-write observation must be to answer a watchdog deadline.
    /// </summary>
    /// <remarks>
    /// One control period. An observation from this cycle's own write is microseconds old; one
    /// from any earlier cycle is at least a period old and is refused. The bound is therefore
    /// tight enough that only a same-cycle read can satisfy the deadline, while staying stated
    /// in time rather than in cycle bookkeeping that could drift out of step.
    /// </remarks>
    /// <summary>
    /// Health stated in terms of causes, with the recovery tail reported separately.
    /// </summary>
    /// <remarks>
    /// This used to read "Degraded: N deadline overruns" from a single counter that incremented
    /// for both a slow cycle and every late cycle that followed it. One slow cycle could
    /// therefore report as four or five faults, which is how 791 cycles came to show 136
    /// "overruns" from far fewer actual events.
    /// </remarks>
    private static TimeSpan Positive(TimeSpan value) =>
        value > TimeSpan.Zero ? value : TimeSpan.Zero;

    /// <summary>
    /// Health judged on recent behaviour, with the session totals reported alongside it.
    /// </summary>
    /// <remarks>
    /// <para>Health used to be derived from cumulative counts, so a single slow cycle early in
    /// a session left the runtime reading "Degraded" for as long as it ran. That is a true
    /// statement about the session's history and a useless one about its present state — an
    /// operator asking "is it coping now" got an answer about an hour ago.</para>
    /// <para>The verdict now comes from slow cycles inside the rolling window. The lifetime
    /// totals are still printed, because "none recently, 13 in this session" is a more useful
    /// sentence than either half alone.</para>
    /// </remarks>
    /// <summary>
    /// Which build this runtime is, including the source commit where one was stamped.
    /// </summary>
    /// <remarks>
    /// A running service should be able to say what it is. During live diagnosis "the
    /// installed runtime predates commit X" had to be deduced by hashing files against a
    /// publish directory; that is a fact the process can simply report.
    /// </remarks>
    internal static string RuntimeBuildIdentifier { get; } =
        typeof(BladeRuntime).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
        ?? typeof(BladeRuntime).Assembly.GetName().Version?.ToString()
        ?? "unknown";

    private static string DescribeSchedulerHealth(SchedulerMetrics metrics)
    {
        if (metrics.RecentWindowSize == 0)
        {
            return metrics.CompletedCycles == 0
                ? "No session has run."
                : "Healthy";
        }

        string history = metrics.SlowCycleCount == 0
            ? "none this session"
            : $"{metrics.SlowCycleCount} this session, " +
                $"max {metrics.MaximumCycleExecutionDuration.TotalMilliseconds:F0} ms";

        return metrics.RecentSlowCycleCount == 0
            ? $"Healthy: no slow cycles in the last {metrics.RecentWindowSize} ({history})."
            : $"Degraded: {metrics.RecentSlowCycleCount} slow cycles in the last " +
                $"{metrics.RecentWindowSize} ({history}).";
    }

    private TimeSpan WatchdogObservationFreshness => _controlPeriod;

    /// <summary>
    /// Checks that firmware still reports BladeControl owning the fans.
    /// </summary>
    /// <param name="freshObservation">
    /// The zone modes read by a fan write during this cycle, if any. Used instead of a new
    /// read when it is recent enough for this deadline.
    /// </param>
    /// <remarks>
    /// <para>A fan write verifies ownership as its last act, reading exactly the 0x0D82 pair
    /// this check needs. Issuing another one microseconds later costs two more HID exchanges
    /// on the cycle that is already the most expensive.</para>
    /// <para>What is <i>not</i> permitted: inferring ownership from the write having succeeded,
    /// reusing the pre-write observation, or accepting anything whose measured age exceeds
    /// <see cref="WatchdogObservationFreshness"/>. The observation carries the timestamp of its
    /// own second 0x0D82 response, so its age is measured, not assumed. Anything that does not
    /// qualify falls through to a normal read.</para>
    /// <para>The laptop sometimes gives an empty answer. It passes every check and reads as
    /// Balanced and Auto. So an answer that would end the session is asked for once more, and only
    /// the second one counts. A read that fails is not repeated here; the client itself asks again
    /// when an answer belongs to another request. If the second one fails, the fans are handed over,
    /// and what the first one says about a change from outside still counts.</para>
    /// </remarks>
    private bool RunWatchdog(RazerOwnershipObservation? freshObservation)
    {
        RuntimeRazerModeState mode;
        RuntimeRazerModeState? doubted = null;
        try
        {
            if (freshObservation is { } observed &&
                observed.Age <= WatchdogObservationFreshness)
            {
                mode = Convert(observed);
                _watchdogCoalescedCount++;
            }
            else
            {
                mode = _hardware.ReadModeState();
                if (!mode.IsOwnedManual)
                {
                    doubted = mode;
                    mode = _hardware.ReadModeState();
                }
            }

            _lastWatchdog = mode;
            _lastWatchdogAt = _clock.UtcNow;
            AddEvent((sequence, timestamp) => new RazerWatchdogCheckEvent(
                sequence,
                timestamp,
                doubted is null ? mode.ToString() : $"{mode} (asked again after: {doubted})",
                mode));
        }
        catch (Exception exception)
        {
            return EmergencyHandoff(
                ThermalTroubleKind.LaptopAnswer,
                $"Razer watchdog read failed: {exception.Message}" +
                    (doubted is null
                        ? string.Empty
                        : $" It was the second question. The answer before it was: {doubted}."),
                comesFromOutsideChange: doubted is not null &&
                    ShowsAnOutsideChange(ModesOf(doubted)));
        }

        // Ownership is the fan mode. The watchdog used to accept only Balanced + Manual, so a
        // session legitimately running in Silent would have read as ownership lost on its very
        // first watchdog tick.
        if (mode.IsOwnedManual)
        {
            // Owned, but possibly no longer in the mode the limits were derived for: 87/89/92
            // in Balanced, 75/77/80 in Silent and in Custom with the GPU on Low. A mode change
            // from outside leaves the fan mode untouched, so ownership looks intact while the
            // ladder carries on with limits that no longer describe the machine.
            //
            // One direction of that is dangerous rather than merely wrong. Balanced to Silent
            // drops the real target from 87 to 75 while the ladder still holds 87-based
            // thresholds, so every rung fires about twelve degrees late. Firmware slowdown and
            // shutdown still stand, but the entire point of the ladder is to act before them.
            //
            // The limits are therefore discovered again and the session carries on with them.
            // That belongs here, on a change or its confirmation, and not on the 500 ms path.
            if (_performanceStateUncertain ||
                (_sessionPerformanceMode is { } known && mode.Zone1PerformanceMode != known))
            {
                return OnPerformanceChangeObserved(mode);
            }

            if (_unconfirmedGpuLimits is not null)
            {
                return _clock.MonotonicNow - _unconfirmedGpuLimitsAt <
                    GpuLimitConfirmationInterval ||
                    ConfirmGpuLimits();
            }

            // Inside Custom the limits follow the GPU level, which this check does not read. The
            // driver names other limits soon after a change, and asking it costs no exchange with
            // the laptop.
            if (mode.Zone1PerformanceMode == RazerPerformanceMode.Custom)
            {
                AskForGpuLimits();
            }

            return true;
        }

        return mode.IsKnownAuto
            ? EndWithFansInAuto(
                mode,
                ExcuseFor(
                    ThermalTroubleKind.FansInAuto,
                    comesFromOutsideChange: ShowsAnOutsideChange(ModesOf(mode))))
            : EmergencyHandoff(
                ThermalTroubleKind.LaptopAnswer,
                $"Razer watchdog found mismatched or unsafe state: {mode}.",
                comesFromOutsideChange: ShowsAnOutsideChange(ModesOf(mode)));
    }

    private static RazerPerformanceReading ModesOf(RuntimeRazerModeState mode) =>
        new(mode.Zone1PerformanceMode, mode.Zone2PerformanceMode);

    private static RazerPerformanceReading ReadingOf(ThermalMachineState state) => new(
        state.Zone1PerformanceMode,
        state.Zone2PerformanceMode,
        state.CpuLevel,
        state.GpuLevel);

    /// <summary>
    /// Ends the session because both fans were read in Auto, so something else has them.
    /// </summary>
    /// <remarks>
    /// Whether the regular check or a fan write finds it, nothing is written: they are not this
    /// runtime's any more. After a pause that is no fault, because the laptop may have taken them
    /// while it slept. Nor is it one when the same read shows another mode, because whatever
    /// changed that took the fans too. Otherwise it is a fault until the service starts anew, and
    /// nothing is saved beyond that.
    /// </remarks>
    private bool EndWithFansInAuto(RuntimeRazerModeState mode, LockExcuse? excuse)
    {
        string message = $"External ownership change detected: {mode}.";
        _controller!.AbandonAfterOwnershipLoss(message);
        _lastWatchdog = mode;
        _lastWatchdogAt = _clock.UtcNow;
        if (excuse is not null)
        {
            return EndSessionWithoutLock(
                excuse,
                laptopHasTheFans: true,
                message,
                found: mode.Zone1PerformanceMode);
        }

        _emergencyLatched = true;
        _lastFailure = message;
        lock (_sync)
        {
            _state = RuntimeState.Faulted;
            _currentProfile = null;
            _sessionPerformanceMode = null;
        }

        ForgetFixedAfterItsController();
        AddEvent((sequence, timestamp) => new OwnershipLostEvent(
            sequence,
            timestamp,
            message));
        return false;
    }

    /// <summary>
    /// The controller of a Fixed that is on and watched, otherwise null.
    /// </summary>
    /// <remarks>
    /// Null as well for a Fixed that only may be on: after a write or a handover that the laptop
    /// did not confirm, and in every fault. Nobody looks at the temperatures then, and nothing is
    /// written until somebody asks, except for a short time after a pause: see
    /// <see cref="HandOverByItselfAsync"/>.
    /// </remarks>
    private ThermalRuntimeController? WatchedFixed =>
        State == RuntimeState.Stopped &&
        !_sessionIsOver &&
        _standaloneManualOriginal is not null &&
        _controller is
        {
            Fixed: not null,
            State: ThermalControllerStateKind.Manual
        } controller
            ? controller
            : null;

    /// <summary>
    /// True while there are cycles to run: for Dynamic, or for a Fixed that is watched. The state
    /// of the runtime names only the first of them Running.
    /// </summary>
    internal bool HasALoop => State == RuntimeState.Running || WatchedFixed is not null;

    /// <summary>True while a session holds the fans, as distinct from a finished one.</summary>
    private bool SessionHoldsFans =>
        HasALoop && _controller?.State == ThermalControllerStateKind.Manual;

    /// <summary>
    /// Has the next control cycle read the machine, after a change whose outcome is unknown.
    /// </summary>
    /// <param name="writtenHere">
    /// Whether the change has written something, or may have. Until the state was read, nothing
    /// counts as a change from outside then. One that wrote nothing leaves that as it was.
    /// </param>
    private void ExaminePerformanceStateOnNextCycle(bool writtenHere)
    {
        if (!SessionHoldsFans)
        {
            return;
        }

        _performanceStateUncertain = true;
        _uncertainAfterOwnChange |= writtenHere;
        _nextWatchdog = _clock.MonotonicNow;
    }

    /// <summary>
    /// Takes in a performance state that was asked for through this runtime and read back.
    /// </summary>
    /// <param name="applied">The state the laptop is in.</param>
    /// <param name="writtenHere">
    /// False when the laptop was in that state already, because something else had set it.
    /// </param>
    /// <remarks>
    /// Acted on here rather than left to the watchdog for two reasons. The watchdog may be five
    /// seconds away, and it compares only the mode. Inside Custom it sees a change of the levels
    /// only by other GPU limits, and most changes of the levels do not move those.
    /// </remarks>
    private void OnPerformanceApplied(ThermalMachineState applied, bool writtenHere)
    {
        if (_standaloneManualOriginal is not null)
        {
            // A Fixed profile restores performance when it ends, so it has the same promise to
            // update. The verified write came from a profile, so it can be written again.
            _standaloneManualOriginal = applied;
        }

        if (writtenHere)
        {
            _outsideChangeIsOpen = false;
        }

        if (!SessionHoldsFans || SessionKnows(applied))
        {
            return;
        }

        if (!writtenHere &&
            !_uncertainAfterOwnChange &&
            (applied.Zone1PerformanceMode != _sessionPerformanceMode ||
             HasOtherLevels(applied.Zone1PerformanceMode, applied.CpuLevel, applied.GpuLevel)))
        {
            _outsideChangeIsOpen = true;
        }

        _ = AdoptPerformanceState(
            applied.Zone1PerformanceMode,
            applied,
            fromOutside: false,
            limitsCountAtOnce: writtenHere && HasTheHighestGpuLimits(applied));
    }

    /// <summary>
    /// Whether the GPU limits of this state are the highest of any: Balanced, and Custom with the
    /// GPU on Medium or High. All twelve pairs of Custom levels were measured.
    /// </summary>
    private static bool HasTheHighestGpuLimits(ThermalMachineState state) =>
        state.ZonesAgree &&
        (state.Zone1PerformanceMode == RazerPerformanceMode.Balanced ||
         (state.Zone1PerformanceMode == RazerPerformanceMode.Custom &&
          (state.GpuLevel == RazerGpuPerformanceLevel.Medium ||
           state.GpuLevel == RazerGpuPerformanceLevel.High)));

    /// <summary>Whether the running session has taken in exactly this performance state.</summary>
    /// <remarks>
    /// Not while levels are on that it could not take in: its limits may then be those of another
    /// level than the one it remembers.
    /// </remarks>
    private bool SessionKnows(ThermalMachineState state) =>
        !_levelsNotTakenIn &&
        state.Zone1PerformanceMode == _sessionPerformanceMode &&
        state.RestorationFingerprint == _controller!.OriginalState?.RestorationFingerprint;

    /// <summary>Has a stop put back this state from now on, unless it cannot be written.</summary>
    private bool TryTakeInState(ThermalMachineState state, out string? rejection)
    {
        bool taken = _controller!.TryAdoptRestorationState(state, out rejection);
        _levelsNotTakenIn = !taken;
        if (taken)
        {
            _sessionLevels = (state.CpuLevel, state.GpuLevel);
        }

        if (taken && _standaloneManualOriginal is not null)
        {
            // Stop and Firmware of a watched Fixed do not go through its controller.
            _standaloneManualOriginal = _controller.OriginalState;
        }

        return taken;
    }

    /// <summary>
    /// Takes in a performance change that something else made, or one of ours whose outcome is
    /// not known.
    /// </summary>
    /// <remarks>
    /// The watchdog's own read carries the mode but not the CPU and GPU levels, which a stop
    /// must also put back, so the full state is read once. If the two reads disagree about the
    /// mode, the machine is still moving: the limits are re-derived anyway, and the next
    /// watchdog looks again before anything is promised.
    /// </remarks>
    private bool OnPerformanceChangeObserved(RuntimeRazerModeState observed)
    {
        // Before anything that can end the session because of it.
        bool isAnotherMode = ShowsAnOutsideChange(ModesOf(observed));
        bool fromOutside = !_uncertainAfterOwnChange &&
            (isAnotherMode || !_uncertainAfterAnUnansweredPress);
        _outsideChangeIsOpen |= isAnotherMode;

        ThermalMachineState state;
        try
        {
            state = _hardware.CaptureState();
        }
        catch (Exception exception)
        {
            return EmergencyHandoff(
                ThermalTroubleKind.LaptopAnswer,
                $"Performance state could not be read after a change: {exception.Message}",
                comesFromOutsideChange: _outsideChangeIsOpen);
        }

        bool settled = state.ZonesAgree &&
            state.Zone1PerformanceMode == observed.Zone1PerformanceMode;
        if (settled && ShowsAnOutsideChange(ReadingOf(state)))
        {
            // Here only a level can be new.
            _outsideChangeIsOpen = true;
        }

        _performanceStateUncertain = !settled;
        _uncertainAfterOwnChange &= !settled;
        _uncertainAfterAnUnansweredPress &= !settled;
        return AdoptPerformanceState(
            observed.Zone1PerformanceMode,
            settled ? state : null,
            fromOutside,
            limitsCountAtOnce: false);
    }

    /// <summary>
    /// Re-derives GPU thermal limits after a performance change, and carries on with them.
    /// </summary>
    /// <param name="current">The performance mode now in force.</param>
    /// <param name="state">
    /// The full state to restore on stop from now on, or null when it is not established.
    /// </param>
    /// <param name="fromOutside">
    /// Whether something else made the change, and not a request to this runtime.
    /// </param>
    /// <param name="limitsCountAtOnce">
    /// Whether the limits that are reported now replace the old ones without waiting to be
    /// confirmed. If they are not the highest ones, those do so too, provided that the next answer
    /// with limits names them. Only for a state that was written here, read back, and has the
    /// highest limits.
    /// </param>
    /// <remarks>
    /// <para>This used to hand off to firmware and latch an emergency. That was wrong twice
    /// over. Nothing had overheated — the user had deliberately changed a power setting — so
    /// calling it an emergency described a safe, intentional act as a thermal event. And the
    /// handoff restored the captured performance state on the way out, silently undoing the very
    /// change that triggered it. The state to restore therefore moves with the change, and it
    /// moves first, so that even a handoff below leaves the machine in the mode that was
    /// chosen.</para>
    /// <para>The limits are what went stale, not the session. Until the new ones are confirmed
    /// the ladder uses the stricter of old and new at every rung, because either set may be the
    /// one the driver is enforcing. Ladder counters and hysteresis are preserved: a GPU sitting
    /// at its slowdown limit a moment ago is still there under a different ceiling.</para>
    /// <para>Not after a change written here to a state with the highest limits there are. What
    /// the driver may still report from another state is lower or the same, so the report can be
    /// too strict there but never too high, as at a start in Balanced. Such a change gives the GPU
    /// more power. Holding the low limits would end the session at 77 C, which is ordinary in the
    /// new state. The second look still comes, and can still tighten. If this look does not name the
    /// highest limits, the next one that names them is enough: the change itself, written and read
    /// back, is the other half of the proof. Asking for two would hold the low limits for about
    /// twenty seconds, over one bad answer.</para>
    /// <para>A look that finds no limits is repeated, see <see cref="JudgeLook"/>. Nothing has been
    /// reported for the new state yet, so the limits in force may be too high for it, and the lowest
    /// known ones count. They act early, never late. That includes a level with the highest limits
    /// that was written here: its limits count if the next answer with limits names them, and not
    /// before. Only a slip in Balanced leaves the limits in force as they are, if the full state
    /// agrees that it is Balanced. None are higher than its own, so whatever is in force is right
    /// or too strict, and the lowest would end the session of a GPU at 78 C.</para>
    /// <para>It still fails closed. If the new mode does not qualify — an anchor nobody has
    /// validated, telemetry gone — there are no thresholds to run against and the fans go back to
    /// firmware, which is the one case that genuinely warrants a handoff.</para>
    /// <para>After a change that was asked for here, one temperature that is too high to start
    /// with, or missing, is not such a case. The change was let through on good readings, a
    /// processor can jump to 90 C for a moment on an idle desktop, and the ladder answers heat
    /// that lasts. Ending the session over a single reading would lock fan control right after a
    /// press that was allowed.</para>
    /// </remarks>
    private bool AdoptPerformanceState(
        RazerPerformanceMode current,
        ThermalMachineState? state,
        bool fromOutside,
        bool limitsCountAtOnce)
    {
        string change = _sessionPerformanceMode is { } previous && previous != current
            ? $"Performance mode changed from {previous} to {current}"
            : $"Performance state changed within {current}";
        _sessionPerformanceMode = current;

        string restoration = "Stopping will restore the state from before the change until the " +
            "new one is established.";
        if (state is not null)
        {
            restoration = TryTakeInState(state, out string? rejection)
                ? $"Stopping will keep {current}."
                : $"Stopping will restore the state from before the change: {rejection}.";
        }

        if (!TryDiscoverGpuLimits(change, out ThermalOwnershipQualification? look))
        {
            return false;
        }

        _lastChangeCameFromOutside = fromOutside;
        LimitsLook found = JudgeLook(look, heatCounts: fromOutside);
        if (LowestKnownGpuLimits is { } lowest)
        {
            // A part without known limits ends the session below.
            if (found == LimitsLook.MissedTheGpuTemperature)
            {
                TightenGpuLimits(lowest);
                if (limitsCountAtOnce)
                {
                    AwaitTheHighestGpuLimits();
                }

                AddMissedGpuTemperatureEvent($"{change}. {restoration}");
                return true;
            }

            if (found == LimitsLook.Slipped)
            {
                bool isBalanced = current == RazerPerformanceMode.Balanced && state is not null;
                TightenGpuLimits(isBalanced ? _sessionGpuLimits! : lowest);
                if (limitsCountAtOnce)
                {
                    AwaitTheHighestGpuLimits();
                }

                AddGpuLimitSlipEvent(look, $"{change}. ", $" {restoration}");
                return true;
            }
        }

        if (look.GpuThermalLimits is not { } discovered ||
            !(look.ThermalOwnershipReady || (!fromOutside && OnlyReadingsFail(look))))
        {
            return EmergencyHandoff(
                IsOnlyTooOld(look) ? ThermalTroubleKind.OldReading : ThermalTroubleKind.Reading,
                $"{change}, and the new state does not qualify for thermal ownership: " +
                string.Join(" ", look.Reasons),
                comesFromOutsideChange: _outsideChangeIsOpen && OnlyReadingsFail(look),
                isOnlyHeat: look.GpuThermalLimits is not null &&
                    OnlyReadingsFail(look) &&
                    HasSoundTemperatures(look));
        }

        if (limitsCountAtOnce)
        {
            HoldGpuLimitsUntilConfirmed(discovered, discovered);
            AwaitTheHighestGpuLimits();
        }
        else
        {
            TightenGpuLimits(discovered);
        }

        AddEvent((sequence, timestamp) => new RecoveryResultEvent(
            sequence,
            timestamp,
            $"{change}. GPU thermal limits reported for it: {discovered.Describe()}. " +
            $"In force until confirmed: {_sessionGpuLimits!.Describe()}. " +
            $"The session continues. {restoration}",
            true));
        return true;
    }

    /// <summary>
    /// Asks for the limits a second time, and only then lets the ladder relax to them.
    /// </summary>
    /// <remarks>
    /// After a change that was written here to a state with the highest limits, it can be the first
    /// time that the driver names them, and they count then: see
    /// <see cref="AwaitTheHighestGpuLimits"/>.
    /// A discovery that finds no limits, and is not forgiven, hands off. One that finds limits
    /// while the machine is too hot to <i>start</i> a session does not, and it counts: the running
    /// ladder is already answering that heat, and it says nothing against the limits. Without two
    /// sound temperatures nothing relaxes, and confirmation waits for the next look. If the
    /// ladder already uses the limits that were found, there is nothing to wait for. One that
    /// finds none, but is forgiven by <see cref="JudgeLook"/>, changes nothing: the limits in
    /// force stay, which are no higher than those reported, and the report still waits for one
    /// that agrees. The lowest known limits would be wrong here. In Balanced they would end the
    /// session at an ordinary 77 C, over one failed look. Only in Silent they are the only right
    /// ones, so a slip puts them in force there. One that finds other limits than those it waits
    /// for is over in Custom, and <see cref="TakeInGpuLimits"/> goes on from there: the level may
    /// have been changed since, and the mode does not show that.
    /// </remarks>
    private bool ConfirmGpuLimits()
    {
        const string Confirmation = "GPU thermal limits were being confirmed";
        if (!TryDiscoverGpuLimits(Confirmation, out ThermalOwnershipQualification? look))
        {
            return false;
        }

        LimitsLook found = JudgeLook(look, heatCounts: false);
        if (found == LimitsLook.MissedTheGpuTemperature)
        {
            _unconfirmedGpuLimitsAt = _clock.MonotonicNow;
            AddMissedGpuTemperatureEvent($"{Confirmation}.");
            return true;
        }

        if (found == LimitsLook.Slipped)
        {
            // Nothing was reported, so the wait since the last report goes on. It is already long
            // enough, which makes the very next check ask again.
            if (_sessionPerformanceMode == RazerPerformanceMode.Silent)
            {
                TimeSpan reportedAt = _unconfirmedGpuLimitsAt;
                TightenGpuLimits(LowestKnownGpuLimits!);
                _unconfirmedGpuLimitsAt = reportedAt;
            }

            AddGpuLimitSlipEvent(look);
            return true;
        }

        if (look.GpuThermalLimits is not { } discovered)
        {
            return EmergencyHandoff(
                ThermalTroubleKind.Reading,
                $"{Confirmation} and are no longer available: {string.Join(" ", look.Reasons)}",
                comesFromOutsideChange: _outsideChangeIsOpen && OnlyReadingsFail(look));
        }

        if (discovered != _unconfirmedGpuLimits &&
            _sessionPerformanceMode == RazerPerformanceMode.Custom)
        {
            // Another level since the first look, or a driver that was late. Either way it is what
            // the regular check would find from now on, so it goes the same way.
            bool nothingIsOther =
                _awaitedLimitsNotNamedYet && discovered == _sessionGpuLimits;
            _namedGpuLimits = _unconfirmedGpuLimits;
            _unconfirmedGpuLimits = null;
            TakeInGpuLimits(discovered, askedAt: _clock.MonotonicNow, nothingIsOther);
            return true;
        }

        bool mayAdopt = (OnlyReadingsFail(look) && HasSoundTemperatures(look)) ||
            discovered == _sessionGpuLimits;
        if (!mayAdopt || discovered != _unconfirmedGpuLimits)
        {
            TightenGpuLimits(discovered);
            return true;
        }

        _unconfirmedGpuLimits = null;
        _sessionGpuLimits = discovered;
        _controller!.AdoptGpuThermalLimits(discovered);
        AddEvent((sequence, timestamp) => new RecoveryResultEvent(
            sequence,
            timestamp,
            $"GPU thermal limits confirmed for {_sessionPerformanceMode}: {discovered.Describe()}.",
            true));
        return true;
    }

    /// <summary>
    /// Asks the driver for its limits, to notice a level that something else has set in Custom.
    /// </summary>
    /// <remarks>
    /// Never ends the session. An error that got out of here would, and would lock the fans, so
    /// it counts as no answer.
    /// </remarks>
    private void AskForGpuLimits()
    {
        TimeSpan askedAt = _clock.MonotonicNow;
        GpuThermalLimits? named;
        try
        {
            named = _controlTelemetry.ReadGpuThermalLimits();
        }
        catch (Exception)
        {
            named = null;
        }

        TakeInGpuLimits(named, askedAt);
    }

    /// <summary>
    /// Follows the limits the driver names in Custom, in two steps, and finds out which levels
    /// are on.
    /// </summary>
    /// <param name="named">What the driver names now, or null when it did not answer.</param>
    /// <param name="askedAt">When it was asked.</param>
    /// <param name="higherOnesAwaited">
    /// Whether these are in force already and the service was waiting for higher ones that the
    /// driver has not named since the change. Only for what the event list says.
    /// </param>
    /// <remarks>
    /// <para>The answer is compared with what the driver named last, and not with the limits in
    /// force. So a level that is changed there and back is noticed both times.</para>
    /// <para>The first time, only the point for full fans moves, and only down. A GPU at 80 C is
    /// within its limits on High. If the two points that end the session moved as well, the next
    /// reading would lock the fans, although the GPU was just told to use less power, or although
    /// the driver was wrong once. The second time in a row all three move. Higher ones wait for
    /// <see cref="GpuLimitConfirmationInterval"/>, as after any other change.</para>
    /// <para>The levels are read because a stop or an emergency would otherwise put the old ones
    /// back, and with them the higher power of the GPU.</para>
    /// </remarks>
    private void TakeInGpuLimits(
        GpuThermalLimits? named,
        TimeSpan askedAt,
        bool higherOnesAwaited = false)
    {
        GpuThermalLimits inForce = _sessionGpuLimits!;
        string? step = null;
        if (named is null)
        {
            if (!_driverNamedNoLimits)
            {
                step = "The driver named no GPU thermal limits. It is asked again every few " +
                    "seconds.";
            }
        }
        else if (named != (_namedGpuLimits ?? inForce))
        {
            _namedGpuLimitsAt = _clock.MonotonicNow;
            _levelsToBeRead = true;
            UseNamedGpuLimits(named, WithFullFansNoLaterThan(inForce, named));
            step = higherOnesAwaited
                ? "The driver does not name the higher GPU thermal limits yet. It names: " +
                    $"{named.Describe()}."
                : $"The driver names other GPU thermal limits in Custom: {named.Describe()}.";
            if (_namedGpuLimits is not null)
            {
                step += $" The temperatures at which {SessionName} ends stay until it names them " +
                    "again.";
            }
        }
        else if (_namedGpuLimits is not null)
        {
            bool mayLoosen = askedAt - _namedGpuLimitsAt >= GpuLimitConfirmationInterval;
            UseNamedGpuLimits(
                named,
                mayLoosen ? named : GpuThermalLimits.Stricter(inForce, named));
            if (_sessionGpuLimits != inForce)
            {
                step = "The driver named the same GPU thermal limits again.";
            }
        }

        _driverNamedNoLimits = named is null;
        bool levelsRead = false;
        string? levels = null;
        if (_levelsToBeRead)
        {
            levels = ReadLevelsAfterAChange();
            levelsRead = !_levelsToBeRead;
            _levelsNotTakenIn |= _levelsToBeRead;
        }

        // Without a step there is something to tell only when the levels are known at last.
        if (step is not null || levelsRead)
        {
            string message = string.Join(
                " ",
                new[]
                {
                    step,
                    $"In force: {_sessionGpuLimits!.Describe()}.",
                    "The session continues.",
                    levels
                }.Where(part => part is not null));
            AddEvent((sequence, timestamp) => new RecoveryResultEvent(
                sequence,
                timestamp,
                message,
                true));
        }
    }

    /// <summary>
    /// Has the ladder use one set, and remembers what the driver named unless that is the same.
    /// </summary>
    private void UseNamedGpuLimits(GpuThermalLimits named, GpuThermalLimits inForce)
    {
        _namedGpuLimits = named == inForce ? null : named;
        _sessionGpuLimits = inForce;
        _controller!.AdoptGpuThermalLimits(inForce);
    }

    /// <summary>
    /// The limits in force, with full fans from where the named ones want them if that is lower.
    /// </summary>
    private static GpuThermalLimits WithFullFansNoLaterThan(
        GpuThermalLimits inForce,
        GpuThermalLimits named) =>
        named.MaxOperatingCelsius < inForce.MaxOperatingCelsius &&
        GpuThermalLimits.TryCreate(
            named.MaxOperatingCelsius,
            inForce.HardwareSlowdownCelsius,
            inForce.HardwareShutdownCelsius,
            named.Source,
            out GpuThermalLimits? between,
            out _)
            ? between!
            : inForce;

    /// <summary>
    /// Reads which levels are on after other limits have shown a change, so that a stop leaves
    /// them.
    /// </summary>
    /// <returns>What a stop will do now, for the event list.</returns>
    /// <remarks>
    /// Never ends the session, for the reason given at <see cref="AskForGpuLimits"/>. Until a read
    /// works <see cref="_levelsToBeRead"/> stays set, and each regular check tries again. Levels
    /// that were read but cannot be written back are not asked for again.
    /// </remarks>
    private string ReadLevelsAfterAChange()
    {
        const string NotKnown = "Which levels are on is not known yet. Until it is, stopping will " +
            "restore the ones from before the change.";
        TimeSpan began = _clock.MonotonicNow;
        try
        {
            ThermalMachineState state = _hardware.CaptureState();
            TimeSpan now = _clock.MonotonicNow;

            // A pause of the laptop inside the read: its first answers may be from before it.
            bool isCut = now - began > StandstillWatch.LongestGap &&
                _standstills.Find(began, now) is not null;
            if (isCut ||
                !state.ZonesAgree ||
                state.Zone1PerformanceMode != RazerPerformanceMode.Custom)
            {
                return NotKnown;
            }

            // Levels that were asked for here have been taken in already, also when the driver is
            // late with their limits. So others are a change from outside.
            if (!_uncertainAfterOwnChange &&
                HasOtherLevels(state.Zone1PerformanceMode, state.CpuLevel, state.GpuLevel))
            {
                _outsideChangeIsOpen = true;
            }

            string levels = TryTakeInState(state, out string? rejection)
                ? $"Stopping will keep the CPU level {state.CpuLevel} and the GPU level " +
                    $"{state.GpuLevel}."
                : $"Stopping will restore the levels from before the change: {rejection}.";
            _levelsToBeRead = false;
            return levels;
        }
        catch (Exception exception)
        {
            return $"{NotKnown} {exception.Message}";
        }
    }

    /// <summary>What a look at the GPU limits means for the running session.</summary>
    private enum LimitsLook
    {
        /// <summary>It found limits.</summary>
        Found,

        /// <summary>No limits, because the GPU temperature was missing. The session goes on.</summary>
        MissedTheGpuTemperature,

        /// <summary>Good temperatures, but no limits. The session goes on.</summary>
        Slipped,

        /// <summary>No limits, and the session cannot go on without them.</summary>
        Ends
    }

    /// <summary>
    /// The one place that says what a look without limits means. Counts such looks in a row.
    /// </summary>
    /// <param name="heatCounts">
    /// Whether a temperature that is too high to start with ends the session, as it does after a
    /// change that something else made.
    /// </param>
    /// <remarks>
    /// <para>A slip: the limits are worked out from two driver readings that can be a degree apart.
    /// Such an answer is never used, but it says nothing against the laptop either, so the session
    /// goes on under limits it already trusts and asks again.</para>
    /// <para>A missing GPU temperature: the driver is asked for it twice, once for the reading of
    /// the look, and again, up to three times, to find the limits. Here both failed. The control
    /// loop puts up with a single missing reading as well. This is forgiven once in a row, and not
    /// after a change that something else made: a second one leaves nothing to go by.</para>
    /// <para>The third look in a row without limits ends the session, whichever of the two each of
    /// them was, if the first of them began at least <see cref="GpuLimitConfirmationInterval"/>
    /// before. With regular looks that is always so. Several quick changes can ask more often than
    /// that during one slip, and such a look is forgiven like the second one. The next look is then
    /// judged in the same way. Only limits that are found start the count anew. A part without known
    /// limits, a CPU temperature that is missing with a slip and an unsafe driver end it at
    /// once.</para>
    /// </remarks>
    private LimitsLook JudgeLook(ThermalOwnershipQualification look, bool heatCounts)
    {
        if (look.GpuThermalLimits is not null)
        {
            _looksWithoutLimits = 0;
            _aLookMissedTheGpuTemperature = false;
            return LimitsLook.Found;
        }

        // Judged at the time of the reading, so that a slow driver does not make it look missing.
        bool missing = look.Sample is { } sample &&
            !TelemetryHealthEvaluator.EvaluateGpuTemperatureIntegrity(
                sample.GpuTemperatureCelsius,
                sample.Timestamp).IsHealthy;
        bool forgiven = missing
            ? !_aLookMissedTheGpuTemperature && !_lastChangeCameFromOutside
            : LowestKnownGpuLimits is not null &&
                HasSoundTemperatures(look) &&
                (!heatCounts ||
                 (look.CpuPackageTemperatureHealthy && look.GpuTemperatureHealthy));
        bool tooMany = _looksWithoutLimits >= LooksWithoutLimitsAllowed &&
            _workBegan - _looksFailSince >= GpuLimitConfirmationInterval;
        if (!forgiven || !OnlyReadingsFail(look) || tooMany)
        {
            return LimitsLook.Ends;
        }

        if (_looksWithoutLimits == 0)
        {
            _looksFailSince = _workBegan;
        }

        _looksWithoutLimits++;
        _aLookMissedTheGpuTemperature |= missing;
        return missing ? LimitsLook.MissedTheGpuTemperature : LimitsLook.Slipped;
    }

    /// <summary>
    /// True when both temperatures are present, plausible, fresh and from the right source,
    /// however hot.
    /// </summary>
    /// <remarks>
    /// The control loop judges its own readings the same way. It answers heat by itself.
    /// </remarks>
    private bool HasSoundTemperatures(ThermalOwnershipQualification look) =>
        look.Sample is { } sample &&
        sample.CpuPackageTemperatureCelsius.Source == TelemetrySources.CpuPackageTemperature &&
        sample.GpuTemperatureCelsius.Source == TelemetrySources.GpuTemperature &&
        TelemetryHealthEvaluator.EvaluateCpuTemperatureIntegrity(
            sample.CpuPackageTemperatureCelsius,
            _clock.UtcNow).IsHealthy &&
        TelemetryHealthEvaluator.EvaluateGpuTemperatureIntegrity(
            sample.GpuTemperatureCelsius,
            _clock.UtcNow).IsHealthy;

    /// <param name="before">What the look was for, or empty at a confirmation.</param>
    /// <param name="after">What a stop will do now, or empty at a confirmation.</param>
    private void AddGpuLimitSlipEvent(
        ThermalOwnershipQualification look,
        string before = "",
        string after = "")
    {
        string which = _looksWithoutLimits <= LooksWithoutLimitsAllowed
            ? $" (attempt {_looksWithoutLimits} of {LooksWithoutLimitsAllowed + 1})."
            : ". The last looks at them came within five seconds, so the next regular one decides.";

        // The reason is worded for a refused start. Here the session has written to the laptop.
        string reason = WithoutNothingWasSent(look.GpuThermalLimitDiagnostic);
        AddEvent((sequence, timestamp) => new RecoveryResultEvent(
            sequence,
            timestamp,
            $"{before}GPU thermal limits could not be established{which} In force until they are: " +
            $"{_sessionGpuLimits!.Describe()}. The session continues and asks again.{after} " +
            $"Reason: {reason}",
            true));
    }

    private static string WithoutNothingWasSent(string reason) => reason
        .Replace(" No SET was sent.", string.Empty, StringComparison.Ordinal)
        .Replace(" No SET command was sent.", string.Empty, StringComparison.Ordinal);

    private void AddMissedGpuTemperatureEvent(string context) =>
        AddEvent((sequence, timestamp) => new RecoveryResultEvent(
            sequence,
            timestamp,
            $"{context} The GPU temperature could not be read, so its thermal limits are not " +
            $"known. In force until they are: {_sessionGpuLimits!.Describe()}. " +
            "The session continues.",
            true));

    /// <summary>
    /// Whether nothing but temperatures, and the limits that rest on one, can keep this look from
    /// qualifying.
    /// </summary>
    private static bool OnlyReadingsFail(ThermalOwnershipQualification look) =>
        look.CpuProviderProvenanceSafe &&
        look.GpuSelectionDeterministic &&
        look.RazerHidAvailable;

    /// <summary>Whether this look would have qualified if it had been judged when it was read.</summary>
    private bool IsOnlyTooOld(ThermalOwnershipQualification look) =>
        look.Sample is { } sample &&
        ThermalOwnershipQualifier.Evaluate(
            sample.Timestamp,
            look.CpuProviderProvenanceSafe,
            _controlTelemetry.Capabilities,
            sample).ThermalOwnershipReady;

    /// <summary>Runs a full qualification, whose reading counts like one of the loop.</summary>
    /// <returns>False when the attempt threw and the fans have been handed back.</returns>
    private bool TryDiscoverGpuLimits(
        string context,
        [NotNullWhen(true)] out ThermalOwnershipQualification? look)
    {
        try
        {
            TimeSpan began = _clock.MonotonicNow;
            DateTimeOffset beganAtTimeOfDay = _clock.UtcNow;
            look = _controlTelemetry.QualifyThermalOwnership();
            if (look.Sample is { } sample)
            {
                _lockJudge.Add(sample, began, beganAtTimeOfDay, _clock.UtcNow, isLook: true);
                _changeJudge.Add(sample, _clock.UtcNow, _clock.MonotonicNow);
            }

            return true;
        }
        catch (Exception exception)
        {
            look = null;
            _ = EmergencyHandoff(
                ThermalTroubleKind.Reading,
                $"{context}, and discovery failed: {exception.Message}");
            return false;
        }
    }

    /// <summary>
    /// The lowest limits this part is known to run under in any mode, or null when nobody has
    /// looked.
    /// </summary>
    private GpuThermalLimits? LowestKnownGpuLimits => ValidatedGpuThermalSignatures.StrictestFor(
        _controlTelemetry.Capabilities.SelectedGpu?.Name);

    /// <summary>
    /// The highest limits this part is known to run under in any mode, or null when nobody has
    /// looked. Only to compare an answer of the driver with.
    /// </summary>
    private GpuThermalLimits? HighestKnownGpuLimits => ValidatedGpuThermalSignatures.HighestFor(
        _controlTelemetry.Capabilities.SelectedGpu?.Name);

    /// <summary>These limits, or the lowest known ones at every rung where those are lower.</summary>
    private GpuThermalLimits StricterWithLowestKnown(GpuThermalLimits limits) =>
        LowestKnownGpuLimits is { } lowest
            ? GpuThermalLimits.Stricter(limits, lowest)
            : limits;

    /// <summary>The limits a session begins with, given what the driver reports.</summary>
    /// <remarks>See <see cref="HoldStartingLimitsUntilConfirmed"/> for the reasons.</remarks>
    private GpuThermalLimits StartingGpuLimits(
        RazerPerformanceMode? mode,
        GpuThermalLimits discovered) =>
        mode == RazerPerformanceMode.Balanced ? discovered : StricterWithLowestKnown(discovered);

    /// <summary>
    /// Treats the discovery a session started from as unconfirmed, like one after a change.
    /// </summary>
    /// <remarks>
    /// <para>The mode may have been changed a moment before the start, and then the driver may
    /// still have reported the limits of the mode that was left. Outside Balanced that can put
    /// the ladder about twelve degrees too high, so the strictest limits known for the part
    /// apply until a second discovery agrees.</para>
    /// <para>Not in Balanced, whose limits are the highest of any mode: whatever is left over
    /// from another one is lower and therefore already safe. Holding the strictest set there
    /// would latch an emergency within two seconds on a GPU at 77 C, which is a normal
    /// temperature for that mode.</para>
    /// </remarks>
    private void HoldStartingLimitsUntilConfirmed(GpuThermalLimits discovered)
    {
        TightenGpuLimits(discovered);
        _sessionGpuLimits = StartingGpuLimits(_sessionPerformanceMode, discovered);
        _controller!.AdoptGpuThermalLimits(_sessionGpuLimits);
    }

    /// <summary>
    /// Holds the ladder to the stricter of what it has and what was just reported, and starts
    /// waiting for a second report that agrees.
    /// </summary>
    private void TightenGpuLimits(GpuThermalLimits discovered)
    {
        GpuThermalLimits stricter = _sessionGpuLimits is { } inForce
            ? GpuThermalLimits.Stricter(inForce, discovered)
            : discovered;
        HoldGpuLimitsUntilConfirmed(stricter, discovered);
    }

    /// <summary>
    /// Has the ladder use one set, and starts waiting for a second report of the discovered one.
    /// </summary>
    private void HoldGpuLimitsUntilConfirmed(
        GpuThermalLimits inForce,
        GpuThermalLimits discovered)
    {
        _sessionGpuLimits = inForce;
        _controller!.AdoptGpuThermalLimits(inForce);
        _unconfirmedGpuLimits = discovered;
        _unconfirmedGpuLimitsAt = _clock.MonotonicNow;
        _awaitedLimitsNotNamedYet = false;

        // What the driver named before belongs to the state that was left, and so do its levels.
        _namedGpuLimits = null;
        _levelsToBeRead = false;
    }

    /// <summary>
    /// After a change that was written here to a state with the highest limits, but whose first
    /// look did not name them: waits for exactly those instead of a second report of what it found.
    /// </summary>
    /// <remarks>
    /// What is in force does not change. If the next look names anything else, the usual rule goes
    /// on from there, and two reports in a row have to agree.
    /// </remarks>
    private void AwaitTheHighestGpuLimits()
    {
        if (HighestKnownGpuLimits is { } highest &&
            _unconfirmedGpuLimits!.MaxOperatingCelsius < highest.MaxOperatingCelsius)
        {
            _unconfirmedGpuLimits = highest;
            _awaitedLimitsNotNamedYet = true;
        }
    }

    /// <summary>
    /// Hands the fans over because of trouble outside the reading of a cycle, and locks unless
    /// <see cref="ExcuseFor"/> has a reason not to.
    /// </summary>
    private bool EmergencyHandoff(
        ThermalTroubleKind kind,
        string reason,
        bool comesFromOutsideChange = false,
        bool isOnlyHeat = false)
    {
        LockExcuse? excuse =
            ExcuseFor(kind, foundByALook: true, comesFromOutsideChange, isOnlyHeat);
        _controller!.EmergencyHandoff(reason);
        if (excuse is not null)
        {
            return EndSessionWithoutLock(excuse, _controller.LaptopHasTheFans, reason);
        }

        bool auto = _controller.FinalState?.IsAuto == true;
        _emergencyLatched = true;
        _emergencyReason = reason;
        _emergencyStatus = auto
            ? DescribeCompletedHandoff(_controller.FinalState!.Zone1PerformanceMode, reason)
            : $"Emergency handoff to firmware Auto failed: {reason}";
        lock (_sync)
        {
            // EmergencyHandoff means firmware verifiably owns cooling again. Faulted means we
            // could not get it there, which is the genuinely alarming case.
            _state = auto ? RuntimeState.EmergencyHandoff : RuntimeState.Faulted;
            _currentProfile = null;
            _sessionPerformanceMode = null;
        }

        if (!auto)
        {
            _lastFailure = reason;
        }

        ForgetFixedAfterItsController();
        AddEvent((sequence, timestamp) => new EmergencyHandoffEvent(
            sequence,
            timestamp,
            _emergencyStatus,
            auto));
        SaveEmergencyLock();
        return false;
    }

    /// <summary>
    /// Why trouble that was found just now does not lock, or null when it does.
    /// </summary>
    /// <remarks>
    /// Every place where trouble ends a session asks here, before the fans are handed over, and
    /// names its kind. The answer is kept until the handover is done.
    /// </remarks>
    /// <param name="foundByALook">
    /// Whether a bad reading comes from a look at the GPU limits and not from the control loop.
    /// Only then can an earlier look be the first of those that failed.
    /// </param>
    /// <param name="comesFromOutsideChange">
    /// Whether the mode or a level was changed outside BladeControl, and this comes from it. The
    /// presses of a user never say so. A pause is asked about first.
    /// </param>
    /// <param name="isOnlyHeat">
    /// Whether a look at the GPU limits failed only because the laptop is too hot. In the control
    /// loop <paramref name="kind"/> says so.
    /// </param>
    private LockExcuse? ExcuseFor(
        ThermalTroubleKind kind,
        bool foundByALook = false,
        bool comesFromOutsideChange = false,
        bool isOnlyHeat = false)
    {
        // When a reading fails several times in a row, the trouble began with the first one.
        TimeSpan began = _workBegan;
        if (kind == ThermalTroubleKind.Reading)
        {
            began = Earlier(began, _readingsFailSince);
            if (foundByALook && _looksWithoutLimits > 0)
            {
                began = Earlier(began, _looksFailSince);
            }
        }

        // Also a Fixed that only may be on, which no controller watches.
        bool isFixed = _controller?.Fixed is not null || _standaloneManualOriginal is not null;
        bool heatLocksHere = _heatLocksDynamic && !isFixed;
        LockExcuse? excuse = _lockJudge.Excuse(
            kind,
            began,
            _clock.MonotonicNow,
            _clock.UtcNow,
            _sessionGpuLimits?.SustainedEmergencyCelsius ?? double.PositiveInfinity,
            heatLocks: heatLocksHere);
        if (excuse is null && comesFromOutsideChange)
        {
            excuse = _lockJudge.ExcuseAfterAnOutsideChange(
                kind,
                (HighestKnownGpuLimits ?? _sessionGpuLimits)?.SustainedEmergencyCelsius ??
                    double.NegativeInfinity);
        }

        // Asked last, because the other two say more about what happened.
        bool isHeat = kind == ThermalTroubleKind.Heat || isOnlyHeat;
        return excuse ?? (isHeat && !heatLocksHere ? LockExcuse.Heat : null);

        static TimeSpan Earlier(TimeSpan began, TimeSpan? since) =>
            since is { } first && first < began ? first : began;
    }

    /// <summary>
    /// Ends whatever held the fans without locking anything: nothing latched, nothing saved, no
    /// emergency.
    /// </summary>
    /// <param name="what">What ended, as the beginning of a sentence.</param>
    /// <param name="laptopHasTheFans">What the last answer of the laptop says.</param>
    /// <param name="reason">The technical reason. It shows which place it was.</param>
    /// <returns>What the event list says about it.</returns>
    /// <remarks>
    /// Stopped if the laptop has the fans. Otherwise Faulted, and then the caller has to see to it
    /// that every new stop tries once more. After a pause BladeControl then also tries by itself.
    /// Only here that is allowed, and not after a change of the clock, a change from outside or
    /// heat, because the laptop did not sleep then.
    /// </remarks>
    private string EndWithoutLock(
        LockExcuse excuse,
        string what,
        bool laptopHasTheFans,
        string reason)
    {
        if (excuse.IsOutsideChange || excuse.IsHeat)
        {
            // Many reasons are worded for a refused start. Here the laptop was written to.
            reason = WithoutNothingWasSent(reason);
        }

        string message = laptopHasTheFans
            ? $"{excuse.Describe()} {what} and the laptop has the fans. Nothing is locked. {reason}"
            : $"{excuse.Describe()} {what}, but it is not confirmed that the laptop has the fans. " +
                $"Stop tries again. Nothing is locked. {reason}";
        lock (_sync)
        {
            _state = laptopHasTheFans ? RuntimeState.Stopped : RuntimeState.Faulted;
            _lastFailure = laptopHasTheFans ? null : message;
            _currentProfile = null;
            _sessionPerformanceMode = null;
            _currentTarget = null;
            _lastTryAt = _clock.MonotonicNow;
            _endedByAPauseAt = laptopHasTheFans || excuse.Interruption is null
                ? null
                : _lastTryAt;
        }

        AddEvent((sequence, timestamp) => new SessionStoppedEvent(
            sequence,
            timestamp,
            message,
            _sessionId));
        return message;
    }

    /// <summary>Ends the running session without a lock.</summary>
    /// <param name="wasAskedFor">Whether it is the stop of a user that was cut.</param>
    /// <param name="found">
    /// The mode that is on, when nothing was handed over. Null when the handover has read it.
    /// </param>
    /// <returns>False, for a control loop that is over.</returns>
    private bool EndSessionWithoutLock(
        LockExcuse excuse,
        bool laptopHasTheFans,
        string reason,
        bool wasAskedFor = false,
        RazerPerformanceMode? found = null)
    {
        // Fans that something else has were not handed over, so nothing was to be put back.
        string? notPutBack = _controller!.LaptopHasTheFans
            ? DescribeStateNotPutBack(_controller)
            : null;
        LetEveryStopTryAgainUnless(laptopHasTheFans);
        _ = EndWithoutLock(
            excuse,
            $"{SessionName} ended",
            laptopHasTheFans,
            Join(
                DescribeModeAfter(
                    excuse,
                    laptopHasTheFans,
                    found ?? _controller.FinalState?.Zone1PerformanceMode),
                notPutBack,
                reason));
        if (_controller.Fixed is not null)
        {
            ForgetFixedAfterItsController();
            NoteThatFixedEnded(excuse.EndedBecause);
        }
        else if (!wasAskedFor)
        {
            _dynamicEnding = new DynamicEnding(_clock.UtcNow, excuse.EndedBecause);
        }

        return false;
    }

    /// <summary>
    /// Which mode the laptop is in after an ending that a change from outside brought about, or
    /// null for any other one. A handover can put back a mode the session had not seen changed.
    /// </summary>
    private static string? DescribeModeAfter(
        LockExcuse excuse,
        bool laptopHasTheFans,
        RazerPerformanceMode? mode) =>
        excuse.IsOutsideChange && laptopHasTheFans && mode is { } now
            ? $"The laptop is in {now}."
            : null;

    private static string Join(params string?[] sentences) =>
        string.Join(" ", sentences.Where(sentence => sentence is not null));

    /// <summary>What the event list calls the session of the current controller.</summary>
    private string SessionName => _controller?.Fixed is null ? "Dynamic" : "Fixed";

    /// <summary>
    /// Ends a Fixed whose speed is too low for the work: heat raised the fans too often. This is
    /// no emergency, so nothing is locked.
    /// </summary>
    /// <param name="reading">What the last decision said, with the temperatures.</param>
    /// <remarks>
    /// It is a stop like one the user asks for. If the laptop does not confirm that it has the
    /// fans, that is a fault, and every new stop tries again.
    /// </remarks>
    private void EndFixedForHeat(string reading)
    {
        ThermalSessionResult result = _controller!.Stop();
        bool laptopHasTheFans = _controller.LaptopHasTheFans;
        LetEveryStopTryAgainUnless(laptopHasTheFans);
        ForgetFixedAfterItsController();
        NoteThatFixedEnded(FixedProtection.Heat);

        string message = "Fixed ended, because it got too hot three times within 10 minutes. " +
            (laptopHasTheFans
                ? "The laptop has the fans. Nothing is locked. "
                : "It is not confirmed that the laptop has the fans. Stop tries again. " +
                    $"Nothing is locked. {result.Message} ") +
            (laptopHasTheFans && DescribeStateNotPutBack(_controller) is { } notPutBack
                ? $"{notPutBack} "
                : string.Empty) +
            reading;
        lock (_sync)
        {
            _state = laptopHasTheFans ? RuntimeState.Stopped : RuntimeState.Faulted;
            _lastFailure = laptopHasTheFans ? null : message;
        }

        AddEvent((sequence, timestamp) => new SessionStoppedEvent(
            sequence,
            timestamp,
            message,
            _sessionId));
    }

    private void NoteThatFixedEnded(string because)
    {
        _fixedEndedAt = _clock.UtcNow;
        _fixedEndedBecause = because;
    }

    /// <summary>
    /// The controller that watched Fixed has ended it, so a stop is about that controller now.
    /// Nothing changes when it was Dynamic's.
    /// </summary>
    private void ForgetFixedAfterItsController()
    {
        if (_controller?.Fixed is not null)
        {
            ForgetStandaloneManual();
        }
    }

    /// <summary>Ends a start that was cut, without a lock.</summary>
    /// <returns>
    /// Why the start is refused, or null when it is not confirmed that the laptop has the fans.
    /// </returns>
    private string? EndStartWithoutLock(LockExcuse excuse, ThermalTrouble trouble)
    {
        bool laptopHasTheFans = !_controller!.HandoverUnconfirmed;
        LetEveryStopTryAgainUnless(laptopHasTheFans);
        string? notPutBack = _controller.OriginalState is { } original &&
            trouble.LastRead is { } lastRead
                ? DescribeStateNotPutBack(original, lastRead)
                : null;
        string message = EndWithoutLock(
            excuse,
            "Dynamic did not start",
            laptopHasTheFans,
            Join(
                DescribeModeAfter(
                    excuse,
                    laptopHasTheFans,
                    trouble.LastRead?.Zone1PerformanceMode),
                notPutBack,
                trouble.Reason));
        if (!laptopHasTheFans)
        {
            return null;
        }

        RejectStart($"Thermal session start rejected: {message}");
        return message;
    }

    /// <summary>Ends a Fixed profile whose handover a pause has cut, without a lock.</summary>
    /// <param name="original">What was to be put back.</param>
    /// <param name="last">The last answer of the laptop, or null when there was none.</param>
    /// <param name="laptopHasTheFans">What <see cref="LastAnswerIsAuto"/> says about it.</param>
    /// <param name="reason">From <see cref="DescribeFixedHandover"/>.</param>
    /// <returns>What the event list says about it.</returns>
    private string EndFixedWithoutLock(
        LockExcuse excuse,
        ThermalMachineState original,
        ThermalMachineState? last,
        bool laptopHasTheFans,
        string reason)
    {
        string? notPutBack = laptopHasTheFans ? DescribeStateNotPutBack(original, last!) : null;
        _standaloneTriesUntilTheLaptopHasTheFans = !laptopHasTheFans;
        _standaloneHandoverUnconfirmed = !laptopHasTheFans;
        if (laptopHasTheFans)
        {
            ForgetStandaloneManual();
        }

        return EndWithoutLock(
            excuse,
            "Fixed ended",
            laptopHasTheFans,
            notPutBack is null ? reason : $"{notPutBack} {reason}");
    }

    /// <summary>
    /// Whether the last answer of the laptop was both fans in Auto and both zones in one mode.
    /// The same question as <see cref="ThermalRuntimeController.LaptopHasTheFans"/>.
    /// </summary>
    /// <param name="handedOver">What was read after the fans were handed over.</param>
    /// <param name="restore">What came of putting the performance state back, if it was tried.</param>
    /// <param name="failure">What it threw instead.</param>
    /// <remarks>
    /// A restore that wrote nothing and could not read says nothing new, so the answer from before
    /// it stands. A <see cref="PerformanceStateException"/> is an answer: a reading that worked and
    /// shows something else.
    /// </remarks>
    private static bool LastAnswerIsAuto(
        ThermalMachineState? handedOver,
        ThermalControlOperationResult? restore,
        Exception? failure) =>
        failure is not PerformanceStateException &&
        restore is not { AnyWriteAttempted: true, FinalState: null } &&
        (restore?.FinalState ?? handedOver)?.IsAuto == true;

    /// <summary>What went wrong at the end of a Fixed profile where the last answer decides.</summary>
    private static string DescribeFixedHandover(
        ThermalMachineState? handedOver,
        bool laptopHasTheFans) =>
        laptopHasTheFans
            ? "Standalone Manual fan profile reached Auto, but performance restoration failed."
            : handedOver?.IsAuto == true
                ? "Both fans were read in Auto, but a later read did not confirm it."
                : "FAN AUTO RESTORATION FAILED";

    private void LetEveryStopTryAgainUnless(bool laptopHasTheFans)
    {
        _sessionIsOver = laptopHasTheFans;
        if (!laptopHasTheFans)
        {
            _controller!.KeepTryingToHandOver();
        }
    }

    /// <summary>Names the performance state that a handover left behind, or null.</summary>
    private static string? DescribeStateNotPutBack(ThermalRuntimeController controller) =>
        controller.OriginalState is { } original && controller.FinalState is { } final
            ? DescribeStateNotPutBack(original, final)
            : null;

    private static string? DescribeStateNotPutBack(
        ThermalMachineState original,
        ThermalMachineState current) =>
        current.RestorationFingerprint == original.RestorationFingerprint
            ? null
            : "The performance state from before was not put back. Not put back: " +
                $"{DescribePerformance(original)}. Now: {DescribePerformance(current)}.";

    /// <summary>The interface reads the mode and the cause out of this sentence.</summary>
    private static string DescribeCompletedHandoff(RazerPerformanceMode mode, string? reason) =>
        $"Emergency handoff to {mode} + Auto completed: {reason}";

    private async ValueTask EmergencyFromUnexpectedExceptionAsync(Exception exception)
    {
        await _operationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_sessionIsOver && _controller?.State == ThermalControllerStateKind.Manual)
            {
                EmergencyHandoff(
                    ThermalTroubleKind.OwnError,
                    $"Unexpected runtime exception: {exception.Message}");
            }
            else
            {
                // Locked like any other emergency, so that a later stop which gets the fans back
                // to the laptop does not open the runtime again.
                _emergencyLatched = true;
                _emergencyReason = $"Unexpected runtime exception: {exception.Message}";
                Fault(_emergencyReason);
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private void OnTelemetrySample(
        ThermalTelemetrySample sample,
        TimeSpan duration,
        TimeSpan began,
        DateTimeOffset beganAtTimeOfDay)
    {
        _lockJudge.Add(sample, began, beganAtTimeOfDay, _clock.UtcNow, isLook: false);
        _changeJudge.Add(sample, _clock.UtcNow, _clock.MonotonicNow);
        string message =
            $"CPU {FormatMetric(sample.CpuPackageTemperatureCelsius)}; " +
            $"GPU {FormatMetric(sample.GpuTemperatureCelsius)}; " +
            $"acquisition {duration.TotalMilliseconds:F1} ms.";
        AddEvent((sequence, timestamp) => new TelemetrySampleEvent(
            sequence,
            timestamp,
            message,
            sample,
            duration));
    }

    private void OnExchangeCompleted(RazerExchangeTrace exchange)
    {
        if (_lookInProgress)
        {
            const ushort askMeasuredFanSpeed = 0x0D88;
            if (exchange.CombinedCommand == askMeasuredFanSpeed)
            {
                HandOnFanSpeedExchange(exchange);
            }

            return;
        }

        AddEvent((sequence, timestamp) => new ProtocolExchangeEvent(
            sequence,
            timestamp,
            $"Razer command 0x{exchange.CombinedCommand:X4}, Tx 0x{exchange.TransactionId:X2}." +
                (exchange.AnswersAnotherRequest
                    ? $" The answer belongs to another request, Tx 0x{exchange.ResponsePacket.Span[1]:X2}."
                    : string.Empty),
            exchange));
    }

    private void HandOnFanSpeedExchange(RazerExchangeTrace exchange)
    {
        Action<DateTimeOffset, RazerExchangeTrace>? handlers = FanSpeedExchangeCompleted;
        if (handlers is null)
        {
            return;
        }

        foreach (Action<DateTimeOffset, RazerExchangeTrace> handler in handlers.GetInvocationList()
                     .Cast<Action<DateTimeOffset, RazerExchangeTrace>>())
        {
            try
            {
                handler(_clock.UtcNow, exchange);
            }
            catch
            {
                // So the next listener gets its turn, and nothing depends on what the caller catches.
            }
        }
    }

    private void OnSchedulerOverrun(SchedulerCycle cycle, TimeSpan overrun) =>
        AddEvent((sequence, timestamp) => new SchedulerOverrunEvent(
            sequence,
            timestamp,
            $"Cycle {cycle.Sequence} exceeded its next deadline by {overrun.TotalMilliseconds:F1} ms.",
            overrun));

    /// <summary>
    /// Publishes every restoration capture the start attempt took, in order.
    /// </summary>
    /// <remarks>
    /// Called on both outcomes. A refused start is precisely the case where this matters: the
    /// captures are the only record of what firmware reported at those instants, and any later
    /// read observes a different moment. Publishing the whole sequence rather than the accepted
    /// one is what makes an unstable state legible after the fact.
    /// </remarks>
    private void PublishCapturedRestorationState(bool accepted)
    {
        if (_controller is not { } controller)
        {
            return;
        }

        IReadOnlyList<ThermalMachineState> captures = controller.RestorationCaptures;
        for (int index = 0; index < captures.Count; index++)
        {
            ThermalMachineState capture = captures[index];
            string label = ((char)('A' + index)).ToString();

            // Stabilization adopts the capture that corroborated its predecessor, which is
            // always the last one taken. Marked only when the start actually went on to
            // succeed — an adopted capture on a refused start would be a contradiction.
            bool isAccepted = accepted && index == captures.Count - 1;
            AddEvent((sequence, timestamp) => new RestorationStateCapturedEvent(
                sequence,
                timestamp,
                $"Restoration capture {label}: {capture.Describe()}.",
                label,
                capture.Zone1PerformanceMode.ToString(),
                capture.Zone2PerformanceMode.ToString(),
                capture.Zone1FanMode.ToString(),
                capture.Zone2FanMode.ToString(),
                capture.CpuLevel.ToString(),
                capture.GpuLevel.ToString(),
                capture.ZonesAgree,
                isAccepted));
        }
    }

    /// <summary>
    /// Writes one line about sleep, the screen or a standstill into the event list, and nothing
    /// else. It waits for no command, never throws, and may be called at any time.
    /// </summary>
    public void NotePowerNotice(string message)
    {
        try
        {
            AddEvent((sequence, timestamp) => new PowerNoticeEvent(sequence, timestamp, message));
        }
        catch
        {
            // The callers are Windows and the beat. An error that reaches either ends the service.
        }
    }

    /// <summary>Runs on the thread of the beat, and so may not wait for anything.</summary>
    private void OnBeat()
    {
        TimeSpan now = _clock.MonotonicNow;
        _standstills.Beat(now);
        if (_standstillReport.Beat(now, _clock.UtcNow) is { } line)
        {
            NotePowerNotice(line);
        }
    }

    private void AddEvent(Func<long, DateTimeOffset, RuntimeEvent> factory)
    {
        RuntimeEvent item = _events.Add(sequence => factory(sequence, _clock.UtcNow));
        Action<RuntimeEvent>? handlers = EventPublished;
        if (handlers is null)
        {
            return;
        }

        foreach (Action<RuntimeEvent> handler in handlers.GetInvocationList()
                     .Cast<Action<RuntimeEvent>>())
        {
            try
            {
                handler(item);
            }
            catch
            {
                // Event consumers must never alter control or recovery behavior.
            }
        }
    }

    private void EnsureReadOperationAllowed(bool alsoAfterAnEmergency = false)
    {
        ThrowIfDisposed();
        if (!InitializeHost())
        {
            throw new InvalidOperationException(_lastFailure ?? "Runtime host initialization failed.");
        }

        RuntimeState state = State;
        if (state is RuntimeState.Starting or RuntimeState.Stopping ||
            (state is RuntimeState.EmergencyHandoff && !alsoAfterAnEmergency))
        {
            throw new RuntimeOwnershipException(
                $"Runtime read rejected during the {state} transition.");
        }
    }

    /// <summary>Waits until <c>_operationGate</c> is free and it is this caller's turn.</summary>
    /// <remarks>
    /// Everyone who waits this way, the control loop included, is let in by order of arrival. A
    /// plain <c>Wait</c> does not stand in that line: it is only woken when the gate is free, and
    /// a loop that is behind its schedule took the gate again before that, several cycles in a
    /// row.
    /// </remarks>
    private void WaitForTurn() => _operationGate.WaitAsync().GetAwaiter().GetResult();

    /// <summary>
    /// Allows a performance change while a thermal session is running.
    /// </summary>
    /// <remarks>
    /// <para>Performance and cooling are independent, and the point of separating them is that a
    /// power ceiling can be changed without giving up fan control. The general static-operation
    /// gate refuses everything while the runtime is Running, which put that promise back out of
    /// reach: even the interface could not change mode during a session.</para>
    /// <para>This is safe because the control cycle takes <c>_operationGate</c> for its whole
    /// body, so a performance write serialises against it rather than racing it — the HID
    /// transport still has exactly one user at a time. The cost is that a cycle can be held up by
    /// a handful of exchanges, which the scheduler absorbs the same way it absorbs a fan write:
    /// deadlines are absolute, so a late cycle is followed by catch-up rather than drift.</para>
    /// <para>Fan operations keep the strict gate. Those would take the fans from the controller
    /// that is actively driving them, which is a different thing entirely.</para>
    /// <para>The transitional and broken states are still refused: mid-start and mid-stop the
    /// ownership picture is being rewritten, and the runtime is deliberately inert after an
    /// emergency until Windows restarts, and after a fault until the service does.</para>
    /// </remarks>
    private void EnsurePerformanceOperationAllowed()
    {
        ThrowIfDisposed();
        if (!InitializeHost())
        {
            throw new InvalidOperationException(
                _lastFailure ?? "Runtime host initialization failed.");
        }

        RuntimeState state = State;
        if (state is RuntimeState.Starting or RuntimeState.Stopping or
            RuntimeState.EmergencyHandoff or RuntimeState.Faulted)
        {
            throw new RuntimeOwnershipException(
                $"Performance operation rejected while runtime state is {state}.");
        }
    }

    internal void EnsureStaticOperationAllowed()
    {
        ThrowIfDisposed();
        if (!InitializeHost())
        {
            throw new InvalidOperationException(_lastFailure ?? "Runtime host initialization failed.");
        }

        RuntimeState state = State;
        if (state is RuntimeState.Starting or RuntimeState.Running or
            RuntimeState.Stopping or RuntimeState.EmergencyHandoff or RuntimeState.Faulted)
        {
            throw new RuntimeOwnershipException(
                $"Direct profile/diagnostic operation rejected while runtime state is {state}.");
        }
    }

    /// <summary>
    /// Records a safe start rejection and returns the runtime to Stopped.
    /// </summary>
    /// <remarks>
    /// Distinct from <see cref="Fault"/>: no SET was sent, firmware ownership is unchanged,
    /// and a later attempt may succeed without restarting anything. The reason is kept so the
    /// interface can explain why the last attempt did not take.
    /// </remarks>
    /// <summary>
    /// Refuses a start whose prerequisites were not met, without treating it as a fault.
    /// </summary>
    /// <remarks>
    /// The reason is recorded separately from <c>_lastFailure</c>. Writing a refusal into the
    /// failure slot made every consumer describe it as one: the interface rendered "Runtime
    /// failure: ..." beside the operation's own rejection message, so a machine that had simply
    /// declined to start — correctly, safely, with no write sent — reported a failure twice.
    /// Nothing is broken when a prerequisite is not met, and the runtime already draws that
    /// distinction; it was being erased one layer up.
    /// </remarks>
    private void RejectStart(string message)
    {
        lock (_sync)
        {
            _lastRejection = message;
            _lastFailure = null;
            _state = RuntimeState.Stopped;
            _sessionId = null;
            _startTimestamp = null;
            _currentProfile = null;
            _sessionPerformanceMode = null;
        }
    }

    private void Fault(string message)
    {
        lock (_sync)
        {
            _lastFailure = message;
            _state = RuntimeState.Faulted;
        }
    }

    /// <summary>A standalone Fixed profile no longer holds the fans.</summary>
    private void ForgetStandaloneManual()
    {
        _standaloneManualOriginal = null;
        _standaloneTriesUntilTheLaptopHasTheFans = false;
        _currentProfile = null;
        _sessionPerformanceMode = null;
        _currentTarget = null;
    }

    /// <summary>
    /// Says that the laptop stays in another state than the one Fixed was to put back. Fixed
    /// changes neither mode nor levels, so normally the two are the same and nothing is said.
    /// </summary>
    private void ReportStateNotPutBack(
        ThermalMachineState original,
        ThermalMachineState? current,
        string reason)
    {
        if (current is null ||
            current.RestorationFingerprint == original.RestorationFingerprint)
        {
            return;
        }

        AddEvent((sequence, timestamp) => new RecoveryResultEvent(
            sequence,
            timestamp,
            "Fixed ended and the laptop has the fans, but its performance state was not put " +
            $"back. Not put back: {DescribePerformance(original)}. " +
            $"Now: {DescribePerformance(current)}. {reason}",
            false));
    }

    /// <summary>Without the fan modes, which say nothing about what was to be put back.</summary>
    private static string DescribePerformance(ThermalMachineState state) =>
        $"zone 1 {state.Zone1PerformanceMode}, zone 2 {state.Zone2PerformanceMode}, " +
        $"CPU {state.CpuLevel}, GPU {state.GpuLevel}";

    /// <summary>The state in which a return to Auto was confirmed.</summary>
    private static ThermalMachineState? HandedOverState(FanControlApplyResult result) =>
        (result.AutoRecovery?.FinalState ?? result.FinalState) is { } state
            ? Convert(state)
            : null;

    /// <summary>A stop of the Fixed profile was tried, and there is nothing to try again.</summary>
    private bool StandaloneStopIsOver(bool handOverAgain) =>
        _standaloneShutdownAttempted &&
        !(handOverAgain && _standaloneHandoverUnconfirmed);

    private ThermalSessionResult? StopStandaloneManual(bool handOverAgain, bool byItself)
    {
        if (StandaloneStopIsOver(handOverAgain))
        {
            return _standaloneStopResult;
        }

        ThermalMachineState? original = _standaloneManualOriginal;
        if (original is null)
        {
            return null;
        }

        if (_controller?.Fixed is not null)
        {
            // From here on this stop has the fans, and the controller has nothing to do any more.
            _sessionIsOver = true;
        }

        // Set by a pause that cut an earlier try.
        bool onlyTheLastAnswerCounts = _standaloneTriesUntilTheLaptopHasTheFans;
        _standaloneShutdownAttempted = true;
        _standaloneHandoverUnconfirmed = true;

        if (!byItself)
        {
            // Without a request the fault stays what everybody sees until it is over.
            lock (_sync)
            {
                _state = RuntimeState.Stopping;
            }
        }

        ThermalControlOperationResult auto = _hardware.ReturnToFirmwareAuto();
        ThermalControlOperationResult? restore = null;
        Exception? failure = null;

        // The first read after the writes may have failed and a second one shown Auto. After a
        // pause that is an answer like any other.
        if (auto.FinalState?.IsKnownAuto == true &&
            (auto.Succeeded ||
             onlyTheLastAnswerCounts ||
             ExcuseFor(ThermalTroubleKind.LaptopAnswer) is not null))
        {
            _standaloneHandoverUnconfirmed = false;
            try
            {
                restore = _hardware.RestorePerformance(original);
            }
            catch (Exception exception)
            {
                // A failed restore, which is what no result means below.
                failure = exception;
            }
        }

        bool restored = restore?.Succeeded == true;
        ThermalMachineState? last = restore?.FinalState ?? auto.FinalState;
        bool laptopHasTheFans = LastAnswerIsAuto(auto.FinalState, restore, failure);
        if (!onlyTheLastAnswerCounts &&
            (!restored || !laptopHasTheFans) &&
            ExcuseFor(ThermalTroubleKind.LaptopAnswer) is { } excuse)
        {
            // Here the trouble is the handover itself, so a pause anywhere in this stop counts.
            string reason = DescribeFixedHandover(auto.FinalState, laptopHasTheFans);
            _ = EndFixedWithoutLock(excuse, original, last, laptopHasTheFans, reason);
            return _standaloneStopResult = FixedStopResult(
                laptopHasTheFans,
                reason,
                original,
                last);
        }

        bool succeeded = onlyTheLastAnswerCounts ? laptopHasTheFans : restored;
        string message = onlyTheLastAnswerCounts && !(restored && laptopHasTheFans)
            ? DescribeFixedHandover(auto.FinalState, laptopHasTheFans)
            : restored
                ? "Standalone Manual fan profile stopped; Auto was verified before performance restoration."
                : auto.Succeeded
                    ? "Standalone Manual fan profile reached Auto, but performance restoration failed."
                    : "FAN AUTO RESTORATION FAILED";
        if (onlyTheLastAnswerCounts)
        {
            _standaloneHandoverUnconfirmed = !succeeded;
            if (succeeded && DescribeStateNotPutBack(original, last!) is { } notPutBack)
            {
                message = $"{message} {notPutBack}";
            }
        }

        lock (_sync)
        {
            _state = succeeded ? RuntimeState.Stopped : RuntimeState.Faulted;
            SetFailureAfterAStop(succeeded ? null : message, byItself);
        }

        if (succeeded)
        {
            ForgetStandaloneManual();
        }

        AddEvent((sequence, timestamp) => new SessionStoppedEvent(
            sequence,
            timestamp,
            DescribeTry(message, byItself),
            _sessionId));
        return _standaloneStopResult = FixedStopResult(succeeded, message, original, last);
    }

    private static ThermalSessionResult FixedStopResult(
        bool succeeded,
        string message,
        ThermalMachineState original,
        ThermalMachineState? last) => new(
            succeeded ? ThermalControllerStateKind.Stopped : ThermalControllerStateKind.EmergencyStopped,
            succeeded,
            message,
            original,
            last,
            [],
            []);

    private static RuntimeRazerModeState Convert(RazerOwnershipObservation observed) => new(
        observed.Zone1PerformanceMode,
        observed.Zone1FanMode,
        observed.Zone2PerformanceMode,
        observed.Zone2FanMode,
        observed.Exchanges);

    private static ThermalMachineState Convert(FanControlState state) => new(
        state.Device,
        state.Zone1Mode.PerformanceMode,
        state.Zone2Mode.PerformanceMode,
        state.Zone1Mode.FanMode,
        state.Zone2Mode.FanMode,
        state.CpuPerformanceLevel,
        state.GpuPerformanceLevel,
        state.Fan1.FirmwareReportedRpm,
        state.Fan2.FirmwareReportedRpm,
        state.InitialExchanges);

    private static ThermalMachineState Convert(PerformanceState state) => new(
        state.Device,
        state.Zone1Mode.PerformanceMode,
        state.Zone2Mode.PerformanceMode,
        state.Zone1Mode.FanMode,
        state.Zone2Mode.FanMode,
        state.CpuPerformanceLevel,
        state.GpuPerformanceLevel,
        state.Fan1.FirmwareReportedRpm,
        state.Fan2.FirmwareReportedRpm,
        state.Exchanges);

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static string FormatMetric(TelemetryMetric<double> metric) =>
        metric.IsValid && metric.Value.HasValue
            ? $"{metric.Value.Value:F1} C"
            : "unavailable";

    private sealed class ThermalClockAdapter : IThermalClock
    {
        private readonly IRuntimeClock _clock;

        internal ThermalClockAdapter(IRuntimeClock clock)
        {
            _clock = clock;
        }

        public DateTimeOffset UtcNow => _clock.UtcNow;
    }

    /// <param name="Excuse">Why it does not lock, or null when it does.</param>
    private sealed record JudgedTrouble(ThermalTrouble Trouble, LockExcuse? Excuse);

    private sealed class ControlTelemetryAdapter : ITelemetryProvider
    {
        private readonly IControlTelemetryProvider _provider;
        private readonly IRuntimeClock _clock;
        private readonly Action<ThermalTelemetrySample, TimeSpan, TimeSpan, DateTimeOffset>
            _observer;

        internal ControlTelemetryAdapter(
            IControlTelemetryProvider provider,
            IRuntimeClock clock,
            Action<ThermalTelemetrySample, TimeSpan, TimeSpan, DateTimeOffset> observer)
        {
            _provider = provider;
            _clock = clock;
            _observer = observer;
        }

        internal ThermalTelemetrySample? Latest { get; private set; }

        internal TimeSpan LastAcquisitionDuration { get; private set; }

        /// <summary>The latest reading was one of the session before.</summary>
        internal void Forget() => Latest = null;

        public string Name => $"{_provider.Name} fast control path";

        public TelemetryCapabilities Capabilities => _provider.Capabilities;

        public TelemetrySnapshot GetSnapshot()
        {
            TimeSpan start = _clock.MonotonicNow;
            DateTimeOffset startAtTimeOfDay = _clock.UtcNow;
            ThermalTelemetrySample sample = _provider.GetControlSample();
            LastAcquisitionDuration = _clock.MonotonicNow - start;
            Latest = sample;
            _observer(sample, LastAcquisitionDuration, start, startAtTimeOfDay);
            return sample.ToDiagnosticSnapshot();
        }

        public void Dispose()
        {
        }
    }
}
