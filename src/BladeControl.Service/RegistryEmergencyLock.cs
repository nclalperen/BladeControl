using BladeControl.Runtime;
using Microsoft.Win32;

namespace BladeControl.Service;

/// <summary>Remembers an emergency in a registry key that Windows keeps only in memory.</summary>
/// <remarks>
/// Windows itself drops such a key when it restarts and keeps it across "Shut down" with fast
/// startup, which is what the app tells people. So nothing here has to know when Windows started,
/// and nothing has to be cleaned up.
/// </remarks>
internal sealed class RegistryEmergencyLock : IEmergencyLock
{
    private const string ReasonValueName = "Reason";

    private readonly RegistryHive _hive;
    private readonly string _path;

    internal RegistryEmergencyLock(RegistryHive hive, string path)
    {
        _hive = hive;
        _path = path;
    }

    /// <remarks>
    /// Not below SOFTWARE\BladeControl: that key would be created in memory too, and Windows
    /// then refuses to store anything lasting in it.
    /// </remarks>
    internal static RegistryEmergencyLock ForThisComputer() =>
        new(RegistryHive.LocalMachine, @"SOFTWARE\BladeControl.EmergencyLock");

    public string? Read()
    {
        using RegistryKey root = OpenRoot();
        using RegistryKey? key = root.OpenSubKey(_path);

        // The key alone is the lock, so one without a readable cause still counts.
        return key is null ? null : key.GetValue(ReasonValueName) as string ?? string.Empty;
    }

    public void Save(string reason)
    {
        using RegistryKey root = OpenRoot();
        using RegistryKey key = root.CreateSubKey(
            _path,
            writable: true,
            RegistryOptions.Volatile);
        key.SetValue(ReasonValueName, reason, RegistryValueKind.String);
    }

    private RegistryKey OpenRoot() => RegistryKey.OpenBaseKey(_hive, RegistryView.Registry64);
}
