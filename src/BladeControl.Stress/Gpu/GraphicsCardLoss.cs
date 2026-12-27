namespace BladeControl.Stress.Gpu;

/// <summary>Says in plain words why Windows took a card away. Codes from "DXGI_ERROR".</summary>
internal static class GraphicsCardLoss
{
    internal const int Removed = unchecked((int)0x887A0005);
    internal const int Hung = unchecked((int)0x887A0006);
    internal const int Reset = unchecked((int)0x887A0007);
    internal const int DriverError = unchecked((int)0x887A0020);

    /// <param name="code">What GetDeviceRemovedReason answers: 0 when the card is there.</param>
    internal static string? Describe(int code) => code switch
    {
        0 => null,
        Removed =>
            "The graphics card was taken away, for example by a driver update. The test has ended.",
        Hung or Reset => "Windows had to reset the graphics card. The test has ended.",
        DriverError => "The graphics card's driver reported a fault. The test has ended.",
        _ => $"The graphics card was lost (0x{code:X8}). The test has ended."
    };
}
