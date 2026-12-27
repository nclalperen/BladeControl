namespace BladeControl.Stress.Gpu;

/// <summary>Decides how large the next piece of work for the card is.</summary>
/// <remarks>
/// A long piece makes the desktop stutter and delays the stop. How long one takes is only known
/// afterwards, so it begins small and follows the measured times.
/// </remarks>
internal sealed class PieceSizer(int mostGroups)
{
    internal const int FirstGroups = 64;

    internal static readonly TimeSpan Aim = TimeSpan.FromMilliseconds(10);
    internal static readonly TimeSpan TooLong = TimeSpan.FromMilliseconds(20);
    internal static readonly TimeSpan FarTooLong = TimeSpan.FromMilliseconds(100);

    /// <summary>The next piece, in groups of 64 threads.</summary>
    internal int Groups { get; private set; } = Math.Min(FirstGroups, mostGroups);

    /// <summary>How often the pieces became smaller.</summary>
    internal int Shrinks { get; private set; }

    /// <summary>
    /// Begins small again. A card that had a rest runs slower at first. A size that is smaller
    /// already stays, or a card that is far too slow would never be noticed.
    /// </summary>
    internal void StartSmall() => Set(Math.Min(FirstGroups, Groups));

    /// <summary>Takes in how long a piece took.</summary>
    /// <param name="isOld">
    /// Whether it was handed over before the pieces last became smaller. It says nothing about the
    /// new size then, so it may make them smaller still, but never larger.
    /// </param>
    /// <exception cref="GraphicsLoadException">Even the smallest piece takes far too long.</exception>
    internal void Finished(int groups, TimeSpan took, bool isOld = false)
    {
        if (took > FarTooLong && groups == 1)
        {
            throw new GraphicsLoadException(
                "The graphics card is too busy or too slow for the test. The test has ended.");
        }

        if (took > TooLong)
        {
            // Two pieces can wait, so this one may be older than the last decision: never larger.
            int smaller = took > FarTooLong ? Math.Min(FirstGroups, groups / 2) : groups / 2;
            Set(Math.Max(1, Math.Min(Groups, smaller)));
            return;
        }

        double fitting = took > TimeSpan.Zero ? groups * (Aim / took) : double.MaxValue;
        int next = (int)Math.Clamp(fitting, 1, Math.Min(mostGroups, groups * 2L));
        Set(isOld ? Math.Min(Groups, next) : next);
    }

    private void Set(int groups)
    {
        if (groups < Groups)
        {
            Shrinks++;
        }

        Groups = groups;
    }
}
