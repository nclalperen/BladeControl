using System.Runtime.InteropServices;
using BladeControl.Stress.Gpu;

namespace BladeControl.Stress;

/// <summary>
/// The laptop's NVIDIA card as its driver (NVML) knows it: which one it is, and how warm.
/// </summary>
/// <remarks>
/// It only reads, and nothing in NVML that changes a setting is even looked up here. The driver's
/// library stays open until the process ends, because a reading may still be under way.
/// </remarks>
internal sealed unsafe class NvidiaCard
{
    private const int Success = 0;
    private const uint ChipSensor = 0;

    // nvmlPciInfo_t in steps of four bytes: 16 of text, three numbers, the two that name the card,
    // 32 of text.
    private const int PciInfoLength = 17;
    private const int PciDeviceIdAt = 7;
    private const int PciSubSystemIdAt = 8;

    /// <summary>nvmlTemperature_t: its size, and version 1 in the highest byte.</summary>
    private const uint TemperatureVersion = 12 | (1 << 24);

    private readonly nint _handle;
    private readonly delegate* unmanaged<nint, Temperature*, int> _read;
    private readonly delegate* unmanaged<nint, uint, uint*, int> _readTheOldWay;

    private NvidiaCard(nint library, nint handle, GraphicsCardId id)
    {
        _handle = handle;
        Id = id;
        _read = (delegate* unmanaged<nint, Temperature*, int>)
            FunctionOrNull(library, "nvmlDeviceGetTemperatureV");
        _readTheOldWay = (delegate* unmanaged<nint, uint, uint*, int>)
            FunctionOrNull(library, "nvmlDeviceGetTemperature");
    }

    internal GraphicsCardId Id { get; }

    /// <summary>Finds the only card there is. May take seconds when it has to wake up.</summary>
    /// <exception cref="GraphicsLoadException">There is none, or more than one.</exception>
    internal static NvidiaCard Find()
    {
        // By its full path: a name alone would be looked for in the program's folder first.
        if (!NativeLibrary.TryLoad(
                Path.Combine(Environment.SystemDirectory, "nvml.dll"), out nint library))
        {
            throw new GraphicsLoadException("The driver of an NVIDIA graphics card was not found.");
        }

        Check(((delegate* unmanaged<int>)Function(library, "nvmlInit_v2"))());
        uint count;
        Check(((delegate* unmanaged<uint*, int>)Function(library, "nvmlDeviceGetCount_v2"))(&count));
        if (count != 1)
        {
            throw new GraphicsLoadException(count == 0
                ? "No NVIDIA graphics card was found."
                : "More than one NVIDIA graphics card was found.");
        }

        nint handle;
        Check(((delegate* unmanaged<uint, nint*, int>)
            Function(library, "nvmlDeviceGetHandleByIndex_v2"))(0, &handle));
        uint* pci = stackalloc uint[PciInfoLength];
        Check(((delegate* unmanaged<nint, uint*, int>)
            Function(library, "nvmlDeviceGetPciInfo_v3"))(handle, pci));
        return new NvidiaCard(
            library, handle, new GraphicsCardId(pci[PciDeviceIdAt], pci[PciSubSystemIdAt]));
    }

    /// <summary>The temperature of the chip, or null when the driver does not say.</summary>
    internal double? ReadCelsius()
    {
        if (_read is not null)
        {
            var temperature = new Temperature { Version = TemperatureVersion, Sensor = ChipSensor };
            if (_read(_handle, &temperature) == Success)
            {
                return temperature.Celsius;
            }
        }

        uint celsius;
        return _readTheOldWay is not null && _readTheOldWay(_handle, ChipSensor, &celsius) == Success
            ? celsius
            : null;
    }

    private static nint Function(nint library, string name) =>
        FunctionOrNull(library, name) is var function and not 0
            ? function
            : throw new GraphicsLoadException("The driver of the graphics card is too old.");

    private static nint FunctionOrNull(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out nint function) ? function : 0;

    private static void Check(int result)
    {
        if (result != Success)
        {
            throw new GraphicsLoadException(
                $"The driver of the graphics card reported an error ({result}).");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Temperature
    {
        internal uint Version;
        internal uint Sensor;
        internal int Celsius;
    }
}
