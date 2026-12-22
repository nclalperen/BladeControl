using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BladeControl.UI.Services;

public enum UiLaunchMode
{
    Compact,
    Full
}

public enum CompactCloseBehavior
{
    Hide,
    Exit
}

/// <summary>
/// UI-only preferences. Hardware, performance and thermal configuration belong to Runtime
/// Core and are never mirrored here — see docs/gui-backend-needs.md (item 3).
/// </summary>
public sealed record UiSettings
{
    public const int CurrentVersion = 4;

    /// <summary>From this version on, a saved size belongs to today's full window.</summary>
    private const int FirstVersionWithPlace = 4;

    /// <summary>Further out than any screen, so it can only come from a damaged file.</summary>
    private const int FarthestPlace = 100_000;

    public int Version { get; init; } = CurrentVersion;

    public double WindowWidth { get; init; } = FullWindowPlacement.FirstWidth;

    public double WindowHeight { get; init; } = FullWindowPlacement.FirstHeight;

    /// <summary>
    /// The left edge in screen pixels, unlike the size: screens with different scaling have no
    /// other unit in common. Null until the full window was open once.
    /// </summary>
    public int? WindowLeft { get; init; }

    /// <summary>The top edge in screen pixels, or null as <see cref="WindowLeft"/>.</summary>
    public int? WindowTop { get; init; }

    /// <summary>The scale of the screen the window was on. Size and scale give its pixels.</summary>
    public double WindowScale { get; init; } = 1;

    public bool WindowMaximized { get; init; }

    public string SelectedPage { get; init; } = "Dashboard";

    public bool MinimizeToTray { get; init; } = true;

    public int GraphWindowSeconds { get; init; } = 120;

    public UiLaunchMode LaunchMode { get; init; } = UiLaunchMode.Compact;

    public CompactCloseBehavior CompactCloseBehavior { get; init; } = CompactCloseBehavior.Hide;

    /// <summary>
    /// Whether the interactive user wants BladeControl to appear when they sign in. Defaults
    /// to on: the runtime service starts with Windows regardless, and a thermal utility whose
    /// panel has to be launched by hand is of little use. The authoritative state is the
    /// per-user Run key — see <see cref="StartupRegistration"/> — and the app shows that one.
    /// This field is only shown where there is no registration to read, as in design preview.
    /// </summary>
    public bool StartWithWindows { get; init; } = true;

    /// <summary>Clamps every field to a usable range so a corrupt file cannot break startup.</summary>
    /// <remarks>
    /// The smallest size of the window depends on the screen, so <see cref="FullWindowPlacement"/>
    /// sees to that. A size from before version 4 is dropped, or it would hold back the larger one.
    /// </remarks>
    public UiSettings Sanitized()
    {
        bool hasSize = Version >= FirstVersionWithPlace;
        bool hasPlace = hasSize && IsPossible(WindowLeft) && IsPossible(WindowTop);
        return new()
        {
            Version = CurrentVersion,
            WindowWidth = hasSize && double.IsFinite(WindowWidth)
                ? Math.Clamp(WindowWidth, 1, 6000)
                : FullWindowPlacement.FirstWidth,
            WindowHeight = hasSize && double.IsFinite(WindowHeight)
                ? Math.Clamp(WindowHeight, 1, 4000)
                : FullWindowPlacement.FirstHeight,
            WindowLeft = hasPlace ? WindowLeft : null,
            WindowTop = hasPlace ? WindowTop : null,
            WindowScale = hasPlace && WindowScale is >= 0.5 and <= 10 ? WindowScale : 1,
            WindowMaximized = WindowMaximized,
            SelectedPage = string.IsNullOrWhiteSpace(SelectedPage) ? "Dashboard" : SelectedPage,
            MinimizeToTray = MinimizeToTray,
            GraphWindowSeconds = GraphWindowSeconds is 60 or 120 ? GraphWindowSeconds : 120,
            LaunchMode = Enum.IsDefined(LaunchMode) ? LaunchMode : UiLaunchMode.Compact,
            CompactCloseBehavior = Enum.IsDefined(CompactCloseBehavior)
                ? CompactCloseBehavior
                : CompactCloseBehavior.Hide,
            StartWithWindows = StartWithWindows
        };
    }

    private static bool IsPossible(int? place) => place is >= -FarthestPlace and <= FarthestPlace;
}

public sealed class UiSettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _path;

    public UiSettingsStore(string? directory = null)
    {
        string root = directory ?? System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BladeControl");
        _path = System.IO.Path.Combine(root, "ui-settings.json");
    }

    public string Path => _path;

    public UiSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return new UiSettings();
            }

            UiSettings? loaded = JsonSerializer.Deserialize<UiSettings>(
                File.ReadAllText(_path),
                Options);
            return (loaded ?? new UiSettings()).Sanitized();
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new UiSettings();
        }
    }

    public void Save(UiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            string? directory = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_path, JsonSerializer.Serialize(settings.Sanitized(), Options));
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException or NotSupportedException)
        {
            // Losing a window-size preference must never take the application down.
        }
    }
}
