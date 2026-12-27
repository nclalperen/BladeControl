namespace BladeControl.Stress;

/// <summary>The one place where the load on the graphics card joins.</summary>
/// <remarks>
/// It is built on a branch of its own. Until it is here, every test with load on the graphics card
/// is refused, a dry run too. The join fills in these four and changes nothing else.
/// </remarks>
internal static class GraphicsJoin
{
    /// <summary>
    /// Whether Windows would not free a graphics card that hangs. Null is not known, and refuses.
    /// </summary>
    internal static bool? IsRescueOff() => null;

    /// <summary>Why there can be no load on this graphics card, or null when there can be.</summary>
    internal static string? WhyNoCard() =>
        "This version of BladeControl has no load for graphics cards.";

    /// <summary>Makes the load, ready to be started by the guard.</summary>
    internal static IStressLoad CreateLoad() => throw new NotSupportedException(WhyNoCard());

    /// <summary>The guard's own look at the graphics card, or null without one.</summary>
    internal static IGpuThermometer? CreateThermometer() => null;
}
