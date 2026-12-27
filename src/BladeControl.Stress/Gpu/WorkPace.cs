namespace BladeControl.Stress.Gpu;

/// <summary>Turns a strength into rests: at 25, three parts rest follow one part work.</summary>
internal sealed class WorkPace
{
    // Windows often rests longer than asked. What was too much counts for the next rests, but only
    // this much, so that a long delay is not made up for by a long stretch of work.
    internal static readonly TimeSpan MostCarried = TimeSpan.FromMilliseconds(20);

    private TimeSpan _worked;
    private TimeSpan _rested;

    /// <summary>How long to rest before the next piece, at the strength that counts now.</summary>
    /// <param name="strength">From 1 to 100.</param>
    internal TimeSpan RestNeeded(int strength)
    {
        TimeSpan needed = Balance(strength);
        return needed > TimeSpan.Zero ? needed : TimeSpan.Zero;
    }

    internal void Worked(TimeSpan time) => _worked += time;

    internal void Rested(TimeSpan time) => _rested += time;

    /// <summary>The rest for the work so far is over, and the next piece begins.</summary>
    internal void Begin(int strength)
    {
        TimeSpan over = -Balance(strength);
        _rested = over < TimeSpan.Zero ? TimeSpan.Zero : over > MostCarried ? MostCarried : over;
        _worked = TimeSpan.Zero;
    }

    internal void Forget() => _worked = _rested = TimeSpan.Zero;

    private TimeSpan Balance(int strength) =>
        (_worked * ((LoadPermission.FullStrength - strength) / (double)strength)) - _rested;
}
