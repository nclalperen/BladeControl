using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// What BladeControl itself does when it starts and when a window is closed. The values are kept by
/// the shell, which saves them.
/// </summary>
public sealed class SettingsViewModel : PageViewModel
{
    private readonly AppVersion _appVersion;
    private VersionCheck _check;

    public SettingsViewModel(
        ShellViewModel shell,
        RuntimeConnection connection,
        AppVersion appVersion,
        CancellationToken lifetime)
        : base(connection, lifetime, "Settings", "Settings")
    {
        _appVersion = appVersion;
        _check = VersionCheck.For(appVersion, connection);
        Shell = shell;
        Record = new RecordViewModel(connection, appVersion, Announce, lifetime);
    }

    public ShellViewModel Shell { get; }

    /// <summary>The switch of the service's record.</summary>
    public RecordViewModel Record { get; }

    public IReadOnlyList<UiLaunchMode> LaunchModes { get; } = Enum.GetValues<UiLaunchMode>();

    public IReadOnlyList<CompactCloseBehavior> CloseBehaviors { get; } =
        Enum.GetValues<CompactCloseBehavior>();

    /// <summary>The app with its version.</summary>
    public string Version => _check.App;

    /// <summary>Whether the running service is the same version, and what to do if it is not.</summary>
    public string ServiceVersion => _check.Service;

    public StatusTone ServiceVersionTone => _check.Tone;

    public override void Refresh()
    {
        VersionCheck check = VersionCheck.For(_appVersion, Connection);
        if (check != _check)
        {
            _check = check;
            RaiseAll(nameof(Version), nameof(ServiceVersion), nameof(ServiceVersionTone));
        }

        Record.Refresh();
    }
}
