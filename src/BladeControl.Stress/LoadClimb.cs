namespace BladeControl.Stress;

/// <summary>The strength of one load: small steps up, bigger ones down.</summary>
/// <remarks>
/// The heat of a step is only seen with the next readings, and the fans need more than a minute to
/// their full speed. So a step up waits for three readings that are cool enough, and a step down
/// for none.
/// </remarks>
internal sealed class LoadClimb
{
    internal const int CalmReadingsPerStep = 3;
    internal const int StepDown = 15;

    private const int StepUp = 10;
    private const int StepUpInTheUpperHalf = 5;
    private const int Half = 50;

    /// <summary>The least time from one step to the next in the upper half while fans follow.</summary>
    internal static readonly TimeSpan BetweenStepsWhileFansFollow = TimeSpan.FromSeconds(5);

    private readonly int _wanted;
    private readonly TimeSpan _betweenSteps;
    private int _calmReadings;
    private TimeSpan? _lastStepAt;
    private StressHeldBackBy? _heldBackBy;

    /// <param name="wanted">The highest strength that may be reached.</param>
    /// <param name="betweenSteps">The least time from one step up to the next.</param>
    internal LoadClimb(int wanted, TimeSpan betweenSteps)
    {
        _wanted = wanted;
        _betweenSteps = betweenSteps;
    }

    internal int Strength { get; private set; }

    internal int Highest { get; private set; }

    internal StressHeldBackBy? HeldBackBy => Strength < _wanted ? _heldBackBy : null;

    internal StressPhase Phase => Strength == _wanted
        ? StressPhase.Holding
        : HeldBackBy is null ? StressPhase.Climbing : StressPhase.HeldBack;

    /// <summary>A new reading asks for less load.</summary>
    internal void Ease(StressHeldBackBy because)
    {
        Strength = Math.Max(0, Strength - StepDown);
        Hold(because);
    }

    /// <summary>A new reading allows the load as it is, and no more.</summary>
    internal void Hold(StressHeldBackBy because)
    {
        _calmReadings = 0;
        _heldBackBy = because;
    }

    /// <summary>A new reading allows more. Goes up with the third in a row.</summary>
    /// <param name="fansFollow">
    /// Whether BladeControl drives the fans, which gain only about 40 RPM a second.
    /// </param>
    internal void Calm(TimeSpan now, bool fansFollow)
    {
        _calmReadings++;
        TimeSpan least = fansFollow && Strength >= Half
            ? BetweenStepsWhileFansFollow
            : _betweenSteps;
        if (Strength == _wanted ||
            _calmReadings < CalmReadingsPerStep ||
            now - _lastStepAt < least)
        {
            return;
        }

        int next = Strength < Half
            ? Math.Min(Strength + StepUp, Half)
            : Strength + StepUpInTheUpperHalf;
        Strength = Math.Min(next, _wanted);
        Highest = Math.Max(Highest, Strength);
        _calmReadings = 0;
        _lastStepAt = now;
        _heldBackBy = null;
    }
}
