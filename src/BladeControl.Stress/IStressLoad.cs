namespace BladeControl.Stress;

/// <summary>Load on one part of the laptop: the processor or the graphics card.</summary>
/// <remarks>
/// <para>A load knows nothing about temperatures. It works only while somebody keeps allowing it,
/// and every permission runs out after one second, so it falls to nothing by itself when the one
/// who watches the heat hangs. The deadline is its only rule about time besides that.</para>
/// <para>One object is good for one run. <see cref="LoadPermission"/> holds the rules about the
/// permission and the deadline for every kind of load.</para>
/// </remarks>
public interface IStressLoad : IDisposable
{
    /// <summary>
    /// Why this machine cannot carry the load, as a sentence for the user, or null when it can.
    /// </summary>
    /// <remarks>To be asked before <see cref="Start"/>. It makes no load.</remarks>
    string? WhyNotPossible();

    /// <summary>
    /// Makes the load ready at strength 0. It does no work before the first <see cref="Allow"/>.
    /// </summary>
    /// <param name="deadline">
    /// How long from now the load may exist. It ends by itself then, whatever is still allowed.
    /// </param>
    /// <exception cref="InvalidOperationException">It was started before.</exception>
    void Start(TimeSpan deadline);

    /// <summary>
    /// Allows load for one second from now, and replaces what was allowed before.
    /// </summary>
    /// <remarks>
    /// In force within 0.1 seconds. Without a new call the load is back at 0 when the second is
    /// over; a later call brings it back. Before the start, after a stop and after the deadline a
    /// call changes nothing.
    /// </remarks>
    /// <param name="strength">From 0, no work, to 100, all that the load can do.</param>
    void Allow(int strength);

    /// <summary>Tells the load to end for good. Returns at once and may be called repeatedly.</summary>
    void RequestStop();

    /// <summary>
    /// Waits until nothing of the load is left, and says whether that is so.
    /// </summary>
    /// <remarks>
    /// It only waits, and does not ask the load to stop. A load that was never started is gone.
    /// </remarks>
    bool WaitUntilGone(TimeSpan atMost);

    /// <summary>What the load has done so far. Never waits for the load.</summary>
    StressLoadReport Report { get; }
}

/// <summary>What a load says about itself at one moment.</summary>
/// <param name="SinceLastWork">
/// How long ago the last piece of work was finished, or null when there was none yet. At strength 0
/// it grows without anything being wrong.
/// </param>
/// <param name="WorkDone">
/// How many pieces of work were finished since the start. Each kind of load has pieces of its own
/// size, so the number only says whether it goes on.
/// </param>
/// <param name="Fault">
/// What went wrong, as a sentence for the user, a wrong result included, or null. After a fault the
/// load ends by itself, and the fault stays.
/// </param>
public sealed record StressLoadReport(TimeSpan? SinceLastWork, long WorkDone, string? Fault);
