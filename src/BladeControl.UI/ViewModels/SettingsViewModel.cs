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
    private bool _isWindowOnScreen;

    public SettingsViewModel(
        ShellViewModel shell,
        RuntimeConnection connection,
        AppVersion appVersion,
        CancellationToken lifetime,
        IRecordFolder? recordFolder = null,
        Action<string>? copyToClipboard = null)
        : base(connection, lifetime, "Settings", "Settings")
    {
        _appVersion = appVersion;
        _check = VersionCheck.For(appVersion, connection);
        Shell = shell;
        Record = new RecordViewModel(
            connection,
            appVersion,
            recordFolder,
            copyToClipboard,
            Announce,
            lifetime);
        connection.TimePassed += OnTimePassed;
    }

    public ShellViewModel Shell { get; }

    /// <summary>The switch of the service's record, and what can be saved of it.</summary>
    public RecordViewModel Record { get; }

    public IReadOnlyList<UiLaunchMode> LaunchModes { get; } = Enum.GetValues<UiLaunchMode>();

    public IReadOnlyList<CompactCloseBehavior> CloseBehaviors { get; } =
        Enum.GetValues<CompactCloseBehavior>();

    /// <summary>The app with its version.</summary>
    public string Version => _check.App;

    /// <summary>Whether the running service is the same version, and what to do if it is not.</summary>
    public string ServiceVersion => _check.Service;

    public StatusTone ServiceVersionTone => _check.Tone;

    /// <summary>
    /// The folder of the record is looked into only while somebody can see what it says.
    /// </summary>
    public override void Activate()
    {
        if (IsRecordOnScreen)
        {
            Record.Look();
        }
    }

    /// <summary>
    /// Whether the window with this place is on the screen. The place itself stays in view while the
    /// window is hidden.
    /// </summary>
    internal void SetWindowOnScreen(bool onScreen)
    {
        if (_isWindowOnScreen != onScreen)
        {
            _isWindowOnScreen = onScreen;
            Activate();
        }
    }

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

    private bool IsRecordOnScreen => _isWindowOnScreen && IsInView;

    private void OnTimePassed()
    {
        if (IsRecordOnScreen)
        {
            Record.LetTimePass();
        }
    }
}
