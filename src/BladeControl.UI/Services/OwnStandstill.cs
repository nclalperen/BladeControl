namespace BladeControl.UI.Services;

/// <summary>
/// Knows when the app itself did not run, for example while the laptop slept, from the gaps in a beat
/// of its own.
/// </summary>
/// <remarks>
/// <para>The service has the same for itself (StandstillWatch). A question that was under way when
/// everything stopped fails afterwards, and nothing is wrong with the service. And what it said before
/// is old, however short the time looks from here.</para>
/// <para>It does not ask why. Nothing on screen may say that the laptop slept.</para>
/// </remarks>
/// <param name="clock">A clock that runs on while the laptop sleeps, and that nobody can set.</param>
internal sealed class OwnStandstill(Func<TimeSpan> clock)
{
    /// <summary>A longer time without a beat is a standstill. The loop beats once a second.</summary>
    internal static readonly TimeSpan LongestGap = TimeSpan.FromSeconds(3);

    /// <summary>
    /// For how long after one the service has time to answer before anything is called lost or unknown.
    /// </summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly object _sync = new();
    private TimeSpan? _lastBeat;

    /// <summary>When the last standstill was noticed. Null once something was answered since.</summary>
    private TimeSpan? _noticedAt;

    /// <summary>The last beat before that standstill.</summary>
    private TimeSpan _ranUntil;

    /// <summary>The time by the clock that nobody can set.</summary>
    internal TimeSpan Now => clock();

    /// <summary>
    /// There was one, and no question asked since has been answered. True for <see cref="Patience"/>.
    /// </summary>
    internal bool IsWaiting
    {
        get
        {
            lock (_sync)
            {
                return _noticedAt is { } at && clock() - at <= Patience;
            }
        }
    }

    /// <summary>
    /// How long ago the app last ran before that standstill, while <see cref="IsWaiting"/>. After one
    /// standstill right behind another it is the time before the first. Null otherwise.
    /// </summary>
    internal TimeSpan? SinceItRan
    {
        get
        {
            lock (_sync)
            {
                return _noticedAt is { } at && clock() is var now && now - at <= Patience
                    ? now - _ranUntil
                    : null;
            }
        }
    }

    /// <summary>There was one, and no question asked since has been answered, however long ago.</summary>
    internal bool IsUnanswered
    {
        get
        {
            lock (_sync)
            {
                return _noticedAt is not null;
            }
        }
    }

    /// <summary>The app runs. To be called about once a second, and before and after each question.</summary>
    /// <returns>The time now.</returns>
    internal TimeSpan Beat()
    {
        lock (_sync)
        {
            TimeSpan now = clock();
            if (_lastBeat is { } last && now - last > LongestGap)
            {
                if (_noticedAt is not { } at || last - at > Patience)
                {
                    _ranUntil = last;
                }

                _noticedAt = now;
            }

            _lastBeat = now;
            return now;
        }
    }

    /// <summary>A question was answered. One from before the standstill says nothing new.</summary>
    /// <param name="askedAt">What <see cref="Beat"/> gave right before it.</param>
    internal void Answer(TimeSpan askedAt)
    {
        lock (_sync)
        {
            if (askedAt >= _noticedAt)
            {
                _noticedAt = null;
            }
        }
    }
}
