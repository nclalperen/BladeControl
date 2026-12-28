namespace BladeControl.Stress;

/// <summary>Whether this version puts load on graphics cards at all.</summary>
/// <remarks>
/// It does not. In the first session on a real laptop, on 29 December 2026, the card heated the
/// processor through the cooling they share, and the processor jumped from 88 to 98 °C between two
/// readings. Before the load comes back, a hot processor has to lower the card's load, and the
/// session has to be repeated.
/// </remarks>
public static class GraphicsLoadSwitch
{
    /// <summary>The one place to change. The command, the child and the last door ask here.</summary>
    public static bool IsOff => true;

    /// <summary>What everybody hears who asks for it. The app says the same.</summary>
    public const string WhyOff = "Load on the graphics card is switched off in this version.";
}
