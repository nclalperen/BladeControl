using Microsoft.Win32;

namespace BladeControl.Stress.Gpu;

/// <summary>Whether Windows resets a graphics card that hangs.</summary>
public enum GraphicsRescueState
{
    /// <summary>It does. That is so unless somebody changed it.</summary>
    On,

    /// <summary>It does not: it ignores the card or stops with a blue screen.</summary>
    Off,

    /// <summary>The settings could not be read or do not say it clearly.</summary>
    Unknown
}

/// <summary>
/// Reads the settings <c>TdrLevel</c> and <c>TdrDebugMode</c> of Windows. Never writes them.
/// </summary>
/// <remarks>
/// Microsoft names the place, the kind and the values in "TDR registry keys", and says there that
/// programs should not change them.
/// </remarks>
public static class WindowsGraphicsRescue
{
    internal const string KeyPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    internal const string LevelName = "TdrLevel";
    internal const string DebugModeName = "TdrDebugMode";

    /// <summary>Reads the settings of this machine.</summary>
    public static GraphicsRescueState Read() => Read(ReadFromWindows);

    /// <summary>One line for the user, or null when the rescue is on.</summary>
    public static string? Describe(GraphicsRescueState state) => state switch
    {
        GraphicsRescueState.On => null,
        GraphicsRescueState.Off =>
            "Windows does not reset a hanging graphics card on this computer (TdrLevel, TdrDebugMode). "
            + "After a change of these settings Windows has to be restarted.",
        _ => "It is not known whether Windows resets a hanging graphics card on this computer."
    };

    /// <param name="readValue">Takes the path of a key and the name of a value in it.</param>
    internal static GraphicsRescueState Read(Func<string, string, object?> readValue)
    {
        try
        {
            // 0 detects nothing, 1 ends in a blue screen, and 2 was never built.
            GraphicsRescueState level = readValue(KeyPath, LevelName) switch
            {
                null or 3 => GraphicsRescueState.On,
                0 or 1 or 2 => GraphicsRescueState.Off,
                _ => GraphicsRescueState.Unknown
            };

            // 1 ignores every hang. 0 stops for a debugger first, and nobody says what happens
            // without one.
            GraphicsRescueState mode = readValue(KeyPath, DebugModeName) switch
            {
                null or 2 or 3 => GraphicsRescueState.On,
                1 => GraphicsRescueState.Off,
                _ => GraphicsRescueState.Unknown
            };

            if (level == GraphicsRescueState.Off || mode == GraphicsRescueState.Off)
            {
                return GraphicsRescueState.Off;
            }

            return level == GraphicsRescueState.On ? mode : level;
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
