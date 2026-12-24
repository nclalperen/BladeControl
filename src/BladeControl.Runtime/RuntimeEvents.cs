using BladeControl.Razer;
using BladeControl.Telemetry;
using BladeControl.Thermal;
using System.Text.Json.Serialization;

namespace BladeControl.Runtime;

public enum RuntimeEventKind
{
    TelemetrySample,
    ThermalDecision,
    FanTargetChanged,
    RazerWatchdogCheck,
    SchedulerOverrun,
    EmergencyHandoff,
    OwnershipLost,
    SessionStarted,
    SessionStopped,
    RecoveryAttempt,
    RecoveryResult,
    ProtocolExchange,
    RestorationStateCaptured,
    PowerNotice
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "eventType")]
[JsonDerivedType(typeof(TelemetrySampleEvent), "TelemetrySample")]
[JsonDerivedType(typeof(ThermalDecisionEvent), "ThermalDecision")]
[JsonDerivedType(typeof(FanTargetChangedEvent), "FanTargetChanged")]
[JsonDerivedType(typeof(RazerWatchdogCheckEvent), "RazerWatchdogCheck")]
[JsonDerivedType(typeof(SchedulerOverrunEvent), "SchedulerOverrun")]
[JsonDerivedType(typeof(EmergencyHandoffEvent), "EmergencyHandoff")]
[JsonDerivedType(typeof(OwnershipLostEvent), "OwnershipLost")]
[JsonDerivedType(typeof(SessionStartedEvent), "SessionStarted")]
[JsonDerivedType(typeof(SessionStoppedEvent), "SessionStopped")]
[JsonDerivedType(typeof(RecoveryAttemptEvent), "RecoveryAttempt")]
[JsonDerivedType(typeof(RecoveryResultEvent), "RecoveryResult")]
[JsonDerivedType(typeof(ProtocolExchangeEvent), "ProtocolExchange")]
[JsonDerivedType(typeof(RestorationStateCapturedEvent), "RestorationStateCaptured")]
[JsonDerivedType(typeof(PowerNoticeEvent), "PowerNotice")]
public abstract record RuntimeEvent(
    RuntimeEventKind Kind,
    long Sequence,
    DateTimeOffset Timestamp,
    string Message);

public sealed record TelemetrySampleEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    ThermalTelemetrySample Sample,
    TimeSpan AcquisitionDuration)
    : RuntimeEvent(RuntimeEventKind.TelemetrySample, Sequence, Timestamp, Message);

public sealed record ThermalDecisionEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    ThermalDecision Decision)
    : RuntimeEvent(RuntimeEventKind.ThermalDecision, Sequence, Timestamp, Message);

public sealed record FanTargetChangedEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    int TargetRpm)
    : RuntimeEvent(RuntimeEventKind.FanTargetChanged, Sequence, Timestamp, Message);

public sealed record RazerWatchdogCheckEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    RuntimeRazerModeState State)
    : RuntimeEvent(RuntimeEventKind.RazerWatchdogCheck, Sequence, Timestamp, Message);

public sealed record SchedulerOverrunEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    TimeSpan Overrun)
    : RuntimeEvent(RuntimeEventKind.SchedulerOverrun, Sequence, Timestamp, Message);

public sealed record EmergencyHandoffEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    bool Succeeded)
    : RuntimeEvent(RuntimeEventKind.EmergencyHandoff, Sequence, Timestamp, Message);

public sealed record OwnershipLostEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message)
    : RuntimeEvent(RuntimeEventKind.OwnershipLost, Sequence, Timestamp, Message);

public sealed record SessionStartedEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    Guid SessionId)
    : RuntimeEvent(RuntimeEventKind.SessionStarted, Sequence, Timestamp, Message);

public sealed record SessionStoppedEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    Guid? SessionId)
    : RuntimeEvent(RuntimeEventKind.SessionStopped, Sequence, Timestamp, Message);

public sealed record RecoveryAttemptEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message)
    : RuntimeEvent(RuntimeEventKind.RecoveryAttempt, Sequence, Timestamp, Message);

public sealed record RecoveryResultEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    bool Succeeded)
    : RuntimeEvent(RuntimeEventKind.RecoveryResult, Sequence, Timestamp, Message);

public sealed record ProtocolExchangeEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    RazerExchangeTrace Exchange)
    : RuntimeEvent(RuntimeEventKind.ProtocolExchange, Sequence, Timestamp, Message);

/// <summary>
/// One restoration capture taken during a start attempt, recorded before anything acts on it.
/// </summary>
/// <remarks>
/// <para>Emitted for every capture of every start attempt, refused ones included. A refusal
/// that reports only its verdict destroys the evidence needed to act on it: in the field a
/// start was correctly refused for zone disagreement, and by the time diagnostics were read the
/// machine reported both zones agreeing — leaving nothing to show what had actually been
/// seen.</para>
/// <para>One event per capture, labelled A, B and C, so the <i>sequence</i> is visible. Two
/// differing captures establish that the restoration state was not persistent across the read
/// window; they cannot show whether the firmware transitioned or the sequential reads straddled
/// a transition, and nothing here claims otherwise.</para>
/// <para>Fields are carried individually rather than only as prose so successive captures can
/// be compared without parsing. Fan mode is included as evidence even though it is deliberately
/// excluded from the stability fingerprint — it is never restored.</para>
/// </remarks>
/// <param name="Capture">Which capture in the sequence: "A", "B" or "C".</param>
/// <param name="Accepted">Whether this capture was the one accepted as the stable state.</param>
public sealed record RestorationStateCapturedEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message,
    string Capture,
    string Zone1PerformanceMode,
    string Zone2PerformanceMode,
    string Zone1FanMode,
    string Zone2FanMode,
    string CpuLevel,
    string GpuLevel,
    bool ZonesAgree,
    bool Accepted)
    : RuntimeEvent(RuntimeEventKind.RestorationStateCaptured, Sequence, Timestamp, Message);

/// <summary>
/// What Windows told the service about sleep and the screen, or a time in which it did not run.
/// </summary>
/// <remarks>Only written down: nothing acts on it.</remarks>
public sealed record PowerNoticeEvent(
    long Sequence,
    DateTimeOffset Timestamp,
    string Message)
    : RuntimeEvent(RuntimeEventKind.PowerNotice, Sequence, Timestamp, Message);

/// <summary>
/// The newest events, older rare ones, and how many events there have been.
/// </summary>
/// <remarks>
/// An event's number is its place in this log: the first is 1, and the highest number in the log
/// is always the count. Clients rely on that to notice a service that has restarted, so a number
/// is only ever given together with the place, and the count only ever read together with the lists.
/// <para>There are two lists. The first holds the newest events, whatever they are. When one of
/// them has to make room and is rare, it goes into the second, which holds the newest of each rare
/// kind. So every event in the second is older than every one in the first, no routine event can
/// push out a rare one, and no rare kind another.</para>
/// </remarks>
public sealed class BoundedRuntimeEventLog
{
    private readonly object _sync = new();
    private readonly Queue<RuntimeEvent> _events;
    private readonly List<RuntimeEvent> _olderRare = [];
    private readonly int _capacity;
    private readonly int _olderOfARareKind;
    private long _totalCount;

    /// <param name="capacity">How many of the newest events stay, whatever they are.</param>
    /// <param name="olderOfARareKind">How many older ones stay of each rare kind.</param>
    public BoundedRuntimeEventLog(int capacity = 2048, int olderOfARareKind = 256)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(olderOfARareKind);
        _olderOfARareKind = olderOfARareKind;
        _capacity = capacity;
        _events = new Queue<RuntimeEvent>(Math.Min(capacity, 2048));
    }

    public int Capacity => _capacity;

    /// <summary>Gives the next event its number and enters it, in one step.</summary>
    /// <param name="factory">
    /// Makes the event from its number. It runs inside the log's lock, so it must only build the
    /// event and never wait for anything.
    /// </param>
    /// <returns>The event as entered.</returns>
    public RuntimeEvent Add(Func<long, RuntimeEvent> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_sync)
        {
            RuntimeEvent item = factory(_totalCount + 1);
            if (_events.Count == _capacity)
            {
                KeepIfRare(_events.Dequeue());
            }

            _events.Enqueue(item);
            _totalCount++;
            return item;
        }
    }

    /// <summary>The count and both lists as they were at one and the same moment.</summary>
    public (long TotalCount,
        IReadOnlyList<RuntimeEvent> Events,
        IReadOnlyList<RuntimeEvent> OlderRare) Snapshot()
    {
        lock (_sync)
        {
            return (_totalCount, _events.ToArray(), _olderRare.ToArray());
        }
    }

    /// <summary>
    /// What can come many times a minute while a control loop runs. Every other kind is rare, also
    /// a new one.
    /// </summary>
    private static bool IsRoutine(RuntimeEventKind kind) => kind is
        RuntimeEventKind.TelemetrySample or
        RuntimeEventKind.ThermalDecision or
        RuntimeEventKind.FanTargetChanged or
        RuntimeEventKind.RazerWatchdogCheck or
        RuntimeEventKind.ProtocolExchange or
        RuntimeEventKind.SchedulerOverrun;

    private void KeepIfRare(RuntimeEvent leaving)
    {
        if (IsRoutine(leaving.Kind))
        {
            return;
        }

        if (_olderRare.Count(item => item.Kind == leaving.Kind) == _olderOfARareKind)
        {
            _olderRare.RemoveAt(_olderRare.FindIndex(item => item.Kind == leaving.Kind));
        }

        _olderRare.Add(leaving);
    }
}
