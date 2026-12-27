using BladeControl.Razer;

namespace BladeControl.Runtime;

/// <summary>
/// The rules for reading the real fan speed: when a fan may be asked, what counts as a speed, and
/// what is known at the moment.
/// </summary>
/// <remarks>
/// <para>One exchange asks one fan. Both in one control cycle would often take longer than the
/// cycle has left, so the two halves of a reading come one after the other.</para>
/// <para>Without locks of its own: it is used only while the operation gate is held. The one
/// exception is <see cref="IsDue"/>, which says why.</para>
/// </remarks>
internal sealed class FanSpeedReader
{
    /// <summary>The least time between two questions, and between two readings of 0 / 0.</summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    /// <summary>
    /// An exchange that takes longer is too slow for the control cycle. A usual one was measured
    /// at about 30 ms.
    /// </summary>
    internal static readonly TimeSpan LongestExchange = TimeSpan.FromMilliseconds(60);

    /// <summary>
    /// How long after a try the next one comes, when somebody else had the gate after the cycle. A
    /// question for the status is over by then. Windows can make twice as much of it.
    /// </summary>
    internal static readonly TimeSpan BetweenTries = TimeSpan.FromMilliseconds(15);

    /// <summary>How many more tries there are after one cycle.</summary>
    internal const int MoreTries = 2;

    /// <summary>
    /// How long fan 1 waits for fan 2. The fans change by about 40 RPM a second, so later the two
    /// would not belong together.
    /// </summary>
    internal static readonly TimeSpan HalfCountsFor = TimeSpan.FromSeconds(6);

    /// <summary>
    /// How long a reading of 0 / 0 waits for the next one. The app looks every 10 seconds, and two
    /// that lie far apart are not in a row.
    /// </summary>
    internal static readonly TimeSpan ZeroCountsFor = TimeSpan.FromSeconds(60);

    /// <summary>How long nothing is asked after trouble.</summary>
    internal static readonly TimeSpan PauseLasts = TimeSpan.FromSeconds(30);

    private const int FailuresBeforeAPause = 3;

    /// <summary>These fans do not turn faster, so more is an error of the answer.</summary>
    private const int HighestRpm = 7000;

    private Half? _fan1;
    private Pair? _last;

    /// <summary>
    /// The reading of 0 / 0 that a second one would confirm. The laptop sometimes sends a question
    /// back as an answer without a value, which reads the same, so one alone says nothing.
    /// </summary>
    private Moment? _zero;
    private string? _whyNot = FanSpeed.NotReadYet;
    private int _failuresInARow;
    private TimeSpan? _lastAskedAt;
    private TimeSpan? _pausedUntil;

    /// <summary>True when fan 1 has answered and fan 2 is the next one to ask.</summary>
    internal bool WaitsForFan2 => _fan1 is not null;

    /// <summary>When the oldest of what is remembered was read, or null when nothing is.</summary>
    internal Moment? OldestReading
    {
        get
        {
            Moment? oldest = null;
            foreach (Moment? read in new[] { _last?.ReadAt, _fan1?.ReadAt, _zero })
            {
                if (read is { } at && !(oldest?.Steady <= at.Steady))
                {
                    oldest = at;
                }
            }

            return oldest;
        }
    }

    /// <summary>Whether a fan may be asked at this time, as far as the rules here say.</summary>
    /// <remarks>
    /// The only member that may be asked without the gate, and then only to decide whether a try is
    /// worth it. While a session runs, nobody but its loop writes the two times. If it has just
    /// ended, a look may be writing them at this moment. The answer can then be wrong but do no
    /// harm, because it is asked again once the gate is held.
    /// </remarks>
    internal bool IsDue(TimeSpan now) =>
        !(now < _pausedUntil) &&
        !(now - _lastAskedAt < Interval);

    /// <summary>Asks one fan, once. Never throws, whatever the question does.</summary>
    /// <param name="readFan">One exchange with the laptop. Returns RPM.</param>
    internal void Step(Func<RazerZone, int> readFan, IRuntimeClock clock)
    {
        // Before the question: a sleep in the middle of it then counts as one after the reading.
        var askedAt = new Moment(clock.MonotonicNow, clock.UtcNow);
        _lastAskedAt = askedAt.Steady;
        if (askedAt.Steady - _fan1?.ReadAt.Steady > HalfCountsFor)
        {
            _fan1 = null;
        }

        int? answer;
        bool isGood = false;
        try
        {
            answer = readFan(WaitsForFan2 ? RazerZone.Zone2 : RazerZone.Zone1);
        }
        catch (Exception)
        {
            // Of any kind. Cooling does not depend on this number, so nothing that goes wrong
            // here may reach the control loop, where it would end the session and lock.
            answer = null;
        }

        if (answer is { } rpm)
        {
            _failuresInARow = 0;
            isGood = TakeIn(rpm, askedAt);
        }
        else
        {
            _failuresInARow++;
            Refuse(FanSpeed.ReadFailed);
        }

        TimeSpan now = clock.MonotonicNow;
        bool isSlow = now - askedAt.Steady > LongestExchange;
        if (isSlow && isGood)
        {
            // Without a word of its own this would look as if nobody had asked.
            _whyNot = FanSpeed.TooSlow;
        }

        if (_failuresInARow == FailuresBeforeAPause || isSlow)
        {
            _failuresInARow = 0;
            _pausedUntil = now + PauseLasts;

            // Fan 2 would come too late for it.
            _fan1 = null;
        }
    }

    /// <summary>Forgets every speed, because the laptop has slept since.</summary>
    internal void Forget()
    {
        _last = null;
        _fan1 = null;
        _zero = null;
        _whyNot = FanSpeed.NotReadYet;
    }

    /// <summary>What the status says. The age is that of the older half.</summary>
    internal FanSpeed Describe(TimeSpan now) => new(
        _last?.Fan1Rpm,
        _last?.Fan2Rpm,
        (now - _last?.ReadAt.Steady)?.TotalSeconds,
        _whyNot);

    /// <returns>False when the speed cannot be true.</returns>
    private bool TakeIn(int rpm, Moment readAt)
    {
        if (rpm > HighestRpm)
        {
            Refuse(FanSpeed.OddValue);
            return false;
        }

        if (_fan1 is not { } fan1)
        {
            _fan1 = new Half(rpm, readAt);
            return true;
        }

        if ((fan1.Rpm == 0) != (rpm == 0))
        {
            // One fan stands still beside a turning one.
            Refuse(FanSpeed.OddValue);
            return false;
        }

        _fan1 = null;
        if (rpm != 0)
        {
            _zero = null;
        }
        else
        {
            TimeSpan? sinceZero = fan1.ReadAt.Steady - _zero?.Steady;
            if (sinceZero < Interval)
            {
                return true;
            }

            _zero = fan1.ReadAt;
            if (!(sinceZero <= ZeroCountsFor))
            {
                // The first one, or the one before is too old.
                return true;
            }
        }

        _last = new Pair(fan1.Rpm, rpm, fan1.ReadAt);
        _whyNot = null;
        return true;
    }

    /// <summary>The last good numbers stay. What had only begun is over.</summary>
    private void Refuse(string whyNot)
    {
        _fan1 = null;
        _zero = null;
        _whyNot = whyNot;
    }

    /// <summary>One moment on both clocks, which tell a sleep together.</summary>
    internal readonly record struct Moment(TimeSpan Steady, DateTimeOffset TimeOfDay);

    private readonly record struct Half(int Rpm, Moment ReadAt);

    private readonly record struct Pair(int Fan1Rpm, int Fan2Rpm, Moment ReadAt);
}
