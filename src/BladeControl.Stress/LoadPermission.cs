namespace BladeControl.Stress;

/// <summary>How much load is allowed at this moment. Every kind of load asks here.</summary>
/// <remarks>
/// <para>A load looks at <see cref="Strength"/> before every piece of work. Nothing has to tell it
/// that a permission ran out or that the time is over, so it ends also when everybody else
/// hangs.</para>
/// <para>May be used from any number of threads. Reading takes no lock and creates nothing.</para>
/// </remarks>
internal sealed class LoadPermission
{
    /// <summary>How long one call of <see cref="Allow"/> counts.</summary>
    internal static readonly TimeSpan Lasts = TimeSpan.FromSeconds(1);

    internal const int FullStrength = 100;

    private readonly TimeProvider _clock;

    // Each is replaced as a whole, so that a reader never sees half of a change.
    private volatile Run? _run;
    private volatile Grant? _grant;
    private volatile bool _stopped;

    /// <param name="clock">Only its running clock is used, which nobody can set.</param>
    internal LoadPermission(TimeProvider clock)
    {
        _clock = clock;
    }

    /// <summary>
    /// From 0 to 100. It is 0 before the start, without a permission of the last second, after a
    /// stop and from the deadline on.
    /// </summary>
    internal int Strength =>
        _grant is { } grant && !IsOver && _clock.GetElapsedTime(grant.At) < Lasts
            ? grant.Strength
            : 0;

    /// <summary>
    /// Whether the load has to end for good, because of a stop or the deadline. Never goes back to
    /// false.
    /// </summary>
    internal bool IsOver =>
        _stopped || (_run is { } run && _clock.GetElapsedTime(run.StartedAt) >= run.Deadline);

    /// <summary>Begins the time that the load may exist. Allows nothing yet.</summary>
    /// <exception cref="InvalidOperationException">It was started before.</exception>
    internal void Start(TimeSpan deadline)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(deadline, TimeSpan.Zero);
        var run = new Run(_clock.GetTimestamp(), deadline);
        if (Interlocked.CompareExchange(ref _run, run, null) is not null)
        {
            throw new InvalidOperationException("A load can be started only once.");
        }
    }

    /// <summary>
    /// Allows load for one second from now. Changes nothing before the start and when it is over.
    /// </summary>
    internal void Allow(int strength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(strength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(strength, FullStrength);
        if (_run is not null)
        {
            _grant = new Grant(strength, _clock.GetTimestamp());
        }
    }

    /// <summary>Ends it for good, also before the start.</summary>
    internal void RequestStop() => _stopped = true;

    private sealed record Run(long StartedAt, TimeSpan Deadline);

    private sealed record Grant(int Strength, long At);
}
