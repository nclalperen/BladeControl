using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Data;

namespace BladeControl.UI.Converters;

/// <summary>
/// Keeps a number and its unit on one line, with a space that does not break. Only for what is shown.
/// </summary>
/// <remarks>
/// A screen reader that reads the text itself gets this space too. The ordinary one is in what the app
/// puts together from the view models: the copy, and the name of a row or an event as a whole.
/// </remarks>
public sealed partial class UnbrokenUnitsConverter : IValueConverter
{
    public object? Convert(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture) =>
        value is string text ? SpaceBeforeUnit().Replace(text, "\u00A0") : value;

    public object ConvertBack(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture) => Binding.DoNothing;

    [GeneratedRegex(
        @"(?<=\d) (?=°C|%|(C|W|RPM|ms|s|min|h|MHz|GHz|MB|GB|seconds?|minutes?)\b)",
        RegexOptions.CultureInvariant)]
    private static partial Regex SpaceBeforeUnit();
}
