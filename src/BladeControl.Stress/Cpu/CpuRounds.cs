namespace BladeControl.Stress.Cpu;

/// <summary>Turns a strength into work and pauses: short rounds, each with its share of work.</summary>
/// <remarks>
/// Fewer threads would be no weaker load, because the cores that are left only run faster.
/// </remarks>
internal static class CpuRounds
{
    /// <summary>
    /// Work and pause together. Also the longest pause, so a changed strength counts after this
    /// time at the latest.
    /// </summary>
    internal static readonly TimeSpan Length = TimeSpan.FromMilliseconds(40);

    /// <summary>
    /// How long a thread has to pause from now on before it looks again. Zero means work.
    /// </summary>
    /// <param name="now">Time since the start, the same for all threads.</param>
    /// <param name="shift">How far this thread is ahead of the common round.</param>
    /// <param name="strength">From 0 to 100.</param>
    internal static TimeSpan PauseAt(TimeSpan now, TimeSpan shift, int strength)
    {
        if (strength <= 0)
        {
            return Length;
        }

        long at = (now.Ticks + shift.Ticks) % Length.Ticks;
        long work = Length.Ticks * strength / LoadPermission.FullStrength;
        return at < work ? TimeSpan.Zero : TimeSpan.FromTicks(Length.Ticks - at);
    }
}
