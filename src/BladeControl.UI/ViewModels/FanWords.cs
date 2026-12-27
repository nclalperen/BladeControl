using System.Globalization;

namespace BladeControl.UI.ViewModels;

/// <summary>Why the fans can turn at another speed than the one that was set.</summary>
internal static class FanWords
{
    /// <summary>
    /// Measured on one laptop on 27 December 2026: in Custom its fans stayed at 3,800 RPM although 2,000
    /// was set. It only decides when <see cref="InCustom"/> stands there, and is not on the screen.
    /// </summary>
    internal const int CustomFloorRpm = 3800;

    /// <summary>Under the slider for Fixed.</summary>
    internal const string InCustom = "In Custom the laptop can keep the fans faster than you set here.";

    /// <summary>Beside "Apply Fixed", in every mode.</summary>
    internal static string NeedTime =>
        $"The fans need time: from {2000.ToString("N0", CultureInfo.CurrentCulture)} to " +
        $"{5000.ToString("N0", CultureInfo.CurrentCulture)} RPM can take more than a minute.";
}
