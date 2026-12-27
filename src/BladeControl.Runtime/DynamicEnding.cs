namespace BladeControl.Runtime;

/// <summary>How BladeControl ended Dynamic by itself, without an emergency.</summary>
/// <param name="EndedAt">When it ended.</param>
/// <param name="EndedBecause">
/// <see cref="Pause"/> or <see cref="OutsideChange"/>. <see cref="Emergency"/> only where heat does
/// not lock Dynamic, and by default it does.
/// </param>
/// <remarks>The names and words are those of <see cref="FixedProtection"/>.</remarks>
public sealed record DynamicEnding(DateTimeOffset EndedAt, string EndedBecause)
{
    /// <inheritdoc cref="FixedProtection.Pause"/>
    public const string Pause = FixedProtection.Pause;

    /// <inheritdoc cref="FixedProtection.OutsideChange"/>
    public const string OutsideChange = FixedProtection.OutsideChange;

    /// <inheritdoc cref="FixedProtection.Emergency"/>
    public const string Emergency = FixedProtection.Emergency;
}
