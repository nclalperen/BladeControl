using BladeControl.UI.Services;

namespace BladeControl.UI.ViewModels;

/// <summary>
/// Whether the running service is the same build as this app, in the words of Settings. After an
/// update the old service can still run, and then the two do not belong together.
/// </summary>
/// <param name="App">The app with its version.</param>
/// <param name="Service">What is known of the service, and what to do about it.</param>
public sealed record VersionCheck(string App, string Service, StatusTone Tone)
{
    public static VersionCheck For(AppVersion app, RuntimeConnection connection)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(connection);
        string name = $"BladeControl {app.Short}";
        if (!connection.IsOnline || connection.Status is not { } status)
        {
            return new VersionCheck(name, "The service's version is not known.", StatusTone.Neutral);
        }

        if (string.IsNullOrWhiteSpace(status.RuntimeBuild))
        {
            return new VersionCheck(
                name,
                "The service is older and does not say its version. Install BladeControl again.",
                StatusTone.Warning);
        }

        if (!IsAnother(app, status.RuntimeBuild))
        {
            return new VersionCheck(name, "The service is the same version.", StatusTone.Neutral);
        }

        var service = new AppVersion(status.RuntimeBuild);
        bool onlyTheCommitDiffers = service.Short == app.Short;
        return new VersionCheck(
            onlyTheCommitDiffers ? $"BladeControl {app.Whole}" : name,
            $"The service is another version: {(onlyTheCommitDiffers ? service.Whole : service.Short)}. " +
                "Restart Windows. If this stays, install BladeControl again.",
            StatusTone.Warning);
    }

    /// <summary>The service reported a build, and it is not the app's.</summary>
    public static bool IsAnother(AppVersion app, string? serviceBuild)
    {
        ArgumentNullException.ThrowIfNull(app);
        return !string.IsNullOrWhiteSpace(serviceBuild) &&
            !string.Equals(serviceBuild, app.Whole, StringComparison.Ordinal);
    }
}
