namespace BladeControl.Stress.Gpu;

/// <summary>
/// Names one kind of graphics card the way NVML does, in <c>nvmlPciInfo_t</c>: the device in the
/// upper 16 bits and its maker in the lower 16.
/// </summary>
/// <param name="PciDeviceId">For example 0x275710DE.</param>
/// <param name="PciSubSystemId">For example 0x30061A58.</param>
public readonly record struct GraphicsCardId(uint PciDeviceId, uint PciSubSystemId);

/// <summary>One graphics card as Windows lists it.</summary>
/// <param name="Key">Windows' number for the card, which holds until Windows restarts.</param>
/// <param name="FreeMemory">
/// How many bytes of its own memory this program may still use, or null when Windows does not say.
/// </param>
internal sealed record GraphicsAdapter(
    string Name,
    uint VendorId,
    uint DeviceId,
    uint SubSystemId,
    bool IsSoftware,
    long Key,
    ulong? FreeMemory);
