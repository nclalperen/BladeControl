namespace BladeControl.Runtime;

/// <summary>How fast the fans really turn, as the service last read it.</summary>
/// <param name="Fan1Rpm">
/// The real speed of fan 1 at the last good reading, never the chosen one. Null when there was no
/// good reading yet.
/// </param>
/// <param name="Fan2Rpm">The same for fan 2.</param>
/// <param name="AgeSeconds">
/// How old that reading is. The service works it out from its steady clock when it answers. A
/// reading that was left out only lets it grow. Null when there was no good reading yet.
/// </param>
/// <param name="WhyNot">
/// A fixed word for why the last reading failed. The numbers and their age are then still those of
/// the last good one. Null when it did not fail, also when a reading was only left out.
/// </param>
public sealed record FanSpeed(
    int? Fan1Rpm = null,
    int? Fan2Rpm = null,
    double? AgeSeconds = null,
    string? WhyNot = null);
