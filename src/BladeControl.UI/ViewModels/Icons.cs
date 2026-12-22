namespace BladeControl.UI.ViewModels;

/// <summary>
/// Icons as raw path geometry, drawn stroked on a 24x24 grid. Kept as plain strings so views bind
/// straight to <c>Path.Data</c> with no image assets in the repository.
/// </summary>
public static class Icons
{
    /// <summary>A triangle with an exclamation mark.</summary>
    public const string Trouble =
        "M12,3.5L21.5,20H2.5Z M12,10V14.5 M12,17V17.4";
}
