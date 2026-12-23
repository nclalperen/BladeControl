namespace BladeControl.Runtime;

/// <summary>A time in which BladeControl itself did not run.</summary>
internal readonly record struct Standstill(TimeSpan Start, TimeSpan End)
{
    internal TimeSpan Duration => End - Start;
}

/// <summary>
/// Knows when BladeControl stood still, from the gaps in a beat of its own.
/// </summary>
/// <remarks>
/// <para>When the laptop sleeps, or is too busy to let BladeControl run, a reading or a command
/// can be cut in two. What comes back then looks like a failure and is none. Only this process
/// can tell: a sensor or a driver that is slow does not keep the beat from going on.</para>
/// <para>It does not ask why. A sleep and a crowded computer look the same from here, and are
/// treated the same.</para>
/// <para>This only counts. The beat itself comes from <see cref="IRuntimeClock.StartBeat"/>, and
/// all times are those of its running clock.</para>
/// </remarks>
internal sealed class StandstillWatch
{
    internal static readonly TimeSpan BeatInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>A longer time without a beat is a standstill.</summary>
    /// <remarks>
    /// The slowest reading that was recorded took 0.77 s, so one standstill makes a reading
    /// older than the two seconds it may have only if it lasts more than about 1.2 s.
    /// </remarks>
    internal static readonly TimeSpan LongestGap = TimeSpan.FromMilliseconds(500);

    /// <summary>For how long after its end a standstill can still be the cause of trouble.</summary>
    /// <remarks>
    /// By then everything that BladeControl asks has been asked once: the regular check comes
    /// every five seconds, and the second look at the GPU limits with the third one at the
    /// latest.
    /// </remarks>
    internal static readonly TimeSpan CountsFor = TimeSpan.FromSeconds(15);

    private const int Remembered = 8;

    private readonly object _sync = new();
    private readonly Queue<Standstill> _recent = new(Remembered);
    private TimeSpan? _lastBeat;

    internal void Beat(TimeSpan now)
    {
        lock (_sync)
        {
            if (Open(now) is { } over)
            {
                if (_recent.Count == Remembered)
                {
                    _ = _recent.Dequeue();
                }

                _recent.Enqueue(over);
            }

            _lastBeat = now;
        }
    }

    /// <summary>
    /// The longest standstill that can be the cause of trouble which began at
    /// <paramref name="troubleBegan"/> and is found now, or null when there was none.
    /// </summary>
    /// <remarks>
    /// The time since the last beat counts too. A reading may be judged before the first beat
    /// after waking.
    /// </remarks>
    internal Standstill? Find(TimeSpan troubleBegan, TimeSpan now)
    {
        lock (_sync)
        {
            Standstill? longest = Open(now);
            foreach (Standstill item in _recent)
            {
                if (item.End >= troubleBegan - CountsFor &&
                    !(longest?.Duration >= item.Duration))
                {
                    longest = item;
                }
            }

            return longest;
        }
    }

    private Standstill? Open(TimeSpan now) =>
        _lastBeat is { } last && now - last > LongestGap
            ? new Standstill(last, now)
            : null;
}

/// <summary>Beats on a thread of its own, from its creation until it is disposed.</summary>
/// <remarks>
/// Its own, because the control loop waits for sensors and the thread pool may be busy: neither
/// may look like a standstill. With normal priority, so that a computer too crowded for
/// BladeControl counts as one.
/// </remarks>
internal sealed class BeatThread : IDisposable
{
    private readonly ManualResetEvent _end = new(false);
    private readonly Thread _thread;

    internal BeatThread(TimeSpan interval, Action beat)
    {
        _thread = new Thread(() =>
        {
            do
            {
                beat();
            }
            while (!_end.WaitOne(interval));
        })
        {
            IsBackground = true,
            Name = "BladeControl beat"
        };
        _thread.Start();
    }

    /// <summary>Returns when the thread is gone.</summary>
    public void Dispose()
    {
        _ = _end.Set();
        _thread.Join();
        _end.Dispose();
    }
}
