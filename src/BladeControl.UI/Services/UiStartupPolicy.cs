namespace BladeControl.UI.Services;

public enum InitialUiSurface
{
    Compact,
    Full
}

/// <summary>Deterministic startup choice kept separate from window creation for testing.</summary>
public static class UiStartupPolicy
{
    public static InitialUiSurface SelectInitialSurface(UiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.LaunchMode == UiLaunchMode.Full
            ? InitialUiSurface.Full
            : InitialUiSurface.Compact;
    }

    /// <summary>
    /// What comes to the front when BladeControl is opened again: the window that is open, also a
    /// minimised one, or else the one a new start would show now.
    /// </summary>
    public static InitialUiSurface SelectSurfaceInFront(
        bool fullIsOpen,
        bool compactIsOpen,
        UiLaunchMode launchMode) =>
        fullIsOpen || (!compactIsOpen && launchMode == UiLaunchMode.Full)
            ? InitialUiSurface.Full
            : InitialUiSurface.Compact;
}
