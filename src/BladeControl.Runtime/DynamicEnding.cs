namespace BladeControl.Runtime;

/// <summary>How BladeControl ended Dynamic by itself, without an emergency.</summary>
/// <param name="EndedAt">When it ended.</param>
/// <param name="EndedBecause"><see cref="Pause"/> is the only word so far.</param>
/// <remarks>The names and words are those of <see cref="FixedProtection"/>.</remarks>
public sealed record DynamicEnding(DateTimeOffset EndedAt, string EndedBecause)
{
    /// <inheritdoc cref="FixedProtection.Pause"/>
    public const string Pause = FixedProtection.Pause;
}
