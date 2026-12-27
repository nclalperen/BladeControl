using Microsoft.Win32;

namespace BladeControl.Service;

/// <summary>Remembers whether the record is wanted, across restarts and updates.</summary>
internal sealed class RecordSwitch
{
    private const string ValueName = "Record";

    private readonly RegistryHive _hive;
    private readonly string _path;

    internal RecordSwitch(RegistryHive hive, string path)
    {
        _hive = hive;
        _path = path;
    }

    internal static RecordSwitch ForThisComputer() =>
        new(RegistryHive.LocalMachine, @"SOFTWARE\BladeControl");

    /// <param name="build">
    /// The build that runs. Until somebody has chosen, a test build writes the record and a release
    /// does not.
    /// </param>
    internal bool Read(string build)
    {
        using RegistryKey root = OpenRoot();
        using RegistryKey? key = root.OpenSubKey(_path);
        return key?.GetValue(ValueName) is int chosen ? chosen != 0 : IsTestBuild(build);
    }

    internal void Save(bool on)
    {
        using RegistryKey root = OpenRoot();
        using RegistryKey key = root.CreateSubKey(_path, writable: true);
        key.SetValue(ValueName, on ? 1 : 0, RegistryValueKind.DWord);
    }

    /// <summary>True for "0.2.1-test+abc" and false for "0.2.1+abc": a commit can hold a hyphen.</summary>
    internal static bool IsTestBuild(string build) => build.Split('+')[0].Contains('-');

    private RegistryKey OpenRoot() => RegistryKey.OpenBaseKey(_hive, RegistryView.Registry64);
}
