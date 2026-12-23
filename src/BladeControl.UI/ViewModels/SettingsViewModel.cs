using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// What BladeControl itself does when it starts and when a window is closed. The values are kept by
/// the shell, which saves them.
/// </summary>
public sealed class SettingsViewModel(
    ShellViewModel shell,
    RuntimeConnection connection,
    CancellationToken lifetime) : PageViewModel(
        connection,
        lifetime,
        "Settings",
        "Settings")
{
    public ShellViewModel Shell { get; } = shell;

    public IReadOnlyList<UiLaunchMode> LaunchModes { get; } = Enum.GetValues<UiLaunchMode>();

    public IReadOnlyList<CompactCloseBehavior> CloseBehaviors { get; } =
        Enum.GetValues<CompactCloseBehavior>();

    public string Version { get; } = string.Empty;

    public string ServiceVersion { get; } = string.Empty;

    public StatusTone ServiceVersionTone { get; }
}
