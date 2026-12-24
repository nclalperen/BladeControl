using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// What BladeControl itself does when it starts and when a window is closed. The values are kept by
/// the shell, which saves them.
/// </summary>
public sealed class SettingsViewModel(
    ShellViewModel shell,
    RuntimeConnection connection,
    AppVersion appVersion,
    CancellationToken lifetime) : PageViewModel(
        connection,
        lifetime,
        "Settings",
        "Settings")
{
    private readonly AppVersion _appVersion = appVersion;
    private VersionCheck _check = VersionCheck.For(appVersion, connection);

    public ShellViewModel Shell { get; } = shell;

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
    }
}
