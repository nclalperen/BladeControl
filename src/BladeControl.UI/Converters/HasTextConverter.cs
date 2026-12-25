using System.Globalization;
using System.Windows.Data;

namespace BladeControl.UI.Converters;

/// <summary>Whether there is anything to read: not nothing, and not only spaces.</summary>
public sealed class HasTextConverter : IValueConverter
{
    public object Convert(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture) =>
        value is string text ? !string.IsNullOrWhiteSpace(text) : value is not null;

    public object ConvertBack(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture) => Binding.DoNothing;
}
