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

    /// <summary>An order that ends Fixed or Dynamic has come and is not answered yet.</summary>
    private bool _endWasAskedFor;
    private bool _serviceEnds;

    /// <summary>Whether it is known already that the runtime is locked or at fault.</summary>
    private bool _saidSo;
    private DateTimeOffset _lastEnd;

    /// <summary>A status from before this event says nothing new about it.</summary>
    private long _lastTroubleNumber;

    /// <param name="from">
    /// From when on things are recorded. What ended before that is not made into a file, because
    /// the file would hold nothing about it.
    /// </param>
    internal RecordTrouble(DateTimeOffset from) => _lastEnd = from;

    internal void Ordered(RuntimeIpcOperation order) =>
        _endWasAskedFor = order is RuntimeIpcOperation.StopThermalControl or
            RuntimeIpcOperation.ApplyFanProfile or
            RuntimeIpcOperation.StartThermalControl;

    internal void Answered() => _endWasAskedFor = false;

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
            SessionStoppedEvent when !_endWasAskedFor && !_serviceEnds => Ended,
            _ => null
        };
        if (word is not null)
        {
            _saidSo = true;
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

        bool saidSo = _saidSo;
        _saidSo = IsLockedOrAtFault(status.State);
        if (_saidSo && !saidSo)
        {
            return (Fault, $"{status.State}: {status.LastFailureReason ?? status.EmergencyStatus}");
        }

        // Fixed or Dynamic ended by itself while an order that ends it was waiting.
        foreach ((string what, DateTimeOffset? at, string? because) in new[]
        {
            ("Fixed", status.FixedProtection?.EndedAt, status.FixedProtection?.EndedBecause),
            ("Dynamic", status.DynamicEnding?.EndedAt, status.DynamicEnding?.EndedBecause)
        })
        {
            if (at is { } endedAt && endedAt - _lastEnd > SameEnd)
            {
                _lastEnd = endedAt;
                return (Ended, $"{what} ended by itself: {because}");
            }
        }

        return null;
    }

    private static bool IsLockedOrAtFault(string state) =>
        state is nameof(RuntimeState.Faulted) or nameof(RuntimeState.EmergencyHandoff);
}
