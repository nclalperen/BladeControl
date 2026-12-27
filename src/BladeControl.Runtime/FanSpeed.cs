namespace BladeControl.Runtime;

/// <summary>How fast the fans really turn, as the service last read it.</summary>
/// <param name="Fan1Rpm">
/// The real speed of fan 1 at the last good reading, never the chosen one. Null when there was no
/// good reading yet, since the service started or the laptop woke.
/// </param>
/// <param name="Fan2Rpm">The same for fan 2.</param>
/// <param name="AgeSeconds">
/// How old that reading is. The service works it out from its steady clock when it answers. A
/// reading that was left out only lets it grow. Null when there is none.
/// </param>
/// <param name="WhyNot">
/// <see cref="NotReadYet"/>, <see cref="ReadFailed"/>, <see cref="OddValue"/> or
/// <see cref="TooSlow"/>. The numbers and their age are then still those of the last good reading.
/// Null when the last reading was good, also when a later one was only left out. A client must
/// accept words that it does not know.
/// </param>
public sealed record FanSpeed(
    int? Fan1Rpm = null,
    int? Fan2Rpm = null,
    double? AgeSeconds = null,
    string? WhyNot = null)
{
    /// <summary>Nothing was read since the service started or the laptop woke.</summary>
    public const string NotReadYet = "NotReadYet";

    /// <summary>The laptop gave no answer, one to another question, or a broken one.</summary>
    public const string ReadFailed = "ReadFailed";

    /// <summary>The laptop answered with speeds that cannot be true.</summary>
    public const string OddValue = "OddValue";

    /// <summary>The last answer took too long, so nothing is asked for a while.</summary>
    public const string TooSlow = "TooSlow";
}
