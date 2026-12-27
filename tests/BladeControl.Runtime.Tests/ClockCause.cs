using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace BladeControl.Runtime.Tests;

internal enum Happening : byte
{
    None,
    Press,
    Heat,
    Count,
    Wait,
    StepEndedWait,
    WaitEndedAlone,
    WaitCancelled,
    Read,
    Look,
    LoopBegan,
    LoopEnded
}

/// <summary>
/// Remembers in which order the test, the clock and the loop did what. For checking only.
/// </summary>
/// <remarks>
/// Every entry gets its place in one line of all threads. Text is made only after a failure, or
/// once all tests are over.
/// </remarks>
internal sealed class ClockCause
{
#if REPAIRED_CLOCK
    internal const string Clock = "Repaired";
#else
    internal const string Clock = "Old";
#endif

    /// <summary>Hot, as the tests set it.</summary>
    internal const double Hot = 91;

    /// <summary>The file that gets one line for every failure and for every passed look.</summary>
    internal static readonly string? File =
        Environment.GetEnvironmentVariable("CLOCK_CAUSE_FILE");

    private static readonly AsyncLocal<int> LoopNow = new();
    private static readonly List<string> Passed = [];
    private readonly Entry[] _entries = new Entry[1024];
    private int _used;

    internal int Used => Math.Min(Volatile.Read(ref _used), _entries.Length);

    /// <summary>What runs from here on belongs to this loop.</summary>
    internal static void IsLoop(int number) => LoopNow.Value = number;

    internal int Add(Happening what, double value = 0)
    {
        int index = Interlocked.Increment(ref _used) - 1;
        if (index < _entries.Length)
        {
            ref Entry entry = ref _entries[index];
            entry.At = Stopwatch.GetTimestamp();
            entry.Value = value;
            entry.Loop = LoopNow.Value;
            entry.What = what;
        }

        return index;
    }

    internal int Last(Happening what, int before)
    {
        for (int index = Math.Min(before, Used) - 1; index >= 0; index--)
        {
            if (What(index) == what)
            {
                return index;
            }
        }

        return -1;
    }

    internal int CountOf(Happening what, int before = int.MaxValue)
    {
        int count = 0;
        int end = Math.Min(before, Used);
        for (int index = 0; index < end; index++)
        {
            count += What(index) == what ? 1 : 0;
        }

        return count;
    }

    /// <summary>How many waits have begun and not ended.</summary>
    internal int OpenWaits() =>
        CountOf(Happening.Wait) -
        CountOf(Happening.StepEndedWait) -
        CountOf(Happening.WaitEndedAlone) -
        CountOf(Happening.WaitCancelled);

    /// <summary>Whether the loop has read the sensors between the two places.</summary>
    /// <param name="ended">Only if the cycle of this reading is over: its loop waited again.</param>
    internal bool HasRead(int from, int to, bool hot, bool ended)
    {
        to = Math.Min(to, Used);
        for (int index = Math.Max(from, 0); index < to; index++)
        {
            if (What(index) != Happening.Read ||
                _entries[index].Loop == 0 ||
                (hot && _entries[index].Value != Hot))
            {
                continue;
            }

            if (!ended)
            {
                return true;
            }

            for (int next = index + 1; next < to; next++)
            {
                if (What(next) == Happening.Wait &&
                    _entries[next].Loop == _entries[index].Loop)
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal bool HasShortWait(int from, int to)
    {
        for (int index = Math.Max(from, 0); index < Math.Min(to, Used); index++)
        {
            if (What(index) == Happening.Wait && IsShort(index))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The count that the last step of the test went by, and how many waits had begun.</summary>
    internal (int Read, int Begun) LastCount(int before)
    {
        int count = Last(Happening.Count, before);
        return count < 0 ? (0, 0) : ((int)_entries[count].Value, CountedWaits(count));
    }

    /// <summary>The waits between the two places, each with its length and with what ended it.</summary>
    internal string DescribeWaits(int from, int to)
    {
        var text = new StringBuilder();
        for (int index = Math.Max(from, 0); index < to; index++)
        {
            if (What(index) != Happening.Wait)
            {
                continue;
            }

            string end = "still waiting at the look";
            for (int next = index + 1; next < to; next++)
            {
                if (_entries[next].Loop == _entries[index].Loop &&
                    What(next) is Happening.StepEndedWait or
                        Happening.WaitEndedAlone or Happening.WaitCancelled)
                {
                    end = What(next) switch
                    {
                        Happening.StepEndedWait => "ended by the step",
                        Happening.WaitEndedAlone => "passed by itself, not counted",
                        _ => "cancelled"
                    };
                    break;
                }
            }

            _ = text.Append(text.Length == 0 ? "" : ", ").Append(CultureInfo.InvariantCulture,
                $"no. {CountedWaits(index + 1)} of {_entries[index].Value:0.###} ms ({end})");
        }

        return text.Length == 0 ? "none" : text.ToString();
    }

    /// <summary>Everything between the two places, with the time to the look in microseconds.</summary>
    internal string DescribeAll(int from, int to)
    {
        var text = new StringBuilder();
        long look = _entries[Math.Min(to, Used) - 1].At;
        for (int index = Math.Max(from, 0); index < Math.Min(to, Used); index++)
        {
            Happening what = What(index);
            ref Entry entry = ref _entries[index];
            double at = (entry.At - look) * 1e6 / Stopwatch.Frequency;
            string who = entry.Loop == 0 ? "test" : $"loop{entry.Loop}";
            _ = text.Append(text.Length == 0 ? "" : "; ").Append(CultureInfo.InvariantCulture,
                $"{at:0} {who} {what}");
            if (what is Happening.Count or Happening.Wait or Happening.StepEndedWait or
                Happening.WaitEndedAlone or Happening.WaitCancelled or Happening.Read)
            {
                _ = text.Append(CultureInfo.InvariantCulture, $" {entry.Value:0.###}");
            }
        }

        return Volatile.Read(ref _used) > _entries.Length ? $"RECORD FULL; {text}" : text.ToString();
    }

    internal static void Write(string line)
    {
        if (File is null)
        {
            Console.WriteLine(line);
        }
        else
        {
            System.IO.File.AppendAllText(File, line + Environment.NewLine);
        }
    }

    internal static void KeepPassed(string line)
    {
        lock (Passed)
        {
            Passed.Add(line);
        }
    }

    internal static void WritePassed()
    {
        lock (Passed)
        {
            if (File is not null && Passed.Count > 0)
            {
                System.IO.File.AppendAllLines(File, Passed);
            }

            Passed.Clear();
        }
    }

    private int CountedWaits(int before)
    {
        int count = 0;
        for (int index = 0; index < Math.Min(before, Used); index++)
        {
            if (What(index) == Happening.Wait)
            {
#if REPAIRED_CLOCK
                count += IsShort(index) ? 0 : 1;
#else
                count++;
#endif
            }
        }

        return count;
    }

    private bool IsShort(int index) =>
        _entries[index].Value == FanSpeedReader.BetweenTries.TotalMilliseconds;

    /// <summary>An entry has its place a moment before it has its content.</summary>
    private Happening What(int index)
    {
        var spin = new SpinWait();
        Happening what;
        while ((what = _entries[index].What) == Happening.None)
        {
            spin.SpinOnce();
        }

        return what;
    }

    private struct Entry
    {
        internal long At;
        internal double Value;
        internal int Loop;
        internal volatile Happening What;
    }
}
