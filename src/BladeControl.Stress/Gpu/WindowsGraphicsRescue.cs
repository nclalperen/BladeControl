using Microsoft.Win32;

namespace BladeControl.Stress.Gpu;

/// <summary>Whether Windows resets a graphics card that hangs.</summary>
public enum GraphicsRescueState
{
    /// <summary>Windows notices it. That is so unless somebody changed it.</summary>
    On,

    /// <summary><c>TdrLevel</c> is 0: Windows does nothing about it.</summary>
    Off,

    /// <summary>The setting could not be read or makes no sense.</summary>
    Unknown
}

/// <summary>Reads the setting <c>TdrLevel</c> of Windows. Never writes it.</summary>
/// <remarks>
/// Microsoft names the place, the kind and the values in "TDR registry keys", and says there that
/// programs should not change them.
/// </remarks>
public static class WindowsGraphicsRescue
{
    internal const string KeyPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    internal const string ValueName = "TdrLevel";

    /// <summary>Reads the setting of this machine.</summary>
    public static GraphicsRescueState Read() => Read(ReadFromWindows);

    /// <summary>One line for the user, or null when the rescue is on.</summary>
    public static string? Describe(GraphicsRescueState state) => state switch
    {
        GraphicsRescueState.On => null,
        GraphicsRescueState.Off =>
            "Windows does not reset a hanging graphics card on this computer (TdrLevel is 0).",
        _ => "It is not known whether Windows resets a hanging graphics card on this computer."
    };

    /// <param name="readValue">Takes the path of a key and the name of a value in it.</param>
    internal static GraphicsRescueState Read(Func<string, string, object?> readValue)
    {
        try
        {
            return readValue(KeyPath, ValueName) switch
            {
                null => GraphicsRescueState.On,
                0 => GraphicsRescueState.Off,
                1 or 2 or 3 => GraphicsRescueState.On,
                _ => GraphicsRescueState.Unknown
            };
        }
        catch (Exception exception) when (
            exception is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return GraphicsRescueState.Unknown;
        }
    }

    private static object? ReadFromWindows(string path, string name)
    {
        using RegistryKey localMachine = RegistryKey.OpenBaseKey(
            RegistryHive.LocalMachine,
            RegistryView.Registry64);
        using RegistryKey? key = localMachine.OpenSubKey(path, writable: false);
        return key?.GetValue(name);
    }
}
