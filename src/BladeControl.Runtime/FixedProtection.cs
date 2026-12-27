namespace BladeControl.Runtime;

/// <summary>What the runtime does about the temperatures while Fixed is on.</summary>
/// <param name="IsWatching">
/// True while Fixed is on and its temperatures are watched. False before that, after it, and when
/// Fixed only may be on.
/// </param>
/// <param name="ChosenFan1Rpm">
/// The speed the user chose for fan 1, also while heat holds the fans up. A new one stands here at
/// once. Null when Fixed is not watched.
/// </param>
/// <param name="ChosenFan2Rpm">The same for fan 2.</param>
/// <param name="RaisedToRpm">5000 while heat holds the fans up, otherwise null.</param>
/// <param name="RaisedBecause">
/// <see cref="Cpu"/>, <see cref="Gpu"/> or <see cref="Both"/> while the fans are raised.
/// </param>
/// <param name="EndedAt">
/// When BladeControl ended Fixed without locking fan control, until the next Fixed, Firmware or Dynamic.
/// Null when the user ended it.
/// </param>
/// <param name="EndedBecause">
/// <see cref="Heat"/>, <see cref="Emergency"/>, <see cref="Pause"/> or <see cref="OutsideChange"/>,
/// together with it.
/// </param>
public sealed record FixedProtection(
    bool IsWatching,
    int? ChosenFan1Rpm = null,
    int? ChosenFan2Rpm = null,
    int? RaisedToRpm = null,
    string? RaisedBecause = null,
    DateTimeOffset? EndedAt = null,
    string? EndedBecause = null)
{
    public const string Cpu = "CPU";
    public const string Gpu = "GPU";
    public const string Both = "Both";

    /// <summary>The fans had to be raised too often.</summary>
    public const string Heat = "Heat";

    /// <summary>
    /// The CPU stayed at its emergency limit, or the GPU reached one of its own. The laptop got the
    /// fans at once, and nothing is locked. By default only Fixed ends like this, and the same heat in
    /// Dynamic locks.
    /// </summary>
    public const string Emergency = "Emergency";

    /// <summary>The laptop slept, or BladeControl was interrupted in another way.</summary>
    public const string Pause = "Pause";

    /// <summary>The mode or a level was changed outside BladeControl.</summary>
    public const string OutsideChange = "OutsideChange";
}
