using BladeControl.Runtime;

namespace BladeControl.Service;

/// <summary>
/// Decides what counts as trouble, and so gets a file of its own. In doubt it does.
/// </summary>
/// <remarks>Used by the writer's thread only.</remarks>
internal sealed class RecordTrouble
{
    internal const string Emergency = "emergency";
    internal const string Ended = "ended";
    internal const string Fault = "fault";

    /// <summary>
    /// The service notes the end a moment before it makes the event, so both are one trouble.
    /// </summary>
    private static readonly TimeSpan SameEnd = TimeSpan.FromSeconds(2);

    private bool _firstStatusIsKnown;

    /// <summary>A Stop has come and is not answered yet.</summary>
    private bool _endWasAskedFor;
    private bool _serviceEnds;

    /// <summary>
    /// What ended has been told. After a pause the service tries again by itself to give the fans
    /// back, and each try makes one more event about the same end.
    /// </summary>
    private bool _isOver;

    /// <summary>Whether it is known already that the runtime is locked or at fault.</summary>
    private bool _saidSo;

    /// <summary>What the last end without a lock said. A fault with these words is the same one.</summary>
    private string? _endedWith;

    /// <summary>When the last event about trouble was made.</summary>
    private DateTimeOffset? _lastEnd;

    /// <summary>The end that a status has shown last.</summary>
    private DateTimeOffset? _seen;

    /// <summary>A status from before this event says nothing new about it.</summary>
    private long _lastTroubleNumber;

    /// <param name="firstStatusIsKnown">
    /// True when somebody has switched the record on. What the first status then says is from before,
    /// and a file about it would hold nothing.
    /// </param>
    internal RecordTrouble(bool firstStatusIsKnown) => _firstStatusIsKnown = firstStatusIsKnown;

    /// <remarks>
    /// Only a Stop makes the event of an end itself. When one comes while Firmware, Fixed or Dynamic
    /// waits for its turn, the cycle before it has ended by itself. That has to be noticed here,
    /// because such an order makes the runtime forget when and why.
    /// </remarks>
    internal void Ordered(RuntimeIpcOperation order)
    {
        _endWasAskedFor = order == RuntimeIpcOperation.StopThermalControl;
        if (order is RuntimeIpcOperation.ApplyFanProfile or RuntimeIpcOperation.StartThermalControl)
        {
            _isOver = false;
        }
    }

    internal void Answered() => _endWasAskedFor = false;

    /// <summary>
    /// Fixed or Dynamic is on because somebody asked for it. What ended while that order waited is
    /// told, and the next end is another one.
    /// </summary>
    internal void Began() => _isOver = false;

    internal void ServiceEnds() => _serviceEnds = true;

    /// <summary>The host has said in what state it is, so a lock from before is not news.</summary>
    internal void Known(RuntimeState state) => _saidSo = IsLockedOrAtFault(state.ToString());

    /// <returns>The word for the name of the file, or null when it is no trouble.</returns>
    internal string? In(RuntimeEvent item)
    {
        string? word = item switch
        {
            EmergencyHandoffEvent or OwnershipLostEvent => Emergency,

            // A stop that somebody asked for makes the same event.
            SessionStoppedEvent when !_endWasAskedFor && !_serviceEnds && !_isOver => Ended,
            _ => null
        };
        if (word is not null)
        {
            if (word == Ended)
            {
                _endedWith = item.Message;
            }
            else
            {
                _saidSo = true;
            }

            _isOver = true;
            _lastTroubleNumber = item.Sequence;
            _lastEnd = item.Timestamp;
        }

        return word;
    }

    internal (string Word, string Text)? In(RuntimeStatusDto status)
    {
        if (status.TotalEventCount < _lastTroubleNumber)
        {
            return null;
        }

        bool isKnown = _firstStatusIsKnown;
        _firstStatusIsKnown = false;
        bool saidSo = isKnown || _saidSo ||
            (_endedWith is not null && status.LastFailureReason == _endedWith);
        _saidSo = IsLockedOrAtFault(status.State);
        if (_saidSo && !saidSo)
        {
            _isOver = true;
            return (Fault, $"{status.State}: {status.LastFailureReason ?? status.EmergencyStatus}");
        }

        // Fixed or Dynamic ended by itself while a Stop was waiting. The runtime remembers one of the
        // two at most.
        DateTimeOffset? end = status.DynamicEnding?.EndedAt ?? status.FixedProtection?.EndedAt;
        if (end is not { } endedAt || endedAt == _seen)
        {
            return null;
        }

        // Not "later than the last one": the clock of the computer can be set back.
        _seen = endedAt;
        if (isKnown || (_lastEnd is { } last && (endedAt - last).Duration() <= SameEnd))
        {
            return null;
        }

        _isOver = true;
        return (Ended, status.DynamicEnding is { } dynamicEnding
            ? $"Dynamic ended by itself: {dynamicEnding.EndedBecause}"
            : $"Fixed ended by itself: {status.FixedProtection!.EndedBecause}");
    }

    private static bool IsLockedOrAtFault(string state) =>
        state is nameof(RuntimeState.Faulted) or nameof(RuntimeState.EmergencyHandoff);
}
