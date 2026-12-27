namespace BladeControl.Stress.Gpu;

/// <summary>Chooses the one card that may get the load, or says why there is none.</summary>
/// <remarks>
/// There is no second choice: not the first card of the list, not Intel's, not Windows' software
/// card. The load has to be on the card whose temperature is watched, or nobody would notice that
/// the loaded one gets hot.
/// </remarks>
internal static class GraphicsAdapterPicker
{
    internal const uint NvidiaVendorId = 0x10DE;

    /// <summary>The load itself takes about 200 MB; the rest is left for the desktop.</summary>
    internal const ulong LeastFreeMemory = 512UL * 1024 * 1024;

    /// <param name="watched">The card whose temperature is read.</param>
    /// <param name="reason">Why no card was chosen, as a sentence for the user, or null.</param>
    internal static GraphicsAdapter? Pick(
        IReadOnlyList<GraphicsAdapter> adapters,
        GraphicsCardId watched,
        out string? reason)
    {
        GraphicsAdapter[] found =
        [
            .. adapters.Where(adapter =>
                adapter.VendorId == NvidiaVendorId && !adapter.IsSoftware)
        ];

        reason = found switch
        {
            [] => "No NVIDIA graphics card was found.",
            [var only] when IdOf(only) != watched =>
                "The graphics card found is not the one whose temperature is watched.",
            [{ FreeMemory: < LeastFreeMemory }] =>
                "Less than 512 MB of graphics memory is free. Close other programs first.",
            [_] => null,
            _ => "More than one NVIDIA graphics card was found."
        };
        return reason is null ? found[0] : null;
    }

    private static GraphicsCardId IdOf(GraphicsAdapter adapter) =>
        new((adapter.DeviceId << 16) | adapter.VendorId, adapter.SubSystemId);
}
