using System.Globalization;

namespace BladeControl.UI.ViewModels;

/// <summary>Why the fans can turn at another speed than the one that was set.</summary>
internal static class FanWords
{
    /// <summary>
    /// Measured on one laptop on 27 December 2026, in Custom with CPU Medium and GPU Low: its fans ended
    /// near 3,800 RPM although 2,000 to 3,500 was set. <see cref="InCustom"/> stands there below it and
    /// names it. Other levels and laptops are not measured, so that says "may" and "can".
    /// </summary>
    internal const int CustomFloorRpm = 3800;

    /// <summary>Under the slider for Fixed.</summary>
    internal static string InCustom =>
        $"In Custom, Fixed may stay near {CustomFloorRpm.ToString("N0", CultureInfo.CurrentCulture)} RPM. " +
        "Firmware can be quieter.";

    /// <summary>Beside "Apply Fixed", in every mode.</summary>
    internal static string NeedTime =>
        $"The fans need time: from {2000.ToString("N0", CultureInfo.CurrentCulture)} to " +
        $"{5000.ToString("N0", CultureInfo.CurrentCulture)} RPM can take more than a minute.";
}
