using System.Globalization;

namespace BladeControl.Runtime;

/// <summary>
/// Turns the times in which BladeControl did not run into one line for the event list.
/// </summary>
/// <remarks>
/// <para>Only a report. What a standstill excuses is decided by <see cref="StandstillWatch"/>,
/// with numbers of its own.</para>
/// <para>A sleeping laptop may let a service run for a second now and then, all night. So a line
/// is written only once BladeControl has run for a while again, and counts all that came before.
/// </para>
/// <para>It takes no lock, because only the beat asks it.</para>
/// </remarks>
internal sealed class StandstillReport
{
    /// <summary>Shorter ones are not counted.</summary>
    internal static readonly TimeSpan Shortest = TimeSpan.FromSeconds(2);

    /// <summary>The line is written after this long without another.</summary>
    internal static readonly TimeSpan QuietFor = TimeSpan.FromSeconds(5);

    private (TimeSpan At, DateTimeOffset TimeOfDay)? _lastBeat;
    private int _count;
    private TimeSpan _together;
    private TimeSpan _longest;
    private DateTimeOffset _from;
    private DateTimeOffset _to;
    private TimeSpan _lastEnd;

    /// <returns>The line to write now, or null.</returns>
    internal string? Beat(TimeSpan now, DateTimeOffset timeOfDay)
    {
        string? line = null;
        if (_lastBeat is { } last)
        {
            // Between two beats lies one interval in which nothing stands still.
            TimeSpan stoodStill = now - last.At - StandstillWatch.BeatInterval;
            if (stoodStill >= Shortest)
            {
                if (_count == 0)
                {
                    _from = last.TimeOfDay;
                }

                _count++;
                _together += stoodStill;
                _longest = stoodStill > _longest ? stoodStill : _longest;
                _to = timeOfDay;
                _lastEnd = now;
            }
            else if (_count > 0 && now - _lastEnd >= QuietFor)
            {
                line = Describe();
                _count = 0;
                _together = TimeSpan.Zero;
                _longest = TimeSpan.Zero;
            }
        }

        _lastBeat = (now, timeOfDay);
        return line;
    }

    private string Describe()
    {
        string between = $"from {InWords(_from)} to {InWords(_to)}";
        return _count == 1
            ? $"BladeControl did not run for {LockExcuse.InWords(_longest)}, {between}."
            : $"BladeControl did not run {_count} times, {between}: " +
                $"{LockExcuse.InWords(_together)} together, " +
                $"{LockExcuse.InWords(_longest)} at the longest.";
    }

    /// <summary>The time on this computer's clock, as the app shows it next to the line.</summary>
    private static string InWords(DateTimeOffset time) =>
        time.ToLocalTime().ToString("d MMM HH:mm:ss", CultureInfo.InvariantCulture);
}
